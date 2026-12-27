using System.IO.Compression;

namespace Mania;

internal sealed partial class LazerSkin
{
    internal Func<string, Stream> Open { get; }
    static bool SoundFile(string name) => Path.GetFileNameWithoutExtension(name).ToLowerInvariant() is
        "normal-hitnormal" or "soft-hitnormal" or "drum-hitnormal" &&
        Path.GetExtension(name).ToLowerInvariant() is ".wav" or ".ogg" or ".mp3";

    internal byte[]? Sample()
    {
        foreach (string set in new[] { "normal", "soft", "drum" })
            foreach (string extension in new[] { "wav", "ogg", "mp3" })
                if (files.TryGetValue($"{set}-hitnormal.{extension}", out var file))
                {
                    try
                    {
                        using var stream = Open(file);
                        if (stream.Length is < 8 or > 1048576) continue;
                        var bytes = new byte[stream.Length];
                        stream.ReadExactly(bytes);
                        return bytes;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
                }
        return null;
    }

    internal string? Animation(string name, int frame)
    {
        name = Normalize(name);
        if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (name.EndsWith("@2x", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        return files.GetValueOrDefault($"{name}-{frame}@2x.png") ?? files.GetValueOrDefault($"{name}-{frame}.png");
    }

    internal static ReplaySkin FromFiles(string[] paths, int keys, CancellationToken ct)
    {
        if (paths.Length is 0 or > 8) throw new InvalidDataException("可一次选择 1 到 8 套皮肤");
        List<ZipArchive> opened = [];
        try
        {
            var layers = paths.Select(path =>
            {
                ct.ThrowIfCancellationRequested();
                if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("需要本地皮肤文件");
                var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                static bool Asset(string name) => name.Equals("skin.ini", StringComparison.OrdinalIgnoreCase) || SoundFile(name) ||
                    Path.GetExtension(name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff";
                if (Path.GetFileName(path).Equals("skin.ini", StringComparison.OrdinalIgnoreCase))
                {
                    string root = Path.GetDirectoryName(path)!;
                    var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 8,
                        IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (var file in Directory.EnumerateFiles(root, "*", options))
                    {
                        ct.ThrowIfCancellationRequested();
                        string name = Normalize(Path.GetRelativePath(root, file));
                        if (Asset(name)) files.TryAdd(name, file);
                        if (files.Count > 20000) throw new InvalidDataException("皮肤图片过多");
                    }
                    return new LazerSkin(path, Path.GetFileName(root), files);
                }
                if (Path.GetExtension(path).ToLowerInvariant() is not (".osk" or ".zip"))
                    throw new InvalidDataException("请选择 .osk、.zip 或 skin.ini");
                var zip = ZipFile.OpenRead(path);
                opened.Add(zip);
                if (zip.Entries.Count > 20000) throw new InvalidDataException("皮肤包文件过多");
                string ini = zip.Entries.Select(e => Normalize(e.FullName)).Where(s =>
                    Path.GetFileName(s).Equals("skin.ini", StringComparison.OrdinalIgnoreCase)).MinBy(s => s.Length) ?? "";
                string prefix = ini[..(ini.LastIndexOf('/') + 1)];
                var entries = new Dictionary<string, ZipArchiveEntry>();
                foreach (var e in zip.Entries)
                {
                    string name = Normalize(e.FullName);
                    if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    name = name[prefix.Length..];
                    if (!Asset(name) || name.StartsWith('/') || name.Contains(':') || name.Split('/').Contains("..")) continue;
                    string id = path + "|" + name;
                    if (files.TryAdd(name, id)) entries.Add(id, e);
                }
                // Decode only referenced members. Entry names never become output paths.
                Stream ReadEntry(string id)
                {
                    var entry = entries[id];
                    if (entry.Length is < 1 or > 16 * 1024 * 1024) throw new InvalidDataException("皮肤文件过大或为空");
                    using var input = entry.Open();
                    var data = new byte[entry.Length];
                    input.ReadExactly(data);
                    return new MemoryStream(data, false);
                }
                return new LazerSkin(path, Path.GetFileNameWithoutExtension(path), files, ReadEntry);
            }).ToArray();
            return ReplaySkin.Load(layers[0], keys, ct, layers);
        }
        finally { foreach (var zip in opened) zip.Dispose(); }
    }
}
