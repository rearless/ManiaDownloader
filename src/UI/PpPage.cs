using System.Windows.Automation;

namespace Mania;

public partial class MainView
{
    sealed class PpView
    {
        readonly MainView owner;
        readonly Session vm;
        readonly TextBox player = Field("osu! 玩家名", "", 172), search = Field("曲名或难度", "", 175);
        readonly TextBox minStars = Field("最低星数", "0"), maxStars = Field("最高星数", "15");
        readonly TextBox minPass = Field("最低通过率", "20"), maxPass = Field("最高通过率", "100");
        readonly TextBox minRecord = Field("最低破纪录率", "20"), maxRecord = Field("最高破纪录率", "100");
        readonly CheckBox hidePlayed = Flag("隐藏玩过的谱面"), skipOwned = Flag("隐藏本地已有");
        readonly CheckBox auto = Flag("每分钟检查");
        readonly StackPanel sources = Row();
        readonly TextBlock checkedAt = T("", 12, Muted);
        readonly ContentControl tools = new();
        readonly System.Windows.Threading.DispatcherTimer timer = new();
        readonly LocalPp engine;
        readonly Button web, useName;
        LocalReport? report;
        bool personal = true, polling;
        readonly StackPanel keys = Row(), lines = Col();
        readonly ContentControl action = new(), summary = new(), footer = new();
        readonly ScrollViewer list;
        readonly HashSet<int> selected = [];
        readonly List<(int Id, TextBlock Tick, Border Row)> marks = [];
        readonly FrameworkElement form;
        readonly Button synchronize;
        string syncNotice = "";
        int mode;
        string mod = "全部 Mod";
        PpResults? result;
        CancellationTokenSource? pending;
        (bool Owned, bool Installed)[] owned = [];
        public FrameworkElement Root { get; }

