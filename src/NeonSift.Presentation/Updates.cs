using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace NeonSift.Presentation;

/// <summary>
/// A version as a release names it: numbers with dots, with or without a "v" before them.
/// <c>v0.2</c> and <c>0.2.0</c> are the same version.
/// </summary>
/// <param name="Parts">The numbers, without the zeros at the end.</param>
/// <param name="IsPreRelease">Something follows the numbers after a hyphen: <c>0.3-rc1</c>.</param>
public sealed record ReleaseVersion(IReadOnlyList<int> Parts, bool IsPreRelease) : IComparable<ReleaseVersion>
{
    private const int MostParts = 4;

    /// <summary>The version a text names, or null when it names none.</summary>
    public static ReleaseVersion? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var rest = text.AsSpan().Trim();
        if (rest[0] is 'v' or 'V')
        {
            rest = rest[1..];
        }

        // "+abc" is about the build, not the version; "-rc1" makes it a version before the one named.
        var build = rest.IndexOf('+');
        rest = build < 0 ? rest : rest[..build];
        var hyphen = rest.IndexOf('-');
        var numbers = hyphen < 0 ? rest : rest[..hyphen];
        if (hyphen == rest.Length - 1)
        {
            return null;
        }

        var parts = new List<int>(MostParts);
        foreach (var range in numbers.Split('.'))
        {
            var part = numbers[range];
            if (parts.Count == MostParts || part.IsEmpty || part.ContainsAnyExceptInRange('0', '9') ||
                !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return null;
            }

            parts.Add(number);
        }

        while (parts.Count > 1 && parts[^1] == 0)
        {
            parts.RemoveAt(parts.Count - 1);
        }

        return new ReleaseVersion(parts, hyphen >= 0);
    }

    /// <summary>By the numbers; of two with the same numbers, a pre-release comes first.</summary>
    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        for (var i = 0; i < Math.Max(Parts.Count, other.Parts.Count); i++)
        {
            var difference = Part(Parts, i).CompareTo(Part(other.Parts, i));
            if (difference != 0)
            {
                return difference;
            }
        }

        return other.IsPreRelease.CompareTo(IsPreRelease);

        static int Part(IReadOnlyList<int> parts, int index) => index < parts.Count ? parts[index] : 0;
    }

    public bool Equals(ReleaseVersion? other) => other is not null && CompareTo(other) == 0;

    public override int GetHashCode() => HashCode.Combine(string.Join('.', Parts), IsPreRelease);

    /// <summary>"0.2", "1.4.1": as a person would say it, always with two numbers.</summary>
    public override string ToString() =>
        (Parts.Count == 1 ? $"{Parts[0]}.0" : string.Join('.', Parts)) + (IsPreRelease ? " (pre-release)" : "");
}

/// <summary>A release the feed names.</summary>
/// <param name="Page">Where a person reads about it and gets it. Always a page of this project's releases.</param>
public sealed record Release(ReleaseVersion Version, Uri Page);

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
                ReleaseVersion.Parse(Text(release, "tag_name")) is not { IsPreRelease: false } version ||
                Text(release, "html_url") is not { } page || !page.StartsWith(Pages, StringComparison.Ordinal) ||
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

        static string? Text(JsonElement release, string name) =>
            release.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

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
            var skipped = root.TryGetProperty(SkippedName, out var skip) && skip.ValueKind == JsonValueKind.String ? skip.GetString() : null;
            return new(enabled, lastLook, skipped);
        }
        catch (JsonException)
        {
            return new();
        }
    }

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

    /// <exception cref="IOException">They could not be kept.</exception>
    void Write(UpdateChoices choices);
}

/// <summary>
/// The choices as a small file of their own in the app's data folder, so that no other setting
/// is written over. Written whole or not at all.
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

    public void Write(UpdateChoices choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        lock (_gate)
        {
            Directory.CreateDirectory(dataDirectory);
            var temporary = Path + ".new";
            File.WriteAllBytes(temporary, choices.ToJson());
            File.Move(temporary, Path, overwrite: true);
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

        Remember(choices with { LastLook = now });
        return release is not null && release.Version.CompareTo(mine) > 0
            ? new UpdateFinding.Newer(release, IsSkipped(choices, release.Version))
            : new UpdateFinding.Newest();
    }

    /// <summary>The person's answer to "may NeonSift look?", from the offer or the switch.</summary>
    /// <exception cref="IOException">It could not be kept.</exception>
    public void SetEnabled(bool enabled) => store.Write(store.Read() with { Enabled = enabled });

    /// <summary>"Not this version": the app does not mention it by itself again.</summary>
    /// <exception cref="IOException">It could not be kept.</exception>
    public void Skip(ReleaseVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        store.Write(store.Read() with { Skipped = string.Join('.', version.Parts) });
    }

    private static bool IsSkipped(UpdateChoices choices, ReleaseVersion version) =>
        ReleaseVersion.Parse(choices.Skipped) is { } skipped && skipped.Equals(version);

    // A draft or a pre-release as the newest is an answer, and means there is nothing to offer;
    // anything else that could not be read is not.
    private static bool NamesNoRelease(string? answer)
    {
        try
        {
            using var document = JsonDocument.Parse(answer ?? "");
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("tag_name", out var tag) &&
                tag.ValueKind == JsonValueKind.String && ReleaseVersion.Parse(tag.GetString()) is not null &&
                ((root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) ||
                 (root.TryGetProperty("prerelease", out var early) && early.ValueKind == JsonValueKind.True) ||
                 ReleaseVersion.Parse(tag.GetString())!.IsPreRelease);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // The look happened whether or not it can be written down; next time it is simply due again.
    private void Remember(UpdateChoices choices)
    {
        try
        {
            store.Write(choices);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogNotRemembered(ex);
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
                "GitHub did not answer. Check the internet connection and look again later.",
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
