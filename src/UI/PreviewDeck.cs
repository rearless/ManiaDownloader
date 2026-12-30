using System.Windows.Automation;
using System.Windows.Controls.Primitives;

namespace Mania;

public partial class MainView
{
    PreviewDeck? previewDeck;
    string? focusedChart;

    UIElement WithPreviewDeck(UIElement list)
    {
        var deck = previewDeck = new PreviewDeck(this);
        var split = Dock(list, deck);
        split.SizeChanged += (_, _) => deck.ArrangeBeside(split.RenderSize);
        return split;
    }

    // A row can be inspected without changing the batch selection or starting playback.
    void FocusPreview(Chart chart)
    {
        focusedChart = chart.Key;
        RefreshPreviewDeck();
    }

    void RefreshPreviewDeck()
    {
        if (previewDeck?.Parent is not FrameworkElement split) return;
        previewDeck.ArrangeBeside(split.RenderSize);
    }

    void StepPreview(int direction)
    {
        if (pageRows.Length < 2) return;
        int index = visible.FindIndex(item => item.c.Key == focusedChart);
        int next = (index + direction + pageRows.Length) % pageRows.Length;
        // Tracker pages can have many more difficulties than the initial row buffer.
        while (next >= visible.Count && addRows != null) addRows();
        if (next >= visible.Count) return;
        var (row, _, chart, listen) = visible[next];
        bool resume = songPreview != null && songPreview.Key == focusedChart;
        if (resume && listen.IsEnabled) ToggleSongPreview(chart);
        else
        {
            StopSongPreview();
            FocusPreview(chart);
        }
        row.BringIntoView();
    }

    sealed class PreviewDeck : Border
    {
        readonly MainView owner;
        readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
        readonly TextBlock elapsed = T("0:00", 11, Muted), duration = T("0:15", 11, Muted);
        readonly BeatStrip beats = new();
        readonly Button play, previous, next, heart, details;
        readonly TextBlock title = T("", 23, Light, true), artist = T("", 13, Muted);
        readonly TextBlock difficulty = T("", 12, Light, true), pattern = T("", 12, Light, true);
        readonly TextBlock keys = T("", 12, Light, true), length = T("", 12, Light, true);
        readonly Grid artwork = new();
        readonly Grid body = new();
        readonly Grid stats = new();
        readonly StackPanel transport;
        Border? cover;
        Chart? chart;
        bool showCovers;

        internal PreviewDeck(MainView owner)
        {
            this.owner = owner;
            Name = "PreviewDeck";
            Background = B(Ui.Panel);
            CornerRadius = new CornerRadius(16);
            Margin = M(20, 12, 0, 10);
            Visibility = Visibility.Collapsed;
            Child = body;
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.Children.Add(artwork);
            var badge = Box(Row(I("\uE7F6", 15, Light), T("试听", 12, Light, true).Space(6)), "#E6" + Side[1..], 0, 7);
            badge.Padding = M(10, 6, 10, 6);
            badge.VerticalAlignment = VerticalAlignment.Top;
            badge.HorizontalAlignment = HorizontalAlignment.Left;
            artwork.Children.Add(badge.Space(14, 13));

            heart = Flat("", () => { if (chart != null) owner.Favorite(chart); });
            heart.Width = 32;
            heart.Padding = M(4);
            previous = Flat("", () => owner.StepPreview(-1), "\uE892").Tip("上一首");
            next = Flat("", () => owner.StepPreview(1), "\uE893").Tip("下一首");
            AutomationProperties.SetName(previous, "上一首");
            AutomationProperties.SetName(next, "下一首");
            play = Flat("", () => { if (chart != null) owner.ToggleSongPreview(chart); });
            play.Name = "DeckPlay";
            play.Padding = new Thickness(0);
            play.Height = play.Width = 46;
            play.Clip = new EllipseGeometry(new Point(23, 23), 23, 23);
            play.Background = B(Pink);
            ToolTipService.SetShowOnDisabled(play, true);
            transport = Row(previous, play.Space(18, 0, 18), next);
            transport.HorizontalAlignment = HorizontalAlignment.Center;
            details = Btn("谱面详情", () => { if (chart != null) owner.Details(chart); }, h: 36).Outline();
            details.Content = Row(T("谱面详情", 13, Light, true), I("\uE76C", 13, Light).Space(7));
            AutomationProperties.SetName(details, "打开当前谱面详情");
            elapsed.FontFamily = duration.FontFamily = new FontFamily("Consolas");
            var fields = new UniformGrid { Columns = 2, Rows = 2 };
            void Field(string label, TextBlock value)
            {
                value.TextAlignment = TextAlignment.Right;
                var right = fields.Children.Count % 2 == 1;
                fields.Children.Add(Dock(value, null, T(label, 12, Muted).Space(0, 0, 5))
                    .Space(right ? 9 : 0, 8, right ? 0 : 9));
            }
            Field("难度", difficulty);
            Field("键型", pattern);
            Field("键数", keys);
            Field("时长", length);
            stats.Children.Add(fields);
            var meta = Col(Dock(title, heart), artist, beats, Dock(elapsed, duration),
                transport, Rule(), stats, details);
            Grid.SetRow(meta, 1);
            body.Children.Add(meta.Space(18, 12, 18, 16));
            clock.Tick += (_, _) => UpdateTime();
            IsVisibleChanged += (_, _) => UpdatePlayback();
            Unloaded += (_, _) => clock.Stop();
        }

