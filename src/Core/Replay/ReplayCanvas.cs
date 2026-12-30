using SkiaSharp;

namespace Mania;

internal readonly record struct ReplayRegion(ReplayPart Part, ReplayPlacement Position, float Width, float Height);

// A single deterministic frame renderer for interactive seeking and offline encoding.
internal sealed partial class ReplayCanvas : IDisposable
{
    readonly ReplayTimeline timeline;
    readonly SKBitmap bitmap;
    readonly SKCanvas g;
    readonly SKPaint paint = new() { IsAntialias = true };
    readonly SKTypeface face = SKTypeface.FromFamilyName("Microsoft YaHei UI", SKFontStyle.Bold);
    readonly SKFont font;
    readonly SKColor accent;
    static readonly SKColor Light = new(244, 244, 253), Dim = new(160, 158, 185),
        Blue = new(122, 195, 255), Mint = new(111, 230, 201), Pink = new(255, 117, 171),
        Gold = new(255, 204, 125), Line = new(51, 50, 67);
    readonly double approach;
    readonly ReplaySkin? skin;
    readonly bool showStats;
    readonly float stageUnit, stageCenter, stageHalfWidth;
    int transparency;
    bool outlineText;
    static SKColor FadeBy(SKColor color, int percent) =>
        percent == 0 ? color : color.WithAlpha((byte)((color.Alpha * (100 - percent) + 50) / 100));
    SKColor Overlay(SKColor color) => FadeBy(color, transparency);
    SKColor LaneFill(SKColor color) => FadeBy(color, film.LaneTransparency);
    public IntPtr Pixels => bitmap.GetPixels();
    public int Size => bitmap.ByteCount;
    public int Stride => bitmap.RowBytes;
    public void WriteFrame(Stream output) => output.Write(bitmap.GetPixelSpan());

    internal ReplayCanvas(ReplayTimeline timeline, int width, int height, double approach, bool cool,
        ReplaySkin? skin = null, bool? showStats = null)
        : this(timeline, width, height, new ReplayOptions(Approach: (int)approach, Cool: cool, Skin: skin)
        {
            Presentation = new() { Layout = (showStats ?? skin == null) ? ReplayLayout.Analysis : ReplayLayout.Track }
        }) { }

    internal ReplayCanvas(ReplayTimeline timeline, int width, int height, ReplayOptions options, SKBitmap? cover = null)
    {
        this.timeline = timeline;
        skin = options.Skin;
        film = options.Presentation;
        showStats = film.Shows(ReplayPart.Analysis) && film.HudTransparency < 100;
        // Leave a separate left margin for live counters when the analysis column is open.
        float margin = showStats && film.Shows(ReplayPart.Counts | ReplayPart.Standings) ? 238 : 0;
        float maxWidth = margin > 0 ? 554 : 760;
        stageUnit = showStats ? 632f / 480 : 720f / 480;
        if (skin != null) stageUnit = Math.Min(stageUnit, maxWidth / skin.TotalWidth);
        float stage = skin != null ? skin.TotalWidth * stageUnit : Math.Min(600, 84 * timeline.Chart.Keys) * stageUnit / 1.5f;
        stageHalfWidth = showStats ? Math.Max(margin > 0 ? 208 : 292, stage / 2 + 15) : 640;
        stageCenter = showStats ? margin + 38 + stageHalfWidth : 640;
        approach = options.ApproachMs(timeline.Rate);
        accent = options.Cool ? Mint : Pink;
        bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        g = new SKCanvas(bitmap);
        g.Scale(width / 1280f, height / 720f);
        font = new SKFont(face, 24) { Edging = SKFontEdging.Antialias, Subpixel = true };
        gameDim = (byte)Math.Round(255 * (100 - options.Brightness) / 100d);
        (backdrop, sceneBackdrop) = PrepareBackground(options, cover, width, height);
    }

