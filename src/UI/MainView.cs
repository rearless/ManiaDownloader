using System.Windows.Controls.Primitives;
namespace Mania;

public partial class MainView : Window
{
    readonly Session vm;
    readonly CoverCache covers;
    readonly string? preview;
    readonly ContentControl content = new(), nav = new(), heading = new(), filters = new(), results = new(), bar = new(), resultTop = new();
    readonly TextBlock scanLabel = T("", 11, Muted), queueLabel = T("", 12, Pink, true), flash = T("", 13, Light, true);
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly Grid shell = new();
    readonly ScrollViewer scroll = Scroll(new Border());
    readonly TextBox keyword = Edit(), quantity = Edit("10", 54);
    readonly List<(Border row, TextBlock mark, Chart c, Button listen)> visible = [];
    readonly string[] sources = ["公开目录", OsuAccount.Source, "Mania Tracker", "授权文件库", "本地谱库"];
    const int Size = 24;
    const int FilterPage = 0, SearchPage = 12, AccuracyPage = 13;
    int tab, selectedPreset = -1, autoPick;
    bool cards, wasSearching;
    string order = "综合排序", src;
    Filter draft = new();
    readonly string[] titles = ["谱面筛选", "下载队列", "本地谱库", "我的收藏", "历史记录", "筛选预设", "软件设置", "我的数据", "osu! 账号", "回放录制", "PP 图推荐", "好友聊天", "谱面搜索", "ACC 换算"];
    AccuracyView? accuracyView;
    PpView? ppView;
    MusicPage? musicPage;
    readonly ContentControl miniMusic = new();
    bool heartView;
    bool Music => tab == 3 && !heartView;
    internal ReplayPage? ReplayView { get; private set; }
    string Current => tab == 2 ? "本地谱库" : tab == 3 ? "我的收藏" : src;
    bool Browser => tab is FilterPage or 2 || tab == 3 && heartView;
    bool Local => Current is "授权文件库" or "本地谱库" or "我的收藏";

    // Run before WPF builds the window's controls so the first connection can
    // overlap construction, layout and the home page's initial render.
    static Onboarding BeginWorkspace(Session model, string? previewPath)
    {
        if (previewPath != null) return new() { Entered = true, Automatic = false };
        var state = model.Store.Read("onboarding", new Onboarding());
        if (state.Entered || model.Osu.Connected) _ = model.PrepareTrackerStartup();
        return state;
    }

    public MainView(Session model, string? previewPath) : this(model, previewPath, BeginWorkspace(model, previewPath)) { }

