using System.Windows.Automation;
using System.Windows.Data;

namespace Mania;

internal partial class MusicPage : UserControl, IDisposable
{
    readonly Session vm;
    internal MusicPlayer Player { get; } = new();
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly TextBox search = Edit();
    readonly Button playAll, previous, play, next, mode;
    CancellationTokenSource? scan;
    MusicTrack[] visible = [];
    DateTime? loaded;
    string? cover;
    bool updating;

    internal MusicPage(Session session, Action<string> notify, Action mini)
    {
        InitializeComponent();
        vm = session;
        var hint = T("搜索曲名、曲师或难度", 12, Muted).Space(10);
        hint.IsHitTestVisible = false;
        hint.SetBinding(VisibilityProperty, new Binding("Text") { Source = search, Converter = new EmptyVisibility() });
        AutomationProperties.SetName(search, "搜索音乐");
        SearchBox.Content = new Grid { Children = { search, hint } };
        search.TextChanged += (_, _) => Filter();
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { PlayAll(); e.Handled = true; }
            if (e.Key == Key.Escape) { search.Clear(); e.Handled = true; }
        };
        Folders.SelectionChanged += (_, e) =>
        {
            if (Folders.SelectedItem == null && e.RemovedItems.Count > 0 && Folders.Items.Contains(e.RemovedItems[0]))
                Folders.SelectedItem = e.RemovedItems[0];
            if (search.Text.Length > 0) search.Clear();
            else Filter();
        };

