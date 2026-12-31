using System.Text;
using Microsoft.Data.Sqlite;

namespace NeonSift.Engine.Data;

/// <summary>
/// The index of names (migration 011): which photos, tags and albums are called something
/// a person typed. The database keeps it in step by itself; this only asks.
/// </summary>
internal static class NameStore
{
    /// <summary>The fewest characters a word needs to be looked for: the index is of every three characters in a row.</summary>
    internal const int ShortestWord = 3;

    /// <summary>
    /// What was typed, as the index is asked: every word has to be in the name, anywhere in
    /// it and in any order. Each word goes in quotation marks, so nothing typed is read as
    /// the index's own query language. Null when no word is long enough to look for; a
    /// shorter word among longer ones is not looked for.
    /// </summary>
    // A letter with an accent is asked for both as one character and as a letter and a mark:
    // files copied from a Mac carry the second form, and the index holds a name as it is.
    internal static string? Query(string text)
    {
        static string All(IEnumerable<string> words) => string.Join(' ', words.Select(word => "\"" + word.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""));

        var words = Plain(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(word => word.Length >= ShortestWord).ToList();
        if (words.Count == 0)
        {
            return null;
        }

        var composed = All(words.Select(word => word.Normalize(NormalizationForm.FormC)));
        var decomposed = All(words.Select(word => word.Normalize(NormalizationForm.FormD)));
        return composed == decomposed ? composed : $"({composed}) OR ({decomposed})";
    }

    /// <summary>What was typed with a space for every control character: the index reads a query up to the first NUL, and no name has one.</summary>
    private static string Plain(string text) => text.Any(char.IsControl) ? string.Concat(text.Select(letter => char.IsControl(letter) ? ' ' : letter)) : text;

    /// <summary>
    /// The files called exactly what was typed, with or without their extension, newest first,
    /// at most <paramref name="most"/>. Asked apart from <see cref="Photos"/>, which stops at
    /// the newest: a file called "Lisbon.jpg" is older than the thousands in a folder "Lisbon"
    /// added after it, and it is the one a person who types its name means.
    /// </summary>
    // The index is asked for the name followed by a dot (and the name itself when it has a
    // dot), which the files of a folder of that name do not hold; the rest is compared here.
    public static List<long> Exactly(SqliteConnection connection, string text, int most)
    {
        var found = new List<long>();
        var typed = Plain(text).Trim();
        if (typed.Length + 1 < ShortestWord || typed.Length == 0)
        {
            return found;
        }

        var phrases = new List<string> { typed + "." };
        if (typed.Contains('.', StringComparison.Ordinal) && typed.Length >= ShortestWord)
        {
            phrases.Add(typed);
        }

        var asked = phrases
            .SelectMany(phrase => new[] { phrase.Normalize(NormalizationForm.FormC), phrase.Normalize(NormalizationForm.FormD) }).Distinct(StringComparer.Ordinal)
            .Select(phrase => "\"" + phrase.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"");
        using var command = connection.Command("SELECT rowid, Path FROM PhotoNames WHERE PhotoNames MATCH @query ORDER BY rowid DESC LIMIT @most;");
        using var reader = command.With("@query", $"Path : ({string.Join(" OR ", asked)})").With("@most", most).ExecuteReader();
        var composed = typed.Normalize(NormalizationForm.FormC);
        while (reader.Read())
        {
            var name = FileName(reader.GetString(1)).ToString().Normalize(NormalizationForm.FormC);
            var dot = name.LastIndexOf('.');
            if (name.Equals(composed, StringComparison.OrdinalIgnoreCase) || (dot > 0 && name.AsSpan(0, dot).Equals(composed, StringComparison.OrdinalIgnoreCase)))
            {
                found.Add(reader.GetInt64(0));
            }
        }

        return found;
    }

    /// <summary>
    /// The photos whose path, camera or lens holds every word, each with its path, at most
    /// <paramref name="most"/>: the ones added last, when there are more.
    /// </summary>
    // Not by the index's own rank. Every match holds the words, so the rank says little more
    // than which name is shortest, and working it out reads every match: 115 ms for a word
    // that is in every path of 100,000, against 2 ms for the newest 2,000 (measure-names).
    public static List<(long AssetId, string Path)> Photos(SqliteConnection connection, string text, int most)
    {
        var found = new List<(long, string)>();
        if (Query(text) is not { } query)
        {
            return found;
        }

        using var command = connection.Command("SELECT rowid, Path FROM PhotoNames WHERE PhotoNames MATCH @query ORDER BY rowid DESC LIMIT @most;");
        using var reader = command.With("@query", query).With("@most", most).ExecuteReader();
        while (reader.Read())
        {
            found.Add((reader.GetInt64(0), reader.GetString(1)));
        }

        return found;
    }

    /// <summary>Every photo whose path, camera or lens holds every word, however many: for when filters let few of them through.</summary>
    public static List<long> Every(SqliteConnection connection, string text)
    {
        var found = new List<long>();
        if (Query(text) is not { } query)
        {
            return found;
        }

        using var command = connection.Command("SELECT rowid FROM PhotoNames WHERE PhotoNames MATCH @query;");
        using var reader = command.With("@query", query).ExecuteReader();
        while (reader.Read())
        {
            found.Add(reader.GetInt64(0));
        }

        return found;
    }

    /// <summary>The name of the file at a path as the catalog holds it, with its extension.</summary>
    internal static ReadOnlySpan<char> FileName(string path) => path.AsSpan(path.AsSpan().LastIndexOfAny('\\', '/') + 1);

    /// <summary>The tags and albums whose name holds every word: all of them.</summary>
    // No limit: which of them have a photo within the filters is found after this, and the
    // one tag that has would be the one left out. A person's tags and albums are hundreds.
    public static (List<long> Tags, List<long> Albums) Labels(SqliteConnection connection, string text)
    {
        var (tags, albums) = (new List<long>(), new List<long>());
        if (Query(text) is not { } query)
        {
            return (tags, albums);
        }

        using var command = connection.Command("SELECT rowid FROM LabelNames WHERE LabelNames MATCH @query;");
        using var reader = command.With("@query", query).ExecuteReader();
        while (reader.Read())
        {
            var row = reader.GetInt64(0);
            (row % 2 == 0 ? tags : albums).Add(row / 2);
        }

        return (tags, albums);
    }
}
