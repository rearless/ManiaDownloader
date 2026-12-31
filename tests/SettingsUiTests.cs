using Mania;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class SettingsUiTests
{
    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Tree(child)) yield return item;
    }
    static void Click(Button button)
    {
        if (!button.IsEnabled) throw new Exception("Button disabled");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    public static Task Run(Store store, Action<bool, string> check)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                check(store.LoadSettings().Appearance == new Appearance(), "fresh profile matches the reset palette and motion settings");
                var original = new Settings
                {
                    Source = "本地谱库", AutoScan = false, PreferredKeys = 4,
                    Game = Path.Combine(store.Root, "游戏 client", "osu!.exe"),
                    DataFolder = Path.Combine(store.Root, "game"), Destination = Path.Combine(store.Root, "saved")
                };
                Directory.CreateDirectory(Path.GetDirectoryName(original.Game)!);
                File.WriteAllText(original.Game, "");
                store.Save("settings", original);
                var launches = new List<ProcessStartInfo>();
                bool failLaunch = false;
                var session = new Session(store, info =>
                {
                    if (failLaunch) throw new IOException("模拟启动失败");
                    launches.Add(info);
                });
                int updateChecks = 0;
                using var updates = new HttpClient(new UpdateTests.Handler(_ => new()
                {
                    Content = new StringContent(UpdateTests.Release(++updateChecks == 1 ? "v0.0" : "v9999.0"))
                }));
                var window = new MainView(session, null) { ShowActivated = false, ShowInTaskbar = false,
                    Opacity = 0, Width = 1340, Height = 872, Updates = new AppUpdates(updates) };
                var shell = (Grid)window.Content;
                var workspace = shell.Children[0];
                Button Sidebar(string label) => Tree(workspace).OfType<Button>()
                    .First(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == label));
                bool InMore(string label) => Sidebar(label).Parent is StackPanel { Name: "SecondaryNavigation" };
                Button WidthToggle() => Tree(workspace).OfType<Button>().Single(b => b.Name == "SidebarToggle");
                Point Center(FrameworkElement control) =>
                    control.TranslatePoint(new Point(control.ActualWidth / 2, control.ActualHeight / 2), shell);
                Point IconCenter(string label) => Center(Tree(Sidebar(label)).OfType<TextBlock>().First());
                SettingsPanel Open()
                {
                    Click(Sidebar("软件设置"));
                    window.UpdateLayout();
                    return shell.Children.OfType<SettingsPanel>().Single();
                }
                void Escape() => window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                async Task Capture(string name, Window? dialog = null)
                {
                    await Task.Delay(280);
                    var surface = dialog == null ? shell : (FrameworkElement)dialog.Content;
                    surface.UpdateLayout();
                    var size = surface.LayoutTransform.TransformBounds(new Rect(surface.RenderSize));
                    var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                    if (dialog != null)
                    {
                        var background = new DrawingVisual();
                        using (var dc = background.RenderOpen()) dc.DrawRectangle(dialog.Background, null, size);
                        bitmap.Render(background);
                    }
                    bitmap.Render(surface);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(store.Root, name + ".png"));
                    png.Save(stream);
                }
                Color Pixel(FrameworkElement control, int x, int y)
                {
                    var p = control.TranslatePoint(new Point(x, y), shell);
                    var bitmap = new RenderTargetBitmap((int)shell.ActualWidth, (int)shell.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(shell);
                    byte[] pixel = new byte[4];
                    bitmap.CopyPixels(new Int32Rect((int)p.X, (int)p.Y, 1, 1), pixel, 4, 0);
                    return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
                }
                async Task CheckLightDownload()
                {
                    var dialog = window.OwnedWindows.OfType<Window>().Single();
                    try
                    {
                        var combo = Tree(dialog).OfType<ComboBox>().Single(c => c.Items.Count == 7);
                        combo.IsDropDownOpen = true;
                        await Task.Delay(240);
                        var popup = (Popup)combo.Template.FindName("PART_Popup", combo);
                        var menu = (Border)popup.Child;
                        var item = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(1);
                        check(menu.Background is SolidColorBrush bg && bg.Color.R > 225 &&
                              item.Foreground is SolidColorBrush fg && fg.Color.R < 120,
                            "download choices use dark text on a light surface in light mode");
                        combo.IsDropDownOpen = false;
                        var after = Tree(dialog).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "下载后");
                        var waitForAll = Tree(dialog).OfType<CheckBox>().Single(c => AutomationProperties.GetName(c) == "全部下载完成后再导入");
                        check(!waitForAll.IsVisible && after.SelectedIndex == 0, "save-only hides import timing");
                        after.SelectedIndex = 1;
                        dialog.UpdateLayout();
                        check(waitForAll.IsVisible && waitForAll.IsChecked == false &&
                            Tree(dialog).OfType<TextBlock>().Any(t => t.Text.Contains("30 组") && t.Text.Contains("自动删除")),
                            "choosing import explains the batch size and automatic deletion");
                        waitForAll.IsChecked = true;
                        await Capture("download-import", dialog);
                        session.Scanning = true; // Hold the queue so this UI test never contacts a mirror.
                        Click(Tree(dialog).OfType<Button>().Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == "确认下载")));
                        check(session.Jobs.Single().Pack is { Import: true, ImportAfterDownloads: true } plan &&
                              store.LoadSettings().LastPack == plan && !session.Config.ImportAfterDownloads,
                            "download confirmation remembers the batch choice independently of the global switch");
                    }
                    finally
                    {
                        session.Scanning = false;
                        if (dialog.IsVisible) dialog.Close();
                    }
                }
                window.ContentRendered += async (_, _) =>
                {
                    try
                    {
                        await Capture("launch");
                        string[] direct = ["谱面搜索", "谱面筛选", "下载队列", "我的收藏", "ACC 换算", "回放录制", "我的数据"];
                        check(direct.All(label => !InMore(label) && Sidebar(label).IsVisible) &&
                            InMore("本地谱库") && !Sidebar("本地谱库").IsVisible, "default primary and more groups");
                        var originalIcons = direct.Select(IconCenter).ToArray();
                        var wideToggle = Center(WidthToggle());
                        Click(WidthToggle());
                        await Task.Delay(80);
                        await Capture("sidebar-narrow");
                        check(direct.Select(IconCenter).Zip(originalIcons).All(p => (p.First - p.Second).Length < 1) &&
                            Math.Abs(Center(WidthToggle()).X - originalIcons[0].X) < 1 &&
                            wideToggle.X - Center(WidthToggle()).X > 100 && store.Read("sidebar-collapsed", false),
                            "collapsing moves only the toggle onto the fixed icon column and remembers the width");
                        Click(Sidebar("ACC 换算"));
                        window.UpdateLayout();
                        check(AutomationProperties.GetName(WidthToggle()) == "展开侧栏" && !Sidebar("本地谱库").IsVisible &&
                            Sidebar("ACC 换算").ToolTip is "ACC 换算", "narrow navigation keeps labels accessible and More closed");
                        Click(Sidebar("更多功能"));
                        window.UpdateLayout();
                        check(Sidebar("本地谱库").IsVisible && Center(WidthToggle()).X < 50, "More opens independently in icon mode");
                        Click(Sidebar("更多功能"));
                        Click(Sidebar("谱面搜索"));
                        window.UpdateLayout();
                        Click(WidthToggle());
                        await Task.Delay(70);
                        Click(WidthToggle());
                        await Task.Delay(60);
                        Click(WidthToggle());
                        await Task.Delay(380);
                        check((Center(WidthToggle()) - wideToggle).Length < 1 && !store.Read("sidebar-collapsed", true),
                            "reversing a sidebar transition ends at the requested edge");
                        session.Selected.Add("prior-selection");
                        window.Width = 780;
                        window.Height = 510;
                        await Capture("launch-small");
                        var launch = Sidebar("启动游戏");
                        var pos = launch.TranslatePoint(new Point(), shell);
                        var settings = Sidebar("软件设置");
                        var searchBox = (FrameworkElement)LogicalTreeHelper.FindLogicalNode(workspace, "OfficialSearchBar");
                        check(settings.TranslatePoint(new Point(0, settings.ActualHeight), shell).Y <= pos.Y &&
                              searchBox.IsVisible && searchBox.ActualWidth >= 500 &&
                              searchBox.TranslatePoint(new Point(0, searchBox.ActualHeight / 2), shell).Y / shell.ActualHeight is >= .5 and <= .62,
                            "compact layout fits the sidebar and keeps the search field below the title");
                        check(launch.IsVisible && launch.ActualHeight >= 36 && pos.Y > 0 &&
                              pos.Y + launch.ActualHeight <= shell.ActualHeight, "launch remains visible in a compact window");
                        window.Width = 1340;
                        window.Height = 872;
                        var panel = Open();
                        await Capture("settings");
                        check(!workspace.IsEnabled && panel.Categories.Items.Count == Enum.GetValues<PreferenceTab>().Length &&
                              Tree(panel.Body).OfType<CheckBox>().Count() == 6, "overlay blocks the workspace and groups the six switches");
                        foreach (var tab in Enum.GetValues<PreferenceTab>().Skip(1))
                        {
                            panel.Select(tab);
                            await Capture("settings-" + tab);
                            check(panel.Body.Content != null && panel.Heading.Text == (string)((ListBoxItem)panel.Categories.SelectedItem).Content,
                                "settings section " + tab);
                        }
                        Escape();
                        check(workspace.IsEnabled && !shell.Children.Contains(panel) && session.Selected.Contains("prior-selection"),
                            "Escape restores the original workspace and selection");
                        panel = Open();
                        window.Width = 780;
                        window.Height = 510;
                        await Capture("settings-small");
                        check(panel.Save.IsVisible && panel.Body.ScrollableHeight > 0, "compact layout scrolls under a fixed save button");
                        panel.Select(PreferenceTab.Sidebar);
                        await Capture("settings-sidebar-small");
                        Option("回放录制放入更多功能").IsChecked = true;
                        check(panel.HasChanges && InMore("回放录制") && !InMore("我的数据"),
                            "changing only the group marks settings as edited");
                        Click(Action("恢复默认分组"));
                        check(!panel.HasChanges && !InMore("回放录制"), "undoing only the group edit restores a clean draft");
                        panel.Select(PreferenceTab.General);
                        window.Width = 1340;
                        window.Height = 872;
                        var toggle = Tree(panel.Body).OfType<CheckBox>().First();
                        toggle.IsChecked = true;
                        panel.Select(PreferenceTab.Account);
                        Tree(panel.Body).OfType<PasswordBox>().Single().Password = "discard-me";
                        Click(panel.Dismiss);
                        await Capture("settings-confirm");
                        var background = Pixel(panel.Categories, 12, (int)panel.Categories.ActualHeight - 16);
                        check(background == Ui.B(Ui.Side).Color, $"disabled categories keep sidebar background ({background})");
                        Click(panel.Cancel);
                        panel.Select(PreferenceTab.General);
                        check(Tree(panel.Body).OfType<CheckBox>().First().IsChecked == true, "category changes retain draft edits");
                        Click(panel.Dismiss);
                        check(panel.Discard.IsVisible && !panel.Body.IsEnabled, "unsaved changes require a choice");
                        await Capture("settings-general-confirm");
                        var disabledSources = Tree(panel.Body).OfType<ListBox>().Single();
                        check(Pixel(disabledSources, 4, 8) == Ui.B(Ui.Bg).Color, "disabled source list retains dark background");
                        Click(panel.Cancel);
                        check(panel.Body.IsEnabled, "can continue editing");
                        Escape();
                        Click(panel.Discard);
                        check(workspace.IsEnabled && store.LoadSettings().Secret == "" && !session.Config.AutoScan,
                            "discard does not persist edits");
                        RadioButton Option(string label) => Tree(panel.Body).OfType<RadioButton>()
                            .Single(b => AutomationProperties.GetName(b) == label);
                        CheckBox Toggle(string label) => Tree(panel.Body).OfType<CheckBox>().Single(b => (string)b.Content == label);
                        Button Action(string label) => Tree(panel.Body).OfType<Button>().Single(b => AutomationProperties.GetName(b) == label);
                        bool Shown(string label) => Tree(workspace).OfType<Button>()
                            .Any(b => b.Visibility == Visibility.Visible && Tree(b).OfType<TextBlock>().Any(t => t.Text == label));
                        Click(Sidebar("检查更新"));
                        panel = shell.Children.OfType<SettingsPanel>().Single();
                        await Capture("update-current");
                        check(panel.Heading.Text == "软件更新" && Tree(panel.Body).OfType<TextBlock>().Any(t => t.Text == "已是最新版本")
                            && updateChecks == 1, "sidebar opens the updater and checks once without downloading");
                        Click(Action("检查更新"));
                        await Capture("update-available");
                        check(Shown("发现新版") && Action("下载更新").IsEnabled && updateChecks == 2 && !panel.HasChanges,
                            "manual recheck shows the update and waits for download confirmation");
                        Click(Action("下载更新"));
                        check(updateChecks == 2 && Tree(panel.Body).OfType<TextBlock>().Any(t => t.Text.Contains("开发或测试环境")),
                            "development or test apphosts cannot replace themselves");
                        Toggle("启动时检查更新").IsChecked = false;
                        Click(panel.Save);
                        check(!session.Config.CheckUpdates && !store.LoadSettings().CheckUpdates && !session.Scanning,
                            "disabling startup checks persists without rescanning");
                        ComboBox CloseChoice() => Tree(panel.Body).OfType<ComboBox>()
                            .Single(b => AutomationProperties.GetName(b) == "关闭主窗口时");
                        panel = Open();
                        check(CloseChoice().SelectedIndex == 0 && !panel.HasChanges, "close defaults to asking");
                        CloseChoice().SelectedIndex = 1;
                        check(panel.HasChanges, "close preference marks the draft");
                        Click(panel.Save);
                        check(session.Config.OnClose == CloseAction.MinimizeToTray &&
                            store.LoadSettings().OnClose == CloseAction.MinimizeToTray && !session.Scanning,
                            "saving close-to-tray persists without a rescan");
                        panel = Open();
                        CloseChoice().SelectedIndex = 2;
                        Escape();
                        Click(panel.Discard);
                        check(session.Config.OnClose == CloseAction.MinimizeToTray && store.LoadSettings().OnClose == CloseAction.MinimizeToTray,
                            "discard keeps the saved close preference");
                        panel = Open();
                        panel.Select(PreferenceTab.Online);
                        var limit = Tree(panel.Body).OfType<ComboBox>().Single(b => AutomationProperties.GetName(b) == "同时下载组数");
                        check(limit.Items.Count == 6 && limit.SelectedIndex == 2 && !panel.HasChanges,
                            "parallel download limit defaults to three with six choices");
                        limit.SelectedIndex = 4;
                        check(panel.HasChanges, "download limit changes mark the settings draft");
                        Click(panel.Save);
                        check(session.Config.ConcurrentDownloads == 5 && store.LoadSettings().ConcurrentDownloads == 5 &&
                            !session.Scanning, "saving download concurrency alone does not rescan");
                        panel = Open();
                        panel.Select(PreferenceTab.Online);
                        Tree(panel.Body).OfType<ComboBox>().Single().SelectedIndex = 0;
                        Escape();
                        Click(panel.Discard);
                        check(session.Config.ConcurrentDownloads == 5 && store.LoadSettings().ConcurrentDownloads == 5,
                            "discarding download concurrency keeps saved limit");
                        panel = Open();
                        panel.Select(PreferenceTab.Appearance);
                        var shellBrush = (SolidColorBrush)shell.Background;
                        var primary = (SolidColorBrush)Sidebar("启动游戏").Background;
                        check(shellBrush.Color == Color.FromRgb(20,22,29) && primary.Color == Color.FromRgb(255,120,137),
                            "dark background and coral are the default");
                        Option("浅色").IsChecked = true;
                        Option("晴空蓝").IsChecked = true;
                        Toggle("减少动效").IsChecked = true;
                        await Capture("settings-light");
                        check(!Ui.MotionEnabled && !panel.Body.HasAnimatedProperties && shellBrush.Color.R > 220 &&
                            panel.CustomColor.Text == "#80B6FF" && primary.Color.B > primary.Color.R &&
                            store.LoadSettings().Appearance == new Appearance(), "live theme preview and motion preference do not persist before save");
                        panel.Select(PreferenceTab.Account);
                        Escape();
                        await Capture("settings-light-confirm");
                        check(Pixel(panel.Categories, 12, (int)panel.Categories.ActualHeight - 16) == Ui.B(Ui.Side).Color &&
                            panel.Discard.IsVisible, "light confirmation keeps the selected theme");
                        Click(panel.Cancel);
                        panel.Select(PreferenceTab.Sidebar);
                        Option("ACC 换算放入更多功能").IsChecked = true;
                        Option("本地谱库放入主导航").IsChecked = true;
                        check(InMore("ACC 换算") && !InMore("本地谱库") && !InMore("回放录制") &&
                            store.LoadSettings().PrimarySidebar.Contains("accuracy"), "independent placement previews do not persist before save");
                        Toggle("谱面筛选").IsChecked = false;
                        Toggle("ACC 换算").IsChecked = false;
                        Toggle("我的收藏").IsChecked = false;
                        Toggle("启动游戏").IsChecked = false;
                        check(!Shown("谱面筛选") && !Shown("ACC 换算") && !Shown("我的收藏") && !Shown("启动游戏") && Shown("谱面搜索") && Shown("软件设置"),
                            "sidebar preview hides only chosen shortcuts and keeps access to settings");
                        Click(Action("全部显示"));
                        check(Shown("我的收藏") && Shown("ACC 换算") && Shown("启动游戏") && InMore("ACC 换算"),
                            "show all restores visibility without changing groups");
                        Toggle("回放录制").IsChecked = false;
                        Escape();
                        Click(panel.Discard);
                        check(Shown("回放录制") && !InMore("ACC 换算") && InMore("本地谱库") && shellBrush.Color == Color.FromRgb(20,22,29) &&
                            primary.Color == Color.FromRgb(255,120,137) && Ui.MotionEnabled == SystemParameters.ClientAreaAnimation,
                            "discard fully rolls back palette, motion and navigation");
                        panel = Open();
                        panel.Select(PreferenceTab.Appearance);
                        panel.CustomColor.Text = "#NO";
                        Click(panel.Save);
                        check(!workspace.IsEnabled && panel.Notice.Text.Contains("主题色") && store.LoadSettings().Appearance == new Appearance(),
                            "invalid color is rejected without changing saved preferences");
                        Option("浅色").IsChecked = true;
                        panel.CustomColor.Text = "#5849BB";
                        Toggle("减少动效").IsChecked = true;
                        panel.Select(PreferenceTab.Sidebar);
                        foreach (var place in Tree(panel.Body).OfType<RadioButton>().Where(b => (string)b.Content == "主导航"))
                            place.IsChecked = true;
                        check(!Shown("更多功能") && !InMore("筛选预设"), "empty More group leaves no dead shortcut");
                        Click(Action("恢复默认分组"));
                        check(Shown("更多功能") && InMore("筛选预设") && !InMore("回放录制"), "restore default groups");
                        Option("下载队列放入更多功能").IsChecked = true;
                        Option("历史记录放入主导航").IsChecked = true;
                        Toggle("我的数据").IsChecked = false;
                        Toggle("我的收藏").IsChecked = false;
                        Click(panel.Save);
                        var preferences = store.LoadSettings();
                        check(preferences.Appearance == new Appearance(true, "#5849BB", true) &&
                            preferences.HiddenSidebar.SequenceEqual(new[] { "favorites", "tracker" }) &&
                            preferences.PrimarySidebar.Contains("history") && !preferences.PrimarySidebar.Contains("queue") &&
                            !session.Scanning && !Shown("我的数据") && !Shown("我的收藏") && session.Selected.Contains("prior-selection"),
                            "saving appearance and sidebar preserves the active selection without rescanning");
                        Click(WidthToggle());
                        window.UpdateLayout();
                        check(Center(WidthToggle()).X < 50, "reduced motion applies the new sidebar width immediately");
                        Click(WidthToggle());
                        Click(Sidebar("更多功能"));
                        await Capture("workspace-light");
                        session.Jobs.Add(new Job { Map = new Chart { Set = 11, Id = 33, Keys = 4, Title = "Demo" } });
                        Click(Sidebar("下载队列"));
                        var inspect = window.Dispatcher.InvokeAsync(CheckLightDownload, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        Click(Sidebar("下载谱包"));
                        await await inspect;
                        session.Jobs.Clear();
                        Directory.CreateDirectory(original.Destination);
                        var savedPack = new Job { Map = new Chart { Set = 12, Id = 34, Keys = 4, Title = "Saved" },
                            State = "已保存", Output = Path.Combine(original.Destination, "12.osz") };
                        File.WriteAllText(savedPack.Part, "UI fixture");
                        await Transfer.Publish(savedPack, savedPack.Part, default);
                        session.Jobs.Add(savedPack);
                        bool TipContains(string button, string text) => Sidebar(button).ToolTip is string tip && tip.Contains(text);
                        Click(Sidebar("下载队列"));
                        check(TipContains("选择 .osz 导入", "保留") && !Shown("删除") && !Shown("清空历史"),
                            "local archive picker stays on the queue without history actions");
                        Click(Sidebar("历史记录"));
                        check(!Shown("导入已保存 (1)") && TipContains("导入", "自动删除") &&
                            !Shown("选择 .osz 导入") && Shown("删除") && !Shown("清空历史") &&
                            !Tree(workspace).OfType<Button>().Any(b => b.ToolTip is "上一页" or "下一页"),
                            "single history record offers only individual actions and no pager");
                        var secondPack = new Job { Map = new Chart { Set = 13, Id = 35, Keys = 4 }, State = "已保存",
                            Output = Path.Combine(original.Destination, "13.osz") };
                        File.Copy(savedPack.Output, secondPack.Output);
                        session.Jobs.Add(secondPack);
                        Click(Sidebar("历史记录"));
                        check(TipContains("导入已保存 (2)", "自动删除") && Shown("清空历史"), "multiple saved records enable batch actions");
                        panel = Open();
                        Toggle("导入成功后删除原谱包").IsChecked = false;
                        Click(panel.Save);
                        check(!session.Scanning && TipContains("导入已保存 (2)", "保留") && TipContains("导入", "保留"),
                            "changing only original cleanup updates history without scanning");
                        session.Jobs.Remove(secondPack);
                        panel = Open();
                        Toggle("导入成功后删除原谱包").IsChecked = true;
                        Click(panel.Save);
                        async Task HistoryAction(string action, string answer)
                        {
                            var respond = window.Dispatcher.InvokeAsync(() =>
                            {
                                var dialog = window.OwnedWindows.OfType<Window>().Single();
                                try
                                {
                                    Click(Tree(dialog).OfType<Button>().Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == answer)));
                                }
                                finally { if (dialog.IsVisible) dialog.Close(); }
                            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                            Click(Sidebar(action));
                            await respond;
                        }
                        await HistoryAction("删除", "取消");
                        check(Shown("导入") && savedPack.InHistory, "canceling history deletion keeps the record");
                        await HistoryAction("删除", "确认删除");
                        check(!Shown("导入已保存 (1)") && !Shown("删除") && !Shown("清空历史") &&
                            Tree(workspace).OfType<TextBlock>().Any(t => t.Text == "暂无历史记录") && File.Exists(savedPack.Output),
                            "removing the last record updates the empty history and leaves the archive intact");
                        Click(Sidebar("下载队列"));
                        check(!Shown("导入已保存 (1)") && Shown("导入"), "a removed saved record is still importable from the queue");
                        for (int i = 0; i < 42; i++)
                            session.Jobs.Add(new Job { Map = new Chart { Set = 100 + i, Title = $"History {i}" }, State = "已取消" });
                        Click(Sidebar("历史记录"));
                        ScrollViewer TaskList() => Tree(workspace).OfType<ScrollViewer>().Single(s => s.Name == "TaskList");
                        Button Page(string tip) => Tree(workspace).OfType<Button>().Single(b => b.ToolTip as string == tip);
                        check(!Page("上一页").IsEnabled && Page("下一页").IsEnabled, "history first page blocks backwards navigation");
                        Click(Page("下一页"));
                        check(Page("上一页").IsEnabled && !Page("下一页").IsEnabled, "history last page blocks forward navigation");
                        Click(Page("上一页"));
                        window.UpdateLayout();
                        TaskList().ScrollToVerticalOffset(200);
                        window.UpdateLayout();
                        await HistoryAction("删除", "确认删除");
                        window.UpdateLayout();
                        check(TaskList().VerticalOffset == 200, "deleting a history row preserves the list scroll position");
                        await HistoryAction("清空历史", "取消");
                        check(session.Jobs.Count(j => j.InHistory) == 41, "canceling a clear leaves all pages untouched");
                        await HistoryAction("清空历史", "确认清空");
                        check(session.Jobs.Single() == savedPack && !Shown("删除") && !Shown("清空历史"),
                            "clearing history removes records from every page");
                        session.Jobs.Clear();
                        Click(Sidebar("谱面筛选"));
                        panel = Open();
                        panel.Select(PreferenceTab.Sidebar);
                        check(Toggle("我的收藏").IsChecked == false && panel.DraftAppearance == preferences.Appearance &&
                            Option("历史记录放入主导航").IsChecked == true && Option("下载队列放入更多功能").IsChecked == true,
                            "saved choices survive reopening");
                        Click(Action("全部显示"));
                        Click(Action("恢复默认分组"));
                        panel.Select(PreferenceTab.Appearance);
                        Click(Action("恢复默认"));
                        Click(panel.Save);
                        check(Shown("我的数据") && Shown("我的收藏") && store.LoadSettings().Appearance == new Appearance() &&
                            primary.Color == Color.FromRgb(255,120,137), "reset restores default dark coral and all sidebar entries");
                        panel = Open();
                        var picker = Tree(panel.Body).OfType<ListBox>().Single();
                        picker.SelectedIndex = -1;
                        panel.Categories.SelectedIndex = -1;
                        check(picker.SelectedIndex == 4 && panel.Categories.SelectedIndex == 0, "category and source cannot be deselected");
                        picker.SelectedIndex = 3;
                        Tree(panel.Body).OfType<CheckBox>().First().IsChecked = true;
                        Toggle("全部下载完成后再导入").IsChecked = true;
                        check(Toggle("导入成功后删除原谱包").IsChecked == true, "new downloads default to cleanup after import");
                        Toggle("导入成功后删除原谱包").IsChecked = false;
                        panel.Select(PreferenceTab.Account);
                        Tree(panel.Body).OfType<PasswordBox>().Single().Password = "sample";
                        check(Toggle("提前查询谱面").IsChecked == true, "Tracker first-batch prefetch can be disabled in account settings");
                        Toggle("提前查询谱面").IsChecked = false;
                        check(Toggle("启动时预加载首批谱面").IsChecked == false, "startup requests require a separate opt-in");
                        Toggle("启动时预加载首批谱面").IsChecked = true;
                        panel.Select(PreferenceTab.Library);
                        var library = Tree(panel.Body).OfType<TextBox>().First();
                        library.Text = "bad-path";
                        panel.Select(PreferenceTab.General);
                        Click(panel.Cancel);
                        Click(panel.Save);
                        check(panel.Heading.Text == "文件库" && library.IsEnabled && !panel.Discard.IsVisible &&
                              session.Config.Library == "" && store.LoadSettings().Token() == "",
                            "validation in save-on-exit returns to the editable directory without partial writes");
                        library.Text = Directory.CreateDirectory(Path.Combine(store.Root, "library")).FullName;
                        panel.Select(PreferenceTab.Online);
                        var destination = Tree(panel.Body).OfType<TextBox>().Single();
                        destination.Text = library.Text;
                        panel.Select(PreferenceTab.Game);
                        Click(panel.Save);
                        check(panel.Heading.Text == "在线谱面" && panel.Notice.Text.Contains("重叠"), "overlapping destination remains blocked");
                        destination.Text = original.Destination;
                        session.Config = session.Config with { ChartSource = ChartRoute.OfficialOnly };
                        Click(panel.Save);
                        while (session.Scanning) await Task.Delay(25);
                        var saved = store.LoadSettings();
                        check(!Shown("仅可获取"), "authorized library does not offer redundant availability filtering");
                        check(workspace.IsEnabled && saved.AutoScan && saved.ImportAfterDownloads && !saved.DeleteImportedPacks &&
                              saved.Cleanup && saved.Library == library.Text && saved.Token() == "sample" && !saved.PrefetchTracker && saved.PrefetchTrackerOnStartup &&
                              saved.Source == "授权文件库" && session.ActiveSource == saved.Source &&
                              saved.PreferredKeys == 4 && saved.ChartSource == ChartRoute.OfficialOnly,
                            "save updates active source, persists all sections and preserves separately committed values");
                        panel = Open();
                        panel.Select(PreferenceTab.Account);
                        check(Tree(panel.Body).OfType<PasswordBox>().Single().Password == "sample", "Tracker key is restored in masked input");
                        check(Toggle("启动时预加载首批谱面").IsChecked == true && Toggle("提前查询谱面").IsChecked == false,
                            "startup and draft query options are saved separately");
                        Click(Tree(panel.Body).OfType<Button>().Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == "前往账号页")));
                        check(workspace.IsEnabled && Tree(workspace).OfType<TextBlock>().Any(t => t.Text == "用官网成绩安排练习"),
                            "account shortcut dismisses settings and opens the existing account screen");
                        session.Selected.Add("keep");
                        Click(Sidebar("启动游戏"));
                        var start = launches.Single();
                        check(start.FileName == original.Game && start.WorkingDirectory == Path.GetDirectoryName(original.Game) &&
                              !start.UseShellExecute && start.ArgumentList.Count == 0 && start.Arguments == "",
                            "sidebar starts the configured game without chart or URL arguments");
                        check(session.Selected.Contains("keep") && session.Sent.Count == 0 && session.Jobs.Count == 0 &&
                              Tree(workspace).OfType<TextBlock>().Any(t => t.Text == "用官网成绩安排练习"),
                            "launch preserves page, selection and queue");
                        failLaunch = true;
                        Click(Sidebar("启动游戏"));
                        check(workspace.IsEnabled && Tree(shell).OfType<TextBlock>().Any(t => t.IsVisible && t.Text.Contains("模拟启动失败")),
                            "a launch failure is reported without leaving the current page");
                        failLaunch = false;
                        File.Delete(original.Game);
                        Click(Sidebar("启动游戏"));
                        window.UpdateLayout();
                        panel = shell.Children.OfType<SettingsPanel>().Single();
                        check(panel.Heading.Text == "游戏目录" && panel.Notice.Text.Contains("osu!.exe") && launches.Count == 1,
                            "missing executable opens the game settings without starting a process");
                        var game = Tree(panel.Body).OfType<TextBox>().First();
                        game.Text = Path.Combine(store.Root, "wrong.exe");
                        File.WriteAllText(game.Text, "");
                        Click(panel.Save);
                        check(!workspace.IsEnabled && panel.Notice.Text.Contains("osu!.exe") && store.LoadSettings().Game == original.Game,
                            "an unrelated executable cannot be saved as the game");
                        game.Text = Path.Combine(Directory.CreateDirectory(Path.Combine(store.Root, "new path")).FullName, "osu!.exe");
                        File.WriteAllText(game.Text, "");
                        Click(panel.Save);
                        while (session.Scanning) await Task.Delay(25);
                        Click(Sidebar("启动游戏"));
                        check(launches.Count == 2 && launches[1].FileName == game.Text && store.LoadSettings().Game == game.Text,
                            "launch uses the corrected game path immediately after saving");
                        done.TrySetResult();
                    }
                    catch (Exception ex) { done.TrySetException(ex); }
                    finally { app.Shutdown(); }
                };
                app.Run(window);
            }
            catch (Exception ex) { done.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
