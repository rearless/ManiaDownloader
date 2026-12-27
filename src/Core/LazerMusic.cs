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
            static string Normalize(string? name) => (name ?? "").Trim().Replace('\\', '/');
            static string Prefer(string? unicode, string? latin, string fallback) =>
                !string.IsNullOrWhiteSpace(unicode) ? unicode : !string.IsNullOrWhiteSpace(latin) ? latin : fallback;

            foreach (var set in realm.DynamicApi.All("BeatmapSet"))
            {
                token.ThrowIfCancellationRequested();
                if (set.DynamicApi.Get<bool>("DeletePending")) continue;
                var files = new Dictionary<string, IRealmObjectBase>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in set.DynamicApi.GetList<IRealmObjectBase>("Files"))
                    files[Normalize(file.DynamicApi.Get<string>("Filename"))] = file;
                string? Resolve(string name) => name.Length > 0 && files.TryGetValue(name, out var file)
                    ? LazerFiles.PathFor(root, file) : null;

                foreach (var map in set.DynamicApi.GetList<IRealmObjectBase>("Beatmaps"))
                {
                    var meta = map.DynamicApi.Get<IRealmObjectBase>("Metadata");
                    string name = Normalize(meta?.DynamicApi.Get<string>("AudioFile"));
                    if (meta == null || !ReplaySource.AudioType(name) || Resolve(name) is not string audio)
                    {
                        missing++;
                        continue;
                    }
                    string? title = meta.DynamicApi.Get<string>("Title"), artist = meta.DynamicApi.Get<string>("Artist");
                    string display = Prefer(meta.DynamicApi.Get<string>("TitleUnicode"), title, Path.GetFileNameWithoutExtension(name));
                    string by = Prefer(meta.DynamicApi.Get<string>("ArtistUnicode"), artist, "未知曲师");
                    string difficulty = map.DynamicApi.Get<string>("DifficultyName") ?? "";
                    string? cover = Resolve(Normalize(meta.DynamicApi.Get<string>("BackgroundFile")));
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
