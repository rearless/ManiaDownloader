using System.Net;
using System.Net.Http;

namespace Mania;

// Only single-difficulty text and SayoBot metadata are accepted. These requests
// do not share credentials, cookies or redirect policy with any other service.
internal sealed class ChartClient(HttpClient http, TimeSpan interval)
{
    public static readonly ChartClient Shared = new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(12), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }), TimeSpan.FromSeconds(1));

    sealed class Endpoint
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public DateTimeOffset Next, RetryAt;
    }
    readonly Endpoint official = new(), sayo = new();
    public const int Limit = 16 * 1024 * 1024;

    // When every selected source is cooling down, wait once instead of using up
    // the queue's retry budget without sending a request. Cached charts bypass this.
    public async Task WaitForSource(ChartRoute route, CancellationToken ct)
    {
        var ready = route switch
        {
            ChartRoute.OfficialOnly => official.RetryAt,
            ChartRoute.SayoOnly => sayo.RetryAt,
            _ => official.RetryAt < sayo.RetryAt ? official.RetryAt : sayo.RetryAt
        };
        var delay = ready - DateTimeOffset.UtcNow;
        if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
    }

    public Task<byte[]> Official(int id, CancellationToken ct) =>
        Get(official, new Uri($"https://osu.ppy.sh/osu/{id}"), null, ct);

    public Task<byte[]> SayoFile(int set, string name, CancellationToken ct) =>
        Get(sayo, new Uri($"https://dl.sayobot.cn/beatmaps/files/{set}/{Uri.EscapeDataString(name)}"), name, ct);

    public async Task<JsonElement> Metadata(int set, CancellationToken ct)
    {
        var bytes = await Get(sayo, new Uri($"https://api.sayobot.cn/v2/beatmapinfo?0={set}"), null, ct);
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var result = doc.RootElement;
            if (result.Num("status") != 0 || result.Field("data").Id("sid") != set)
                throw new InvalidDataException("未收录这个谱面组");
            return result.Field("data").Clone();
        }
        catch (JsonException) { throw new IOException("谱面详情响应异常"); }
    }

    async Task<byte[]> Get(Endpoint source, Uri url, string? name, CancellationToken ct)
    {
        bool metadata = source == sayo && name == null;
        for (int redirects = 0; redirects <= 3; redirects++)
        {
            if (name != null && !SayoCharts.ChartAddress(url, name))
                throw new InvalidDataException("谱面地址不匹配");
            await source.Gate.WaitAsync(ct);
            try
            {
                // Skip a rate-limited source immediately so its cooldown cannot block the other one.
                var now = DateTimeOffset.UtcNow;
                if (source.RetryAt > now)
                    throw new IOException($"暂不可用，{Math.Ceiling((source.RetryAt - now).TotalSeconds)} 秒后可重试");
                if (source.Next > now) await Task.Delay(source.Next - now, ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(32));
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd("ManiaDownloader/1.9");
                source.Next = DateTimeOffset.UtcNow + interval;
                using var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                int status = (int)response.StatusCode;
                if (name != null && status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    url = new Uri(url, location);
                    continue;
                }
                if (status is 429 or 503)
                {
                    var wait = response.Headers.RetryAfter;
                    var seconds = (wait?.Delta ?? (wait?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(20)).TotalSeconds;
                    source.RetryAt = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(seconds, 2, 86400));
                    throw new IOException($"暂时限流（HTTP {status}）");
                }
                if (status is >= 300 and < 500 && status != 408)
                    throw new InvalidDataException($"HTTP {status}");
                response.EnsureSuccessStatusCode();
                var mime = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
                if (status != 200 || response.Content.Headers.ContentLength > Limit ||
                    !(metadata && mime is "text/html" or "application/json") &&
                    mime is not (null or "text/plain" or "application/octet-stream" or "binary/octet-stream"))
                    throw new InvalidDataException("响应格式或大小异常");
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var data = new MemoryStream();
                byte[] buffer = new byte[32768];
                int n;
                while ((n = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    if (data.Length + n > Limit) throw new InvalidDataException("谱面超过 16 MiB");
                    data.Write(buffer, 0, n);
                    if (!metadata && data.Length >= 32 && data.Length - n < 32 &&
                        data.GetBuffer().AsSpan(0, 32).IndexOf("osu file format"u8) < 0)
                        throw new InvalidDataException("未返回 .osu 文本");
                }
                return data.ToArray();
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
            {
                source.RetryAt = DateTimeOffset.UtcNow.AddSeconds(15);
                throw;
            }
            finally { source.Gate.Release(); }
        }
        throw new InvalidDataException("重定向过多");
    }
}
