namespace Mania;

internal sealed partial class ReplayPage
{
    const string SkinPreference = "replay-skin-v1";
    const string FilePreference = "replay-skin-files-v1";
    string[] localSkins = [];
    readonly StackPanel skinRows = Col();
    readonly TextBlock skinName = T("", 13, Light, true), skinStatus = Para("");
    readonly TextBox skinSearch = Edit();
    Border localPanel = null!, skinPanel = null!;
    string preferredSkin = "", preferredName = "", skinRoot = "";
    string? gameSkinId;
    LazerSkin[] installed = [];
    CancellationTokenSource? readingSkins;
    string? skinError;
    internal string ActiveSkin => settings.Skin?.Name ?? (settings.Cool ? "薄荷" : "樱粉");

    Button SkinButton()
    {
        preferredSkin = vm.Store.Read(SkinPreference, "game");
        localSkins = vm.Store.Read<string[]>(FilePreference, []);
        if (preferredSkin == "files") preferredName = LayerLabel(localSkins);
        settings = settings with { Cool = preferredSkin == "mint" };
        var button = Btn("", () =>
        {
            if (skinPanel.Visibility == Visibility.Visible) CloseSkins();
            else
            {
                if (wide) ToggleWide();
                localPanel.Visibility = Visibility.Collapsed;
                skinPanel.Visibility = Visibility.Visible;
                _ = RefreshSkins();
            }
        });
        button.Name = "ReplaySkin";
        button.Width = 166;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Content = Dock(skinName, I("\uE76C", 12), T("皮肤", 12, Pink, true).Space(0, 0, 9));
        button.ToolTip = "选择 lazer 皮肤、.osk 或 skin.ini，预览和导出同步切换";
        UpdateSkinName();
        return button;
    }

    void UpdateSkinName()
    {
        skinName.Text = preferredSkin == "game" && settings.Skin == null ? "跟随游戏" :
            timeline == null && (preferredSkin == "files" || Guid.TryParse(preferredSkin, out _))
            ? (preferredName == "" ? "上次选择" : preferredName) : ActiveSkin;
        skinName.ToolTip = skinName.Text;
    }

    void AddSkinPanel(Border existing)
    {
        localPanel = existing;
        var title = Dock(T("回放皮肤", 16, Light, true), Flat("完成", CloseSkins, "\uE73E"));
        var prompt = T("搜索已安装的皮肤", 12, Muted).Space(9);
        prompt.IsHitTestVisible = false;
        var field = new Grid();
        field.Children.Add(skinSearch);
        field.Children.Add(prompt);
        var searchBar = Dock(field, Flat("刷新", () => _ = RefreshSkins(), "\uE72C").Space(4),
            I("\uE721", 14).Space(0, 0, 7)).Space(0, 8, 0, 10);
        skinSearch.ToolTip = "搜索已安装的皮肤";
        skinSearch.TextChanged += (_, _) =>
        {
            prompt.Visibility = skinSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowSkins();
        };
        var open = Flat("打开 .osk 或 skin.ini", OpenSkinFiles, "\uE8E5")
            .Tip("可多选。按列表顺序叠加，靠前的皮肤优先，缺少的贴图由下一套补齐。");
        skinPanel = Box(Frame(Scroll(skinRows), Col(title, searchBar, open.Space(0, 0, 0, 6)),
            Col(Rule().Space(0, 8, 0, 6), skinStatus)), Ui.Panel, 15);
        skinPanel.Name = "ReplaySkins";
        skinPanel.Visibility = Visibility.Collapsed;
        SetRow(skinPanel, 1);
        SetColumn(skinPanel, 1);
        Children.Add(skinPanel);
    }

