using System.Text.Json;
using System.Text.Json.Serialization;

namespace NeonSift.Engine.Inference;

/// <summary>
/// Everything the engine needs to know about an embedding model, read from a small JSON file
/// so the model can change without the code changing. Vectors from different models (or
/// versions of one) are never comparable; <see cref="Id"/> and <see cref="Version"/> together
/// name the space a vector lives in.
/// </summary>
/// <param name="Id">For example <c>siglip2-base-patch16-224</c>.</param>
/// <param name="Version">Changes whenever the files would produce different vectors.</param>
/// <param name="Licence">The licence of the weights.</param>
/// <param name="Source">Where the files come from.</param>
/// <param name="Dimensions">Length of an embedding.</param>
/// <param name="DefaultSimilarityThreshold">
/// Scores below this are not worth showing. It belongs to the model: CLIP and SigLIP score
/// on very different scales.
/// </param>
/// <param name="Backends">
/// The files to load per backend id. <c>default</c> serves every backend that has no entry of
/// its own.
/// </param>
internal sealed record ModelManifest(
    string Id,
    string Version,
    string Licence,
    string Source,
    int Dimensions,
    float DefaultSimilarityThreshold,
    ImageInput Image,
    TextInput Text,
    IReadOnlyDictionary<string, BackendFiles> Backends)
{
    public const string DefaultBackend = "default";

    /// <summary>The files for a backend, falling back to the shared set.</summary>
    public BackendFiles? FilesFor(string backendId) =>
        Backends.TryGetValue(backendId, out var own) ? own : Backends.GetValueOrDefault(DefaultBackend);

    /// <summary>Reads and checks a manifest. Unknown properties are ignored, so an older engine reads a newer file.</summary>
    /// <exception cref="InvalidDataException">The text is not a usable manifest.</exception>
    public static ModelManifest Parse(ReadOnlySpan<byte> utf8Json)
    {
        // Editors on Windows like to put a byte-order mark at the start of a file; the JSON reader refuses one.
        if (utf8Json.StartsWith("\uFEFF"u8))
        {
            utf8Json = utf8Json[3..];
        }

        ModelManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(utf8Json, ManifestJsonContext.Default.ModelManifest);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The model manifest is not valid JSON: {ex.Message}", ex);
        }

        // Source-generated deserialization leaves missing reference properties null whatever
        // the annotations say, so every one that is used is checked here.
        if (manifest is null ||
            string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.Version) ||
            manifest.Image is not { Size: > 0 } image || string.IsNullOrWhiteSpace(image.Input) || string.IsNullOrWhiteSpace(image.Output) ||
            manifest.Text is not { Length: > 1 } text || string.IsNullOrWhiteSpace(text.Input) || string.IsNullOrWhiteSpace(text.Output) ||
            !IsUsable(text.Tokenizer) ||
            manifest.Dimensions is <= 0 or > 8192 ||
            manifest.Backends is not { Count: > 0 } backends ||
            backends.Values.Any(files => files is null || !AreUsable(files.ImageEncoder) || !AreUsable(files.TextEncoder)))
        {
            throw new InvalidDataException("The model manifest is missing a required value.");
        }

        return manifest;
    }

    private static bool AreUsable(IReadOnlyList<ModelFile>? files) => files is { Count: > 0 } && files.All(IsUsable);

    // Paths are relative to the models folder and stay inside it.
    private static bool IsUsable(ModelFile? file) =>
        file is { Bytes: > 0 } && !string.IsNullOrWhiteSpace(file.Path) && !Path.IsPathRooted(file.Path) &&
        !file.Path.Split('/', '\\').Contains("..");
}

/// <param name="Size">The encoder takes a square image this many pixels on a side.</param>
/// <param name="Input">Name of the graph input: planar RGB floats in 0..1, shape [1, 3, size, size].</param>
/// <param name="Output">Name of the graph output holding the embedding.</param>
internal sealed record ImageInput(int Size, string Input, string Output);

/// <param name="Length">Token ids per text, padded or cut to this.</param>
/// <param name="LowerCase">Whether text is lower-cased before tokenizing.</param>
/// <param name="EndToken">Appended after the text's tokens.</param>
/// <param name="PadToken">Fills the rest.</param>
/// <param name="Tokenizer">The SentencePiece model file.</param>
internal sealed record TextInput(string Input, string Output, int Length, bool LowerCase, int EndToken, int PadToken, ModelFile Tokenizer);

/// <param name="ImageEncoder">The ONNX file first, then any files it loads from beside itself.</param>
/// <param name="TextEncoder">The same for the text encoder.</param>
internal sealed record BackendFiles(IReadOnlyList<ModelFile> ImageEncoder, IReadOnlyList<ModelFile> TextEncoder);

/// <param name="Path">Relative to the models folder.</param>
/// <param name="Bytes">The file's exact size, checked before loading.</param>
internal sealed record ModelFile(string Path, long Bytes);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(ModelManifest))]
internal sealed partial class ManifestJsonContext : JsonSerializerContext;
