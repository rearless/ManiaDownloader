namespace Mania;

public partial class MainView
{
    CancellationTokenSource? playerRequest;
    internal Func<string, string, CancellationToken, Task<PlayerProfile>> FetchPlayerProfile { get; init; } = PlayerApi.Profile;
    string? pendingPlayer;
    PlayerProfile? player;
    int playerKeys = 7;
    bool playerRecent, showMsd;
    const string HistoryOverall = "历史 Overall";
    string playerAxis = HistoryOverall;
    string playerError = "", trendError = "", bestError = "", recentError = "";
    RatingPoint[]? historyPoints;
    PlayerPlay[]? bestPlays, recentPlays;
    TextBox playerField = null!;
    ContentControl playerBody = null!, plotHost = null!, playHost = null!;
    ScrollViewer playerScroll = null!;
    string playerOverride = "";
    Button? playerRefresh;

    void StopPlayer()
    {
        playerRequest?.Cancel();
        playerRequest = null;
        pendingPlayer = null;
    }
    void PlayerPage()
    {
        playerKeys = draft.Keys is 4 or 7 ? draft.Keys : vm.Config.PreferredKeys;
        playerOverride = vm.Store.Read("player-account","");
        playerField = Edit(playerOverride, 190).Tip("输入玩家名、@玩家名或 osu! 用户 ID，按回车查询并记住");
        playerField.KeyDown += (_,e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = LoadPlayer(playerField.Text); } };
        var account = Row(Flat("使用本机账号",()=>_ = LoadPlayer(""),"\uE77B").Tip("从 lazer 的 game.ini 读取用户名"),
            playerField.Space(6), Hot("查询",()=>_ = LoadPlayer(playerField.Text)).Space(7),
            playerRefresh = Btn("",()=>_ = LoadPlayer(player == null ? playerField.Text : playerOverride),Soft,Pink,"\uE72C",36).Space(7).Tip("重新读取 Tracker 数据"));
        account.IsEnabled = vm.Config.Secret.Length > 0;
        var host = new Grid();
        account.Name = "TrackerQuery";
        host.Children.Add(heading);
        account.HorizontalAlignment = HorizontalAlignment.Right;
        host.Children.Add(account.Space(0,0,0,16));
        playerBody = new();
        playerScroll = Scroll(playerBody);
        playerScroll.Name = "TrackerReport";
        content.Content = Frame(playerScroll,host).Space(24,19,24,14);
        _ = LoadPlayer(playerOverride);
    }
    static string PlayerProblem(Exception ex) => ex switch
    {
        OperationCanceledException => "Mania Tracker 查询超时，已重试一次。请检查网络后再试。",
        System.Net.Http.HttpRequestException => "暂时无法连接 Mania Tracker，请稍后刷新",
        JsonException => "Tracker 返回的数据格式异常",
        System.Security.Cryptography.CryptographicException => "请在软件设置中重新填写 Tracker 个人密钥",
        _ => ex.Message
    };
    async Task LoadPlayer(string account, int? mode = null)
    {
        account = account.Trim();
        if (mode == null && pendingPlayer == account) return;
        StopPlayer();
        using var request = new CancellationTokenSource();
        playerRequest = request;
        var ct = request.Token;
        playerError = trendError = bestError = recentError = "";
        historyPoints = null;
        bestPlays = recentPlays = null;
        playerAxis = HistoryOverall;
        if (mode == null) player = null;
        else playerKeys = mode.Value;
        playerScroll.ScrollToTop();
        DrawPlayer();
        try
        {
            var key = vm.Config.Token();
            if (key.Length == 0) throw new InvalidOperationException("请在软件设置中填写 Tracker 个人密钥，然后返回此页。");
            if (mode == null)
            {
                pendingPlayer = account;
                string initialText = playerField.Text;
                string name = account == "" ? await Task.Run(()=>PlayerApi.LazerAccount(vm.Config.DataFolder), ct) : account;
                ct.ThrowIfCancellationRequested();
                if (name == "") throw new InvalidOperationException("未识别到本机账号。请在右上方输入 osu! 玩家名或数字 ID。");
                var result = await FetchPlayerProfile(key,name,ct);
                ct.ThrowIfCancellationRequested();
                pendingPlayer = null;
                player = result;
                playerOverride = account.Length > 0 ? result.Id.ToString() : "";
                if (vm.Store.Read("player-account","") != playerOverride)
                    vm.Store.Save("player-account", playerOverride);
                if (playerField.Text == initialText) playerField.Text = name;
                // Keep the selected mode visible even when this account has no rating for it.
            }
            if (player == null || !player.Modes.ContainsKey(playerKeys)) return;
            int id = player.Id, keys = playerKeys;
            DrawPlayer();
            async Task LoadSection<T>(Func<Task<T>> fetch, Action<T> assign, Action<string> failure, bool chart)
            {
                try
                {
                    var result = await fetch();
                    if (!ct.IsCancellationRequested) assign(result);
                }
                catch (Exception e) when (!ct.IsCancellationRequested) { failure(PlayerProblem(e)); }
                if (ct.IsCancellationRequested) return;
                if (chart) DrawCharts(); else DrawScores();
            }
            await Task.WhenAll(
                LoadSection(()=>PlayerApi.History(key,id,keys,ct),v=>historyPoints=v,s=>trendError=s,true),
                LoadSection(()=>PlayerApi.Plays(key,id,keys,false,ct),v=>bestPlays=v,s=>bestError=s,false),
                LoadSection(()=>PlayerApi.Plays(key,id,keys,true,ct),v=>recentPlays=v,s=>recentError=s,false));
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested) playerError = PlayerProblem(e);
        }
        finally
        {
            if (playerRequest == request)
            {
                playerRequest = null;
                pendingPlayer = null;
                if (playerError != "" || player == null || !player.Modes.ContainsKey(playerKeys)) DrawPlayer();
            }
        }
    }
    static TextBlock Centered(string label,double size=13,string color=Muted)
    {
        var item = T(label,size,color);
        item.HorizontalAlignment = HorizontalAlignment.Center;
        return item;
    }
    static Border Metric(string label,string number,string caption,string color)
    {
        var value = T(number,25,color,true).Tip(number);
        return Box(Col(T(label,12,Muted,true),value.Space(0,6),T(caption,11.5,Muted).Tip(caption).Space(0,4)),Ui.Panel,16,10);
    }
    static Border DanTile(string title, DanRating? dan,string color)
    {
        string note = dan?.Value is double v ? $"段位值 {v:0.00}" : "暂无评级";
        if (dan?.Have != null && dan.Need != null) note += $"   ·   样本 {dan.Have}/{dan.Need}";
        var card = Metric(title,(dan?.Label ?? "—") + (dan?.Beyond == true ? "  ↑" : ""),note,color);
        if (dan?.Full != null && dan.Total != null) card.ToolTip = $"样本齐全的分项  {dan.Full} / {dan.Total}";
        return card;
    }
    void DrawPlayer()
    {
        if (tab != 7) return;
        if (playerError != "" || player == null)
        {
            var loading = playerError == "";
            var panel = Col(Centered(loading ? "正在读取个人实力…" : "暂时无法显示个人数据",18,Light),
                Centered(loading ? "Mania Tracker" : playerError,13,Muted).Space(0,10));
            if (!loading)
            {
                var buttons = vm.Config.Secret.Length == 0
                    ? Row(Hot("去填写密钥", () => SettingsPage(PreferenceTab.Account)))
                    : Row(Btn("软件设置",()=>SettingsPage(PreferenceTab.Account)),Hot("重试",()=>_ = LoadPlayer(playerField.Text)).Space(8));
                buttons.HorizontalAlignment = HorizontalAlignment.Center;
                panel.Children.Add(buttons.Space(0,20));
            }
            playerBody.Content = Box(panel,Ui.Panel,42,12).Space(0,30);
            return;
        }
        var profile = player;
        var account = T(profile.Name ?? $"osu! #{profile.Id}",21,Light,true);
        var updated = profile.Computed?.ToString("yyyy-MM-dd HH:mm") ?? "未提供";
        var info = $"{(playerOverride == "" ? "本机账号" : "指定账号")}   ·   ID {profile.Id}   ·   评分时间 {updated}";
        var identifiers = Row(account);
        if (profile.Tracked == true) identifiers.Children.Add(Pill("已追踪",Green).Space(12));
        if (profile.Status != "ready")
            identifiers.Children.Add(Pill(profile.Status switch { "pending"=>"等待评分","failed"=>"最近计算失败",_=>"状态未知" },Gold).Space(8));
        var modes = Row();
        foreach (int k in profile.Modes.Keys.Append(4).Append(7).Distinct().Order())
            modes.Children.Add(Toggle(k+"K",k==playerKeys,()=>{ if (k!=playerKeys) _=LoadPlayer(playerOverride,k); }).Space(6));
        var header = Dock(Col(identifiers, T(info,12,Muted).Space(0,5)),
            modes,Box(Centered("\uE77B",22,Pink),"#43263A",0,26).Space(0,0,14));
        if (header.Children[0] is Border avatar)
        {
            avatar.Height=avatar.Width=50;
            ((TextBlock)avatar.Child).FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        }
        var body = Col(header.Space(0,0,0,16)).Space(0,0,10,12);
        playerBody.Content=body;
        if (!profile.Modes.TryGetValue(playerKeys,out var rating))
        {
            body.Children.Add(Box(Para($"Tracker 尚未提供该玩家的 {playerKeys}K 评分。可稍后点刷新重新读取。"),Ui.Panel,20));
            return;
        }
        var metrics = new System.Windows.Controls.Primitives.UniformGrid { Rows=1, Columns=4 };
        metrics.Children.Add(Metric("当前综合实力  /  MSD",rating.Overall?.ToString("0.00") ?? "—",
            rating.Provisional == true ? "暂定评级 · 样本不足" : rating.Overall != null && rating.Msd.GetValueOrDefault("EtternaOverall") == rating.Overall
                ? $"{playerKeys}K  ·  EtternaOverall" : $"Tracker  ·  {playerKeys}K", Pink).Space(0,0,9));
        metrics.Children.Add(DanTile("米键段位  /  Rice",rating.Rice,Gold).Space(0,0,9));
        metrics.Children.Add(DanTile("长条段位  /  LN",rating.Ln,Blue).Space(0,0,9));
        metrics.Children.Add(Metric("已分析成绩",rating.Plays?.ToString("N0") ?? "—","参与评分的游玩记录",Green));
        body.Children.Add(metrics);
        plotHost = new();
        playHost = new();
        body.Children.Add(plotHost.Space(0,12));
        body.Children.Add(playHost.Space(0,13));
        DrawCharts();
        DrawScores();
    }
    void DrawScores()
    {
        if (tab!=7 || player==null || !player.Modes.ContainsKey(playerKeys)) return;
        var records = playerRecent ? recentPlays : bestPlays;
        var error = playerRecent ? recentError : bestError;
        var choice = Row(Toggle("实力成绩",!playerRecent,()=>{playerRecent=false;DrawScores();}),
            Toggle("最近游玩",playerRecent,()=>{playerRecent=true;DrawScores();}).Space(6));
        var desc = playerRecent ? $"最近 100 条记录中的 {playerKeys}K" : $"按综合实力排序  ·  最多 30 条";
        var rows = Col(Dock(T(desc,12,Muted).Space(14),null,choice).Space(0,0,0,10));
        playHost.Content = rows;
        if (records == null || records.Length == 0)
        {
            rows.Children.Add(Box(Centered(error != "" ? error : records == null ? "正在读取成绩…" : "暂无对应成绩"),Ui.Panel,19));
            return;
        }
        FrameworkElement Cell(string text,int width,string color=Muted,bool bold=false)
        {
            var block=T(text,12.5,color,bold).Tip(text);
            block.Width=width;
            block.TextAlignment=TextAlignment.Right;
            return block;
        }
        rows.Children.Add(Dock(T("歌曲 / 难度",12,Muted),Row(Cell("模组 / 倍速",124),Cell("准确率",93),Cell("PP",74),
            Cell(playerRecent?"评级":"实力分",78),Cell("游玩时间",135))).Space(14,0,14,7));
        foreach (var play in records)
        {
            var title=T(play.Title,13.5,Light,true);
            var labels=Col(title,T($"{play.Artist}   ·   {play.Version}",11.5,Muted).Space(0,3));
            var mods = $"{play.Mods}  {play.Rate?.ToString("0.##") ?? "—"}×";
            var score = playerRecent ? play.Rank : play.Rating?.ToString("0.00");
            var right=Row(Cell(mods,124),Cell(play.Accuracy?.ToString("P2",CultureInfo.InvariantCulture).Replace(" ","") ?? "—",93,Green,true),
                Cell(play.Pp?.ToString("0.##") ?? "—",74,Light),Cell(score??"—",78,Pink,true),Cell(play.Played?.ToString("MM-dd  HH:mm") ?? "—",135));
            var row=Box(Dock(labels,right),Ui.Panel,12,7).Space(0,0,0,5);
            row.ToolTip = $"{play.Title}  /  {play.Version}\n{play.Played:yyyy-MM-dd HH:mm}    ID {play.Id}" +
                (play.Excluded==null ? "" : $"\n未计入  ·  {play.Excluded}");
            rows.Children.Add(row);
        }
    }
}
