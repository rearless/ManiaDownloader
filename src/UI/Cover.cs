namespace Mania;

public class CoverCache(Store store)
{
    static readonly SemaphoreSlim throttle = new(3);
    static readonly Dictionary<int, BitmapImage> images = [];
    static readonly HashSet<int> unavailable = [];
    public Border Make(Chart c, bool enabled, bool card = false)
    {
        var holder = Box(I("\uE8D6", card ? 28 : 17, "#817993"), "#363342", 0, 5);
        ((TextBlock)holder.Child).HorizontalAlignment = HorizontalAlignment.Center;
        holder.Height = card ? 96 : 44;
        if (!card)
            holder.Width = 76;
        holder.ClipToBounds = true;
        if (!enabled || c.Set <= 0 || unavailable.Contains(c.Set))
            return holder;
        void Apply(BitmapImage image)
        {
            holder.Child = null;
            holder.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        }
        if (images.TryGetValue(c.Set, out var image))
        {
            Apply(image);
            return holder;
        }
        CancellationTokenSource? stop = null;
        holder.Unloaded += (_, _) => stop?.Cancel();
        holder.Loaded += async (_, _) =>
        {
            stop = new();
            var token = stop.Token;
            try
            {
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
        };
        return holder;
    }
}
