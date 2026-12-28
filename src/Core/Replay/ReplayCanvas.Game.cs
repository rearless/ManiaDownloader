using SkiaSharp;

namespace Mania;

internal sealed partial class ReplayCanvas
{
    readonly ReplayPresentation? film;
    readonly SKImage? backdrop, titleBackdrop;
    static readonly string[] Grades = ["MAX", "300", "200", "100", "50", "MISS"];
    static readonly SKColor[] Colors = [new(109, 242, 252), new(255, 219, 101),
        new(126, 238, 164), new(112, 179, 255), new(206, 153, 255), new(255, 101, 126)];
    bool Modern => film?.Layout == ReplayLayout.Modern;
    bool Immersive => film?.Layout == ReplayLayout.Immersive;
    string ModText => timeline.Recording?.Mods is { Length: > 0 } mods ? string.Join("  ", mods) : "NM";

    internal ReplayCanvas(ReplayTimeline t, int width, int height, ReplayOptions options, SKBitmap? cover = null)
        : this(t, width, height, options.ApproachMs(t.Rate), options.Cool, options.Skin, options.Presentation.Layout == ReplayLayout.Analysis)
    {
        film = options.Presentation;
        if (!film.Game) return;
        if (skin != null) stageUnit = Math.Min(stageUnit, 760f / skin.TotalWidth);
        bool title = film.Scenes && t.Intro > 0;
        if (options.Brightness == 0 && !title) return;
        // The settings preview supplies a cached cover while a slider is moving.
        using var bg = cover?.Copy() ?? LoadCover(t, width, height);
        if (options.Brightness == 0)
        {
            bg.SetImmutable();
            titleBackdrop = SKImage.FromBitmap(bg);
            return;
        }
        if (options.Brightness < 100)
        {
            // FromBitmap snapshots mutable pixels before the gameplay dim is baked in.
            if (title) titleBackdrop = SKImage.FromBitmap(bg);
            using var b = new SKCanvas(bg);
            // DrawColor defaults to replacing the pixels, which would discard the cover.
            byte dim = (byte)Math.Round(255 * (100 - options.Brightness) / 100d);
            b.DrawColor(SKColors.Black.WithAlpha(dim), SKBlendMode.SrcOver);
        }
        bg.SetImmutable();
        backdrop = SKImage.FromBitmap(bg);
    }

