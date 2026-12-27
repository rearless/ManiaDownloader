using System.Net.Http;

namespace Mania;

internal sealed record LocalScores(OsuProfile Profile, OsuScore[] Best, OsuScore[] Recent, DateTime Checked);
internal sealed record LocalCatalog(string Search, DateTime Updated, Chart[] Maps);
internal sealed record LocalReport(PpQuery Query, LocalScores Scores, LibraryIndex Index, PpRecommendation[] Rows,
    string Summary, string Status, string Notice, bool Changed, LocalError[] Errors)
{
    public PpResults Page(int page)
    {
        const int size = PpQuery.PageSize;
        page = Math.Clamp(page, 1, Math.Max(1, (Rows.Length + size - 1) / size));
        return new(Query, page, Rows.Length, page * size < Rows.Length,
            Rows.Skip((page - 1) * size).Take(size).ToArray(), 0, 0);
    }
}

internal sealed class LocalPp(Store store, OsuAccount account)
{
    internal const string Personal = "local-pp-scores-v1", Catalog = "local-pp-maps-v1";
    internal const int MaxRecent = 400, MaxMaps = 2500;

    static object Identity(OsuScore score) => score.ScoreId > 0 ? score.ScoreId :
        (score.Map.Id, score.Played, score.Mods, score.Accuracy, score.Combo);
    static object Signature(OsuScore s) => (Identity(s), s.Map.Id, s.Map.Keys, s.Map.Stars, s.Pp,
        s.Passed, s.Mods, s.Rate, s.PpAccuracy, s.Accuracy, s.Played);

    static bool Network(Exception e, CancellationToken ct) => !ct.IsCancellationRequested &&
        e is HttpRequestException or IOException or OperationCanceledException or JsonException or TimeoutException;

    public async Task<LocalReport> Search(PpQuery query, LibraryIndex index, CancellationToken ct, LocalReport? previous = null)
    {
        int id = account.UserId;
        if (id == 0) throw new InvalidOperationException("请先连接 osu! 官网账号。");
        query = query with { Player = account.Username };
        query.Validate(1);
        void CheckAccount()
        {
            ct.ThrowIfCancellationRequested();
            if (account.UserId != id) throw new InvalidOperationException("账号已切换，请重新查找。");
        }
        if (previous?.Scores.Profile.Id != id) previous = null;
        var old = previous?.Scores ?? store.Read<LocalScores?>(Personal, null);
        if (old?.Profile.Id != id) old = null;
        LocalScores scores;
        bool offline = false;
        try
        {
            var recent = await account.Scores(id, true, ct);
            var best = await account.Scores(id, false, ct);
            // The web service indexes at most 200 combined mania BPs. The
            // second page can supply examples for a less represented key count.
            if (best.Length == 100)
            {
                var more = await account.Scores(id, false, ct, 100);
                best = best.Concat(more).DistinctBy(Identity).Take(200).ToArray();
            }
            var profile = await account.Profile("", ct);
            CheckAccount();
            if (profile.Id != id) throw new InvalidOperationException("成绩和当前账号不匹配。");
            // The recent endpoint is a sliding window. An expired result must
            // not erase the only sample for a player's less frequently used key count.
            scores = new(profile, best, recent.Concat(old?.Recent ?? [])
                .DistinctBy(Identity).OrderByDescending(s => s.Played).Take(MaxRecent).ToArray(), DateTime.Now);
        }
        catch (Exception e) when (old != null && Network(e, ct))
        {
            CheckAccount();
            scores = old;
            offline = true;
        }
        bool changed = old == null || !old.Recent.Select(Signature).SequenceEqual(scores.Recent.Select(Signature)) ||
            !old.Best.Select(Signature).SequenceEqual(scores.Best.Select(Signature));
        bool totals = old?.Profile.Pp != scores.Profile.Pp || old?.Profile.FourPp != scores.Profile.FourPp ||
            old?.Profile.SevenPp != scores.Profile.SevenPp;
        if (changed || totals) store.Save(Personal, scores);
        var models = new[] { 4, 7 }.Where(k => query.Keys == 0 || query.Keys == k)
            .Select(k => new LocalPpModel(k, scores.Best, scores.Recent, index)).ToArray();
        var available = models.Where(model => model.Count > 0).ToDictionary(model => model.Keys);
        var filters = available.Values.Select(model =>
        {
            double target = Math.Clamp(Math.Round(model.Target * 2) / 2, query.MinStars, query.MaxStars);
            return new Filter { Keys = model.Keys, Query = query.Search, Stars = query.Search.Length > 0 ?
                new(query.MinStars, query.MaxStars) : new(Math.Max(query.MinStars, target - 1), Math.Min(query.MaxStars, target + 1.25)) };
        }).ToArray();
        string key = JsonSerializer.Serialize(filters.Select(f => new { f.Query, f.Keys, f.Stars }));
        var catalog = store.Read<LocalCatalog?>(Catalog, null) ?? new("", default, []);
        string notice = offline ? $"官网暂不可用，使用 {scores.Checked:MM-dd HH:mm} 的成绩缓存。" : "";
        bool refresh = filters.Length > 0 && !offline &&
            (catalog.Search != key || DateTime.Now - catalog.Updated >= TimeSpan.FromHours(6));
        if (refresh)
        {
            List<Chart> fresh = [];
            try
            {
                foreach (var filter in filters)
                {
                    var search = new OsuCatalog(account, rankedOnly: true);
                    for (int page = 0; page < 2; page++)
                    {
                        var batch = await search.Page(filter, page, ct);
                        fresh.AddRange(batch.Maps.Where(m => m.Keys == filter.Keys && Eligible(m)));
                        if (!batch.More) break;
                    }
                }
            }
            catch (Exception e) when (Network(e, ct))
            {
                notice = "官网谱面搜索暂不可用，候选列表可能不完整。";
            }
            CheckAccount();
            catalog = new(key, notice == "" ? DateTime.Now : default,
                fresh.Concat(catalog.Maps).DistinctBy(m => m.Id).Take(MaxMaps).ToArray());
            if (notice == "") store.Save(Catalog, catalog);
        }
        CheckAccount();
        bool reuse = !changed && !refresh && previous?.Index == index && previous.Query == query;
        var rows = reuse ? previous!.Rows :
            await Task.Run(() => Rank(query, scores, index, available, catalog.Maps, ct), ct);
        var errors = !changed && previous?.Index == index && previous.Query.Keys == query.Keys ? previous.Errors :
            await Task.Run(() => available.Keys.Select(k => LocalPpModel.Validate(k, scores, index, ct)).ToArray(), ct);
        CheckAccount();
        string summary = string.Join("     /     ", models.Select(m => m.Summary));
        if (rows.Length > 0 && rows[0].Gain == 0)
        {
            var floor = new LocalBest(scores.Best.Concat(scores.Recent)).Threshold;
            if (floor != null)
                notice += $"当前推荐预计不增加 mania 总 PP（第 100 名约 {floor:0.0} pp），按单曲 PP 和成功率排序。";
        }
        int variant = scores.Profile.ForKeys(query.Keys) != null ? query.Keys : 0;
        double? pp = scores.Profile.ForKeys(variant), delta = offline ? null : pp - old?.Profile.ForKeys(variant);
        string total = pp == null ? "" : $"   ·   官网 {(variant == 0 ? "mania" : variant + "K")} {pp:0.00} pp" +
            (delta.HasValue ? $"（较上次 {delta:+0.00;-0.00;0.00}）" : "");
        var latest = scores.Recent.FirstOrDefault(s => query.Keys == 0 ? s.Map.Keys is 4 or 7 : s.Map.Keys == query.Keys);
        string last = latest == null ? "" : $"   ·   最近 {latest.Map.Keys}K {latest.Played:MM-dd HH:mm} " +
            (latest.Passed ? latest.Pp == null ? latest.Percent : Chart.Val(latest.Pp, " pp") : "未通过");
        string status = offline ? "离线" : $"{scores.Checked:HH:mm:ss} " +
            (old != null && changed ? "成绩有变化，已重算" : reuse && !totals ? "成绩无变化" : "已同步");
        return new(query, scores, index, rows, summary, status + last + total, notice, changed, errors);
    }

