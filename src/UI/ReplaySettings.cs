namespace Mania;

// Edit a local copy. Only Apply replaces the page's presentation and playback options.
internal sealed class ReplaySettings(ReplayOptions original, ReplayTimeline? timeline, double elapsed)
{
    internal ReplayPresentation Value { get; private set; } = original.Presentation;
    internal int Approach { get; private set; } = original.Approach;
    internal ReplayRules Rules { get; private set; } = timeline?.Judge.Rules ?? ReplayRules.Stable;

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
        check.Click += (_, _) => changed(check.IsChecked == true);
        return check;
    }

    StackPanel Visuals(Image preview, Action draw)
    {
        var profile = original.Profile;
        var panel = Col(T("游戏画面", 16, Light, true).Space(0, 0, 0, 12));
        if (timeline != null)
        {
            panel.Children.Add(Box(preview, "#13121C", 0, 0).Space(0, 0, 0, 12));
            if (!Value.Game) panel.Children.Add(Para("这里用沉浸回放预览游戏界面，当前布局保持不变。").Space(0, 0, 0, 8));
        }
        else panel.Children.Add(Para("载入谱面后可在这里预览画面。").Space(0, 0, 0, 12));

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
        Opacity("分数、ACC 和进度", "HudTransparency", Value.HudTransparency, v => Value = Value with { HudTransparency = v });
        Opacity("连击数字", "ComboTransparency", Value.ComboTransparency, v => Value = Value with { ComboTransparency = v });
        Opacity("判定提示", "JudgementTransparency", Value.JudgementTransparency, v => Value = Value with { JudgementTransparency = v });
        panel.Children.Add(Para("片头显示谱面原图。亮度和透明度不影响片头。"));
        return panel;
    }

    internal bool Show(Window owner)
    {
        var dialog = Modal(owner, "回放渲染设置", 922, 736);
        dialog.MinWidth = Math.Min(844, SystemParameters.WorkArea.Width);
        dialog.Resources.MergedDictionaries.Add(SliderStyles());
        var preview = new Image { Name = "SettingsPreview", Stretch = Stretch.Uniform, MaxHeight = 230 };
        var frame = new WriteableBitmap(640, 360, 96, 96, PixelFormats.Bgra32, null);
        using var cover = timeline == null ? null : ReplayCanvas.LoadCover(timeline, frame.PixelWidth, frame.PixelHeight);
        // Sample the nearest played note so combo and judgement are visible even if paused in the intro.
        double sample = elapsed;
        if (timeline != null)
        {
            var events = timeline.Judge.Events;
            int i = Math.Max(0, timeline.Judge.At(timeline.Start + elapsed * timeline.Rate).Judged - 1);
            sample = (events[i].Time - timeline.Start) / timeline.Rate + 65;
        }
        void Draw()
        {
            if (timeline == null) return;
            var p = Value with { Scenes = false, Layout = Value.Game ? Value.Layout : ReplayLayout.Immersive };
            using var surface = new ReplayCanvas(timeline, frame.PixelWidth, frame.PixelHeight,
                original with { Presentation = p, Approach = Approach }, cover);
            surface.Draw(sample);
            frame.WritePixels(new Int32Rect(0, 0, frame.PixelWidth, frame.PixelHeight), surface.Pixels, surface.Size, surface.Stride);
            preview.Source = frame;
        }
        var left = Visuals(preview, Draw);
        Draw();

        var right = Col(T("计分与显示", 16, Light, true).Space(0, 0, 0, 12));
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
        right.Children.Add(Row(
            Check("片头和结算", Value.Scenes, v => Value = Value with { Scenes = v }),
            Check("本地排行榜", Value.Standings, v => { Value = Value with { Standings = v }; Draw(); }).Space(20),
            Check("判定偏差条", Value.Meter, v => { Value = Value with { Meter = v }; Draw(); }).Space(20)));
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
        Grid.SetColumn(right, 1);
        body.Children.Add(left.Space(0, 0, 19));
        body.Children.Add(right.Space(19, 0, 10));
        var warning = T("", 12, Gold);
        var save = Hot("应用", () =>
        {
            if (!int.TryParse(delay.Text, out int d) || d is < -1000 or > 1000 ||
                !int.TryParse(bitrate.Text, out int mbps) || mbps is < 0 or > 200)
            {
                warning.Text = "请检查音乐偏移和码率的取值范围";
                return;
            }
            Value = Value with { AudioDelay = d, Mbps = mbps };
            dialog.DialogResult = true;
        }, "\uE73E");
        dialog.Content = Frame(Scroll(body), T("渲染设置", 21, Light, true).Space(0, 0, 0, 18),
            Dock(warning, Row(Flat("取消", dialog.Close), save.Space(8))).Space(0, 12)).Space(24, 18, 16, 18);
        return dialog.ShowDialog() == true;
    }
}
