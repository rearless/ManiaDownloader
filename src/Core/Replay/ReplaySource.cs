using System.IO.Compression;
using System.Security.Cryptography;
using Realms;

namespace Mania;

internal sealed record ReplaySource(Chart Chart, Note[] Notes, string? Audio, bool Temporary = false) : IDisposable
{
    internal List<(double Time, double Beat)> Timing { get; init; } = [];
    internal string AudioExtension { get; init; } = Path.GetExtension(Audio) ?? "";
    internal static bool AudioType(string name) => Path.GetExtension(name).ToLowerInvariant() is ".mp3" or ".ogg" or ".wav" or ".flac" or ".m4a" or ".opus";

    internal static string? Find(LibraryIndex index, string md5) =>
        index.ReplayMaps.GetValueOrDefault(md5)?.OrderBy(c => Path.GetExtension(c.Path)?.ToLowerInvariant() switch
        {
            ".osz" => 0, ".osu" => 1, _ => 2
        }).Select(c => c.Path).FirstOrDefault(File.Exists);

    static byte[] Read(Stream stream, long length)
    {
        if (length is < 1 or > 16 * 1024 * 1024) throw new InvalidDataException("谱面为空或超过 16 MiB");
        var bytes = new byte[length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    internal static ReplaySource Open(string path, string? md5, string dataFolder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool Match(byte[] bytes) => string.IsNullOrEmpty(md5) ||
            Convert.ToHexStringLower(MD5.HashData(bytes)).Equals(md5, StringComparison.OrdinalIgnoreCase);
        InvalidDataException mismatch = new("谱面与回放的 MD5 不一致，请选择录制时的 .osu 或 .osz");
        List<(double Time, double Beat)> timing = [];
        if (path.EndsWith(".osz", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Count > 20000 || zip.Entries.Sum(e => e.Length) > 3L * 1024 * 1024 * 1024)
                throw new InvalidDataException("谱包过大");
            foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".osu", StringComparison.OrdinalIgnoreCase)))
            {
                ct.ThrowIfCancellationRequested();
                using var input = entry.Open();
                var bytes = Read(input, entry.Length);
                timing.Clear();
                if (!Match(bytes) || Analyzer.Parse(bytes, path, true, true, out var objects, out var name, timing) is not { } chart) continue;
                string relative = Path.Combine(Path.GetDirectoryName(entry.FullName) ?? "", name).Replace('\\', '/');
                var audio = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(relative, StringComparison.OrdinalIgnoreCase));
                if (audio == null || !AudioType(name) || audio.Length is <= 0 or > 256 * 1024 * 1024)
                    return new(chart, objects, null) { Timing = timing };
                // Never extract a path from the archive. Only copy the selected audio to a generated file.
                var temp = TempPath(Path.GetExtension(name));
                try
                {
                    using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
                    using var sound = audio.Open();
                    byte[] block = new byte[65536];
                    int n;
                    while ((n = sound.Read(block)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (output.Position + n > audio.Length) throw new InvalidDataException("谱包音频长度无效");
                        output.Write(block, 0, n);
                    }
                    if (output.Position != audio.Length) throw new InvalidDataException("谱包音频不完整");
                    return new(chart, objects, temp, true) { Timing = timing };
                }
                catch { RemoveTemp(temp); throw; }
            }
            throw md5 != null ? mismatch : new InvalidDataException("谱包里没有可用的 mania 难度");
        }

        using var file = File.OpenRead(path);
        byte[] data = Read(file, file.Length);
        if (!Match(data)) throw mismatch;
        var map = Analyzer.Parse(data, path, true, false, out var notes, out var filename, timing)
            ?? throw new InvalidDataException("需要原生 osu!mania 谱面");
        string? track = null;
        if (AudioType(filename))
        {
            if (Path.GetFileName(path).Length == 64 && Path.GetFileName(path).Equals(map.Hash, StringComparison.OrdinalIgnoreCase))
            {
                try { track = LazerAudio(dataFolder, map, filename); }
                catch (Exception e) { Debug.WriteLine(e.Message); } // Audio is optional if the database is busy or incompatible.
            }
            else if (Path.GetFileName(filename) == filename && filename.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
            {
                var candidate = Path.Combine(Path.GetDirectoryName(path)!, filename);
                if (File.Exists(candidate) && !File.GetAttributes(candidate).HasFlag(FileAttributes.ReparsePoint)) track = candidate;
            }
        }
        return new(map, notes, track) { Timing = timing, AudioExtension = Path.GetExtension(filename) };
    }

    // Open only a disposable snapshot. No locks, migration or sidecar files in the game directory.
    internal static string? LazerAudio(string root, Chart map, string filename)
    {
        string db = Path.Combine(root, "client.realm");
        if (!File.Exists(db)) return null;
        string dir = Directory.CreateTempSubdirectory("Mania-Realm-").FullName;
        try
        {
            string snapshot = Path.Combine(dir, "library.realm");
            File.Copy(db, snapshot);
            using var realm = Realm.GetInstance(new RealmConfiguration(snapshot) { IsDynamic = true, IsReadOnly = true });
            foreach (var row in realm.DynamicApi.All("Beatmap").Filter("MD5Hash == $0", map.ReplayMd5))
            {
                if (row.DynamicApi.Get<string>("Hash") != map.Hash) continue;
                var set = row.DynamicApi.Get<IRealmObjectBase>("BeatmapSet");
                if (set == null || set.DynamicApi.Get<bool>("DeletePending")) continue;
                foreach (var item in set.DynamicApi.GetList<IRealmObjectBase>("Files"))
                {
                    if (!string.Equals(item.DynamicApi.Get<string>("Filename"), filename, StringComparison.OrdinalIgnoreCase)) continue;
                    var hash = item.DynamicApi.Get<IRealmObjectBase>("File")?.DynamicApi.Get<string>("Hash");
                    if (hash?.Length != 64 || !hash.All(Uri.IsHexDigit)) continue;
                    string path = Path.Combine(root, "files", hash[..1], hash[..2], hash);
                    if (File.Exists(path)) return path;
                }
            }
            return null;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    internal static string TempPath(string extension) => Path.Combine(Path.GetTempPath(), $"Mania-{Guid.NewGuid():N}{extension}");
    internal static void RemoveTemp(string? path)
    {
        if (path != null)
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    public void Dispose() { if (Temporary) RemoveTemp(Audio); }
}
