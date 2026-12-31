using System.Windows.Automation;
using System.Windows.Controls.Primitives;

namespace Mania;

public partial class SettingsPanel
{
    static readonly (string Name, string Color)[] swatches =
    [
        ("珊瑚粉", Pink), ("紫罗兰", "#BC99FF"), ("晴空蓝", "#80B6FF"),
        ("湖水青", "#5AD5E2"), ("薄荷绿", "#64DBA8"), ("杏橙", "#FFAA70")
    ];

    internal Appearance DraftAppearance { get; private set; } = new();
    internal string[] DraftHidden { get; private set; } = [];
    internal string[] DraftPrimary { get; private set; } = [];
    internal TextBox CustomColor { get; } = Edit("", 116);
    internal bool ValidColor => IsRgb(CustomColor.Text);

    static RadioButton Option(string name, string group, FrameworkElement icon)
    {
        var button = new RadioButton
        {
            GroupName = group, Content = Row(icon, new TextBlock { Text = name }.Space(11))
        };
        AutomationProperties.SetName(button, name);
        return button;
    }

    internal void AddAppearance(Appearance initial, Action changed)
    {
        DraftAppearance = initial with { Accent = IsRgb(initial.Accent) ? initial.Accent.ToUpperInvariant() : Pink };
        var dark = Option("深色", "Mode", I("\uE708", 18, Light));
        var light = Option("浅色", "Mode", I("\uE706", 18, Light));
        (initial.LightMode ? light : dark).IsChecked = true;
        var modes = new UniformGrid { Columns = 2, Children = { dark, light } }.Space(-5, 7, -5);
        var colors = new UniformGrid { Columns = 3 }.Space(-5, 7, -5);
        var reduce = Switch("减少动效", "关闭侧栏伸缩、页面淡入和开关滑动。系统关闭动画时，软件也会关闭动效。", initial.ReduceMotion);
        var preview = Box(null, Pink, 0, 10);
        preview.Height = preview.Width = 20;
        preview.VerticalAlignment = VerticalAlignment.Center;
        var note = T("输入六位色值，软件会自动调整明暗以保证文字清晰。", 13, Muted);
        CustomColor.Text = DraftAppearance.Accent;
        CustomColor.CharacterCasing = CharacterCasing.Upper;
        CustomColor.FontFamily = new FontFamily("Consolas");
        CustomColor.FontSize = 15;
        CustomColor.ToolTip = "十六进制颜色，例如 #FF7889";
        AutomationProperties.SetName(CustomColor, "自定义主题色");

        bool updating = false;
        void Preview()
        {
            if (updating) return;
            updating = true;
            try
            {
                DraftAppearance = new Appearance(light.IsChecked == true,
                    ValidColor ? CustomColor.Text : DraftAppearance.Accent, reduce.IsChecked == true);
                foreach (var item in colors.Children.OfType<RadioButton>())
                    item.IsChecked = ValidColor && (string)item.Tag == DraftAppearance.Accent;
                note.Text = ValidColor ? "输入六位色值，软件会自动调整明暗以保证文字清晰。" : "请输入 # 和六位十六进制数字，例如 #FF7889。";
                note.Foreground = B(ValidColor ? Muted : "#FF91A6");
                CustomColor.BorderBrush = B(ValidColor ? Line : "#FF91A6");
                changed();
                if (!MotionEnabled) Body.BeginAnimation(OpacityProperty, null);
            }
            finally { updating = false; }
        }
        foreach (var (name, hex) in swatches)
        {
            // Swatches show the input colors even when the active accent changes.
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 19, Height = 19, Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex))
            };
            var choice = Option(name, "Accent", dot);
            choice.Tag = hex;
            choice.ToolTip = hex;
            choice.IsChecked = hex == DraftAppearance.Accent;
            choice.Checked += (_, _) => { if (!updating) CustomColor.Text = hex; };
            colors.Children.Add(choice);
        }
        light.Checked += (_, _) => Preview();
        dark.Checked += (_, _) => Preview();
        reduce.Checked += (_, _) => Preview();
        reduce.Unchecked += (_, _) => Preview();
        CustomColor.TextChanged += (_, _) => Preview();
        var reset = ActionButton("恢复默认", () =>
        {
            updating = true;
            dark.IsChecked = true;
            reduce.IsChecked = false;
            CustomColor.Text = Pink;
            updating = false;
            Preview();
        }, "\uE72C");
        var custom = Row(T("自定义", 14, Light, true), preview.Space(16), CustomColor.Space(10), note.Space(14));
        AddPage(PreferenceTab.Appearance, "即时预览整个软件的配色，保存后下次启动继续使用。",
            Dock(Section("界面模式"), reset), modes,
            Section("主题色", 20), colors, custom.Space(1, 10),
            Section("界面动效", 25), reduce);
    }

    internal void AddSidebar(string[] hidden, string[] primary,
        IEnumerable<(string Key, string Label, bool Management)> entries, Action changed)
    {
        var work = new UniformGrid { Columns = 2 }.Space(-10);
        var manage = new UniformGrid { Columns = 2 }.Space(-10);
        var switches = new Dictionary<string, CheckBox>();
        var placements = new Dictionary<string, (RadioButton Main, RadioButton More)>();
        var count = Section("");
        bool restoring = false;
        var defaults = Settings.DefaultPrimarySidebar;
        Button restore = null!, reset = null!;
        restore = ActionButton("全部显示", () =>
        {
            restoring = true;
            foreach (var item in switches.Values) item.IsChecked = true;
            restoring = false;
            Update();
        }, "\uE73E");
        reset = ActionButton("恢复默认分组", () =>
        {
            restoring = true;
            foreach (var (key, pair) in placements)
                (defaults.Contains(key) ? pair.Main : pair.More).IsChecked = true;
            restoring = false;
            Update();
        }, "\uE72C");

        void Update(bool notify = true)
        {
            if (restoring) return;
            DraftHidden = switches.Where(p => p.Value.IsChecked != true).Select(p => p.Key).ToArray();
            // Hiding a shortcut leaves its position intact for when it is shown again.
            DraftPrimary = placements.Where(p => p.Value.Main.IsChecked == true).Select(p => p.Key).ToArray();
            count.Text = $"侧栏入口   {switches.Count - DraftHidden.Length} / {switches.Count}";
            restore.IsEnabled = DraftHidden.Length != 0;
            restore.Opacity = restore.IsEnabled ? 1 : .55;
            reset.IsEnabled = !DraftPrimary.SequenceEqual(defaults);
            reset.Opacity = reset.IsEnabled ? 1 : .55;
            if (notify) changed();
        }

        foreach (var (key, label, management) in entries)
        {
            var item = Switch(label, "", !hidden.Contains(key));
            switches.Add(key, item);
            UIElement? choice = null;
            if (key != "launch")
            {
                RadioButton Place(string location, bool selected)
                {
                    var button = new RadioButton
                    {
                        Content = location, IsChecked = selected, Style = (Style)Resources["SidebarPlacement"]
                    };
                    AutomationProperties.SetName(button, label + "放入" + location);
                    button.Checked += (_, _) => Update();
                    return button;
                }
                bool outside = primary.Contains(key);
                var main = Place("主导航", outside);
                var more = Place("更多功能", !outside);
                placements.Add(key, (main, more));
                var group = Box(Row(main, more), Input, 3, 8).Space(8, 0, 8);
                group.VerticalAlignment = VerticalAlignment.Center;
                group.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding("IsChecked") { Source = item });
                choice = group;
            }
            item.Checked += (_, _) => Update();
            item.Unchecked += (_, _) => Update();
            var row = Col(Dock(item, choice), Rule()).Space(10, 0, 10);
            (management ? manage : work).Children.Add(row);
        }
        Update(false);
        AddPage(PreferenceTab.Sidebar, "用开关显示或隐藏入口，选择「主导航」可直接访问。谱面搜索和软件设置始终保留。",
            Dock(count, Row(reset, restore.Space(10))), Section("工作区", 16), work, Section("管理与快捷操作", 24), manage);
    }
}
