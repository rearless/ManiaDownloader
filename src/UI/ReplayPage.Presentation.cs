namespace Mania;

internal sealed partial class ReplayPage
{
    static readonly string[] LayoutNames = ["经典游戏", "现代游戏", "回放分析", "纯键道", "沉浸回放"];
    readonly Button fullscreenButton, renderSettings;
    Button layout = null!;
    Window? full;
    bool delayed;
    MediaPlayer? hits;
    string? effects;
    bool hitsReady, muted;
    double StartOffset => timeline == null ? 0 : settings.Presentation.Start(timeline);
    double PlaybackLength => timeline == null ? 0 : settings.Presentation.Length(timeline);
    double MusicLevel => previewVolume.Value * settings.Presentation.MusicVolume / 10000;
    double HitLevel => previewVolume.Value * settings.Presentation.HitVolume / 10000;

    void UpdateVolume()
    {
        if (audio != null) audio.Volume = MusicLevel;
        if (hits != null) hits.Volume = HitLevel;
    }

    Button LayoutButton()
    {
        layout = Choice(LayoutNames[(int)settings.Presentation.Layout], [LayoutNames[^1], .. LayoutNames[..^1]], value =>
            ChangePresentation(settings.Presentation with { Layout = (ReplayLayout)Array.IndexOf(LayoutNames, value) }));
        return layout.Tip("切换游戏、分析或纯键道画面。预览和导出同步切换。");
    }

    internal void ChangePresentation(ReplayPresentation next)
    {
        if (operation != null || disposed) return;
        double time = StartOffset + position.Value;
        settings = settings with { Presentation = next };
        vm.Store.Save("replay-presentation-v1", next);
        UpdateVolume();
        layout.Content = Row(I("\uE70D", 15, Light), T(LayoutNames[(int)next.Layout], 13, Light, true).Space(7));
        if (timeline == null) { NewCanvas(); return; }
        changing = true;
        position.Maximum = PlaybackLength;
        changing = false;
        NewCanvas();
        Seek(time - StartOffset, newLoad);
        Notify($"{LayoutNames[(int)next.Layout]}   ·   {timeline.Judge.Label} 重算   ·   F11 全屏");
    }

    double checkAudioAt;
    void SyncAudio(double elapsed, bool seek)
    {
        // MediaPlayer.Position may wait for the media thread. Check drift a few
        // times per second, except when seeking or waiting to start delayed music.
        if (!seek && !delayed && elapsed < checkAudioAt) return;
        checkAudioAt = elapsed + 250;
        if (hitsReady && hits != null)
        {
            double position = StartOffset + elapsed;
            if (seek || watch.ElapsedMilliseconds > 250 && Math.Abs(hits.Position.TotalMilliseconds - position) > 100)
                hits.Position = TimeSpan.FromMilliseconds(position);
            if (seek && watch.IsRunning) hits.Play();
        }
        if (!audioReady || audio == null) return;
        double time = StartOffset + elapsed - settings.Presentation.AudioDelay;
        if (time < 0)
        {
            if (seek || !delayed) { audio.Pause(); audio.Position = TimeSpan.Zero; }
            delayed = true;
            return;
        }
        if (seek || delayed || (watch.ElapsedMilliseconds > 250 && Math.Abs(audio.Position.TotalMilliseconds - time) > 100))
            audio.Position = TimeSpan.FromMilliseconds(time);
        if ((seek || delayed) && watch.IsRunning) audio.Play();
        delayed = false;
    }

    void ReleaseHits()
    {
        hits?.Close();
        hits = null;
        hitsReady = false;
        if (!exports.Any(job => job.Hits == effects)) ReplaySource.RemoveTemp(effects);
        effects = null;
    }

