namespace Mania;

public class CoverCache(Store store)
{
    static readonly SemaphoreSlim throttle = new(3);
    static readonly Dictionary<int, BitmapImage> images = [];
    static readonly HashSet<int> unavailable = [];
    readonly Dictionary<int, Task> loading = [];

    // A record sleeve still identifies the pattern when artwork is disabled or missing.
    sealed class RecordSleeve(string color) : FrameworkElement
    {
        internal string ColorKey { get; } = color;

        protected override void OnRender(DrawingContext dc)
        {
            var origin = new Point(ActualWidth / 2, ActualHeight / 2);
            double radius = Math.Min(ActualWidth, ActualHeight) * .43;
            if (radius < 1) return;
            dc.DrawEllipse(B("#10121A"), null, origin, radius, radius);
            var groove = new Pen(B("#303340"), radius > 36 ? 1.1 : .7);
            for (double r = radius * .94; r > radius * .38; r -= Math.Max(2.2, radius * .055))
                dc.DrawEllipse(null, groove, origin, r, r);
            dc.PushClip(new EllipseGeometry(origin, radius, radius));
            dc.PushTransform(new RotateTransform(-26, origin.X, origin.Y));
            for (int i = -1; i <= 1; i += 2)
            {
                double y = origin.Y + i * radius;
                var edge = new StreamGeometry();
                using (var path = edge.Open())
                {
                    path.BeginFigure(origin, true, true);
                    path.LineTo(new Point(origin.X - radius * .38, y), false, false);
                    path.LineTo(new Point(origin.X + radius * .38, y), false, false);
                }
                dc.DrawGeometry(B("#18FFFFFF"), null, edge);
            }
            dc.Pop();
            dc.Pop();
            dc.DrawEllipse(B(ColorKey), null, origin, radius * .36, radius * .36);
            dc.DrawEllipse(B("#10121A"), null, origin, radius * .075, radius * .075);
        }
    }

    internal static void SetSleeve(Border holder, Chart c)
    {
        string tone = (c.Main ?? c.Tags.FirstOrDefault()) is string tag ? Tone(tag) : Pink;
        if (holder.Child is RecordSleeve sleeve && sleeve.ColorKey == tone) return;
        holder.Child = new RecordSleeve(tone);
        holder.Background = Gradient("#45" + tone[1..], Soft, 35);
    }

    public Border Make(Chart c, bool enabled, bool card = false)
    {
        var holder = Box(null, Soft, 0, 6);
        holder.Height = card ? 96 : 44;
        if (!card)
            holder.Width = 76;
        holder.ClipToBounds = true;
        void Apply(BitmapImage image)
        {
            holder.Child = null;
            RenderOptions.SetBitmapScalingMode(holder, BitmapScalingMode.HighQuality);
            holder.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        }
        if (enabled && images.TryGetValue(c.Set, out var image))
        {
            Apply(image);
            return holder;
        }
        SetSleeve(holder, c);
        if (!enabled || c.Set <= 0 || unavailable.Contains(c.Set)) return holder;
        CancellationTokenSource? stop = null;
        holder.Unloaded += (_, _) => stop?.Cancel();
        holder.Loaded += async (_, _) =>
        {
            if (holder.Child == null || stop is { IsCancellationRequested: false }) return;
            using var request = stop = new();
            var token = request.Token;
            TaskCompletionSource? completion = null;
            try
            {
                // The preview and multiple difficulties can all request the same image
                // in one layout pass. A surviving row takes over if the first unloads.
                while (loading.TryGetValue(c.Set, out var pending))
                    await pending.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (images.TryGetValue(c.Set, out image)) { Apply(image); return; }
                if (unavailable.Contains(c.Set)) return;
                completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                loading[c.Set] = completion.Task;
                await throttle.WaitAsync(token);
                try
                {
                    if (images.TryGetValue(c.Set, out image))
                    {
                        Apply(image);
                        return;
                    }
                    string folder = Path.Combine(store.Root, "covers");
                    Directory.CreateDirectory(folder);
                    string file = Path.Combine(folder, c.Set + ".jpg");
                    byte[] bytes = File.Exists(file) ? await File.ReadAllBytesAsync(file, token) : await Net.Fetch($"https://assets.ppy.sh/beatmaps/{c.Set}/covers/cover.jpg", "", token, true);
                    var bmp = await Task.Run(() =>
                    {
                        using var mem = new MemoryStream(bytes);
                        var pic = new BitmapImage();
                        pic.BeginInit();
                        pic.CacheOption = BitmapCacheOption.OnLoad;
                        pic.DecodePixelWidth = 480;
                        pic.StreamSource = mem;
                        pic.EndInit();
                        pic.Freeze();
                        return pic;
                    }, token);
                    if (images.Count > 220)
                        images.Clear();
                    images[c.Set] = bmp;
                    Apply(bmp);
                    if (!File.Exists(file))
                        await File.WriteAllBytesAsync(file, bytes);
                }
                finally { throttle.Release(); }
            }
            catch (OperationCanceledException) { }
            catch { unavailable.Add(c.Set); }
            finally
            {
                if (ReferenceEquals(stop, request)) stop = null;
                if (completion != null)
                {
                    loading.Remove(c.Set);
                    completion.SetResult();
                }
            }
        };
        return holder;
    }
}
