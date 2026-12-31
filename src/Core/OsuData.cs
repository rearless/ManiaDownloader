using System.Net;
using System.Net.Http;

namespace Mania;

internal record OsuProfile(int Id, string Name, string Country, double? Pp, double? Accuracy,
    int GlobalRank, int CountryRank, int PlayCount, int PlaySeconds, double? FourPp = null, double? SevenPp = null)
{
    public double? ForKeys(int keys) => keys switch { 4 => FourPp, 7 => SevenPp, _ => Pp };
}
internal record OsuScore(Chart Map, string Rank, string Mods, double? Accuracy, double? Pp,
    int Combo, DateTime? Played, int Position = 0, long ScoreId = 0, double? PpAccuracy = null, double Rate = 1)
{
    public bool Passed => Rank != "F";
    public string Percent => Accuracy is double n ? $"{100*n:0.00}%" : "—";
    public string Summary => $"{Rank}   ·   {Percent}   ·   {Chart.Val(Pp, " pp")}   ·   {Combo}×   ·   {Mods}"
        + (Position > 0 ? $"   ·   #{Position:N0}" : "");
}

internal sealed partial class OsuAccount
{
    static OsuProfile ParseProfile(JsonElement data)
    {
        var stats = data.Field("statistics");
        if (data.Id("id") <= 0 || data.Text("username") is not { Length: > 0 } name)
            throw new InvalidDataException("官网没有返回有效的玩家资料。");
        double? Variant(string keys) => stats.Field("variants").Items()
            .FirstOrDefault(v => v.Text("variant") == keys && v.Text("mode") is "mania" or null).Num("pp");
        return new(data.Id("id"), name, data.Text("country_code") ?? "", stats.Num("pp"),
            stats.Num("hit_accuracy"), stats.Id("global_rank"), stats.Id("country_rank"),
            stats.Id("play_count"), stats.Id("play_time"), Variant("4k"), Variant("7k"));
    }

    public async Task<OsuProfile> Profile(string input, CancellationToken ct)
    {
        input = input.Trim();
        if (input == "") return ParseProfile(await Get("me/mania", ct));
        bool byId = int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && id > 0;
        string name = input.TrimStart('@');
        if (name.Length is 0 or > 32 || name is "." or ".." || name.Contains('/') || name.Contains('\\'))
            throw new InvalidOperationException("请输入有效的玩家名或数字 ID。");
        string key = byId ? "id" : "username";
        return ParseProfile(await Get($"users/{Uri.EscapeDataString(name)}/mania?key={key}", ct));
    }

