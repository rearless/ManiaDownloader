using System.Windows.Controls.Primitives;
using System.Windows.Markup;

namespace Mania;

public partial class MainView
{
    const string Aqua = "#69E4F5";
    static ComboBox PackChoice(string[] values, string initial)
    {
        var combo = new ComboBox
        {
            ItemsSource = values, SelectedIndex = Math.Max(0, Array.IndexOf(values, initial)),
            Height = 43, FontSize = 14, Foreground = B(Light), MaxDropDownHeight = 300,
            Template = (ControlTemplate)XamlReader.Parse("""
                <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ComboBox">
                  <Grid>
                    <ToggleButton Focusable="False" Cursor="Hand" ClickMode="Press"
                        IsChecked="{Binding IsDropDownOpen,RelativeSource={RelativeSource TemplatedParent},Mode=TwoWay}">
                      <ToggleButton.Template><ControlTemplate TargetType="ToggleButton">
                        <Border Name="box" Background="{DynamicResource Mania.Input}" BorderBrush="{DynamicResource Mania.Line}" BorderThickness="1" CornerRadius="6">
                          <Path Data="M 0,0 L 5,5 L 10,0" HorizontalAlignment="Right" VerticalAlignment="Center"
                                Margin="0,0,14,0" Stroke="{DynamicResource Mania.Text}" StrokeThickness="1.5"/>
                        </Border>
                        <ControlTemplate.Triggers>
                          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="box" Property="BorderBrush" Value="{DynamicResource Mania.Accent}"/></Trigger>
                          <Trigger Property="IsChecked" Value="True"><Setter TargetName="box" Property="BorderBrush" Value="{DynamicResource Mania.Accent}"/></Trigger>
                        </ControlTemplate.Triggers>
                      </ControlTemplate></ToggleButton.Template>
                    </ToggleButton>
                    <ContentPresenter IsHitTestVisible="False" Content="{TemplateBinding SelectionBoxItem}"
                                      Margin="13,0,32,0" VerticalAlignment="Center"/>
                    <Popup Name="PART_Popup" Placement="Bottom" AllowsTransparency="True" Focusable="False"
                           IsOpen="{TemplateBinding IsDropDownOpen}">
                      <Border Background="{DynamicResource Mania.Panel}" BorderBrush="{DynamicResource Mania.Line}" BorderThickness="1" Padding="4" CornerRadius="6"
                              Width="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}">
                        <ScrollViewer MaxHeight="{TemplateBinding MaxDropDownHeight}" VerticalScrollBarVisibility="Auto">
                          <ItemsPresenter/>
                        </ScrollViewer>
                      </Border>
                    </Popup>
                  </Grid>
                </ControlTemplate>
                """),
            ItemContainerStyle = (Style)XamlReader.Parse("""
                <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                       xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ComboBoxItem">
                  <Setter Property="Foreground" Value="{DynamicResource Mania.Text}"/><Setter Property="Cursor" Value="Hand"/>
                  <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBoxItem">
                    <Border Name="row" Background="Transparent" CornerRadius="4" Padding="10,7">
                      <ContentPresenter/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsSelected" Value="True">
                        <Setter TargetName="row" Property="Background" Value="{DynamicResource Mania.Selected}"/>
                        <Setter Property="Foreground" Value="{DynamicResource Mania.Accent}"/>
                      </Trigger>
                      <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="row" Property="Background" Value="{DynamicResource Mania.Soft}"/></Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate></Setter.Value></Setter>
                </Style>
                """)
        };
        return combo;
    }

    Button? packButton, packConfirm;
    ComboBox? packSelector;
    bool CanDownload(Chart map) => map.Set > 0 && !vm.Index.InLazer(map);
    internal Chart DownloadTarget(Job job) => job.Modes().FirstOrDefault(CanDownload) ?? job.Map;
    bool CanDownload(Job j) => (j.State is "待获取" or "失败" ||
        j.Sayo && j.State == "排队中" || j.State == "已暂停" && j.ImportFile == "") && j.Modes().Any(CanDownload);

    void DownloadPending()
    {
        var eligible = vm.Jobs.Where(CanDownload).ToArray();
        var maps = eligible.Where(j => j.State != "已暂停")
            .Select(DownloadTarget).DistinctBy(c => c.Set).ToArray();
        var paused = eligible.Where(j => j.State == "已暂停")
            .Select(DownloadTarget).DistinctBy(c => c.Set).ToArray();
        if (maps.Length + paused.Length == 0) { Say("没有待下载的谱包，请先在搜索页选谱"); return; }
        OpenPackDialog(maps, true, paused: paused);
    }

