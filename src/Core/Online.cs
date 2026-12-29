using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace Mania;

public static class Net
{
    static readonly HttpClient http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(12),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(28)
    };
    static readonly SemaphoreSlim search = new(1), covers = new(1);
    static DateTime next, coverTime;
    // Tracker charges one request per difficulty in a detail batch. Gate this
    // separately so an unrelated public search never waits on Tracker's quota.
    static readonly SemaphoreSlim trackerBudget = new(1);
    static readonly Queue<long> trackerTimes = new();
    static async Task ReserveTracker(int cost, CancellationToken ct)
    {
        if (cost is < 1 or > 50) throw new ArgumentOutOfRangeException(nameof(cost));
        await trackerBudget.WaitAsync(ct);
        try
        {
            while (true)
            {
                long now = Environment.TickCount64;
                while (trackerTimes.TryPeek(out var oldest) && now - oldest >= 61000) trackerTimes.Dequeue();
                if (trackerTimes.Count + cost <= 58)
                {
                    for (int i = 0; i < cost; i++) trackerTimes.Enqueue(now);
                    return;
                }
                await Task.Delay((int)(61000 - (now - trackerTimes.Peek())), ct);
            }
        }
        finally { trackerBudget.Release(); }
    }
    public static async Task<byte[]> Fetch(string url, string key, CancellationToken ct, bool image = false, int cost = 1)
    {
        var gate = image ? covers : search;
        for (int i = 0; ; i++)
        {
            if (key.Length > 0) await ReserveTracker(cost, ct);
            await gate.WaitAsync(ct);
            Task<HttpResponseMessage> task;
            try
            {
                var delay = (image ? coverTime : next) - DateTime.UtcNow;
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, ct);
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd(App.UserAgent);
                if (key != "")
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                if (image)
                    coverTime = DateTime.UtcNow.AddMilliseconds(350);
                else
                    next = DateTime.UtcNow.AddMilliseconds(key == "" ? 780 : 1150);
                task = http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            finally { gate.Release(); }
            using var response = await task;
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(10);
                if (wait < TimeSpan.FromSeconds(1))
                    wait = TimeSpan.FromSeconds(1);
                if (image)
                    coverTime = DateTime.UtcNow + wait;
                else
                    next = DateTime.UtcNow + wait;
                if (i >= 1 || wait.TotalSeconds > (key.Length > 0 ? 65 : 30))
                    throw new IOException($"服务限流，请在 {Math.Ceiling(wait.TotalSeconds)} 秒后再试");
                await Task.Delay(wait, ct);
                continue;
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new IOException("Mania Tracker 密钥无效或已被撤销");
            response.EnsureSuccessStatusCode();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(22000);
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var ms = new MemoryStream();
            var b = new byte[32768];
            int n;
            while ((n = await stream.ReadAsync(b, timeout.Token)) > 0)
            {
                if (ms.Length + n > (image ? 3000000 : 12000000))
                    throw new IOException("响应超出大小限制");
                ms.Write(b, 0, n);
            }
            return ms.ToArray();
        }
    }
}
public record Batch(List<Chart> Maps, bool More, string Note = "", TrackerMetadata? Tracker = null);
public record TrackerMetadata(int Number, int PageSize, int Total, bool Capped, int[] SetIds);
public interface ICatalog
{
    Task<Batch> Page(Filter f, int page, CancellationToken token);
}
public static class Fields
{
    public static JsonElement Field(this JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v : default;
    public static double? Num(this JsonElement e, string key) => e.Field(key).ValueKind == JsonValueKind.Number && e.Field(key).TryGetDouble(out var v) && double.IsFinite(v) ? v : null;
    public static int Id(this JsonElement e, string key) => (int)(e.Num(key) ?? 0);
    public static string? Text(this JsonElement e, string key) => e.Field(key).ValueKind == JsonValueKind.String ? e.Field(key).GetString() : null;
    public static IEnumerable<JsonElement> Items(this JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];
    public static string? Status(this JsonElement e) => e.Text("status") switch
    {
        "wip" => "WIP",
        string s => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s),
        _ => null
    };
    public static string Url(string baseUrl, Dictionary<string, string> values) => baseUrl + "?" + string.Join("&", values.Where(p => p.Value != "").Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value)));
}
public class DirectCatalog : ICatalog
{
    public async Task<Batch> Page(Filter f, int page, CancellationToken token)
    {
        List<string> terms = [];
        if (f.Keys > 0)
            terms.Add("beatmaps.cs=" + f.Keys);
        void Range(string k, RangePair range)
        {
            if (range.Min is double a)
                terms.Add("beatmaps." + k + ">=" + a.ToString(CultureInfo.InvariantCulture));
            if (range.Max is double b)
                terms.Add("beatmaps." + k + "<=" + b.ToString(CultureInfo.InvariantCulture));
        }
        Range("difficulty_rating", f.Stars);
        Range("bpm", f.Bpm);
        Range("total_length", f.Seconds);
        Range("accuracy", f.Od);
        var q = (terms.Count > 0 ? "[" + string.Join(" AND ", terms) + "] " : "") + f.Query.Replace("[", " ").Replace("]", " ");
        var stat = string.Join(",", Enumerable.Range(-2, 7).Where(i => f.Status.Contains(LibraryIndex.State(i))));
        var url = Fields.Url("https://osu.direct/api/v2/search", new()
        {
            ["mode"] = "3",
            ["amount"] = "100",
            ["offset"] = (page * 100).ToString(),
            ["status"] = stat,
            ["q"] = q.Trim()
        });
        return Parse(await Net.Fetch(url, "", token));
    }
    public static Batch Parse(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("公开目录返回格式已变化");
        return new(ParseSets(root, "公开目录"), root.GetArrayLength() == 100);
    }
    internal static List<Chart> ParseSets(JsonElement root, string source)
    {
        List<Chart> maps = [];
        foreach (var s in root.EnumerateArray())
        foreach (var m in s.Field("beatmaps").Items())
        {
            if (m.Id("mode_int") != 3 && m.Text("mode") != "mania" || m.Id("id") <= 0 || s.Id("id") <= 0)
                continue;
            maps.Add(ParseMap(s, m, source));
        }
        return maps;
    }
    internal static Chart ParseMap(JsonElement s, JsonElement m, string source)
    {
        double? total = m.Num("count_circles") + m.Num("count_sliders") + m.Num("count_spinners");
        return new()
        {
            Id = m.Id("id"),
            Set = s.Id("id") > 0 ? s.Id("id") : m.Id("beatmapset_id"),
            Keys = m.Id("cs"),
            Title = s.Text("title") ?? "—",
            Artist = s.Text("artist") ?? "—",
            Mapper = s.Text("creator") ?? "—",
            Diff = m.Text("version") ?? "—",
            Stars = m.Num("difficulty_rating"),
            Objects = total > 0 ? (int)total : null,
            Converted = m.Field("convert").ValueKind == JsonValueKind.True,
            Bpm = m.Num("bpm") ?? s.Num("bpm"),
            Ln = total > 0 ? 100 * m.Num("count_sliders") / total : null,
            Od = m.Num("accuracy"),
            Seconds = m.Num("total_length"),
            Status = m.Status() ?? s.Status(),
            Rating = s.Num("rating") is > 0 ? s.Num("rating") : null,
            Plays = (long?)m.Num("playcount"),
            Favs = (long?)s.Num("favourite_count"),
            Date = LibraryIndex.Day(s.Text("submitted_date")),
            RankedDate = LibraryIndex.Day(s.Text("ranked_date")),
            Source = source
        };
    }
}
public class TrackerCatalog(string key) : ICatalog
{
    public async Task<Batch> Page(Filter f, int page, CancellationToken token)
    {
        if (key == "")
            throw new InvalidOperationException("先在软件设置中填入个人 Mania Tracker 密钥");
        Dictionary<string, string> args = new()
        {
            ["page"] = (page + 1).ToString(),
            ["limit"] = TrackerPages.BatchSize.ToString(),
            ["q"] = f.Query
        };
        if (f.Keys > 0)
            args["keys"] = f.Keys.ToString();
        void Range(string k, RangePair range, double divisor = 1)
        {
            if (range.Min is double a)
                args[k + "Min"] = (a / divisor).ToString("0.0###############", CultureInfo.InvariantCulture);
            if (range.Max is double b)
                args[k + "Max"] = (b / divisor).ToString("0.0###############", CultureInfo.InvariantCulture);
        }
        Range("stars", f.Stars);
        Range("length", f.Seconds);
        Range("bpm", f.Bpm);
        Range("od", f.Od);
        Range("lnShare", f.Ln, 100);
        if (f.Keys is 4 or 6 or 7)
            Range("dan", f.Dan);
        args["status"] = string.Join(",", f.Status.Select(s => s is "Pending" or "WIP" or "Approved" ? "other" : s.ToLowerInvariant()).Distinct());
        string? main = FourMainQuery(f);
        if (main != null || f.Role == "主键型" && f.Include.Length > 0 && f.Include.All(PrimaryNames.Contains))
            args["patterns"] = string.Join(",", f.Include.Select(t => t == "Technical" ? "tech" : t.ToLowerInvariant()));
        var pageData = Parse(await Net.Fetch(Fields.Url("https://api.mania-tracker.com/api/public/v1/beatmaps/search", args), key, token));
        if (main != null)
            for (int i = 0; i < pageData.Maps.Count; i++)
                pageData.Maps[i] = FromSinglePattern(pageData.Maps[i], main);
        if (f.Keys is 4 or 0 && NeedsFourDetails(f))
            await LoadFourDetails(pageData.Maps, key, token);
        return pageData;
    }

