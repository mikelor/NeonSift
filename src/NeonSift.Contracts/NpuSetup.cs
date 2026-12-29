namespace NeonSift.Contracts;

/// <summary>
/// Where the Snapdragon NPU stands on the engine's machine. NeonSift carries none of the
/// NPU's software: Windows installs Qualcomm's, under Qualcomm's license, and only after the
/// person at the computer has said yes.
/// </summary>
/// <param name="State">One of <see cref="NpuSetupState"/>.</param>
/// <param name="Detail">Why, in words for a person, where the state needs it.</param>
/// <param name="Progress">0 to 1 while Windows is installing, when Windows says.</param>
/// <param name="AcceptedAtUtc">When the person accepted, if they have.</param>
public sealed record NpuSetup(string State, string? Detail = null, double? Progress = null, DateTimeOffset? AcceptedAtUtc = null);

/// <summary>The values of <see cref="NpuSetup.State"/>.</summary>
public static class NpuSetupState
{
    /// <summary>This machine cannot use an NPU through Windows; <see cref="NpuSetup.Detail"/> says why.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>It could, and the person has not answered yet. This is when the app brings it up by itself.</summary>
    public const string Offered = "offered";

    /// <summary>
    /// It could, and the person said "not now" or stopped using it. The Engine screen still
    /// offers it; the app does not bring it up again by itself.
    /// </summary>
    public const string Declined = "declined";

    /// <summary>Accepted; Windows is installing or preparing the software.</summary>
    public const string Installing = "installing";

    /// <summary>Accepted, and Windows could not provide it; <see cref="NpuSetup.Detail"/> says why.</summary>
    public const string Failed = "failed";

    /// <summary>Accepted and installed during this run. The engine picks its backend when it starts.</summary>
    public const string RestartNeeded = "restart-needed";

    /// <summary>Accepted before this run. Whether the NPU is the backend in use is in <see cref="SystemInfo"/>.</summary>
    public const string Accepted = "accepted";
}
