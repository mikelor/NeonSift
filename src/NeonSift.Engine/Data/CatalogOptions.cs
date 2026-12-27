namespace NeonSift.Engine.Data;

/// <summary>Where the engine keeps its own data. Never inside a watched photo folder.</summary>
internal sealed record CatalogOptions(string DataDirectory)
{
    public const string DataDirectoryKey = "Engine:DataDirectory";

    public string DatabasePath => Path.Combine(DataDirectory, "catalog.db");

    public static CatalogOptions FromConfiguration(IConfiguration configuration)
    {
        var configured = configuration[DataDirectoryKey];
        var directory = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NeonSift")
            : Environment.ExpandEnvironmentVariables(configured);

        return new CatalogOptions(Path.GetFullPath(directory));
    }
}
