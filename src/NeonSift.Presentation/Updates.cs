using System.Text.Json;
using Microsoft.Extensions.Logging;
using Semver;

namespace NeonSift.Presentation;

/// <summary>
/// A version as a release names it, by the rules of Semantic Versioning 2.0 (semver.org). The
/// Semver package reads and compares it. Two things are allowed that the rules leave out,
/// because releases are tagged this way: a "v" in front, and a missing patch or minor number,
/// so <c>v0.2</c> and <c>0.2.0</c> are the same version.
/// </summary>
public sealed class ReleaseVersion : IComparable<ReleaseVersion>, IEquatable<ReleaseVersion>
{
    private const SemVersionStyles Allowed =
        SemVersionStyles.AllowV | SemVersionStyles.OptionalMinorPatch | SemVersionStyles.AllowWhitespace;

    // A tag is a few characters. The limit keeps a made-up answer from being worked through.
    private const int LongestText = 128;

    private readonly SemVersion _version;

    private ReleaseVersion(SemVersion version) => _version = version;

    /// <summary>The version a text names, or null when it names none.</summary>
    public static ReleaseVersion? Parse(string? text) =>
        SemVersion.TryParse(text, Allowed, out var version, LongestText) ? new ReleaseVersion(version) : null;

    /// <summary>Something follows the numbers after a hyphen: <c>0.3.0-rc.1</c>.</summary>
    public bool IsPreRelease => _version.IsPrerelease;

    /// <summary>
    /// By the order Semantic Versioning gives: the numbers, then a pre-release before the version
    /// it leads to, and <c>rc.1</c> before <c>rc.2</c>. What follows a "+" is about the build and
    /// is not compared.
    /// </summary>
    public int CompareTo(ReleaseVersion? other) => other is null ? 1 : _version.ComparePrecedenceTo(other._version);

    public bool Equals(ReleaseVersion? other) => other is not null && CompareTo(other) == 0;

    public override bool Equals(object? obj) => Equals(obj as ReleaseVersion);

    public override int GetHashCode() => _version.WithoutMetadata().GetHashCode();

    /// <summary>
    /// "0.2.0", "1.4.1", "0.3.0-rc.1": always the three numbers, and the pre-release when there
    /// is one, without what follows a "+". Reading it back gives the same version.
    /// </summary>
    public override string ToString() => _version.WithoutMetadata().ToString();
}

/// <summary>A release the feed names.</summary>
/// <param name="Page">Where a person reads about it and gets it. Always a page of this project's releases.</param>
public sealed record Release(ReleaseVersion Version, Uri Page);

/// <summary>Reading text that came from outside: an answer from the network, or a file.</summary>
internal static class UpdateJson
{
    /// <summary>
    /// The text a value holds, or null when it holds none that can be read. A string with half of
    /// a character pair in it ("\uD800") passes as JSON and throws only when it is read.
    /// </summary>
    public static string? Text(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public static string? Text(JsonElement within, string name) =>
        within.ValueKind == JsonValueKind.Object && within.TryGetProperty(name, out var value) ? Text(value) : null;
}

/// <summary>
/// Where the update check asks, and what it reads from the answer (design 6.5): the project's
/// newest public release on GitHub. Nothing is sent but the request.
/// </summary>
public static class UpdateFeed
{
    /// <summary>The one address a check asks.</summary>
    public static readonly Uri Address = new("https://api.github.com/repos/mikelor/NeonSift/releases/latest");

    /// <summary>What a release's page has to begin with to be opened: nothing else the answer names is.</summary>
    internal const string Pages = "https://github.com/mikelor/NeonSift/releases/";

