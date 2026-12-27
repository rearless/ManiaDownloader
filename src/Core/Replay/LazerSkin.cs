using Realms;
using SkiaSharp;

namespace Mania;

internal sealed record LazerReplayProfile(string? SkinId = null, double? ScrollSpeed = null, int Brightness = 35)
{
    internal static LazerReplayProfile Read(string root, Realm realm)
    {
        string? skinId = null;
        int brightness = 35;
        double? speed = null;
        try
        {
            var file = new FileInfo(Path.Combine(root, "game.ini"));
            if (file.Exists && file.Length < 1024 * 1024)
            {
                foreach (var line in File.ReadLines(file.FullName))
                {
                    var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (pair.Length != 2) continue;
                    if (pair[0] == "Skin" && Guid.TryParse(pair[1], out var id)) skinId = id.ToString();
                    if (pair[0] == "DimLevel" && double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture,
                        out var dim) && dim is >= 0 and <= 1) brightness = (int)Math.Round((1 - dim) * 100);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Debug.WriteLine(e.Message); }
        try
        {
            if (realm.Schema.Any(s => s.Name == "RulesetSetting"))
                foreach (var row in realm.DynamicApi.All("RulesetSetting")
                    .Filter("RulesetName == 'mania' AND Variant == 0 AND Key == 'ScrollSpeed'"))
                    if (double.TryParse(row.DynamicApi.Get<string>("Value"), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out double value) && value is >= 1 and <= 40) speed = value;
        }
        catch (Exception e) { Debug.WriteLine(e.Message); } // Optional settings vary between lazer versions.
        return new(skinId, speed, brightness);
    }
}

// Names in skin.ini are keys into one skin's Realm file list, never filesystem paths.
internal sealed partial class LazerSkin
{
    internal string Id { get; }
    internal string Name { get; }
    internal bool UsesModernTailFlip { get; }
    internal int Fps { get; } = 60;
    readonly Dictionary<string, string> files;
    readonly Dictionary<int, Dictionary<string, string>> sections = [];
    string comboPrefix = "score";
    float comboOverlap;
    static string Normalize(string name) => name.Trim().Trim('"').Replace('\\', '/');

    LazerSkin(string id, string name, Dictionary<string, string> files, Func<string, Stream>? open = null)
    {
        Id = id;
        Name = name;
        this.files = files;
        Open = open ?? File.OpenRead;
        // No ini means latest. An existing ini without a Version uses legacy defaults.
        if (!files.TryGetValue("skin.ini", out var ini)) { UsesModernTailFlip = true; return; }
        using var stream = Open(ini);
        if (stream.Length > 1024 * 1024) return;
        using var reader = new StreamReader(stream, Encoding.UTF8, true);
        Dictionary<string, string>? section = null;
        bool general = false, fonts = false;
        while (reader.ReadLine() is { } line)
        {
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            line = (comment < 0 ? line : line[..comment]).Trim();
            if (line.StartsWith('['))
            {
                general = line.Equals("[General]", StringComparison.OrdinalIgnoreCase);
                fonts = line.Equals("[Fonts]", StringComparison.OrdinalIgnoreCase);
                section = line.Equals("[Mania]", StringComparison.OrdinalIgnoreCase) ? new(StringComparer.OrdinalIgnoreCase) : null;
                continue;
            }
            if (line.Length == 0 || line[0] is ';' or '\'' || line.Length > 4096) continue;
            int colon = line.IndexOf(':');
            if (colon < 1) continue;
            string key = line[..colon].Trim(), value = line[(colon + 1)..].Trim();
            if (general && key.Equals("Version", StringComparison.OrdinalIgnoreCase))
                UsesModernTailFlip = value.Equals("latest", StringComparison.OrdinalIgnoreCase) ||
                    Version.TryParse(value, out var version) && version >= new Version(2, 5);
            if (general && key.Equals("AnimationFramerate", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, out int fps) && fps > 0) Fps = Math.Min(240, fps);
            if (fonts && key.Equals("ComboPrefix", StringComparison.OrdinalIgnoreCase) && value.Length > 0) comboPrefix = value;
            if (fonts && key.Equals("ComboOverlap", StringComparison.OrdinalIgnoreCase) &&
                float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var overlap) && float.IsFinite(overlap))
                comboOverlap = Math.Clamp(overlap, -20, 20);
            if (section == null) continue;
            if (key.Equals("Keys", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int count) && count is >= 1 and <= 16)
                sections[count] = section;
            section[key] = value;
        }
    }

    internal string ComboPrefix => comboPrefix;
    internal float ComboOverlap => comboOverlap;
    internal static LazerSkin[] Read(string root, CancellationToken ct = default) => ReadLibrary(root, ct).Skins;

