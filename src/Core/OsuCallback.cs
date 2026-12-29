using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Web;

namespace Mania;

internal static class OsuCallback
{
    const int Port = 42831;
    public const string Redirect = "http://127.0.0.1:42831/oauth/callback";
    public const string Scopes = "public identify";
    public const string ChatScopes = Scopes + " friends.read chat.read chat.write chat.write_manage";
    public static async Task<string> Receive(int client, Action<string> open, CancellationToken ct, bool chat)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var listener = new TcpListener(IPAddress.Loopback, Port) { ExclusiveAddressUse = true };
        try { listener.Start(8); }
        catch (SocketException) { throw new IOException("本机端口 42831 不可用，请先结束其他 osu! 授权流程。"); }
        ct.ThrowIfCancellationRequested();
        open(Fields.Url("https://osu.ppy.sh/oauth/authorize", new()
        {
            ["client_id"] = client.ToString(CultureInfo.InvariantCulture),
            ["redirect_uri"] = Redirect, ["response_type"] = "code", ["scope"] = chat ? ChatScopes : Scopes, ["state"] = state
        }));
        try
        {
            while (true)
            {
                using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
                using var part = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                part.CancelAfter(TimeSpan.FromSeconds(3));
                var stream = connection.GetStream();
                string? request;
                try { request = await Header(stream, part.Token); }
                catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { continue; }
                catch (IOException) { continue; }
                var fields = request?.Split("\r\n");
                var line = fields?[0].Split(' ');
                bool valid = line is ["GET", _, "HTTP/1.1" or "HTTP/1.0"]
                    && line[1].StartsWith("/oauth/callback?", StringComparison.Ordinal)
                    && fields!.Count(x => x.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) == 1
                    && fields!.Any(x => x.Equals($"Host: 127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase));
                var query = HttpUtility.ParseQueryString(valid ? line![1].Split('?', 2)[1] : "");
                var code = query["code"];
                bool denied = query["error"] != null;
                valid &= query["state"] == state && (denied || !string.IsNullOrWhiteSpace(code));
                var message = !valid ? "回调无效，请使用软件刚打开的授权页面。" :
                    denied ? "授权已取消，可以关闭此页。" : "已收到授权回调，请返回 Mania Downloader 查看登录结果。";
                var body = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>Mania Downloader</title><h2>" + message + "</h2>");
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {(valid ? "200 OK" : "400 Bad Request")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'none'\r\nConnection: close\r\n\r\n");
                try
                {
                    await stream.WriteAsync(head, part.Token);
                    await stream.WriteAsync(body, part.Token);
                }
                catch (IOException) { }
                catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
                if (!valid) continue;
                if (denied) throw new InvalidOperationException("你已在官网取消授权。");
                return code!;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("等待授权超过 5 分钟，请重新连接。");
        }
    }

    static async Task<string?> Header(NetworkStream stream, CancellationToken ct)
    {
        var bytes = new byte[16384];
        int length = 0;
        while (length < bytes.Length)
        {
            int n = await stream.ReadAsync(bytes.AsMemory(length), ct);
            if (n == 0) break;
            length += n;
            int end = bytes.AsSpan(0, length).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return Encoding.ASCII.GetString(bytes, 0, end);
        }
        return null;
    }
}
