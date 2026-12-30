using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Shell;

namespace Mania;

public static partial class Ui
{
    sealed class DialogShade(UIElement target) : Adorner(target)
    {
        protected override void OnRender(DrawingContext context) =>
            context.DrawRectangle(B("#99050912"), null, new Rect(AdornedElement.RenderSize));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public System.Drawing.Point Origin, End, WorkOrigin, WorkEnd;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MinMaxInfo
    {
        public System.Drawing.Point Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack;
    }

    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd, int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    // Borderless windows otherwise maximize over the taskbar. Both APIs use monitor pixels.
    static nint FitWorkArea(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024, MONITOR_DEFAULTTONEAREST = 2;
        if (message != WM_GETMINMAXINFO) return 0;
        var screen = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref screen)) return 0;
        var bounds = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        bounds.MaxPosition = new(screen.WorkOrigin.X - screen.Origin.X, screen.WorkOrigin.Y - screen.Origin.Y);
        bounds.MaxSize = new(screen.WorkEnd.X - screen.WorkOrigin.X, screen.WorkEnd.Y - screen.WorkOrigin.Y);
        Marshal.StructureToPtr(bounds, lParam, false);
        // Let WPF apply MinWidth and MinHeight to the tracking limits.
        return 0;
    }

    // Short prompts fit their contents. Forms keep a resizable body between the header and actions.
    internal static Window Modal(Window? owner, string title, double w, double? h = null, bool resizable = true)
    {
        var area = SystemParameters.WorkArea;
        var dialog = new Window
        {
            Owner = owner,
            Title = title,
            WindowStartupLocation = owner == null || owner.WindowState == WindowState.Minimized
                ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            ShowInTaskbar = false,
            Width = Math.Min(w, area.Width),
            MinWidth = Math.Min(420, area.Width),
            SizeToContent = h.HasValue ? SizeToContent.Manual : SizeToContent.Height,
            ResizeMode = h.HasValue && resizable ? ResizeMode.CanResize : ResizeMode.NoResize
        };
        if (h.HasValue)
        {
            dialog.Height = Math.Min(h.Value, area.Height);
            dialog.MinHeight = Math.Min(280, area.Height);
        }
        if (owner is { ShowInTaskbar: false })
        {
            dialog.Opacity = 0;
            dialog.ShowActivated = false;
        }
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close();
        };
        StyleWindow(dialog);
        dialog.Resources[typeof(CheckBox)] = PopupStyles.Value["Mania.Check"];
        dialog.Background = Brushes.Transparent;
        return dialog;
    }

    internal static bool ShowModal(this Window dialog, FrameworkElement body, FrameworkElement? footer = null,
        FrameworkElement? tools = null)
    {
        bool compact = dialog.SizeToContent == SizeToContent.Height;
        var controls = Row();
        if (tools != null) controls.Children.Add(tools.Space(0, 0, 12));
        if (dialog.ResizeMode == ResizeMode.CanResize)
        {
            dialog.SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(dialog).Handle).AddHook(FitWorkArea);
            WindowChrome.SetWindowChrome(dialog, new WindowChrome
            {
                GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(6),
                CaptionHeight = 46, UseAeroCaptionButtons = false
            });
            WindowChrome.SetIsHitTestVisibleInChrome(controls, true);
            var resize = Flat("", () => dialog.WindowState = dialog.WindowState == WindowState.Maximized
                ? WindowState.Normal : WindowState.Maximized);
            void SetResizeIcon()
            {
                bool full = dialog.WindowState == WindowState.Maximized;
                resize.Content = I(full ? "\uE923" : "\uE922", 13);
                string label = full ? "还原" : "最大化";
                AutomationProperties.SetName(resize, label);
                resize.ToolTip = label;
            }
            SetResizeIcon();
            dialog.StateChanged += (_, _) => SetResizeIcon();
            controls.Children.Add(resize);
        }
        var close = Flat("", dialog.Close, "\uE711").Tip("关闭");
        AutomationProperties.SetName(close, "关闭");
        controls.Children.Add(close);
        var header = Dock(T(dialog.Title, compact ? 19 : 20, Light, true), controls);
        if (dialog.ResizeMode == ResizeMode.NoResize)
        {
            header.Background = Brushes.Transparent;
            header.MouseLeftButtonDown += (_, _) => dialog.DragMove();
        }
        var layout = Frame(body, header.Space(0, 0, 0, 14), footer?.Space(0, compact ? 20 : 16));
        var card = Box(layout, Bg, 22, 14);
        card.BorderBrush = B(Line);
        card.BorderThickness = new Thickness(1);
        dialog.Content = card;

        if (dialog.Owner?.Content is not UIElement target || AdornerLayer.GetAdornerLayer(target) is not { } layer)
            return dialog.ShowDialog() == true;
        var shade = new DialogShade(target) { IsHitTestVisible = false };
        layer.Add(shade);
        try { return dialog.ShowDialog() == true; }
        finally { layer.Remove(shade); }
    }

    internal static bool ConfirmAction(Window owner, string title, FrameworkElement details, string action,
        string icon = "", string note = "")
    {
        var dialog = Modal(owner, title, 440);
        var cancel = Flat("取消", dialog.Close);
        cancel.IsDefault = true;
        var confirm = Hot(action, () => dialog.DialogResult = true, icon);
        AutomationProperties.SetName(confirm, action);
        return dialog.ShowModal(details, Dock(T(note, 12, Muted), Row(cancel, confirm.Space(10))));
    }

    internal static void ShowNotice(Window? owner, string title, string message)
    {
        var dialog = Modal(owner is { IsVisible: true } ? owner : null, title, 470);
        var text = Scroll(Para(message, Light).Space(0, 0, 6));
        text.MaxHeight = Math.Min(320, SystemParameters.WorkArea.Height * .5);
        var ok = Hot("知道了", dialog.Close);
        ok.MinWidth = 84;
        ok.IsDefault = true;
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        dialog.ShowModal(text, ok);
    }
}
