namespace Mania;

internal sealed record ReplayOptions(int Height = 720, int Fps = 60, int Approach = 650, bool Cool = false, ReplaySkin? Skin = null)
{
    internal ReplayPresentation Presentation { get; init; } = new() { Layout = ReplayLayout.Analysis, Encoder = VideoEncoder.CPU };
    internal LazerReplayProfile Profile { get; init; } = new();
    internal int Brightness => Presentation.Brightness < 0 ? Profile.Brightness : Presentation.Brightness;
    double ScrollDistance => 11485d * (Skin?.HitPosition ?? 402) / 402;
    internal double SpeedFor(int ms) => Math.Clamp(Math.Round(ScrollDistance / ms, 1), 1, 40);
    internal double ApproachMs(double rate)
    {
        double speed = Presentation.ScrollSpeed;
        if (speed == 0)
        {
            if (Approach > 0) return Approach;
            if (Profile.ScrollSpeed is not double gameSpeed) return 650;
            speed = gameSpeed;
        }
        // lazer scales its scroll duration by the distance from the top to the
        // judgement line. ReplayCanvas multiplies the result by the rate once.
        double duration = ScrollDistance / speed * rate;
        return Math.Clamp(duration, 1, 11485) / rate;
    }
}

internal static partial class ReplayVideo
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

    internal static async Task DecodeAudio(string exe, string input, TimeSpan start, TimeSpan? length, string output, CancellationToken ct)
    {
        // Bound decoded output just as for replay audio. Full songs end at EOF, never at the last note.
        var limit = TimeSpan.FromHours(2);
        await Run(exe, ["-protocol_whitelist", "file", "-format_whitelist", "ogg,flac,mov,aac",
            "-ss", Number(start.TotalSeconds), "-i", input, "-vn", "-map", "0:a:0",
            "-t", Number((length ?? limit).TotalSeconds), "-ac", "2", "-ar", "44100", "-c:a", "pcm_s16le", output], null, ct)
            .ConfigureAwait(false);
        if (new FileInfo(output).Length >= limit.TotalSeconds * 44100 * 4)
            throw new InvalidDataException("音乐超过两小时，无法解码");
    }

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

    static string[] Codec(VideoEncoder encoder, ReplayOptions o)
    {
        string name = encoder switch
        {
            VideoEncoder.NVENC => "h264_nvenc", VideoEncoder.QSV => "h264_qsv",
            VideoEncoder.AMF => "h264_amf", _ => "libx264"
        };
        int bitrate = o.Presentation.Mbps;
        if (encoder == VideoEncoder.CPU)
            return ["-c:v", name, "-pix_fmt", "yuv420p", "-preset", "veryfast",
                bitrate == 0 ? "-crf" : "-b:v", bitrate == 0 ? "18" : $"{bitrate}M"];
        if (bitrate == 0)
            bitrate = Math.Clamp((int)Math.Round(14 * Math.Pow(o.Height / 1080d, 1.75) * Math.Sqrt(o.Fps / 60d)), 6, 160);
        return ["-c:v", name, "-pix_fmt", "nv12", "-b:v", $"{bitrate}M"];
    }

    // A listed codec may lack a compatible driver, or reject the requested dimensions.
    internal static async Task<VideoEncoder> SelectEncoder(string exe, ReplayOptions options, CancellationToken ct)
    {
        if (options.Presentation.Encoder != VideoEncoder.Auto) return options.Presentation.Encoder;
        foreach (var encoder in new[] { VideoEncoder.NVENC, VideoEncoder.QSV, VideoEncoder.AMF })
        {
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probe.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                await Run(exe, ["-f", "lavfi", "-i", $"color=s={options.Height * 16 / 9}x{options.Height}:r={options.Fps}",
                    "-frames:v", "1", .. Codec(encoder, options), "-f", "null", "-"], null, probe.Token);
                return encoder;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (IOException) { ct.ThrowIfCancellationRequested(); }
        }
        return VideoEncoder.CPU;
    }

    internal static async Task Export(string exe, ReplayTimeline t, ReplayOptions options, string? wave, string output,
        IProgress<double>? progress, CancellationToken ct, IProgress<VideoEncoder>? selected = null, string? effects = null)
    {
        if (options.Height is not (720 or 1080 or 1440 or 2160) || options.Fps is not (30 or 60 or 120 or 144 or 240) ||
            !options.Presentation.Valid)
            throw new ArgumentException("无效的视频规格");
        if (!output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("请选择 .mp4 输出文件");
        int w = options.Height * 16 / 9, h = options.Height;
        var presentation = options.Presentation;
        double start = presentation.Start(t), length = presentation.Length(t);
        int frames = checked((int)Math.Ceiling(length * options.Fps / 1000));
        var encoder = await SelectEncoder(exe, options, ct);
        selected?.Report(encoder);
        var part = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".mania-{Guid.NewGuid():N}.part.mp4");
        List<string> args = ["-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{w}x{h}", "-r", options.Fps.ToString(), "-i", "pipe:0"];
        if (wave != null || effects != null)
        {
            int shift = presentation.AudioDelay - (int)start;
            string timing = shift < 0 ? $"atrim=start={Number(-shift / 1000d)},asetpts=PTS-STARTPTS" : $"adelay={shift}:all=1";
            string hitTiming = $"atrim=start={Number(start / 1000)},asetpts=PTS-STARTPTS";
            if (presentation.MusicVolume != 100) timing += ",volume=" + Number(presentation.MusicVolume / 100d);
            if (presentation.HitVolume != 100) hitTiming += ",volume=" + Number(presentation.HitVolume / 100d);
            string duration = $"apad,atrim=duration={Number(length / 1000)}";
            if (wave != null) args.AddRange(["-i", wave]);
            if (effects != null) args.AddRange(["-i", effects]);
            args.AddRange(["-map", "0:v:0"]);
            if (wave != null && effects != null)
                args.AddRange(["-filter_complex", $"[1:a]{timing}[music];[2:a]{hitTiming}[hits];[music][hits]amix=inputs=2:normalize=0,{duration}[mix]", "-map", "[mix]"]);
            else args.AddRange(["-map", "1:a:0", "-af", $"{(wave == null ? hitTiming : timing)},{duration}"]);
            // Key-only audio is mono. Keep the same stereo AAC profile as a music
            // export, since some FFmpeg builds stall at 192 kb/s on mono transients.
            args.AddRange(["-c:a", "aac", "-ac", "2", "-b:a", "192k"]);
        }
        args.AddRange([.. Codec(encoder, options), "-movflags", "+faststart", part]);
        try
        {
            await Run(exe, args, input =>
            {
                using var surface = new ReplayCanvas(t, w, h, options);
                for (int i = 0; i < frames; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    surface.Draw(start + i * 1000d / options.Fps);
                    surface.WriteFrame(input);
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
