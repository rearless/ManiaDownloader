using SkiaSharp;

namespace Mania;

internal sealed partial class ReplayPage
{
    readonly Dictionary<string, BitmapSource?> thumbnails = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<(Chart Map, Border Tile)> pendingCovers = new();
    internal Task LoadingCovers { get; private set; } = Task.CompletedTask;
    Task<Dictionary<string, string>>? lazerCovers;
    CancellationTokenSource? coverIndex, coverBatch;
    string coverRoot = "";

    void CancelCoverRows()
    {
        coverBatch?.Cancel();
        coverBatch = null;
        pendingCovers.Clear();
    }

    void ResetCoverIndex()
    {
        coverIndex?.Cancel();
        coverIndex?.Dispose();
        coverIndex = null;
        lazerCovers = null;
        thumbnails.Clear();
        coverRoot = vm.Config.DataFolder;
    }

    static Border CoverTile(Chart? map)
    {
        var label = map == null ? I("\uE8D6", 18) : T($"{map.Keys}K", 14, Muted, true);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var tile = Box(label, Soft, 0, 6);
        tile.Name = "ReplayCover";
        tile.Width = 72;
        tile.Height = 54;
        tile.VerticalAlignment = VerticalAlignment.Center;
        return tile.Space(0, 0, 10);
    }

    static void ShowCover(Border tile, BitmapSource image, int keys)
    {
        tile.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        var badge = Box(T($"{keys}K", 10, "#FFFFFF", true), "#CC10101B", 0, 3);
        badge.Padding = M(4, 1, 4, 1);
        badge.HorizontalAlignment = HorizontalAlignment.Left;
        badge.VerticalAlignment = VerticalAlignment.Bottom;
        tile.Child = badge.Space(4, 0, 0, 4);
    }

    async Task LoadCovers(LibraryIndex index)
    {
        using var batch = coverBatch = new CancellationTokenSource();
        var ct = batch.Token;
        try
        {
            while (!ct.IsCancellationRequested && pendingCovers.TryDequeue(out var row))
            {
                var (map, tile) = row;
                string md5 = map.ReplayMd5;
                if (!thumbnails.TryGetValue(md5, out var image))
                {
                    var copies = index.ReplayMaps[md5];
                    string? lazer = null;
                    if (copies.Any(c => string.Equals(Path.GetFileName(c.Path), c.Hash, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (lazerCovers == null)
                        {
                            string root = coverRoot;
                            var token = (coverIndex = new CancellationTokenSource()).Token;
                            lazerCovers = Task.Run(() => ReplaySource.LazerCovers(root,
                                index.Replays.Select(r => r.Header.Md5).Where(index.ReplayMaps.ContainsKey), token), token);
                        }
                        try { lazer = (await lazerCovers.WaitAsync(ct)).GetValueOrDefault(md5); }
                        catch (Exception ex) when (ex is not OperationCanceledException) { Debug.WriteLine(ex.Message); }
                    }
                    var files = copies.Select(c => c.Path).OfType<string>()
                        .Where(p => Path.GetExtension(p).ToLowerInvariant() is ".osz" or ".osu");
                    if (lazer != null) files = files.Prepend(lazer);
                    if (map.Set > 0) files = files.Append(Path.Combine(vm.Store.Root, "covers", map.Set + ".jpg"));
                    image = await Task.Run(() => Thumbnail(files, md5, ct), ct);
                    ct.ThrowIfCancellationRequested();
                    if (thumbnails.Count >= 256) thumbnails.Remove(thumbnails.Keys.First());
                    thumbnails[md5] = image;
                }
                if (image != null) ShowCover(tile, image, map.Keys);
            }
        }
        catch (OperationCanceledException) { }
        finally { if (coverBatch == batch) coverBatch = null; }
    }

    static BitmapSource? Thumbnail(IEnumerable<string> paths, string md5, CancellationToken ct)
    {
        const int width = 144, height = 108;
        foreach (string path in paths)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (ReplaySource.ReadCover(path, md5, ct) is not { } bytes) continue;
                using var data = SKData.CreateCopy(bytes);
                using var codec = SKCodec.Create(data);
                if (codec == null || (long)codec.Info.Width * codec.Info.Height is <= 0 or > 24_000_000) continue;
                float scale = Math.Max((float)width / codec.Info.Width, (float)height / codec.Info.Height);
                var size = codec.GetScaledDimensions(Math.Min(1, scale));
                using var art = SKBitmap.Decode(codec, codec.Info.WithSize(size));
                if (art == null) continue;
                using var thumb = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var canvas = new SKCanvas(thumb);
                canvas.Clear(SKColors.Transparent);
                art.SetImmutable();
                using var source = SKImage.FromBitmap(art);
                scale = Math.Max((float)width / art.Width, (float)height / art.Height);
                float w = art.Width * scale, h = art.Height * scale;
                canvas.DrawImage(source, SKRect.Create((width - w) / 2, (height - h) / 2, w, h), new SKSamplingOptions(SKFilterMode.Linear));
                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null,
                    thumb.GetPixels(), thumb.ByteCount, thumb.RowBytes);
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Debug.WriteLine(ex.Message); }
        }
        return null;
    }
}
