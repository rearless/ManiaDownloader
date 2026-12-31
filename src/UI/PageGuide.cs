using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace Mania;

internal record GuideStep(string Target, string Title, string Text);

internal sealed class PageGuide : Canvas
{
    readonly FrameworkElement host;
    readonly GuideStep[] steps;
    readonly Action<bool> close;
    readonly Border card;
    readonly TextBlock title = T("", 20, Light, true), detail = Para(""), count = T("", 13, Muted, true);
    readonly CheckBox automatic;
    readonly Button next, back;
    readonly StackPanel segments = Row();
    int index;
    FrameworkElement? target;
    internal Rect Highlight { get; private set; }

    public PageGuide(FrameworkElement host, string page, string icon, GuideStep[] steps, bool auto, Action<bool> close)
    {
        this.host = host;
        this.steps = steps;
        this.close = close;
        Background = Brushes.Transparent;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(this, page + "引导");
        AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
        detail.FontSize = 14;
        detail.LineHeight = 23;
        var header = Dock(Row(I(icon, 16, Pink), T(page, 14, Pink, true).Space(9)), Row(segments, count.Space(6)));
        var skip = Flat("跳过此页", Finish).Tip("关闭本页引导 (Esc)");
        skip.HorizontalAlignment = HorizontalAlignment.Left;
        skip.Padding = M(0, 3, 10, 3);
        next = Hot("下一步", Advance);
        next.MinWidth = 84;
        back = Btn("上一步", () => Move(-1), Soft, Light, "", 36);
        var actions = Dock(skip, Row(back, next.Space(9)));
        automatic = new CheckBox
        {
            Content = T("首次打开页面时显示引导", 12, Muted).Space(4),
            IsChecked = auto, VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand
        };
        var footer = Dock(automatic, T("F1  重看", 12, Muted));
        card = Box(Col(header, title.Space(0, 17), detail.Space(0, 7), actions.Space(0, 16),
            Rule().Space(0, 17, 0, 13), footer), Ui.Panel, 22, 13);
        card.BorderBrush = B(Line);
        card.BorderThickness = new Thickness(1);
        card.Width = 404;
        Children.Add(card);
        Move(0);
        Loaded += (_, _) => { LayoutUpdated += Position; Position(null, EventArgs.Empty); next.Focus(); };
        Unloaded += (_, _) => LayoutUpdated -= Position;
    }

    void Finish()
    {
        LayoutUpdated -= Position;
        close(automatic.IsChecked == true);
    }
    void Advance()
    {
        if (index == steps.Length - 1) Finish();
        else Move(1);
    }

    void Move(int delta)
    {
        index = Math.Clamp(index + delta, 0, steps.Length - 1);
        target = null;
        title.Text = steps[index].Title;
        detail.Text = steps[index].Text;
        count.Text = $"{index + 1} / {steps.Length}";
        segments.Children.Clear();
        for (int i = 0; i < steps.Length; i++)
        {
            var segment = Box(null, i <= index ? Pink : Soft, 0, 2);
            segment.Width = 15;
            segment.Height = 4;
            segments.Children.Add(segment.Space(0, 0, 4));
        }
        back.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
        next.Content = T(index == steps.Length - 1 ? "完成" : "下一步", 13, "#311225", true);
        if (IsLoaded)
        {
            next.Focus();
            FadeIn(card);
        }
    }

    internal void HandleKey(KeyEventArgs e)
    {
        if (e.Key is not (Key.Escape or Key.Right or Key.Left))
        {
            if (!IsKeyboardFocusWithin && e.Key != Key.System)
            {
                next.Focus();
                e.Handled = true;
            }
            return;
        }
        e.Handled = true;
        if (e.IsRepeat) return;
        if (e.Key == Key.Escape) Finish();
        else Move(e.Key == Key.Right ? 1 : -1);
    }