        PlayAllButton.Content = playAll = Hot("播放全部", PlayAll, "\uE768");
        previous = Flat("", () => Player.Move(-1), "\uE892").Tip("上一首");
        next = Flat("", () => Player.Move(1), "\uE893").Tip("下一首");
        AutomationProperties.SetName(previous, "上一首");
        AutomationProperties.SetName(next, "下一首");
        play = Hot("", TogglePlay);
        play.Width = 48;
        Transport.Children.Add(previous);
        Transport.Children.Add(play.Space(5, 0, 5));
        Transport.Children.Add(next);
        ModeButton.Content = mode = Flat("", () =>
        {
            Player.Queue.SetMode((MusicMode)(((int)Player.Queue.Mode + 1) % 4));
            ShowMode();
        }).Tip("切换播放模式");
        Player.Queue.SetMode(vm.Store.Read("music-mode", MusicMode.Sequence));
        ShowMode();
        Volume.Value = Math.Clamp(vm.Store.Read("music-volume", 60d), 0, 100);
        Volume.ValueChanged += (_, _) => SetVolume();
        SetVolume();
        Progress.ValueChanged += (_, _) =>
        {
            if (updating) return;
            Player.Seek(Progress.Value);
            Elapsed.Text = Time(Progress.Value);
        };
        Player.Changed += () => { State(); mini(); };
        Player.Error += notify;
        clock.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) => State();
        Filter();
    }

    void SetVolume()
    {
        Player.Volume = Volume.Value / 100;
        Volume.ToolTip = $"音量 {Volume.Value:0}%";
    }

    void ShowMode()
    {
        var (text, icon) = Player.Queue.Mode switch
        {
            MusicMode.Repeat => ("列表循环", "\uE8EE"),
            MusicMode.Single => ("单曲循环", "\uE8ED"),
            MusicMode.Shuffle => ("随机播放", "\uE8B1"),
            _ => ("顺序播放", "\uEA37")
        };
        mode.Content = Row(I(icon, 15, Pink), T(text, 12).Space(8));
        AutomationProperties.SetName(mode, text);
    }

    internal void ChangeRoot(bool reload)
    {
        scan?.Cancel();
        scan = null;
        loaded = null;
        Player.Stop();
        Folders.ItemsSource = null;
        Filter();
        if (reload) RefreshLibrary(true);
    }

    internal async void RefreshLibrary(bool force = false)
    {
        string root = vm.Config.DataFolder;
        if (!force && scan != null) return;
        scan?.Cancel();
        using var request = scan = new CancellationTokenSource();
        var token = request.Token;
        try
        {
            var timestamp = File.GetLastWriteTimeUtc(Path.Combine(root, "client.realm"));
            if (!force && loaded == timestamp) return;
            FolderHint.ToolTip = null;
            FolderHint.Text = "正在读取本地谱面…";
            if (loaded == null) Notice.Text = FolderHint.Text;
            var data = await Task.Run(() => LazerMusic.Load(root, token), token);
            if (token.IsCancellationRequested) return;
            loaded = timestamp;
            string? selected = (Folders.SelectedItem as MusicFolder)?.Key;
            string query = search.Text;
            MusicFolder[] folders = [data.All, .. data.Collections];
            Folders.ItemsSource = folders;
            Folders.SelectedItem = folders.FirstOrDefault(f => f.Key == selected)
                ?? data.Collections.FirstOrDefault(f => f.Tracks.Length > 0) ?? data.All;
            if (selected == (Folders.SelectedItem as MusicFolder)?.Key) search.Text = query;
            FolderHint.Text = data.Collections.Length == 0
                ? "还没有 lazer 收藏夹。在游戏里添加后，点「刷新收藏夹」。"
                : $"共 {data.Collections.Length} 个游戏收藏夹";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            string error = ex is DirectoryNotFoundException ? "请在「游戏目录」选择包含 client.realm 和 files 的数据目录。"
                : "读取失败，请确认游戏目录，或关闭 osu!lazer 后刷新。";
            FolderHint.Text = loaded == null ? "未能读取 osu!lazer 收藏夹" : error;
            FolderHint.ToolTip = ex.Message;
            if (loaded == null) Notice.Text = error;
        }
        finally { if (scan == request) scan = null; }
    }

    void Filter()
    {
        var folder = Folders.SelectedItem as MusicFolder;
        search.IsEnabled = folder != null;
        string query = search.Text.Trim();
        var songs = folder?.Tracks ?? [];
        visible = query == "" ? songs : [.. songs.Where(s => s.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase))];
        Songs.ItemsSource = visible;
        FolderName.Text = folder?.Name ?? "本地音乐";
        FolderName.ToolTip = FolderName.Text;
        Count.Text = (query == "" ? $"{songs.Length:N0} 首" : $"找到 {visible.Length:N0} / {songs.Length:N0} 首")
            + (folder is { Missing: > 0 } ? $"  ·  跳过 {folder.Missing:N0} 张无本地音频的谱面" : "");
        Count.ToolTip = Count.Text;
        if (folder != null)
            Notice.Text = visible.Length > 0 ? "" : query != "" ? "没有找到匹配的歌曲" : "这里还没有可播放的本地音频";
        if (visible.Length > 0) Songs.ScrollIntoView(visible[0]);
        State();
    }

    void PlayRow(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not MusicTrack song) return;
        if (song == Player.Current && Player.Queue.From(visible)) Player.Toggle();
        else Player.Start(visible, Array.IndexOf(visible, song));
    }

    void PlayAll()
    {
        if (visible.Length == 0) return;
        Player.Start(visible, Player.Queue.Mode == MusicMode.Shuffle ? Random.Shared.Next(visible.Length) : 0);
    }

    void TogglePlay()
    {
        if (Player.Current == null) PlayAll();
        else Player.Toggle();
    }

    internal void HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            search.Focus();
            search.SelectAll();
            e.Handled = true;
        }
        if (e.Key == Key.Space && Keyboard.FocusedElement is not TextBox)
        {
            if (!e.IsRepeat) TogglePlay();
            e.Handled = true;
        }
    }

    void State()
    {
        MusicTrack? track = Player.Current ?? visible.FirstOrDefault();
        Title.Text = track?.Title ?? "选择一首歌";
        Title.ToolTip = Title.Text;
        Artist.Text = track?.Artist ?? "osu!lazer";
        Artist.ToolTip = Artist.Text;
        NowPlaying.Text = Player.Current == null ? "待播放" : Player.Unavailable ? "音频不可用" :
            Player.Loading ? "正在加载…" : Player.Playing ? "正在播放" : "已暂停";
        ShowArtwork(track?.Cover);
        play.Content = I(Player.Playing ? "\uE769" : "\uE768", 18, "#311225");
        string label = Player.Playing ? "暂停音乐" : "播放音乐";
        play.ToolTip = label + "（空格）";
        AutomationProperties.SetName(play, label);
        playAll.IsEnabled = visible.Length > 0;
        play.IsEnabled = Player.Current != null || playAll.IsEnabled;
        previous.IsEnabled = next.IsEnabled = Player.Queue.Count > 1;
        var current = Player.Current is { } song ? visible.FirstOrDefault(s => s.Audio == song.Audio) : null;
        Songs.Tag = Player.Playing && Player.Queue.From(visible);
        if (!Equals(current, Songs.SelectedItem))
        {
            Songs.SelectedItem = current;
            if (current != null) Songs.ScrollIntoView(current);
        }
        Tick();
        clock.IsEnabled = IsVisible && Player.Playing && !Player.Loading;
    }

    static string Time(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    void Tick()
    {
        if (Progress.IsMouseCaptureWithin) return;
        updating = true;
        Progress.IsEnabled = Player.Duration > 0;
        Progress.Maximum = Math.Max(1, Player.Duration);
        Progress.Value = Player.Position;
        Elapsed.Text = Time(Progress.Value);
        Duration.Text = Time(Player.Duration);
        updating = false;
    }

    async void ShowArtwork(string? path)
    {
        if (cover == path) return;
        cover = path;
        Artwork.Background = B(Soft);
        NoCover.Visibility = Visibility.Visible;
        if (path == null) return;
        try
        {
            var image = await Task.Run(() =>
            {
                using var file = File.OpenRead(path);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 480;
                bitmap.StreamSource = file;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            });
            if (cover != path) return;
            Artwork.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            NoCover.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) { Debug.WriteLine(ex.Message); }
    }

    public void Dispose()
    {
        scan?.Cancel();
        clock.Stop();
        Player.Dispose();
        vm.Store.Save("music-mode", Player.Queue.Mode);
        vm.Store.Save("music-volume", Volume.Value);
    }
}
