namespace Mania;

public partial class MainView
{
    [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
    static extern int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr token, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    static string BrowserDownloads()
    {
        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        return SHGetKnownFolderPath(in downloads,0,IntPtr.Zero,out var path)==0 ? path :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
    }
    void ChooseBrowserFolder()
    {
        var dialog=new Microsoft.Win32.OpenFolderDialog {
            Title="选择 OPP 或浏览器保存 .osz 的目录（仅匹配队列任务）",
            InitialDirectory=vm.Config.Inbox=="" ? BrowserDownloads() : vm.Config.Inbox
        };
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            vm.ChooseInbox(dialog.FolderName);
            Say("正在接收此文件夹中的 .osz，只处理匹配的谱面组");
            _=vm.CheckArrivals();
        }
        catch(Exception e){Say(e.Message);}
    }
    void ShowOfficial(Chart map, bool game, bool series=false)
    {
        if(!series && seriesJob!=null)EndSeries();
        try
        {
            if(game)
            {
                vm.WatchGame();
                using var p=Process.Start(Official.InGame(vm.Config,map));
                if(!series)Say("请在 lazer 详情页点击下载，完成后将自动核对队列");
            }
            else
            {
                if(vm.Config.Inbox=="" && Directory.Exists(BrowserDownloads())) vm.ChooseInbox(BrowserDownloads());
                Open(Official.Website(map));
                Say(vm.Config.Inbox=="" ? "请在官网点击下载，再选择浏览器的下载目录" :
                    "请在官网点击下载。正在接收 .osz   ·   "+vm.Config.Inbox);
            }
        }
        catch(Exception e){if(series)EndSeries(); Say(e.Message);}
    }
    Job? seriesJob;
    void EndSeries()
    {
        seriesJob=null;
        if(tab==1)Tasks();
    }
    void NextOfficial()
    {
        if(vm.Scanning) {Say("请等已有谱面扫描完成后再开始连续看谱");return;}
        if(!vm.WatchingGame) {vm.WatchGame(); if(!vm.WatchingGame){Say("未能监听游戏文件，检查游戏数据目录");return;}}
        seriesJob=vm.NextOfficialJob();
        if(tab==1)Tasks();
        if(seriesJob==null){Say("没有更多待获取谱面");return;}
        ShowOfficial(DownloadTarget(seriesJob),true,true);
    }
    void FollowOfficial()
    {
        if(seriesJob==null || vm.Scanning)return;
        if(seriesJob.State=="已确认") NextOfficial();
        else if(seriesJob.State!="待获取" || !vm.Jobs.Contains(seriesJob)) EndSeries();
    }
    Button? networkButton;
    void ConnectLibrary()
    {
        var current=vm.Config.Remote;
        var dialog=Modal(this,"联网文件库",655,521);
        var address=Edit(current.Folder);
        var account=Edit(current.User);
        var password=new PasswordBox { Background=B(Input),Foreground=B(Light),Padding=new Thickness(8),
            BorderBrush=B(Line),CaretBrush=B(Pink),VerticalContentAlignment=VerticalAlignment.Center };
        var hint=Para(current.Credential=="" ? "无需登录时，账号和密码均可留空。" :
            "密码已加密保存。原地址和账号不变时可留空沿用，更换地址需重新填写。",Muted);
        var state=Para(current.Enabled ? $"当前索引 {vm.Index.Remote?.Files.Count??0:N0} 个谱包" : "尚未连接。点“测试连接”只读取文件列表。",Muted);
        var agree=new CheckBox { Content=T("我有权访问此目录并使用其中的谱包",13,Light),IsChecked=current.Enabled,
            VerticalContentAlignment=VerticalAlignment.Center };
        var status=Box(state,Input,12);
        var fields=Col(T("连接 WebDAV 文件夹",20,Light,true),
            Para("填写存放 .osz 的 HTTPS 目录。读取该目录第一层，以文件名开头的谱面组 ID 匹配，例如 12345 歌名.osz。").Space(0,6),
            T("文件夹地址",12,Muted,true).Space(0,14),address.Space(0,6));
        var pair=new System.Windows.Controls.Primitives.UniformGrid { Columns=2, Rows=1 };
        pair.Children.Add(Col(T("文件库账号",12,Muted),account.Space(0,5)).Space(0,0,6));
        pair.Children.Add(Col(T("应用密码",12,Muted),password.Space(0,5)).Space(6));
        fields.Children.Add(pair.Space(0,13));
        fields.Children.Add(hint.Space(0,5));
        fields.Children.Add(agree.Space(0,14));
        fields.Children.Add(status.Space(0,14));
        using var stop=new CancellationTokenSource();
        dialog.Closed+=(_,_)=>stop.Cancel();
        var token=stop.Token;
        bool active=false;
        Button? test=null,connect=null,disconnect=null;
        void SetBusy(bool busy)
        {
            active=busy;
            fields.IsEnabled=!busy;
            test!.IsEnabled=connect!.IsEnabled=!busy;
            disconnect!.IsEnabled=current.Enabled && !busy;
        }
        async void RunConnection(bool save,bool clear=false)
        {
            if(active)return;
            if(!clear && agree.IsChecked!=true){state.Text="请确认你有权使用该文件库。";return;}
            SetBusy(true);
            try
            {
                if(clear)
                {
                    await vm.SetRemote(new(),null);
                    if(!token.IsCancellationRequested)dialog.Close();
                    return;
                }
                var settings=address.Text.Trim()==current.Folder && account.Text.Trim()==current.User &&
                    password.Password.Length==0 && current.Enabled ? current :
                    RemoteLibrary.Create(address.Text,account.Text,password.Password);
                state.Text="正在读取文件列表…";
                state.Foreground=B(Muted);
                var listing=await Task.Run(()=>WebDav.List(settings,token),token);
                if(token.IsCancellationRequested)return;
                var matched=vm.Jobs.Where(j=>j.State=="待获取" && listing.Files.ContainsKey(j.Map.Set))
                    .Select(j=>j.Map.Set).Distinct().ToList();
                long sum=matched.Sum(id=>Math.Max(0,listing.Files[id].Size));
                var size=sum>0 ? $"   ·   至少 {sum/1048576d:N1} MB":"";
                state.Text=$"找到 {listing.Files.Count:N0} 组   ·   匹配待获取 {matched.Count:N0} 组{size}";
                state.Foreground=B(Green);
                if(!save)return;
                await vm.SetRemote(settings,listing);
                if(!token.IsCancellationRequested)
                {
                    dialog.Close();
                    Say(matched.Count>0 ? $"已连接，已匹配 {matched.Count:N0} 组，正在处理队列" : "已连接，本次没有匹配的待获取项");
                }
            }
            catch(Exception e)
            {
                if(!token.IsCancellationRequested){state.Text=Session.NetworkError(e);state.Foreground=B(Pink);}
            }
            finally {if(!token.IsCancellationRequested)SetBusy(false);}
        }
        test=Btn("测试连接",()=>RunConnection(false));
        disconnect=Flat("断开连接",()=>RunConnection(false,true));
        connect=Hot("连接并下载",()=>RunConnection(true),"\uE896");
        SetBusy(false);
        var footer=Dock(disconnect,Row(Flat("取消",dialog.Close),test.Space(4),connect.Space(9)));
        dialog.Content=Frame(Scroll(fields.Space(0,0,6)),null,footer.Space(0,12)).Space(24,21,20,20);
        dialog.ShowDialog();
    }
    FrameworkElement AcquisitionPanel()
    {
        var enabled=vm.Config.Remote.Enabled;
        var inbox=vm.Config.Inbox;
        string summary=vm.Scanning ? vm.ScanStatus : enabled ?
            vm.RemoteIssue!="" ? vm.RemoteIssue : $"联网库 {vm.Index.Remote?.Files.Count??0:N0} 组   ·   未匹配项可从官网或 lazer 获取" :
            "在官网或 lazer 详情页点下载，完成后自动匹配。";
        if (!vm.Scanning && vm.Config.SayoEnabled)
        {
            var cached = vm.Jobs.Count(j => j.WaitingAudio);
            summary = $"{chartSources[vm.Config.ChartSource]}   ·   待音频 {cached:N0} 组";
        }
        else if (!vm.Scanning && !enabled) summary = "下载谱包   ·   6 个镜像与 osu! 官网";
        var actions=Row();
        if(inbox!="")actions.Children.Add(Flat("停止接收",()=>vm.ChooseInbox("")));
        if(vm.Config.Game!="" && (seriesJob!=null || vm.NextOfficialJob() != null))
        {
            if(seriesJob!=null)summary="连续看谱中   ·   "+seriesJob.Map.Title;
            actions.Children.Add(Btn(seriesJob==null?"连续看谱":"停止连续",()=>{if(seriesJob==null)NextOfficial();else EndSeries();},
                Soft,seriesJob==null?Green:Gold).Tip("在 lazer 打开首项，游戏内下载完成后自动打开下一项。每组都由你在游戏里点击下载。").Space(0,0,7));
        }
        actions.Children.Add(Btn(inbox=="" ? "接收 .osz":"更改接收目录",ChooseBrowserFolder,Soft,Light,"\uE8B7")
            .Tip("选择 OPP 或浏览器保存 .osz 的文件夹，按谱面组和难度匹配，保留原件"));
        actions.Children.Add(networkButton=Btn("联网文件库",ConnectLibrary,Soft,Pink,"\uE753").Space(7));
        actions.Children.Add(sayoButton=Btn("仅 .osu",OpenSayo,Soft,Light).Tip("下载谱面文本并匹配本地音频").Space(7));
        actions.Children.Add(packButton=Btn("下载谱包",DownloadPending,Aqua,"#112C35","\uE896",36)
            .Tip("为待获取、失败、已暂停和排队中的单谱任务选择谱包下载源")
            .EnabledWhen(vm.Jobs.Any(CanDownload), "暂无需要下载的谱包").Space(7));
        string second=inbox=="" ? vm.Config.SayoEnabled ? "谱面目录   ·   " + SayoCharts.Root(vm.Config) : "可接收 OPP 或浏览器保存的完整 .osz。" :
            vm.InboxIssue!="" ? vm.InboxIssue : "接收 .osz   ·   "+inbox;
        var lines=Col(T(summary,13,Light,true).Tip(summary),T(second,11.5,Muted).Tip(second).Space(0,5));
        return Box(Dock(lines.Space(0,0,8),actions),Ui.Panel,12);
    }
}
