namespace Mania;

public partial class MainView
{
    static string OsuProblem(Exception e) => e switch
    {
        OperationCanceledException => "连接超时，请稍后重试。",
        JsonException => "官网返回的数据格式异常，请稍后重试。",
        System.Net.Http.HttpRequestException { StatusCode: null } => "暂时无法连接 osu! 官网，请检查网络。",
        System.Security.Cryptography.CryptographicException => "无法使用当前 Windows 用户保存授权。",
        System.ComponentModel.Win32Exception => "未能打开默认浏览器，请检查系统设置。",
        InvalidOperationException or IOException or System.Net.Http.HttpRequestException or TimeoutException => e.Message,
        _ => "操作失败，请检查网络和本机配置目录后重试。"
    };

    bool ShowOsuLogin(bool chat = false)
    {
        string title = chat ? "授权好友聊天" : "连接 osu! 账号";
        bool reuse = chat && vm.Osu.Connected;
        var dialog = Modal(this, title, 586, chat ? 608 : 554);
        using var stop = new CancellationTokenSource();
        var ct = stop.Token;
        var id = Edit(vm.Osu.ClientId > 0 ? vm.Osu.ClientId.ToString() : "", 116);
        id.MaxLength = 10;
        var secret = new PasswordBox
        {
            Background = B(Input), Foreground = B(Light), CaretBrush = B(Pink), Padding = M(8, 4, 8, 4),
            BorderBrush = B(Line), VerticalContentAlignment = VerticalAlignment.Center, Height = 32, MaxLength = 512
        };
        var status = Para("", Gold);
        var submit = Hot("在浏览器中授权", () => { }, "\uE8A7");
        submit.IsDefault = true;
        submit.Click += async (_, _) =>
        {
            if (!int.TryParse(id.Text.Trim(), out int number) || number < 1 ||
                (string.IsNullOrWhiteSpace(secret.Password) && !(reuse && number == vm.Osu.ClientId)))
            {
                status.Text = "请填写官网生成的数字 ID 和 Client Secret。";
                return;
            }
            id.IsEnabled = secret.IsEnabled = submit.IsEnabled = false;
            status.Text = "请在浏览器中确认授权。等待时间为 5 分钟，关闭窗口可取消。";
            try
            {
                await vm.Osu.Login(number, secret.Password, Open, ct, chat);
                if (!ct.IsCancellationRequested) dialog.DialogResult = true;
            }
            catch (Exception e)
            {
                if (ct.IsCancellationRequested) return;
                status.Text = OsuProblem(e);
                id.IsEnabled = secret.IsEnabled = submit.IsEnabled = true;
            }
        };
        dialog.Closed += (_, _) => { stop.Cancel(); secret.Clear(); };
        var settings = Btn("打开官网设置", () =>
        {
            try { Open(OsuAccount.SettingsUrl); }
            catch (Exception e) { status.Text = OsuProblem(e); }
        }, Soft, Pink, "\uE8A7");
        var address = Edit(OsuCallback.Redirect);
        address.IsReadOnly = true;
        var copy = Btn("复制地址", () =>
        {
            try { Clipboard.SetText(OsuCallback.Redirect); status.Text = "已复制回调地址。"; }
            catch (ExternalException) { address.Focus(); address.SelectAll(); status.Text = "请按 Ctrl+C 复制。"; }
        }, Soft, Light, "\uE8C8");
        var form = Col(T(title, 22, Light, true),
            Para(reuse ? $"继续使用 {vm.Osu.Username} 的应用时，密钥留空，直接点「在浏览器中授权」。" :
                "使用自己在 osu! 官网创建的 OAuth 应用。").Space(0, 4),
            Dock(T("1   创建 OAuth 应用", 15, Light, true), settings).Space(0, 18),
            Para("在账号设置中找到 OAuth，点击「新建 OAuth 应用」。名称可填 Mania Downloader，回调地址请完整复制下方内容。").Space(0, 7),
            Dock(address, copy.Space(8)).Space(0, 10),
            T("2   填入官网生成的信息", 15, Light, true).Space(0, 21),
            Dock(Col(T("Client Secret  ·  客户端密钥", 12, Muted), secret.Space(0, 6)), null,
                Col(T("Client ID", 12, Muted), id.Space(0, 6)).Space(0, 0, 12)).Space(0, 12),
            Para((chat ? "除 public 和 identify 外，还将请求 friends.read、chat.read、chat.write 和 chat.write_manage，用于读取好友、打开私聊和收发消息。请用创建应用的账号授权。" :
                "只请求 public 和 identify 权限。") + "密钥和令牌由当前 Windows 账号加密保存。请勿向他人发送密钥，osu! 密码只在官网填写。").Space(0, 13));
        dialog.Content = Frame(Scroll(form), null, Col(status.Space(0, 7),
            Dock(new Border(), Row(Flat("取消", dialog.Close), submit.Space(10))).Space(0, 12))).Space(24, 20, 24, 18);
        return dialog.ShowDialog() == true;
    }

    bool loggingOut;
    async Task DisconnectOsu()
    {
        if (loggingOut) return;
        var dialog = Modal(this, "断开 osu! 账号", 466, 280);
        dialog.Content = Frame(Col(T("断开与 osu! 的连接？", 19, Light, true),
            Para("将清除本机的客户端密钥、登录令牌和推荐用的个人成绩缓存，并尝试在官网撤销当前授权。下次连接时需要重新填写密钥。").Space(0, 13)),
            null, Dock(new Border(), Row(Flat("取消", dialog.Close), Hot("断开连接", () => dialog.DialogResult = true).Space(8)))).Space(24,24,24,22);
        if (dialog.ShowDialog() != true) return;
        StopOsu();
        ppView?.ForgetAccount();
        if (vm.ActiveSource == OsuAccount.Source) vm.CancelSearch();
        loggingOut = true;
        OsuPage();
        try
        {
            if (src == OsuAccount.Source || vm.Config.Source == OsuAccount.Source)
            {
                if (vm.Config.Source == OsuAccount.Source) vm.Config.Source = "公开目录";
                if (src == OsuAccount.Source) src = vm.Config.Source;
                vm.Store.Save("settings", vm.Config);
            }
            var revoked = await vm.Osu.Logout();
            Say(revoked ? "已清除本机凭据并撤销本次授权。" : "已清除本机凭据，未能确认撤销。可在 osu! 官网账号设置中撤销授权。");
        }
        catch (Exception e) { Say(OsuProblem(e)); }
        finally
        {
            loggingOut = false;
            if (tab == 8) OsuPage();
            if (tab == 11) ChatPage();
        }
    }
}
