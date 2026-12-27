namespace Mania;

internal readonly record struct Strike(int Time, int Lane, int? Error);
internal readonly record struct EventNote(Note Note, int? Press, int? Release);
internal sealed class ReplayTimeline
{
    internal Chart Chart { get; }
    internal Osr? Recording { get; }
    internal string Player => Recording?.Header.Player ?? "Auto";
    internal double Rate => Recording?.Rate ?? 1;
    internal double Start { get; }
    internal double Duration { get; }
    internal EventNote[] Notes { get; }
    internal KeyState[] Frames { get; }
    internal Strike[] Strikes { get; }
    readonly int[] lastEnd;
    readonly List<(double Time, double Distance, double Speed)> scroll = [];
    internal int[] Density { get; } = new int[120];

    internal ReplayTimeline(ReplaySource source, Osr? recording)
    {
        Chart = source.Chart;
        Recording = recording;
        // Integrate BPM and inherited velocity over the chart clock. A red line resets the multiplier.
        double baseSpeed = 1;
        foreach (var (time, beat) in source.Timing.OrderBy(p => p.Time))
        {
            double speed;
            if (beat > 0) speed = baseSpeed = 60000 / beat / (Chart.Bpm ?? 120);
            else speed = baseSpeed * Math.Clamp(-100 / beat, .01, 10);
            scroll.Add((time, Distance(time), speed));
        }
        if (Chart.Keys is < 1 or > 16) throw new InvalidDataException("回放仅支持 1K 至 16K 的原生 mania 谱面");
        if (recording != null && !recording.Header.Md5.Equals(Chart.ReplayMd5, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("谱面与回放不匹配");
        var order = recording?.Columns(Chart.Keys);
        var notes = order == null ? source.Notes : source.Notes.Select(n => n with { Col = order[n.Col] }).ToArray();
        Start = notes[0].Time - 1400 * Rate;
        Duration = (notes.Max(n => n.End) - Start) / Rate + 1800;
        Frames = recording?.Frames ?? Auto(notes, Chart.Keys);
        if (Frames.Any(f => f.Mask >= 1 << Chart.Keys))
            throw new InvalidDataException("回放按键超出谱面列数，暂不支持这种改键模式");

        // Pair key down/up transitions once. Seeking and exporting need no mutable playback state.
        var lanes = Enumerable.Range(0, Chart.Keys).Select(_ => new Queue<(int Down, int? Up)>()).ToArray();
        int[] down = new int[Chart.Keys];
        int last = 0;
        foreach (var f in Frames)
        {
            int changes = last ^ f.Mask;
            for (int lane = 0; lane < lanes.Length; lane++)
            {
                int bit = 1 << lane;
                if ((changes & bit) == 0) continue;
                if ((f.Mask & bit) != 0) down[lane] = f.Time;
                else lanes[lane].Enqueue((down[lane], f.Time));
            }
            last = f.Mask;
        }
        for (int lane = 0; lane < lanes.Length; lane++)
            if ((last & (1 << lane)) != 0) lanes[lane].Enqueue((down[lane], null));

        // Estimate key-down timing only. All reported scores and judgement counts come from the replay.
        double scale = recording?.Mods.Contains("HR") == true ? 1 / 1.4 : recording?.Mods.Contains("EZ") == true ? 1.4 : 1;
        double window = (151 - 3 * Math.Clamp(Chart.Od ?? 5, 0, 10)) * scale * Rate;
        List<Strike> hits = [];
        Notes = new EventNote[notes.Length];
        lastEnd = new int[notes.Length];
        for (int i = 0; i < notes.Length; i++)
        {
            var n = notes[i];
            lastEnd[i] = Math.Max(i > 0 ? lastEnd[i - 1] : 0, n.End);
            var lane = lanes[n.Col];
            while (lane.TryPeek(out var early) && early.Down < n.Time - window) lane.Dequeue();
            if (lane.TryPeek(out var key) && key.Down <= n.Time + window)
            {
                lane.Dequeue();
                Notes[i] = new(n, key.Down, key.Up);
                hits.Add(new(key.Down, n.Col, (int)Math.Round((key.Down - n.Time) / Rate)));
            }
            else
            {
                Notes[i] = new(n, null, null);
                hits.Add(new((int)(n.Time + window), n.Col, null));
            }
            Density[Math.Clamp((int)((n.Time - Start) / Rate / Duration * Density.Length), 0, Density.Length - 1)]++;
        }
        Strikes = hits.OrderBy(s => s.Time).ToArray();
    }

    static KeyState[] Auto(Note[] notes, int keys)
    {
        var changes = new List<(int Time, int Lane, bool Down)>(notes.Length * 2);
        var next = Enumerable.Repeat(int.MaxValue, keys).ToArray();
        foreach (var n in notes.Reverse())
        {
            int up = Math.Min(n.Hold ? n.End : n.Time + 52, next[n.Col] - 1);
            changes.Add((n.Time, n.Col, true));
            changes.Add((Math.Max(n.Time + 1, up), n.Col, false));
            next[n.Col] = n.Time;
        }
        int mask = 0;
        return changes.OrderBy(c => c.Time).ThenBy(c => c.Down)
            .Select(c => new KeyState(c.Time, mask = c.Down ? mask | (1 << c.Lane) : mask & ~(1 << c.Lane))).ToArray();
    }

    static int After<T>(T[] array, double time, Func<T, int> value)
    {
        int lo = 0, hi = array.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (value(array[mid]) <= time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
    internal int FirstVisible(double time) => After(lastEnd, time, t => t);
    internal double Distance(double time)
    {
        int lo = 0, hi = scroll.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (scroll[mid].Time <= time) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) return time;
        var segment = scroll[lo - 1];
        return segment.Distance + (time - segment.Time) * segment.Speed;
    }
    internal int HitCount(double time) => After(Strikes, time, s => s.Time);
    internal int KeysAt(double time)
    {
        int i = After(Frames, time, f => f.Time);
        return i > 0 ? Frames[i - 1].Mask : 0;
    }
    internal static string Clock(double ms) => $"{(int)(ms / 60000):00}:{(int)(ms / 1000) % 60:00}";
}
