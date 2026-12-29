using System.Net;
using System.Net.Http;

namespace Mania;

public sealed record PackPlan(string Provider, string Folder, bool Import, bool Fallback, bool Video,
    bool ImportAfterDownloads = false)
{
    [JsonIgnore] public bool Browser => Provider == "browser";
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        ["sayobot"] = "小夜 Sayobot", ["osudirect"] = "osu.direct", ["nekoha"] = "Nekoha Mirror",
        ["catboy"] = "Catboy", ["nerinyan"] = "Nerinyan", ["hinai"] = "Hinai", ["browser"] = "osu! 官网（浏览器）"
    };

    public IEnumerable<string> Sources()
    {
        if (Browser || !Names.ContainsKey(Provider)) yield break;
        yield return Provider;
        if (!Fallback) yield break;
        foreach (var id in Names.Keys)
            if (id != Provider && id is not ("browser" or "hinai")) yield return id;
    }
    public void Validate(Settings s)
    {
        if (!Names.ContainsKey(Provider)) throw new InvalidDataException("请选择下载源");
        if (Browser)
        {
            if (!Path.IsPathFullyQualified(Folder) || !Directory.Exists(Folder) || Transfer.Inside(Folder, s.DataFolder))
                throw new IOException("请选择有效的浏览器下载目录");
        }
        else Transfer.Validate(s with { Destination = Folder });
    }
    public void Resolve(Job j, LibraryIndex index)
    {
        // The inbox may have moved since this file arrived. Keep the exact path
        // as a candidate until CheckArrivals verifies it again off the UI thread.
        string received = Browser && Import && j.Output == j.ImportFile ? j.ImportFile : "";
        j.ImportWhenReady = Import;
        j.ImportFile = received;
        j.Source = j.Validator = "";
        j.MissingAudio = "";
        j.NeedsFullPack = false;
        j.Done = j.Total = j.Retries = 0;
        j.Output = Browser ? received : Path.Combine(Folder, j.Map.Set + ".osz");
        if (j.Modes().All(index.InLazer) || !Import && j.Modes().All(index.Has) && !File.Exists(j.Output))
        {
            j.State = "已跳过";
            j.Message = "已在本地谱库";
            return;
        }
        j.State = Browser ? "待获取" : "排队中";
        j.Message = received != "" ? "等待复核已接收的 .osz" :
            Browser ? "点击官网，在浏览器中保存 .osz" : $"等待下载 · {Names[Provider]}";
    }
}

