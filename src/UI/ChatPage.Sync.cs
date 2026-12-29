namespace Mania;

public partial class MainView
{
    sealed partial class ChatView
    {
        readonly SortedDictionary<long, ChatMessage> messages = [];
        readonly Dictionary<long, int> channels = [];
        CancellationTokenSource? selection;
        PrivateChat? chat;
        bool loadingFriends, listening, live, sending, loading, pending, hasOlder;
        long cursor, readThrough;

        public void Dispose()
        {
            owner.Activated -= Activated;
            lifetime.Cancel();
            selection?.Dispose();
            selection = null;
            lifetime.Dispose();
        }

        void Activated(object? sender, EventArgs e) => _ = ReadVisible();

        async Task LoadFriends()
        {
            if (loadingFriends || sending) return;
            loadingFriends = true;
            refresh.IsEnabled = false;
            search.IsEnabled = friends.Length != 0;
            if (friends.Length == 0)
            {
                contacts.Children.Clear();
                contacts.Children.Add(Centered("正在读取好友…").Space(0, 20));
            }
            try
            {
                var result = await account.Friends(pageToken);
                if (pageToken.IsCancellationRequested) return;
                friends = result;
                foreach (var (id, image) in avatars.ToArray())
                    if (image.IsCompletedSuccessfully && image.Result == null) avatars.Remove(id);
                count.Text = $"{friends.Count(x => x.Online)} 在线 / {friends.Length}";
                if (selected != null && !sending)
                {
                    var updated = friends.FirstOrDefault(f => f.Id == selected.Id);
                    if (updated == null) Select(null);
                    else ShowFriend(selected = updated, selection!.Token);
                }
                Filter();
                if (!listening)
                {
                    listening = true;
                    _ = Listen();
                    _ = Poll();
                }
            }
            catch (Exception e)
            {
                if (pageToken.IsCancellationRequested) return;
                if (friends.Length != 0) { owner.Say(OsuProblem(e)); return; }
                contacts.Children.Clear();
                contacts.Children.Add(Para(OsuProblem(e), Gold).Space(5, 12, 5));
                contacts.Children.Add(Btn("重试", () => _ = LoadFriends()).Space(0, 12));
                contacts.Children.Add(Flat("重新授权", () =>
                {
                    if (owner.ShowOsuLogin(chat: true)) owner.ChatPage();
                }).Space(0, 6));
            }
            finally
            {
                loadingFriends = false;
                if (!pageToken.IsCancellationRequested) Composer();
            }
        }

        void Select(OsuFriend? friend)
        {
            if (sending || pageToken.IsCancellationRequested) return;
            if (friend != null && selected?.Id == friend.Id && chat != null) { input.Focus(); return; }
            if (selected != null) drafts[selected.Id] = input.Text;
            selection?.Cancel();
            selection?.Dispose();
            selection = null;
            selected = friend;
            chat = null;
            cursor = readThrough = 0;
            loading = pending = hasOlder = false;
            messages.Clear();
            rows.Children.Clear();
            jump.Visibility = older.Visibility = Visibility.Collapsed;
            sync.Visibility = friend == null ? Visibility.Collapsed : Visibility.Visible;
            status.Text = "";
            input.Text = friend == null ? "" : drafts.GetValueOrDefault(friend.Id, "");
            input.CaretIndex = input.Text.Length;
            Composer();
            Filter();
            if (friend == null)
            {
                header.Content = T("私信", 17, Light, true);
                ShowPrompt("选择一位好友开始聊天");
                return;
            }
            selection = CancellationTokenSource.CreateLinkedTokenSource(pageToken);
            ShowFriend(friend, selection.Token);
            _ = Sync();
        }

