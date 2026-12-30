using SkiaSharp;

namespace Mania;

public partial class MainView
{
    // Keep only the finished wall between visits to the search page.
    sealed class SearchCoverWall : Grid
    {
        readonly Border artwork = new() { Name = "LocalCoverArt" };
        CancellationTokenSource? loading;
        string? folder;

        internal SearchCoverWall()
        {
            Name = "SearchCoverWall";
            IsHitTestVisible = false;
            ClipToBounds = true;
            Background = Gradient(Side, "#512C43", 20);
            RenderOptions.SetBitmapScalingMode(artwork, BitmapScalingMode.HighQuality);
            Children.Add(artwork);
            // Use the theme brushes so previewing light mode never has to read the library again.
            var shade = Gradient("#D5" + Side[1..], "#72" + Side[1..], 0);
            shade.GradientStops[0].Offset = .19;
            shade.GradientStops[1].Offset = .78;
            Children.Add(new Border { Background = shade });
        }

        internal void Cancel() => loading?.Cancel();

        internal async void LoadFrom(Settings config)
        {
            string root = config.Covers ? config.DataFolder : "";
            if (folder == root && (loading != null || artwork.Background != null)) return;
            Cancel();
            folder = root;
            artwork.Background = null;
            if (string.IsNullOrWhiteSpace(root)) return;

            using var request = loading = new CancellationTokenSource();
            try
            {
                var token = request.Token;
                var image = await Task.Run(() => Compose(LazerFiles.Backgrounds(root, 40, token), token), token);
                if (request.IsCancellationRequested || image == null) return;
                artwork.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                FadeIn(artwork);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Debug.WriteLine(ex.Message); }
            finally { if (loading == request) loading = null; }
        }

        // Render at twice the layout resolution to preserve line work on high-DPI displays.
        const int Scale = 2, Pitch = 326, Edge = Pitch - 13;
        static readonly SKSamplingOptions Sampling = new(SKCubicResampler.CatmullRom);

        static SKImage? Cover(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length is 0 or > 32 * 1024 * 1024) return null;
                using var codec = SKCodec.Create(stream);
                if (codec == null || (long)codec.Info.Width * codec.Info.Height is <= 0 or > 24_000_000) return null;
                int edge = Math.Min(Edge * Scale, Math.Min(codec.Info.Width, codec.Info.Height));
                float scale = (float)edge / Math.Min(codec.Info.Width, codec.Info.Height);
                using var pixels = SKBitmap.Decode(codec, codec.Info.WithSize(codec.GetScaledDimensions(scale)));
                if (pixels == null) return null;
                pixels.SetImmutable();
                using var source = SKImage.FromBitmap(pixels);
                using var thumb = SKSurface.Create(new SKImageInfo(edge, edge));
                int side = Math.Min(source.Width, source.Height);
                var crop = SKRect.Create((source.Width - side) / 2f, (source.Height - side) / 2f, side, side);
                thumb.Canvas.DrawImage(source, crop, SKRect.Create(edge, edge), Sampling);
                return thumb.Snapshot();
            }
            catch (Exception ex) { Debug.WriteLine(ex.Message); return null; }
        }

        static BitmapSource? Compose(IEnumerable<string> paths, CancellationToken token)
        {
            const int width = 1440 * Scale, height = 1040 * Scale, rows = 5, columns = 6;
            // Put the highest-priority illustrations in the visible middle of the wall.
            var cells = from row in Enumerable.Range(0, rows)
                        from col in Enumerable.Range(0, columns)
                        let x = (col - (columns - 1) / 2f) * Pitch
                        let y = (row - (rows - 1) / 2f) * Pitch
                        orderby x * x + y * y
                        select SKRect.Create(x - Edge / 2f, y - Edge / 2f, Edge, Edge);
            var covers = new List<SKImage>();
            try
            {
                foreach (var path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    if (Cover(path) is { } cover) covers.Add(cover);
                    if (covers.Count == rows * columns) break;
                }
                if (covers.Count == 0) return null;
                using var wall = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var canvas = new SKCanvas(wall);
                canvas.Clear(new SKColor(8, 9, 13));
                canvas.Translate(width * .51f, height * .46f);
                canvas.Scale(Scale);
                canvas.RotateDegrees(-12);
                int index = 0;
                foreach (var rect in cells)
                {
                    token.ThrowIfCancellationRequested();
                    using var round = new SKRoundRect(rect, 12);
                    canvas.Save();
                    canvas.ClipRoundRect(round, antialias: true);
                    canvas.DrawImage(covers[index++ % covers.Count], rect, Sampling);
                    canvas.Restore();
                }
                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null,
                    wall.GetPixels(), wall.ByteCount, wall.RowBytes);
                image.Freeze();
                return image;
            }
            finally { foreach (var cover in covers) cover.Dispose(); }
        }
    }
}