        public PpView(MainView owner)
        {
            this.owner = owner;
            vm = owner.vm;
            engine = new(vm.Store, vm.Osu);
            timer.Interval = vm.PpCheckInterval;
            timer.Tick += (_, _) => RefreshLocal();
            auto.IsChecked = true;
            auto.ToolTip = "只在本页打开时检查官网 BP 和近期成绩，有变化时重新计算。";
            auto.Click += (_, _) => Schedule();
            list = Scroll(lines);
            player.MaxLength = 32;
            search.MaxLength = 100;
            player.Text = LocalPlayer();
            SelectMode(owner.draft.Keys);
            skipOwned.Click += (_, _) => Draw();
            web = Flat("AlphaOSU 网页版", () => Open(AlphaOsu.Website), "\uE8A7");
            synchronize = Btn("同步 osu! 数据", () => Submit(true), Soft, Pink, "\uE72C")
                .Tip("让 AlphaOSU 从 osu! 更新该玩家的 mania 成绩，再按当前条件查找。请勿频繁同步。");
            var header = Dock(Row(T("PP 图推荐", 23, Light, true), sources.Space(20)), tools);
            useName = Flat("", () =>
            {
                string name = LocalPlayer();
                if (name.Length == 0) owner.Say("未识别到本机账号，请填写 osu! 玩家名。");
                else player.Text = name;
            }, "\uE77B").Tip("使用已连接的 osu! 账号或本机 lazer 玩家名");
            var first = Row(T("玩家名", 13, Light, true), player.Space(9), useName.Space(2),
                keys.Space(10), T("曲名或难度", 13, Muted).Space(20), search.Space(9));
            var second = Row(Range("星数", minStars, maxStars),
                Range("通过率 %", minPass, maxPass).Space(22),
                Range("破纪录率 %", minRecord, maxRecord).Space(22), hidePlayed.Space(24));
            form = Col(first, second.Space(0, 12));
            form.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && e.OriginalSource is TextBox)
                {
                    e.Handled = true;
                    Submit();
                }
            };
            var panel = Box(Dock(form, action), Ui.Panel, 15, 10);
            sources.Name = "PpSources";
            panel.Name = "PpFilters";
            list.Name = "PpList";
            Root = Frame(list, Col(header, panel.Space(0, 14), summary), footer).Space(24, 19, 24, 14);
            Root.Loaded += (_, _) =>
            {
                Schedule();
                if (report != null && (report.Index != vm.Index ||
                    auto.IsChecked == true && DateTime.Now - report.Scores.Checked > vm.PpCheckInterval)) RefreshLocal();
            };
            Root.Unloaded += (_, _) => timer.Stop();
        }

        void Switch(bool local)
        {
            if (local == personal) return;
            Cancel();
            personal = local;
            report = null;
            result = null;
            mod = "全部 Mod";
            selected.Clear();
            syncNotice = "";
            player.Text = LocalPlayer();
            Show();
        }

        void Schedule()
        {
            timer.Stop();
            if (Root.IsLoaded && owner.tab == 10 && personal && report != null && auto.IsChecked == true &&
                pending == null && vm.Osu.Connected) timer.Start();
        }

        void RefreshLocal()
        {
            if (personal && report != null && pending == null && owner.tab == 10 && Root.IsLoaded)
                _ = Load(report.Query, result?.Page ?? 1, background: true);
        }

        string LocalPlayer() => vm.Osu.Connected ? vm.Osu.Username :
            PlayerApi.LazerAccount(vm.Config.DataFolder).TrimStart('@');

        static TextBox Field(string name, string initial, int width = 51)
        {
            var field = Edit(initial, width).Tip(name);
            AutomationProperties.SetName(field, name);
            return field;
        }

        static CheckBox Flag(string label) => new()
        {
            Content = T(label), VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand
        };

        static StackPanel Range(string label, TextBox min, TextBox max) =>
            Row(T(label, 13, Muted), min.Space(9), T("–", 13, Muted).Space(5, 0, 5), max);

        void SelectMode(int value)
        {
            mode = value is 4 or 7 ? value : 0;
            keys.Children.Clear();
            foreach (int k in new[] { 4, 7, 0 })
                keys.Children.Add(Toggle(k == 0 ? "全部" : $"{k}K", mode == k, () => SelectMode(k)).Space(4));
        }

        void Buttons()
        {
            bool busy = pending != null;
            form.IsEnabled = !busy;
            synchronize.IsEnabled = !busy;
            tools.IsEnabled = !busy;
            var primary = busy ? Btn("停止查询", Cancel, Soft, Pink, "\uE71A", 36) :
                Hot(personal && !vm.Osu.Connected ? "连接账号并查找" : "查找 PP 图", () => Submit(), "\uE721").Tip(personal ?
                    "同步官网成绩，结合本地谱库和官网 Ranked 谱面在本机预测。" : "读取 AlphaOSU 已有的推荐。刚打出新成绩时可点右上角「同步 osu! 数据」。");
            var reset = Flat("重置筛选", Reset, "\uE72C");
            reset.IsEnabled = !busy;
            action.Content = Col(primary, reset.Space(0, 8));
        }

        void Reset()
        {
            Cancel();
            report = null;
            SelectMode(owner.draft.Keys);
            search.Clear();
            minStars.Text = "0";
            maxStars.Text = "15";
            minPass.Text = minRecord.Text = "20";
            maxPass.Text = maxRecord.Text = "100";
            hidePlayed.IsChecked = skipOwned.IsChecked = false;
            mod = "全部 Mod";
            result = null;
            syncNotice = "";
            selected.Clear();
            Draw();
        }

        void Submit(bool sync = false)
        {
            if (polling) Cancel();
            if (pending != null) return;
            if (personal && !vm.Osu.Connected)
            {
                if (!owner.ShowOsuLogin()) return;
                Show();
            }
            double Number(TextBox field, double fallback)
            {
                string value = field.Text.Trim().Replace(',', '.');
                if (value == "") return fallback;
                if (double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n)) return n;
                field.Focus();
                field.SelectAll();
                throw new ArgumentException($"请为「{field.ToolTip}」输入有效数字。");
            }
            try
            {
                var query = new PpQuery(player.Text.Trim().TrimStart('@'), mode, search.Text.Trim(), hidePlayed.IsChecked == true,
                    Number(minStars, 0), Number(maxStars, 15), Number(minPass, 0), Number(maxPass, 100),
                    Number(minRecord, 0), Number(maxRecord, 100));
                _ = Load(query, 1, sync);
            }
            catch (ArgumentException e) { owner.Say(e.Message); }
        }

        public void Show()
        {
            sources.Children.Clear();
            sources.Children.Add(Toggle("本地推荐", personal, () => Switch(true)));
            sources.Children.Add(Toggle("AlphaOSU", !personal, () => Switch(false)).Space(6));
            useName.Visibility = personal ? Visibility.Collapsed : Visibility.Visible;
            player.IsReadOnly = personal;
            hidePlayed.ToolTip = personal ? "排除已同步的 BP 和近期成绩，包含未通过的尝试。" : null;
            if (personal)
            {
                if (report?.Scores.Profile.Id != vm.Osu.UserId)
                {
                    report = null;
                    result = null;
                    selected.Clear();
                }
                player.Text = vm.Osu.Connected ? vm.Osu.Username : "尚未连接";
                Detach(auto);
                tools.Content = auto;
            }
            else
            {
                if (player.Text == "" && result == null) player.Text = LocalPlayer();
                Detach(synchronize);
                Detach(web);
                tools.Content = Row(synchronize, web.Space(8));
            }
            Buttons();
            Draw();
            Schedule();
        }

        public void Cancel()
        {
            timer.Stop();
            polling = false;
            if (pending == null) return;
            pending.Cancel();
            pending = null;
            Buttons();
            Draw();
        }

        public void ForgetAccount()
        {
            if (!personal) return;
            Cancel();
            report = null;
            result = null;
            selected.Clear();
            player.Clear();
            Draw();
        }

        void UpdateStatus()
        {
            checkedAt.Text = report?.Status ?? "";
            checkedAt.ToolTip = checkedAt.Text + "\n官网变化取自两次同步，推荐涨幅按 mania BP 前 100 加权估算，不含奖励 PP。";
        }

        async Task Load(PpQuery query, int page, bool sync = false, bool background = false)
        {
            if (pending != null) return;
            timer.Stop();
            using var request = new CancellationTokenSource();
            pending = request;
            polling = background;
            if (!background)
            {
                Buttons();
                summary.Content = footer.Content = null;
                lines.Children.Clear();
                lines.Children.Add(Centered(personal ? "正在同步 osu! 官网成绩，计算本地推荐…" :
                    sync ? $"正在通过 AlphaOSU 同步 {query.Player} 的 mania 成绩并重新查找…" :
                    "正在查询 AlphaOSU…", 15).Space(0, 65));
            }
            string? error = null;
            bool statusOnly = false;
            syncNotice = "";
            try
            {
                if (personal)
                {
                    var next = await engine.Search(query, vm.Index, request.Token, report);
                    if (pending != request) return;
                    statusOnly = background && report?.Rows == next.Rows && report.Notice == next.Notice;
                    report = next;
                    result = next.Page(background ? result?.Page ?? page : page);
                    if (!background)
                    {
                        selected.Clear();
                        list.ScrollToTop();
                    }
                    return;
                }
                var data = await vm.Alpha.Search(query, page, request.Token, sync);
                if (pending != request) return;
                if (sync)
                {
                    static object Snapshot(PpRecommendation x) => (x.Map.Id, x.Mods, x.CurrentPp, x.CurrentAccuracy,
                        x.PredictedPp, x.PredictedAccuracy, x.Pass, x.Record, x.Expected, x.Gain);
                    bool unchanged = result is { Page: 1 } old && old.Query == query && old.Total == data.Total &&
                        old.Rows.Select(Snapshot).SequenceEqual(data.Rows.Select(Snapshot));
                    syncNotice = $"{DateTime.Now:HH:mm:ss}  AlphaOSU 已响应同步请求，" +
                        (unchanged ? "首页推荐和分数未变化。" : "已重新读取推荐。") + "近期成绩可能尚未计入 BP。";
                }
                result = data;
                selected.Clear();
                list.ScrollToTop();
            }
            catch (Exception e) when (!request.IsCancellationRequested)
            {
                error = personal ? e is ArgumentException ? e.Message : OsuProblem(e) : e switch
                {
                    OperationCanceledException => "AlphaOSU 查询超时，请稍后重试。",
                    System.Net.Http.HttpRequestException => "无法连接 AlphaOSU，请检查网络或打开网页版。",
                    JsonException => "AlphaOSU 返回的数据格式异常，请稍后重试或查看网页版。",
                    _ => e.Message
                };
            }
            catch (Exception) when (request.IsCancellationRequested) { return; }
            finally
            {
                if (pending == request)
                {
                    pending = null;
                    polling = false;
                    if (personal && !vm.Osu.Connected) Show();
                    if (!background) Buttons();
                    if (statusOnly) UpdateStatus();
                    else Draw(error);
                    Schedule();
                }
            }
        }

        public void CheckLibrary()
        {
            if (personal && report != null && report.Index != vm.Index && !vm.Scanning) RefreshLocal();
            if (pending == null && result != null && !owned.SequenceEqual(result.Rows.Select(r => (vm.Index.Has(r.Map), vm.Index.InLazer(r.Map)))))
                Draw();
        }

        void Draw(string? error = null)
        {
            summary.Content = footer.Content = null;
            lines.Children.Clear();
            marks.Clear();
            if (result is not { } data)
            {
                if (personal)
                {
                    lines.Children.Add(Col(Centered(error ?? "从你的 4K 和 7K 成绩中找出适合涨 PP 的谱面", 17, error == null ? Light : Gold),
                        Centered("点击查找后，从 osu! 官网读取 BP、近期成绩和候选谱面。在本机分析键型和原速表现。").Space(0, 12),
                        Centered("扫描本地谱库后，可结合 LN、Jack、Chordstream 等键型调整预测。").Space(0, 7)).Space(0, 65));
                    return;
                }
                lines.Children.Add(Col(Centered(error ?? "输入 osu! 玩家名，查找适合你的 PP 图", 17, error == null ? Light : Gold),
                    Centered("点击查找后，软件会将玩家名和筛选条件发送给 AlphaOSU，无需密码或密钥。").Space(0, 12),
                    Centered("刚打出新成绩时，点右上角「同步 osu! 数据」更新个人 BP 并重新查找。").Space(0, 7)).Space(0, 65));
                return;
            }
            owned = data.Rows.Select(r => (vm.Index.Has(r.Map), vm.Index.InLazer(r.Map))).ToArray();
            var top = Col();
            if (report != null)
            {
                var test = string.Join("   ·   ", report.Errors.Select(e => e.Label));
                top.Children.Add(Dock(T(report.Summary, 13, Pink, true).Tip(report.Summary),
                    T(test, 12, Muted).Tip(test + "\n逐张排除该难度的全部成绩后预测，对照原速结算准确率与 PP。样本优先取近期成绩，再补 BP，最多 30 张。")).Space(0, 10));
                UpdateStatus();
                Detach(checkedAt);
                top.Children.Add(checkedAt.Space(0, 5));
                if (report.Notice != "") top.Children.Add(Para(report.Notice, Gold).Space(0, 6));
            }
            if (error != null) top.Children.Add(Para(error + "  仍显示上次的查询结果。", Gold).Space(0, 8));
            else if (syncNotice.Length > 0) top.Children.Add(Para(syncNotice, Muted).Space(0, 8));
            Detach(skipOwned);
            var filters = personal ? Row(T("原速 NM", 12, Muted), skipOwned.Space(16)) : Row(T("本页筛选", 12, Muted), Choice(mod, ["全部 Mod", "NM", "DT", "HT"],
                choice => { mod = choice; Draw(); }).Space(10), skipOwned.Space(16));
            var visibleRows = data.Rows.Where(r => (mod == "全部 Mod" || r.Mods == mod) &&
                (skipOwned.IsChecked != true || !vm.Index.Has(r.Map))).ToArray();
            string text = $"{data.Query.Player}    ·    {data.Query.KeyLabel}    ·    {(personal ? "推荐" : "来源共")} {data.Total:N0} 条    ·    本页显示 {visibleRows.Length} 条";
            if (data.Skipped > 0) text += $"    ·    {data.Skipped} 条数据不完整";
            if (data.Unmatched > 0) text += $"    ·    已过滤 {data.Unmatched} 条无关结果";
            top.Children.Add(Dock(T(text, 13, Light, true).Tip(text), filters).Space(0, 12, 0, 7));
            if (visibleRows.Length > 0)
            {
                top.Children.Add(Columns(null, null).Space(10, 2, 20, 8));
                foreach (var row in visibleRows) lines.Children.Add(LineItem(row));
            }
            else
            {
                string message = data.Rows.Length > 0 ? "本页没有符合条件的谱面，试试更换模组、显示已有谱面或翻页。" :
                    data.Unmatched > 0 ? "本页没有匹配的曲名或难度，请换个关键词。" : "没有符合条件的推荐，请放宽筛选条件或切换键数。";
                lines.Children.Add(Centered(message, 14).Space(0, 55));
            }
            selected.IntersectWith(marks.Select(x => x.Id));
            summary.Content = top;
            UpdateSelection();
        }

        Grid Columns(FrameworkElement? song, PpRecommendation? r, FrameworkElement? actions = null)
        {
            var grid = new Grid();
            void Column(int width, string title, Func<PpRecommendation, FrameworkElement> render, string tip = "")
            {
                grid.ColumnDefinitions.Add(new() { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
                var cell = r == null ? T(title, 12, Muted) : render(r);
                cell.VerticalAlignment = VerticalAlignment.Center;
                if (width != 0) cell.HorizontalAlignment = HorizontalAlignment.Center;
                if (tip.Length > 0) cell.ToolTip = tip;
                Grid.SetColumn(cell, grid.ColumnDefinitions.Count - 1);
                grid.Children.Add(cell);
            }
            static StackPanel Score(double? pp, double? acc, string color) =>
                Col(Centered(pp?.ToString("0.00") ?? "—", 14, color),
                    Centered(acc is double value ? $"{value * 100:0.00}%" : "—", 11).Space(0, 3));
            static StackPanel Chance(double value, string color)
            {
                var bar = Box(null, color, 0, 2);
                bar.Width = 48 * value;
                bar.HorizontalAlignment = HorizontalAlignment.Left;
                var track = Box(bar, Line, 0, 2);
                track.Width = 48;
                track.Height = 3;
                return Col(Centered($"{value * 100:0.#}%", 13, Light), track.Space(0, 6));
            }
            Column(0, "谱面 / 难度", _ => song!);
            Column(74, "星数 / 模组", x => Col(Star(x.Map).Tip(personal ? "原速星数，≈ 表示本地估算" : "AlphaOSU 按推荐模组计算的星数"),
                Centered($"{x.Map.Keys}K · {x.Mods}", 11).Space(0, 3)));
            Column(76, "当前 PP", x => Score(x.CurrentPp, x.CurrentAccuracy, Muted), personal ?
                "已同步成绩中的最高单曲 PP 和结算准确率，未发现时显示 —" : "当前 PP 和用于计算 PP 的准确率，未提供时显示 —");
            Column(78, "预测 PP", x => Score(x.PredictedPp, x.PredictedAccuracy, Pink), personal ?
                r?.Explanation ?? "预测单曲 PP 和结算准确率" : "预测单曲 PP 和用于计算 PP 的准确率");
            Column(72, "通过率", x => Chance(x.Pass, Blue), personal ? "参考相近星数近期尝试估算" : "最佳状态下通过并进入 BP 的概率");
            Column(74, "破纪录率", x => personal && x.CurrentPp == null ? T("无记录", 12, Muted) : Chance(x.Record, Pink),
                personal ? "通过后超过已知最佳 PP 的概率，未发现成绩按首次通过计算" : "刷新个人纪录的概率");
            Column(96, personal ? "总 PP 期望" : "期望涨幅", x => Col(Centered($"{x.Expected:+0.00;-0.00;0.00} pp", 14, Green),
                Centered($"破纪录 {x.Gain:+0.##;-0.##;0}", 11).Space(0, 3)), personal ?
                "按 mania 混合 BP 前 100 加权估算，不含奖励 PP。期望涨幅 = 达到预测分时的涨幅 × 通过率 × 破纪录率。\n未进入总 BP 时仍可能提高单独的 4K 或 7K PP。" :
                "期望涨幅 = 破纪录时的总 PP 涨幅 × 通过率 × 破纪录率");
            Column(108, "操作", _ => actions!);
            return grid;
        }

        Border LineItem(PpRecommendation r)
        {
            var map = r.Map;
            Chart Enriched() => vm.Index.Enrich(map);
            var tick = I("\uE739", 16, Muted);
            var left = Row(tick, owner.covers.Make(map, vm.Config.Covers).Space(10, 0, 12));
            var title = T(map.Title, 14, Light, true);
            var labels = Row();
            if (vm.Index.Has(map)) labels.Children.Add(Pill(vm.Index.InLazer(map) ? "已安装" : "已有", Blue));
            if (r.LowConfidence) labels.Children.Add(Pill("数据少", Gold).Tip(personal ? r.Explanation : "AlphaOSU 数据不足，预测可能不准确"));
            var caption = $"{map.Diff}    ·    {map.Length}    ·    {Chart.Val(map.Bpm)} BPM    ·    LN {Chart.Val(map.Ln, "%")}";
            if (personal && (map.Main ?? map.Tags.FirstOrDefault()) is string pattern)
                caption = $"{pattern}    ·    {caption}";
            var song = Dock(Col(Dock(title, labels), T(caption, 12, Muted).Space(0, 4)).Space(0, 0, 6), null, left)
                .Tip($"{map.Title}\n{caption}\n双击查看谱面详情");
            bool favorite = vm.Favorites.Any(x => x.Id == map.Id);
            Button Icon(string name, string glyph, string color, Action click)
            {
                var button = Btn("", click, "Transparent", color, glyph).Tip(name);
                button.Padding = M(9, 3, 9, 3);
                AutomationProperties.SetName(button, name);
                return button;
            }
            var actions = Row(Icon(favorite ? "取消收藏" : "加入收藏", favorite ? "\uEB52" : "\uEB51",
                    favorite ? Pink : Muted, () => { owner.Favorite(Enriched()); Draw(); }),
                Icon("谱面详情", "\uE946", Muted, () => owner.Details(Enriched())),
                Icon("下载谱面", "\uE896", Pink, () => owner.OpenPackDialog([Enriched()]))
                    .EnabledWhen(owner.CanDownload(map), map.Set > 0 ? "该谱面已安装" : "缺少谱面组 ID"));
            var row = Box(Columns(song, r, actions), Ui.Panel, 10, 7).Space(0, 0, 0, 5);
            row.Cursor = Cursors.Hand;
            row.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2) { owner.Details(Enriched()); return; }
                if (!selected.Add(map.Id)) selected.Remove(map.Id);
                UpdateSelection();
            };
            row.MouseEnter += (_, _) => { if (!selected.Contains(map.Id)) row.Background = B("#302F3E"); };
            row.MouseLeave += (_, _) => { if (!selected.Contains(map.Id)) row.Background = B(Ui.Panel); };
            marks.Add((map.Id, tick, row));
            return row;
        }

        void UpdateSelection()
        {
            if (result is not { } data) return;
            foreach (var (id, tick, row) in marks)
            {
                bool on = selected.Contains(id);
                tick.Text = on ? "\uE73A" : "\uE739";
                tick.Foreground = B(on ? Pink : Muted);
                row.Background = B(on ? "#462B40" : Ui.Panel);
            }
            bool all = marks.Count > 0 && marks.All(x => selected.Contains(x.Id));
            var pick = Btn(all ? "取消全选" : "全选本页", () =>
            {
                if (all) selected.Clear(); else selected.UnionWith(marks.Select(x => x.Id));
                UpdateSelection();
            });
            pick.IsEnabled = marks.Count > 0;
            var targets = data.Rows.Select(r => r.Map).Where(c => selected.Contains(c.Id) && owner.CanDownload(c))
                .DistinctBy(c => c.Id).ToArray();
            var download = Hot("下载所选", () => owner.OpenPackDialog(targets.Select(vm.Index.Enrich).ToArray()), "\uE896")
                .EnabledWhen(targets.Length > 0, selected.Count == 0 ? "请先选择谱面" : "没有带谱面组 ID 的未安装谱面");
            int count = Math.Max(1, (int)Math.Ceiling(data.Total / (double)PpQuery.PageSize));
            void Page(int target)
            {
                if (report == null) { _ = Load(data.Query, target); return; }
                result = report.Page(target);
                selected.Clear();
                Draw();
                list.ScrollToTop();
            }
            var prev = Btn("上一页", () => Page(data.Page - 1));
            var next = Btn("下一页", () => Page(data.Page + 1));
            prev.IsEnabled = data.Page > 1;
            next.IsEnabled = data.More;
            var number = Field("页码", data.Page.ToString(), 52).Tip("输入页码后按回车跳转");
            number.TextAlignment = TextAlignment.Center;
            number.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                if (!int.TryParse(number.Text, out var target) || target < 1 || target > count)
                {
                    owner.Say($"请输入 1 到 {count} 之间的页码。");
                    number.SelectAll();
                }
                else if (target != data.Page) Page(target);
            };
            var pages = Row(prev, number.Space(10), T($"/  {count}", 13, Light, true).Space(8, 0, 12), next);
            var controls = Row(pick, T($"已选 {selected.Count} 张难度", 13, Muted).Space(14), download.Space(15));
            footer.Content = Col(Rule(), Dock(controls, pages).Space(0, 12)).Space(0, 8);
        }
    }
}
