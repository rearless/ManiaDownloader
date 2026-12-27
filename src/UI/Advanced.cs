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
        void ShowOptions()
        {
            modes.Children.Clear();
            tags.Children.Clear();
            states.Children.Clear();
            foreach (string m in new[] { "任一 OR", "全部 AND" })
            {
                bool and = m == "全部 AND";
                modes.Children.Add(Toggle(m, f.RequireAll == and, () => { f.RequireAll = and; ShowOptions(); }).Space(0, 0, 6));
            }
            foreach (string role in new[] { "不限", "主键型", "次要键型" })
                modes.Children.Add(Toggle(role, f.Role == role, () => { f.Role = role; ShowOptions(); }).Space(role == "不限" ? 16 : 0, 0, 6));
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
        rows.Children.Add(Para("单击循环切换包含、排除、不限。右键直接排除。排除条件对全部标签生效。").Space(0, 9, 0, 9));
        rows.Children.Add(tags);
        rows.Children.Add(T("状态", 15, Light, true).Space(0, 14, 0, 10));
        rows.Children.Add(states);
        rows.Children.Add(T("范围", 15, Light, true).Space(0, 12, 0, 4));
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        var reads = new List<Action>();
        void Range(string label, RangePair r, Action<RangePair> save, double limit = 100000)
        {
            var a = Edit(F(r.Min), 80);
            var b = Edit(F(r.Max), 80);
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
        Range("段位数值", f.Dan, r => f.Dan = r);
        Range("覆盖率 / 强度 %", f.Strength, r => f.Strength = r, 100);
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
        dlg.Content = Frame(Scroll(rows), null, Dock(error, Row(Flat("取消", dlg.Close), Hot("应用筛选", Apply).Space(9))).Space(0, 15)).Space(24, 20, 24, 18);
        dlg.ShowDialog();
    }
    void SavePreset(int index)
    {
        if (!ReadQuick())
            return;
        draft.Query = keyword.Text.Trim();
        var dlg = Modal(this, index < 0 ? "保存当前筛选" : "更新预设", 475, 325);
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
        dlg.Content = Col(T("预设名称"), name.Space(0, 7), T("载入后随机选择的谱包数量（0 表示不自动选择）", 12, Muted).Space(0, 18), num.Space(0, 7),
            Dock(error, Hot("保存", Save)).Space(0, 25)).Space(23, 19, 23, 17);
        dlg.ShowDialog();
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
        Navigate(0, false);
        Run();
        if (edit)
            Say("修改筛选条件后，点击右上角“更新预设”");
        if (autoPick == 0)
            return;
        while (vm.Searching || vm.Scanning || filtering)
            await Task.Delay(150);
        while (autoPick > 0 && CanLoad && vm.Results.DistinctBy(c => c.SetKey).Count() < autoPick && tab == 0)
        {
            int previous = vm.RemotePage;
            await vm.Search(vm.Applied, src, true);
            await WaitFilter();
            if (vm.RemotePage == previous)
                break;
        }
        if (autoPick > 0 && tab == 0)
        {
            vm.Pick(autoPick, true);
            autoPick = 0;
            Mark();
        }
    }
    void Presets()
    {
        Detach(heading);
        var list = Col();
        list.Children.Add(Para("载入后使用当前搜索数据源。编辑时可以更改全部条件，再点击“更新预设”。").Space(0, 0, 0, 16));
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
            var f = p.Filter;
            string R(RangePair r) => $"{r.Min?.ToString("0.##") ?? "不限"} – {r.Max?.ToString("0.##") ?? "不限"}";
            string caption = string.Join("    ·    ", new[]{f.Keys>0?f.Keys+"K":"全键数",f.Query,string.Join(" / ",f.Include),f.Exclude.Length>0?"排除 "+string.Join(" / ",f.Exclude):"",
                f.Stars.Active?"★ "+R(f.Stars):"",f.Ln.Active?"LN % "+R(f.Ln):"",f.Seconds.Active?"秒 "+R(f.Seconds):"",f.Bpm.Active?"BPM "+R(f.Bpm):"",p.Random>0?"随机 "+p.Random+" 组":""}.Where(s => s != ""));
            var actions = Row(Flat("编辑", () => LoadPreset(n, true)), Flat("导出", () =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "JSON 文件|*.json", FileName = "mania-preset.json" };
                if (dlg.ShowDialog(this) == true)
                    File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(p, new JsonSerializerOptions { WriteIndented = true }));
            }), Flat("删除", () =>
            {
                if (MessageBox.Show(this, "删除预设「" + p.Name + "」？", "筛选预设", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                    return;
                vm.Presets.RemoveAt(n);
                selectedPreset = -1;
                vm.SavePresets();
                Presets();
            }), Hot("载入", () => LoadPreset(n, false)).Space(10));
            list.Children.Add(Box(Dock(Col(T(p.Name, 15, Light, true), T(caption, 12, Muted).Space(0, 6).Tip(caption)), actions), Ui.Panel, 16).Space(0, 0, 5, 8));
        }
        }
        var presets = Scroll(list);
        presets.Name = "PresetList";
        content.Content = Frame(presets, heading).Space(26, 22, 26, 20);
    }
}
