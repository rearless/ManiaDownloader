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
    int tab, selectedPreset = -1, autoPick;
    bool cards, wasSearching;
    string order = "综合排序", src;
    Filter draft = new();
    string[] titles = ["谱面搜索", "下载队列", "本地谱库", "我的收藏", "历史记录", "筛选预设", "软件设置", "我的数据", "osu! 账号", "回放渲染", "PP 图推荐", "好友聊天"];
    PpView? ppView;
    MusicPage? musicPage;
    readonly ContentControl miniMusic = new();
    bool heartView;
    bool Music => tab == 3 && !heartView;
    internal ReplayPage? ReplayView { get; private set; }
    string Current => tab == 2 ? "本地谱库" : tab == 3 ? "我的收藏" : src;
    bool Browser => tab is 0 or 2 || tab == 3 && heartView;
    bool Local => Current is "授权文件库" or "本地谱库" or "我的收藏";

    public MainView(Session model, string? previewPath)
    {
        vm = model;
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
        var sidebar = Box(nav, Side, 0, 0);
        sidebar.Width = 186;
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
        onboarding = preview == null ? vm.Store.Read("onboarding", new Onboarding()) : new() { Entered = true, Automatic = false };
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
            if (scroll.ScrollableHeight - scroll.VerticalOffset < 260 && Browser)
                addRows?.Invoke();
        };
        keyword.KeyDown += (_, e) => { if (e.Key == Key.Return) Run(); };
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
            if (!Browser)
                return;
            if (e.Key == Key.Escape && songPreview != null)
            {
                StopSongPreview();
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
            {
                keyword.Focus();
                keyword.SelectAll();
                e.Handled = true;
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
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) StopSongPreview(); };
        Closed += (_, _) =>
        {
            updateStop?.Cancel();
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
            Navigate(0);
            if (preview == null && PendingUpdate.CanInstall && vm.Config.CheckUpdates) _ = CheckUpdates();
            ShowGuide(automatic: true);
            if(preview==null) vm.WatchGame();
            if (vm.Config.AutoScan)
                _ = vm.Scan();
            await vm.Search(draft with { }, src);
            if (preview != null)
                await Preview();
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
        var dialog = Modal(this, "关闭 Mania Downloader", 450);
        dialog.WindowStyle = WindowStyle.None;
        dialog.ResizeMode = ResizeMode.NoResize;
        dialog.MinHeight = 0;
        dialog.SizeToContent = SizeToContent.Height;
        if (WindowState == WindowState.Minimized)
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        bool minimize = false;
        var cancel = Flat("取消", dialog.Close);
        var hide = Hot(trayAvailable ? "最小化到托盘" : "最小化", () => { minimize = true; dialog.Close(); }, "\uE921");
        var exit = Btn("退出软件", () => dialog.DialogResult = true, h: hide.Height);
        hide.MinWidth = exit.MinWidth = 128;
        cancel.Height = hide.Height;
        hide.IsDefault = true;
        var message = trayAvailable ? "最小化后下载会继续，双击托盘图标可恢复窗口。" : "最小化到任务栏后，下载会继续。";
        message += "\n退出会保存队列，下次打开时可手动继续下载。";
        if (ReplayView?.Exporting == true) message += "\n最小化后视频会继续导出。退出会取消正在导出和等待中的视频。";
        if (settingsPanel?.HasChanges == true) message += "\n退出会放弃尚未保存的设置。";
        var body = Col(
            T("要最小化还是退出软件？", 19, Light, true),
            Para(message).Space(0, 10),
            Dock(cancel, Row(hide, exit.Space(10))).Space(0, 22));
        cancel.HorizontalAlignment = HorizontalAlignment.Left;
        dialog.Content = new Border { Child = body, Padding = new Thickness(24, 22, 24, 21),
            Background = B(Ui.Panel), BorderBrush = B(Line), BorderThickness = new Thickness(1) };

        if (dialog.ShowDialog() == true) e.Cancel = false;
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
        if (vm.Searching && Tracker is {Loaded: > 0} && Browser)
        {
            if (!updating) { FilterPanel(); BuildBar(); Mark(); }
            ShowBatchStatus();
            return;
        }
        if (updating && vm.Notice != lastNotice && vm.RemotePage > 0 && Browser)
        {
            if (tab == 0)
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
        (0, "search", "\uE721"), (10, "pp", "\uE734"), (1, "queue", "\uE896"), (2, "library", "\uE8F1"),
        (9, "replay", "\uE714"), (3, "favorites", "\uEB51"), (7, "tracker", "\uE9D9"),
        (8, "account", "\uE77B"), (11, "chat", "\uE8BD"), (4, "history", "\uE81C"), (5, "presets", "\uE9E9"),
        (6, "settings", "\uE713")
    ];
    static StackPanel Brand()
    {
        var logo = Row();
        foreach (var h in new[] { 19, 31, 24, 36, 22 })
        {
            var b = Box(null, Pink, 0, 2);
            b.Height = h;
            b.Width = 4;
            b.RenderTransform = new SkewTransform(-9, 0);
            logo.Children.Add(b.Space(0, 0, 3));
        }
        return Row(logo, Col(T("Mania", 20, Light, true), T("DOWNLOADER", 10, Pink, true)).Space(9));
    }
    void Navigation(string[]? hidden = null)
    {
        hidden ??= vm.Config.HiddenSidebar;
        nav.Content = null;
        var brand = Brand().Space(23, 24, 0, 26);
        var help = Flat("页面引导", () => ShowGuide(), "\uE897").Tip("查看当前页面的使用方法 (F1)");
        help.Height = 28;
        var links = Col(brand, Dock(T("工作区", 11, Muted, true), help).Space(25, 0, 12, 5));
        var divider = Rule().Space(20, 14, 20, 16);
        foreach (var (i, key, icon) in sidebarItems)
        {
            if (i == 4)
            {
                links.Children.Add(divider);
                links.Children.Add(T("管理", 11, Muted, true).Space(25, 0, 0, 10));
            }
            if (i is not (0 or 6) && hidden.Contains(key)) continue;
            int n = i;
            bool on = i == tab;
            var btn = Btn(titles[i], () => { Navigate(n); ShowGuide(automatic: true); },
                on ? "#462B40" : "Transparent", on ? Pink : Muted, icon, 43);
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            var layout = (StackPanel)btn.Content;
            layout.Children[1].SetValue(MarginProperty, M(14));
            layout.Children[1].SetValue(FontSizeProperty, 14d);
            if (i == 1)
            {
                if (queueLabel.Parent is StackPanel p)
                    p.Children.Remove(queueLabel);
                layout.Children.Add(queueLabel.Space(13));
            }
            links.Children.Add(btn.Space(12, 1, 12, 1));
        }
        if (scanLabel.Parent is StackPanel old)
            old.Children.Remove(scanLabel);
        scanLabel.Text = vm.ScanStatus;
        scanLabel.TextWrapping = TextWrapping.Wrap;
        scanLabel.MaxHeight = 49;
        bool game = Lazer.IsExecutable(vm.Config.Game);
        var launch = Hot("启动游戏", LaunchGame, "\uE768").Tip(game ? "打开 osu! lazer" : "选择 osu! lazer 的 osu!.exe");
        launch.Height = 40;
        launch.Visibility = hidden.Contains("launch") ? Visibility.Collapsed : Visibility.Visible;
        System.Windows.Automation.AutomationProperties.SetName(launch, "启动游戏");
        var status = Row(T("●", 10, game ? Green : Gold), T(game ? "osu! lazer 已检测" : "未检测到 lazer", 12, Light, true).Space(7));
        Detach(miniMusic);
        UpdateMiniMusic();
        var bottom = Col(miniMusic, launch.Space(12, 8, 12, 12), status.Space(21), scanLabel.Space(21, 7, 14),
            Rule().Space(21, 16, 14, 5), UpdateShortcut().Space(12, 0, 12, 12));
        var menu = Scroll(links);
        menu.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Height < 640;
            brand.Margin = compact ? M(23, 10, 0, 5) : M(23, 24, 0, 26);
            divider.Margin = compact ? M(20, 6, 20, 6) : M(20, 14, 20, 16);
            var buttons = links.Children.OfType<Button>().ToArray();
            double height = compact ? (miniMusic.Content == null ? 32 : 30)
                : Math.Clamp(Math.Floor((e.NewSize.Height - 185) / buttons.Length) - 2, 32, 43);
            foreach (var link in buttons) link.Height = height;
        };
        nav.Content = Frame(menu, null, bottom);
    }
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
        miniMusic.Content = Box(Dock(open, toggle), Soft).Space(12, 5, 12, 3);
    }

    void Navigate(int n, bool refreshSource = true, bool hearts = false)
    {
        if (n == 6) { SettingsPage(); return; }
        if (settingsPanel != null) { settingsPanel.RequestClose(() => Navigate(n, refreshSource, hearts)); return; }
        if (tab == 11 && n == 11) return;
        if (tab == 11) { chatView?.Dispose(); chatView = null; }
        if (tab == 7) StopPlayer();
        if (tab == 8) StopOsu();
        if (tab == 9) ReplayView?.Pause();
        if (tab == 10) ppView?.Cancel();
        if (n != tab || hearts != heartView)
        {
            StopSongPreview();
            FadeIn(content);
            vm.Clear();
            vm.Page = 0;
            if (n != 0)
                autoPick = 0;
        }
        foreach (var item in new FrameworkElement[] { heading, filters, scroll, resultTop, bar })
            Detach(item);
        tab = n;
        heartView = hearts;
        Navigation();
        Header();
        content.Content = null;
        if (Browser)
        {
            if (refreshSource && n == 0 && !vm.Searching && src != vm.ActiveSource && vm.ActiveSource != "")
                _ = vm.Search(draft with
                {
                }, src);
            FilterPanel();
            content.Content = Frame(Frame(scroll, resultTop), Col(heading, filters), bar).Space(24, 19, 24, 14);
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
        if (tab == 0)
        {
            buttons.Children.Add(T("数据源", 12, Muted).Space(0, 0, 9));
            buttons.Children.Add(Choice(src, sources, s =>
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
            }));
        }
        if (Browser)
        {
            if (Local || tab == 2)
                buttons.Children.Add(Btn(vm.Scanning ? "扫描中" : "重新扫描", () => _ = vm.Scan(), Soft, Light, "\uE72C").EnabledWhen(!vm.Scanning).Space(8));
            if (tab == 0)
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
            : T(subtitle, 12, Muted).Space(15, 6);
        heading.Content = Dock(Dock(sub, null, T(titles[tab], 23, Light, true)), buttons).Space(0, 0, 0, 16);
    }
    Button? fourKeyButton, sevenKeyButton;
    int keyRequest;
    async void ChangeKeys(int keys)
    {
        if (keys == draft.Keys && keys == vm.Applied.Keys || !ReadQuick()) return;
        int request = ++keyRequest;
        autoPick = 0;
        selectedPreset = -1;
        if (vm.Searching)
        {
            vm.CancelSearch();
            while (vm.Searching && request == keyRequest) await Task.Delay(25);
        }
        if (request != keyRequest || !IsLoaded || !Browser || bulkStop != null) return;
        draft.Keys = keys;
        vm.Clear();
        vm.Results = [];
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
        if (vm.Searching)
        {
            vm.CancelSearch();
            return;
        }
        draft.Query = keyword.Text.Trim();
        if (!ReadQuick())
            return;
        StopSongPreview();
        vm.RememberKeys(draft.Keys);
        if (tab is 2 or 3)
        {
            vm.ActiveSource = Current;
            vm.Applied = draft with
            {
            };
            vm.Clear();
            vm.Page = 0;
            FilterPanel();
            Recalculate();
            return;
        }
        _ = vm.Search(draft with
        {
        }, src);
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
    void FilterPanel()
    {
        Detach(keyword);
        filters.Content = null;
        keyword.Background = B(Input);
        keyword.BorderThickness = new Thickness(0);
        keyword.FontSize = 14;
        keyword.MinHeight = 38;
        var query = new Grid();
        query.Children.Add(keyword);
        var hint = T("搜索歌名、曲师、谱师、难度或 ID", 14, Muted).Space(9);
        hint.IsHitTestVisible = false;
        query.Children.Add(hint);
        hint.SetBinding(VisibilityProperty, new System.Windows.Data.Binding("Text") { Source = keyword, Converter = new EmptyVisibility() });
        var search = Box(Dock(query, null, I("\uE721", 16).Space(13)), Input, 0, 6);
        var advanced = Btn("高级筛选" + (AdvancedActive() ? "  •" : ""), Advanced, Soft, Light, "\uE71C", 36)
            .Tip("更多键型、状态、数值范围和日期").EnabledWhen(!vm.Searching, "搜索结束后可修改高级筛选");
        var top = Dock(search, Row(Hot(vm.Searching ? "停止" : "搜索", Run).Space(9), advanced.Space(8),
            Flat("重置", ResetFilters).EnabledWhen(!vm.Searching, "搜索结束后可重置筛选")));
        if (loStar == null)
        {
            loStar = Edit(F(draft.Stars.Min), 60).Tip("最低星数");
            hiStar = Edit(F(draft.Stars.Max), 60).Tip("最高星数");
            loBpm = Edit(F(draft.Bpm.Min), 60).Tip("最低 BPM");
            hiBpm = Edit(F(draft.Bpm.Max), 60).Tip("最高 BPM");
            foreach (var f in new[] { loStar, hiStar, loBpm, hiBpm })
                f.KeyDown += (_, e) => { if (e.Key == Key.Enter) Run(); };
        }
        foreach (var f in new[] { loStar, hiStar, loBpm, hiBpm })
            Detach(f);
        var basic = Row(T("键数", 12, Muted, true).Space(0, 0, 12));
        basic.Children.Add(fourKeyButton = Toggle("4K", draft.Keys == 4, () => ChangeKeys(4)).Space(0,0,5));
        basic.Children.Add(sevenKeyButton = Toggle("7K", draft.Keys == 7, () => ChangeKeys(7)).Space(0,0,5));
        basic.Children.Add(Choice(draft.Keys is 4 or 7 ? "其他" : draft.Keys == 0 ? "全部" : draft.Keys + "K", new[] { "全部" }.Concat(Enumerable.Range(1, 18).Select(k => k + "K")), s => ChangeKeys(s == "全部" ? 0 : int.Parse(s[..^1]))));
        basic.Children.Add(Row(T("星数", 12, Muted, true).Space(22, 0, 11), loStar, T("–", 13, Muted).Space(6, 0, 6), hiStar, T("BPM", 12, Muted, true).Space(22, 0, 11), loBpm, T("–", 13, Muted).Space(6, 0, 6), hiBpm));
        basic.Children.Add(Toggle("排除已有", draft.SkipOwned, () => { draft.SkipOwned = !draft.SkipOwned; FilterPanel(); }, draft.SkipOwned ? "\uE73E" : "\uE739").Space(17));
        if (Current != "授权文件库")
            basic.Children.Add(Toggle("仅可获取", draft.ReadyOnly, () => { draft.ReadyOnly = !draft.ReadyOnly; FilterPanel(); }, draft.ReadyOnly ? "\uE73E" : "\uE739").Space(6));
        var tags = Row(T("键型", 12, Muted, true).Space(0, 0, 12));
        foreach (string tag in Chart.Quick(draft.Keys))
        {
            bool on = draft.Include.Contains(tag), off = draft.Exclude.Contains(tag);
            var b = Btn((off ? "− " : "") + tag, () => { Flip(draft, tag, false); FilterPanel(); }, off ? "#583341" : on ? "#39" + Tone(tag)[1..] : Soft, off ? Pink : on ? Tone(tag) : Light, "", 28);
            b.MouseRightButtonUp += (_, _) => { Flip(draft, tag, true); FilterPanel(); };
            tags.Children.Add(b.Tip("左键包含，右键排除").Space(0, 0, 5));
        }
        var rows = Col(top, basic.Space(0, 13), Dock(tags, T("右键排除", 11, Muted)).Space(0, 11));
        if (draft.Dan.Active && !vm.SupportsDan(Current))
            rows.Children.Add(T("当前来源没有段位数据，已暂时忽略段位范围。切回支持段位的来源后恢复。", 12, Muted).Space(0, 8));
        filters.Content = Box(rows, Ui.Panel, 15, 10);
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


