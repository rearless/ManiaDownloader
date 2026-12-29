using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace Mania;

public static class Archive
{
    static readonly uint[] table = Enumerable.Range(0, 256).Select(i =>
    {
        uint v = (uint)i;
        for (int n = 0; n < 8; n++)
            v = (v >> 1) ^ ((v & 1) > 0 ? 0xEDB88320u : 0);
        return v;
    }).ToArray();
    public static List<Chart> Read(string path, bool owned, bool verify, CancellationToken token,
        HashSet<string>? allCharts = null)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.Entries.Count > 20000 || zip.Entries.Sum(e => e.Length) > 3L * 1024 * 1024 * 1024)
            throw new InvalidDataException("谱包解压大小或文件数超出限制");
        List<Chart> result = [];
        var buffer = new byte[65536];
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.FullName.Split('/', '\\').Contains("..") || Path.IsPathRooted(entry.FullName) || entry.FullName.Contains(':'))
                throw new InvalidDataException("谱包内路径无效");
            bool chart = entry.Name.EndsWith(".osu", StringComparison.OrdinalIgnoreCase);
            if (!verify && !chart)
                continue;
            if (chart && entry.Length > 16 * 1024 * 1024)
                throw new InvalidDataException("单谱超过 16 MiB");
            using var stream = entry.Open();
            using var data = chart ? new MemoryStream() : null;
            uint crc = uint.MaxValue;
            long size = 0;
            int n;
            while ((n = stream.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if ((size += n) > entry.Length)
                    throw new InvalidDataException("压缩条目长度无效");
                data?.Write(buffer, 0, n);
                for (int i = 0; i < n; i++)
                    crc = table[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
            }
            if (size != entry.Length || ~crc != entry.Crc32)
                throw new InvalidDataException("谱包 CRC 校验失败");
            if (data == null) continue;
            var bytes = data.ToArray();
            var c = Analyzer.Parse(bytes, path, owned, true);
            if (c != null) result.Add(c);
            // Mixed-mode packs can include difficulties outside the mania index.
            allCharts?.Add(c?.Hash ?? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        }
        if (verify && result.Count == 0)
            throw new InvalidDataException("找不到可用的 mania 难度");
        return result;
    }
}
public record CachedFile(long Stamp, long Size, List<Chart> Maps, ReplayHeader? Replay = null, bool CheckedReplay = false);
public class LibraryIndex
{
    public List<Chart> Maps { get; private set; } = [];
    public Dictionary<int, string[]> Community { get; private set; } = [];
    public Dictionary<int, (string? Date, string? Ranked, string? State)> Dates { get; private set; } = [];
    public RemoteCatalog? Remote { get; set; }
    public int Skipped;
    public string Warning = "";
    readonly Dictionary<string, Chart> byId = [];
    // Replays target a specific revision, even if another copy wins deduplication by difficulty ID.
    internal readonly Dictionary<string, List<Chart>> ReplayMaps = new(StringComparer.OrdinalIgnoreCase);
    internal (string Path, ReplayHeader Header)[] Replays { get; private set; } = [];
    readonly Dictionary<string, Chart> bySet = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> savedPackages = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> owned = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> ownedIds = [];
    readonly HashSet<string> installed = [];
    public bool InLazer(Chart c)
    {
        lock(installed) return installed.Contains(c.ModeKey) || installed.Contains(c.Key);
    }
    public void MarkInstalled(int set,int id,int keys)
    {
        var chart = new Chart { Set=set, Id=id, Keys=keys };
        lock(installed)
        {
            if(set>0) { installed.Add(chart.SetKey); installed.Add(chart.ModeKey); }
            if(id>0) installed.Add(chart.Key);
        }
        MarkSaved(chart);
    }
    public void MarkSaved(Job job)
    {
        foreach (var target in job.Modes()) MarkSaved(target);
    }
    public void MarkSaved(Chart c)
    {
        lock (owned)
        {
            owned.Add(c.SetKey);
            owned.Add(c.ModeKey);
            ownedIds.Add(c.Key);
        }
    }
    public bool Has(Chart c)
    {
        lock (owned)
            return owned.Contains(c.ModeKey) || ownedIds.Contains(c.Key);
    }
    public Chart? Package(Chart c) => bySet.GetValueOrDefault(c.ModeKey);
    public string? SavedPackage(Chart c) => savedPackages.GetValueOrDefault(c.ModeKey);
    public Chart Enrich(Chart c)
    {
        var saved = byId.GetValueOrDefault(c.Key);
        var available = Package(c);
        var tags = Community.GetValueOrDefault(c.Id) ?? [];
        var row = Dates.GetValueOrDefault(c.Id);
        if (c.Analysis == null && (c.Source != "Mania Tracker" || c.Tags.Length == 0) && saved != null)
            c = c with
            {
                Tags = saved.Tags,
                Main = saved.Main,
                Strength = saved.Strength,
                Analysis = saved.Analysis,
                Source = c.Source + " + 本地估算",
                Ln = saved.Ln
            };
        if (c.Source != "Mania Tracker" && tags.Length > 0)
        {
            c = c with
            {
                Raw = tags,
                Tags = c.Tags.Concat(tags.Select(Chart.Canon)).Distinct().ToArray()
            };
        }
        return c with
        {
            Owned = Has(c),
            Available = available != null || Remote?.Files.ContainsKey(c.Set)==true,
            Date = c.Date ?? row.Date,
            RankedDate = c.RankedDate ?? row.Ranked,
            Status = c.Status ?? row.State
        };
    }
    public static LibraryIndex Create(IEnumerable<Chart> maps)
    {
        var index = new LibraryIndex();
        foreach (var c in maps)
        {
            if (c.Path != null && c.ReplayMd5.Length == 32)
            {
                if (!index.ReplayMaps.TryGetValue(c.ReplayMd5, out var copies))
                    index.ReplayMaps[c.ReplayMd5] = copies = [];
                copies.Add(c);
            }
            if (c.Owned)
            {
                index.owned.Add(c.SetKey);
                index.owned.Add(c.ModeKey);
                index.ownedIds.Add(c.Key);
                if (c.Path?.EndsWith(".osz", StringComparison.OrdinalIgnoreCase) == true)
                    index.savedPackages[c.SetKey] = index.savedPackages[c.ModeKey] = c.Path;
            }
            if (c.Available)
                index.bySet[c.SetKey] = index.bySet[c.ModeKey] = c;
            if (!index.byId.TryGetValue(c.Key, out var prev) || c.Available || c.Owned && !prev.Owned && !prev.Available)
                index.byId[c.Key] = c;
        }
        index.Maps = index.byId.Values.ToList();
        return index;
    }
    public static string? State(int code) => code switch { -2 => "Graveyard", -1 => "WIP", 0 => "Pending", 1 => "Ranked", 2 => "Approved", 3 => "Qualified", 4 => "Loved", _ => null };
    public static string? Day(string? d) => DateOnly.TryParse(d?.Length >= 10 ? d[..10] : d, CultureInfo.InvariantCulture, out var date) ? date.ToString("yyyy-MM-dd") : null;
    public void ReadCommunity(string root)
    {
        var file = Path.Combine(root, "online.db");
        if (!File.Exists(file))
            return;
        try
        {
            // Immutable URI prevents journaling or sidecar creation inside lazer storage.
            var uri = new Uri(Path.GetFullPath(file)).AbsoluteUri + "?immutable=1";
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = uri, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT bt.beatmap_id,t.name FROM beatmap_tags bt JOIN tags t ON t.id=bt.tag_id WHERE t.name IS NOT NULL";
            using (var reader = cmd.ExecuteReader())
            {
                var pairs = new List<(int id, string tag)>();
                while (reader.Read())
                {
                    string tag = reader.GetString(1);
                    if (Chart.Options(0).Contains(Chart.Canon(tag)))
                        pairs.Add((reader.GetInt32(0), tag));
                }
                Community = pairs.GroupBy(p => p.id).ToDictionary(g => g.Key, g => g.Select(p => p.tag).Distinct().ToArray());
            }
            cmd.CommandText = "SELECT b.beatmap_id,s.submit_date,s.approved_date,b.approved FROM osu_beatmaps b JOIN osu_beatmapsets s ON b.beatmapset_id=s.beatmapset_id";
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
                Dates[rd.GetInt32(0)] = (Day(rd[1].ToString()), Day(rd[2].ToString()), State(rd.GetInt32(3)));
        }
        catch (Exception e) { Warning = "社区缓存不可用 · " + e.Message; }
    }
    public static LibraryIndex Scan(Settings s, Store store, Action<string> report, CancellationToken token, LibraryIndex? metadata = null)
    {
        var cache = store.Read("scan-v4", new Dictionary<string, CachedFile>());
        var next = new System.Collections.Concurrent.ConcurrentDictionary<string, CachedFile>();
        var all = new List<(string path, bool owned, bool lazer)>();
        int invalid = 0;
        void Add(string root, bool owned, bool lazer = false)
        {
            if (string.IsNullOrWhiteSpace(root))
                return;
            if (!Directory.Exists(root))
            {
                if (!lazer && root != s.Destination)
                    invalid++;
                return;
            }
            try
            {
                foreach (var f in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    token.ThrowIfCancellationRequested();
                    // Standalone charts in our download cache are not playable packages.
                    bool textOnly = !lazer && f.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) &&
                        Transfer.Inside(f, SayoCharts.Root(s));
                    if (lazer ? Path.GetFileName(f).Length == 64 : Path.GetExtension(f).ToLowerInvariant() is ".osu" or ".osz" or ".osr")
                        all.Add((f, owned && !textOnly, lazer));
                }
            }
            catch (IOException) { invalid++; }
        }
        Add(Path.Combine(s.DataFolder, "files"), true, true);
        Add(s.OwnedFolder, true);
        Add(s.Destination, true);
        Add(s.Library, false);
        int done = 0;
        Parallel.ForEach(all, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 3, 2, 5), CancellationToken = token }, item =>
        {
            int i = Interlocked.Increment(ref done);
            if (i % 500 == 0)
                report($"正在索引  {i:N0} / {all.Count:N0}");
            string path = item.path, key = (item.owned ? "o" : "l") + path;
            try
            {
                var info = new FileInfo(path);
                long size = info.Length, stamp = info.LastWriteTimeUtc.Ticks;
                if (cache.TryGetValue(key, out var old) && old.Stamp == stamp && old.Size == size
                    && (!item.lazer || old.CheckedReplay) && old.Maps.All(m => m.ReplayMd5.Length == 32))
                {
                    next[key] = old;
                    return;
                }
                List<Chart> charts = [];
                ReplayHeader? replay = null;
                if (Path.GetExtension(path).Equals(".osz", StringComparison.OrdinalIgnoreCase))
                    charts = Archive.Read(path, item.owned, false, token);
                else if (size is > 16 and <= 16777216)
                {
                    using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    Span<byte> head = stackalloc byte[32];
                    int n = stream.Read(head);
                    if (n >= 7 && head[0] == 3 && head[5] == 11 && head[6] == 32)
                    {
                        stream.Position = 0;
                        using var reader = new BinaryReader(stream);
                        replay = Osr.HeaderOnly(reader);
                    }
                    else if (head[..n].IndexOf("osu file format"u8) >= 0)
                    {
                        stream.Position = 0;
                        var data = new byte[size];
                        stream.ReadExactly(data);
                        if (Analyzer.Parse(data, path, item.owned, false) is { } c)
                            charts.Add(!item.owned && Transfer.Inside(path, SayoCharts.Root(s)) ? c with { Source = "已下载谱面 · 本地估算" } : c);
                    }
                }
                next[key] = new(stamp, size, charts, replay, true);
            }
            catch (Exception e) when (e is not OperationCanceledException) { Interlocked.Increment(ref invalid); }
        });
        token.ThrowIfCancellationRequested();
        store.Save("scan-v4", next);
        var index = Create(next.Values.SelectMany(v => v.Maps));
        index.Replays = next.Where(p => p.Value.Replay != null)
            .Select(p => (Path: p.Key[1..], Header: p.Value.Replay!))
            .DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase).OrderByDescending(p => p.Header.Ticks).ToArray();
        index.Skipped = invalid;
        foreach (var map in all.Where(i => i.lazer).SelectMany(i => next.GetValueOrDefault("o" + i.path)?.Maps ?? []))
        {
            index.installed.Add(map.SetKey);
            index.installed.Add(map.ModeKey);
            index.installed.Add(map.Key);
        }
        report("正在关联社区标签");
        if (metadata == null)
            index.ReadCommunity(s.DataFolder);
        else
        {
            index.Dates = metadata.Dates;
            index.Community = metadata.Community;
            index.Warning = metadata.Warning;
        }
        return index;
    }
}
