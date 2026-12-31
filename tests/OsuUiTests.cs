using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Mania;

static class OsuUiTests
{
    sealed class EmptyFirstPage : ICatalog
    {
        public readonly TaskCompletionSource<Batch> Response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<Batch> Page(Filter filter, int page, CancellationToken token) => Response.Task.WaitAsync(token);
    }
    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Tree(child)) yield return x;
    }
    static bool Has(DependencyObject d, string title) => Tree(d).OfType<TextBlock>().Any(x =>
        x.Text.Contains(title) || (x.Text.Length == 0 && x.Inlines.OfType<System.Windows.Documents.Run>().Any(r => r.Text.Contains(title))));
    static void Click(DependencyObject root, string text)
    {
        var b = Tree(root).OfType<Button>().First(x => Tree(x).OfType<TextBlock>().Any(t => t.Text == text));
        if (!b.IsEnabled) throw new Exception("Disabled button " + text);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    // Local PNGs exercise the same decoder as the avatar service without requesting real players.
    static byte[] AvatarPng(int id)
    {
        var art = new DrawingVisual();
        using (var pen = art.RenderOpen())
        {
            var sky = Color.FromRgb((byte)(id * 61), (byte)(id * 83), (byte)(id * 37));
            pen.DrawRectangle(new LinearGradientBrush(sky, Colors.MidnightBlue, 80), null, new Rect(0, 0, 96, 96));
            pen.DrawEllipse(Brushes.LemonChiffon, null, new Point(28 + id * 17 % 40, 27 + id * 9 % 18), 15, 15);
            pen.DrawEllipse(new SolidColorBrush(sky), null, new Point(14, 104), 72, 51);
            pen.DrawEllipse(Brushes.MidnightBlue, null, new Point(82, 103), 70, 44);
        }
        var bitmap = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(art);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var data = new MemoryStream();
        encoder.Save(data);
        return data.ToArray();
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
                var avatarRequests = new List<int>();
                var window = new MainView(session, null)
                {
                    FetchAvatar = async (id, ct) =>
                    {
                        avatarRequests.Add(id);
                        await Task.Delay(15, ct);
                        if (id == 115) throw new IOException("Avatar unavailable");
                        return AvatarPng(id);
                    },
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
                async Task Wait(Window owner, string text, int seconds = 5)
                {
                    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
                    while (!Has(owner, text))
                    {
                        if (stop.IsCancellationRequested)
                        {
                            Capture(owner, "oauth-timeout");
                            throw new TimeoutException("Missing " + text);
                        }
                        await Task.Delay(50);
                    }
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
                        var guest = Tree(window).OfType<TextBox>().Single();
                        guest.Text = "   ";
                        Click(window, "搜索");
                        check(window.OwnedWindows.Count == 0 && session.ActiveSource == "" && !Has(window, "高级筛选"),
                            "blank search neither prompts for login nor opens another source");
                        guest.Text = "Daybreak";
                        await Dialog("搜索", d =>
                        {
                            check(Has(d, "连接 osu! 账号"), "guest is prompted only on explicit search");
                            Click(d, "取消");
                            return Task.CompletedTask;
                        });
                        check(guest.Text == "Daybreak" && !Has(window, "没有匹配") && session.ActiveSource == "",
                            "cancelled login keeps the query and never falls back to another source");
                        Click(window, "更多功能");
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
                        var self = Tree(window).OfType<Button>().Single(b => Has(b, "查看自己"));
                        var playerName = Tree(window).OfType<TextBox>().Single(t => t.ToolTip is string tip && tip.Contains("留空查询自己"));
                        check(!self.IsEnabled, "already viewing own profile");
                        playerName.Text = "Test";
                        check(self.IsEnabled, "own profile action available after entering another player");
                        playerName.Clear();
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
                        string previous = server.SearchQuery;
                        Click(window, "官网搜谱");
                        await Wait(window, "歌名、曲师、谱师、SID 或谱面链接");
                        var wall = Tree(window).OfType<Grid>().Single(g => g.Name == "SearchCoverWall");
                        check(wall.Visibility == Visibility.Visible && !wall.IsHitTestVisible, "home background leaves search controls interactive");
                        var field = Tree(window).OfType<TextBox>().Single();
                        field.Text = "  dawn + 光  ";
                        check(server.SearchQuery == previous && !Has(window, "Daybreak") && !Has(window, "本页") && !Has(window, "数据源"),
                            "official shortcut and typing alone leave the page empty");
                        field.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(field)!, 0, Key.Enter)
                            { RoutedEvent = Keyboard.KeyDownEvent });
                        await Wait(window, "Daybreak");
                        check(server.SearchQuery == "dawn + 光" && session.Config.Source == "本地谱库" &&
                            session.ActiveSource == "" && !Has(window, "高级筛选") && Has(window, "加载更多"),
                            "Enter submits just the keyword to official mania search and preserves official matches and filter settings");
                        check(wall.Visibility == Visibility.Collapsed, "official results hide the search background");
                        Capture(window, "official-results");
                        await Dialog("下载谱面", d =>
                        {
                            check(Has(d, "Daybreak"), "official results open the existing download dialog");
                            return Task.CompletedTask;
                        });
                        Click(window, "加载更多");
                        int Titles(string title) => Tree(window).OfType<TextBlock>().Count(t => t.Text == title);
                        for (int i = 0; i < 100 && Titles("Daybreak") < 2; i++) await Task.Delay(20);
                        check(!Has(window, "加载更多") && Titles("Daybreak") == 2, "official search follows its own cursor");
                        field.Text = "  12345  ";
                        Click(window, "搜索");
                        await Wait(window, "Exact Match");
                        check(Titles("Exact Match") == 2 && Has(window, "Light   ·   4K") && Has(window, "Heavy   ·   7K") &&
                            !Has(window, "Standard") && !Has(window, "加载更多"), "numeric SID lists only the set's mania difficulties");
                        field.Text = "https://osu.ppy.sh/beatmapsets/12345#mania/52";
                        Click(window, "搜索");
                        await Wait(window, "Heavy   ·   7K");
                        check(Titles("Exact Match") == 1 && !Has(window, "Light   ·   4K") && !Has(window, "加载更多"),
                            "a shared difficulty URL selects just that difficulty");
                        field.Text = "99999";
                        Click(window, "搜索");
                        await Wait(window, "没有找到");
                        check(!Has(window, "重试") && !Has(window, "详情") && server.SearchQuery == "dawn + 光",
                            "a missing SID never falls back to keyword search");
                        field.Text = "12345 Remix";
                        Click(window, "搜索");
                        await Wait(window, "Daybreak");
                        check(server.SearchQuery == "12345 Remix" && Has(window, "加载更多"),
                            "a name starting with digits still starts a fresh keyword search");
                        field.Text = "\"12345\"";
                        Click(window, "搜索");
                        await Wait(window, "Daybreak");
                        check(server.SearchQuery == "12345" && Has(window, "加载更多"), "quoted numeric titles use the original keyword API");
                        field.Clear();
                        check(wall.Visibility == Visibility.Visible, "clearing search restores the background");
                        check(!Has(window, "Daybreak") && !Has(window, "详情") && !Has(window, "没有匹配"),
                            "clearing the query removes all results");
                        field.Text = "Practice";
                        server.Fixture = _ => """{"beatmapsets":[]}""";
                        Click(window, "搜索");
                        await Wait(window, "没有匹配的谱面");
                        check(!Has(window, "Daybreak") && !Has(window, "加载更多"), "no matches stay empty without changing sources");
                        field.Text = "Mixed";
                        server.Fixture = _ => "{}";
                        Click(window, "搜索");
                        await Wait(window, "重试");
                        int requests = 0;
                        server.Fixture = _ =>
                        {
                            requests++;
                            return System.Text.Json.JsonSerializer.Serialize(new
                            {
                                beatmapsets = new[] { new { id = 7, title = "Mixed",
                                    beatmaps = Enumerable.Range(1, 25).Append(1).Select(i =>
                                        new { id = i, mode = "mania", cs = i % 2 == 0 ? 4 : 7, version = $"Lane {i:D2}" }) } }
                            });
                        };
                        Click(window, "重试");
                        await Wait(window, "Lane 24");
                        check(Titles("Mixed") == 24 && Has(window, "Lane 01   ·   7K") && Has(window, "Lane 02   ·   4K"),
                            "retry keeps both 4K and 7K in official order");
                        Click(window, "加载更多");
                        check(requests == 1 && Titles("Mixed") == 25 && Has(window, "Lane 25") && !Has(window, "加载更多"),
                            "more rows reuse the current batch and suppress duplicate difficulty IDs");
                        server.Fixture = null;
                        field.Text = "Old search";
                        Click(window, "搜索");
                        field.Text = "New search";
                        Click(window, "搜索");
                        await Wait(window, "Daybreak");
                        check(server.SearchQuery == "New search" && Titles("Daybreak") == 1 && !Has(window, "Mixed"),
                            "updating a submitted query leaves only the latest response visible");
                        Click(window, "osu! 账号");
                        await Wait(window, "Daybreak");
                        Click(window, "练习建议");
                        await Wait(window, "4.10");
                        Tree(window).OfType<Button>().Last(b => Has(b, "按此范围搜谱")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Wait(window, "Daybreak");
                        check(Has(window, "高级筛选") && session.Applied.Stars.Active && session.ActiveSource == OsuAccount.Source,
                            "practice ranges open the separate filter page with official data");
                        await Dialog("筛选无成绩谱面", async d =>
                        {
                            await Wait(d, "Daybreak");
                            check(Has(d,"已核对 1 / 1"), "official search and confirmed empty scores");
                        });
                        var catalog = new EmptyFirstPage();
                        var search = session.Search(session.Applied, OsuAccount.Source, catalogOverride: catalog);
                        await Wait(window, "正在查询谱面");
                        bool Enabled(string label) => Tree(window).OfType<Button>()
                            .Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text.StartsWith(label))).IsEnabled;
                        check(!Enabled("高级筛选") && !Enabled("全选结果") && !Enabled("全部导入"), "search disables actions until the current page arrives");
                        catalog.Response.SetResult(new([], true));
                        await search;
                        await Wait(window, "继续查找");
                        check(Enabled("高级筛选") && !Enabled("本页") && Enabled("全选结果") && Enabled("全部导入"),
                            "empty first page preserves actions that can fetch later pages");
                        void Arrow(string name) => Tree(window).OfType<Button>().Single(b => b.ToolTip as string == name)
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var batches = new PaginationTests.CatalogPages(page =>
                        {
                            int start = page switch { 0 => 1, 1 => 5, _ => 25 };
                            int size = page switch { 0 => 4, 1 => 20, _ => 25 };
                            return new(Enumerable.Range(start, size).Select(i =>
                                new Chart { Id = i, Set = page + 1, Keys = 7, Title = $"Catalog {i:D2}" }).ToList(), page < 2);
                        });
                        await session.Search(new Filter(), OsuAccount.Source, catalogOverride: batches);
                        await Wait(window, "Catalog 01");
                        check(Has(window,"还有更多") && !Has(window,"1 / 1"), "pending cursor has no provisional page total");
                        Arrow("下一页");
                        await Wait(window, "Catalog 24");
                        check(session.Page == 0 && Has(window, "Catalog 01"), "next fills a partial page before advancing");
                        Click(window, "本页");
                        Arrow("下一页");
                        await Wait(window, "Catalog 25");
                        check(session.Page == 1 && Has(window, "2 / 3") && !Has(window, "Catalog 24") &&
                            session.Selected.Count == 24 && batches.Requests.SequenceEqual([0,1,2]),
                            "appending a new group preserves earlier rows, selection and page boundaries");
                        Arrow("上一页");
                        await Wait(window, "Catalog 01");
                        check(Has(window, "Catalog 24") && !Has(window, "Catalog 25"), "back restores the same 24 rows");
                        Click(window, "谱面搜索");
                        var quick = Tree(window).OfType<TextBox>().Single();
                        quick.Text = "Daybreak";
                        Click(window, "搜索");
                        await Wait(window, "Daybreak");
                        Click(window, "谱面筛选");
                        await Wait(window, "Catalog 01");
                        check(Has(window, "Catalog 24") && batches.Requests.Count == 3 && !Has(window, "Daybreak"),
                            "quick search leaves the filter page and its previously fetched batches intact");
                        Click(window, "好友聊天");
                        await Wait(window, "授权好友聊天");
                        session.Config.Covers = true;
                        var chat = new ChatTests.ChatServer { FailFriends = true };
                        server.Chat = chat.Respond;
                        await Dialog("授权好友聊天", async d =>
                        {
                            check(Has(d, "密钥留空") && Has(d, "chat.write_manage"), "chat upgrade explains permissions and key reuse");
                            await OsuTests.SignIn(account, chat: true);
                            d.DialogResult = true;
                        });
                        await Wait(window, "重新授权");
                        chat.FailFriends = false;
                        Click(window, "重试");
                        await Wait(window, "已连接实时私信");
                        chat.Notify(18, 13, 9150005004);
                        chat.Notify(17, 11, 9150005005);
                        for (int i = 0; i < 80 && !Tree(window).OfType<TextBlock>().Any(t => t.Text == "新"); i++)
                            await Task.Delay(50);
                        check(Tree(window).OfType<TextBlock>().Count(t => t.Text == "新") == 1, "only verified PM events flag an unread friend");
                        var list = Tree(window).OfType<ScrollViewer>().Single(view => view.CanContentScroll && Has(view, "Zeta115"));
                        Border FriendIcon(string name) => Tree(Tree(list).OfType<Button>().Single(b => Has(b, name)))
                            .OfType<Border>().Single(b => b.Width == 34);
                        var day = FriendIcon("Daybreak");
                        check(day.Background is ImageBrush { Stretch: Stretch.UniformToFill } && day.Child == null &&
                            day.CornerRadius.TopLeft == 17 && FriendIcon("Echo").Background != day.Background &&
                            !avatarRequests.Contains(115), "visible friend rows load distinct round avatars, offscreen rows wait");
                        var boxes = Tree(window).OfType<TextBox>().ToArray();
                        var filter = boxes.Single(t => t.IsEnabled);
                        var input = boxes.Single(t => !t.IsEnabled);
                        filter.Text = "day";
                        check(!Has(window, "WinterLight"), "friend filter narrows the list");
                        Click(window, "Daybreak");
                        await Wait(window, "你上次发的那首");
                        filter.Clear();
                        input.Text = "好，等你！";
                        check(avatarRequests.Count(id => id == 11) == 1 && FriendIcon("Daybreak").Background == day.Background &&
                            Tree(window).OfType<Border>().Any(b => b.Width == 42 && b.Background == day.Background),
                            "filtering, selecting and the chat header reuse the same player's avatar");
                        Capture(window, "osu-chat");
                        list.ScrollToEnd();
                        for (int i = 0; i < 40 && FriendIcon("Zeta114").Background is not ImageBrush; i++) await Task.Delay(50);
                        check(FriendIcon("Zeta114").Background is ImageBrush && avatarRequests.Contains(115) &&
                            FriendIcon("Zeta115").Child is TextBlock { Text: "Z" }, "scrolling loads new avatars and failed images keep initials");
                        list.ScrollToTop();
                        Click(window, "WinterLight");
                        await Wait(window, "向 WinterLight");
                        check(input.Text == "" && !Has(window, "你上次发的那首") && !Enabled("发送"), "switching friends isolates messages and drafts");
                        input.Text = "这是另一份草稿";
                        Click(window, "Daybreak");
                        await Wait(window, "你上次发的那首");
                        check(input.Text == "好，等你！" && chat.Sent == 0, "returning restores the original private draft without sending");
                        chat.Reply = true;
                        chat.Notify(17, 11, 9150005006);
                        await Wait(window, "房间开好了");
                        chat.Reject = true;
                        Click(window, "发送");
                        await Wait(window, "已保留原文");
                        check(input.Text == "好，等你！" && chat.Sent == 1, "failed private message preserved with no automatic retry");
                        chat.Reject = false;
                        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Enter)
                            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                        for (int i = 0; i < 40 && Keyboard.Modifiers != ModifierKeys.None; i++) await Task.Delay(50);
                        input.RaiseEvent(enter);
                        check(enter.Handled && !Enabled("发送"), "Enter submits once and immediately disables another send");
                        await Wait(window, "好，等你！");
                        check(input.Text == "" && chat.Sent == 2 && chat.Last == "好，等你！", "successful PM shows the server response and clears composer");
                        window.Width = 780;
                        window.Height = 510;
                        chat.OfflineReply = true;
                        chat.Disconnect();
                        await Wait(window, "定时刷新中");
                        await Wait(window, "补收消息", 9);
                        input.Text = new string('测', 451);
                        await Task.Delay(160);
                        Capture(window, "chat-small");
                        var runs = Tree(window).OfType<TextBlock>().SelectMany(t => t.Inlines.OfType<System.Windows.Documents.Run>()).ToArray();
                        check(!Enabled("发送") && input.ActualWidth > 200 && input.ActualHeight <= 104,
                            $"oversized message disabled, composer fits at minimum size ({input.ActualWidth} x {input.ActualHeight})");
                        check(runs.Count(r => r.Text == "好，等你！") == 1, "socket disconnect falls back to polling and deduplicates echoes");
                        check(Tree(window).OfType<TextBlock>().Any(t => t.ActualHeight > 60 &&
                                t.Inlines.OfType<System.Windows.Documents.Run>().Any(r => r.Text.StartsWith("补收消息"))),
                            "long incoming message wraps at minimum window size");
                        session.Config.Covers = false;
                        Click(window, "osu! 账号");
                        await Wait(window, "DemoPlayer");
                        check(chat.Closed && !Has(window, "房间开好了"), "leaving chat closes the notification stream and removes the private log");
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
