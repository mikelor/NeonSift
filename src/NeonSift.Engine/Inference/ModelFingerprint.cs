using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NeonSift.Engine.Data;

namespace NeonSift.Engine.Inference;

/// <summary>
/// Says which files make a model's vectors, by content. A manifest can keep its id and
/// version while its files change, or name different files for two backends; vectors from
/// different files must never be compared, whatever the manifest calls them.
/// <para>
/// Only the image encoder counts, with the size of picture it is given: that is all a stored
/// vector is made from. The same files run on the NPU and on the CPU give one key, which is
/// the exception decision 11.7 makes and a test measures.
/// </para>
/// </summary>
internal static class ModelFingerprint
{
    /// <summary>
    /// The key for the files a backend would load. A file is read once: its hash is kept in
    /// the catalog and used for as long as the file's size and time of change stay the same.
    /// </summary>
    /// <exception cref="IOException">A file cannot be read.</exception>
    public static async Task<string> ComputeAsync(
        ModelStore store, string backendId, CatalogDatabase database, CancellationToken cancellationToken)
    {
        var manifest = store.Manifest ?? throw new InvalidOperationException("There is no model.");
        var files = manifest.FilesFor(backendId) ?? throw new InvalidOperationException($"The model has no files for {backendId}.");

        var text = new StringBuilder().Append(CultureInfo.InvariantCulture, $"image {manifest.Image.Size}\n");
        foreach (var file in files.ImageEncoder)
        {
            var hash = await HashAsync(store.PathOf(file), database, cancellationToken).ConfigureAwait(false);
            text.Append(Convert.ToHexStringLower(hash)).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static async Task<byte[]> HashAsync(string path, CatalogDatabase database, CancellationToken cancellationToken)
    {
        path = Path.GetFullPath(path);
        var info = new FileInfo(path);
        var modified = new DateTimeOffset(info.LastWriteTimeUtc).ToDbText();
        if (database.Read(connection => EmbeddingStore.KnownFileHash(connection, path, info.Length, modified)) is { } known)
        {
            return known;
        }

        byte[] hash;
        var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            BufferSize = 1 << 20,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        });
        await using (stream.ConfigureAwait(false))
        {
            hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        await database.WriteAsync(
            (connection, transaction) => EmbeddingStore.RememberFileHash(connection, transaction, path, info.Length, modified, hash),
            cancellationToken).ConfigureAwait(false);
        return hash;
    }
}