    internal static (LazerReplayProfile Profile, LazerSkin[] Skins) ReadLibrary(string root, CancellationToken ct, bool includeSkins = true)
    {
        if (!File.Exists(Path.Combine(root, "client.realm")))
            throw new DirectoryNotFoundException("请在「软件设置 → 游戏目录」中选择 osu!lazer 数据目录");
        return LazerFiles.Read<(LazerReplayProfile, LazerSkin[])>(root, db =>
        {
            var profile = LazerReplayProfile.Read(root, db);
            if (!includeSkins) return (profile, []);
            List<LazerSkin> skins = [];
            foreach (var row in db.DynamicApi.All("Skin"))
            {
                ct.ThrowIfCancellationRequested();
                var info = row.DynamicApi;
                if (info.Get<bool>("DeletePending")) continue;
                var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var usage in info.GetList<IRealmObjectBase>("Files"))
                {
                    ct.ThrowIfCancellationRequested();
                    string name = Normalize(usage.DynamicApi.Get<string>("Filename") ?? "");
                    if (name.Equals("skin.ini", StringComparison.OrdinalIgnoreCase) || SoundFile(name) ||
                        Path.GetExtension(name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff")
                    {
                        if (LazerFiles.PathFor(root, usage) is string path) files.TryAdd(name, path);
                    }
                }
                if (files.Count == 0) continue;
                try
                {
                    var skin = new LazerSkin(info.Get<Guid>("ID").ToString(), info.Get<string>("Name") ?? "未命名皮肤", files);
                    if (skin.sections.Count > 0 || skin.DefaultArt) skins.Add(skin);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.Message); }
            }
            return (profile, skins.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
        });
    }

    bool DefaultArt => Resolve("mania-note1") != null || Resolve("mania-key1") != null;
    internal bool HasGameplayArt => DefaultArt || sections.Keys.Any(Supports);
    internal bool Supports(int keys) => DefaultArt || sections.TryGetValue(keys, out var section) &&
        section.Any(p => (p.Key.StartsWith("NoteImage", StringComparison.OrdinalIgnoreCase) ||
                          p.Key.StartsWith("KeyImage", StringComparison.OrdinalIgnoreCase)) && Resolve(p.Value) != null);

    internal Dictionary<string, string> Section(int keys) => sections.GetValueOrDefault(keys) ?? new(StringComparer.OrdinalIgnoreCase);

    internal string? Resolve(string name) => Resolve(name, out _);

    internal string? Resolve(string name, out bool highResolution)
    {
        highResolution = false;
        name = Normalize(name);
        if (name.Length == 0 || name.Contains(':') || name.StartsWith('/') || name.Split('/').Contains("..")) return null;
        string ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext is ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff") name = name[..^ext.Length];
        if (name.EndsWith("@2x", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        foreach (var ending in new[] { "@2x.png", ".png", "-0@2x.png", "-0.png", ".jpg", ".jpeg", ".tif", ".tiff" })
            if (files.TryGetValue(name + ending, out var file))
            {
                highResolution = ending.Contains("@2x");
                return file;
            }
        return null;
    }
}

internal readonly record struct SkinKey(SKImage Image, float Height);

internal sealed record SkinColumn(float Width, float Spacing, SKColor Background, SKColor? Light,
    SKImage? Note, SKImage? Head, SKImage? Body, SKImage? Tail, SkinKey? Key, SkinKey? Pressed,
    int BodyStyle, bool FlipTail, float TailInset);

// Decoded raster images are immutable. A preview and its encoder use the same snapshot even if lazer changes.
internal sealed class ReplaySkin : IDisposable
{
    readonly Dictionary<string, SKImage?> images = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<SKImage, (SKImage[] Frames, int Fps)> animation = [];
    internal SKImage Frame(SKImage image, double ms, bool loop = true)
    {
        if (!animation.TryGetValue(image, out var clip)) return image;
        int index = (int)(Math.Max(0, ms) * clip.Fps / 1000);
        return clip.Frames[loop ? index % clip.Frames.Length : Math.Min(index, clip.Frames.Length - 1)];
    }
    long remainingPixels = 32 * 1024 * 1024;
    internal string Name { get; private init; } = "";
    internal byte[]? HitSound { get; private set; }
    internal SkinColumn[] Columns { get; private set; } = [];
    internal float TotalWidth { get; private set; }
    internal float HitPosition { get; private set; }
    internal float ScorePosition { get; private set; }
    internal float ComboPosition { get; private set; }
    internal float ComboOverlap { get; private set; }
    internal SKImage[]? ComboDigits { get; private set; }
    internal bool KeysUnderNotes { get; private set; }
    internal bool ShowLaneLight { get; private set; }
    internal bool ShowLine { get; private set; }
    internal SKColor LineColor { get; private set; }
    internal SKImage? Hint, StageLeft, StageRight, Light, HoldLight;
    internal SKImage?[] Judgements = [];
    internal bool Partial => Columns.Any(c => c.Note == null || c.Key == null && c.Pressed == null);

    internal static ReplaySkin Load(LazerSkin source, int keys, CancellationToken ct = default, LazerSkin[]? layers = null)
    {
        layers ??= [source];
        var primary = layers.FirstOrDefault(s => s.Supports(keys)) ?? throw new InvalidDataException($"这套皮肤缺少 {keys}K 的 mania 素材");
        var skin = new ReplaySkin { Name = string.Join(" + ", layers.Select(s => s.Name)) };
        try
        {
            skin.LoadColumns(primary, layers, keys, ct);
            skin.HitSound = layers.Select(s => s.Sample()).FirstOrDefault(bytes => bytes != null);
            if (skin.Columns.All(c => c.Note == null && c.Key == null && c.Pressed == null))
                throw new InvalidDataException($"没有可读取的 {keys}K 音符或按键贴图");
            return skin;
        }
        catch { skin.Dispose(); throw; }
    }

    void LoadColumns(LazerSkin source, LazerSkin[] layers, int keys, CancellationToken ct)
    {
        var config = source.Section(keys);
        string Get(string key) => config.GetValueOrDefault(key, "");
        float Number(string key, float fallback, float low, float high, int col = 0)
        {
            var values = Get(key).Split(',');
            string? part = values.Length == 1 ? values[0] : values.ElementAtOrDefault(col);
            return float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
                ? Math.Clamp(value, low, high) : fallback;
        }
        SKColor? Color(string key)
        {
            var parts = Get(key).Split(',');
            if (parts.Length is < 3 or > 4) return null;
            byte[] rgba = [0, 0, 0, 255];
            for (int i = 0; i < parts.Length; i++)
                if (!byte.TryParse(parts[i], out rgba[i])) return null;
            return new SKColor(rgba[0], rgba[1], rgba[2], rgba[3]);
        }
        SKImage? Asset(string key, string fallback, out bool highResolution)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var layer in layers)
            {
                string name = layer.Section(keys).GetValueOrDefault(key, "");
                string? file = layer.Resolve(name, out highResolution);
                if (file == null)
                {
                    name = fallback;
                    file = layer.Resolve(name, out highResolution);
                }
                if (file == null) continue;
                if (!images.TryGetValue(file, out var img)) images[file] = img = Decode(layer, file);
                if (img == null) continue;
                if (!animation.ContainsKey(img) && layer.Animation(name, 0) == file)
                {
                    List<SKImage> frames = [img];
                    for (int i = 1; i < 240 && layer.Animation(name, i) is string next && remainingPixels > 0; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!images.TryGetValue(next, out var f)) images[next] = f = Decode(layer, next);
                        if (f == null) break;
                        frames.Add(f);
                    }
                    if (frames.Count > 1) animation.Add(img, (frames.ToArray(), layer.Fps));
                }
                return img;
            }
            highResolution = false;
            return null;
        }
        SKImage? Image(string key, string fallback) => Asset(key, fallback, out _);
        SkinKey? Key(string key, string fallback)
        {
            var img = Asset(key, fallback, out bool hd);
            // Legacy key sprites span a lane horizontally, but their vertical size is in
            // 768px skin space (1536px for @2x), including padding below the receptor.
            return img == null ? null : new SkinKey(img, img.Height * 480f / (hd ? 1536 : 768));
        }

        HitPosition = Number("HitPosition", 402, 120, 480);
        ScorePosition = Number("ScorePosition", 200, 30, 450);
        ComboPosition = Number("ComboPosition", 150, 20, 460);
        ShowLine = Number("JudgementLine", 1, 0, 1) != 0;
        LineColor = Color("ColourJudgementLine") ?? SKColors.White;
        KeysUnderNotes = Number("KeysUnderNotes", 1, 0, 1) != 0;
        // A deliberately transparent StageLight should not reveal black margins in the skin art.
        ShowLaneLight = Get("StageLight").Length == 0 || Image("StageLight", "") != null;
        const string flip = "NoteFlipWhenUpsideDown";
        bool FlipTail(int col)
        {
            if (!source.UsesModernTailFlip) return false;
            float all = Number(flip, 1, 0, 1, col);
            float column = Number($"{flip}{col}", all, 0, 1);
            float tails = Number(flip + "T", column, 0, 1, col);
            return Number($"{flip}{col}T", tails, 0, 1) != 0;
        }
        Columns = new SkinColumn[keys];
        for (int i = 0; i < keys; i++)
        {
            string group = i == keys / 2 && keys % 2 != 0 ? "S" : Math.Min(i, keys - i - 1) % 2 == 0 ? "1" : "2";
            string note = $"NoteImage{i}", key = $"KeyImage{i}";
            var tap = Image(note, "mania-note" + group);
            var tail = Image(note + "T", $"mania-note{group}T");
            bool flipped = FlipTail(i);
            Columns[i] = new(Number("ColumnWidth", 50, 8, 160, i), Number("ColumnSpacing", 0, 0, 25, i),
                Color($"Colour{i + 1}") ?? SKColors.Black, Color($"ColourLight{i + 1}"),
                tap, Image(note + "H", $"mania-note{group}H") ?? tap, Image(note + "L", $"mania-note{group}L"),
                tail, Key(key, "mania-key" + group), Key(key + "D", $"mania-key{group}D"),
                (int)Number("NoteBodyStyle", 1, 0, 2, i), flipped, TailInset(tail, flipped));
        }
        TotalWidth = Columns.Sum(c => c.Width + c.Spacing) - Columns[^1].Spacing;
        Hint = Image("StageHint", "mania-stage-hint");
        StageLeft = Image("StageLeft", "mania-stage-left");
        StageRight = Image("StageRight", "mania-stage-right");
        Light = Image("LightingN", "lightingN");
        HoldLight = Image("LightingL", "lightingL");
        Judgements = new[] { "300g", "300", "200", "100", "50", "0" }
            .Select(s => Image("Hit" + s, "mania-hit" + s)).ToArray();
        foreach (var layer in layers)
        {
            var digits = new List<SKImage>(10);
            float scale = 1;
            for (int i = 0; i < 10; i++)
            {
                ct.ThrowIfCancellationRequested();
                string? file = layer.Resolve($"{layer.ComboPrefix}-{i}", out bool hd);
                if (file == null) break;
                if (!images.TryGetValue(file, out var digit)) images[file] = digit = Decode(layer, file);
                if (digit == null) break;
                digits.Add(digit);
                if (i == 0) scale = hd ? 2 : 1;
            }
            if (digits.Count != 10) continue;
            ComboDigits = digits.ToArray();
            ComboOverlap = layer.ComboOverlap * scale;
            break;
        }
    }

