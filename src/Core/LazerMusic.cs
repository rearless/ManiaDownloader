using Realms;

namespace Mania;

internal static class LazerFiles
{
    // Never open the game's live database with Realm. Even its lock files belong in the temporary directory.
    internal static T Read<T>(string root, Func<Realm, T> read)
    {
        string dir = Directory.CreateTempSubdirectory("Mania-Realm-").FullName;
        try
        {
            string snapshot = Path.Combine(dir, "library.realm");
            File.Copy(Path.Combine(root, "client.realm"), snapshot);
            using var realm = Realm.GetInstance(new RealmConfiguration(snapshot) { IsDynamic = true, IsReadOnly = true });
            return read(realm);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // Filenames in the map are lookup keys only. The game stores files by their content hash.
    internal static string? PathFor(string root, IRealmObjectBase usage)
    {
        var hash = usage.DynamicApi.Get<IRealmObjectBase>("File")?.DynamicApi.Get<string>("Hash");
        if (hash?.Length != 64 || !hash.All(Uri.IsHexDigit)) return null;
        string path = Path.Combine(root, "files", hash[..1], hash[..2], hash);
        return File.Exists(path) ? path : null;
    }

    internal static string Normalize(string? name) => (name ?? "").Trim().Replace('\\', '/');

    // Use the mapper's tags rather than guessing from the title or sending artwork off-device.
    static readonly string[] illustrationTags =
    [
        "anime", "アニメ", "动画", "二次元", "vocaloid", "hatsune miku", "初音ミク", "touhou", "東方",
        "visual novel", "galgame", "character song", "vtuber", "hololive", "nijisanji", "love live",
        "bang dream", "idolmaster", "project sekai", "blue archive", "arknights", "genshin impact", "honkai"
    ];

    internal static string[] Backgrounds(string root, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (limit <= 0 || string.IsNullOrWhiteSpace(root) || !File.Exists(Path.Combine(root, "client.realm")) ||
            !Directory.Exists(Path.Combine(root, "files"))) return [];

        return Read(root, realm =>
        {
            token.ThrowIfCancellationRequested();
            var sets = realm.DynamicApi.All("BeatmapSet").AsRealmCollection();
            int count = sets.Count;
            // Sample one set per randomised interval. Bound the work even for libraries
            // full of deleted maps, missing backgrounds or shared cover files.
            int samples = (int)Math.Min(count, 8L * limit);
            var candidates = new List<(int Index, bool Illustrated)>(samples);
            bool? hasTags = null;
            for (int i = 0; i < samples; i++)
            {
                token.ThrowIfCancellationRequested();
                int first = (int)((long)i * count / samples);
                int end = (int)((long)(i + 1) * count / samples);
                int index = Random.Shared.Next(first, end);
                var set = sets[index];
                if (set.DynamicApi.Get<bool>("DeletePending")) continue;
                var maps = set.DynamicApi.GetList<IRealmObjectBase>("Beatmaps");
                if (maps.Count == 0) continue;
                var meta = maps[0].DynamicApi.Get<IRealmObjectBase>("Metadata");
                if (meta == null) continue;
                hasTags ??= meta.ObjectSchema?.Any(p => p.Name == "Tags") == true;
                string tags = hasTags.Value ? meta.DynamicApi.Get<string>("Tags") ?? "" : "";
                candidates.Add((index, illustrationTags.Any(t => tags.Contains(t, StringComparison.OrdinalIgnoreCase))));
            }
            var paths = new List<string>(Math.Min(limit, samples));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in candidates.Shuffle().OrderByDescending(c => c.Illustrated))
            {
                token.ThrowIfCancellationRequested();
                var set = sets[candidate.Index];
                names.Clear();
                foreach (var map in set.DynamicApi.GetList<IRealmObjectBase>("Beatmaps"))
                {
                    token.ThrowIfCancellationRequested();
                    var meta = map.DynamicApi.Get<IRealmObjectBase>("Metadata");
                    string name = Normalize(meta?.DynamicApi.Get<string>("BackgroundFile"));
                    if (Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp" or ".gif")
                        names.Add(name);
                }
                if (names.Count == 0) continue;
                foreach (var file in set.DynamicApi.GetList<IRealmObjectBase>("Files"))
                {
                    token.ThrowIfCancellationRequested();
                    if (names.Contains(Normalize(file.DynamicApi.Get<string>("Filename"))) &&
                        PathFor(root, file) is string path && seen.Add(path))
                    {
                        paths.Add(path);
                        break;
                    }
                }
                if (paths.Count == limit) break;
            }
            return paths.ToArray();
        });
    }
}

internal sealed record MusicTrack(string Title, string Artist, string Difficulty, string Audio, string Extension,
    string? Cover, string Keywords)
{
    public string Format => Extension[1..].ToUpperInvariant();
}

internal sealed record MusicFolder(string Key, string Name, MusicTrack[] Tracks, int Missing);

internal sealed record LazerMusic(MusicFolder All, MusicFolder[] Collections)
{
    internal static LazerMusic Load(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(Path.Combine(root, "client.realm")) || !Directory.Exists(Path.Combine(root, "files")))
            throw new DirectoryNotFoundException("请选择包含 client.realm 和 files 的 osu!lazer 游戏数据目录。");
        return LazerFiles.Read(root, realm =>
        {
            var library = new Dictionary<string, MusicTrack>(StringComparer.OrdinalIgnoreCase);
            var maps = new Dictionary<string, MusicTrack>(StringComparer.OrdinalIgnoreCase);
            var online = new Dictionary<string, MusicTrack>(StringComparer.OrdinalIgnoreCase);
            int missing = 0;
            static string Prefer(string? unicode, string? latin, string fallback) =>
                !string.IsNullOrWhiteSpace(unicode) ? unicode : !string.IsNullOrWhiteSpace(latin) ? latin : fallback;

            foreach (var set in realm.DynamicApi.All("BeatmapSet"))
            {
                token.ThrowIfCancellationRequested();
                if (set.DynamicApi.Get<bool>("DeletePending")) continue;
                var files = new Dictionary<string, IRealmObjectBase>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in set.DynamicApi.GetList<IRealmObjectBase>("Files"))
                    files[LazerFiles.Normalize(file.DynamicApi.Get<string>("Filename"))] = file;
                string? Resolve(string name) => name.Length > 0 && files.TryGetValue(name, out var file)
                    ? LazerFiles.PathFor(root, file) : null;

                foreach (var map in set.DynamicApi.GetList<IRealmObjectBase>("Beatmaps"))
                {
                    var meta = map.DynamicApi.Get<IRealmObjectBase>("Metadata");
                    string name = LazerFiles.Normalize(meta?.DynamicApi.Get<string>("AudioFile"));
                    if (meta == null || !ReplaySource.AudioType(name) || Resolve(name) is not string audio)
                    {
                        missing++;
                        continue;
                    }
                    string? title = meta.DynamicApi.Get<string>("Title"), artist = meta.DynamicApi.Get<string>("Artist");
                    string display = Prefer(meta.DynamicApi.Get<string>("TitleUnicode"), title, Path.GetFileNameWithoutExtension(name));
                    string by = Prefer(meta.DynamicApi.Get<string>("ArtistUnicode"), artist, "未知曲师");
                    string difficulty = map.DynamicApi.Get<string>("DifficultyName") ?? "";
                    string? cover = Resolve(LazerFiles.Normalize(meta.DynamicApi.Get<string>("BackgroundFile")));
                    var song = new MusicTrack(display, by, difficulty, audio, Path.GetExtension(name).ToLowerInvariant(),
                        cover, $"{display} {title} {by} {artist} {difficulty}");
                    library.TryAdd(audio, song);
                    if (map.DynamicApi.Get<string>("MD5Hash") is { Length: > 0 } md5) maps.TryAdd(md5, song);
                    if (map.DynamicApi.Get<string>("OnlineMD5Hash") is { Length: > 0 } alias) online.TryAdd(alias, song);
                }
            }

            var folders = new List<MusicFolder>();
            foreach (var collection in realm.DynamicApi.All("BeatmapCollection"))
            {
                token.ThrowIfCancellationRequested();
                var songs = new Dictionary<string, MusicTrack>(StringComparer.OrdinalIgnoreCase);
                int unavailable = 0;
                foreach (string hash in collection.DynamicApi.GetList<string>("BeatmapMD5Hashes"))
                {
                    if (hash != null && (maps.TryGetValue(hash, out var song) || online.TryGetValue(hash, out song)))
                        songs.TryAdd(song.Audio, song);
                    else unavailable++;
                }
                string name = Prefer(collection.DynamicApi.Get<string>("Name"), null, "未命名收藏夹");
                folders.Add(new(collection.DynamicApi.Get<Guid>("ID").ToString(), name, [.. songs.Values], unavailable));
            }
            return new LazerMusic(new("all", "全部本地音乐", [.. library.Values.OrderBy(s => s.Title).ThenBy(s => s.Artist)], missing),
                [.. folders.OrderBy(f => f.Name)]);
        });
    }
}