        // Only history reads advance the cursor. A send acknowledgement can arrive
        // before an earlier incoming message, which must still be fetched.
        async Task Sync(bool history = false, bool manual = false)
        {
            if (selection == null || selected == null || pageToken.IsCancellationRequested) return;
            if (loading || sending) { pending = true; return; }
            var ct = selection.Token;
            bool initial = chat == null;
            loading = true;
            Composer();
            if (initial) ShowPrompt("正在读取私信…");
            if (manual) status.Text = "";
            try
            {
                var current = chat;
                if (current == null || current.ChannelId == 0)
                    current = await account.OpenChat(selected.Id, ct);
                ct.ThrowIfCancellationRequested();
                var batch = await account.Messages(current, ct, history ? 0 : cursor, history ? messages.Keys.First() : 0);
                ct.ThrowIfCancellationRequested();
                chat = current;
                if (current.ChannelId > 0) channels[current.ChannelId] = current.FriendId;
                if (cursor == 0 || history) hasOlder = batch.Length == OsuAccount.ChatPageSize;
                if (!history && batch.Length > 0) cursor = Math.Max(cursor, batch[^1].Id);
                int previous = messages.Count;
                foreach (var m in batch) messages.TryAdd(m.Id, m);
                if (initial || history || messages.Count != previous) Render(history, initial);
                if (unread.Remove(current.FriendId)) Filter();
                if (initial)
                {
                    status.Text = "";
                    Composer();
                    if (owner.guide == null && owner.settingsPanel == null) input.Focus();
                }
                if (!history && batch.Length == OsuAccount.ChatPageSize && !initial && messages.Count != previous) pending = true;
                if (status.Text.StartsWith("同步失败")) status.Text = "";
                _ = ReadVisible();
            }
            catch (Exception e)
            {
                if (ct.IsCancellationRequested) return;
                if (initial) ShowPrompt("无法打开私聊", "点右上角「刷新消息」重试");
                status.Text = "同步失败  ·  " + OsuProblem(e);
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    loading = false;
                    Composer();
                    if (pending) { pending = false; _ = Sync(); }
                }
            }
        }

        async Task Send()
        {
            if (!send.IsEnabled || chat == null || selection == null || pageToken.IsCancellationRequested) return;
            var ct = selection.Token;
            sending = true;
            status.Text = "正在发送…";
            Composer();
            try
            {
                var sent = await account.SendMessage(chat, input.Text, ct);
                if (ct.IsCancellationRequested) return;
                chat = chat with { ChannelId = sent.ChannelId };
                channels[sent.ChannelId] = chat.FriendId;
                readThrough = Math.Max(readThrough, sent.Id);
                messages[sent.Id] = sent;
                input.Clear();
                drafts.Remove(chat.FriendId);
                status.Text = "";
                Render(forceEnd: true);
            }
            catch (Exception e)
            {
                if (!ct.IsCancellationRequested)
                    status.Text = "未确认发送成功，已保留原文。请先刷新核对。 " + OsuProblem(e);
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    sending = false;
                    Composer();
                    input.Focus();
                    if (pending) { pending = false; _ = Sync(); }
                }
            }
        }

        async Task ReadVisible()
        {
            if (chat == null || selection == null || pageToken.IsCancellationRequested || cursor <= readThrough || !AtEnd || !owner.IsActive ||
                owner.WindowState == WindowState.Minimized || owner.settingsPanel != null || owner.guide != null) return;
            var ct = selection.Token;
            readThrough = cursor;
            try { await account.MarkRead(chat.ChannelId, cursor, ct); }
            catch (Exception) { if (!ct.IsCancellationRequested) readThrough = 0; }
        }

        async Task Incoming(ChatSignal signal)
        {
            if (pageToken.IsCancellationRequested || !friends.Any(f => f.Id == signal.SenderId)) return;
            if (!channels.TryGetValue(signal.ChannelId, out int friendId))
            {
                try { friendId = await account.IsPrivateChat(signal, pageToken) ? signal.SenderId : 0; }
                catch (Exception) { return; } // An inaccessible channel must not disconnect other conversations.
                channels[signal.ChannelId] = friendId;
            }
            if (pageToken.IsCancellationRequested || friendId != signal.SenderId) return;
            if (selected?.Id == friendId)
            {
                if (signal.MessageId > cursor) await Sync();
            }
            else if (unread.Add(friendId)) Filter();
        }

        async Task Listen()
        {
            connection.Text = "正在连接私信…";
            while (!pageToken.IsCancellationRequested && account.ChatEnabled)
            {
                try
                {
                    await account.ListenChat(() =>
                    {
                        live = true;
                        connection.Text = "●  已连接实时私信";
                        connection.Foreground = B(Green);
                        if (chat != null) _ = Sync();
                    }, Incoming, pageToken);
                }
                catch (Exception) { /* The active conversation also syncs over HTTP. */ }
                if (pageToken.IsCancellationRequested) return;
                live = false;
                connection.Text = "当前私聊定时刷新中";
                connection.Foreground = B(Muted);
                try { await Task.Delay(TimeSpan.FromSeconds(30), pageToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        async Task Poll()
        {
            int ticks = 0;
            while (!pageToken.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(6), pageToken); }
                catch (OperationCanceledException) { return; }
                ticks++;
                if (!account.ChatEnabled)
                {
                    owner.ChatPage();
                    return;
                }
                if (chat == null || loading || sending || owner.WindowState == WindowState.Minimized) continue;
                if (live && ticks % 8 != 0) continue;
                if (chat.ChannelId == 0 && (live || ticks % 3 != 0)) continue;
                await Sync();
            }
        }
    }
}