    internal static OsuScore ParseScore(JsonElement row, Chart? fallback = null, int position = 0)
    {
        var m = row.Field("beatmap");
        var s = row.Field("beatmapset");
        var map = fallback ?? DirectCatalog.ParseMap(s, m, Source);
        if (map.Id == 0) map = map with { Id = row.Id("beatmap_id") };
        var mods = row.Field("mods").Items().Select(x => x.ValueKind == JsonValueKind.String
            ? x.GetString() : x.Text("acronym")).Where(x => !string.IsNullOrEmpty(x)).ToArray();
        string mod = string.Join(" ", mods);
        double rate = row.Field("mods").Items().Select(x => x.Field("settings").Num("speed_change"))
            .FirstOrDefault(x => x is >= .5 and <= 2) ??
            (mods.Any(x => x is "DT" or "NC") ? 1.5 : mods.Any(x => x is "HT" or "DC") ? .75 : 1);
        var stats = row.Field("statistics");
        double Count(string current, string legacy) => Math.Max(0, stats.Num(current) ?? stats.Num(legacy) ?? 0);
        double perfect = Count("perfect", "count_geki"), great = Count("great", "count_300"),
            good = Count("good", "count_katu"), ok = Count("ok", "count_100"),
            meh = Count("meh", "count_50"), miss = Count("miss", "count_miss");
        double hits = perfect + great + good + ok + meh + miss;
        double? ppAccuracy = hits > 0 ? (320 * perfect + 300 * great + 200 * good + 100 * ok + 50 * meh) / (320 * hits) : null;
        long.TryParse(row.Field("id").ToString(), out long scoreId);
        string rank = row.Field("passed").ValueKind == JsonValueKind.False ? "F" : row.Text("rank") ?? "—";
        var time = row.Text("ended_at") ?? row.Text("created_at");
        DateTime? played = DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
            out var date) ? date.LocalDateTime : null;
        return new(map, rank, mod == "" ? "NM" : mod, row.Num("accuracy"), row.Num("pp"), row.Id("max_combo"), played,
            position, scoreId, ppAccuracy, rate);
    }

    public async Task<OsuScore[]> Scores(int id, bool recent, CancellationToken ct, int offset = 0)
    {
        var path = $"users/{id}/scores/{(recent ? "recent" : "best")}?mode=mania&limit=100&legacy_only=0";
        if (offset > 0) path += $"&offset={offset}";
        var data = await Get(path + (recent ? "&include_fails=1" : ""), ct);
        if (data.ValueKind != JsonValueKind.Array) throw new InvalidDataException("官网成绩格式异常。");
        return data.Items().Select(x => ParseScore(x)).ToArray();
    }

    public async Task<OsuScore?> MyScore(Chart chart, CancellationToken ct)
    {
        try
        {
            var data = await Get($"beatmaps/{chart.Id}/scores/users/{UserId}?mode=mania&legacy_only=0", ct);
            if (data.Field("score").ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("官网没有返回有效的个人成绩。");
            return ParseScore(data.Field("score"), chart, data.Id("position"));
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    public async Task<bool> HasScores(int mapId, CancellationToken ct)
    {
        var data = await Get($"beatmaps/{mapId}/scores/users/{UserId}/all?ruleset=mania&legacy_only=0", ct);
        if (data.Field("scores").ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("官网没有返回有效的成绩列表。");
        return data.Field("scores").GetArrayLength() > 0;
    }

    public async Task<Batch> LookupBeatmap(BeatmapTarget target, CancellationToken ct)
    {
        try
        {
            if (target.SetId > 0)
            {
                var set = await Get($"beatmapsets/{target.SetId}", ct);
                if (set.Id("id") != target.SetId || set.Field("beatmaps").ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("官网返回的谱面组数据异常。");
                var maps = DirectCatalog.ParseSet(set, Source)
                    .Where(m => target.MapId == 0 || m.Id == target.MapId).ToList();
                if (maps.Count > 0) return new(maps, false);
                return new([], false, target.MapId == 0 ? "该谱面组没有 mania 难度。" : "该谱面组中没有找到指定的 mania 难度。");
            }

            var map = await Get($"beatmaps/{target.MapId}", ct);
            var parent = map.Field("beatmapset");
            if (map.Id("id") != target.MapId || parent.Id("id") <= 0)
                throw new InvalidDataException("官网返回的谱面数据异常。");
            if (!DirectCatalog.IsMania(map)) return new([], false, "该链接指向其他游戏模式的难度。");
            return new([DirectCatalog.ParseMap(parent, map, Source)], false);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return new([], false, "官网没有找到该谱面，请检查 SID 或链接。");
        }
    }

    public Task<JsonElement> SearchSets(Filter f, string cursor, CancellationToken ct, bool rankedOnly = false)
    {
        var q = new List<string> { f.Query.Trim() };
        if (f.Keys > 0) q.Add("cs=" + f.Keys);
        void Add(string name, RangePair pair)
        {
            if (pair.Min is double lo) q.Add(name + ">=" + lo.ToString(CultureInfo.InvariantCulture));
            if (pair.Max is double hi) q.Add(name + "<=" + hi.ToString(CultureInfo.InvariantCulture));
        }
        Add("stars", f.Stars);
        Add("bpm", f.Bpm);
        Add("length", f.Seconds);
        Add("od", f.Od);
        var route = Fields.Url("beatmapsets/search", new()
        {
            ["m"] = "3", ["s"] = rankedOnly ? "ranked" : "any", ["q"] = string.Join(" ", q).Trim(), ["cursor_string"] = cursor
        });
        return Get(route, ct);
    }
}

internal sealed class OsuCatalog(OsuAccount account, bool rankedOnly = false) : ICatalog
{
    readonly List<string> cursors = [""];
    public async Task<Batch> Page(Filter f, int page, CancellationToken token)
    {
        if (page < 0 || page >= cursors.Count) throw new InvalidOperationException("分页已过期，请重新搜索。");
        var data = await account.SearchSets(f, cursors[page], token, rankedOnly);
        var sets = data.Field("beatmapsets");
        if (sets.ValueKind != JsonValueKind.Array) throw new InvalidDataException("官网谱面格式异常。");
        var maps = DirectCatalog.ParseSets(sets, OsuAccount.Source);
        var next = data.Text("cursor_string");
        if (cursors.Count > page + 1) cursors.RemoveRange(page + 1, cursors.Count - page - 1);
        bool more = sets.GetArrayLength() > 0 && !string.IsNullOrEmpty(next) && !cursors.Contains(next);
        if (more) cursors.Add(next!);
        return new(maps, more);
    }
}
