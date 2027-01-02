using System.Globalization;
using NeonSift.Contracts;

namespace NeonSift.Presentation;

/// <summary>What a setup card's button asks for.</summary>
public enum SetupStep
{
    /// <summary>Download the search model.</summary>
    Download,

    /// <summary>Stop the download that is running.</summary>
    StopDownload,

    /// <summary>Accept Qualcomm's license and have Windows install the NPU's software.</summary>
    SetUpNpu,

    /// <summary>Stop using the NPU.</summary>
    StopNpu,

    /// <summary>Start the engine again, so that it uses what has arrived.</summary>
    Restart,

    /// <summary>Ask the engine again where the setup stands.</summary>
    AskAgain,
}

/// <summary>A button on a setup card.</summary>
/// <param name="Leads">Whether it is the one thing the card suggests doing.</param>
public sealed record SetupButton(SetupStep Step, string Label, bool Leads = false);

/// <summary>A page that opens in the person's browser, and only when they choose it.</summary>
public sealed record SetupLink(string Label, Uri Address);

/// <summary>One part of the Engine screen that sets something up: the search model, or the NPU.</summary>
/// <param name="Says">What it is, whose it is and what happens, a paragraph each.</param>
/// <param name="Status">What is going on now, for a screen reader to hear as it changes.</param>
/// <param name="Progress">0 to 1 while something is fetched or installed; below 0 when how far is not known; null when nothing is.</param>
/// <param name="Problem">What went wrong.</param>
/// <param name="Main">The button for going on.</param>
/// <param name="Quiet">The button for stopping.</param>
/// <param name="Aside">What happens if the person does nothing.</param>
public sealed record SetupCard(
    string Heading,
    IReadOnlyList<string> Says,
    string? Status = null,
    double? Progress = null,
    string? Problem = null,
    SetupButton? Main = null,
    SetupButton? Quiet = null,
    string? Aside = null,
    IReadOnlyList<SetupLink>? Links = null);

/// <summary>One line of the engine's details.</summary>
/// <param name="Note">Something more about it, said quietly.</param>
/// <param name="Problem">Something wrong with it.</param>
/// <param name="Link">Where more about it is, for the person's browser.</param>
public sealed record EngineFact(string Name, string Value, string? Note = null, string? Problem = null, SetupLink? Link = null);

/// <summary>An offer the app brings up by itself, once, until the person answers.</summary>
public sealed record SetupOffer(string Heading, string Text, string Accept);

/// <summary>
/// What the Engine part of Settings says: the engine's details, and the two things set up
/// there, the search model and the Snapdragon NPU. Nothing is downloaded, and nothing is
/// asked of Windows, before the card has said whose it is and under what license.
/// </summary>
public static class EngineText
{
    /// <summary>Under the heading.</summary>
    public const string About = "The engine does the scanning, decoding and searching. It runs on this computer, beside this window.";

    /// <summary>Google's page for the model.</summary>
    public static readonly Uri GoogleModel = new("https://huggingface.co/google/siglip2-base-patch16-224");

    /// <summary>The license the model is published under.</summary>
    public static readonly Uri ApacheLicense = new("https://www.apache.org/licenses/LICENSE-2.0");

    /// <summary>Qualcomm AI Hub's page for its copy, which names the license.</summary>
    public static readonly Uri QualcommModel = new("https://aihub.qualcomm.com/models/siglip2");

    /// <summary>Microsoft's list of the licenses of what Windows ML downloads.</summary>
    public static readonly Uri LicenseNotices = new("https://learn.microsoft.com/windows/ai/new-windows-ml/third-party-notices");

    /// <summary>Where Microsoft's notice says the license text is.</summary>
    public static readonly Uri QualcommSdk = new("https://www.qualcomm.com/developer/software/neural-processing-sdk-for-ai");

    /// <summary>The user guide on adding the model by hand.</summary>
    public static readonly Uri ModelGuide = new("https://github.com/mikelor/NeonSift/blob/main/docs/USER_GUIDE.md#search-and-the-search-model");

