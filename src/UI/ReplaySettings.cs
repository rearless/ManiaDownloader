namespace Mania;

// Edit a local copy. Only Apply replaces the page's presentation and playback options.
internal sealed class ReplaySettings(ReplayOptions original, ReplayTimeline? timeline, double elapsed)
{
    internal ReplayPresentation Value { get; private set; } = original.Presentation;
    internal int Approach { get; private set; } = original.Approach;
    internal ReplayRules Rules { get; private set; } = timeline?.Judge.Rules ?? ReplayRules.Stable;
    readonly Dictionary<ReplayPart, string> labels = new() { [ReplayPart.Track] = "键道整体" };

    internal static ResourceDictionary SliderStyles() => new()
    {
        Source = new Uri("/ManiaDownloader;component/UI/PlaybackSliders.xaml", UriKind.Relative)
    };

    internal static DockPanel Level(Slider slider, string label, double value, Action<double> change, bool speed = false)
    {
        slider.Minimum = speed ? 1 : 0;
        slider.Maximum = speed ? 40 : 100;
        slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
        slider.IsSnapToTickEnabled = true;
        slider.SmallChange = slider.TickFrequency = speed ? .1 : 1;
        slider.LargeChange = speed ? 1 : 5;
        slider.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        string Readout() => speed ? $"{slider.Value:0.#}" : $"{slider.Value:0}%";
        var readout = T(Readout(), 12, Muted, true);
        readout.Width = 39;
        readout.TextAlignment = TextAlignment.Right;
        slider.ValueChanged += (_, _) =>
        {
            readout.Text = Readout();
            change(Math.Round(slider.Value, speed ? 1 : 0));
        };
        return Dock(slider, readout);
    }

    static DockPanel Field(string label, FrameworkElement control, double width = 184)
    {
        control.Width = width;
        return Dock(T(label, 13, Light), control).Space(0, 0, 0, 8);
    }

