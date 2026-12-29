using System.Security.Cryptography;

namespace Mania;

public class Job
{
    // Only the queue owner mutates a persisted job. Workers use detached copies.
    internal int Revision { get; private set; }
    void Set<T>(ref T current, T value)
    {
        if (EqualityComparer<T>.Default.Equals(current, value)) return;
        current = value;
        Revision++;
    }

    public Job CopyForImport() => (Job)MemberwiseClone();
    public required Chart Map { get; set => Set(ref field, value); }
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Source { get; set => Set(ref field, value); } = "";
    public string Output { get; set => Set(ref field, value); } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DownloadedPack? Download { get; set => Set(ref field, value); }
    public string State { get; set => Set(ref field, value); } = "待获取";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HistoryDeleted { get; set => Set(ref field, value); }
    public string Message { get; set => Set(ref field, value); } = "";
    public bool ImportWhenReady { get; set => Set(ref field, value); }
    public string ImportFile { get; set => Set(ref field, value); } = "";
    public bool Sayo { get; set => Set(ref field, value); }
    public PackPlan? Pack { get; set => Set(ref field, value); }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? BrowserBatchId { get; set => Set(ref field, value); }
    public string SheetFolder { get; set => Set(ref field, value); } = "";
    public int SheetCount { get; set => Set(ref field, value); }
    public string MissingAudio { get; set => Set(ref field, value); } = "";
    public bool NeedsFullPack { get; set => Set(ref field, value); }
    [JsonIgnore] public bool WaitingPack => State == "待获取" && NeedsFullPack;
    [JsonIgnore] public bool WaitingAudio => State == "待获取" && MissingAudio != "";
    [JsonIgnore] public string Label => WaitingPack ? "待完整包" : WaitingAudio ? "待音频" : State;
    public RemotePack? Network { get; set => Set(ref field, value); }
    public string NetworkRoot { get; set => Set(ref field, value); } = "";
    public string Validator { get; set => Set(ref field, value); } = "";
    public int Retries { get; set => Set(ref field, value); }
    public long Done { get; set => Set(ref field, value); }
    public long Total { get; set => Set(ref field, value); }
    public int[] Requested { get; set => Set(ref field, value); } = [];
    public Dictionary<int, int> RequestedKeys { get; set => Set(ref field, value); } = [];
    public int KeysFor(int id) => id == Map.Id && Map.Keys > 0 ? Map.Keys : RequestedKeys.GetValueOrDefault(id);
    public IEnumerable<Chart> Modes()
    {
        yield return Map;
        var seen = new HashSet<int> { Map.Keys };
        foreach (int id in Requested)
            if (KeysFor(id) is > 0 and var k && seen.Add(k))
                yield return Map with { Id = id, Keys = k };
    }
    public bool Covers(Chart c) => c.Keys == 0 || Map.Id == c.Id && c.Id > 0 ||
        Requested.Contains(c.Id) || Modes().Any(m => m.Keys == c.Keys);
    [JsonIgnore] public string ModeLabel => string.Join(" + ", Modes().Select(m => m.Keys).Where(k => k>0).Order().Select(k => k+"K"));
    public void Include(IEnumerable<Chart> charts)
    {
        // Import plans are shallow copies. Replace both collections so a cancelled
        // plan cannot change a live job, even when it adds a different key mode.
        var keys = new Dictionary<int, int>(RequestedKeys);
        var ids = new HashSet<int>(Requested);
        foreach (var c in charts.Where(c => c.Id > 0))
        {
            ids.Add(c.Id);
            if (Map.Id == c.Id && Map.Keys <= 0 && c.Keys > 0) Map = Map with { Keys = c.Keys };
            if (c.Keys > 0) keys[c.Id] = c.Keys;
        }
        if (!ids.SequenceEqual(Requested)) Requested = ids.ToArray();
        if (keys.Count != RequestedKeys.Count || keys.Any(p => RequestedKeys.GetValueOrDefault(p.Key) != p.Value))
            RequestedKeys = keys;
    }
    public string When { get; set => Set(ref field, value); } = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
    [JsonIgnore] public bool Finished => State is "已保存" or "已发送" or "已确认" or "已跳过" or "已取消";
    [JsonIgnore] public bool InQueue => !Finished || State == "已保存";
    [JsonIgnore] public bool InHistory => !HistoryDeleted && (Finished || State == "失败");
    [JsonIgnore] public string Part => Output + "." + Id + ".part";
    internal DownloadedPack? OriginalForImport(Settings settings, string file) =>
        settings.DeleteImportedPacks && Pack is not { Browser: true } && Output == file && Download?.Path == file
            ? Download : null;

