using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Mania;
using Realms;
using Realms.Schema;
using SkiaSharp;

static class SkinTests
{
    internal const int FrameTime = 2250;

    internal static string[] External(string dir)
    {
        static byte[] Image(SKColor color)
        {
            using var bitmap = new SKBitmap(24, 24);
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
        string path = Path.Combine(dir, "Animated.osk");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, byte[] data)
        {
            using var file = zip.CreateEntry("folder/" + name).Open();
            file.Write(data);
        }
        Add("skin.ini", Encoding.UTF8.GetBytes("[General]\nAnimationFramerate:10\n[Mania]\nKeys:4\nColumnWidth:60\nNoteImage0:foo"));
        Add("foo-0.png", Image(SKColors.Salmon));
        Add("foo-1.png", Image(SKColors.Cyan));
        using var sound = new MemoryStream();
        using var w = new BinaryWriter(sound);
        w.Write("RIFF"u8); w.Write(800 + 36); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(8000); w.Write(16000);
        w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(800);
        for (int i = 0; i < 400; i++) w.Write((short)(i < 80 ? 14000 : 0));
        Add("normal-hitnormal.wav", sound.ToArray());
        string ini = Path.Combine(dir, "skin.ini");
        File.WriteAllText(ini, "[Mania]\nKeys:4\nKeyImage0:cover");
        File.WriteAllBytes(Path.Combine(dir, "cover.png"), Image(SKColors.DarkBlue));
        return [path, ini];
    }

    // Comparison also works when the gameplay field is centered or side art is present.
    internal static void CheckExports(string root, Action<bool,string> check, int at = FrameTime,
        string firstName = "skin-a", string secondName = "skin-b")
    {
        SKBitmap Decode(string name)
        {
            string path = Path.Combine(root, name);
            var start = new ProcessStartInfo(ReplayVideo.Locate()!) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string arg in new[] { "-v", "error", "-nostdin", "-i", Path.Combine(path, "回放.mp4"), "-vf",
                $"select=eq(n\\,{at * 60 / 1000}),scale=960:540", "-frames:v", "1", path + "-decoded.png" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException("Could not decode exported skin frame");
            return SKBitmap.Decode(path + "-decoded.png");
        }
        static double Difference(SKBitmap a, SKBitmap b)
        {
            long sum = 0;
            for (int y = 0; y < a.Height; y++)
                for (int x = 0; x < a.Width; x++)
                {
                    var p = a.GetPixel(x, y);
                    var q = b.GetPixel(x, y);
                    sum += Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue);
                }
            return sum / (a.Height * a.Width * 3d);
        }
        using var a = SKBitmap.Decode(Path.Combine(root, firstName + "-preview.png"));
        using var b = SKBitmap.Decode(Path.Combine(root, secondName + "-preview.png"));
        using var first = Decode(firstName);
        using var second = Decode(secondName);
        double aa = Difference(a, first), bb = Difference(b, second);
        double ab = Difference(a, second), ba = Difference(b, first);
        Console.WriteLine($"Frame {at}ms mean RGB error: own {aa:F2}, {bb:F2} vs swapped {ab:F2}, {ba:F2}");
        check(aa < 8 && bb < 8 && aa < ba && bb < ab, $"{firstName} and {secondName} MP4s match their own WPF preview at the same timestamp");
    }

