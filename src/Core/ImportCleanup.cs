using Microsoft.Win32.SafeHandles;
using Realms;
using System.Security.Cryptography;

namespace Mania;

// Persist the identity of a new download across pause, send and restart. Old jobs
// and unrelated files with the expected name have no such record.
public sealed record DownloadedPack(string Path, long Length, long Stamp, string Digest)
{
    bool Matches(Stream file) => file.Length == Length &&
        Convert.ToHexStringLower(SHA256.HashData(file)) == Digest;

    internal bool MatchesCopy(string staged)
    {
        using var file = File.OpenRead(staged);
        return Matches(file);
    }

    // Check and delete through the same handle so a replacement cannot slip
    // between the last digest check and deletion. Never follow a file symlink.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, nint security,
        FileMode mode, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, ref byte value, uint size);

    internal bool Delete(Settings settings, Job job, CancellationToken ct)
    {
        var folder = job.Pack?.Folder ?? settings.Destination;
        var name = job.Map.Set > 0 ? job.Map.Set.ToString() : Guid.TryParseExact(job.Id, "N", out _) ? job.Id : null;
        if (job.Download != this || job.Output != Path || job.Pack is { Browser: true } ||
            name == null || Path != System.IO.Path.Combine(folder, name + ".osz") ||
            string.Equals(Path, job.Source, StringComparison.OrdinalIgnoreCase)) return false;
        try { Transfer.Validate(settings with { Destination = folder }); }
        catch (IOException) { return false; } // The folder may now be a source library or a link.
        const uint readAndDelete = 0x80000000 | 0x10000, openReparsePoint = 0x00200000;
        using var handle = CreateFile(Path, readAndDelete, FileShare.Read, 0, FileMode.Open, openReparsePoint, 0);
        if (handle.IsInvalid && Marshal.GetLastWin32Error() is 32 or 33)
            throw new IOException("原谱包正被占用");
        if (handle.IsInvalid || File.GetAttributes(handle).HasFlag(FileAttributes.ReparsePoint) ||
            File.GetLastWriteTimeUtc(handle).Ticks != Stamp) return false;
        using var stream = new FileStream(handle, FileAccess.Read);
        if (!Matches(stream)) return false;
        ct.ThrowIfCancellationRequested();
        const int fileDispositionInfo = 4;
        byte delete = 1;
        return SetFileInformationByHandle(handle, fileDispositionInfo, ref delete, sizeof(byte));
    }
}

internal sealed class ImportCleanup
{
    string lastDatabase = "";
    DateTime lastWrite;
    long retryAfter;
    HashSet<Submission> waiting = [];

    // Only cache misses. A new submission or database change triggers a fresh
    // snapshot. Open files may not report a new timestamp until the game exits.
    internal HashSet<Submission> Check(string root, Submission[] detected, CancellationToken ct)
    {
        var candidates = detected.Where(s => s.Original != null).ToArray();
        if (candidates.Length == 0) return [];
        var database = Path.Combine(root, "client.realm");
        var stamp = File.GetLastWriteTimeUtc(database);
        bool retry = lastDatabase == database && lastWrite == stamp && candidates.All(waiting.Contains);
        if (retry && Environment.TickCount64 < retryAfter) return [];
        HashSet<Submission> committed;
        try { committed = Committed(root, candidates, ct); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // A live database snapshot may be temporarily unreadable.
            committed = [];
        }
        lastDatabase = database;
        lastWrite = stamp;
        waiting = candidates.Except(committed).ToHashSet();
        // Recheck promptly on the next timer tick before backing off.
        retryAfter = retry ? Environment.TickCount64 + 60_000 : 0;
        return committed;
    }

    // A file can appear in files/ before lazer commits the set, then disappear
    // after a cancelled import. Read one disposable snapshot for the whole batch.
    internal static HashSet<Submission> Committed(string root, Submission[] candidates, CancellationToken ct)
    {
        if (candidates.Length == 0 || !File.Exists(Path.Combine(root, "client.realm"))) return [];
        var wanted = candidates.ToLookup(s => s.Hashes[0], StringComparer.OrdinalIgnoreCase);
        return LazerFiles.Read(root, realm =>
        {
            var confirmed = new HashSet<Submission>();
            foreach (var set in realm.DynamicApi.All("BeatmapSet"))
            {
                ct.ThrowIfCancellationRequested();
                if (set.DynamicApi.Get<bool>("DeletePending")) continue;
                var hashes = set.DynamicApi.GetList<IRealmObjectBase>("Beatmaps")
                    .Select(m => m.DynamicApi.Get<string>("Hash")).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var hash in hashes)
                    foreach (var submission in wanted[hash])
                        if (submission.Hashes.All(hashes.Contains)) confirmed.Add(submission);
                if (confirmed.Count == candidates.Length) break;
            }
            return confirmed;
        });
    }

    internal static bool Intact(string root, Submission submission)
    {
        foreach (var hash in submission.Hashes)
        {
            var path = Path.Combine(root, "files", hash[..1], hash[..2], hash);
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                131072, FileOptions.SequentialScan);
            if (input.Length is <= 0 or > 16 * 1024 * 1024 ||
                Convert.ToHexStringLower(SHA256.HashData(input)) != hash) return false;
        }
        return true;
    }
}