    internal void MarkDownloaded(string path, bool autoImport)
    {
        if (Pack == null && autoImport) ImportWhenReady = true;
        ImportFile = ImportWhenReady ? path : "";
        State = ImportWhenReady ? "待导入" : "已保存";
    }
}
public static class Transfer
{
    public static bool Inside(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path))
            return false;
        string p = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return !Path.IsPathRooted(p) && p != ".." && !p.StartsWith(".." + Path.DirectorySeparatorChar);
    }
    public static void Validate(Settings s)
    {
        if (!Path.IsPathFullyQualified(s.Destination))
            throw new IOException("请指定完整的保存目录");
        if (Inside(s.Destination, s.DataFolder) || Inside(s.Destination, Path.GetDirectoryName(s.Game) ?? ""))
            throw new IOException("禁止保存到游戏内部目录");
        foreach (string folder in new[] { s.OwnedFolder, s.Library })
        {
            if (folder == "")
                continue;
            if (!Path.IsPathFullyQualified(folder))
                throw new IOException("请指定完整的文件库路径");
            if (Inside(s.Destination, folder) || Inside(folder, s.Destination))
                throw new IOException("保存目录与文件库不能重叠");
        }
        for (var dir = new DirectoryInfo(s.Destination); dir != null; dir = dir.Parent)
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("保存目录包含链接，请使用实际目录");
    }
    public static void Resolve(Job j, LibraryIndex index, Settings s)
    {
        j.HistoryDeleted = false;
        var previous=j.Network;
        j.Network=null;
        j.Sayo=false;
        if (j.Pack is { } plan)
        {
            plan.Resolve(j, index);
            return;
        }
        if (j.ImportWhenReady) ResolveImport(j,index,s);
        else ResolveLocal(j,index,s);
        if (j.State!="待获取" || !s.Remote.Enabled || index.Remote is not { } listing ||
            listing.Folder!=s.Remote.Root().AbsoluteUri || !listing.Files.TryGetValue(j.Map.Set,out var pack))
        {
            if (j.State == "待获取") SayoCharts.Plan(j, s);
            return;
        }
        var output=Path.Combine(s.Destination,pack.Set+".osz");
        if (previous?.Name!=pack.Name || j.NetworkRoot!=listing.Folder || output!=j.Output) j.Validator="";
        j.NetworkRoot=listing.Folder;
        j.Network=pack;
        j.Output=output;
        j.Source="";
        j.Total=Math.Max(0,pack.Size);
        j.Retries=0;
        j.State="排队中";
        j.Message="等待联网下载";
    }
    static void ResolveLocal(Job j, LibraryIndex index, Settings s)
    {
        if (j.Modes().All(index.Has))
        {
            j.State = "已跳过";
            j.Message = "已在本地谱库";
            return;
        }
        var src = index.Package(j.Map)?.Path;
        if (src == null || !Inside(src, s.Library))
        {
            j.State = "待获取";
            j.Message = "等待授权库中出现该谱包";
            return;
        }
        if (j.Source != src || !Inside(j.Output, s.Destination))
        {
            j.Source = src;
            string name = j.Map.Set > 0 ? j.Map.Set.ToString() : j.Id;
            j.Output = Path.Combine(s.Destination, name + ".osz");
            j.Done = j.Total = 0;
        }
        j.State = "排队中";
        j.Message = "";
        j.Retries = 0;
    }
    // A direct import only needs a staged copy. Never treat a remote result's path as a file source.
    static void ResolveImport(Job j, LibraryIndex index, Settings s)
    {
        j.ImportFile = "";
        if (j.Modes().All(index.InLazer))
        {
            j.State = "已跳过";
            j.Message = "游戏中已有该谱面组";
            j.ImportWhenReady = false;
            return;
        }
        string? saved = index.SavedPackage(j.Map);
        string? package = index.Package(j.Map)?.Path;
        if (j.Output.EndsWith(".osz", StringComparison.OrdinalIgnoreCase) &&
            Inside(j.Output, s.Destination) && File.Exists(j.Output))
            j.ImportFile = j.Output;
        else if (saved != null && (Inside(saved, s.Destination) || Inside(saved, s.OwnedFolder)))
            j.ImportFile = saved;
        else if (package != null && Inside(package, s.Library))
            j.ImportFile = package;
        j.State = j.ImportFile == "" ? "待获取" : "待导入";
        j.Message = j.ImportFile == "" ? "匹配到授权 .osz 后自动导入" : "等待批量发送给 lazer";
    }
    public static void VerifyTarget(Job j, List<Chart> maps)
    {
        bool Missing(int id) => !maps.Any(c => c.Id == id && (j.KeysFor(id) == 0 || j.KeysFor(id) == c.Keys));
        if (j.Map.Set > 0 && (!maps.Any(c => c.Set == j.Map.Set) || maps.Any(c=>c.Set>0 && c.Set!=j.Map.Set)) ||
            j.Map.Id > 0 && Missing(j.Map.Id) || j.Requested.Any(Missing))
            throw new InvalidDataException("谱包缺少目标谱面或版本不符");
    }
    // Search results can include local difficulties without an online ID.
    // Match those by their scanned content, never by the file name alone.
    internal static void VerifySelection(Chart[] selected, List<Chart> maps)
    {
        foreach (var target in selected)
        {
            bool Matches(Chart map) =>
                (target.Set <= 0 || map.Set == target.Set) &&
                (target.Keys <= 0 || map.Keys == target.Keys) &&
                (target.Id > 0 ? map.Id == target.Id :
                    target.Hash.Length > 0 ? map.Hash == target.Hash : target.Set > 0);
            if (!maps.Any(Matches) || target.Set > 0 && maps.Any(m => m.Set > 0 && m.Set != target.Set))
                throw new InvalidDataException("谱包与所选谱面组、难度或键数不匹配，请重新扫描");
        }
    }
    static async Task<byte[]> Digest(string path, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        return await SHA256.HashDataAsync(f, ct);
    }
    public static async Task Copy(Job j, Settings settings, CancellationToken ct)
    {
        Validate(settings);
        if (!Inside(j.Output, settings.Destination) || (!Inside(j.Source, settings.Library) && !Inside(j.Source,settings.Inbox)) || !j.Source.EndsWith(".osz", StringComparison.OrdinalIgnoreCase))
            throw new IOException("文件库设置已变更，请重新匹配");
        if (!File.Exists(j.Source))
            throw new FileNotFoundException("授权库文件不可用");
        if (File.Exists(j.Output))
            throw new IOException("同名文件已存在，未覆盖，请重新扫描");
        Directory.CreateDirectory(settings.Destination);
        if (File.Exists(j.Part) && File.GetAttributes(j.Part).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("临时路径不安全");
        await using var input = new FileStream(j.Source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
        j.Total = input.Length;
        if (j.Total <= 0 || j.Total > 2L * 1024 * 1024 * 1024)
            throw new InvalidDataException("文件为空或大于 2 GiB");
        await using (var output = new FileStream(j.Part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 131072, true))
        {
            if (output.Length > j.Total)
                output.SetLength(0);
            // Verify the existing prefix even when the source library has been refreshed.
            var b = new byte[131072];
            var previous = new byte[b.Length];
            long left = output.Length;
            while (left > 0)
            {
                int n = (int)Math.Min(b.Length, left);
                await input.ReadExactlyAsync(b.AsMemory(0, n), ct);
                await output.ReadExactlyAsync(previous.AsMemory(0, n), ct);
                if (!b.AsSpan(0, n).SequenceEqual(previous.AsSpan(0, n)))
                {
                    output.SetLength(0);
                    input.Position = 0;
                    break;
                }
                left -= n;
            }
            j.Done = output.Position;
            int read;
            while ((read = await input.ReadAsync(b, ct)) > 0)
            {
                await output.WriteAsync(b.AsMemory(0, read), ct);
                j.Done += read;
            }
            await output.FlushAsync(ct);
        }
        j.Message = "正在校验 SHA-256 与 ZIP";
        input.Position = 0;
        var hash = await SHA256.HashDataAsync(input, ct);
        if (!(await Digest(j.Part, ct)).SequenceEqual(hash))
            throw new InvalidDataException("校验值不同");
        var maps = Archive.Read(j.Part, false, true, ct);
        VerifyTarget(j, maps);
        await Publish(j, j.Part, ct, hash);
    }
    // Only a successful, non-overwriting rename establishes ownership. Reusing an
    // existing archive or receiving a browser download never grants delete rights.
    internal static async Task Publish(Job job, string temp, CancellationToken ct, byte[]? digest = null)
    {
        var info = new FileInfo(temp);
        var download = new DownloadedPack(job.Output, info.Length, info.LastWriteTimeUtc.Ticks,
            Convert.ToHexStringLower(digest ?? await Digest(temp, ct)));
        ct.ThrowIfCancellationRequested();
        File.Move(temp, job.Output, false);
        job.Download = download;
    }
    public static void Discard(Job j)
    {
        if (j.Output != "" && Guid.TryParseExact(j.Id, "N", out _) && File.Exists(j.Part))
            File.Delete(j.Part);
    }
}
public record Submission(string File, string[] Hashes, string? JobId, bool Cleanup)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DownloadedPack? Original { get; init; }
}
// Selection checks do not imply that a queue job owns the file or may delete it.
internal readonly record struct ImportItem(string File, string? JobId = null, Chart[]? Selection = null);

