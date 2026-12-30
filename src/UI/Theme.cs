using System.Windows.Interop;
using System.Windows.Data;
using System.Windows.Media.Animation;

namespace Mania;

public static partial class Ui
{
    // The UI has a single dispatcher. Existing controls keep these shared brushes,
    // so previewing a theme never has to reload a page, search or replay.
    static readonly Dictionary<string, SolidColorBrush> colors = [];
    static Appearance appearance = new();
    static Color accent = Parse(Pink);
    internal static bool MotionEnabled => !appearance.ReduceMotion && SystemParameters.ClientAreaAnimation;

    static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    internal static bool IsRgb(string? hex) => hex is { Length: 7 } && hex[0] == '#' && hex[1..].All(Uri.IsHexDigit);

    static Color Mix(Color a, Color b, double weight)
    {
        byte Channel(byte x, byte y) => (byte)Math.Round(x * (1 - weight) + y * weight);
        return Color.FromRgb(Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B));
    }

    // The same accent serves as text and as the background of primary buttons.
    // Adjust extreme custom colors toward the readable end of the current mode.
    static Color ReadableAccent(string hex, bool light)
    {
        var chosen = Parse(IsRgb(hex) ? hex : Pink);
        Color adjusted = chosen;
        for (int i = 1; i <= 20; i++)
        {
            double luminance = .2126 * adjusted.ScR + .7152 * adjusted.ScG + .0722 * adjusted.ScB;
            if (light ? luminance <= .12 : luminance >= .36) break;
            adjusted = Mix(chosen, light ? Colors.Black : Colors.White, i / 20d);
        }
        return adjusted;
    }

    static Color Resolve(string key)
    {
        bool light = appearance.LightMode;
        string rgb = key.Length == 9 && key[0] == '#' ? "#" + key[3..] : key;
        Color value;
        if (rgb == Pink) value = accent;
        else if (rgb is "#462B40" or "#512C43" or "#48293E" or "#43263A" or "#432A3D" or "#54293E" or "#583341")
            value = Mix(Parse(light ? "#FFFFFF" : Bg), accent, light ? .105 : .135);
        else if (!light) value = Parse(rgb switch
        {
            "#311225" => "#241317", "#302F3E" => "#252834", "#363342" => Soft,
            "#817993" => "#697184", "#413E50" => Line,
            _ => rgb
        });
        else value = Parse(rgb switch
        {
            Bg => "#F6F7FA", Side => "#ECEEF3", Panel => "#FFFFFF", Input => "#FBFCFF",
            Line => "#D4D8E3", Soft => "#E6E9F0", Light => "#202431", Muted => "#565E71",
            "#311225" or "#112C35" => "#FFFFFF",
            Green or "#97F1BB" => "#126449", Gold or "#F6EA83" or "#FFAF70" => "#835100",
            Blue or "#64B6FF" => "#2358A2", "#69E4F5" or "#6EEAFF" => "#006679",
            "#FF91A6" or "#FF789C" => "#A8224C", "#C5A4FF" or "#D9A2FF" => "#683CAD",
            "#BFC3E3" or "#A7AAFF" => "#524E89",
            "#252630" or "#13121C" => "#FFFFFF", "#20242E" or "#302D3D" or "#363342" => "#EEEBF6",
            "#223C46" or "#224049" => "#D8F1F5", "#302F3E" => "#EDEAF3",
            "#414650" or "#413E50" or "#433F51" or "#494355" or "#595568" => "#C6C1D2",
            "#817993" or "#99889B" => "#625C70",
            _ => rgb
        });
        if (rgb != key) value.A = Convert.ToByte(key[1..3], 16);
        return value;
    }

    public static SolidColorBrush B(string hex)
    {
        if (!colors.TryGetValue(hex, out var brush))
            colors[hex] = brush = new SolidColorBrush(Resolve(hex));
        return brush;
    }

    internal static LinearGradientBrush Gradient(string from, string to, int angle)
    {
        var brush = new LinearGradientBrush(Colors.Transparent, Colors.Transparent, angle);
        BindingOperations.SetBinding(brush.GradientStops[0], GradientStop.ColorProperty, ColorBinding(from));
        BindingOperations.SetBinding(brush.GradientStops[1], GradientStop.ColorProperty, ColorBinding(to));
        return brush;
    }

    static Binding ColorBinding(string key) => new(nameof(SolidColorBrush.Color)) { Source = B(key), Mode = BindingMode.OneWay };

    internal static void ApplyAppearance(Window window, Appearance next)
    {
        if (appearance == next) return;
        appearance = next;
        accent = ReadableAccent(next.Accent, next.LightMode);
        foreach (var (key, brush) in colors) brush.Color = Resolve(key);
        UpdateTitleBar(window);
    }

    static void UpdateTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        int dark = appearance.LightMode ? 0 : 1;
        if (handle != IntPtr.Zero) DwmSetWindowAttribute(handle, 20, ref dark, 4);
    }

    internal static readonly Lazy<ResourceDictionary> PopupStyles = new(() => new ResourceDictionary
    {
        Source = new Uri("/ManiaDownloader;component/UI/PopupStyles.xaml", UriKind.Relative)
    });

    static void AddThemeResources(Window window)
    {
        window.Resources.MergedDictionaries.Add(PopupStyles.Value);
        // WPF may freeze brushes stored directly in a resource dictionary.
        // Use a bound brush in templates and keep the shared palette outside it.
        void Add(string name, string color)
        {
            var brush = new SolidColorBrush();
            BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, ColorBinding(color));
            window.Resources["Mania." + name] = brush;
        }
        Add("Background", Bg);
        Add("Side", Side);
        Add("Panel", Panel);
        Add("Input", Input);
        Add("Soft", Soft);
        Add("Line", Line);
        Add("Text", Light);
        Add("Muted", Muted);
        Add("Accent", Pink);
        Add("Selected", "#462B40");
        Add("OnAccent", "#311225");
        Add("Hover", "#12" + Light[1..]);
        Add("Track", "#817993");
    }

    internal static void FadeIn(UIElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, MotionEnabled
            ? new DoubleAnimation(.55, 1, TimeSpan.FromMilliseconds(155)) { FillBehavior = FillBehavior.Stop }
            : null);
    }
}
