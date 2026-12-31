using System.Windows.Controls.Primitives;

namespace Mania;

public partial class MainView
{
    CancellationTokenSource? osuRequest;
    void StopOsu()
    {
        osuRequest?.Cancel();
        osuRequest?.Dispose();
        osuRequest = null;
    }

    void OsuPage()
    {
        Detach(heading);
        var body = new ContentControl();
        var scrollPage = Scroll(body);
        scrollPage.Name = "OsuProfile";
        var top = new ContentControl();
        content.Content = Frame(scrollPage, top).Space(24, 19, 24, 14);
        if (loggingOut || !vm.Osu.Connected) top.Content = heading;
        if (loggingOut) { body.Content = Centered("正在断开连接…").Space(0, 65); return; }
        if (!vm.Osu.Connected)
        {
            var start = Hot("连接 osu! 账号", () => { if (ShowOsuLogin()) OsuPage(); }, "\uE77B");
            start.Name = "OsuActions";
            start.HorizontalAlignment = HorizontalAlignment.Left;
            var intro = Col(T("用官网成绩安排练习", 22, Light, true),
                Para("连接后可查看自己的 PP、排名和最近游玩，也可以按玩家名或 ID 查询其他玩家。").Space(0, 8),
                start.Space(0, 22), Para(vm.Osu.Unreadable ? "以前的授权无法解密，请重新连接。" :
                    "首次连接需创建个人 OAuth 应用，授权窗口会引导你完成设置。").Space(0, 12));
            var links = Col(Box(intro, Ui.Panel, 26, 12),
                T("连接后可以使用", 16, Light, true).Space(0, 27, 0, 12));
            void Entry(string label, string description, string icon)
            {
                var caption = T(label, 14, Light, true);
                caption.Width = 135;
                links.Children.Add(Box(Dock(Para(description), null,
                    Row(I(icon, 18, Pink), caption.Space(14))), Ui.Panel, 17).Space(0, 0, 0, 7));
            }
            Entry("官方谱面搜索", "在「谱面搜索」输入关键词、SID 或官网谱面链接，按回车搜索。", "\uE721");
            Entry("个人成绩", "在谱面详情查看自己的成绩，也可以逐张核对本页哪些难度没有官网成绩。", "\uE9D9");
            Entry("练习建议", "按键数分析最佳成绩和近期表现，挑出准确率低于 95% 的难度。", "\uE8D6");
            links.Children.Add(Para("使用公开目录、镜像下载和本地谱库无需登录。Tracker 个人实力仍在「我的数据」中查看。").Space(0, 12));
            body.Content = links;
            return;
        }

        var field = Edit("", 192).Tip("玩家名、数字 ID 或 @纯数字用户名，留空查询自己");
        var nameHint = T("玩家名或 ID", 13, Muted).Space(10);
        nameHint.IsHitTestVisible = false;
        field.TextChanged += (_, _) => nameHint.Visibility = field.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var searchField = new Grid();
        searchField.Children.Add(field);
        searchField.Children.Add(nameHint);
        bool viewingOther = false;
        Button self = null!;
        void UpdateSelf() => self.IsEnabled = viewingOther || !string.IsNullOrWhiteSpace(field.Text);
        void Load()
        {
            string query = field.Text.Trim();
            viewingOther = query.Length > 0;
            UpdateSelf();
            _ = LoadOsu(body, scrollPage, query);
        }
        self = Flat("查看自己", () => { field.Clear(); Load(); }, "\uE77B");
        field.TextChanged += (_, _) => UpdateSelf();
        field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Load(); } };
        var controls = Row(self,
            searchField.Space(8), Hot("查询", Load, "\uE721").Space(7),
            Flat("断开连接", () => _ = DisconnectOsu()).Space(10));
        controls.Name = "OsuActions";
        top.Content = Dock(heading, controls.Space(0,0,0,16));
        Load();
    }

    async Task LoadOsu(ContentControl body, ScrollViewer page, string query)
    {
        StopOsu();
        osuRequest = new();
        var ct = osuRequest.Token;
        page.ScrollToTop();
        body.Content = Centered("正在读取官网资料…").Space(0, 60);
        try
        {
            var profile = await vm.Osu.Profile(query, ct);
            ct.ThrowIfCancellationRequested();
            var history = new ContentControl { Content = Centered("正在读取成绩…").Space(0, 28) };
            body.Content = Col(OsuProfileHeader(profile, ct), history.Space(0, 22));
            var errors = new List<string>();
            async Task<OsuScore[]> Scores(bool recent)
            {
                try { return await vm.Osu.Scores(profile.Id, recent, ct); }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    errors.Add((recent ? "最近游玩" : "BP") + "  ·  " + OsuProblem(e));
                    return [];
                }
            }
            var best = await Scores(false);
            var recent = await Scores(true);
            ct.ThrowIfCancellationRequested();
            DrawOsuHistory(history, best, recent, string.Join("\n", errors));
        }
        catch (Exception e)
        {
            if (ct.IsCancellationRequested) return;
            var retry = Btn("重新查询", () => _ = LoadOsu(body, page, query));
            var reconnect = Hot("重新授权", () => { if (ShowOsuLogin()) OsuPage(); });
            var actions = Row(retry, reconnect.Space(8));
            actions.HorizontalAlignment = HorizontalAlignment.Center;
            body.Content = Col(Centered(OsuProblem(e), 14, Gold), actions.Space(0, 16)).Space(0, 50);
        }
    }

    FrameworkElement OsuProfileHeader(OsuProfile user, CancellationToken ct)
    {
        var avatar = Box(Centered(user.Name[..1].ToUpperInvariant(), 22, Pink), "#48293E", 0, 26);
        avatar.Width = avatar.Height = 52;
        if (vm.Config.Covers) _ = SetAvatar(avatar, OsuAvatar(user.Id, ct), ct);
        var identity = Col(Row(T(user.Name, 21, Light, true), Pill(user.Id == vm.Osu.UserId ? "我的账号" : "公开资料", Pink).Space(12)),
            T($"{user.Country}    ·    ID {user.Id}    ·    osu!mania", 12, Muted).Space(0, 4));
        var head = Dock(identity, Row(Flat("官网资料", () => Open($"https://osu.ppy.sh/users/{user.Id}/mania"), "\uE8A7"),
            Btn("官网搜谱", () => Navigate(SearchPage), Soft, Light, "\uE721").Space(9)), avatar.Space(0,0,14));
        var metrics = new UniformGrid { Columns = 4 };
        string Rank(int v) => v > 0 ? $"#{v:N0}" : "—";
        metrics.Children.Add(Metric("表现分", user.Pp?.ToString("N0") ?? "—", "Performance Points", Pink).Space(0,0,8));
        metrics.Children.Add(Metric("全球排名", Rank(user.GlobalRank), "地区排名   " + Rank(user.CountryRank), Blue).Space(0,0,8));
        metrics.Children.Add(Metric("准确率", Chart.Val(user.Accuracy, "%"), "官网综合准确率", Green).Space(0,0,8));
        metrics.Children.Add(Metric("游玩次数", user.PlayCount.ToString("N0"), $"{user.PlaySeconds / 3600:N0} 小时 {user.PlaySeconds / 60 % 60} 分钟", Gold));
        return Col(head, metrics.Space(0, 17));
    }

    internal Func<int, CancellationToken, Task<byte[]>> FetchAvatar { get; init; } =
        (id, ct) => Net.Fetch($"https://a.ppy.sh/{id}", "", ct, true);

    async Task<ImageBrush?> OsuAvatar(int id, CancellationToken ct)
    {
        try
        {
            using var stream = new MemoryStream(await FetchAvatar(id, ct));
            ct.ThrowIfCancellationRequested();
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 128;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            return brush;
        }
        catch { return null; } // Leave initials when images are unavailable.
    }

    static async Task SetAvatar(Border target, Task<ImageBrush?> source, CancellationToken ct)
    {
        if (await source is not { } brush || ct.IsCancellationRequested) return;
        target.Child = null;
        target.Background = brush;
    }

    void FilterOfficialMaps(Filter filter)
    {
        if (vm.Searching) { Say("请先停止正在进行的搜索。"); return; }
        src = OsuAccount.Source;
        draft = filter;
        keyword.Text = filter.Query;
        loStar = null!;
        selectedPreset = -1;
        Navigate(FilterPage, false);
        Run();
    }

    void DrawOsuHistory(ContentControl target, OsuScore[] best, OsuScore[] recent, string error)
    {
        string[] labels = ["最佳成绩 BP", "最近游玩", "低于 95%", "练习建议"];
        var modes = best.Concat(recent).Select(x => x.Map.Keys).Where(x => x > 0).Distinct().Order().ToArray();
        int section = 0, keys = draft.Keys == 4 ? 4 : 0;
        void Draw()
        {
            var tabs = Row();
            for (int i = 0; i < labels.Length; i++)
            {
                int n = i;
                tabs.Children.Add(Toggle(labels[i], section == i, () => { section = n; Draw(); }).Space(0,0,6));
            }
            var choices = new[] { "全部键数" }.Concat(modes.Append(4).Append(7).Distinct().Order().Select(k => k + "K"));
            var byKeys = Choice(keys == 0 ? "全部键数" : keys + "K", choices, value =>
            {
                keys = value == "全部键数" ? 0 : int.Parse(value[..^1]);
                Draw();
            });
            var rows = Col(Dock(tabs, byKeys));
            target.Content = rows;
            if (error.Length > 0) rows.Children.Add(Para(error, Gold).Space(0, 12));
            if (section == 3)
            {
                var selected = modes.Where(k => keys == 0 || keys == k).ToArray();
                if (selected.Length == 0) rows.Children.Add(Para("没有带键数的成绩可供分析。").Space(0, 14));
                foreach (int mode in selected) PracticeSection(rows, Practice.Suggest(mode, best, recent, vm.Index));
                return;
            }
            var source = section == 0 ? best : section == 1 ? recent : Practice.Review(best, recent);
            var scores = source.Where(x => keys == 0 || x.Map.Keys == keys).ToArray();
            string info = section switch
            {
                0 => "官网前 100 条 BP，按表现分排序",
                1 => "最多 100 条近期游玩，包含未通过记录",
                _ => "从 BP 和近期通过记录中选取，每张难度展示最低的一次"
            };
            rows.Children.Add(T($"{scores.Length} 条    ·    {info}",12,Muted).Space(0,12,0,10));
            if (scores.Length == 0) rows.Children.Add(Box(Centered("暂无符合条件的成绩"),Ui.Panel,19));
            foreach (var x in scores)
            {
                TextBlock Cell(string text, int width, string color)
                {
                    var value = T(text, 13, color, true).Tip(text);
                    value.Width = width;
                    value.TextAlignment = TextAlignment.Right;
                    return value;
                }
                var metrics = Row(Cell(x.Mods, 72, Muted), Cell(x.Rank, 42, Pink),
                    Cell(x.Percent, 83, x.Accuracy < .95 ? Gold : Green), Cell(Chart.Val(x.Pp, " pp"), 91, Light),
                    Cell(x.Played?.ToString("MM-dd  HH:mm") ?? "—", 111, Muted));
                rows.Children.Add(OsuChartRow(x.Map, metrics).Tip($"{x.Summary}\n{x.Played:yyyy-MM-dd HH:mm}"));
            }
        }
        Draw();
    }

    Border OsuChartRow(Chart map, UIElement? values = null)
    {
        var title = T(map.Title, 14, Light, true).Tip(map.Title);
        var label = $"{map.Artist}   ·   {map.Diff}" + (map.Keys > 0 ? $"   ·   {map.Keys}K" : "");
        var actions = Row();
        if (values != null) actions.Children.Add(values);
        actions.Children.Add(Btn("详情", () => Details(vm.Index.Enrich(map))).Space(14));
        if (map.Set > 0) actions.Children.Add(Btn("", () => OpenPackDialog([vm.Index.Enrich(map)]),
            Soft, Pink, "\uE896").Space(6).Tip("下载谱面").EnabledWhen(CanDownload(map), "该谱面已安装"));
        return Box(Dock(Col(title,T(label,12,Muted).Tip(label).Space(0,3)), actions,
            Star(map).Space(0,0,14)), Ui.Panel, 12).Space(0,0,0,6);
    }

    void PracticeSection(StackPanel rows, Practice plan)
    {
        if (plan.Count == 0)
        {
            rows.Children.Add(Para($"{plan.Keys}K 暂无带星数的通过成绩。").Space(0, 16));
            return;
        }
        var desc = Col(T($"{plan.Keys}K     ★ {plan.Stars.Min:0.00} – {plan.Stars.Max:0.00}", 18, Pink, true),
            Para($"参考 {plan.Count} 张 {plan.Basis} 谱面的原始星数中位数，向下 0.4 星到向上 0.2 星。未计算模组加成。").Space(0, 5));
        var filter = new Filter { Keys = plan.Keys, Stars = plan.Stars };
        var search = Btn("按此范围搜谱", () => FilterOfficialMaps(filter), Soft, Light, "\uE721");
        var recommend = Btn("官网推荐", () => { }, Soft, Pink);
        rows.Children.Add(Dock(desc, Row(recommend, search.Space(8)).Space(14)).Space(0, 20));
        string pattern = plan.Patterns.Length > 0 ? "建议加强    " + string.Join("   ·   ", plan.Patterns)
            : "未发现符合条件的薄弱键型。可先扫描本地谱库，补充键型标签。";
        rows.Children.Add(Para(pattern, Light).Space(0, 8));
        rows.Children.Add(Para("按主键型或首个社区标签分组，每组至少 3 张难度且平均准确率低于 95% 才提示。优先取最近的通过记录。").Space(0, 3));
        var online = new ContentControl();
        rows.Children.Add(online);
        var catalog = new OsuCatalog(vm.Osu);
        int page = 0;
        var ct = osuRequest!.Token;
        recommend.Click += async (_, _) =>
        {
            recommend.IsEnabled = false;
            online.Content = Para("正在按练习范围查找官网谱面…").Space(0, 10);
            try
            {
                var batch = await catalog.Page(filter, page, ct);
                ct.ThrowIfCancellationRequested();
                page++;
                var chosen = plan.Rank(batch.Maps, vm.Index, true);
                var note = chosen.Length == 0 ? "本批没有符合条件的新谱。" :
                    "官网推荐    ·    已排除本机已有、当前 BP 和近期记录中的难度，优先匹配薄弱键型";
                var results = Col(T(note,13,Pink,true).Space(0,14,0,9));
                foreach (var map in chosen) results.Children.Add(OsuChartRow(map, T(map.Main ?? "",12,Blue)));
                online.Content = results;
                recommend.Content = T(batch.More ? "换一批" : "已到末页", 13, Pink, true);
                recommend.IsEnabled = batch.More;
            }
            catch (Exception e)
            {
                if (ct.IsCancellationRequested) return;
                recommend.IsEnabled = true;
                online.Content = Para(OsuProblem(e), Gold).Space(0,10);
            }
        };
        var charts = plan.Rank(vm.Index.Maps, vm.Index);
        string caption = charts.Length > 0 ? "本地推荐    ·    已排除当前 BP 和近期记录，优先匹配薄弱键型" : "本地暂无合适谱面，可点击「官网推荐」寻找新谱。";
        rows.Children.Add(T(caption, 13, Muted, true).Space(0,14,0,9));
        foreach (var chart in charts) rows.Children.Add(OsuChartRow(chart, T(chart.Main ?? "",12, Blue)));
    }
}