    void Rect(float x, float y, float w, float h, SKColor color, float r = 0)
    {
        paint.Color = Overlay(color);
        if (r > 0) g.DrawRoundRect(x, y, w, h, r, r, paint);
        else g.DrawRect(x, y, w, h, paint);
    }
    void Text(string text, float x, float baseline, float size, SKColor color, float maxWidth = 0, SKTextAlign align = SKTextAlign.Left)
    {
        font.Size = size;
        if (maxWidth > 0 && font.MeasureText(text) > maxWidth)
        {
            int n = (int)font.BreakText(text, maxWidth - font.MeasureText("…"));
            if (n > 0 && char.IsHighSurrogate(text[n - 1])) n--;
            text = text[..n] + "…";
        }
        if (outlineText)
        {
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeJoin = SKStrokeJoin.Round;
            paint.StrokeWidth = 3;
            paint.Color = Overlay(new(0, 0, 0, 160));
            g.DrawText(text, x, baseline, align, font, paint);
            paint.Style = SKPaintStyle.Fill;
        }
        paint.Color = Overlay(color);
        g.DrawText(text, x, baseline, align, font, paint);
    }

    // Record exactly the same geometry that is rendered, including any nested stage/analysis transforms.
    // The normal playback and video paths don't allocate a hit list.
    List<ReplayRegion>? regions;
    IReadOnlyDictionary<ReplayPart, ReplayPlacement> positions = null!;
    readonly struct Layer(SKCanvas? canvas) : IDisposable
    {
        public void Dispose() => canvas?.Restore();
    }

    Layer Place(ReplayPart part, float x, float y, float w, float h)
    {
        bool placed = positions.TryGetValue(part, out var position);
        if (!placed && regions == null) return default;
        var matrix = g.TotalMatrix;
        float sx = matrix.ScaleX * 1280 / bitmap.Width, sy = matrix.ScaleY * 720 / bitmap.Height;
        float cx = x + w / 2, cy = y + h / 2;
        float centerX = cx * sx + matrix.TransX * 1280 / bitmap.Width;
        float centerY = cy * sy + matrix.TransY * 720 / bitmap.Height;
        // Combo and judgement follow the stage until individually positioned. A later stage
        // resize must not also resize a manually placed readout.
        float inherited = part is ReplayPart.Combo or ReplayPart.Judgement && film.Shows(ReplayPart.Track)
            && positions.TryGetValue(ReplayPart.Track, out var track) ? track.Scale : 1;
        if (!placed) position = new(centerX, centerY, inherited);
        regions?.Add(new(part, position, w * sx / inherited, h * sy / inherited));
        if (!placed) return default;
        g.Save();
        g.Translate(cx + (position.X - centerX) / sx, cy + (position.Y - centerY) / sy);
        g.Scale(position.Scale / inherited);
        g.Translate(-cx, -cy);
        return new(g);
    }

    internal void Draw(double elapsed, List<ReplayRegion>? hitRegions = null,
        IReadOnlyDictionary<ReplayPart, ReplayPlacement>? previewPositions = null)
    {
        positions = previewPositions ?? film.Positions;
        regions = hitRegions;
        regions?.Clear();
        double now = timeline.Start + elapsed * timeline.Rate;
        DrawGame(elapsed, now, timeline.KeysAt(now), timeline.HitCount(now));
        regions = null;
        g.Flush();
    }

