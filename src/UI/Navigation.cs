using System.Windows.Automation;
using System.Windows.Media.Animation;

namespace Mania;

public partial class MainView
{
    const double NarrowSidebar = 68, WideSidebar = 195;
    bool sidebarCollapsed, moreExpanded;

    static StackPanel Brand() => Brand(out _);

    static StackPanel Brand(out StackPanel wordmark)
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
        wordmark = Col(name, suffix.Space(1, -3)).Space(9);
        var brand = Row(logo, wordmark);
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

    static TextBlock SidebarIcon(string icon, double size, string color)
    {
        var glyph = I(icon, size, color);
        glyph.Width = 20;
        glyph.TextAlignment = TextAlignment.Center;
        return glyph;
    }

    Button SidebarToggle()
    {
        var button = new Button
        {
            Name = "SidebarToggle", Width = 34, Height = 34, Cursor = Cursors.Hand,
            Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        button.Content = new Border
        {
            Width = 18, Height = 16, CornerRadius = new CornerRadius(3),
            BorderBrush = B(Light), BorderThickness = new Thickness(1.5),
            Child = new Border { Background = B(Light), Width = 1.5, HorizontalAlignment = HorizontalAlignment.Left }.Space(4)
        };
        void Describe()
        {
            string action = sidebarCollapsed ? "展开侧栏" : "收起侧栏";
            button.ToolTip = action;
            AutomationProperties.SetName(button, action);
        }
        button.Click += (_, _) =>
        {
            sidebarCollapsed = !sidebarCollapsed;
            Describe();
            // Start from the displayed width, even if the last transition is still running.
            double from = nav.Width, to = sidebarCollapsed ? NarrowSidebar : WideSidebar;
            nav.Width = to;
            nav.BeginAnimation(WidthProperty, MotionEnabled ? new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            } : null);
            try { vm.Store.Save("sidebar-collapsed", sidebarCollapsed); }
            catch (Exception ex) { Say("未能保存侧栏状态：" + ex.Message); }
        };
        Describe();
        return button;
    }

    Grid SidebarStatus(bool game, List<UIElement> captions, out FrameworkElement compact)
    {
        Detach(scanLabel);
        scanLabel.Text = vm.ScanStatus;
        scanLabel.ToolTip = vm.ScanStatus;
        scanLabel.TextWrapping = TextWrapping.NoWrap;
        string message = game ? "osu! lazer 已检测" : "未检测到 lazer";
        string color = game ? Green : Gold;
        var status = Col(Row(T("●", 9, color), T(message, 12, Muted).Space(7)), scanLabel.Space(0, 5)).Space(24, 0, 14);
        captions.Add(status);
        var scanTip = new TextBlock();
        scanTip.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text") { Source = scanLabel });
        compact = new Grid
        {
            Width = 34, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent,
            ToolTip = Col(new TextBlock { Text = message }, scanTip),
            Children = { I("\uE7FC", 18).Space(8), T("●", 10, color).Space(26, 0, 0, 14) }
        }.Space(17);
        return new Grid { Children = { status, compact } };
    }

