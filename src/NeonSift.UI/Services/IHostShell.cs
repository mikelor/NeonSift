namespace NeonSift.UI.Services;

/// <summary>
/// The few things an app on the person's desktop can do that a page in a browser cannot.
/// The screens ask for them through this and know nothing of Windows or MAUI; in a browser
/// there is none, and the screens behave as they always have.
/// </summary>
public interface IHostShell
{
    /// <summary>Lets the person choose a folder. Null when they close the dialog without choosing.</summary>
    Task<string?> PickFolderAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens the folder that holds <paramref name="path"/> in the file manager, with the file
    /// selected. Returns null when it did, otherwise why not, in words for a person.
    /// </summary>
    Task<string?> RevealAsync(string path, CancellationToken cancellationToken = default);
}
