using System.Windows.Automation;

namespace Mania;

public partial class MainView
{
    ChatView? chatView;

    void ChatPage()
    {
        chatView?.Dispose();
        chatView = null;
        Detach(heading);
        Header();
        var body = new ContentControl();
        content.Content = Frame(body, heading).Space(24, 19, 24, 18);
        if (loggingOut) { body.Content = Centered("正在断开连接…"); return; }
        if (vm.Osu.ChatEnabled)
        {
            chatView = new ChatView(this);
            body.Content = chatView.Root;
            return;
        }

        var authorize = Hot(vm.Osu.Connected ? "授权好友聊天" : "连接账号并授权", () =>
        {
            if (ShowOsuLogin(chat: true)) ChatPage();
        }, "\uE8A7");
        authorize.Name = "ChatAuthorize";
        authorize.HorizontalAlignment = HorizontalAlignment.Left;
        var icon = I("\uE8BD", 36, Pink);
        var setup = Col(icon, T("和 osu! 好友发私信", 24, Light, true).Space(0, 17),
            Para("在这里查看好友、翻阅聊天记录，发出的消息也会出现在 osu! 私信里。").Space(0, 8),
            Rule().Space(0, 22, 0, 18),
            T(vm.Osu.Connected ? $"为 {vm.Osu.Username} 开启聊天" : "连接你的 osu! 账号", 16, Light, true),
            Para(vm.Osu.Connected ? "原有授权只允许查看资料。用创建 OAuth 应用的账号重新授权，即可读取好友列表、打开私聊和收发消息。" :
                "请用自己的 osu! 账号创建 OAuth 应用，并在官网授权读取好友列表、打开私聊和收发消息。").Space(0, 6),
            authorize.Space(0, 20),
            Para("仅在聊天页接收消息，聊天内容和草稿不会保存到本地。").Space(0, 12));
        var card = Box(setup, Ui.Panel, 32, 12);
        card.MaxWidth = 548;
        card.VerticalAlignment = VerticalAlignment.Center;
        body.Content = card;
    }

    sealed partial class ChatView : IDisposable
    {
        readonly MainView owner;
        readonly OsuAccount account;
        readonly CancellationTokenSource lifetime = new();
        readonly CancellationToken pageToken;
        readonly TextBox search = Edit(), input = Edit();
        readonly TextBlock count = T("", 12, Muted), connection = T("", 12, Muted);
        readonly TextBlock status = Para("", Gold), length = T("", 12, Muted);
        readonly StackPanel contacts = Col(), rows = Col();
        readonly ContentControl header = new();
        readonly Button refresh, sync, send, older, jump;
        readonly ScrollViewer log, friendList;
        readonly Dictionary<int, Task<ImageBrush?>> avatars = [];
        readonly List<(int Id, Border Icon)> friendIcons = [];
        readonly StackPanel empty;
        readonly TextBlock prompt = Centered("", 16, Light), hint = Centered("");
        readonly Dictionary<int, string> drafts = [];
        readonly HashSet<int> unread = [];
        OsuFriend[] friends = [];
        OsuFriend? selected;
        public FrameworkElement Root { get; }