    void DrawAnalysis(double elapsed, int count)
    {
        var t = timeline;
        var chart = t.Chart;
        var replay = t.Recording;
        bool song = film.Shows(ReplayPart.Song), mods = film.Shows(ReplayPart.Mods), player = film.Shows(ReplayPart.Player);
        bool record = film.Shows(ReplayPart.Record), offsets = film.Shows(ReplayPart.Offsets), density = film.Shows(ReplayPart.Density);
        float height = (song ? 104 : 0) + (mods ? 45 : 0) + (player ? 58 : 0) +
            (record ? 160 : 0) + (offsets ? 156 : 0) + (density ? 110 : 0);
        float left = stageCenter + stageHalfWidth + 52;
        float top = film.Shows(ReplayPart.Score | ReplayPart.Accuracy | ReplayPart.Progress | ReplayPart.Health) ? 135 : 28;
        float bottom = film.Shows(ReplayPart.Rules) ? 644 : 692;
        float scale = Math.Min(1, Math.Min((1238 - left) / 548, (bottom - top) / height));
        g.Save();
        g.Translate(left, top + (bottom - top - height * scale) / 2);
        g.Scale(scale);
        float y = 0;
        if (mods)
        {
            using var layer = Place(ReplayPart.Mods, 0, y, 548, 45);
            Text($"{chart.Keys}K    /    {ModText}    /    {t.Rate:0.##}×", 0, y + 26, 22, accent, 548);
            y += 45;
        }
        if (song)
        {
            using var layer = Place(ReplayPart.Song, 0, y, 548, 104);
            Text(chart.Title, 0, y + 40, 40, Light, 548);
            Text($"{chart.Artist}   ·   {chart.Diff}", 0, y + 79, 23, HudHeading, 548);
            y += 104;
        }
        if (player)
        {
            using var layer = Place(ReplayPart.Player, 0, y, 548, 58);
            Text(replay == null ? "自动演示" : t.Player, 0, y + 34, 28, Light, 548);
            y += 58;
        }
        if (record)
        {
            using var layer = Place(ReplayPart.Record, 0, y, 548, 160);
            if (y > 0) Rect(0, y, 548, 2, Line);
            Text(replay == null ? "谱面预览" : "回放记录", 0, y + 38, 20, HudHeading);
            Right(replay == null ? $"{t.Notes.Length:N0} 个音符" : $"{replay.Header.Score:N0}   /   {replay.Header.Combo:N0}×",
                548, y + 38, 23, Light, 350);
            if (replay != null)
            {
                for (int i = 0; i < 6; i++)
                {
                    Text(Grades[i], i * 93, y + 82, 19, Colors[i]);
                    Text(replay.Header.Counts[i].ToString(), i * 93, y + 121, 25, Light, 83);
                }
            }
            else Text($"BPM  {chart.Bpm:0.#}     ·     LN  {chart.Ln:0.#}%     ·     OD  {chart.Od:0.#}", 0, y + 104, 26, Light, 548);
            y += 160;
        }
        if (offsets)
        {
            using var layer = Place(ReplayPart.Offsets, 0, y, 548, 156);
            if (y > 0) Rect(0, y, 548, 2, Line);
            Text("按下偏差  /  估算", 0, y + 44, 20, HudHeading);
            var recent = count == 0 ? (Strike?)null : t.Strikes[count - 1];
            string offset = recent == null ? "—" : recent.Value.Error is int error ? $"{error:+0;-0;0} ms" : "未命中";
            Right(offset, 548, y + 44, 27, Light);
            Rect(1, y + 86, 546, 4, Line);
            Rect(272, y + 68, 4, 40, Light);
            for (int i = Math.Max(0, count - 44); i < count; i++)
            {
                if (t.Strikes[i].Error is not int d) continue;
                Rect(272 + Math.Clamp(d, -150, 150) * 1.78f, y + 75, 4, 26, (d < 0 ? Blue : accent).WithAlpha((byte)(255 - (count - i) * 5)));
            }
            Text("早", 0, y + 128, 17, HudHeading);
            Right("晚", 548, y + 128, 17, HudHeading);
            y += 156;
        }
        if (density)
        {
            using var layer = Place(ReplayPart.Density, 0, y, 548, 110);
            double played = Math.Clamp(elapsed - t.Intro, 0, t.GameplayLength);
            Text(ReplayTimeline.Clock(played), 0, y + 33, 23, Light);
            Right(ReplayTimeline.Clock(t.GameplayLength), 548, y + 33, 23, HudHeading);
            float peak = Math.Max(1, t.Density.Max());
            for (int i = 0; i < t.Density.Length; i++)
            {
                float h = 4 + t.Density[i] * 42 / peak;
                Rect(i * 4.57f, y + 94 - h, 3, h, i < t.Density.Length * played / t.GameplayLength ? accent : Line);
            }
        }
        g.Restore();
    }

    public void Dispose()
    {
        sceneBackdrop?.Dispose();
        displayFont?.Dispose();
        captionFont?.Dispose();
        backdrop?.Dispose();
        g.Dispose();
        bitmap.Dispose();
        paint.Dispose();
        font.Dispose();
        face.Dispose();
    }
}
