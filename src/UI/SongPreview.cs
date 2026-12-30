using System.Net.Http;
using System.Windows.Automation;

namespace Mania;

// Each click owns its player, cancellation and temporary audio.
internal sealed class SongPreview(Chart chart, HttpClient? client = null) : IDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly DispatcherTimer timer = new() { Interval = PreviewAudio.Limit };
    MediaPlayer? player;
    ReplaySource? local;
    string? onlineFile;
    TimeSpan start;
    internal string Key => chart.Key;
    internal bool Playing { get; private set; }
    internal static double PreviewLength(Chart map) =>
        map.Seconds is > 0 and < 15 ? map.Seconds.Value : PreviewAudio.Limit.TotalSeconds;
    internal double Length { get; private set; } = PreviewLength(chart);
    internal double Elapsed => Playing && player != null
        ? Math.Clamp((player.Position - start).TotalSeconds, 0, Length) : 0;

    internal static Uri? OnlineUri(Chart map) => map.Path == null && map.Set > 0
        ? new Uri($"https://b.ppy.sh/preview/{map.Set}.mp3") : null;

    internal static TimeSpan StartPosition(int milliseconds, Duration duration) =>
        duration.HasTimeSpan ? PreviewAudio.Offset(milliseconds, duration.TimeSpan) : TimeSpan.Zero;

    internal static async Task<ReplaySource> PrepareLocal(ReplaySource source, CancellationToken token)
    {
        if (source.Audio is not string path) return source;
        string extension = source.AudioExtension.ToLowerInvariant();
        bool ogg = extension is ".ogg" or ".opus";
        string? decoder = ogg ? null : LocalAudio.Decoder(extension);
        if (!ogg && decoder == null && Path.HasExtension(path)) return source;

        using (source)
        {
            var map = source.Chart;
            if (ogg)
            {
                using var input = File.OpenRead(path);
                if (input.Length is <= 0 or > 256 * 1024 * 1024) throw new InvalidDataException("音频大小无效");
                try
                {
                    var wave = OggPreview.Decode(input, map.PreviewTime, token);
                    return source with { Audio = wave, AudioExtension = ".wav", Temporary = true, Chart = map with { PreviewTime = 0 } };
                }
                // Keep the existing FFmpeg or system player path for uncommon local codecs.
                catch (InvalidDataException) { decoder = LocalAudio.Decoder(extension); }
            }
            TimeSpan start = default;
            if (decoder != null)
            {
                var end = TimeSpan.FromMilliseconds(source.Notes.Max(n => n.End));
                start = StartPosition(map.PreviewTime, end);
                map = map with { PreviewTime = 0 };
            }
            var file = await LocalAudio.Prepare(path, extension, decoder, token, start, PreviewAudio.Limit).ConfigureAwait(false);
            return source with { Audio = file, AudioExtension = Path.GetExtension(file), Temporary = true, Chart = map };
        }
    }

    internal async void Start(string dataFolder, Action started, Action<string?> finish)
    {
        var token = stop.Token;
        string failure = chart.Path == null ? "系统播放器无法播放官网试听片段" : "无法播放本地音频，请检查文件和音频格式";
        void End(string? message = null)
        {
            if (!token.IsCancellationRequested) finish(message);
        }
        timer.Tick += (_, _) => End(Playing ? null : "试听加载超时，请重试");
        timer.Start();
        try
        {
            Uri uri;
            if (chart.Path is string path)
            {
                var source = await Task.Run(() => PrepareLocal(ReplaySource.Open(path, chart.ReplayMd5, dataFolder, token), token), token);
                if (token.IsCancellationRequested) { source.Dispose(); return; }
                local = source;
                if (source.Audio == null) { End("这张谱面没有可用的本地音频"); return; }
                uri = new Uri(Path.GetFullPath(source.Audio));
            }
            else if (OnlineUri(chart) is Uri address)
            {
                string file = await Task.Run(() => PreviewAudio.Online(address, client, token), token);
                if (token.IsCancellationRequested) { ReplaySource.RemoveTemp(file); return; }
                onlineFile = file;
                uri = new Uri(file);
            }
            else { End("这张谱面暂无试听"); return; }
            var audio = player = new MediaPlayer { Volume = .6 };
            audio.MediaFailed += (_, _) => End(failure);
            audio.MediaEnded += (_, _) => End();
            audio.MediaOpened += (_, _) =>
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    if (local != null)
                    {
                        start = StartPosition(local.Chart.PreviewTime, audio.NaturalDuration);
                        audio.Position = start;
                    }
                    if (audio.NaturalDuration.HasTimeSpan && audio.NaturalDuration.TimeSpan > start)
                        Length = Math.Min((audio.NaturalDuration.TimeSpan - start).TotalSeconds, PreviewAudio.Limit.TotalSeconds);
                    audio.Play();
                    Playing = true;
                    timer.Stop();
                    timer.Start();
                }
                catch (Exception) { End(failure); return; }
                try { started(); }
                catch (Exception) { End("无法更新试听进度"); }
            };
            audio.Open(uri);
        }
        catch (OperationCanceledException) { End("试听加载超时，请重试"); }
        catch (HttpRequestException e)
        {
            End(e.StatusCode is { } code ? $"官网试听请求失败（HTTP {(int)code}）" : "无法连接官网试听服务，请检查网络或代理设置");
        }
        catch (InvalidDataException e) when (chart.Path == null) { End(e.Message); }
        catch (Exception e) when (chart.Path == null && e is IOException or UnauthorizedAccessException)
        {
            End("无法读写试听临时文件，请检查磁盘空间和权限");
        }
        catch (Exception) { End(failure); }
    }

    public void Dispose()
    {
        stop.Cancel();
        timer.Stop();
        player?.Close();
        local?.Dispose();
        ReplaySource.RemoveTemp(onlineFile);
        stop.Dispose();
    }
}

