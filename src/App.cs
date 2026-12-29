global using System.Windows;
global using System.Windows.Controls;
global using System.Windows.Media;
global using System.Windows.Input;
global using System.Windows.Threading;
global using System.Windows.Media.Imaging;
global using System.Runtime.InteropServices;
global using static Mania.Ui;
using System.Reflection;
using System.Windows.Interop;
using System.Windows.Controls.Primitives;
namespace Mania;

class App : Application
{
    internal static string ProductVersion { get; } = typeof(App).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    internal static string UserAgent => $"ManiaDownloader/{ProductVersion}";

    internal static bool EndingSession { get; private set; }
    internal static bool SayoCheck { get; private set; }
    internal static bool FourCheck { get; private set; }
    internal static bool PackCheck { get; private set; }
    const string RestoreEvent = @"Local\ManiaDownloader-restore";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [STAThread]
    public static void Main(string[] args)
    {
        // The local shortcuts launch a build script. Use their identity for the WPF window too.
        if (args is ["--local"])
            SetCurrentProcessExplicitAppUserModelID("Mania.Downloader.Local");
        if (!PendingUpdate.Handoff(args, out var previousExe)) return;
        SayoCheck = args.Length == 2 && args[0] is "--ui-test-sayo" or "--ui-test-official" or "--ui-test-auto";
        PackCheck = args.Length == 2 && args[0] == "--ui-test-packs";
        bool playerCheck = args.Length == 2 && args[0] == "--ui-test-player";
        FourCheck = args.Length == 2 && args[0] == "--ui-test-four";
        bool trackerCheck = FourCheck || playerCheck || args.Length == 2 && args[0] == "--ui-test-tracker";
        string? preview = args.Length == 2 && (PackCheck || SayoCheck || trackerCheck || args[0] == "--ui-test") ? Path.GetFullPath(args[1]) : null;
        var dir = preview ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManiaDownloader");
        using var mutex = new Mutex(true, "Local\\ManiaDownloader-" + (preview == null ? "main" : "test"), out var ok);
        if (!ok)
        {
            if (preview == null && EventWaitHandle.TryOpenExisting(RestoreEvent, out var running))
            {
                using (running) running.Set();
                return;
            }
            MessageBox.Show("Mania Downloader 已在运行。可双击系统托盘图标恢复窗口，或右键选择「退出软件」后再打开新版。", "Mania Downloader");
            return;
        }
        using var restore = preview == null ? new EventWaitHandle(false, EventResetMode.AutoReset, RestoreEvent) : null;
        var app = new App();
        app.SessionEnding += (_, _) => EndingSession = true;
        try
        {
            if ((trackerCheck || SayoCheck || PackCheck) && File.Exists(Path.Combine(dir,"mania.sqlite")))
                throw new InvalidOperationException("请为 UI 测试指定全新的临时目录");
            var session = new Session(new Store(dir), preview == null ? null : _ => throw new InvalidOperationException("窗口测试禁止启动游戏"));
            if (trackerCheck)
            {
                var profile = new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManiaDownloader"), readOnly: true);
                var settings = profile.LoadSettings();
                session.Config = new Settings { Secret = settings.Secret, Source = playerCheck ? "本地谱库" : "Mania Tracker",
                    Covers = !playerCheck && !FourCheck && settings.Covers, AutoScan = false, Game = settings.Game,
                    DataFolder = playerCheck || FourCheck ? settings.DataFolder : Path.Combine(dir, "empty-game"), Destination = Path.Combine(dir,"empty-output") };
            }
            if (SayoCheck || PackCheck)
                session.Config = new Settings { Source = "本地谱库", AutoScan = false, Covers = false,
                    ChartSource = args[0] switch { "--ui-test-official" => ChartRoute.OfficialOnly,
                        "--ui-test-auto" => ChartRoute.OfficialFirst, _ => ChartRoute.SayoOnly },
                    DataFolder = Path.Combine(dir, "empty-game"), Destination = Path.Combine(dir, "isolated-output") };
            var window = new MainView(session, preview);
            if (restore != null) window.EnableTray(restore);
            if (previousExe != null)
                window.ContentRendered += (_, _) => PendingUpdate.Remove(previousExe);
            app.DispatcherUnhandledException += (s, e) =>
            {
                e.Handled = true;
                if (preview != null)
                {
                    File.WriteAllText(Path.Combine(dir, "error.log"), e.Exception.ToString());
                    app.Shutdown(1);
                }
                else
                    MessageBox.Show(e.Exception.Message, "操作未完成");
            };
            app.Run(window);
        }
        catch (Exception e)
        {
            if (preview != null)
                File.WriteAllText(Path.Combine(dir, "error.log"), e.ToString());
            else
                MessageBox.Show(e.Message, "Mania Downloader · 启动失败");
            Environment.ExitCode = 1;
        }
    }
}

