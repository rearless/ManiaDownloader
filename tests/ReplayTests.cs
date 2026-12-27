using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Mania;

static class ReplayTests
{
    const string Chart = """
        osu file format v14

        [General]
        AudioFilename: test.wav
        PreviewTime: 1200
        Mode: 3
        [Metadata]
        Title:Motion Study
        Artist:Local Demo
        Creator:Mania
        Version:4K · Practice
        BeatmapID:1234
        [Difficulty]
        CircleSize:4
        OverallDifficulty:7.5
        [TimingPoints]
        0,500,4,2,1,100,1,0
        [HitObjects]
        64,192,1000,1,0
        192,192,1200,128,0,2000:0:0:0:0:
        320,192,1200,1,0
        448,192,1400,1,0
        64,192,1550,1,0
        320,192,1700,1,0
        448,192,1850,1,0
        64,192,2000,1,0
        192,192,2200,1,0
        448,192,2400,1,0
        """;

    static void Blob(BinaryWriter writer, string data)
    {
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(data));
        using var compressed = new MemoryStream();
        var encoder = new SevenZip.Compression.LZMA.Encoder();
        encoder.WriteCoderProperties(compressed);
        compressed.Write(BitConverter.GetBytes(bytes.Length));
        encoder.Code(bytes, compressed, bytes.Length, -1, null);
        writer.Write((int)compressed.Length);
        writer.Write(compressed.ToArray());
    }

    static string Replay(string dir, string name, int mods = 0, bool lazer = false, string? frames = null)
    {
        string path = Path.Combine(dir, name + ".osr");
        using var w = new BinaryWriter(File.Create(path));
        w.Write((byte)3);
        w.Write(lazer ? 30000019 : 20240301);
        void Text(string s) { w.Write((byte)11); w.Write(s); }
        Text(Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(Chart))));
        Text("Player 01"); Text("demo");
        foreach (int n in new[] { 2, 0, 0, 7, 0, 1 }) w.Write((ushort)n);
        w.Write(852640); w.Write((ushort)9); w.Write(false); w.Write(mods);
        w.Write((byte)0); w.Write(DateTime.UtcNow.Ticks);
        Blob(w, frames ?? "0|256|-500|0,-1|256|-500|0,-99|0|0|0,1095|1|0|0,50|0|0|0,161|6|0|0,50|2|0|0,144|10|0|0,55|2|0|0,92|3|0|0,50|2|0|0,103|6|0|0,30|2|0|0,120|10|0|0,70|2|0|0,80|1|0|0,50|0|0|0,350|8|0|0,50|0|0|0,-12345|0|0|333,");
        w.Write(1L);
        if (lazer) Blob(w, """{"mods":[{"acronym":"DT","settings":{"speed_change":1.25}},{"acronym":"MR"}]}""");
        return path;
    }
    internal static (string dir, string osr, string osz) Sample(string root)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "回放 样本")).FullName;
        string pack = Path.Combine(dir, "sample.osz");
        using var zip = ZipFile.Open(pack, ZipArchiveMode.Create);
        using (var other = zip.CreateEntry("a.osu").Open()) other.Write(Encoding.UTF8.GetBytes(Chart.Replace("1234","12")));
        using (var chart = zip.CreateEntry("chart.osu").Open()) chart.Write(Encoding.UTF8.GetBytes(Chart));
        using var sound = new BinaryWriter(zip.CreateEntry("test.wav").Open());
        sound.Write("RIFF"u8); sound.Write(48000 + 36); sound.Write("WAVEfmt "u8);
        sound.Write(16); sound.Write((short)1); sound.Write((short)1); sound.Write(8000); sound.Write(16000);
        sound.Write((short)2); sound.Write((short)16); sound.Write("data"u8); sound.Write(48000);
        for (int i = 0; i < 24000; i++) sound.Write((short)(i >= 8000 && i < 8080 ? 9000 : 0));
        return (dir, Replay(dir, "one"), pack);
    }

    internal static async Task Core(Store store, Action<bool,string> check)
    {
        var (dir, path, pack) = Sample(store.Root);
        var replay = Osr.Load(path);
        check(replay.Header.Counts.SequenceEqual(new[] { 7, 2, 0, 0, 0, 1 }) && replay.Seed == 333 &&
            replay.Frames[0] == new KeyState(995, 1), "mania X masks, signed deltas, score fields and seed marker");
        var config = new Settings { OwnedFolder = dir, DataFolder = Path.Combine(dir, "empty") };
        var library = LibraryIndex.Scan(config, store, _ => { }, default);
        check(library.Replays.Length == 1 && ReplaySource.Find(library, replay.Header.Md5) == pack, "library pairs local .osr by raw map MD5");
        using var source = ReplaySource.Open(pack, replay.Header.Md5, "", default);
        check(source.Chart.Id == 1234 && File.Exists(source.Audio), "matching difficulty and audio inside multi-difficulty archive");
        Duration length = TimeSpan.FromSeconds(10);
        check(SongPreview.StartPosition(source.Chart.PreviewTime, length).TotalMilliseconds == 1200 &&
              SongPreview.StartPosition(0, length) == TimeSpan.Zero, "song preview respects the selected difficulty's timestamp including zero");
        check(SongPreview.StartPosition(-1, length).TotalSeconds == 4 &&
              SongPreview.StartPosition(12000, length).TotalSeconds == 4 &&
              SongPreview.StartPosition(-1, Duration.Automatic) == TimeSpan.Zero, "invalid preview timestamps fall back inside the track");
        check(SongPreview.OnlineUri(new() { Id = 1234, Set = 567 })?.AbsoluteUri == "https://b.ppy.sh/preview/567.mp3" &&
              SongPreview.OnlineUri(new() { Id = 1234 }) == null &&
              SongPreview.OnlineUri(source.Chart with { Set = 567 }) == null, "online preview uses set ID only and local files stay offline");
        string hashPath = Path.Combine(dir, new string('a', 64));
        File.Copy(source.Audio!, hashPath);
        string? copy;
        using (var track = await SongPreview.PrepareLocal(source with { Audio = hashPath, Temporary = false }, default))
        {
            copy = track.Audio;
            check(Path.GetExtension(copy) == ".wav" && File.ReadAllBytes(copy!).SequenceEqual(File.ReadAllBytes(hashPath)),
                "lazer preview restores the original audio extension on a temporary copy");
        }
        check(!File.Exists(copy) && File.Exists(hashPath), "preview cleanup preserves the extensionless original");
        var t = new ReplayTimeline(source, replay);
        check(t.KeysAt(900) == 0 && t.KeysAt(1210) == 6 && t.KeysAt(1300) == 2 && t.KeysAt(999) == 1 &&
            t.Notes[1].Release == 2000 && t.Strikes.Count(s => s.Error == null) == 1, "simultaneous presses, long release, seeking backwards and missed key");
        var dt = Osr.Load(Replay(dir, "dt", 64));
        var lazer = Osr.Load(Replay(dir, "lz", 0, true));
        var mirrored = new ReplayTimeline(source, lazer);
        check(dt.Rate == 1.5 && lazer.Rate == 1.25 && mirrored.Notes[0].Note.Col == 3 &&
            Math.Abs(mirrored.Duration - 4320) < .01, "stable DT, lazer custom rate, mirrored lanes and real-time duration");
        var auto = new ReplayTimeline(source, null);
        check(auto.Strikes.All(s => s.Error == 0) && auto.KeysAt(1240) == 6 && auto.KeysAt(2000) == 1, "auto preview plays notes and releases holds");
        CheckJudgement(source, replay, check);
        var skinPaths = SkinTests.External(dir);
        using (var imported = LazerSkin.FromFiles(skinPaths, 4, default))
        {
            var tap = imported.Columns[0].Note!;
            check(imported.Columns[0].Width == 60 && imported.Columns[0].Key != null &&
                imported.Frame(tap, 0) != imported.Frame(tap, 100) && imported.Frame(tap, 200) == tap,
                "animated .osk and fallback directory load with deterministic frame timing");
        }
        string illustrated = Path.Combine(dir, "illustrated.osu");
        File.WriteAllText(illustrated, Chart.Replace("[TimingPoints]", "[Events]\n0,0,\"cover.png\",0,0\n[TimingPoints]"));
        using var visual = ReplaySource.Open(illustrated, null, "", default, visuals: true);
        check(visual.Background?.Length > 0, "beatmap image selected from local events");
        using var scene = new ReplayCanvas(new ReplayTimeline(visual, null, scenes: true), 640, 360,
            new ReplayOptions { Presentation = new() });
        scene.Draw(3900);
        File.WriteAllText(illustrated, File.ReadAllText(illustrated).Replace("cover.png", "../cover.png"));
        using var unsafePath = ReplaySource.Open(illustrated, null, "", default, visuals: true);
        check(unsafePath.Background == null, "external paths in beatmap background events are ignored");
        var variable = new ReplayTimeline(source with { Timing = [(0, 500), (1000, -50), (1500, 500)] }, null);
        check(variable.Distance(1000) == 1000 && variable.Distance(1250) == 1500 && variable.Distance(1600) == 2100,
            "scroll distance is continuous across SV and resets at a red line");
        var back = Osr.Load(Replay(dir, "jump", frames: "0|0|0|0,1000|1|0|0,50|2|0|0,-80|4|0|0,20|0|0|0,"));
        check(back.Rewound && back.Frames.SequenceEqual(new KeyState[] { new(970, 4), new(990, 0) }), "replay rewind replaces overlapping frames");
        var seven = Path.Combine(dir, "7k.osu");
        File.WriteAllText(seven, Chart.Replace("CircleSize:4", "CircleSize:7").Replace("448,192", "510,192"));
        using var sevenSource = ReplaySource.Open(seven, null, "", default);
        check(new ReplayTimeline(sevenSource, null).KeysAt(1400) == 68, "7K high bit and hold are independent");
        var wrong = Path.Combine(dir, "wrong.osu");
        File.WriteAllText(wrong, Chart + "\n");
        bool failed = false;
        try { using var ignored = ReplaySource.Open(wrong, replay.Header.Md5, "", default); }
        catch (InvalidDataException) { failed = true; }
        check(failed, "same difficulty ID with different bytes is rejected");
        File.WriteAllBytes(wrong, [0, 1, 2]);
        failed = false;
        try { Osr.Load(wrong); } catch (InvalidDataException) { failed = true; }
        check(failed, "non-mania replay rejected");
        source.Dispose();
        check(!File.Exists(source.Audio), "archive audio cleaned up");
    }

    static void CheckJudgement(ReplaySource source, Osr replay, Action<bool,string> check)
    {
        foreach (var rules in Enum.GetValues<ReplayRules>())
        {
            var perfect = new ReplayTimeline(source, null, rules, true);
            var score = perfect.Judge;
            check(score.Final.Score == 1000000 && score.Final.Accuracy == 1 &&
                score.Final.Max == (rules == ReplayRules.Stable ? 10 : 11), $"{rules} perfect score and hold counting");
            check(score.At(999) == LiveScore.Empty && score.At(1010).Combo == 1 && score.At(1700).Score > score.At(1010).Score &&
                score.At(2500) == score.Final && score.At(999) == LiveScore.Empty, $"{rules} scores are repeatable when seeking backwards");
            var rolling = score.At(1050, animate: true);
            check(rolling.Score > 0 && rolling.Score < score.At(1050).Score && score.At(4000, true) == score.Final &&
                score.At(1050, true) == rolling, $"{rules} rolling counters are independent of frame rate and seek order");
            check(new ReplayPresentation().Length(perfect) == perfect.Duration &&
                Math.Abs(new ReplayPresentation { Scenes = false }.Length(perfect) - 4600) < .01, "disabling scenes preserves gameplay duration");
        }
        var hold = source with { Notes = [new(1000, 0, 2000)], Chart = source.Chart with { Od = 5 } };
        var early = replay with { Frames = [new(1000, 1), new(1200, 0)] };
        var dropped = new ReplayTimeline(hold, early, ReplayRules.Stable).Judge;
        check(dropped.At(1110).Combo == 2 && dropped.At(1200).Combo == 0 && dropped.Final.Miss == 1 &&
            dropped.Final.Judged == 1, "early release breaks combo and misses the combined tail");
        var regrab = early with { Frames = [new(1000, 1), new(1200, 0), new(1550, 1), new(2000, 0)] };
        check(new ReplayTimeline(hold, regrab, ReplayRules.Stable).Judge.Final.Good == 1 &&
            new ReplayTimeline(hold, regrab, ReplayRules.ScoreV2).Judge.Final.Meh == 1,
            "regrab caps the stable and ScoreV2 release grades separately");
        var rounded = early with { Lazer = true, Header = replay.Header with { Counts = [1,1,0,0,0,0] },
            Frames = [new(1000, 1), new(2029, 0)] };
        var reconciled = new ReplayTimeline(hold, rounded).Judge;
        check(reconciled.InferredTails == 1 && reconciled.Final.Great == 1 && reconciled.Events[^1].Time == 2029,
            "only ambiguous half-ms lazer releases may use recorded totals");
        var exact = rounded with { Frames = [new(1000, 1), new(2000, 0)] };
        check(new ReplayTimeline(hold, exact).Judge.Final.Max == 2, "recorded totals cannot override an unambiguous release");
        var tap = hold with { Notes = [new(1000, 0, 1000)] };
        var good = early with { Frames = [new(1020, 1), new(1070, 0)] };
        check(new ReplayTimeline(tap, good).Judge.Final.Score == 968750, "stable all-300 score anchor");
        check(new ReplayTimeline(tap, good with { Mods = ["V2"] }).Judge.Rules == ReplayRules.ScoreV2, "ScoreV2 mod switches rules automatically");
    }

    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Tree(child)) yield return item;
    }

    public static Task Window(Store store, Action<bool,string> check, bool localSkins = false)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var (dir, path, pack) = Sample(store.Root);
                store.Save("settings", new Settings { Source = "本地谱库", AutoScan = false, OwnedFolder = dir, DataFolder = Path.Combine(dir, "empty"), Destination = Path.Combine(dir, "save") });
                var vm = new Session(store, _ => throw new Exception("Unexpected launch"));
                vm.Index = LibraryIndex.Scan(vm.Config, store, _ => { }, default);
                vm.Config.DataFolder = localSkins ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu")
                    : SkinTests.Library(store.Root);
                var window = new MainView(vm, null) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Width = 1340, Height = 872 };
                var shell = (Grid)window.Content;
                void Click(string name) => Tree(shell).OfType<Button>().First(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                async Task Capture(string name)
                {
                    await Task.Delay(280);
                    window.UpdateLayout();
                    var size = shell.LayoutTransform.TransformBounds(new Rect(shell.RenderSize));
                    Console.WriteLine($"{name} window {window.ActualWidth} x {window.ActualHeight}, content {size.Width} x {size.Height}");
                    var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(shell);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(store.Root, name + ".png"));
                    png.Save(stream);
                    if (name is "skin-a" or "skin-b" or "skin-seven" or "seven-analysis")
                    {
                        var frame = Tree(window.ReplayView!).OfType<Image>().Select(i => i.Source).OfType<WriteableBitmap>().Single();
                        var raw = new PngBitmapEncoder();
                        raw.Frames.Add(BitmapFrame.Create(frame));
                        using var preview = File.Create(Path.Combine(store.Root, name + "-preview.png"));
                        raw.Save(preview);
                    }
                }
                window.ContentRendered += async (_, _) =>
                {
                    try
                    {
                        Click("回放渲染");
                        var view = window.ReplayView!;
                        await Capture("empty");
                        await view.Open(path, null);
                        if (view.Current == null) throw new Exception(string.Join(" ", Tree(view).OfType<TextBlock>().Select(t => t.Text)));
                        check(view.Current.Chart.Id == 1234, "UI auto-loads matched difficulty");
                        if (!localSkins) check(view.ActiveSkin == "Studio A" &&
                            Tree(view).OfType<TextBlock>().Any(t => t.Text == "沉浸回放"),
                            "new preferences default to immersive playback with the configured skin");
                        for (int i = 0; i < 30 && !view.AudioPosition.HasValue; i++) await Task.Delay(100);
                        check(view.AudioPosition.HasValue, "WPF media pipeline opens prepared PCM track");
                        view.TogglePlay();
                        await Task.Delay(650);
                        view.Pause();
                        check(Tree(view).OfType<Slider>().Single().Value > 100, "preview clock advances");
                        double paused = Tree(view).OfType<Slider>().Single().Value;
                        await Task.Delay(90);
                        check(Tree(view).OfType<Slider>().Single().Value == paused, "paused playback stops on composition frames");
                        check(view.AudioPosition?.TotalMilliseconds > 150, "preview audio playback advances");
                        int sampleTime = SkinTests.FrameTime + (int)view.Current.Intro;
                        view.Seek(720);
                        await Capture("intro");
                        view.Seek(view.Current.Results + 950);
                        await Capture("results");
                        view.Seek(sampleTime);
                        await Capture("replay");
                        view.ChangePresentation(new() { Layout = ReplayLayout.Classic });
                        await Capture("classic");
                        await view.ChangeRules(ReplayRules.Lazer);
                        check(view.Current.Judge.Rules == ReplayRules.Lazer && view.Current.Judge.Final.Judged == 11, "change rules without changing the replay");
                        view.ChangePresentation(new() { Layout = ReplayLayout.Modern, Standings = true });
                        await Capture("modern");
                        view.ChangePresentation(new() { Layout = ReplayLayout.Analysis });
                        check(Math.Abs(Tree(view).OfType<Slider>().Single().Value - SkinTests.FrameTime) < 1, "analysis skips the extra intro while keeping chart time");
                        await Capture("analysis");
                        await view.ChangeRules(ReplayRules.Stable);
                        view.ChangePresentation(new());
                        var names = await Task.Run(() => SkinTests.Verify(vm.Config.DataFolder, store.Root, view.Current, localSkins, check));
                        async Task WaitFor(Func<bool> ready)
                        {
                            for (int i = 0; i < 250; i++)
                            {
                                if (ready()) return;
                                await Task.Delay(40);
                            }
                            throw new Exception("Skin UI timed out");
                        }
                        void Select(string name) => Tree(view).OfType<Button>().First(b => b.IsEnabled && b.IsVisible &&
                            Tree(b).OfType<TextBlock>().Any(t => t.Text == name) && (name == "皮肤" || b.Name != "ReplaySkin"))
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Task WaitForSkin(string name) => WaitFor(() => view.ActiveSkin == name &&
                            Tree(view).OfType<Button>().Any(b => b.IsEnabled && b.IsVisible &&
                                Tree(b).OfType<TextBlock>().Any(t => t.Text == "导出 MP4")));
                        var skinPanel = Tree(view).OfType<Border>().Single(b => b.Name == "ReplaySkins");
                        Task WaitForRows() => WaitFor(() => Tree(skinPanel).OfType<TextBlock>()
                            .Any(t => t.Text == names[0] && t.IsVisible));
                        bool fullResolution = false, dialogOpened = false;
                        _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
                        {
                            var dialog = window.OwnedWindows.Cast<Window>().Single();
                            fullResolution = dialog.Content is Image { Source: WriteableBitmap { PixelWidth: 1920, PixelHeight: 1080 } };
                            dialog.Close();
                        }));
                        Select("全屏");
                        check(fullResolution && Tree(view).OfType<Image>().Any(i => i.Source is WriteableBitmap { PixelWidth: 960 }),
                            "fullscreen uses a 1080p surface and restores preview");
                        Select("宽屏");
                        check(Tree(view).OfType<Image>().Any(i => i.Source is WriteableBitmap { PixelWidth: 1280 }) &&
                            Math.Abs(Tree(view).OfType<Slider>().Single().Value - sampleTime) < 1, "wide preview preserves the chart position");
                        Select("列表");
                        _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
                        {
                            var dialog = window.OwnedWindows.Cast<Window>().Single();
                            dialogOpened = Tree(dialog).OfType<TextBlock>().Any(t => t.Text == "H.264 编码器");
                            dialog.Close();
                        }));
                        Select("渲染设置");
                        check(dialogOpened, "render settings expose video encoding options");
                        Select("皮肤");
                        await WaitForRows();
                        var search = Tree(view).OfType<TextBox>().Single(t => t.IsVisible);
                        search.Text = names[0].ToLowerInvariant();
                        Select("刷新");
                        await WaitForRows();
                        check(Tree(skinPanel).OfType<TextBlock>().All(t => t.Text != names[1] || !t.IsVisible || names[1].Contains(names[0],
                            StringComparison.OrdinalIgnoreCase)), "skin search survives refresh");
                        search.Clear();
                        window.UpdateLayout();
                        Select(names[0]);
                        await WaitForSkin(names[0]);
                        await Capture("skin-a");
                        var videoA = view.ExportTo(Path.Combine(store.Root, "skin-a.mp4"));
                        Select(names[1]);
                        await WaitForSkin(names[1]);
                        await Capture("skin-b");
                        check(Math.Abs(Tree(view).OfType<Slider>().Single().Value - sampleTime) < 1, "skin selection preserves the paused frame");
                        var videoB = view.ExportTo(Path.Combine(store.Root, "skin-b.mp4"));
                        check(view.Exporting, "skin exports can queue without disabling replay selection");
                        Select("完成");
                        string storedId = store.Read("replay-skin-v1", "");
                        if (!localSkins)
                        {
                            string five = Path.Combine(dir, "five.osu");
                            File.WriteAllText(five, Chart.Replace("CircleSize:4", "CircleSize:5"));
                            await view.Open(null, five);
                            check(view.Current?.Chart.Keys == 5 && view.ActiveSkin == "樱粉" && store.Read("replay-skin-v1", "") == storedId,
                                "unsupported key count falls back without erasing the skin preference");
                        }
                        string seven = Path.Combine(dir, "seven.osu");
                        File.WriteAllText(seven, Chart.Replace("CircleSize:4", "CircleSize:7").Replace("4K · Practice", "7K · Practice")
                            .Replace("448,192", "510,192"));
                        await view.Open(null, seven);
                        await Task.WhenAll(videoA, videoB);
                        check(!view.Exporting, "queued videos finish after opening another map");
                        await Task.Run(() => SkinTests.CheckExports(store.Root, check, sampleTime));
                        bool hasSeven = !localSkins || await Task.Run(() => LazerSkin.Read(vm.Config.DataFolder).Any(s => s.Id == storedId && s.Supports(7)));
                        check(view.Current?.Chart.Keys == 7 && view.ActiveSkin == (hasSeven ? names[1] : "樱粉"),
                            "switching from a 4K replay to 7K resolves the correct skin");
                        var playback = store.Read("replay-presentation-v1", new ReplayPresentation());
                        view.ChangePresentation(playback with { Layout = ReplayLayout.Track, Encoder = VideoEncoder.CPU });
                        view.Seek(SkinTests.FrameTime);
                        await Capture("skin-seven");
                        await view.ExportTo(Path.Combine(store.Root, "skin-seven.mp4"));
                        view.ChangePresentation(playback with { Layout = ReplayLayout.Analysis, Encoder = VideoEncoder.CPU });
                        check(Math.Abs(Tree(view).OfType<Slider>().Single().Value - SkinTests.FrameTime) < 1 &&
                            store.Read("replay-presentation-v1", new ReplayPresentation()).Layout == ReplayLayout.Analysis,
                            "7K layout switch keeps the playhead and stores the selection");
                        await Capture("seven-analysis");
                        await view.ExportTo(Path.Combine(store.Root, "seven-analysis.mp4"));
                        await Task.Run(() => SkinTests.CheckExports(store.Root, check, SkinTests.FrameTime, "skin-seven", "seven-analysis"));
                        view.ChangePresentation(playback);
                        await view.Open(path, null);
                        check(view.ActiveSkin == names[1] && Guid.TryParse(store.Read("replay-skin-v1", ""), out _), "selected skin is restored on next replay");
                        view.Seek(1620);
                        Click("本地谱库");
                        Click("回放渲染");
                        check(view.Current != null, "navigating away keeps replay loaded");
                        window.WindowState = WindowState.Normal;
                        window.Width = 780;
                        window.Height = 510;
                        window.UpdateLayout();
                        await WaitFor(() => window.ActualWidth < 800);
                        Select("皮肤");
                        await WaitForRows();
                        await Capture("skin-small");
                        Select("薄荷");
                        await WaitFor(() => view.ActiveSkin == "薄荷");
                        Select("樱粉");
                        await WaitFor(() => view.ActiveSkin == "樱粉");
                        Select("完成");
                        check(store.Read("replay-skin-v1", "missing") == "", "both built-in palettes remain selectable");
                        await Capture("small");
                        check(window.ActualWidth < 800 && Tree(view).OfType<Button>().Any(b => b.IsVisible &&
                            Tree(b).OfType<TextBlock>().Any(t => t.Text == "导出 MP4")), "compact window retains export action");
                        string output = Path.Combine(store.Root, "sample.mp4");
                        await view.ExportTo(output);
                        check(File.Exists(output) && new FileInfo(output).Length > 1000, "MP4 exported via UI");
                        string exe = ReplayVideo.Locate()!;
                        string old = Path.Combine(store.Root, "old.mp4");
                        File.WriteAllText(old, "preserve");
                        using var stop = new CancellationTokenSource();
                        try
                        {
                            await Task.Run(() => ReplayVideo.Export(exe, view.Current!, new(1080,30), null, old,
                                new CancelProgress(stop), stop.Token));
                        }
                        catch (OperationCanceledException) { }
                        check(stop.IsCancellationRequested && File.ReadAllText(old) == "preserve" && !Directory.EnumerateFiles(store.Root, "*.part.mp4").Any(), "cancellation keeps original and deletes partial output");
                        string md5 = view.Current!.Chart.ReplayMd5;
                        await view.Open(null, pack, md5);
                        check(view.Current?.Recording == null, "Auto demonstration can replace a loaded replay");
                        await view.Open(path, null);
                        vm.Index = new();
                        await view.Open(path, null);
                        check(view.Current == null && Tree(view).OfType<TextBlock>().Any(t => t.Text == "补选谱面"), "manual pairing offered for an unindexed replay");
                        await view.Open(null, pack);
                        check(view.Current?.Recording != null, "manual selection recovers the pending replay");
                        string hd = Path.Combine(store.Root, "silent1080.mp4");
                        await Task.Run(() => ReplayVideo.Export(exe, view.Current!, new(1080,30,450,true), null, hd, null, default));
                        check(new FileInfo(hd).Length > 1000, "1080p30 silent rendering");
                        var stack = SkinTests.External(dir);
                        await view.OpenSkinStack(stack);
                        check(view.ActiveSkin.StartsWith("Animated + ") && Tree(view).OfType<TextBlock>().Any(t => t.Text == "音乐和键音"),
                            "local skin stack loads a sample alongside the music track");
                        await view.Open(path, pack);
                        check(view.ActiveSkin.StartsWith("Animated + "), "file stack is restored with the next replay");
                        view.ChangePresentation(new() { Scenes = false, AudioDelay = 320 });
                        string mixed = Path.Combine(store.Root, "keys-music.mp4");
                        await view.ExportTo(mixed);
                        check(File.Exists(mixed) && new FileInfo(mixed).Length > 1000, "skin audio and delayed music export with intro disabled");
                        string noMusic = Path.Combine(dir, "no-music.osu");
                        File.WriteAllText(noMusic, Chart.Replace("test.wav", "absent.wav"));
                        await view.Open(null, noMusic);
                        string keys = Path.Combine(store.Root, "keys-only.mp4");
                        await view.ExportTo(keys);
                        check(Tree(view).OfType<TextBlock>().Any(t => t.Text == "仅键音") &&
                            File.Exists(keys) && new FileInfo(keys).Length > 1000, "key-only export works without a music file");
                        done.TrySetResult();
                    }
                    catch (Exception e) { done.TrySetException(e); }
                    finally { window.ReplayView?.Dispose(); app.Shutdown(); }
                };
                app.Run(window);
            }
            catch (Exception e) { done.TrySetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    sealed class CancelProgress(CancellationTokenSource stop) : IProgress<double>
    {
        public void Report(double fraction) => stop.Cancel();
    }
}
