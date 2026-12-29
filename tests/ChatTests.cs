using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Web;
using Mania;

internal static class ChatTests
{
    // A duplex in-memory WebSocket transport. No connection to osu! or its notification host.
    sealed class Events : Stream
    {
        sealed class DuplexContent(Stream stream) : HttpContent
        {
            protected override Stream CreateContentReadStream(CancellationToken ct) => stream;
            protected override Task SerializeToStreamAsync(Stream target, TransportContext? context) => throw new NotSupportedException();
            protected override bool TryComputeLength(out long length) { length = 0; return false; }
        }
        readonly Channel<byte[]> frames = Channel.CreateUnbounded<byte[]>();
        public bool Closed;
        public void Disconnect() => frames.Writer.TryWrite([0x88, 0]);
        public void Notify(int channel, int sender, long message)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(new { @event = "chat.message.new",
                data = new { messages = new[] { new { channel_id = channel, sender_id = sender, message_id = message } } } });
            if (json.Length > 125) throw new Exception("Fixture frame too large");
            frames.Writer.TryWrite([0x81, (byte)json.Length, .. json]);
        }

        public HttpResponseMessage Upgrade(HttpRequestMessage request)
        {
            var key = request.Headers.GetValues("Sec-WebSocket-Key").Single();
            var accept = System.Security.Cryptography.SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"));
            var response = new HttpResponseMessage(HttpStatusCode.SwitchingProtocols) { Content = new DuplexContent(this) };
            response.Headers.Add("Connection", "Upgrade");
            response.Headers.Add("Upgrade", "websocket");
            response.Headers.Add("Sec-WebSocket-Accept", Convert.ToBase64String(accept));
            return response;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (buffer.IsEmpty) return 0;
            var frame = await frames.Reader.ReadAsync(ct);
            frame.CopyTo(buffer);
            return frame.Length;
        }
        protected override void Dispose(bool disposing) { Closed = true; frames.Writer.TryComplete(); base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void Write(byte[] buffer, int offset, int count) { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    internal sealed class ChatServer
    {
        readonly Events events = new();
        public bool Closed => events.Closed;
        public void Disconnect() => events.Disconnect();
        public void Notify(int channel, int sender, long id) => events.Notify(channel, sender, id);
        public int Sent;
        public bool Reject, Reply, OfflineReply, FailFriends;
        public long Read;
        public string? Last;
        const long Start = 9150005000;
        static object Message(long id, int sender, string text, int channel = 17) => new
        {
            message_id = id, sender_id = sender, channel_id = channel, content = text,
            timestamp = new DateTimeOffset(2026, 11, 10, 13, 20, 0, TimeSpan.Zero).AddMinutes(id - Start)
        };

        public async Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken ct)
        {
            static HttpResponseMessage Json(object body) => new() { Content = new StringContent(JsonSerializer.Serialize(body)) };
            var uri = request.RequestUri!;
            if (uri.Host == "notify.ppy.sh") return events.Upgrade(request);
            string path = uri.AbsolutePath;
            var query = HttpUtility.ParseQueryString(uri.Query);
            if (request.Method == HttpMethod.Get)
            {
                if (path == "/api/v2/friends" && FailFriends) return new(HttpStatusCode.ServiceUnavailable);
                if (path == "/api/v2/friends") return Json(new object[] {
                    new { id = 12, username = "WinterLight", is_online = false },
                    new { id = 77, username = "Nori", is_online = true },
                    new { target = new { id = 11, username = "Daybreak", is_online = true } },
                    new { id = 13, username = "Echo", is_online = true },
                    new { id = 14, username = "PaperCrane", is_online = false },
                    new { id = 15, username = "Yuki", is_online = false },
                    new { id = 16, username = "Momo", is_online = false },
                    new { id = 18, username = "Rin", is_online = false },
                    new { id = 42, username = "DemoPlayer" }, new { id = 11, username = "Duplicate" } }
                    .Concat(Enumerable.Range(100, 16).Select(id => new { id, username = $"Zeta{id}", is_online = false })));
                if (path == "/api/v2/chat/channels/17") return Json(new { channel = new { channel_id = 17, type = "PM", users = new[] { 42, 11 } } });
                if (path == "/api/v2/chat/channels/18") return Json(new { channel = new { channel_id = 18, type = "PUBLIC" } });
                if (path == "/api/v2/chat/channels/17/messages" && query["limit"] == "50")
                {
                    if (query["until"] == Start.ToString()) return Json(new[] { Message(Start - 1, 11, "之前的记录") });
                    if (query["since"] == (Start + 5).ToString() && Reply)
                        return Json(new[] { Message(Start + 6, 11, "房间开好了！") });
                    if (query["since"] == (Start + 6).ToString() && OfflineReply)
                        return Json(new[] { Message(Start + 8, 42, Last!), Message(Start + 9, 11, "补收消息" + new string('长', 420)) });
                    if (query["since"] != null) return Json(Array.Empty<object>());
                    return Json(new[] {
                        Message(Start + 1, 42, "可以呀，今天打 4K 还是 7K？"), Message(Start, 11, "晚上一起练几张图吗？"),
                        Message(Start + 2, 11, "7K 吧，想练一下长条。"), Message(Start + 3, 42, "那我找几张慢速的，先热热手。"),
                        Message(Start + 4, 42, "你上次发的那首我终于打到 98% 了！"), Message(Start + 5, 11, "好耶！等我两分钟，我来开房间。") });
                }
            }
            if (request.Method == HttpMethod.Put && path.EndsWith("/mark-as-read/9150005005"))
            {
                Read = Start + 5;
                return new(HttpStatusCode.NoContent);
            }
            if (request.Method == HttpMethod.Post && request.Content?.Headers.ContentType?.MediaType == "application/json")
            {
                var body = JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync(ct));
                if (path == "/api/v2/chat/channels" && body.Text("type") == "PM" && body.Text("message") == null)
                {
                    if (body.Id("target_id") == 11) return Json(new { channel_id = 17, type = "PM", message_length_limit = 450 });
                    return Json(new { channel_id = (int?)null, type = (string?)null, message_length_limit = 10 });
                }
                if (body.Field("is_action").ValueKind == JsonValueKind.False && body.Text("message") is string text)
                {
                    Sent++;
                    Last = text;
                    if (Reject) return new(HttpStatusCode.Forbidden);
                    if (path == "/api/v2/chat/new" && body.Id("target_id") == 12) return Json(new { message = Message(Start + 7, 42, text, 19) });
                    if (path == "/api/v2/chat/channels/17/messages") return Json(Message(Start + 8, 42, text));
                }
            }
            throw new Exception($"Unexpected chat request {request.Method} {uri}");
        }
    }

