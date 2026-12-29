namespace NeonSift.Contracts;

/// <summary>
/// Where the search model stands on the engine's machine. NeonSift carries no model: the
/// engine downloads it, and only after the person at the computer has asked for it.
/// </summary>
/// <param name="State">One of <see cref="ModelSetupState"/>.</param>
/// <param name="Detail">Why, in words for a person, where the state needs it.</param>
/// <param name="Progress">0 to 1 while the model is being downloaded and unpacked.</param>
/// <param name="DownloadBytes">How much a download brings over the network, in bytes; 0 when this engine downloads nothing.</param>
/// <param name="Model">The model's name, for example <c>siglip2-base-patch16-224</c>; null when the engine knows of none.</param>
/// <param name="Licence">The licence of the model's weights, as its manifest names it.</param>
public sealed record ModelSetup(
    string State,
    string? Detail = null,
    double? Progress = null,
    long DownloadBytes = 0,
    string? Model = null,
    string? Licence = null);

/// <summary>The values of <see cref="ModelSetup.State"/>.</summary>
public static class ModelSetupState
{
    /// <summary>The model is missing and this engine cannot download it; <see cref="ModelSetup.Detail"/> says why.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>The model is missing and the person has not answered yet. This is when the app brings it up by itself.</summary>
    public const string Offered = "offered";

    /// <summary>The model is missing and the person said "not now". The Engine screen still offers it.</summary>
    public const string Declined = "declined";

    /// <summary>Asked for; the engine is downloading or unpacking it.</summary>
    public const string Downloading = "downloading";

    /// <summary>Asked for, and it could not be fetched; <see cref="ModelSetup.Detail"/> says why. What arrived is kept for the next try.</summary>
    public const string Failed = "failed";

    /// <summary>Fetched during this run. The engine looks for its model when it starts.</summary>
    public const string RestartNeeded = "restart-needed";

    /// <summary>The model's files are in place. Whether they load is in <see cref="SystemInfo"/>.</summary>
    public const string Installed = "installed";
}
