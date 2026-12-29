namespace Mania;

public partial class MainView
{
    readonly Dictionary<Job, (ProgressBar bar, TextBlock label)> progress = [];
    int taskPage;
    bool showLastImport;
    void PauseDownloads()
    {
        EndSeries();
        vm.PauseAll();
    }
    void DeleteHistory(IReadOnlyList<Job> records, bool clear = false)
    {
        var dialog = Modal(this, clear ? "清空历史记录" : "删除历史记录", 450);
        dialog.MinHeight = 0;
        dialog.SizeToContent = SizeToContent.Height;
        dialog.ResizeMode = ResizeMode.NoResize;
        var title = clear ? $"清空全部 {records.Count:N0} 条历史记录？" : "删除这条历史记录？";
        var body = Col(T(title, 19, Light, true));
        if (!clear)
        {
            var job = records[0];
            var song = string.IsNullOrWhiteSpace(job.Map.Artist) ? job.Map.Title : $"{job.Map.Title}    ·    {job.Map.Artist}";
            body.Children.Add(T(song, 14, Light).Tip(song).Space(0, 10));
        }
        body.Children.Add(Para("只删除历史记录，保留谱包和下载队列。已发送的谱包仍按原设置处理。").Space(0, 10));
        var confirm = Hot(clear ? "确认清空" : "确认删除", () => dialog.DialogResult = true);
        body.Children.Add(Dock(new Border(), Row(Flat("取消", dialog.Close), confirm.Space(8))).Space(0, 20));
        dialog.Content = body.Space(24, 22, 24, 22);
        if (dialog.ShowDialog() != true) return;
        ScrollViewer? TaskList() => LogicalTreeHelper.FindLogicalNode(content, "TaskList") as ScrollViewer;
        int page = taskPage;
        double offset = TaskList()?.VerticalOffset ?? 0;
        vm.DeleteHistory(records);
        if (!clear && taskPage == page && offset > 0) TaskList()?.ScrollToVerticalOffset(offset);
    }
    void UpdateProgress()
    {
        foreach (var (job, (p, t)) in progress)
        {
            var j = vm.ProgressFor(job);
            p.Value = j.Total > 0 ? 100d * j.Done / j.Total : 0;
            p.IsIndeterminate = (j.Sayo || j.Pack != null) && j.Total == 0;
            t.Text = p.IsIndeterminate ? j.Message : $"{p.Value:0}%   {j.Done / 1048576d:0.0} / {j.Total / 1048576d:0.0} MB   {j.Message}";
        }
    }
    void Tasks()
    {
        Detach(heading);
        bool history = tab == 4;
        progress.Clear();
        var list = Col();
        var tools = Row();
        var all = vm.Jobs.Where(j => history ? j.InHistory : j.InQueue).ToList();
        var saved = all.Where(j => j.State == "已保存" && File.Exists(j.Output)).ToList();
        all.Reverse();
        const string preserve = "导入到 lazer，保留原谱包。";
        if (history && all.Count > 1)
        {
            tools.Children.Add(Flat("清空历史", () => DeleteHistory(all, true), "\uE74D").Tip("删除所有页的历史记录，保留谱包和下载队列"));
        }
        else if (!history)
        {
            tools.Children.Add(Btn("重新匹配", () => _ = vm.Scan(), Soft, Light, "\uE72C").EnabledWhen(!vm.Scanning, "正在扫描谱库"));
            tools.Children.Add(Flat("全部暂停", PauseDownloads).EnabledWhen(seriesJob != null || all.Any(Session.CanPause), "没有可暂停的任务"));
            tools.Children.Add(Flat("全部继续", vm.ResumeAll).EnabledWhen(all.Any(Session.CanResume), "没有已暂停或失败的任务"));
            tools.Children.Add(Flat("本地文件夹",ChooseImportFolder).Tip("选择本地已授权谱包文件夹"));
            tools.Children.Add(Btn("选择 .osz 导入", ImportDialog).Tip(preserve).Space(9));
            all = all.OrderBy(j=>j.State switch { "获取中" or "导入中" or "重试中"=>0, "失败"=>1, "待导入" or "排队中"=>2, _=>3 }).ToList();
        }
        const string remove = "确认 lazer 收录全部难度后，自动删除本软件创建的原谱包。可在「软件设置 → 常规」关闭。";
        bool WillClean(Job j) => j.OriginalForImport(vm.Config, j.Output) != null;
        if (saved.Count > 1)
            tools.Children.Add(Hot($"导入已保存 ({saved.Count})", () => _ = vm.Import(saved.Select(j => (j.Output, (string?)j.Id)).ToList()))
                .Tip(saved.Any(WillClean) ? remove : preserve).Space(9));
        int pages = Math.Max(1, (all.Count + 39) / 40);
        taskPage = Math.Clamp(taskPage, 0, pages - 1);
        var pager = Row(T($"共 {all.Count} 组", 13, Muted, true));
        if (pages > 1)
        {
            pager.Children.Add(Flat("", () => { taskPage--; Tasks(); }, "\uE76B").Tip("上一页").EnabledWhen(taskPage > 0));
            pager.Children.Add(T($"{taskPage + 1} / {pages}", 12, Muted));
            pager.Children.Add(Flat("", () => { taskPage++; Tasks(); }, "\uE76C").Tip("下一页").EnabledWhen(taskPage + 1 < pages));
        }
        var toolbar = Dock(pager, tools);
        toolbar.Name = "TaskTools";
        var top = Col(heading, toolbar.Space(0, 0, 0, 14));
        if (!history)
        {
            var acquisition = AcquisitionPanel();
            acquisition.Name = "Acquisition";
            top.Children.Add(acquisition.Space(0,0,0,12));
            var sheets = all.Where(j => j.Sayo || j.WaitingAudio || j.WaitingPack).ToArray();
            if (vm.Config.SayoEnabled && sheets.Length > 0)
            {
                int expected = sheets.Sum(j => j.Requested.Append(j.Map.Id).Distinct().Count());
                int cached = sheets.Sum(j => j.SheetCount);
                var transfer = new ProgressBar { Height = 5, Maximum = Math.Max(1, expected), Value = cached,
                    Foreground = B(Blue), Background = B(Soft), BorderThickness = new Thickness(0) };
                top.Children.Add(Dock(transfer, T($"当前队列    谱面文本 {cached:N0} / {expected:N0} 张", 12, Light).Space(14)).Space(0,0,0,10));
            }
        }
        if (!history && all.Count > 0)
        {
            int done = all.Count(j => j.State is "已保存" or "待导入" or "导入中");
            int waiting = all.Count(j => j.Label == "待获取");
            int audio = all.Count(j => j.WaitingAudio);
            int packs = all.Count(j => j.WaitingPack);
            int failed = all.Count(j => j.State == "失败");
            var total = new ProgressBar { Height = 5, Maximum = all.Count, Value = done, Foreground = B(Pink), Background = B(Soft), BorderThickness = new Thickness(0) };
            top.Children.Add(Dock(total, T($"当前队列    已就绪 {done} / {all.Count}    待获取 {waiting}    待音频 {audio}    待完整包 {packs}    失败 {failed}", 12, Muted).Space(14)).Space(0,0,0,13));
        }
        if (!history && vm.LastImport is { Groups: > 0 } report)
        {
            var summary = T(report.Summary, 12, Muted).Tip(report.Summary);
            summary.Visibility = showLastImport ? Visibility.Visible : Visibility.Collapsed;
            var toggle = Flat("上次全部导入", () =>
            {
                showLastImport = !showLastImport;
                summary.Visibility = showLastImport ? Visibility.Visible : Visibility.Collapsed;
            }, "\uE81C").Tip("展开或收起上一次批量导入的统计");
            top.Children.Add(Dock(summary, null, toggle).Space(0, 0, 0, 6));
        }
        if (all.Count == 0)
        {
            var empty = Col(T(history ? "暂无历史记录" : "队列为空", 19, Light, true), Para(history ? "已保存、已发送和取消的任务会显示在这里。" : "在谱面搜索中选择谱面加入队列。已发送的任务可在历史记录中查看。").Space(0, 9),
                Btn("去选谱", () => Navigate(0)).Space(0, 17));
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            list.Children.Add(empty.Space(0, 85));
        }
        foreach (var j in all.Skip(taskPage * 40).Take(40))
        {
            var actions = Row();
            if (!history)
            {
                if (Session.CanPause(j))
                    actions.Children.Add(Flat("暂停", () => vm.Pause(j)));
                if (j.State == "待获取" && j.Map.Set>0)
                {
                    if (j.WaitingAudio || j.WaitingPack)
                    {
                        actions.Children.Add(Flat("键型分析", () => ShowDownloadedChart(j)));
                        actions.Children.Add(Flat("谱面目录", () => OpenSheetFolder(j)));
                    }
                    if(vm.Config.Game!="" && !j.WaitingAudio && !j.WaitingPack)
                        actions.Children.Add(Btn("在 lazer 打开",()=>ShowOfficial(DownloadTarget(j),true),Soft,Pink,"\uE768")
                            .Tip("打开游戏内的谱面详情，请在游戏里点下载"));
                    actions.Children.Add(Flat("官网",()=>ShowOfficial(DownloadTarget(j),false),"\uE8A7")
                        .Tip("打开 osu! 官方谱面页，在浏览器中登录并选择下载。默认自动接收系统下载目录中的匹配谱包"));
                }
                if (CanDownload(j) && j.State != "排队中")
                    actions.Children.Add(Flat(j.Pack == null ? "下载" : "换源", () => OpenPackDialog([DownloadTarget(j)], previous: j.Pack)));
                if (j.State is "失败" or "已暂停")
                    actions.Children.Add(Flat(j.State == "失败" ? "重试" : "继续", () => vm.Resume(j)));
                if (!j.Finished && j.State != "导入中")
                    actions.Children.Add(Flat("取消", () => vm.Pause(j, true)));
            }
            if (j.State is "已保存" or "已确认" or "已发送" && File.Exists(j.Output))
            {
                actions.Children.Add(Flat("打开目录", () => Open(Path.GetDirectoryName(j.Output)!)));
                actions.Children.Add(Btn("导入", () => _ = vm.Import([(j.Output, j.Id)])).Tip(WillClean(j) ? remove : preserve));
            }
            if (history)
                actions.Children.Add(Flat("删除", () => DeleteHistory([j]), "\uE74D").Tip("只删除这条历史记录，保留谱包和下载队列").Space(6));
            var message = j.State == "已暂停" && j.BrowserBatchId.HasValue
                ? "同批谱包会等此任务继续。无需此组可点「取消」。" : j.Message;
            var text = Col(T($"{j.Map.Title}    ·    {j.Map.Artist}", 15, Light, true).Tip(j.Output),
                T($"{j.ModeLabel}    {j.When}    /    谱面组 {(j.Map.Set > 0 ? j.Map.Set : "本地")}    {message}", 12, Muted).Space(0, 6).Tip(message));
            if (j.State == "获取中")
            {
                var p = new ProgressBar { Maximum = 100, Height = 4, Foreground = B(Pink), Background = B(Input), BorderThickness = new Thickness(0) };
                var status = T("", 12, Muted);
                text.Children.Add(p.Space(0, 8));
                text.Children.Add(status.Space(0, 6));
                progress[j] = (p, status);
            }
            var label = Pill(j.Label, j.State == "失败" ? Pink : j.Finished ? Green : Gold);
            label.MinWidth = 68;
            list.Children.Add(Box(Dock(text, actions, label.Space(0, 0, 14)), Ui.Panel, 16).Space(0, 0, 6, 7));
        }
        UpdateProgress();
        int deferred = all.Count(j => j.State == "待导入" && vm.ImportAfterDownloads(j));
        var msg = history ? "“已发送”表示已交给游戏。“已确认”表示已识别谱面文件，最终结果请在游戏中查看。" :
            all.Count == 0 ? "也可以点「选择 .osz 导入」，手动导入本地谱包。" :
            deferred > 0 ? $"已有 {deferred:N0} 组待导入，全部下载完成后会一起发送给 lazer。" :
            all.Any(j => j.Pack != null) ? "谱包按确认下载时的选项处理。下载失败时，可悬停查看原因或点击「换源」。" :
            vm.Config.SayoEnabled && vm.Jobs.Any(j => j.WaitingAudio || j.WaitingPack) ?
                "可点「下载谱包」获取 .osz，或在「仅 .osu」中指定本地音频目录。" :
            vm.Jobs.Any(j => j.ImportWhenReady && !j.Finished) ? vm.Config.ImportAfterDownloads
                ? "队列下载结束后，校验通过的谱包会一起发送给 lazer。"
                : $"全部导入每批最多发送 {Lazer.BatchSize} 组。全部暂停会暂停尚未发送的批次和待匹配的导入任务。" :
            vm.Config.Library == "" && !vm.Config.Remote.Enabled ? "点「下载谱包」批量选择来源，或在单条任务中点「下载」。" : vm.Config.AutoImport ? "获取完成后自动发送给 lazer" : "仅保存文件，稍后可批量导入";
        if (!history && all.Count(j => j.State == "获取中") is > 0 and var downloading)
            msg = $"正在下载 {downloading} 组  ·  并发上限 {vm.Config.ConcurrentDownloads} 组    {msg}";
        var tasks = Scroll(list);
        tasks.Name = "TaskList";
        content.Content = Frame(tasks, top, Para(msg).Space(0, 12)).Space(26, 22, 26, 20);
    }
    void ShowDialogTest(Action open, string name)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            var dialog = OwnedWindows.Cast<Window>().FirstOrDefault();
            if (dialog?.Content is not FrameworkElement el)
                return;
            try
            {
                if (name == "pack-confirm" && packSelector != null && packConfirm != null)
                {
                    packSelector.SelectedItem = "osu.direct";
                    packConfirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return;
                }
                var bmp = new RenderTargetBitmap((int)dialog.ActualWidth, (int)dialog.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                var surface = new DrawingVisual();
                using (var dc = surface.RenderOpen())
                {
                    dc.DrawRectangle(B(Bg), null, new Rect(0,0,dialog.ActualWidth,dialog.ActualHeight));
                    dc.DrawRectangle(new VisualBrush(el), null, new Rect(el.Margin.Left,el.Margin.Top,el.ActualWidth,el.ActualHeight));
                }
                bmp.Render(surface);
                if (name == "pack" && packSelector is { } selector)
                {
                    if (selector.Items.Count != 7 || selector.SelectedIndex != 0) throw new Exception("下载源列表不正确");
                    for (int i = 6; i >= 0; i--) selector.SelectedIndex = i;
                    var popup = (System.Windows.Controls.Primitives.Popup)selector.Template.FindName("PART_Popup", selector);
                    var drop = (FrameworkElement)popup.Child;
                    drop.Opacity = 0;
                    selector.IsDropDownOpen = true;
                    await Task.Delay(240);
                    if (!popup.IsOpen || drop.ActualHeight < 100 || drop.ActualWidth < 100)
                        throw new Exception("下载源菜单未正确展开");
                    var pos = selector.TranslatePoint(new Point(0, selector.ActualHeight), el);
                    var open = new RenderTargetBitmap(bmp.PixelWidth, bmp.PixelHeight, 96, 96, PixelFormats.Pbgra32);
                    var content = new DrawingVisual();
                    using (var dc = content.RenderOpen())
                    {
                        dc.DrawImage(bmp, new Rect(0, 0, bmp.Width, bmp.Height));
                        drop.Opacity = 1;
                        dc.DrawRectangle(new VisualBrush(drop), null, new Rect(pos.X, pos.Y, drop.ActualWidth, drop.ActualHeight));
                    }
                    open.Render(content);
                    selector.IsDropDownOpen = false;
                    var menu = new PngBitmapEncoder();
                    menu.Frames.Add(BitmapFrame.Create(open));
                    using var output = File.Create(Path.Combine(preview!, "pack-menu.png"));
                    menu.Save(output);
                }
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using var stream = File.Create(Path.Combine(preview!, name + ".png"));
                png.Save(stream);
            }
            finally
            {
                if (name == "sayo-start" && sayoStart is { IsLoaded: true } button)
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (dialog.IsVisible) dialog.Close();
            }
        };
        timer.Start();
        open();
        timer.Stop();
    }
    async Task Preview()
    {
        async Task Save(string name)
        {
            await Task.Delay(420);
            UpdateLayout();
            var bmp = new RenderTargetBitmap((int)shell.RenderSize.Width, (int)shell.RenderSize.Height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(shell);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = File.Create(Path.Combine(preview!, name + ".png"));
            png.Save(stream);
        }
        if (App.FourCheck)
        {
            await FourWindowTest(Save);
            return;
        }
        if (App.PackCheck)
        {
            await vm.Scan();
            vm.Jobs.Add(new Job { Map = new Chart { Set = 2524578, Id = 5575749, Keys = 7,
                Title = "DIMENSION TRAVERSE! (Short Ver.)", Artist = "Neko Hacker feat. mochari" } });
            Navigate(1);
            await Save("pack-queue");
            if (packButton is not { IsLoaded: true }) throw new Exception("未加载下载谱包按钮");
            ShowDialogTest(() => packButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), "pack");
            if (!File.Exists(Path.Combine(preview!, "pack-menu.png")) || vm.Jobs[0].Pack != null || vm.Sent.Count > 0)
                throw new Exception("下载源菜单或取消操作异常");
            Width = 930; Height = 615;
            await Save("pack-compact");
            // Confirm with a local, synthetic package to exercise the real button
            // and the save-only path without contacting any external mirror.
            Directory.CreateDirectory(vm.Config.Destination);
            var path = Path.Combine(vm.Config.Destination, "2524578.osz");
            using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(zip.CreateEntry("test.osu").Open());
                writer.WriteLine("""
                    osu file format v14
                    [General]
                    Mode:3
                    [Metadata]
                    BeatmapID:5575749
                    BeatmapSetID:2524578
                    Title:Test
                    [Difficulty]
                    CircleSize:7
                    [HitObjects]
                    50,192,100,1,0,0:0:0:0:
                    90,192,500,1,0,0:0:0:0:
                    """);
            }
            ShowDialogTest(() => packButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), "pack-confirm");
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (vm.Jobs[0].State is "排队中" or "获取中") await Task.Delay(50, stop.Token);
            if (vm.Jobs[0].State != "已保存" || vm.Jobs[0].Output != path || vm.Sent.Count != 0 ||
                vm.Store.LoadSettings().LastPack is not { Provider: "osudirect", Import: false })
                throw new Exception("确认下载或保存选项异常");
            Navigate(0);
            await Save("pack-search");
            File.WriteAllText(Path.Combine(preview!, "done.txt"), "Pack UI | 7 sources | verified dropdown, cancel and confirm with cached fixture | no external download or launch");
            Close();
            return;
        }
        if (App.SayoCheck)
        {
            // Exercise each selected source in isolation.
            var source = vm.Config.ChartSource;
            await vm.Scan();
            if (!vm.Scanned || vm.Jobs.Count != 0) throw new Exception("SayoBot 隔离目录异常");
            var job = new Job
            {
                Map = new Chart { Id = 5575749, Set = 2524578, Keys = 7, Title = "DIMENSION TRAVERSE! (Short Ver.)",
                    Artist = "Neko Hacker feat. mochari" },
                Requested = [5575749], ImportWhenReady = true
            };
            vm.Jobs.Add(job);
            Navigate(1);
            await Task.Delay(350);
            if (sayoButton == null || !sayoButton.IsLoaded) throw new Exception("SayoBot 按钮未加载");
            ShowDialogTest(() => sayoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), "sayo-start");
            using var cutoff = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            while (job.State is "排队中" or "获取中" or "重试中") await Task.Delay(80, cutoff.Token);
            if (!job.WaitingAudio || vm.Sent.Count != 0 || File.Exists(job.Output) || vm.Store.LoadSettings().ChartSource != source)
                throw new Exception($"{source} 窗口下载失败 · {job.Label} {job.Message}");
            await Save("sayo-result");
            await vm.Scan();
            var chart = vm.Index.Maps.Single(c => c.Id == job.Map.Id);
            if (vm.Index.Has(chart) || chart.Analysis is not { Count: > 0 } || chart.Keys != 7)
                throw new Exception("SayoBot 缓存分析异常");
            ShowDialogTest(() => Details(chart), "sayo-analysis");
            if (!File.Exists(Path.Combine(preview!, "sayo-analysis.png"))) throw new Exception("未显示分析");
            File.WriteAllText(Path.Combine(preview!, "done.txt"),
                $"{source} UI | clicked batch download | verified {chart.Set}/{chart.Id} 7K | {chart.Analysis!.Count} notes | no submission | analysis dialog ok");
            Close();
            return;
        }
        if (src == "本地谱库" && vm.Config.Secret != "")
        {
            Navigate(7);
            async Task WaitPlayer()
            {
                while (playerRequest!=null) await Task.Delay(30);
                if (player==null || playerError!="" || trendError!="" || bestError!="" || recentError!="")
                    throw new Exception($"个人数据查询失败 {playerError} {trendError} {bestError} {recentError}");
                if (bestPlays==null || recentPlays==null || historyPoints==null ||
                    bestPlays.Concat(recentPlays).Any(p=>p.Keys!=playerKeys))
                    throw new Exception("成绩键数与当前分组不符");
            }
            await WaitPlayer();
            var log = new List<string> { $"Player UI | key modes {player!.Modes.Count} | default {playerKeys}K | skills and history ok | scores ok" };
            await Save("player");
            showMsd = true;
            playerRecent = true;
            playerAxis = historyPoints!.SelectMany(p=>p.Ratings.Keys).FirstOrDefault(s=>s!="Overall") ?? HistoryOverall;
            DrawCharts();
            DrawScores();
            await Save("msd");
            playerScroll.ScrollToEnd();
            await Save("recent");
            playerScroll.ScrollToHome();
            if (player.Modes.Count > 1)
            {
                var other = player.Modes.Keys.First(k=>k!=playerKeys);
                await LoadPlayer(playerOverride,other);
                await WaitPlayer();
                if (playerKeys!=other) throw new Exception("切换键数失败");
                Width=930; Height=615;
                await Save("compact-player");
                log.Add("Player UI | switch key count and compact layout ok");
            }
            var original = player!.Id;
            await LoadPlayer(original.ToString());
            await WaitPlayer();
            if (player!.Id!=original || vm.Store.Read("player-account","") != original.ToString())
                throw new Exception("切换数字 ID 失败");
            var secret = vm.Config.Secret;
            vm.Config.Secret = "";
            await LoadPlayer("");
            if (player != null || !playerError.Contains("密钥")) throw new Exception("缺少密钥时仍显示之前的账号");
            vm.Config.Secret = secret;
            log.Add("Player UI | account by ID, saved override and missing key ok");
            Navigate(0);
            if (playerRequest!=null) throw new Exception("离开页面未取消请求");
            File.WriteAllLines(Path.Combine(preview!,"done.txt"),log);
            Close();
            return;
        }
        if (src == "Mania Tracker")
        {
            await WaitFilter();
            if (Tracker is not { Loaded: > 0 } tracker) throw new InvalidDataException(vm.Notice);
            var log = new List<string>();
            async Task CheckPage(int page)
            {
                if (pageInput == null || jumpButton == null) throw new Exception("缺少跳页控件");
                pageInput.Text = page.ToString();
                jumpButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (vm.Searching || filtering) await Task.Delay(50);
                if (tracker.Current + 1 != page || vm.Notice != "" || pageRows.Length == 0 || pageInput.Text != page.ToString())
                    throw new Exception($"跳转失败 {page} · {vm.Notice}");
                var sets = tracker.PageSets();
                if (pageRows.Any(i=>!sets.Contains(vm.Results[i].Set))) throw new Exception("跨页混入谱面");
                vm.Select(pageRows[0],false,true,pageRows);
                Mark();
                log.Add($"page {page}/{tracker.PageCount} | sets {sets.Count} | rows {pageRows.Length} | selected {vm.Selected.Count} | requests {tracker.Loaded}");
                await Task.Delay(1700);
                await Save("tracker-" + page);
            }
            await CheckPage(1);
            await CheckPage(2);
            await CheckPage(9);
            scroll.ScrollToEnd();
            for (int i=0; i<16 && alreadyRendered<pageRows.Length; i++) { await Task.Delay(100); scroll.ScrollToEnd(); }
            if (alreadyRendered != pageRows.Length) throw new Exception("未显示全部难度行");
            await CheckPage(tracker.PageCount);
            if (vm.Selected.Count != 4) throw new Exception("跨页选择丢失");
            Width = 930; Height = 615;
            await Save("compact");
            await CheckPage(1);
            if(vm.Selected.Count!=3) throw new Exception("返回首页后选择状态错误");
            // Test the actual button on a smaller live query with no launcher or user file sources.
            Width = 1340; Height = 872;
            draft = new Filter { Stars = new(5.00, 5.05) };
            loStar = null!;
            FilterPanel();
            Run();
            while (vm.Searching || filtering) await Task.Delay(30);
            var subset = Tracker ?? throw new Exception("缺少测试查询");
            if (subset.Total is < 49 or > 800 || vm.Selected.Count > 0 || importAllButton == null)
                throw new Exception($"Tracker 测试查询数量异常 {subset.Total} · {vm.Notice}");
            await Save("import-all");
            importAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Save("import-preparing");
            while (bulkStop != null || vm.Searching || filtering) await Task.Delay(30);
            var matches = vm.Remote.Where(vm.Applied.Match).ToList();
            var sets = matches.Select(c => c.Set).Distinct().Count();
            if (vm.More || tab != 1 || vm.LastImport?.Matches != matches.Count || sets <= 24 ||
                vm.Jobs.Count != sets || vm.Jobs.Any(j => j.State != "待获取" || !j.ImportWhenReady) || vm.Sent.Count != 0)
                throw new Exception($"全部导入窗口检查失败 · {vm.Notice} · {flash.Text} · {vm.Jobs.Count}/{sets}");
            log.Add($"bulk UI | server sets {subset.Total} | pages {subset.PageCount} | batches {subset.Loaded} | selected 0 | matching charts {matches.Count} | waiting sets {sets} | submitted 0");
            await Save("import-queue");
            if (sayoButton==null || !sayoButton.IsLoaded)throw new Exception("SayoBot button missing");
            ShowDialogTest(()=>sayoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), "sayo");
            if (!File.Exists(Path.Combine(preview!,"sayo.png")))throw new Exception("No SayoBot dialog");
            if (networkButton==null || !networkButton.IsLoaded)throw new Exception("Connection button missing");
            ShowDialogTest(()=>networkButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), "network");
            if (!File.Exists(Path.Combine(preview!,"network.png")))throw new Exception("No network dialog");
            Width=930; Height=615;
            await Save("compact-queue");
            log.Add("Network UI | queue, SayoBot, WebDAV settings and compact layout ok");
            File.WriteAllLines(Path.Combine(preview!,"done.txt"), log);
            Close();
            return;
        }
        await Task.Delay(4500);
        await Save("first");
        while (vm.Scanning)
            await Task.Delay(300);
        await WaitFilter();
        order = "键型优先";
        Recalculate();
        await WaitFilter();
        vm.Pick(4, false);
        Mark();
        await Task.Delay(4000);
        await Save("search");
        if (vm.Results.Count > 0)
        {
            var selected = vm.Results.First();
            Favorite(selected);
            await Save("favorite");
            Favorite(selected);
            ShowDialogTest(() => Details(selected), "detail");
            ShowDialogTest(Advanced, "advanced");
            ShowDialogTest(() => SavePreset(-1), "preset");
        }
        cards = true;
        Render();
        await Save("cards");
        cards = false;
        foreach (int i in new[] { 2, 3, 1, 4, 5, 6, 0 })
        {
            Navigate(i);
            await WaitFilter();
            await Save("screen" + i);
        }
        var initialCount = vm.Results.Count;
        Navigate(2);
        draft = new Filter { Stars = new(5,6.5), Bpm = new(160,220), Role = "主键型", Include = ["Chordstream"], Exclude = ["LN","SV"] };
        loStar = null!;
        FilterPanel();
        Run();
        await WaitFilter();
        int exercise = vm.Results.Count;
        if (vm.Results.Any(c => !vm.Applied.Match(c))) throw new InvalidDataException("本地筛选结果不一致");
        vm.Pick(3,true);Mark();
        await Task.Delay(2200);
        await Save("practice");
        Width = 930;
        Height = 615;
        await Save("small");
        File.WriteAllText(Path.Combine(preview!, "done.txt"), $"remote {vm.Remote.Count}, visible {initialCount}, local {vm.Index.Maps.Count}, exercise {exercise}, selected {vm.Selected.Count}, {vm.Notice}");
        Close();
    }
}