    public static async Task Run(Store store, Action<bool, string> check)
    {
        var chat = new ChatServer();
        var server = new OsuTests.Server { Chat = chat.Respond };
        using var http = new HttpClient(server);
        var account = new OsuAccount(store, http);
        await OsuTests.SignIn(account);
        try { await account.Friends(default); throw new Exception("Access without permission"); }
        catch (InvalidOperationException) { check(!account.ChatEnabled, "basic OAuth cannot read friends"); }
        try { await OsuTests.SignIn(account, deny: true, chat: true); throw new Exception("Denied chat login accepted"); }
        catch (InvalidOperationException) { check(account.Connected && !account.ChatEnabled && server.Tokens == 1, "cancelled chat upgrade preserves login"); }
        await OsuTests.SignIn(account, chat: true);
        account = new OsuAccount(store, http);
        server.RejectNext = true;
        var friends = await account.Friends(default);
        check(server.RefreshedScope == OsuCallback.ChatScopes && friends.Length == 24 && friends.First().Id == 11,
            "optional chat authorization survives restore and refresh, friends deduplicated and sorted");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        ChatSignal? incoming = null;
        await account.ListenChat(() => chat.Notify(17, 11, 9150005005), signal =>
        {
            incoming = signal;
            timeout.Cancel();
            return Task.CompletedTask;
        }, timeout.Token);
        check(incoming == new ChatSignal(17, 11, 9150005005) && chat.Closed, "authenticated private message event and stream disposal");
        var active = await account.OpenChat(11, default);
        var history = await account.Messages(active, default);
        check(history.First().Id == 9150005000 && history.Last().Id == 9150005005 && chat.Sent == 0 &&
            (await account.Messages(active, default, until: history.First().Id)).Single().Text == "之前的记录",
            "opening a conversation does not send, history uses 64-bit cursors");
        await account.MarkRead(active.ChannelId, history.Last().Id, default);
        check(chat.Read == history.Last().Id && !await account.IsPrivateChat(new(18, 11, 1), default) &&
            await account.IsPrivateChat(new(17, 11, 1), default), "204 read receipt and public channel exclusion");
        var fresh = await account.OpenChat(12, default);
        try { await account.SendMessage(fresh, new string('x', 11), default); throw new Exception("over limit"); }
        catch (InvalidOperationException) { check(chat.Sent == 0, "server message limit enforced locally"); }
        var sent = await account.SendMessage(fresh, "一二三四五六七八九😀", default);
        check(sent.ChannelId == 19 && sent.SenderId == 42 && chat.Sent == 1, "first PM uses the selected friend id and counts Unicode characters");
        check(await account.Logout() && !account.ChatEnabled, "logout forgets chat access");
    }
}