public static class Lazer
{
    public const int BatchSize = 30;

    // Each staged argument is a GUID filename under the same folder. Budget for
    // quotes and separators so large queues fit in a Windows process command line.
    internal static int FilesPerLaunch(string game, string root)
    {
        int pathLength = Path.GetFullPath(Path.Combine(root, "import", Guid.Empty.ToString("N") + ".osz")).Length;
        return Math.Max(1, (32_000 - game.Length - 3) / (pathLength + 3));
    }

    public static bool Detected(string data, Submission sent) => sent.Hashes.Length > 0 && sent.Hashes.All(h =>
        h.Length == 64 && h.All(Uri.IsHexDigit) && File.Exists(Path.Combine(data, "files", h[..1], h[..2], h)));
    public static bool IsExecutable(string game) => File.Exists(game) && Path.IsPathFullyQualified(game) &&
        Path.GetFileName(game).Equals("osu!.exe", StringComparison.OrdinalIgnoreCase);

    public static ProcessStartInfo StartInfo(string game, IEnumerable<string> files)
    {
        if (!IsExecutable(game))
            throw new IOException("请在设置中指定 lazer 的 osu!.exe");
        var p = new ProcessStartInfo(game) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(game)! };
        foreach (var file in files)
            p.ArgumentList.Add(Path.GetFullPath(file));
        return p;
    }
    internal static void Start(ProcessStartInfo info, Action<ProcessStartInfo>? launch)
    {
        if (launch != null) launch(info);
        else (Process.Start(info) ?? throw new IOException("启动游戏失败")).Dispose();
    }
    public static List<Submission> Send(Settings settings, string root, IEnumerable<(string file, string? job)> files, Action<ProcessStartInfo>? launch = null, Func<Chart, bool>? skip = null, Action<string?>? skipped = null,
        IReadOnlyDictionary<string, Job>? targets = null, Action<string, string>? invalid = null)
        => SendFiles(settings, root, files.Select(f => new ImportItem(f.file, f.job)), launch, skip, skipped, targets,
            invalid == null ? null : (item, error) => invalid(item.JobId!, error));

    internal static List<Submission> SendFiles(Settings settings, string root, IEnumerable<ImportItem> files,
        Action<ProcessStartInfo>? launch, Func<Chart, bool>? skip, Action<string?>? skipped,
        IReadOnlyDictionary<string, Job>? targets, Action<ImportItem, string>? invalid)
    {
        var folder = Path.Combine(root, "import");
        Directory.CreateDirectory(folder);
        var prepared = new List<Submission>();
        try
        {
            foreach (var item in files.DistinctBy(f => f.File, StringComparer.OrdinalIgnoreCase))
            {
                var (path, id, selection) = item;
                var staged = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".osz");
                try
                {
                    if (!path.EndsWith(".osz", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("仅支持 .osz 文件");
                    if (new FileInfo(path).Length > 2L * 1024 * 1024 * 1024)
                        throw new InvalidDataException("谱包超过 2 GiB");
                    File.Copy(path, staged, false);
                    var owner = id == null ? null : targets?.GetValueOrDefault(id);
                    var original = owner?.OriginalForImport(settings, path);
                    if (original != null && !original.MatchesCopy(staged)) original = null;
                    HashSet<string>? allCharts = original == null ? null : [];
                    var maps = Archive.Read(staged, false, true, default, allCharts);
                    if (owner != null) Transfer.VerifyTarget(owner, maps);
                    if (selection != null) Transfer.VerifySelection(selection, maps);
                    if (skip != null && maps.All(skip))
                    {
                        File.Delete(staged);
                        skipped?.Invoke(id);
                        continue;
                    }
                    prepared.Add(new(staged, allCharts?.ToArray() ?? maps.Select(c => c.Hash).Distinct().ToArray(),
                        id, settings.Cleanup) { Original = original });
                }
                catch (Exception e)
                {
                    if (File.Exists(staged)) File.Delete(staged);
                    if (invalid == null || id == null && selection == null) throw;
                    invalid(item, e.Message);
                }
            }
            if (prepared.Count == 0)
                return [];
            Start(StartInfo(settings.Game, prepared.Select(v => v.File)), launch);
            return prepared;
        }
        catch { foreach (var a in prepared) if (File.Exists(a.File)) File.Delete(a.File); throw; }
    }
    public static bool Confirm(string root, string data, Submission s)
    {
        if (!Detected(data, s))
            return false;
        if (s.Cleanup && Transfer.Inside(s.File, Path.Combine(root, "import")) && Guid.TryParseExact(Path.GetFileNameWithoutExtension(s.File), "N", out _) && Path.GetExtension(s.File) == ".osz")
            File.Delete(s.File);
        return true;
    }
}
