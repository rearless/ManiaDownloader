using Microsoft.Win32;

namespace Mania;

internal sealed partial class ReplayPage : Grid, IDisposable
{
    readonly MainView owner;
    readonly Session vm;
    readonly Image preview = new() { Stretch = Stretch.Uniform };
    readonly StackPanel entries = Col(), empty;
    readonly TextBlock message = T("", 12), total = T("", 12, Muted), clock = T("00:00 / 00:00", 12, Muted, true);
    readonly TextBlock sound = T("", 12, Muted), selected = T("尚未载入谱面", 15, Light, true);
    readonly TextBox search = Edit();
    readonly Slider position = new() { Name = "ReplayPosition", Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    readonly Slider previewVolume = new() { Name = "PreviewVolume" };
    readonly Button play, export, cancel, track, chart, browse, clear, mute, filter, locate, folder, speed;
    readonly WrapPanel options;
    readonly DockPanel viewer;
    readonly Button wideButton;
    bool wide;
    TimeSpan? lastRenderingTime;
    (int Second, int Total) clockTime = (-1, -1);
    readonly Stopwatch watch = new();
    readonly ScrollViewer list;
    LibraryIndex? displayed;
    ReplayOptions settings = new(Approach: 0);
    ReplayCanvas? canvas;
    ReplayTimeline? timeline;
    WriteableBitmap? frame;
    MediaPlayer? audio;
    Osr? pending;
    string? ffmpeg = ReplayVideo.Locate(), wave, output;
    CancellationTokenSource? operation;
    Task? worker;
    double anchor;
    bool changing, matchedOnly = true, disposed, newLoad, audioReady;
    int shown;
    internal bool Exporting => exports.Count > 0;
    internal ReplayTimeline? Current => timeline;
    internal TimeSpan? AudioPosition => audioReady ? audio?.Position : null;
    internal (double? Music, double? Hits) PreviewLevels => (audio?.Volume, hits?.Volume);

    internal ReplayPage(MainView window, Session session)
    {
        owner = window;
        vm = session;
        Resources.MergedDictionaries.Add(ReplaySettings.SliderStyles());
        var saved = vm.Store.Read("replay-presentation-v1", new ReplayPresentation());
        settings = settings with { Presentation = saved.Valid ? saved : new() };
        Margin = M(24, 20, 24, 20);
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new() { Width = new GridLength(7, GridUnitType.Star) });
        ColumnDefinitions.Add(new() { Width = new GridLength(3, GridUnitType.Star), MinWidth = 263 });
        browse = Hot("打开回放", SelectReplay, "\uE8E5");
        chart = Btn("打开谱面", SelectChart, Soft, Light, "\uE8B7");
        clear = Flat("取消配对", () => { pending = null; Notify("已取消配对"); State(); });
        customize = Btn("自定义画面", () => ShowSettings(true), Soft, Light, "\uE9E9")
            .Tip("选择键道、成绩和分析图等内容，预览与导出使用同一套设置。");
        var header = Dock(Row(T("回放渲染", 23, Light, true), customize.Space(16),
                renderSettings = Flat("渲染设置", () => ShowSettings(), "\uE713").Space(6)),
            Row(clear, chart.Space(8), browse.Space(10))).Space(0, 0, 0, 16);
        SetColumnSpan(header, 2);
        Children.Add(header);

        var icon = I("\uE714", 36, Pink);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        empty = Col(icon, T("拖入 .osr 回放", 21, Light, true).Space(0, 13),
            T("或点击右上角「打开回放」、选择右侧记录", 13, Muted).Space(0, 8),
            T("打开 .osu / .osz 可自动演示谱面", 13, Muted).Space(0, 6));
        foreach (FrameworkElement child in empty.Children) child.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        var screen = new Grid();
        screen.Children.Add(preview);
        screen.Children.Add(empty);
        screen.MouseLeftButtonDown += (_, e) => { if (timeline != null && e.ClickCount == 1) TogglePlay(); };
        play = Btn("播放", TogglePlay, Soft, Light, "\uE768");
        mute = Flat("静音", ToggleMute).Tip("仅切换预览静音，不影响导出");
        var volume = ReplaySettings.Level(previewVolume, "预览音量", vm.Store.Read("replay-preview-volume", 75), value =>
        {
            UpdateVolume();
            if (muted && value > 0) ToggleMute();
        });
        volume.Width = 122;
        volume.ToolTip = "仅调整预览音量。导出音量可在「渲染设置」中调整。";
        position.ValueChanged += (_, _) => { if (!changing && timeline != null) Seek(position.Value); };
        fullscreenButton = Flat("全屏", Fullscreen, "\uE740").Tip("F11 全屏预览，Esc 返回");
        wideButton = Flat("宽屏", ToggleWide, "\uE7F4").Tip("Shift+Tab 隐藏或恢复右侧列表");
        var controls = Dock(position.Space(14, 0, 14), Row(clock, mute.Space(6), volume, wideButton, fullscreenButton), play);
        track = Flat("选音频", PickAudio, "\uE8D6");
        locate = Flat("指定 FFmpeg", PickEncoder);
        var label = Dock(selected, Row(sound, track.Space(4), locate));
        label.Margin = M(0, 10, 0, 3);
        speed = Choice(SpeedLabel(), ["游戏卷速", "标准下落", "快速下落", "慢速下落", "自定义卷速…"], value =>
        {
            if (value == "自定义卷速…") { ShowSettings(); return; }
            settings = settings with { Approach = value switch { "标准下落" => 650, "快速下落" => 450, "慢速下落" => 950, _ => 0 } };
            ChangePresentation(settings.Presentation with { ScrollSpeed = 0 });
        }).Tip("可跟随本机 lazer、选择下落速度，或在渲染设置中自定义卷速。");
        var resolution = Pick(["720p", "1080p", "1440p", "2160p"], i => settings = settings with { Height = new[] { 720, 1080, 1440, 2160 }[i] });
        var frameRate = Pick(["60 fps", "30 fps", "120 fps", "144 fps", "240 fps"], i => settings = settings with { Fps = new[] { 60, 30, 120, 144, 240 }[i] });
        frameRate.MinWidth = 96;
        options = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        options.Children.Add(Row(speed, SkinButton().Space(6)).Space(0, 2, 6, 2));
        options.Children.Add(Row(resolution, frameRate.Space(6)).Space(0, 2, 0, 2));
        export = Hot("导出 MP4", Save, "\uE74E");
        cancel = Btn("取消", () => operation?.Cancel());
        folder = Flat("打开目录", ShowFolder, "\uE8B7");
        message.TextWrapping = TextWrapping.Wrap;
        message.MaxHeight = 58;
        var actions = Dock(options, Row(cancel, export.Space(5)));
        controls.Name = "Playback";
        actions.Name = "ExportOptions";
        var footer = Col(label, controls, Rule().Space(0, 13, 0, 13), actions, ExportStatus(),
            Dock(message, folder).Space(0, 8));
        viewer = Frame(Box(screen, "#13121C", 0, 10), null, footer).Space(0, 0, 17);
        SetRow(viewer, 1);
        Children.Add(viewer);

        filter = Flat("可播放", () => { matchedOnly = !matchedOnly; RefreshList(); });
        var title = Dock(T("本地回放", 16, Light, true), Flat("扫描", () => { if (!vm.Scanning) _ = vm.Scan(); }, "\uE72C"));
        search.ToolTip = "搜索曲名、难度或玩家";
        var prompt = T("曲名、难度或玩家", 12, Muted).Space(9);
        prompt.IsHitTestVisible = false;
        search.TextChanged += (_, _) =>
        {
            prompt.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshList();
        };
        var field = new Grid();
        field.Children.Add(search);
        field.Children.Add(prompt);
        var searchBox = Dock(field, null, I("\uE721", 15).Space(0, 0, 9)).Space(0, 8, 0, 2);
        list = Scroll(entries);
        var right = Box(Frame(list, Col(title, searchBox, Dock(total, filter).Space(0, 3, 0, 6))), Ui.Panel, 15);
        right.Name = "LocalReplays";
        SetRow(right, 1);
        SetColumn(right, 1);
        Children.Add(right);
        AddSkinPanel(right);
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = operation == null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) =>
        {
            if (operation != null || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            string? replay = paths.FirstOrDefault(p => p.EndsWith(".osr", StringComparison.OrdinalIgnoreCase));
            string? map = paths.FirstOrDefault(p => Path.GetExtension(p).ToLowerInvariant() is ".osu" or ".osz");
            if (map != null || replay != null) _ = Open(replay, map);
            else if (paths.Length > 0 && paths.All(p => Path.GetExtension(p).ToLowerInvariant() is ".osk" or ".zip" ||
                Path.GetFileName(p).Equals("skin.ini", StringComparison.OrdinalIgnoreCase))) _ = OpenSkinStack(paths);
            else Notify("请拖入回放、谱面、.osk 或 skin.ini", true);
        };
        vm.Changed += LibraryChanged;
        RefreshList();
        Notify(ffmpeg == null ? "未找到 FFmpeg，可指定 ffmpeg.exe 后导出" : "空格播放或暂停，左右方向键跳转 5 秒");
        State();
    }

