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
        layout.Content = Row(I("\uE70D", 15, Light), T(LayoutNames[(int)next.Layout], 13, Light, true).Space(7));
        if (timeline == null) return;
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
            var player = hits = new MediaPlayer { Volume = .75, IsMuted = muted };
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
        var dlg = Modal(owner, "回放渲染设置", 552, 655);
        var p = settings.Presentation;
        var rules = timeline?.Judge.Rules ?? ReplayRules.Stable;
        var body = Col();
        void Field(string label, FrameworkElement control)
        {
            control.Width = 176;
            body.Children.Add(Dock(T(label, 14, Light), control).Space(0, 0, 6, 9));
        }
        Button Select(string[] values, int index, Action<int> set)
        {
            Button button = null!;
            button = Choice(values[index], values, value =>
            {
                button.Content = Row(I("\uE70D", 14, Light), T(value, 13, Light, true).Space(7));
                set(Array.IndexOf(values, value));
            });
            return button;
        }
        Button Toggle(bool value, Action<bool> set) => Select(["开启", "关闭"], value ? 0 : 1, i => set(i == 0));
        var mode = Select(["ScoreV1", "ScoreV2", "lazer"], (int)rules, i => rules = (ReplayRules)i);
        mode.IsEnabled = timeline != null;
        Field("本次回放的计分规则", mode);
        body.Children.Add(Para("打开时跟随回放。重算结果可能与原记录有差异。").Space(0, 0, 0, 12));
        Field("游戏画面 · 片头和结算", Toggle(p.Scenes, v => p = p with { Scenes = v }));
        Field("游戏画面 · 本地排行榜", Toggle(p.Standings, v => p = p with { Standings = v }));
        Field("游戏画面 · 判定偏差条", Toggle(p.Meter, v => p = p with { Meter = v }));
        Field("皮肤键音（有音效文件时）", Toggle(p.Hitsounds, v => p = p with { Hitsounds = v }));
        var brightness = Edit(p.Brightness < 0 ? "自动" : p.Brightness.ToString());
        var delay = Edit(p.AudioDelay.ToString());
        var bitrate = Edit(p.Mbps.ToString());
        Field("背景亮度（0–100 或「自动」）", brightness);
        Field("音乐偏移（±1000 ms，正值延后）", delay);
        body.Children.Add(Rule().Space(0, 6, 6, 14));
        Field("H.264 编码器", Select(["自动", "NVIDIA NVENC", "Intel QSV", "AMD AMF", "CPU · x264"],
            (int)p.Encoder, i => p = p with { Encoder = (VideoEncoder)i }));
        Field("码率（0 自动，1–200 Mbps）", bitrate);
        body.Children.Add(Para("自动模式依次试用 NVENC、QSV、AMF，均不可用时使用 CPU。").Space(0, 2, 0, 8));
        var warning = T("", 12, Gold);
        bool apply = false;
        var save = Hot("应用", () =>
        {
            int b = -1;
            if ((brightness.Text.Trim() is not ("" or "自动") && (!int.TryParse(brightness.Text, out b) || b is < 0 or > 100)) ||
                !int.TryParse(delay.Text, out int d) || d is < -1000 or > 1000 ||
                !int.TryParse(bitrate.Text, out int mbps) || mbps is < 0 or > 200)
            {
                warning.Text = "请按标注范围填写";
                return;
            }
            p = p with { Brightness = b, AudioDelay = d, Mbps = mbps };
            apply = true;
            dlg.Close();
        }, "\uE73E");
        dlg.Content = Frame(Scroll(body), T("渲染设置", 21, Light, true).Space(0, 0, 0, 16),
            Dock(warning, Row(Flat("取消", dlg.Close), save.Space(8))).Space(0, 8)).Space(22, 18, 20, 18);
        dlg.ShowDialog();
        if (!apply || disposed) return;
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
