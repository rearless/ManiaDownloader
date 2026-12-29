namespace Mania;

// Timing and score formulas follow mania-replay-renderer (MIT, see docs/licenses).
// All deadlines are in chart milliseconds. Only the displayed offset uses wall time.
internal enum ReplayRules { Stable, ScoreV2, Lazer }

internal readonly record struct Judgement(int Time, int Lane, int Grade, int? Error, bool Tail);
internal readonly record struct LiveScore(int Score, int Combo, int Best, double Accuracy, double Health,
    int Max, int Great, int Good, int Ok, int Meh, int Miss, int Judged)
{
    internal int[] Counts => [Max, Great, Good, Ok, Meh, Miss];
    internal static LiveScore Empty => new(0, 0, 0, 1, 1, 0, 0, 0, 0, 0, 0, 0);

    internal double AccuracyFor(ReplayAccuracy mode)
    {
        if (mode == ReplayAccuracy.Auto) return Accuracy;
        if (Judged == 0) return 1;
        double perfect = mode == ReplayAccuracy.Stable ? 300 : 305;
        return (perfect * Max + 300d * Great + 200d * Good + 100d * Ok + 50d * Meh) / (perfect * Judged);
    }
}

internal sealed class ReplayJudge
{
    readonly record struct Press(int Down, int? Up, int DownFrame, int UpFrame);
    // A hold tick changes combo only. A dropped hold breaks combo even before its tail is graded.
    readonly record struct Change(int Time, int Lane, int Grade, int? Error, bool Tail, int Combo,
        int Boundary = -1, int Frame = -1);
    // Store the interrupted counters at the judgement, rather than easing from
    // the last rendered frame. Pausing, seeking and exporting at any fps agree.
    static double Roll(double from, double to, double elapsed, double duration)
    {
        var remaining = 1 - Math.Clamp(elapsed / duration, 0, 1);
        return to + (from - to) * remaining * remaining;
    }
    // MAX and 300 can leave stable ACC unchanged while lazer ACC is still moving.
    readonly record struct AccuracyRoll(int Start, double From)
    {
        public double At(double time, double target) => Roll(From, target, time - Start, 375);
        public AccuracyRoll Next(int time, double current, double next) =>
            current == next ? this : new(time, At(time, current));
    }
    readonly record struct Snapshot(int Time, LiveScore Value, int ScoreStart, int ScoreFrom,
        AccuracyRoll Stable, AccuracyRoll Lazer)
    {
        int ScoreAt(double time) => (int)Math.Round(Roll(ScoreFrom, Value.Score, time - ScoreStart, 1000));
        public Snapshot Next(int time, LiveScore value) => new(time, value,
            value.Score == Value.Score ? ScoreStart : time, value.Score == Value.Score ? ScoreFrom : ScoreAt(time),
            Stable.Next(time, Value.AccuracyFor(ReplayAccuracy.Stable), value.AccuracyFor(ReplayAccuracy.Stable)),
            Lazer.Next(time, Value.AccuracyFor(ReplayAccuracy.Lazer), value.AccuracyFor(ReplayAccuracy.Lazer)));
        public LiveScore Display(double time, ReplayAccuracy mode)
        {
            var roll = mode == ReplayAccuracy.Stable ? Stable : Lazer;
            return Value with { Score = ScoreAt(time), Accuracy = roll.At(time, Value.AccuracyFor(mode)) };
        }
    }
    readonly Snapshot[] scores;
    internal Judgement[] Events { get; }
    internal ReplayRules Rules { get; }
    internal int InferredTails { get; }
    internal int? FailedAt { get; }
    internal string Label => Rules switch { ReplayRules.Stable => "ScoreV1", ReplayRules.ScoreV2 => "ScoreV2", _ => "lazer" };
    internal LiveScore Final => scores[^1].Value;
    internal ReplayAccuracy DefaultAccuracy => Rules == ReplayRules.Stable ? ReplayAccuracy.Stable : ReplayAccuracy.Lazer;

