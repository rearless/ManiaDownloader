using Mania;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

static class CloseTests
{
    [StructLayout(LayoutKind.Sequential)]
    struct IconIdentifier
    {
        public int Size;
        public nint Window;
        public int Id;
        public Guid Guid;
    }
    [DllImport("shell32.dll")]
    static extern int Shell_NotifyIconGetRect(ref IconIdentifier icon, out System.Drawing.Rectangle rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint SendMessage(nint hwnd, int message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int RegisterWindowMessage(string name);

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
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var download = new Download();
                using var http = new HttpClient(download);
                var settings = new Settings { Source = "本地谱库", AutoScan = false, Covers = false,
                    DataFolder = Path.Combine(store.Root, "empty"), Destination = Path.Combine(store.Root, "saved") };
                var session = new Session(store, _ => throw new Exception("unexpected launch"))
                    { Config = settings, PackDownloads = new PackClient(http, TimeSpan.Zero) };
                var window = new MainView(session, null) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                using var restore = new EventWaitHandle(false, EventResetMode.AutoReset);
                window.EnableTray(restore);
                var icon = new IconIdentifier { Size = Marshal.SizeOf<IconIdentifier>(), Id = 1 };
                bool Registered() => Shell_NotifyIconGetRect(ref icon, out _) >= 0;
                void TrayEvent(int message) => SendMessage(icon.Window, MainView.TrayMessage, icon.Id, message);
                async Task Choose(string label)
                {
                    TrayEvent(0x0205);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var menu = window.TrayMenu ?? throw new Exception("missing tray menu");
                    var item = menu.Items.OfType<MenuItem>().Single(i => (string)i.Header == label);
                    if (!menu.IsOpen || !item.IsEnabled) throw new Exception("disabled tray action " + label);
                    if (label == "全部暂停") Capture(menu, "tray");
                    ((IInvokeProvider)new MenuItemAutomationPeer(item)).Invoke();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (menu.IsOpen) throw new Exception("tray menu stayed open");
                }
                void Capture(FrameworkElement element, string name)
                {
                    var image = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    image.Render(element);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image));
                    using var file = File.Create(Path.Combine(store.Root, name + ".png"));
                    png.Save(file);
                }
                bool closed = false;
                window.Closed += (_, _) => closed = true;
                void Attempt(MainView owner, string choice)
                {
                    bool shown = false;
                    owner.Dispatcher.InvokeAsync(() =>
                    {
                        var dialog = owner.OwnedWindows.OfType<Window>().Single();
                        shown = true;
                        try
                        {
                            Button Find(string label) => Tree(dialog).OfType<Button>()
                                .Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == label));
                            if (choice == "Esc")
                            {
                                Capture((FrameworkElement)dialog.Content, "close");
                                var hide = Find("最小化到托盘");
                                var exit = Find("退出软件");
                                var tint = (Border)exit.Template.FindName("hover", exit);
                                check(tint.TranslatePoint(default, exit) == default && tint.RenderSize == exit.RenderSize,
                                    "exit hover and pressed states cover the entire button");
                                check(hide.IsDefault && hide.TranslatePoint(new Point(hide.ActualWidth, 0), exit).X < 0,
                                    "minimize stays the default to the left of exit");
                                dialog.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, Key.Escape)
                                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                            }
                            else
                            {
                                Find(choice).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            }
                            if (dialog.IsVisible) throw new Exception("prompt did not close");
                        }
                        catch (Exception e) { result.TrySetException(e); if (dialog.IsVisible) dialog.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    owner.Close();
                    if (!shown) throw new Exception("missing close prompt");
                }
                window.ContentRendered += RunSteps;
                async void RunSteps(object? sender, EventArgs args)
                {
                    window.ContentRendered -= RunSteps;
                    try
                    {
                        icon.Window = new WindowInteropHelper(window).Handle;
                        check(Registered(), "Windows has registered the notification icon on startup");
                        session.Enqueue([new Chart { Set = 1, Id = 12, Keys = 7 }],
                            new PackPlan("sayobot", settings.Destination, false, false, false));
                        await download.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        var job = session.Jobs.Single();
                        Attempt(window, "取消");
                        check(!closed && window.WindowState == WindowState.Normal && job.State == "获取中", "cancel keeps window and transfer active");
                        Attempt(window, "Esc");
                        check(!closed && window.WindowState == WindowState.Normal && job.State == "获取中", "Escape dismisses only the prompt");
                        Attempt(window, "最小化到托盘");
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        check(!closed && !window.IsVisible && Registered() && job.State == "获取中",
                            "close then minimize hides only the window and keeps the download active");
                        restore.Set();
                        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
                            while (!window.IsVisible) await Task.Delay(10, limit.Token);
                        check(window.WindowState == WindowState.Normal && job.State == "获取中",
                            "relaunch restores the existing window without interrupting downloads");
                        window.WindowState = WindowState.Minimized;
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        await Choose("全部暂停");
                        check(!window.IsVisible && job.State == "已暂停", "pause all from the tray");
                        await Choose("全部继续");
                        download.Finish.SetResult();
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        while (job.State is "获取中" or "排队中") await Task.Delay(20, timeout.Token);
                        check(!window.IsVisible && job.State == "已保存" && File.Exists(job.Output), "resumed download finishes while hidden");
                        TrayEvent(0x0203);
                        check(window.IsVisible && window.WindowState == WindowState.Normal, "double-click restores the window");
                        window.WindowState = WindowState.Maximized;
                        window.WindowState = WindowState.Minimized;
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        check(!window.IsVisible && Registered(), "ordinary minimize hides to tray");
                        window.RemoveTrayIcon();
                        check(!Registered(), "test icon removed before simulating an Explorer restart");
                        SendMessage(icon.Window, RegisterWindowMessage("TaskbarCreated"), 0, 0);
                        check(!window.IsVisible && Registered(), "taskbar recreation restores the hidden window's icon");
                        await Choose("显示主界面");
                        check(window.IsVisible && window.WindowState == WindowState.Maximized, "tray menu restores maximized state");
                        session.Config.OnClose = CloseAction.MinimizeToTray;
                        window.Close();
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        check(!closed && !window.IsVisible, "close preference hides to tray without asking");
                        session.Jobs.Add(new Job { Map = new Chart { Set = 2, Id = 21 }, State = "排队中" });
                        await Choose("退出软件");
                        var restored = new Session(store);
                        check(closed && !Registered() && restored.Jobs.Count == 2 && restored.Jobs[1].State == "已暂停",
                            "tray exit overrides minimize preference, removes icon and persists pending jobs");
                        restored.Config = settings with { OnClose = CloseAction.Exit };
                        var other = new MainView(restored, null) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                        other.Show();
                        other.Close();
                        check(!app.Windows.Cast<Window>().Contains(other), "exit preference closes without asking");
                        restored.Config.OnClose = CloseAction.Ask;
                        var prompt = new MainView(restored, null) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                        prompt.Show();
                        Attempt(prompt, "退出软件");
                        check(!app.Windows.Cast<Window>().Contains(prompt), "exit button closes the window without a tray icon");
                        result.TrySetResult();
                    }
                    catch (Exception e) { result.TrySetException(e); }
                    finally { app.Shutdown(); }
                }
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
