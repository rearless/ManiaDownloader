using Mania;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class SettingsUiTests
{
    static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Tree(child)) yield return item;
    }
    static void Click(Button button)
    {
        if (!button.IsEnabled) throw new Exception("Button disabled");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    public static Task Run(Store store, Action<bool, string> check)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var original = new Settings
                {
                    Source = "本地谱库", AutoScan = false, PreferredKeys = 4,
                    Game = Path.Combine(store.Root, "client", "osu!.exe"),
                    DataFolder = Path.Combine(store.Root, "game"), Destination = Path.Combine(store.Root, "saved")
                };
                Directory.CreateDirectory(Path.GetDirectoryName(original.Game)!);
                File.WriteAllText(original.Game, "");
                store.Save("settings", original);
                var session = new Session(store, _ => throw new Exception("unexpected game launch"));
                var window = new MainView(session, null) { ShowActivated = false, ShowInTaskbar = false,
                    Opacity = 0, Width = 1340, Height = 872 };
                var shell = (Grid)window.Content;
                var workspace = shell.Children[0];
                SettingsPanel Open()
                {
                    Click(Tree(workspace).OfType<Button>().First(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == "软件设置")));
                    window.UpdateLayout();
                    return shell.Children.OfType<SettingsPanel>().Single();
                }
                void Escape() => window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                async Task Capture(string name)
                {
                    await Task.Delay(280);
                    window.UpdateLayout();
                    var size = shell.LayoutTransform.TransformBounds(new Rect(shell.RenderSize));
                    var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(shell);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(store.Root, name + ".png"));
                    png.Save(stream);
                }
                window.ContentRendered += async (_, _) =>
                {
                    try
                    {
                        session.Selected.Add("prior-selection");
                        var panel = Open();
                        await Capture("settings");
                        check(!workspace.IsEnabled && panel.Categories.Items.Count == 5 &&
                              Tree(panel.Body).OfType<CheckBox>().Count() == 4, "overlay blocks the workspace and groups the four switches");
                        foreach (var tab in Enum.GetValues<PreferenceTab>().Skip(1))
                        {
                            panel.Select(tab);
                            await Capture("settings-" + tab);
                            check(panel.Body.Content != null && panel.Heading.Text == (string)((ListBoxItem)panel.Categories.SelectedItem).Content,
                                "settings section " + tab);
                        }
                        Escape();
                        check(workspace.IsEnabled && !shell.Children.Contains(panel) && session.Selected.Contains("prior-selection"),
                            "Escape restores the original workspace and selection");
                        panel = Open();
                        window.Width = 780;
                        window.Height = 510;
                        await Capture("settings-small");
                        check(panel.Save.IsVisible && panel.Body.ScrollableHeight > 0, "compact layout scrolls under a fixed save button");
                        window.Width = 1340;
                        window.Height = 872;
                        var toggle = Tree(panel.Body).OfType<CheckBox>().First();
                        toggle.IsChecked = true;
                        panel.Select(PreferenceTab.Account);
                        Tree(panel.Body).OfType<PasswordBox>().Single().Password = "discard-me";
                        panel.Select(PreferenceTab.General);
                        check(Tree(panel.Body).OfType<CheckBox>().First().IsChecked == true, "category changes retain draft edits");
                        Click(panel.Dismiss);
                        check(panel.Discard.IsVisible && !panel.Body.IsEnabled, "unsaved changes require a choice");
                        Click(panel.Cancel);
                        check(panel.Body.IsEnabled, "can continue editing");
                        Escape();
                        Click(panel.Discard);
                        check(workspace.IsEnabled && store.LoadSettings().Secret == "" && !session.Config.AutoScan,
                            "discard does not persist edits");
                        panel = Open();
                        var picker = Tree(panel.Body).OfType<ListBox>().Single();
                        picker.SelectedIndex = -1;
                        panel.Categories.SelectedIndex = -1;
                        check(picker.SelectedIndex == 4 && panel.Categories.SelectedIndex == 0, "category and source cannot be deselected");
                        picker.SelectedIndex = 3;
                        Tree(panel.Body).OfType<CheckBox>().First().IsChecked = true;
                        panel.Select(PreferenceTab.Account);
                        Tree(panel.Body).OfType<PasswordBox>().Single().Password = "sample";
                        panel.Select(PreferenceTab.Library);
                        var library = Tree(panel.Body).OfType<TextBox>().First();
                        library.Text = "bad-path";
                        panel.Select(PreferenceTab.General);
                        Click(panel.Cancel);
                        Click(panel.Save);
                        check(panel.Heading.Text == "文件库" && library.IsEnabled && !panel.Discard.IsVisible &&
                              session.Config.Library == "" && store.LoadSettings().Token() == "",
                            "validation in save-on-exit returns to the editable directory without partial writes");
                        library.Text = Directory.CreateDirectory(Path.Combine(store.Root, "library")).FullName;
                        panel.Select(PreferenceTab.Online);
                        var destination = Tree(panel.Body).OfType<TextBox>().Single();
                        destination.Text = library.Text;
                        panel.Select(PreferenceTab.Game);
                        Click(panel.Save);
                        check(panel.Heading.Text == "在线谱面" && panel.Notice.Text.Contains("重叠"), "overlapping destination remains blocked");
                        destination.Text = original.Destination;
                        session.Config = session.Config with { ChartSource = ChartRoute.OfficialOnly };
                        Click(panel.Save);
                        while (session.Scanning) await Task.Delay(25);
                        var saved = store.LoadSettings();
                        check(workspace.IsEnabled && saved.AutoScan && saved.Library == library.Text && saved.Token() == "sample" &&
                              saved.Source == "授权文件库" && session.ActiveSource == saved.Source &&
                              saved.PreferredKeys == 4 && saved.ChartSource == ChartRoute.OfficialOnly,
                            "save updates active source, persists all sections and preserves separately committed values");
                        panel = Open();
                        panel.Select(PreferenceTab.Account);
                        check(Tree(panel.Body).OfType<PasswordBox>().Single().Password == "sample", "Tracker key is restored in masked input");
                        Click(Tree(panel.Body).OfType<Button>().Single(b => Tree(b).OfType<TextBlock>().Any(t => t.Text == "连接 osu! 账号")));
                        check(workspace.IsEnabled && Tree(workspace).OfType<TextBlock>().Any(t => t.Text == "用官网成绩安排练习"),
                            "account shortcut dismisses settings and opens the existing account screen");
                        done.TrySetResult();
                    }
                    catch (Exception ex) { done.TrySetException(ex); }
                    finally { app.Shutdown(); }
                };
                app.Run(window);
            }
            catch (Exception ex) { done.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