    static bool Eligible(Chart m) => m is { Id: > 0, Set: > 0, Keys: 4 or 7, Converted: false, Stars: > 0,
        Status: "Ranked" or "Approved" };

    internal static PpRecommendation[] Rank(PpQuery query, LocalScores scores, LibraryIndex index,
        Dictionary<int, LocalPpModel> models, Chart[] catalog, CancellationToken ct)
    {
        var plays = scores.Best.Concat(scores.Recent).ToArray();
        var played = plays.Select(s => s.Map.Id).ToHashSet();
        var best = new LocalBest(plays);
        string[] terms = query.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<PpRecommendation> results = [];
        HashSet<int> seen = [];
        // Prefer official star ratings and object counts. Never persist enriched
        // rows (which may contain local paths) in the online metadata cache.
        foreach (var map in catalog.Concat(plays.Select(s => s.Map)).Concat(index.Maps))
        {
            ct.ThrowIfCancellationRequested();
            if (!models.TryGetValue(map.Keys, out var model) || map.Id <= 0 || map.Converted ||
                map.Stars is not > 0 || !seen.Add(map.Id) || query.HidePlayed && played.Contains(map.Id) ||
                map.Stars < query.MinStars || map.Stars > query.MaxStars) continue;
            var candidate = index.Enrich(map);
            if (!Eligible(candidate) || !terms.All(word => $"{map.Title} {map.Artist} {map.Diff}"
                .Contains(word, StringComparison.OrdinalIgnoreCase))) continue;
            var row = model.Predict(candidate, best);
            if (row.Pass * 100 >= query.MinPass && row.Pass * 100 <= query.MaxPass &&
                row.Record * 100 >= query.MinRecord && row.Record * 100 <= query.MaxRecord) results.Add(row);
        }
        return results.OrderByDescending(r => r.Expected).ThenByDescending(r => r.Gain)
            .ThenByDescending(r => r.PredictedPp * r.Pass * r.Record).ThenBy(r => r.Map.Id).ToArray();
    }
}
