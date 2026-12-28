using SkiaSharp;

namespace Mania;

internal sealed partial class ReplayCanvas
{
    static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    void Sprite(SKImage image, float x, float y, float w, float h)
    {
        if (transparency != 0) paint.Color = Overlay(SKColors.White);
        g.DrawImage(image, SKRect.Create(x, y, w, h), Linear, transparency == 0 ? null : paint);
    }

    static float ScaledHeight(SKImage image, float width) => width * image.Height / image.Width;

    void Body(SKImage body, int style, float x, float w, float tail, float head, float top)
    {
        if (tail >= head) return;
        float height = ScaledHeight(body, w);
        if (style == 0 || height < 2)
        {
            Sprite(body, x, tail, w, head - tail);
            return;
        }

        // Only sample the visible slice of each tile. Long notes can begin many screens above the stage.
        float first = Math.Max(top, tail);
        double anchor = style == 2 ? head : tail;
        double y = anchor + Math.Floor((first - anchor) / height) * height;
        for (; y < head; y += height)
        {
            double a = Math.Max(first, y), b = Math.Min(head, y + height);
            if (b <= a) continue;
            var src = new SKRect(0, (float)((a - y) / height * body.Height), body.Width, (float)((b - y) / height * body.Height));
            g.DrawImage(body, src, new SKRect(x, (float)a, x + w, (float)b), Linear);
        }
    }

