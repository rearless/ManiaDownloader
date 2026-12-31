using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace Mania;

internal sealed class AccuracyView : Grid
{
    static readonly (string Grade, string Label, string Color)[] grades =
    [
        ("MAX", "Perfect", "#6EEAFF"), ("300", "Great", Gold), ("200", "Good", Green),
        ("100", "Ok", Blue), ("50", "Meh", "#C5A4FF"), ("MISS", "", "#FF91A6")
    ];
    readonly TextBox percent = Edit("", 172);
    readonly TextBox[] counts = grades.Select(_ => Edit()).ToArray();
    readonly TextBlock range = T("—", 26, Pink, true), total = T("", 13, Muted);
    readonly TextBlock lazer = T("—", 30, Light, true), stable = T("—", 30, Pink, true), change = T("—", 22, Light, true);
    readonly Button copy;
    readonly Action<string> notify;

    public AccuracyView(Action<string> notify)
    {
        this.notify = notify;
        var input = Col(T("lazer ACC (%)", 14, Light, true), Field(percent, "lazer ACC", "例如 98.50").Space(0, 9));
        var estimate = Col(T("stable ACC 参考范围", 14, Light, true), range.Space(0, 8));
        estimate.Width = 285;
        var why = Para("即使 lazer ACC 相同，MAX 占比不同，stable ACC 也会不同。填入下方的判定次数即可精确换算。");
        why.VerticalAlignment = VerticalAlignment.Center;
        var quick = Box(Dock(why, null, Row(input, I("\uE72A", 20).Space(26, 24, 26), estimate)), Ui.Panel, 23, 12);
        quick.Name = "AccuracyEstimate";
        percent.TextChanged += (_, _) => Estimate();

        var clear = Flat("清空判定", () =>
        {
            foreach (var field in counts) field.Clear();
            counts[0].Focus();
        }, "\uE75C");
        var open = Hot("导入 .osr", () =>
        {
            var dialog = new OpenFileDialog { Title = "读取回放判定", Filter = "osu!mania 回放|*.osr" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) LoadReplay(dialog.FileName);
        }, "\uE8E5");
        var head = Dock(Col(T("按判定换算", 19, Light, true),
            T("填写结算页的判定次数，空白按 0 次计算。也可以直接拖入 .osr 回放。", 13, Muted).Space(0, 6)),
            Row(clear, open.Space(10)));
        var fields = new UniformGrid { Rows = 1 };
        for (int i = 0; i < counts.Length; i++)
        {
            var (grade, label, color) = grades[i];
            var field = Field(counts[i], grade + " 次数", "0");
            var caption = Row(T(grade, 15, color, true), T(label, 12, Muted).Space(8, 2));
            fields.Children.Add(Col(caption, field.Space(0, 7)).Space(6, 0, 6));
            counts[i].TextChanged += (_, _) => Calculate();
        }
        var entry = Col(head, fields.Space(-6, 23, -6));
        entry.Name = "AccuracyCounts";
        copy = Btn("复制 stable ACC", Copy, Soft, Light, "\uE8C8", 36);
        var results = new UniformGrid { Columns = 3 };
        results.Children.Add(Col(T("lazer ACC", 13, Muted), lazer.Space(0, 5)));
        results.Children.Add(Col(T("stable ACC", 13, Muted), stable.Space(0, 5)));
        results.Children.Add(Col(T("差值（百分点）", 13, Muted), change.Space(0, 10)));
        var exact = Box(Col(entry, total.Space(0, 14), Rule().Space(0, 21, 0, 19), Dock(results, copy)), Ui.Panel, 23, 12);
        var note = Para("计算 ACC 时，lazer 将 MAX 计为 305，stable 将 MAX 和 300 都计为 300。换算沿用原判定，不会重新判定长条。");
        Children.Add(Scroll(Col(quick, exact.Space(0, 16), Dock(note, null, I("\uE946").Space(2, 0, 9)).Space(0, 16))));
        Calculate();

        Background = Brushes.Transparent;
        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        };
        PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            if (paths.Length == 1 && paths[0].EndsWith(".osr", StringComparison.OrdinalIgnoreCase)) LoadReplay(paths[0]);
            else notify("请一次拖入一份 osu!mania 的 .osr 回放。");
        };
    }

    static Grid Field(TextBox box, string label, string hint)
    {
        AutomationProperties.SetName(box, label);
        box.FontSize = 16;
        box.Height = 40;
        var placeholder = T(hint, 15, Muted).Space(10);
        placeholder.IsHitTestVisible = false;
        box.TextChanged += (_, _) => placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        return new Grid { Children = { box, placeholder } };
    }

    static string Percent(double value) => $"{value * 100:0.00}%";

    void Estimate()
    {
        var text = percent.Text.Trim();
        bool empty = text.Length == 0;
        if (text.EndsWith('%') || text.EndsWith('％')) text = text[..^1].TrimEnd();
        bool valid = double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value)
            && value is >= 0 and <= 100;
        percent.BorderBrush = B(valid || empty ? Line : Gold);
        range.Foreground = B(valid || empty ? Pink : Gold);
        range.FontSize = valid || empty ? 26 : 15;
        if (!valid)
        {
            range.Text = empty ? "—" : "请输入 0 到 100 之间的百分比";
            return;
        }
        var (min, max) = ManiaAccuracy.StableRange(value / 100);
        string lower = Percent(min), upper = Percent(max);
        range.Text = lower == upper ? lower : $"{lower} – {upper}";
    }

    void Calculate()
    {
        int[] values = new int[counts.Length];
        string? invalid = null;
        for (int i = 0; i < counts.Length; i++)
        {
            string text = counts[i].Text.Trim();
            bool valid = text.Length == 0 || int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out values[i]);
            counts[i].BorderBrush = B(valid ? Line : Gold);
            if (!valid) invalid ??= grades[i].Grade;
        }
        var hits = new ManiaAccuracy(values[0], values[1], values[2], values[3], values[4], values[5]);
        copy.IsEnabled = invalid == null && hits.Total > 0;
        total.Foreground = B(invalid == null ? Muted : Gold);
        if (!copy.IsEnabled)
        {
            total.Text = invalid == null ? "至少填写 1 次判定即可查看结果" : $"{invalid} 次数应为 0 到 {int.MaxValue:N0} 之间的整数。";
            lazer.Text = stable.Text = change.Text = "—";
            return;
        }
        total.Text = $"共 {hits.Total:N0} 次判定    ·    MAX 占比 {Percent((double)hits.Max / hits.Total)}";
        lazer.Text = Percent(hits.Lazer);
        stable.Text = Percent(hits.Stable);
        change.Text = $"{100 * (hits.Stable - hits.Lazer):+0.00;-0.00;0.00}";
    }

    internal void LoadReplay(string path)
    {
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            var header = Osr.HeaderOnly(reader);
            if (header.Counts.All(n => n == 0)) throw new InvalidDataException("回放中没有判定记录。");
            for (int i = 0; i < counts.Length; i++) counts[i].Text = header.Counts[i].ToString();
            notify("已读取回放判定 · " + Path.GetFileName(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            notify("无法读取回放判定：" + e.Message);
        }
    }

    void Copy()
    {
        try { Clipboard.SetText(stable.Text); notify("已复制 stable ACC " + stable.Text); }
        catch (ExternalException) { notify("剪贴板暂时不可用，请稍后再试。"); }
    }
}