    internal static SKBitmap LoadCover(ReplayTimeline t, int width, int height)
    {
        var bg = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var b = new SKCanvas(bg);
        using var gradient = SKShader.CreateLinearGradient(new(0, 0), new(width, height),
            [new(36, 27, 67), new(16, 16, 33), new(18, 45, 64)], null, SKShaderTileMode.Clamp);
        using var brush = new SKPaint { Shader = gradient };
        b.DrawPaint(brush);
        if (t.Source.Background is { } bytes)
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec != null && (long)codec.Info.Width * codec.Info.Height is > 0 and <= 24000000)
            {
                using var art = SKBitmap.Decode(codec);
                if (art != null)
                {
                    float scale = Math.Max((float)width / art.Width, (float)height / art.Height);
                    float w = art.Width * scale, h = art.Height * scale;
                    art.SetImmutable();
                    using var rendered = SKImage.FromBitmap(art);
                    b.DrawImage(rendered, SKRect.Create((width - w) / 2, (height - h) / 2, w, h), Linear);
                }
            }
        }
        return bg;
    }

    void Center(string text, float x, float y, float size, SKColor color, float width = 0) =>
        Text(text, x, y, size, color, width, SKTextAlign.Center);
    void Right(string text, float x, float y, float size, SKColor color, float width = 0) =>
        Text(text, x, y, size, color, width, SKTextAlign.Right);
    static float Ease(double elapsed, double length) => 1 - (float)Math.Pow(1 - Math.Clamp(elapsed / length, 0, 1), 3);

    void DrawGame(double elapsed, double now, int mask, int count)
    {
        var t = timeline;
        if (film!.Scenes && elapsed < t.Intro && (titleBackdrop ?? backdrop) is { } cover)
        {
            Sprite(cover, 0, 0, 1280, 720);
            TitleScene(elapsed);
            return;
        }
        if (backdrop != null) Sprite(backdrop, 0, 0, 1280, 720);
        else g.Clear(SKColors.Black);
        if (film.Scenes && t.Intro > 0 && elapsed >= t.Results) { ResultsScene(elapsed - t.Results); return; }
        var score = t.Judge.At(now, animate: Immersive, accuracy: film.Accuracy);
        float stage = skin != null ? skin.TotalWidth * stageUnit : Math.Min(600, 84 * t.Chart.Keys);
        if (skin != null) SkinStage(skin, now, mask, count);
        else GameLanes(now, mask, count, stage);
        float progress = Math.Clamp((float)((elapsed - t.Intro - 1400) / Math.Max(1, t.Results - t.Intro - 2200)), 0, 1);
        transparency = film.HudTransparency;
        if (transparency < 100)
        {
            if (Immersive) DrawMinimalHud(score, progress, now);
            else DrawPanels(score, stage, progress);
        }
        DrawFeedback(score, stage, now);
        transparency = 0;
    }

    void DrawPanels(LiveScore score, float stage, float progress)
    {
        var t = timeline;
        // Wide skins own the whole configured playfield. Fit the side displays into
        // the gutters after laying out the lanes, including the timing meter.
        float gutter = Math.Max(0, 640 - stage / 2);
        float side = Math.Clamp(gutter - 42, 240, 330);
        float hudScale = Math.Min(1, gutter / (side + 42));
        void BeginHud(float anchorX, float anchorY)
        {
            g.Save();
            g.Translate(anchorX * (1 - hudScale), anchorY * (1 - hudScale));
            g.Scale(hudScale);
        }
        // Two different score layouts share the exact same time and judgement stream.
        Rect(0, 0, 1280, 4, Line);
        Rect(0, 0, 1280 * progress, 4, Modern ? Mint : accent);
        BeginHud(0, 0);
        if (Modern)
        {
            Rect(29, 32, 5, 69, accent, 2);
            Text(t.Chart.Title, 48, 60, 28, Light, side - 18);
            Text(t.Chart.Diff, 48, 94, 19, Dim, side - 18);
        }
        else
        {
            Text(t.Chart.Title, 28, 52, 25, Light, side);
            Text(t.Chart.Diff, 28, 82, 18, Dim, side);
        }
        Text($"{t.Chart.Keys}K    {ModText}    {t.Rate:0.##}×", 30, Modern ? 132 : 116, 19, accent, side);
        g.Restore();
        if (film!.Standings)
        {
            BeginHud(0, 360);
            DrawStandings(score, side);
            g.Restore();
        }
        BeginHud(0, 720);
        Text(t.Recording == null ? "AUTO" : "REPLAY", 30, 644, 16, accent);
        Text(t.Player, 28, 682, 27, Light, side);
        g.Restore();
        BeginHud(1280, 0);
        if (Modern)
        {
            Right($"{score.Accuracy * 100:0.00}%", 1248, 76, 50, Mint, side);
            Right($"{score.Score:N0}", 1248, 114, 26, Light);
        }
        else
        {
            Right($"{score.Score:D8}", 1250, 68, 47, Light, side);
            Right($"{score.Accuracy * 100:0.00}%", 1250, 106, 28, Gold);
        }
        float hp = Math.Min(side, 238);
        Rect(1250 - hp, 127, hp, 6, Line, 3);
        Rect(1250 - hp, 127, hp * (float)score.Health, 6, score.Health < .3 ? Colors[5] : Mint, 3);
        g.Restore();
        BeginHud(1280, 360);
        var counts = score.Counts;
        for (int i = 0; i < 6; i++)
        {
            float y = 283 + i * 38;
            Right(Grades[i], 1161, y, 18, Colors[i]);
            Right(counts[i].ToString(), 1248, y, 23, Light);
        }
        g.Restore();
        BeginHud(1280, 720);
        Right($"{t.Judge.Label}  ·  重算", 1248, 680, 17, Dim);
        if (!Modern && film.Meter) TimingMeter(score.Judged);
        g.Restore();
        if (Modern && film.Meter) TimingMeter(score.Judged);
    }

    void DrawFeedback(LiveScore score, float stage, double now)
    {
        var t = timeline;
        transparency = film!.ComboTransparency;
        if (score.Combo > 0 && transparency < 100)
        {
            float pulse = score.Judged == 0 ? 0 : 1 - Ease((now - t.Judge.Events[score.Judged - 1].Time) / t.Rate, 115);
            float y = skin == null ? 190 : 360 + (skin.ComboPosition - 240) * stageUnit;
            if (Immersive)
            {
                double ageMs = score.Judged == 0 ? 300 : now - t.Judge.Events[score.Judged - 1].Time;
                DrawCombo(score.Combo, y + 7, (float)Math.Pow(Math.Max(0, 1 - ageMs / 300), 2));
            }
            else
            {
                Center(score.Combo.ToString(), 640, y + 2, 56 + pulse * 8, new(0, 0, 0, 190));
                Center(score.Combo.ToString(), 640, y, 56 + pulse * 8, Light);
            }
        }
        transparency = film.JudgementTransparency;
        if (score.Judged == 0 || transparency == 100) return;
        var hit = t.Judge.Events[score.Judged - 1];
        double age = (now - hit.Time) / t.Rate;
        if (age > 330) return;
        float pos = skin == null ? 270 : 360 + (skin.ScorePosition - 240) * stageUnit;
        float zoom = 1 + .23f * (1 - Ease(age, 105));
        if (skin?.Judgements[hit.Grade] is { } art)
        {
            art = skin.Frame(art, age, false);
            float w = Math.Min(stage * .72f, Immersive ? 308 : 238) * zoom;
            float h = Math.Min(Immersive ? 155 : 115, ScaledHeight(art, w));
            Sprite(art, 640 - w / 2, pos - h / 2, w, h);
        }
        else
        {
            byte opacity = (byte)(255 * (1 - Ease(age - 195, 135)));
            Center(Grades[hit.Grade], 640, pos + 3, 34 * zoom, SKColors.Black.WithAlpha(opacity));
            Center(Grades[hit.Grade], 640, pos, 34 * zoom, Colors[hit.Grade].WithAlpha(opacity));
        }
    }

    void GameLanes(double now, int mask, int count, float width)
    {
        var t = timeline;
        int keys = t.Chart.Keys;
        float lane = width / keys, left = 640 - width / 2;
        const float line = 607;
        SKColor Color(int i) => keys % 2 == 1 && i == keys / 2 ? Gold :
            Math.Min(i, keys - 1 - i) % 2 == 0 ? Light : Modern ? Mint : accent;
        var edge = LaneFill(new(255, 255, 255, 62));
        Rect(left - 2, 0, 2, 720, edge);
        Rect(left + width, 0, 2, 720, edge);
        Rect(left, 0, width, 720, LaneFill(new(6, 6, 14)));
        for (int i = 0; i < keys; i++)
        {
            float x = left + i * lane;
            bool held = (mask & (1 << i)) != 0;
            Rect(x, 0, 1, 720, LaneFill(Line));
            if (held) Rect(x + 1, 0, lane - 1, line, Color(i).WithAlpha(34));
            Rect(x + 2, line + 6, lane - 4, held ? 68 : 55, Color(i).WithAlpha(held ? (byte)238 : (byte)70), Modern ? 12 : 2);
            Rect(x + 2, line + 6, lane - 4, 4, Color(i));
        }
        Rect(left, line - 1, width, 2, Light);
        double distance = t.Distance(now);
        float Y(int ms) => line - (float)((t.Distance(ms) - distance) / (approach * t.Rate) * line);
        g.Save();
        g.ClipRect(SKRect.Create(left, 0, width, line + 20));
        for (int i = t.FirstVisible(now - 230 * t.Rate); i < t.Notes.Length; i++)
        {
            var item = t.Notes[i];
            var n = item.Note;
            float y = Y(n.Time);
            if (y < -40) break;
            if (item.Press <= now && (!n.Hold || n.End <= now && item.Release <= now)) continue;
            bool held = n.Hold && item.Press <= now && now < n.End && (mask & (1 << n.Col)) != 0;
            if (held) y = line;
            float x = left + n.Col * lane;
            var color = Color(n.Col);
            if (n.Hold)
            {
                float tail = Math.Max(-45, Y(n.End));
                Rect(x + 6, tail - 7, lane - 12, Math.Max(0, y - tail), color.WithAlpha(held ? (byte)220 : (byte)126), 4);
                Rect(x + 3, tail - 12, lane - 6, 12, color, 4);
            }
            if (Modern || Immersive)
            {
                paint.Color = color;
                g.DrawCircle(x + lane / 2, y - lane * .32f, lane * .32f, paint);
                paint.Color = SKColors.Black.WithAlpha(120);
                g.DrawCircle(x + lane / 2, y - lane * .32f, lane * .17f, paint);
            }
            else Rect(x + 2, y - 16, lane - 4, 16, color, 3);
        }
        g.Restore();
        for (int i = count - 1; i >= Math.Max(0, count - 32); i--)
        {
            var hit = t.Strikes[i];
            float flash = 1 - Ease((now - hit.Time) / t.Rate, 180);
            if (flash <= 0) break;
            var color = hit.Error == null ? Colors[5] : Color(hit.Lane);
            Rect(left + hit.Lane * lane, line - 85 * flash, lane, 85 * flash, color.WithAlpha((byte)(120 * flash)));
        }
    }

    void TimingMeter(int judged)
    {
        float x = Modern ? 640 : 1134, y = Modern ? 692 : 586;
        Rect(x - 112, y - 3, 224, 6, Line, 3);
        Rect(x - 56, y - 3, 112, 6, Blue.WithAlpha(120), 2);
        Rect(x - 18, y - 3, 36, 6, Mint.WithAlpha(150), 2);
        for (int i = Math.Max(0, judged - 36); i < judged; i++)
        {
            var hit = timeline.Judge.Events[i];
            if (hit.Error is int d)
                Rect(x + Math.Clamp(d, -110, 110), y - 8, 2, 16, Colors[hit.Grade].WithAlpha((byte)(255 - 6 * (judged - i))));
        }
        Rect(x - 1, y - 12, 2, 24, Light);
    }

    void DrawStandings(LiveScore score, float side)
    {
        float y = 250;
        Text("本地成绩", 30, y, 16, Dim);
        int rank = 1;
        bool player = false;
        void Entry(string name, int points, bool current)
        {
            y += 44;
            var tone = current ? accent : Light;
            Text($"#{rank++}", 30, y, 16, tone);
            Text(name, 70, y, 17, tone, side - 133);
            Right(points.ToString("N0"), 30 + side, y, 17, tone);
            player |= current;
        }
        foreach (var row in timeline.Rivals)
        {
            if (!player && row.Score < score.Score) Entry(timeline.Player, score.Score, true);
            Entry(row.Player, row.Score, false);
        }
        if (!player) Entry(timeline.Player, score.Score, true);
    }

    void TitleScene(double elapsed)
    {
        var t = timeline;
        float p = Ease(elapsed, 560) * Ease(t.Intro - elapsed, 280);
        if (p <= 0) return;
        SKColor Fade(SKColor color) => color.WithAlpha((byte)(color.Alpha * p));
        // Fade the lettering and its local contrast, leaving the illustration visible throughout.
        using var shade = SKShader.CreateLinearGradient(new(0, 0), new(1120, 0),
            [Fade(new(8, 8, 20, 195)), Fade(new(8, 8, 20, 125)), new(8, 8, 20, 0)], null, SKShaderTileMode.Clamp);
        using var lower = SKShader.CreateLinearGradient(new(0, 460), new(0, 720),
            [new(8, 8, 20, 0), Fade(new(8, 8, 20, 190)), Fade(new(8, 8, 20, 90))], null, SKShaderTileMode.Clamp);
        using var shadow = new SKPaint { Shader = shade };
        g.DrawPaint(shadow);
        shadow.Shader = lower;
        g.DrawPaint(shadow);
        g.Save();
        g.Translate(-70 * (1 - p), 0);
        Rect(85, 225, 6, 220, Fade(Modern ? Mint : accent), 3);
        Text(t.Recording == null ? "AUTO PLAY" : "MANIA  /  REPLAY", 118, 248, 22, Fade(accent));
        Text(t.Chart.Title, 114, 329, 62, Fade(Light), 1070);
        Text(t.Chart.Artist, 118, 378, 29, Fade(Light), 1050);
        Text($"{t.Chart.Keys}K   ·   {t.Chart.Diff}   /   {t.Chart.Mapper}", 118, 433, 24, Fade(new(218, 217, 231)), 1060);
        Text(t.Player, 118, 572, 27, Fade(Light), 630);
        Right($"{ModText}    {t.Rate:0.##}×    {t.Judge.Label}", 1170, 572, 24, Fade(accent), 400);
        g.Restore();
        Rect(0, 715, 1280 * (float)(elapsed / t.Intro), 5, Fade(accent));
    }

    void ResultsScene(double elapsed)
    {
        var t = timeline;
        var final = t.Judge.Final;
        var header = t.Recording?.Header;
        float p = Ease(elapsed, 510);
        Rect(0, 0, 1280, 720, new(8, 8, 20, 170));
        g.Save();
        g.Translate(0, 50 * (1 - p));
        Text(t.Chart.Title, 84, 104, 42, Light, 840);
        Text($"{t.Chart.Diff}   ·   {t.Chart.Keys}K   ·   {ModText}", 86, 148, 22, Dim, 870);
        Right(t.Player, 1195, 103, 28, accent, 260);
        Right(t.Judge.InferredTails > 0 ? $"lazer  /  重算  ·  {t.Judge.InferredTails} 个尾判推定" : t.Judge.Label + "  /  重算", 1195, 146, 19, Dim, 310);
        Rect(86, 188, 1110, 2, Line);
        Text($"{(int)Math.Round(final.Score * p):N0}", 80, 322, 98, Light, 560);
        Right($"{final.AccuracyFor(film!.Accuracy) * 100:0.00}%", 930, 308, 52, Mint, 260);
        Right($"{final.Best:N0}×", 1195, 308, 43, Gold, 230);
        var mode = film.Accuracy == ReplayAccuracy.Auto ? t.Judge.DefaultAccuracy : film.Accuracy;
        Right(mode == ReplayAccuracy.Stable ? "准确率 · stable" : "准确率 · lazer", 930, 351, 18, Dim);
        Right("最大连击", 1195, 351, 18, Dim);
        int[] counts = final.Counts;
        for (int i = 0; i < 6; i++)
        {
            float x = 88 + 186 * i;
            Rect(x, 425, 155, 4, Colors[i], 2);
            Text(Grades[i], x, 464, 20, Colors[i]);
            Text(counts[i].ToString("N0"), x, 527, 43, Light, 165);
        }
        if (header != null)
        {
            Text($"回放原记录    {header.Score:N0} 分    {header.Combo:N0}×", 86, 617, 22, Light, 550);
            if (!counts.SequenceEqual(header.Counts))
                Right(string.Join("    ", Grades.Select((s, i) => $"{s}  {header.Counts[i]}")), 1194, 617, 17, Dim, 578);
        }
        else Text("自动演示", 86, 617, 22, Dim);
        g.Restore();
        Rect(0, 0, 1280, 720, SKColors.Black.WithAlpha((byte)(255 * (1 - p))));
    }
}
