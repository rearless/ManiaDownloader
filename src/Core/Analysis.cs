using System.Security.Cryptography;

namespace Mania;

public readonly record struct Note(int Time, int Col, int End)
{
    public bool Hold => End > Time;
}
public static class Analyzer
{
    static int Int(string s, int fallback = 0) => int.TryParse(s, out var n) ? n : fallback;
    static double? Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;
    public static Chart? Parse(byte[] bytes, string file, bool owned, bool package)
        => Parse(bytes, file, owned, package, out _, out _, out _);

    internal static Chart? Parse(byte[] bytes, string file, bool owned, bool package, out Note[] objects, out string audio,
        out (string? Title, string? Artist) unicode, List<(double Time, double Beat)>? scrollPoints = null)
    {
        objects = [];
        audio = "";
        unicode = default;
        using var input = new StreamReader(new MemoryStream(bytes));
        if (input.ReadLine()?.Trim().StartsWith("osu file format", StringComparison.OrdinalIgnoreCase) != true)
            return null;
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string V(string k) => meta.GetValueOrDefault(k, "—");
        var notes = new List<Note>();
        var timing = new List<(int time, double beat)>();
        string section = "";
        int keys = 0, sv = 0;
        double velocity = 1;
        while (input.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length < 2 || line.StartsWith("//"))
                continue;
            if (line[0] == '[')
            {
                section = line;
                if (section == "[HitObjects]")
                {
                    if (Int(V("Mode")) != 3)
                        return null;
                    keys = (int)Math.Round(Num(V("CircleSize")) ?? 0);
                    if (keys < 1 || keys > 18)
                        return null;
                }
                continue;
            }
            if (section == "[HitObjects]")
            {
                var v = line.Split(',');
                if (v.Length < 5)
                    continue;
                int type = Int(v[3]), x = Int(v[0], -1), t = Int(v[2], -1);
                if (x < 0 || x > 512 || t < 0 || t > 86400000 || (type & 129) == 0)
                    continue;
                int end = (type & 128) != 0 && v.Length >= 6 ? Int(v[5].Split(':')[0]) : t;
                notes.Add(new(t, Math.Min(keys - 1, x * keys / 512), Math.Clamp(end, t, 86400000)));
                if (notes.Count > 300000)
                    return null;
            }
            else if (section == "[TimingPoints]")
            {
                var v = line.Split(',');
                if (v.Length < 2 || Num(v[1]) is not double b)
                    continue;
                if (scrollPoints != null && (b < 0 || b is >= 1 and <= 60000) &&
                    Num(v[0]) is double at && Math.Abs(at) <= 86400000)
                    scrollPoints.Add((at, b));
                if (b > 0 && b >= 1 && b <= 60000)
                {
                    timing.Add(((int)(Num(v[0]) ?? 0), b));
                    velocity = 1;
                }
                else if (b < 0)
                {
                    double next = Math.Clamp(-100 / b, .1, 10);
                    if (Math.Abs(next - velocity) > .08)
                        sv++;
                    velocity = next;
                }
            }
            else if (section is "[Metadata]" or "[General]" or "[Difficulty]")
            {
                int idx = line.IndexOf(':');
                if (idx > 0)
                    meta[line[..idx].Trim()] = line[(idx + 1)..].Trim();
            }
        }
        if (notes.Count == 0)
            return null;
        var a = notes.OrderBy(n => n.Time).ToArray();
        objects = a;
        audio = meta.GetValueOrDefault("AudioFilename", "").Trim('"');
        unicode = (meta.GetValueOrDefault("TitleUnicode"), meta.GetValueOrDefault("ArtistUnicode"));
        int last = a.Max(n => n.End);
        double seconds = (last - a[0].Time) / 1000d;
        var bpm = timing.Select((p, i) => (p.beat, duration: Math.Max(0, Math.Min(last, i + 1 < timing.Count ? timing[i + 1].time : last) - Math.Max(a[0].Time, p.time))))
            .GroupBy(p => p.beat).OrderByDescending(g => g.Sum(x => (long)x.duration)).Select(g => (double?)(60000 / g.Key)).FirstOrDefault();
        var (stats, tags) = Describe(a, keys, seconds, sv);
        return new Chart
        {
            Id = Math.Max(0, Int(V("BeatmapID"))),
            Set = Math.Max(0, Int(V("BeatmapSetID"))),
            PreviewTime = Int(V("PreviewTime"), -1),
            Title = V("Title"),
            Artist = V("Artist"),
            Diff = V("Version"),
            Mapper = V("Creator"),
            Keys = keys,
            Od = Num(V("OverallDifficulty")),
            Seconds = seconds,
            Ln = 100d * a.Count(n => n.Hold) / a.Length,
            Bpm = bpm,
            Stars = a.Length > 1 ? EstimateStars(a, keys) : null,
            Estimated = true,
            Analysis = stats,
            Tags = tags.Keys.ToArray(),
            Main = tags.Keys.FirstOrDefault(),
            Strength = tags.Where(p => double.IsFinite(p.Value)).ToDictionary(),
            Source = "本地估算",
            Path = file,
            Hash = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            ReplayMd5 = Convert.ToHexStringLower(MD5.HashData(bytes)),
            Owned = owned,
            Available = package && !owned
        };
    }

    static (Stats, Dictionary<string, double>) Describe(Note[] a, int keys, double length, int sv)
    {
        var rows = a.GroupBy(n => n.Time).Select(g => g.ToArray()).ToArray();
        var delta = new List<int>();
        int peak = 0, peak4 = 0, start = 0, start4 = 0;
        for (int i = 0; i < a.Length; i++)
        {
            while (a[i].Time - a[start].Time >= 1000)
                start++;
            while (a[i].Time - a[start4].Time >= 4000)
                start4++;
            peak = Math.Max(peak, i - start + 1);
            peak4 = Math.Max(peak4, i - start4 + 1);
        }
        var ends = new int[keys];
        int reps = 0, overlap = 0;
        for (int j = 0; j < rows.Length; j++)
        {
            var row = rows[j];
            int time = row[0].Time;
            if (j > 0)
            {
                delta.Add(time - rows[j - 1][0].Time);
                reps += row.Count(n => rows[j - 1].Any(m => n.Col == m.Col));
            }
            if (ends.Any(e => e > time))
                overlap += row.Length;
            foreach (var n in row)
                ends[n.Col] = n.End;
        }
        double mean = delta.Count > 0 ? delta.Average() : 0;
        double cv = mean > 0 ? Math.Sqrt(delta.Average(d => Math.Pow(d - mean, 2))) / mean : 0;
        double left = 100d * a.Count(n => n.Col < keys / 2) / a.Length, right = 100d * a.Count(n => n.Col >= (keys + 1) / 2) / a.Length;
        int windows = 0, dense = 0;
        var windowTags = new HashSet<string>();
        var hits = new Dictionary<string, int>();
        void Add(string tag)
        {
            if (windowTags.Add(tag))
                hits[tag] = hits.GetValueOrDefault(tag) + 1;
        }
        // Overlapping 4 s windows, stepped by 2 s. Empty breaks do not count.
        int lo = 0, hi = 0;
        for (int t = a[0].Time; t <= a[^1].Time; t += 2000)
        {
            while (lo < rows.Length && rows[lo][0].Time < t)
                lo++;
            while (hi < rows.Length && rows[hi][0].Time < t + 4000)
                hi++;
            if (hi - lo < 4)
                continue;
            windows++;
            windowTags.Clear();
            int chords = 0, triples = 0, brackets = 0, repeat = 0, fast = 0, veryFast = 0, notes = 0, holds = 0, inverse = 0, shields = 0, releases = 0, anchor = 0;
            var intervals = new List<int>();
            var lanes = new int[keys];
            var held = new int[keys];
            int streak = 0, maxStreak = 0, quads = 0, handJacks = 0;
            int[] laneStreak = new int[keys];
            for (int j = lo; j < hi; j++)
            {
                var row = rows[j];
                int time = row[0].Time;
                notes += row.Length;
                if (keys == 4 && row.Length == 4) quads++;
                if (row.Length >= 2)
                    chords++;
                if (row.Length >= 3)
                    triples++;
                if (row.Any(n => row.Any(m => m.Col == n.Col + 1)))
                    brackets++;
                if (j > lo)
                {
                    int dt = time - rows[j - 1][0].Time;
                    intervals.Add(dt);
                    var prevRow = rows[j - 1];
                    bool jack = dt <= 250 && row.Any(n => prevRow.Any(m => m.Col == n.Col));
                    if (keys == 4)
                    {
                        // Adjacent dense chords can be forced to share columns on
                        // four lanes. Count repeated chords and persistent fingers,
                        // not unavoidable overlap alone, as evidence of a jack.
                        int shared = 0, longest = 0;
                        for (int col = 0; col < 4; col++)
                        {
                            bool same = dt <= 250 && row.Any(n => n.Col == col) && prevRow.Any(n => n.Col == col);
                            laneStreak[col] = same ? laneStreak[col] + 1 : 0;
                            if (same) shared++;
                            longest = Math.Max(longest, laneStreak[col]);
                        }
                        bool repeated = shared >= 2 && row.Length == prevRow.Length && shared == row.Length;
                        if (repeated && row.Length == 3) handJacks++;
                        int forced = Math.Max(0, row.Length + prevRow.Length - 4);
                        jack = repeated || shared > forced || longest >= 3;
                    }
                    if (jack)
                    {
                        repeat++;
                        if (dt <= 125)
                            fast++;
                        if (dt <= 75)
                            veryFast++;
                        streak++;
                        maxStreak = Math.Max(maxStreak, streak);
                    }
                    else
                        streak = 0;
                }
                foreach (var n in row)
                {
                    lanes[n.Col]++;
                    if (held[n.Col] > 0 && time >= held[n.Col] && time - held[n.Col] <= 70)
                    {
                        if (n.Hold)
                            inverse++;
                        else
                            shields++;
                    }
                    if (n.Hold)
                    {
                        holds++;
                        held[n.Col] = n.End;
                        if (n.End - time >= 700)
                            anchor++;
                    }
                    else
                        held[n.Col] = 0;
                }
            }
            for (int j = lo; j < hi; j++)
            foreach (var n in rows[j])
                if (n.Hold && !rows.AsSpan().ContainsTime(n.End))
                    releases++;
            double r = hi - lo, rep = repeat / (r - 1), ch = chords / r, ln = (double)holds / notes;
            double rate = (r - 1) * 1000 / (rows[hi - 1][0].Time - rows[lo][0].Time);
            if (notes >= 36 && intervals.Max() <= 500)
                dense++;
            if (ln >= .4)
                Add("LN");
            if (ln >= .12 && ln < .65)
                Add("Hybrid");
            if (holds >= 3 && releases >= holds * .55)
                Add("Release");
            if (inverse >= 3)
                Add("Inverse");
            if (shields >= 3)
                Add("Shield");
            if (anchor >= 2 && notes - holds >= 5)
                Add("Anchor");
            if (keys == 4 && handJacks / (r - 1) >= .46) Add("Handjack");
            if (rep >= .46 && ch >= .45)
                Add("Chordjack");
            if (rep >= .46 || maxStreak >= 4)
                Add("Jack");
            if (fast / (r - 1) >= .45)
                Add("Speedjack");
            if (veryFast / (r - 1) >= .55 && maxStreak >= 4)
                Add("Vibro");
            bool mini = rep >= .10 && rep < .46 && maxStreak <= 2;
            if (mini && keys != 4) Add("Minijack");
            if (ln < .5 && rep < .46 && rate >= 3)
            {
                if (keys == 4 && quads / r >= .16)
                    Add("Quadstream");
                else if (keys == 4 && triples / r >= .16)
                    Add("Handstream");
                else if (ch >= .63)
                    Add("Chordstream");
                else if (triples / r >= .16)
                    Add("Handstream");
                else if (ch >= .15)
                    Add("Jumpstream");
                else
                    Add("Stream");
            }
            // On 4K the underlying stream takes precedence over isolated short repeats in a tie.
            if (mini && keys == 4) Add("Minijack");
            if (brackets / r >= .35 && keys >= 6)
                Add("Bracket");
            if (rate >= 10 && rep < .45)
                Add("Speed");
            if (lanes.Max() >= r * .7 && rep > .35 && ch > .2)
                Add("Anchor");
            double avg = intervals.Average();
            // Half/double-time transitions alone are weak evidence for technical patterns.
            int subdivisions = intervals.Select(v => (v + 6) / 12).Distinct().Count();
            if (intervals.Count >= 7 && subdivisions >= 3 && intervals.Max() <= 550 && intervals.Average(v => Math.Abs(v - avg)) > avg * .31)
                Add("Technical");
            if (intervals.Count(v => v is >= 25 and <= 65) >= 3 && intervals.Count(v => v >= 105) >= 3)
                Add("Delay");
        }
        var scores = hits.Where(p => p.Value >= windows * (p.Key == "Technical" ? .25 : .12)).OrderByDescending(p => p.Value)
            .ToDictionary(p => p.Key, p => 100d * p.Value / windows);
        if (length >= 100 && dense >= windows * .45 && windows > 0)
            scores["Stamina"] = 100d * dense / windows;
        scores = scores.OrderByDescending(p => p.Value).ToDictionary();
        if (sv >= Math.Max(4, length * .04))
            scores["SV"] = double.NaN;
        if (scores.Count >= 4 && scores.Values.Where(double.IsFinite).DefaultIfEmpty().Max() < 62)
            scores["Mixed"] = double.NaN;
        var stats = new Stats(a.Length, a.Length / Math.Max(1, length), peak, 100d * reps / a.Length, 100d * overlap / a.Length, left, right, mean, 100d * rows.Count(g => g.Length > 1) / rows.Length, cv, windows, peak4 / 4d);
        return (stats, scores);
    }
    static bool ContainsTime(this Span<Note[]> rows, int time)
    {
        int i = 0, j = rows.Length;
        while (i < j)
        {
            int m = (i + j) / 2;
            if (rows[m][0].Time < time - 25)
                i = m + 1;
            else
                j = m;
        }
        return i < rows.Length && rows[i][0].Time <= time + 25;
    }

    // Local approximation of lazer's no-mod strain model. Never displayed as online stars.
    static double EstimateStars(Note[] a, int keys)
    {
        var peaks = new List<double>();
        var strain = new double[keys];
        var prev = new Note?[keys];
        double overall = 1, hardest = 0, peak = 0;
        int boundary = (a[1].Time + 399) / 400 * 400;
        for (int i = 1; i < a.Length; i++)
        {
            var n = a[i];
            int dt = n.Time - a[i - 1].Time;
            while (n.Time > boundary)
            {
                peaks.Add(peak);
                double gap = (boundary - a[i - 1].Time) / 1000d;
                peak = hardest * Math.Pow(.125, gap) + overall * Math.Pow(.30, gap);
                boundary += 400;
            }
            bool over = false, inside = false;
            int near = int.MaxValue;
            foreach (var item in prev)
            if (item is Note p)
            {
                if (n.Time > p.Time + 1)
                {
                    inside |= p.End > n.End + 1;
                    over |= p.End > n.Time + 1 && n.End > p.End + 1;
                }
                near = Math.Min(near, Math.Abs(n.End - p.End));
            }
            double hold = inside ? 1.25 : 1;
            int col = n.Col;
            strain[col] = strain[col] * Math.Pow(.125, (n.Time - (prev[col]?.Time ?? 0)) / 1000d) + 2 * hold;
            hardest = dt <= 1 ? Math.Max(hardest, strain[col]) : strain[col];
            overall = overall * Math.Pow(.30, dt / 1000d) + hold * (1 + (over ? 1 / (1 + Math.Exp(.27 * (30 - near))) : 0));
            peak = Math.Max(peak, hardest + overall);
            prev[col] = n;
        }
        peaks.Add(peak);
        return .018 * peaks.OrderDescending().Take(300).Select((p, i) => p * Math.Pow(.9, i)).Sum();
    }
}

