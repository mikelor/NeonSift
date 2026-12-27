namespace NeonSift.Engine.Media;

/// <summary>
/// The reasons the thumbnail stage stores in <c>Assets.FailureReason</c>. The text before the
/// bracket is stable: the UI can turn it into guidance, and the next run uses it to decide
/// whether trying again could help.
/// </summary>
internal static class ThumbnailFailure
{
    /// <summary>Windows has no decoder for the format. Worth retrying once the codec is installed.</summary>
    public const string CodecNotInstalled = "thumbnail: codec not installed";

    /// <summary>The file is damaged or not an image. Only a changed file gets another try.</summary>
    public const string CannotDecode = "thumbnail: cannot decode";

    /// <summary>The file could not be opened or read (locked, permissions). Tried again every run.</summary>
    public const string Unreadable = "thumbnail: unreadable";

    /// <summary>
    /// The photo decoded but its thumbnail could not be written to the cache (disk full, cache
    /// folder removed). Nothing is wrong with the photo; tried again every run.
    /// </summary>
    public const string NotStored = "thumbnail: could not be stored";

    public static string DescribeNotStored(Exception ioException) =>
        $"{NotStored} ({ioException.GetType().Name} 0x{ioException.HResult:X8})";

    public static string Describe(ImageDecodeException exception) => exception.Failure switch
    {
        ImageDecodeFailure.CodecNotInstalled => $"{CodecNotInstalled} ({exception.MediaType})",
        _ => $"{CannotDecode} (0x{exception.InnerException?.HResult ?? exception.HResult:X8})",
    };

    public static string Describe(Exception ioException) => $"{Unreadable} ({ioException.GetType().Name} 0x{ioException.HResult:X8})";

    public static bool IsWorthRetrying(string? reason, bool codecAvailableNow) =>
        reason is not null &&
        (reason.StartsWith(Unreadable, StringComparison.Ordinal) ||
         reason.StartsWith(NotStored, StringComparison.Ordinal) ||
         (codecAvailableNow && reason.StartsWith(CodecNotInstalled, StringComparison.Ordinal)));
}
