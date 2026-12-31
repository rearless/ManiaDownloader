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
        [Events]
        0,0,"art.png",0,0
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

    internal static string Replay(string dir, string name, int mods = 0, bool lazer = false, string? frames = null,
        string? lazerInfo = null)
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
        if (lazer) Blob(w, lazerInfo ?? """{"mods":[{"acronym":"DT","settings":{"speed_change":1.25}},{"acronym":"MR"}]}""");
        return path;
    }
    internal static (string dir, string osr, string osz) Sample(string root)
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "回放 样本")).FullName;
        string pack = Path.Combine(dir, "sample.osz");
        using var zip = ZipFile.Open(pack, ZipArchiveMode.Create);
        using (var other = zip.CreateEntry("a.osu").Open()) other.Write(Encoding.UTF8.GetBytes(Chart.Replace("1234","12")));
        using (var chart = zip.CreateEntry("chart.osu").Open()) chart.Write(Encoding.UTF8.GetBytes(Chart));
        using (var entry = zip.CreateEntry("art.png").Open())
        using (var art = new SkiaSharp.SKBitmap(320, 180))
        using (var canvas = new SkiaSharp.SKCanvas(art))
        using (var paint = new SkiaSharp.SKPaint { IsAntialias = true })
        {
            canvas.Clear(new SkiaSharp.SKColor(80, 117, 192));
            paint.Color = new(255, 202, 142);
            canvas.DrawCircle(235, 78, 47, paint);
            paint.Color = new(86, 69, 145);
            canvas.DrawCircle(82, 255, 166, paint);
            paint.Color = new(34, 38, 88);
            canvas.DrawCircle(310, 265, 161, paint);
            using var data = art.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            data.SaveTo(entry);
        }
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
        using var source = ReplaySource.Open(pack, replay.Header.Md5, "", default, visuals: true);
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
        CheckRecording(dir, t, auto, check);
        CheckJudgement(source, replay, check);
        CheckImmersiveCounts(source, replay, check);
        var skinPaths = SkinTests.External(dir);
        using (var imported = LazerSkin.FromFiles(skinPaths, 4, default))
        {
            var tap = imported.Columns[0].Note!;
            check(imported.Columns[0].Width == 60 && imported.Columns[0].Key != null &&
                imported.Frame(tap, 0) != imported.Frame(tap, 100) && imported.Frame(tap, 200) == tap,
                "animated .osk and fallback directory load with deterministic frame timing");
        }
        string illustrated = Path.Combine(dir, "illustrated.osu");
        File.WriteAllText(illustrated, Chart.Replace("art.png", "cover.png"));
        using var visual = ReplaySource.Open(illustrated, null, "", default, visuals: true);
        check(visual.Background?.Length > 0, "beatmap image selected from local events");
        check(ReplaySource.ReadCover(illustrated, visual.Chart.ReplayMd5, default)?.SequenceEqual(visual.Background!) == true &&
            ReplaySource.ReadCover(illustrated, replay.Header.Md5, default) == null,
            "replay list reads the exact difficulty's local illustration and rejects stale pairings");
        var illustratedTimeline = new ReplayTimeline(visual, null, scenes: true);
        foreach (int brightness in new[] { 0, 35, 100 })
        {
            using var scene = new ReplayCanvas(illustratedTimeline, 640, 360,
                new ReplayOptions { Presentation = new() { Brightness = brightness } });
            byte Blue(double time)
            {
                scene.Draw(time);
                return System.Runtime.InteropServices.Marshal.ReadByte(scene.Pixels, 90 * scene.Stride + 600 * 4);
            }
            check(Blue(0) == 139 && Blue(900) == 139 && Blue(1799) == 139, $"full colour cover throughout intro at {brightness}% game brightness");
            byte game = Blue(3900);
            check(Math.Abs(game - 139 * brightness / 100d) <= 1 && Blue(900) == 139,
                $"gameplay dim and seeking back to the cover at {brightness}% brightness");
            byte reveal = Blue(illustratedTimeline.Results + 120);
            check((brightness == 100 ? reveal == game : reveal > game && reveal < 139) &&
                Blue(illustratedTimeline.Results + 550) == 139, $"results reveal the cover smoothly from {brightness}% gameplay brightness");
        }
        CheckSceneFrames(illustratedTimeline, check);
        CheckLayers(illustratedTimeline, skinPaths, check);
        File.WriteAllText(illustrated, File.ReadAllText(illustrated).Replace("cover.png", "../cover.png"));
        using var unsafePath = ReplaySource.Open(illustrated, null, "", default, visuals: true);
        check(unsafePath.Background == null && ReplaySource.ReadCover(illustrated, unsafePath.Chart.ReplayMd5, default) == null,
            "external paths in beatmap background events are ignored by playback and thumbnails");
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

    static void CheckSceneFrames(ReplayTimeline timeline, Action<bool,string> check)
    {
        var plain = new ReplayTimeline(timeline.Source with { Background = null }, null, scenes: true);
        var visible = new ReplayPresentation { Parts = ReplayPart.Background | ReplayPart.Scenes, Brightness = 100 };
        ReplayCanvas Surface(ReplayTimeline t, ReplayPresentation p) => new(t, 640, 360, new ReplayOptions { Presentation = p });
        using var canvas = Surface(timeline, visible);
        foreach (var (part, time) in new[] { (ReplayPart.Intro, timeline.Intro / 2), (ReplayPart.Results, timeline.Results + 950) })
        {
            byte[] Frame(ReplayCanvas surface, ReplayPlacement? placement = null)
            {
                surface.Draw(time, previewPositions: placement is { } p ? visible.Positions.Add(part, p) : null);
                using var pixels = new MemoryStream(surface.Size);
                surface.WriteFrame(pixels);
                return pixels.ToArray();
            }
            var reference = Frame(canvas);
            using var dark = Surface(timeline, visible with { Parts = ReplayPart.Background | part, Brightness = 0 });
            check(reference.SequenceEqual(Frame(dark)), $"{part} alone keeps its illustration at zero gameplay brightness");

            using var hidden = Surface(timeline, visible with { Parts = part });
            using var noArt = Surface(plain, visible with { Parts = part });
            var without = Frame(hidden);
            check(!reference.SequenceEqual(without) && without.SequenceEqual(Frame(noArt)),
                $"{part} uses artwork only when the background is enabled");

            var moved = Frame(canvas, new ReplayPlacement(460, 320, .65f));
            canvas.Draw(timeline.Intro + 500);
            check(!reference.SequenceEqual(moved) && reference.SequenceEqual(Frame(canvas)),
                $"{part} moves as a group and returns to the same frame after seeking");
        }
    }

    static void CheckLayers(ReplayTimeline timeline, string[] skins, Action<bool,string> check)
    {
        var visible = new ReplayPresentation { Brightness = 100 };
        var hidden = visible with { HudTransparency = 100, ComboTransparency = 100, JudgementTransparency = 100 };
        byte[] Render(ReplayPresentation p, ReplaySkin? skin = null)
        {
            using var canvas = new ReplayCanvas(timeline, 640, 360, new ReplayOptions(Skin: skin) { Presentation = p });
            canvas.Draw(3250);
            using var pixels = new MemoryStream();
            canvas.WriteFrame(pixels);
            return pixels.ToArray();
        }
        var baseline = Render(hidden);
        var hud = Render(hidden with { HudTransparency = 0 });
        var combo = Render(hidden with { ComboTransparency = 0 });
        var grade = Render(hidden with { JudgementTransparency = 0 });
        long Difference(byte[] pixels) => pixels.Select((b, i) => Math.Abs(b - baseline[i])).Sum();
        long partial = Difference(Render(hidden with { HudTransparency = 50 }));
        check(partial > 0 && partial < Difference(hud) && Difference(combo) > 0 && Difference(grade) > 0 &&
            !combo.SequenceEqual(grade), "score overlay, combo and judgement opacity are independent");
        // The second lane has a hold body extending above the screen. Sample the empty third lane.
        int lane = (24 * 640 + 341) * 4;
        int note = (220 * 640 + 341) * 4;
        using var skin = LazerSkin.FromFiles(skins, 4, default);
        var clear = hidden with { LaneTransparency = 100 };
        var cleared = Render(clear);
        check(baseline[lane] == 14 && cleared[lane] == 139 && Render(hidden, skin)[lane] == 0 && Render(clear, skin)[lane] == 139,
            "built-in and local skin lanes reveal the illustration");
        check(baseline[note] == cleared[note] && baseline[note] != baseline[lane], "lane transparency leaves notes untouched");
        var empty = visible with { Parts = ReplayPart.None };
        var black = Render(empty);
        check(Enumerable.Range(0, 640 * 360).All(i => BitConverter.ToUInt32(black, i * 4) == 0xFF000000) &&
            black.SequenceEqual(Render(empty, skin)), "hiding every part leaves no built-in or skin artwork behind");
        foreach (ReplayPart part in Enum.GetValues<ReplayPart>().Where(p => int.IsPow2((int)p) && (p & ReplayPart.Scenes) == 0))
        {
            byte[] isolated = Render(empty with { Parts = part });
            check(!isolated.SequenceEqual(black), $"{part} can render without any other part");
        }
        var onlyScore = Render(empty with { Parts = ReplayPart.Score });
        var onlyAcc = Render(empty with { Parts = ReplayPart.Accuracy });
        var both = Render(empty with { Parts = ReplayPart.Score | ReplayPart.Accuracy });
        check(!onlyScore.SequenceEqual(onlyAcc) && both.SequenceEqual(onlyScore.Zip(onlyAcc, (s, a) => (byte)(s | a))),
            "score and ACC have independent, non-overlapping pixels");
        check(Render(empty with { Parts = ReplayPart.Track }, skin).SequenceEqual(
            Render(visible with { Layout = ReplayLayout.Track }, skin)), "legacy track selection maps to the clean stage");
        var old = System.Text.Json.JsonSerializer.Deserialize<ReplayPresentation>(
            """{"Layout":0,"Scenes":false,"Standings":true,"Meter":false,"Brightness":42,"HitVolume":36}""")!;
        var saved = System.Text.Json.JsonSerializer.Serialize(old with { Parts = old.Parts & ~ReplayPart.Score });
        var restored = System.Text.Json.JsonSerializer.Deserialize<ReplayPresentation>(saved)!;
        check(old.BarNotes && old.Shows(ReplayPart.Standings) && !old.Shows(ReplayPart.Meter | ReplayPart.Scenes) &&
            restored.Parts == (old.Parts & ~ReplayPart.Score) && restored is { BarNotes: true, Brightness: 42, HitVolume: 36 } &&
            !saved.Contains("Layout"), "old preferences migrate once and preserve independent settings");
        check(!(visible with { Parts = (ReplayPart)(1 << 28) }).Valid, "reject unknown replay flags");
        check(old.CountStyle == ReplayCountStyle.List && !(visible with { CountStyle = (ReplayCountStyle)99 }).Valid,
            "old preferences retain the vertical list and unknown count styles are invalid");
        var placed = empty with { Parts = ReplayPart.Score, Positions = empty.Positions.Add(ReplayPart.Score, new(320, 180, 2)) };
        var restoredPosition = System.Text.Json.JsonSerializer.Deserialize<ReplayPresentation>(
            System.Text.Json.JsonSerializer.Serialize(placed))!;
        check(restoredPosition.Valid && restoredPosition.Positions[ReplayPart.Score] == new ReplayPlacement(320, 180, 2) &&
            empty.Positions.Count == 0 && !(placed with { Positions = placed.Positions.Add(ReplayPart.Meter, new(0, 0, -1)) }).Valid,
            "replay positions round-trip, reject invalid scales and leave queued selections immutable");
        foreach (int width in new[] { 640, 1280, 1920 })
        {
            using var surface = new ReplayCanvas(timeline, width, width * 9 / 16, new ReplayOptions { Presentation = placed });
            var regions = new List<ReplayRegion>();
            surface.Draw(3250, regions);
            using var buffer = new MemoryStream();
            surface.WriteFrame(buffer);
            var data = buffer.GetBuffer();
            int minX = width, minY = width, maxX = 0, maxY = 0;
            for (int i = 0; i < surface.Size; i += 4)
            {
                if (data[i] == 0) continue;
                int x = i / 4 % width, y = i / 4 / width;
                minX = Math.Min(minX, x); minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
            }
            float unit = width / 1280f;
            check(regions is [{ Part: ReplayPart.Score, Width: 110, Height: 28 }] &&
                minX >= 208 * unit && maxX <= 432 * unit && minY >= 150 * unit && maxY <= 210 * unit &&
                maxX - minX > 128 * unit && maxY - minY > 25 * unit,
                $"moved and doubled score lands inside the same selection at width {width}");
        }
        var mix = visible with { Parts = ReplayPart.All, Positions = placed.Positions.Add(ReplayPart.Track, new(400, 400, .75f))
            .Add(ReplayPart.Combo, new(1040, 370, 2)).Add(ReplayPart.Offsets, new(955, 300, .7f)) };
        foreach (var art in new ReplaySkin?[] { null, skin })
        {
            using var canvas = new ReplayCanvas(timeline, 640, 360, new ReplayOptions(Skin: art) { Presentation = mix });
            var regions = new List<ReplayRegion>();
            canvas.Draw(3250, regions);
            check(regions.Aggregate(ReplayPart.None, (mask, r) => mask | r.Part) == (ReplayPart.All & ~ReplayPart.Scenes) &&
                mix.Positions.All(pair => regions.Single(r => r.Part == pair.Key).Position == pair.Value) &&
                Math.Abs(regions.Single(r => r.Part == ReplayPart.Judgement).Position.X - 400) < .01,
                "independent analysis and combo positions coexist with stage-relative judgement and all visible layers");
            var comboRegion = regions.Single(r => r.Part == ReplayPart.Combo);
            canvas.Draw(3250, regions, mix.Positions.SetItem(ReplayPart.Track, new(744, 300, 1.5f)));
            var pinned = regions.Single(r => r.Part == ReplayPart.Combo);
            check(pinned.Position == comboRegion.Position && Math.Abs(pinned.Width - comboRegion.Width) < .01 &&
                regions.Single(r => r.Part == ReplayPart.Judgement).Position.X == 744,
                "cached redraw preserves a pinned combo size and moves unpinned feedback with the track");
            canvas.Draw(900, regions);
            check(regions.Select(r => r.Part).SequenceEqual([ReplayPart.Background, ReplayPart.Intro]), "only title layers in intro");
            canvas.Draw(timeline.Results + 950, regions);
            check(regions.Select(r => r.Part).SequenceEqual([ReplayPart.Background, ReplayPart.Results]), "only result layers in outro");
        }
        var custom = new ReplayOptions { Presentation = visible with { ScrollSpeed = 25 } };
        check(Math.Abs(custom.ApproachMs(1.5) - 459.4) < .01 && (custom with { Presentation = visible }).ApproachMs(1) == 650,
            "custom scroll speed uses the game conversion and can revert to a timing preset");
    }

    static void CheckImmersiveCounts(ReplaySource source, Osr replay, Action<bool,string> check)
    {
        // One tap per grade, ending with an unpressed note. The .osr header has different totals.
        var taps = source with { Chart = source.Chart with { Od = 5 },
            Notes = [new(1000, 0, 1000), new(1400, 0, 1400), new(1800, 0, 1800),
                new(2200, 0, 2200), new(2600, 0, 2600), new(3000, 0, 3000)] };
        var input = replay with { Frames = [new(1000, 1), new(1050, 0), new(1430, 1), new(1480, 0),
            new(1860, 1), new(1910, 0), new(2295, 1), new(2345, 0), new(2475, 1), new(2525, 0)] };
        var t = new ReplayTimeline(taps, input) { Rivals = Enumerable.Repeat(replay.Header, 4).ToArray() };
        var hud = new ReplayPresentation { Layout = ReplayLayout.Immersive, Brightness = 0, Meter = false };
        var options = new ReplayOptions { Presentation = hud };
        using var canvas = new ReplayCanvas(t, 640, 360, options);
        using var ranked = new ReplayCanvas(t, 640, 360, options with { Presentation = hud with { Standings = true, Meter = true } });
        const int rowBytes = 130 * 4;
        byte[] Left(ReplayCanvas surface, int time, int top = 170, int bottom = 340)
        {
            surface.Draw(time - t.Start);
            var pixels = new byte[(bottom - top) * rowBytes];
            for (int y = top; y < bottom; y++)
                System.Runtime.InteropServices.Marshal.Copy(surface.Pixels + y * surface.Stride, pixels, (y - top) * rowBytes, rowBytes);
            return pixels;
        }
        var start = Left(canvas, 999);
        var previous = start;
        int lastRow = -1;
        foreach (var hit in t.Judge.Events)
        {
            var current = Left(canvas, hit.Time);
            int changed = current.AsSpan().CommonPrefixLength(previous);
            check(changed < current.Length && changed / rowBytes > lastRow && Left(canvas, hit.Time - 1).SequenceEqual(previous),
                $"immersive grade {hit.Grade} updates its own row at the judgement, including after rewind");
            lastRow = changed / rowBytes;
            previous = current;
        }
        check(t.Judge.Final.Counts.All(n => n == 1) && Left(ranked, 3200).SequenceEqual(previous) &&
            !Left(ranked, 3200, 0, 100).SequenceEqual(Left(canvas, 3200, 0, 100)) && Left(canvas, 999).SequenceEqual(start),
            "five standings fit above the six live counts and hiding them preserves all rows");

        var grid = hud with { Parts = ReplayPart.Counts, CountStyle = ReplayCountStyle.Grid };
        var rolling = grid with { CountStyle = ReplayCountStyle.RollingGrid };
        using var direct = new ReplayCanvas(t, 1280, 720, options with { Presentation = grid });
        using var animated = new ReplayCanvas(t, 1280, 720, options with { Presentation = rolling });
        var regions = new List<ReplayRegion>();
        direct.Draw(0, regions);
        var panel = regions.Single();
        check(panel.Part == ReplayPart.Counts && panel.Width > panel.Height && panel.Position.X > 640,
            "two rows of counts share one draggable region on the right");

        // Read just the digits, excluding the fading grade labels.
        byte[] Number(ReplayCanvas surface, int time, int grade, int width = 60)
        {
            // All fixtures below start with a hit at 1000 ms and have a 1400 ms lead-in.
            surface.Draw(time - t.Start);
            int x = (int)panel.Position.X + (grade % 3 - 1) * 60 - 30;
            int y = (int)panel.Position.Y + grade / 3 * 52 - 31;
            var result = new byte[25 * width * 4];
            for (int row = 0; row < 25; row++)
                System.Runtime.InteropServices.Marshal.Copy(surface.Pixels + (y + row) * surface.Stride + x * 4,
                    result, row * width * 4, width * 4);
            return result;
        }
        var zero = Number(direct, 999, 0);
        var one = Number(direct, 1000, 0);
        foreach (var hit in t.Judge.Events)
        {
            var mid = Number(animated, hit.Time + 40, hit.Grade);
            check(Number(direct, hit.Time - 1, hit.Grade).SequenceEqual(zero) &&
                Number(direct, hit.Time, hit.Grade).SequenceEqual(one) &&
                !mid.SequenceEqual(zero) && !mid.SequenceEqual(one) &&
                Number(animated, hit.Time + 150, hit.Grade).SequenceEqual(one) &&
                Number(animated, hit.Time + 40, hit.Grade).SequenceEqual(mid),
                $"grid cell {hit.Grade} updates directly or rolls to the same count and rewinds deterministically");
        }
        var run = new ReplayTimeline(taps with { Notes = [
            .. Enumerable.Range(0, 10).Select(i => new Note(1000 + i * 200, 0, 1000 + i * 200)),
            new(3000, 0, 3000), new(3000, 1, 3000), new(3040, 2, 3040)] }, null);
        using var fast = new ReplayCanvas(run, 1280, 720, options with { Presentation = rolling });
        using var reference = new ReplayCanvas(run, 1280, 720, options with { Presentation = grid });
        check(!Number(fast, 2840, 0).SequenceEqual(Number(reference, 2800, 0)) &&
            Number(fast, 2950, 0).SequenceEqual(Number(reference, 2800, 0)) &&
            Number(fast, 3060, 0, 30).SequenceEqual(Number(reference, 2800, 0, 30)) &&
            run.Judge.Final.Max == 13 && Number(fast, 3180, 0).SequenceEqual(Number(reference, 3180, 0)),
            "rolling counts carry from 9 to 10 and keep the tens digit still through a chord and a rapid tap");
        fast.CountPreviewAge = 0;
        var firstFrame = Number(fast, 3060, 0);
        fast.CountPreviewAge = ReplayCanvas.CountRollMs;
        var lastFrame = Number(fast, 3060, 0);
        check(!firstFrame.SequenceEqual(lastFrame) && lastFrame.SequenceEqual(Number(reference, 3060, 0)),
            "the editor animates a frozen sample and stops with the full count visible");
        var dt = new ReplayTimeline(taps, input with { Rate = 1.5 });
        using var faster = new ReplayCanvas(dt, 1280, 720, options with { Presentation = rolling });
        check(Number(faster, 1040, 0).SequenceEqual(Number(animated, 1040, 0)) &&
            Number(faster, 1140, 0).SequenceEqual(one), "DT keeps the same real-time digit animation");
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
            var intro = new ReplayPresentation { Parts = ReplayPart.Intro };
            var results = new ReplayPresentation { Parts = ReplayPart.Results };
            check(intro.Start(perfect) == 0 && intro.Length(perfect) == perfect.GameplayLength + perfect.Intro &&
                results.Start(perfect) == perfect.Intro && results.Length(perfect) == perfect.GameplayLength + perfect.Outro,
                "intro and results independently bound the exported timeline");
        }
        var hold = source with { Notes = [new(1000, 0, 2000)], Chart = source.Chart with { Od = 5 } };
        var early = replay with { Frames = [new(1000, 1), new(1200, 0)] };
        var dropped = new ReplayTimeline(hold, early, ReplayRules.Stable).Judge;
        check(dropped.At(1110).Combo == 2 && dropped.At(1200).Combo == 0 && dropped.Final.Miss == 1 &&
            dropped.Final.Judged == 1, "early release breaks combo and misses the combined tail");
        // Regrab inside the head's 200 window to isolate the grade cap from late-press penalties.
        var regrab = early with { Frames = [new(1000, 1), new(1020, 0), new(1050, 1), new(2000, 0)] };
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
        var pair = tap with { Notes = [new(1000, 0, 1000), new(1100, 0, 1100)] };
        var mixed = good with { Frames = [new(1020, 1), new(1070, 0), new(1100, 1), new(1150, 0)] };
        foreach (var rules in Enum.GetValues<ReplayRules>())
        {
            var judge = new ReplayTimeline(pair, mixed, rules).Judge;
            var stable = judge.At(2000, accuracy: ReplayAccuracy.Stable);
            var lazer = judge.At(2000, accuracy: ReplayAccuracy.Lazer);
            check(stable.Accuracy == 1 && lazer.Accuracy == 605d / 610 && stable == lazer with { Accuracy = 1 } &&
                judge.Final == (rules == ReplayRules.Stable ? stable : lazer), $"{rules} ACC selection is independent of judgement and score");
            var rolling = judge.At(1080, true, ReplayAccuracy.Lazer);
            check(judge.At(1080, true, ReplayAccuracy.Stable).Accuracy == 1 && rolling.Accuracy < 1 && rolling.Accuracy > 300d / 305 &&
                judge.At(2200, true, ReplayAccuracy.Lazer) == lazer && judge.At(1080, true, ReplayAccuracy.Lazer) == rolling,
                $"{rules} both ACC animations survive seeking across interrupted rolls");
        }
        var grades = new LiveScore(0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 6);
        check(grades.AccuracyFor(ReplayAccuracy.Stable) == 950d / 1800 && grades.AccuracyFor(ReplayAccuracy.Lazer) == 955d / 1830,
            "all six judgement weights, including misses, contribute to both ACC formulas");
    }

    static void CheckRecording(string dir, ReplayTimeline replay, ReplayTimeline auto, Action<bool,string> check)
    {
        string path = Path.Combine(dir, "recording.osu");
        File.WriteAllText(path, Chart.Replace("Title:Motion Study", "Title:Motion Study\nTitleUnicode:月明かり\nArtistUnicode:曲師"));
        using var source = ReplaySource.Open(path, null, "", default);
        check(source.CoverTitle == "月明かり" && source.CoverArtist == "曲師" && source.Chart.Title == "Motion Study" &&
            replay.Source.CoverTitle == "Motion Study" && replay.Source.CoverArtist == "Local Demo",
            "cover uses original language metadata when available without changing the chart title");
        var special = new ReplayTimeline(auto.Source with { Chart = auto.Chart with { Title = "CON.live: 4/3?" } }, null);
        string name = ReplayRecording.FolderName(special);
        check(ReplayRecording.ValidName(name) && !ReplayRecording.ValidName("NUL.test") &&
            !ReplayRecording.ValidName("..") && !ReplayRecording.ValidName(@"dir\file"),
            "generated recording names are safe even for reserved devices and path characters");
        check(ReplayRecording.AvailableFolder(path, [(path + " (2)").ToUpperInvariant()]) == path + " (3)",
            "folder numbering skips existing files and pending jobs without regard to case");
        check(ReplayCover.Grade(auto, 1) == "AUTO" && ReplayCover.Grade(replay, 1) == "SS" &&
            ReplayCover.Grade(replay, .999999) == "S" && ReplayCover.Grade(replay, .95) == "A",
            "cover distinguishes autoplay and evaluates the grade before display rounding");
        using var background = ReplayCanvas.DecodeBackground(replay);
        foreach (int width in new[] { 1920, 1440 })
        {
            using var original = ReplayCanvas.LoadCover(background, width, 1080);
            using var plain = ReplayCover.Render(replay, new() { Presentation = new() { Brightness = 0 } },
                ReplayCoverStyle.Plain, background, width);
            check(background != null && plain.GetPixelSpan().SequenceEqual(original.GetPixelSpan()),
                $"plain {width}x1080 cover preserves the cropped artwork without dimming or overlays");
        }
        using var prism = ReplayCover.Render(special, new(), ReplayCoverStyle.Prism, null, 1440);
        using var glow = ReplayCover.Render(special, new(), ReplayCoverStyle.Glow, null, 1440);
        check(prism.GetPixel(1200, 50) == glow.GetPixel(1200, 50) &&
            !prism.GetPixelSpan().SequenceEqual(glow.GetPixelSpan()),
            "both layouts work on the same gradient fallback without artwork");
        var longTitle = new ReplayTimeline(auto.Source with { Chart = auto.Chart with
            { Title = string.Concat(Enumerable.Repeat("星空 🌙 / Night sky ", 40)) } }, null);
        using var wrapped = ReplayCover.Render(longTitle, new(), ReplayCoverStyle.Prism, null, 1440);
        check(!wrapped.GetPixelSpan().SequenceEqual(prism.GetPixelSpan()), "long multilingual cover titles fit the narrow layout");
    }

    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Tree(child)) yield return item;
    }

    public static Task Window(Store store, Action<bool,string> check, bool localSkins = false, bool localCovers = false)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var (dir, path, pack) = Sample(store.Root);
                store.Save("settings", new Settings { Source = "本地谱库", AutoScan = false, CheckUpdates = false, Covers = false,
                    OwnedFolder = localCovers ? "" : dir, DataFolder = localCovers ? "" : Path.Combine(dir, "empty"), Destination = Path.Combine(dir, "save") });
                var vm = new Session(store, _ => throw new Exception("Unexpected launch"));
                vm.Index = LibraryIndex.Scan(vm.Config, store, _ => { }, default);
                vm.Config.DataFolder = localSkins || localCovers ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu")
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
                    if (name == "local-covers")
                    {
                        var panel = Tree(shell).OfType<Border>().Single(b => b.Name == "LocalReplays");
                        var area = panel.TransformToAncestor(shell).TransformBounds(new Rect(panel.RenderSize));
                        var region = new Int32Rect((int)area.Left, (int)area.Top, (int)area.Width, (int)area.Height);
                        var listPng = new PngBitmapEncoder();
                        listPng.Frames.Add(BitmapFrame.Create(new CroppedBitmap(bitmap, region)));
                        using var listFile = File.Create(Path.Combine(store.Root, "local-replays.png"));
                        listPng.Save(listFile);
                    }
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
                        Click("更多功能");
                        Click("回放录制");
                        var view = window.ReplayView!;
                        async Task<string> ExportRecording(string name, ReplayCoverStyle style = ReplayCoverStyle.Prism)
                        {
                            string folder = Path.Combine(store.Root, name);
                            await view.ExportTo(folder, style);
                            string video = Path.Combine(folder, "回放.mp4");
                            check(File.Exists(video) && new FileInfo(video).Length > 1000 &&
                                Directory.EnumerateFileSystemEntries(folder).Count() == 3,
                                $"{name} exports a recording folder with a video and two covers");
                            foreach (var (file, width) in new[] { ("封面-16x9.png", 1920), ("封面-4x3.png", 1440) })
                            {
                                using var cover = SkiaSharp.SKBitmap.Decode(Path.Combine(folder, file));
                                check(cover?.Width == width && cover.Height == 1080, $"{name} {file} decodes at {width}x1080");
                            }
                            return video;
                        }
                        Button Control(string caption) => Tree(view).OfType<Button>()
                            .Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == caption));
                        void CaptureDialog(Window dialog, string name)
                        {
                            dialog.UpdateLayout();
                            var content = (FrameworkElement)dialog.Content;
                            var capture = new RenderTargetBitmap((int)(content.ActualWidth + content.Margin.Left + content.Margin.Right),
                                (int)(content.ActualHeight + content.Margin.Top + content.Margin.Bottom), 96, 96, PixelFormats.Pbgra32);
                            var background = new DrawingVisual();
                            using (var draw = background.RenderOpen())
                                draw.DrawRectangle(dialog.Background, null, new Rect(0, 0, capture.PixelWidth, capture.PixelHeight));
                            capture.Render(background);
                            capture.Render(content);
                            var encoder = new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(capture));
                            using var output = File.Create(Path.Combine(store.Root, name + ".png"));
                            encoder.Save(output);
                        }
                        void Customize(Action<Window> edit, string button = "自定义画面")
                        {
                            Exception? error = null;
                            _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
                            {
                                var dialog = window.OwnedWindows.Cast<Window>().Single();
                                try { edit(dialog); }
                                catch (Exception e) { error = e; }
                                finally { if (dialog.IsVisible) dialog.Close(); }
                            }));
                            Click(button);
                            if (error != null) throw error;
                        }
                        static CheckBox Option(Window dialog, string name) => Tree(dialog).OfType<CheckBox>()
                            .Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == name);
                        static void TogglePart(Window dialog, string name)
                        {
                            var test = Option(dialog, name);
                            test.IsChecked = !test.IsChecked;
                            test.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                        }
                        static void ChooseButton(Window dialog, string name) => Tree(dialog).OfType<Button>()
                            .First(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        static byte[] SamplePixels(Window dialog)
                        {
                            var frame = (WriteableBitmap)Tree(dialog).OfType<Image>().Single(i => i.Name == "SettingsPreview").Source;
                            var pixels = new byte[640 * 360 * 4];
                            frame.CopyPixels(pixels, 640 * 4, 0);
                            return pixels;
                        }
                        check(Control("打开回放").IsEnabled && !Tree(view).OfType<TextBlock>().Any(t => t.Text == "选择回放"),
                            "empty replay has one file picker");
                        foreach (var (width, height) in new[] { (1190, 790), (780, 510) })
                        {
                            window.Width = width;
                            window.Height = height;
                            await Task.Delay(100);
                            window.UpdateLayout();
                            var fps = Control("60 fps");
                            var export = Control("导出录制");
                            var options = Tree(view).OfType<FrameworkElement>().Single(x => x.Name == "ExportOptions");
                            var right = fps.TranslatePoint(new Point(fps.ActualWidth, 0), options).X;
                            check(fps.ActualWidth >= 96 && fps.TranslatePoint(new Point(), options).X >= 0 &&
                                right <= export.TranslatePoint(new Point(), options).X + 1,
                                $"frame rate selector fits beside export at {width}x{height}");
                        }
                        window.Width = 1340;
                        window.Height = 872;
                        Border[] Covers() => Tree(view).OfType<Border>().Where(b => b.Name == "ReplayCover").ToArray();
                        await view.LoadingCovers;
                        if (localCovers)
                        {
                            int paired = vm.Index.Replays.Count(r => vm.Index.ReplayMaps.ContainsKey(r.Header.Md5));
                            Console.WriteLine($"paired {paired} of {vm.Index.Replays.Length}");
                            await Capture("local-covers");
                            check(Covers().Any(c => c.Background is ImageBrush), "local lazer replay cover loaded");
                            var firstTile = Covers().First();
                            while (Covers().Length < paired)
                            {
                                Click("加载更多");
                                await view.LoadingCovers;
                            }
                            Console.WriteLine($"covers {Covers().Count(c => c.Background is ImageBrush)} of {paired}");
                            check(Covers().Length == paired && Covers().First() == firstTile, "paging keeps existing replay thumbnails");
                            window.Width = 780;
                            window.Height = 510;
                            await Capture("local-compact");
                            done.TrySetResult();
                            return;
                        }
                        var listSearch = Tree(view).OfType<TextBox>().Single(t => t.IsVisible);
                        var cover = Covers().Single().Background as ImageBrush;
                        check(cover?.ImageSource is BitmapSource { PixelWidth: 144, PixelHeight: 108, IsFrozen: true },
                            "local replay list loads a small image from the matching OSZ without online covers");
                        listSearch.Text = "no matching title";
                        check(Covers().Length == 0, "filtering removes unmatched thumbnails");
                        listSearch.Text = "4K";
                        await view.LoadingCovers;
                        check((Covers().Single().Background as ImageBrush)?.ImageSource == cover?.ImageSource,
                            "searching by key count restores the cached artwork");
                        listSearch.Clear();
                        var playhead = Tree(view).OfType<Slider>().Single(s => s.Name == "ReplayPosition");
                        var volume = Tree(view).OfType<Slider>().Single(s => s.Name == "PreviewVolume");
                        await Capture("empty");
                        Customize(dialog =>
                        {
                            var before = SamplePixels(dialog);
                            ChooseButton(dialog, "只留键道");
                            check(Option(dialog, "底部按键").IsChecked == true && Option(dialog, "判定提示").IsChecked == false &&
                                !before.SequenceEqual(SamplePixels(dialog)), "empty customizer has a working example and track shortcut");
                            ChooseButton(dialog, "恢复默认");
                            check(before.SequenceEqual(SamplePixels(dialog)), "reset visibly restores the defaults");
                            ChooseButton(dialog, "双排直显");
                            var grid = SamplePixels(dialog);
                            ChooseButton(dialog, "双排滚动");
                            check(!before.SequenceEqual(grid) && !grid.SequenceEqual(SamplePixels(dialog)),
                                "both grid styles update the example preview");
                            ChooseButton(dialog, "游玩");
                            check(grid.SequenceEqual(SamplePixels(dialog)), "the stationary preview shows the settled digits");
                            CaptureDialog(dialog, "count-styles");
                            TogglePart(dialog, "分数");
                            ChooseButton(dialog, "取消");
                        });
                        await view.Open(path, null);
                        if (view.Current == null) throw new Exception(string.Join(" ", Tree(view).OfType<TextBlock>().Select(t => t.Text)));
                        check(view.Current.Chart.Id == 1234, "UI auto-loads matched difficulty");
                        if (!localSkins) check(view.ActiveSkin == "Studio A" && Control("自定义画面").IsEnabled &&
                            !Tree(view).OfType<TextBlock>().Any(t => t.Text == "沉浸回放"),
                            "a single customizer replaces the layout menu and keeps the configured skin");
                        for (int i = 0; i < 30 && !view.AudioPosition.HasValue; i++) await Task.Delay(100);
                        check(view.AudioPosition.HasValue, "WPF media pipeline opens prepared PCM track");
                        check(volume.Value == 75 && view.PreviewLevels.Music == .75, "preview defaults to the previous music volume");
                        view.TogglePlay();
                        volume.Value = 40;
                        check(view.PreviewLevels.Music == .4, "preview volume updates during playback");
                        await Task.Delay(650);
                        view.Pause();
                        check(playhead.Value > 100, "preview clock advances");
                        double paused = playhead.Value;
                        await Task.Delay(90);
                        check(playhead.Value == paused, "paused playback stops on composition frames");
                        check(view.AudioPosition?.TotalMilliseconds > 150, "preview audio playback advances");
                        int sampleTime = SkinTests.FrameTime + (int)view.Current.Intro;
                        view.Seek(720);
                        await Capture("intro");
                        view.Seek(view.Current.Results + 950);
                        await Capture("results");
                        view.Seek(sampleTime);
                        await Capture("replay");
                        Customize(dialog =>
                        {
                            BitmapSource[] Covers() => Tree(dialog).OfType<Image>().Select(i => (BitmapSource)i.Source).ToArray();
                            var first = Covers();
                            CaptureDialog(dialog, "prism");
                            ChooseButton(dialog, "大字辉光");
                            CaptureDialog(dialog, "glow");
                            var second = Covers();
                            check(first.Length == 2 && first[0].PixelWidth * 9 == first[0].PixelHeight * 16 &&
                                first[1].PixelWidth * 3 == first[1].PixelHeight * 4 &&
                                second.Zip(first).All(pair => pair.First != pair.Second),
                                "export dialog previews both aspect ratios and redraws both when style changes");
                            var name = Tree(dialog).OfType<TextBox>().Single();
                            check(name.Text == "Motion Study - Player 01", "recording folder defaults to title and player");
                            name.Text = "../invalid";
                            ChooseButton(dialog, "开始导出");
                            check(dialog.IsVisible && !view.Exporting, "invalid folder names stay in the export dialog");
                            ChooseButton(dialog, "取消");
                        }, "导出录制");
                        check(!view.Exporting && playhead.Value == sampleTime, "cancelling export setup preserves the replay");
                        Customize(dialog =>
                        {
                            check(Option(dialog, "分数").IsChecked == true && Option(dialog, "判定次数").IsChecked == true,
                                "cancel leaves default elements intact");
                            var before = SamplePixels(dialog);
                            TogglePart(dialog, "分数");
                            check(!before.SequenceEqual(SamplePixels(dialog)) && Option(dialog, "准确率 ACC").IsChecked == true,
                                "score can be hidden without turning off accuracy");
                            TogglePart(dialog, "按下偏差");
                            TogglePart(dialog, "曲目片头");
                            var game = SamplePixels(dialog);
                            ChooseButton(dialog, "结算");
                            check(!game.SequenceEqual(SamplePixels(dialog)), "standalone results can be previewed");
                            ChooseButton(dialog, "游玩");
                            check(game.SequenceEqual(SamplePixels(dialog)), "switching between scenes preserves the preview sample");
                            var brightness = Tree(dialog).OfType<Slider>().Single(s => s.Name == "Brightness");
                            brightness.Value = 0;
                            check(Tree(dialog).OfType<TextBlock>().Any(t => t.Text.Contains("背景亮度为 0%")),
                                "the editor explains why a checked background can still be black");
                            brightness.Value = 60;
                            TogglePart(dialog, "曲名和难度");
                            TogglePart(dialog, "密度图");
                            dialog.UpdateLayout();
                            var editor = Tree(dialog).OfType<ReplayEditor>().Single();
                            ReplayRegion Find(ReplayPart part) => editor.Regions.Single(r => r.Part == part);
                            var stats = Find(ReplayPart.Counts);
                            check(stats.Height > stats.Width, "cancelling a grid selection preserves the list");
                            var box = editor.Bounds(stats);
                            var center = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
                            var target = center + new Vector(box.Width * .15, -box.Height * .72);
                            check(dialog.InputHitTest(editor.TranslatePoint(center, dialog)) == editor,
                                "the transparent WPF controls receive pointer input directly over the preview");
                            var previous = SamplePixels(dialog);
                            editor.BeginDrag(center);
                            editor.DragTo(target);
                            editor.EndDrag();
                            var moved = Find(ReplayPart.Counts);
                            check(editor.Selected == ReplayPart.Counts && moved.Position.X > stats.Position.X &&
                                moved.Position.Y < stats.Position.Y && !SamplePixels(dialog).SequenceEqual(previous),
                                "dragging the counts updates the game preview and the selection bounds");
                            ChooseButton(dialog, "复位");
                            check(previous.SequenceEqual(SamplePixels(dialog)), "single reset restores the automatic frame");
                            editor.BeginDrag(center);
                            editor.DragTo(target);
                            editor.EndDrag();
                            box = editor.Bounds(Find(ReplayPart.Counts));
                            editor.BeginDrag(box.BottomRight);
                            editor.DragTo(box.BottomRight + (box.BottomRight - box.TopLeft) * .4);
                            editor.EndDrag();
                            var resized = Find(ReplayPart.Counts);
                            check(Math.Abs(resized.Position.Scale - 1.4) < .001 &&
                                (editor.Bounds(resized).TopLeft - box.TopLeft).Length < .1, "corner resize keeps the opposite corner anchored");
                            CaptureDialog(dialog, "customize");
                            ChooseButton(dialog, "放大编辑");
                            dialog.UpdateLayout();
                            check(editor.ActualWidth > 700 && editor.Selected == ReplayPart.Counts &&
                                Find(ReplayPart.Counts).Position == resized.Position, "expanded editor preserves selection and layout");
                            CaptureDialog(dialog, "replay-editor");
                            ChooseButton(dialog, "返回设置");
                            TogglePart(dialog, "判定次数");
                            check(editor.Regions.All(r => r.Part != ReplayPart.Counts), "hidden layers no longer capture the pointer");
                            TogglePart(dialog, "判定次数");
                            check(Find(ReplayPart.Counts).Position == resized.Position, "re-enabling a layer restores its position");
                            ChooseButton(dialog, "双排滚动");
                            var grid = Find(ReplayPart.Counts);
                            check(grid.Position == resized.Position && grid.Width > grid.Height,
                                "changing count style preserves the custom position and updates the selection bounds");
                            ChooseButton(dialog, "应用");
                        });
                        var chosen = store.Read("replay-presentation-v1", new ReplayPresentation());
                        var selected = ReplayPart.Default | ReplayPart.Offsets | ReplayPart.Song | ReplayPart.Density;
                        check(chosen.Parts == (selected & ~(ReplayPart.Score | ReplayPart.Intro)) &&
                            chosen.CountStyle == ReplayCountStyle.RollingGrid &&
                            Math.Abs(chosen.Positions[ReplayPart.Counts].Scale - 1.4) < .001 &&
                            Math.Abs(playhead.Value - SkinTests.FrameTime) < 1 &&
                            Math.Abs(playhead.Maximum - (view.Current.Duration - view.Current.Intro)) < 1,
                            "apply persists mixed analysis and gameplay and preserves the chart time without the intro");
                        Customize(dialog =>
                        {
                            var editor = Tree(dialog).OfType<ReplayEditor>().Single();
                            var restoredGrid = editor.Regions.Single(r => r.Part == ReplayPart.Counts);
                            check(restoredGrid.Position == chosen.Positions[ReplayPart.Counts] && restoredGrid.Width > restoredGrid.Height,
                                "editor restores saved count style and positions on reopen");
                            ChooseButton(dialog, "竖排列表");
                            ChooseButton(dialog, "全部复位");
                            check(editor.Regions.Single(r => r.Part == ReplayPart.Counts).Position.Scale == 1,
                                "reset all restores all automatic placements");
                            ChooseButton(dialog, "取消");
                        });
                        check(store.Read("replay-presentation-v1", new ReplayPresentation()) is
                            { Positions.Count: 1, CountStyle: ReplayCountStyle.RollingGrid },
                            "cancel discards layout edits");
                        Customize(dialog =>
                        {
                            check(Option(dialog, "分数").IsChecked == false && Option(dialog, "按下偏差").IsChecked == true,
                                "reopening the editor restores the checked elements");
                            ChooseButton(dialog, "恢复默认");
                            check(Tree(dialog).OfType<Slider>().Single(s => s.Name == "Brightness").Value == 60,
                                "resetting elements leaves the background brightness alone");
                            ChooseButton(dialog, "应用");
                        });
                        check(Math.Abs(playhead.Value - sampleTime) < 1, "restoring the intro returns to the same note");
                        view.ChangePresentation(new() { Layout = ReplayLayout.Classic });
                        await Capture("classic");
                        await view.ChangeRules(ReplayRules.Lazer);
                        check(view.Current.Judge.Rules == ReplayRules.Lazer && view.Current.Judge.Final.Judged == 11, "change rules without changing the replay");
                        view.ChangePresentation(new() { Layout = ReplayLayout.Modern, Standings = true });
                        await Capture("modern");
                        view.ChangePresentation(new() { Layout = ReplayLayout.Analysis });
                        check(Math.Abs(playhead.Value - SkinTests.FrameTime) < 1, "analysis skips the extra intro while keeping chart time");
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
                                Tree(b).OfType<TextBlock>().Any(t => t.Text == "导出录制")));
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
                            Math.Abs(playhead.Value - sampleTime) < 1, "wide preview preserves the chart position");
                        Select("列表");
                        _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
                        {
                            var dialog = window.OwnedWindows.Cast<Window>().Single();
                            dialogOpened = Tree(dialog).OfType<TextBlock>().Any(t => t.Text == "H.264 编码器");
                            Tree(dialog).OfType<Slider>().Single(s => s.Name == "HudTransparency").Value = 100;
                            dialogOpened &= Tree(dialog).OfType<TextBlock>().Any(t => t.Text.Contains("透明度为 100%"));
                            dialog.Close();
                        }));
                        Select("录制设置");
                        check(dialogOpened && store.Read("replay-presentation-v1", new ReplayPresentation()).HudTransparency == 0,
                            "render settings expose video encoding options and discard uncommitted changes");
                        bool changed = false;
                        _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() =>
                        {
                            var dialog = window.OwnedWindows.Cast<Window>().Single();
                            Slider Slider(string name) => Tree(dialog).OfType<Slider>().Single(s => s.Name == name);
                            void Choose(string name) => Tree(dialog).OfType<Button>().First(b =>
                                Tree(b).OfType<TextBlock>().Any(t => t.Text == name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            var image = (WriteableBitmap)Tree(dialog).OfType<Image>().Single(i => i.Name == "SettingsPreview").Source;
                            byte[] before = new byte[640 * 360 * 4], after = new byte[before.Length];
                            image.CopyPixels(before, 640 * 4, 0);
                            Slider("Brightness").Value = 82;
                            Slider("ScrollSpeed").Value = 22.5;
                            Slider("LaneTransparency").Value = 55;
                            Slider("HudTransparency").Value = 30;
                            Slider("ComboTransparency").Value = 15;
                            Slider("JudgementTransparency").Value = 25;
                            Slider("MusicVolume").Value = 50;
                            Slider("HitVolume").Value = 25;
                            Choose("lazer");
                            image.CopyPixels(after, 640 * 4, 0);
                            changed = !before.SequenceEqual(after) && after[3] == 255 && after[0] is >= 156 and <= 159;
                            CaptureDialog(dialog, "render-settings");
                            Choose("应用");
                        }));
                        Select("录制设置");
                        var applied = store.Read("replay-presentation-v1", new ReplayPresentation());
                        check(changed && applied is { Brightness: 82, ScrollSpeed: 22.5, LaneTransparency: 55, HudTransparency: 30,
                            ComboTransparency: 15, JudgementTransparency: 25, Accuracy: ReplayAccuracy.Lazer } &&
                            view.Current.Judge.Rules == ReplayRules.Stable && Math.Abs(playhead.Value - sampleTime) < 1,
                            "live preview and applied graphics settings preserve replay rules and chart time");
                        check(applied is { MusicVolume: 50, HitVolume: 25 } && view.PreviewLevels.Music == .2,
                            "applying the audio mix preserves the separate preview gain");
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
                        var videoA = ExportRecording("skin-a", ReplayCoverStyle.Plain);
                        check(!Control("清空等待").IsEnabled, "running export alone cannot clear waiting jobs");
                        Select(names[1]);
                        await WaitForSkin(names[1]);
                        await Capture("skin-b");
                        check(Math.Abs(playhead.Value - sampleTime) < 1, "skin selection preserves the paused frame");
                        var videoB = ExportRecording("skin-b");
                        check(Control("清空等待").IsEnabled, "queued export enables clearing waiting jobs");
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
                        view.ChangePresentation(playback with { Parts = ReplayPart.Track, Encoder = VideoEncoder.CPU });
                        view.Seek(SkinTests.FrameTime);
                        await Capture("skin-seven");
                        await ExportRecording("skin-seven");
                        var analysis = ReplayPart.Track | ReplayPart.Analysis | ReplayPart.Song | ReplayPart.Counts | ReplayPart.Combo;
                        view.ChangePresentation(playback with { Parts = analysis, Encoder = VideoEncoder.CPU, CountStyle = ReplayCountStyle.RollingGrid,
                            Positions = playback.Positions.Add(ReplayPart.Track, new(485, 375, .8f))
                                .Add(ReplayPart.Counts, new(112, 255, 1.12f)).Add(ReplayPart.Combo, new(755, 120, 1.4f)) });
                        check(Math.Abs(playhead.Value - SkinTests.FrameTime) < 1 &&
                            store.Read("replay-presentation-v1", new ReplayPresentation()).Parts == analysis,
                            "7K analysis and live counts together keep the playhead and store the selection");
                        await Capture("seven-analysis");
                        await ExportRecording("seven-analysis");
                        await Task.Run(() => SkinTests.CheckExports(store.Root, check, SkinTests.FrameTime, "skin-seven", "seven-analysis"));
                        view.ChangePresentation(playback);
                        await view.Open(path, null);
                        check(view.ActiveSkin == names[1] && Guid.TryParse(store.Read("replay-skin-v1", ""), out _), "selected skin is restored on next replay");
                        view.Seek(1620);
                        Click("本地谱库");
                        Click("回放录制");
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
                        check(window.ActualWidth < 800 && playhead.ActualWidth >= 70 && volume.ActualWidth >= 70 && Tree(view).OfType<Button>().Any(b => b.IsVisible &&
                            Tree(b).OfType<TextBlock>().Any(t => t.Text == "导出录制")), "compact window retains export action");
                        store.Save("replay-recording", new { Directory = store.Root, Style = ReplayCoverStyle.Prism });
                        string previous = Directory.CreateDirectory(Path.Combine(store.Root, "sample")).FullName;
                        File.WriteAllText(Path.Combine(previous, "keep.txt"), "preserve");
                        BitmapSource? expectedPreview = null;
                        Customize(dialog =>
                        {
                            ChooseButton(dialog, "大字辉光");
                            expectedPreview = (BitmapSource)Tree(dialog).OfType<Image>().Single(i => i.Name == "WideCover").Source;
                            Tree(dialog).OfType<TextBox>().Single().Text = "sample";
                            ChooseButton(dialog, "开始导出");
                        }, "导出录制");
                        await WaitFor(() => !view.Exporting);
                        string result = previous + " (2)";
                        check(File.ReadAllText(Path.Combine(previous, "keep.txt")) == "preserve" &&
                            Directory.EnumerateFileSystemEntries(previous).Count() == 1 &&
                            Directory.EnumerateFileSystemEntries(result).Count() == 3 &&
                            new FileInfo(Path.Combine(result, "回放.mp4")).Length > 1000 &&
                            Control("打开目录").ToolTip as string == result,
                            "dialog exports to a numbered folder and opens the actual destination");
                        using (var saved = SkiaSharp.SKBitmap.Decode(Path.Combine(result, "封面-16x9.png")))
                        {
                            var pixels = new byte[saved.ByteCount];
                            expectedPreview!.CopyPixels(pixels, saved.RowBytes, 0);
                            check(saved.GetPixelSpan().SequenceEqual(pixels), "glow PNG matches the selected cover preview pixel for pixel");
                        }
                        Customize(dialog =>
                        {
                            ChooseButton(dialog, "纯封面");
                            CaptureDialog(dialog, "plain");
                            Tree(dialog).OfType<TextBox>().Single().Text = "artwork";
                            ChooseButton(dialog, "仅导出封面");
                        }, "导出录制");
                        await WaitFor(() => !view.Exporting);
                        string artwork = Path.Combine(store.Root, "artwork");
                        check(Directory.EnumerateFileSystemEntries(artwork).Count() == 2 &&
                            Control("打开目录").ToolTip as string == artwork, "cover-only export creates a separate two-file folder");
                        foreach (var (file, width) in new[] { ("封面-16x9.png", 1920), ("封面-4x3.png", 1440) })
                        {
                            using var crop = ReplayCanvas.LoadCover(view.Current!, width, 1080);
                            using var standalone = SkiaSharp.SKBitmap.Decode(Path.Combine(artwork, file));
                            using var bundled = SkiaSharp.SKBitmap.Decode(Path.Combine(store.Root, "skin-a", file));
                            check(standalone.GetPixelSpan().SequenceEqual(crop.GetPixelSpan()) &&
                                bundled.GetPixelSpan().SequenceEqual(crop.GetPixelSpan()),
                                $"{file} contains just the original crop with and without video");
                        }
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
                        using var cancelFolder = new CancellationTokenSource();
                        try
                        {
                            await Task.Run(() => ReplayRecording.Export(exe, view.Current!, new(720, 30), null, previous,
                                ReplayCoverStyle.Prism, new CancelProgress(cancelFolder), cancelFolder.Token));
                        }
                        catch (OperationCanceledException) { }
                        check(cancelFolder.IsCancellationRequested && File.Exists(Path.Combine(previous, "keep.txt")) &&
                            !Directory.Exists(previous + " (3)") && !Directory.EnumerateDirectories(store.Root, ".mania-*.part").Any(),
                            "cancelling a recording leaves neither a partial folder nor a replacement");
                        bool failedRecording = false;
                        try
                        {
                            await ReplayRecording.Export(exe, view.Current!, new(1, 30), null, previous, ReplayCoverStyle.Glow, null, default);
                        }
                        catch (ArgumentException) { failedRecording = true; }
                        check(failedRecording && !Directory.Exists(previous + " (3)") &&
                            !Directory.EnumerateDirectories(store.Root, ".mania-*.part").Any(),
                            "a failed encoder leaves no partial recording directory");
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
                        check(view.PreviewLevels == (.2, .1), "music and hit volumes survive skin and replay changes");
                        var mix = new ReplayPresentation { Scenes = false, AudioDelay = 320 };
                        view.ChangePresentation(mix);
                        var fullMix = ExportRecording("full-volume");
                        volume.Value = 0;
                        view.ChangePresentation(mix with { MusicVolume = 50, HitVolume = 25 });
                        check(view.PreviewLevels == (0d, 0d), "zero preview volume silences both players");
                        var mixes = await Task.WhenAll(fullMix, ExportRecording("keys-music"));
                        var original = DecodeMix(exe, mixes[0]);
                        var adjusted = DecodeMix(exe, mixes[1]);
                        check(Math.Abs(adjusted.Music / original.Music - .5) < .06 && Math.Abs(adjusted.Hits / original.Hits - .25) < .06,
                            "queued MP4s retain independent music and hit levels without preview gain");
                        string noMusic = Path.Combine(dir, "no-music.osu");
                        File.WriteAllText(noMusic, Chart.Replace("test.wav", "absent.wav"));
                        await view.Open(null, noMusic);
                        await ExportRecording("keys-only");
                        check(Tree(view).OfType<TextBlock>().Any(t => t.Text == "仅键音"), "key-only export works without a music file");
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

    static (double Music, double Hits) DecodeMix(string exe, string path)
    {
        var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-v", "error", "-nostdin", "-i", path, "-vn", "-ac", "1", "-ar", "8000", "-f", "f32le", "pipe:1" })
            start.ArgumentList.Add(arg);
        using var ffmpeg = System.Diagnostics.Process.Start(start)!;
        using var bytes = new MemoryStream();
        ffmpeg.StandardOutput.BaseStream.CopyTo(bytes);
        ffmpeg.WaitForExit();
        if (ffmpeg.ExitCode != 0) throw new IOException("Could not decode exported audio");
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.ToArray()).ToArray();
        // The two 10 ms fixture pulses are isolated by the music delay.
        double Energy(int ms) => Math.Sqrt(samples.Skip((ms - 20) * 8).Take(50 * 8).Sum(s => s * s));
        return (Energy(1720), Energy(1395));
    }

    sealed class CancelProgress(CancellationTokenSource stop) : IProgress<double>
    {
        public void Report(double fraction) => stop.Cancel();
    }
}
