using Mania;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static PageActionTests;

// Opt-in diagnostics. Never print request URLs, headers, credentials or response bodies.
internal sealed class TrackerTiming : EventListener
{
    readonly Stopwatch timer = new();
    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name is "System.Net.Http" or "System.Net.NameResolution" or "System.Net.Security" or "System.Net.Sockets")
            EnableEvents(source, EventLevel.Informational);
    }
    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (timer?.IsRunning == true && e.EventName == "ConnectionEstablished")
            Console.WriteLine($"{timer.Elapsed.TotalMilliseconds,7:F0} ms  HTTP/{e.Payload?[0]}.{e.Payload?[1]}");
        if (timer?.IsRunning == true && e.EventName is "RequestStart" or "ResolutionStop" or "ConnectStop" or
            "HandshakeStop" or "RequestHeadersStop" or "ResponseHeadersStop")
            Console.WriteLine($"{timer.Elapsed.TotalMilliseconds,7:F0} ms  {e.EventName}");
    }
    public static Task Run(Store store, bool startup, bool immediate, bool layout)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                app.Startup += async (_, _) =>
                {
                    try { await Measure(store, startup, immediate, layout); done.TrySetResult(); }
                    catch (Exception e) { done.TrySetException(e); }
                    finally { app.Shutdown(); }
                };
                app.Run();
            }
            catch (Exception e) { done.TrySetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    static async Task Measure(Store store, bool startup, bool immediate, bool layout)
    {
        using var log = new TrackerTiming();
        store.Save("onboarding", new Onboarding { Entered = true, Automatic = false });
        var config = new Settings { Source = "Mania Tracker",
            PreferredKeys = 7, PrefetchTrackerOnStartup = startup, Covers = false, AutoScan = false, CheckUpdates = false, OnClose = CloseAction.Exit,
            Game = Path.Combine(store.Root, "osu!.exe"), DataFolder = store.Root, Destination = store.Root };
        if (layout) config.SetToken("fixture");
        else config.Secret = new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ManiaDownloader"), readOnly: true).LoadSettings().Secret;
        var watch = log.timer;
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        TrackerCatalog Source(string secret, bool retry) => new(secret, retry)
        {
            FetchPage = async (url, key, token, onPause) =>
            {
                Interlocked.Increment(ref requests);
                var bytes = layout ? System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                {
                    page = 1, pageSize = 48, total = 5000, sets = Enumerable.Range(1, 48).Select(i => new
                    {
                        beatmapsetId = i, title = "Startup group " + i, artist = "Artist", creator = "Mapper",
                        beatmaps = Enumerable.Range(1, 3).Select(d => new { beatmapId = i * 10 + d, keyCount = 7,
                            version = "Difficulty " + d, stars = 6.41, bpm = 183, length = 156, patterns = new[] { "jack", "stream" } })
                    })
                }) : await Net.Fetch(url, key, token, trackerSearch: true, onPause: onPause, retry: retry);
                Console.WriteLine($"{watch.Elapsed.TotalMilliseconds,7:F0} ms  Body ({bytes.Length} bytes)");
                if (startup || url.Contains("q=Camellia")) prepared.TrySetResult();
                return bytes;
            }
        };
        var vm = new Session(store) { Config = config, NewTracker = Source };
        var sinceOpen = Stopwatch.StartNew();
        if (startup) watch.Start();
        var window = new MainView(vm, null) { ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
        window.Show();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        bool shown = false;
        vm.Changed += () =>
        {
            if (shown || vm.Tracker is not { Matched: > 0 } t) return;
            shown = true;
            Console.WriteLine($"{watch.Elapsed.TotalMilliseconds,7:F0} ms  First matches ({t.Matched} groups)");
        };
        void Click(string name)
        {
            var button = Tree(window).OfType<Button>().Single(b => b.Visibility == Visibility.Visible && (b.Name == name ||
                Tree(b).OfType<TextBlock>().Any(t => t.Text == name)));
            if (!button.IsEnabled) throw new Exception("Disabled search control");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task MeasureClick(string label, string action)
        {
            Console.WriteLine(label);
            shown = false;
            bool previewed = false;
            watch.Restart();
            Click(action);
            while (true)
            {
                await Task.Delay(10);
                if (vm.SearchInterrupted) throw new Exception(vm.Notice);
                if (watch.Elapsed > TimeSpan.FromMinutes(2)) throw new TimeoutException(label);
                if (vm.Searching && !previewed && Tree(window).OfType<TextBlock>().Any(t => t.Text == "匹配预览"))
                {
                    window.UpdateLayout();
                    Console.WriteLine($"{watch.Elapsed.TotalMilliseconds,7:F0} ms  Preview layout");
                    previewed = true;
                }
                if (!vm.Searching && vm.Results.Count > 0 && vm.Tracker is { Matched: > 0 } t &&
                    vm.Results.All(vm.Applied.Match) && Tree(window).OfType<TextBlock>().Any(b => b.Text == vm.Results[0].Title))
                {
                    window.UpdateLayout();
                    Console.WriteLine($"{watch.Elapsed.TotalMilliseconds,7:F0} ms  Result layout ({t.Requests} new, {t.CacheHits} reused)");
                    break;
                }
            }
            watch.Stop();
        }
        if (startup)
        {
            Console.WriteLine($"Home ready {sinceOpen.Elapsed.TotalMilliseconds:F0} ms");
            if (!immediate)
            {
                await prepared.Task.WaitAsync(TimeSpan.FromSeconds(45));
                await Task.Delay(100);
            }
            if (vm.Searching || vm.Tracker != null || vm.ActiveSource != "") throw new Exception("Startup replaced home state");
            Console.WriteLine($"Click at {sinceOpen.Elapsed.TotalMilliseconds:F0} ms after starting window creation");
            await MeasureClick("First 7K after startup", "谱面筛选");
            Console.WriteLine($"Total from window creation {sinceOpen.Elapsed.TotalMilliseconds:F0} ms, list requests {requests}");
            if (requests != 1 || vm.Tracker is not { Requests: 0, CacheHits: 1 } || vm.Tracker.PageSets().Count != 24)
                throw new Exception("Expected one shared startup request and 24 groups");
            if (layout)
            {
                var viewer = Tree(window).OfType<ScrollViewer>().Single(s => s.Name == "Charts");
                int Rows() => Tree(viewer).OfType<TextBlock>().Count(t => t.Text.StartsWith("Startup group "));
                Console.WriteLine($"Initial rows {Rows()} | viewport {viewer.ViewportHeight:F0}");
                if (Rows() * 76 < viewer.ViewportHeight || Rows() >= TrackerPages.PageSize || vm.Results.Count != 144)
                    throw new Exception("Not enough rows to fill the initial viewport");
                Click("本页");
                if (vm.Selected.Count != 72) throw new Exception("Page selection skipped offscreen difficulties");
                for (int i = 0; i < 5; i++)
                {
                    viewer.ScrollToEnd();
                    window.UpdateLayout();
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                }
                if (Rows() != 72 || requests != 1) throw new Exception("Scroll omitted results or requested extra data");
            }
            window.Close();
            return;
        }
        await MeasureClick("Cold 7K", "谱面筛选");
        Click("QuickFilters");
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var fields = new[] { "最低星数", "最高星数", "最低 BPM", "最高 BPM" }
            .Select(s => Tree(window).OfType<TextBox>().Single(t => t.ToolTip as string == s)).ToArray();
        foreach (var (field, value) in fields.Zip(new[] { "6", "9", "100", "250" })) field.Text = value;
        await MeasureClick("7K ranges, immediate submit", "搜索");
        foreach (var field in fields) field.Clear();
        Console.WriteLine("7K keyword, from last edit");
        watch.Restart();
        Tree(window).OfType<TextBox>().Single(t => AutomationProperties.GetName(t).StartsWith("搜索歌名")).Text = "Camellia";
        await prepared.Task.WaitAsync(TimeSpan.FromSeconds(90));
        await Task.Delay(100);
        await MeasureClick("7K keyword, submit after preparation", "搜索");
        if (vm.Tracker is not { Requests: 0, CacheHits: 1 }) throw new Exception("Prepared lookup was not reused");
        window.Close();
    }
}
