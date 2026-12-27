using System.Net;
using System.Net.Http;
using System.Net.Http.Json;

namespace Mania;

internal sealed record PpQuery(string Player, int Keys, string Search = "", bool HidePlayed = false,
    double MinStars = 0, double MaxStars = 15, double MinPass = 20, double MaxPass = 100,
    double MinRecord = 20, double MaxRecord = 100)
{
    public const int PageSize = 20;
    public string KeyLabel => Keys == 0 ? "全部键数" : $"{Keys}K";

    public void Validate(int page)
    {
        if (string.IsNullOrWhiteSpace(Player) || Player.Length > 32 || Player.Any(char.IsControl))
            throw new ArgumentException("请输入 osu! 玩家名。请使用名称，数字 ID 无法查询。");
        if (Keys is not (0 or 4 or 7) || page < 1) throw new ArgumentOutOfRangeException();
        static void Check(string label, double min, double max, int limit)
        {
            if (!(min >= 0 && min <= max && max <= limit))
                throw new ArgumentException($"{label}范围应在 0 到 {limit} 之间，下限不能高于上限。");
        }
        Check("星数", MinStars, MaxStars, 15);
        Check("通过率", MinPass, MaxPass, 100);
        Check("破纪录率", MinRecord, MaxRecord, 100);
    }

    public string Url(int page)
    {
        Validate(page);
        static string Range(double min, double max, int scale = 1) =>
            FormattableString.Invariant($"{min / scale:0.####},{max / scale:0.####}");
        return Fields.Url(AlphaOsu.Api + "self/maps/recommend", new()
        {
            ["current"] = page.ToString(CultureInfo.InvariantCulture), ["pageSize"] = PageSize.ToString(),
            ["gameMode"] = "3", ["rule"] = "4", ["keyCount"] = Keys == 0 ? "4,7" : Keys.ToString(),
            ["difficulty"] = Range(MinStars, MaxStars),
            ["passPercent"] = Range(MinPass, MaxPass, 100),
            ["newRecordPercent"] = Range(MinRecord, MaxRecord, 100),
            ["hidePlayed"] = HidePlayed ? "1" : "0", ["search"] = Search
        });
    }
}

internal sealed record PpRecommendation(Chart Map, string Mods, double? CurrentPp, double? CurrentAccuracy,
    double PredictedPp, double? PredictedAccuracy, double Pass, double Record, double Gain, double Expected,
    bool LowConfidence, string Explanation = "");

internal sealed record PpResults(PpQuery Query, int Page, int Total, bool More, PpRecommendation[] Rows,
    int Skipped, int Unmatched);

