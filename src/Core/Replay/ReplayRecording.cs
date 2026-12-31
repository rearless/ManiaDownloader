namespace Mania;

internal static class ReplayRecording
{
    internal static string FolderName(ReplayTimeline timeline)
    {
        static string Part(string text, int limit)
        {
            if (text.Length > limit) text = text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
            return string.Join('_', text.Split(Path.GetInvalidFileNameChars())).Trim();
        }

        string name = $"{Part(timeline.Chart.Title, 80)} - {Part(timeline.Player, 32)}".Trim().TrimEnd(' ', '.');
        if (Reserved(name)) return "_" + name;
        return name == "-" ? "回放" : name;
    }

    // Windows also reserves device names before a file extension, e.g. "CON.live - Auto".
    static bool Reserved(string name)
    {
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "0123456789¹²³".Contains(stem[3]);
    }

    internal static bool ValidName(string name) => !string.IsNullOrWhiteSpace(name) && !name.EndsWith('.') &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) == -1 && !Reserved(name);

    static string Target(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.GetDirectoryName(path) == null) throw new ArgumentException("请选择录制子目录");
        return path;
    }

    internal static string AvailableFolder(string path, IEnumerable<string>? queued = null)
    {
        path = Target(path);
        string candidate = path;
        for (int i = 2; Path.Exists(candidate) || queued?.Contains(candidate, StringComparer.OrdinalIgnoreCase) == true; i++)
            candidate = $"{path} ({i})";
        return candidate;
    }

    sealed class VideoProgress(IProgress<double> progress) : IProgress<double>
    {
        public void Report(double value) => progress.Report(value * .99);
    }

    // A cover-only job has no encoder and shares the same atomic folder commit.
    internal static async Task<string> Export(string? exe, ReplayTimeline timeline, ReplayOptions options, string? audio,
        string path, ReplayCoverStyle style, IProgress<double>? progress, CancellationToken ct,
        IProgress<VideoEncoder>? selected = null, string? hits = null)
    {
        ct.ThrowIfCancellationRequested();
        path = Target(path);
        // Keep the staging directory on the same volume so one rename publishes all files.
        string staging = Path.Combine(Path.GetDirectoryName(path)!, $".mania-{Guid.NewGuid():N}.part");
        Directory.CreateDirectory(staging);
        string destination;
        try
        {
            if (exe != null)
                await ReplayVideo.Export(exe, timeline, options, audio, Path.Combine(staging, "回放.mp4"),
                    progress == null ? null : new VideoProgress(progress), ct, selected, hits).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            ReplayCover.Save(timeline, options, style, staging, ct);
            while (true)
            {
                destination = AvailableFolder(path);
                ct.ThrowIfCancellationRequested();
                try { Directory.Move(staging, destination); break; }
                catch (IOException) when (Path.Exists(destination)) { } // Another export claimed this name.
            }
        }
        catch
        {
            try { Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        progress?.Report(1);
        return destination;
    }
}
