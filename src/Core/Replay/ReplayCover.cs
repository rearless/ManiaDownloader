using SkiaSharp;

namespace Mania;

internal enum ReplayCoverStyle { Prism, Glow, Plain }

// Both the export dialog and the PNGs use this layout. Coordinates are in a
// 378-unit-high frame. The 4:3 version crops only the illustration, never the type.
internal sealed class ReplayCover
{
    readonly SKCanvas canvas;
    readonly float width;
    readonly ReplayTimeline timeline;
    readonly LiveScore final;
    readonly double accuracy;
    readonly SKColor accent;
    readonly float brightness;
    readonly string rank;
    static readonly SKColor White = SKColors.White;

    ReplayCover(SKCanvas canvas, SKBitmap art, ReplayTimeline timeline, ReplayOptions options)
    {
        this.canvas = canvas;
        width = 378f * art.Width / art.Height;
        canvas.Scale(art.Height / 378f);
        (accent, brightness) = Palette(art);
        this.timeline = timeline;
        final = timeline.Judge.Final;
        accuracy = final.AccuracyFor(options.Presentation.Accuracy);
        rank = Grade(timeline, accuracy);
    }

    internal static string Grade(ReplayTimeline timeline, double accuracy)
    {
        if (timeline.Recording == null) return "AUTO";
        var score = timeline.Judge.Final;
        bool lazer = timeline.Judge.Rules == ReplayRules.Lazer;
        if (timeline.Judge.FailedAt != null || lazer && timeline.Recording.FailedMapJudgements == score.Judged) return "F";
        if (accuracy == 1 || lazer && score.Judged > 0 && score.Max + score.Great == score.Judged) return "SS";
        bool Pass(double limit) => lazer ? accuracy >= limit : accuracy > limit;
        return Pass(.95) ? "S" : Pass(.90) ? "A" : Pass(.80) ? "B" : Pass(.70) ? "C" : "D";
    }

    internal static void Save(ReplayTimeline timeline, ReplayOptions options, ReplayCoverStyle style,
        string directory, CancellationToken ct)
    {
        using var background = ReplayCanvas.DecodeBackground(timeline);
        foreach (var (width, file) in new[] { (1920, "封面-16x9.png"), (1440, "封面-4x3.png") })
        {
            ct.ThrowIfCancellationRequested();
            using var bitmap = Render(timeline, options, style, background, width);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var output = File.Create(Path.Combine(directory, file));
            png.SaveTo(output);
        }
    }

    internal static SKBitmap Render(ReplayTimeline timeline, ReplayOptions options, ReplayCoverStyle style, SKImage? background, int width)
    {
        if (style == ReplayCoverStyle.Plain)
        {
            if (background == null) throw new InvalidDataException("谱面没有可用的背景图，无法导出纯封面。");
            return ReplayCanvas.LoadCover(background, width, 1080, transparent: true);
        }
        var art = ReplayCanvas.LoadCover(background, width, 1080);
        try
        {
            using var canvas = new SKCanvas(art);
            var cover = new ReplayCover(canvas, art, timeline, options);
            if (style == ReplayCoverStyle.Prism) cover.Prism();
            else cover.Glow();
            return art;
        }
        catch { art.Dispose(); throw; }
    }

    // Pick a dominant hue without averaging complementary colours into grey.
    // The luminance under the lettering controls the strength of its backing.
    static (SKColor Color, float Brightness) Palette(SKBitmap art)
    {
        Span<float> hues = stackalloc float[24];
        hues.Clear();
        float light = 0;
        for (int y = 0; y < 24; y++)
        for (int x = 0; x < 40; x++)
        {
            var pixel = art.GetPixel((x * 2 + 1) * art.Width / 80, (y * 2 + 1) * art.Height / 48);
            if (x < 16) light += .21f * pixel.Red + .72f * pixel.Green + .07f * pixel.Blue;
            pixel.ToHsv(out float h, out float s, out float v);
            int bin = (int)MathF.Round(h / 15) % 24;
            float weight = s * v / 10000;
            hues[bin] += weight;
            hues[(bin + 1) % 24] += weight * .5f;
            hues[(bin + 23) % 24] += weight * .5f;
        }
        int dominant = 0;
        for (int i = 1; i < hues.Length; i++)
            if (hues[i] > hues[dominant]) dominant = i;
        return (SKColor.FromHsl(hues[dominant] < 8 ? 208 : dominant * 15, 88, 74), light / (16 * 24 * 255));
    }

    static SKShader Gradient(SKPoint from, SKPoint to, params SKColor[] colors) =>
        SKShader.CreateLinearGradient(from, to, colors, null, SKShaderTileMode.Clamp);

    void Shade(float strength)
    {
        var dark = new SKColor(10, 14, 36);
        using var shader = Gradient(new(0, 0), new(width * .64f, 0),
            dark.WithAlpha((byte)(strength * 255)), dark.WithAlpha((byte)(strength * 155)), dark.WithAlpha(0));
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawPaint(paint);
    }

