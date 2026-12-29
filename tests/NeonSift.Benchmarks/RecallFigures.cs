namespace NeonSift.Benchmarks;

/// <summary>
/// The arithmetic behind the figures <c>measure-recall</c> reports (design 5.2), apart from
/// the model and the photos so that it can be tested: <c>NeonSift.Engine.Tests</c> compiles
/// this file too.
/// </summary>
internal static class RecallFigures
{
    /// <summary>One search for a description written for one photo.</summary>
    /// <param name="Rank">Where that photo came, from 1.</param>
    /// <param name="Score">What it scored.</param>
    /// <param name="Kept">How many photos scored at least the lowest score kept.</param>
    internal readonly record struct Search(int Rank, float Score, int Kept);

    /// <summary>One search for a description that fits several photos, at one lowest score.</summary>
    /// <param name="RightKept">Share of the right photos that are kept.</param>
    /// <param name="KeptRight">Share of the kept photos that are right; 0 when none is kept.</param>
    internal readonly record struct Cut(double RightKept, double KeptRight, int Kept);

    /// <param name="results">Every photo, best first.</param>
    public static Search ForOne(IReadOnlyList<(long Photo, float Score)> results, long wanted, float lowest)
    {
        for (var i = 0; i < results.Count; i++)
        {
            if (results[i].Photo == wanted)
            {
                return new Search(i + 1, results[i].Score, results.Count(result => result.Score >= lowest));
            }
        }

        throw new ArgumentException("The photo is not among the results.", nameof(wanted));
    }

    /// <summary>The share of searches that have their photo among the first <paramref name="depth"/> and scoring at least <paramref name="lowest"/>.</summary>
    public static double Recall(IReadOnlyCollection<Search> searches, int depth, float lowest = float.NegativeInfinity) =>
        (double)searches.Count(search => search.Rank <= depth && search.Score >= lowest) / searches.Count;

    /// <summary>Of the right photos that could be among the first <paramref name="depth"/>, the share that are.</summary>
    public static double FirstOnes(IReadOnlyList<(long Photo, float Score)> results, IReadOnlySet<long> right, int depth) =>
        (double)results.Take(depth).Count(result => right.Contains(result.Photo)) / Math.Min(depth, right.Count);

    public static Cut At(IReadOnlyList<(long Photo, float Score)> results, IReadOnlySet<long> right, float lowest)
    {
        var kept = results.Where(result => result.Score >= lowest).ToList();
        var found = kept.Count(result => right.Contains(result.Photo));
        return new Cut((double)found / right.Count, kept.Count == 0 ? 0 : (double)found / kept.Count, kept.Count);
    }

    /// <summary>The value below which this share of the values lies.</summary>
    public static T Percentile<T>(IEnumerable<T> values, double share)
    {
        var sorted = values.Order().ToList();
        return sorted[(int)(share * (sorted.Count - 1))];
    }
}
