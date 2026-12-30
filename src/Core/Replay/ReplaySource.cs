using System.IO.Compression;
using System.Security.Cryptography;
using Realms;

namespace Mania;

internal sealed record ReplaySource(Chart Chart, Note[] Notes, string? Audio, bool Temporary = false) : IDisposable
{
    internal List<(double Time, double Beat)> Timing { get; init; } = [];
    internal byte[]? Background { get; init; }
    (string? Title, string? Artist) Unicode { get; init; }
    internal string CoverTitle => Unicode.Title is { Length: > 0 } title ? title : Chart.Title;
    internal string CoverArtist => Unicode.Artist is { Length: > 0 } artist ? artist : Chart.Artist;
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

    static string? BackgroundName(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data));
        bool events = false;
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.StartsWith('[')) events = line == "[Events]";
            if (!events || !(line.StartsWith("0,") || line.StartsWith("Background,"))) continue;
            var name = line.Split(',', 3).ElementAtOrDefault(2)?.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            name = name.StartsWith('"') ? name.Split('"').ElementAtOrDefault(1) : name.Split(',')[0];
            if (name != null && Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp")
                return name.Replace('\\', '/');
        }
        return null;
    }

    static byte[]? BackgroundData(string? path, ZipArchiveEntry? entry = null)
    {
        try
        {
            if (entry == null && (path == null || !File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))) return null;
            using var stream = entry?.Open() ?? File.OpenRead(path!);
            return Read(stream, entry?.Length ?? stream.Length);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return null; }
    }

    static bool Matches(byte[] bytes, string? md5) => string.IsNullOrEmpty(md5) ||
        Convert.ToHexStringLower(MD5.HashData(bytes)).Equals(md5, StringComparison.OrdinalIgnoreCase);

    static IEnumerable<(ZipArchiveEntry Entry, byte[] Bytes)> Charts(ZipArchive zip, string? md5, CancellationToken ct)
    {
        if (zip.Entries.Count > 20000 || zip.Entries.Sum(e => e.Length) > 3L * 1024 * 1024 * 1024)
            throw new InvalidDataException("谱包过大");
        foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".osu", StringComparison.OrdinalIgnoreCase)))
        {
            ct.ThrowIfCancellationRequested();
            using var input = entry.Open();
            var bytes = Read(input, entry.Length);
            if (Matches(bytes, md5)) yield return (entry, bytes);
        }
    }

    static ZipArchiveEntry? Asset(ZipArchiveEntry chart, string target)
    {
        string relative = Path.Combine(Path.GetDirectoryName(chart.FullName) ?? "", target).Replace('\\', '/');
        return chart.Archive.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(relative, StringComparison.OrdinalIgnoreCase));
    }

    static string? Sibling(string path, string? name)
    {
        if (string.IsNullOrEmpty(name) || Path.GetFileName(name) != name || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var candidate = Path.Combine(Path.GetDirectoryName(path)!, name);
        return File.Exists(candidate) && !File.GetAttributes(candidate).HasFlag(FileAttributes.ReparsePoint) ? candidate : null;
    }

    // List thumbnails only need the matching .osu and illustration. Avoid analysing notes or extracting audio.
    internal static byte[]? ReadCover(string path, string md5, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (path.EndsWith(".osz", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var (entry, bytes) in Charts(zip, md5, ct))
                if (BackgroundName(bytes) is string name) return BackgroundData(null, Asset(entry, name));
            return null;
        }
        if (!path.EndsWith(".osu", StringComparison.OrdinalIgnoreCase)) return BackgroundData(path);
        using var file = File.OpenRead(path);
        var data = Read(file, file.Length);
        return Matches(data, md5) ? BackgroundData(Sibling(path, BackgroundName(data))) : null;
    }

    internal static ReplaySource Open(string path, string? md5, string dataFolder, CancellationToken ct, bool visuals = false)
    {
        ct.ThrowIfCancellationRequested();
        InvalidDataException mismatch = new("谱面与回放的 MD5 不一致，请选择录制时的 .osu 或 .osz");
        List<(double Time, double Beat)> timing = [];
        if (path.EndsWith(".osz", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var (entry, bytes) in Charts(zip, md5, ct))
            {
                timing.Clear();
                if (Analyzer.Parse(bytes, path, true, true, out var objects, out var name, out var unicode, timing) is not { } chart) continue;
                var background = visuals && BackgroundName(bytes) is string bg ? BackgroundData(null, Asset(entry, bg)) : null;
                var audio = Asset(entry, name);
                if (audio == null || !AudioType(name) || audio.Length is <= 0 or > 256 * 1024 * 1024)
                    return new(chart, objects, null) { Timing = timing, Background = background, Unicode = unicode };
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
                    return new(chart, objects, temp, true) { Timing = timing, Background = background, Unicode = unicode };
                }
                catch { RemoveTemp(temp); throw; }
            }
            throw md5 != null ? mismatch : new InvalidDataException("谱包里没有可用的 mania 难度");
        }

        using var file = File.OpenRead(path);
        byte[] data = Read(file, file.Length);
        if (!Matches(data, md5)) throw mismatch;
        var map = Analyzer.Parse(data, path, true, false, out var notes, out var filename, out var original, timing)
            ?? throw new InvalidDataException("需要原生 osu!mania 谱面");
        string? track = null, artwork = null;
        string? cover = visuals ? BackgroundName(data) : null;
        if (Path.GetFileName(path).Equals(map.Hash, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                (track, artwork, var stars) = LazerAssets(dataFolder, map, filename, cover);
                if (stars != null) map = map with { Stars = stars, Estimated = false };
            }
            catch (Exception e) { Debug.WriteLine(e.Message); }
        }
        else
        {
            track = Sibling(path, filename);
            artwork = Sibling(path, cover);
        }
        return new(map, notes, AudioType(filename) ? track : null)
            { Timing = timing, AudioExtension = Path.GetExtension(filename), Background = BackgroundData(artwork), Unicode = original };
    }

    // Resolve the paired difficulties together so scrolling and searching never copy client.realm per row.
    internal static Dictionary<string, string> LazerCovers(string root, IEnumerable<string> hashes, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var wanted = hashes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0 || !File.Exists(Path.Combine(root, "client.realm"))) return result;
        ct.ThrowIfCancellationRequested();
        return LazerFiles.Read(root, realm =>
        {
            foreach (var set in realm.DynamicApi.All("BeatmapSet"))
            {
                ct.ThrowIfCancellationRequested();
                if (set.DynamicApi.Get<bool>("DeletePending")) continue;
                foreach (var map in set.DynamicApi.GetList<IRealmObjectBase>("Beatmaps"))
                {
                    if (map.DynamicApi.Get<string>("MD5Hash") is not string md5 || !wanted.Contains(md5)) continue;
                    var meta = map.DynamicApi.Get<IRealmObjectBase>("Metadata");
                    var name = meta?.DynamicApi.Get<string>("BackgroundFile")?.Replace('\\', '/');
                    if (string.IsNullOrEmpty(name)) continue;
                    foreach (var file in set.DynamicApi.GetList<IRealmObjectBase>("Files"))
                    {
                        if (!string.Equals(file.DynamicApi.Get<string>("Filename")?.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase)) continue;
                        if (LazerFiles.PathFor(root, file) is not string path) continue;
                        result[md5] = path;
                        wanted.Remove(md5);
                        break;
                    }
                    if (wanted.Count == 0) return result;
                }
            }
            return result;
        });
    }

    static (string?, string?, double?) LazerAssets(string root, Chart map, string filename, string? cover)
    {
        if (!File.Exists(Path.Combine(root, "client.realm"))) return default;
        return LazerFiles.Read<(string?, string?, double?)>(root, realm =>
        {
            string? track = null, picture = null;
            double? stars = null;
            foreach (var row in realm.DynamicApi.All("Beatmap").Filter("MD5Hash == $0", map.ReplayMd5))
            {
                if (row.DynamicApi.Get<string>("Hash") != map.Hash) continue;
                var set = row.DynamicApi.Get<IRealmObjectBase>("BeatmapSet");
                if (set == null || set.DynamicApi.Get<bool>("DeletePending")) continue;
                foreach (var item in set.DynamicApi.GetList<IRealmObjectBase>("Files"))
                {
                    var name = item.DynamicApi.Get<string>("Filename")?.Replace('\\', '/');
                    if (string.Equals(name, filename, StringComparison.OrdinalIgnoreCase)) track ??= LazerFiles.PathFor(root, item);
                    if (cover != null && string.Equals(name, cover, StringComparison.OrdinalIgnoreCase)) picture ??= LazerFiles.PathFor(root, item);
                    if (track != null && (cover == null || picture != null)) break;
                }
                // Optional metadata must not prevent loading the matched audio and artwork.
                try
                {
                    double rating = row.DynamicApi.Get<double>("StarRating");
                    if (rating > 0 && double.IsFinite(rating)) stars = rating;
                }
                catch (Exception e) { Debug.WriteLine(e.Message); }
                if (track != null) break;
            }
            return (track, picture, stars);
        });
    }

    internal static string TempPath(string extension) => Path.Combine(Path.GetTempPath(), $"Mania-{Guid.NewGuid():N}{extension}");
    internal static void RemoveTemp(string? path)
    {
        if (path != null)
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    public void Dispose() { if (Temporary) RemoveTemp(Audio); }
}
