namespace Mania;

internal sealed record Practice(int Keys, RangePair Stars, int Count, string Basis, string[] Patterns,
    double Median, string[] WeakTags, HashSet<int> Seen)
{
    public Chart[] Rank(IEnumerable<Chart> candidates, LibraryIndex index, bool excludeOwned = false)
    {
        if (Count == 0) return [];
        return candidates.Where(c => c.Keys == Keys && Stars.Allows(c.Stars) && !Seen.Contains(c.Id))
            .Select(index.Enrich).Where(c => !excludeOwned || !c.Owned)
            .OrderByDescending(c => WeakTags.Any(c.Tags.Contains))
            .ThenBy(c => Math.Abs(c.Stars!.Value - Median)).DistinctBy(c => c.SetKey).Take(12).ToArray();
    }

    public static OsuScore[] Review(IEnumerable<OsuScore> best, IEnumerable<OsuScore> recent) =>
        best.Concat(recent).Where(x => x.Passed && x.Accuracy < .95 && x.Map.Id > 0)
            .OrderBy(x => x.Accuracy).DistinctBy(x => x.Map.Id).ToArray();

    public static Practice Suggest(int keys, OsuScore[] best, OsuScore[] recent, LibraryIndex index)
    {
        // Keep key counts separate. A modded BP only supplies the base chart's star value.
        bool Valid(OsuScore x) => x.Passed && x.Map.Keys == keys && x.Map.Stars > 0 && x.Map.Id > 0;
        var bp = best.Where(Valid).DistinctBy(x => x.Map.Id).ToArray();
        var passed = recent.Where(Valid).Concat(bp).DistinctBy(x => x.Map.Id).ToArray();
        var sample = bp.Length == 0 ? passed : bp;
        var stars = sample.Select(x => x.Map.Stars!.Value).Order().ToArray();
        if (stars.Length == 0) return new(keys, new(), 0, "", [], 0, [], []);
        double median = (stars[(stars.Length - 1) / 2] + stars[stars.Length / 2]) / 2;
        var range = new RangePair(Math.Max(.1, Math.Round(median - .4, 2)), Math.Round(median + .2, 2));
        var weak = passed.Where(x => x.Accuracy != null).Select(x => (c: index.Enrich(x.Map), x.Accuracy))
            .Select(x => (tag: x.c.Main ?? x.c.Tags.FirstOrDefault(), acc: x.Accuracy!.Value))
            .Where(x => x.tag != null).GroupBy(x => x.tag!).Where(g => g.Count() >= 3 && g.Average(x => x.acc) < .95)
            .OrderBy(g => g.Average(x => x.acc)).Take(3).ToArray();
        var names = weak.Select(g => g.Key).ToArray();
        var labels = weak.Select(g => $"{g.Key}  {g.Average(x => x.acc):P1}（{g.Count()} 张）").ToArray();
        var seen = best.Concat(recent).Select(x => x.Map.Id).ToHashSet();
        return new(keys, range, stars.Length, bp.Length > 0 ? "BP" : "近期通过", labels, median, names, seen);
    }
}