    // A release's answer is a few kilobytes, with its notes. Anything much larger is not one.
    private const int MostBytes = 1024 * 1024;
    private static readonly TimeSpan s_longest = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The release an answer names, or null when it names none that can be offered: not the
    /// expected shape, a draft, a pre-release, a tag that is not a version, or a page that is
    /// not one of this project's releases. Three things are read: the tag, the two flags, the page.
    /// </summary>
    public static Release? Read(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(answer);
            var release = document.RootElement;
            if (release.ValueKind != JsonValueKind.Object || Flag(release, "draft") != false || Flag(release, "prerelease") != false ||
                ReleaseVersion.Parse(UpdateJson.Text(release, "tag_name")) is not { IsPreRelease: false } version ||
                UpdateJson.Text(release, "html_url") is not { } page || !page.StartsWith(Pages, StringComparison.Ordinal) ||
                !Uri.TryCreate(page, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps ||
                !address.AbsoluteUri.StartsWith(Pages, StringComparison.Ordinal))
            {
                return null;
            }

            return new Release(version, address);
        }
        catch (JsonException)
        {
            return null;
        }

        // Null when it is not said: a release that does not say it is no draft is not taken for one.
        static bool? Flag(JsonElement release, string name) =>
            release.TryGetProperty(name, out var value) ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            } : null;
    }

    /// <summary>
    /// Asks. The request says who asks only as "NeonSift": no version, no identifier. Throws
    /// what a request throws when there is no answer, and for an answer that is not a success.
    /// </summary>
    public static async Task<string> FetchAsync(HttpClient http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        using var request = new HttpRequestMessage(HttpMethod.Get, Address);
        request.Headers.UserAgent.ParseAdd("NeonSift");         // GitHub answers no request without one
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(s_longest);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        using var kept = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
        {
            if (kept.Length + read > MostBytes)
            {
                throw new InvalidDataException("The answer is larger than a release's can be.");
            }

            kept.Write(buffer, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(kept.GetBuffer(), 0, (int)kept.Length);
    }
}

/// <summary>What the person has chosen about the update check, and what the app remembers of it.</summary>
/// <param name="Enabled">Whether the app may look. Null until the person has been asked and has answered.</param>
/// <param name="LastLook">When the app last got an answer.</param>
/// <param name="Skipped">A version the person does not want mentioned again, as the release named it.</param>
public sealed record UpdateChoices(bool? Enabled = null, DateTimeOffset? LastLook = null, string? Skipped = null)
{
    private const string EnabledName = "enabled";
    private const string LastLookName = "lastLook";
    private const string SkippedName = "skipped";

    /// <summary>What a file's text says. Anything unreadable or unexpected is "not asked yet": the closed answer.</summary>
    public static UpdateChoices FromJson(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new();
            }

            bool? enabled = root.TryGetProperty(EnabledName, out var on) ? on.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            } : null;
            DateTimeOffset? lastLook = root.TryGetProperty(LastLookName, out var looked) && looked.ValueKind == JsonValueKind.String &&
                looked.TryGetDateTimeOffset(out var when) ? when : null;
            var skipped = UpdateJson.Text(root, SkippedName);
            return new(enabled, lastLook, skipped);
        }
        catch (JsonException)
        {
            return new();
        }
    }

    /// <summary>Whether the person said not to mention this version.</summary>
    public bool Skips(ReleaseVersion version) => ReleaseVersion.Parse(Skipped) is { } skipped && skipped.Equals(version);

    public byte[] ToJson()
    {
        using var kept = new MemoryStream();
        using (var json = new Utf8JsonWriter(kept, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            if (Enabled is { } enabled)
            {
                json.WriteBoolean(EnabledName, enabled);
            }

            if (LastLook is { } lastLook)
            {
                json.WriteString(LastLookName, lastLook);
            }

            if (Skipped is not null)
            {
                json.WriteString(SkippedName, Skipped);
            }

            json.WriteEndObject();
        }

        return kept.ToArray();
    }
}

/// <summary>Where the choices are kept. Replaced by a fake in tests.</summary>
public interface IUpdateStore
{
    UpdateChoices Read();

    /// <summary>
    /// Reads the choices, changes them and keeps the result as one step, so that two changes at
    /// the same time do not undo one another. Returns what was kept.
    /// </summary>
    /// <exception cref="IOException">They could not be kept, whatever the reason.</exception>
    UpdateChoices Change(Func<UpdateChoices, UpdateChoices> change);
}

