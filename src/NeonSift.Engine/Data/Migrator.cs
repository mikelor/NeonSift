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
    /// <summary>
    /// The first line of a script that builds again a table others refer to. SQLite would
    /// treat dropping the old one as deleting its rows, so foreign keys are not enforced while
    /// the script runs, and every reference is checked before it is committed.
    /// </summary>
    public const string ForeignKeysOff = "-- foreign-keys: off";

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
            // The pragma does nothing inside a transaction, so it goes around it.
            var rebuilds = migration.Sql.StartsWith(ForeignKeysOff, StringComparison.Ordinal);
            if (rebuilds)
            {
                Run(connection, "PRAGMA foreign_keys = OFF;");
            }

            try
            {
                ApplyOne(connection, migration, checkReferences: rebuilds);
            }
            finally
            {
                if (rebuilds)
                {
                    Run(connection, "PRAGMA foreign_keys = ON;");
                }
            }

            applied++;
        }

        return applied;
    }

    private static void ApplyOne(SqliteConnection connection, Migration migration, bool checkReferences)
    {
        using var transaction = connection.BeginTransaction();

        // Looked at before as well as after, so that damage that was already there is not
        // blamed on the migration, and the person is told what they can do about it.
        if (checkReferences && FindBrokenReference(connection, transaction) is { } damage)
        {
            throw new InvalidOperationException(
                $"The catalog is damaged and cannot be upgraded: {damage}. It has not been changed, and neither have your photos. " +
                $"To start with a new catalog, close NeonSift, move the files whose names begin with {Path.GetFileName(connection.DataSource)} out of {Path.GetDirectoryName(connection.DataSource)}, and add your folders again.");
        }

        using (var script = connection.CreateCommand())
        {
            script.Transaction = transaction;
            script.CommandText = migration.Sql;
            script.ExecuteNonQuery();
        }

        if (checkReferences && FindBrokenReference(connection, transaction) is { } broken)
        {
            throw new InvalidOperationException($"Migration '{migration.Name}' would break the catalog: {broken}. The catalog has not been changed.");
        }

        using (var version = connection.CreateCommand())
        {
            // PRAGMA does not take parameters; the number is an int we generated.
            version.Transaction = transaction;
            version.CommandText = string.Create(CultureInfo.InvariantCulture, $"PRAGMA user_version = {migration.Number};");
            version.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>The first kind of row that refers to one that is not there, with how many there are; null when all is well.</summary>
    private static string? FindBrokenReference(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = """SELECT "table", "parent", COUNT(*) FROM pragma_foreign_key_check GROUP BY 1, 2 LIMIT 1;""";
        using var broken = check.ExecuteReader();
        return broken.Read()
            ? string.Create(CultureInfo.InvariantCulture, $"rows in {broken.GetString(0)} that refer to {broken.GetString(1)} rows that do not exist ({broken.GetInt64(2)})")
            : null;
    }

    private static void Run(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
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
