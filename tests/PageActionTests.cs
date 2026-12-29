using Mania;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

static class PageActionTests
{
    static IEnumerable<DependencyObject> Tree(DependencyObject root)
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
                    try { await Verify(window, vm, installed, check); check(launches == 1, "only one simulated game launch"); done.TrySetResult(); }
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

    static async Task Verify(MainView window, Session vm, Chart installed, Action<bool, string> check)
    {
        IEnumerable<Button> Buttons() => Tree(window).OfType<Button>().Where(b => b.IsVisible);
        Button? Find(string text) => Buttons().FirstOrDefault(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == text));
        Button ButtonFor(string text) => Find(text) ?? throw new Exception("Missing " + text);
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
        async Task Dialog(string label, Action<Window> inspect)
        {
            var read = window.Dispatcher.InvokeAsync(() =>
            {
                var dialog = window.OwnedWindows.OfType<Window>().Single();
                try { inspect(dialog); } finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Hit(label);
            await read;
        }
        await vm.Scan();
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
        Hit("本地谱库");
        await Wait(() => vm.Results.Count == 1);
        Hit("全选结果");
        check(new[] { "加入队列", "下载所选", "导入所选", "全部导入" }.All(label => !ButtonFor(label).IsEnabled),
            "installed results cannot create empty jobs");
        check(Tree(window).OfType<TextBlock>().Any(t => t.Text.EndsWith("均已安装")), "selection explains why installed-only actions are disabled");
        await Dialog("高级筛选", dialog =>
        {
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
        await Dialog("保存当前筛选", d => check(Tree(d).OfType<TextBlock>().Any(t => t.Text.Contains("4K")), "preset dialog summarizes conditions"));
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
