using System.Windows.Automation;

namespace Mania;

public partial class MainView
{
    TextBox? officialQuery;
    SearchCoverWall? searchWall;

    static StackPanel SearchKey(string key, string label)
    {
        var text = T(key, 13);
        text.FontFamily = new FontFamily("Consolas");
        var cap = Box(text, "Transparent", 0, 4);
        cap.BorderBrush = B(Muted);
        cap.BorderThickness = new Thickness(1);
        cap.Padding = M(6, 2, 6, 2);
        return Row(cap, T(label).Space(7));
    }

    void ShowBeatmapSearch()
    {
        var input = officialQuery = Edit();
        input.Background = Brushes.Transparent;
        input.BorderThickness = new Thickness(0);
        input.FontSize = 16;
        input.MinHeight = 44;
        const string prompt = "歌名、曲师、谱师、SID 或谱面链接";
        AutomationProperties.SetName(input, "搜索 osu! 官网谱面");
        AutomationProperties.SetHelpText(input, prompt);
        var hint = T(prompt, 16, Muted).Space(9);
        hint.IsHitTestVisible = false;
        var field = new Grid();
        field.Children.Add(input);
        field.Children.Add(hint);
        var clear = Flat("", () => { input.Clear(); input.Focus(); }, "\uE711").Tip("清空搜索");
        AutomationProperties.SetName(clear, "清空搜索");
        clear.Visibility = Visibility.Collapsed;
        var submit = Hot("搜索", () => { });
        submit.Content = Row(T("搜索", 14, "#311225", true), I("\uE72A", 17, "#311225").Space(12));
        AutomationProperties.SetName(submit, "搜索");
        submit.Width = 100;
        submit.Height = 48;
        var search = Box(Dock(field, Row(clear.Space(0, 0, 6), submit), I("\uE721", 20).Space(13, 0, 5)), Ui.Panel, 8, 15);
        search.Name = "OfficialSearchBar";
        search.BorderThickness = new Thickness(1);
        search.BorderBrush = B(Line);
        search.IsKeyboardFocusWithinChanged += (_, _) => search.BorderBrush = B(search.IsKeyboardFocusWithin ? Pink : Line);
        search.VerticalAlignment = VerticalAlignment.Center;
        var art = searchWall ??= new SearchCoverWall();
        art.Visibility = Visibility.Visible;
        art.LoadFrom(vm.Config);
        var divider = new Border { Background = B(Pink), Height = 1, Width = 28 };
        var strap = Row(I("\uE7F6", 18, Pink), T("OSU!MANIA", 13, Pink, true).Space(12),
            divider.Space(14, 0, 14), T("BEATMAP SEARCH", 13, Pink, true));
        var title = T("谱面搜索", 68, Light, true);
        title.FontWeight = FontWeights.Bold;
        TextOptions.SetTextFormattingMode(title, TextFormattingMode.Ideal);
        var intro = Col(strap, title.Space(0, 14, 0, 28));
        var jump = Btn("按键数和星数筛选", () => { Navigate(FilterPage); ShowGuide(automatic: true); }, "#72" + Side[1..]);
        jump.Content = Row(T("按键数和星数筛选", 13, Light, true), I("\uE8A7", 14, Light).Space(8));
        jump.Padding = M(10, 3, 10, 3);
        AutomationProperties.SetName(jump, "按键数和星数筛选");
        var shortcuts = Dock(Row(SearchKey("Enter", "搜索"), SearchKey("Esc", "清空").Space(20)), jump).Space(0, 18);
        var back = Flat("返回搜索首页", () => { input.Clear(); input.Focus(); }, "\uE72B");
        var heading = Dock(T("谱面搜索", 27, Light, true), back).Space(0, 0, 0, 18);
        var rows = Col();
        var list = Scroll(rows).Space(0, 20);
        var page = Frame(list, Col(intro, heading, search, shortcuts));
        var root = new Grid { Children = { art, page } };

        void ArrangeSearch()
        {
            bool home = list.Visibility == Visibility.Collapsed;
            double width = root.ActualWidth;
            page.Width = home ? Math.Clamp(width * .47, 500, 650) : Math.Clamp(width - 96, 500, 930);
            title.FontSize = Math.Clamp(width * .06, 52, 82);
            page.Margin = home ? M(width * .07) : M(0, 32, 0, 20);
            page.HorizontalAlignment = home ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            page.VerticalAlignment = home ? VerticalAlignment.Center : VerticalAlignment.Stretch;
            intro.Visibility = shortcuts.Visibility = art.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
            heading.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        }
        list.Visibility = Visibility.Collapsed;
        root.SizeChanged += (_, _) => ArrangeSearch();
        ArrangeSearch();
        content.Content = root;

        submit.Click += (_, _) => Submit();
        input.Loaded += (_, _) => input.Focus();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Submit(); }
            if (e.Key == Key.Escape) { e.Handled = true; input.Clear(); }
        };
        input.TextChanged += (_, _) =>
        {
            StopOsu();
            rows.Children.Clear();
            submit.IsEnabled = true;
            hint.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            clear.Visibility = input.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (list.Visibility != Visibility.Visible) return;
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                list.Visibility = Visibility.Collapsed;
                ArrangeSearch();
            }
            else rows.Children.Add(Centered("按回车重新搜索").Space(0, 24));
        };

        void Submit()
        {
            string query = input.Text.Trim();
            if (query.Length == 0 || !submit.IsEnabled) { input.Focus(); return; }
            if (!vm.Osu.Connected && !ShowOsuLogin()) { input.Focus(); return; }
            StopOsu();
            osuRequest = new();
            list.Visibility = Visibility.Visible;
            ArrangeSearch();
            list.ScrollToTop();
            rows.Children.Clear();
            LoadOfficialResults(query, rows, submit, osuRequest.Token);
        }
    }

    void LoadOfficialResults(string query, StackPanel rows, Button submit, CancellationToken ct)
    {
        BeatmapTarget? target;
        try { target = BeatmapTarget.Parse(query); }
        catch (FormatException e)
        {
            rows.Children.Add(Centered(e.Message, 14, Gold).Space(0, 24));
            return;
        }

        // Keep the website's order and cursor independent of the filter page.
        var catalog = new OsuCatalog(vm.Osu);
        if (query is ['"', _, .., '"'] && query[1..^1].All(char.IsAsciiDigit)) query = query[1..^1];
        var filter = new Filter { Keys = 0, Query = query };
        var seen = new HashSet<int>();
        var pending = new Queue<Chart>();
        int batch = 0;
        bool hasMore = false;
        string empty = "没有匹配的谱面";
        var footer = new ContentControl { HorizontalAlignment = HorizontalAlignment.Center }.Space(0, 10, 0, 10);
        rows.Children.Add(footer);
        _ = More();

        async Task More()
        {
            if (ct.IsCancellationRequested || !vm.Osu.Connected && !ShowOsuLogin()) return;
            submit.IsEnabled = false;
            footer.Content = T("正在搜索 osu! 官网…", 13, Muted);
            try
            {
                if (pending.Count == 0)
                {
                    var result = target is { } exact
                        ? await vm.Osu.LookupBeatmap(exact, ct)
                        : await catalog.Page(filter, batch, ct);
                    ct.ThrowIfCancellationRequested();
                    batch++;
                    hasMore = result.More;
                    if (result.Note != "") empty = result.Note;
                    foreach (var map in result.Maps)
                        if (seen.Add(map.Id)) pending.Enqueue(map);
                }
                for (int i = 0; i < Size && pending.TryDequeue(out var map); i++)
                {
                    var cover = covers.Make(map, vm.Config.Covers);
                    var row = OsuChartRow(map);
                    row.Background = Brushes.Transparent;
                    row.Margin = new Thickness(0);
                    var entry = Box(Dock(row, null, cover.Space(8)), "Transparent", 0, 10);
                    entry.MouseEnter += (_, _) => entry.Background = B(Ui.Panel);
                    entry.MouseLeave += (_, _) => entry.Background = Brushes.Transparent;
                    rows.Children.Insert(rows.Children.Count - 1, entry.Space(0, 0, 8, 4));
                }
                footer.Content = pending.Count > 0 || hasMore ? Btn("加载更多", () => _ = More()) :
                    seen.Count == 0 ? T(empty, 14, Muted) : null;
            }
            catch (Exception e)
            {
                if (ct.IsCancellationRequested) return;
                footer.Content = Row(T(OsuProblem(e), 13, Gold), Btn("重试", () => _ = More()).Space(12));
            }
            finally { if (!ct.IsCancellationRequested) submit.IsEnabled = true; }
        }
    }
}
