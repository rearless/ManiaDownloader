namespace Mania;

public partial class MainView
{
    TextBox? pageInput;
    Button? jumpButton, countingNext;
    StackPanel PageControls()
    {
        var tracker = Tracker;
        int current = tracker?.Current ?? vm.Page;
        int total = tracker?.AvailablePages ?? Pages;
        pageInput = null;
        jumpButton = countingNext = null;
        if (FirstBatchInterrupted || vm.Results.Count == 0 && !CanLoad && !vm.Searching)
            return Row();
        if (!Local && vm.Searching && vm.RemotePage == 0 && tracker is not { Loaded: > 0 })
            return Row(T("正在查询…", 12, Muted));
        bool back = current > 0;
        bool forward = current + 1 < total || (tracker == null && CanLoad) ||
            !vm.Searching && tracker is { Counting: true, PartialPage: false };
        Button Arrow(string glyph, string tip, int target, bool enabled)
        {
            var button = Flat("", () => GoToPage(target), glyph).Tip(tip);
            button.IsEnabled = enabled && (!vm.Searching || vm.CountingAll && tracker is { Counting: true });
            System.Windows.Automation.AutomationProperties.SetName(button, tip);
            return button;
        }
        var prev = Arrow("\uE76B", "上一页", current - 1, back);
        var next = Arrow("\uE76C", "下一页", current + 1, forward);
        if (tracker == null)
        {
            string label = CanLoad ? $"第 {current + 1} 页  ·  还有更多" : $"{current + 1} / {total}";
            return Row(prev, T(label, 12, Muted, true), next);
        }

        bool paused = vm.SearchInterrupted && vm.RetryPage == null;
        Button CountAll() => Btn(paused ? "继续统计" : "统计全部",
            () => _ = vm.Search(vm.Applied, src, true, true), Soft, Pink)
            .Tip("读取剩余候选，计算准确总页数。可随时停止，已读取的结果会保留。").Space(8);
        Button ContinuePage() => Btn(tracker.Matched == 0 ? "继续查找" : "补齐本页",
            () => GoToPage(current), Soft, Light).Tip("从上次检查的位置继续筛选").Space(6);
        if (tracker.Counting && (vm.Searching || paused || tracker.Matched == 0))
        {
            if (vm.CountingAll) countingNext = next;
            string state = vm.Searching ? vm.CountingAll ? "总页数统计中" : "查找中" :
                paused ? "统计未完成" : "按需加载";
            var pager = Row(prev, T($"第 {current + 1} 页  ·  {state}", 13, Light, true),
                !vm.Searching && tracker.PartialPage ? ContinuePage() : next);
            if (!vm.Searching) pager.Children.Add(CountAll());
            return pager;
        }
        var input = Edit((current + 1).ToString(), 55).Tip(tracker.Counting
            ? "输入页码，按回车查找到该页。跳到较远的页面需要一些时间。" : "输入页码，按回车跳转");
        input.HorizontalContentAlignment = HorizontalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(input, "跳转页码");
        input.GotKeyboardFocus += (_, _) => input.SelectAll();
        void Jump()
        {
            if (vm.Searching) return;
            if (!int.TryParse(input.Text, out int page) || page < 1 || page > tracker.JumpLimit)
            {
                Say(tracker.Counting ? $"请输入 1 到 {tracker.JumpLimit} 之间的页码，实际页数尚未统计" : $"请输入 1 到 {total} 之间的页码");
                input.SelectAll();
                return;
            }
            GoToPage(page - 1);
        }
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Jump(); }
            if (e.Key == Key.Escape) { input.Text = (current + 1).ToString(); e.Handled = true; }
        };
        pageInput = input;
        jumpButton = Btn("跳转", Jump, Soft, Pink).Space(6);
        if (tracker.Counting)
            return Row(Arrow("\uE892", "首页", 0, back), prev, T("第").Space(2, 0, 6), input,
                T("页").Space(6, 0, 2), tracker.PartialPage ? ContinuePage() : next, jumpButton, CountAll());
        string pages = !tracker.Filtered && tracker.Capped ? $"/  上限 {total:N0} 页" : $"/  {total:N0} 页";
        return Row(Arrow("\uE892", "首页", 0, back), prev, input,
            T(pages, 13, Light, true).Space(9, 0, 4), next,
            Arrow("\uE893", "末页", total - 1, forward),
            jumpButton);
    }

    async void GoToPage(int target)
    {
        if (target < 0 || vm.Searching && !vm.CountingAll) return;
        if (Tracker is { } tracker)
        {
            if (target >= tracker.JumpLimit) return;
            if (target == tracker.Current && !tracker.PartialPage && vm.RetryPage != target)
            {
                scroll.ScrollToTop();
                return;
            }
            await vm.GoToTracker(target);
            if (Tracker == tracker && !vm.SearchInterrupted && target > tracker.Current)
                Say(tracker.More ? "还没找到下一页的匹配谱面，可以继续查找" : "已到最后一页");
            return;
        }
        if (target >= Pages && CanLoad)
        {
            int section = tab, version = vm.SearchVersion;
            bool partial = vm.Results.Count < target * Size;
            await vm.Search(vm.Applied, src, true);
            await WaitFilter();
            if (tab != section || version != vm.SearchVersion || vm.SearchInterrupted) return;
            if (partial || target >= Pages)
            {
                if (CanLoad) Say("新结果已合并，优先补齐当前页");
                return;
            }
        }
        vm.Anchor = -1;
        vm.Page = Math.Clamp(target, 0, Pages - 1);
        Render();
    }
}
