using Mania;

static class ReplayJudgeTests
{
    public static void Run(Store store, Action<bool, string> check)
    {
        var oneMiss = new ManiaAccuracy(60, 0, 0, 0, 0, 1);
        var allGreat = new ManiaAccuracy(0, 61, 0, 0, 0, 0);
        check(oneMiss.Lazer == allGreat.Lazer && oneMiss.Stable == 60d / 61 && allGreat.Stable == 1 &&
              ManiaAccuracy.StableRange(oneMiss.Lazer) == (oneMiss.Stable, allGreat.Stable),
            "identical lazer accuracy can yield either endpoint of the stable range");
        check(ManiaAccuracy.StableRange(.90) == (.90, .915) && ManiaAccuracy.StableRange(.99) == (.99, 1d),
            "stable accuracy scales up to the 100% ceiling");
        var large = new ManiaAccuracy(int.MaxValue, int.MaxValue, 0, 0, 0, int.MaxValue);
        check(large.Total == 3L * int.MaxValue && large.Stable == 2d / 3 && large.Lazer == 605d / 915,
            "large judgement totals and weights avoid integer overflow");

        // No recorded grades, combo or score to guide these reconstructions.
        ReplayJudge Play(Note[] notes, KeyState[] frames, double od = 5, ReplayRules mode = ReplayRules.Lazer)
        {
            var header = new ReplayHeader("", "", 0, 0, new int[6], 0, 0);
            var replay = new Osr(header, frames, [], 1, false, mode == ReplayRules.Lazer, null, false);
            using var source = new ReplaySource(new Chart { Keys = 4, Od = od, ReplayMd5 = "" }, notes, null);
            return new ReplayTimeline(source, replay, mode).Judge;
        }

        var od9 = Play([new(1000, 0, 1000), new(1300, 0, 1300), new(1600, 0, 1600)],
            [new(985, 1), new(1020, 0), new(1315, 1), new(1360, 0), new(1616, 1)], 9);
        check(od9.Final.Max == 2 && od9.Final.Great == 1, "OD 9 includes both 15 ms edges but not 16 ms");

        Note[] chord = [new(600, 2, 600), new(800, 2, 800), new(1000, 0, 1000), new(1060, 1, 1060)];
        KeyState[] lead = [new(600, 4), new(650, 0), new(800, 4), new(850, 0)];
        var first = Play(chord, [.. lead, new(1000, 2), new(1000, 3)]);
        var last = Play(chord, [.. lead, new(1000, 1), new(1000, 3)]);
        check(first.Events[2].Lane == 1 && first.Final.Score > last.Final.Score &&
              first.Final.Counts.SequenceEqual(last.Final.Counts) && first.At(1000) == first.Final,
            "lazer keeps input order within a millisecond for combo weighting");

        Note[] jack = [new(1000, 0, 1000), new(1080, 0, 1080)];
        var locked = Play(jack, [new(1100, 1)]);
        check(locked.At(1099).Judged == 0 && locked.Events[0].Grade == 1 &&
              locked.Events[1] is { Grade: 5, Time: 1100 } && locked.Final.Combo == 0,
            "a successful hit is scored before it forces a locked note to miss");
        var noHit = Play(jack, []);
        check(noHit.Events[0].Time == 1137 && noHit.Events[1].Time == 1217,
            "note lock alone does not cause an early miss");

        Note[] hold = [new(1000, 0, 2000)];
        var repeated = Play([.. hold, new(1400, 1, 1400)],
            [new(1000, 1), new(1100, 0), new(1300, 1), new(1400, 3), new(1500, 2), new(1800, 3), new(2000, 2)]);
        check(repeated.At(1100).Combo == 0 && repeated.At(1500).Combo == 1 &&
              repeated.Final.Combo == 2 && repeated.Final.Meh == 1, "one lazer hold body can break combo only once");
        var tooLate = Play(hold, [new(1000, 1), new(1300, 0), new(2140, 1), new(2150, 0)]);
        check(tooLate.Final.Miss == 1 && tooLate.Events[1].Time == 2205,
            "release lenience cannot start a late regrab");
        var forced = Play([.. hold, new(2100, 0, 2100)], [new(1000, 1), new(1150, 0), new(2110, 1)]);
        check(forced.Events[1] is { Tail: false, Grade: 0 } &&
              forced.Events[2] is { Tail: true, Grade: 5, Time: 2110 } && forced.Final.Combo == 0,
            "lazer forces a dropped tail after the next same-column hit even if it is late");

        var timeout = Play(hold, [new(1030, 1), new(2250, 0)], mode: ReplayRules.Stable);
        check(timeout.Final.Ok == 1 && timeout.Events.Single().Time == 2112,
            "ScoreV1 scores an overdue hold at the outer release limit");
        var regrab = Play(hold, [new(1000, 1), new(1200, 0), new(1550, 1), new(2000, 0)], mode: ReplayRules.Stable);
        check(regrab.Final.Meh == 1, "ScoreV1 grades a regrab using its last press");
        var late = Play(hold, [new(1120, 1), new(2000, 0)], mode: ReplayRules.Stable);
        check(late.At(1120).Combo == 1 && late.Final.Meh == 1, "ScoreV1 hold heads remain active through the late 50 window");

        var upcoming = Play([.. hold, new(2100, 0, 2100)],
            [new(1000, 1), new(1200, 0), new(2090, 1), new(2150, 0)], mode: ReplayRules.ScoreV2);
        check(upcoming.Events[1] is { Time: 2090, Tail: false, Grade: 0 } && upcoming.Final.Max == 2,
            "ScoreV2 reserves an early press for the next note instead of stealing it as a regrab");
        var released = Play(hold, [new(1000, 1), new(1850, 0)], mode: ReplayRules.ScoreV2);
        check(released.Events[1] is { Grade: 4, Error: -150, Time: 2168 } && released.At(1850).Combo == 0,
            "ScoreV2 retains the last early release for the lenient tail on timeout");
        var neverReleased = Play(hold, [new(1000, 1)], mode: ReplayRules.ScoreV2);
        check(neverReleased.Final.Miss == 1 && neverReleased.Events[1].Error == null,
            "ScoreV2 cannot invent a release at the timeout");
        var recovered = Play(hold, [new(1120, 1), new(2000, 0)], mode: ReplayRules.ScoreV2);
        check(recovered.Final.Miss == 1 && recovered.Final.Max == 1 && recovered.Events[0].Time == 1112,
            "ScoreV2 can start holding after a missed head but before a body drop");

        // The fixture header records ten judgements. Fail on the tenth with
        // a further two objects in the map, one at the same instant as the miss.
        var frames = string.Concat(Enumerable.Range(0, 9).Select(i =>
            $"{(i == 0 ? 1000 : 450) + (i == 7 ? 25 : 0)}|1|0|0,50|0|0|0,"));
        Osr Read(string rank, int maximum) => Osr.Load(ReplayTests.Replay(store.Root, rank + maximum,
            lazer: true, frames: frames, lazerInfo: $$"""{"rank":"{{rank}}","maximum_statistics":{"perfect":{{maximum}}},"mods":[]}"""));
        var failed = Read("F", 12);
        Note[] chart = [.. Enumerable.Range(0, 10).Select(i => new Note(1000 + i * 500, 0, 1000 + i * 500)),
            new(5500, 1, 5500), new(16000, 2, 16000)];
        using var partial = new ReplaySource(new Chart { Keys = 4, Od = 5, ReplayMd5 = failed.Header.Md5 }, chart, null);
        var stop = new ReplayTimeline(partial, failed);
        var complete = new ReplayTimeline(partial, Read("A", 12));
        var finalMiss = new ReplayTimeline(partial with { Notes = chart[..10] }, Read("F", 10));
        check(ReplayCover.Grade(stop, stop.Judge.Final.Accuracy) == "F" &&
            ReplayCover.Grade(finalMiss, finalMiss.Judge.Final.Accuracy) == "F" && ReplayCover.Grade(complete, .95) == "S",
            "covers distinguish partial and last-note lazer failures from a passing result");
        check(stop.Judge.Final.Judged == 10 && stop.Judge.Final.Miss == 1 &&
              stop.Judge.Final.Counts.SequenceEqual(failed.Header.Counts) && stop.Judge.Events.Length == 10,
            "failed lazer replays stop at the recorded judgement even between simultaneous misses");
        check(stop.Judge.Final.Score < stop.Judge.At(5100).Score && stop.Judge.At(5100) == complete.Judge.At(5100) &&
              stop.Judge.Final.Score != failed.Header.Score && stop.Judge.At(20000) == stop.Judge.Final,
            "failed scores keep the full denominator, with no replacement from the replay header");
        check(stop.Duration < 8000 && complete.Duration > 16000 && stop.Strikes.All(x => x.Time < 16000),
            "failed playback and export do not continue through the unplayed section");
        check(complete.Judge.Final.Judged == 12 && new ReplayTimeline(partial, Read("F", 11)).Judge.Final.Judged == 12 &&
              new ReplayTimeline(partial, failed, ReplayRules.Stable).Judge.Final.Judged == 12,
            "incompatible maximum, nonfailed ranks and manual rule changes cannot truncate scoring");
    }
}
