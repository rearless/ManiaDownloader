namespace Mania;

public partial class MainView
{
    int generation; bool filtering;
    TrackerPages? Tracker => tab == FilterPage && Current == "Mania Tracker" && vm.TrackerActive ? vm.Tracker : null;
    TrackerPages? indexedTracker;
    List<Chart> previewRows = [];
    ILookup<int, int>? rowsBySet;
    int indexedBatches, indexedSearchVersion, renderedPage;
    int[] pageRows = [];
    Action? addRows;
    int alreadyRendered;
    int[] VisibleIndexes()
    {
        if (Tracker is not { } tracker)
            return Enumerable.Range(vm.Page * Size, Math.Min(Size, vm.Results.Count - vm.Page * Size)).ToArray();
        var groups = tracker.PageSets();
        if (tracker == indexedTracker && rowsBySet != null)
            return groups.SelectMany(id => rowsBySet[id]).Order().ToArray();
        return Enumerable.Range(0, vm.Results.Count).Where(i => groups.Contains(vm.Results[i].Set)).ToArray();
    }
    readonly TextBlock chosen = T("", 13, Light, true);
    async void Recalculate()
    {
        filtering = true;
        int serial = ++generation;
        var f = vm.FilterForSource(Current);
        var idx = vm.Index;
        if (order == "游玩次数" && !SupportsPlays)
        {
            order = "综合排序";
            Say("当前来源没有游玩次数，已切换到综合排序");
        }
        string sort = order;
        var tracker = Tracker;
        int loaded = tracker?.Loaded ?? 0;
        bool matched = tracker is { Filtered: true };
        var candidates = tracker == null ? [] : vm.TrackerPreviewBatches();
        var pool = vm.Source(Current).ToArray();
        int[] ends = sort == "综合排序" && !Local && tracker == null ? vm.CatalogBatchEnds.ToArray() : [];
        List<Chart> SortRows()
        {
            static IEnumerable<Chart> Recommended(IEnumerable<Chart> rows) =>
                rows.GroupBy(c => c.SetKey).SelectMany(g => g.OrderByDescending(c => c.Tags.Length > 0)
                    .Select((c, i) => (c, i))).OrderBy(p => p.i).ThenByDescending(p => p.c.Available && !p.c.Owned)
                    .ThenByDescending(p => p.c.Tags.Length > 0).ThenBy(p => p.c.Owned).Select(p => p.c);
            // Rank new catalog batches independently so a later group's first
            // difficulty cannot push a previously displayed row onto the next page.
            if (ends.Length > 1)
            {
                var rows = new List<Chart>();
                int start = 0;
                foreach (int end in ends)
                {
                    rows.AddRange(Recommended(pool.Skip(start).Take(end - start).Select(idx.Enrich).Where(f.Match)));
                    start = end;
                }
                return rows;
            }
            var q = candidates.Length > 0 ? TrackerPages.PreviewMatches(candidates, f, idx) : pool.Select(idx.Enrich);
            if (!matched && candidates.Length == 0) q = q.Where(f.Match);
            return (sort switch
            {
                "综合排序" => Recommended(q),
                "星数从低到高" => q.OrderBy(c => c.Stars ?? 1000),
                "星数从高到低" => q.OrderByDescending(c => c.Stars),
                "BPM 从高到低" => q.OrderByDescending(c => c.Bpm),
                "游玩次数" => q.OrderByDescending(c => c.Plays),
                "最新发布" => q.OrderByDescending(c => c.Date),
                "键型优先" => q.OrderByDescending(c => c.Tags.Length),
                _ => q
            }).ToList();
        }
        var (found, bySet) = await Task.Run(() =>
        {
            var rows = SortRows();
            var lookup = tracker == null || candidates.Length > 0 ? null : Enumerable.Range(0, rows.Count).ToLookup(i => rows[i].Set);
            return (rows, lookup);
        });
        if (serial != generation)
            return;
        filtering = false;
        if (!Browser)
            return;
        if (vm.Anchor >= 0 && (vm.Anchor >= vm.Results.Count || vm.Anchor >= found.Count ||
            vm.Results[vm.Anchor].Key != found[vm.Anchor].Key)) vm.Anchor = -1;
        previewRows = candidates.Length > 0 ? found : [];
        vm.Results = candidates.Length > 0 ? [] : found;
        indexedTracker = tracker;
        indexedSearchVersion = vm.SearchVersion;
        indexedBatches = loaded;
        rowsBySet = bySet;
        if (vm.Selected.Count > 0) vm.Selected.IntersectWith(found.Select(c => c.Key));
        Render();
    }
    int Pages => Math.Max(1, (vm.Results.Count + Size - 1) / Size);
    void ShowBatchStatus()
    {
        if (batchStatus != null)
        {
            batchStatus.Text = vm.Notice;
            batchStatus.ToolTip = vm.Notice;
        }
        if (batchHeadline != null && Tracker is { Counting: true } tracker)
            batchHeadline.Text = $"已找到 {tracker.Matched:N0} 组";
    }
    TextBlock? batchStatus, batchHeadline;
    bool CanLoad => tab == FilterPage && !Local && vm.More;
    bool FirstBatchInterrupted => !Local && !vm.Searching && vm.SearchInterrupted && vm.RemotePage == 0;
    bool SupportsPlays => !Local || Current == "我的收藏" && vm.Favorites.Any(c => c.Plays.HasValue);
    void Render()
    {
        if (!Browser)
            return;
        vm.Page = Math.Clamp(vm.Page, 0, Pages - 1);
        var tracker = Tracker;
        renderedPage = tracker?.Current ?? -1;
        bool previewing = tracker is { Loaded: 0 } && tracker == indexedTracker && vm.Searching && previewRows.Count > 0;
        var indexes = previewing ? Enumerable.Range(0, previewRows.Count).ToArray() : VisibleIndexes();
        // Fill the viewport and one scroll buffer first. Selection and actions
        // still operate on every difficulty in the 24 groups on this page.
        // Before the filter and the footer have been measured, the scroll
        // viewer can still report the entire window or an empty viewport.
        double estimate = Math.Max(0, shell.ActualHeight - 300);
        double viewport = (indexedBatches == 1 && alreadyRendered == 0) || scroll.ViewportHeight <= 0
            ? estimate : scroll.ViewportHeight;
        int initialRows = tracker != null && !cards
            ? Math.Clamp((int)Math.Ceiling(viewport / 76) + 2, 8, Size) : Size;
        int preserveRows = scroll.VerticalOffset > 0 && alreadyRendered > initialRows && pageRows.SequenceEqual(indexes)
            ? alreadyRendered : initialRows;
        pageRows = indexes;
        int count = tracker == null ? vm.Results.Count : pageRows.Length;
        var tools = Row();
        if (vm.Osu.Connected && !vm.Searching && indexes.Any(i => vm.Results[i].Id > 0))
            tools.Children.Add(Flat("筛选无成绩谱面", () => CheckUnplayed(indexes.Select(i => vm.Results[i]))).Tip("逐张核对本页谱面，每批最多 24 张"));
        if (tracker != null && vm.RetryPage is int retry && !vm.Searching)
            tools.Children.Add(Flat("重试", () => GoToPage(retry), "\uE72C"));
        else if (FirstBatchInterrupted && (Current != OsuAccount.Source || vm.Osu.Connected))
            tools.Children.Add(Flat("重试", () => _ = vm.Search(vm.Applied, src, true, target: 0), "\uE72C"));
        if (tracker == null && CanLoad && !vm.Searching)
        {
            tools.Children.Add(Flat("加载更多", () => _ = vm.Search(vm.Applied, src, true), "\uE710").Space(0, 0, 6));
        }
        string[] orders = ["综合排序", "来源顺序", "键型优先", "星数从低到高", "星数从高到低", "BPM 从高到低", "游玩次数", "最新发布"];
        var sort = Choice(order, orders.Where(s => s != "游玩次数" || SupportsPlays), s => { order = s; vm.Page = 0; Recalculate(); });
        sort.Background = Brushes.Transparent;
        tools.Children.Add(sort);
        tools.Children.Add(Toggle("", !cards, () => { cards = false; Render(); }, "\uEA37").Space(9).Tip("列表视图"));
        tools.Children.Add(Toggle("", cards, () => { cards = true; Render(); }, "\uECA5").Space(4).Tip("卡片视图"));
        string info = !Local && vm.Searching ? vm.Notice : Local ? vm.Scanning ? vm.ScanStatus : "" : vm.Notice;
        if (string.IsNullOrEmpty(info) && tracker is not { Loaded: > 0 } && CanLoad)
            info = "还有更多";
        string headline = $"{count:N0} 张谱面";
        if (previewing)
        {
            headline = "匹配预览";
            info = tracker?.Incoming != null ? "正在接收第一批谱面" : "来自最近查询 · 正在获取当前结果";
        }
        else if (tracker is { Loaded: > 0 })
        {
            headline = tracker.Counting
                ? $"已找到 {tracker.Matched:N0} 组"
                : tracker.Filtered ? $"匹配 {tracker.Matched:N0} 组" : $"共 {tracker.Total:N0}{(tracker.Capped ? "+" : "")} 组";
            if (!vm.Searching && vm.Notice == "")
                info = $"本页 {tracker.PageSets().Count} 组  ·  {count:N0} 张难度" +
                    (tracker.Counting ? $"  ·  按需加载，已查 {tracker.Checked:N0} 组" :
                        tracker.Capped ? "  ·  接口上限 5,000 组" : "") +
                    (tracker.CacheHits > 0 ? "  ·  已用缓存" : "");
        }
        var title = Dock(batchStatus = T(info, 12, Muted).Space(13).Tip(info), tools,
            batchHeadline = T(headline, 16, Light, true)).Space(0, 16, 0, 11);
        var headings = Columns(T("歌曲 / 难度", 12, Muted), T("星数", 12, Muted), T("BPM", 12, Muted),
            T("时长", 12, Muted), T("键型", 12, Muted), T("状态", 12, Muted), true);
        headings.Space(13, 1, 8, 11);
        resultTop.Content = cards ? title : Col(title, headings);
        visible.Clear();
        var list = Col();
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = Math.Clamp((int)((shell.ActualWidth - 223) / 305), 2, 5) };
        void AddRow(int index)
        {
            var c = previewing ? previewRows[index] : vm.Results[index];
            var tick = I("\uE739", 16, Muted);
            if (previewing) tick.Visibility = Visibility.Hidden;
            var listen = ListenButton(c);
            var fav = vm.Favorites.Any(a => a.Key == c.Key);
            var heart = Btn("", () => Favorite(c), "Transparent", fav ? Pink : Muted, fav ? "\uEB52" : "\uEB51").Tip(fav ? "取消收藏" : "加入收藏");
            var name = T(c.Title, 15, Light, true);
            string mode = c.Keys > 0 ? c.Keys + "K  ·  " : "";
            var diff = T($"{mode}{c.Artist}   ·   {c.Diff}   /   {c.Mapper}", 11.8, Muted).Space(0, 4).Tip($"{c.Keys}K   {c.Diff}   ·   {c.Mapper}");
            var txt = Col(name, diff).Space(0, 0, 10);
            txt.VerticalAlignment = VerticalAlignment.Center;
            var pic = covers.Make(c, vm.Config.Covers, cards);
            if (!cards)
            {
                pic.Width = 64;
                pic.Height = 46;
                pic.CornerRadius = new CornerRadius(7);
            }
            var tags = Row();
            if (c.Tags.Length == 0)
                tags.Children.Add(T("未标注", 12, Muted));
            else if (!cards)
            {
                string label = c.Tags[0] + (c.Tags.Length > 1 ? $" +{c.Tags.Length - 1}" : "");
                tags.Children.Add(T(label, 12).Tip(TagInfo(c)));
                tags.ToolTip = TagInfo(c);
            }
            else
            {
                int used = 0;
                foreach (var tag in c.Tags.Take(2))
                {
                    if (used > 0 && used + tag.Length > 17)
                        break;
                    used += tag.Length;
                    tags.Children.Add(Pill(tag, Tone(tag)));
                }
                tags.ToolTip = TagInfo(c);
            }
            string availability = vm.Index.InLazer(c) ? "已安装" :
                vm.Index.SavedPackage(c) != null ? "已存谱包" : c.Available ? "可获取" :
                c.Path?.EndsWith(".osu", StringComparison.OrdinalIgnoreCase) == true ? "仅 .osu" :
                c.Owned ? "已有" : c.Analysis != null ? "本地估算" :
                c.Source == "Mania Tracker" ? "Tracker" : c.Raw.Length > 0 ? "社区标签" : "在线";
            name.ToolTip = $"{c.Title}  /  {c.Artist}\n{c.Status ?? "—"}  ·  {availability}";
            var state = Col(T(c.Status ?? "—", 12, c.Status == "Ranked" ? Green : c.Status == "Loved" ? Pink : Muted, true),
                T(availability, 11, c.Available ? Blue : Muted).Space(0, 2));
            state.VerticalAlignment = VerticalAlignment.Center;
            if (c.Analysis != null && c.Tags.Length > 0)
                tags.Children.Insert(0, T("≈", 12, Muted, true).Space(0, 0, 3).Tip("包含本地估算标签"));
            var details = Btn("", () => Details(c), "Transparent", Muted, "\uE946").Tip("查看谱面详情");
            if (previewing) heart.IsEnabled = details.IsEnabled = false;
            heart.Width = details.Width = 32;
            heart.Padding = details.Padding = M(6, 3, 6, 3);
            Border outer;
            if (cards)
            {
                var header = Dock(txt.Space(9, 0, 5), Row(listen, heart), tick.Space(0, 0, 2));
                outer = Box(Col(pic, header.Space(0, 9), Dock(Row(Star(c), T(Chart.Val(c.Bpm) + " BPM", 12, Muted).Space(12)), Row(state, details)).Space(0, 6), tags.Space(0, 6)), Ui.Panel, 11, 8).Space(0, 0, 9, 9);
            }
            else
            {
                var left = Dock(txt, null, Row(tick.Space(0, 0, 16), pic.Space(0, 0, 12)));
                var stars = Row(T("★", 14, Gold), T(c.StarText, 14, Light, true).Space(5))
                    .Tip(c.Estimated ? "本地星数估算" : "来源星数");
                var row = Columns(left, stars, T(Chart.Val(c.Bpm)), T(c.Length, 13, Muted), tags, state, false, Row(listen, heart, details));
                outer = Box(row, Bg, 0, 11).Space(0, 0, 0, 4);
                outer.Height = 72;
                outer.BorderThickness = new Thickness(1);
                outer.BorderBrush = Brushes.Transparent;
            }
            outer.Cursor = Cursors.Hand;
            outer.MouseEnter += (_, _) => { if (!vm.Selected.Contains(c.Key)) outer.Background = B("#302F3E"); };
            outer.MouseLeave += (_, _) => { if (!vm.Selected.Contains(c.Key)) outer.Background = B(cards ? Ui.Panel : Bg); };
            outer.MouseLeftButtonDown += (_, e) =>
            {
                if (!previewing && e.ClickCount == 2)
                {
                    Details(c);
                    return;
                }
                bool check = e.GetPosition(outer).X < 44;
                if (!previewing)
                    vm.Select(index, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), check || Keyboard.Modifiers.HasFlag(ModifierKeys.Control), tracker != null ? pageRows : null);
                FocusPreview(c);
                Mark();
            };
            visible.Add((outer, tick, c, listen));
            if (cards)
                grid.Children.Add(outer);
            else
                list.Children.Add(outer);
        }
        alreadyRendered = 0;
        void Fill(int amount)
        {
            int end = Math.Min(alreadyRendered + amount, pageRows.Length);
            while (alreadyRendered < end) AddRow(pageRows[alreadyRendered++]);
            if (alreadyRendered == pageRows.Length) addRows = null;
        }
        addRows = () => { Fill(Size); Mark(); };
        Fill(preserveRows);
        if (songPreview != null && !visible.Any(v => v.c.Key == songPreview.Key))
            StopSongPreview();
        if (count == 0)
        {
            string msg = vm.Searching ? "正在查询谱面…" : vm.Scanning && Local ? "正在分析本地谱面…" : tab == 3 ? "暂无匹配的收藏" : Current == "授权文件库" && vm.Config.Library == "" ? "尚未选择授权文件库" : "没有匹配的谱面";
            string tip = vm.Searching ? "可以随时停止搜索" : vm.Scanning && Local ? vm.ScanStatus : CanLoad ? "当前批次没有匹配项，可以继续加载。" :
                Current == "授权文件库" ? "在软件设置中选择包含 .osz 谱包的授权目录。" : tab == 3 ? "点击歌曲右侧的爱心即可收藏。" : "试试减少筛选条件。未提供的数据不会参与范围匹配。";
            if (FirstBatchInterrupted)
            {
                msg = "搜索未完成";
                tip = vm.Notice;
            }
            else if (tracker is { Counting: true, Loaded: > 0 } && !vm.Searching)
            {
                msg = "暂未找到匹配的谱面";
                tip = $"已检查 {tracker.Checked:N0} / {tracker.Total:N0} 组，点下方「继续查找」或调整筛选条件。";
            }
            bool tryTracker = vm.Applied.Keys == 4 && vm.Applied.Include.Length > 0 && Current is "公开目录" or OsuAccount.Source &&
                !vm.Searching && !FirstBatchInterrupted;
            if (tryTracker) tip = "此来源可能缺少 4K 键型标签。可在 Mania Tracker 按主键型查找，或筛选已分析的本地谱面。";
            bool connect = Current == OsuAccount.Source && !vm.Osu.Connected && !vm.Searching;
            if (connect) { msg = "连接 osu! 账号"; tip = "授权后即可使用官网谱面搜索，也可以切换到公开目录。"; }
            var empty = Col(T(msg, 18, Light, true), Para(tip).Space(0, 9));
            if (connect) empty.Children.Add(Hot("前往授权", () => { if (ShowOsuLogin()) Run(); }).Space(0,12));
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            if (tryTracker && !connect)
                empty.Children.Add(Btn("用 Tracker 查找 4K", () =>
                {
                    if (vm.Config.Secret == "") { SettingsPage(PreferenceTab.Account); Say("请先填写 Tracker 个人密钥"); return; }
                    src = "Mania Tracker";
                    Run();
                }, Soft, Pink).Space(0, 10));
            if (tracker == null && CanLoad && !vm.Searching)
                empty.Children.Add(Btn("继续查找", () => _ = vm.Search(vm.Applied, src, true)).Space(0, 12));
            else if (Current == "授权文件库" && !vm.Searching)
                empty.Children.Add(Btn("选择文件库", () => SettingsPage(PreferenceTab.Library)).Space(0, 12));
            list.Children.Add(empty.Space(0, 40));
        }
        scroll.Content = cards && count > 0 ? grid : list;
        scroll.ScrollToTop();
        RefreshPreviewDeck();
        BuildBar();
        Mark();
    }
    static Grid Columns(UIElement name, UIElement star, UIElement bpm, UIElement time, UIElement tags, UIElement state, bool header = false, UIElement? tail = null)
    {
        var g = new Grid().Space(12, 0, 7);
        var values = new[] { name, star, bpm, time, tags, state, tail };
        double[] widths = [0, 73, 56, 53, 113, 70, 96];
        for (int i = 0; i < widths.Length; i++)
        {
            g.ColumnDefinitions.Add(new()
            {
                Width = i == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(widths[i])
            });
            if (values[i] is not { } e)
                continue;
            if (i == 0 && header)
                ((FrameworkElement)e).Margin = M(32);
            Grid.SetColumn(e, i);
            g.Children.Add(e);
        }
        g.ClipToBounds = true;
        g.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 800;
            state.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            g.ColumnDefinitions[5].Width = new GridLength(compact ? 0 : widths[5]);
        };
        return g;
    }
    Action<List<Chart>>? updateActions;
    void Mark()
    {
        foreach (var (row, tick, c, _) in visible)
        {
            bool on = vm.Selected.Contains(c.Key);
            row.Background = B(on ? "#432A3D" : row.IsMouseOver ? "#302F3E" : cards ? Ui.Panel : Bg);
            tick.Text = on ? "\uE73D" : "\uE739";
            tick.Foreground = B(on ? Pink : Muted);
        }
        var selection = Selected().ToList();
        chosen.Text = $"已选 {selection.Count:N0} 张  /  {selection.DistinctBy(c => c.SetKey).Count():N0} 组";
        updateActions?.Invoke(selection);
    }
    IEnumerable<Chart> Selected() => vm.Selected.Count == 0 ? [] : vm.Results.Where(c => vm.Selected.Contains(c.Key));
    void BuildBar()
    {
        Detach(quantity);
        Detach(chosen);
        bool ready = !vm.Searching;
        // A counted page is usable while Tracker checks the remaining groups.
        // Never enable actions on rows left over from the previous search.
        bool selectionReady = ready || Tracker is { Counting: true, Loaded: > 0 } tracker && tracker == indexedTracker;
        bool canPick = ready && (vm.Results.Count > 0 || CanLoad);
        var clear = Flat("清空", () => { vm.Clear(); Mark(); });
        bool AllOnPage() => selectionReady && pageRows.Length > 0 && pageRows.All(i => vm.Selected.Contains(vm.Results[i].Key));
        var pageTick = I("\uE739", 15);
        var pageButton = Flat("本页", () =>
        {
            bool on = AllOnPage();
            foreach (var i in pageRows)
                if (on) vm.Selected.Remove(vm.Results[i].Key);
                else vm.Selected.Add(vm.Results[i].Key);
            Mark();
        }).EnabledWhen(selectionReady && pageRows.Length > 0);
        pageButton.Content = Row(pageTick, T("本页", 13, Muted, true).Space(7));
        var select = Row(pageButton, Flat("全选结果", SelectAll).EnabledWhen(canPick), clear);
        var pager = PageControls();
        var actions = Row(quantity, Flat("选前 N", () => Pick(false)).EnabledWhen(canPick),
            Btn("随机选", () => Pick(true), Soft, Light, "\uE8B1").EnabledWhen(canPick));
        importAllButton = Btn("全部导入", ImportEverything, "Transparent", Muted, h: 36).Outline()
            .Tip("导入当前搜索的全部匹配页，按谱面组去重。缺少 .osz 的项目会保留在待获取清单。")
            .EnabledWhen(ready && (CanLoad || vm.Results.Any(c => !vm.Index.InLazer(c))),
                !ready ? "请等待搜索结束" : vm.Results.Count == 0 ? "没有匹配的谱面" : "匹配的谱面均已安装");
        System.Windows.Automation.AutomationProperties.SetName(importAllButton, "全部导入");
        var saved = vm.Jobs.Where(j => !string.IsNullOrEmpty(j.Output)).Reverse().ToLookup(j => j.Map.SetKey);
        var import = Btn("导入所选", () => ImportSelected(saved), Soft, Light, "", 36).Outline();
        var enqueue = Btn("加入队列", () => { vm.Enqueue(Selected().ToArray()); Mark(); }, Soft, Light, "\uE710", 36).Outline();
        var download = Hot("下载所选", () => OpenPackDialog(Selected().Where(CanDownload).ToArray()), "\uE896");
        updateActions = selection =>
        {
            pageTick.Text = AllOnPage() ? "\uE73D" : "\uE739";
            clear.IsEnabled = selectionReady && selection.Count > 0;
            string? reason = !selectionReady ? "请等待搜索结束" : selection.Count == 0 ? "请先选择谱面" :
                selection.All(vm.Index.InLazer) ? "所选谱面均已安装" : null;
            import.Tip("核对所选难度和键数，跳过已安装、缺少文件或不匹配的谱面组，保留原件")
                .EnabledWhen(reason == null && selection.Any(c => ImportFile(c, saved) != null), reason ?? "所选谱面没有可导入的本地 .osz");
            enqueue.Tip("将未拥有的谱面加入队列")
                .EnabledWhen(reason == null && selection.Any(c => !vm.Index.Has(c)), reason ?? "所选谱面均已拥有");
            download.Tip("选择下载源、保存目录和下载后的操作")
                .EnabledWhen(reason == null && selection.Any(CanDownload), reason ?? "没有带谱面组 ID 的未安装谱面");
            if (selectionReady && selection.Count > 0 && reason != null) chosen.Text += "  ·  均已安装";
        };
        var send = Row(importAllButton, import.Space(7), enqueue.Space(7), download.Space(9));
        var buttons = Row(select, actions.Space(9));
        var hint = T(Tracker != null ? "每页 24 组   ·   Ctrl 跨页多选" : "Ctrl 多选    ·    Shift 连选    ·    双击详情", 11, Muted);
        var navigation = Dock(pager, hint, chosen);
        pager.HorizontalAlignment = HorizontalAlignment.Center;
        bar.Content = Col(Rule().Space(0, 5, 0, 12), Dock(buttons, send), navigation.Space(9, 6, 4));
    }
    async void SelectAll()
    {
        if (vm.Searching)
            return;
        int startTab = tab, version = vm.SearchVersion;
        if (CanLoad)
        {
            await vm.Search(vm.Applied, src, true, true);
            if (vm.More || vm.SearchInterrupted)
            {
                Say("未加载完，保留原选择");
                return;
            }
            await WaitFilter();
        }
        if (tab != startTab || version != vm.SearchVersion)
            return;
        vm.Selected = vm.Results.Select(c => c.Key).ToHashSet();
        Mark();
    }
    async Task WaitFilter()
    {
        while (filtering)
            await Task.Delay(20);
    }
    async void Pick(bool random)
    {
        if (!int.TryParse(quantity.Text, out int n) || n <= 0)
        {
            Say("请输入大于零的整数");
            return;
        }
        if (vm.Searching)
        {
            Say("搜索结束后再选择数量");
            return;
        }
        int startTab = tab, version = vm.SearchVersion;
        while (CanLoad && vm.Results.DistinctBy(c => c.SetKey).Count() < n)
        {
            int last = vm.RemotePage;
            await vm.Search(vm.Applied, src, true);
            await WaitFilter();
            if (startTab != tab || version != vm.SearchVersion || vm.SearchInterrupted) return;
            if (vm.RemotePage == last)
                break;
        }
        if (startTab != tab)
            return;
        vm.Pick(n, random);
        Mark();
        if (vm.Selected.Count < n)
            Say($"当前仅有 {vm.Selected.Count} 个匹配谱包");
        else if (CanLoad)
            Say("从已加载结果选择，按谱面组去重");
    }
    string? ImportFile(Chart c, ILookup<string, Job> saved)
    {
        if (vm.Index.InLazer(c)) return null;
        static bool Valid(string? file) => file?.EndsWith(".osz", StringComparison.OrdinalIgnoreCase) == true && File.Exists(file);
        if (vm.Index.Package(c)?.Path is string authorized && Valid(authorized)) return authorized;
        if (vm.Index.SavedPackage(c) is string path && Valid(path)) return path;
        return saved[c.SetKey].FirstOrDefault(j => j.Covers(c) && Valid(j.Output))?.Output ?? (Valid(c.Path) ? c.Path : null);
    }
    void ImportSelected(ILookup<string, Job> saved)
    {
        var groups = Selected().GroupBy(c => c.SetKey).ToList();
        var files = new List<ImportItem>();
        foreach (var group in groups)
        {
            var selected = group.Where(c => !vm.Index.InLazer(c)).ToArray();
            var path = selected.Select(c => ImportFile(c, saved)).FirstOrDefault(p => p != null);
            if (path != null) files.Add(new ImportItem(path, Selection: selected));
        }
        if (files.Count == 0) { Say($"未发送，已跳过 {groups.Count} 组。请检查谱包是否仍在本地"); Mark(); return; }
        _ = vm.ImportFiles(files, groups.Count);
    }
    void ImportDialog()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "osu! 谱包|*.osz", Multiselect = true };
        if (dlg.ShowDialog(this) == true)
            _ = vm.Import(dlg.FileNames.Select(f => (f, (string?)null)).ToList());
    }
    void Favorite(Chart c)
    {
        if (vm.Favorites.RemoveAll(m => m.Key == c.Key) == 0)
            vm.Favorites.Insert(0, c);
        vm.Store.Save("favorites", vm.Favorites);
        if (Browser && Current == "我的收藏")
        {
            vm.Selected.Remove(c.Key);
            vm.Anchor = -1;
            FilterPanel();
            Recalculate();
        }
        else if (Browser)
        {
            double y = scroll.VerticalOffset;
            Render();
            scroll.ScrollToVerticalOffset(y);
        }
    }
    static string TagInfo(Chart c) => c.Source + "  ·  " + string.Join("   ", c.Tags.Select(t => t + (c.Strength.TryGetValue(t, out var n) ? $" {n:0.#}%" : c.Source != "Mania Tracker" && c.Raw.Any(r => Chart.Canon(r) == t) ? " (社区)" : "")));
    void Details(Chart c)
    {
        var d = Modal(this, "谱面详情", 700, 720);
        var stats = c.Analysis;
        var items = Col(T(c.Title, 21, Light, true).Tip(c.Title), Para($"{c.Artist}    /    {c.Mapper}    ·    {c.Diff}").Space(0, 5), Rule().Space(0, 16, 0, 7));
        void Pair(string a, string v, string b, string w)
        {
            var g = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            foreach (var (k, x) in new[] { (a, v), (b, w) })
                g.Children.Add(Dock(T(x, 13, Light, true).Tip(x), null, T(k, 12, Muted).Space(0, 0, 14)));
            items.Children.Add(g.Space(0, 10));
        }
        Pair("谱面 ID", c.Id > 0 ? c.Id.ToString() : "—", "谱面组 ID", c.Set > 0 ? c.Set.ToString() : "—");
        Pair("键数", c.Keys + "K", "星数", c.StarText + (c.Estimated ? "  本地估算" : ""));
        Pair("BPM", Chart.Val(c.Bpm), "时长", c.Length);
        Pair("OD", Chart.Val(c.Od), "LN 占比", Chart.Val(c.Ln, "%"));
        Pair("段位", c.DanName == null ? Chart.Val(c.Dan) : c.DanName + "  " + Chart.Val(c.Dan), "Rating", Chart.Val(c.Rating));
        Pair("游玩", c.Plays?.ToString("N0") ?? "—", "收藏", c.Favs?.ToString("N0") ?? "—");
        Pair("发布时间", c.Date ?? "—", "上架时间", c.RankedDate ?? "—");
        Pair("状态", c.Status ?? "—", "主键型", c.MainFromSearch ? c.Main + "（按查询匹配）" : c.Main ?? "—");
        items.Children.Add(Rule().Space(0, 17, 0, 11));
        if (c.Keys == 4 && c.Source == "Mania Tracker")
        {
            var rating = Para("", Light);
            void UpdateRating(Chart map)
            {
                rating.Text = (map.Main != null && !map.MainFromSearch ? $"Tracker 主键型    {map.Main}\n" : "") +
                    (map.Strength.Count == 0 ? "Tracker 未提供键型强度" :
                    "Tracker 键型强度    " + string.Join("   ·   ", map.Strength.OrderByDescending(x => x.Value)
                        .Select(x => $"{x.Key} {x.Value:0.#}%")));
            }
            items.Children.Add(rating.Space(0,0,0,9));
            if (c.Strength.Count > 0) UpdateRating(c);
            else
            {
                rating.Text = "正在读取 4K 主键型与强度…";
                var cancel = new CancellationTokenSource();
                d.Closed += (_,_) => { cancel.Cancel(); cancel.Dispose(); };
                d.Loaded += async (_,_) =>
                {
                    try
                    {
                        var rows = new List<Chart> { c };
                        await TrackerCatalog.LoadFourDetails(rows, vm.Config.Token(), cancel.Token);
                        if (d.IsLoaded) UpdateRating(rows[0]);
                    }
                    catch (OperationCanceledException) { if (d.IsLoaded) rating.Text = "Tracker 详情请求超时"; }
                    catch (Exception e) { if (d.IsLoaded) rating.Text = "Tracker 详情不可用 · " + e.Message; }
                };
            }
        }
        items.Children.Add(Para(TagInfo(c) + (c.Tags.Length == 0 ? "未标注" : ""), Pink));
        if (c.Raw.Length > 0)
            items.Children.Add(Para((c.Source == "Mania Tracker" ? "Tracker 原始标签  " : "社区原始标签  ") + string.Join("  ·  ", c.Raw)).Space(0, 8));
        if (stats != null)
        {
            items.Children.Add(Para("本地估算百分比为有效窗口覆盖率，多个键型可重叠。").Space(0, 8));
            Pair("音符", stats.Count.ToString(), "平均 / 峰值 NPS", $"{stats.Nps:0.0} / {stats.Peak}");
            Pair("左 / 右手", $"{stats.Left:0.#}% / {stats.Right:0.#}%", "同轨重复", $"{stats.Repeat:0.#}%");
            Pair("多押行", $"{stats.Chords:0.#}%", "长条重叠", $"{stats.Overlap:0.#}%");
            Pair("平均间隔", $"{stats.MeanDelta:0.#} ms", "间隔变异系数", $"{stats.Variation:0.##}");
            Pair("4 秒峰值 NPS", $"{stats.Peak4:0.##}", "有效窗口", stats.Windows.ToString());
        }
        items.Children.Add(Para("— 表示来源未提供或暂不可用。" + (c.Source == "Mania Tracker" ? "Tracker 百分比表示强度。" : "")).Space(0, 12));
        if (c.Path != null)
            items.Children.Add(Para(c.Path));
        var actions = Row(Btn("关闭", d.Close), Btn("加入队列", () => { vm.Enqueue([c]); d.Close(); })
            .EnabledWhen(!vm.Index.Has(c), "已拥有该谱面").Space(9));
        if (c.Path is string local && File.Exists(local) && c.ReplayMd5.Length == 32)
            actions.Children.Add(Btn("回放预览", () =>
            {
                d.Close();
                Navigate(9);
                ReplayView?.OpenLocal(c);
            }, Soft, Light, "\uE714").Space(9));
        if (c.Id > 0 && vm.Osu.Connected) AddMyScore(d, actions, items, c);
        if (c.Set > 0) actions.Children.Add(Hot("下载谱面", () => { d.Close(); OpenPackDialog([c]); }, "\uE896")
            .EnabledWhen(!vm.Index.InLazer(c), "该谱面已安装").Space(9));
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        d.ShowModal(Scroll(items.Space(0, 0, 10)), actions);
    }
}