    MainView(Session model, string? previewPath, Onboarding state)
    {
        vm = model;
        onboarding = state;
        ApplyAppearance(this, vm.Config.Appearance);
        preview = previewPath;
        covers = new(vm.Store);
        src = vm.Config.Source;
        draft = vm.Applied with { Keys = vm.Config.PreferredKeys == 4 ? 4 : 7 };
        vm.Applied = draft with { };
        Title = "Mania Downloader";
        StyleWindow(this);
        Width = Math.Min(1376, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(900, SystemParameters.WorkArea.Height * .94);
        MinWidth = 780;
        MinHeight = 510;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (preview != null)
        {
            ShowActivated = false;
            ShowInTaskbar = false;
            Width = 1340;
            Height = 872;
        }
        sidebarCollapsed = vm.Store.Read("sidebar-collapsed", false);
        nav.Width = sidebarCollapsed ? NarrowSidebar : WideSidebar;
        var sidebar = Box(nav, Side, 0, 0);
        sidebar.BorderBrush = B(Line);
        sidebar.BorderThickness = M(0, 0, 1);
        shell.Background = B(Bg);
        shell.Children.Add(Dock(content, null, sidebar));
        var toast = Box(flash, Line, 14);
        toast.HorizontalAlignment = HorizontalAlignment.Center;
        toast.VerticalAlignment = VerticalAlignment.Bottom;
        toast.Margin = M(0, 0, 0, 80);
        toast.Visibility = Visibility.Collapsed;
        toast.MaxWidth = 740;
        flash.TextWrapping = TextWrapping.Wrap;
        toastTimer.Tick += (_, _) => { toast.Visibility = Visibility.Collapsed; toastTimer.Stop(); };
        shell.Children.Add(toast);
        filters.Name = "Filters";
        bar.Name = "Selection";
        scroll.Name = "Charts";
        vm.Alert += s => { flash.Text = s; toast.Visibility = Visibility.Visible; toastTimer.Stop(); toastTimer.Start(); };
        vm.Changed += Refresh;
        vm.ScanProgress += () => { scanLabel.Text = vm.ScanStatus; scanLabel.ToolTip = vm.ScanStatus; };
        SizeChanged += (_, _) =>
        {
            double scale = Math.Min(1, Math.Min((ActualWidth - 16) / 1110, (ActualHeight - 36) / 640));
            shell.LayoutTransform = new ScaleTransform(Math.Max(.5, scale), Math.Max(.5, scale));
            if (cards && Browser && IsLoaded)
                Dispatcher.BeginInvoke(() => Render());
        };
        scroll.ScrollChanged += (_, _) =>
        {
            resultTop.Margin = M(0, 0, scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible ? 10 : 0);
            // A layout pass can leave a short scroll buffer. Only extend it
            // on actual scrolling, or if the rows cannot fill the viewport.
            if (Browser && scroll.ViewportHeight > 0 && (scroll.ScrollableHeight <= 0 ||
                scroll.VerticalOffset > 0 && scroll.ScrollableHeight - scroll.VerticalOffset < 260))
                addRows?.Invoke();
        };
        WatchFilterInput(keyword);
        trackerPause.Tick += (_, _) => PrepareTrackerInput();
        PreviewKeyDown += (_, e) =>
        {
            if (Content != shell) return;
            if (guide != null) { guide.HandleKey(e); return; }
            if (e.Key == Key.F1 && bulkStop == null)
            {
                e.Handled = true;
                ShowGuide();
                return;
            }
            if (settingsPanel != null)
            {
                if (e.Key == Key.Escape)
                {
                    settingsPanel.RequestClose();
                    e.Handled = true;
                }
                return;
            }
            if (bulkStop != null)
            {
                if (e.SystemKey == Key.F4) return;
                if (e.Key == Key.Escape) bulkStop.Cancel();
                e.Handled = true;
                return;
            }
            if (tab == 9) ReplayView?.HandleKey(e);
            if (Music) musicPage?.HandleKey(e);
            if ((Browser || tab == SearchPage) && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
            {
                var field = officialQuery ?? keyword;
                field.Focus();
                field.SelectAll();
                e.Handled = true;
                return;
            }
            if (!Browser)
                return;
            if (e.Key == Key.Escape && songPreview != null)
            {
                StopSongPreview();
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A && Keyboard.FocusedElement is not TextBox)
            {
                SelectAll();
                e.Handled = true;
            }
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        int ticks = 0;
        timer.Tick += async (_, _) =>
        {
            if (tab == 1)
                UpdateProgress();
            ticks++;
            if (ticks % 5 == 0 && preview==null) _=vm.CheckArrivals();
            if (preview==null) FollowOfficial();
            if (ticks % 9 == 0 && vm.Sent.Count > 0)
                try
                {
                    await vm.Confirm();
                }
                catch (IOException) { }
        };
        if (preview == null) Closing += AskBeforeClosing;
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) return;
            CancelTrackerPreparation();
            StopSongPreview();
        };
        Closed += (_, _) =>
        {
            updateStop?.Cancel();
            searchWall?.Cancel();
            pendingUpdate?.Dispose();
            StopSongPreview();
            timer.Stop();
            toastTimer.Stop();
            StopPlayer();
            StopOsu();
            chatView?.Dispose();
            ppView?.Cancel();
            musicPage?.Dispose();
            ReplayView?.Dispose();
            bulkStop?.Cancel();
            CancelTrackerPreparation();
            vm.CancelSearch();
            vm.StopTransfers();
            if (Content == shell) vm.SaveJobs();
        };
        Content = onboarding.Entered || vm.Osu.Connected ? shell : Welcome(StartWorkspace);
        Loaded += async (_, _) => { if (Content == shell) await StartWorkspace(); };
        async Task StartWorkspace()
        {
            Content = shell;
            if (!onboarding.Entered)
            {
                onboarding.Entered = true;
                SaveOnboarding();
                if (!vm.Osu.Connected && src == OsuAccount.Source) src = "公开目录";
            }
            timer.Start();
            Navigate(preview == null ? SearchPage : FilterPage, refreshSource: false);
            if (preview == null && PendingUpdate.CanInstall && vm.Config.CheckUpdates) _ = CheckUpdates();
            if(preview==null) vm.WatchGame();
            if (vm.Config.AutoScan)
                _ = vm.Scan();
            if (preview != null)
            {
                await vm.Search(draft, src);
                await Preview();
            }
        }
    }
    bool NeedsExitWarning => ReplayView?.Exporting == true || settingsPanel?.HasChanges == true;

    void AskBeforeClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (Content != shell || App.EndingSession || e.Cancel) return;
        if (installingUpdate) { e.Cancel = true; return; }
        var action = exitingFromTray ? CloseAction.Exit : vm.Config.OnClose;
        if (action == CloseAction.MinimizeToTray)
        {
            e.Cancel = true;
            WindowState = WindowState.Minimized;
            return;
        }
        if (action == CloseAction.Exit && !NeedsExitWarning) return;
        e.Cancel = true;
        var dialog = Modal(this, "要最小化还是退出软件？", 450);

        bool minimize = false;
        var cancel = Flat("取消", dialog.Close);
        var hide = Hot(trayAvailable ? "最小化到托盘" : "最小化", () => { minimize = true; dialog.Close(); }, "\uE921");
        var exit = Btn("退出软件", () => dialog.DialogResult = true, h: hide.Height);
        hide.MinWidth = exit.MinWidth = 128;
        cancel.Height = hide.Height;
        hide.IsDefault = true;
        var message = trayAvailable ? "最小化后下载会继续，双击托盘图标可恢复窗口。" : "最小化到任务栏后，下载会继续。";
        message += "\n退出会保存队列，下次打开时可手动继续下载。";
        if (ReplayView?.Exporting == true) message += "\n最小化后会继续导出录制。退出会取消正在导出和等待中的任务。";
        if (settingsPanel?.HasChanges == true) message += "\n退出会放弃尚未保存的设置。";
        cancel.HorizontalAlignment = HorizontalAlignment.Left;
        if (dialog.ShowModal(Para(message), Dock(cancel, Row(hide, exit.Space(10))))) e.Cancel = false;
        else if (minimize) WindowState = WindowState.Minimized;
    }
    void Say(string s)
    {
        flash.Text = s;
        ((Border)flash.Parent).Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Start();
    }
    void Refresh()
    {
        if (bulkStop != null) { ShowImportProgress(); return; }
        scanLabel.Text = vm.ScanStatus;
        scanLabel.ToolTip = vm.ScanStatus;
        var pending = vm.Jobs.Count(j => !j.Finished);
        queueLabel.Text = pending > 0 ? pending.ToString() : "";
        bool updating = wasSearching && vm.Searching;
        wasSearching = vm.Searching;
        if (updating && Tracker is { Incoming: not null } incoming)
        {
            if (incoming != indexedTracker || indexedSearchVersion != vm.SearchVersion || previewRows.Count == 0) Recalculate();
            return;
        }
        // A local page change needs only the already sorted indexes for its sets.
        if (!filtering && Tracker is { } current && current == indexedTracker &&
            current.Loaded == indexedBatches && current.Current != renderedPage)
        {
            Render();
            return;
        }
        if (vm.Searching && Tracker is {Loaded: > 0} tracker && Browser)
        {
            if (!updating) { Header(); FilterPanel(); BuildBar(); Mark(); }
            if (tracker.Counting)
            {
                // Publish the first matches and allow browsing while the remaining
                // batches are counted. Keep the scroll position on unchanged pages.
                if (tracker != indexedTracker || pageRows.Any(i => i >= vm.Results.Count) ||
                    !tracker.PageSets().SetEquals(pageRows.Select(i => vm.Results[i].Set)))
                    Recalculate();
                if (countingNext != null) countingNext.IsEnabled = tracker.Current + 1 < tracker.AvailablePages;
            }
            ShowBatchStatus();
            return;
        }
        if (updating && vm.Notice != lastNotice && vm.RemotePage > 0 && Browser)
        {
            if (tab == FilterPage)
                ShowBatchStatus();
            lastNotice = vm.Notice;
            return;
        }
        lastNotice = vm.Notice;
        if (Browser)
        {
            Header();
            FilterPanel();
            Recalculate();
        }
        if (tab is 1 or 4)
            Tasks();
        if (tab == 10) ppView?.CheckLibrary();
    }
    string lastNotice = "";
    // Keys persisted in user profiles are independent of page numbers and translations.
    static readonly (int Page, string Key, string Icon)[] sidebarItems =
    [
        (SearchPage, "search", "\uE721"), (FilterPage, "filters", "\uE9E9"),
        (1, "queue", "\uE896"), (3, "favorites", "\uEB51"),
        (AccuracyPage, "accuracy", "\uE8EF"), (9, "replay", "\uE714"), (7, "tracker", "\uE9D9"),
        (10, "pp", "\uE734"), (2, "library", "\uE8F1"),
        (8, "account", "\uE77B"), (11, "chat", "\uE8BD"), (4, "history", "\uE81C"), (5, "presets", "\uE74E"),
        (6, "settings", "\uE713")
    ];
    void LaunchGame()
    {
        if (!Lazer.IsExecutable(vm.Config.Game))
        {
            SettingsPage(PreferenceTab.Game);
            settingsPanel?.Error("未找到 osu! lazer。请选择 osu!.exe，保存后再点「启动游戏」。");
            return;
        }
        try
        {
            var result = vm.LaunchGame();
            if (result == GameLaunch.Started) Say("正在启动 osu! lazer…");
            if (result == GameLaunch.AlreadyRunning) Say("osu! lazer 已在运行，请从任务栏切换到游戏。");
        }
        catch (Exception ex) { Say("无法启动 osu! lazer：" + ex.Message); }
    }
    internal void PauseMusic() => musicPage?.Player.Pause();