    static Button Pick(string[] choices, Action<int> change)
    {
        Button button = null!;
        button = Choice(choices[0], choices, item =>
        {
            ((TextBlock)((StackPanel)button.Content).Children[1]).Text = item;
            change(Array.IndexOf(choices, item));
        });
        return button;
    }
    void LibraryChanged()
    {
        if (disposed) return;
        if (displayed != vm.Index || vm.Scanning != scanning || coverRoot != vm.Config.DataFolder)
        {
            RefreshList();
            if (!vm.Scanning && pending != null && operation == null &&
                ReplaySource.Find(vm.Index, pending.Header.Md5) is string path)
                _ = Open(null, path);
        }
    }

    bool scanning;
    void RefreshList(bool more = false)
    {
        if (displayed != vm.Index || coverRoot != vm.Config.DataFolder)
        {
            ResetCoverIndex();
            more = false;
        }
        displayed = vm.Index;
        scanning = vm.Scanning;
        int skip = more ? shown : 0;
        shown = skip + 30;
        if (!more)
        {
            CancelCoverRows();
            list.ScrollToTop();
            entries.Children.Clear();
        }
        filter.Content = T(matchedOnly ? "仅已配对 ⇄" : "全部记录 ⇄", 12, Pink, true);
        filter.ToolTip = "切换全部记录与已匹配谱面的记录";
        string query = search.Text.Trim();
        int found = 0;
        foreach (var (path, header) in displayed.Replays)
        {
            var map = displayed.ReplayMaps.GetValueOrDefault(header.Md5)?.FirstOrDefault();
            if (matchedOnly && map == null) continue;
            string title = map == null ? "缺少谱面 · " + header.Md5[..8] : $"{map.Keys}K   {map.Title}";
            string info = $"{header.Player}   ·   {header.Score:N0}";
            if (query.Length > 0 && !$"{title} {map?.Artist} {map?.Diff} {info} {header.Md5}".Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            if (++found <= skip || found > shown) continue;
            var b = Btn("", () => _ = Open(path, null), "Transparent", Light, "", 72);
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            string date = header.Ticks > 0 && header.Ticks <= DateTime.MaxValue.Ticks
                ? new DateTime(header.Ticks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "";
            b.Padding = M(2, 2, 6, 2);
            var tile = CoverTile(map);
            if (map != null) pendingCovers.Enqueue((map, tile));
            var details = Col(T(map?.Title ?? title, 13, map == null ? Gold : Light, true),
                Dock(T(map?.Diff ?? "点击选择对应谱面", 11, Muted),
                    T(date.Length >= 10 ? date[5..10] : "", 11, Muted).Space(5)).Space(0, 2),
                Dock(T(header.Player, 12, Muted), T($"{header.Score:N0}", 12, Muted, true).Space(5)).Space(0, 3));
            b.Content = Dock(details, left: tile);
            b.ToolTip = $"{date}\n{map?.Artist}   {title}\n{map?.Diff}\n{info}";
            entries.Children.Add(b);
            entries.Children.Add(Rule());
        }
        if (coverBatch == null && pendingCovers.Count > 0) LoadingCovers = LoadCovers(displayed);
        total.Text = scanning ? "正在扫描…" : $"{found:N0} / {displayed.Replays.Length:N0} 条";
        if (found > shown) entries.Children.Add(Flat("加载更多", () =>
        {
            entries.Children.RemoveAt(entries.Children.Count - 1);
            RefreshList(true);
        }).Space(0, 8));
        if (found == 0) entries.Children.Add(Para(scanning ? "正在查找本机回放…" : query.Length > 0 ? "没有找到匹配的记录" :
            displayed.Replays.Length > 0 ? "没有配对成功的回放。切换到全部记录可手动选谱。" :
            "点击扫描查找本机 lazer 回放，或直接打开 .osr 文件。").Space(4, 10, 4));
    }

    void Notify(string text, bool warning = false)
    {
        message.Text = text;
        message.ToolTip = text;
        message.Foreground = B(warning ? Gold : Muted);
    }
    void State()
    {
        bool idle = operation == null, loaded = timeline != null;
        chart.IsEnabled = browse.IsEnabled = list.IsEnabled = empty.IsEnabled = idle;
        chart.Content = T(pending == null ? "打开谱面" : "补选谱面", 13, Light, true);
        clear.Visibility = pending != null ? Visibility.Visible : Visibility.Collapsed;
        clear.IsEnabled = idle;
        locate.Visibility = ffmpeg == null ? Visibility.Visible : Visibility.Collapsed;
        locate.IsEnabled = idle;
        track.IsEnabled = loaded && idle && ffmpeg != null;
        mute.IsEnabled = (wave != null || effects != null) && idle;
        sound.Text = !loaded ? "" : effects != null ? wave == null ? "仅键音" : "音乐和键音" : wave == null ? "无音频" : "已配音频";
        play.IsEnabled = position.IsEnabled = loaded && idle;
        fullscreenButton.IsEnabled = wideButton.IsEnabled = loaded && idle;
        customize.IsEnabled = renderSettings.IsEnabled = idle;
        options.IsEnabled = idle;
        skinPanel.IsEnabled = idle;
        export.IsEnabled = idle && loaded && ffmpeg != null;
        export.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        cancel.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        folder.Visibility = idle && output != null ? Visibility.Visible : Visibility.Collapsed;
        empty.Visibility = loaded ? Visibility.Collapsed : Visibility.Visible;
    }

    string? Choose(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }
    void SelectReplay()
    {
        if (Choose("打开 mania 回放", "osu!mania 回放|*.osr") is string path) _ = Open(path, null);
    }
    void SelectChart()
    {
        if (Choose("选择谱面或谱包", "osu! 谱面和谱包|*.osu;*.osz") is string path) _ = Open(null, path);
    }
    string? ChooseDifficulty(List<Chart> charts)
    {
        if (charts.Count == 0) throw new InvalidDataException("谱包内没有 mania 难度");
        if (charts.Count == 1) return charts[0].ReplayMd5;
        var dialog = Modal(owner, "选择自动演示难度", 480, 430);
        var rows = Col();
        string? selectedMd5 = null;
        foreach (var candidate in charts.OrderBy(c => c.Keys).ThenBy(c => c.Stars))
        {
            var pick = Btn("", () => { selectedMd5 = candidate.ReplayMd5; dialog.Close(); }, Soft, Light, "", 44);
            pick.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            pick.Content = Dock(T(candidate.Diff, 14, Light, true), T(candidate.Length, 12, Muted),
                T($"{candidate.Keys}K", 13, Pink, true).Space(0, 0, 14));
            rows.Children.Add(pick.Tip(candidate.Title + "  /  " + candidate.Diff).Space(0, 0, 6, 6));
        }
        dialog.Content = Frame(Scroll(rows), T("选择要演示的难度", 18, Light, true).Space(0, 0, 0, 14)).Space(20, 18, 14, 14);
        dialog.ShowDialog();
        return selectedMd5;
    }

    internal void OpenLocal(Chart map)
    {
        if (operation != null) return;
        string? latest = vm.Index.Replays.FirstOrDefault(row => row.Header.Md5 == map.ReplayMd5 && File.Exists(row.Path)).Path;
        _ = Open(latest, map.Path, map.ReplayMd5);
    }
    void PickEncoder()
    {
        if (Choose("指定 FFmpeg", "FFmpeg|ffmpeg.exe") is not string path) return;
        ffmpeg = path;
        State();
        Notify("FFmpeg 已就绪。重新打开回放可自动载入音频。");
    }

    internal async Task Open(string? replayPath, string? chartPath, string? autoMd5 = null)
    {
        if (operation != null || disposed) return;
        Pause();
        using var stop = operation = new CancellationTokenSource();
        output = null;
        ResetPreview();
        State();
        Notify("正在载入回放与谱面…");
        var root = vm.Config.DataFolder;
        if (replayPath != null || autoMd5 != null) pending = null;
        try
        {
            if (replayPath != null)
            {
                var decode = Task.Run(() => Osr.Load(replayPath, stop.Token));
                worker = decode;
                pending = await decode;
                stop.Token.ThrowIfCancellationRequested();
            }
            var replay = pending;
            if (replay != null && chartPath == null) chartPath = ReplaySource.Find(vm.Index, replay.Header.Md5);
            if (chartPath == null)
            {
                Notify(vm.Scanning ? "等待谱库扫描完成，也可以手动补选谱面" :
                    $"未找到对应难度，请补选 .osu / .osz　MD5  {replay?.Header.Md5}", true);
                return;
            }
            if (replay == null && autoMd5 == null && chartPath.EndsWith(".osz", StringComparison.OrdinalIgnoreCase))
            {
                var inspect = Task.Run(() => Archive.Read(chartPath, true, false, stop.Token));
                worker = inspect;
                var choices = await inspect;
                stop.Token.ThrowIfCancellationRequested();
                autoMd5 = ChooseDifficulty(choices);
                if (autoMd5 == null) { Notify("已取消选择"); return; }
            }
            var records = vm.Index.Replays;
            var load = Task.Run(async () =>
            {
                using var source = ReplaySource.Open(chartPath, replay?.Header.Md5 ?? autoMd5, root, stop.Token, visuals: true);
                var t = new ReplayTimeline(source, replay, scenes: true)
                {
                    Rivals = records.Select(r => r.Header).Where(h => h.Md5 == source.Chart.ReplayMd5 && h.Ticks != replay?.Header.Ticks)
                        .OrderByDescending(h => h.Score).Take(4).ToArray()
                };
                string? prepared = null, problem = null;
                if (source.Audio != null && ffmpeg != null)
                {
                    try { prepared = await ReplayVideo.PrepareAudio(ffmpeg, source.Audio, t, stop.Token); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { problem = ex.Message; }
                }
                return (t, prepared, problem);
            });
            worker = load;
            var (data, path, error) = await load;
            if (stop.IsCancellationRequested) ReplaySource.RemoveTemp(path);
            stop.Token.ThrowIfCancellationRequested();
            timeline = data;
            pending = null;
            if (path != null) AttachAudio(path);
            string? skinNotice = await RestoreSkin(root, data.Chart.Keys, stop.Token);
            await LoadHits(stop.Token);
            selected.Text = $"{data.Chart.Keys}K  ·  {data.Chart.Title}  /  {data.Chart.Diff}";
            selected.ToolTip = selected.Text;
            position.Maximum = PlaybackLength;
            newLoad = true;
            NewCanvas();
            Seek(timeline.Intro - StartOffset + 1100, true);
            string notice = wave != null ? $"{data.Judge.Label} 重算   ·   空格播放   ·   F11 全屏" +
                (settings.Presentation.Shows(ReplayPart.Results) ? "   ·   End 跳至结算" : "") :
                error != null ? $"音频不可用，可重新选择  {error}" :
                ffmpeg == null ? "未找到 FFmpeg，当前为静音预览" :
                effects != null ? "当前只有键音。可点「选音频」添加音乐。" : "没有找到音频，可手选本地音频或导出静音视频";
            bool rewound = replay?.Rewound == true;
            Notify((skinNotice ?? "") + (rewound ? "回放中有时间回退，重叠段采用后一次按键。 " : "") + notice, wave == null || rewound || skinNotice != null);
        }
        catch (OperationCanceledException) { ResetPreview(); Notify("已取消载入"); }
        catch (Exception e)
        {
            Notify(timeline == null ? "无法载入  " + e.Message : "音频不可用，可静音预览或重选音频  " + e.Message, true);
        }
        finally { operation = null; worker = null; State(); }
    }

    void ResetPreview()
    {
        ReleaseHits();
        muted = false;
        ReleaseAudio();
        timeline = null;
        if (wide) ToggleWide();
        selected.Text = "尚未载入谱面";
        canvas?.Dispose();
        canvas = null;
        ReleaseSkin();
        UpdateSkinName();
        preview.Source = frame = null;
        clock.Text = "00:00 / 00:00";
        clockTime = (-1, -1);
        position.Value = 0;
    }
    string SpeedLabel() => settings.Presentation.ScrollSpeed > 0 ? $"卷速 {settings.Presentation.ScrollSpeed:0.#}" :
        settings.Approach switch
        {
            650 => "标准下落", 450 => "快速下落", 950 => "慢速下落",
            _ => settings.Profile.ScrollSpeed is double value ? $"卷速 {value:0.#}" : "游戏卷速"
        };

    void NewCanvas()
    {
        ((TextBlock)((StackPanel)speed.Content).Children[1]).Text = SpeedLabel();
        if (timeline == null) return;
        int width = full != null ? 1920 : wide ? 1280 : 960, height = width * 9 / 16;
        canvas?.Dispose();
        canvas = new ReplayCanvas(timeline, width, height, settings);
        frame = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        preview.Source = frame;
        Paint(position.Value);
    }
    void Paint(double ms)
    {
        if (canvas == null || frame == null || timeline == null) return;
        canvas.Draw(StartOffset + ms);
        frame.WritePixels(new Int32Rect(0, 0, frame.PixelWidth, frame.PixelHeight), canvas.Pixels, canvas.Size, canvas.Stride);
        var time = ((int)(ms / 1000), (int)(PlaybackLength / 1000));
        if (clockTime != time)
        {
            clockTime = time;
            clock.Text = ReplayTimeline.Clock(ms) + " / " + ReplayTimeline.Clock(PlaybackLength);
        }
        changing = true;
        position.Value = ms;
        changing = false;
    }
    void ReleaseAudio()
    {
        audioReady = false;
        audio?.Close();
        audio = null;
        if (!exports.Any(job => job.Audio == wave)) ReplaySource.RemoveTemp(wave);
        wave = null;
        mute.Content = T(muted ? "开声" : "静音", 13, Muted);
    }
    void AttachAudio(string file)
    {
        ReleaseAudio();
        wave = file;
        var player = audio = new MediaPlayer { Volume = MusicLevel, IsMuted = muted };
        player.MediaOpened += (_, _) =>
        {
            if (player != audio) return;
            audioReady = true;
            SyncAudio(position.Value, true);
        };
        player.MediaFailed += (_, _) =>
        {
            if (player != audio) return;
            audioReady = false;
            Notify("系统无法预览音频，视频仍将包含音频", true);
        };
        player.Open(new Uri(file));
    }
    async void PickAudio()
    {
        if (Choose("为本次回放选择音频", "音频文件|*.mp3;*.ogg;*.wav;*.flac;*.m4a;*.opus") is not string path) return;
        Pause();
        using var stop = operation = new CancellationTokenSource();
        State();
        Notify("正在载入音频…");
        try
        {
            var prepare = ReplayVideo.PrepareAudio(ffmpeg!, path, timeline!, stop.Token);
            worker = prepare;
            string file = await prepare;
            if (stop.IsCancellationRequested) ReplaySource.RemoveTemp(file);
            stop.Token.ThrowIfCancellationRequested();
            AttachAudio(file);
            Notify("已选择  " + Path.GetFileName(path));
        }
        catch (OperationCanceledException) { Notify("已取消"); }
        catch (Exception e) { Notify("音频载入失败  " + e.Message, true); }
        finally { operation = null; worker = null; State(); }
    }
    void ToggleMute()
    {
        muted = !muted;
        if (audio != null) audio.IsMuted = muted;
        if (hits != null) hits.IsMuted = muted;
        mute.Content = T(muted ? "开声" : "静音", 13, Muted);
    }
    internal void Pause()
    {
        CompositionTarget.Rendering -= RenderPlayback;
        lastRenderingTime = null;
        watch.Stop();
        audio?.Pause();
        hits?.Pause();
        play.Content = Row(I("\uE768", 15, Light), T("播放", 13, Light, true).Space(7));
    }
    internal void TogglePlay()
    {
        if (timeline == null || operation != null) return;
        if (watch.IsRunning) { Pause(); return; }
        owner.PauseMusic();
        if (newLoad || position.Value >= PlaybackLength) Seek(0);
        anchor = position.Value;
        watch.Restart();
        CompositionTarget.Rendering += RenderPlayback;
        SyncAudio(anchor, true);
        play.Content = Row(I("\uE769", 15, Light), T("暂停", 13, Light, true).Space(7));
    }
    void RenderPlayback(object? sender, EventArgs e)
    {
        // WPF can raise Rendering more than once for the same presentation.
        // Use it only for pacing. The replay clock must survive missed refreshes.
        if (!watch.IsRunning || timeline == null || e is not RenderingEventArgs render ||
            lastRenderingTime == render.RenderingTime) return;
        lastRenderingTime = render.RenderingTime;
        double ms = anchor + watch.Elapsed.TotalMilliseconds;
        if (ms >= PlaybackLength) { Pause(); ms = PlaybackLength; }
        else SyncAudio(ms, false);
        Paint(ms);
    }
    internal void Seek(double ms, bool initial = false)
    {
        if (timeline == null) return;
        newLoad = initial;
        anchor = Math.Clamp(ms, 0, PlaybackLength);
        if (watch.IsRunning) watch.Restart();
        SyncAudio(anchor, true);
        Paint(anchor);
    }
    internal void HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && skinPanel.Visibility == Visibility.Visible)
        {
            CloseSkins();
            e.Handled = true;
            return;
        }
        if (operation != null || Keyboard.FocusedElement is TextBox) return;
        if (full == null && e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (!e.IsRepeat) ShowSettings();
            return;
        }
        if (timeline == null) return;
        if (previewVolume.IsKeyboardFocusWithin && e.Key is Key.Left or Key.Right or Key.Home or Key.End) return;
        if (e.Key == Key.Space) { if (!e.IsRepeat) TogglePlay(); }
        else if (e.Key is Key.Left or Key.Right) Seek(position.Value + (e.Key == Key.Left ? -1 : 1) *
            (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1000 : 5000));
        else if (e.Key == Key.Home) Seek(timeline.Intro - StartOffset);
        else if (e.Key == Key.End) Seek(settings.Presentation.Shows(ReplayPart.Results) ? timeline.Results - StartOffset + 550 : PlaybackLength);
        else if (e.Key == Key.F11) { if (!e.IsRepeat) Fullscreen(); }
        else if (full == null && (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.Shift || e.Key == Key.Escape && wide))
        {
            if (!e.IsRepeat) ToggleWide();
        }
        else if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && !e.IsRepeat)
            ChangePresentation(settings.Presentation with { Parts = settings.Presentation.Parts ^ ReplayPart.Standings });
        else return;
        e.Handled = true;
    }

    async void Save()
    {
        if (timeline == null || ffmpeg == null || operation != null) return;
        var name = $"{timeline.Chart.Title} - {timeline.Player}";
        var dialog = new SaveFileDialog
        {
            Title = "导出回放视频", Filter = "MP4 视频|*.mp4", DefaultExt = ".mp4", OverwritePrompt = true,
            FileName = string.Concat(name.Take(100).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c))
        };
        if (dialog.ShowDialog(owner) == true) await ExportTo(dialog.FileName);
    }
    void ShowFolder()
    {
        if (output != null && Path.GetDirectoryName(output) is string dir && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CancelCoverRows();
        ResetCoverIndex();
        full?.Close();
        readingSkins?.Cancel();
        vm.Changed -= LibraryChanged;
        Pause();
        operation?.Cancel();
        StopExports();
        try { worker?.Wait(TimeSpan.FromSeconds(4)); } catch (AggregateException) { }
        ResetPreview();
        vm.Store.Save("replay-preview-volume", (int)previewVolume.Value);
    }
}
