using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Data;

/// <summary>One numbered schema change. Numbers start at 1 and have no gaps.</summary>
internal sealed record Migration(int Number, string Name, string Sql);

/// <summary>The database was written by a newer NeonSift than this one.</summary>
internal sealed class CatalogVersionException(int databaseVersion, int supportedVersion)
    : Exception($"The catalog is at schema version {databaseVersion}, but this build of NeonSift only understands " +
                $"up to version {supportedVersion}. Update NeonSift; the catalog has not been changed.")
{
    public int DatabaseVersion { get; } = databaseVersion;

    public int SupportedVersion { get; } = supportedVersion;
}

/// <summary>
/// Applies numbered SQL scripts and records progress in <c>PRAGMA user_version</c>.
/// Each script runs in its own transaction together with the version bump, so a failed
/// migration leaves the database at the previous version.
/// </summary>
internal static class Migrator
{
    private const string ResourcePrefix = "NeonSift.Engine.Data.Migrations.";

    /// <summary>The migrations embedded in this assembly, in order.</summary>
    public static IReadOnlyList<Migration> Embedded { get; } = LoadEmbedded();

    public static int GetVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Brings the database up to the last migration in <paramref name="migrations"/>.</summary>
    /// <returns>The number of migrations applied.</returns>
    public static int Apply(SqliteConnection connection, IReadOnlyList<Migration> migrations)
    {
        for (var i = 0; i < migrations.Count; i++)
        {
            if (migrations[i].Number != i + 1)
            {
                throw new InvalidOperationException(
                    $"Migration '{migrations[i].Name}' is numbered {migrations[i].Number} but should be {i + 1}.");
            }
        }

        var current = GetVersion(connection);
        if (current > migrations.Count)
        {
            throw new CatalogVersionException(current, migrations.Count);
        }

        var applied = 0;
        foreach (var migration in migrations.Skip(current))
        {
            using var transaction = connection.BeginTransaction();

            using (var script = connection.CreateCommand())
            {
                script.Transaction = transaction;
                script.CommandText = migration.Sql;
                script.ExecuteNonQuery();
            }

            using (var version = connection.CreateCommand())
            {
                // PRAGMA does not take parameters; the number is an int we generated.
                version.Transaction = transaction;
                version.CommandText = string.Create(CultureInfo.InvariantCulture, $"PRAGMA user_version = {migration.Number};");
                version.ExecuteNonQuery();
            }

            transaction.Commit();
            applied++;
        }

        return applied;
    }

    private static Migration[] LoadEmbedded()
    {
        var assembly = typeof(Migrator).Assembly;
        var migrations = new List<Migration>();

        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            // "NeonSift.Engine.Data.Migrations.001_initial.sql" -> number 1, name "001_initial".
            var name = resource[ResourcePrefix.Length..^".sql".Length];
            var number = int.Parse(name.AsSpan(0, name.IndexOf('_', StringComparison.Ordinal)), CultureInfo.InvariantCulture);

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            migrations.Add(new Migration(number, name, reader.ReadToEnd()));
        }

        return [.. migrations.OrderBy(m => m.Number)];
    }
}