/// <summary>
/// The choices as a small file of their own in the app's data folder, so that no other setting
/// is written over. Written whole or not at all. An app has one of these and shares it: the
/// one-step promise of <see cref="Change"/> holds within it, not between two of them.
/// </summary>
public sealed class UpdateSettingsFile(string dataDirectory) : IUpdateStore
{
    public const string FileName = "update-check.json";

    private readonly Lock _gate = new();

    public string Path { get; } = System.IO.Path.Combine(dataDirectory, FileName);

    public UpdateChoices Read()
    {
        lock (_gate)
        {
            return ReadFile();
        }
    }

    public UpdateChoices Change(Func<UpdateChoices, UpdateChoices> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            var choices = change(ReadFile());
            try
            {
                Directory.CreateDirectory(dataDirectory);
                var temporary = Path + ".new";
                File.WriteAllBytes(temporary, choices.ToJson());
                File.Move(temporary, Path, overwrite: true);
            }
            catch (UnauthorizedAccessException ex)
            {
                // A file marked read-only, a folder that may not be written to: one kind of failure for the caller.
                throw new IOException(ex.Message, ex);
            }

            return choices;
        }
    }

    private UpdateChoices ReadFile()
    {
        try
        {
            return UpdateChoices.FromJson(File.ReadAllBytes(Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new();       // not there yet, or not readable: not asked yet
        }
    }
}

/// <summary>When a look is due (design 6.5).</summary>
public static class UpdateSchedule
{
    /// <summary>The app looks by itself no more often than this.</summary>
    public static readonly TimeSpan Between = TimeSpan.FromDays(1);

    /// <summary>
    /// Whether the app may look by itself now: the person said it may, and the last answer is a
    /// day old or there was none. A last look in the future is a clock that was set back, and
    /// does not hold the check off.
    /// </summary>
    public static bool IsDue(UpdateChoices choices, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices.Enabled == true && (choices.LastLook is not { } last || last > now || now - last >= Between);
    }
}

/// <summary>What a look found.</summary>
public abstract record UpdateFinding
{
    private UpdateFinding()
    {
    }

    /// <summary>The switch is off, or the person has not answered yet: nothing was asked of anyone.</summary>
    public sealed record Off : UpdateFinding;

    /// <summary>The last look is recent enough: nothing was asked of anyone.</summary>
    public sealed record NotDue : UpdateFinding;

    /// <summary>A newer version exists.</summary>
    /// <param name="Skipped">The person said not to mention this one: said only when they ask.</param>
    public sealed record Newer(Release Release, bool Skipped) : UpdateFinding;

    /// <summary>This is the newest version, or newer than the newest release.</summary>
    public sealed record Newest : UpdateFinding;

    /// <summary>No answer, or none that could be read. The reason is in the log.</summary>
    public sealed record CouldNotLook : UpdateFinding;
}

/// <summary>
/// One look for a newer version: whether it may, the request, the answer, and what is remembered.
/// Every failure is logged and comes back as <see cref="UpdateFinding.CouldNotLook"/>; nothing is thrown
/// but a cancellation the caller asked for.
/// </summary>
/// <param name="current">This app's version, as the build names it.</param>
/// <param name="fetch">Asks the feed and returns its answer. <see cref="UpdateFeed.FetchAsync"/> in the apps.</param>
public sealed partial class UpdateChecker(
    string current,
    IUpdateStore store,
    Func<CancellationToken, Task<string>> fetch,
    TimeProvider time,
    ILogger<UpdateChecker> logger)
{
    /// <summary>The choices as they are kept now.</summary>
    public UpdateChoices Choices => store.Read();

    /// <summary>
    /// Looks, if it may. <paramref name="asked"/> is the person pressing "Look now": the day
    /// between looks does not apply, and a skipped version is still found. With the switch off
    /// nothing is asked either way.
    /// </summary>
    public async Task<UpdateFinding> LookAsync(bool asked, CancellationToken cancellationToken)
    {
        var choices = store.Read();
        if (choices.Enabled != true)
        {
            return new UpdateFinding.Off();
        }

        var now = time.GetUtcNow();
        if (!asked && !UpdateSchedule.IsDue(choices, now))
        {
            return new UpdateFinding.NotDue();
        }

        if (ReleaseVersion.Parse(current) is not { } mine)
        {
            LogOwnVersionUnknown(current);
            return new UpdateFinding.CouldNotLook();
        }

        Release? release;
        try
        {
            var answer = await fetch(cancellationToken).ConfigureAwait(false);
            release = UpdateFeed.Read(answer);
            if (release is null && !NamesNoRelease(answer))
            {
                LogAnswerNotRead();
                return new UpdateFinding.CouldNotLook();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            LogCouldNotLook(ex);
            return new UpdateFinding.CouldNotLook();
        }

        // The request took time, and the person may have turned the switch off or skipped a
        // version meanwhile: only the time is written, and what is said goes by the choices as
        // they are now.
        choices = Remember(now);
        if (choices.Enabled != true)
        {
            return new UpdateFinding.Off();
        }

        return release is not null && release.Version.CompareTo(mine) > 0
            ? new UpdateFinding.Newer(release, choices.Skips(release.Version))
            : new UpdateFinding.Newest();
    }

    /// <summary>The person's answer to "may NeonSift look?", from the offer or the switch.</summary>
    /// <exception cref="IOException">It could not be kept.</exception>
    public void SetEnabled(bool enabled) => store.Change(choices => choices with { Enabled = enabled });

    /// <summary>"Not this version": the app does not mention it by itself again.</summary>
    /// <exception cref="IOException">It could not be kept.</exception>
    public void Skip(ReleaseVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var skipped = version.ToString();
        store.Change(choices => choices with { Skipped = skipped });
    }

    // A draft or a pre-release as the newest is an answer, and means there is nothing to offer;
    // anything else that could not be read is not.
    private static bool NamesNoRelease(string? answer)
    {
        try
        {
            using var document = JsonDocument.Parse(answer ?? "");
            var root = document.RootElement;
            return ReleaseVersion.Parse(UpdateJson.Text(root, "tag_name")) is { } version &&
                ((root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) ||
                 (root.TryGetProperty("prerelease", out var early) && early.ValueKind == JsonValueKind.True) ||
                 version.IsPreRelease);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // The look happened whether or not it can be written down; next time it is simply due again.
    // Returns the choices as they are now.
    private UpdateChoices Remember(DateTimeOffset now)
    {
        try
        {
            return store.Change(choices => choices with { LastLook = now });
        }
        catch (IOException ex)
        {
            LogNotRemembered(ex);
            return store.Read();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not look for a newer version")]
    private partial void LogCouldNotLook(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not look for a newer version: the answer was not a release")]
    private partial void LogAnswerNotRead();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not look for a newer version: this build's version, '{Version}', is not one")]
    private partial void LogOwnVersionUnknown(string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not record when a newer version was last looked for")]
    private partial void LogNotRemembered(Exception exception);
}

/// <summary>What the screens of the update check show, and when (design 6.5).</summary>
public static class UpdateScreen
{
    /// <summary>
    /// The question "may NeonSift look?" is put until the person has answered it, and never
    /// after. It waits its turn: while the search model or the NPU is being offered it is not
    /// put, so that a first start is not three questions deep over the photos.
    /// </summary>
    /// <param name="othersOffered">Another offer is over the photos, or it is not yet known whether one will be.</param>
    public static bool Offers(UpdateChoices choices, bool othersOffered)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices.Enabled is null && !othersOffered;
    }

    /// <summary>"Look now" is there only with the switch on: with it off there is nothing it may do.</summary>
    public static bool ShowsLookNow(UpdateChoices choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices.Enabled == true;
    }

    /// <summary>
    /// What is said over the photos, unasked, after the look the app made by itself: only a newer
    /// version, and only while the switch is still on and the person has not said "not this
    /// version" since, here or in Settings. Null for everything else.
    /// </summary>
    /// <param name="finding">What the look found; null when there has been none.</param>
    /// <param name="choices">The choices as they are now, not as they were when the look was made.</param>
    public static UpdateNotice? OverPhotos(UpdateFinding? finding, UpdateChoices choices, string current)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return finding is UpdateFinding.Newer newer && choices.Enabled == true && !choices.Skips(newer.Release.Version)
            ? UpdateText.For(newer with { Skipped = false }, current, asked: false)
            : null;
    }
}

/// <summary>The words of the update check, for every screen that shows it.</summary>
public static class UpdateText
{
    public const string Title = "Updates";

    public const string Switch = "Look for a newer version";

    public const string LookNow = "Look now";

    public const string Looking = "Looking…";

    public const string OpenPage = "See what is new";

    public const string NotThisVersion = "Not this version";

    /// <summary>The question asked once, before anything is asked of the network.</summary>
    public const string Offer = "May NeonSift look for a newer version of itself?";

    public const string Yes = "Yes, look";

    public const string No = "Not now";

    /// <summary>"Not now" has two neighbors over the photos that say the same: what a screen reader is told.</summary>
    public const string NoAloud = "Not now, for looking for a newer version";

    /// <summary>Beside the switch while it is off.</summary>
    public const string WhileOff = "NeonSift does not look, and asks nothing of GitHub.";

    /// <summary>When the switch or "Not this version" could not be written down.</summary>
    public const string NotKept = "That could not be saved, so it is as it was.";

    /// <summary>Said beside the switch and in the offer: exactly what crosses the network.</summary>
    public const string WhatIsSent =
        "At most once a day NeonSift asks GitHub, where its releases are published, which version is the newest. " +
        "Nothing about you or your photos is sent; GitHub sees your computer's internet address, as any website does. " +
        "NeonSift tells you when there is a newer version. It downloads and installs nothing.";

    /// <summary>What a look found, in words; null when there is nothing to say.</summary>
    /// <param name="asked">The person pressed "Look now", and is owed an answer whatever it is.</param>
    public static UpdateNotice? For(UpdateFinding finding, string current, bool asked)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var mine = ReleaseVersion.Parse(current)?.ToString() ?? current;
        return finding switch
        {
            UpdateFinding.Newer { Skipped: true } when !asked => null,
            UpdateFinding.Newer newer => new(
                $"NeonSift {newer.Release.Version} is available",
                $"You have version {mine}. NeonSift does not install it for you: the release's page says what is new and has the installer.",
                newer.Release),
            UpdateFinding.Newest when asked => new("This is the newest version", $"You have version {mine}.", null),
            UpdateFinding.CouldNotLook when asked => new(
                "Could not look for a newer version",
                "NeonSift could not find out which version is the newest. If this computer is connected to the internet, look again later.",
                null),
            UpdateFinding.Off when asked => new("Looking for a newer version is turned off", "Turn it on to look.", null),
            _ => null,
        };
    }

    /// <summary>When the app last got an answer, for beside the switch.</summary>
    public static string LastLooked(UpdateChoices choices, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (choices.LastLook is not { } last || last > now)
        {
            return "NeonSift has not looked yet.";
        }

        var ago = now - last;
        return ago < TimeSpan.FromHours(1) ? "Last looked less than an hour ago."
            : ago < TimeSpan.FromHours(2) ? "Last looked an hour ago."
            : ago < TimeSpan.FromDays(1) ? $"Last looked {(int)ago.TotalHours} hours ago."
            : ago < TimeSpan.FromDays(2) ? "Last looked a day ago."
            : $"Last looked {(int)ago.TotalDays} days ago.";
    }
}

/// <summary>What to say about a look.</summary>
/// <param name="Release">The newer release, when that is what there is to say; its page is where "See what is new" goes.</param>
public sealed record UpdateNotice(string Headline, string Detail, Release? Release);
