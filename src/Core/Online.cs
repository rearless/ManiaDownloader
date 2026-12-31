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
    static readonly RequestGate search = new(), covers = new(), tracker = new();
    internal static int TrackerWaitSeconds => tracker.WaitSeconds;
    internal static bool CanPrefetchTracker => tracker.CanPrefetch;
    internal static bool CanPrepareTracker => tracker.CanPrepare;

    // Check spacing, Retry-After and the rolling budget together at send time.
    // A waiting request must see any new backoff from an earlier response.
    internal sealed class RequestGate
    {
        const int Budget = 58, WindowMs = 61000;
        readonly Queue<long> charges = new();
        readonly SemaphoreSlim turn = new(1);
        long next, serialUntil;
        public bool CanPrefetch { get { lock (charges) return Environment.TickCount64 >= serialUntil; } }
        // Leave room for explicit requests when speculative searches are active.
        public bool CanPrepare
        {
            get
            {
                lock (charges)
                {
                    long now = Environment.TickCount64;
                    return now >= serialUntil && charges.Count(t => now - t < WindowMs) < Budget - 8;
                }
            }
        }
        public int WaitSeconds
        {
            get
            {
                lock (charges)
                {
                    long slot = charges.Count == Budget ? Math.Max(next, charges.Peek() + WindowMs) : next;
                    return (int)Math.Max(0, (slot - Environment.TickCount64 + 999) / 1000);
                }
            }
        }

        public void BackOff(long until)
        {
            lock (charges)
            {
                next = Math.Max(next, until);
                // Give a busy Tracker a minute of serial requests after retry.
                serialUntil = Math.Max(serialUntil, until + WindowMs);
            }
        }

        internal long DelayOrReserve(long now, int spacing, int cost)
        {
            lock (charges)
            {
                while (charges.TryPeek(out long oldest) && now - oldest >= WindowMs) charges.Dequeue();
                if (now < next) return next - now;
                if (charges.Count + cost > Budget) return charges.Peek() + WindowMs - now;
                for (int i = 0; i < cost; i++) charges.Enqueue(now);
                next = now + spacing;
                return 0;
            }
        }

        public async Task Wait(int spacing, int cost, CancellationToken ct)
        {
            await turn.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    long ms = DelayOrReserve(Environment.TickCount64, spacing, cost);
                    if (ms == 0) return;
                    await Task.Delay((int)Math.Min(ms, int.MaxValue), ct).ConfigureAwait(false);
                }
            }
            finally { turn.Release(); }
        }
    }
    internal static bool TransientFailure(Exception e) => e is OperationCanceledException
        or HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded }
        or HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError, InnerException: IOException }
        or HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded };

    enum RequestKind { Standard, Image, TrackerSearch, Player }

    public static Task<byte[]> Fetch(string url, string key, CancellationToken ct, bool image = false, int cost = 1,
        bool trackerSearch = false, Action<ReadOnlyMemory<byte>>? onPause = null, bool retry = true)
        => FetchCore(http, url, key, ct, image ? RequestKind.Image : trackerSearch ? RequestKind.TrackerSearch : RequestKind.Standard,
            cost, onPause, retry);

    internal static Task<byte[]> FetchPlayer(string url, string key, CancellationToken ct, HttpClient? client = null)
        => FetchCore(client ?? http, url, key, ct, RequestKind.Player);

    static async Task<byte[]> FetchCore(HttpClient client, string url, string key, CancellationToken ct, RequestKind kind,
        int cost = 1, Action<ReadOnlyMemory<byte>>? onPause = null, bool retry = true)
    {
        bool image = kind == RequestKind.Image;
        var gate = key.Length > 0 ? tracker : image ? covers : search;
        int spacing = image ? 350 : kind == RequestKind.TrackerSearch ? 500 : key == "" ? 780 : 1150;
        if (key.Length > 0 && (cost is < 1 or > 50)) throw new ArgumentOutOfRangeException(nameof(cost));
        for (int i = 0; ; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            // Share one HTTP/2 connection across the profile and its three sections.
            // Fall back to HTTP/1.1 on the second player attempt.
            bool firstPlayerAttempt = kind == RequestKind.Player && i == 0;
            if (kind == RequestKind.TrackerSearch || firstPlayerAttempt)
            {
                req.Version = HttpVersion.Version20;
                req.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
            }
            req.Headers.UserAgent.ParseAdd(App.UserAgent);
            if (key != "")
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            await gate.Wait(spacing, key == "" ? 0 : cost, ct).ConfigureAwait(false);
            try
            {
                // Start the network deadline only after the shared rate limiter admits us.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (firstPlayerAttempt) timeout.CancelAfter(TimeSpan.FromSeconds(12));
                using var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead,
                    firstPlayerAttempt ? timeout.Token : ct).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    var wait = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(10);
                    if (wait < TimeSpan.FromSeconds(1))
                        wait = TimeSpan.FromSeconds(1);
                    gate.BackOff(Environment.TickCount64 + (long)Math.Ceiling(wait.TotalMilliseconds));
                    if (!retry || i >= 1 || wait.TotalSeconds > (key.Length > 0 ? 65 : 30))
                        throw new IOException($"服务限流，请在 {Math.Ceiling(wait.TotalSeconds)} 秒后再试");
                    await Task.Delay(wait, ct);
                    continue;
                }
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    throw new IOException("Mania Tracker 密钥无效或已被撤销");
                response.EnsureSuccessStatusCode();
                if (!firstPlayerAttempt) timeout.CancelAfter(22000);
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                return await ReadBody(stream, image ? 3000000 : 12000000, timeout.Token, onPause);
            }
            catch (Exception e) when (firstPlayerAttempt && !ct.IsCancellationRequested && (TransientFailure(e) ||
                e is HttpRequestException { HttpRequestError: HttpRequestError.HttpProtocolError or HttpRequestError.VersionNegotiationError }))
            {
                // The next iteration reserves a fresh slot and shares the 429/503 retry budget.
            }
        }
    }

    internal static async Task<byte[]> ReadBody(Stream stream, int limit, CancellationToken ct,
        Action<ReadOnlyMemory<byte>>? onPause)
    {
        using var ms = new MemoryStream();
        var b = new byte[32768];
        long nextProbe = 2048;
        while (true)
        {
            var read = stream.ReadAsync(b, ct);
            int n;
            if (onPause != null && !read.IsCompleted && ms.Length >= nextProbe && ms.Length <= 262144)
            {
                // Don't delay a fast response. Inspect complete groups only if
                // the next network read is already taking a noticeable time.
                var pending = read.AsTask();
                await Task.WhenAny(pending, Task.Delay(45, ct)).ConfigureAwait(false);
                if (!pending.IsCompleted && !ct.IsCancellationRequested)
                {
                    nextProbe = ms.Length * 2;
                    onPause(ms.GetBuffer().AsMemory(0, (int)ms.Length));
                }
                n = await pending.ConfigureAwait(false);
            }
            else n = await read.ConfigureAwait(false);
            if (n == 0) return ms.ToArray();
            if (ms.Length + n > limit) throw new IOException("响应超出大小限制");
            ms.Write(b, 0, n);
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
    internal static List<Chart> ParseSets(JsonElement root, string source) =>
        root.EnumerateArray().SelectMany(s => ParseSet(s, source)).ToList();

    internal static bool IsMania(JsonElement map) => map.Id("mode_int") == 3 || map.Text("mode") == "mania";

    internal static IEnumerable<Chart> ParseSet(JsonElement s, string source)
    {
        if (s.Id("id") <= 0) yield break;
        foreach (var m in s.Field("beatmaps").Items())
            if (IsMania(m) && m.Id("id") > 0)
                yield return ParseMap(s, m, source);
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
public partial class TrackerCatalog(string key, bool retry = true) : ICatalog
{
    internal Func<string, string, CancellationToken, Action<ReadOnlyMemory<byte>>?, Task<byte[]>> FetchPage { get; init; } =
        (url, secret, ct, onPause) => Net.Fetch(url, secret, ct, trackerSearch: true, onPause: onPause, retry: retry);

    internal static string SearchUrl(Filter f, int page)
    {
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
        args["status"] = string.Join(",", f.Status.Select(s => s is "Pending" or "WIP" or "Approved" ? "other" : s.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal));
        if (FourMainQuery(f) != null || f.Role == "主键型" && f.Include.Length > 0 && f.Include.All(PrimaryNames.Contains))
            args["patterns"] = string.Join(",", f.Include.Select(t => t == "Technical" ? "tech" : t.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal));
        return Fields.Url("https://api.mania-tracker.com/api/public/v1/beatmaps/search", args);
    }

    public Task<Batch> Page(Filter f, int page, CancellationToken token) => Page(f, page, token, null);

    internal async Task<Batch> Page(Filter f, int page, CancellationToken token, Action<Batch>? preview)
    {
        if (key == "")
            throw new InvalidOperationException("先在软件设置中填入个人 Mania Tracker 密钥");
        var url = SearchUrl(f, page);
        bool details = f.Keys is 4 or 0 && NeedsFourDetails(f);
        string? main = FourMainQuery(f);
        void OnPause(ReadOnlyMemory<byte> data)
        {
            if (preview == null) return;
            var rows = ReadPrefix(data.Span);
            if (rows.Count == 0) return;
            ApplyMain(rows, main);
            preview(new(rows, true));
            preview = null;
        }
        Action<ReadOnlyMemory<byte>>? partial = preview == null || details ? null : OnPause;
        byte[] bytes;
        try { bytes = await FetchPage(url, key, token, partial); }
        catch (Exception e) when (retry && !token.IsCancellationRequested && Net.TransientFailure(e))
        {
            // Retry one timeout or dropped connection through the same rate limiter.
            await Task.Delay(500, token);
            bytes = await FetchPage(url, key, token, partial);
        }
        var pageData = Parse(bytes);
        ApplyMain(pageData.Maps, main);
        if (details)
            await LoadFourDetails(pageData.Maps, key, token);
        return pageData;
    }

    static void ApplyMain(List<Chart> maps, string? main)
    {
        if (main == null) return;
        for (int i = 0; i < maps.Count; i++) maps[i] = FromSinglePattern(maps[i], main);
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
        foreach (var s in root.Field("sets").Items()) ParseSet(s, maps);
        var meta = new TrackerMetadata(root.Id("page"), root.Id("pageSize"), root.Id("total"),
            root.Field("totalCapped").ValueKind == JsonValueKind.True,
            root.Field("sets").Items().Select(s => s.Id("beatmapsetId")).ToArray());
        return new(maps, meta.Number * meta.PageSize < meta.Total,
            meta.Capped ? "Tracker 最多返回 5,000 组" : "", meta);
    }
    static void ParseSet(JsonElement s, List<Chart> maps)
    {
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
    }
}
