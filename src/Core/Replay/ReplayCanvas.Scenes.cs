using SkiaSharp;

namespace Mania;

internal sealed partial class ReplayCanvas
{
    SKFont? displayFont, captionFont;
    (string First, string? Second)? titleLines;
    bool HasSceneArt => film.Shows(ReplayPart.Background) && timeline.Source.Background != null;

    // Map metadata can be much larger than even a two-line title can display.
    static string SceneText(string text) => text.Length <= 256 ? text :
        text[..(char.IsHighSurrogate(text[255]) ? 255 : 256)];

    static SKFont SceneFont(SKFontStyleWeight weight)
    {
        using var type = SKTypeface.FromFamilyName("Segoe UI", weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        return new SKFont(type, 24) { LinearMetrics = true, Subpixel = true, Edging = SKFontEdging.Antialias };
    }

    SKFont SceneType(string text, bool display)
    {
        var type = display ? (displayFont ??= SceneFont(SKFontStyleWeight.Black)) :
            (captionFont ??= SceneFont(SKFontStyleWeight.SemiBold));
        return type.ContainsGlyphs(text) ? type : font;
    }

    // Align to the ink rather than the advance, including italic overhang.
    // Scale the measured run once. Rehinting at a rounded size can crop a tight "SS".
    float Letter(string text, float x, float y, float size, float width, SKColor color,
        bool display = false, float slant = 0, float minSize = 18)
    {
        var type = SceneType(text, display);
        type.Size = size;
        type.SkewX = -slant;
        type.MeasureText(text, out var bounds);
        if (minSize > 0 && bounds.Width * minSize > width * size)
        {
            int n = type.BreakText(text, width * size / minSize - type.MeasureText("…") - slant * size);
            if (n > 0 && char.IsHighSurrogate(text[n - 1])) n--;
            text = text[..n].TrimEnd() + "…";
            type.MeasureText(text, out bounds);
        }
        float scale = Math.Min(1, width / Math.Max(1, bounds.Width));
        paint.Color = color;
        g.Save();
        g.Translate(x, y);
        g.Scale(scale);
        g.DrawText(text, -bounds.Left, -bounds.MidY, SKTextAlign.Left, type, paint);
        g.Restore();
        type.SkewX = 0;
        return x + bounds.Width * scale;
    }

    // Balance long song names on a word break, or a character boundary for CJK.
    (string First, string? Second) TitleLines()
    {
        string text = SceneText(timeline.Source.CoverTitle).Trim();
        var type = SceneType(text, true);
        type.Size = 52;
        float length = type.MeasureText(text);
        if (length <= 710) return (text, null);
        int limit = type.BreakText(text, 875);
        int mid = Math.Min(limit, type.BreakText(text, length / 2));
        for (int i = 0; i < mid / 2; i++)
        {
            if (char.IsWhiteSpace(text[mid - i])) { mid -= i; break; }
            if (mid + i <= limit && mid + i < text.Length && char.IsWhiteSpace(text[mid + i])) { mid += i; break; }
        }
        if (mid > 0 && char.IsHighSurrogate(text[mid - 1])) mid--;
        return (text[..mid].TrimEnd(), text[mid..].TrimStart());
    }

    // Keep contrast attached to the movable lettering. Leave the far side of the art untouched.
    void SceneShade(float opacity)
    {
        if (!HasSceneArt) return;
        SKColor Ink(int a) => new(5, 7, 15, (byte)(a * opacity));
        using var shade = SKShader.CreateLinearGradient(new(-310, 0), new(1070, 0),
            [Ink(0), Ink(209), Ink(192), Ink(170), Ink(0)], [0, .22f, .57f, .76f, 1], SKShaderTileMode.Clamp);
        using var brush = new SKPaint { Shader = shade };
        g.DrawPaint(brush);
    }

    string Difficulty
    {
        get
        {
            var chart = timeline.Chart;
            string keys = $"{chart.Keys}K";
            string diff = SceneText(chart.Diff).Trim();
            if (diff is "" or "—") return keys;
            return diff.TrimStart('[', '(').StartsWith(keys, StringComparison.OrdinalIgnoreCase)
                ? diff : $"{keys}   {diff}";
        }
    }

    // Read the opening or closing phrase horizontally, one row per lane.
    void Phrase(float x, float y, float width, float progress, bool ending)
    {
        var notes = timeline.Notes;
        // Strikes includes misses but excludes the unplayed part of a failed replay.
        int end = ending ? timeline.Strikes.Length : notes.Length;
        int count = Math.Min(26, end);
        if (count == 0) return;
        int start = ending ? end - count : 0;
        int first = notes[start].Note.Time;
        double span = Math.Max(1, (double)notes[start + count - 1].Note.Time - first);
        float step = Math.Min(9, 44f / timeline.Chart.Keys);
        float h = step * .66f;
        g.Save();
        g.Translate(x, y);
        g.Skew(-.21f, 0);
        for (int i = 0; i < count; i++)
        {
            var n = notes[start + i].Note;
            float u = (float)((n.Time - (double)first) / span);
            float fade = Math.Clamp(progress * 3 - u * 2, 0, 1);
            float left = u * (width - 12);
            float w = n.Hold ? Math.Min(width - left, Math.Max(15, (float)((n.End - (double)n.Time) / span) * width)) : 10;
            Rect(left, step * (n.Col - (timeline.Chart.Keys - 1) / 2f) - h / 2, w, h,
                accent.WithAlpha((byte)(255 * fade * (1 - u * .56f))));
        }
        g.Restore();
    }

    void TitleScene(double elapsed)
    {
        var t = timeline;
        float remaining = 1 - Ease(elapsed - (t.Intro - 240), 240);
        float enter = Ease(elapsed, 410);
        float detail = Ease(elapsed - 80, 350) * remaining;
        SKColor Fade(SKColor ink) => ink.WithAlpha((byte)(ink.Alpha * detail));
        var (first, second) = titleLines ??= TitleLines();
        int extra = second == null ? 0 : 32;
        using var title = Place(ReplayPart.Intro, 68, 165 - extra, 750, 410 + extra * 2);
        SceneShade(enter);
        g.Translate(0, 28 * (1 - enter) - 14 * (1 - remaining));
        Phrase(82, 193 - extra, 342, (float)Math.Clamp(elapsed / 570, 0, 1) * remaining, false);
        Letter(SceneText(t.Source.CoverArtist), 80, 259 - extra, 31, 712, Fade(accent));
        var ink = SKColors.White.WithAlpha((byte)(255 * enter * remaining));
        if (second == null)
            Letter(first, 74, 350, 112, 726, ink, true, .18f, 42);
        else
        {
            Letter(first, 74, 314, 69, 726, ink, true, .18f, 40);
            Letter(second, 74, 390, 69, 726, ink, true, .18f, 40);
        }
        float end = Letter(Difficulty, 80, 443 + extra, 26, 442, Fade(SKColors.White), true);
        if (t.Chart.Mapper is not ("" or "—"))
            Letter("by " + SceneText(t.Chart.Mapper), end + 21, 445 + extra, 24, 782 - end, Fade(new(212, 215, 226)));
        detail = Ease(elapsed - 165, 320) * remaining;
        g.Translate(0, 14 * (1 - detail));
        Letter(t.Recording == null ? "自动演示" : t.Player, 80, 541 + extra, 31, 712, Fade(SKColors.White), true, .12f);
    }

    void ResultsScene(double elapsed)
    {
        var t = timeline;
        var final = t.Judge.Final;
        var header = t.Recording?.Header;
        double accuracy = final.AccuracyFor(film.Accuracy);
        string rank = ReplayCover.Grade(t, accuracy);
        var mode = film.Accuracy == ReplayAccuracy.Auto ? t.Judge.DefaultAccuracy : film.Accuracy;
        float enter = Ease(elapsed, 380), detail = Ease(elapsed - 120, 400);
        var white = SKColors.White.WithAlpha((byte)(255 * enter));
        var quiet = new SKColor(206, 209, 222, (byte)(255 * detail));
        // Bring back the illustration from the gameplay brightness without cutting through black.
        if (enter < 1 && gameDim > 0)
            g.DrawColor(SKColors.Black.WithAlpha((byte)(gameDim * (1 - enter))), SKBlendMode.SrcOver);
        using var results = Place(ReplayPart.Results, 64, 54, 750, 612);
        SceneShade(1);
        g.Translate(0, 16 * (1 - enter));
        Letter(SceneText(t.Source.CoverTitle), 76, 101, 58, 728, white, true, .18f, 26);
        float end = Letter(Difficulty, 80, 160, 23, 410, white);
        float mods = Letter($"{ModText}    {t.Rate:0.##}×", end + 28, 160, 22, 770 - end, quiet);
        if (mods < 565) Phrase(mods + 36, 160, Math.Min(310, 758 - mods), (float)Math.Clamp(elapsed / 530, 0, 1), true);

        g.Save();
        g.Translate(-28 * (1 - enter), 0);
        float grade = Letter(rank, 73, 304, 207, 206, accent.WithAlpha((byte)(255 * enter)), true, .26f);
        g.Restore();
        float x = grade + 32;
        Letter($"{final.Score:N0}", x, 268, 108, 795 - x, white, true, .16f);
        float acc = Letter($"{accuracy * 100:0.00}%", x, 359, 38, 187, white, true);
        string label = mode == t.Judge.DefaultAccuracy ? "ACC" : mode == ReplayAccuracy.Stable ? "ACC stable" : "ACC lazer";
        float afterAcc = Letter(label, acc + 12, 363, 20, 102, quiet);
        float combo = Letter($"{final.Best:N0}×", afterAcc + 40, 359, 38, Math.Min(152, 674 - afterAcc), white, true, minSize: 0);
        Letter("最大连击", combo + 12, 363, 18, 90, quiet);

        g.Translate(0, 20 * (1 - detail));
        float player = Letter(t.Recording == null ? "自动演示" : t.Player, 80, 446, 30, 310, SKColors.White.WithAlpha(quiet.Alpha), true, .12f);
        string rules = t.Judge.Label + " 重算" + (t.Judge.InferredTails > 0 ? $"   {t.Judge.InferredTails} 个尾判推定" : "");
        Letter(rules, player + 22, 449, 20, 771 - player, quiet);
        int[] counts = final.Counts;
        for (int i = 0; i < Grades.Length; i++)
        {
            float left = 80 + 125 * i;
            Letter(Grades[i], left, 504, 20, 99, i == 5 && final.Miss > 0 ? accent.WithAlpha(quiet.Alpha) : quiet, true);
            Letter(counts[i].ToString("N0"), left, 546, 38, 96, SKColors.White.WithAlpha(quiet.Alpha), true);
            if (header != null && header.Counts[i] != counts[i])
                Letter($"原 {header.Counts[i]:N0}", left, 587, 18, 99, quiet);
        }
        if (header != null)
        {
            bool same = header.Score == final.Score && header.Combo == final.Best && counts.SequenceEqual(header.Counts);
            Letter(same ? "与回放记录一致" : $"回放原记录    {header.Score:N0} 分    {header.Combo:N0}×",
                80, same ? 609 : 635, 20, 710, quiet);
        }
    }
}