    static CheckBox Check(string label, bool value, Action<bool> changed)
    {
        var check = new CheckBox { Content = T(label, 13), IsChecked = value, VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        System.Windows.Automation.AutomationProperties.SetName(check, label);
        check.Click += (_, _) => changed(check.IsChecked == true);
        return check;
    }

    static ReplayTimeline Example()
    {
        var chart = new Chart { Keys = 4, Title = "Mania", Artist = "4K", Diff = "示例谱面", Bpm = 150, Od = 7, Ln = 20 };
        using var source = new ReplaySource(chart, [
            new(1000, 0, 1000), new(1200, 3, 1200), new(1400, 1, 2100), new(1600, 2, 1600),
            new(1800, 0, 1800), new(2000, 3, 2000), new(2200, 2, 2200), new(2400, 1, 2400)
        ], null);
        return new ReplayTimeline(source, null, scenes: true);
    }

    StackPanel Elements(Action<ReplayPart> redraw)
    {
        var panel = Col();
        var checks = new Dictionary<ReplayPart, CheckBox>();
        var bars = Check("条形音符", Value.BarNotes, on =>
        {
            Value = Value with { BarNotes = on };
            redraw(ReplayPart.Notes);
        }).Tip("仅影响内置皮肤。自装皮肤沿用自己的音符贴图。");
        bars.IsEnabled = original.Skin == null;
        ToolTipService.SetShowOnDisabled(bars, true);

        void Select(ReplayPart selection)
        {
            Value = Value with { Parts = selection, BarNotes = selection == ReplayPart.Track && Value.BarNotes };
            foreach (var (part, check) in checks) check.IsChecked = Value.Shows(part);
            bars.IsChecked = Value.BarNotes;
            redraw(ReplayPart.None);
        }
        System.Windows.Controls.Primitives.UniformGrid Group(string title, params (ReplayPart Part, string Label)[] items)
        {
            var heading = T(title, 15, Light, true);
            if (panel.Children.Count == 0)
                panel.Children.Add(Dock(heading, Row(
                    Flat("只留键道", () => Select(ReplayPart.Track)).Tip("隐藏背景、成绩、分析、片头和结算，保留键道和音符。"),
                    Flat("恢复默认", () => Select(ReplayPart.Default)).Tip("恢复默认勾选，不改变亮度、透明度、卷速和音量。"))));
            else
            {
                panel.Children.Add(Rule().Space(0, 10, 0, 10));
                panel.Children.Add(heading);
            }
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
            foreach (var (part, label) in items)
            {
                labels[part] = label;
                var check = Check(label, Value.Shows(part), on =>
                {
                    Value = Value with { Parts = on ? Value.Parts | part : Value.Parts & ~part };
                    redraw(part);
                });
                check.Height = 31;
                checks.Add(part, check);
                grid.Children.Add(check);
            }
            panel.Children.Add(grid.Space(0, 5));
            return grid;
        }
        Group("键道与背景", (ReplayPart.Background, "谱面背景"), (ReplayPart.Lanes, "键道底色"), (ReplayPart.Edges, "两侧边框"),
            (ReplayPart.Keys, "底部按键"), (ReplayPart.Line, "判定线"), (ReplayPart.Lights, "按键特效"),
            (ReplayPart.Notes, "音符和长条")).Children.Add(bars);
        Group("游玩数据", (ReplayPart.Score, "分数"), (ReplayPart.Accuracy, "准确率 ACC"), (ReplayPart.Progress, "歌曲进度"),
            (ReplayPart.Combo, "连击数字"), (ReplayPart.Judgement, "判定提示"), (ReplayPart.Counts, "判定次数"),
            (ReplayPart.Health, "血量条"), (ReplayPart.Meter, "判定偏差条"), (ReplayPart.Standings, "本地排行榜"));
        var styles = Row();
        void CountStyles()
        {
            styles.Children.Clear();
            foreach (var (label, style) in new[] { ("竖排列表", ReplayCountStyle.List), ("双排直显", ReplayCountStyle.Grid),
                ("双排滚动", ReplayCountStyle.RollingGrid) })
                styles.Children.Add(Toggle(label, Value.CountStyle == style, () =>
                {
                    Value = Value with { CountStyle = style };
                    CountStyles();
                    redraw(ReplayPart.Counts);
                }).Space(5));
        }
        CountStyles();
        styles.SetBinding(UIElement.IsEnabledProperty, new System.Windows.Data.Binding(nameof(CheckBox.IsChecked))
            { Source = checks[ReplayPart.Counts] });
        panel.Children.Add(Dock(T("判定次数样式", 13), styles).Space(0, 6, 0, 2));
        Group("游玩信息", (ReplayPart.Song, "曲名和难度"), (ReplayPart.Mods, "键数和模组"),
            (ReplayPart.Player, "玩家名"), (ReplayPart.Rules, "计分规则"));
        Group("右侧分析", (ReplayPart.Record, "回放记录"), (ReplayPart.Offsets, "按下偏差"), (ReplayPart.Density, "密度图"));
        checks[ReplayPart.Record].ToolTip = "显示原始成绩。自动演示时显示谱面数据。";
        Group("独立片段", (ReplayPart.Intro, "曲目片头"), (ReplayPart.Results, "成绩结算"));
        return panel;
    }

    StackPanel Visuals(Action draw)
    {
        var profile = original.Profile;
        var panel = Col();

        void Follow(string label, string name, bool auto, double current, double game, Action<double?> set, bool speed = false)
        {
            var slider = new Slider { Name = name };
            bool resetting = false;
            var follow = Check("跟随游戏", auto, on =>
            {
                resetting = true;
                if (on) slider.Value = game;
                resetting = false;
                set(on ? null : slider.Value);
                draw();
            });
            var level = Level(slider, label, current, v =>
            {
                if (resetting) return;
                follow.IsChecked = false;
                set(v);
                draw();
            }, speed);
            panel.Children.Add(Dock(level.Space(12, 0, 15), follow, T(label, 13)).Space(0, 0, 0, 9));
        }
        Follow("背景亮度", "Brightness", Value.Brightness < 0, original.Brightness, profile.Brightness,
            v => Value = Value with { Brightness = (int?)v ?? -1 });
        double gameSpeed = profile.ScrollSpeed ?? original.SpeedFor(650);
        double speed = Value.ScrollSpeed > 0 ? Value.ScrollSpeed : Approach > 0 ? original.SpeedFor(Approach) : gameSpeed;
        Follow("下落卷速", "ScrollSpeed", Value.ScrollSpeed == 0 && Approach == 0, speed, gameSpeed, v =>
        {
            Approach = 0;
            Value = Value with { ScrollSpeed = v ?? 0 };
        }, true);

        panel.Children.Add(Rule().Space(0, 5, 0, 13));
        panel.Children.Add(Dock(T("透明度", 16, Light, true), T("0% 原样显示    100% 隐藏", 12, Muted)).Space(0, 0, 0, 9));
        void Opacity(string label, string name, int amount, Action<int> set)
        {
            var level = Level(new() { Name = name }, label, amount, v => { set((int)v); draw(); });
            panel.Children.Add(Field(label, level, 218));
        }
        Opacity("键道底色", "LaneTransparency", Value.LaneTransparency, v => Value = Value with { LaneTransparency = v });
        Opacity("游玩信息、统计与分析", "HudTransparency", Value.HudTransparency, v => Value = Value with { HudTransparency = v });
        Opacity("连击数字", "ComboTransparency", Value.ComboTransparency, v => Value = Value with { ComboTransparency = v });
        Opacity("判定提示", "JudgementTransparency", Value.JudgementTransparency, v => Value = Value with { JudgementTransparency = v });
        panel.Children.Add(Para("片头和结算单独开关，保留各自的曲目和玩家信息。"));
        return panel;
    }

    internal bool Show(Window owner, bool elements)
    {
        var dialog = Modal(owner, "回放录制设置", 1040, 796);
        dialog.MinWidth = Math.Min(844, SystemParameters.WorkArea.Width);
        dialog.Resources.MergedDictionaries.Add(SliderStyles());
        var preview = new Image { Name = "SettingsPreview", Stretch = Stretch.Uniform };
        var viewport = new Grid { MaxHeight = 280, HorizontalAlignment = HorizontalAlignment.Center };
        viewport.Children.Add(preview);
        var frame = new WriteableBitmap(640, 360, 96, 96, PixelFormats.Bgra32, null);
        var current = timeline ?? Example();
        using var largeCover = ReplayCanvas.LoadCover(current, 1280, 720);
        using var cover = largeCover.Resize(largeCover.Info.WithSize(640, 360), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear));
        // Sample a nearby hit even when playback is paused on the title or results.
        int index = timeline == null ? current.Judge.Events.Length / 2 :
            Math.Max(0, current.Judge.At(current.Start + elapsed * current.Rate).Judged - 1);
        double sample = (current.Judge.Events[index].Time - current.Start) / current.Rate + 65;
        var scenes = Row();
        var hint = T("", 12, Gold);
        ReplayPart scene = ReplayPart.None;
        bool expanded = false;
        ReplayCanvas? surface = null;
        var countTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var countWatch = new Stopwatch();
        double countAge = ReplayCanvas.CountRollMs;
        void Reposition(ReplayPart part, ReplayPlacement? position)
        {
            var placements = Value.Positions;
            Value = Value with { Positions = position is { } p ? placements.SetItem(part, p) :
                part == ReplayPart.None ? placements.Clear() : placements.Remove(part) };
            Paint();
        }
        ReplayEditor editor = null!;
        editor = new ReplayEditor(labels, Reposition);
        viewport.Children.Add(editor);
        // A drag only changes transforms. Keep the decoded cover and drawing surface for the whole gesture.
        void Paint()
        {
            if (surface == null) return;
            double time = scene switch
            {
                ReplayPart.Intro => current.Intro / 2,
                ReplayPart.Results => current.Results + 950,
                _ => sample
            };
            surface.CountPreviewAge = countAge;
            surface.Draw(time, editor.Regions, Value.Positions);
            frame.WritePixels(new Int32Rect(0, 0, frame.PixelWidth, frame.PixelHeight), surface.Pixels, surface.Size, surface.Stride);
            editor.Refresh(Value);
        }
        countTimer.Tick += (_, _) =>
        {
            countAge = Math.Min(countWatch.Elapsed.TotalMilliseconds, ReplayCanvas.CountRollMs);
            if (countAge >= ReplayCanvas.CountRollMs) countTimer.Stop();
            Paint();
        };
        void Draw()
        {
            var options = original with { Presentation = Value, Approach = Approach };
            bool transparent = Value.HudTransparency == 100 && Value.Shows(ReplayPart.Hud) ||
                Value.ComboTransparency == 100 && Value.Shows(ReplayPart.Combo) ||
                Value.JudgementTransparency == 100 && Value.Shows(ReplayPart.Judgement) ||
                Value.LaneTransparency == 100 && Value.Shows(ReplayPart.Lanes);
            hint.Text = scene != ReplayPart.None ? "" :
                transparent ? "部分已勾选的内容透明度为 100%，调低透明度后即可显示。" :
                Value.Shows(ReplayPart.Background) && options.Brightness == 0 ? "游玩时背景亮度为 0%，调高亮度即可看到背景。" : "";
            surface?.Dispose();
            surface = new ReplayCanvas(current, frame.PixelWidth, frame.PixelHeight, options, expanded ? largeCover : cover);
            preview.Source = frame;
            Paint();
        }
        void Preview(ReplayPart part)
        {
            countTimer.Stop();
            bool roll = part == ReplayPart.Counts && Value.Shows(part) && Value.CountStyle == ReplayCountStyle.RollingGrid;
            countAge = roll ? 0 : ReplayCanvas.CountRollMs;
            scene = (part & ReplayPart.Scenes) != 0 && Value.Shows(part) ? part : ReplayPart.None;
            scenes.Children.Clear();
            foreach (var (slot, label) in new[] { (ReplayPart.Intro, "片头"), (ReplayPart.None, "游玩"), (ReplayPart.Results, "结算") })
                scenes.Children.Add(Toggle(label, slot == scene, () => Preview(slot))
                    .EnabledWhen(slot == ReplayPart.None || Value.Shows(slot), "先在画面元素中开启此片段").Space(5));
            Draw();
            if (roll)
            {
                countWatch.Restart();
                countTimer.Start();
            }
        }
        var adjustments = Visuals(() =>
        {
            if (scene == ReplayPart.None) Draw();
            else Preview(ReplayPart.None);
        });
        var selections = Elements(Preview);
        Preview(ReplayPart.None);

        var right = Col(T("计分", 16, Light, true).Space(0, 0, 0, 12));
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
        var mode = Select(["ScoreV1", "ScoreV2", "lazer"], (int)Rules, i => Rules = (ReplayRules)i);
        mode.IsEnabled = timeline != null;
        right.Children.Add(Field("本次回放的计分规则", mode));
        var acc = Row();
        void Accuracy()
        {
            acc.Children.Clear();
            foreach (var (label, mode) in new[] { ("跟随计分", ReplayAccuracy.Auto), ("stable", ReplayAccuracy.Stable), ("lazer", ReplayAccuracy.Lazer) })
                acc.Children.Add(Toggle(label, Value.Accuracy == mode, () =>
                {
                    Value = Value with { Accuracy = mode };
                    Accuracy();
                    Draw();
                }).Space(5));
        }
        Accuracy();
        right.Children.Add(Dock(T("ACC 算法"), acc).Space(0, 0, 0, 6));
        right.Children.Add(Para("切换 ACC 只改变准确率，保留原判定、分数和连击。").Space(0, 0, 0, 12));
        void Section(string title)
        {
            right.Children.Add(Rule().Space(0, 19, 0, 15));
            right.Children.Add(T(title, 16, Light, true).Space(0, 0, 0, 10));
        }
        Section("音频");
        var delay = Edit(Value.AudioDelay.ToString());
        right.Children.Add(Field("音乐音量", Level(new() { Name = "MusicVolume" }, "音乐音量", Value.MusicVolume,
            v => Value = Value with { MusicVolume = (int)v })));
        var hitVolume = Level(new() { Name = "HitVolume" }, "键音音量", Value.HitVolume,
            v => Value = Value with { HitVolume = (int)v });
        hitVolume.Width = 184;
        hitVolume.IsEnabled = Value.Hitsounds;
        var hits = Check("皮肤键音", Value.Hitsounds, v =>
        {
            hitVolume.IsEnabled = v;
            Value = Value with { Hitsounds = v };
        }).Tip("皮肤包含可用的音效文件时生效");
        right.Children.Add(Dock(hits, hitVolume).Space(0, 0, 0, 8));
        right.Children.Add(Field("音乐偏移（±1000 ms）", delay.Tip("正值延后音乐，不移动键音和画面")));
        right.Children.Add(Para("这里的音量用于预览和导出。播放条音量只影响预览。"));
        Section("视频导出");
        var bitrate = Edit(Value.Mbps.ToString());
        right.Children.Add(Field("H.264 编码器", Select(["自动", "NVIDIA NVENC", "Intel QSV", "AMD AMF", "CPU · x264"],
            (int)Value.Encoder, i => Value = Value with { Encoder = (VideoEncoder)i })));
        right.Children.Add(Field("码率（0 自动，1–200 Mbps）", bitrate));
        right.Children.Add(Para("自动模式优先使用硬件编码，不可用时使用 CPU。"));

        var body = new Grid();
        body.ColumnDefinitions.Add(new());
        body.ColumnDefinitions.Add(new());
        var tabs = Row();
        var settings = Scroll(right.Space(14, 0, 10));
        var choices = Scroll(selections.Space(14, 0, 10));
        bool editingElements = elements;
        void Switch(bool showElements)
        {
            editingElements = showElements;
            settings.Visibility = !expanded && !showElements ? Visibility.Visible : Visibility.Collapsed;
            choices.Visibility = !expanded && showElements ? Visibility.Visible : Visibility.Collapsed;
            tabs.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
            tabs.Children.Clear();
            tabs.Children.Add(Toggle("画面元素", showElements, () => Switch(true)));
            tabs.Children.Add(Toggle("计分、音频与导出", !showElements, () => Switch(false)).Space(6));
        }
        Switch(elements);
        Action toggleSize = null!;
        var expand = Flat("放大编辑", () => toggleSize(), "\uE740");
        var heading = Dock(T(timeline == null ? "4K 示例预览" : "画面预览", 16, Light, true), Row(scenes, expand.Space(6)));
        var help = T("拖动元素调整位置，拖动角点或滚动滚轮缩放。方向键微调，按住 Shift 加速，Home 复位。", 13, Muted);
        help.HorizontalAlignment = HorizontalAlignment.Center;
        var left = Scroll(Col(heading.Space(0, 0, 0, 9), viewport, editor.Toolbar.Space(0, 7, 0, 10),
            help, adjustments).Space(0, 0, 13));
        toggleSize = () => Expand(!expanded);
        help.Visibility = Visibility.Collapsed;
        void Fit()
        {
            viewport.MaxHeight = expanded ? Math.Max(180, body.ActualHeight - 120) : 280;
        }
        void Expand(bool on)
        {
            expanded = on;
            Grid.SetColumnSpan(left, on ? 2 : 1);
            left.ScrollToTop();
            adjustments.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            help.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            expand.Content = Row(I(on ? "\uE73F" : "\uE740", 15), T(on ? "返回设置" : "放大编辑", 13, Muted, true).Space(7));
            Switch(editingElements);
            Fit();
            frame = new WriteableBitmap(on ? 1280 : 640, on ? 720 : 360, 96, 96, PixelFormats.Bgra32, null);
            Draw();
            editor.Focus();
        }
        body.SizeChanged += (_, _) => Fit();
        Grid.SetColumn(settings, 1);
        Grid.SetColumn(choices, 1);
        body.Children.Add(left);
        body.Children.Add(choices);
        body.Children.Add(settings);
        var save = Hot("应用", () =>
        {
            if (!int.TryParse(delay.Text, out int d) || d is < -1000 or > 1000 ||
                !int.TryParse(bitrate.Text, out int mbps) || mbps is < 0 or > 200)
            {
                if (expanded) Expand(false);
                Switch(false);
                hint.Text = "请检查音乐偏移和码率的取值范围";
                return;
            }
            Value = Value with { AudioDelay = d, Mbps = mbps };
            dialog.DialogResult = true;
        }, "\uE73E");
        try { return dialog.ShowModal(body, Dock(hint, Row(Flat("取消", dialog.Close), save.Space(8))), tabs); }
        finally { countTimer.Stop(); surface?.Dispose(); }
    }
}
