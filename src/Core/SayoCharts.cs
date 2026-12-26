using System.IO.Compression;
using System.Net;
using System.Net.Http;

namespace Mania;

// SayoBot supplies only text gameplay data. Audio is read only from the selected local folder.
public static class SayoCharts
{
    const int Limit = 16 * 1024 * 1024;
    static readonly HttpClient client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(12), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    });
    static readonly SemaphoreSlim gate = new(1);
    static DateTimeOffset next;
    public static string Root(Settings s) => Path.Combine(s.Destination, "SayoBot");
    static string Folder(Job j, Settings s) => Path.Combine(Root(s), j.Map.Set.ToString());
    static int[] Ids(Job j) => j.Requested.Append(j.Map.Id).Where(n => n > 0).Distinct().Order().ToArray();
    public static string Waiting(Job j) => j.NeedsFullPack
        ? $"已存 {j.SheetCount} 张 .osu  ·  无单一主音频，需匹配完整 .osz"
        : $"已存 {j.SheetCount} 张 .osu  ·  缺少 {j.Map.Set}\\{j.MissingAudio}";
    public static string Error(Exception e) => e switch
    {
        HttpRequestException h => h.StatusCode.HasValue ? $"SayoBot 返回 HTTP {(int)h.StatusCode}" : "无法连接 SayoBot，请检查网络",
        OperationCanceledException => "SayoBot 请求超时",
        _ => e.Message
    };

    public static void Plan(Job j, Settings s)
    {
        if (j.Map.Set <= 0 || j.Map.Id <= 0) return;
        if (j.SheetFolder != Folder(j, s) || j.SheetCount != Ids(j).Length)
        {
            j.MissingAudio = "";
            j.NeedsFullPack = false;
        }
        if (j.NeedsFullPack)
        {
            j.Message = Waiting(j);
            return;
        }
        if (j.MissingAudio != "")
        {
            j.Message = Waiting(j);
            if (s.SayoMusic == "") return;
        }
        if (!s.SayoEnabled) return;
        j.Sayo = true;
        j.Source = "";
        j.Output = Path.Combine(s.Destination, j.Map.Set + ".osz");
        j.State = "排队中";
        j.Message = "SayoBot · 等待匹配谱面";
        j.Retries = 0;
        j.Done = j.Total = 0;
    }

    public static bool ChartAddress(Uri url, string name) =>
        url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.Port is 443 or 25225 &&
        url.UserInfo == "" && url.Query == "" && url.Fragment == "" &&
        url.IdnHost.EndsWith(".sayobot.cn", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".osu", StringComparison.Ordinal) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        Uri.UnescapeDataString(url.Segments[^1]) == name;

    static async Task<byte[]> Get(Uri url, string? name, CancellationToken ct)
    {
        for (int redirects = 0; redirects <= 3; redirects++)
        {
            if (name != null && !ChartAddress(url, name))
                throw new InvalidDataException("SayoBot 谱面地址不匹配");
            await gate.WaitAsync(ct);
            try
            {
                var delay = next - DateTimeOffset.UtcNow;
                if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(32));
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd("ManiaDownloader/1.5");
                next = DateTimeOffset.UtcNow.AddSeconds(1);
                using var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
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
                    next = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(seconds, 2, 86400));
                    throw new IOException("SayoBot 暂时限流，请稍后重试");
                }
                if (status is 400 or 404 or 410)
                    throw new InvalidDataException($"SayoBot 未找到对应谱面（HTTP {status}）");
                response.EnsureSuccessStatusCode();
                var mime = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
                if (status != 200 || response.Content.Headers.ContentLength > Limit ||
                    !(name == null && mime == "text/html") &&
                    mime is not (null or "text/plain" or "application/json" or "application/octet-stream" or "binary/octet-stream"))
                    throw new InvalidDataException("SayoBot 响应格式或大小异常");
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var data = new MemoryStream();
                byte[] buffer = new byte[32768];
                int n;
                while ((n = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    if (data.Length + n > Limit) throw new InvalidDataException("谱面超过 16 MiB");
                    data.Write(buffer, 0, n);
                    if (name != null && data.Length >= 32 && data.Length - n < 32 &&
                        data.GetBuffer().AsSpan(0, 32).IndexOf("osu file format"u8) < 0)
                        throw new InvalidDataException("SayoBot 未返回 .osu 文本");
                }
                return data.ToArray();
            }
            finally { gate.Release(); }
        }
        throw new InvalidDataException("SayoBot 重定向过多");
    }

    static async Task<JsonElement> Metadata(int set, CancellationToken ct)
    {
        var bytes = await Get(new Uri($"https://api.sayobot.cn/v2/beatmapinfo?0={set}"), null, ct);
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var result = doc.RootElement;
            if (result.Num("status") != 0 || result.Field("data").Id("sid") != set)
                throw new InvalidDataException("SayoBot 未收录这个谱面组");
            return result.Field("data").Clone();
        }
        catch (JsonException) { throw new IOException("SayoBot 谱面详情响应异常"); }
    }

    static (string name, int keys) Entry(JsonElement data, int id)
    {
        var diff = data.Field("bid_data").Items().FirstOrDefault(d => d.Id("bid") == id);
        int keys = diff.Id("CS");
        if (diff.Num("mode") != 3 || keys is < 1 or > 18)
            throw new InvalidDataException($"SayoBot 未找到 mania 难度 {id}");
        string raw = $"{data.Text("artist")} - {data.Text("title")} ({data.Text("creator")}) [{diff.Text("version")}].osu";
        string name = string.Concat(raw.Split(Path.GetInvalidFileNameChars())).TrimStart();
        if (name.Length > 255) throw new InvalidDataException("SayoBot 谱面文件名过长");
        return (name, keys);
    }

    static string ValidateChart(byte[] bytes, string path, int set, int id, int keys)
    {
        var map = Analyzer.Parse(bytes, path, false, false);
        if (map == null || map.Set != set || map.Id != id || keys > 0 && map.Keys != keys)
            throw new InvalidDataException($"谱面 {id} 的格式、ID 或键数不匹配");
        using var reader = new StreamReader(new MemoryStream(bytes));
        bool general = false;
        string audio = "";
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.StartsWith('[')) general = line == "[General]";
            if (!general || !line.StartsWith("AudioFilename:", StringComparison.OrdinalIgnoreCase)) continue;
            if (audio != "") throw new InvalidDataException("谱面音频引用重复");
            audio = line["AudioFilename:".Length..].Trim();
        }
        // Keysounded maps may have no single audio track. Keep every chart, but
        // require a complete, independently supplied package for this whole set.
        if (audio == "" || audio.Equals("virtual", StringComparison.OrdinalIgnoreCase)) return "";
        if (audio.Length > 255 || audio.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Path.GetExtension(audio).ToLowerInvariant() is not (".mp3" or ".ogg" or ".wav") ||
            Path.GetFileNameWithoutExtension(audio).Trim().Length == 0)
            throw new InvalidDataException("谱面音频引用无效或格式暂不支持");
        return audio;
    }

    static void CheckPath(string path)
    {
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("请使用实际目录，不能通过链接访问文件");
    }
    static bool Regular(string path, long limit)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return false;
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length <= 0 || info.Length > limit)
            throw new InvalidDataException("本地文件为空、过大或是链接");
        return true;
    }
    static async Task SaveNew(string path, byte[] bytes, CancellationToken ct)
    {
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await file.WriteAsync(bytes, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, path, false);
        }
        finally { File.Delete(tmp); }
    }

    public static async Task<bool> Download(Job j, Settings s, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Transfer.Validate(s);
        int set = j.Map.Set;
        if (!s.SayoEnabled || set <= 0 || j.Map.Id <= 0 || j.Output != Path.Combine(s.Destination, set + ".osz"))
            throw new InvalidDataException("请重新匹配 SayoBot 任务");
        var ids = Ids(j);
        var folder = Folder(j, s);
        CheckPath(folder);
        Directory.CreateDirectory(folder);
        j.SheetFolder = folder;
        j.MissingAudio = "";
        j.SheetCount = 0;
        j.Done = j.Total = 0;
        j.NeedsFullPack = false;
        JsonElement? metadata = null;
        var audio = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (int id in ids)
        {
            ct.ThrowIfCancellationRequested();
            j.Message = $"SayoBot · 正在核对第 {j.SheetCount + 1} / {ids.Length} 张谱面";
            var path = Path.Combine(folder, id + ".osu");
            int keys = id == j.Map.Id ? j.Map.Keys : 0;
            if (Regular(path, Limit))
            {
                var bytes = await File.ReadAllBytesAsync(path, ct);
                audio.Add(ValidateChart(bytes, path, set, id, keys));
            }
            else
            {
                metadata ??= await Metadata(set, ct);
                var entry = Entry(metadata.Value, id);
                if (keys > 0 && entry.keys != keys)
                    throw new InvalidDataException($"SayoBot 难度 {id} 的键数有变化");
                var url = new Uri($"https://dl.sayobot.cn/beatmaps/files/{set}/{Uri.EscapeDataString(entry.name)}");
                var bytes = await Get(url, entry.name, ct);
                audio.Add(ValidateChart(bytes, path, set, id, entry.keys));
                await SaveNew(path, bytes, ct);
            }
            j.SheetCount++;
        }
        if (audio.Contains(""))
        {
            j.NeedsFullPack = true;
            return false;
        }
        var files = new Dictionary<string, string>();
        foreach (var name in audio)
        {
            string? source = LocalFile(s, set, name, audio.Count == 1);
            if (source == null)
            {
                j.MissingAudio = name;
                return false;
            }
            files[name] = source;
        }
        foreach (int id in ids) files[id + ".osu"] = Path.Combine(folder, id + ".osu");
        await Assemble(j, files, ct);
        return true;
    }

    static string? LocalFile(Settings s, int set, string name, bool single)
    {
        if (s.SayoMusic == "") return null;
        if (!Path.IsPathFullyQualified(s.SayoMusic) || Transfer.Inside(s.SayoMusic, s.DataFolder))
            throw new InvalidDataException("请选择游戏数据目录之外的音频文件夹");
        string group = Path.Combine(s.SayoMusic, set.ToString());
        CheckPath(group);
        var exact = Path.Combine(group, name);
        if (Regular(exact, 2L << 30)) return exact;
        var named = Path.Combine(s.SayoMusic, set + Path.GetExtension(name));
        if (single && Regular(named, 2L << 30)) return named;

        // Common layout of a user-selected Songs folder. Require the complete
        // numeric set ID and an unambiguous match to the chart's audio leaf.
        if (!Directory.Exists(s.SayoMusic)) return null;
        string? match = null;
        foreach (string dir in Directory.EnumerateDirectories(s.SayoMusic, set + " *",
            new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
        {
            if (!Path.GetFileName(dir).StartsWith(set + " ", StringComparison.Ordinal)) continue;
            string path = Path.Combine(dir, name);
            if (!Regular(path, 2L << 30)) continue;
            if (match != null) return null;
            match = path;
        }
        return match;
    }

    static async Task Assemble(Job j, Dictionary<string, string> files, CancellationToken ct)
    {
        if (File.Exists(j.Output)) throw new InvalidDataException("同名谱包已存在，未覆盖");
        j.Total = files.Values.Sum(path => new FileInfo(path).Length);
        if (j.Total > 2L << 30) throw new InvalidDataException("谱包超过 2 GiB");
        string tmp = j.Output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        j.Message = "正在合并本地音频";
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                foreach (var (entry, path) in files)
                {
                    ct.ThrowIfCancellationRequested();
                    await using var input = File.OpenRead(path);
                    await using var target = zip.CreateEntry(entry, CompressionLevel.Fastest).Open();
                    await input.CopyToAsync(target, ct);
                    j.Done += input.Length;
                }
            }
            Transfer.VerifyTarget(j, Archive.Read(tmp, false, true, ct));
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, j.Output, false);
        }
        finally { File.Delete(tmp); }
    }
}