        public ChatView(MainView owner)
        {
            this.owner = owner;
            account = owner.vm.Osu;
            pageToken = lifetime.Token;
            refresh = Flat("", () => _ = LoadFriends(), "\uE72C").Tip("刷新好友");
            AutomationProperties.SetName(refresh, "刷新好友");
            var top = Col(Dock(Row(T("好友", 17, Light, true), count.Space(10)), refresh),
                WithHint(search, "搜索好友名或 ID").Space(0, 10), Rule().Space(0, 16, 0, 6));
            friendList = Scroll(contacts);
            friendList.CanContentScroll = true; // StackPanel reports offsets in rows, even at fractional DPI.
            friendList.ScrollChanged += (_, _) => LoadVisibleAvatars();
            search.TextChanged += (_, _) => { friendList.ScrollToTop(); Filter(); };
            search.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { search.Clear(); e.Handled = true; }
                if (e.Key == Key.Enter && contacts.Children.OfType<Button>().FirstOrDefault() is { IsEnabled: true } first)
                {
                    e.Handled = true;
                    first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            };
            var left = Box(Frame(friendList, top, Col(Rule(), connection.Space(4, 12, 4, 3))), Ui.Panel, 14, 11);
            left.Width = 254;
            left.Name = "ChatFriends";
            header.Content = T("私信", 17, Light, true);
            sync = Flat("刷新消息", () => _ = Sync(manual: true), "\uE72C");
            sync.Visibility = Visibility.Collapsed;
            var title = Dock(header, sync);
            title.Height = 48;
            older = Flat("加载更早的消息", () => _ = Sync(history: true), "\uE74A");
            older.HorizontalAlignment = HorizontalAlignment.Center;
            older.Visibility = Visibility.Collapsed;
            log = Scroll(Col(older, rows));
            jump = Btn("有新消息", () => log.ScrollToEnd(), "#462B40", Pink, "\uE74B");
            log.ScrollChanged += (_, _) =>
            {
                if (AtEnd) { jump.Visibility = Visibility.Collapsed; _ = ReadVisible(); }
            };
            var symbol = I("\uE8BD", 38, Pink);
            symbol.HorizontalAlignment = HorizontalAlignment.Center;
            empty = Col(symbol, prompt.Space(0, 16), hint.Space(0, 7));
            empty.VerticalAlignment = VerticalAlignment.Center;
            jump.HorizontalAlignment = HorizontalAlignment.Center;
            jump.VerticalAlignment = VerticalAlignment.Bottom;
            jump.Visibility = Visibility.Collapsed;
            var middle = new Grid { Children = { log, empty, jump.Space(0, 0, 0, 8) } };

            input.MinHeight = 40;
            input.MaxHeight = 102;
            input.FontSize = 14;
            input.TextWrapping = TextWrapping.Wrap;
            input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            input.IsUndoEnabled = false; // Never undo into a different recipient's draft.
            send = Hot("发送", () => _ = Send(), "\uE724");
            input.TextChanged += (_, _) => Composer();
            input.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
                e.Handled = true;
                if (!e.IsRepeat && send.IsEnabled) _ = Send();
            };
            send.Height = 40;
            var edit = Dock(WithHint(input, "输入私信，按 Enter 发送"), Row(length, send.Space(12)).Space(12));
            edit.Name = "ChatComposer";
            var right = Frame(middle.Space(0, 10, 0, 10), Col(title, Rule().Space(0, 10)),
                Col(status, Rule().Space(0, 0, 0, 14), edit));
            Root = Dock(Box(right, Ui.Panel, 20, 11), null, left.Space(0, 0, 14));
            ShowPrompt("选择一位好友开始聊天", "仅在此页接收 osu! 好友私信");
            Composer();
            owner.Activated += Activated;
            _ = LoadFriends();
        }

        static Grid WithHint(TextBox box, string label)
        {
            AutomationProperties.SetName(box, label);
            var placeholder = T(label, 13, Muted).Space(11);
            placeholder.IsHitTestVisible = false;
            box.TextChanged += (_, _) => placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            return new Grid { Children = { box, placeholder } };
        }

