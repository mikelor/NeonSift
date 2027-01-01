namespace NeonSift.Engine.Tests.Support;

/// <summary>A scratch folder under the temp directory, removed when the test ends.</summary>
internal sealed class TempFolder : IDisposable
{
    /// <summary>
    /// What the random part of a folder's name is written in: sixteen consonants, none of
    /// them a hexadecimal digit, and no "p", so not "jpg" or "png" either.
    /// </summary>
    internal const string NameLetters = "ghjklmnqrstvwxyz";

    public TempFolder(string prefix = "neonsift-test")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{RandomName()}");
        Directory.CreateDirectory(Path);
    }

    /// <summary>
    /// A name no other folder has, which holds no word a test searches for. A photo's path
    /// starts at its drive, so this folder's name is in the path of every photo under it,
    /// and a search by name looks there. Written as a GUID's hexadecimal digits it now and
    /// then held "bea" or "cafe", and a test that typed that found every photo.
    /// </summary>
    internal static string RandomName() =>
        string.Create(32, Guid.NewGuid().ToByteArray(), static (name, bytes) =>
        {
            for (var i = 0; i < bytes.Length; i++)
            {
                name[i * 2] = NameLetters[bytes[i] >> 4];
                name[(i * 2) + 1] = NameLetters[bytes[i] & 0xF];
            }
        });

    public string Path { get; }

    /// <summary>Writes a file with repeatable pseudo-random content. Same seed and size, same bytes.</summary>
    public string WriteFile(string relativePath, int seed, int size = 4096)
    {
        var path = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);

        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public string Combine(string relativePath) => System.IO.Path.Combine(Path, relativePath);

    public void Dispose()
    {
        // The in-memory test host can return from disposal a few milliseconds before the
        // catalog has closed its files, so give the delete a few tries.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 10)
                {
                    // Best effort: a leftover temp folder must not fail a test that otherwise passed.
                    return;
                }

                Thread.Sleep(50);
            }
        }
    }
}