// Per-batch archive downloads are independent of chart-only and WebDAV requests.
internal sealed class PackClient(HttpClient http, TimeSpan interval)
{
    internal static readonly PackClient Shared = new(new HttpClient(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }), TimeSpan.FromSeconds(1));
    const int Limit = 256 * 1024 * 1024;
    readonly Dictionary<string, DownloadThrottle> limits =
        PackPlan.Names.Keys.ToDictionary(id => id, _ => new DownloadThrottle(interval));

    internal static Uri Address(string id, int set, bool video)
    {
        if (set <= 0) throw new InvalidDataException("缺少谱面组 ID");
        return new Uri(id switch
        {
            "sayobot" => $"https://dl.sayobot.cn/beatmaps/download/{(video ? "full" : "novideo")}/{set}",
            "osudirect" => $"https://osu.direct/api/d/{set}" + (video ? "" : "?noVideo=true"),
            "nekoha" => $"https://mirror.nekoha.moe/api/download/{set}" + (video ? "" : "?noVideo=1"),
            "catboy" => $"https://catboy.best/d/{set}" + (video ? "" : "?novideo=true"),
            "nerinyan" => $"https://api.nerinyan.moe/d/{set}" + (video ? "" : "?noVideo=true"),
            "hinai" => $"https://mirror.hinamizawa.ai/api/v1/hinai/d/{set}" + (video ? "" : "?novideo=true"),
            _ => throw new InvalidDataException("未知谱包来源")
        });
    }
    internal static bool Allowed(string id, Uri url)
    {
        string host = id switch
        {
            "sayobot" => "sayobot.cn", "osudirect" => "osu.direct", "nekoha" => "nekoha.moe",
            "catboy" => "catboy.best", "nerinyan" => "nerinyan.moe", "hinai" => "hinamizawa.ai", _ => ""
        };
        return host != "" && url.IsAbsoluteUri && url.Scheme == "https" && url.UserInfo == "" &&
            url.Fragment == "" && (url.Port == 443 || id == "sayobot" && url.Port == 25225) &&
            (url.IdnHost == host || url.IdnHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));
    }
    async Task Receive(Job job, string id, bool video, FileStream output, CancellationToken ct)
    {
        var url = Address(id, job.Map.Set, video);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        for (int hop = 0; hop <= 4; hop++)
        {
            if (!Allowed(id, url)) throw new InvalidDataException("拒绝跨站跳转");
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(App.UserAgent);
            idle.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, idle.Token);
            int status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                url = new Uri(url, location);
                continue;
            }
            if (status is 429 or 503)
            {
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromSeconds(30);
                limits[id].Defer(delay);
            }
            response.EnsureSuccessStatusCode();
            var headers = response.Content.Headers;
            var mime = headers.ContentType?.MediaType?.ToLowerInvariant();
            bool json = mime == "application/json";
            int limit = json ? 64 * 1024 * 1024 : Limit;
            if (status != 200 || headers.ContentLength > limit || headers.ContentLength == 0 ||
                mime is "text/html" or "text/plain" || headers.ContentEncoding.Count > 0)
                throw new InvalidDataException("响应类型或大小异常");
            job.Total = headers.ContentLength ?? 0;
            await using var stream = await response.Content.ReadAsStreamAsync(idle.Token);
            using var wrapper = json ? new MemoryStream() : null;
            var buffer = new byte[81920];
            while (true)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(15));
                int read;
                try { read = await stream.ReadAsync(buffer, idle.Token); }
                catch (IOException e) { throw new HttpRequestException("读取中断", e); }
                if (read == 0) break;
                if (job.Done + read > limit) throw new InvalidDataException("响应过大");
                if (wrapper != null) wrapper.Write(buffer, 0, read);
                else await output.WriteAsync(buffer.AsMemory(0, read), ct);
                job.Done += read;
            }
            if (job.Total > 0 && job.Done != job.Total) throw new InvalidDataException("下载不完整");
            if (wrapper != null) DecodeWrapper(wrapper, output, ct);
            job.Total = job.Done;
            return;
        }
        throw new InvalidDataException("重定向次数过多");
    }

    static void DecodeWrapper(MemoryStream data, Stream output, CancellationToken ct)
    {
        var reader = new Utf8JsonReader(data.GetBuffer().AsSpan(0, (int)data.Length));
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("data")) continue;
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) break;
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (reader.TokenType == JsonTokenType.EndArray) return;
                if (reader.TokenType != JsonTokenType.Number || !reader.TryGetByte(out byte b)) break;
                output.WriteByte(b);
            }
            break;
        }
        throw new InvalidDataException("镜像未返回有效的谱包数据");
    }

    internal async Task Download(Job job, Settings settings, CancellationToken ct)
    {
        var plan = job.Pack ?? throw new InvalidDataException("缺少下载源");
        plan.Validate(settings);
        if (plan.Browser || job.Map.Set <= 0 || job.Output != Path.Combine(plan.Folder, job.Map.Set + ".osz"))
            throw new InvalidDataException("请重新选择下载位置");
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(plan.Folder);
        if (File.Exists(job.Output))
        {
            var info = new FileInfo(job.Output);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > Limit)
                throw new InvalidDataException("同名文件不可用，未覆盖");
            Transfer.VerifyTarget(job, Archive.Read(job.Output, false, true, ct));
            job.Message = "已校验并复用现有谱包";
            return;
        }
        var failures = new List<string>();
        bool unavailable = true;
        var sources = plan.Sources().ToArray();
        // Another worker can receive a 429 while we wait for a start slot.
        // If no source has been tried, wait for the first one to recover.
        for (int i = 0; i < sources.Length; i++)
        {
            var id = sources[i];
            var label = PackPlan.Names[id];
            job.Message = $"等待下载 · {label}";
            if (!await limits[id].TryStart(ct))
            {
                if (i == sources.Length - 1 && failures.Count == 0)
                {
                    var ready = sources.Min(source => limits[source].RetryAt);
                    job.Message = $"等待下载源恢复 · {ready.ToLocalTime():HH:mm:ss}";
                    var delay = ready - DateTimeOffset.UtcNow;
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
                    i = -1;
                }
                continue;
            }
            job.Message = failures.Count == 0 ? $"正在下载 · {label}" : $"正在换源 · {label}";
            job.Done = job.Total = 0;
            var tmp = job.Output + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                await using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                    await Receive(job, id, plan.Video, output, ct);
                ct.ThrowIfCancellationRequested();
                job.Message = $"正在校验 · {label}";
                Transfer.VerifyTarget(job, Archive.Read(tmp, false, true, ct));
                await Transfer.Publish(job, tmp, ct);
                job.Message = $"已校验 · {label}";
                return;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidDataException or UriFormatException or JsonException)
            {
                ct.ThrowIfCancellationRequested();
                if (e is OperationCanceledException or HttpRequestException { StatusCode: null })
                    limits[id].Defer(TimeSpan.FromSeconds(15));
                if (e is InvalidDataException or JsonException or UriFormatException ||
                    e is HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone }) unavailable = false;
                var reason = e switch
                {
                    HttpRequestException or OperationCanceledException => SayoCharts.Error(e),
                    InvalidDataException => e.Message,
                    _ => "响应无效"
                };
                failures.Add($"{label} {reason}");
            }
            finally { File.Delete(tmp); }
        }
        var message = string.Join("  /  ", failures);
        if (unavailable) throw new IOException(message);
        throw new InvalidDataException(message);
    }
}
