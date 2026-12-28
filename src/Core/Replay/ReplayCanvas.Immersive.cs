using SkiaSharp;

namespace Mania;

internal sealed partial class ReplayCanvas
{
    void DrawMinimalHud(LiveScore score, float progress, double now)
    {
        // Keep the lane edges clear. Song and player metadata live in the intro and results.
        Right(score.Score.ToString("D6"), 1264, 24, 23, Light);
        Right($"{score.Accuracy * 100:0.00}%", 1264, 45, 15, Light);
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
        if (film!.Standings) DrawStandings(score, 230);
        if (!film.Meter) return;
        const float x = 640, y = 710;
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
