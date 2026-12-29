namespace NeonSift.Engine.Inference.Fetch;

/// <summary>
/// Where the files of one model are downloaded from, and what each must be when it has
/// arrived. The addresses and the hashes are fixed in the build: the engine fetches exactly
/// these bytes or nothing.
/// </summary>
/// <param name="ModelId">The manifest this belongs to; see <see cref="ModelManifest.Id"/>.</param>
/// <param name="ModelVersion">And its version.</param>
/// <param name="Archive">A zip that holds several of the files.</param>
/// <param name="Files">Files downloaded one by one.</param>
internal sealed record ModelSource(string ModelId, string ModelVersion, ModelArchive Archive, IReadOnlyList<RemoteFile> Files)
{
    /// <summary>
    /// The model this build was made for: Google's SigLIP 2 (Apache 2.0), as Qualcomm AI Hub
    /// exports it to ONNX, and the tokenizer from Google's own repository on Hugging Face.
    /// </summary>
    public static ModelSource BuiltIn { get; } = new(
        "siglip2-base-patch16-224",
        "qaihub-float-1",
        new ModelArchive(
            new Uri("https://qaihub-public-assets.s3.us-west-2.amazonaws.com/qai-hub-models/models/siglip2/releases/v0.70.0/siglip2-onnx-float.zip"),
            1_401_071_434,
            [
                new("siglip2-onnx-float/image_encoder_onnx/image_encoder.onnx", "siglip2-float/siglip2-onnx-float/image_encoder_onnx/image_encoder.onnx", 883_424,
                    "45e47c8887af6d166d150604a350e29c08201b68ad1989783760e13d31ed9111"),
                new("siglip2-onnx-float/image_encoder_onnx/image_encoder.data", "siglip2-float/siglip2-onnx-float/image_encoder_onnx/image_encoder.data", 369_174_528,
                    "5306dd6dc28e0f2ccd5a2b3c551581433dbb909379a06c598c793ed965b89ad8"),
                new("siglip2-onnx-float/text_encoder_onnx/text_encoder.onnx", "siglip2-float/siglip2-onnx-float/text_encoder_onnx/text_encoder.onnx", 817_412,
                    "db8cd3efecfe5bf6156dd0ce531b2fc95fddc4d71faf00fa4044456198d5b9a2"),
                new("siglip2-onnx-float/text_encoder_onnx/text_encoder.data", "siglip2-float/siglip2-onnx-float/text_encoder_onnx/text_encoder.data", 1_129_214_976,
                    "027449896d45992f68aad656931d651e15776c778ff281664c927be1144b8d5b"),
            ]),
        [
            new(new Uri("https://huggingface.co/google/siglip2-base-patch16-224/resolve/main/tokenizer.model"), "siglip2-tokenizer/tokenizer.model", 4_241_003,
                "61a7b147390c64585d6c3543dd6fc636906c9af3865a5548f27f31aee1d4c8e2"),
        ]);

    /// <summary>
    /// True when a download leaves this manifest with every file it needs: the same model,
    /// and each of its files here under the same name and at the same size. A models folder
    /// with a manifest of its own for another model is not what this fetches.
    /// </summary>
    public bool Covers(ModelManifest manifest) =>
        manifest.Id == ModelId && manifest.Version == ModelVersion &&
        manifest.FilesFor(ModelManifest.DefaultBackend) is { } files &&
        files.ImageEncoder.Concat(files.TextEncoder).Append(manifest.Text.Tokenizer)
            .All(needed => Installs.Any(install => Same(install.Path, needed.Path) && install.Bytes == needed.Bytes));

    private static bool Same(string one, string other) =>
        string.Equals(one.Replace('\\', '/'), other.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>What a download brings over the network when nothing is there yet.</summary>
    public long DownloadBytes => Archive.Bytes + Files.Sum(file => file.Bytes);

    /// <summary>Every file this puts in the models folder, as (path, size).</summary>
    public IEnumerable<(string Path, long Bytes)> Installs =>
        Archive.Entries.Select(entry => (entry.Path, entry.Bytes)).Concat(Files.Select(file => (file.Path, file.Bytes)));
}

/// <param name="Url">Where the zip is.</param>
/// <param name="Bytes">Its exact size.</param>
/// <param name="Entries">The entries that are wanted from it; the rest are left in it.</param>
internal sealed record ModelArchive(Uri Url, long Bytes, IReadOnlyList<ArchiveEntry> Entries);

/// <param name="Name">The entry's full name in the zip.</param>
/// <param name="Path">Where it goes, relative to the models folder. Never taken from the zip.</param>
/// <param name="Bytes">Its exact size unpacked.</param>
/// <param name="Sha256">Its SHA-256 unpacked, in lower-case hex.</param>
internal sealed record ArchiveEntry(string Name, string Path, long Bytes, string Sha256);

/// <param name="Url">Where the file is.</param>
/// <param name="Path">Where it goes, relative to the models folder.</param>
/// <param name="Bytes">Its exact size.</param>
/// <param name="Sha256">Its SHA-256, in lower-case hex.</param>
internal sealed record RemoteFile(Uri Url, string Path, long Bytes, string Sha256);