    // Searching, scanning and transfer updates can replace controls while a step is open.
    void Position(object? sender, EventArgs args)
    {
        if (!IsVisible || card.ActualHeight == 0) return;
        if (target == null || !target.IsVisible || !host.IsAncestorOf(target))
            target = LogicalTreeHelper.FindLogicalNode(host, steps[index].Target) as FrameworkElement;
        var bounds = new Rect(RenderSize);
        var area = Rect.Empty;
        if (target is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 } && FindCommonVisualAncestor(target) != null)
        {
            area = target.TransformToVisual(this).TransformBounds(new Rect(target.RenderSize));
            area.Inflate(5, 5);
            area.Intersect(bounds);
        }
        const int gap = 16;
        double w = card.ActualWidth, h = card.ActualHeight;
        double x = (ActualWidth - w) / 2, y = (ActualHeight - h) / 2;
        if (!area.IsEmpty)
        {
            x = area.Left + (area.Width - w) / 2;
            if (area.Bottom + gap * 2 + h <= ActualHeight) y = area.Bottom + gap;
            else if (area.Top >= gap * 2 + h) y = area.Top - gap - h;
            else if (area.Right + gap * 2 + w <= ActualWidth) x = area.Right + gap;
            else if (area.Left >= gap * 2 + w) x = area.Left - gap - w;
            else
            {
                // A long list fills the remaining page. Show its first few visible rows.
                area.Height = Math.Max(0, ActualHeight - area.Top - h - gap * 2);
                y = area.Bottom + gap;
            }
        }
        SetLeft(card, Math.Clamp(x, gap, Math.Max(gap, ActualWidth - w - gap)));
        SetTop(card, Math.Clamp(y, gap, Math.Max(gap, ActualHeight - h - gap)));
        if (area == Highlight) return;
        Highlight = area;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var mask = new GeometryGroup { FillRule = FillRule.EvenOdd };
        mask.Children.Add(new RectangleGeometry(new Rect(RenderSize)));
        if (!Highlight.IsEmpty) mask.Children.Add(new RectangleGeometry(Highlight, 9, 9));
        dc.DrawGeometry(B("#A5101018"), null, mask);
        if (!Highlight.IsEmpty) dc.DrawRoundedRectangle(null, new Pen(B(Pink), 2), Highlight, 9, 9);
    }
}

public partial class MainView
{
    PageGuide? guide;

    void ShowGuide(bool automatic = false)
    {
        if (guide != null || bulkStop != null || preview != null) return;
        var (page, key, icon) = sidebarItems.Single(item => item.Page == (settingsPanel == null ? tab : 6));
        if (automatic && (page == SearchPage || !onboarding.Automatic || onboarding.Seen.Contains(key))) return;
        var steps = GuideSteps(key);
        if (steps.Length == 0) return;

        var host = settingsPanel ?? (FrameworkElement)shell.Children[0];
        var previousFocus = Keyboard.FocusedElement;
        guide = new PageGuide(host, titles[page], icon, steps, onboarding.Automatic, show =>
        {
            shell.Children.Remove(guide);
            guide = null;
            host.IsHitTestVisible = true;
            if (previousFocus is UIElement { IsVisible: true } target) target.Focus();
            else if (settingsPanel != null) settingsPanel.Categories.Focus();
            else if (tab == SearchPage) officialQuery?.Focus();
            else if (tab == FilterPage) keyword.Focus();
            else host.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            onboarding.Seen.Add(key);
            onboarding.Automatic = show;
            SaveOnboarding();
        });
        host.IsHitTestVisible = false;
        shell.Children.Add(guide);
    }

