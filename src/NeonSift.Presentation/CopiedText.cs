using System.Globalization;

namespace NeonSift.Presentation;

/// <summary>What the app says after copying photos' files, so that nobody finds out in Explorer that some are not there.</summary>
public static class CopiedText
{
    /// <param name="copied">Files put on the clipboard.</param>
    /// <param name="asked">Photos that were selected.</param>
    /// <param name="most">The most one copy takes.</param>
    public static string For(int copied, int asked, int most)
    {
        var culture = CultureInfo.CurrentCulture;
        var files = copied == 1 ? "1 file" : string.Create(culture, $"{copied:N0} files");
        var left = Math.Min(asked, most) - copied;
        if (asked > most)
        {
            return left <= 0
                ? string.Create(culture, $"Copied {files}. One copy takes the first {most:N0} of the {asked:N0} selected.")
                : string.Create(culture, $"Copied {files}. One copy takes the first {most:N0} of the {asked:N0} selected, and {left:N0} of those could not be reached: their drive is away or the file is gone.");
        }

        return left <= 0
            ? $"Copied {files}. Paste them in Explorer or another program."
            : string.Create(culture, $"Copied {files}. {left:N0} could not be reached: their drive is away or the file is gone.");
    }
}
