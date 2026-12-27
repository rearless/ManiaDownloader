namespace Mania;

// Per-key fit in log error space. A percentage point near 99% is much
// harder to gain than one near 90%. Keep a small prior for narrow star ranges.
internal sealed class LocalPpModel
{
    sealed record Sample(double Stars, double Error, double Weight, string[] Patterns, double? DisplayOffset);
    readonly Dictionary<string, (double Offset, int Count)> patterns = [];
    readonly (double Stars, bool Passed)[] attempts;
    readonly double center, intercept, slope, scatter, low, high, displayOffset;
    public int Count { get; }
    public int Keys { get; }
    public double Target => center;
    public string Summary { get; }

    static double Stars(OsuScore s) => s.Map.Stars!.Value * Math.Sqrt(s.Rate);
    static string[] Patterns(Chart map)
    {
        var tags = map.Tags.Append(map.Main ?? "").Select(Chart.Canon)
            .Where(t => t.Length > 0 && t != "Mixed").ToHashSet();
        if (map.Ln >= 40) tags.Add("LN");
        if (tags.Overlaps(["Speedjack", "Chordjack", "Handjack", "Minijack"])) tags.Add("Jack");
        return tags.Order(StringComparer.Ordinal).ToArray();
    }

    public LocalPpModel(int keys, IEnumerable<OsuScore> best, IEnumerable<OsuScore> recent, LibraryIndex index)
    {
        Keys = keys;
        bool Valid(OsuScore s) => s.Map is { Id: > 0, Stars: > 0 and < 30, Converted: false } &&
            s.Map.Keys == keys && s.Rate is >= .5 and <= 2 &&
            !s.Mods.Split(' ').Any(m => m is "AT" or "RX" or "EZ" or "HR" or "DA" or "RD" ||
                m.Length == 2 && char.IsDigit(m[0]) && m[1] == 'K');
        var plays = recent.Where(Valid).ToArray();
        attempts = plays.Take(120).Select(s => (Stars(s), s.Passed)).ToArray();
        // A score can be both recent and in BP. Use one successful performance
        // per difficulty, favouring the latest play over an older personal best.
        var samples = plays.Select((s, i) => (Score: s, Weight: 1.6 / (1 + i / 100d)))
            .Concat(best.Where(Valid).Take(100).Select(s => (Score: s, Weight: 1d)))
            .Where(x => x.Score.Passed && (x.Score.PpAccuracy ?? x.Score.Accuracy) is > 0 and <= 1)
            .DistinctBy(x => x.Score.Map.Id).Select(x =>
            {
                var s = x.Score;
                var error = 1 - (s.PpAccuracy ?? s.Accuracy!.Value);
                var weight = x.Weight * (s.Rate == 1 ? 1 : .55) * (s.PpAccuracy.HasValue ? 1 : .65);
                double? offset = s.PpAccuracy != null && s.Accuracy is > 0 and <= 1 ?
                    Math.Clamp(s.Accuracy.Value - s.PpAccuracy.Value, 0, .0625) : null;
                return new Sample(Stars(s), Math.Log(Math.Clamp(error, .001, .35)), weight, Patterns(index.Enrich(s.Map)), offset);
            }).ToArray();
        Count = samples.Length;
        Summary = $"{keys}K 暂无通过样本";
        if (Count == 0) return;
        double mass = samples.Sum(s => s.Weight);
        // Learn the player's typical difference between in-game and PP accuracy
        // from paired measurements. The difference is bounded by 300 vs 320.
        displayOffset = samples.Sum(s => (s.DisplayOffset ?? 0) * s.Weight) /
            Math.Max(.01, samples.Where(s => s.DisplayOffset != null).Sum(s => s.Weight));
        center = samples.Sum(s => s.Stars * s.Weight) / mass;
        intercept = samples.Sum(s => s.Error * s.Weight) / mass;
        double covariance = samples.Sum(s => s.Weight * (s.Stars - center) * (s.Error - intercept));
        double variance = samples.Sum(s => s.Weight * Math.Pow(s.Stars - center, 2));
        slope = Math.Clamp((covariance + 2 * .95) / (variance + 2), .4, 1.8);
        low = samples.Min(s => s.Stars);
        high = samples.Max(s => s.Stars);
        double Residual(Sample s) => s.Error - (intercept + slope * (s.Stars - center));
        foreach (var group in samples.SelectMany(s => s.Patterns.Select(t => (Tag: t, Row: s))).GroupBy(p => p.Tag))
        {
            if (group.Count() < 3) continue;
            double offset = group.Sum(x => x.Row.Weight * Math.Clamp(Residual(x.Row), -1.4, 1.4)) /
                (group.Sum(x => x.Row.Weight) + 4);
            patterns[group.Key] = (Math.Clamp(offset, -.6, .6), group.Count());
        }
        scatter = Math.Clamp(Math.Sqrt((1 + samples.Sum(s => s.Weight * Math.Pow(
            Residual(s) - Adjustment(s.Patterns), 2))) / (mass + 4)), .16, .9);
        var strengths = patterns.Where(p => p.Value.Offset < -.035).OrderBy(p => p.Value.Offset)
            .Take(2).Select(p => p.Key).ToArray();
        Summary = $"{keys}K  {Count} 张  ·  " + (strengths.Length > 0 ? "擅长 " + string.Join(" / ", strengths) :
            Count < 6 ? "样本较少" : "暂无明显优势");
    }