        internal void ArrangeBeside(Size size)
        {
            bool show = !owner.cards && owner.visible.Count > 0 && size.Width >= 950 && size.Height >= 400;
            Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show)
            {
                UpdateHighlight(null);
                return;
            }
            Width = Math.Clamp(size.Width * .26, 250, 335);
            bool compact = size.Height < 485;
            title.FontSize = compact ? 19 : 24;
            beats.Height = compact ? 26 : 40;
            beats.Margin = M(0, compact ? 5 : 12, 0, 2);
            transport.Margin = M(0, compact ? 4 : 12, 0, compact ? 9 : 20);
            stats.Margin = M(0, compact ? 0 : 7, 0, compact ? 9 : 19);
            var current = owner.visible.FirstOrDefault(v => v.c.Key == owner.focusedChart).c ?? owner.visible[0].c;
            owner.focusedChart = current.Key;
            UpdateHighlight(current.Key);
            // Sibling difficulties share a cover. A reorder or favorite change can also
            // rebuild the Chart record while the existing image is still being decoded.
            if (cover == null || current.Set != chart?.Set || showCovers != owner.vm.Config.Covers)
            {
                showCovers = owner.vm.Config.Covers;
                if (cover != null) artwork.Children.Remove(cover);
                cover = owner.covers.Make(current, showCovers, true);
                cover.Height = double.NaN;
                cover.CornerRadius = new CornerRadius(16, 16, 0, 0);
                artwork.Children.Insert(0, cover);
            }
            else if (cover.Child != null) CoverCache.SetSleeve(cover, current);
            if (!ReferenceEquals(current, chart))
            {
                chart = current;
                title.Text = current.Title;
                title.ToolTip = current.Title;
                artist.Text = current.Artist;
                artist.ToolTip = current.Artist;
                difficulty.Text = current.Diff;
                difficulty.ToolTip = current.Diff + "  /  " + current.Mapper;
                pattern.Text = current.Main ?? current.Tags.FirstOrDefault() ?? "未标注";
                pattern.ToolTip = TagInfo(current);
                keys.Text = current.Keys > 0 ? current.Keys + "K" : "—";
                length.Text = current.Length;
            }
            bool favorite = owner.vm.Favorites.Any(f => f.Key == current.Key);
            heart.IsEnabled = details.IsEnabled = owner.previewRows.Count == 0;
            heart.Content = I(favorite ? "\uEB52" : "\uEB51", 19, favorite ? Pink : Muted);
            heart.ToolTip = favorite ? "从收藏移除当前谱面" : "收藏当前谱面";
            AutomationProperties.SetName(heart, (string)heart.ToolTip);
            previous.IsEnabled = next.IsEnabled = owner.pageRows.Length > 1;
            play.IsEnabled = current.Path != null || current.Set > 0;
            UpdatePlayback();
        }

        void UpdateHighlight(string? key)
        {
            foreach (var item in owner.visible)
                item.row.BorderBrush = item.c.Key == key ? B("#8C" + Pink[1..]) : Brushes.Transparent;
        }

        internal void UpdatePlayback()
        {
            clock.Stop();
            if (!IsVisible || chart == null) return;
            var active = owner.songPreview?.Key == chart.Key ? owner.songPreview : null;
            var glyph = active == null ? "\uE768" : active.Playing ? "\uE71A" : "\uE712";
            play.Content = I(glyph, 19, "#311225");
            string label = !play.IsEnabled ? "当前谱面无试听音频" : active == null ? "试听当前谱面" :
                active.Playing ? "停止当前试听" : "取消加载试听";
            play.ToolTip = label;
            AutomationProperties.SetName(play, label);
            double seconds = active?.Length ?? SongPreview.PreviewLength(chart);
            duration.Text = $"0:{Math.Ceiling(seconds):00}";
            beats.SetTempo(chart.Bpm, seconds);
            UpdateTime();
            if (active is { Playing: true }) clock.Start();
        }

        void UpdateTime()
        {
            var active = owner.songPreview;
            double seconds = active != null && active.Key == chart?.Key ? active.Elapsed : 0;
            elapsed.Text = $"0:{Math.Floor(seconds):00}";
            beats.SetProgress(seconds / (active?.Length ?? 15));
        }
    }

    // The ticks show the chart tempo, not estimated audio amplitude.
    sealed class BeatStrip : FrameworkElement
    {
        double progress;
        int ticks, subdivision;

        internal void SetTempo(double? bpm, double seconds)
        {
            double beats = bpm.GetValueOrDefault() * seconds / 60;
            subdivision = 1;
            while (beats > 0 && beats * subdivision < 42 && subdivision < 32)
                subdivision *= 2;
            ticks = beats * subdivision is >= 12 and <= 100 ? (int)Math.Round(beats * subdivision) : 0;
            ToolTip = ticks == 0 ? "试听进度" : $"试听进度 · {Chart.Val(bpm)} BPM";
            InvalidateVisual();
        }

        internal void SetProgress(double value)
        {
            if (progress == value) return;
            progress = value;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (ticks == 0)
            {
                dc.DrawRoundedRectangle(B(Line), null, new Rect(0, ActualHeight / 2 - 2, ActualWidth, 4), 2, 2);
                dc.DrawRoundedRectangle(B(Pink), null, new Rect(0, ActualHeight / 2 - 2, ActualWidth * progress, 4), 2, 2);
                return;
            }
            double step = ActualWidth / ticks;
            for (int i = 0; i < ticks; i++)
            {
                double height = ActualHeight * (i % (4 * subdivision) == 0 ? .96 :
                    i % subdivision == 0 ? .72 : i % 2 == 0 ? .54 : .39);
                var rect = new Rect((i + .2) * step, (ActualHeight - height) / 2, Math.Min(3, step * .6), height);
                dc.DrawRoundedRectangle(B(i < progress * ticks ? Pink : "#817993"), null, rect, 1.5, 1.5);
            }
        }
    }
}
