namespace NeonSift.Engine.Volumes;

/// <summary>
/// Checks a folder path sent by a client before the engine touches it. The path is only
/// ever used to read; it is rejected unless it names an existing directory by a plain,
/// fully qualified path.
/// </summary>
internal static class RootPath
{
    private const int MaxLength = 32_000;

    /// <summary>Returns the canonical form of <paramref name="input"/>, or null and a reason.</summary>
    public static string? Canonicalize(string? input, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "A folder path is required.";
            return null;
        }

        if (input.Length > MaxLength || input.Contains('\0', StringComparison.Ordinal))
        {
            error = "The folder path is not valid.";
            return null;
        }

        // \\?\ and \\.\ reach devices and skip normalisation; nothing a folder picker produces.
        if (input.StartsWith(@"\\?\", StringComparison.Ordinal) || input.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            input.StartsWith("//?/", StringComparison.Ordinal) || input.StartsWith("//./", StringComparison.Ordinal))
        {
            error = "Device paths are not accepted. Use a drive letter or a network share path.";
            return null;
        }

        if (!Path.IsPathFullyQualified(input))
        {
            error = "The folder path must be absolute, for example D:\\Photos.";
            return null;
        }

        string full;
        try
        {
            // Resolves "." and ".." and normalises separators without touching the disk.
            full = Path.GetFullPath(input);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "The folder path is not valid.";
            return null;
        }

        if (!Directory.Exists(full))
        {
            error = "The folder does not exist or cannot be read.";
            return null;
        }

        return WithRealCasing(full);
    }

    /// <summary>
    /// Rewrites each segment the way the file system spells it (and expands 8.3 short names),
    /// so the same folder always produces the same stored path.
    /// </summary>
    private static string WithRealCasing(string full)
    {
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
        {
            return full;
        }

        var current = root.Length == 3 && root[1] == ':' ? root.ToUpperInvariant() : root;
        var segments = full[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            var actual = segment;
            try
            {
                foreach (var entry in Directory.EnumerateDirectories(current, segment))
                {
                    actual = Path.GetFileName(entry);
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The parent cannot be listed (permissions) although the folder itself exists.
                // Keep the spelling we were given.
            }

            current = Path.Combine(current, actual);
        }

        return current;
    }
}
