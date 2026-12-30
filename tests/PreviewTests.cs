using Mania;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class PreviewTests
{
    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Tree(child)) yield return item;
    }

    internal static Task Run(Store store, Action<bool, string> check)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var (dir, _, _) = ReplayTests.Sample(store.Root);
                var session = new Session(store)
                {
                    Config = new Settings { Source = "本地谱库", AutoScan = false, Covers = false, PreferredKeys = 4,
                        OwnedFolder = dir, DataFolder = Path.Combine(dir, "empty"), Destination = Path.Combine(dir, "out") }
                };
                session.Index = LibraryIndex.Scan(session.Config, store, _ => { }, default);
                session.Index.Maps.Add(new Chart { Id = 99, Keys = 4, Title = "No audio", Path = Path.Combine(dir, "missing.osu") });
                session.Index.Maps.Add(new Chart { Id = 100, Keys = 4, Title = "No set" });
                var window = new MainView(session, null)
                {
                    ShowActivated = false, ShowInTaskbar = false, Opacity = 0, Width = 1340, Height = 872
                };
                IEnumerable<Button> Buttons() => Tree(window).OfType<Button>();
                Button[] Tracks() => Buttons().Where(b => AutomationProperties.GetName(b).EndsWith(" · Motion Study")).ToArray();
                bool Idle() => Tracks().Length == 2 && Tracks().All(b => Equals(b.ToolTip, "试听"));
                static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                async Task Wait(Func<bool> ready)
                {
                    for (int i = 0; i < 150 && !ready(); i++) await Task.Delay(30);
                    if (!ready()) throw new Exception("Unexpected preview state: " + string.Join(" ", Tracks().Select(b => b.ToolTip)) +
                        " " + string.Join(" ", Tree(window).OfType<TextBlock>().Where(t => t.IsVisible && t.Text.Contains("音频")).Select(t => t.Text)));
                }
                void Capture(string name)
                {
                    window.UpdateLayout();
                    var shell = (Grid)window.Content;
                    var size = shell.LayoutTransform.TransformBounds(new Rect(shell.RenderSize));
                    var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                    image.Render(shell);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image));
                    using var file = File.Create(Path.Combine(store.Root, name + ".png"));
                    png.Save(file);
                }
                window.ContentRendered += async (_, _) =>
                {
                    try
                    {
                        Click(Buttons().Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == "谱面筛选")));
                        await Wait(Idle);
                        window.UpdateLayout();
                        var deck = Tree(window).OfType<Border>().Single(b => b.Name == "PreviewDeck");
                        var play = Tree(deck).OfType<Button>().Single(b => b.Name == "DeckPlay");
                        var next = Tree(deck).OfType<Button>().Single(b => Equals(b.ToolTip, "下一首"));
                        var previous = Tree(deck).OfType<Button>().Single(b => Equals(b.ToolTip, "上一首"));
                        bool Shows(string text) => Tree(deck).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == text);
                        check(deck.IsVisible && Shows(session.Results[0].Title), "wide list opens the deck on its first result");
                        foreach (var chart in session.Results)
                        {
                            check(Shows(chart.Title) && play.IsEnabled == (chart.Path != null || chart.Set > 0),
                                "deck follows page order and disables tracks without a source");
                            Click(next);
                        }
                        check(Shows(session.Results[0].Title) && Idle() && session.Selected.Count == 0,
                            "next wraps without starting audio or selecting rows");
                        Click(previous);
                        check(Shows(session.Results[^1].Title) && Idle(), "previous wraps to the last result");
                        // Both end rows have the same title, so verify the next step back as well.
                        Click(previous);
                        check(Shows(session.Results[^2].Title) && Idle(), "previous continues in reverse page order");
                        check(!Buttons().Single(b => Equals(b.ToolTip, "暂无试听")).IsEnabled, "missing source disables only the preview button");
                        Click(Buttons().Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == "本页")));
                        Click(Tracks()[0]);
                        Click(Tracks()[0]);
                        check(Idle(), "clicking again while loading cancels immediately");
                        Click(play);
                        await Wait(() => Equals(Tracks()[0].ToolTip, "停止试听"));
                        check(AutomationProperties.GetName(play) == "停止当前试听" && Shows("0:02") &&
                              Tree(deck).OfType<FrameworkElement>().Any(e => e.IsVisible && Equals(e.ToolTip, "试听进度 · 120 BPM")),
                            "deck starts row playback and shows the remaining sample duration and tempo");
                        Click(play);
                        check(Idle() && AutomationProperties.GetName(play) == "试听当前谱面" && Shows("0:00"),
                            "stopping from the deck resets progress and row controls");
                        Click(Tracks()[1]);
                        Click(Tracks()[0]);
                        await Wait(() => Equals(Tracks()[0].ToolTip, "停止试听"));
                        check(AutomationProperties.GetName(play) == "停止当前试听", "row playback updates the deck control");
                        await Task.Delay(300);
                        check(Equals(Tracks()[1].ToolTip, "试听") && Equals(Tracks()[0].ToolTip, "停止试听") &&
                              session.Selected.SetEquals(session.Results.Select(c => c.Key)), "rapid switching plays only the latest row without changing selection");
                        Capture("list");
                        Click(Buttons().First(b => Equals(b.ToolTip, "加入收藏")));
                        Click(Buttons().Single(b => Equals(b.ToolTip, "卡片视图")));
                        check(Equals(Tracks()[0].ToolTip, "停止试听"), "active preview survives favorite and card redraws");
                        check(!deck.IsVisible, "card view hides the preview deck at full window width");
                        window.Width = 780;
                        window.Height = 510;
                        await Task.Delay(150);
                        Capture("cards");
                        Click(Tracks()[0]);
                        check(Idle(), "compact card stops the current preview");
                        Click(Tracks()[1]);
                        await Wait(() => Equals(Tracks()[1].ToolTip, "停止试听"));
                        await Wait(Idle);
                        check(Idle(), "media ending restores play controls");
                        Click(Buttons().Single(b => AutomationProperties.GetName(b) == "试听 · No audio"));
                        await Wait(() => Tree(window).OfType<TextBlock>().Any(t => t.IsVisible && t.Text.Contains("无法播放本地音频")));
                        check(Buttons().Any(b => AutomationProperties.GetName(b) == "试听 · No audio"), "failed open resets the button and shows an error");
                        Click(Tracks()[0]);
                        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape)
                            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                        check(Idle(), "Escape cancels preview");
                        Click(Tracks()[0]);
                        await Wait(() => Equals(Tracks()[0].ToolTip, "停止试听"));
                        var active = Tracks()[0];
                        Click(Buttons().First(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == "下载队列")));
                        check(Equals(active.ToolTip, "试听"), "leaving search stops audio");
                        await OnlinePreviewTests.Run(store, check);
                        done.TrySetResult();
                    }
                    catch (Exception e) { done.TrySetException(e); }
                    finally { app.Shutdown(); }
                };
                app.Run(window);
            }
            catch (Exception e) { done.TrySetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
