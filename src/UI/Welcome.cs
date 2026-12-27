using System.Windows.Automation;

namespace Mania;

internal sealed class Onboarding
{
    public bool Entered { get; set; }
    public bool Automatic { get; set; } = true;
    public HashSet<string> Seen { get; set; } = [];
}

public partial class MainView
{
    readonly Onboarding onboarding;

    void SaveOnboarding()
    {
        try { vm.Store.Save("onboarding", onboarding); }
        catch (Exception ex) { Say("未能保存引导进度：" + ex.Message); }
    }

    FrameworkElement Welcome(Func<Task> enter)
    {
        var connect = Hot("连接 osu! 账号", async () =>
        {
            if (ShowOsuLogin()) await enter();
        }, "\uE77B");
        connect.IsDefault = true;
        connect.Height = 44;
        AutomationProperties.SetName(connect, "连接 osu! 账号");
        var skip = Flat("暂时跳过", async () => await enter());
        skip.Height = 40;
        skip.HorizontalAlignment = HorizontalAlignment.Center;
        skip.ToolTip = "稍后可在「osu! 账号」中连接";

        static UIElement Benefit(string icon, string text) =>
            Row(I(icon, 17, Pink), T(text, 15).Space(14)).Space(0, 16);

        var intro = Col(T("欢迎使用 Mania Downloader", 14, Pink, true),
            T("关联你的 osu! 账号", 29, Light, true).Space(0, 7, 0, 10),
            Benefit("\uE9D9", "查看最佳成绩和最近游玩"),
            Benefit("\uE734", "根据个人表现查找适合你的 PP 图"),
            Benefit("\uE721", "搜索官网谱面，筛出还没有成绩的难度"),
            Rule().Space(0, 26, 0, 18),
            Para(vm.Osu.Unreadable ? "之前的授权无法读取，请重新连接。你的 osu! 密码只需在官网填写。" :
                "接下来会引导你创建个人 OAuth 应用并在官网授权。\n只在 osu! 官网输入密码。"),
            connect.Space(0, 18), skip.Space(0, 4),
            Centered("公开搜谱和本地谱库无需登录，可稍后在「osu! 账号」连接。", 12));
        intro.VerticalAlignment = VerticalAlignment.Center;
        var panel = Box(Dock(intro.Space(46, 0, 46), null, WelcomeArtwork()), Ui.Panel, 0, 18);
        panel.BorderBrush = B(Line);
        panel.BorderThickness = new Thickness(1);
        panel.Width = 854;
        panel.Height = 492;
        return Box(new Viewbox
        {
            Child = panel, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(28),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        }, Bg, 0, 0);
    }

    static FrameworkElement WelcomeArtwork()
    {
        var art = new Canvas { Width = 366, Height = 490, Background = Gradient(Side, "#462B40", 65) };
        art.Clip = new RectangleGeometry(new Rect(0, 0, 385, 490), 17, 17);
        art.Children.Add(Brand().Space(35, 31));
        var lanes = new Canvas { RenderTransform = new SkewTransform(-9, 0) };
        art.Children.Add(lanes.Space(113, 0));
        for (int i = 0; i < 4; i++)
        {
            var lane = Box(null, Side, 0, 6);
            lane.Width = 52;
            lane.Height = 322;
            lane.Background = Gradient("#00" + Bg[1..], "#BA" + Bg[1..], 90);
            lanes.Children.Add(lane.Space(58 * i, 56));
            var key = Box(Centered("DFJK"[i].ToString(), 16, i == 1 ? "#311225" : Light), i == 1 ? Pink : Soft, 0, 7);
            key.Width = 52;
            key.Height = 39;
            lanes.Children.Add(key.Space(58 * i, 388));
        }
        void Note(int column, int y, int length = 0)
        {
            var tone = column is 0 or 3 ? "#C5A4FF" : Pink;
            var x = 58 * column + 3;
            if (length > 0)
            {
                var tail = Box(null, tone, 0, 5);
                tail.Background = Gradient("#14" + tone[1..], "#90" + tone[1..], 90);
                tail.Width = 46;
                tail.Height = length + 8;
                lanes.Children.Add(tail.Space(x, y - length));
            }
            var note = Box(null, tone, 0, 4);
            note.Width = 46;
            note.Height = 11;
            lanes.Children.Add(note.Space(x, y));
        }
        Note(3, 124, 94);
        Note(1, 156);
        Note(0, 199);
        Note(2, 199);
        Note(3, 248);
        Note(0, 300, 64);
        Note(2, 332);
        Note(1, 366, 122);
        var line = Box(null, Pink, 0, 2);
        line.Width = 250;
        line.Height = 3;
        lanes.Children.Add(line.Space(-12, 377));
        return art;
    }
}
