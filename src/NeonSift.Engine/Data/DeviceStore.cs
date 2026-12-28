using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Data;

/// <summary>A row of <c>Devices</c>, without the token hash.</summary>
internal sealed record DeviceRecord(long DeviceId, string Name, DateTimeOffset PairedUtc, DateTimeOffset? LastSeenUtc, DateTimeOffset? RevokedUtc);

/// <summary>SQL for the <c>Devices</c> table.</summary>
internal static class DeviceStore
{
    private const string Columns = "DeviceId, Name, PairedUtc, LastSeenUtc, RevokedUtc";

    public static long Insert(SqliteConnection connection, SqliteTransaction transaction, string name, byte[] tokenHash, DateTimeOffset now)
    {
        using var command = connection.Command(
            "INSERT INTO Devices (Name, TokenHash, PairedUtc) VALUES (@name, @hash, @paired) RETURNING DeviceId;", transaction);
        return (long)command.With("@name", name).With("@hash", tokenHash).With("@paired", now.ToDbText()).ExecuteScalar()!;
    }

    /// <summary>The device a token belongs to, revoked or not; null when the token is nobody's.</summary>
    public static DeviceRecord? FindByTokenHash(SqliteConnection connection, byte[] tokenHash)
    {
        using var command = connection.Command($"SELECT {Columns} FROM Devices WHERE TokenHash = @hash;");
        using var reader = command.With("@hash", tokenHash).ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    public static DeviceRecord? Get(SqliteConnection connection, long deviceId)
    {
        using var command = connection.Command($"SELECT {Columns} FROM Devices WHERE DeviceId = @id;");
        using var reader = command.With("@id", deviceId).ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    /// <summary>Devices that may still come in, newest first.</summary>
    public static List<DeviceRecord> ListPaired(SqliteConnection connection)
    {
        using var command = connection.Command($"SELECT {Columns} FROM Devices WHERE RevokedUtc IS NULL ORDER BY PairedUtc DESC, DeviceId DESC;");
        using var reader = command.ExecuteReader();
        var devices = new List<DeviceRecord>();
        while (reader.Read())
        {
            devices.Add(Map(reader));
        }

        return devices;
    }

    /// <returns>True when the device was paired until now.</returns>
    public static bool Revoke(SqliteConnection connection, SqliteTransaction transaction, long deviceId, DateTimeOffset now)
    {
        using var command = connection.Command(
            "UPDATE Devices SET RevokedUtc = @now WHERE DeviceId = @id AND RevokedUtc IS NULL;", transaction);
        return command.With("@now", now.ToDbText()).With("@id", deviceId).ExecuteNonQuery() == 1;
    }

    public static void Touch(SqliteConnection connection, SqliteTransaction transaction, long deviceId, DateTimeOffset now)
    {
        using var command = connection.Command("UPDATE Devices SET LastSeenUtc = @now WHERE DeviceId = @id;", transaction);
        command.With("@now", now.ToDbText()).With("@id", deviceId).ExecuteNonQuery();
    }

    private static DeviceRecord Map(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetString(1),
        SqlExtensions.ParseDbTime(reader.GetString(2)),
        reader.GetNullableString(3) is { } seen ? SqlExtensions.ParseDbTime(seen) : null,
        reader.GetNullableString(4) is { } revoked ? SqlExtensions.ParseDbTime(revoked) : null);
}
