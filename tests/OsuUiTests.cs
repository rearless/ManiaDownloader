using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Mania;

static class OsuUiTests
{
    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Tree(child)) yield return x;
    }
    static bool Has(DependencyObject d, string title) => Tree(d).OfType<TextBlock>().Any(x => x.Text.Contains(title));
    static void Click(DependencyObject root, string text)
    {
        var b = Tree(root).OfType<Button>().First(x => Tree(x).OfType<TextBlock>().Any(t => t.Text == text));
        if (!b.IsEnabled) throw new Exception("Disabled button " + text);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    public static Task Run(Store store, Action<bool, string> check)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var server = new OsuTests.Server();
                using var http = new HttpClient(server);
                var account = new OsuAccount(store, http);
                var session = new Session(store) { Osu = account, Config = new Settings
                {
                    Source = "本地谱库", Covers = false, AutoScan = false, DataFolder = Path.Combine(store.Root, "empty"),
                    Destination = Path.Combine(store.Root, "sink")
                }};
                var window = new MainView(session, null)
                {
                    ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Width = 1310, Height = 864
                };
                void Capture(Window owner, string name)
                {
                    owner.UpdateLayout();
                    var el = (FrameworkElement)owner.Content;
                    var margin = el.Margin;
                    int w = (int)(el.ActualWidth + margin.Left + margin.Right), h = (int)(el.ActualHeight + margin.Top + margin.Bottom);
                    var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                    var surface = new DrawingVisual();
                    using (var dc = surface.RenderOpen())
                    {
                        dc.DrawRectangle(Ui.B(Ui.Bg), null, new Rect(0,0,w,h));
                        dc.DrawRectangle(new VisualBrush(el), null, new Rect(margin.Left,margin.Top,el.ActualWidth,el.ActualHeight));
                    }
                    bmp.Render(surface);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bmp));
                    using var output = File.Create(Path.Combine(store.Root, name + ".png"));
                    encoder.Save(output);
                }
                async Task Wait(Window owner, string text)
                {
                    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    while (!Has(owner, text)) await Task.Delay(50, stop.Token);
                    await Task.Delay(90);
                }
                async Task Dialog(string button, Func<Window,Task> test)
                {
                    async Task Inspect()
                    {
                        var modal = window.OwnedWindows.Cast<Window>().Single();
                        try { await test(modal); }
                        finally { if (modal.IsVisible) modal.Close(); }
                    }
                    var action = window.Dispatcher.InvokeAsync(Inspect, DispatcherPriority.ApplicationIdle);
                    if (button == "下载谱面")
                        Tree(window).OfType<Button>().First(b => (string?)b.ToolTip == button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else Click(window, button);
                    await await action;
                }
                window.ContentRendered += async (_, _) =>
                {
                    try
                    {
                        Click(window, "osu! 账号");
                        await Wait(window, "用官网成绩安排练习");
                        Capture(window, "osu-start");
                        await Dialog("连接 osu! 账号", async d =>
                        {
                            Capture(d, "oauth");
                            Click(d, "在浏览器中授权");
                            await Wait(d, "请填写官网生成");
                            check(Tree(d).OfType<TextBox>().Any(t => t.Text == OsuCallback.Redirect && t.IsReadOnly) &&
                                Tree(d).OfType<PasswordBox>().Count() == 1, "login setup displays callback and guards empty secret");
                        });
                        await OsuTests.SignIn(account);
                        Click(window, "osu! 账号");
                        await Wait(window, "Daybreak");
                        Capture(window, "osu-profile");
                        check(Has(window,"DemoPlayer") && Has(window, "Blue Horizon"), "official profile and best plays rendered");
                        await Dialog("下载谱面", d =>
                        {
                            check(Has(d, "Daybreak") && Tree(d).OfType<ComboBox>().Any(b => b.Items.Count == 7),
                                "official score links to existing seven-source dialog");
                            return Task.CompletedTask;
                        });
                        Click(window, "低于 95%");
                        check(Has(window, "Daybreak") && !Has(window, "Afterglow"), "review applies strict accuracy cutoff");
                        await Dialog("详情", async d =>
                        {
                            Click(d, "我的成绩");
                            await Wait(d, "98.50%");
                            check(Has(d,"225 pp"), "map detail personal score displayed");
                        });
                        Click(window, "练习建议");
                        await Wait(window, "4.10");
                        Click(window, "官网推荐");
                        await Wait(window, "Practice Song");
                        check(Has(window, "已到末页"), "official practice results use key-specific range and stop without a cursor");
                        Capture(window, "osu-practice");
                        check(Has(window, "7K") && Has(window, "4K"), "practice view separates key counts");
                        Click(window, "官网搜谱");
                        await Wait(window, "Daybreak");
                        await Dialog("筛选无成绩谱面", async d =>
                        {
                            await Wait(d, "Daybreak");
                            check(Has(d,"已核对 1 / 1"), "official search and confirmed empty scores");
                        });
                        Click(window, "osu! 账号");
                        await Wait(window, "DemoPlayer");
                        await Dialog("断开连接", d => { Click(d, "断开连接"); return Task.CompletedTask; });
                        await Wait(window, "用官网成绩安排练习");
                        check(!account.Connected && server.Revocations == 1, "disconnect during load cancels requests and clears profile");
                        done.TrySetResult();
                    }
                    catch (Exception e) { done.TrySetException(e); }
                    finally { app.Shutdown(); }
                };
                app.Run(window);
            }
            catch (Exception e) { done.TrySetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
