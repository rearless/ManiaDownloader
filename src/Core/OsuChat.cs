using System.Net.Http;
using System.Net.WebSockets;

namespace Mania;

internal sealed record OsuFriend(int Id, string Name, bool Online);
internal sealed record PrivateChat(int FriendId, long ChannelId, int Limit)
{
    public const int DefaultLimit = 450;
}
internal sealed record ChatMessage(long Id, long ChannelId, int SenderId, DateTime Time, string Text, bool Action)
{
    public override string ToString() => $"ChatMessage {Id}";
}
internal readonly record struct ChatSignal(long ChannelId, int SenderId, long MessageId);

internal sealed partial class OsuAccount
{
    public async Task<OsuFriend[]> Friends(CancellationToken ct)
    {
        var data = await Get("friends", ct);
        if (data.ValueKind != JsonValueKind.Array) throw new InvalidDataException("官网好友列表格式异常。");
        // API versions from 20241022 return relations instead of bare users.
        return data.Items().Select(x => x.Field("target").ValueKind == JsonValueKind.Object ? x.Field("target") : x)
            .Select(x => new OsuFriend(x.Id("id"), x.Text("username") ?? "", x.Field("is_online").ValueKind == JsonValueKind.True))
            .Where(x => x.Id > 0 && x.Id != UserId && x.Name.Length > 0)
            .DistinctBy(x => x.Id).OrderByDescending(x => x.Online).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static long Number(JsonElement item, string key) =>
        long.TryParse(item.Field(key).ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : 0;

    public async Task<PrivateChat> OpenChat(int friendId, CancellationToken ct)
    {
        if (friendId <= 0 || friendId == UserId) throw new InvalidOperationException("请选择一位好友。");
        var data = await Request(HttpMethod.Post, "chat/channels", ct, new { type = "PM", target_id = friendId });
        // Before the first message osu! returns an unsaved channel with a null id and type.
        long channel = Number(data, "channel_id");
        if (!(channel > 0 && data.Text("type") == "PM") && data.Field("channel_id").ValueKind != JsonValueKind.Null)
            throw new InvalidDataException("官网没有返回有效的私聊。");
        int limit = data.Id("message_length_limit");
        return new(friendId, channel, limit > 0 ? limit : PrivateChat.DefaultLimit);
    }

    // A WebSocket notification may also be a public message from a friend.
    public async Task<bool> IsPrivateChat(ChatSignal signal, CancellationToken ct)
    {
        var data = (await Get($"chat/channels/{signal.ChannelId}", ct)).Field("channel");
        var users = data.Field("users").Items().Select(x => x.ToString()).ToArray();
        return Number(data, "channel_id") == signal.ChannelId && data.Text("type") == "PM" &&
            users.Length == 2 && users.Contains(UserId.ToString()) && users.Contains(signal.SenderId.ToString());
    }

    static ChatMessage ParseChatMessage(JsonElement item)
    {
        long id = Number(item, "message_id"), channel = Number(item, "channel_id");
        if (id <= 0 || channel <= 0 || item.Id("sender_id") <= 0 || item.Text("content") is not { } text ||
            !DateTimeOffset.TryParse(item.Text("timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
            throw new InvalidDataException("官网返回的消息格式异常。");
        return new(id, channel, item.Id("sender_id"), time.LocalDateTime, text,
            item.Text("type") == "action" || item.Field("is_action").ValueKind == JsonValueKind.True || item.Id("is_action") == 1);
    }

    public const int ChatPageSize = 50;
    public async Task<ChatMessage[]> Messages(PrivateChat chat, CancellationToken ct, long since = 0, long until = 0)
    {
        if (chat.ChannelId == 0) return [];
        string range = since > 0 ? $"&since={since}" : until > 0 ? $"&until={until}" : "";
        var data = await Get($"chat/channels/{chat.ChannelId}/messages?limit={ChatPageSize}{range}", ct);
        if (data.ValueKind != JsonValueKind.Array) throw new InvalidDataException("官网消息列表格式异常。");
        var messages = data.Items().Select(ParseChatMessage).OrderBy(m => m.Id).ToArray();
        if (messages.Any(m => m.ChannelId != chat.ChannelId || m.SenderId != UserId && m.SenderId != chat.FriendId))
            throw new InvalidDataException("消息与当前私聊不匹配。");
        return messages;
    }

    public async Task<ChatMessage> SendMessage(PrivateChat chat, string text, CancellationToken ct)
    {
        text = text.Trim();
        if (chat.FriendId <= 0 || chat.FriendId == UserId || text.Length == 0 || text.EnumerateRunes().Count() > chat.Limit)
            throw new InvalidOperationException("请检查好友和消息长度。");
        var data = chat.ChannelId == 0
            ? (await Request(HttpMethod.Post, "chat/new", ct, new { target_id = chat.FriendId, message = text, is_action = false })).Field("message")
            : await Request(HttpMethod.Post, $"chat/channels/{chat.ChannelId}/messages", ct, new { message = text, is_action = false });
        var sent = ParseChatMessage(data);
        if (sent.SenderId != UserId || chat.ChannelId != 0 && sent.ChannelId != chat.ChannelId)
            throw new InvalidDataException("无法确认发送结果，请刷新消息。");
        return sent;
    }

    public Task MarkRead(long channel, long message, CancellationToken ct) =>
        Request(HttpMethod.Put, $"chat/channels/{channel}/mark-as-read/{message}", ct);

    internal static IEnumerable<ChatSignal> ChatSignals(JsonElement packet)
    {
        if (packet.Text("event") != "chat.message.new") yield break;
        foreach (var row in packet.Field("data").Field("messages").Items())
        {
            var signal = new ChatSignal(Number(row, "channel_id"), row.Id("sender_id"), Number(row, "message_id"));
            if (signal is { ChannelId: > 0, SenderId: > 0, MessageId: > 0 }) yield return signal;
        }
    }

    // Use events only as hints. Read the actual text via the authenticated PM history,
    // so reconnects, echoed messages and simultaneous sends share one ordered cursor.
    public async Task ListenChat(Action connected, Func<ChatSignal, Task> receive, CancellationToken ct)
    {
        if (ticket is not { Chat: true } auth) throw new InvalidOperationException("请先授权好友聊天。");
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + auth.Access);
        socket.Options.SetRequestHeader("User-Agent", App.UserAgent);
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(15);
        await socket.ConnectAsync(new Uri("wss://notify.ppy.sh"), http, ct);
        await socket.SendAsync("{\"event\":\"chat.start\"}"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, ct);
        connected();
        var buffer = new byte[8192];
        using var packet = new MemoryStream();
        while (!ct.IsCancellationRequested && ticket?.Access == auth.Access)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            if (part.MessageType == WebSocketMessageType.Close) return;
            if (packet.Length + part.Count > 1_000_000) throw new InvalidDataException("通知过大。");
            packet.Write(buffer, 0, part.Count);
            if (!part.EndOfMessage) continue;
            using var data = JsonDocument.Parse(packet.GetBuffer().AsMemory(0, (int)packet.Length));
            packet.SetLength(0);
            foreach (var signal in ChatSignals(data.RootElement)) await receive(signal);
        }
    }
}
