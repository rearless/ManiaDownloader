using System.Windows.Interop;

namespace Mania;

internal partial class TrayPopup : ContextMenu
{
    internal TrayPopup() => InitializeComponent();
}

public partial class MainView
{
    // The v1 NOTIFYICONDATAW prefix is sufficient for a window-owned icon and tooltip.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TrayData
    {
        public int Size;
        public nint Window;
        public int Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Tip;
    }

    const int AddIcon = 0, ModifyIcon = 1, DeleteIcon = 2;
    const int GetIcon = 0x007F, DoubleClick = 0x0203, RightButtonUp = 0x0205;
    internal const int TrayMessage = 0x8000 + 51;
    static readonly int taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern bool Shell_NotifyIcon(int operation, ref TrayData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] static extern nint GetLastActivePopup(nint window);

    TrayData tray;
    bool trayAvailable, exitingFromTray;
    WindowState restoreState = WindowState.Normal;
    internal TrayPopup? TrayMenu { get; private set; }

    internal void EnableTray(EventWaitHandle restore)
    {
        using var icon = typeof(MainView).Assembly.GetManifestResourceStream("mania.ico");
        if (icon != null) Icon = BitmapFrame.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        TrayMenu = new TrayPopup { PlacementTarget = this };
        TrayMenu.Restore.Click += (_, _) => RestoreWindow();
        TrayMenu.Pause.Click += (_, _) => PauseDownloads();
        TrayMenu.Resume.Click += (_, _) => vm.ResumeAll();
        TrayMenu.Exit.Click += (_, _) =>
        {
            if (NeedsExitWarning) RestoreWindow();
            exitingFromTray = true;
            try { Close(); }
            finally { exitingFromTray = false; }
        };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            tray = new TrayData
            {
                Size = Marshal.SizeOf<TrayData>(), Window = handle, Id = 1,
                Flags = 1 | 2 | 4, Callback = TrayMessage, Tip = Title
            };
            HwndSource.FromHwnd(handle).AddHook(TrayHook);
            EnsureTray();
            var activation = ThreadPool.RegisterWaitForSingleObject(restore,
                (_, _) => Dispatcher.BeginInvoke(RestoreWindow), null, Timeout.Infinite, false);
            Closed += (_, _) => activation.Unregister(null);
        };
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) { restoreState = WindowState; return; }
            // Closing must finish being cancelled before WPF allows Hide().
            Dispatcher.BeginInvoke(() =>
            {
                if (IsVisible && WindowState == WindowState.Minimized && IsWindowEnabled(tray.Window) && EnsureTray())
                    Hide();
            });
        };
        Closed += (_, _) =>
        {
            TrayMenu.IsOpen = false;
            RemoveTrayIcon();
        };
    }

    internal void RemoveTrayIcon()
    {
        if (trayAvailable) Shell_NotifyIcon(DeleteIcon, ref tray);
        trayAvailable = false;
    }

    bool EnsureTray()
    {
        // WM_GETICON borrows the window's own small icon (mania.ico), including in a single-file build.
        tray.Icon = SendMessage(tray.Window, GetIcon, 0, 0);
        if (tray.Icon == 0) tray.Icon = SendMessage(tray.Window, GetIcon, 1, 0);
        return trayAvailable = tray.Icon != 0 &&
            (Shell_NotifyIcon(ModifyIcon, ref tray) || Shell_NotifyIcon(AddIcon, ref tray));
    }

    nint TrayHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == taskbarCreated && message != 0)
        {
            // Explorer discards notification icons on restart. Never leave the window unreachable.
            if (!EnsureTray() && !IsVisible) RestoreWindow();
        }
        else if (message == TrayMessage && wParam == tray.Id && trayAvailable)
        {
            handled = true;
            if (lParam == DoubleClick) RestoreWindow();
            else if (lParam == RightButtonUp) ShowTrayMenu();
        }
        return 0;
    }

    void RestoreWindow()
    {
        if (!IsWindowEnabled(tray.Window))
        {
            SetForegroundWindow(GetLastActivePopup(tray.Window));
            return;
        }
        var target = restoreState;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = target;
        Activate();
    }

    void ShowTrayMenu()
    {
        if (!IsWindowEnabled(tray.Window)) { RestoreWindow(); return; }
        if (TrayMenu is not { } menu) return;
        bool ready = Content == shell && !installingUpdate && bulkStop == null;
        menu.Pause.IsEnabled = ready && (seriesJob != null || vm.Jobs.Any(Session.CanPause));
        menu.Resume.IsEnabled = ready && vm.Jobs.Any(Session.CanResume);
        menu.Exit.IsEnabled = !installingUpdate;
        SetForegroundWindow(tray.Window);
        menu.IsOpen = true;
    }
}