    double Adjustment(string[] tags) => tags.Where(patterns.ContainsKey).Select(t => patterns[t].Offset)
        .DefaultIfEmpty().Average();

    // osu!mania, normal speed. Accuracy is based on the 320/300/200/100/50/0
    // judgements in ManiaPerformanceCalculator, not the HUD's accuracy.
    internal static double Performance(double stars, double accuracy, int hits) =>
        8 * Math.Pow(Math.Max(.05, stars - .15), 2.2) * Math.Clamp(5 * accuracy - 4, 0, 1) *
        (1 + .1 * Math.Clamp(hits / 1500d, 0, 1));

    public PpRecommendation Predict(Chart map, LocalBest best)
    {
        if (Count == 0 || map.Keys != Keys || map.Stars is not > 0) throw new InvalidOperationException();
        double stars = map.Stars.Value;
        var tags = Patterns(map);
        double shift = Adjustment(tags);
        double logError = intercept + slope * (stars - center) + shift;
        double accuracy = 1 - Math.Clamp(Math.Exp(logError), .0005, .6);
        int? hits = map.Objects ?? map.Analysis?.Count;
        int n = hits ?? (int)Math.Clamp((map.Seconds ?? 120) * stars * 1.8, 100, 3000);
        double pp = Performance(stars, accuracy, n);
        double display = Math.Min(1, accuracy + displayOffset);
        var current = best.On(map.Id);
        double gain = best.Gain(map.Id, pp);
        // Nearby attempts include fails. Four virtual attempts stabilize sparse or
        // one-sided samples without treating the best list as an all-pass history.
        double passSum = 4 / (1 + Math.Exp((.88 - accuracy) * 32)), weight = 4;
        foreach (var attempt in attempts)
        {
            double w = Math.Exp(-Math.Pow((stars - attempt.Stars) / .6, 2));
            weight += w;
            if (attempt.Passed) passSum += w;
        }
        double pass = passSum / weight;
        double maxPp = Performance(stars, 1, n);
        double required = .8 + .2 * (current?.Pp ?? 0) / maxPp;
        double record = current?.Pp is not > 0 ? 1 : required >= 1 ? 0 :
            1 / (1 + Math.Exp((logError - Math.Log(1 - required)) * 1.7 / scatter));
        bool uncertain = Count < 6 || stars < low - .65 || stars > high + .65 || map.Estimated || hits == null;
        string match = string.Join("、", tags.Where(patterns.ContainsKey).Select(t => $"{t}（{patterns[t].Count} 张）"));
        string why = $"{Keys}K 原速预测，基于 {Count} 张通过样本，参考星数 {low:0.00}–{high:0.00}。\n" +
            $"预计结算准确率 {100 * display:0.00}%，计算 PP 的判定准确率 {100 * accuracy:0.00}%。\n" +
            (match == "" ? "缺少该键型的对照成绩，使用同键数整体表现。" :
            $"{match}，同星数下的预测准确率调整 {(Math.Exp(intercept + slope * (stars - center)) - (1 - accuracy)) * 100:+0.00;-0.00;0} 个百分点。") +
            (map.Estimated ? "\n星数为本地估算。" : "") + (hits == null ? "\n物件数按时长估算。" : "");
        return new(map, "NM", current?.Pp, current?.Accuracy, pp, display, pass, record,
            gain, gain * pass * record, uncertain, why);
    }