    internal static string Library(string folder)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "skins")).FullName;
        var config = new RealmConfiguration(Path.Combine(root, "client.realm"))
        {
            IsDynamic = true,
            Schema = new RealmSchema.Builder
            {
                new ObjectSchema.Builder("RulesetSetting")
                {
                    Property.Primitive("RulesetName", RealmValueType.String),
                    Property.Primitive("Variant", RealmValueType.Int),
                    Property.Primitive("Key", RealmValueType.String),
                    Property.Primitive("Value", RealmValueType.String)
                },
                new ObjectSchema.Builder("Skin")
                {
                    Property.Primitive("ID", RealmValueType.Guid),
                    Property.Primitive("Name", RealmValueType.String),
                    Property.Primitive("DeletePending", RealmValueType.Bool),
                    Property.ObjectList("Files", "Usage")
                },
                new ObjectSchema.Builder("Usage") { Property.Primitive("Filename", RealmValueType.String), Property.Object("File", "File") },
                new ObjectSchema.Builder("File") { Property.Primitive("Hash", RealmValueType.String) }
            }
        };
        using var realm = Realm.GetInstance(config);
        realm.Write(() =>
        {
            foreach (string rules in new[] { "mania", "osu" })
            {
                var setting = realm.DynamicApi.CreateObject("RulesetSetting").DynamicApi;
                setting.Set("RulesetName", rules);
                setting.Set("Variant", 0);
                setting.Set("Key", "ScrollSpeed");
                setting.Set("Value", rules == "mania" ? "27.5" : "10");
            }
            foreach (string name in new[] { "Studio A", "Studio B", "Deleted" })
            {
                var row = realm.DynamicApi.CreateObject("Skin");
                row.DynamicApi.Set("ID", Guid.NewGuid());
                if (name == "Studio A")
                    File.WriteAllText(Path.Combine(root, "game.ini"), $"Skin = {row.DynamicApi.Get<Guid>("ID")}\nDimLevel = 1.0");
                row.DynamicApi.Set("Name", name);
                row.DynamicApi.Set("DeletePending", name == "Deleted");
                void Add(string file, byte[] bytes)
                {
                    string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                    string directory = Directory.CreateDirectory(Path.Combine(root, "files", hash[..1], hash[..2])).FullName;
                    File.WriteAllBytes(Path.Combine(directory, hash), bytes);
                    var item = realm.DynamicApi.CreateObject("File");
                    item.DynamicApi.Set("Hash", hash);
                    var usage = realm.DynamicApi.CreateObject("Usage");
                    usage.DynamicApi.Set("Filename", file);
                    usage.DynamicApi.Set("File", RealmValue.Object(item));
                    row.DynamicApi.GetList<IRealmObjectBase>("Files").Add(usage);
                }

                byte[] Png(SKColor color)
                {
                    using var picture = new SKBitmap(72, 72);
                    using var canvas = new SKCanvas(picture);
                    canvas.Clear(SKColors.Transparent);
                    using var paint = new SKPaint { Color = color, IsAntialias = true };
                    if (name == "Studio A") canvas.DrawCircle(36, 36, 33, paint);
                    else canvas.DrawRoundRect(3, 40, 66, 28, 6, 6, paint);
                    using var data = picture.Encode(SKEncodedImageFormat.Png, 100);
                    return data.ToArray();
                }

                string version = name == "Studio A" ? "latest" : "2.4";
                Add("skin.ini", Encoding.UTF8.GetBytes($"""
                    [General]
                    Version: {version}
                    [Mania]
                    Keys: 7
                    ColumnWidth: 66
                    NoteImage0: seven
                    KeyImage0: ring
                    KeyImage0D: down
                    KeyImage6: ring
                    HitPosition: 453
                    NoteFlipWhenUpsideDownT: 0
                    NoteFlipWhenUpsideDown4T: 1
                    [Mania]
                    Keys: 4
                    ColumnWidth: 65,60,60,65 // keep all four columns
                    HitPosition: 440
                    NoteImage0: Images\TAP.png
                    NoteImage1: images/tap
                    NoteImage2: images/tap
                    NoteImage3: images/tap
                    NoteImage0L: ../outside
                    NoteImage1T: cap
                    StageLight: blank
                    KeyImage0: key
                    KeyImage0D: down
                    """));
                Add("Images/Tap@2x.png", Png(name == "Studio A" ? SKColors.Cyan : SKColors.OrangeRed));
                Add("seven.png", Png(SKColors.Gold));
                // At native width 66, a 150px-wide @2x receptor needs 211px of visible height.
                using var receptor = new SKBitmap(150, 315);
                using var keys = new SKCanvas(receptor);
                keys.Clear(SKColors.Transparent);
                using var keyPaint = new SKPaint { Color = SKColors.Lime };
                keys.DrawOval(75, 123, 75, 105.5f, keyPaint);
                using var keyData = receptor.Encode(SKEncodedImageFormat.Png, 100);
                Add("ring@2x.png", keyData.ToArray());
                Add("key.png", Png(SKColors.Gray));
                Add("down.png", Png(SKColors.White));
                Add("blank.png", Png(SKColors.Transparent));
                using var cap = new SKBitmap(72, 36);
                using var capCanvas = new SKCanvas(cap);
                capCanvas.Clear(SKColors.Transparent);
                using var fill = new SKPaint { Color = SKColors.Fuchsia };
                capCanvas.DrawRect(0, 9, 72, 15, fill);
                fill.Color = SKColors.Black;
                capCanvas.DrawRect(0, 24, 72, 12, fill);
                using var capData = cap.Encode(SKEncodedImageFormat.Png, 100);
                Add("cap.png", capData.ToArray());
                Add("../outside.png", Png(SKColors.Fuchsia));
                Add("mania-note2L.png", [1, 2, 3, 4, 5, 6, 7, 8]);
            }
        });
        return root;
    }

    internal static string[] Verify(string root, string output, ReplayTimeline timeline, bool local, Action<bool, string> check)
    {
        var skins = LazerSkin.Read(root);
        var candidates = skins.Where(s => s.Supports(4)).ToArray();
        check(candidates.Length >= 2 && (local || skins.Length == 2), "lazer indexes installed skins and excludes deleted rows");
        if (!local)
        {
            using var four = ReplaySkin.Load(candidates[0], 4);
            using var seven = ReplaySkin.Load(candidates[0], 7);
            var profile = LazerSkin.ReadLibrary(root, default).Profile;
            var auto = new ReplayOptions(Approach: 0, Skin: seven) { Profile = profile, Presentation = new() };
            check(profile.SkinId == candidates[0].Id && auto.Brightness == 0 && profile.ScrollSpeed == 27.5 &&
                Math.Abs(auto.ApproachMs(1.5) - 470.62008) < .001 && (auto with { Approach = 650 }).ApproachMs(1) == 650,
                "lazer skin, dim and mania scroll speed follow local settings with manual fallback");
            check(four.Columns[0].Width == 65 && four.Columns[3].Width == 65 && four.Columns[0].Note != null &&
                seven.Columns[0].Width == 66 && seven.Columns[0].Note != null, "skin.ini chooses matching key count, subfolders, case and @2x");
            check(seven.Columns[0].Key?.Height == 98.4375f && seven.Columns[0].Pressed?.Height == 45,
                "key art preserves independent @2x and normal-resolution heights");
            check(!candidates[0].Supports(5) && four.Partial && four.Columns[0].Body == null && four.Columns[1].Body == null &&
                four.Columns[0].Pressed != null, "bad paths, unsupported modes and corrupt assets fall back safely");
            // At 2250 ms the second column's hold ends at y=490. The flat edge belongs next to the body.
            using var legacy = ReplaySkin.Load(candidates[1], 4);
            SKColor Pixel(ReplaySkin skin, int y)
            {
                using var surface = new ReplayCanvas(timeline, 1280, 720, 650, false, skin, true);
                surface.Draw(FrameTime + timeline.Intro);
                using var bitmap = new SKBitmap();
                bitmap.InstallPixels(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Opaque), surface.Pixels, surface.Stride);
                return bitmap.GetPixel(290, y);
            }
            check(Pixel(four, 484) == SKColors.Fuchsia && Pixel(four, 466) == SKColors.Black &&
                Pixel(legacy, 484) == SKColors.Black && Pixel(legacy, 466) == SKColors.Fuchsia,
                "modern hold tail meets body, pre-2.5 orientation preserved");
            check(!seven.Columns[1].FlipTail && seven.Columns[4].FlipTail && Pixel(four, 400) == SKColors.Black,
                "tail overrides and transparent stage lights are respected");
        }

        var sevenChart = timeline.Chart with { Keys = 7, Diff = "7K · Practice" };
        var sevenSource = new ReplaySource(sevenChart, [
            new(1000, 0, 1000), new(1200, 1, 1750), new(1200, 4, 1200),
            new(1340, 6, 1340), new(1410, 3, 1410), new(1570, 5, 1570), new(1680, 2, 1680),
            new(1720, 0, 1720), new(1830, 4, 1830)], null);
        var demo = new ReplayTimeline(sevenSource, null);
        if (!local)
        {
            using var style = ReplaySkin.Load(candidates[0], 7);
            foreach (ReplayLayout layout in Enum.GetValues<ReplayLayout>())
            {
                bool stats = layout == ReplayLayout.Analysis;
                var options = new ReplayOptions(Skin: style) { Presentation = new() { Layout = layout } };
                using var surface = new ReplayCanvas(demo, 1280, 720, options);
                surface.Draw(0);
                using var bitmap = new SKBitmap();
                bitmap.InstallPixels(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Opaque), surface.Pixels, surface.Stride);
                bool Green(int x, int y) => bitmap.GetPixel(x, y) is { Green: > 220, Red: < 20, Blue: < 20 };
                int centerY = stats ? 597 : 630;
                var line = Enumerable.Range(0, 1280).Where(x => Green(x, centerY)).ToArray();
                int diameter = stats ? 87 : 99;
                int leftEdge = stats ? 53 : 294;
                int height = Enumerable.Range(0, 720).Count(y => Green(leftEdge + diameter / 2, y));
                check(line.Length > 0 && Math.Abs(line[0] - leftEdge) <= 1 && Math.Abs(line[^1] + 1 - line[0] - 7 * diameter) <= 2 &&
                    Math.Abs(line.Length - 2 * diameter) <= 2 && Math.Abs(height - diameter) <= 2,
                    $"7K outer keys are round and fully visible in {layout}");
            }
        }
        foreach (var t in new[] { timeline, demo })
        {
            int count = 0;
            foreach (var skin in skins.Where(s => s.Supports(t.Chart.Keys)))
            {
                using var loaded = ReplaySkin.Load(skin, t.Chart.Keys);
                using var surface = new ReplayCanvas(t, 960, 540, 650, false, loaded);
                surface.Draw(FrameTime + t.Intro);
                using var image = SKImage.FromPixelCopy(new SKImageInfo(960, 540, SKColorType.Bgra8888, SKAlphaType.Opaque), surface.Pixels, surface.Stride);
                using var png = image.Encode(SKEncodedImageFormat.Png, 90);
                using var stream = File.Create(Path.Combine(output, $"skin-{t.Chart.Keys}k-{count}.png"));
                png.SaveTo(stream);
                Console.WriteLine($"{t.Chart.Keys}K #{count++} | note {loaded.Columns.Count(c => c.Note != null)} | key {loaded.Columns.Count(c => c.Key != null)} | body {loaded.Columns.Count(c => c.Body != null)}");
            }
            check(count > 0, $"{t.Chart.Keys}K installed skins render");
        }
        var first = candidates.FirstOrDefault(c => c.Name.Contains("circle", StringComparison.OrdinalIgnoreCase)) ?? candidates[0];
        var next = candidates.Where(c => c.Name != first.Name);
        return [first.Name, (next.FirstOrDefault(c => c.Name.Contains("arrow", StringComparison.OrdinalIgnoreCase)) ?? next.First()).Name];
    }
}
