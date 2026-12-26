using System.Security.Cryptography;

namespace Mania;

public class Job
{
    public required Chart Map
    {
        get; set;
    }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Source { get; set; } = "";
    public string Output { get; set; } = "";
    public string State { get; set; } = "待获取";
    public string Message { get; set; } = "";
    public int Retries
    {
        get; set;
    }
    public long Done
    {
        get; set;
    }
    public long Total
    {
        get; set;
    }
    public int[] Requested { get; set; } = [];
    public string When { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
    [JsonIgnore] public bool Finished => State is "已保存" or "已发送" or "已确认" or "已跳过" or "已取消";
    [JsonIgnore] public string Part => Output + "." + Id + ".part";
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
        if (index.Has(j.Map))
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
    static async Task<byte[]> Digest(string path, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        return await SHA256.HashDataAsync(f, ct);
    }
    public static async Task Copy(Job j, Settings settings, CancellationToken ct)
    {
        Validate(settings);
        if (!Inside(j.Output, settings.Destination) || !Inside(j.Source, settings.Library) || !j.Source.EndsWith(".osz", StringComparison.OrdinalIgnoreCase))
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
        if (j.Map.Set > 0 && !maps.Any(c => c.Set == j.Map.Set) || j.Requested.Any(id => !maps.Any(c => c.Id == id)))
            throw new InvalidDataException("谱包缺少目标谱面或版本不符");
        ct.ThrowIfCancellationRequested();
        File.Move(j.Part, j.Output, false);
    }
    public static void Discard(Job j)
    {
        if (j.Output != "" && Guid.TryParseExact(j.Id, "N", out _) && File.Exists(j.Part))
            File.Delete(j.Part);
    }
}
public record Submission(string File, string[] Hashes, string? JobId, bool Cleanup);
public static class Lazer
{
    public static bool Detected(string data, Submission sent) => sent.Hashes.Length > 0 && sent.Hashes.All(h =>
        h.Length == 64 && h.All(Uri.IsHexDigit) && File.Exists(Path.Combine(data, "files", h[..1], h[..2], h)));
    public static ProcessStartInfo StartInfo(string game, IEnumerable<string> files)
    {
        if (!File.Exists(game) || !Path.GetFileName(game).Equals("osu!.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请在设置中指定 lazer 的 osu!.exe");
        var p = new ProcessStartInfo(game) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(game)! };
        foreach (var file in files)
            p.ArgumentList.Add(Path.GetFullPath(file));
        return p;
    }
    public static List<Submission> Send(Settings settings, string root, IEnumerable<(string file, string? job)> files, Action<ProcessStartInfo>? launch = null, Func<Chart, bool>? skip = null, Action<string?>? skipped = null)
    {
        var folder = Path.Combine(root, "import");
        Directory.CreateDirectory(folder);
        var prepared = new List<Submission>();
        try
        {
            foreach (var (path, id) in files.DistinctBy(f => f.file, StringComparer.OrdinalIgnoreCase))
            {
                if (!path.EndsWith(".osz", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("仅支持 .osz 文件");
                var staged = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".osz");
                File.Copy(path, staged, false);
                prepared.Add(new(staged, [], id, settings.Cleanup));
                var maps = Archive.Read(staged, false, true, default);
                if (skip != null && maps.All(skip))
                {
                    File.Delete(staged);
                    prepared.RemoveAt(prepared.Count - 1);
                    skipped?.Invoke(id);
                    continue;
                }
                prepared[^1] = prepared[^1] with
                {
                    Hashes = maps.Select(c => c.Hash).Distinct().ToArray()
                };
            }
            if (prepared.Count == 0)
                return [];
            var p = StartInfo(settings.Game, prepared.Select(v => v.File));
            if (launch != null)
                launch(p);
            else
                (Process.Start(p) ?? throw new IOException("启动游戏失败")).Dispose();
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
