namespace NeonSift.Engine.Tests.Support;

/// <summary>A scratch folder under the temp directory, removed when the test ends.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder(string prefix = "neonsift-test")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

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
