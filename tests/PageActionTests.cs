using Mania;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

static class PageActionTests
{
    internal static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Tree(child)) yield return item;
    }

    public static Task Run(Store store, Action<bool, string> check)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var settings = new Settings { Source = "我的收藏", PreferredKeys = 4, Covers = false, AutoScan = false,
                    CheckUpdates = false, Game = Path.Combine(store.Root, "client", "osu!.exe"), OnClose = CloseAction.Exit,
                    Destination = Path.Combine(store.Root, "saved"), DataFolder = Path.Combine(store.Root, "game") };
                Directory.CreateDirectory(Path.GetDirectoryName(settings.Game)!);
                File.WriteAllText(settings.Game, "Test fixture");
                int launches = 0;
                var vm = new Session(store, _ => launches++) { Config = settings };
                var installed = new Chart { Id = 10, Set = 1, Keys = 4, Title = "Installed", Owned = true };
                vm.Favorites.Add(installed);
                var window = new MainView(vm, null) { ShowInTaskbar = false, ShowActivated = false, Opacity = 0, Width = 1190, Height = 790 };
                window.ContentRendered += async (_, _) =>
                {
                    try
                    {
                        await Verify(window, vm, installed, check);
                        check(launches == 1, "only one simulated game launch");
                        await VerifyPlayer(store, settings, check);
                        await VerifyTrackerStartup(store, settings, check);
                        await VerifyTracker(store, settings, check);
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

    static async Task VerifyPlayer(Store store, Settings settings, Action<bool, string> check)
    {
        var profile = new Store(Path.Combine(store.Root, "player"));
        profile.Save("onboarding", new Onboarding { Entered = true, Automatic = false });
        File.WriteAllText(Path.Combine(profile.Root, "game.ini"), "Username = local");
        var config = settings with { DataFolder = profile.Root };
        config.SetToken("fixture");
        var initial = new TaskCompletionSource<PlayerProfile>(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<PlayerProfile>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken pending = default;
        int calls = 0;
        var window = new MainView(new Session(profile) { Config = config }, null)
        {
            ShowInTaskbar = false, ShowActivated = false, Opacity = 0,
            FetchPlayerProfile = (_, name, ct) =>
            {
                if (name == "@local") return initial.Task;
                if (name == "first") { calls++; pending = ct; return delayed.Task; }
                if (name == "second") return Task.FromResult(new PlayerProfile(2, name, "pending", null, null, []));
                throw new Exception("unexpected player name");
            }
        };
        void Hit(string label) => Tree(window).OfType<Button>().Single(b => Tree(b).OfType<TextBlock>()
            .Any(t => t.Text == label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Has(string name) => Tree(window).OfType<TextBlock>().Any(t => t.Text == name);
        window.Show();
        try
        {
            Hit("我的数据");
            var field = Tree(window).OfType<TextBox>().Single();
            field.Text = "first";
            initial.SetResult(new(10, "local", "pending", null, null, []));
            for (int i = 0; i < 100 && !Has("local"); i++) await Task.Delay(20);
            check(Has("local") && field.Text == "first", "auto-loading the local profile preserves a newly typed name");
            Hit("查询");
            Hit("查询");
            check(calls == 1 && !pending.IsCancellationRequested, "duplicate submissions keep the same pending query");
            field.Text = "second";
            Hit("查询");
            delayed.SetResult(new(1, "first", "pending", null, null, []));
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            check(pending.IsCancellationRequested && Has("second") && field.Text == "second" &&
                profile.Read("player-account", "") == "2", "late player results cannot replace a newer profile or saved ID");
        }
        finally { window.Close(); }
    }

    static async Task VerifyTrackerStartup(Store store, Settings settings, Action<bool, string> check)
    {
        var profile = new Store(Path.Combine(store.Root, "tracker-startup"));
        profile.Save("onboarding", new Onboarding { Entered = true, Automatic = false });
        var started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var config = settings with { PreferredKeys = 4, Source = "Mania Tracker", PrefetchTracker = false, PrefetchTrackerOnStartup = true };
        config.SetToken("fixture");
        var vm = new Session(profile)
        {
            Config = config,
            NewTracker = (key, retry) => new(key, retry)
            {
                FetchPage = async (url, _, ct, _) =>
                {
                    Interlocked.Increment(ref calls);
                    started.TrySetResult(url);
                    await release.Task.WaitAsync(ct);
                    return """{"page":1,"pageSize":48,"total":1,"sets":[{"beatmapsetId":101,"title":"Startup test","beatmaps":[{"beatmapId":102,"keyCount":4}]}]}"""u8.ToArray();
                }
            }
        };
        var window = new MainView(vm, null) { ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
        window.Show();
        try
        {
            var url = await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            check(url == TrackerCatalog.SearchUrl(new Filter { Keys = 4 }, 0) && !vm.Searching && vm.Tracker == null &&
                vm.ActiveSource == "" && vm.Remote.Count == 0, "startup reads the preferred mode in the background without changing the home page");
            var button = Tree(window).OfType<Button>().Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == "谱面筛选"));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            check(vm.Searching && vm.Tracker is { Requests: 0, Loaded: 0 }, "opening filters immediately adopts the pending startup request");
            release.SetResult();
            for (int i = 0; i < 150 && (vm.Searching || vm.Results.Count == 0); i++) await Task.Delay(20);
            check(calls == 1 && vm.Tracker is { Requests: 0, CacheHits: 1, Matched: 1 } &&
                vm.Results.Single().Id == 102, "startup supplies the first visible result once with draft prefetch disabled");
        }
        finally { release.TrySetResult(); window.Close(); }
    }

    static async Task VerifyTracker(Store store, Settings settings, Action<bool, string> check)
    {
        var profile = new Store(Path.Combine(store.Root, "paging"));
        profile.Save("onboarding", new Onboarding { Entered = true, Automatic = false });
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var localFilter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayedStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelLast = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new Session(profile)
        {
            Config = settings with { Source = "Mania Tracker" },
            NewTracker = (key, retry) => new(key, retry)
            {
                FetchPage = async (url, _, ct, _) =>
                {
                    string title = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["q"] ?? "initial";
                    requests.Enqueue(title);
                    if (title == "joined") await pending.Task.WaitAsync(ct);
                    if (title == "local") await localFilter.Task.WaitAsync(ct);
                    if (title == "stopping") await delayedStop.Task;
                    if (title is "slow" or "abandon")
                    {
                        using var registration = ct.Register(() => (title == "slow" ? cancelOld : cancelLast).TrySetResult());
                        await Task.Delay(Timeout.Infinite, ct);
                    }
                    return JsonSerializer.SerializeToUtf8Bytes(new { page = 1, pageSize = 48, total = 1,
                        sets = new[] { new { title, beatmapsetId = 700, beatmaps = new[] { new { beatmapId = 701, keyCount = 4 } } } } });
                }
            }
        };
        var window = new MainView(vm, null) { ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
        window.Show();
        bool Has(string text) => Tree(window).OfType<TextBlock>().Any(t => t.Text == text);
        TextBox Page() => Tree(window).OfType<TextBox>().Single(t =>
            System.Windows.Automation.AutomationProperties.GetName(t) == "跳转页码");
        Button ButtonFor(string name) => Tree(window).OfType<Button>().Single(b => b.ToolTip as string == name ||
            Tree(b).OfType<TextBlock>().Any(t => t.Text == name));
        void Click(string name)
        {
            var button = ButtonFor(name);
            if (!button.IsEnabled) throw new Exception("Disabled " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task WaitFor(string text, bool duringSearch = false)
        {
            for (int i = 0; i < 200; i++)
            {
                await Task.Delay(20);
                if (vm.Searching == duringSearch && Has(text)) return;
            }
            throw new TimeoutException($"Missing {text} · {vm.Notice}");
        }
        check(vm.ActiveSource == "" && !Has("数据源") && !Has("高级筛选"), "startup does not query the configured Tracker source");
        Click("谱面筛选");
        await WaitFor("搜索未完成");
        var failed = new PaginationTests.Catalog(49) { FailAt = 0 };
        await vm.Search(new Filter(), "Mania Tracker", catalogOverride: failed);
        await WaitFor("搜索未完成");
        check(!vm.More && !Has("/  1 页") && !Has("没有匹配的谱面"), "first request failure does not look like an empty page");
        failed.FailAt = -1;
        Click("重试");
        await WaitFor("/  3 页");
        check(failed.Requests.SequenceEqual([0,0]) && Has("Group 1"), "retry recovers the failed first batch");
        await vm.Search(new Filter(), "Mania Tracker", catalogOverride: new PaginationTests.Catalog(0));
        await WaitFor("没有匹配的谱面");
        check(!Has("/  1 页") && !Has("重试"), "genuine zero matches do not display a phantom page or retry");
        await vm.Search(new Filter(), "Mania Tracker", catalogOverride: new PaginationTests.Catalog(5100));
        await WaitFor("/  上限 209 页");
        check(Has("Group 1"), "unfiltered Tracker navigation labels the server limit");
        var slow = new PaginationTests.Catalog(20);
        await vm.Search(new(), "Mania Tracker", catalogOverride: slow);
        await WaitFor("Group 1");
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        slow.WaitAtFirstBatch = held.Task;
        var previewTime = System.Diagnostics.Stopwatch.StartNew();
        var incoming = vm.Search(new() { Query = "Group 3" }, "Mania Tracker", catalogOverride: slow);
        await WaitFor("匹配预览", duringSearch: true);
        window.UpdateLayout();
        Console.WriteLine($"Tracker UI | changed filter to matching preview in {previewTime.Elapsed.TotalMilliseconds:F1}ms");
        check(Has("Group 3") && !Has("Group 1") && !incoming.IsCompleted && vm.Results.Count == 0 &&
            !ButtonFor("本页").IsEnabled && !ButtonFor("全选结果").IsEnabled && !ButtonFor("下载所选").IsEnabled,
            "matching recent rows render before the first response without enabling batch actions");
        slow.IsJack = _ => false;
        held.SetResult();
        await incoming;
        await WaitFor("/  1 页");
        check(!Has("匹配预览") && vm.Results.Count > 0 && vm.Results.All(c => c.Main == "Stream") &&
            vm.Selected.Count == 0 && ButtonFor("本页").IsEnabled, "fresh rows replace previews before selection");
        slow.WaitAtFirstBatch = new TaskCompletionSource().Task;
        var stopped = vm.Search(new() { Query = "Group 4" }, "Mania Tracker", catalogOverride: slow);
        await WaitFor("匹配预览", duringSearch: true);
        Click("停止");
        await stopped;
        await WaitFor("搜索未完成");
        check(!Has("匹配预览") && !Has("Group 4") && !vm.Remote.Any(), "stopping removes provisional rows");
        var jack = new Filter { Include = ["Jack"] };
        var quick = new PaginationTests.Catalog(5100);
        await vm.Search(jack, "Mania Tracker", catalogOverride: quick);
        await WaitFor("统计全部");
        check(Has("Group 1") && Page().Text == "1" && Has("已找到 48 组") && !Has("/  上限 209 页") &&
            quick.Requests.SequenceEqual([0]) && ButtonFor("高级筛选").IsEnabled && ButtonFor("全选结果").IsEnabled,
            "first filtered page is ready for changes without a full count");
        Click("本页");
        Click("下一页");
        await WaitFor("Group 25");
        check(quick.Requests.Count == 1 && vm.Selected.Count == 60, "next uses the cached second page and keeps selection");
        Click("下一页");
        await WaitFor("Group 49");
        check(Page().Text == "3" && quick.Requests.SequenceEqual([0, 1]) && vm.Selected.Count == 60,
            "next loads only the missing batch");
        Page().Text = "8";
        Click("跳转");
        await WaitFor("Group 169");
        check(Page().Text == "8" && quick.Requests.SequenceEqual([0, 1, 2, 3]) && vm.Selected.Count == 60,
            "jump works before counting, without fetching beyond the requested page");
        Click("统计全部");
        await WaitFor("/  209 页");
        check(!vm.More && Page().Text == "8" && vm.Selected.Count == 60 && quick.Requests.SequenceEqual(Enumerable.Range(0, 105)),
            "explicit count fills gaps once, preserving the page and selection");
        var gap = new PaginationTests.Catalog(192) { IsJack = id => id > 144 };
        await vm.Search(jack, "Mania Tracker", catalogOverride: gap);
        await WaitFor("继续查找");
        check(Has("暂未找到匹配的谱面") && !Has("没有匹配的谱面") && gap.Requests.Count == 3,
            "sparse page is not a false empty result");
        Click("继续查找");
        await WaitFor("Group 145");
        check(Has("/  2 页") && gap.Requests.Count == 4, "continue resumes at the first unseen group");
        var part = new PaginationTests.Catalog(170) { IsJack = id => id <= 11 || id >= 145 };
        await vm.Search(jack, "Mania Tracker", catalogOverride: part);
        await WaitFor("补齐本页");
        Click("本页");
        var original = vm.Selected.ToHashSet();
        Click("补齐本页");
        await WaitFor("/  2 页");
        check(Page().Text == "1" && vm.Selected.SetEquals(original) && vm.Tracker!.PageSets().Count == 24,
            "continuing a partial page keeps selections without selecting new groups");
        var select = new PaginationTests.Catalog(101) { IsJack = id => id <= 40 || id == 101 };
        await vm.Search(jack, "Mania Tracker", catalogOverride: select);
        await WaitFor("统计全部");
        Click("全选结果");
        await WaitFor("已选 102 张  /  41 组");
        check(!vm.More && vm.Selected.SetEquals(vm.Remote.Where(jack.Match).Select(c => c.Key)) &&
            vm.Selected.Contains("b1011") && select.Requests.SequenceEqual([0, 1, 2]),
            "select all from a quick page includes the last matching difficulty");
        var sparse = new PaginationTests.Catalog(5100) { IsJack = id => id > 144, CancelAt = 3 };
        await vm.Search(new Filter { Include = ["Jack"] }, "Mania Tracker", all: true, catalogOverride: sparse);
        await WaitFor("暂未找到匹配的谱面");
        check(Has("第 1 页  ·  统计未完成") && !Has("/  上限 209 页"), "interrupted scan shows no partial total");
        sparse.CancelAt = -1;
        Click("继续统计");
        await WaitFor("/  203 页");
        check(Page().Text == "1" && Has("Group 145"), "resuming publishes the final page count");
        Click("末页");
        await WaitFor("Group 4993");
        int reads = sparse.Requests.Count;
        await vm.Search(new Filter { Include = ["Jack"] }, "Mania Tracker", catalogOverride: sparse);
        await WaitFor("Group 145");
        check(vm.Tracker is { CacheHits: 105, Requests: 0 } && Has("/  203 页") &&
            Tree(window).OfType<TextBlock>().Any(t => t.Text.Contains("已用缓存")), "window reuses the entire cached search");
        var sorted = vm.Results;
        var times = new List<double>();
        foreach (int page in new[] { 6, 7, 8, 9, 10, 203, 1 })
        {
            Page().Text = page.ToString();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            Click("跳转");
            window.UpdateLayout();
            times.Add(timer.Elapsed.TotalMilliseconds);
            check(Page().Text == page.ToString() && Has($"Group {145 + 24 * (page - 1)}") && Has("/  203 页") &&
                ReferenceEquals(sorted, vm.Results) && sparse.Requests.Count == reads, $"cached page {page} uses indexed rows without a new sort or request");
        }
        Console.WriteLine($"Tracker UI | cached jumps including layout, mean {times.Average():F1}ms, max {times.Max():F1}ms");
        Click("本页");
        check(vm.Selected.Count == 60, "selecting a page includes the rows below the viewport");
        var viewer = Tree(window).OfType<ScrollViewer>().Single(s => s.Name == "Charts");
        for (int i = 0; i < 4; i++)
        {
            viewer.ScrollToEnd();
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
        check(Tree(viewer).OfType<TextBlock>().Count(t => t.Text.StartsWith("Group ")) == 60 &&
            Has("/  203 页") && sparse.Requests.Count == reads, "scrolling reveals all cached difficulties without another request");
        var catalog = PaginationTests.AlternatingPages();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        catalog.WaitAtSecondBatch = hold.Task;
        var package = Path.Combine(profile.Root, "group1.osz");
        File.WriteAllBytes(package, []);
        vm.Index = LibraryIndex.Create([new Chart { Id = 11, Set = 1, Keys = 7, Main = "Jack", Tags = ["Jack"],
            Available = true, Path = package }]);
        var search = vm.Search(new Filter { Keys = 7, Include = ["Jack"] }, "Mania Tracker", all: true, catalogOverride: catalog);
        await WaitFor("Group 1", true);
        check(Has("第 1 页  ·  总页数统计中"), "first results are browsable without a provisional denominator");
        Click("本页");
        check(vm.Selected.Count == 60 && new[] { "清空", "加入队列", "下载所选", "导入所选" }.All(name => ButtonFor(name).IsEnabled),
            "the first page and its selection are usable before the second batch arrives");
        check(new[] { "全选结果", "选前 N", "随机选", "全部导入" }.All(name => !ButtonFor(name).IsEnabled),
            "global actions remain disabled during counting");
        Click("清空");
        check(vm.Selected.Count == 0 && !ButtonFor("下载所选").IsEnabled, "clearing during counting disables selection actions");
        Click("本页");
        Click("下一页");
        await WaitFor("Group 25", true);
        check(Has("第 2 页  ·  总页数统计中"), "navigation during the count does not publish a provisional total");
        Click("本页");
        var selected = vm.Selected.ToHashSet();
        check(selected.Count == 120, "selections from both counted pages accumulate");
        hold.SetResult();
        await search;
        await WaitFor("/  10 页");
        check(Page().Text == "2" && vm.Selected.SetEquals(selected) && ButtonFor("全选结果").IsEnabled,
            "completion keeps the page and selection and enables global actions");
        Click("清空");
        Page().Text = "6";
        Click("跳转");
        await WaitFor("Group 121");
        check(Page().Text == "6" && Has("/  10 页"), "page 6 shows the final count");
        Click("下一页");
        await WaitFor("Group 145");
        check(Page().Text == "7" && Has("/  10 页"), "page 7 shows the same count as page 6");
        Click("下一页");
        await WaitFor("Group 193");
        Click("本页");
        check(Page().Text == "8" && vm.Results.Where(c => vm.Selected.Contains(c.Key)).Select(c => c.Set)
            .ToHashSet().SetEquals(Enumerable.Range(193, 24)), "filtered page 8 selects exactly its displayed groups");
        Click("下一页");
        await WaitFor("Group 241");
        check(Page().Text == "9" && Has("/  10 页") && vm.Selected.Count > 0, "next keeps the total and selection");
        Click("下一页");
        await WaitFor("Group 265");
        check(Page().Text == "10" && Has("匹配 220 组"), "final filtered page is nonempty");
        Click("上一页");
        await WaitFor("Group 241");
        check(Page().Text == "9" && !Has("Group 265"), "back navigation restores the previous page");
        var blocked = new PaginationTests.Catalog(120) { WaitAtSecondBatch = new TaskCompletionSource().Task };
        var previous = vm.Search(new Filter { Keys = 4, Include = ["Jack"], SkipOwned = true }, "Mania Tracker", all: true, catalogOverride: blocked);
        await WaitFor("第 1 页  ·  总页数统计中", true);
        Click("7K");
        Click("4K");
        await previous;
        for (int i = 0; i < 100 && (vm.Searching || !vm.Notice.Contains("密钥")); i++) await Task.Delay(20);
        check(!vm.Searching && vm.Applied.Keys == 4 && vm.Config.PreferredKeys == 4 && vm.Selected.Count == 0 &&
            vm.Notice.Contains("密钥"), "rapid 4K to 7K to 4K switches apply only the final choice");
        vm.Config.SetToken("fixture");
        var input = Tree(window).OfType<TextBox>().Single(t =>
            System.Windows.Automation.AutomationProperties.GetName(t).StartsWith("搜索歌名"));
        async Task WaitRequest(string word)
        {
            for (int i = 0; i < 150 && !requests.Contains(word); i++) await Task.Delay(20);
            if (!requests.Contains(word)) throw new TimeoutException("Not requested " + word);
        }
        input.Text = "s";
        await Task.Delay(120);
        input.Text = "slow";
        await WaitRequest("slow");
        input.Text = "joined";
        await cancelOld.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await WaitRequest("joined");
        check(requests.SequenceEqual(["slow", "joined"]) && !vm.Searching && Has("搜索未完成"),
            "typing debounces intermediate words, cancels superseded reads and leaves the view alone");
        input.Text = "joined  ";
        Click("搜索");
        check(vm.Searching && !pending.Task.IsCompleted, "click joins the request while it is in flight");
        pending.SetResult();
        await WaitFor("joined");
        check(vm.Tracker is { Requests: 0, CacheHits: 1 } && requests.Count == 2, "no duplicate Tracker lookup on submit");
        Click("本页");
        input.Text = "prepared";
        await WaitRequest("prepared");
        await Task.Delay(75);
        check(Has("joined") && vm.Selected.Count == 1, "typing keeps the displayed selection until submit");
        var clicked = System.Diagnostics.Stopwatch.StartNew();
        Click("搜索");
        await WaitFor("prepared");
        window.UpdateLayout();
        Console.WriteLine($"Tracker UI | prepared search click to first visible row {clicked.Elapsed.TotalMilliseconds:F1}ms");
        check(requests.Count == 3 && vm.Tracker is { Requests: 0, CacheHits: 1 } && vm.Selected.Count == 0,
            "an already prepared query renders immediately on submit without another lookup");
        var blockedSearch = vm.Search(new() { Keys = 4 }, "Mania Tracker", catalogOverride:
            new PaginationTests.Catalog(24) { WaitAtFirstBatch = new TaskCompletionSource().Task });
        input.Text = "replacement";
        Click("搜索");
        await blockedSearch;
        await WaitFor("replacement");
        check(vm.Applied.Query == "replacement" && requests.Count == 4 && !vm.SearchInterrupted,
            "submitting changed text during the initial lookup replaces it in one click");
        input.Text = "local";
        Click("搜索");
        await WaitRequest("local");
        Tree(window).OfType<Button>().Single(b => b.Name == "QuickFilters").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click("排除已有");
        Click("搜索");
        check(vm.Applied.SkipOwned && vm.Searching, "a local filter can replace an active first query without cancelling it");
        localFilter.SetResult();
        await WaitFor("local");
        check(requests.Count == 5 && vm.Applied.SkipOwned && vm.Results.Any(), "local edits keep the same physical request");
        input.Text = "stopping";
        Click("搜索");
        await WaitRequest("stopping");
        input.Text = "discard";
        Click("搜索");
        Click("停止");
        delayedStop.SetResult();
        await WaitFor("搜索未完成");
        await Task.Delay(80);
        check(requests.Count == 6 && !vm.Searching && vm.SearchInterrupted, "stop also discards a queued replacement");
        input.Text = "abandon";
        await WaitRequest("abandon");
        Click("谱面搜索");
        await cancelLast.Task.WaitAsync(TimeSpan.FromSeconds(3));
        check(requests.Count == 7 && !vm.Searching, "leaving filters cancels a hidden lookup");
        window.Close();
    }

    static async Task Verify(MainView window, Session vm, Chart installed, Action<bool, string> check)
    {
        IEnumerable<Button> Buttons() => Tree(window).OfType<Button>().Where(b => b.IsVisible);
        Button? Find(string text) => Buttons().FirstOrDefault(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == text));
        Button ButtonFor(string text) => Find(text) ?? throw new Exception("Missing " + text);
        Button DialogButton(Window dialog, string label) => Tree(dialog).OfType<Button>()
            .Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == label));
        void Click(Button button)
        {
            if (!button.IsEnabled) throw new Exception("Disabled " + button.ToolTip);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Hit(string text)
        {
            Click(ButtonFor(text));
            window.UpdateLayout();
        }
        async Task Wait(Func<bool> ready)
        {
            for (int i = 0; i < 200; i++) { await Task.Delay(20); window.UpdateLayout(); if (ready()) return; }
            throw new TimeoutException("Page did not settle");
        }
        async Task Dialog(string label, Action<Window> inspect, Action? open = null)
        {
            var shell = (UIElement)window.Content;
            var layer = AdornerLayer.GetAdornerLayer(shell);
            int Shades() => layer.GetAdorners(shell)?.Length ?? 0;
            int initial = Shades();
            var read = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.OfType<Window>().Single();
                try
                {
                    check(dialog.WindowStyle == WindowStyle.None && dialog.Content is Border card &&
                        card.Background == Ui.B(Ui.Bg) && card.BorderBrush == Ui.B(Ui.Line) && card.CornerRadius.TopLeft > 0 &&
                        Shades() == initial + 1, label + " uses the themed dialog and dims its owner");
                    inspect(dialog);
                }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            if (open == null) Hit(label);
            else open();
            await read;
            check(Shades() == initial, label + " removes the backdrop on dismissal");
        }
        await vm.Scan();
        var longError = string.Join("\n", Enumerable.Repeat("测试消息", 100));
        await Dialog("操作未完成", dialog =>
        {
            check(Tree(dialog).OfType<ScrollViewer>().Single().ScrollableHeight > 0 &&
                Tree(dialog).OfType<TextBlock>().Any(t => t.Text == longError), "long errors keep the full message in a scrollable area");
            Click(DialogButton(dialog, "知道了"));
        }, () => Ui.ShowNotice(window, "操作未完成", longError));
        check(vm.Results.Count == 0 && Find("本页") == null, "scan refresh leaves the official search page idle");
        Hit("谱面筛选");
        await Wait(() => vm.Results.Count == 1);
        check(Find("更多") == null && !ButtonFor("导入所选").IsEnabled, "one advanced filter entry and no empty file picker");
        Hit("本页");
        Click(Buttons().Single(b => b.ToolTip as string == "取消收藏"));
        await Wait(() => vm.Results.Count == 0);
        check(vm.Selected.Count == 0 && vm.Favorites.Count == 0 && vm.Anchor == -1, "unfavorite in search clears stale selection and results");
        check(new[] { "本页", "全选结果", "清空", "随机选", "选前 N", "导入所选", "全部导入", "下载所选", "加入队列" }
            .All(label => !ButtonFor(label).IsEnabled), "empty results disable selection and import actions");
        vm.Favorites.Add(installed);
        Hit("我的收藏");
        Hit("爱心谱面");
        await Wait(() => vm.Results.Count == 1);
        Hit("本页");
        Click(Buttons().Single(b => b.ToolTip as string == "取消收藏"));
        await Wait(() => vm.Results.Count == 0);
        check(vm.Selected.Count == 0 && vm.Favorites.Count == 0, "heart tab also clears the removed row and selection");
        vm.Index = LibraryIndex.Create([installed]);
        vm.Index.MarkInstalled(1, 10, 4);
        Hit("更多功能");
        Hit("本地谱库");
        await Wait(() => vm.Results.Count == 1);
        Hit("全选结果");
        check(new[] { "加入队列", "下载所选", "导入所选", "全部导入" }.All(label => !ButtonFor(label).IsEnabled),
            "installed results cannot create empty jobs");
        check(Tree(window).OfType<TextBlock>().Any(t => t.Text.EndsWith("均已安装")), "selection explains why installed-only actions are disabled");
        await Dialog("高级筛选", dialog =>
        {
            var resize = Tree(dialog).OfType<Button>().Single(b => b.ToolTip is "最大化");
            Click(resize);
            check(dialog.WindowState == WindowState.Maximized && resize.ToolTip is "还原", "advanced filters maximize");
            Click(resize);
            check(dialog.WindowState == WindowState.Normal && resize.ToolTip is "最大化", "advanced filters restore");
            var text = Tree(dialog).OfType<TextBlock>().ToList();
            check(text.Any(t => t.Text.Contains("没有段位数据")) && !text.Any(t => t.Text == "段位数值") &&
                Tree(dialog).OfType<Button>().Where(b => Tree(b).OfType<TextBlock>().Any(t => t.Text is "主键型" or "全部 AND"))
                    .Count(b => !b.IsEnabled) == 2, "unsupported and dependent advanced filters are explained");
        });
        vm.Applied.Dan = new(5);
        var report = await vm.ImportAllResults("本地谱库", default);
        check(report.Skipped == 1 && vm.FilterForSource("Mania Tracker").Dan.Active, "local bulk ignores unsupported range and keeps tracker filter");
        Hit("下载队列");
        check(new[] { "全部暂停", "全部继续", "下载谱包" }.All(label => !ButtonFor(label).IsEnabled), "empty queue disables unavailable actions");
        var waiting = new Job { Map = installed with { Id = 20, Set = 2, Owned = false }, ImportWhenReady = true };
        vm.Jobs.Add(waiting);
        Hit("下载队列");
        check(ButtonFor("暂停").IsEnabled && ButtonFor("全部暂停").IsEnabled && Find("上次全部导入") != null &&
            Tree(window).OfType<TextBlock>().Any(t => t.IsVisible && t.Text.StartsWith("当前队列") && t.Text.Contains("待获取 1")),
            "current queue takes priority over previous report and waiting job can pause");
        Hit("上次全部导入");
        check(Tree(window).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == report.Summary), "previous report can be expanded independently");
        Hit("暂停");
        check(!ButtonFor("全部暂停").IsEnabled && ButtonFor("全部继续").IsEnabled && waiting.State == "已暂停", "individual pause agrees with queue controls");
        Hit("继续");
        check(vm.PreviewSingleCharts("") == (1, 1) && waiting.State == "待获取", "single chart preview counts without mutating jobs");
        waiting.Pack = new PackPlan("browser", vm.Config.Destination, true, false, false);
        check(vm.PreviewSingleCharts("") == (0, 0), "browser handoff is excluded from chart downloads");
        await Dialog("联网文件库", d => check(Tree(d).OfType<CheckBox>().Single().Style == d.FindResource("Mania.Check"),
            "the WebDAV dialog uses the themed checkbox"));
        await Dialog("仅 .osu", d => check(Tree(d).OfType<TextBlock>().Any(t => t.Text == "启用自动下载"), "zero-job dialog describes enabling only"));
        await vm.ConfigureSayo(true, "");
        check(waiting.Pack.Browser && !waiting.Sayo && waiting.State == "待获取", "enabling charts preserves browser handoff");
        waiting.Include([waiting.Map, waiting.Map with { Id = 21, Keys = 7 }]);
        waiting.Pack = waiting.Pack with { ImportAfterDownloads = true };
        waiting.BrowserBatchId = Guid.NewGuid();
        vm.Index.MarkInstalled(2, 20, 4);
        Hit("下载队列");
        check(ButtonFor("下载谱包").IsEnabled && ButtonFor("换源").IsEnabled &&
            window.DownloadTarget(waiting) is { Id: 21, Keys: 7 }, "mixed queue actions target the missing mode");
        Hit("暂停");
        check(Tree(window).OfType<TextBlock>().Any(t => t.IsVisible && t.Text.Contains("同批谱包会等")),
            "paused browser job explains that the batch is on hold");
        vm.Jobs.Clear();
        Hit("我的数据");
        await Wait(() => Find("去填写密钥") != null);
        check(Find("重试") == null && !ButtonFor("使用本机账号").IsEnabled && !ButtonFor("查询").IsEnabled, "missing key offers only setup");
        Hit("筛选预设");
        await Dialog("保存当前筛选", d =>
        {
            check(Tree(d).OfType<TextBlock>().Any(t => t.Text.Contains("4K")), "preset dialog summarizes conditions");
            Click(Tree(d).OfType<Button>().Single(b => b.ToolTip is "关闭"));
            check(!d.IsVisible, "the title bar close button dismisses the form");
        });
        check(Find("导入预设") != null && Find("新建预设") == null, "preset header offers save and import");
        var file = Path.Combine(vm.Store.Root, "preset.json");
        var preset = Preset.Defaults()[0] with { Random = 7 };
        File.WriteAllText(file, JsonSerializer.Serialize(preset));
        var copy = vm.ImportPreset(file);
        check(copy.Name == preset.Name + " (2)" && copy.Random == 7 && copy.Filter.Include.SequenceEqual(preset.Filter.Include)
            && Preset.Load(vm.Store).Last().Name == copy.Name, "preset roundtrip preserves existing names and saves a copy");
        int count = vm.Presets.Count;
        foreach (var json in new[] { "{}", """{"Name":"Bad","Filter":{"Keys":4,"Include":null}}""",
            JsonSerializer.Serialize(preset with { Filter = new() { Stars = new(7, 5) } }) })
        {
            File.WriteAllText(file, json);
            try { vm.ImportPreset(file); throw new Exception("Invalid preset accepted"); } catch (InvalidDataException) { }
        }
        check(vm.Presets.Count == count, "invalid presets leave the list unchanged");
        var target = vm.Presets.First(p => p.Filter.Keys == 4);
        await Dialog("删除", dialog =>
        {
            var cancel = DialogButton(dialog, "取消");
            var confirm = DialogButton(dialog, "确认删除");
            check(dialog.WindowStyle == WindowStyle.None && confirm.Background == Ui.B(Ui.Pink) &&
                cancel.IsDefault && !confirm.IsDefault && Tree(dialog).OfType<TextBlock>().Any(t => t.Text == target.Name),
                "themed delete prompt identifies the selected preset and defaults to cancel");
            Click(cancel);
            check(!dialog.IsVisible, "cancel closes the preset prompt");
        });
        await Dialog("删除", dialog =>
        {
            dialog.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            check(!dialog.IsVisible, "escape closes the preset prompt");
        });
        check(vm.Presets.Count == count && Preset.Load(vm.Store).Count == count, "cancel and escape keep the saved presets");
        await Dialog("删除", dialog => Click(DialogButton(dialog, "确认删除")));
        check(vm.Presets.Count == count - 1 && !vm.Presets.Contains(target) &&
            Preset.Load(vm.Store).Select(p => p.Name).SequenceEqual(vm.Presets.Select(p => p.Name)) &&
            !Tree(window).OfType<TextBlock>().Any(t => t.Text == target.Name), "confirm removes only the selected preset from the page and storage");
        var pack = Path.Combine(vm.Store.Root, "sample.osz");
        void WritePack(int set, params (int id, int keys)[] charts)
        {
            using var zip = new ZipArchive(File.Create(pack), ZipArchiveMode.Create);
            foreach (var (id, keys) in charts)
            {
                using var writer = new StreamWriter(zip.CreateEntry(id + ".osu").Open());
                writer.Write($"osu file format v14\n[General]\nMode:3\n[Metadata]\nTitle:Sample\nBeatmapID:{id}\nBeatmapSetID:{set}\n[Difficulty]\nCircleSize:{keys}\n[HitObjects]\n64,192,1000,1,0,0:0:0:0:\n");
            }
        }
        WritePack(3, (30,4), (31,4));
        var available = installed with { Id = 30, Set = 3, Owned = false, Available = true, Path = pack };
        vm.Index = LibraryIndex.Create([installed, waiting.Map, available, available with { Id = 31 }]);
        vm.Index.MarkInstalled(1, 10, 4);
        Hit("本地谱库");
        await Wait(() => vm.Results.Count == 4);
        string result = "";
        vm.Alert += text => result = text;
        Hit("全选结果");
        async Task RejectReplacement(string reason)
        {
            result = "";
            Hit("导入所选");
            await Wait(() => !vm.Importing);
            check(vm.Sent.Count == 0 && result.Contains("已发送 0 组") && result.Contains("不匹配") &&
                !Directory.EnumerateFiles(Path.Combine(vm.Store.Root, "import")).Any() && File.Exists(pack),
                "selected import rejects " + reason + " without leaving a staged copy");
        }
        WritePack(8, (80,4));
        await RejectReplacement("another set at the scanned path");
        WritePack(3, (30,4));
        await RejectReplacement("missing second selected difficulty");
        WritePack(3, (30,4), (31,7));
        await RejectReplacement("wrong key count on a selected difficulty");
        WritePack(3, (30,4), (31,4));
        Hit("导入所选");
        await Wait(() => !vm.Importing);
        check(vm.Sent.Count == 1 && result.Contains("已发送 1 组，跳过 2 组") && File.Exists(pack), "mixed import deduplicates, skips and reports actual counts: " + result);
        check(vm.Sent.Single() is { JobId: null, Original: null } && vm.Jobs.Count == 0,
            "selected import validates the archive without acquiring queue ownership or cleanup rights");
    }
}
