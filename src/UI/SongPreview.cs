using System.Windows.Automation;

namespace Mania;

// Each click owns its player and any audio extracted from a local package.
internal sealed class SongPreview(Chart chart) : IDisposable
{
    static readonly TimeSpan limit = TimeSpan.FromSeconds(15);
    readonly CancellationTokenSource stop = new();
    readonly DispatcherTimer timer = new() { Interval = limit };
    MediaPlayer? player;
    ReplaySource? local;
    internal string Key => chart.Key;
    internal bool Playing { get; private set; }

    internal static Uri? OnlineUri(Chart map) => map.Path == null && map.Set > 0
        ? new Uri($"https://b.ppy.sh/preview/{map.Set}.mp3") : null;

    internal static TimeSpan StartPosition(int milliseconds, Duration duration)
    {
        if (!duration.HasTimeSpan) return TimeSpan.Zero;
        double length = duration.TimeSpan.TotalMilliseconds;
        return TimeSpan.FromMilliseconds(milliseconds >= 0 && milliseconds < length ? milliseconds : length * .4);
    }

    internal static async Task<ReplaySource> PrepareLocal(ReplaySource source, CancellationToken token)
    {
        if (source.Audio is not string path) return source;
        string extension = source.AudioExtension.ToLowerInvariant();
        string? decoder = LocalAudio.Decoder(extension);
        if (decoder == null && Path.HasExtension(path)) return source;

        using (source)
        {
            var map = source.Chart;
            TimeSpan start = default;
            if (decoder != null)
            {
                var end = TimeSpan.FromMilliseconds(source.Notes.Max(n => n.End));
                start = StartPosition(map.PreviewTime, end);
                map = map with { PreviewTime = 0 };
            }
            var file = await LocalAudio.Prepare(path, extension, decoder, token, start, limit).ConfigureAwait(false);
            return source with { Audio = file, AudioExtension = Path.GetExtension(file), Temporary = true, Chart = map };
        }
    }

    internal async void Start(string dataFolder, Action started, Action<string?> finish)
    {
        var token = stop.Token;
        string failure = chart.Path == null ? "无法播放官网试听片段，请检查网络或换一首试试" : "无法播放本地音频，请检查文件和音频格式";
        void End(string? message = null)
        {
            if (!token.IsCancellationRequested) finish(message);
        }
        timer.Tick += (_, _) => End(Playing ? null : "试听加载超时，请重试");
        timer.Start();
        try
        {
            Uri? uri = OnlineUri(chart);
            if (chart.Path is string path)
            {
                var source = await Task.Run(() => PrepareLocal(ReplaySource.Open(path, chart.ReplayMd5, dataFolder, token), token), token);
                if (token.IsCancellationRequested) { source.Dispose(); return; }
                local = source;
                if (source.Audio == null) { End("这张谱面没有可用的本地音频"); return; }
                uri = new Uri(Path.GetFullPath(source.Audio));
            }
            if (uri == null) { End("这张谱面暂无试听"); return; }
            var audio = player = new MediaPlayer { Volume = .6 };
            audio.MediaFailed += (_, _) => End(failure);
            audio.MediaEnded += (_, _) => End();
            audio.MediaOpened += (_, _) =>
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    if (local != null) audio.Position = StartPosition(local.Chart.PreviewTime, audio.NaturalDuration);
                    audio.Play();
                    Playing = true;
                    timer.Stop();
                    timer.Start();
                    started();
                }
                catch (Exception) { End(failure); }
            };
            audio.Open(uri);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { End(failure); }
    }

    public void Dispose()
    {
        stop.Cancel();
        timer.Stop();
        player?.Close();
        local?.Dispose();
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
