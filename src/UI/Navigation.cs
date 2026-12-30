using System.Windows.Automation;

namespace Mania;

public partial class MainView
{
    bool sidebarExpanded;

    static bool PrimaryPage(int page) => page is SearchPage or FilterPage or 1 or 3;

    static StackPanel Brand()
    {
        var logo = Row();
        foreach (int height in new[] { 19, 31, 24, 36, 22 })
        {
            var bar = Box(null, Pink, 0, 2);
            bar.Height = height;
            bar.Width = 4;
            logo.Children.Add(bar.Space(0, 0, 3));
        }
        var name = T("MANIA", 26, Light, true);
        name.FontFamily = new FontFamily("Arial Black, Segoe UI Black");
        name.FontWeight = FontWeights.Black;
        var suffix = T("DOWNLOADER", 10, Pink, true);
        suffix.FontFamily = name.FontFamily;
        var brand = Row(logo, Col(name, suffix.Space(1, -3)).Space(9));
        brand.RenderTransform = new SkewTransform(-9, 0);
        brand.RenderTransformOrigin = new Point(.5, .5);
        brand.HorizontalAlignment = HorizontalAlignment.Center;
        return brand;
    }

    // Shape just the background. The label and hit target stay upright and rectangular.
    static readonly Lazy<ControlTemplate> activeLink = new(() =>
        (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Grid Background="Transparent">
            <Path x:Name="face" Data="M9,0 L156,0 147,46 0,46 Z" Stretch="Fill" Fill="{TemplateBinding Background}"/>
            <ContentPresenter Margin="{TemplateBinding Padding}" HorizontalAlignment="Left" VerticalAlignment="Center"/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="face" Property="Opacity" Value="0.92"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="face" Property="Opacity" Value="0.8"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """));

    static Button SidebarLink(string label, string icon, Action click, bool active = false, bool secondary = false)
    {
        string color = active ? "#311225" : secondary ? Muted : Light;
        var button = Btn("", click, active ? Pink : "Transparent", color, h: secondary ? 37 : 46);
        button.Padding = M(16, 0, 7);
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Content = Row(I(icon, secondary ? 16 : 18, color), T(label, secondary ? 13 : 14, color, !secondary || active).Space(13));
        if (active) button.Template = activeLink.Value;
        AutomationProperties.SetName(button, label);
        return button;
    }

    void Navigation(string[]? hidden = null)
    {
        hidden ??= vm.Config.HiddenSidebar;
        nav.Content = null;
        var brand = Brand();
        var links = Col();
        var extra = Col();
        var menu = Scroll(links);
        var primary = new List<Button>();
        Button? selected = null;
        Detach(queueLabel);
        int pending = vm.Jobs.Count(j => !j.Finished);
        queueLabel.Text = pending > 0 ? pending.ToString() : "";

        Button PageButton(int page, bool secondary)
        {
            var item = sidebarItems.Single(i => i.Page == page);
            var link = SidebarLink(titles[page], item.Icon, () =>
            {
                Navigate(page);
                ShowGuide(automatic: true);
            }, tab == page, secondary);
            if (page == tab) selected = link;
            if (page == 1)
            {
                queueLabel.Foreground = B(tab == 1 ? "#311225" : Pink);
                ((StackPanel)link.Content).Children.Add(queueLabel.Space(10));
            }
            return link;
        }
        bool Available(int page) => page == SearchPage || !hidden.Contains(sidebarItems.Single(i => i.Page == page).Key);
        foreach (int page in new[] { SearchPage, FilterPage, 1, 3 }.Where(Available))
        {
            var button = PageButton(page, false);
            primary.Add(button);
            links.Children.Add(button.Space(19, 0, 19, 5));
        }
        foreach (var item in sidebarItems.Where(i => !PrimaryPage(i.Page) && i.Page != 6 && Available(i.Page)))
            extra.Children.Add(PageButton(item.Page, true).Space(19, 1, 19, 1));

        Detach(scanLabel);
        scanLabel.Text = vm.ScanStatus;
        scanLabel.ToolTip = vm.ScanStatus;
        scanLabel.TextWrapping = TextWrapping.NoWrap;
        var game = Lazer.IsExecutable(vm.Config.Game);
        var launch = Hot("启动游戏", LaunchGame, "\uE768").Tip(game ? "打开 osu! lazer" : "选择 osu! lazer 的 osu!.exe");
        launch.Height = 38;
        launch.Visibility = hidden.Contains("launch") ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(launch, "启动游戏");
        var status = Row(T("●", 9, game ? Green : Gold), T(game ? "osu! lazer 已检测" : "未检测到 lazer", 12, Muted).Space(7));
        Detach(miniMusic);
        UpdateMiniMusic();
        var help = SidebarLink("页面引导", "\uE897", () => ShowGuide(), secondary: true).Tip("查看当前页面的使用方法 (F1)");
        var settings = PageButton(6, true);
        var bottom = Col(help.Space(19, 0, 19), settings.Space(19, 0, 19),
            miniMusic, launch.Space(19, 10, 19, 10), status.Space(24), scanLabel.Space(24, 5, 14),
            Rule().Space(20, 12, 20), UpdateShortcut().Space(14, 2, 14, 10));
        var layout = Frame(menu, brand, bottom);
        var arrow = I("", 11, Muted);
        if (extra.Children.Count > 0)
        {
            var more = SidebarLink("更多功能", "\uECA5", () => Expand(!sidebarExpanded));
            more.Name = "MoreNavigation";
            ((StackPanel)more.Content).Children.Add(arrow.Space(18));
            primary.Add(more);
            links.Children.Add(more.Space(19, 0, 19, 4));
            extra.Name = "SecondaryNavigation";
            links.Children.Add(extra);
        }

        void SizeNavigation()
        {
            bool compact = layout.ActualHeight < 740;
            brand.Margin = compact || sidebarExpanded ? M(0, 16, 0, 18) : M(0, 29, 0, 43);
            foreach (var link in primary)
                link.Height = sidebarExpanded ? (compact ? 34 : 39) : (compact ? 40 : 46);
            foreach (Button link in extra.Children) link.Height = compact ? 29 : 33;
            help.Height = settings.Height = compact ? 32 : 37;
        }
        void Expand(bool expanded)
        {
            sidebarExpanded = expanded;
            extra.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            arrow.Text = expanded ? "\uE70E" : "\uE70D";
            arrow.Foreground = B(!expanded && !PrimaryPage(tab) && tab != 6 ? Pink : Muted);
            SizeNavigation();
        }
        layout.SizeChanged += (_, _) => SizeNavigation();
        Expand(sidebarExpanded && extra.Children.Count > 0);
        if (selected != null && !PrimaryPage(tab))
            selected.Loaded += (_, _) => selected.BringIntoView();
        nav.Content = layout;
    }
}
