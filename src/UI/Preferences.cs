namespace Mania;

public partial class MainView
{
    void SettingsPage()
    {
        Detach(heading);
        var s = vm.Config with
        {
        };
        var rows = Col();
        void Section(string title) => rows.Children.Add(T(title, 16, Light, true).Space(0, 13, 0, 8));
        TextBox PathField(string label, string value, bool exe = false)
        {
            var field = Edit(value);
            var pick = Btn("浏览", () =>
            {
                if (exe)
                {
                    var d = new Microsoft.Win32.OpenFileDialog { Filter = "osu! lazer|osu!.exe" };
                    if (d.ShowDialog(this) == true)
                        field.Text = d.FileName;
                }
                else
                {
                    var d = new Microsoft.Win32.OpenFolderDialog();
                    if (d.ShowDialog(this) == true)
                        field.Text = d.FolderName;
                }
            });
            var l = T(label, 13, Muted);
            l.Width = 165;
            rows.Children.Add(Dock(field, pick.Space(9), l).Space(0, 8, 8));
            return field;
        }
        Section("文件库与保存位置");
        var library = PathField("已授权文件库", s.Library);
        rows.Children.Add(Para("选择你有权使用的本地、同步或网络共享文件夹。仅读取其中的 .osz 谱包和 .osu 谱面，原文件始终保留。").Space(165, 6));
        rows.Children.Add(Dock(Para("连接有权使用的 WebDAV 目录，自动下载队列中匹配的 .osz。").Space(0,3,10),Btn("联网文件库",()=>{ConnectLibrary();s.Remote=vm.Config.Remote;},Soft,Pink)).Space(165,8,8));
        rows.Children.Add(Dock(Para("从 osu! 官网或 SayoBot 获取 .osu，可自动换源并匹配本地音频。").Space(0,3,10),
            Btn("仅 .osu",()=>{OpenSayo();s.SayoEnabled=vm.Config.SayoEnabled;s.SayoMusic=vm.Config.SayoMusic;s.ChartSource=vm.Config.ChartSource;},Soft,Pink)).Space(165,8,8));
        var owned = PathField("已有谱面目录（可选）", s.OwnedFolder);
        var dest = PathField("保存到", s.Destination);
        rows.Children.Add(Rule().Space(0, 19));
        Section("osu! lazer");
        var game = PathField("游戏程序", s.Game, true);
        var data = PathField("游戏数据目录", s.DataFolder);
        rows.Children.Add(Para("数据目录应包含 files 子目录。只读识别文件，导入由游戏处理。").Space(165, 6));
        void Flag(string label, bool initial, Action<bool> change)
        {
            var b = new CheckBox { Content = T(label), IsChecked = initial, VerticalContentAlignment = VerticalAlignment.Center };
            b.Click += (_, _) => change(b.IsChecked == true);
            rows.Children.Add(b.Space(165, 12));
        }
        Flag("启动时扫描本地谱库", s.AutoScan, v => s.AutoScan = v);
        Flag("获取后自动导入 lazer（关闭时仅保存）", s.AutoImport, v => s.AutoImport = v);
        Flag("识别到导入谱面后清理导入临时副本", s.Cleanup, v => s.Cleanup = v);
        rows.Children.Add(Rule().Space(0, 19));
        Section("数据来源");
        rows.Children.Add(Row(T("osu! 官网账号", 13, Muted).Space(0, 0, 80),
            Btn(vm.Osu.Connected ? vm.Osu.Username + "  ·  管理授权" : "连接 osu! 账号", () => Navigate(8)),
            T("账号资料、成绩和官网谱面搜索", 12, Muted).Space(12)).Space(0, 9, 0, 8));
        var token = new PasswordBox { Background = B(Input), Foreground = B(Light), CaretBrush = B(Pink), Padding = new Thickness(7), BorderBrush = B(Line) };
        try
        {
            token.Password = s.Token();
        }
        catch { Say("无法解密旧密钥，请重新填写"); }
        var lbl = T("Tracker 个人密钥", 13, Muted);
        lbl.Width = 165;
        rows.Children.Add(Dock(token, Flat("申请密钥", () => Open("https://mania-tracker.com/developers"), "\uE8A7"), lbl).Space(0, 9, 8));
        rows.Children.Add(Para("密钥由当前 Windows 用户加密保存。留空可使用公开目录和本地分析。").Space(165, 5));
        Flag("从 osu! 封面服务加载封面", s.Covers, v => s.Covers = v);
        var selector = new ContentControl();
        void SelectSource(string source)
        {
            s.Source = source;
            selector.Content = Choice(source, sources, SelectSource);
        }
        SelectSource(s.Source);
        rows.Children.Add(Row(T("默认搜索源", 13, Muted).Space(0, 0, 95), selector).Space(0, 14, 0, 16));
        void Save()
        {
            if (vm.Scanning || vm.Importing || vm.Jobs.Any(j => j.State is "获取中" or "重试中"))
            {
                Say("请等扫描或获取完成后保存");
                return;
            }
            s.Library = library.Text.Trim();
            s.OwnedFolder = owned.Text.Trim();
            s.Destination = dest.Text.Trim();
            s.DataFolder = data.Text.Trim();
            s.Game = game.Text.Trim();
            s.Detect();
            try
            {
                Transfer.Validate(s);
                foreach (var path in new[] { s.Library, s.OwnedFolder })
                if (path != "" && !Directory.Exists(path))
                    throw new IOException("文件夹不可用  " + path);
                if (s.Game != "" && !File.Exists(s.Game))
                    throw new IOException("请检查游戏路径");
                s.SetToken(token.Password.Trim());
                vm.Config = s with
                {
                };
                vm.Store.Save("settings", vm.Config);
                if(preview==null) vm.WatchGame();
                src = s.Source;
                Navigation();
                Say("设置已保存，正在更新索引");
                _ = vm.Scan();
            }
            catch (Exception ex) { Say(ex.Message); }
        }
        var footer = Dock(T("更改文件夹后将自动重新扫描", 12, Muted), Row(Flat("打开配置目录", () => Open(vm.Store.Root), "\uE8B7"), Hot("保存设置", Save, "\uE74E").Space(10)));
        content.Content = Frame(Scroll(rows), heading, footer.Space(0, 15)).Space(26, 22, 26, 20);
    }
    static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
}
