namespace Mania;

public partial class MainView
{
    int generation; bool filtering;
    TrackerPages? Tracker => tab == 0 && Current == "Mania Tracker" && vm.TrackerActive ? vm.Tracker : null;
    int[] pageRows = [];
    Action? addRows;
    int alreadyRendered;
    int[] VisibleIndexes()
    {
        if (Tracker is not { } tracker)
            return Enumerable.Range(vm.Page * Size, Math.Min(Size, vm.Results.Count - vm.Page * Size)).ToArray();
        var groups = tracker.PageSets();
        return Enumerable.Range(0, vm.Results.Count).Where(i => groups.Contains(vm.Results[i].Set)).ToArray();
    }
    readonly TextBlock chosen = T("", 13, Light, true);
    async void Recalculate()
    {
        filtering = true;
        int serial = ++generation;
        var f = vm.Applied;
        var idx = vm.Index;
        string sort = order;
        var pool = vm.Source(Current).ToArray();
        var found = await Task.Run(() =>
        {
            var q = pool.Select(idx.Enrich).Where(f.Match);
            return (sort switch
            {
                "综合排序" => q.GroupBy(c => c.SetKey).SelectMany(g => g.OrderByDescending(c => c.Tags.Length > 0).Select((c, i) => (c, i))).OrderBy(p => p.i).ThenByDescending(p => p.c.Available && !p.c.Owned).ThenByDescending(p => p.c.Tags.Length > 0).ThenBy(p => p.c.Owned).Select(p => p.c),
                "星数从低到高" => q.OrderBy(c => c.Stars ?? 1000),
                "星数从高到低" => q.OrderByDescending(c => c.Stars),
                "BPM 从高到低" => q.OrderByDescending(c => c.Bpm),
                "游玩次数" => q.OrderByDescending(c => c.Plays),
                "最新发布" => q.OrderByDescending(c => c.Date),
                "键型优先" => q.OrderByDescending(c => c.Tags.Length),
                _ => q
            }).ToList();
        });
        if (serial != generation)
            return;
        filtering = false;
        if (!Browser)
            return;
        vm.Results = found;
        vm.Selected.IntersectWith(found.Select(c => c.Key));
        if (autoPick > 0 && !vm.Searching && !vm.Scanning && !vm.More)
        {
            vm.Pick(autoPick, true);
            autoPick = 0;
        }
        Render();
    }
    int Pages => Math.Max(1, (vm.Results.Count + Size - 1) / Size);
    void ShowBatchStatus()
    {
        if (batchStatus != null)
            batchStatus.Text = vm.Notice;
    }
    TextBlock? batchStatus;
    bool CanLoad => tab == 0 && !Local && vm.More;
    void Render()
    {
        if (!Browser)
            return;
        vm.Page = Math.Clamp(vm.Page, 0, Pages - 1);
        var tracker = Tracker;
        var indexes = VisibleIndexes();
        int preserveRows = scroll.VerticalOffset > 0 && alreadyRendered > Size && pageRows.SequenceEqual(indexes) ? alreadyRendered : Size;
        pageRows = indexes;
        int count = tracker == null ? vm.Results.Count : pageRows.Length;
        var tools = Row();
        if (vm.Osu.Connected && !vm.Searching && indexes.Any(i => vm.Results[i].Id > 0))
            tools.Children.Add(Flat("筛选无成绩谱面", () => CheckUnplayed(indexes.Select(i => vm.Results[i]))).Tip("逐张核对本页谱面，每批最多 24 张"));
        if (tracker != null && vm.RetryPage is int retry && !vm.Searching)
            tools.Children.Add(Flat("重试", () => GoToPage(retry), "\uE72C"));
        if (tracker == null && CanLoad && !vm.Searching)
        {
            tools.Children.Add(Flat("加载更多", () => _ = vm.Search(vm.Applied, src, true), "\uE710").Space(0, 0, 6));
        }
        tools.Children.Add(Choice(order, ["综合排序", "来源顺序", "键型优先", "星数从低到高", "星数从高到低", "BPM 从高到低", "游玩次数", "最新发布"], s => { order = s; vm.Page = 0; Recalculate(); }));
        tools.Children.Add(Toggle("", !cards, () => { cards = false; Render(); }, "\uEA37").Space(9).Tip("列表视图"));
        tools.Children.Add(Toggle("", cards, () => { cards = true; Render(); }, "\uECA5").Space(4).Tip("卡片视图"));
        string info = !Local && vm.Searching ? vm.Notice : Local ? vm.Scanning ? vm.ScanStatus : "" : vm.Notice;
        if (string.IsNullOrEmpty(info))
            info = $"{vm.Results.Count(c => c.Tags.Length > 0):N0} 张有键型" + (CanLoad ? "  ·  还有更多" : "");
        string headline = $"谱面  {count:N0}";
        if (tracker is { Loaded: > 0 })
        {
            headline = $"共 {tracker.Total:N0}{(tracker.Capped ? "+" : "")} 组";
            if (!vm.Searching && vm.Notice == "")
                info = $"本页 {tracker.PageSets().Count} 组  ·  符合筛选 {count:N0} 张难度" +
                    (tracker.Capped ? "  ·  可浏览前 5,000 组" : "");
        }
        var title = Dock(batchStatus = T(info, 12, Muted).Space(13).Tip(info), tools, T(headline, 16, Light, true)).Space(0, 13, 0, 9);
        resultTop.Content = cards ? title : Col(title, Columns(T("歌曲 / 难度", 12, Muted), T("星数", 12, Muted), T("BPM", 12, Muted), T("时长", 12, Muted), T("键型", 12, Muted), T("状态", 12, Muted), true).Space(13, 1, count > 6 ? 16 : 6, 7));
        visible.Clear();
        var list = Col();
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = Math.Clamp((int)((shell.ActualWidth - 223) / 305), 2, 5) };
        void AddRow(int index)
        {
            var c = vm.Results[index];
            var tick = I("\uE739", 16, Muted);
            var listen = ListenButton(c);
            var fav = vm.Favorites.Any(a => a.Key == c.Key);
            var heart = Btn("", () => Favorite(c), "Transparent", fav ? Pink : Muted, fav ? "\uEB52" : "\uEB51").Tip(fav ? "取消收藏" : "加入收藏");
            var name = T(c.Title, 14, Light, true).Tip(c.Title + "  /  " + c.Artist);
            string mode = c.Keys > 0 ? c.Keys + "K  ·  " : "";
            var diff = T($"{mode}{c.Artist}   ·   {c.Diff}   /   {c.Mapper}", 11.8, Muted).Space(0, 4).Tip($"{c.Keys}K   {c.Diff}   ·   {c.Mapper}");
            var txt = Col(name, diff).Space(0, 0, 10);
            txt.VerticalAlignment = VerticalAlignment.Center;
            var pic = covers.Make(c, vm.Config.Covers, cards);
            var tags = Row();
            if (c.Tags.Length == 0)
                tags.Children.Add(T("未标注", 12, Muted));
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
            var state = Col(T(c.Status ?? "—", 12, c.Status == "Ranked" ? Green : c.Status == "Loved" ? Pink : Muted, true),
                T(c.Owned ? "已有" : c.Available ? "可获取" : c.Analysis != null ? "本地估算" : c.Source == "Mania Tracker" ? "Tracker" : c.Raw.Length > 0 ? "社区标签" : "在线", 11, c.Available ? Blue : Muted).Space(0, 2));
            state.VerticalAlignment = VerticalAlignment.Center;
            if (c.Analysis != null && c.Tags.Length > 0)
                tags.Children.Insert(0, T("≈", 12, Muted, true).Space(0, 0, 3).Tip("包含本地估算标签"));
            var details = Btn("", () => Details(c), "Transparent", Muted, "\uE946").Tip("查看谱面详情");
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
                var left = Dock(txt, null, Row(tick.Space(0, 0, 13), pic.Space(0, 0, 13)));
                var row = Columns(left, Star(c), T(Chart.Val(c.Bpm)), T(c.Length, 13, Muted), tags, state, false, Row(listen, heart, details));
                outer = Box(row, Ui.Panel, 0, 7).Space(0, 0, 0, 5);
                outer.Height = 65;
            }
            outer.Cursor = Cursors.Hand;
            outer.MouseEnter += (_, _) => { if (!vm.Selected.Contains(c.Key)) outer.Background = B("#302F3E"); };
            outer.MouseLeave += (_, _) => { if (!vm.Selected.Contains(c.Key)) outer.Background = B(Ui.Panel); };
            outer.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2)
                {
                    Details(c);
                    return;
                }
                bool check = e.GetPosition(outer).X < 44;
                vm.Select(index, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), check || Keyboard.Modifiers.HasFlag(ModifierKeys.Control), tracker != null ? pageRows : null);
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
            if (tracker is {Total: > 0} && !vm.Searching)
            {
                msg = "本页没有符合筛选的难度";
                tip = "服务器按谱面组分页，排除已有、键型组合等条件会在本机进一步筛选。";
            }
            bool tryTracker = vm.Applied.Keys == 4 && vm.Applied.Include.Length > 0 && Current is "公开目录" or OsuAccount.Source && !vm.Searching;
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
            if (tracker != null && !vm.Searching && tracker.Current + 1 < tracker.PageCount)
                empty.Children.Add(Btn("查看下一页", () => GoToPage(tracker.Current + 1)).Space(0,12));
            else if (tracker == null && CanLoad && !vm.Searching)
                empty.Children.Add(Btn("继续查找", () => _ = vm.Search(vm.Applied, src, true)).Space(0, 12));
            else if (Current == "授权文件库" && !vm.Searching)
                empty.Children.Add(Btn("选择文件库", () => SettingsPage(PreferenceTab.Library)).Space(0, 12));
            list.Children.Add(empty.Space(0, 40));
        }
        scroll.Content = cards && count > 0 ? grid : list;
        scroll.ScrollToTop();
        BuildBar();
        Mark();
    }
    static Grid Columns(UIElement name, UIElement star, UIElement bpm, UIElement time, UIElement tags, UIElement state, bool header = false, UIElement? tail = null)
    {
        var g = new Grid().Space(13, 0, 6);
        var values = new[] { name, star, bpm, time, tags, state, tail };
        double[] widths = [0, 89, 66, 67, 175, 72, 96];
        for (int i = 0; i < widths.Length; i++)
        {
            g.ColumnDefinitions.Add(new()
            {
                Width = i == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(widths[i])
            });
            if (values[i] is not { } e)
                continue;
            if (i == 0 && header)
                ((FrameworkElement)e).Margin = M(30);
            Grid.SetColumn(e, i);
            g.Children.Add(e);
        }
        g.ClipToBounds = true;
        return g;
    }
    void Mark()
    {
        foreach (var (row, tick, c, _) in visible)
        {
            bool on = vm.Selected.Contains(c.Key);
            row.Background = B(on ? "#432A3D" : Ui.Panel);
            tick.Text = on ? "\uE73D" : "\uE739";
            tick.Foreground = B(on ? Pink : Muted);
        }
        chosen.Text = $"已选 {vm.Selected.Count:N0} 张  /  {Selected().DistinctBy(c => c.SetKey).Count():N0} 组";
    }
    IEnumerable<Chart> Selected() => vm.Results.Where(c => vm.Selected.Contains(c.Key));
    void BuildBar()
    {
        Detach(quantity);
        Detach(chosen);
        var select = Row(Flat("本页", () =>
        {
            bool on = pageRows.All(i => vm.Selected.Contains(vm.Results[i].Key));
            foreach (var i in pageRows)
                if (on) vm.Selected.Remove(vm.Results[i].Key);
                else vm.Selected.Add(vm.Results[i].Key);
            Mark();
        }, "\uE73A"), Flat("全选结果", SelectAll), Flat("清空", () => { vm.Clear(); Mark(); }));
        var pager = PageControls();
        var actions = Row(quantity, Flat("选前 N", () => Pick(false)), Btn("随机选", () => Pick(true), Soft, Light, "\uE8B1"));
        importAllButton = Hot("全部导入", ImportEverything, "\uE896")
            .Tip("导入当前搜索的全部匹配页，按谱面组去重。缺少 .osz 的项目会保留在待获取清单。");
        System.Windows.Automation.AutomationProperties.SetName(importAllButton, "全部导入");
        var send = Row(Btn("导入所选", ImportSelected, Soft, Light, "", 36).Tip("仅处理已选谱面，未选择时可手动打开 .osz"),
            Btn("加入队列", () =>
            {
                if (vm.Selected.Count == 0)
                {
                    Say("请先选择谱面");
                    return;
                }
                vm.Enqueue(Selected().ToArray());
                Mark();
            }, Soft, Light, "\uE710", 36).Space(7),
            Btn("下载所选", () => OpenPackDialog(Selected().ToArray()), "#224049", Aqua, "\uE896", 36)
                .Tip("选择下载源、保存目录和下载后的操作").Space(7), importAllButton.Space(9));
        var footer = Dock(chosen, T(Tracker != null ? "每页 24 组   ·   Ctrl 跨页多选   ·   Shift 页内连选" : "单击选择    ·    Ctrl 多选    ·    Shift 连选    ·    双击详情", 11, Muted));
        var buttons = Row(select, actions.Space(9));
        var navigation = new Grid();
        navigation.Children.Add(footer);
        pager.HorizontalAlignment = HorizontalAlignment.Center;
        navigation.Children.Add(pager);
        bar.Content = Col(Rule().Space(0, 5, 0, 7), Dock(buttons, send), navigation.Space(9, 6));
    }
    async void SelectAll()
    {
        if (vm.Searching)
            return;
        int startTab = tab;
        if (CanLoad)
        {
            await vm.Search(vm.Applied, src, true, true);
            if (vm.More)
            {
                Say("未加载完，保留原选择");
                return;
            }
            await WaitFilter();
        }
        if (tab != startTab)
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
        int startTab = tab;
        while (CanLoad && vm.Results.DistinctBy(c => c.SetKey).Count() < n)
        {
            int last = vm.RemotePage;
            await vm.Search(vm.Applied, src, true);
            await WaitFilter();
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
    void ImportSelected()
    {
        var paths = Selected().Select(c => vm.Index.Package(c)?.Path ?? vm.Jobs.LastOrDefault(j => j.Map.SetKey == c.SetKey && File.Exists(j.Output))?.Output ?? c.Path).Where(p => p != null && p.EndsWith(".osz", StringComparison.OrdinalIgnoreCase)).Distinct().Select(p => (p!, (string?)null)).ToList();
        if (paths.Count == 0)
        {
            if (vm.Selected.Count > 0)
                Say("所选谱面没有可导入的 .osz，请加入待获取清单");
            else
                ImportDialog();
            return;
        }
        _ = vm.Import(paths);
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
        if (tab == 3)
            Recalculate();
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
        var actions = Row(Btn("关闭", d.Close), Btn("加入队列", () => { vm.Enqueue([c]); d.Close(); }).Space(9));
        if (c.Path is string local && File.Exists(local) && c.ReplayMd5.Length == 32)
            actions.Children.Add(Btn("回放预览", () =>
            {
                d.Close();
                Navigate(9);
                ReplayView?.OpenLocal(c);
            }, Soft, Light, "\uE714").Space(9));
        if (c.Id > 0 && vm.Osu.Connected) AddMyScore(d, actions, items, c);
        if (c.Set > 0) actions.Children.Add(Hot("下载谱面", () => { d.Close(); OpenPackDialog([c]); }, "\uE896").Space(9));
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        d.Content = Frame(Scroll(items.Space(0, 0, 10)), null, actions.Space(0, 15)).Space(24, 20, 24, 18);
        d.ShowDialog();
    }
}

