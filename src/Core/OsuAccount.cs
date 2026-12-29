using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace Mania;

// Only this client can see the OAuth credentials. Mirrors, covers and Tracker use other clients.
internal sealed partial class OsuAccount
{
    const string Key = "osu-oauth";
    const string Origin = "https://osu.ppy.sh";
    public const string Source = "osu! 官网";
    public const string SettingsUrl = Origin + "/home/account/edit";
    sealed record Ticket(int Client, string Secret, string Access, string Refresh, DateTimeOffset Expires,
        int UserId = 0, string Username = "", bool Chat = false)
    {
        public override string ToString() => "osu! OAuth";
    }

    readonly Store store;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly HttpClient http;
    static readonly HttpClient shared = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 12_000_000 };

    volatile Ticket? ticket;
    DateTimeOffset next;
    public int UserId => ticket?.UserId ?? 0;
    public string Username => ticket?.Username ?? "";
    public int ClientId => ticket?.Client ?? 0;
    public bool Connected => UserId > 0;
    public bool ChatEnabled => ticket is { UserId: > 0, Chat: true };
    public bool Unreadable { get; private set; }

    public OsuAccount(Store store, HttpClient? client = null)
    {
        this.store = store;
        http = client ?? shared;
        try
        {
            var data = store.Read(Key, "");
            if (data == "") return;
            byte[] bytes = ProtectedData.Unprotect(Convert.FromBase64String(data), null, DataProtectionScope.CurrentUser);
            try { ticket = JsonSerializer.Deserialize<Ticket>(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException)
        {
            Unreadable = true;
        }
    }

    void Save(Ticket? value)
    {
        if (value == null || ticket != null && value.UserId != ticket.UserId)
            store.Save<LocalScores?>(LocalPp.Personal, null);
        if (value == null) store.Save(Key, "");
        else
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
            try { store.Save(Key, Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser))); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        ticket = value;
        Unreadable = false;
    }

    public async Task Login(int id, string secret, Action<string> open, CancellationToken ct, bool chat = false)
    {
        if (chat && secret == "" && ticket is { } saved && id == saved.Client)
            secret = saved.Secret;
        if (id <= 0 || string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("请填写客户端 ID 和密钥。");
        var code = await OsuCallback.Receive(id, open, ct, chat);
        await gate.WaitAsync(ct);
        try
        {
            var auth = await Exchange(new(id, secret.Trim(), "", "", default, Chat: chat), code, ct);
            var me = ParseProfile(await Send(HttpMethod.Get, "/api/v2/me/mania", auth.Access, null, ct));
            ct.ThrowIfCancellationRequested();
            Save(auth with { UserId = me.Id, Username = me.Name });
        }
        finally { gate.Release(); }
    }

    public async Task<bool> Logout()
    {
        await gate.WaitAsync();
        try
        {
            var old = ticket;
            Save(null);
            if (old == null) return false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try
            {
                if (old.Expires <= DateTimeOffset.UtcNow)
                    old = await Exchange(old, null, timeout.Token);
                await Send(HttpMethod.Delete, "/api/v2/oauth/tokens/current", old.Access, null, timeout.Token);
                return true;
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or HttpRequestException or JsonException) { return false; }
        }
        finally { gate.Release(); }
    }

    async Task<Ticket> Exchange(Ticket old, string? code, CancellationToken ct)
    {
        var args = new Dictionary<string, string>
        {
            ["client_id"] = old.Client.ToString(CultureInfo.InvariantCulture), ["client_secret"] = old.Secret,
            ["grant_type"] = code == null ? "refresh_token" : "authorization_code"
        };
        if (code == null)
        {
            args["refresh_token"] = old.Refresh;
            args["scope"] = old.Chat ? OsuCallback.ChatScopes : OsuCallback.Scopes;
        }
        else
        {
            args["code"] = code;
            args["redirect_uri"] = OsuCallback.Redirect;
        }
        var result = await Send(HttpMethod.Post, "/oauth/token", null, args, ct);
        if (result.Text("access_token") is not { Length: > 0 } access ||
            result.Text("refresh_token") is not { Length: > 0 } refresh || result.Id("expires_in") <= 0)
            throw new InvalidDataException("官网没有返回完整的授权信息，请重新授权。");
        return old with { Access = access, Refresh = refresh, Expires = DateTimeOffset.UtcNow.AddSeconds(result.Id("expires_in")) };
    }

    Task<JsonElement> Get(string route, CancellationToken ct) => Request(HttpMethod.Get, route, ct);

    // Serialize refreshes, including replacement of a rotated refresh token.
    async Task<JsonElement> Request(HttpMethod method, string route, CancellationToken ct, object? body = null)
    {
        int user = UserId;
        bool chat = route == "friends" || route.StartsWith("chat/", StringComparison.Ordinal);
        await gate.WaitAsync(ct);
        try
        {
            if (ticket is not { } auth || user != auth.UserId)
                throw new InvalidOperationException("请先在「osu! 账号」连接官网。");
            if (chat && !auth.Chat) throw new InvalidOperationException("请先授权好友聊天。");
            Task<JsonElement> Fetch() => Send(method, "/api/v2/" + route, auth.Access, null, ct, body);
            if (auth.Expires > DateTimeOffset.UtcNow.AddMinutes(1))
            {
                try { return await Fetch(); }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { }
            }
            // Once sent, complete a token rotation even if the user navigates away.
            ct.ThrowIfCancellationRequested();
            try
            {
                auth = await Exchange(auth, null, CancellationToken.None);
                Save(auth);
            }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            {
                Save(null);
                throw new InvalidOperationException("授权已失效，请在「osu! 账号」重新连接。");
            }
            return await Fetch();
        }
        finally { gate.Release(); }
    }

    async Task<JsonElement> Send(HttpMethod method, string path, string? access,
        Dictionary<string, string>? form, CancellationToken ct, object? body = null)
    {
        var delay = next - DateTimeOffset.UtcNow;
        if (delay > TimeSpan.FromSeconds(2)) throw new IOException($"官网请求过于频繁，请在 {Math.Ceiling(delay.TotalSeconds)} 秒后重试。");
        if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
        using var request = new HttpRequestMessage(method, Origin + path);
        request.Headers.UserAgent.ParseAdd(App.UserAgent);
        request.Headers.Accept.ParseAdd("application/json");
        if (access != null)
        {
            request.Headers.Authorization = new("Bearer", access);
            request.Headers.Add("x-api-version", "20220705");
        }
        if (form != null) request.Content = new FormUrlEncodedContent(form);
        if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        next = DateTimeOffset.UtcNow.AddMilliseconds(250);
        using var response = await http.SendAsync(request, ct);
        var status = response.StatusCode;
        if (status == HttpStatusCode.TooManyRequests)
        {
            var after = response.Headers.RetryAfter;
            next = after?.Date ?? DateTimeOffset.UtcNow.Add(after?.Delta ?? TimeSpan.FromMinutes(1));
            throw new IOException("官网请求过于频繁，请稍后再试。");
        }
        if (!response.IsSuccessStatusCode)
        {
            string reason = status switch
            {
                HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized when form != null => "授权失败，请核对 Client ID、密钥和回调地址。",
                HttpStatusCode.Forbidden when path.StartsWith("/api/v2/chat/") => "官网拒绝了这次私信请求，请检查聊天授权和对方的私信设置。",
                HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity when body != null => "官网未接受请求，请检查消息长度和对方的私信设置。",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "官网拒绝访问，请重新授权。",
                HttpStatusCode.NotFound => "官网没有找到对应记录。",
                _ => $"官网请求失败（HTTP {(int)status}）。"
            };
            throw new HttpRequestException(reason, null, status);
        }
        if (method == HttpMethod.Delete || status == HttpStatusCode.NoContent) return default;
        using var data = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return data.RootElement.Clone();
    }
}