    async Task LoadHits(CancellationToken ct)
    {
        ReleaseHits();
        if (timeline == null || ffmpeg == null || !settings.Presentation.Hitsounds || settings.Skin?.HitSound is not { } clip) return;
        var current = timeline;
        try
        {
            var job = Task.Run(() => ReplayVideo.PrepareHits(ffmpeg, current, clip, ct), ct);
            worker = job;
            string? path = await job;
            if (ct.IsCancellationRequested) ReplaySource.RemoveTemp(path);
            ct.ThrowIfCancellationRequested();
            if (path == null) return;
            effects = path;
            var player = hits = new MediaPlayer { Volume = HitLevel, IsMuted = muted };
            player.MediaOpened += (_, _) =>
            {
                if (hits != player) return;
                hitsReady = true;
                SyncAudio(position.Value, true);
            };
            player.MediaFailed += (_, _) => { if (hits == player) hitsReady = false; };
            player.Open(new Uri(path));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Debug.WriteLine(e.Message);
            ReleaseHits();
        }
    }

    void ToggleWide()
    {
        if (skinPanel.Visibility == Visibility.Visible) CloseSkins();
        wide = !wide;
        localPanel.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        SetColumnSpan(viewer, wide ? 2 : 1);
        viewer.Margin = M(0, 0, wide ? 0 : 17, 0);
        wideButton.Content = Row(I(wide ? "\uE8FD" : "\uE7F4", 14, Muted), T(wide ? "列表" : "宽屏", 13, Muted).Space(6));
        NewCanvas();
    }

    void Fullscreen()
    {
        if (full != null) { full.Close(); return; }
        if (timeline == null || operation != null) return;
        var display = new Image { Stretch = Stretch.Uniform };
        display.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Source") { Source = preview });
        var window = full = new Window
        {
            Owner = owner, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, Background = Brushes.Black,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowState = owner.ShowInTaskbar ? WindowState.Maximized : WindowState.Normal,
            Content = display, Opacity = owner.ShowInTaskbar ? 1 : 0, ShowActivated = owner.ShowInTaskbar
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; window.Close(); }
            else HandleKey(e);
        };
        window.MouseLeftButtonDown += (_, _) => TogglePlay();
        window.Closed += (_, _) =>
        {
            full = null;
            window.Content = null;
            if (!disposed) NewCanvas();
        };
        NewCanvas();
        window.ShowDialog();
    }

    internal async Task ChangeRules(ReplayRules rules)
    {
        if (timeline == null || operation != null || disposed || timeline.Judge.Rules == rules) return;
        Pause();
        using var stop = operation = new CancellationTokenSource();
        State();
        var old = timeline;
        try
        {
            var job = Task.Run(() => new ReplayTimeline(old.Source, old.Recording, rules, scenes: true)
                { Rivals = old.Rivals }, stop.Token);
            worker = job;
            var updated = await job;
            stop.Token.ThrowIfCancellationRequested();
            timeline = updated;
            await LoadHits(stop.Token);
            NewCanvas();
            Notify($"已按 {updated.Judge.Label} 重新判定。下次载入将跟随回放。");
        }
        catch (OperationCanceledException) { Notify("已取消重算"); }
        catch (Exception e) { Notify("无法重算  " + e.Message, true); }
        finally { worker = null; operation = null; State(); }
    }

    async void ShowSettings()
    {
        if (operation != null) return;
        Pause();
        var dialog = new ReplaySettings(settings, timeline, StartOffset + position.Value);
        if (!dialog.Show(owner) || disposed) return;
        var p = dialog.Value;
        var rules = dialog.Rules;
        settings = settings with { Approach = dialog.Approach };
        bool reload = p.Hitsounds != settings.Presentation.Hitsounds && timeline?.Judge.Rules == rules;
        ChangePresentation(p);
        if (reload)
        {
            using var stop = operation = new CancellationTokenSource();
            State();
            try { await LoadHits(stop.Token); }
            catch (OperationCanceledException) { Notify("已取消载入键音"); }
            finally { worker = null; operation = null; State(); }
        }
        await ChangeRules(rules);
    }
}