    void Ink(SKPath path, float glow = 0, SKShader? fill = null)
    {
        using var paint = new SKPaint { IsAntialias = true };
        using var shadow = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, glow > 0 ? 1.6f : 1.1f);
        paint.Color = new(7, 9, 28, 165);
        paint.MaskFilter = shadow;
        canvas.Save();
        canvas.Translate(0, .9f);
        canvas.DrawPath(path, paint);
        canvas.Restore();
        if (glow > 0)
        {
            using var halo = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, glow);
            paint.MaskFilter = halo;
            paint.Style = SKPaintStyle.StrokeAndFill;
            paint.StrokeJoin = SKStrokeJoin.Round;
            paint.StrokeWidth = glow * 1.35f;
            paint.Color = accent.WithAlpha(206);
            canvas.DrawPath(path, paint);
            paint.Style = SKPaintStyle.Fill;
        }
        paint.MaskFilter = null;
        paint.Color = White;
        paint.Shader = fill;
        canvas.DrawPath(path, paint);
    }

    // Fit visible glyph outlines, including italic overhang. Keep long titles
    // legible by ellipsising only after reaching the minimum readable size.
    static SKPath Lettering(string text, float size, float maxWidth, SKFontStyleWeight weight,
        float skew = 0, float spacing = 0, float minSize = 12)
    {
        text = string.IsNullOrWhiteSpace(text) ? "—" : text.Trim();
        if (text.Length > 256) text = text[..(char.IsHighSurrogate(text[255]) ? 255 : 256)];
        using var face = SKTypeface.FromFamilyName("Segoe UI", weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        using var alt = face.ContainsGlyphs(text) ? null :
            SKTypeface.FromFamilyName("Microsoft YaHei UI", weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        using var font = new SKFont(alt ?? face, size, 1, skew) { LinearMetrics = true, Subpixel = true };
        float length = font.MeasureText(text);
        if (length > maxWidth) font.Size = Math.Max(minSize, size * maxWidth / length);
        if (font.MeasureText(text) > maxWidth + 1)
        {
            int n = font.BreakText(text, maxWidth - font.MeasureText("…"));
            if (n > 0 && char.IsHighSurrogate(text[n - 1])) n--;
            text = text[..n] + "…";
        }
        var points = font.GetGlyphPositions(font.GetGlyphs(text));
        if (points.Length > 1)
        {
            spacing = Math.Min(spacing, Math.Max(0, (maxWidth - font.MeasureText(text)) / (points.Length - 1)));
            for (int i = 1; i < points.Length; i++) points[i].X += i * spacing;
        }
        return font.GetTextPath(text, points);
    }

    float Label(string text, float x, float centerY, float size, float maxWidth, SKFontStyleWeight weight,
        float skew = 0, float spacing = 0, float glow = 0, float minSize = 12)
    {
        using var path = Lettering(text, size, maxWidth, weight, skew, spacing, minSize);
        var bounds = path.TightBounds;
        path.Offset(x - bounds.Left, centerY - bounds.MidY);
        Ink(path, glow);
        return x + bounds.Width;
    }

    void Rank(float x, float centerY, float height, float maxWidth, bool centered)
    {
        using var path = Lettering(rank, 200, 900, centered ? SKFontStyleWeight.SemiBold : SKFontStyleWeight.Bold,
            centered ? -.19f : -.06f);
        var b = path.TightBounds;
        float scale = Math.Min(height / b.Height, maxWidth / b.Width);
        path.Offset(-(centered ? b.MidX : b.Left), -b.MidY);
        path.Transform(SKMatrix.CreateScale(scale, scale));
        path.Offset(x, centerY);
        using var sheen = Gradient(new(x + 12, centerY - 12), new(x + 27, centerY + height * .6f),
            White, new(237, 220, 255), accent);
        Ink(path, centered ? 7 : 2.5f, centered ? null : sheen);
    }

    void Prism()
    {
        Shade(.21f + brightness * .42f);
        using var line = new SKPaint { IsAntialias = true, Color = White.WithAlpha(153), StrokeWidth = .8f };
        float artistEnd = Label(timeline.Source.CoverArtist, 34, 146, 15, width * .4f, SKFontStyleWeight.Light, spacing: 6);
        float ruleEnd = Math.Max(width * .38f, artistEnd + 30);
        canvas.DrawLine(24, 134, ruleEnd, 134, line);
        canvas.DrawLine(ruleEnd - 49, 183, ruleEnd, 134, line);
        canvas.DrawLine(0, 92, 92, 0, line);
        canvas.DrawLine(74, 378, 40, 344, line);
        canvas.DrawLine(114, 378, 76, 340, line);
        using var bar = Gradient(new(24, 176), new(24, 335), accent, White, new(211, 167, 255));
        line.Shader = bar;
        line.Color = White;
        line.StrokeWidth = 2.4f;
        canvas.DrawLine(24, 176, 24, 335, line);
        Facet(33, 28, 19, -12);
        float facetX = rank == "AUTO" ? width * .32f + 80 : Math.Max(180, width * .285f);
        Facet(facetX, 335, 24, 9);
        Facet(facetX + 42, 323, 9, -18);
        PrismTitle(timeline.Source.CoverTitle);
        Label(timeline.Chart.StarText + " ☆", 39, 184, 22, 155, SKFontStyleWeight.Normal, spacing: 1);
        Label(final.Score.ToString("N0", CultureInfo.InvariantCulture), 39, 218, 35, width * .31f,
            SKFontStyleWeight.Normal, spacing: 1.6f);
        Label((accuracy * 100).ToString("0.00", CultureInfo.InvariantCulture) + "%", 39, 252, 20, 145,
            SKFontStyleWeight.Normal, spacing: .9f);
        Rank(39, 303, 65, width * .32f, false);
    }

    void PrismTitle(string title)
    {
        float limit = width * .45f;
        const SKFontStyleWeight light = SKFontStyleWeight.Light;
        // Split near the middle of the title before a narrow crop forces tiny type.
        using var face = SKTypeface.FromFamilyName("Microsoft YaHei UI", light, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        using var font = new SKFont(face, 22);
        int length = Math.Min(128, title.Length);
        if (font.MeasureText(title.AsSpan(0, length)) <= limit)
        {
            Label(title, 32, 104, 56, limit, light, -.15f);
            return;
        }
        int mid = length / 2;
        int split = Enumerable.Range(length / 3, length / 3).Where(i => char.IsWhiteSpace(title[i]))
            .OrderBy(i => Math.Abs(i - mid)).FirstOrDefault(mid);
        if (char.IsHighSurrogate(title[split - 1])) split++;
        Label(title[..split], 32, 83, 27, limit, light, -.15f, minSize: 17);
        Label(title[split..], 32, 114, 27, limit, light, -.15f, minSize: 17);
    }

    void Facet(float x, float y, float radius, float angle)
    {
        canvas.Save();
        canvas.Translate(x, y);
        canvas.RotateDegrees(angle);
        using var prism = new SKPath();
        prism.AddPoly([new(-radius * .6f, -radius), new(radius * 1.1f, 0), new(-radius * .6f, radius)]);
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, radius / 4);
        using var paint = new SKPaint { Color = accent, MaskFilter = blur, BlendMode = SKBlendMode.Screen, IsAntialias = true };
        canvas.DrawPath(prism, paint);
        paint.MaskFilter = null;
        paint.Color = White.WithAlpha(135);
        canvas.DrawPath(prism, paint);
        canvas.Restore();
    }

    void Glow()
    {
        Shade(.04f + brightness * .08f);
        using var panel = new SKPath();
        panel.AddPoly([new(-20, 89), new(width * .43f, 89), new(width * .35f, 327), new(-20, 327)]);
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3);
        using var shade = new SKPaint { Color = new(12, 10, 26, (byte)(49 + brightness * 24)), MaskFilter = blur };
        canvas.DrawPath(panel, shade);
        using var line = new SKPaint { IsAntialias = true, Color = White.WithAlpha(66), StrokeWidth = .8f };
        foreach (int y in new[] { 163, 243 }) canvas.DrawLine(width * .053f, y, width * .36f, y, line);
        float x = width * .048f;
        const SKFontStyleWeight bold = SKFontStyleWeight.Bold;
        Label(timeline.Source.CoverTitle, x, 22, 19, width - 2 * x, bold, spacing: .3f);
        Label(timeline.Source.CoverArtist, x, 52, 15, width - 2 * x, SKFontStyleWeight.Normal, spacing: .6f);
        Label(final.Score.ToString(CultureInfo.InvariantCulture), x, 127, 61, width * .35f, bold, -.07f, 4, 3.5f);
        float end = Label(accuracy == 1 ? "100" : (accuracy * 100).ToString("0.00", CultureInfo.InvariantCulture),
            x, 208, 56, width * .24f, bold, -.07f, 1, 3.5f);
        Label("%", end + 3, 215, 37, width * .06f, bold, -.07f, glow: 3.5f);
        using var star = new SKPath();
        for (int i = 0; i < 10; i++)
        {
            float angle = (i - 2.5f) * MathF.PI / 5, radius = i % 2 == 0 ? 18 : 10;
            var point = new SKPoint(x + 15 + MathF.Cos(angle) * radius, 287 + MathF.Sin(angle) * radius);
            if (i == 0) star.MoveTo(point);
            else star.LineTo(point);
        }
        star.Close();
        Ink(star, 3.5f);
        Label(timeline.Chart.StarText, x + 45, 288, 36, width * .21f, bold, -.07f, .9f, 3.5f);
        Rank(width * .8f, 184, 158, width * .36f, true);
    }
}
