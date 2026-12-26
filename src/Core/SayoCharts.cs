using System.IO.Compression;
using System.Net.Http;

namespace Mania;

// Keep the 1.5 cache layout so either source can reuse verified charts offline.
public static class SayoCharts
{
    public static string Root(Settings s) => Path.Combine(s.Destination, "SayoBot");
    static string Folder(Job j, Settings s) => Path.Combine(Root(s), j.Map.Set.ToString());
    static int[] Ids(Job j) => j.Requested.Append(j.Map.Id).Where(n => n > 0).Distinct().Order().ToArray();
    public static string Waiting(Job j) => j.NeedsFullPack
        ? $"已存 {j.SheetCount} 张 .osu  ·  无单一主音频，需匹配完整 .osz"
        : $"已存 {j.SheetCount} 张 .osu  ·  缺少 {j.Map.Set}\\{j.MissingAudio}";
    public static string Error(Exception e) => e switch
    {
        HttpRequestException h => h.StatusCode.HasValue ? $"HTTP {(int)h.StatusCode}" : "无法连接，请检查网络",
        OperationCanceledException => "请求超时",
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
        j.Message = "等待匹配谱面";
        j.Retries = 0;
        j.Done = j.Total = 0;
    }

    public static bool ChartAddress(Uri url, string name) =>
        url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.Port is 443 or 25225 &&
        url.UserInfo == "" && url.Query == "" && url.Fragment == "" &&
        url.IdnHost.EndsWith(".sayobot.cn", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".osu", StringComparison.Ordinal) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        Uri.UnescapeDataString(url.Segments[^1]) == name;

    static (string name, int keys) Entry(JsonElement data, int id)
    {
        var diff = data.Field("bid_data").Items().FirstOrDefault(d => d.Id("bid") == id);
        int keys = diff.Id("CS");
        if (diff.Num("mode") != 3 || keys is < 1 or > 18)
            throw new InvalidDataException($"未找到 mania 难度 {id}");
        string raw = $"{data.Text("artist")} - {data.Text("title")} ({data.Text("creator")}) [{diff.Text("version")}].osu";
        string name = string.Concat(raw.Split(Path.GetInvalidFileNameChars())).TrimStart();
        if (name.Length > 255) throw new InvalidDataException("谱面文件名过长");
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

    public static Task<bool> Download(Job j, Settings s, CancellationToken ct) =>
        Download(j, s, ct, ChartClient.Shared);

    internal static async Task<bool> Download(Job j, Settings s, CancellationToken ct, ChartClient client)
    {
        ct.ThrowIfCancellationRequested();
        Transfer.Validate(s);
        int set = j.Map.Set;
        if (!s.SayoEnabled || set <= 0 || j.Map.Id <= 0 || j.Output != Path.Combine(s.Destination, set + ".osz"))
            throw new InvalidDataException("请重新匹配谱面下载任务");
        var ids = Ids(j);
        var folder = Folder(j, s);
        CheckPath(folder);
        Directory.CreateDirectory(folder);
        j.SheetFolder = folder;
        j.MissingAudio = "";
        j.SheetCount = 0;
        j.Done = j.Total = 0;
        j.NeedsFullPack = false;
        Task<JsonElement>? metadata = null;
        ChartRoute[] sources = s.ChartSource switch
        {
            ChartRoute.OfficialOnly => [ChartRoute.OfficialOnly],
            ChartRoute.SayoOnly => [ChartRoute.SayoOnly],
            ChartRoute.OfficialFirst => [ChartRoute.OfficialOnly, ChartRoute.SayoOnly],
            ChartRoute.SayoFirst => [ChartRoute.SayoOnly, ChartRoute.OfficialOnly],
            _ => throw new InvalidDataException("请重新选择谱面下载源")
        };

        async Task<(byte[] bytes, string audio)> Fetch(int id, int keys, string path)
        {
            List<string> errors = [];
            bool allTransient = true;
            j.Message = "正在等待下载源可用";
            await client.WaitForSource(s.ChartSource, ct);
            foreach (var source in sources)
            {
                ct.ThrowIfCancellationRequested();
                string label = source == ChartRoute.OfficialOnly ? "osu! 官网" : "SayoBot";
                j.Message = $"{label} · 正在下载第 {j.SheetCount + 1} / {ids.Length} 张谱面";
                try
                {
                    byte[] bytes;
                    int expected = keys;
                    if (source == ChartRoute.OfficialOnly)
                        bytes = await client.Official(id, ct);
                    else
                    {
                        // Cache the metadata task, including a failed lookup, for this set only.
                        metadata ??= client.Metadata(set, ct);
                        var entry = Entry(await metadata, id);
                        if (keys > 0 && entry.keys != keys)
                            throw new InvalidDataException($"难度 {id} 的键数有变化");
                        expected = entry.keys;
                        bytes = await client.SayoFile(set, entry.name, ct);
                    }
                    ct.ThrowIfCancellationRequested();
                    return (bytes, ValidateChart(bytes, path, set, id, expected));
                }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or
                    InvalidDataException or IOException or UriFormatException)
                {
                    ct.ThrowIfCancellationRequested();
                    allTransient &= e is HttpRequestException or OperationCanceledException or IOException;
                    errors.Add($"{label} {Error(e)}");
                }
            }
            var message = $"难度 {id} · " + string.Join("  /  ", errors);
            // A reachable source reporting a missing/invalid difficulty is an
            // item failure, not a network outage that should pause the queue.
            if (allTransient) throw new IOException(message);
            throw new InvalidDataException(message);
        }

        var audio = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (int id in ids)
        {
            ct.ThrowIfCancellationRequested();
            j.Message = $"正在核对第 {j.SheetCount + 1} / {ids.Length} 张谱面";
            var path = Path.Combine(folder, id + ".osu");
            int keys = j.KeysFor(id);
            if (Regular(path, ChartClient.Limit))
            {
                var bytes = await File.ReadAllBytesAsync(path, ct);
                audio.Add(ValidateChart(bytes, path, set, id, keys));
            }
            else
            {
                var chart = await Fetch(id, keys, path);
                // A local write failure must never trigger another provider.
                await SaveNew(path, chart.bytes, ct);
                audio.Add(chart.audio);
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
