namespace NeonSift.WindowsApp.Services;

/// <summary>Where the app finds its engine and keeps its data.</summary>
internal static class AppPaths
{
    /// <summary>The engine ships in a folder of its own beside the app: both carry native libraries, some with the same names.</summary>
    public static string EnginePath { get; } = FindEngine();

    private static string FindEngine()
    {
        var shipped = Path.Combine(AppContext.BaseDirectory, "engine", "NeonSift.Engine.exe");
#if DEBUG
        // A debug build run from the repository: the engine as built beside it, under
        // artifacts/bin/NeonSift.Engine/debug. Never in a release build, which runs only
        // the engine it was shipped with.
        var built = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "NeonSift.Engine", "debug", "NeonSift.Engine.exe"));
        if (!File.Exists(shipped) && File.Exists(built))
        {
            return built;
        }
#endif
        return shipped;
    }

    /// <summary>
    /// Engine settings a debug build run from the repository adds: the repository's
    /// <c>models</c> folder (too large for Git, so it is not beside the app), as the Aspire
    /// AppHost does. Only when nothing else says where the model is: no
    /// <c>Engine:ModelsDirectory</c> and no <c>models</c> in the data folder. Empty in a
    /// release build, which reads the model only from where it was installed.
    /// </summary>
    public static IReadOnlyDictionary<string, string> DevelopmentSettings => FindDevelopmentSettings();

    private static Dictionary<string, string> FindDevelopmentSettings()
    {
        var settings = new Dictionary<string, string>();
#if DEBUG
        // artifacts/bin/<project>/<build> is four folders below the repository.
        var models = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "models"));
        if (Environment.GetEnvironmentVariable("Engine__ModelsDirectory") is not { Length: > 0 }
            && !Directory.Exists(Path.Combine(DataDirectory, "models"))
            && Directory.Exists(models))
        {
            settings["Engine:ModelsDirectory"] = models;
        }
#endif
        return settings;
    }

    /// <summary>
    /// The engine's data folder. The same rule as the engine's own (<c>Engine:DataDirectory</c>,
    /// else NeonSift under the local application data), read here too because the app keeps
    /// the engine's log there and claims the folder for itself.
    /// </summary>
    public static string DataDirectory { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("Engine__DataDirectory") is { Length: > 0 } configured
            ? Environment.ExpandEnvironmentVariables(configured)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeonSift"));
}
