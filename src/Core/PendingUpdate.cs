using System.Security.Cryptography;

namespace Mania;

internal sealed class PendingUpdate(string staged, string hash) : IDisposable
{
    // A development apphost still needs its matching DLLs. Only a published, bundled
    // application can be upgraded by replacing the executable alone.
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("SingleFile", "IL3000",
        Justification = "A bundled assembly has an empty Location by design.")]
    internal static bool CanInstall => typeof(App).Assembly.Location.Length == 0 && Environment.ProcessPath != null;

    internal static void Remove(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    public void Dispose() => Remove(staged);

    static string Signal(string id) => @"Local\ManiaDownloader-update-" + id;
    static string Backup(string exe, string id) => Path.Combine(Path.GetDirectoryName(exe)!, $".mania-{id}.old");

    internal void Install(string exe)
    {
        // Windows allows a running image to be renamed. Keep the original running
        // until the replacement has started the .NET runtime and signalled back.
        string id = Guid.NewGuid().ToString("N");
        string backup = Backup(exe, id);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id));
        File.Move(exe, backup);
        bool moved = false;
        try
        {
            File.Move(staged, exe);
            moved = true;
            using var locked = File.OpenRead(exe);
            if (Convert.ToHexString(SHA256.HashData(locked)) != hash)
                throw new InvalidDataException("下载的程序已发生变化，请重新下载。");
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)!,
                ArgumentList = { "--updated", Environment.ProcessId.ToString(CultureInfo.InvariantCulture), id }
            };
            using var child = Process.Start(start) ?? throw new IOException("无法启动新版。");
            var timer = Stopwatch.StartNew();
            while (!ready.WaitOne(100))
                if (child.HasExited || timer.Elapsed > TimeSpan.FromSeconds(30))
                    throw new IOException("新版未能正常启动。");
        }
        catch (Exception error)
        {
            try
            {
                if (moved) File.Move(exe, staged);
                File.Move(backup, exe);
            }
            catch (Exception restore)
            {
                throw new IOException($"无法还原程序，旧版保留在 {backup}。{restore.Message}", error);
            }
            throw new IOException($"安装未完成，已还原旧版。{error.Message}", error);
        }
    }

    // Called before taking the single-instance mutex. No paths are accepted from the command line.
    internal static bool Handoff(string[] args, out string? backup)
    {
        backup = null;
        if (args is not ["--updated", ..]) return true;
        if (args is not [_, var pid, var id] || !int.TryParse(pid, out int previousId) ||
            !Guid.TryParseExact(id, "N", out _) || !EventWaitHandle.TryOpenExisting(Signal(id), out var ready))
            return false;
        using (ready)
        using (var previous = Process.GetProcessById(previousId))
        {
            _ = previous.Handle;
            ready.Set();
            if (!previous.WaitForExit(45000)) return false;
        }
        backup = Backup(Environment.ProcessPath!, id);
        return true;
    }
}