    void SkinStage(ReplaySkin style, double now, int mask, int count)
    {
        float center = showStats ? 330 + extraWidth / 2 : 640;
        float half = showStats ? 292 + extraWidth / 2 : 640;
        float unit = stageUnit;
        double elapsed = (now - timeline.Start) / timeline.Rate - timeline.Intro;
        float top = 360 - 240 * unit, bottom = 360 + 240 * unit;
        var columns = style.Columns;
        int keys = columns.Length;
        float stageWidth = style.TotalWidth * unit;
        float left = center - stageWidth / 2, line = top + style.HitPosition * unit;
        Span<float> starts = stackalloc float[keys];
        float current = left;
        SKColor Lane(int i) => i == keys / 2 && keys % 2 == 1 ? Gold :
            Math.Min(i, keys - i - 1) % 2 == 0 ? accent : Blue;

        g.Save();
        g.ClipRect(new SKRect(center - half, top, center + half, bottom));
        void DrawEdge(SKImage? image, bool right)
        {
            if (image == null) return;
            float fit = Math.Min((bottom - top) / image.Height, (half - stageWidth / 2) / image.Width);
            if (fit <= 0) return;
            float w = image.Width * fit, h = image.Height * fit;
            Sprite(image, right ? left + stageWidth : left - w, (bottom + top - h) / 2, w, h);
        }
        DrawEdge(style.StageLeft, false);
        DrawEdge(style.StageRight, true);
        for (int i = 0; i < keys; i++)
        {
            var c = columns[i];
            float w = c.Width * unit;
            starts[i] = current;
            Rect(current, top, w, bottom - top, LaneFill(c.Background));
            if (style.ShowLaneLight && (mask & (1 << i)) != 0)
                Rect(current, top, w, line - top, (c.Light ?? Lane(i)).WithAlpha(42));
            current += (c.Width + c.Spacing) * unit;
        }
        if (style.Hint is { } hint)
        {
            float height = Math.Min(180, ScaledHeight(hint, stageWidth));
            Sprite(hint, left, line - height / 2, stageWidth, height);
        }
        if (style.ShowLine) Rect(left, line - 1, stageWidth, 2, style.LineColor);
        if (style.KeysUnderNotes) DrawKeys(starts);

        var t = timeline;
        double distance = t.Distance(now);
        float Y(int time) => line - (float)((t.Distance(time) - distance) / (approach * t.Rate) * (line - top));
        int holds = 0;
        for (int i = t.FirstVisible(now - 220 * t.Rate); i < t.Notes.Length; i++)
        {
            var item = t.Notes[i];
            var n = item.Note;
            float head = Y(n.Time);
            if (head < top - 8) break;
            bool hit = item.Press <= now;
            if (hit && (!n.Hold || now >= n.End && item.Release <= now)) continue;
            bool held = hit && n.Hold && now < n.End && (mask & (1 << n.Col)) != 0;
            if (held)
            {
                head = line;
                holds |= 1 << n.Col;
            }
            var col = columns[n.Col];
            var note = n.Hold ? col.Head : col.Note;
            if (note != null) note = style.Frame(note, elapsed);
            float x = starts[n.Col], w = col.Width * unit;
            float h = note == null ? 18 : Math.Clamp(ScaledHeight(note, w), 3, Math.Max(3, 2 * w));
            if (n.Hold)
            {
                float tail = Y(n.End), headCentre = head - h / 2;
                if (col.Body != null) Body(style.Frame(col.Body, elapsed), col.BodyStyle, x, w, tail, headCentre, top);
                else if (headCentre > tail)
                    Rect(x + w * .12f, tail, w * .76f, headCentre - tail, Lane(n.Col).WithAlpha(155), 3);
                if (col.Tail is { } cap)
                {
                    cap = style.Frame(cap, elapsed);
                    float capHeight = Math.Min(2 * w, ScaledHeight(cap, w));
                    float capBottom = tail + col.TailInset * capHeight;
                    if (col.FlipTail)
                    {
                        // Mirror around the body seam, retaining the left/right alignment of asymmetric tails.
                        g.Save();
                        g.Translate(x, capBottom);
                        g.Scale(1, -1);
                        Sprite(cap, 0, 0, w, capHeight);
                        g.Restore();
                    }
                    else Sprite(cap, x, capBottom - capHeight, w, capHeight);
                }
            }
            if (note != null) Sprite(note, x, head - h, w, h);
            else Rect(x + 2, head - h, w - 4, h, held ? Light : Lane(n.Col), 4);
        }
        if (!style.KeysUnderNotes) DrawKeys(starts);

        void DrawKeys(ReadOnlySpan<float> positions)
        {
            for (int i = 0; i < keys; i++)
            {
                var c = columns[i];
                bool down = (mask & (1 << i)) != 0;
                float w = c.Width * unit, x = positions[i];
                if ((down ? c.Pressed ?? c.Key : c.Key) is { } key)
                {
                    float h = key.Height * unit;
                    Sprite(style.Frame(key.Image, elapsed), x, bottom - h, w, h);
                }
                else if (c.Pressed == null)
                {
                    float y = Math.Min(line + 4, bottom - 18);
                    Rect(x + 2, y, w - 4, Math.Min(52, bottom - y), Lane(i).WithAlpha(down ? (byte)230 : (byte)90), 4);
                }
            }
        }

        int flashes = 0;
        for (int i = count - 1; i >= 0 && i > count - 32; i--)
        {
            var strike = t.Strikes[i];
            double age = (now - strike.Time) / t.Rate;
            if (age >= 130) break;
            int col = strike.Lane, bit = 1 << col;
            if ((flashes & bit) != 0) continue;
            flashes |= bit;
            float w = columns[col].Width * unit;
            if (strike.Error != null && style.Light != null)
                Sprite(style.Frame(style.Light, age, false), starts[col], line - w, w, Math.Min(w * 1.5f, ScaledHeight(style.Light, w)));
            else if (!Immersive || style.ShowLine)
                Rect(starts[col], line - 4, w, 4, (strike.Error == null ? Pink : Light).WithAlpha((byte)(220 * (1 - age / 130))));
        }
        if (style.HoldLight is { } glow)
            for (int i = 0; i < keys; i++)
                if ((holds & (1 << i)) != 0)
                {
                    float w = columns[i].Width * unit;
                    Sprite(style.Frame(glow, elapsed), starts[i], line - w, w, Math.Min(w * 1.5f, ScaledHeight(glow, w)));
                }

        var judged = t.Judge.At(now).Judged;
        if (film?.Game != true && judged > 0 && now - t.Judge.Events[judged - 1].Time <= 180 * t.Rate)
        {
            int grade = t.Judge.Events[judged - 1].Grade;
            if (style.Judgements[grade] is { } art)
            {
                art = style.Frame(art, (now - t.Judge.Events[judged - 1].Time) / t.Rate, false);
                float w = Math.Min(stageWidth * .72f, 236), h = Math.Min(115, ScaledHeight(art, w));
                Sprite(art, center - w / 2, top + style.ScorePosition * unit - h / 2, w, h);
            }
        }
        g.Restore();
    }
}