    void UpdateMiniMusic()
    {
        miniMusic.Content = null;
        if (Music || musicPage?.Player.Current is not { } song) return;
        var player = musicPage.Player;
        var open = Flat("", () => Navigate(3)).Tip($"返回播放器 · {song.Title} / {song.Artist}");
        open.Content = T(song.Title, 12, Pink, true);
        open.HorizontalContentAlignment = HorizontalAlignment.Left;
        var toggle = Flat("", () =>
        {
            StopSongPreview();
            ReplayView?.Pause();
            player.Toggle();
        }, player.Playing ? "\uE769" : "\uE768").Tip(player.Playing ? "暂停音乐" : "继续播放音乐");
        toggle.Width = 42;
        miniMusic.Content = Box(Dock(open, null, toggle), Soft).Space(13, 5, 13, 3);
    }

    void Navigate(int n, bool refreshSource = true, bool hearts = false)
    {
        if (n == 6) { SettingsPage(); return; }
        if (settingsPanel != null) { settingsPanel.RequestClose(() => Navigate(n, refreshSource, hearts)); return; }
        if (tab == SearchPage && n == SearchPage) { officialQuery?.Focus(); return; }
        if (tab == 11 && n == 11) return;
        if (tab == 11) { chatView?.Dispose(); chatView = null; }
        if (tab == 7) StopPlayer();
        if (tab is 8 or SearchPage)
        {
            StopOsu();
            if (tab == SearchPage && searchWall != null) Detach(searchWall);
            officialQuery = null;
        }
        if (tab == 9) ReplayView?.Pause();
        if (tab == 10) ppView?.Cancel();
        if (n != tab || hearts != heartView)
        {
            // Keep the startup batch across the home page and the first
            // navigation to filters. Open checks credentials and the exact URL.
            if (!vm.TrackerCache.PreparingStartup) CancelTrackerPreparation();
            StopSongPreview();
            FadeIn(content);
            vm.Clear();
            vm.Page = 0;
            if (n != FilterPage)
                autoPick = 0;
        }
        foreach (var item in new FrameworkElement[] { heading, filters, scroll, resultTop, bar })
            Detach(item);
        previewDeck = null;
        tab = n;
        heartView = hearts;
        Navigation(revealPage: true);
        content.Content = null;
        if (n == SearchPage)
        {
            ShowBeatmapSearch();
            return;
        }
        bool openSource = refreshSource && n == FilterPage && !vm.Searching && src != vm.ActiveSource;
        void AttachBrowser() =>
            content.Content = Frame(WithPreviewDeck(Frame(scroll, resultTop)), Col(heading, filters), bar).Space(28, 24, 28, 13);
        if (openSource && src == "Mania Tracker")
        {
            // Search raises Changed on the dispatcher, including for a
            // prepared result. Let Refresh build the filter and list once.
            AttachBrowser();
            _ = vm.Search(draft, src);
            return;
        }
        Header();
        if (Browser)
        {
            if (openSource) _ = vm.Search(draft, src);
            FilterPanel();
            AttachBrowser();
            Recalculate();
        }
        else
        {
            if (Music)
            {
                musicPage ??= new MusicPage(vm, Say, UpdateMiniMusic);
                Detach(musicPage);
                content.Content = Frame(musicPage, heading).Space(24, 19, 24, 16);
                musicPage.RefreshLibrary();
            }
            if (n is 1 or 4)
                Tasks();
            if (n == 5)
                Presets();
            if (n == 7)
                PlayerPage();
            if (n == 8)
                OsuPage();
            if (n == 9)
                content.Content = ReplayView ??= new ReplayPage(this, vm);
            if (n == 10)
            {
                ppView ??= new PpView(this);
                content.Content = ppView.Root;
                ppView.Show();
            }
            if (n == 11) ChatPage();
            if (n == AccuracyPage)
            {
                accuracyView ??= new AccuracyView(Say);
                Detach(accuracyView);
                content.Content = Frame(accuracyView, heading).Space(28, 24, 28, 16);
            }
        }
    }
    void Header()
    {
        string subtitle = tab switch
        {
            1 => "谱面下载 · 接收 .osz · 联网文件库",
            2 => vm.ScanStatus,
            3 => "",
            4 => "获取与导入记录",
            5 => "保存并复用练习条件",
            7 => "Mania Tracker  /  个人实力",
            8 => "osu!mania  /  官方数据",
            11 => vm.Osu.Connected ? $"osu!  /  {vm.Osu.Username}" : "osu!  /  私信",
            AccuracyPage => "osu!mania  /  lazer → stable（ScoreV1）",
            _ => Current switch
            {
                "公开目录" => "osu.direct  /  社区标签",
                "Mania Tracker" => "Tracker  /  个人密钥",
                OsuAccount.Source => "osu! API v2  /  谱面目录",
                "授权文件库" => "仅显示已授权的本地谱包",
                _ => vm.ScanStatus
            }
        };
        var buttons = Row();
        buttons.Name = "PageActions";
        if (Music)
        {
            buttons.Children.Add(Flat("游戏目录", () => SettingsPage(PreferenceTab.Game), "\uE8B7"));
            buttons.Children.Add(Btn("刷新收藏夹", () => musicPage?.RefreshLibrary(true), Soft, Light, "\uE72C").Space(8));
        }
        if (tab == FilterPage)
        {
            buttons.Children.Add(T("数据源", 12, Muted).Space(0, 0, 9).Tip(subtitle));
            var source = Choice(src, sources, s =>
            {
                if (vm.Searching)
                {
                    Say("请先停止正在进行的搜索");
                    return;
                }
                if (s == OsuAccount.Source && !vm.Osu.Connected && !ShowOsuLogin()) return;
                src = s;
                vm.Config.Source = s;
                vm.Store.Save("settings", vm.Config);
                Run();
            }).Outline();
            source.Height = 38;
            buttons.Children.Add(source);
        }
        if (Browser)
        {
            if (Local || tab == 2)
                buttons.Children.Add(Btn(vm.Scanning ? "扫描中" : "重新扫描", () => _ = vm.Scan(), Soft, Light, "\uE72C").EnabledWhen(!vm.Scanning).Space(8));
            if (tab == FilterPage)
                buttons.Children.Add(Flat(selectedPreset < 0 ? "保存预设" : "更新预设", () => SavePreset(selectedPreset), "\uE74E").Space(8));
        }
        if (tab == 5)
        {
            buttons.Children.Add(Flat("导入预设", OpenPreset, "\uE8B5"));
            buttons.Children.Add(Hot("保存当前筛选", () => SavePreset(-1), "\uE710").Space(9));
        }
        FrameworkElement sub = tab == 3
            ? Row(Toggle("音乐播放器", Music, () => Navigate(3), "\uE8D6"),
                  Toggle("爱心谱面", heartView, () => Navigate(3, hearts: true), "\uEB51").Space(6)).Space(20)
            : T(tab == FilterPage ? "" : subtitle, 12, Muted).Space(15, 6);
        heading.Content = Dock(Dock(sub, null, T(titles[tab], 27, Light, true)), buttons).Space(0, 0, 0, 16);
    }
    Button? fourKeyButton, sevenKeyButton;
    int keyRequest;
    int? pendingKeys;
    async void ChangeKeys(int keys)
    {
        if (keys == pendingKeys || pendingKeys == null && keys == draft.Keys && keys == vm.Applied.Keys) return;
        if (!ReadQuick()) return;
        CancelTrackerPreparation();
        int request = ++keyRequest;
        int section = tab, version = vm.SearchVersion;
        pendingKeys = keys;
        autoPick = 0;
        selectedPreset = -1;
        if (vm.Searching)
        {
            vm.CancelSearch();
            while (vm.Searching && request == keyRequest) await Task.Delay(25);
        }
        if (request != keyRequest) return;
        pendingKeys = null;
        if (!IsLoaded || !Browser || bulkStop != null || section != tab || version != vm.SearchVersion) return;
        draft.Keys = keys;
        vm.Clear();
        vm.Results = [];
        indexedTracker = null;
        rowsBySet = null;
        pageRows = [];
        addRows = null;
        vm.Page = 0;
        ++generation;
        filtering = false;
        FilterPanel();
        Run();
    }
    void ResetFilters()
    {
        if (vm.Searching) { Say("请先停止正在进行的搜索"); return; }
        selectedPreset = -1;
        autoPick = 0;
        draft = new Filter { Keys = draft.Keys };
        keyword.Text = "";
        loStar = null!;
        FilterPanel();
        Run();
    }
    void Run()
    {
        trackerPause.Stop();
        if (vm.Searching)
        {
            autoPick = 0;
            ++keyRequest;
            pendingKeys = null;
            CancelTrackerPreparation();
            vm.CancelSearch();
            return;
        }
        draft.Query = keyword.Text.Trim();
        if (!ReadQuick())
            return;
        StopSongPreview();
        vm.RememberKeys(draft.Keys);
        _ = vm.Search(draft, Current, refresh: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }
    TextBox loStar = null!, hiStar = null!, loBpm = null!, hiBpm = null!;
    bool ReadQuick()
    {
        if (loStar == null)
            return true;
        try
        {
            draft.Stars = ReadPair(loStar, hiStar, "星数");
            draft.Bpm = ReadPair(loBpm, hiBpm, "BPM");
            return true;
        }
        catch (Exception e) { Say(e.Message); return false; }
    }
    static RangePair ReadPair(TextBox a, TextBox b, string name, double limit = 100000)
    {
        double? Get(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            if (double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n >= 0 && n <= limit)
                return n;
            throw new InvalidDataException(name + " 的数值无效");
        }
        var l = Get(a.Text);
        var h = Get(b.Text);
        if (l > h)
            throw new InvalidDataException(name + " 下限不能超过上限");
        return new(l, h);
    }
    static string F(double? n) => n?.ToString("R", CultureInfo.InvariantCulture) ?? "";
    static void Detach(FrameworkElement e)
    {
        if (e.Parent is System.Windows.Controls.Panel p)
            p.Children.Remove(e);
        else if (e.Parent is Decorator d)
            d.Child = null;
        else if (e.Parent is ContentControl c)
            c.Content = null;
    }
    bool quickExpanded;

    void FilterPanel()
    {
        Detach(keyword);
        filters.Content = null;
        keyword.Background = Brushes.Transparent;
        keyword.BorderThickness = new Thickness(0);
        keyword.FontSize = 14;
        keyword.MinHeight = 38;
        var query = new Grid();
        query.Children.Add(keyword);
        var hint = T("搜索歌名、曲师、谱师、难度或 ID", 14, Muted).Space(9);
        hint.IsHitTestVisible = false;
        query.Children.Add(hint);
        hint.SetBinding(VisibilityProperty, new System.Windows.Data.Binding("Text") { Source = keyword, Converter = new EmptyVisibility() });
        System.Windows.Automation.AutomationProperties.SetName(keyword, hint.Text);
        var submit = Btn(vm.Searching ? "停止" : "搜索", Run, vm.Searching ? Pink : Soft, vm.Searching ? "#311225" : Light, h: 34);
        if (!vm.Searching && Current == "Mania Tracker")
            submit.Tip("复用最近的查询结果。按住 Shift 点击搜索，直接从 Tracker 刷新。");
        changedSearch = null;
        var searchButtons = Row(submit.Space(5, 0, 5));
        if (vm.Searching && tab == FilterPage && src == "Mania Tracker")
        {
            changedSearch = Btn("搜索", SubmitChangedSearch, h: 34);
            changedSearch.Visibility = TrackerInputChanged() ? Visibility.Visible : Visibility.Collapsed;
            searchButtons.Children.Insert(0, changedSearch);
        }
        var search = Box(Dock(query, searchButtons, I("\uE721", 17).Space(15, 0, 4)), Ui.Panel, 0, 10);
        search.Height = 46;
        search.BorderThickness = new Thickness(1);
        search.BorderBrush = B(Line);
        search.IsKeyboardFocusWithinChanged += (_, _) => search.BorderBrush = B(search.IsKeyboardFocusWithin ? Pink : Line);
        Button KeyButton(int key)
        {
            bool active = draft.Keys == key;
            var button = Btn(key + "K", () => ChangeKeys(key), active ? Pink : "Transparent", active ? "#311225" : Muted, h: 36);
            button.Width = 49;
            return button;
        }
        var different = Choice(draft.Keys is 4 or 7 ? "其他" : draft.Keys == 0 ? "全部" : draft.Keys + "K",
            new[] { "全部" }.Concat(Enumerable.Range(1, 18).Select(k => k + "K")), s => ChangeKeys(s == "全部" ? 0 : int.Parse(s[..^1])));
        different.Background = Brushes.Transparent;
        different.Padding = M(8, 0, 8);
        var keys = Box(Row(fourKeyButton = KeyButton(4), sevenKeyButton = KeyButton(7), different), Ui.Panel, 5, 10);
        bool hasAdvanced = AdvancedActive();
        var advanced = Btn("高级筛选" + (hasAdvanced ? "  •" : ""), Advanced, Soft,
            hasAdvanced ? Pink : Light, "\uE9E9", 46).Outline()
            .Tip("更多键型、状态、数值范围和日期").EnabledWhen(!vm.Searching, "搜索结束后可修改高级筛选");
        var reset = Flat("", ResetFilters, "\uE72C").Outline().Tip("重置筛选")
            .EnabledWhen(!vm.Searching, "搜索结束后可重置筛选");
        reset.Height = reset.Width = 46;
        System.Windows.Automation.AutomationProperties.SetName(reset, "重置筛选");
        if (loStar == null)
        {
            loStar = Edit(F(draft.Stars.Min), 60).Tip("最低星数");
            hiStar = Edit(F(draft.Stars.Max), 60).Tip("最高星数");
            loBpm = Edit(F(draft.Bpm.Min), 60).Tip("最低 BPM");
            hiBpm = Edit(F(draft.Bpm.Max), 60).Tip("最高 BPM");
            foreach (var f in new[] { loStar, hiStar, loBpm, hiBpm })
                WatchFilterInput(f);
        }
        foreach (var f in new[] { loStar, hiStar, loBpm, hiBpm })
            Detach(f);
        bool hasQuick = draft.SkipOwned || draft.ReadyOnly || draft.Include.Length + draft.Exclude.Length > 0 ||
            new[] { loStar, hiStar, loBpm, hiBpm }.Any(f => !string.IsNullOrWhiteSpace(f.Text));
        var quick = Btn("星数 / 键型" + (hasQuick ? "  •" : ""), () =>
        {
            quickExpanded = !quickExpanded;
            FilterPanel();
        }, quickExpanded ? "#512C43" : "Transparent", quickExpanded || hasQuick ? Pink : Light,
            quickExpanded ? "\uE70E" : "\uE70D", 46).Tip("展开或收起星数、BPM、键型及获取条件");
        quick.Name = "QuickFilters";
        if (!quickExpanded) quick.Outline();
        var top = Dock(search, Row(keys.Space(12), quick.Space(10), advanced.Space(10), reset.Space(10)));
        var rows = Col(top);
        filters.Content = rows;
        if (draft.Dan.Active && !vm.SupportsDan(Current))
            rows.Children.Add(T("当前来源没有段位数据，已暂时忽略段位范围。切回支持段位的来源后恢复。", 12, Muted).Space(0, 8));
        if (!quickExpanded) return;

        var basic = Row(T("星数", 12, Muted, true).Space(0, 0, 11), loStar, T("–", 13, Muted).Space(6, 0, 6), hiStar,
            T("BPM", 12, Muted, true).Space(22, 0, 11), loBpm, T("–", 13, Muted).Space(6, 0, 6), hiBpm);
        basic.Children.Add(Toggle("排除已有", draft.SkipOwned, () => { draft.SkipOwned = !draft.SkipOwned; FilterPanel(); }, draft.SkipOwned ? "\uE73E" : "\uE739").Space(17));
        if (Current != "授权文件库")
            basic.Children.Add(Toggle("仅可获取", draft.ReadyOnly, () => { draft.ReadyOnly = !draft.ReadyOnly; FilterPanel(); }, draft.ReadyOnly ? "\uE73E" : "\uE739").Space(6));
        var tags = Row(T("键型", 12, Muted, true).Space(0, 0, 12));
        foreach (string tag in Chart.Quick(draft.Keys))
        {
            bool on = draft.Include.Contains(tag), off = draft.Exclude.Contains(tag);
            void ToggleTag(bool exclude)
            {
                Flip(draft, tag, exclude);
                TrackerInputEdited();
                FilterPanel();
            }
            var b = Btn((off ? "− " : "") + tag, () => ToggleTag(false), off ? "#583341" : on ? "#39" + Tone(tag)[1..] : Soft, off ? Pink : on ? Tone(tag) : Light, "", 28);
            b.MouseRightButtonUp += (_, _) => ToggleTag(true);
            tags.Children.Add(b.Tip("左键包含，右键排除").Space(0, 0, 5));
        }
        rows.Children.Add(basic.Space(0, 12));
        rows.Children.Add(Dock(tags, T("右键排除", 11, Muted)).Space(0, 9));
    }
    bool AdvancedActive() => draft.Dan.Active && vm.SupportsDan(Current) || draft.Od.Active || draft.Ln.Active ||
        draft.Seconds.Active || draft.Strength.Active || draft.Role != "不限" && draft.Include.Length > 0 ||
        draft.RequireAll && draft.Include.Length > 1 || draft.From != "" || draft.Until != "" ||
        draft.Status.Length > 0 || draft.Include.Concat(draft.Exclude).Any(x => !Chart.Quick(draft.Keys).Contains(x));
    static void Flip(Filter f, string tag, bool exclude)
    {
        var list = exclude ? f.Exclude : f.Include;
        bool exists = list.Contains(tag);
        f.Include = f.Include.Where(t => t != tag).ToArray();
        f.Exclude = f.Exclude.Where(t => t != tag).ToArray();
        if (!exists)
        {
            if (exclude)
                f.Exclude = [.. f.Exclude, tag];
            else
                f.Include = [.. f.Include, tag];
        }
    }
}
class EmptyVisibility : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture) => value is "" ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}


