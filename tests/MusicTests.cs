using Mania;
using Realms;
using Realms.Schema;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class MusicTests
{
    // Only the fields used by music and background browsing. No live game files.
    static string Fixture(Store store, bool backgrounds = false)
    {
        var root = Directory.CreateDirectory(Path.Combine(store.Root, backgrounds ? "backgrounds" : "music")).FullName;
        var config = new RealmConfiguration(Path.Combine(root, "client.realm"))
        {
            IsDynamic = true,
            Schema = new RealmSchema.Builder
            {
                new ObjectSchema.Builder("BeatmapCollection")
                {
                    Property.Primitive("ID", RealmValueType.Guid),
                    Property.Primitive("Name", RealmValueType.String),
                    Property.PrimitiveList("BeatmapMD5Hashes", RealmValueType.String, areElementsNullable: true)
                },
                new ObjectSchema.Builder("BeatmapSet")
                {
                    Property.Primitive("DeletePending", RealmValueType.Bool),
                    Property.ObjectList("Beatmaps", "Beatmap"), Property.ObjectList("Files", "Usage")
                },
                new ObjectSchema.Builder("Beatmap")
                {
                    Property.Primitive("MD5Hash", RealmValueType.String), Property.Primitive("OnlineMD5Hash", RealmValueType.String),
                    Property.Primitive("DifficultyName", RealmValueType.String), Property.Object("Metadata", "Metadata")
                },
                new ObjectSchema.Builder("Metadata")
                {
                    Property.Primitive("Title", RealmValueType.String), Property.Primitive("TitleUnicode", RealmValueType.String),
                    Property.Primitive("Artist", RealmValueType.String), Property.Primitive("ArtistUnicode", RealmValueType.String),
                    Property.Primitive("Tags", RealmValueType.String),
                    Property.Primitive("BackgroundFile", RealmValueType.String), Property.Primitive("AudioFile", RealmValueType.String)
                },
                new ObjectSchema.Builder("Usage") { Property.Primitive("Filename", RealmValueType.String), Property.Object("File", "File") },
                new ObjectSchema.Builder("File") { Property.Primitive("Hash", RealmValueType.String) }
            }
        };
        using var realm = Realm.GetInstance(config);
        realm.Write(() =>
        {
            IRealmObjectBase Row(string type) => realm.DynamicApi.CreateObject(type);
            var set = Row("BeatmapSet");
            string Asset(string filename, char id)
            {
                string hash = new(id, 64);
                var file = Row("File");
                file.DynamicApi.Set("Hash", hash);
                var usage = Row("Usage");
                usage.DynamicApi.Set("Filename", filename);
                usage.DynamicApi.Set("File", RealmValue.Object(file));
                set.DynamicApi.GetList<IRealmObjectBase>("Files").Add(usage);
                var dir = Directory.CreateDirectory(Path.Combine(root, "files", hash[..1], hash[..2]));
                return Path.Combine(dir.FullName, hash);
            }
            void Sound(string filename, char id, bool exists = true)
            {
                string path = Asset(filename, id);
                if (!exists) return;
                using var writer = new BinaryWriter(File.Create(path));
                const int size = 20 * 16000;
                writer.Write("RIFF"u8); writer.Write(size + 36); writer.Write("WAVEfmt "u8);
                writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(8000);
                writer.Write(16000); writer.Write((short)2); writer.Write((short)16);
                writer.Write("data"u8); writer.Write(size); writer.Write(new byte[size]);
            }
            void Map(string md5, string filename, string title, string unicode = "", string? background = null)
            {
                var meta = Row("Metadata");
                meta.DynamicApi.Set("Title", title);
                meta.DynamicApi.Set("TitleUnicode", unicode);
                meta.DynamicApi.Set("Artist", "Local");
                if (md5 == "normal") meta.DynamicApi.Set("Tags", "J-pop Anime opening");
                meta.DynamicApi.Set("AudioFile", filename);
                if (background != null) meta.DynamicApi.Set("BackgroundFile", background);
                var map = Row("Beatmap");
                map.DynamicApi.Set("MD5Hash", md5);
                map.DynamicApi.Set("OnlineMD5Hash", "online-" + md5);
                map.DynamicApi.Set("DifficultyName", md5);
                map.DynamicApi.Set("Metadata", RealmValue.Object(meta));
                set.DynamicApi.GetList<IRealmObjectBase>("Beatmaps").Add(map);
            }
            if (backgrounds)
            {
                // Only the UI decodes the contents. Here we check the path resolution.
                void Picture(string name, char hash) => File.WriteAllBytes(Asset(name, hash), new byte[] { 1 });
                Picture("art/dawn.JPG", 'e');
                Map("dawn", "", "Dawn", background: @" ART\Dawn.jpg ");
                set = Row("BeatmapSet");
                Picture("shared.jpg", 'e');
                Map("shared", "", "Shared", background: "shared.jpg");
                set = Row("BeatmapSet");
                Asset("gone.png", '7');
                Picture("unsafe.png", 'z');
                Picture("unrelated.png", '8');
                Picture("song.wav", '9');
                Map("gone", "", "Missing", background: "gone.png");
                Map("unsafe", "", "Bad hash", background: "unsafe.png");
                Map("nopic", "", "Wrong extension", background: "song.wav");
                set = Row("BeatmapSet");
                Picture("cover.png", 'f');
                Picture("other.png", '1');
                Map("normal", "", "Night", background: "cover.png");
                Map("expert", "", "Night", background: "other.png");
                set = Row("BeatmapSet");
                set.DynamicApi.Set("DeletePending", true);
                Picture("deleted.jpg", '2');
                Map("deleted", "", "Deleted", background: "deleted.jpg");
                return;
            }
            Sound("first.wav", 'a');
            Sound("sub/other.wav", 'b');
            Sound("missing.wav", 'c', false);
            Sound("bad.wav", 'z', false);
            Map("easy", "FIRST.WAV", "Dawn", "黎明");
            Map("hard", "first.wav", "Dawn", "黎明");
            Map("night", "sub\\Other.wav", "Night");
            Map("bad", "bad.wav", "Invalid hash");
            Map("missing", "missing.wav", "Missing");
            Map("virtual", "virtual", "No track");
            set = Row("BeatmapSet");
            set.DynamicApi.Set("DeletePending", true);
            Sound("deleted.wav", 'd');
            Map("deleted", "deleted.wav", "Deleted");
            void Collection(string name, params string[] entries)
            {
                var folder = Row("BeatmapCollection");
                folder.DynamicApi.Set("ID", Guid.NewGuid());
                folder.DynamicApi.Set("Name", name);
                foreach (var item in entries) folder.DynamicApi.GetList<string>("BeatmapMD5Hashes").Add(item);
            }
            Collection("A", "NIGHT", "easy", "hard", "missing", "deleted", "bad", "unknown", "virtual");
            Collection("B", "online-hard");
            Collection("C");
        });
        return root;
    }

    internal static void Core(Store store, Action<bool, string> check)
    {
        string root = Fixture(store);
        string path = Path.Combine(root, "client.realm");
        var bytes = File.ReadAllBytes(path);
        var library = LazerMusic.Load(root, default);
        check(bytes.SequenceEqual(File.ReadAllBytes(path)), "music uses a disposable Realm snapshot");
        check(library.All.Tracks.Length == 2 && library.All.Missing == 3 && library.Collections.Length == 3,
            "all songs deduplicate audio, skip missing files, invalid hashes, virtual and deleted maps");
        var a = library.Collections[0];
        check(a.Missing == 5 && a.Tracks.Select(s => s.Title).SequenceEqual(["Night", "黎明"]),
            "folder order, case-insensitive MD5 and paths, per-difficulty audio, missing entries");
        check(library.Collections[1].Tracks.Single().Difficulty == "hard" && library.Collections[2].Tracks.Length == 0,
            "online hash fallback, shared audio across collections and empty folders");
        var queue = new MusicQueue();
        queue.Start(a.Tracks, 0);
        check(queue.Move(1, true) && queue.Current == a.Tracks[1] && !queue.Move(1, true), "sequence stops after last track");
        queue.SetMode(MusicMode.Repeat);
        check(queue.Move(1, true) && queue.Current == a.Tracks[0], "playlist repeat wraps");
        queue.SetMode(MusicMode.Single);
        check(queue.Move(1, true) && queue.Current == a.Tracks[0] && queue.Move(-1) && queue.Current == a.Tracks[1],
            "single repeat allows manual skip");
        queue.SetMode(MusicMode.Shuffle);
        check(queue.Current == a.Tracks[1] && queue.Move(1) && queue.Current == a.Tracks[0] && queue.Move(-1)
            && queue.Current == a.Tracks[1], "shuffle retains current song and previous order");

        var covers = Fixture(store, backgrounds: true);
        var db = Path.Combine(covers, "client.realm");
        var original = File.ReadAllBytes(db);
        var paths = LazerFiles.Backgrounds(covers, 12, default);
        check(paths.Length == 2 && paths.All(File.Exists) && paths.Any(p => Path.GetFileName(p) == new string('e', 64)) &&
            paths.Any(p => Path.GetFileName(p)[0] is 'f' or '1'),
            "backgrounds resolve mixed paths without audio, one per set, skipping duplicate, deleted, missing and invalid files");
        check(Path.GetFileName(paths[0])[0] is 'f' or '1' && Path.GetFileName(paths[1])[0] == 'e',
            "anime-tagged sets take priority and untagged art fills the remaining slots");
        check(LazerFiles.Backgrounds(covers, 1, default).Length == 1 && original.SequenceEqual(File.ReadAllBytes(db)),
            "background sampling respects the limit and leaves the live Realm unchanged");
        check(LazerFiles.Backgrounds(covers, 0, default).Length == 0 && LazerFiles.Backgrounds("", 10, default).Length == 0 &&
            LazerFiles.Backgrounds(root, 10, default).Length == 0, "disabled, unconfigured and coverless libraries return no images");
        var cancelled = new CancellationToken(true);
        bool stopped = false;
        try { LazerFiles.Backgrounds(covers, 4, cancelled); }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancelled) { stopped = true; }
        check(stopped, "cancelled background reads stop before opening the database");
    }

    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Tree(VisualTreeHelper.GetChild(root, i))) yield return item;
    }

    internal static Task Window(Store store, Action<bool, string> check)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var session = new Session(store)
                {
                    Config = new Settings { Source = "本地谱库", AutoScan = false, Covers = false, DataFolder = Fixture(store),
                        Destination = Path.Combine(store.Root, "sink") },
                    Favorites = [new Chart { Id = 8, Title = "Saved chart", Keys = 7 }]
                };
                var window = new MainView(session, null)
                {
                    ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Width = 780, Height = 510
                };
                void Click(string label)
                {
                    window.UpdateLayout();
                    var button = Tree(window).OfType<Button>().FirstOrDefault(b => b.IsEnabled &&
                        (AutomationProperties.GetName(b) == label || Equals(b.ToolTip, label)
                         || Tree(b).OfType<TextBlock>().Any(t => t.Text == label)));
                    if (button == null) throw new Exception("Missing button " + label);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                async Task Wait(Func<bool> ready)
                {
                    for (int i = 0; i < 150 && !ready(); i++) await Task.Delay(30);
                    if (!ready()) throw new Exception("Window timeout " + string.Join(" ", Tree(window)
                        .OfType<TextBlock>().Select(t => t.Text).Where(s => s.Length > 4)));
                }
                window.ContentRendered += async (_, _) =>
                {
                    try
                    {
                        Click("我的收藏");
                        window.UpdateLayout();
                        var page = Tree(window).OfType<MusicPage>().Single();
                        var player = page.Player;
                        await Wait(() => page.Songs.Items.Count == 2);
                        check(page.Folders.Items.Count == 4 && page.FolderName.Text == "A", "first playable lazer collection opens by default");
                        page.Folders.SelectedIndex = 3;
                        check(page.Songs.Items.Count == 0 && !((Button)page.PlayAllButton.Content).IsEnabled, "empty playlist disables play all");
                        page.Folders.SelectedIndex = 1;
                        var search = Tree(page).OfType<TextBox>().Single();
                        search.Text = "dawn";
                        check(page.Songs.Items.Count == 1, "search finds alternate romanized title");
                        search.Clear();
                        Click("Night");
                        Click("下一首");
                        Click("上一首");
                        await Wait(() => player.Playing && player.Position > .1);
                        check(player.Current?.Title == "Night" && player.Duration > 19, "rapid skips play the complete last selected file");
                        Click("暂停音乐");
                        page.Progress.Value = 16;
                        page.Volume.Value = 12;
                        await Wait(() => player.Position >= 15.9);
                        check(!player.Playing && player.Volume == .12, "seek and volume while paused");
                        Click("播放音乐");
                        page.Folders.SelectedIndex = 2;
                        page.Progress.Value = 19.4;
                        await Wait(() => player.Playing && player.Current?.Title == "黎明" && player.Position > .05);
                        check(player.Queue.Count == 2, "natural end advances in original queue while browsing another folder");
                        Click("爱心谱面");
                        await Wait(() => session.Results.Any(s => s.Title == "Saved chart"));
                        check(player.Playing, "original favorites still work with music in background");
                        Click("暂停音乐");
                        check(!player.Playing, "sidebar pauses music");
                        Click("音乐播放器");
                        Click("顺序播放");
                        Click("列表循环");
                        Click("播放全部");
                        await Wait(() => player.Position > .05);
                        page.Progress.Value = 19.5;
                        await Wait(() => player.Position is > .01 and < 1.5);
                        check(player.Playing && player.Queue.Mode == MusicMode.Single, "single repeat restarts after media ends");
                        Click("刷新收藏夹");
                        await Wait(() => page.FolderName.Text == "B" && !page.FolderHint.Text.Contains("正在读取"));
                        check(player.Playing && page.Folders.SelectedIndex == 2, "refresh preserves playback and selected folder");
                        page.Folders.SelectedIndex = 1;
                        player.Queue.SetMode(MusicMode.Repeat);
                        Click("播放全部");
                        await Wait(() => player.Position > .05);
                        bool skipped = false;
                        player.Error += _ => skipped = true;
                        File.Delete(((MusicTrack)page.Songs.Items[1]).Audio);
                        page.Progress.Value = 19.5;
                        await Wait(() => skipped && player.Position > .05);
                        check(player.Playing && player.Current?.Title == "Night", "auto advance skips files removed after loading");
                        var root = session.Config.DataFolder;
                        session.Config.DataFolder = Path.Combine(store.Root, "missing");
                        page.ChangeRoot(true);
                        await Wait(() => page.Notice.Text.Contains("client.realm"));
                        check(!player.Playing && page.Songs.Items.Count == 0, "directory change clears stale tracks and shows setup help");
                        session.Config.DataFolder = root;
                        page.ChangeRoot(true);
                        await Wait(() => page.Songs.Items.Count == 1);
                        check(page.FolderName.Text == "A", "library recovers after correcting the data folder");

                        // One valid local picture alongside the fixture's undecodable image.
                        session.Config.DataFolder = Fixture(store, backgrounds: true);
                        string picture = Path.Combine(session.Config.DataFolder, "files", "e", "ee", new string('e', 64));
                        using (var bitmap = new SkiaSharp.SKBitmap(320, 180))
                        {
                            bitmap.Erase(SkiaSharp.SKColors.Coral);
                            using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                            File.WriteAllBytes(picture, png.ToArray());
                        }
                        Brush? Wall()
                        {
                            window.UpdateLayout();
                            return Tree(window).OfType<Border>().Single(b => b.Name == "LocalCoverArt").Background;
                        }
                        session.Config.Covers = true;
                        Click("谱面搜索");
                        await Wait(() => Wall() is ImageBrush);
                        var cover = (ImageBrush)Wall()!;
                        check(cover.ImageSource.IsFrozen, "search displays a local cover despite a corrupt sibling");
                        // A sharp gap has a steep red-channel step on either side of the coral tile.
                        var image = (BitmapSource)cover.ImageSource;
                        var line = new byte[image.PixelWidth * 4];
                        image.CopyPixels(new Int32Rect(0, image.PixelHeight / 2, image.PixelWidth, 1), line, line.Length, 0);
                        int Red(int x) => line[x * 4 + 2];
                        check(Enumerable.Range(1, image.PixelWidth - 1).Count(x => Math.Abs(Red(x) - Red(x - 1)) > 100) >= 2,
                            "search wall keeps sharp edges between local covers and dark gaps");
                        Click("下载队列");
                        Click("谱面搜索");
                        check(ReferenceEquals(Wall(), cover), "returning to search reuses the same cover wall");
                        Click("下载队列");
                        session.Config.Covers = false;
                        Click("谱面搜索");
                        check(Wall() == null, "turning off covers clears the previous local artwork");
                    }
                    catch (Exception ex) { done.TrySetException(ex); }
                    finally { app.Shutdown(); }
                };
                app.Run(window);
                done.TrySetResult();
            }
            catch (Exception ex) { done.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
