namespace Mania;

internal enum MusicMode { Sequence, Repeat, Single, Shuffle }

// The play queue is a snapshot. Browsing another collection or typing in search cannot change the next song.
internal sealed class MusicQueue
{
    MusicTrack[] tracks = [];
    int[] order = [];
    int index;
    internal MusicMode Mode { get; private set; }
    internal MusicTrack? Current => order.Length == 0 ? null : tracks[order[index]];
    internal int Count => order.Length;
    internal bool From(MusicTrack[] songs) => ReferenceEquals(tracks, songs);

    internal void Start(MusicTrack[] songs, int first)
    {
        tracks = songs;
        order = Enumerable.Range(0, songs.Length).ToArray();
        index = first;
        if (Mode == MusicMode.Shuffle && Count > 1) Shuffle();
    }

    void Shuffle()
    {
        (order[0], order[index]) = (order[index], order[0]);
        index = 0;
        Random.Shared.Shuffle(order.AsSpan(1));
    }

    internal void SetMode(MusicMode mode)
    {
        Mode = mode;
        if (Count > 0) Start(tracks, order[index]);
    }

    internal bool Move(int step, bool ended = false)
    {
        if (Count == 0) return false;
        if (ended && Mode == MusicMode.Single) return true;
        if (ended && Mode == MusicMode.Sequence && index == Count - 1) return false;
        index = (index + step + Count) % Count;
        return true;
    }
}

internal sealed class MusicPlayer : IDisposable
{
    internal readonly MusicQueue Queue = new();
    internal event Action? Changed;
    internal event Action<string>? Error;
    internal MusicTrack? Current => Queue.Current;
    internal bool Playing { get; private set; }
    internal bool Loading { get; private set; }
    internal bool Unavailable { get; private set; }
    internal double Duration => media?.NaturalDuration is { HasTimeSpan: true } d ? d.TimeSpan.TotalSeconds : 0;
    internal double Position => media?.Position.TotalSeconds ?? 0;
    internal double Volume
    {
        get => field;
        set { field = value; if (media != null) media.Volume = value; }
    } = .6;

    readonly DispatcherTimer timeout = new() { Interval = TimeSpan.FromSeconds(30) };
    CancellationTokenSource? opening;
    MediaPlayer? media;
    string? temp;
    int skipsLeft;

    internal MusicPlayer() => timeout.Tick += (_, _) => Failed("加载超时，请检查本地文件");

    internal void Start(MusicTrack[] songs, int first)
    {
        if (first < 0 || first >= songs.Length) return;
        Queue.Start(songs, first);
        Open();
    }

    internal void Move(int step)
    {
        if (Queue.Move(step)) Open();
    }

    internal void Pause()
    {
        if (!Playing) return;
        Playing = false;
        media?.Pause();
        Changed?.Invoke();
    }

    internal void Toggle()
    {
        if (Playing) { Pause(); return; }
        if (!Loading && media == null) { Open(); return; }
        Playing = true;
        if (!Loading) media?.Play();
        Changed?.Invoke();
    }

    internal void Seek(double seconds)
    {
        if (media != null && Duration > 0)
            media.Position = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Duration));
    }

    async void Open(int skips = 0)
    {
        if (Current is not { } song) return;
        Release();
        skipsLeft = skips;
        var token = (opening = new()).Token;
        Loading = Playing = true;
        timeout.Start();
        Changed?.Invoke();
        try
        {
            string path = await Task.Run(() => LocalAudio.Prepare(song.Audio, song.Extension,
                LocalAudio.Decoder(song.Extension), token), token);
            if (token.IsCancellationRequested) { ReplaySource.RemoveTemp(path); return; }
            temp = path;
            var player = media = new MediaPlayer { Volume = Volume };
            player.MediaOpened += (_, _) =>
            {
                if (token.IsCancellationRequested) return;
                timeout.Stop();
                Loading = false;
                if (!player.HasAudio) { Failed("没有可播放的音轨"); return; }
                if (Playing) player.Play();
                Changed?.Invoke();
            };
            player.MediaEnded += (_, _) =>
            {
                if (token.IsCancellationRequested || !Playing) return;
                if (!Queue.Move(1, ended: true)) { Stop(); return; }
                if (Queue.Mode == MusicMode.Single || Queue.Count == 1)
                {
                    player.Position = TimeSpan.Zero;
                    player.Play();
                }
                // Keep listening after an individual file goes missing. Never retry a whole broken queue forever.
                else Open(Math.Min(3, Queue.Count - 1));
            };
            player.MediaFailed += (_, _) =>
            {
                if (!token.IsCancellationRequested)
                    Failed($"无法播放 {song.Format}，请检查文件或安装 FFmpeg");
            };
            player.Open(new Uri(path));
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception) { Failed("无法读取本地音频，请刷新收藏夹或检查 FFmpeg"); }
    }

    void Failed(string message)
    {
        string? title = Current?.Title;
        bool skip = Playing && skipsLeft > 0 && Queue.Mode != MusicMode.Single && Queue.Move(1, ended: true);
        Release();
        if (skip) Open(skipsLeft - 1);
        else
        {
            Unavailable = true;
            Changed?.Invoke();
        }
        Error?.Invoke($"「{title}」{message}");
    }

    void Release()
    {
        timeout.Stop();
        opening?.Cancel();
        opening?.Dispose();
        opening = null;
        media?.Close();
        media = null;
        ReplaySource.RemoveTemp(temp);
        temp = null;
        Loading = Playing = Unavailable = false;
    }

    internal void Stop()
    {
        Release();
        Queue.Start([], 0);
        Changed?.Invoke();
    }

    public void Dispose() => Release();
}
