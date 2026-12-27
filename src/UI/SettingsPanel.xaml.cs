using System.Windows.Automation;
using System.Windows.Media.Animation;

namespace Mania;

enum PreferenceTab { General, Account, Online, Game, Library }

public partial class SettingsPanel : UserControl
{
    const string Hint = "#9CAEC3", Ink = "#F1F5F9", Accent = "#67E8F9";
    readonly Dictionary<PreferenceTab, (string Description, StackPanel Content)> pages = [];
    Action? afterClose;
    bool dirty;
    internal event Action? Closed;

    public SettingsPanel()
    {
        InitializeComponent();
        Categories.SelectionChanged += (_, e) =>
        {
            if (!HasSelection(Categories, e)) return;
            var page = pages[(PreferenceTab)Categories.SelectedIndex];
            Heading.Text = (string)((ListBoxItem)Categories.SelectedItem).Content;
            Description.Text = page.Description;
            Body.Content = page.Content;
            Body.ScrollToTop();
            if (SystemParameters.ClientAreaAnimation)
                Body.BeginAnimation(OpacityProperty, new DoubleAnimation(.55, 1, TimeSpan.FromMilliseconds(150)));
        };
        Dismiss.Click += (_, _) => RequestClose();
        Cancel.Click += (_, _) => RequestClose();
        Discard.Click += (_, _) => Finish();
        MouseLeftButtonDown += (_, e) =>
        {
            if (!Surface.IsMouseOver) { RequestClose(); e.Handled = true; }
        };
        Loaded += (_, _) => ((ListBoxItem)Categories.SelectedItem).Focus();
        Notice.Text = "保存后将重新扫描本地谱库";
    }

    internal void AddPage(PreferenceTab tab, string description, params UIElement[] rows)
    {
        pages.Add(tab, (description, Col(rows)));
    }

    internal void Select(PreferenceTab tab)
    {
        Categories.SelectedIndex = (int)tab;
        if (Categories.IsKeyboardFocusWithin) ((ListBoxItem)Categories.SelectedItem).Focus();
    }

    // Ctrl-click can deselect the only item in a WPF single-selection list.
    static bool HasSelection(ListBox list, SelectionChangedEventArgs e)
    {
        if (list.SelectedIndex >= 0) return true;
        if (e.RemovedItems.Count != 0) list.SelectedItem = e.RemovedItems[0];
        return false;
    }

    internal void Modified(bool changed)
    {
        dirty = changed;
        Notice.Foreground = B(Hint);
        Notice.Text = dirty ? "有未保存的更改" : "保存后将重新扫描本地谱库";
    }

    internal void Error(string message)
    {
        if (Discard.IsVisible) Confirm(false);
        Notice.Text = message;
        Notice.Foreground = B("#FDA4AF");
    }

    internal void RequestClose(Action? next = null)
    {
        if (Discard.IsVisible)
        {
            Confirm(false);
            return;
        }
        afterClose = next;
        if (!dirty) { Finish(); return; }
        Confirm(true);
    }

    void Confirm(bool show)
    {
        Body.IsEnabled = Categories.IsEnabled = !show;
        Discard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Cancel.Content = show ? "继续编辑" : "取消";
        Notice.Foreground = B(Hint);
        Notice.Text = show ? "离开前要保存更改吗？" : "有未保存的更改";
        if (show) Cancel.Focus();
        else afterClose = null;
    }

    internal void Finish()
    {
        Closed?.Invoke();
        afterClose?.Invoke();
    }

    internal static TextBlock Section(string label, double top = 0) =>
        T(label, 16, "White", true).Space(0, top);

    internal static CheckBox Switch(string label, string description, bool value)
    {
        var box = new CheckBox { Content = label, Tag = description, IsChecked = value };
        AutomationProperties.SetHelpText(box, description);
        box.Click += (_, _) =>
        {
            if (!SystemParameters.ClientAreaAnimation || box.Template.FindName("Thumb", box) is not UIElement thumb) return;
            var slide = new TranslateTransform();
            thumb.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(box.IsChecked == true ? -20 : 20,
                0, TimeSpan.FromMilliseconds(150)) { EasingFunction = new QuadraticEase() });
        };
        return box;
    }

    internal static Button ActionButton(string label, Action click, string icon)
    {
        var button = Btn(label, click, "#0FFFFFFF", Ink, icon, 36);
        button.Padding = M(13, 0, 13, 0);
        AutomationProperties.SetName(button, label);
        return button;
    }

    internal Border Card(string title, string hint, FrameworkElement action, bool field = false)
    {
        var label = T(title, 15, Ink, true);
        var info = Para(hint, Hint).Space(0, 4, 12);
        info.LineHeight = 21;
        var text = Col(label, info);
        return new Border
        {
            Style = (Style)Resources["Card"],
            Child = field ? Col(text, action.Space(0, 12)) : Dock(text, action)
        };
    }

    internal static DockPanel Entry(Control input, string label, Button button)
    {
        input.Background = Brushes.Transparent;
        input.Foreground = B(Ink);
        input.BorderThickness = new Thickness(0);
        input.Padding = M(9, 4, 9, 4);
        input.FontSize = 14;
        input.VerticalContentAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(input, label);
        var edge = Box(input, "#0E1014", 0, 8);
        edge.BorderThickness = new Thickness(1);
        edge.BorderBrush = B("#3D424C");
        edge.Height = 38;
        input.IsKeyboardFocusWithinChanged += (_, _) =>
            edge.BorderBrush = B(input.IsKeyboardFocusWithin ? Accent : "#3D424C");
        return Dock(edge, button.Space(10));
    }

    internal ListBox SourcePicker(string[] sources, string current, TextBlock help)
    {
        string[] icons = ["\uE774", "\uE909", "\uE9D9", "\uE8B7", "\uE8F1"];
        var picker = new ListBox { FontSize = 13, Margin = M(0, 12) };
        AutomationProperties.SetName(picker, "默认搜索源");
        picker.ItemsPanel = (ItemsPanelTemplate)Resources["SourceStrip"];
        for (int i = 0; i < sources.Length; i++)
            picker.Items.Add(new ListBoxItem
            {
                Content = sources[i], Tag = icons[i], HorizontalContentAlignment = HorizontalAlignment.Center
            });
        picker.SelectionChanged += (_, e) =>
        {
            if (!HasSelection(picker, e)) return;
            help.Text = sources[picker.SelectedIndex] switch
            {
                OsuAccount.Source => "使用 osu! 官网的谱面目录。请先在「账号」中连接 osu! 账号。",
                "Mania Tracker" => "按键型和段位搜索谱面。请先在「账号」中填写 Tracker 个人密钥。",
                "授权文件库" => "只搜索可从已授权文件库获取的谱面。",
                "本地谱库" => "搜索已扫描的本地谱面，无需联网。",
                _ => "从 osu.direct 获取谱面信息和社区标签，无需登录。"
            };
        };
        picker.SelectedIndex = Math.Max(0, Array.IndexOf(sources, current));
        return picker;
    }
}
