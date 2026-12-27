using System.Buffers;
using System.IO.Hashing;

namespace NeonSift.Engine.Ingestion;

/// <summary>Computes the content hash that identifies a file wherever it is moved to.</summary>
internal interface IFileHasher
{
    /// <summary>The 16-byte hash of the file's content.</summary>
    ValueTask<byte[]> HashAsync(string path, CancellationToken cancellationToken);
}

/// <summary>
/// Streaming XxHash128. Fast and not cryptographic, which is fine for recognising a user's
/// own files. The file is opened for reading with full sharing, so it never blocks another
/// program from writing, renaming or deleting it.
/// </summary>
internal sealed class XxHash128FileHasher : IFileHasher
{
    internal const int BufferSize = 1024 * 1024;

    public async ValueTask<byte[]> HashAsync(string path, CancellationToken cancellationToken)
    {
        using var handle = File.OpenHandle(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var hash = new XxHash128();
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long offset = 0;
            int read;
            while ((read = await RandomAccess.ReadAsync(handle, buffer.AsMemory(), offset, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hash.Append(buffer.AsSpan(0, read));
                offset += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return hash.GetCurrentHash();
    }
}