public static partial class Ui
{
    public const string Bg = "#17161E", Side = "#201F29", Panel = "#24232F", Input = "#181821", Line = "#383745", Soft = "#333240", Pink = "#FF74AC", Light = "#F4F2F8", Muted = "#AAA8BC", Green = "#70DFBE", Gold = "#FFD58C", Blue = "#89BFFF";
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    public static void StyleWindow(Window w)
    {
        w.Background = B(Bg);
        w.Foreground = B(Light);
        w.FontFamily = new FontFamily("Microsoft YaHei UI");
        w.FontSize = 13;
        w.UseLayoutRounding = true;
        w.SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
        w.SourceInitialized += (_, _) => UpdateTitleBar(w);
        AddThemeResources(w);
        w.Resources.Add(typeof(Button), System.Windows.Markup.XamlReader.Parse("""
          <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
           <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
            <Border x:Name="surface" Background="{TemplateBinding Background}" CornerRadius="6">
             <Grid>
              <Border x:Name="hover" CornerRadius="6" Background="Transparent"/>
              <ContentPresenter Margin="{TemplateBinding Padding}" HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center" />
             </Grid>
            </Border>
            <ControlTemplate.Triggers>
             <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="hover" Property="Background" Value="{DynamicResource Mania.Hover}"/></Trigger>
             <Trigger Property="IsPressed" Value="True"><Setter TargetName="hover" Property="Background" Value="#20000000"/></Trigger>
             <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".42"/></Trigger>
            </ControlTemplate.Triggers>
           </ControlTemplate></Setter.Value></Setter>
          </Style>
          """));
        w.Resources.Add(SystemParameters.VerticalScrollBarWidthKey, 10d);
        w.Resources.Add(typeof(ScrollBar), System.Windows.Markup.XamlReader.Parse("""
          <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ScrollBar">
           <Setter Property="Width" Value="10"/>
           <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
             <Track x:Name="PART_Track" Orientation="Vertical" IsDirectionReversed="True">
              <Track.DecreaseRepeatButton><RepeatButton Command="ScrollBar.PageUpCommand" Opacity="0"/></Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType="Thumb"><Border Background="#595669" CornerRadius="4" Margin="3,0,0,0"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
              <Track.IncreaseRepeatButton><RepeatButton Command="ScrollBar.PageDownCommand" Opacity="0"/></Track.IncreaseRepeatButton>
             </Track>
           </ControlTemplate></Setter.Value></Setter>
          </Style>
          """));
    }
    public static Thickness M(double x = 0, double y = 0, double r = 0, double b = 0) => new(x, y, r, b);
    public static T Space<T>(this T el, double x = 0, double y = 0, double r = 0, double b = 0) where T : FrameworkElement
    {
        el.Margin = M(x, y, r, b);
        return el;
    }
    public static T Tip<T>(this T el, string text) where T : FrameworkElement
    {
        el.ToolTip = text;
        return el;
    }
    public static StackPanel Row(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var e in items)
            p.Children.Add(e);
        return p;
    }
    public static StackPanel Col(params UIElement[] items)
    {
        var p = new StackPanel();
        foreach (var e in items)
            p.Children.Add(e);
        return p;
    }
    public static DockPanel Dock(UIElement fill, UIElement? right = null, UIElement? left = null)
    {
        var p = new DockPanel();
        if (left != null)
        {
            DockPanel.SetDock(left, System.Windows.Controls.Dock.Left);
            p.Children.Add(left);
        }
        if (right != null)
        {
            DockPanel.SetDock(right, System.Windows.Controls.Dock.Right);
            p.Children.Add(right);
        }
        p.Children.Add(fill);
        return p;
    }
    public static DockPanel Frame(UIElement main, UIElement? top = null, UIElement? bottom = null)
    {
        var p = new DockPanel();
        if (top != null)
        {
            DockPanel.SetDock(top, System.Windows.Controls.Dock.Top);
            p.Children.Add(top);
        }
        if (bottom != null)
        {
            DockPanel.SetDock(bottom, System.Windows.Controls.Dock.Bottom);
            p.Children.Add(bottom);
        }
        p.Children.Add(main);
        return p;
    }
    public static Border Box(UIElement? child, string color = Panel, double pad = 0, double radius = 8) => new() { Child = child, Background = B(color), Padding = new Thickness(pad), CornerRadius = new CornerRadius(radius) };
    public static Border Rule() => new() { Height = 1, Background = B(Line) };
    public static TextBlock T(string text, double size = 13, string color = Light, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = B(color),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };
    public static TextBlock I(string icon, double size = 16, string color = Muted)
    {
        var t = T(icon, size, color);
        t.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        return t;
    }
    public static TextBlock Para(string text, string color = Muted)
    {
        var t = T(text, 13, color);
        t.TextWrapping = TextWrapping.Wrap;
        t.LineHeight = 23;
        return t;
    }
    public static Button Btn(string text, Action click, string bg = Soft, string fg = Light, string icon = "", double h = 32)
    {
        var b = new Button
        {
            Content = icon == "" ? T(text, 13, fg, true) : Row(I(icon, 15, fg), T(text, 13, fg, true).Space(text == "" ? 0 : 7)),
            Height = h,
            Background = B(bg),
            Padding = M(11, 3, 11, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand
        };
        b.Click += (_, _) => click();
        return b;
    }
    public static Button Hot(string text, Action a, string icon = "") => Btn(text, a, Pink, "#311225", icon, 36);
    public static Button Flat(string label, Action a, string icon = "") => Btn(label, a, "Transparent", Muted, icon);
    public static Button EnabledWhen(this Button button, bool enabled, string? reason = null)
    {
        button.IsEnabled = enabled;
        if (!enabled && reason != null) button.ToolTip = reason;
        ToolTipService.SetShowOnDisabled(button, true);
        return button;
    }
    public static Button Toggle(string label, bool selected, Action click, string icon = "") => Btn(label, click, selected ? "#512C43" : Soft, selected ? Pink : Muted, icon, 30);
    public static TextBox Edit(string text = "", double w = double.NaN)
    {
        return new()
        {
            Text = text,
            Width = w,
            MinHeight = 32,
            Background = B(Input),
            CaretBrush = B(Pink),
            Foreground = B(Light),
            BorderBrush = B(Line),
            BorderThickness = new Thickness(1),
            Padding = M(8, 4, 8, 4),
            VerticalContentAlignment = VerticalAlignment.Center,
            SelectionBrush = B(Pink),
            VerticalAlignment = VerticalAlignment.Center
        };
    }
    public static ScrollViewer Scroll(UIElement el) => new() { Content = el, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    public static string Tone(string tag) => tag switch
    {
        "Jack" or "Chordjack" or "Vibro" or "Speedjack" or "Minijack" => "#FF91A6",
        "LN" or "Release" or "Shield" or "Inverse" or "Anchor" => "#C5A4FF",
        "Stream" or "Speed" or "Jumpstream" => Blue,
        "Chordstream" or "Handstream" or "Bracket" => Green,
        "Technical" or "SV" or "Delay" => Gold,
        _ => "#BFC3E3"
    };
    public static Border Pill(string text, string tone)
    {
        var b = Box(T(text, 11, tone, true), "#1F" + tone[1..], 0, 4);
        b.Padding = M(7, 3, 7, 3);
        b.VerticalAlignment = VerticalAlignment.Center;
        return b.Space(0, 0, 5);
    }
    public static TextBlock Star(Chart c)
    {
        var t = T("★ " + c.StarText, 14, Light, true);
        string[] stops = ["#6EEAFF", "#64B6FF", "#97F1BB", "#F6EA83", "#FFAF70", "#FF789C", "#D9A2FF", "#A7AAFF"];
        int i = Math.Clamp((int)(c.Stars ?? 0) - 1, 0, stops.Length - 2);
        t.Foreground = Gradient(stops[i], stops[i + 1], 0);
        return t.Tip(c.Estimated ? "本地星数估算" : "来源星数");
    }
    public static Window Modal(Window owner, string title, double w = 580, double h = 550)
    {
        var dlg = new Window
        {
            Title = title,
            Owner = owner,
            Width = Math.Min(w, SystemParameters.WorkArea.Width),
            Height = Math.Min(h, SystemParameters.WorkArea.Height),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            MinWidth = 420,
            MinHeight = 280
        };
        dlg.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) dlg.Close(); };
        if (!owner.ShowInTaskbar)
        {
            dlg.Opacity = 0;
            dlg.ShowActivated = false;
        }
        StyleWindow(dlg);
        return dlg;
    }
    public static Button Choice(string value, IEnumerable<string> options, Action<string> changed)
    {
        var values = options.ToArray();
        Button b = null!;
        b = Btn(value, () =>
        {
            var popup = new ContextMenu { Background = B(Panel), Foreground = B(Light), PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, BorderBrush = B(Line) };
            foreach (var item in values)
            {
                var m = new MenuItem { Header = item, Foreground = B(Light), Background = B(Panel), Padding = M(10, 6, 10, 6) };
                m.Click += (_, _) => changed(item);
                popup.Items.Add(m);
            }
            popup.IsOpen = true;
        }, Soft, Light, "\uE70D");
        return b;
    }
}

