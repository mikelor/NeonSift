namespace NeonSift.EngineHost;

/// <summary>
/// The folder the Windows app of v0.1 left in the data folder. That app drew its screens in a
/// web view (WebView2), which kept a browser profile there: a cache and settings of the
/// embedded browser, a few hundred megabytes, and nothing of the person's. The native app
/// has no web view, so it removes the folder the first time it starts after an upgrade.
/// </summary>
public static class OldWebViewProfile
{
    /// <summary>The folder's name in the data folder (<c>WEBVIEW2_USER_DATA_FOLDER</c> in v0.1).</summary>
    public const string FolderName = "webview";

    /// <summary>What WebView2 makes inside its user data folder. Without it the folder is not WebView2's, and is left alone.</summary>
    public const string Marker = "EBWebView";

    /// <summary>
    /// Removes the old profile. True when there was one and it is gone; false when there was
    /// none to remove. Throws what the file system throws when it could not be removed (a
    /// file still open in another program), so that the caller writes it down; the next
    /// start tries again.
    /// </summary>
    public static bool Remove(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        var folder = Path.Combine(dataDirectory, FolderName);
        if (!Directory.Exists(Path.Combine(folder, Marker)))
        {
            return false;
        }

        Directory.Delete(folder, recursive: true);
        return true;
    }
}
