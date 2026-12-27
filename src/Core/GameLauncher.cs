using System.ComponentModel;

namespace Mania;

internal enum GameLaunch { Started, Activated, AlreadyRunning }

public sealed partial class Session
{
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);

    internal GameLaunch LaunchGame()
    {
        var info = Lazer.StartInfo(Config.Game, []);
        // A preview or test launcher must never interact with the user's game.
        if (launcher == null && GameWindow(info.FileName) is nint window)
        {
            if (window == 0) return GameLaunch.AlreadyRunning;
            const int SW_RESTORE = 9;
            if (IsIconic(window)) ShowWindowAsync(window, SW_RESTORE);
            return SetForegroundWindow(window) ? GameLaunch.Activated : GameLaunch.AlreadyRunning;
        }
        Lazer.Start(info, launcher);
        return GameLaunch.Started;
    }

    // Null means no matching process. A zero handle means the game is still starting.
    static nint? GameWindow(string path)
    {
        using var current = Process.GetCurrentProcess();
        var candidates = Process.GetProcessesByName("osu!");
        nint? match = null;
        try
        {
            foreach (var process in candidates)
            {
                try
                {
                    if (process.SessionId != current.SessionId ||
                        !string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)) continue;
                    match = process.MainWindowHandle;
                    if (match != 0) break;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    // The process may have exited or belong to another user.
                }
            }
            return match;
        }
        finally
        {
            foreach (var process in candidates) process.Dispose();
        }
    }
}
