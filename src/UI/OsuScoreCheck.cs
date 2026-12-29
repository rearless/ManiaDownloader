using System.Net;
using System.Net.Http;

namespace Mania;

public partial class MainView
{
    void AddMyScore(Window dialog, StackPanel actions, StackPanel items, Chart map)
    {
        var source = new CancellationTokenSource();
        var ct = source.Token;
        dialog.Closed += (_, _) => { source.Cancel(); source.Dispose(); };
        var label = Para("", Green);
        items.Children.Insert(3, label);
        var button = Btn("我的成绩", () => { }, Soft, Pink);
        actions.Children.Add(button.Space(9));
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            label.Text = "正在查询官网个人成绩…";
            try
            {
                var score = await vm.Osu.MyScore(map, ct);
                label.Text = score == null ? "官网未找到此难度的个人成绩。" :
                    "我的成绩    " + score.Summary + (score.Played is DateTime time ? $"\n{time:yyyy-MM-dd  HH:mm}" : "");
            }
            catch (Exception e) { label.Text = OsuProblem(e); }
            finally { button.IsEnabled = true; }
        };
    }

    void CheckUnplayed(IEnumerable<Chart> selection)
    {
        var page = selection.Where(c => c.Id > 0).DistinctBy(c => c.Id).ToArray();
        var dialog = Modal(this, "查无成绩谱面", 740, 635);
        using var stop = new CancellationTokenSource();
        var ct = stop.Token;
        var status = T("", 13, Pink, true);
        var note = Para("逐张查询你的 osu!mania 成绩。列表只显示官网返回空成绩的难度，无法判断离线游玩或未提交的记录。");
        var list = Col();
        var empty = new List<Chart>();
        int read = 0, unknown = 0;
        var next = Btn("再查 24 张", () => { });
        var save = Hot("下载无成绩谱面", () =>
        {
            dialog.Close();
            OpenPackDialog(empty.Where(CanDownload).ToArray());
        }, "\uE896");
        async Task Read()
        {
            next.Visibility = Visibility.Collapsed;
            save.IsEnabled = false;
            int end = Math.Min(page.Length, read + Size);
            try
            {
                while (read < end)
                {
                    status.Text = $"正在核对 {read + 1} / {page.Length}    ·    暂无官网成绩 {empty.Count} 张";
                    var chart = page[read];
                    try
                    {
                        var played = await vm.Osu.HasScores(chart.Id, ct);
                        ct.ThrowIfCancellationRequested();
                        if (!played)
                        {
                            empty.Add(chart);
                            var title = Col(T(chart.Title,14,Light,true), T(chart.Diff,12,Muted).Space(0,3));
                            var download = Btn("下载", () => { dialog.Close(); OpenPackDialog([chart]); });
                            download.EnabledWhen(CanDownload(chart), chart.Set > 0 ? "该谱面已安装" : "缺少谱面组 ID");
                            list.Children.Add(Box(Dock(title, download, Star(chart).Space(0,0,14)), Ui.Panel, 13).Space(0,0,0,6));
                        }
                    }
                    catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { unknown++; }
                    read++;
                }
                status.Text = $"已核对 {read} / {page.Length}    ·    暂无官网成绩 {empty.Count} 张    ·    未知 {unknown} 张";
            }
            catch (Exception e) { if (!ct.IsCancellationRequested) status.Text = OsuProblem(e); }
            finally
            {
                next.Visibility = read < page.Length ? Visibility.Visible : Visibility.Collapsed;
                save.Tip("下载未安装且无官网成绩的谱面").EnabledWhen(empty.Any(CanDownload), "没有可下载的无成绩谱面");
            }
        }
        next.Click += async (_, _) => await Read();
        dialog.Content = Frame(Scroll(list), Col(T("本页暂无官网成绩的谱面", 20, Light, true), note.Space(0,8),
            status.Space(0,12,0,15)), Dock(next, Row(Flat("关闭", dialog.Close), save.Space(8))).Space(0,15)).Space(22,20,22,18);
        next.HorizontalAlignment = HorizontalAlignment.Left;
        dialog.Closed += (_, _) => stop.Cancel();
        dialog.Loaded += async (_, _) => await Read();
        dialog.ShowDialog();
    }
}
