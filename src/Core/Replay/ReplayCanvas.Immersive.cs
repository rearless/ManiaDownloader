using SkiaSharp;

namespace Mania;

internal sealed partial class ReplayCanvas
{
    static readonly string[] GradeValues = ["320", "300", "200", "100", "50", "0"];
    static readonly string[] Digits = ["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];
    static readonly SKColor HudHeading = new(213, 212, 230);
    internal const int CountRollMs = 140;
    // The layout editor can replay the last change while the rest of the sample stays still.
    internal double? CountPreviewAge { get; set; }

    void DrawHud(LiveScore score, float progress, double now, double elapsed, int count)
    {
        outlineText = backdrop != null || film.Shows(ReplayPart.Edges) && (skin?.StageLeft != null || skin?.StageRight != null);
        if (film.Shows(ReplayPart.Score))
            using (Place(ReplayPart.Score, 1156, 1, 110, 28)) Right(score.Score.ToString("D6"), 1264, 24, 23, Light);
        if (film.Shows(ReplayPart.Accuracy))
            using (Place(ReplayPart.Accuracy, 1190, 30, 76, 19)) Right($"{score.Accuracy * 100:0.00}%", 1264, 45, 15, Light);
        if (film.Shows(ReplayPart.Progress)) DrawProgress(progress);
        if (film.Shows(ReplayPart.Health))
        {
            using var health = Place(ReplayPart.Health, 1044, 52, 220, 14);
            Rect(1044, 56, 220, 6, Line, 3);
            Rect(1044, 56, 220 * (float)score.Health, 6, score.Health < .3 ? Colors[5] : Mint, 3);
        }
        if (film.Shows(ReplayPart.Rules))
            using (Place(ReplayPart.Rules, 1085, 671, 167, 27)) Right($"{timeline.Judge.Label}  ·  重算", 1250, 692, 17, HudHeading);
        if (showStats) DrawAnalysis(elapsed, count);
        else
        {
            var chart = timeline.Chart;
            if (film.Shows(ReplayPart.Song))
            {
                using var song = Place(ReplayPart.Song, 26, 7, 220, 55);
                Text(chart.Title, 28, 31, 22, Light, 215);
                Text(chart.Diff, 29, 56, 17, HudHeading, 215);
            }
            if (film.Shows(ReplayPart.Mods))
                using (Place(ReplayPart.Mods, 28, 63, 220, 23)) Text($"{chart.Keys}K    {ModText}    {timeline.Rate:0.##}×", 30, 80, 16, accent, 215);
            if (film.Shows(ReplayPart.Player))
                using (Place(ReplayPart.Player, 26, 667, 220, 32)) Text(timeline.Player, 28, 692, 23, Light, 215);
        }
        // Up to five standings fit between the metadata and the fixed live counts.
        if (film.Shows(ReplayPart.Standings))
        {
            float top = film.Shows(ReplayPart.Song | ReplayPart.Mods) ? 112 : 88;
            using var rankings = Place(ReplayPart.Standings, 26, top - 20, 226, 72 + timeline.Rivals.Length * 44);
            DrawStandings(score, 218, top);
        }
        if (film.Shows(ReplayPart.Counts))
        {
            if (film.CountStyle == ReplayCountStyle.List) DrawLiveCounts(score);
            else DrawCountGrid(score, now);
        }
        outlineText = false;
        if (film.Shows(ReplayPart.Meter)) DrawMeter(score, now);
    }

    void DrawProgress(float progress)
    {
        using var progressLayer = Place(ReplayPart.Progress, 1178, 75, 34, 34);
        var dial = SKRect.Create(1180, 77, 30, 30);
        paint.Color = Overlay(new(0, 0, 0, 120));
        g.DrawOval(dial, paint);
        paint.Color = Overlay(Light.WithAlpha(150));
        g.DrawArc(dial, -90, progress * 360, true, paint);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 1.25f;
        paint.Color = Overlay(Light);
        g.DrawOval(dial, paint);
        paint.Style = SKPaintStyle.Fill;
    }

    void DrawMeter(LiveScore score, double now)
    {
        float x = film.Shows(ReplayPart.Track) && positions.TryGetValue(ReplayPart.Track, out var track) ? track.X : stageCenter;
        const float y = 710;
        using var meter = Place(ReplayPart.Meter, x - 96, y - 10, 192, 20);
        Rect(x - 96, y - 2, 192, 4, Gold, 1);
        Rect(x - 56, y - 2, 112, 4, Mint);
        Rect(x - 24, y - 2, 48, 4, Blue);
        var events = timeline.Judge.Events;
        for (int i = score.Judged - 1; i >= 0 && i >= score.Judged - 100; i--)
        {
            var hit = events[i];
            double age = (now - hit.Time) / timeline.Rate;
            if (age >= 2800) break;
            if (hit.Error is int d)
                Rect(x + Math.Clamp(d, -96, 96) - 1, y - 8, 2, 16,
                    Colors[hit.Grade].WithAlpha((byte)(240 * (1 - age / 2800))));
        }
        Rect(x - 1, y - 10, 2, 20, Light);
    }

    void DrawLiveCounts(LiveScore score)
    {
        using var countsLayer = Place(ReplayPart.Counts, 21, 346, 174, 296);
        const float gradeX = 70, countX = 190, top = 368;
        Right("判定", gradeX, top, 18, HudHeading);
        Right("次数", countX, top, 18, HudHeading);
        var counts = score.Counts;
        for (int i = 0; i < GradeValues.Length; i++)
        {
            float y = top + (i + 1) * 44;
            Right(GradeValues[i], gradeX, y, 21, Colors[i]);
            Right(counts[i].ToString("N0"), countX, y, 24, Light);
        }
    }

    void DrawCountGrid(LiveScore score, double now)
    {
        const float top = 472;
        float center = showStats ? 128 : 1136;
        using var layer = Place(ReplayPart.Counts, center - 102, top, 204, 120);
        Rect(center - 102, top, 204, 120, new(8, 14, 24, 158), 16);

        // Each recent hit contributes one step. Summing the unfinished fractions keeps
        // chords and rapid taps continuous, even when drawing frames out of order.
        if (CountPreviewAge is double previewAge && score.Judged > 0)
            now = timeline.Judge.Events[score.Judged - 1].Time + previewAge * timeline.Rate;
        Span<double> pending = [0, 0, 0, 0, 0, 0];
        Span<float> highlight = [0, 0, 0, 0, 0, 0];
        for (int i = score.Judged - 1; i >= 0; i--)
        {
            var hit = timeline.Judge.Events[i];
            double age = (now - hit.Time) / timeline.Rate;
            if (age >= 500) break;
            highlight[hit.Grade] = Math.Max(highlight[hit.Grade], (float)Math.Min(1, (500 - age) / 300));
            if (film.CountStyle == ReplayCountStyle.RollingGrid && age < CountRollMs)
            {
                double remaining = 1 - age / CountRollMs;
                pending[hit.Grade] += remaining * remaining;
            }
        }

        var counts = score.Counts;
        for (int i = 0; i < GradeValues.Length; i++)
        {
            float x = center + (i % 3 - 1) * 60, y = top + 24 + i / 3 * 52;
            var active = i switch { 0 => SKColors.White, 1 => new SKColor(255, 185, 48), _ => Colors[i] };
            float intensity = highlight[i];
            byte Tint(byte channel) => (byte)(255 + (channel - 255) * intensity);
            paint.Color = Overlay(new(Tint(active.Red), Tint(active.Green), Tint(active.Blue), (byte)(140 + 115 * intensity)));
            font.Size = 12.5f;
            g.DrawText(GradeValues[i], x, y, SKTextAlign.Center, font, paint);
            DrawCountNumber(x, y + 25, counts[i] - pending[i]);
        }
    }

    void DrawCountNumber(float x, float baseline, double value)
    {
        int whole = (int)value;
        float progress = (float)(value - whole);
        string from = whole.ToString(CultureInfo.InvariantCulture);
        string to = progress > 0 ? (whole + 1).ToString(CultureInfo.InvariantCulture) : from;
        // Align from the units digit and widen smoothly at 9 -> 10, 99 -> 100, etc.
        float slots = from.Length + (to.Length - from.Length) * progress;
        float advance = Math.Min(12, 54 / slots);
        font.Size = advance * 1.6f;
        paint.Color = Overlay(SKColors.White);
        const float pitch = 25;
        g.Save();
        g.ClipRect(SKRect.Create(x - 30, baseline - 20, 60, pitch));
        for (int place = 1; place <= to.Length; place++)
        {
            float cx = x + ((slots + 1) / 2 - place) * advance;
            char old = place <= from.Length ? from[^place] : ' ';
            char next = to[^place];
            if (old == next)
                g.DrawText(Digits[next - '0'], cx, baseline, SKTextAlign.Center, font, paint);
            else
            {
                float y = baseline - pitch * progress;
                if (old != ' ') g.DrawText(Digits[old - '0'], cx, y, SKTextAlign.Center, font, paint);
                g.DrawText(Digits[next - '0'], cx, y + pitch, SKTextAlign.Center, font, paint);
            }
        }
        g.Restore();
    }

    void DrawCombo(int combo, float y, float pulse)
    {
        string value = combo.ToString(CultureInfo.InvariantCulture);
        if (skin?.ComboDigits is not { } digits)
        {
            Center(value, 640, y + 13, 38 + 5 * pulse, Light);
            return;
        }
        const float size = 34;
        float height = size * (1 + .4f * pulse);
        float overlap = skin.ComboOverlap * size / digits[0].Height;
        float Width(char c) => Math.Min(2 * size, size * digits[c - '0'].Width / digits[c - '0'].Height);
        float width = 0;
        foreach (char c in value) width += Width(c);
        float left = 640 - (width - (value.Length - 1) * overlap) / 2;
        foreach (char c in value)
        {
            float w = Width(c);
            Sprite(digits[c - '0'], left, y - height / 2, w, height);
            left += w - overlap;
        }
    }
}
