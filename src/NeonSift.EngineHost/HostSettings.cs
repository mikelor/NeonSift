using System.Text.Json;

namespace NeonSift.EngineHost;

/// <summary>
/// What the person has chosen in the app that the engine has to be started with. Kept as a
/// small file in the data folder. One setting so far: whether other devices on the network
/// may reach the library, which is off until asked for (design 6.3).
/// </summary>
/// <remarks>
/// A file that is missing, unreadable or says anything unexpected means off: the closed
/// answer. Nothing here is read by the engine itself; the app reads it and passes
/// <c>Engine:Lan:Enabled</c> when it starts the engine.
/// </remarks>
public sealed class HostSettings(string dataDirectory)
{
    public const string FileName = "app-settings.json";
    private const string LanAccessName = "lanAccess";

    /// <summary>The engine's configuration key for the same thing.</summary>
    public const string LanEnabledKey = "Engine:Lan:Enabled";

    private readonly Lock _gate = new();

    public string Path { get; } = System.IO.Path.Combine(dataDirectory, FileName);

    /// <summary>Whether access from other devices is on.</summary>
    public bool LanAccess
    {
        get
        {
            lock (_gate)
            {
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllBytes(Path));
                    return document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty(LanAccessName, out var value)
                        && value.ValueKind == JsonValueKind.True;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // Not there yet, or not readable: off.
                    return false;
                }
            }
        }
    }

    /// <summary>Records the choice. Written whole or not at all.</summary>
    /// <exception cref="IOException">The data folder cannot be written.</exception>
    public void SetLanAccess(bool on)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(dataDirectory);
            var temporary = Path + ".new";
            using (var file = File.Create(temporary))
            using (var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                json.WriteBoolean(LanAccessName, on);
                json.WriteEndObject();
            }

            File.Move(temporary, Path, overwrite: true);
        }
    }

    /// <summary>What the engine is started with, read at each start.</summary>
    public IReadOnlyDictionary<string, string> ForEngine() =>
        new Dictionary<string, string> { [LanEnabledKey] = LanAccess ? "true" : "false" };
}
