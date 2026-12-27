namespace Mania;

internal sealed record ReplayOptions(int Height = 720, int Fps = 60, int Approach = 650, bool Cool = false);

internal static class ReplayVideo
{
    internal static string? Locate()
    {
        var roots = new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg") }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        foreach (string root in roots)
        {
            string dir = root.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            var path = Path.Combine(dir, "ffmpeg.exe");
            if (File.Exists(path)) return path;
        }
        return null;
    }

    static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    static async Task Run(string exe, List<string> args, Action<Stream>? produce, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardInput = produce != null
        };
        foreach (var arg in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-n" }.Concat(args))
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("无法启动 FFmpeg");
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
        }
        using var cancellation = ct.Register(Stop);
        var stderr = process.StandardError.ReadToEndAsync();
        Exception? brokenPipe = null;
        try
        {
            if (produce != null)
            {
                try
                {
                    using var input = process.StandardInput.BaseStream;
                    produce(input);
                }
                catch (IOException e) { brokenPipe = e; }
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            string error = (await stderr.ConfigureAwait(false)).Trim();
            ct.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException("FFmpeg 编码失败  " + error[..Math.Min(error.Length, 280)]);
            if (brokenPipe != null) throw brokenPipe;
        }
        finally
        {
            Stop();
            process.WaitForExit();
        }
    }

    internal static Task DecodePreview(string exe, string input, TimeSpan start, TimeSpan length, string output, CancellationToken ct)
        => Run(exe, ["-protocol_whitelist", "file", "-format_whitelist", "ogg,flac,mov,aac",
            "-ss", Number(start.TotalSeconds), "-i", input, "-vn", "-map", "0:a:0",
            "-t", Number(length.TotalSeconds), "-ac", "2", "-ar", "44100", "-c:a", "pcm_s16le", output], null, ct);

    // The same PCM track is used for WPF playback and MP4 muxing, including pre-roll and rate mods.
    internal static async Task<string> PrepareAudio(string exe, string path, ReplayTimeline t, CancellationToken ct)
    {
        if (t.Duration > 7200000) throw new InvalidDataException("超过两小时的谱面仅提供静音预览");
        string wave = ReplaySource.TempPath(".wav");
        try
        {
            List<string> args = ["-protocol_whitelist", "file", "-format_whitelist", "mp3,wav,ogg,flac,mov,aac"];
            if (t.Start > 0) args.AddRange(["-ss", Number(t.Start / 1000)]);
            args.AddRange(["-i", path, "-vn", "-map", "0:a:0"]);
            string rate = t.Rate == 1 ? "anull" : t.Recording?.Pitch == true
                ? "aresample=44100,asetrate=" + (int)Math.Round(44100 * t.Rate) + ",aresample=44100"
                : "atempo=" + Number(t.Rate);
            int delay = (int)Math.Round(Math.Max(0, -t.Start / t.Rate));
            args.AddRange(["-af", $"{rate},adelay={delay}:all=1,apad", "-ac", "2", "-ar", "44100",
                "-t", Number(t.Duration / 1000), "-c:a", "pcm_s16le", wave]);
            await Run(exe, args, null, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return wave;
        }
        catch { ReplaySource.RemoveTemp(wave); throw; }
    }

    internal static async Task Export(string exe, ReplayTimeline t, ReplayOptions options, string? wave, string output,
        IProgress<double>? progress, CancellationToken ct)
    {
        if (options.Height is not (720 or 1080) || options.Fps is not (30 or 60))
            throw new ArgumentException("无效的视频规格");
        if (!output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("请选择 .mp4 输出文件");
        int w = options.Height * 16 / 9, h = options.Height;
        int frames = (int)Math.Ceiling(t.Duration * options.Fps / 1000);
        var part = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".mania-{Guid.NewGuid():N}.part.mp4");
        List<string> args = ["-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{w}x{h}", "-r", options.Fps.ToString(), "-i", "pipe:0"];
        if (wave != null) args.AddRange(["-i", wave, "-map", "0:v:0", "-map", "1:a:0", "-c:a", "aac", "-b:a", "192k"]);
        args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p", "-movflags", "+faststart", part]);
        try
        {
            await Run(exe, args, input =>
            {
                using var surface = new ReplayCanvas(t, w, h, options.Approach, options.Cool);
                var bytes = new byte[surface.Size];
                for (int i = 0; i < frames; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    surface.Draw(i * 1000d / options.Fps);
                    Marshal.Copy(surface.Pixels, bytes, 0, bytes.Length);
                    input.Write(bytes);
                    if (i % 12 == 0) progress?.Report((double)i / frames);
                }
            }, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (new FileInfo(part).Length < 128) throw new IOException("输出视频为空");
            File.Move(part, output, true);
            progress?.Report(1);
        }
        finally { ReplaySource.RemoveTemp(part); }
    }
}