    static readonly string[] PrimaryNames = ["Jack","Stream","Jumpstream","Handstream","Stamina","Chordjack","Technical","LN"];
    internal static string? FourMainQuery(Filter f) =>
        f.Keys == 4 && f.Include.Length == 1 && f.Role != "次要键型" && PrimaryNames.Contains(f.Include[0])
            ? f.Include[0] : null;
    internal static Chart FromSinglePattern(Chart c, string name)
    {
        // The single primary-pattern search is itself the provenance. Never
        // turn a multi-pattern match or an MSD maximum into a primary label.
        if (c.Keys != 4 || c.Main != null || !PrimaryNames.Contains(name)) return c;
        return c with { Main = name, MainFromSearch = true, Tags = new[] { name }.Union(c.Tags).ToArray() };
    }
    internal static bool NeedsFourDetails(Filter f) =>
        f.Strength.Active || f.Exclude.Any(PrimaryNames.Contains) ||
        f.Include.Length > 0 && (f.Role == "次要键型" ||
            FourMainQuery(f) == null && (f.Role == "主键型" || f.Include.Any(PrimaryNames.Contains)));

    static readonly Dictionary<(int set,int id), (long stamp,JsonElement data)> chartCache = [];
    internal static async Task LoadFourDetails(List<Chart> maps, string key, CancellationToken token)
    {
        if (key == "") throw new InvalidOperationException("请在设置中填写 Mania Tracker 个人密钥");
        var targets = maps.Where(c => c.Keys == 4 && c.Id > 0 && c.Set > 0)
            .Select(c => (c.Set,c.Id)).Distinct().ToArray();
        var rows = new Dictionary<int, JsonElement>();
        lock (chartCache)
            foreach (var target in targets)
                if (chartCache.TryGetValue(target, out var hit) && Environment.TickCount64 - hit.stamp < 540000)
                    rows[target.Id] = hit.data;
        var missing = targets.Where(t => !rows.ContainsKey(t.Id)).ToArray();
        foreach (var chunk in missing.Chunk(25))
        {
            token.ThrowIfCancellationRequested();
            string url = "https://api.mania-tracker.com/api/public/v1/beatmaps?ids=" + string.Join(",", chunk.Select(t => t.Id));
            var bytes = await Net.Fetch(url, key, token, cost: chunk.Length);
            using var doc = JsonDocument.Parse(bytes);
            var details = doc.RootElement.Field("beatmaps");
            if (details.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Tracker 4K 详情格式异常");
            foreach (var m in details.Items())
            {
                var id = (m.Id("beatmapsetId"), m.Id("beatmapId"));
                if (m.Id("keyCount") != 4 || !chunk.Contains(id)) continue;
                var detail = m.Clone();
                rows[id.Item2] = detail;
                lock (chartCache)
                {
                    if (chartCache.Count >= 600) chartCache.Remove(chartCache.Keys.First());
                    chartCache[id] = (Environment.TickCount64,detail);
                }
            }
        }
        ApplyFourDetails(maps,rows);
    }

    static Dictionary<string, double> Strengths(JsonElement m)
    {
        Dictionary<string,double> values = [];
        if (m.Field("patternStrengths").ValueKind == JsonValueKind.Object)
            foreach (var p in m.Field("patternStrengths").EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDouble(out double v) && v is >= 0 and <= 1)
                    values[Chart.Canon(p.Name)] = v * 100;
        return values;
    }

    internal static void ApplyFourDetails(List<Chart> maps, Dictionary<int, JsonElement> rows)
    {
        for (int i = 0; i < maps.Count; ++i)
        {
            var c = maps[i];
            if (c.Keys != 4 || !rows.TryGetValue(c.Id, out var m) || m.Id("beatmapsetId") != c.Set ||
                m.Id("keyCount") != 4 || m.Field("analyzed").ValueKind == JsonValueKind.False) continue;
            string? primary = m.Text("primaryPattern");
            string? main = string.IsNullOrWhiteSpace(primary) ? c.Main : Chart.Canon(primary);
            var raw = m.Field("patterns").Items().Concat(m.Field("skillsets").Items())
                .Select(t => t.ToString()).Concat(c.Raw).ToList();
            if (!string.IsNullOrWhiteSpace(primary)) raw.Insert(0, primary);
            if (m.Field("vibro").ValueKind == JsonValueKind.True) raw.Add("vibro");
            var tags = raw.Select(Chart.Canon).ToList();
            if (main != null) tags.Insert(0,main);
            if (m.Field("lnChart").ValueKind == JsonValueKind.True) tags.Add("LN");
            var strengths = Strengths(m);
            maps[i] = c with
            {
                Main = main, MainFromSearch = c.MainFromSearch && string.IsNullOrWhiteSpace(primary), Tags = tags.Distinct().ToArray(), Raw = raw.Distinct().ToArray(),
                Strength = strengths.Count == 0 ? c.Strength : strengths,
                Dan = c.Dan ?? m.Field("dan").Num("value"), DanName = c.DanName ?? m.Field("dan").Text("label"),
                Ln = c.Ln ?? m.Num("lnShare") * 100
            };
        }
    }
    public static Batch Parse(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        if (root.Field("sets").ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Tracker 返回格式已变化");
        List<Chart> maps = [];
        foreach (var s in root.Field("sets").Items())
        foreach (var m in s.Field("beatmaps").Items())
        {
            var raw = m.Field("patterns").Items().Concat(m.Field("skillsets").Items()).Select(t => t.ToString()).ToList();
            if (m.Field("vibro").ValueKind == JsonValueKind.True)
                raw.Add("vibro");
            var primary = m.Text("primaryPattern") ?? (m.Id("keyCount") == 4 ? "" : m.Field("patterns").Items().FirstOrDefault().ToString());
            if (primary != "")
                raw.Insert(0, primary);
            var strengths = Strengths(m);
            var dan = m.Field("dan");
            maps.Add(new()
            {
                Id = m.Id("beatmapId"),
                Set = s.Id("beatmapsetId"),
                Keys = m.Id("keyCount"),
                Title = s.Text("title") ?? "—",
                Artist = s.Text("artist") ?? "—",
                Mapper = s.Text("creator") ?? "—",
                Diff = m.Text("version") ?? "—",
                Stars = m.Num("stars"),
                Bpm = m.Num("bpm"),
                Ln = m.Num("lnShare") * 100,
                Od = m.Num("od"),
                Seconds = m.Num("length"),
                Status = m.Status(),
                Plays = (long?)m.Num("playCount"),
                Date = LibraryIndex.Day(s.Text("submittedDate")),
                RankedDate = LibraryIndex.Day(s.Text("rankedDate")),
                Dan = dan.Num("value"),
                DanName = dan.Text("label"),
                Raw = raw.Distinct().ToArray(),
                Tags = raw.Select(Chart.Canon).Distinct().ToArray(),
                Main = primary == "" ? null : Chart.Canon(primary),
                Strength = strengths,
                Source = "Mania Tracker"
            });
        }
        var meta = new TrackerMetadata(root.Id("page"), root.Id("pageSize"), root.Id("total"),
            root.Field("totalCapped").ValueKind == JsonValueKind.True,
            root.Field("sets").Items().Select(s => s.Id("beatmapsetId")).ToArray());
        return new(maps, meta.Number * meta.PageSize < meta.Total,
            meta.Capped ? "Tracker 最多返回 5,000 组" : "", meta);
    }
}