        void ShowPrompt(string title, string detail = "")
        {
            prompt.Text = title;
            hint.Text = detail;
            empty.Visibility = title.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        static Border Avatar(OsuFriend friend, int size)
        {
            var monogram = Centered(friend.Name[..1].ToUpperInvariant(), size * .43, friend.Online ? Green : Muted);
            var avatar = Box(monogram, friend.Online ? "#224049" : Soft, 0, size / 2);
            avatar.Height = avatar.Width = size;
            return avatar;
        }

        void LoadAvatar(int id, Border icon, CancellationToken ct)
        {
            if (!owner.vm.Config.Covers || ct.IsCancellationRequested || icon.Tag != null) return;
            if (!avatars.TryGetValue(id, out var image))
                avatars[id] = image = owner.OsuAvatar(id, pageToken);
            icon.Tag = id;
            _ = SetAvatar(icon, image, ct);
        }

        void LoadVisibleAvatars()
        {
            if (friendList.ViewportHeight <= 0) return;
            int first = (int)friendList.VerticalOffset;
            int end = Math.Min(friendIcons.Count, first + (int)friendList.ViewportHeight + 1);
            for (int i = first; i < end; i++)
            {
                var (id, icon) = friendIcons[i];
                LoadAvatar(id, icon, pageToken);
            }
        }

        void Filter()
        {
            string query = search.Text.Trim().TrimStart('@');
            contacts.Children.Clear();
            friendIcons.Clear();
            foreach (var friend in friends)
            {
                if (!friend.Name.Contains(query, StringComparison.OrdinalIgnoreCase) && !friend.Id.ToString().Contains(query)) continue;
                bool current = selected?.Id == friend.Id;
                var button = Btn("", () => Select(friend), current ? "#462B40" : "Transparent", h: 56);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Padding = M(9, 3, 9, 3);
                AutomationProperties.SetName(button, friend.Name);
                var info = Col(T(friend.Name, 14, current ? Pink : Light, true),
                    Row(T("●", 9, friend.Online ? Green : Muted), T(friend.Online ? "在线" : "离线", 11, Muted).Space(5)).Space(0, 3));
                var icon = Avatar(friend, 34);
                friendIcons.Add((friend.Id, icon));
                button.Content = Dock(info, unread.Contains(friend.Id) ? Pill("新", Pink) : null, icon.Space(0, 0, 11));
                contacts.Children.Add(button.Space(0, 1, 0, 1));
            }
            LoadVisibleAvatars();
            if (contacts.Children.Count == 0)
                contacts.Children.Add(Para(friends.Length == 0 ? "还没有好友。可在 osu! 官网添加好友后刷新。" :
                    "没有匹配的好友").Space(5, 12, 5));
        }

        void ShowFriend(OsuFriend friend, CancellationToken ct)
        {
            var avatar = Avatar(friend, 42);
            LoadAvatar(friend.Id, avatar, ct);
            header.Content = Row(avatar, Col(T(friend.Name, 17, Light, true),
                Row(T(friend.Online ? "在线" : "离线", 12, friend.Online ? Green : Muted),
                    T($"  ·  ID {friend.Id}", 12, Muted)).Space(0, 3)).Space(12));
        }

        void Composer()
        {
            int n = input.Text.Trim().EnumerateRunes().Count();
            int limit = chat?.Limit ?? PrivateChat.DefaultLimit;
            input.IsEnabled = chat != null;
            input.IsReadOnly = sending;
            length.Text = n > 0 ? $"{n} / {limit}" : "";
            length.Foreground = B(n > limit ? Gold : Muted);
            send.IsEnabled = chat != null && !sending && !(loading && chat.ChannelId == 0) && n > 0 && n <= limit;
            send.ToolTip = n > limit ? $"请缩短到 {limit} 个字符以内" : "发送私信 (Enter)";
            contacts.IsEnabled = !sending;
            search.IsEnabled = !sending && friends.Length > 0;
            refresh.IsEnabled = !sending && !loadingFriends;
            sync.IsEnabled = older.IsEnabled = !loading && !sending;
        }

        bool AtEnd => log.ScrollableHeight - log.VerticalOffset < 16;
        void Render(bool history = false, bool forceEnd = false)
        {
            bool follow = forceEnd || !history && AtEnd;
            double extent = log.ExtentHeight, offset = log.VerticalOffset;
            older.Visibility = hasOlder ? Visibility.Visible : Visibility.Collapsed;
            rows.Children.Clear();
            ShowPrompt(messages.Count == 0 ? $"向 {selected!.Name} 发第一条私信" : "");
            DateTime? day = null;
            foreach (var m in messages.Values)
            {
                if (day != m.Time.Date)
                {
                    day = m.Time.Date;
                    var date = Centered(day == DateTime.Today ? "今天" : m.Time.ToString("yyyy 年 M 月 d 日"), 12);
                    rows.Children.Add(date.Space(0, 10, 0, 12));
                }
                bool mine = m.SenderId == account.UserId;
                var time = T(m.Time.ToString("HH:mm"), 12, Muted).Tip(m.Time.ToString("F"));
                time.Width = 51;
                time.VerticalAlignment = VerticalAlignment.Top;
                var name = mine ? account.Username : selected!.Name;
                var text = T("", 14);
                text.TextTrimming = TextTrimming.None;
                text.TextWrapping = TextWrapping.Wrap;
                text.LineHeight = 23;
                text.Inlines.Add(new System.Windows.Documents.Run(name + (m.Action ? "  " : "："))
                    { Foreground = B(mine ? Pink : Green), FontWeight = FontWeights.SemiBold });
                text.Inlines.Add(new System.Windows.Documents.Run(m.Text) { FontStyle = m.Action ? FontStyles.Italic : FontStyles.Normal });
                var copy = new MenuItem { Header = "复制消息", Tag = "\uE8C8" };
                copy.Click += (_, _) =>
                {
                    try { Clipboard.SetText(m.Text); }
                    catch (ExternalException) { owner.Say("暂时无法复制，请重试。"); }
                };
                text.ContextMenu = new PopupMenu { Items = { copy } };
                rows.Children.Add(Dock(text, null, time.Space(0, 4)).Space(4, 3, 8, 3));
            }
            if (follow) log.ScrollToEnd();
            else if (history)
            {
                log.UpdateLayout();
                log.ScrollToVerticalOffset(offset + log.ExtentHeight - extent);
            }
            else jump.Visibility = Visibility.Visible;
        }
    }
}
