using System.Windows.Automation;
using static Mania.SettingsPanel;

namespace Mania;

public partial class MainView
{
    SettingsPanel? settingsPanel;

    void SettingsPage(PreferenceTab initial = PreferenceTab.General)
    {
        if (settingsPanel != null || bulkStop != null) return;
        CancelTrackerPreparation();
        StopSongPreview();
        toastTimer.Stop();
        ((Border)flash.Parent).Visibility = Visibility.Collapsed;
        var panel = new SettingsPanel();
        var config = vm.Config;
        var sourceHelp = T("", 13, Muted).Space(0, 9);
        var source = panel.SourcePicker(sources, config.Source, sourceHelp);
        var autoScan = Switch("启动时扫描本地谱库", "打开软件时更新已安装谱面和文件库索引。", config.AutoScan);
        var covers = Switch("加载谱面封面", "首页使用本机 lazer 谱面背景，列表封面和头像可从 osu! 加载。", config.Covers);
        string[] closeOptions = ["每次询问", "最小化到托盘", "退出软件"];
        var closeAction = PackChoice(closeOptions, closeOptions.ElementAtOrDefault((int)config.OnClose) ?? closeOptions[0]);
        closeAction.Width = 160;
        closeAction.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(closeAction, "关闭主窗口时");
        var autoImport = Switch("获取后自动导入 lazer", "关闭后只保存谱包，也可以在下载时单独选择导入。", config.AutoImport);
        var waitForAll = Switch("全部下载完成后再导入", $"适用于自动导入和「全部导入」。关闭时每满 {Lazer.BatchSize} 组就发送一次。下载谱包时可单独选择。", config.ImportAfterDownloads);
        var deletePacks = Switch("导入成功后删除原谱包", "确认 lazer 已收录全部难度后，删除本软件下载或生成的 .osz。保留手动选择、浏览器接收和复用的文件。", config.DeleteImportedPacks);
        var cleanup = Switch("清理导入临时副本", "游戏识别谱面后，清理发送给 lazer 的临时副本。", config.Cleanup);
        panel.AddPage(PreferenceTab.General, "「谱面搜索」始终使用 osu! 官网。下方数据源用于「谱面筛选」。",
            Section("谱面筛选的默认数据源"), source, sourceHelp,
            Section("启动与显示", 26), autoScan, covers,
            panel.Card("关闭主窗口时", "点击 × 或按 Alt+F4 时生效。最小化后下载继续，双击系统托盘图标可恢复窗口。", closeAction),
            Section("谱面导入", 26), autoImport, waitForAll, deletePacks, cleanup);

        var token = new PasswordBox { CaretBrush = B(Pink), SelectionBrush = B(Pink) };
        var prefetchTracker = Switch("提前查询谱面", "选择 Mania Tracker 后，停下输入约 0.6 秒就会发送未提交的关键词和范围，消耗查询额度。仅预取第一批列表。", config.PrefetchTracker);
        var startupTracker = Switch("启动时预加载首批谱面", "默认来源为 Mania Tracker 时，按上次的 4K 或 7K 预取一批，不发送关键词。每次启动最多用一次查询额度。", config.PrefetchTrackerOnStartup);
        bool tokenChanged = false;
        try { token.Password = config.Token(); }
        catch (Exception) { panel.Error("无法解密旧密钥，请在「账号」中重新填写。"); }
        panel.AddPage(PreferenceTab.Account, "管理 osu! 官网授权和 Mania Tracker 个人密钥。",
            Section("osu! 官网账号"),
            panel.Card(vm.Osu.Connected ? vm.Osu.Username : "尚未连接",
                "连接后可查看个人资料和成绩，并在官网搜索谱面。",
                ActionButton(vm.Osu.Connected ? "管理授权" : "前往账号页", () => Navigate(8), "\uE77B")),
            Section("Mania Tracker", 26),
            panel.Card("Tracker 个人密钥", "密钥由当前 Windows 用户加密保存。留空仍可使用公开目录和本地分析。",
                Entry(token, "Tracker 个人密钥", ActionButton("申请密钥", () => Open("https://mania-tracker.com/developers"), "\uE8A7")), true),
            startupTracker, prefetchTracker);

        Border PathField(string label, string hint, string value, out TextBox input, bool exe = false)
        {
            var field = input = Edit(value);
            var pick = ActionButton("浏览", () =>
            {
                if (exe)
                {
                    var dialog = new Microsoft.Win32.OpenFileDialog { Title = label, Filter = "osu! lazer|osu!.exe" };
                    if (dialog.ShowDialog(this) == true) field.Text = dialog.FileName;
                }
                else
                {
                    var dialog = new Microsoft.Win32.OpenFolderDialog { Title = label };
                    if (Directory.Exists(field.Text)) dialog.InitialDirectory = field.Text;
                    if (dialog.ShowDialog(this) == true) field.Text = dialog.FolderName;
                }
            }, "\uE8B7");
            AutomationProperties.SetName(pick, "浏览" + label);
            return panel.Card(label, hint, Entry(field, label, pick), true);
        }

        var savePath = PathField("保存到", "保存下载的 .osz 谱包，请选择游戏目录和文件库以外的位置。", config.Destination, out var destination);
        var single = Section("");
        void ShowRoute() => single.Text = vm.Config.SayoEnabled
            ? "单谱下载  ·  " + chartSources[vm.Config.ChartSource] : "单谱下载  ·  未启用";
        ShowRoute();
        var concurrency = PackChoice(Enumerable.Range(1, Settings.MaxDownloads).Select(n => $"{n} 组").ToArray(),
            $"{config.ConcurrentDownloads} 组");
        concurrency.Width = 104;
        concurrency.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(concurrency, "同时下载组数");
        panel.AddPage(PreferenceTab.Online, "设置谱包的保存位置、同时下载的组数和单谱来源。",
            Section("谱包下载"), savePath,
            panel.Card("同时下载组数", "默认同时下载 3 组。调低上限不会中断当前下载，各来源仍按限速要求发起请求。", concurrency),
            single.Space(0, 26),
            panel.Card("仅下载 .osu 谱面", "从 osu! 官网或 SayoBot 获取单谱。单独保存，立即生效，取消外层设置不会撤销。",
                ActionButton("配置单谱下载", () => { OpenSayo(); ShowRoute(); }, "\uE896")));

        var gamePath = PathField("游戏程序", "选择 osu! lazer 的 osu!.exe。留空时自动检测。", config.Game, out var game, true);
        var dataPath = PathField("游戏数据目录", "选择包含 client.realm 和 files 的文件夹。软件只读识别谱面和收藏夹，导入由游戏处理。", config.DataFolder, out var data);
        panel.AddPage(PreferenceTab.Game, "设置启动游戏、识别和导入谱面时使用的客户端。",
            Section("osu! lazer"), gamePath, dataPath);

        var libraryPath = PathField("已授权文件库", "选择有权使用的本地、同步或共享目录。只读取 .osz 和 .osu，保留原文件。", config.Library, out var library);
        var ownedPath = PathField("已有谱面目录（可选）", "扫描额外的 .osu 和 .osz 文件，用来识别已有谱面。", config.OwnedFolder, out var owned);
        var remote = Section("");
        void ShowRemote() => remote.Text = vm.Config.Remote.Enabled ? "WebDAV  ·  已连接" : "WebDAV  ·  未连接";
        ShowRemote();
        panel.AddPage(PreferenceTab.Library, "管理本地谱面、共享文件夹和联网文件库。",
            Section("本地文件夹"), libraryPath, ownedPath, remote.Space(0, 26),
            panel.Card("联网文件库", "连接或断开 WebDAV 会立即保存并生效，取消外层设置不会撤销。",
                ActionButton("配置 WebDAV", () => { ConnectLibrary(); ShowRemote(); }, "\uE774")));

        var checkUpdates = Switch("启动时检查更新", "发现新版会在左下角提示。下载和重启都需要你确认。", config.CheckUpdates);
        panel.AddPage(PreferenceTab.Updates, "从 Mania Downloader 的 GitHub 发布页获取 Windows x64 正式版。",
            Section("Mania Downloader"), UpdateCard(panel), Section("检查偏好", 26), checkUpdates);

        bool SettingsChanged() =>
            tokenChanged || source.SelectedIndex != Array.IndexOf(sources, config.Source) ||
                autoScan.IsChecked != config.AutoScan || covers.IsChecked != config.Covers ||
                autoImport.IsChecked != config.AutoImport || waitForAll.IsChecked != config.ImportAfterDownloads ||
                cleanup.IsChecked != config.Cleanup ||
                library.Text != config.Library || owned.Text != config.OwnedFolder ||
                destination.Text != config.Destination || game.Text != config.Game || data.Text != config.DataFolder;
        void UpdateDraft() => panel.Modified(SettingsChanged() || deletePacks.IsChecked != config.DeleteImportedPacks ||
            prefetchTracker.IsChecked != config.PrefetchTracker ||
            startupTracker.IsChecked != config.PrefetchTrackerOnStartup ||
            concurrency.SelectedIndex + 1 != config.ConcurrentDownloads ||
            closeAction.SelectedIndex != (int)config.OnClose || checkUpdates.IsChecked != config.CheckUpdates || !panel.ValidColor ||
            panel.DraftAppearance != config.Appearance || !panel.DraftHidden.SequenceEqual(config.HiddenSidebar) ||
            !panel.DraftPrimary.SequenceEqual(config.PrimarySidebar));

        panel.AddAppearance(config.Appearance, () =>
        {
            ApplyAppearance(this, panel.DraftAppearance);
            UpdateDraft();
        });
        panel.AddSidebar(config.HiddenSidebar, config.PrimarySidebar, sidebarItems.Where(item => item.Page is not (SearchPage or 6))
            .Select(item => (item.Key, titles[item.Page], item.Page is 4 or 5))
            .Append(("launch", "启动游戏", true)), () =>
        {
            Navigation(panel.DraftHidden, panel.DraftPrimary);
            UpdateDraft();
        });
        source.SelectionChanged += (_, _) => UpdateDraft();
        concurrency.SelectionChanged += (_, _) => UpdateDraft();
        closeAction.SelectionChanged += (_, _) => UpdateDraft();
        token.PasswordChanged += (_, _) => { tokenChanged = true; UpdateDraft(); };
        foreach (var field in new[] { library, owned, destination, game, data })
            field.TextChanged += (_, _) => UpdateDraft();
        foreach (var flag in new[] { autoScan, covers, autoImport, waitForAll, deletePacks, cleanup, checkUpdates, prefetchTracker, startupTracker })
        {
            flag.Checked += (_, _) => UpdateDraft();
            flag.Unchecked += (_, _) => UpdateDraft();
        }

        void FieldError(PreferenceTab category, TextBox field, string message)
        {
            panel.Error(message);
            panel.Select(category);
            panel.UpdateLayout();
            field.Focus();
            field.BringIntoView();
        }

        void Save()
        {
            if (!panel.ValidColor)
            {
                FieldError(PreferenceTab.Appearance, panel.CustomColor, "请检查自定义主题色。");
                return;
            }
            var personalized = vm.Config with { Appearance = panel.DraftAppearance, HiddenSidebar = panel.DraftHidden,
                PrimarySidebar = panel.DraftPrimary,
                PrefetchTracker = prefetchTracker.IsChecked == true,
                PrefetchTrackerOnStartup = startupTracker.IsChecked == true,
                DeleteImportedPacks = deletePacks.IsChecked == true,
                OnClose = (CloseAction)closeAction.SelectedIndex, CheckUpdates = checkUpdates.IsChecked == true,
                ConcurrentDownloads = concurrency.SelectedIndex + 1 };
            if (!SettingsChanged())
            {
                // These settings can change while downloading without rebuilding the library.
                try { vm.Store.Save("settings", personalized); }
                catch (Exception ex) { panel.Error(ex.Message); return; }
                vm.Config = personalized;
                panel.Finish();
                bool limitChanged = config.ConcurrentDownloads != personalized.ConcurrentDownloads;
                if (limitChanged) vm.NotifyDownloadLimitChanged();
                if (tab is 1 or 4 && (limitChanged || config.DeleteImportedPacks != personalized.DeleteImportedPacks))
                    Tasks();
                Say("设置已保存");
                return;
            }
            if (vm.Scanning || vm.Importing || vm.Jobs.Any(j => j.State is "获取中" or "重试中"))
            {
                panel.Error("请等扫描或获取完成后保存。");
                return;
            }
            // WebDAV and single-chart dialogs commit separately. Preserve their latest values.
            var next = personalized with
            {
                Library = library.Text.Trim(), OwnedFolder = owned.Text.Trim(),
                Destination = destination.Text.Trim(), DataFolder = data.Text.Trim(), Game = game.Text.Trim(),
                AutoScan = autoScan.IsChecked == true, Covers = covers.IsChecked == true,
                AutoImport = autoImport.IsChecked == true, Cleanup = cleanup.IsChecked == true,
                ImportAfterDownloads = waitForAll.IsChecked == true,
                Source = sources[source.SelectedIndex]
            };
            if (next.ImportAfterDownloads != config.ImportAfterDownloads && next.LastPack is { } last)
                next.LastPack = last with { ImportAfterDownloads = next.ImportAfterDownloads };
            bool searchChanged = next.Source != config.Source || tokenChanged && next.Source == "Mania Tracker";
            if (tab == FilterPage && searchChanged && vm.Searching)
            {
                panel.Error("请等当前搜索完成后再更换搜索源或密钥。");
                return;
            }
            try
            {
                next.Detect();
                foreach (var field in new[] { library, owned })
                {
                    string path = field.Text.Trim();
                    if (path == "") continue;
                    if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
                    {
                        FieldError(PreferenceTab.Library, field, "文件夹不可用，请检查完整路径。");
                        return;
                    }
                }
                if (next.Game != "" && !Lazer.IsExecutable(next.Game))
                {
                    FieldError(PreferenceTab.Game, game, "请选择 osu! lazer 的 osu!.exe，或留空自动检测。");
                    return;
                }
                try { Transfer.Validate(next); }
                catch (Exception ex) { FieldError(PreferenceTab.Online, destination, ex.Message); return; }
                if (tokenChanged) next.SetToken(token.Password.Trim());
                vm.Store.Save("settings", next);
            }
            catch (Exception ex) { panel.Error(ex.Message); return; }

            vm.Config = next;
            if (config.Covers != next.Covers || config.DataFolder != next.DataFolder)
                searchWall?.LoadFrom(next);
            if (config.DataFolder != next.DataFolder) musicPage?.ChangeRoot(Music);
            if (preview == null) vm.WatchGame();
            if (searchChanged) src = next.Source;
            panel.Finish();
            Say("设置已保存，正在更新索引");
            if (tab == 7 && (tokenChanged || config.DataFolder != next.DataFolder))
                Navigate(7);
            if (tab == FilterPage && searchChanged) _ = vm.Search(vm.Applied with { }, src);
            _ = vm.Scan();
        }

        panel.Select(initial);
        panel.Guide.Click += (_, _) => ShowGuide();
        panel.Folder.Click += (_, _) => Open(vm.Store.Root);
        panel.Save.Click += (_, _) => Save();
        panel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.S || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            Save();
        };
        var previousFocus = Keyboard.FocusedElement;
        var workspace = shell.Children[0];
        panel.Closed += () =>
        {
            settingsPanel = null;
            shell.Children.Remove(panel);
            workspace.IsEnabled = true;
            ApplyAppearance(this, vm.Config.Appearance);
            if (!panel.DraftHidden.SequenceEqual(vm.Config.HiddenSidebar) ||
                !panel.DraftPrimary.SequenceEqual(vm.Config.PrimarySidebar) || config.Game != vm.Config.Game)
                Navigation();
            if (previousFocus is UIElement { IsVisible: true } target) target.Focus();
            else if (nav.Content is FrameworkElement links) links.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
        settingsPanel = panel;
        workspace.IsEnabled = false;
        shell.Children.Insert(1, panel); // Keep existing notifications above the dialog.
    }

    static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
}
