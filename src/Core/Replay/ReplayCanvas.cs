using SkiaSharp;

namespace Mania;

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
    readonly float stageUnit, extraWidth;
    int transparency;
    static SKColor FadeBy(SKColor color, int percent) =>
        percent == 0 ? color : color.WithAlpha((byte)((color.Alpha * (100 - percent) + 50) / 100));
    SKColor Overlay(SKColor color) => FadeBy(color, transparency);
    SKColor LaneFill(SKColor color) => FadeBy(color, film?.LaneTransparency ?? 0);
    public IntPtr Pixels => bitmap.GetPixels();
    public int Size => bitmap.ByteCount;
    public int Stride => bitmap.RowBytes;
    public void WriteFrame(Stream output) => output.Write(bitmap.GetPixelSpan());

    internal ReplayCanvas(ReplayTimeline timeline, int width, int height, double approach, bool cool,
        ReplaySkin? skin = null, bool? showStats = null)
    {
        this.timeline = timeline;
        this.skin = skin;
        this.showStats = showStats ?? skin == null;
        if (skin != null)
        {
            // A wide skin gets more space before scaling. Both dimensions use the same unit.
            stageUnit = this.showStats ? Math.Min(632f / 480, 760f / skin.TotalWidth) : Math.Min(720f / 480, 1280f / skin.TotalWidth);
            extraWidth = this.showStats ? Math.Max(0, skin.TotalWidth * stageUnit - 554) : 0;
        }
        this.approach = approach;
        accent = cool ? Mint : Pink;
        bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        g = new SKCanvas(bitmap);
        g.Scale(width / 1280f, height / 720f);
        font = new SKFont(face, 24) { Edging = SKFontEdging.Antialias, Subpixel = true };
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
        paint.Color = Overlay(color);
        if (maxWidth > 0 && font.MeasureText(text) > maxWidth)
        {
            int n = (int)font.BreakText(text, maxWidth - font.MeasureText("…"));
            if (n > 0 && char.IsHighSurrogate(text[n - 1])) n--;
            text = text[..n] + "…";
        }
        g.DrawText(text, x, baseline, align, font, paint);
    }

    void BuiltInStage(double now, int mask, int count)
    {
        var t = timeline;
        int keys = t.Chart.Keys;
        const int top = 44, line = 592, bottom = 676;
        float width = Math.Min(554f / keys, 124), x0 = 330 - width * keys / 2;
        SKColor Lane(int i) => i == keys / 2 && keys % 2 == 1 ? Gold : Math.Min(i, keys - i - 1) % 2 == 0 ? accent : Blue;
        double distance = t.Distance(now);
        float Y(int time) => line - (float)((t.Distance(time) - distance) / (approach * t.Rate) * (line - top));
        for (int i = 0; i < keys; i++)
        {
            bool down = (mask & (1 << i)) != 0;
            var color = Lane(i);
            float x = x0 + width * i;
            Rect(x + 2, top, width - 4, bottom - top, LaneFill(new(14, 14, 23)), 6);
            if (down) Rect(x + 2, top, width - 4, line - top, color.WithAlpha(37));
            Rect(x + 4, line + 14, width - 8, 62, down ? color : color.WithAlpha(37), 8);
            Text((i + 1).ToString(), x + width / 2, line + 54, 22, down ? new(23, 21, 33) : color, 0, SKTextAlign.Center);
        }
        for (int j = 1; j < 4; j++) Rect(x0, top + j * (line - top) / 4, width * keys, 1, Line);
        Rect(x0, line - 2, width * keys, 4, Light);
        g.Save();
        g.ClipRect(new SKRect(x0, top, x0 + width * keys, line + 8));
        for (int i = t.FirstVisible(now - 200 * t.Rate); i < t.Notes.Length; i++)
        {
            var item = t.Notes[i];
            var n = item.Note;
            float head = Y(n.Time);
            if (head < top - 8) break;
            bool hit = item.Press <= now;
            if (hit && (!n.Hold || now >= n.End && item.Release <= now)) continue;
            bool held = hit && (item.Release == null || now < item.Release);
            float x = x0 + width * n.Col;
            var color = Lane(n.Col);
            if (held) head = line;
            if (n.Hold)
            {
                float tail = Math.Max(top - 24, Y(n.End));
                Rect(x + 9, tail, width - 18, Math.Max(0, head - tail), color.WithAlpha(held ? (byte)205 : (byte)119), 5);
                Rect(x + 5, tail - 6, width - 10, 12, color, 5);
            }
            Rect(x + 4, head - 17, width - 8, 19, held ? Light : color, 6);
        }
        g.Restore();
        for (int i = count - 1; i >= 0 && i > count - 20; i--)
        {
            var hit = t.Strikes[i];
            double age = (now - hit.Time) / t.Rate;
            if (age > 140) break;
            Rect(x0 + hit.Lane * width + 3, line - 13, width - 6, 24,
                (hit.Error == null ? new SKColor(255, 80, 90) : Light).WithAlpha((byte)(255 * (1 - age / 140))), 7);
        }

    }

    internal void Draw(double elapsed)
    {
        var t = timeline;
        double now = t.Start + elapsed * t.Rate;
        int count = t.HitCount(now), mask = t.KeysAt(now);
        if (film?.Game == true)
        {
            DrawGame(elapsed, now, mask, count);
            g.Flush();
            return;
        }
        g.Clear(showStats ? new SKColor(19, 18, 28) : SKColors.Black);
        if (showStats) Rect(34, 24, 592 + extraWidth, 672, new(29, 28, 41), 18);
        if (skin != null) SkinStage(skin, now, mask, count);
        else if (showStats) BuiltInStage(now, mask, count);
        else
        {
            g.Save();
            g.Translate(640, 360);
            g.Scale(720f / 632);
            g.Translate(-330, -360);
            BuiltInStage(now, mask, count);
            g.Restore();
        }
        if (!showStats) { g.Flush(); return; }

        // Shrink the statistics as a unit when a wide playfield needs some of their space.
        // Anchoring to the right keeps the gap between the columns and the text constant.
        g.Save();
        if (extraWidth > 0)
        {
            g.Translate(1222, 360);
            g.Scale((548 - extraWidth) / 548);
            g.Translate(-1222, -360);
        }
        var chart = t.Chart;
        var replay = t.Recording;
        string mods = replay?.Mods.Length > 0 ? string.Join(" ", replay.Mods) : "NM";
        Text($"{chart.Keys}K    /    {mods}    /    {t.Rate:0.##}×", 674, 75, 22, accent, 548);
        Text(chart.Title, 672, 135, 40, Light, 548);
        Text($"{chart.Artist}   ·   {chart.Diff}", 674, 174, 23, Dim, 548);
        Rect(674, 206, 548, 2, Line);
        Text(replay == null ? "自动演示" : t.Player, 674, 256, 28, Light, 282);
        Text(replay == null ? $"{t.Notes.Length:N0} 个音符" : $"{replay.Header.Score:N0}   /   {replay.Header.Combo:N0}×",
            1222, 256, 23, Dim, 250, SKTextAlign.Right);
        if (replay != null)
        {
            string[] names = ["MAX", "300", "200", "100", "50", "MISS"];
            SKColor[] tones = [Mint, Blue, Light, Gold, Pink, new(255, 117, 125)];
            Text("回放记录", 674, 304, 18, Dim);
            for (int i = 0; i < 6; i++)
            {
                Text(names[i], 674 + i * 93, 342, 19, tones[i]);
                Text(replay.Header.Counts[i].ToString(), 674 + i * 93, 379, 25, Light, 86);
            }
        }
        else
        {
            Text("谱面预览", 674, 313, 20, Dim);
            Text($"BPM  {chart.Bpm:0.#}     ·     LN  {chart.Ln:0.#}%     ·     OD  {chart.Od:0.#}", 674, 366, 26, Light, 548);
        }
        Rect(674, 414, 548, 2, Line);
        Text("按下偏差  /  估算", 674, 465, 20, Dim);
        var recent = count == 0 ? (Strike?)null : t.Strikes[count - 1];
        string offset = recent == null ? "—" : recent.Value.Error is int error ? $"{error:+0;-0;0} ms" : "未命中";
        Text(offset, 1222, 465, 27, Light, 0, SKTextAlign.Right);
        Rect(675, 507, 546, 4, Line);
        Rect(946, 489, 4, 40, Light);
        for (int i = Math.Max(0, count - 44); i < count; i++)
        {
            if (t.Strikes[i].Error is not int d) continue;
            Rect(946 + Math.Clamp(d, -150, 150) * 1.78f, 496, 4, 26, (d < 0 ? Blue : accent).WithAlpha((byte)(255 - (count - i) * 5)));
        }
        Text("早", 674, 549, 17, Dim);
        Text("晚", 1205, 549, 17, Dim);
        double played = Math.Clamp(elapsed - t.Intro, 0, t.GameplayLength);
        Text(ReplayTimeline.Clock(played), 674, 610, 23, Light);
        Text(ReplayTimeline.Clock(t.GameplayLength), 1222, 610, 23, Dim, 0, SKTextAlign.Right);
        float peak = Math.Max(1, t.Density.Max());
        for (int i = 0; i < t.Density.Length; i++)
        {
            float h = 4 + t.Density[i] * 42 / peak;
            Rect(674 + i * 4.57f, 671 - h, 3, h, i < t.Density.Length * played / t.GameplayLength ? accent : Line);
        }
        g.Restore();
        g.Flush();
    }
    public void Dispose()
    {
        titleBackdrop?.Dispose();
        backdrop?.Dispose();
        g.Dispose();
        bitmap.Dispose();
        paint.Dispose();
        font.Dispose();
        face.Dispose();
    }
}
