namespace Mania;

public partial class MainView
{
    TextBox? pageInput;
    Button? jumpButton;
    StackPanel PageControls()
    {
        int current = Tracker?.Current ?? vm.Page;
        int total = Tracker?.PageCount ?? Pages;
        bool back = current > 0;
        bool forward = current + 1 < total || (Tracker == null && CanLoad);
        Button Arrow(string glyph, string tip, int target, bool enabled)
        {
            var button = Flat("", () => GoToPage(target), glyph).Tip(tip);
            button.IsEnabled = enabled && !vm.Searching;
            System.Windows.Automation.AutomationProperties.SetName(button, tip);
            return button;
        }
        var prev = Arrow("\uE76B", "上一页", current - 1, back);
        var next = Arrow("\uE76C", "下一页", current + 1, forward);
        if (Tracker == null)
        {
            pageInput = null;
            return Row(prev, T($"{current + 1} / {total}", 12, Muted, true), next);
        }

        var input = Edit((current + 1).ToString(), 55).Tip("输入页码，按回车跳转");
        input.HorizontalContentAlignment = HorizontalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(input, "跳转页码");
        input.GotKeyboardFocus += (_, _) => input.SelectAll();
        void Jump()
        {
            if (vm.Searching) return;
            if (!int.TryParse(input.Text, out int page) || page < 1 || page > total)
            {
                Say($"请输入 1 到 {total} 之间的页码");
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
        return Row(Arrow("\uE892", "首页", 0, back), prev, input,
            T($"/  {total:N0} 页", 13, Light, true).Space(9, 0, 4), next,
            Arrow("\uE893", "末页", total - 1, forward), jumpButton = Btn("跳转", Jump, Soft, Pink).Space(6));
    }

    async void GoToPage(int target)
    {
        if (vm.Searching || target < 0) return;
        if (Tracker is { } tracker)
        {
            if (target >= tracker.PageCount) return;
            if (target == tracker.Current && vm.RetryPage != target)
            {
                scroll.ScrollToTop();
                return;
            }
            await vm.GoToTracker(target);
            return;
        }
        if (target >= Pages && CanLoad)
        {
            int section = tab;
            await vm.Search(vm.Applied, src, true);
            await WaitFilter();
            if (tab != section) return;
            if (target >= Pages && CanLoad) Say("新结果已合并，尚未填满下一页，可继续加载");
        }
        vm.Page = Math.Clamp(target, 0, Pages - 1);
        Render();
    }
}