    // Some arrow skins pad the joining edge with transparent rows. Align only that edge,
    // leaving the opposite end and horizontal margins at their original scale.
    static float TailInset(SKImage? image, bool flipped)
    {
        using var pixels = image?.PeekPixels();
        if (pixels == null) return 0;
        var data = pixels.GetPixelSpan();
        for (int row = 0; row < pixels.Height; row++)
        {
            int offset = (flipped ? row : pixels.Height - 1 - row) * pixels.RowBytes;
            for (int x = 0; x < pixels.Width; x++)
            {
                if (data[offset + x * 4 + 3] == 0) continue;
                // At a fractional seam, linear sampling would blend in the adjacent transparent row.
                return row == 0 ? 0 : (row + .5f) / pixels.Height;
            }
        }
        return 0;
    }

    SKImage? Decode(LazerSkin source, string path)
    {
        try
        {
            using var stream = source.Open(path);
            if (stream.Length is < 8 or > 16 * 1024 * 1024) return null;
            // Some legacy skins use TIFF data with a .png extension and very tall hold bodies.
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
            var frame = decoder.Frames[0];
            int w = frame.PixelWidth, h = frame.PixelHeight;
            long pixels = (long)w * h;
            if (w is < 1 or > 8192 || h is < 1 or > 65536 || pixels > 12 * 1024 * 1024 || pixels > remainingPixels) return null;
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            using var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            converted.CopyPixels(Int32Rect.Empty, bitmap.GetPixels(), bitmap.ByteCount, bitmap.RowBytes);
            // Invisible placeholders must not make an entire playable column disappear.
            bool visible = false;
            var bytes = bitmap.GetPixelSpan();
            for (int p = 3; p < bytes.Length; p += 4)
                if (bytes[p] > 0) { visible = true; break; }
            if (!visible || pixels == 1) return null;
            remainingPixels -= pixels;
            bitmap.SetImmutable();
            return SKImage.FromBitmap(bitmap);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
            or FormatException or ArgumentException or COMException or InvalidOperationException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var image in images.Values) image?.Dispose();
        images.Clear();
        animation.Clear();
    }
}
