using System.Globalization;
using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Data;

internal static class SqlExtensions
{
    public static SqliteCommand Command(this SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    public static SqliteCommand With(this SqliteCommand command, string name, object? value)
    {
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    public static string? GetNullableString(this SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static long? GetNullableInt64(this SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);

    /// <summary>Timestamps are stored as round-trip UTC text, which sorts and compares as text.</summary>
    public static string ToDbText(this DateTimeOffset value) =>
        value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    public static DateTimeOffset ParseDbTime(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    public static string ToDbText(this Guid value) => value.ToString("D");

    /// <summary>
    /// Every row of a query, by SQLite's own statement: for a pass over a whole index, where
    /// what <see cref="SqliteDataReader"/> does for each row and each number takes several times
    /// as long as SQLite itself. Only for columns that are numbers and not NULL.
    /// <para>
    /// It does not wait and try again when the database is busy, as the reader does: in WAL mode
    /// (<see cref="CatalogDatabase"/>) the writer never holds up a reading that has begun, and beginning
    /// it is left to the reader, which does wait.
    /// </para>
    /// </summary>
    public static void EachRow(this SqliteCommand command, Action<SQLitePCL.sqlite3_stmt> row)
    {
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return;
        }

        // The reader is on the first row already.
        var statement = reader.Handle!;
        int result;
        do
        {
            row(statement);
            result = SQLitePCL.raw.sqlite3_step(statement);
        }
        while (result == SQLitePCL.raw.SQLITE_ROW);

        if (result != SQLitePCL.raw.SQLITE_DONE)
        {
            SqliteException.ThrowExceptionForRC(result, command.Connection!.Handle);
        }
    }
}