// AlphaOSU's web client looks up a public player name. Keep its uid scoped to this
// lookup, separate from the official osu! account, cookies and Tracker credentials.
internal sealed class AlphaOsu(HttpClient? client = null)
{
    internal const string Api = "https://alphaosu.keytoix.vip/api/v1/";
    public const string Website = "https://alphaosu.keytoix.vip/self/pp-recommend";
    static readonly HttpClient shared = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 2_000_000 };
    (string Name, int Id)? lastPlayer;

    async Task<JsonElement> Send(HttpRequestMessage request, CancellationToken ct, bool acknowledgement = false)
    {
        request.Headers.UserAgent.ParseAdd(App.UserAgent);
        using var response = await (client ?? shared).SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new IOException(acknowledgement ? "AlphaOSU 暂时限制同步，请稍后再试。" : "AlphaOSU 请求过于频繁，请稍后再查。");
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var root = doc.RootElement;
        if (root.Field("success").ValueKind != JsonValueKind.True)
            throw new IOException(root.Id("code") switch
            {
                10404 => "找不到该玩家的推荐。请核对玩家名，或确认其 mania 成绩在 AlphaOSU 的训练范围内。",
                10403 => "AlphaOSU 未识别该玩家，请重新查询。",
                10400 => "AlphaOSU 不接受当前条件，请重置筛选后重试。",
                10513 => "AlphaOSU 同步过于频繁，请稍后重试。可以先点「查找 PP 图」读取已有推荐。",
                10503 => "AlphaOSU 暂时无法连接 osu! 官网，请稍后重试。",
                _ => "AlphaOSU 暂时无法提供推荐，请稍后重试。"
            });
        var data = root.Field("data");
        if (acknowledgement)
        {
            if (data.ValueKind == JsonValueKind.False) throw new IOException("AlphaOSU 未能同步该玩家的成绩。");
            return default;
        }
        if (data.ValueKind != JsonValueKind.Object) throw new JsonException();
        return data.Clone();
    }

    public async Task<PpResults> Search(PpQuery query, int page, CancellationToken ct, bool synchronize = false)
    {
        string url = query.Url(page);
        int uid;
        if (!synchronize && page > 1 && lastPlayer is { } last && last.Name == query.Player) uid = last.Id;
        else
        {
            using var login = new HttpRequestMessage(HttpMethod.Post, Api + "login")
            {
                Content = JsonContent.Create(new { username = query.Player })
            };
            var user = await Send(login, ct);
            ct.ThrowIfCancellationRequested();
            if (!int.TryParse(user.Field("uid").ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out uid) || uid <= 0)
                throw new JsonException();
            lastPlayer = (query.Player, uid);
        }
        // AlphaOSU synchronizes mania as a whole. Only the subsequent recommendation
        // request selects 4K or 7K. A refresh can be rate limited, so never retry it.
        if (synchronize)
        {
            using var sync = new HttpRequestMessage(HttpMethod.Post, Api + "self/users/synchronize?gameMode=3")
            {
                Content = JsonContent.Create(new { gameMode = 3 })
            };
            sync.Headers.Add("uid", uid.ToString(CultureInfo.InvariantCulture));
            await Send(sync, ct, acknowledgement: true);
            ct.ThrowIfCancellationRequested();
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("uid", uid.ToString(CultureInfo.InvariantCulture));
        request.Headers.CacheControl = new() { NoCache = true };
        var data = await Send(request, ct);
        ct.ThrowIfCancellationRequested();
        if (data.Field("list").ValueKind != JsonValueKind.Array || data.Field("total").ValueKind != JsonValueKind.Number ||
            !data.Field("total").TryGetInt32(out int total) || total < 0)
            throw new JsonException();
        int skipped = 0, unmatched = 0;
        List<PpRecommendation> rows = [];
        foreach (var row in data.Field("list").EnumerateArray())
        {
            if (ReadRow(row) is not { } item || query.Keys != 0 && item.Map.Keys != query.Keys)
            {
                skipped++;
                continue;
            }
            // An unknown search term can make the service fall back to an unfiltered page.
            if (!row.Text("mapName")!.Contains(query.Search, StringComparison.OrdinalIgnoreCase))
            {
                unmatched++;
                continue;
            }
            rows.Add(item);
        }
        if (rows.Count == 0 && skipped > 0 && unmatched == 0)
            throw new InvalidDataException("无法识别 AlphaOSU 返回的谱面或预测数据，请打开网页版查看。");
        return new(query, page, total, data.Id("next") == page + 1, rows.ToArray(), skipped, unmatched);
    }

    static PpRecommendation? ReadRow(JsonElement row)
    {
        // Only take numeric IDs from known osu! paths. Never fetch a server-supplied URL.
        static int LinkId(string? url, string origin, string suffix = "")
        {
            if (url == null || !url.StartsWith(origin, StringComparison.Ordinal) ||
                !url.EndsWith(suffix, StringComparison.Ordinal) || url.Length <= origin.Length + suffix.Length) return 0;
            return int.TryParse(url.AsSpan(origin.Length, url.Length - origin.Length - suffix.Length),
                NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;
        }
        int id = LinkId(row.Text("mapLink"), "https://osu.ppy.sh/beatmaps/");
        int set = LinkId(row.Text("mapCoverUrl"), "https://assets.ppy.sh/beatmaps/", "/covers/cover.jpg");
        int keys = row.Id("keyCount");
        var name = row.Text("mapName")?.Trim();
        string mods = string.Join("+", row.Field("mod").Items()
            .Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()));
        if (id <= 0 || set <= 0 || keys is not (4 or 7) || string.IsNullOrEmpty(name) ||
            mods.Length == 0 || row.Text("id") != $"{id}/{mods}/{keys}/3" ||
            row.Num("predictPP") is not (>= 0 and double prediction) ||
            row.Num("passPercent") is not (>= 0 and <= 1 and double pass) ||
            row.Num("newRecordPercent") is not (>= 0 and <= 1 and double record) ||
            row.Num("ppIncrement") is not double gain || row.Num("ppIncrementExpect") is not double expected)
            return null;
        int split = name.IndexOf($" - [{keys}K]", StringComparison.OrdinalIgnoreCase);
        if (split < 0) split = name.LastIndexOf(" - ", StringComparison.Ordinal);
        var map = new Chart
        {
            Id = id, Set = set, Keys = keys, Source = $"AlphaOSU · {mods}",
            Title = split > 0 ? name[..split] : name, Diff = split > 0 ? name[(split + 3)..] : "—",
            Stars = row.Num("difficulty"), Bpm = row.Num("bpm"), Seconds = row.Num("length"),
            Ln = row.Num("sliderRatio") * 100
        };
        return new(map, mods, row.Num("currentPP"), row.Num("currentAccuracy"), prediction,
            row.Num("predictAccuracy"), pass, record, gain, expected, row.Field("accurate").ValueKind == JsonValueKind.False);
    }
}
