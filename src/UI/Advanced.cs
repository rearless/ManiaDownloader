namespace Mania;

public partial class MainView
{
    void Advanced()
    {
        if (!ReadQuick() || vm.Searching)
            return;
        var f = draft with
        {
        };
        var dlg = Modal(this, "高级筛选", 790, 780);
        var rows = Col(T("键型匹配", 18, Light, true));
        var modes = Row();
        var tags = new WrapPanel();
        var states = new WrapPanel();
        bool hasStrength = f.Strength.Active;
        void ShowOptions()
        {
            modes.Children.Clear();
            tags.Children.Clear();
            states.Children.Clear();
            foreach (string m in new[] { "任一 OR", "全部 AND" })
            {
                bool and = m == "全部 AND";
                modes.Children.Add(Toggle(m, f.RequireAll == and, () => { f.RequireAll = and; ShowOptions(); })
                    .EnabledWhen(f.Include.Length >= 2, "至少包含两个键型后才能选择匹配方式").Space(0, 0, 6));
            }
            foreach (string role in new[] { "不限", "主键型", "次要键型" })
                modes.Children.Add(Toggle(role, f.Role == role, () => { f.Role = role; ShowOptions(); })
                    .EnabledWhen(f.Include.Length > 0 || hasStrength, "请先包含键型或填写强度范围").Space(role == "不限" ? 16 : 0, 0, 6));
            foreach (string tag in Chart.Options(f.Keys).Union(f.Include).Union(f.Exclude))
            {
                bool yes = f.Include.Contains(tag), no = f.Exclude.Contains(tag);
                var b = Btn((yes ? "+ " : no ? "− " : "") + tag, () =>
                {
                    Flip(f, tag, yes || no);
                    ShowOptions();
                }, yes ? "#36" + Tone(tag)[1..] : no ? "#54293E" : Soft, no ? Pink : yes ? Tone(tag) : Light, "", 29);
                b.MouseRightButtonUp += (_, _) => { Flip(f, tag, true); ShowOptions(); };
                tags.Children.Add(b.Space(0, 0, 6, 6));
            }
            foreach (var s in new[] { "Ranked", "Loved", "Qualified", "Pending", "Graveyard", "Approved", "WIP" })
            {
                bool active = f.Status.Contains(s);
                states.Children.Add(Toggle(s, active, () => { f.Status = active ? f.Status.Where(t => t != s).ToArray() : [.. f.Status, s]; ShowOptions(); }).Space(0, 0, 5, 5));
            }
        }
        ShowOptions();
        rows.Children.Add(modes.Space(0, 12));
        rows.Children.Add(Para("单击切换包含、排除、不限，右键直接排除。包含两个以上键型可选任一或全部。包含键型或填写强度后可选主、次键型。").Space(0, 9, 0, 9));
        rows.Children.Add(tags);
        rows.Children.Add(T("状态", 15, Light, true).Space(0, 14, 0, 10));
        rows.Children.Add(states);
        rows.Children.Add(T("范围", 15, Light, true).Space(0, 12, 0, 4));
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        var reads = new List<Action>();
        void Range(string label, RangePair r, Action<RangePair> save, double limit = 100000, bool strength = false)
        {
            var a = Edit(F(r.Min), 80);
            var b = Edit(F(r.Max), 80);
            if (strength)
            {
                void Changed(object sender, TextChangedEventArgs args)
                {
                    bool active = !string.IsNullOrWhiteSpace(a.Text) || !string.IsNullOrWhiteSpace(b.Text);
                    if (active == hasStrength) return;
                    hasStrength = active;
                    ShowOptions();
                }
                a.TextChanged += Changed;
                b.TextChanged += Changed;
            }
            var l = T(label, 12, Muted);
            l.Width = 128;
            grid.Children.Add(Row(l, a, T("–", 13, Muted).Space(8, 0, 8), b).Space(0, 9));
            reads.Add(() => save(ReadPair(a, b, label, limit)));
        }
        Range("星数", f.Stars, r => f.Stars = r);
        Range("BPM", f.Bpm, r => f.Bpm = r);
        Range("时长（秒）", f.Seconds, r => f.Seconds = r);
        Range("OD", f.Od, r => f.Od = r, 10);
        Range("LN 占比 %", f.Ln, r => f.Ln = r, 100);
        if (vm.SupportsDan(Current))
            Range("段位数值", f.Dan, r => f.Dan = r);
        else
            grid.Children.Add(Para(f.Dan.Active ? "当前来源无段位数据，暂时忽略已设范围。" : "当前来源没有段位数据。").Space(0, 12));
        Range("覆盖率 / 强度 %", f.Strength, r => f.Strength = r, 100, strength: true);
        rows.Children.Add(grid);
        var from = Edit(f.From, 130);
        var to = Edit(f.Until, 130);
        rows.Children.Add(Row(T("发布日期", 12, Muted).Space(0, 0, 76), from, T("至", 12, Muted).Space(9, 0, 9), to, T("YYYY-MM-DD", 12, Muted).Space(10)).Space(0, 12));
        rows.Children.Add(Para("范围含两端，留空表示不限。Tracker 的键型强度与本地窗口覆盖率含义不同。无主键型的社区标签仅支持“不限”。").Space(0, 14));
        var error = T("", 12, Pink);
        void Apply()
        {
            try
            {
                foreach (var read in reads)
                    read();
                f.From = from.Text.Trim();
                f.Until = to.Text.Trim();
                foreach (var value in new[] { f.From, f.Until })
                if (value != "" && !DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new Exception("请输入有效日期，格式 YYYY-MM-DD");
                if (f.Until != "" && string.CompareOrdinal(f.From, f.Until) > 0)
                    throw new Exception("起始日期不能晚于结束日期");
                draft = f;
                loStar = null!;
                dlg.Close();
                FilterPanel();
                Run();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }
        dlg.ShowModal(Scroll(rows), Dock(error, Row(Flat("取消", dlg.Close), Hot("应用筛选", Apply).Space(9))));
    }
    void OpenPreset()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "导入筛选预设", Filter = "JSON 文件|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var preset = vm.ImportPreset(dialog.FileName);
            Presets();
            Say($"已导入「{preset.Name}」");
        }
        catch (JsonException) { Say("导入失败，请选择有效的筛选预设 JSON 文件"); }
        catch (Exception ex) { Say("导入失败 · " + ex.Message); }
    }
    static string PresetSummary(Filter f, int random = 0)
    {
        var parts = new List<string> { f.Keys > 0 ? f.Keys + "K" : "全部键数" };
        if (f.Query != "") parts.Add("关键词 " + f.Query);
        if (f.Include.Length > 0)
            parts.Add((f.RequireAll && f.Include.Length > 1 ? "全部包含 " : "包含 ") + string.Join(" / ", f.Include));
        if (f.Exclude.Length > 0) parts.Add("排除 " + string.Join(" / ", f.Exclude));
        if (f.Role != "不限" && (f.Include.Length > 0 || f.Strength.Active)) parts.Add(f.Role);
        if (f.Status.Length > 0) parts.Add(string.Join(" / ", f.Status));
        void Range(string label, RangePair r)
        {
            if (r.Active) parts.Add($"{label} {r.Min?.ToString("0.##") ?? "不限"} – {r.Max?.ToString("0.##") ?? "不限"}");
        }
        Range("★", f.Stars);
        Range("BPM", f.Bpm);
        Range("秒", f.Seconds);
        Range("OD", f.Od);
        Range("LN %", f.Ln);
        Range("段位", f.Dan);
        Range("强度 %", f.Strength);
        if (f.From != "") parts.Add("起始 " + f.From);
        if (f.Until != "") parts.Add("截止 " + f.Until);
        if (f.SkipOwned) parts.Add("排除已有");
        if (f.ReadyOnly) parts.Add("仅可获取");
        if (random > 0) parts.Add($"随机 {random} 组");
        return string.Join("    ·    ", parts);
    }
    void SavePreset(int index)
    {
        if (!ReadQuick())
            return;
        draft.Query = keyword.Text.Trim();
        var dlg = Modal(this, index < 0 ? "保存当前筛选" : "更新预设", 500, 410);
        var name = Edit(index < 0 ? "" : vm.Presets[index].Name);
        var num = Edit(index < 0 ? "0" : vm.Presets[index].Random.ToString());
        var error = T("", 12, Pink);
        void Save()
        {
            if (name.Text.Trim() == "" || !int.TryParse(num.Text, out int n) || n < 0)
            {
                error.Text = "请填写名称与有效数量";
                return;
            }
            var preset = new Preset(name.Text.Trim(), draft with
            {
            }, n);
            if (index < 0)
                vm.Presets.Add(preset);
            else
                vm.Presets[index] = preset;
            selectedPreset = -1;
            vm.SavePresets();
            dlg.Close();
            if (tab == 5)
                Presets();
            else
                Header();
            Say("预设已保存");
        }
        var form = Col(T("当前筛选"), Para(PresetSummary(draft)).Space(0, 6, 0, 16),
            T("预设名称"), name.Space(0, 7), T("载入后随机选择的谱包数量（0 表示不自动选择）", 12, Muted).Space(0, 18), num.Space(0, 7));
        dlg.ShowModal(Scroll(form), Dock(error, Row(Flat("取消", dlg.Close), Hot("保存", Save).Space(10))));
    }
    async void LoadPreset(int index, bool edit)
    {
        if (vm.Searching)
        {
            Say("请先停止当前搜索");
            return;
        }
        var p = vm.Presets[index];
        draft = p.Filter with
        {
        };
        loStar = null!;
        keyword.Text = draft.Query;
        autoPick = edit ? 0 : p.Random;
        selectedPreset = edit ? index : -1;
        Navigate(FilterPage, false);
        Run();
        if (edit)
            Say("修改筛选条件后，点击右上角“更新预设”");
        if (autoPick == 0)
            return;
        int version = vm.SearchVersion;
        bool Active() => autoPick > 0 && tab == FilterPage && version == vm.SearchVersion && !vm.SearchInterrupted;
        while (Active() && (vm.Searching || vm.Scanning || filtering))
            await Task.Delay(150);
        while (Active() && CanLoad && vm.Results.DistinctBy(c => c.SetKey).Count() < autoPick)
        {
            int previous = vm.RemotePage;
            await vm.Search(vm.Applied, src, true);
            await WaitFilter();
            if (vm.RemotePage == previous)
                break;
        }
        if (Active())
        {
            vm.Pick(autoPick, true);
            autoPick = 0;
            Mark();
        }
    }

    static StackPanel PresetDetails(string name, string summary) => Col(
        T(name.ReplaceLineEndings(" "), 15, Light, true).Tip(name),
        T(summary.ReplaceLineEndings(" "), 12, Muted).Space(0, 6).Tip(summary));

    void Presets()
    {
        Detach(heading);
        var list = Col();
        list.Children.Add(Para("载入后使用「谱面筛选」的数据源。编辑时可以更改全部条件，再点击“更新预设”。").Space(0, 0, 0, 16));
        var groups = Enumerable.Range(0, vm.Presets.Count)
            .GroupBy(i => vm.Presets[i].Filter.Keys)
            .OrderBy(g => g.Key == draft.Keys ? 0 : g.Key is 4 or 7 ? 1 : 2);
        foreach (var group in groups)
        {
            var title = group.Key == 0 ? "全部键数" : group.Key + "K 练习";
            list.Children.Add(T($"{title}   ·   {group.Count()} 项", 14, group.Key == draft.Keys ? Pink : Light, true).Space(0,6,0,10));
            foreach (int n in group)
            {
            var p = vm.Presets[n];
            string caption = PresetSummary(p.Filter, p.Random);
            var actions = Row(Flat("编辑", () => LoadPreset(n, true)), Flat("导出", () =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "JSON 文件|*.json", FileName = "mania-preset.json" };
                if (dlg.ShowDialog(this) != true) return;
                try { File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(p, new JsonSerializerOptions { WriteIndented = true })); }
                catch (Exception ex) { Say("导出失败 · " + ex.Message); }
            }), Flat("删除", () =>
            {
                if (!ConfirmAction(this, "删除筛选预设？", Box(PresetDetails(p.Name, caption), Ui.Panel, 16),
                    "确认删除", "\uE74D", "此操作无法撤销"))
                    return;
                vm.Presets.RemoveAt(n);
                selectedPreset = -1;
                vm.SavePresets();
                Presets();
            }), Hot("载入", () => LoadPreset(n, false)).Space(10));
            list.Children.Add(Box(Dock(PresetDetails(p.Name, caption), actions), Ui.Panel, 16).Space(0, 0, 5, 8));
        }
        }
        var presets = Scroll(list);
        presets.Name = "PresetList";
        content.Content = Frame(presets, heading).Space(26, 22, 26, 20);
    }
}
