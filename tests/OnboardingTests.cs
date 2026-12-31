using Mania;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

static class OnboardingTests
{
    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Tree(child)) yield return item;
    }
    static bool Has(DependencyObject root, string label) => Tree(root).OfType<TextBlock>().Any(t => t.Text == label);
    static void Click(DependencyObject parent, string label)
    {
        var button = Tree(parent).OfType<Button>().FirstOrDefault(b => Has(b, label) && b.IsEnabled && b.IsVisible)
            ?? throw new Exception("Missing enabled button " + label);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void Press(Window window, Key key) => window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
        PresentationSource.FromVisual(window)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    public static Task Run(Store store, Action<bool, string> check)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var config = new Settings
                {
                    Source = "本地谱库", Covers = false, AutoScan = false, DataFolder = Path.Combine(store.Root, "empty"),
                    Destination = Path.Combine(store.Root, "out")
                };
                MainView Create(Session model) => new(model, null)
                {
                    ShowInTaskbar = false, ShowActivated = false, Opacity = 0, Width = 1320, Height = 850
                };
                var session = new Session(store) { Config = config };
                string[] songs = ["Daybreak", "Blue Horizon", "Afterglow", "Paper Planes", "First Snow", "Starlight"];
                for (int i = 0; i < songs.Length; i++)
                {
                    var map = new Chart { Id = i + 1, Set = i + 1, Title = songs[i], Artist = "Example", Mapper = "Demo",
                        Diff = i % 2 == 0 ? "Hard" : "Insane", Keys = 7, Stars = 3.21 + i * .27, Bpm = 130 + i * 8,
                        Seconds = 125 + i * 9, Tags = [Chart.Quick(7)[i]], Status = "Ranked" };
                    session.Index.Maps.Add(map);
                    session.Index.MarkSaved(map);
                }
                var window = Create(session);
                PageGuide? Guide() => Tree(window).OfType<PageGuide>().SingleOrDefault();
                Onboarding Saved() => store.Read("onboarding", new Onboarding());
                async Task Layout()
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();
                }
                async Task Capture(string name)
                {
                    await Task.Delay(210);
                    window.UpdateLayout();
                    var surface = (FrameworkElement)window.Content;
                    var bounds = surface.LayoutTransform.TransformBounds(new Rect(surface.RenderSize));
                    var image = new RenderTargetBitmap((int)bounds.Width, (int)bounds.Height, 96, 96, PixelFormats.Pbgra32);
                    image.Render(surface);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image));
                    using var file = File.Create(Path.Combine(store.Root, name + ".png"));
                    png.Save(file);
                }
                async Task CloseWorkspace()
                {
                    var close = window.Dispatcher.InvokeAsync(() =>
                        Click(window.OwnedWindows.Cast<Window>().Single(), "退出软件"), DispatcherPriority.ApplicationIdle);
                    window.Close();
                    await close;
                }
                async Task Tour(string page, int count)
                {
                    await Layout();
                    var guide = Guide() ?? throw new Exception("Missing tour " + page);
                    for (int i = 1; i <= count; i++)
                    {
                        await Layout();
                        if (page == "谱面搜索" || page == "谱面筛选" || page == "软件设置" || page == "回放录制")
                            await Capture(page + i);
                        var area = guide.Highlight;
                        var card = guide.Children.OfType<Border>().Single();
                        var rect = card.TransformToVisual(guide).TransformBounds(new Rect(card.RenderSize));
                        check(Has(guide, page) && Has(guide, $"{i} / {count}") && !area.IsEmpty &&
                              area.Height > 15 && area.Width > 15 && !area.IntersectsWith(rect) &&
                              new Rect(guide.RenderSize).Contains(rect), $"{page} step {i} highlights visible controls beside the guide");
                        Click(guide, i == count ? "完成" : "下一步");
                    }
                    check(Guide() == null, page + " returns to the page");
                }
                async Task CheckAccuracy()
                {
                    Click(window, "ACC 换算");
                    await Tour("ACC 换算", 2);
                    var accuracy = Tree(window).OfType<AccuracyView>().Single();
                    TextBox Field(string name) => Tree(accuracy).OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == name);
                    var copy = Tree(accuracy).OfType<Button>().Single(b => Has(b, "复制 stable ACC"));
                    var percent = Field("lazer ACC");
                    percent.Text = "101%";
                    check(!copy.IsEnabled && Has(accuracy, "请输入 0 到 100 之间的百分比"), "an invalid percentage and empty counts have no result");
                    percent.Text = "98.23％";
                    string[] grades = ["MAX", "300", "200", "100", "50", "MISS"];
                    int[] counts = [1200, 250, 38, 7, 2, 3];
                    for (int i = 0; i < grades.Length; i++) Field(grades[i] + " 次数").Text = counts[i].ToString();
                    await Capture("accuracy-small");
                    check(Has(accuracy, "98.23% – 99.87%") && Has(accuracy, "98.23%") && Has(accuracy, "98.53%") &&
                        Has(accuracy, "+0.30") && copy.IsEnabled, "lazer estimate and exact conversion use all six grades");
                    Click(window, "下载队列");
                    await Layout();
                    Click(window, "ACC 换算");
                    window.Width = 1320;
                    window.Height = 850;
                    await Capture("accuracy");
                    check(Guide() == null && Has(window, "98.53%"), "returning to the converter retains the previous inputs");
                    Field("MISS 次数").Text = "-1";
                    check(!copy.IsEnabled && !Has(accuracy, "98.53%"), "invalid counts cannot leave a stale result");
                    accuracy.LoadReplay(ReplayTests.Replay(store.Root, "accuracy", lazer: true));
                    check(Has(accuracy, "89.67%") && Has(accuracy, "90.00%") && copy.IsEnabled,
                        "a lazer replay fills the judgement fields without a beatmap");
                    var truncated = Path.Combine(store.Root, "truncated.osr");
                    File.WriteAllBytes(truncated, [3]);
                    accuracy.LoadReplay(truncated);
                    check(Has(accuracy, "90.00%") && copy.IsEnabled, "a truncated replay preserves the previous valid result");
                    Click(accuracy, "清空判定");
                    check(!copy.IsEnabled && !Has(accuracy, "90.00%"), "clearing counts resets the exact result");
                    Field("300 次数").Text = "61";
                    check(Has(accuracy, "100.00%") && Has(accuracy, "98.36%"), "blank grades count as zero");
                    window.Width = 780;
                    window.Height = 510;
                }
                window.ContentRendered += RunSteps;
                async void RunSteps(object? sender, EventArgs args)
                {
                    window.ContentRendered -= RunSteps;
                    try
                    {
                        await Capture("welcome");
                        check(Has(window, "连接 osu! 账号") && !Has(window, "谱面搜索") && session.ActiveSource == "",
                            "first launch waits before showing the workspace or searching");
                        var cancel = window.Dispatcher.InvokeAsync(() =>
                            Click(window.OwnedWindows.Cast<Window>().Single(), "取消"), DispatcherPriority.ApplicationIdle);
                        Click(window, "连接 osu! 账号");
                        await cancel;
                        check(Has(window, "暂时跳过") && !Saved().Entered && session.ActiveSource == "", "cancel returns to welcome");
                        Click(window, "暂时跳过");
                        await Layout();
                        check(session.ActiveSource == "" && Saved().Entered && !session.Osu.Connected && Guide() == null &&
                            Has(window, "谱面筛选") && !Has(window, "Daybreak") && !Has(window, "数据源") &&
                            Tree(window).OfType<TextBox>().Count() == 1, "guest lands on the single official search field without loading charts");
                        await Capture("search");
                        Press(window, Key.F1);
                        await Tour("谱面搜索", 1);
                        Click(window, "谱面筛选");
                        await Layout();
                        Press(window, Key.A);
                        check(session.Selected.Count == 0 && !((Grid)window.Content).Children[0].IsHitTestVisible,
                            "page interaction is blocked during the tour");
                        Click(Guide()!, "下一步");
                        Click(Guide()!, "上一步");
                        await Tour("谱面筛选", 4);
                        check(session.ActiveSource == "本地谱库" && session.Results.Count == songs.Length && ((Grid)window.Content).Children[0].IsHitTestVisible,
                            "results finished loading behind the guide and remain interactive");
                        Click(window, "谱面筛选");
                        await Layout();
                        check(Guide() == null, "completed module stays quiet");
                        await Capture("filters");
                        var deck = Tree(window).OfType<Border>().Single(b => b.Name == "PreviewDeck");
                        void QuickFilters() => Tree(window).OfType<Button>().Single(b => b.Name == "QuickFilters")
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        TextBox StarMin() => Tree(window).OfType<TextBox>().Single(b => Equals(b.ToolTip, "最低星数"));
                        QuickFilters();
                        await Layout();
                        StarMin().Text = "3.5";
                        await Capture("filters-quick");
                        QuickFilters();
                        await Layout();
                        check(!Has(window, "排除已有") && Has(window, "星数 / 键型  •"), "collapsed quick filters indicate a pending range");
                        QuickFilters();
                        await Layout();
                        check(StarMin().Text == "3.5" && Has(window, "排除已有"), "quick filter edits survive expanding and collapsing");
                        StarMin().Clear();
                        QuickFilters();
                        window.Width = 780;
                        window.Height = 510;
                        await Layout();
                        await Capture("filters-small");
                        check(!deck.IsVisible && Has(window, "Daybreak"), "compact window keeps the song table and hides the preview panel");
                        window.Width = 1320;
                        window.Height = 850;
                        await Layout();
                        check(deck.IsVisible && Has(deck, "Daybreak"), "widening the window restores the focused preview");
                        var secondary = Tree(window).OfType<StackPanel>().Single(b => b.Name == "SecondaryNavigation");
                        check(!secondary.IsVisible, "secondary links are initially collapsed");
                        Click(window, "更多功能");
                        await Capture("expanded");
                        check(secondary.IsVisible && Has(secondary, "本地谱库"), "expanding the navigation reveals the library");
                        Click(window, "更多功能");
                        await Layout();
                        Press(window, Key.F1);
                        await Layout();
                        Press(window, Key.Right);
                        check(Has(Guide()!, "2 / 4"), "F1 reopens the current guide and arrows move steps");
                        Press(window, Key.Escape);
                        Click(window, "下载队列");
                        await Layout();
                        await session.Scan();
                        await Tour("下载队列", 3);
                        window.Width = 780;
                        window.Height = 510;
                        Click(window, "更多功能");
                        await Layout();
                        check(Tree(window).OfType<Button>().Any(b => b.IsVisible && Has(b, "本地谱库")), "secondary navigation expands at minimum size");
                        await CheckAccuracy();
                        foreach (var (page, count) in new[] { ("本地谱库",3), ("我的收藏",3), ("历史记录",2),
                            ("筛选预设",2), ("我的数据",2), ("osu! 账号",2), ("好友聊天",1), ("PP 图推荐",3), ("回放录制",3), ("软件设置",3) })
                        {
                            Click(window, page);
                            await Tour(page, count);
                        }
                        check(Saved().Seen.Count == 14, "all sidebar modules remembered separately");
                        Press(window, Key.F1);
                        await Layout();
                        Press(window, Key.Escape);
                        check(Tree(window).OfType<SettingsPanel>().Single().IsEnabled && Guide() == null,
                            "Escape dismisses only the guide in settings");
                        Press(window, Key.Escape);
                        Click(window, "页面引导");
                        await Layout();
                        Tree(Guide()!).OfType<CheckBox>().Single().IsChecked = false;
                        Click(Guide()!, "跳过此页");
                        await CloseWorkspace();
                        window = Create(new Session(store) { Config = config });
                        window.Show();
                        await Layout();
                        check(Has(window, "谱面搜索") && Guide() == null && !Saved().Automatic, "guest and guide preferences survive restart");
                        await CloseWorkspace();

                        var fresh = new Store(Path.Combine(store.Root, "account"));
                        using var http = new HttpClient(new OsuTests.Server());
                        var account = new OsuAccount(fresh, http);
                        var light = config with { Appearance = new Appearance { LightMode = true } };
                        window = Create(new Session(fresh) { Config = light, Osu = account });
                        window.Show();
                        await Capture("welcome-light");
                        window.Close();
                        check(!fresh.Read("onboarding", new Onboarding()).Entered, "closing the welcome page is not a skip");
                        window = Create(new Session(fresh) { Config = light, Osu = account });
                        window.Show();
                        await Layout();
                        async Task Authorize()
                        {
                            var dialog = window.OwnedWindows.Cast<Window>().Single();
                            try { await OsuTests.SignIn(account); dialog.DialogResult = true; }
                            finally { if (dialog.IsVisible) dialog.Close(); }
                        }
                        var login = window.Dispatcher.InvokeAsync(Authorize, DispatcherPriority.ApplicationIdle);
                        Click(window, "连接 osu! 账号");
                        await await login;
                        await Layout();
                        check(account.Connected && Has(window, "谱面搜索") && Guide() == null &&
                            Has(window, "歌名、曲师、谱师、SID 或谱面链接") && !Has(window, "没有匹配的谱面"),
                            "successful connection enters the empty official search page");
                        await Capture("search-light");
                        Click(window, "更多功能");
                        await Layout();
                        Click(window, "osu! 账号");
                        await Tour("osu! 账号", 2);
                        Click(window, "ACC 换算");
                        await Tour("ACC 换算", 2);
                        await Capture("accuracy-light");
                        await CloseWorkspace();
                        window = Create(new Session(fresh) { Config = light });
                        window.Show();
                        await Layout();
                        check(Guide() == null && Has(window, "谱面搜索"), "restarting opens the search field without an automatic guide");
                        Press(window, Key.F1);
                        await Layout();
                        Tree(Guide()!).OfType<CheckBox>().Single().IsChecked = false;
                        Press(window, Key.Escape);
                        Click(window, "下载队列");
                        await Layout();
                        check(Guide() == null, "turning off assistance also applies to unseen pages");
                        Press(window, Key.F1);
                        await Layout();
                        Tree(Guide()!).OfType<CheckBox>().Single().IsChecked = true;
                        Press(window, Key.Escape);
                        Click(window, "更多功能");
                        await Layout();
                        Click(window, "历史记录");
                        await Layout();
                        check(Guide() != null, "assistance can be enabled again from any module");
                        await CloseWorkspace();
                        fresh.Save("onboarding", new Onboarding());
                        window = Create(new Session(fresh) { Config = light });
                        window.Show();
                        await Layout();
                        check(Has(window, "谱面搜索") && !Has(window, "暂时跳过"), "existing login bypasses first-run linking");
                        await CloseWorkspace();
                        done.TrySetResult();
                    }
                    catch (Exception e) { done.TrySetException(e); }
                    finally { app.Shutdown(); }
                }
                app.Run(window);
            }
            catch (Exception e) { done.TrySetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
