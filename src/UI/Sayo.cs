namespace Mania;

public partial class MainView
{
    void OpenSheetFolder(Job job)
    {
        try
        {
            if (!Transfer.Inside(job.SheetFolder, SayoCharts.Root(vm.Config)) || !Directory.Exists(job.SheetFolder))
                throw new IOException("谱面目录不存在，请重新下载");
            Open(job.SheetFolder);
        }
        catch (Exception e) { Say(e.Message); }
    }
    async void ShowDownloadedChart(Job job)
    {
        try
        {
            var file = Path.Combine(job.SheetFolder, job.Map.Id + ".osu");
            if (!Transfer.Inside(file, SayoCharts.Root(vm.Config))) throw new IOException("保存目录已变更");
            var chart = await Task.Run(() =>
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > 16777216 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("谱面文件不可用");
                return Analyzer.Parse(File.ReadAllBytes(file), file, false, false);
            });
            if (chart == null || chart.Set != job.Map.Set || chart.Id != job.Map.Id)
                throw new InvalidDataException("谱面与任务不匹配");
            if (IsLoaded) Details(chart with { Source = "SayoBot · 本地估算" });
        }
        catch (Exception e) { Say(e.Message); }
    }
    Button? sayoButton, sayoStart;
    void OpenSayo()
    {
        var dialog = Modal(this, "SayoBot 谱面下载", 626, 509);
        var s = vm.Config;
        var pending = vm.Jobs.Where(j => j.State == "待获取" && !j.WaitingPack && j.Map.Set > 0 && j.Map.Id > 0).ToList();
        int count = pending.Count;
        int auto = pending.Count(j => j.ImportWhenReady || s.AutoImport);
        var music = Edit(s.SayoMusic);
        var state = Para($"待匹配 {count:N0} 组    ·    其中 {auto:N0} 组将在谱包完整后交给 lazer", Light);
        var pick = Btn("选择目录", () =>
        {
            var d = new Microsoft.Win32.OpenFolderDialog { Title = "选择你有权使用的本地音频目录" };
            if (Directory.Exists(music.Text)) d.InitialDirectory = music.Text;
            if (d.ShowDialog(dialog) == true) music.Text = d.FolderName;
        });
        var clear = Flat("清空", () => music.Text = "");
        var fields = Col(T("从小夜资源站批量下载", 20, Light, true),
            Para("自动获取待匹配的 .osu 谱面文本，不含音乐。启用后也会处理新任务，已有完整谱包优先。").Space(0, 8),
            Box(state, Input, 12).Space(0, 14),
            T("本地音频目录（可选）", 13, Light, true).Space(0, 17),
            Dock(music, Row(pick.Space(7), clear)).Space(0, 7),
            Para(@"选择有权使用的音频目录或 Songs 目录。支持 12345\audio.mp3、12345 歌名\audio.mp3 或 12345.mp3，格式须与谱面一致。").Space(0, 9),
            Para("留空时可下载谱面并查看键型分析。音频加入所选目录后会自动匹配打包。没有独立主音频的谱面显示「待完整包」，需要已有的 .osz。", Gold).Space(0, 10));
        bool active = false;
        dialog.Closing += (_, e) => e.Cancel = active;
        async void Apply(bool enabled)
        {
            if (active) return;
            active = true;
            dialog.IsEnabled = false;
            try
            {
                await vm.ConfigureSayo(enabled, enabled ? music.Text.Trim() : "");
                active = false;
                dialog.Close();
                Say(enabled ? "SayoBot 已启用，可在下载队列查看进度" : "SayoBot 已停用，已存文件保留");
            }
            catch (Exception e) { state.Text = e.Message; state.Foreground = B(Pink); }
            finally { active = false; dialog.IsEnabled = true; }
        }
        var disable = Flat("停用", () => Apply(false));
        disable.Visibility = s.SayoEnabled ? Visibility.Visible : Visibility.Collapsed;
        var footer = Dock(disable, Row(Flat("取消", dialog.Close),
            sayoStart = Hot(count > 0 ? $"开始下载 {count:N0} 组" : "启用自动下载", () => Apply(true), "\uE896").Space(7)));
        dialog.Content = Frame(Scroll(fields.Space(0, 0, 6)), null, footer.Space(0, 10)).Space(24, 21, 20, 20);
        try { dialog.ShowDialog(); }
        finally { sayoStart = null; }
    }
}