    // Leave out the entire difficulty, including overlaps between recent and BP.
    // A small, bounded retrospective check, not a forecast of the next play.
    internal static LocalError Validate(int keys, LocalScores scores, LibraryIndex index, CancellationToken ct)
    {
        var sample = scores.Recent.Concat(scores.Best).Where(s => s.Map.Keys == keys &&
            s is { Passed: true, Pp: > 0, PpAccuracy: > 0, Accuracy: > 0, Mods: "NM" or "CL",
                Map: { Converted: false, Id: > 0, Stars: > 0, Objects: > 0, Status: "Ranked" or "Approved" } })
            .DistinctBy(s => s.Map.Id).Take(30);
        var empty = new LocalBest([]);
        int count = 0;
        double accuracy = 0, pp = 0;
        foreach (var s in sample)
        {
            ct.ThrowIfCancellationRequested();
            bool Other(OsuScore other) => s.Map.Id != other.Map.Id;
            var fit = new LocalPpModel(keys, scores.Best.Where(Other), scores.Recent.Where(Other), index);
            if (fit.Count < 3) continue;
            var row = fit.Predict(index.Enrich(s.Map), empty);
            count++;
            accuracy += Math.Abs(row.PredictedAccuracy!.Value - s.Accuracy!.Value);
            pp += Math.Abs(row.PredictedPp - s.Pp!.Value);
        }
        return new(keys, count, 100 * accuracy / Math.Max(1, count), pp / Math.Max(1, count));
    }
}

internal sealed record LocalError(int Keys, int Count, double Accuracy, double Pp)
{
    public string Label => Count < 3 ? $"{Keys}K 回测样本不足" :
        $"{Keys}K 回测 {Count} 张，平均误差 {Accuracy:0.00} 个百分点 / {Pp:0.0} pp";
}

// A new score replaces the previous best for that difficulty. All mania key
// counts contribute to overall BP, even though accuracy is trained separately.
internal sealed class LocalBest
{
    readonly Dictionary<int, OsuScore> known;
    readonly OsuScore[] top;
    readonly double baseline;

    public LocalBest(IEnumerable<OsuScore> scores)
    {
        known = scores.Where(s => s.Passed && s.Map.Id > 0 && s.Pp is >= 0 &&
            s.Map.Status is null or "Ranked" or "Approved")
            .OrderByDescending(s => s.Pp).DistinctBy(s => s.Map.Id).ToDictionary(s => s.Map.Id);
        top = known.Values.OrderByDescending(s => s.Pp).Take(100).ToArray();
        baseline = Weighted(0, 0);
    }
    public OsuScore? On(int id) => known.GetValueOrDefault(id);
    public double? Threshold => top.Length == 100 ? top[^1].Pp : null;
    public double Gain(int id, double pp) => pp <= (On(id)?.Pp ?? 0) ? 0 : Math.Max(0, Weighted(id, pp) - baseline);

    double Weighted(int replace, double incoming)
    {
        double total = 0, weight = 1;
        int count = 0;
        void Add(double value)
        {
            total += weight * value;
            weight *= .95;
            count++;
        }
        foreach (var score in top)
        {
            if (score.Map.Id == replace) continue;
            if (incoming > score.Pp) { Add(incoming); incoming = 0; }
            if (count == 100) break;
            Add(score.Pp!.Value);
            if (count == 100) break;
        }
        if (count < 100) Add(incoming);
        return total;
    }
}