    GuideStep[] GuideSteps(string key) => key switch
    {
        "search" => [
            new("OfficialSearchBar", "搜索 osu! 官网", "输入歌名、曲师、谱师、SID 或官网谱面链接，按回车搜索。纯数字按 SID 查询，搜数字歌名请加英文双引号。首次搜索需要连接 osu! 账号。按键数、星数或键型选谱请打开「谱面筛选」。")
        ],
        "filters" => [
            new("PageActions", "选择谱面来源", vm.Osu.Connected
                ? $"已连接 {vm.Osu.Username}。在「数据源」中选择「osu! 官网」查找在线谱面，或选择「本地谱库」练习已有的歌。"
                : "「公开目录」无需登录。连接账号后可以切换到「osu! 官网」。想练习已有的歌，就选「本地谱库」。"),
            new("Filters", "缩小练习范围", "选 4K 或 7K，展开「星数 / 键型」设置星数和 BPM。左键包含键型，右键排除，按回车搜索。"),
            new("Charts", "挑选喜欢的难度", "单击选中，按住 Ctrl 多选，双击查看详情。点播放键试听，再点一次停止。宽窗口右侧可以切歌，点爱心加入收藏。"),
            new("Selection", "下载选中的谱面", "点「下载所选」选择来源和保存位置，也可以选择下载后导入 lazer。「全部导入」会处理所有匹配页。")
        ],
        "pp" => [
            new("PpSources", "选择推荐方式", "「本地推荐」会同步你的 osu! 成绩，在本机计算。想按玩家名查询，可以切换到 AlphaOSU。"),
            new("PpFilters", "找有机会刷新纪录的谱面", "选好键数和筛选范围，再点「查找 PP 图」。首次使用本地推荐可点「连接账号并查找」。"),
            new("PpList", "读懂推荐结果", "预测 PP 是这张图的预估表现分，期望涨幅还会考虑现有成绩。双击查看详情，勾选后可以批量下载。")
        ],
        "accuracy" => [
            new("AccuracyEstimate", "只有 lazer ACC 时，先看范围", "输入结算页的百分比，例如 98.50。相同的 lazer ACC 可能有不同的 MAX 占比，因此 stable ACC 也可能不同。"),
            new("AccuracyCounts", "用判定次数换算", "按结算页填写六项判定，空白按 0 次计算。也可以直接拖入一份 osu!mania 的 .osr 回放，自动填入判定并计算 stable ACC。")
        ],
        "queue" => [
            new("TaskList", "查看每组谱面的进度", "从「谱面搜索」或「谱面筛选」加入的任务会列在这里。同一谱面组的难度会合并显示。下载失败时可以重试或换源。"),
            new("Acquisition", "补齐待获取的谱包", "点「下载谱包」选择下载源。已经用浏览器下载了 .osz？选择接收目录，软件会自动匹配队列中的谱面。"),
            new("TaskTools", "控制队列和导入", "用「全部暂停」和「全部继续」控制任务。也可以点「选择 .osz 导入」，把本机已有的谱包发送给 lazer。")
        ],
        "library" => [
            new("PageActions", "扫描本机谱面", "点「重新扫描」更新索引。找不到已经安装的谱面时，到「软件设置 → 游戏目录」检查 lazer 数据目录。"),
            new("Filters", "从已有谱面中挑歌", "按键数、星数或键型查找练习曲。想看到已安装的谱面，请关闭「排除已有」。"),
            new("Charts", "查看键型和手部负荷", "双击查看分析结果，包括左右手占比和峰值密度。详情中有「回放预览」时，还能直接查看演奏。")
        ],
        "favorites" when Music => [
            new("MusicFolders", "从 lazer 收藏夹选歌", "这里会读取游戏数据目录里的收藏夹。还没建收藏夹时，先听「全部本地音乐」。在游戏里修改收藏后，点「刷新收藏夹」。"),
            new("MusicSongs", "播放整首歌", "点一首歌开始播放，或搜索曲名、曲师后点「播放全部」。同一首音频只列一次。原先点爱心保存的谱面在上方「爱心谱面」里。"),
            new("MusicControls", "控制播放", "用空格播放或暂停，拖动进度条跳转。点播放模式可切换循环和随机。切到其他页面或最小化后仍会播放。")
        ],
        "favorites" => [
            new("Charts", "收藏想练的难度", "在「谱面筛选」或推荐结果中点爱心，就能在这里找到它。再次点爱心即可移出收藏，已下载的文件会保留。"),
            new("Filters", "在收藏里筛选", "输入歌名或选择键数，点「搜索」。如果收藏的歌没有出现，点「重置」清除其他条件，再检查键数。"),
            new("Selection", "抽一组今天的练习", "在底部填入谱面组数，点「随机选」。确认选中范围后，可以下载所选谱包或加入队列。")
        ],
        "history" => [
            new("TaskList", "查看和管理记录", "原谱包还在时，可以打开目录或再次导入。点右侧「删除」可移除单条记录，谱包和下载队列都会保留。"),
            new("TaskTools", "管理历史记录", "多条记录时可用「清空历史」移除所有页的记录。删除记录不会删除谱包，已发送的谱包仍按原设置检查导入结果。")
        ],
        "presets" => [
            new("PresetList", "直接载入一套练习条件", "按键数找到练习项目，点「载入」就会用当前数据源搜索。带随机数量的预设还会自动选谱。"),
            new("PageActions", "保存常用筛选", "点「保存当前筛选」核对条件并命名，也可以点「导入预设」读取导出的 JSON 文件。同名预设会自动加序号。")
        ],
        "settings" => [
            new("Categories", "按用途查找设置", "在「账号」管理官网授权和 Tracker 密钥，在「游戏目录」指定 lazer。「侧栏管理」能把常用页面放在主导航，把其他页面移入「更多功能」或隐藏。"),
            new("Body", "调整当前分类", "切换分类会保留正在编辑的内容。「常规」可以修改谱面筛选的数据源、启动扫描和自动导入等选项。"),
            new("Save", "保存更改", "点「保存设置」或按 Ctrl+S 应用修改。按 Esc 可返回原页面，有未保存的更改时会先询问。")
        ],
        "tracker" => [
            new("TrackerQuery", "查询 Mania Tracker 数据", "先在「软件设置 → 账号」填写 Tracker 个人密钥。然后输入玩家名或数字 ID，也可以尝试读取本机 lazer 账号。"),
            new("TrackerReport", "比较不同键数的表现", "查询成功后，切换 4K 或 7K 查看实力变化、各键型评级和成绩。这里只显示 Tracker 收录的数据。")
        ],
        "account" when vm.Osu.Connected => [
            new("OsuActions", "查看自己的账号或查询玩家", "默认显示已连接的账号。输入玩家名或 ID 查询公开资料，点「查看自己」返回。可以在这里断开授权。"),
            new("OsuProfile", "用成绩安排练习", "查看排名、最佳成绩和最近游玩。「低于 95%」可以找出值得重练的难度，「练习建议」会按键数分析表现。")
        ],
        "account" => [
            new("OsuActions", "连接 osu! 官网", "点「连接 osu! 账号」，按提示创建个人 OAuth 应用。填写官网生成的客户端信息，再到浏览器中确认授权。"),
            new("OsuProfile", "连接后能做什么", "你可以查询官网排名和成绩，按 4K 或 7K 获取练习建议，也可以在搜谱时核对哪些谱面还没有成绩。")
        ],
        "chat" when vm.Osu.ChatEnabled => [
            new("ChatFriends", "选择聊天好友", "按名字或 ID 筛选 osu! 好友。在线好友排在前面，有新消息时名字旁会出现提示。"),
            new("ChatComposer", "发送私信", "选择好友后，按 Enter 或点「发送」发出消息。切换好友时会保留各自的草稿，离开聊天页面后清空。")
        ],
        "chat" => [
            new("ChatAuthorize", "用本人的 osu! 账号授权", "需要用创建 OAuth 应用的账号确认聊天权限。已有连接时可以沿用本机保存的密钥。")
        ],
        "replay" => [
            new("LocalReplays", "载入一段回放", "点「扫描」查找本机记录，按曲名或玩家筛选。也可以把 .osr 拖入页面，缺少谱面时再补选 .osu 或 .osz。"),
            new("Playback", "预览和定位", "空格播放或暂停，F11 全屏，左右键跳转 5 秒。点「自定义画面」勾选要显示的内容。按 Ctrl+O 调整亮度、卷速、ACC 算法和导出音量。"),
            new("ExportOptions", "导出视频和封面", "点「导出录制」预览 16:9 和 4:3 封面。选「纯封面」只保留谱面原图。点「仅导出封面」保存两张图，或点「开始导出」同时保存 MP4 视频。导出视频需要 FFmpeg。")
        ],
        _ => []
    };
}
