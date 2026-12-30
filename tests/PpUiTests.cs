using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Mania;

static class PpUiTests
{
    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Tree(child)) yield return item;
    }

    public static Task Run(Store store, Action<bool,string> check)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var server = new PpTests.Server();
                var local = new LocalPpTests.Data();
                using var official = new HttpClient(new OsuTests.Server { Fixture = local.Reply });
                using var http = new HttpClient(server);
                var session = new Session(store, _ => throw new Exception("unexpected launch"))
                {
                    Alpha = new AlphaOsu(http), PackDownloads = new PackClient(http, TimeSpan.Zero),
                    Index = local.Library(), Osu = new(store, official), PpCheckInterval = TimeSpan.FromMilliseconds(900),
                    Config = new Settings { DataFolder = Path.Combine(store.Root, "lazer"), Source = "本地谱库", PreferredKeys = 7,
                        AutoScan = false, Covers = false, Destination = Path.Combine(store.Root, "sink") }
                };
                Directory.CreateDirectory(session.Config.DataFolder);
                File.WriteAllText(Path.Combine(session.Config.DataFolder, "game.ini"), "Username = DemoPlayer");
                session.Index.MarkSaved(new Chart { Id = 1502, Set = 702, Keys = 7 });
                var window = new MainView(session, null)
                {
                    ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Width = 1340, Height = 872
                };
                var shell = (Grid)window.Content;
                bool Has(DependencyObject root, string text) => Tree(root).OfType<TextBlock>().Any(t => t.Text.Contains(text));
                Button ButtonFor(string text) => Tree(window).OfType<Button>().First(b =>
                    AutomationProperties.GetName(b) == text || Tree(b).OfType<TextBlock>().Any(t => t.Text == text));
                TextBox Field(string text) => Tree(window).OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == text);
                void Click(string text)
                {
                    var button = ButtonFor(text);
                    if (!button.IsEnabled) throw new Exception("Disabled " + text);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                async Task Wait(string text)
                {
                    for (int i = 0; i < 80; i++)
                    {
                        if (Has(window, text)) return;
                        await Task.Delay(40);
                    }
                    throw new Exception("Missing " + text + " in " + string.Join(" | ",
                        Tree(shell).OfType<TextBlock>().Take(48).Select(x => x.Text)));
                }
                async Task Capture(string name)
                {
                    await Task.Delay(260);
                    window.UpdateLayout();
                    var size = shell.LayoutTransform.TransformBounds(new Rect(shell.RenderSize));
                    var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(shell);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(store.Root, name + ".png"));
                    png.Save(stream);
                }
                void Modal(string button, Action<Window> inspect)
                {
                    var task = window.Dispatcher.InvokeAsync(() =>
                    {
                        var dialog = window.OwnedWindows.Cast<Window>().Single();
                        try { inspect(dialog); }
                        finally { if (dialog.IsVisible) dialog.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Click(button);
                    task.Task.GetAwaiter().GetResult();
                }
                window.ContentRendered += async (_, _) =>
                {
                    try
                    {
                        Click("更多功能");
                        Click("PP 图推荐");
                        check(Field("osu! 玩家名").IsReadOnly && Has(shell, "连接账号并查找") && !Has(shell, "查找 PP 图") && local.Reads == 0,
                            "local PP opens without network or credentials");
                        Click("我的收藏");
                        await OsuTests.SignIn(session.Osu);
                        Click("PP 图推荐");
                        Click("查找 PP 图");
                        await Wait("Skyline");
                        check(Has(shell, "擅长 Jack") && Has(shell, "官网 7K 2000.00") &&
                            Has(shell, "回测 9 张") && server.Logins == 0,
                            "personal 7K profile and predictions without AlphaOSU");
                        Click("下一页");
                        check(Field("页码").Text == "2" && local.Searches == 1, "local page switch without network");
                        Click("上一页");
                        local.Revision++;
                        await Wait("成绩有变化");
                        check(Has(shell, "较上次 +3.00") && local.Searches == 1, "auto refresh on recent-only score and official variant pp");
                        var auto = Tree(window).OfType<CheckBox>().Single(x => Has(x, "每分钟检查"));
                        auto.IsChecked = false;
                        auto.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                        await Capture("local-pp");
                        window.Width = 780;
                        window.Height = 510;
                        await Capture("local-pp-small");
                        var update = ButtonFor("查找 PP 图");
                        check(!Has(shell, "更新成绩") && update.TranslatePoint(new Point(update.ActualWidth, 0), shell).X <= shell.ActualWidth &&
                            ButtonFor("下载谱面").ActualHeight > 0, "compact local PP header and results fit");
                        window.Width = 1340;
                        window.Height = 872;
                        Click("查找 PP 图");
                        await Wait("成绩无变化");
                        check(local.Reads == 3 && local.Searches == 1, "manual refresh reuses catalog");
                        Click("AlphaOSU");
                        check(Field("osu! 玩家名").Text == "DemoPlayer" && server.Logins == 0, "PP page offers local name without sending it");
                        Click("查找 PP 图");
                        await Wait("Night Flight");
                        check(Has(shell, "374.98") && Has(shell, "+8.40 pp") && Has(shell, "数据少") && Has(shell, "7K · DT") &&
                            Has(shell, "已有") && Has(shell, "97.84%"), "PP page displays predicted values, mods, availability and confidence");
                        server.NewPp = 343.77;
                        Click("同步 osu! 数据");
                        await Wait("343.77");
                        check(server.Syncs == 1 && server.Query.Contains("keyCount=7") && Has(shell, "已重新读取推荐"),
                            "manual sync updates 7K scores and keeps filter");
                        await Capture("pp");
                        Click("同步 osu! 数据");
                        await Wait("首页推荐和分数未变化");
                        check(Has(shell, "343.77"), "sync identifies unchanged recommendations");
                        server.SyncResponse = """{"success":false,"code":10513}""";
                        Click("同步 osu! 数据");
                        await Wait("同步过于频繁");
                        check(Has(shell, "仍显示上次") && Has(shell, "343.77"), "sync failure labels retained results");
                        Click("加入收藏");
                        check(session.Favorites.Single().Id == 1500 && Tree(shell).OfType<Button>()
                            .Count(b => AutomationProperties.GetName(b) == "取消收藏") == 2, "PP mods share favorites");
                        Modal("谱面详情", dialog => check(Has(dialog, "1500") && Has(dialog, "700") &&
                            Has(dialog, "AlphaOSU"), "PP detail opens the correct difficulty"));
                        Click("全选本页");
                        check(Has(shell, "已选 19 张难度"), "PP selection deduplicates mods");
                        Modal("下载所选", dialog => check(Has(dialog, "19 个谱面集") &&
                            Tree(dialog).OfType<ComboBox>().Any(c => c.Items.Count == 7), "PP batch opens seven-source download"));
                        Modal("下载谱面", dialog => check(Has(dialog, "Night Flight") && Has(dialog, "1 个谱面集"),
                            "PP single download matches set"));
                        var hide = Tree(window).OfType<CheckBox>().Single(x => Has(x, "隐藏本地已有"));
                        hide.IsChecked = true;
                        hide.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                        check(Has(shell, "已选 18 张难度") && session.Jobs.Count == 0, "PP local filter removes hidden selections and cancel is inert");
                        window.Width = 780;
                        window.Height = 510;
                        Ui.ApplyAppearance(window, new Appearance(true, "#5849BB", true));
                        await Capture("pp-small");
                        var button = ButtonFor("下载谱面");
                        check(button.TranslatePoint(new Point(button.ActualWidth, 0), shell).X <= shell.ActualWidth &&
                            Field("曲名或难度").TranslatePoint(new Point(Field("曲名或难度").ActualWidth, 0), shell).X <=
                                ButtonFor("查找 PP 图").TranslatePoint(new Point(), shell).X, "PP compact controls fit window");
                        Click("下一页");
                        await Wait("Epilogue");
                        check(!ButtonFor("下一页").IsEnabled && Has(shell, "已选 0 张难度") && server.Logins == 4 && server.Syncs == 3,
                            "PP next page clears selection and stops at end");
                        Click("我的收藏");
                        Click("PP 图推荐");
                        check(Has(shell, "Epilogue") && server.Searches == 4, "PP page survives navigation without new requests");
                        Click("4K");
                        Click("查找 PP 图");
                        await Wait("4K · NM");
                        check(server.Query.Contains("keyCount=4") && Has(shell, "本页显示 20 条"), "PP 4K query keeps 7K ownership separate");
                        Field("osu! 玩家名").Text = "Missing";
                        Click("查找 PP 图");
                        await Wait("找不到该玩家");
                        check(Has(shell, "仍显示上次") && Has(shell, "DemoPlayer"), "PP query failure identifies previous results");
                        Field("osu! 玩家名").Text = "DemoPlayer";
                        server.Hold = true;
                        Click("查找 PP 图");
                        await Wait("停止查询");
                        Click("谱面搜索");
                        await Task.Delay(150);
                        Click("PP 图推荐");
                        check(server.Cancelled && Has(shell, "Night Flight") && ButtonFor("查找 PP 图").IsEnabled,
                            "PP navigation cancels pending request safely");
                        Directory.CreateDirectory(session.Config.Destination);
                        var path = Path.Combine(session.Config.Destination, "700.osz");
                        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
                        {
                            using var file = new StreamWriter(zip.CreateEntry("demo.osu").Open());
                            file.WriteLine("""
                                osu file format v14
                                [General]
                                Mode:3
                                [Metadata]
                                BeatmapID:1700
                                BeatmapSetID:700
                                Title:Night Flight
                                [Difficulty]
                                CircleSize:4
                                [HitObjects]
                                50,192,100,1,0,0:0:0:0:
                                90,192,500,1,0,0:0:0:0:
                                """);
                        }
                        Modal("下载谱面", dialog => Tree(dialog).OfType<Button>().Single(b => Has(b, "确认下载"))
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                        for (int i = 0; i < 80 && !session.Jobs.Any(j => j.State == "已保存"); i++)
                            await Task.Delay(40);
                        check(session.Jobs.Single() is { Map.Id: 1700, Map.Set: 700, State: "已保存" } job &&
                            job.Output == path && session.Sent.Count == 0, "PP selection queues and verifies a local synthetic archive without importing");
                        Click("PP 图推荐");
                        Click("重置筛选");
                        check(!Has(shell, "Night Flight") && Field("最低通过率").Text == "20" && session.Jobs.Count == 1,
                            "PP reset restores default ranges and preserves queue");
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
