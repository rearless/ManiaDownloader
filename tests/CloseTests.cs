using Mania;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

static class CloseTests
{
    // Hold a synthetic download until the user has minimized the main window.
    sealed class Download : HttpMessageHandler
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Started.TrySetResult();
            await Finish.Task.WaitAsync(token);
            using var data = new MemoryStream();
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
            using (var writer = new StreamWriter(zip.CreateEntry("test.osu").Open()))
                writer.Write("osu file format v14\n[General]\nMode:3\n[Metadata]\nBeatmapID:12\nBeatmapSetID:1\n[Difficulty]\nCircleSize:7\n[HitObjects]\n100,192,500,1,0,0:0:0:0:\n");
            return new HttpResponseMessage { Content = new ByteArrayContent(data.ToArray()) };
        }
    }

    public static Task Run(Store store, Action<bool, string> check)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var download = new Download();
                using var http = new HttpClient(download);
                var settings = new Settings { Source = "本地谱库", AutoScan = false, Covers = false,
                    DataFolder = Path.Combine(store.Root, "empty"), Destination = Path.Combine(store.Root, "saved") };
                var session = new Session(store, _ => throw new Exception("unexpected launch"))
                    { Config = settings, PackDownloads = new PackClient(http, TimeSpan.Zero) };
                var window = new MainView(session, null) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                bool closed = false;
                window.Closed += (_, _) => closed = true;
                void Attempt(string choice)
                {
                    bool shown = false;
                    window.Dispatcher.InvokeAsync(() =>
                    {
                        var dialog = window.OwnedWindows.OfType<Window>().Single();
                        shown = true;
                        try
                        {
                            if (choice == "Esc")
                            {
                                var element = (FrameworkElement)dialog.Content;
                                var image = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                                image.Render(element);
                                var png = new PngBitmapEncoder();
                                png.Frames.Add(BitmapFrame.Create(image));
                                using var file = File.Create(Path.Combine(store.Root, "close.png"));
                                png.Save(file);
                                dialog.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, Key.Escape)
                                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                            }
                            else
                            {
                                var button = Tree(dialog).OfType<Button>().Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == choice));
                                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            }
                            if (dialog.IsVisible) throw new Exception("prompt did not close");
                        }
                        catch (Exception e) { result.TrySetException(e); if (dialog.IsVisible) dialog.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    window.Close();
                    if (!shown) throw new Exception("missing close prompt");
                }
                window.ContentRendered += async (_, _) =>
                {
                    try
                    {
                        session.Enqueue([new Chart { Set = 1, Id = 12, Keys = 7 }],
                            new PackPlan("sayobot", settings.Destination, false, false, false));
                        await download.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        var job = session.Jobs.Single();
                        Attempt("取消");
                        check(!closed && window.WindowState == WindowState.Normal && job.State == "获取中", "cancel keeps window and transfer active");
                        Attempt("Esc");
                        check(!closed && window.WindowState == WindowState.Normal && job.State == "获取中", "Escape dismisses only the prompt");
                        Attempt("最小化");
                        check(!closed && window.WindowState == WindowState.Minimized, "close then minimize leaves main window open");
                        download.Finish.SetResult();
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        while (job.State == "获取中") await Task.Delay(20, timeout.Token);
                        check(job.State == "已保存" && File.Exists(job.Output), "download finishes while minimized");
                        Attempt("取消");
                        check(!closed && window.WindowState == WindowState.Minimized, "cancel while minimized preserves the taskbar state");
                        window.WindowState = WindowState.Normal;
                        session.Jobs.Add(new Job { Map = new Chart { Set = 2, Id = 21 }, State = "排队中" });
                        Attempt("退出软件");
                        var restored = new Session(store);
                        check(closed && restored.Jobs.Count == 2 && restored.Jobs[1].State == "已暂停",
                            "exit after restore closes and persists pending jobs for restart");
                        result.TrySetResult();
                    }
                    catch (Exception e) { result.TrySetException(e); }
                };
                app.Run(window);
            }
            catch (Exception e) { result.TrySetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Tree(child)) yield return item;
    }
}