    private const string ModelHeading = "Search model";
    private const string NpuHeading = "Snapdragon NPU";
    private const string StopNpu = "Stop using the NPU";

    /// <summary>The engine's identifiers are for configuration files; these are for people.</summary>
    public static string BackendName(string id) => id switch
    {
        "qnn-htp" => "Snapdragon NPU (qnn-htp)",
        "cpu" => "CPU (cpu)",
        "none" => "none",
        SystemInfo.BackendStarting => "starting…",
        _ => id ?? "none",
    };

    /// <summary>
    /// The engine answers before it knows what it runs the model on (the NPU's software takes a moment). A
    /// screen that shows the backend asks again after <see cref="AskAgainAfter"/> for as long as this is true.
    /// </summary>
    public static bool IsStarting(SystemInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return info.Backend == SystemInfo.BackendStarting;
    }

    /// <summary>How long a screen waits before it asks a starting engine again.</summary>
    public static readonly TimeSpan AskAgainAfter = TimeSpan.FromSeconds(1);

    /// <summary>Camera RAW formats come one per manufacturer; a count says enough.</summary>
    public static string Formats(IReadOnlyList<string> decoders)
    {
        ArgumentNullException.ThrowIfNull(decoders);
        var plain = decoders.Where(decoder => !decoder.StartsWith("raw:", StringComparison.Ordinal)).ToList();
        var raw = decoders.Count - plain.Count;
        if (raw > 0)
        {
            plain.Add(string.Create(CultureInfo.CurrentCulture, $"RAW ({raw})"));
        }

        return plain.Count > 0 ? string.Join(", ", plain) : "none";
    }