    static string LayerLabel(string[] paths) => string.Join(" + ", paths.Select(path =>
        Path.GetFileName(path).Equals("skin.ini", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(Path.GetDirectoryName(path)) : Path.GetFileNameWithoutExtension(path)));

    void OpenSkinFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择皮肤，可多选叠加，第一套优先", Multiselect = true,
            Filter = "皮肤包或皮肤配置|*.osk;*.zip;skin.ini"
        };
        if (dialog.ShowDialog(owner) == true) _ = SelectSkin(null, "files", dialog.FileNames);
    }

    internal Task OpenSkinStack(string[] paths) => SelectSkin(null, "files", paths);

    void CloseSkins()
    {
        readingSkins?.Cancel();
        skinPanel.Visibility = Visibility.Collapsed;
        localPanel.Visibility = Visibility.Visible;
    }

    async Task RefreshSkins()
    {
        readingSkins?.Cancel();
        using var stop = readingSkins = new CancellationTokenSource();
        skinRoot = vm.Config.DataFolder;
        string root = skinRoot;
        installed = [];
        skinError = null;
        ShowSkins();
        try
        {
            var result = await Task.Run(() => LazerSkin.ReadLibrary(root, stop.Token));
            stop.Token.ThrowIfCancellationRequested();
            installed = result.Skins;
            gameSkinId = result.Profile.SkinId;
            if (timeline == null && Guid.TryParse(preferredSkin, out _))
                preferredName = installed.FirstOrDefault(s => s.Id == preferredSkin)?.Name ?? "";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (readingSkins == stop) skinError = "读取失败  " + e.Message; }
        finally
        {
            if (readingSkins == stop)
            {
                readingSkins = null;
                if (!disposed) { ShowSkins(); UpdateSkinName(); }
            }
        }
    }

    void ShowSkins()
    {
        skinRows.Children.Clear();
        string query = skinSearch.Text.Trim();
        int? keys = timeline?.Chart.Keys;
        string active = preferredSkin == "game" || settings.Skin != null || timeline == null && preferredName != "" ? preferredSkin : settings.Cool ? "mint" : "";
        void Add(string name, string id, LazerSkin? skin = null)
        {
            bool current = id == active;
            bool supported = skin == null || (keys == null ? skin.HasGameplayArt : skin.Supports(keys.Value));
            var row = Btn("", () => _ = SelectSkin(skin, id), current ? "#492C42" : "Transparent", Light, "", 39);
            row.IsEnabled = supported && (id != "game" || readingSkins == null);
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.Content = Dock(T(name, 13, current ? Pink : Light, current),
                !supported ? T(keys == null ? "无贴图" : $"缺 {keys}K", 11, Muted) : current ? I("\uE73E", 14, Pink) : null);
            row.ToolTip = supported ? name : $"{name} 没有可用的 mania 按键或音符贴图";
            skinRows.Children.Add(row.Space(0, 1, 4, 1));
        }
        var gameSkin = installed.FirstOrDefault(s => s.Id == gameSkinId);
        Add("跟随游戏", "game", keys == null || gameSkin?.Supports(keys.Value) == true ? gameSkin : null);
        skinRows.Children.Add(T("内置配色", 12, Muted, true).Space(6, 6, 0, 4));
        Add("樱粉", "");
        Add("薄荷", "mint");
        if (localSkins.Length > 0)
        {
            skinRows.Children.Add(T("本地皮肤  ·  从上到下优先", 12, Muted, true).Space(6, 9, 0, 4));
            for (int i = 0; i < localSkins.Length; i++)
            {
                int index = i;
                var layer = Flat(LayerLabel([localSkins[i]]), () => _ = OpenSkinStack(localSkins))
                    .Tip(localSkins[i]);
                layer.HorizontalContentAlignment = HorizontalAlignment.Left;
                if (active == "files") layer.Background = B("#492C42");
                var up = Flat("上移", () =>
                {
                    var next = localSkins.ToArray();
                    (next[index - 1], next[index]) = (next[index], next[index - 1]);
                    _ = OpenSkinStack(next);
                });
                up.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
                var remove = Flat("移除", () =>
                {
                    if (localSkins.Length > 1) _ = OpenSkinStack(localSkins.Where((_, j) => j != index).ToArray());
                    else
                    {
                        vm.Store.Save(FilePreference, localSkins = []);
                        if (preferredSkin == "files") _ = SelectSkin(null, "");
                        else ShowSkins();
                    }
                }).Tip("从列表移除，保留原文件");
                skinRows.Children.Add(Dock(layer, Row(up, remove)));
            }
        }
        var matches = installed.Where(s => s.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        skinRows.Children.Add(Rule().Space(0, 10, 4, 12));
        skinRows.Children.Add(T($"osu!lazer 已安装   ·   {matches.Length}", 12, Muted, true).Space(6, 0, 0, 4));
        foreach (var item in matches) Add(item.Name, item.Id, item);
        if (readingSkins != null || matches.Length == 0)
            skinRows.Children.Add(Para(readingSkins != null ? "正在读取本机皮肤…" : skinError ??
                (query == "" ? "未找到带有 mania 贴图的皮肤。请在 lazer 安装皮肤后点击刷新。" : "没有匹配的皮肤。")).Space(6, 6, 6));
        skinStatus.Text = timeline == null ? "选好后点「完成」，再打开回放。软件会记住选择。" :
            $"当前 {keys}K。顶部选「纯键道」可隐藏成绩栏。导出沿用预览布局。";
    }

    async Task<ReplaySkin> DecodeSkin(LazerSkin? skin, int keys, CancellationToken ct, string[]? paths = null)
    {
        var task = Task.Run(() => paths != null ? LazerSkin.FromFiles(paths, keys, ct) : ReplaySkin.Load(skin!, keys, ct), ct);
        worker = task;
        var result = await task;
        if (ct.IsCancellationRequested) result.Dispose();
        ct.ThrowIfCancellationRequested();
        return result;
    }

    async Task SelectSkin(LazerSkin? choice, string id, string[]? paths = null)
    {
        if (disposed || operation != null) return;
        if (choice != null && skinRoot != vm.Config.DataFolder)
        {
            await RefreshSkins();
            return;
        }
        using var stop = operation = new CancellationTokenSource();
        State();
        ReplaySkin? next = null;
        try
        {
            if (paths is { Length: 0 or > 8 }) throw new InvalidDataException("一次最多选择 8 套皮肤");
            if ((choice != null || paths != null) && timeline != null)
            {
                Notify("正在读取皮肤贴图…");
                next = await DecodeSkin(choice, timeline.Chart.Keys, stop.Token, paths);
            }
            if (paths != null) vm.Store.Save(FilePreference, localSkins = paths);
            vm.Store.Save(SkinPreference, id);
            preferredSkin = id;
            preferredName = paths == null ? choice?.Name ?? "" : LayerLabel(paths);
            var old = settings.Skin;
            settings = settings with { Cool = id == "mint", Skin = next };
            next = null;
            NewCanvas();
            if (!exports.Any(job => job.Options.Skin == old)) old?.Dispose();
            await LoadHits(stop.Token);
            UpdateSkinName();
            ShowSkins();
            Notify(id == "game" && choice == null ? "未找到游戏当前使用的自装皮肤贴图，暂用内置样式。" :
                timeline == null ? $"已选「{skinName.Text}」，打开回放后生效" :
                settings.Skin?.Partial == true ? "部分音符或按键缺少可见贴图，已用内置样式补齐。" :
                $"预览和视频将使用「{ActiveSkin}」");
        }
        catch (OperationCanceledException) { Notify("已取消切换皮肤"); }
        catch (Exception e) { Notify("无法切换皮肤  " + e.Message, true); }
        finally
        {
            next?.Dispose();
            operation = null;
            worker = null;
            State();
        }
    }

    async Task<string?> RestoreSkin(string root, int keys, CancellationToken ct)
    {
        settings = settings with { Profile = new() };
        try
        {
            bool installedSkin = Guid.TryParse(preferredSkin, out _);
            LazerSkin[] choices = [];
            if (File.Exists(Path.Combine(root, "client.realm")))
            {
                try
                {
                    var scan = Task.Run(() => LazerSkin.ReadLibrary(root, ct, installedSkin || preferredSkin == "game"), ct);
                    worker = scan;
                    var library = await scan;
                    ct.ThrowIfCancellationRequested();
                    settings = settings with { Profile = library.Profile };
                    choices = library.Skins;
                }
                catch (Exception e) when (e is not OperationCanceledException && !installedSkin && preferredSkin != "game")
                {
                    Debug.WriteLine(e.Message); // A missing game preference must not disable a file-based skin.
                }
            }
            if (preferredSkin == "files")
            {
                var external = await DecodeSkin(null, keys, ct, localSkins);
                settings = settings with { Skin = external };
                return external.Partial ? "部分贴图已用内置样式补齐。 " : null;
            }
            if (!installedSkin && preferredSkin != "game") return null;
            var target = installedSkin ? preferredSkin : settings.Profile.SkinId;
            var match = choices.FirstOrDefault(s => s.Id == target);
            if (!installedSkin && match?.Supports(keys) != true) return null;
            if (match == null) return "之前的皮肤已不可用，暂用内置配色。 ";
            var loaded = await DecodeSkin(match, keys, ct);
            preferredName = match.Name;
            settings = settings with { Skin = loaded };
            return loaded.Partial ? "部分贴图已用内置样式补齐。 " : null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return $"暂用内置配色。{e.Message}  ";
        }
        finally { UpdateSkinName(); ShowSkins(); }
    }

    void ReleaseSkin()
    {
        if (settings.Skin is not { } skin) return;
        settings = settings with { Skin = null };
        if (!exports.Any(job => job.Options.Skin == skin)) skin.Dispose();
    }
}