    void Navigation(string[]? hidden = null, string[]? primaryKeys = null, bool revealPage = false)
    {
        hidden ??= vm.Config.HiddenSidebar;
        primaryKeys ??= vm.Config.PrimarySidebar;
        nav.Content = null;
        var brand = new Viewbox { Child = Brand(out var wordmark), Width = 116, HorizontalAlignment = HorizontalAlignment.Left };
        var header = new Grid { Children = { brand.Space(18), SidebarToggle().Space(0, 0, 17) } };
        var links = Col();
        var extra = Col();
        var menu = Scroll(links);
        var primary = new List<Button>();
        var captions = new List<UIElement>();
        Button? selected = null;
        bool selectedInMore = false;
        Detach(queueLabel);
        int pending = vm.Jobs.Count(j => !j.Finished);
        queueLabel.Text = pending > 0 ? pending.ToString() : "";

        // The 11px outer margin, 13px inset and 20px icon keep every center at x = 34.
        Button Link(string label, string icon, Action click, bool accent = false, bool secondary = false,
            UIElement? suffix = null)
        {
            string color = accent ? "#311225" : secondary ? Muted : Light;
            var button = Btn("", click, accent ? Pink : "Transparent", color, h: secondary ? 37 : 46);
            button.Padding = M(13);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.ClipToBounds = true;
            var caption = Row(T(label, secondary ? 13 : 14, color, !secondary || accent)).Space(12);
            if (suffix != null) caption.Children.Add(suffix);
            captions.Add(caption);
            button.Content = Row(SidebarIcon(icon, secondary ? 16 : 18, color), caption);
            AutomationProperties.SetName(button, label);
            button.ToolTip = label;
            return button.Space(11, 0, 11);
        }

        Button PageButton(int page, string icon, bool secondary)
        {
            var link = Link(titles[page], icon, () =>
            {
                Navigate(page);
                ShowGuide(automatic: true);
            }, tab == page, secondary, page == 1 ? queueLabel.Space(10) : null);
            if (page == tab)
            {
                link.Template = activeLink.Value;
                selected = link;
            }
            return link;
        }
        queueLabel.Foreground = B(tab == 1 ? "#311225" : Pink);
        foreach (var (page, key, icon) in sidebarItems)
        {
            if (page == 6 || page != SearchPage && hidden.Contains(key)) continue;
            bool secondary = page != SearchPage && !primaryKeys.Contains(key);
            var button = PageButton(page, icon, secondary);
            if (secondary)
            {
                extra.Children.Add(button.Space(11, 1, 11, 1));
                if (tab == page) selectedInMore = true;
            }
            else primary.Add(button);
        }
        if (revealPage && selectedInMore) moreExpanded = true;

        var game = Lazer.IsExecutable(vm.Config.Game);
        var launch = Link("启动游戏", "\uE768", LaunchGame, accent: true).Tip(game ? "打开 osu! lazer" : "选择 osu! lazer 的 osu!.exe");
        launch.Height = 38;
        launch.Visibility = hidden.Contains("launch") ? Visibility.Collapsed : Visibility.Visible;
        var status = SidebarStatus(game, captions, out var compactStatus);
        Detach(miniMusic);
        UpdateMiniMusic();
        var help = Link("页面引导", "\uE897", () => ShowGuide(), secondary: true).Tip("查看当前页面的使用方法 (F1)");
        var settings = PageButton(6, sidebarItems.Single(i => i.Page == 6).Icon, true);
        var updates = UpdateShortcut(out var updateDetails);
        var bottom = Col(help, settings, miniMusic, launch.Space(11, 10, 11, 10), status,
            Rule().Space(16, 12, 16), updates.Space(11, 2, 11, 10));
        var layout = Frame(menu, Col(header, Rule().Space(16, 0, 16, 12)), bottom);
        layout.ClipToBounds = true;
        var arrow = I("", 11, Muted).Space(18);
        Button? more = null;
        if (extra.Children.Count > 0)
        {
            more = Link("更多功能", "\uECA5", () => { moreExpanded = !moreExpanded; Expand(); }, suffix: arrow);
            more.Name = "MoreNavigation";
            primary.Add(more);
        }
        foreach (var button in primary) links.Children.Add(button.Space(11, 0, 11, 4));
        extra.Name = "SecondaryNavigation";
        links.Children.Add(extra);

        void SizeNavigation()
        {
            bool compact = layout.ActualHeight < 740;
            bool expanded = more != null && moreExpanded;
            header.Height = compact || expanded ? 66 : 86;
            help.Height = settings.Height = compact ? 32 : 37;
            int extras = expanded ? extra.Children.Count : 0;
            // Keep a small buffer for rounding at fractional display scales.
            double available = menu.ActualHeight - 4 - extras * 31;
            double row = Math.Floor(available / primary.Count) - 4;
            double max = expanded ? (compact ? 34 : 39) : (compact ? 40 : 46);
            foreach (var link in primary) link.Height = Math.Clamp(row, compact ? 30 : 32, max);
            if (expanded)
            {
                double remaining = menu.ActualHeight - 4 - primary.Sum(b => b.Height + b.Margin.Bottom);
                double height = Math.Floor(remaining / extras) - 2;
                foreach (Button link in extra.Children) link.Height = Math.Clamp(height, 29, 33);
            }
        }
        void Expand()
        {
            extra.Visibility = moreExpanded && more != null ? Visibility.Visible : Visibility.Collapsed;
            if (more != null)
            {
                bool current = !moreExpanded && selectedInMore;
                arrow.Text = moreExpanded ? "\uE70E" : "\uE70D";
                arrow.Foreground = B(current ? Pink : Muted);
                more.ToolTip = (moreExpanded ? "收起" : "展开") + "更多功能" + (current ? $" · {titles[tab]}" : "");
                more.Background = B(current ? "#512C43" : "Transparent");
            }
            SizeNavigation();
        }
        layout.SizeChanged += (_, e) =>
        {
            // Derive the fade from the moving edge so reversing mid-flight never jumps.
            if (e.WidthChanged)
            {
                double Fade(double start, double end) => Math.Clamp((e.NewSize.Width - start) / (end - start), 0, 1);
                // Reveal the mark as the button leaves it, then the text once it fits beside the button.
                brand.Opacity = Fade(94, 146);
                wordmark.Opacity = Fade(178, WideSidebar);
                double opacity = Fade(122, 184);
                foreach (var caption in captions) caption.Opacity = opacity;
                arrow.Opacity = queueLabel.Opacity = updateDetails.Opacity = Fade(155, WideSidebar);
                compactStatus.Opacity = 1 - Fade(NarrowSidebar, 108);
                compactStatus.IsHitTestVisible = compactStatus.Opacity > 0;
            }
            if (e.HeightChanged) SizeNavigation();
        };
        menu.SizeChanged += (_, e) => { if (e.HeightChanged) SizeNavigation(); };
        Expand();
        if (selected != null && selected != settings)
            selected.Loaded += (_, _) => selected.BringIntoView();
        nav.Content = layout;
    }
}