    internal LiveScore At(double time, bool animate = false, ReplayAccuracy accuracy = ReplayAccuracy.Auto)
    {
        int lo = 0, hi = scores.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (scores[mid].Time <= time) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) return LiveScore.Empty;
        ref readonly var snapshot = ref scores[lo - 1];
        if (animate) return snapshot.Display(time, accuracy == ReplayAccuracy.Auto ? DefaultAccuracy : accuracy);
        if (accuracy == ReplayAccuracy.Auto) return snapshot.Value;
        return snapshot.Value with { Accuracy = snapshot.Value.AccuracyFor(accuracy) };
    }

    internal ReplayJudge(ReplayTimeline t, Note[] notes, ReplayRules rules)
    {
        Rules = rules;
        bool classic = rules == ReplayRules.Stable, lazer = rules == ReplayRules.Lazer, v2 = rules == ReplayRules.ScoreV2;
        var mods = t.Recording?.Mods ?? [];
        double od = (float)Math.Clamp(t.Chart.Od ?? 5, 0, 10);
        double rate = lazer ? Math.Round(t.Rate, 2, MidpointRounding.AwayFromZero) : t.Rate;
        double difficulty = mods.Contains("HR") ? 1.4 : mods.Contains("EZ") ? 1 / 1.4 : 1;
        double W(double ms) => lazer ? Math.Floor(ms * (rate / difficulty)) + .5 : Math.Floor(ms / difficulty * rate);
        double Range(int min) => W(classic ? min + 3f * (10 - (float)od) : min + 3 * (10 - od));
        // Interpolate from the midpoint as in ManiaHitWindows. Using 1.1 as a
        // precomputed slope gives 14.999999999999998 at OD 9 before flooring.
        double perfect = classic ? 16 : 19.4 + (od > 5 ? 13.9 - 19.4 : 19.4 - 22.4) * ((od - 5) / 5);
        double[] windows = [W(perfect), Range(34), Range(67), Range(97), Range(121)];
        double early = v2 ? Math.Floor(188 - 3 * od) : Range(158);
        int late = lazer ? (int)Math.Ceiling(windows[4]) : (int)windows[3];
        int Grade(double delta)
        {
            for (int i = 0; i < 5; i++) if (Math.Abs(delta) <= windows[i]) return i;
            return 5;
        }
        int ClassicTail(Note n, int head, int tail, bool dropped)
        {
            if (Math.Abs(tail) > windows[4]) return 5;
            int h = head < -windows[4] ? n.End - n.Time - 1 : Math.Abs(head);
            for (int i = 0; i < 4; i++)
            {
                double width = windows[i] * (i == 0 ? 1.2 : i == 1 ? 1.1 : 1);
                if (h <= width && h + Math.Abs(tail) <= 2 * width) return dropped ? Math.Max(i, 2) : i;
            }
            return 4;
        }
        int Offset(int ms) => (int)Math.Round(ms / t.Rate);
        var lanes = Enumerable.Range(0, t.Chart.Keys).Select(_ => new Queue<Press>()).ToArray();
        int[] down = new int[lanes.Length];
        int last = 0;
        for (int frame = 0; frame < t.Frames.Length; frame++)
        {
            var f = t.Frames[frame];
            int changes = last ^ f.Mask;
            for (int lane = 0; lane < lanes.Length; lane++)
            {
                int bit = 1 << lane;
                if ((changes & bit) == 0) continue;
                if ((f.Mask & bit) != 0) down[lane] = frame;
                else lanes[lane].Enqueue(new(t.Frames[down[lane]].Time, f.Time, down[lane], frame));
            }
            last = f.Mask;
        }
        for (int lane = 0; lane < lanes.Length; lane++)
            if ((last & (1 << lane)) != 0) lanes[lane].Enqueue(new(t.Frames[down[lane]].Time, null, down[lane], -1));

        List<Change> changesByTime = new(notes.Length);
        int[] next = Enumerable.Repeat(int.MaxValue, lanes.Length).ToArray();
        int[] following = new int[notes.Length];
        int[] lockedUntil = Enumerable.Repeat(int.MinValue, lanes.Length).ToArray();
        for (int i = notes.Length - 1; i >= 0; i--)
        {
            following[i] = next[notes[i].Col];
            next[notes[i].Col] = notes[i].Time;
        }
        for (int i = 0; i < notes.Length; i++)
        {
            var n = notes[i];
            var lane = lanes[n.Col];
            while (lane.TryPeek(out var stale) && (stale.Down < n.Time - early || stale.Down < lockedUntil[n.Col])) lane.Dequeue();
            bool classicHead = classic && n.Hold;
            int expiry = n.Time + (classicHead ? (int)windows[4] : late);
            if (v2) expiry = Math.Min(expiry, following[i]);
            // In lazer the next note locks this note out of input, but only a
            // successful later hit can bring its automatic miss forward.
            bool pressed = lane.TryPeek(out var key) && key.Down < expiry && (!lazer || key.Down < following[i]);
            if (pressed) lane.Dequeue();
            int when = pressed ? key.Down : expiry;
            int head = when - n.Time;
            int grade = pressed ? Grade(head) : 5;
            if (classic && !n.Hold && pressed && head < 0) lockedUntil[n.Col] = n.Time;
            int? error = pressed ? Offset(head) : null;
            t.Notes[i] = new(n, pressed ? when : null, pressed ? key.Up : null);
            changesByTime.Add(new(when, n.Col, classicHead ? -1 : grade, error, false,
                (classicHead ? pressed : grade < 5) ? 1 : -1, Frame: pressed ? key.DownFrame : -1));
            if (!n.Hold) continue;

            int deadline = n.End + (classic ? late : (int)Math.Ceiling(1.5 * windows[lazer ? 4 : 3]));
            double gate = n.End - (classic ? early : lazer ? early * 1.5 : windows[4]);
            bool broken = !pressed || !classic && grade == 5;
            if (classic && !pressed && n.End - n.Time <= windows[4] * 2)
            {
                changesByTime.Add(new(n.Time + (int)windows[4], n.Col, 5, null, true, -1));
                continue;
            }
            int? release = null;
            int? lastDrop = null;
            int releaseFrame = -1;
            bool hitHead = pressed;
            bool bodyJudged = false;
            while (true)
            {
                if (pressed)
                {
                    int up = Math.Min(key.Up ?? deadline, deadline);
                    if (classic && hitHead)
                    {
                        int start = key.Down + 100 * Math.Max(1, (n.Time - key.Down + 99) / 100);
                        for (int tick = start; tick < up && tick <= n.End && tick < following[i]; tick += 100)
                        {
                            if (changesByTime.Count >= 1_500_000) throw new InvalidDataException("谱面长条事件过多");
                            changesByTime.Add(new(tick, n.Col, -1, null, false, 1));
                        }
                    }
                    if (up >= gate)
                    {
                        if (classic || up < deadline)
                        {
                            release = up;
                            if (up < deadline) releaseFrame = key.UpFrame;
                        }
                        break;
                    }
                    broken = true;
                    lastDrop = up;
                    // The lazer hold body has a single judgement, even if the
                    // player grabs and drops the same hold repeatedly.
                    if (!lazer || !bodyJudged)
                        changesByTime.Add(new(up, n.Col, -1, null, false, -1, Frame: key.UpFrame));
                    bodyJudged = true;
                }
                if (!lane.TryPeek(out key) || key.Down >= deadline) break;
                if (v2)
                {
                    // Prefer the active head through its 50 window, then reserve
                    // the next note's early 50 window for that note.
                    double limit = Math.Min(following[i] - 1, Math.Max(n.Time + windows[4], following[i] - windows[4]));
                    if (key.Down > limit) break;
                    // The head can time out before the body has dropped.
                    if (!pressed && key.Down <= n.Time + windows[4]) broken = false;
                }
                // Release lenience does not extend the window for starting a hold.
                if (lazer && key.Down > n.End + windows[4]) break;
                if (lazer && key.Down >= following[i] - early)
                {
                    // The next note receives this press. If it is an early miss,
                    // its release may still finish the preceding hold.
                    if (key.Down < following[i] - windows[4] && key.Up is int up && up < deadline && up >= gate)
                    {
                        release = up;
                        releaseFrame = key.UpFrame;
                    }
                    break;
                }
                lane.Dequeue();
                pressed = true;
                if (classic) head = key.Down - n.Time;
            }
            int end = release ?? deadline;
            // ScoreV2 also checks a previously dropped key at timeout. The
            // judgement stays at the deadline, its offset belongs to the key-up.
            if (v2) release ??= lastDrop;
            int delta = (release ?? end) - n.End;
            // ScoreV1 closes an overdue hold at the 100 deadline, with the
            // outer 50 penalty. Keep that penalty separate from its timestamp.
            int tailGrade = release == null ? 5 : classic ? ClassicTail(n, head, end == deadline ? (int)windows[4] : delta, broken)
                : Math.Max(Grade(delta / 1.5), broken ? 4 : 0);
            int boundary = -1;
            if (lazer && !broken && release != null)
                for (int j = 0; j < windows.Length; j++)
                    if (Math.Abs(Math.Abs(delta) - 1.5 * windows[j]) < .5) boundary = j;
            changesByTime.Add(new(end, n.Col, tailGrade, release != null ? Offset(delta) : null, true,
                tailGrade == 5 ? -1 : classic ? 0 : 1, boundary, releaseFrame));
        }
        if (lazer) ApplyNoteLocks(changesByTime, lanes.Length);
        // Multiple frames can round to the same millisecond. Deadlines happen
        // before input, while a miss forced by a hit follows that exact frame.
        var ordered = changesByTime.OrderBy(e => e.Time).ThenBy(e => e.Frame)
            .ThenBy(e => e.Frame >= 0 && e.Grade == 5 && e.Error == null).ToArray();
        int total = ordered.Count(e => e.Grade >= 0);
        if (lazer && t.Recording is { Lazer: true } replay)
        {
            // The failing judgement can be in the middle of a chord. Stop by
            // event count, not timestamp, but keep the full map's score scale.
            int played = replay.Header.Counts.Sum();
            if (replay.FailedMapJudgements == total && played > 0 && played < total)
            {
                int lastPlayed = Array.FindIndex(ordered, e => e.Grade >= 0 && --played == 0);
                FailedAt = ordered[lastPlayed].Time;
                Array.Resize(ref ordered, lastPlayed + 1);
            }
            InferredTails = ResolveRoundedReleases(ordered, replay.Header.Counts);
        }
        Events = ordered.Where(e => e.Grade >= 0).Select(e => new Judgement(e.Time, e.Lane, e.Grade, e.Error, e.Tail)).ToArray();
        double multiplier = Math.Pow(.5, mods.Count(m => m is "EZ" or "NF" or "HT" or "DC"));
        scores = Score(ordered, total, multiplier);
    }

    // Changes are still grouped by source note here. A backwards pass finds
    // the next successful press in each column without rescanning dense jacks.
    static void ApplyNoteLocks(List<Change> changes, int columns)
    {
        var nextHit = Enumerable.Repeat(-1, columns).ToArray();
        for (int i = changes.Count - 1; i >= 0; i--)
        {
            var e = changes[i];
            if (!e.Tail && e.Grade is >= 0 and < 5)
                nextHit[e.Lane] = i;
            else if (e.Grade == 5 && e.Frame < 0 && nextHit[e.Lane] >= 0)
            {
                var hit = changes[nextHit[e.Lane]];
                if (hit.Time < e.Time) changes[i] = e with { Time = hit.Time, Frame = hit.Frame };
            }
        }
    }

    // The .osr stores integer milliseconds. Only a real, unbroken release within half
    // a millisecond of a boundary can have rounded to the neighbouring grade. Use
    // header totals only when those ambiguities alone explain the entire difference.
    static int ResolveRoundedReleases(Change[] changes, int[] target)
    {
        int[] counts = new int[6];
        List<int>[] edges = [[], [], [], [], []];
        for (int i = 0; i < changes.Length; i++)
        {
            if (changes[i].Grade >= 0) counts[changes[i].Grade]++;
            if (changes[i].Boundary >= 0) edges[changes[i].Boundary].Add(i);
        }
        List<(int Index, int NewGrade)> inferred = [];
        for (int j = 0; j < edges.Length; j++)
        {
            int difference = target[j] - counts[j];
            if (difference == 0) continue;
            int from = difference > 0 ? j + 1 : j, to = difference > 0 ? j : j + 1;
            var candidates = edges[j].Where(i => changes[i].Grade == from).ToArray();
            int total = Math.Abs(difference);
            if (total > candidates.Length) return 0;
            for (int k = 0; k < total; k++)
                inferred.Add((candidates[(int)((k + .5) * candidates.Length / total)], to));
            counts[from] -= total;
            counts[to] += total;
        }
        if (!counts.SequenceEqual(target)) return 0;
        foreach (var (index, grade) in inferred)
            changes[index] = changes[index] with { Grade = grade, Combo = grade == 5 ? -1 : 1 };
        return inferred.Count;
    }

    Snapshot[] Score(Change[] changes, int total, double multiplier)
    {
        bool classic = Rules == ReplayRules.Stable;
        int[] hits = [300, 300, 200, 100, 50, 0], bonusValues = [32, 32, 16, 8, 4, 0], gain = [2, 1, -8, -24, -44, 0];
        int[] counts = new int[6];
        int combo = 0, best = 0, judged = 0;
        double bonus = 100, score = 0, health = 1, weighted = 0, full = 0;
        static double Weight(int c) => Math.Log(Math.Clamp(c, 2, 400), 4);
        if (!classic) for (int i = 1; i <= total; i++) full += 300 * Weight(i);
        var result = new Snapshot[changes.Length];
        var previous = new Snapshot(0, LiveScore.Empty, 0, 0, new(0, 1), new(0, 1));
        for (int i = 0; i < changes.Length; i++)
        {
            var e = changes[i];
            combo = e.Combo < 0 ? 0 : combo + e.Combo;
            best = Math.Max(combo, best);
            int j = e.Grade;
            if (j < 0)
            {
                // A hold tick or drop changes combo without restarting any rolling counters.
                result[i] = previous = previous with { Time = e.Time, Value = previous.Value with { Combo = combo, Best = best } };
                continue;
            }
            counts[j]++;
            judged++;
            // A visual health estimate only. It never truncates a recorded performance.
            health = Math.Clamp(health + (j switch { 0 => .04, 1 => .03, 2 => .01, 3 => -.03, 4 => -.07, _ => -.15 }), 0, 1);
            var value = new LiveScore(0, combo, best, 1, health,
                counts[0], counts[1], counts[2], counts[3], counts[4], counts[5], judged);
            // The score uses its own rules even when the viewer selects another ACC formula.
            double accuracy = value.AccuracyFor(DefaultAccuracy);
            if (classic)
            {
                bonus = j == 5 ? 0 : Math.Clamp(bonus + gain[j], 0, 100);
                score += 500000d / total * ((j == 0 ? 320 : hits[j]) + bonusValues[j] * Math.Sqrt(bonus)) / 320;
            }
            else
            {
                weighted += hits[j] * Weight(combo);
                double share = Rules == ReplayRules.ScoreV2 ? 200000 : 150000;
                score = share * weighted / full + (1000000 - share) * Math.Pow(accuracy, 2 + 2 * accuracy) * judged / total;
            }
            result[i] = previous = previous.Next(e.Time, value with { Score = (int)Math.Round(score * multiplier), Accuracy = accuracy });
        }
        return result;
    }
}
