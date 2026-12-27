using System.Globalization;

namespace NeonSift.Engine.Media;

/// <summary>Parses the text and number forms EXIF uses. Everything here treats bad input as "not present".</summary>
internal static class ExifText
{
    private const int MaxTextLength = 200;

    /// <summary>Trims padding and control characters; null when nothing useful is left.</summary>
    public static string? Clean(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var end = value.IndexOf('\0', StringComparison.Ordinal);
        var text = (end < 0 ? value : value[..end]).Trim();
        if (text.Length == 0 || text.Any(char.IsControl))
        {
            return null;
        }

        return text.Length <= MaxTextLength ? text : text[..MaxTextLength];
    }

    /// <summary>
    /// EXIF stores capture time as camera wall-clock text, and since EXIF 2.31 optionally the
    /// offset from UTC next to it. The result is always the wall-clock time, with the offset
    /// when the file has one; the zone is never guessed. Wall-clock, not UTC, because one
    /// camera can write the offset into its JPEGs and not into its raw files: converting only
    /// those that have it would put the two halves of a RAW+JPEG pair hours apart.
    /// </summary>
    public static (DateTime? Time, int? OffsetMinutes) ParseCaptureTime(string? dateTime, string? offset)
    {
        if (Clean(dateTime) is not { } text ||
            !DateTime.TryParseExact(text, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) ||
            local.Year < 1826)
        {
            // Cameras with no clock set write zeros; nothing was photographed before 1826.
            return (null, null);
        }

        return (DateTime.SpecifyKind(local, DateTimeKind.Unspecified), ParseOffset(offset));
    }

    /// <summary>"+02:00" or "-07:30" to minutes; null for anything else.</summary>
    public static int? ParseOffset(string? offset)
    {
        if (Clean(offset) is not { Length: 6 } text || text[0] is not ('+' or '-') || text[3] != ':' ||
            !int.TryParse(text.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
            !int.TryParse(text.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
            hours > 14 || minutes > 59)
        {
            return null;
        }

        var total = (hours * 60) + minutes;
        return text[0] == '-' ? -total : total;
    }

    /// <summary>Degrees, minutes, seconds and a hemisphere letter to signed decimal degrees.</summary>
    public static double? ParseCoordinate(ReadOnlySpan<double> degreesMinutesSeconds, string? hemisphere, double limit)
    {
        if (degreesMinutesSeconds.Length != 3 || Clean(hemisphere) is not { Length: >= 1 } reference)
        {
            return null;
        }

        foreach (var part in degreesMinutesSeconds)
        {
            if (!double.IsFinite(part) || part < 0)
            {
                return null;
            }
        }

        var value = degreesMinutesSeconds[0] + (degreesMinutesSeconds[1] / 60) + (degreesMinutesSeconds[2] / 3600);
        if (value > limit)
        {
            return null;
        }

        return char.ToUpperInvariant(reference[0]) switch
        {
            'N' or 'E' => value,
            'S' or 'W' => -value,
            _ => null,
        };
    }
}
