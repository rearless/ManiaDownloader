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
            if (IsLoaded) Details(chart with { Source = "已下载谱面 · 本地估算" });
        }
        catch (Exception e) { Say(e.Message); }
    }
    Button? sayoButton, sayoStart;
    static readonly Dictionary<ChartRoute, string> chartSources = new()
    {
        [ChartRoute.OfficialFirst] = "osu! 官网优先，失败时用 SayoBot",
        [ChartRoute.SayoFirst] = "SayoBot 优先，失败时用 osu! 官网",
        [ChartRoute.OfficialOnly] = "仅 osu! 官网",
        [ChartRoute.SayoOnly] = "仅 SayoBot"
    };
    void OpenSayo()
    {
        var dialog = Modal(this, "批量下载谱面", 626, 505);
        var s = vm.Config;
        var music = Edit(s.SayoMusic);
        var route = s.ChartSource;
        var selector = new ContentControl();
        void SelectRoute(ChartRoute selected)
        {
            route = selected;
            selector.Content = Choice(chartSources[selected], chartSources.Values, label =>
                SelectRoute(chartSources.Single(p => p.Value == label).Key));
        }
        SelectRoute(route);
        var state = Para("", Light);
        var pick = Btn("选择目录", () =>
        {
            var d = new Microsoft.Win32.OpenFolderDialog { Title = "选择你有权使用的本地音频目录" };
            if (Directory.Exists(music.Text)) d.InitialDirectory = music.Text;
            if (d.ShowDialog(dialog) == true) music.Text = d.FolderName;
        });
        var clear = Flat("清空", () => music.Text = "");
        var fields = Col(T("下载 .osu 谱面文本", 20, Light, true),
            Para("仅下载谱面，不含音乐。启用后也会处理新任务，优先匹配已有 .osz。").Space(0, 8),
            Row(T("下载源", 13, Light, true), selector.Space(14)).Space(0, 14),
            Para("官网按难度 ID 获取，小夜按谱面文件名查找。切换来源会复用已校验的缓存。").Space(0, 7),
            Box(state, Input, 12).Space(0, 14),
            T("本地音频目录（可选）", 13, Light, true).Space(0, 17),
            Dock(music, Row(pick.Space(7), clear)).Space(0, 7),
            Para(@"选择有权使用的音频目录或 Songs 目录。支持 12345\audio.mp3、12345 歌名\audio.mp3 或 12345.mp3，格式须与谱面一致。").Space(0, 9),
            Para("留空可查看键型分析。接收完整谱包时，点「接收 .osz」选择 OPP 或浏览器的下载目录。", Gold).Space(0, 10));
        bool active = false;
        dialog.Closing += (_, e) => e.Cancel = active;
        async void Apply(bool enabled)
        {
            if (active) return;
            active = true;
            dialog.IsEnabled = false;
            try
            {
                await vm.ConfigureSayo(enabled, enabled ? music.Text.Trim() : "", route);
                active = false;
                dialog.Close();
                Say(enabled ? "谱面下载已启用，可在下载队列查看进度" : "谱面下载已停用，已存文件保留");
            }
            catch (Exception e) { state.Text = e.Message; state.Foreground = B(Pink); }
            finally { active = false; dialog.IsEnabled = true; }
        }
        var disable = Flat("停用", () => Apply(false));
        disable.Visibility = s.SayoEnabled ? Visibility.Visible : Visibility.Collapsed;
        var start = sayoStart = Hot("", () => Apply(true), "\uE896").Space(7);
        void PreviewCount()
        {
            if (active) return;
            var (count, auto) = vm.PreviewSingleCharts(music.Text.Trim());
            state.Foreground = B(Light);
            state.Text = count > 0 ? $"预计下载 {count:N0} 组    ·    其中 {auto:N0} 组将在谱包完整后交给 lazer" :
                "暂无符合条件的单谱任务。已指定谱包下载源的任务会保留原方式。";
            var text = count > 0 ? $"开始下载 {count:N0} 组" : s.SayoEnabled ? "保存配置" : "启用自动下载";
            start.Content = T(text, 13, "#311225", true);
        }
        PreviewCount();
        bool hasMusic = !string.IsNullOrWhiteSpace(music.Text);
        music.TextChanged += (_, _) =>
        {
            bool present = !string.IsNullOrWhiteSpace(music.Text);
            if (hasMusic == present) return;
            hasMusic = present;
            PreviewCount();
        };
        var footer = Dock(disable, Row(Flat("取消", dialog.Close), start));
        dialog.Content = Frame(Scroll(fields.Space(0, 0, 6)), null, footer.Space(0, 10)).Space(24, 21, 20, 20);
        vm.Changed += PreviewCount;
        try { dialog.ShowDialog(); }
        finally { vm.Changed -= PreviewCount; sayoStart = null; }
    }
}