public partial class MainView
{
    SongPreview? songPreview;

    Button ListenButton(Chart c)
    {
        var button = Flat("", () => ToggleSongPreview(c));
        button.Width = 32;
        button.Padding = M(6, 3, 6, 3);
        button.IsEnabled = c.Path != null || c.Set > 0;
        ToolTipService.SetShowOnDisabled(button, true);
        UpdateListenButton(button, c);
        return button;
    }

    void UpdateListenButton(Button button, Chart c)
    {
        bool active = songPreview?.Key == c.Key;
        bool loading = active && !songPreview!.Playing;
        string label = !button.IsEnabled ? "暂无试听" : loading ? "取消试听" : active ? "停止试听" : "试听";
        button.Content = I(loading ? "\uE712" : active ? "\uE71A" : "\uE768", 15, Pink);
        button.Background = B(active ? "#512C43" : "Transparent");
        button.ToolTip = loading ? "正在加载，点击取消试听" : label;
        AutomationProperties.SetName(button, $"{label} · {c.Title}");
    }

    void RefreshListenButtons(string key)
    {
        foreach (var item in visible)
            if (item.c.Key == key) UpdateListenButton(item.listen, item.c);
        previewDeck?.UpdatePlayback();
    }

    void StopSongPreview()
    {
        if (songPreview is not { } previous) return;
        songPreview = null;
        previous.Dispose();
        RefreshListenButtons(previous.Key);
    }

    void ToggleSongPreview(Chart c)
    {
        bool same = songPreview?.Key == c.Key;
        StopSongPreview();
        FocusPreview(c);
        if (same) return;
        PauseMusic();
        songPreview = new(c);
        RefreshListenButtons(c.Key);
        songPreview.Start(vm.Config.DataFolder, () => RefreshListenButtons(c.Key), error =>
        {
            StopSongPreview();
            if (error != null) Say(error);
        });
    }
}