    void OpenPackDialog(Chart[] maps, bool pending = false, PackPlan? previous = null, Chart[]? paused = null)
    {
        paused ??= [];
        var groups = maps.Where(c => c.Set > 0).DistinctBy(c => c.Set).ToArray();
        if (groups.Length + paused.Length == 0) { Say("请先选择带有谱面组 ID 的谱面"); return; }
        var settings = vm.Config;
        var last = previous ?? settings.LastPack ?? new PackPlan("sayobot", settings.Destination,
            settings.AutoImport, true, true, settings.ImportAfterDownloads);
        var dialog = Modal(this, "下载谱面", 598, 498);
        dialog.WindowStyle = WindowStyle.None;
        dialog.ResizeMode = ResizeMode.NoResize;
        var title = groups.Length == 1 && paused.Length == 0 ? groups[0].Title : pending ? "队列中待下载的谱面" : "已选谱面";
        var subtitle = T("", 14, Muted);
        var header = Dock(Col(T("下载谱面", 21, Light, true), subtitle.Space(0, 6)),
            Flat("", dialog.Close, "\uE711").Tip("关闭"),
            Box(I("\uE896", 22, Aqua), "#223C46", 13, 10).Space(0, 0, 16));
        header.MouseLeftButtonDown += (_, e) => { if (!e.Handled) dialog.DragMove(); };
        var provider = PackChoice(PackPlan.Names.Values.ToArray(), PackPlan.Names.GetValueOrDefault(last.Provider, "小夜 Sayobot"));
        var after = PackChoice(["仅保存谱包", "下载并导入 lazer"], last.Import ? "下载并导入 lazer" : "仅保存谱包");
        Border Field(string icon, string label, ComboBox control)
        {
            System.Windows.Automation.AutomationProperties.SetName(control, label);
            return Box(Col(Row(I(icon, 16, Aqua), T(label, 14, Light, true).Space(8)), control.Space(0, 11)), "#252630", 14, 10);
        }
        var pair = new UniformGrid { Rows = 1, Columns = 2 };
        pair.Children.Add(Field("\uE968", "首选下载源", provider).Space(0, 0, 5));
        pair.Children.Add(Field("\uE7FC", "下载后", after).Space(5));
        string saveRoot = last.Browser || last.Folder == "" ? settings.Destination : last.Folder;
        string inbox = settings.Inbox == "" ? BrowserDownloads() : settings.Inbox;
        var folder = Edit();
        folder.TextChanged += (_, _) => folder.ToolTip = folder.Text;
        folder.FontSize = 12;
        var caption = T("保存目录", 13, Light, true);
        var browse = Btn("选择目录", () =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = caption.Text };
            if (Directory.Exists(folder.Text)) picker.InitialDirectory = folder.Text;
            if (picker.ShowDialog(dialog) == true) folder.Text = picker.FolderName;
        }, Soft, Light, "\uE8B7");
        var path = Box(Dock(folder, browse.Space(9), caption.Space(0, 0, 12)), "#252630", 14, 10);
        var fallback = new CheckBox { Content = T("失败时自动换源", 13), IsChecked = last.Fallback, VerticalContentAlignment = VerticalAlignment.Center };
        var video = new CheckBox { Content = T("包含视频", 13), IsChecked = last.Video, VerticalContentAlignment = VerticalAlignment.Center };
        var mirrorOptions = Row(fallback, video.Space(26)).Space(0, 0, 26);
        var waitForAll = new CheckBox { Content = T("全部下载完成后再导入", 13), IsChecked = last.ImportAfterDownloads,
            VerticalContentAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(waitForAll, "全部下载完成后再导入");
        var options = Row(mirrorOptions, waitForAll);
        var resume = new CheckBox { Content = T($"同时恢复已暂停的 {paused.Length:N0} 组"), IsChecked = false,
            Visibility = paused.Length > 0 ? Visibility.Visible : Visibility.Collapsed, VerticalContentAlignment = VerticalAlignment.Center };
        var hint = Para("");
        var error = T("", 12, Pink);
        var confirm = Btn("确认下载", Confirm, Aqua, "#112C35", "\uE896", 42);
        confirm.MinWidth = 135;
        confirm.IsDefault = true;
        void UpdateCount()
        {
            int count = groups.Length + (resume.IsChecked == true ? paused.Length : 0);
            subtitle.Text = count == 0 ? "所有任务均已暂停，勾选下方恢复选项后可换源" : $"{title}  ·  {count:N0} 个谱面集";
            subtitle.ToolTip = subtitle.Text;
            confirm.IsEnabled = count > 0;
        }
        resume.Click += (_, _) => UpdateCount();
        UpdateCount();
        var footer = Dock(error, Row(Flat("取消", dialog.Close), confirm.Space(12)));
        string Source() => PackPlan.Names.Single(p => p.Value == (string)provider.SelectedItem).Key;
        bool browser = last.Browser;
        void UpdateImport()
        {
            bool import = after.SelectedIndex == 1;
            waitForAll.Visibility = import ? Visibility.Visible : Visibility.Collapsed;
            options.Visibility = browser && !import ? Visibility.Collapsed : Visibility.Visible;
            hint.Text = browser ? "打开首个谱面集的官网页面。请在浏览器下载到接收目录，其余任务可在队列中逐个点「官网」。" :
                "仅下载你有权获取的谱包。按谱面集去重，校验所选难度。Hinai 仅在手动选择时使用。";
            if (import)
            {
                hint.Text += "\n" + (waitForAll.IsChecked == true
                    ? browser ? "收到本批全部谱包后，再一起导入 lazer。" : "队列下载结束后，再将校验通过的谱包一起导入 lazer。"
                    : browser ? "收到谱包后立即导入 lazer。" : $"每下载满 {Lazer.BatchSize} 组就导入 lazer，剩余谱包在下载结束时导入。");
                hint.Text += browser || !settings.DeleteImportedPacks ? "导入后保留原谱包。" :
                    "\n确认导入后自动删除新下载的 .osz，可在「软件设置 → 常规」关闭。";
            }
            error.Text = "";
        }
        void UpdateSource()
        {
            if (folder.Text != "")
            {
                if (browser) inbox = folder.Text; else saveRoot = folder.Text;
            }
            browser = Source() == "browser";
            folder.Text = browser ? inbox : saveRoot;
            caption.Text = browser ? "接收目录" : "保存目录";
            mirrorOptions.Visibility = browser ? Visibility.Collapsed : Visibility.Visible;
            UpdateImport();
            confirm.Content = Row(I(browser ? "\uE8A7" : "\uE896", 16, "#112C35"),
                T(browser ? "打开官网" : "确认下载", 14, "#112C35", true).Space(8));
        }
        provider.SelectionChanged += (_, _) => UpdateSource();
        after.SelectionChanged += (_, _) => UpdateImport();
        waitForAll.Checked += (_, _) => UpdateImport();
        waitForAll.Unchecked += (_, _) => UpdateImport();
        UpdateSource();
        void Confirm()
        {
            try
            {
                var plan = new PackPlan(Source(), folder.Text.Trim(), after.SelectedIndex == 1,
                    fallback.IsChecked == true, video.IsChecked == true, waitForAll.IsChecked == true);
                if (plan.Import && !File.Exists(vm.Config.Game)) throw new IOException("请先在软件设置中选择 lazer 程序");
                var chosen = resume.IsChecked == true ? maps.Concat(paused).ToArray() : maps;
                vm.Enqueue(chosen, plan);
                dialog.Close();
                taskPage = 0;
                Navigate(1);
                if (plan.Browser)
                {
                    var ids = chosen.Select(c => c.Set).ToHashSet();
                    var next = vm.Jobs.FirstOrDefault(j => j.Pack == plan && j.State == "待获取" && ids.Contains(j.Map.Set));
                    if (next != null) ShowOfficial(DownloadTarget(next), false);
                    _ = vm.CheckArrivals();
                }
            }
            catch (Exception e) { error.Text = e.Message; error.ToolTip = e.Message; }
        }
        var fields = Col(pair, path.Space(0, 13), options.Space(3, 19), resume.Space(3, 12), hint.Space(0, 13));
        var main = Frame(Scroll(fields.Space(24, 19, 24, 10)),
            Box(header, "#20242E", 24, 0), Col(Rule(), footer.Space(24, 16, 24, 19)));
        dialog.Content = new Border { Child = main, BorderBrush = B("#414650"), BorderThickness = new Thickness(1) };
        packSelector = provider;
        packConfirm = confirm;
        try { dialog.ShowDialog(); }
        finally { packSelector = null; packConfirm = null; }
    }
}