    /// <summary>A download's size, to one place: people compare it with their connection, not with a byte count.</summary>
    public static string Size(long bytes) => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1e9:0.0} GB");

    /// <summary>The engine's details, in the order they are shown.</summary>
    public static IReadOnlyList<EngineFact> Facts(SystemInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return
        [
            new("Version", info.Version),
            new("Architecture", info.Architecture),
            new("Operating system", info.OperatingSystem),
            new("Runtime", $"{info.Runtime} {(info.IsNativeAot ? "(Native AOT)" : "(JIT)")}"),
            new("Inference backend", BackendName(info.Backend), info.BackendNote is { } note ? $"Not in use: {note}" : null),
            new("Search model", info.Model ?? "none", ModelNote(info), ModelProblem(info),
                info.ModelProblem is not null || info.SearchProblem is not null ? new SetupLink("How to add the search model", ModelGuide) : null),
            new("Image formats", Formats(info.Decoders)),
            new("Started", info.StartedAtUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)),
        ];
    }

    private static string? ModelProblem(SystemInfo info) => info switch
    {
        { ModelProblem: { } problem } => $"Photos are not being made searchable. {problem}",
        { SearchProblem: { } problem } => $"Photos are being made searchable, but search itself will not work. {problem}",
        _ => null,
    };

    private static string? ModelNote(SystemInfo info)
    {
        var help = info.ModelProblem is not null || info.SearchProblem is not null
            ? "The search model is not part of NeonSift; it is added once, below. Browsing works without it."
            : null;
        return (info.ModelNote, help) switch
        {
            ({ } note, { } more) => $"{note} {more}",
            ({ } note, null) => note,
            (null, var more) => more,
        };
    }

    /// <summary>The search model's card. Null when there is nothing to say: the model is in place, or this engine downloads none.</summary>
    /// <param name="setup">What the engine last said; null when it has not, or did not, answer.</param>
    /// <param name="error">Why the engine did not answer, or why starting it again did not work.</param>
    /// <param name="restarting">Whether the engine is being started again from this card.</param>
    /// <param name="canRestart">Whether this app can start the engine again.</param>
    public static SetupCard? Model(ModelSetup? setup, string? error, bool restarting, bool canRestart)
    {
        if (setup is null)
        {
            return error is null ? null : new(ModelHeading, [], Problem: $"The engine did not say whether it has its search model. {error}", Main: new(SetupStep.AskAgain, "Ask again"));
        }

        return setup.State switch
        {
            ModelSetupState.Installed or ModelSetupState.Unavailable => null,
            ModelSetupState.Offered or ModelSetupState.Declined => new(
                ModelHeading,
                [
                    $"NeonSift finds photos by what is in them with a search model. The model is not part of NeonSift: this computer downloads it once, {Size(setup.DownloadBytes)}, and keeps it.",
                    "The model is SigLIP 2, made by Google and published under the Apache License 2.0; downloading it means using it under that license. " +
                    "NeonSift uses the copy that Qualcomm AI Hub converted for PCs like this one. Qualcomm AI Hub lists it under the same license and states no separate terms for its copy.",
                    "If you download it, this computer fetches it from Qualcomm's storage at Amazon, and one small file from Hugging Face, which hands it over from its own content network. " +
                    "Those servers see this computer's internet address, as any website does, and nothing about your photos. Your photos and your searches stay here either way.",
                ],
                Problem: error,
                Main: new(SetupStep.Download, "Download the search model", Leads: true),
                Aside: "Leave this alone and NeonSift still shows your photos; it cannot search them by what is in them.",
                Links: ModelLinks),
            ModelSetupState.Downloading => new(
                ModelHeading,
                [],
                Status: setup.Progress is { } sofar
                    ? string.Create(CultureInfo.CurrentCulture, $"Downloading the search model: {sofar:P0}.")
                    : "Downloading the search model.",
                Progress: setup.Progress ?? -1,
                Problem: error,
                Quiet: new(SetupStep.StopDownload, "Stop the download"),
                Aside: $"It is {Size(setup.DownloadBytes)}, so how long this takes depends on your connection. You can keep using NeonSift."),
            ModelSetupState.Failed => new(
                ModelHeading,
                [],
                Problem: Both($"The search model was not downloaded. {setup.Detail}".TrimEnd(), error),
                Main: new(SetupStep.Download, "Try again")),
            _ when restarting => new(ModelHeading, [], Status: "The search model is here. Starting the engine again to use it…"),
            _ when canRestart => new(
                ModelHeading,
                [],
                Status: "The search model is here. NeonSift's engine has to start again to use it; that takes a few seconds.",
                Problem: error,
                Main: new(SetupStep.Restart, "Start using it", Leads: true)),
            _ => new(ModelHeading, [], Status: "The search model is here. Close NeonSift and open it again to start using it.", Problem: error),
        };
    }

    /// <summary>The NPU's card. Null when this computer cannot have the NPU: the details above say why.</summary>
    /// <param name="inUse">Whether the NPU is the backend in use, once accepted; null when not known.</param>
    /// <inheritdoc cref="Model" path="/param"/>
    public static SetupCard? Npu(NpuSetup? setup, bool? inUse, string? error, bool restarting, bool canRestart)
    {
        if (setup is null)
        {
            return error is null ? null : new(NpuHeading, [], Problem: $"The engine did not say whether the NPU is set up. {error}", Main: new(SetupStep.AskAgain, "Ask again"));
        }

        var stop = new SetupButton(SetupStep.StopNpu, StopNpu);
        return setup.State switch
        {
            NpuSetupState.Unavailable => null,
            NpuSetupState.Offered or NpuSetupState.Declined => new(
                NpuHeading,
                [
                    "This computer can make photos searchable on its Snapdragon NPU, which is quicker than the processor. " +
                    "The software that drives the NPU is Qualcomm's. It is not part of NeonSift and it is not open source.",
                    "If you set it up, Windows downloads it from Microsoft, keeps one copy for every app on this computer, and updates it. Your photos and your searches stay here either way.",
                    "Qualcomm's software comes under Qualcomm's license, and setting the NPU up means you agree to use it under that license. " +
                    "Qualcomm does not publish the text on a page of its own: it is the LICENSE.pdf inside the download of Qualcomm's Neural Processing SDK, as Microsoft's notice for Windows says.",
                ],
                Status: restarting ? "Starting the engine again without the NPU…" : setup.Detail,
                Problem: error,
                Main: new(SetupStep.SetUpNpu, "Set up the NPU", Leads: true),
                Aside: "Leave this alone and NeonSift carries on with the processor.",
                Links: NpuLinks),
            NpuSetupState.Installing => new(
                NpuHeading,
                [],
                Status: "Windows is installing Qualcomm's NPU software.",
                Progress: setup.Progress ?? -1,
                Problem: error,
                Aside: "This can take a few minutes. You can keep using NeonSift."),
            NpuSetupState.Failed => new(
                NpuHeading,
                [],
                Problem: Both($"The NPU was not set up. {setup.Detail}".TrimEnd(), error),
                Main: new(SetupStep.SetUpNpu, "Try again"),
                Quiet: stop,
                Aside: "NeonSift is using the processor meanwhile."),
            NpuSetupState.RestartNeeded when restarting => new(NpuHeading, [], Status: "Windows has Qualcomm's NPU software ready. Starting the engine again to use it…"),
            NpuSetupState.RestartNeeded when canRestart => new(
                NpuHeading,
                [],
                Status: "Windows has Qualcomm's NPU software ready. NeonSift's engine has to start again to use it; that takes a few seconds.",
                Problem: error,
                Main: new(SetupStep.Restart, "Start using the NPU", Leads: true),
                Quiet: stop),
            NpuSetupState.RestartNeeded => new(
                NpuHeading,
                [],
                Status: "Windows has Qualcomm's NPU software ready. Close NeonSift and open it again to start using the NPU.",
                Problem: error,
                Quiet: stop),
            _ => new(
                NpuHeading,
                [
                    (inUse == false ? "The NPU is set up but not in use; the details above say why." : "The NPU is set up.") +
                    " You agreed to use Qualcomm's software under its license" +
                    (setup.AcceptedAtUtc is { } when ? string.Create(CultureInfo.CurrentCulture, $" on {when.ToLocalTime():d}.") : "."),
                ],
                Problem: error,

                // Accepted, and yet the engine is on the processor: Windows may have lost the software.
                Main: inUse == false ? new(SetupStep.SetUpNpu, "Set up again") : null,
                Quiet: stop,
                Aside: "NeonSift stops using the NPU from its next start. Windows keeps the software, which other apps may use.",
                Links: [new("Where the license is", LicenseNotices)]),
        };
    }

    /// <summary>The model, brought up over the photos: only while the person has not answered.</summary>
    public static SetupOffer? ModelOffer(ModelSetup? setup) => setup is { State: ModelSetupState.Offered }
        ? new("Search needs its model.", $"To find photos by what is in them, NeonSift downloads a search model once: {Size(setup.DownloadBytes)}.", "Get it")
        : null;

    /// <summary>The NPU, brought up over the photos: only while the person has not answered.</summary>
    public static SetupOffer? NpuOffer(NpuSetup? setup) => setup is { State: NpuSetupState.Offered }
        ? new("This computer has a Snapdragon NPU.", "NeonSift can use it to make photos searchable more quickly. It needs Qualcomm's software, which Windows downloads.", "Set it up")
        : null;

    /// <summary>Whether the NPU is what the engine runs the model on; null while the engine is still finding out.</summary>
    public static bool? IsNpuInUse(SystemInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return IsStarting(info) ? null : info.Backend == "qnn-htp";
    }

    private static SetupLink[] ModelLinks =>
    [
        new("SigLIP 2, on Google's page", GoogleModel),
        new("Apache License 2.0", ApacheLicense),
        new("Qualcomm AI Hub's copy", QualcommModel),
    ];

    private static SetupLink[] NpuLinks =>
    [
        new("Qualcomm's Neural Processing SDK", QualcommSdk),
        new("Microsoft's notice for Windows", LicenseNotices),
    ];

    private static string Both(string one, string? other) => other is null ? one : $"{one} {other}";
}
