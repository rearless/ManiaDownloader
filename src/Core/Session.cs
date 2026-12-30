namespace Mania;

/// <summary>Single UI-thread owner of search results, selection and persisted tasks.</summary>
public sealed partial class Session
{
    public Settings Config;
    public Store Store;
    public LibraryIndex Index = new();
    public List<Chart> Favorites;
    public List<Preset> Presets;
    readonly QueueStore queue;
    public List<Job> Jobs;
    public List<Submission> Sent;
    public List<Chart> Remote = [];
    internal List<int> CatalogBatchEnds { get; } = [];
    public List<Chart> Results = [];
    public HashSet<string> Selected = [];
    public Filter Applied = new();
    public int Page, RemotePage, Anchor = -1;
    public TrackerPages? Tracker { get; private set; }
    public bool TrackerActive => ActiveSource == "Mania Tracker" && Tracker != null;
    public int? RetryPage { get; private set; }
    internal bool CountingAll { get; private set; }
    internal bool SearchInterrupted { get; private set; }
    internal int SearchVersion { get; private set; }
    internal TrackerSearchCache TrackerCache { get; init; } = new(TimeProvider.System);
    internal Func<string, bool, TrackerCatalog> NewTracker { get; init; } = (key, retry) => new(key, retry);
    bool allowTrackerPreview;
    internal Batch[] TrackerPreviewBatches()
    {
        if (!Searching || Tracker is not { Loaded: 0, Cache: { } entry }) return [];
        if (Tracker.Incoming is { } incoming) return [incoming];
        return allowTrackerPreview ? TrackerCache.PreviewBatches(entry, Config.Secret) : [];
    }
    public bool More, Scanning, Searching, Importing;
    public string ActiveSource = "", Notice = "", ScanStatus = "尚未扫描";
    public event Action? Changed;
    public event Action? ScanProgress;
    public event Action<string>? Alert;
    CancellationTokenSource? search;
    bool processing;
    readonly Action<ProcessStartInfo>? launcher;
    internal PackClient PackDownloads { get; init; } = PackClient.Shared;
    internal OsuAccount Osu { get; init; }
    internal AlphaOsu Alpha { get; init; } = new();
    internal TimeSpan PpCheckInterval { get; init; } = TimeSpan.FromMinutes(1);
    ICatalog? onlineCatalog;
    public Session(Store store, Action<ProcessStartInfo>? testLauncher = null)
    {
        launcher = testLauncher;
        Store = store;
        Osu = new(store);
        Config = store.LoadSettings();
        Presets = Preset.Load(store);
        Applied = new Filter { Keys = Config.PreferredKeys == 4 ? 4 : 7 };
        Favorites = store.Read("favorites", new List<Chart>());
        queue = new QueueStore(store);
        (Jobs, Sent) = queue.Load();
        foreach (var j in Jobs.Where(j => j.State is "获取中" or "重试中" or "排队中" or "待导入" or "导入中"))
            j.State = "已暂停";
    }
    public void SavePresets()
    {
        Store.Save("presets", Presets);
        Store.Save("four-presets-v1", true);
    }
    public Preset ImportPreset(string path)
    {
        var preset = Preset.ReadFile(path);
        var names = Presets.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string name = preset.Name;
        for (int i = 2; names.Contains(name); i++) name = $"{preset.Name} ({i})";
        preset = preset with { Name = name };
        Presets.Add(preset);
        try { SavePresets(); }
        catch { Presets.RemoveAt(Presets.Count - 1); throw; }
        return preset;
    }
    public void RememberKeys(int keys)
    {
        if (keys is not (4 or 7) || Config.PreferredKeys == keys) return;
        Config = Config with { PreferredKeys = keys };
        Store.Save("preferred-keys", keys);
    }
    public void SaveJobs() => queue.Save(Jobs, Sent);
    public void DeleteHistory(IEnumerable<Job> records)
    {
        var targets = records.Where(j => j.InHistory).ToArray();
        if (targets.Length == 0) return;
        foreach (var job in targets) job.HistoryDeleted = true;
        try { SaveHistoryChanges(); }
        catch (Exception e)
        {
            foreach (var job in targets) job.HistoryDeleted = false;
            Alert?.Invoke("删除历史记录失败 · " + e.Message);
            return;
        }
        Changed?.Invoke();
    }

    // A manual re-import can still be staging files while the history page is open.
    readonly HashSet<Job> sendingFromHistory = [];

    // Saved files and retryable failures still belong to the queue. A submission
    // needs its job until lazer verification and any configured cleanup finish.
    void SaveHistoryChanges()
    {
        var pending = Sent.Select(s => s.JobId).ToHashSet();
        var remaining = Jobs.Where(j => !j.HistoryDeleted || j.InQueue || pending.Contains(j.Id)
            || sendingFromHistory.Contains(j)).ToList();
        queue.Save(remaining, Sent);
        Jobs = remaining;
    }

    internal Task PrepareTrackerStartup()
    {
        var config = Config;
        if (!config.PrefetchTrackerOnStartup || config.Source != "Mania Tracker" || config.Secret == "" ||
            config.HiddenSidebar.Contains("filters") || !Net.CanPrepareTracker || Searching || ActiveSource != "")
            return Task.CompletedTask;
        // No saved keywords or presets. Only the preferred key count goes to Tracker.
        var initial = new Filter { Keys = config.PreferredKeys == 4 ? 4 : 7 };
        return TrackerCache.Prepare(initial, config.Secret, null, () => NewTracker(config.Token(), false), startup: true);
    }

    internal Task PrepareTracker(Filter f, ICatalog? catalogOverride = null)
    {
        if (!Config.PrefetchTracker || Config.Secret == "" || !Net.CanPrepareTracker ||
            Searching && Tracker?.Cache?.Url == TrackerCatalog.SearchUrl(f, 0))
            return Task.CompletedTask;
        return TrackerCache.Prepare(f, Config.Secret, catalogOverride, () => NewTracker(Config.Token(), true));
    }
    public void CancelSearch() => search?.Cancel();
    internal bool TryRefilterTracker(Filter input)
    {
        if (!Searching || CountingAll || RetryPage != 0 || search is not { IsCancellationRequested: false } ||
            Tracker == null || !Tracker.TryRefilterFirst(input)) return false;
        SearchVersion++;
        Applied = input;
        Clear();
        Changed?.Invoke();
        return true;
    }
    public async Task Scan()
    {
        if (Scanning)
            return;
        Scanning = true;
        Scanned = false;
        ScanStatus = "正在扫描本地谱面";
        Changed?.Invoke();
        try
        {
            var reporter = new Progress<string>(s => { if (Scanning) { ScanStatus = s; ScanProgress?.Invoke(); } });
            var settings = Config;
            var metadata = new LibraryIndex();
            await Task.Run(() => metadata.ReadCommunity(settings.DataFolder));
            if (Index.Maps.Count == 0)
            {
                Index = metadata;
                Changed?.Invoke();
            }
            Index = await Task.Run(() => LibraryIndex.Scan(settings, Store, s => ((IProgress<string>)reporter).Report(s), default, metadata));
            if(settings.Remote.Enabled)
            {
                ScanStatus="正在读取联网文件库";
                ScanProgress?.Invoke();
                try { Index.Remote=await Task.Run(()=>WebDav.List(settings.Remote,shutdown.Token)); RemoteIssue=""; }
                catch(Exception e) { RemoteIssue=NetworkError(e); Alert?.Invoke(RemoteIssue); }
            }
            ReviewInbox();
            Scanned = true;
            WatchMusic();
            ScanStatus = $"{Index.Maps.Count:N0} 张本地难度 · 4K {Index.Maps.Count(c => c.Keys == 4):N0} · 7K {Index.Maps.Count(c => c.Keys == 7):N0}";
            if (Index.Skipped > 0)
                ScanStatus += $" · {Index.Skipped} 项未读";
            if (Index.Warning != "")
                Alert?.Invoke(Index.Warning);
            foreach (var j in Jobs.Where(j => j.State is "待获取" or "排队中" or "待导入"))
                Transfer.Resolve(j, Index, Config);
            SaveJobs();
        }
        catch (Exception e) { ScanStatus = "扫描失败"; Alert?.Invoke(e.Message); }
        finally { Scanning = false; Changed?.Invoke(); _ = Pump(); }
    }
    public Task GoToTracker(int index)
    {
        // Browsing an already counted page never starts or cancels a request.
        if (TrackerActive && Tracker is { } tracker && tracker.CanShow(index, allowPartial: Searching))
        {
            tracker.ShowPage(index);
            if (!Searching && (!tracker.Counting || RetryPage != null))
            {
                RetryPage = null;
                Notice = "";
                SearchInterrupted = false;
            }
            Anchor = -1;
            Changed?.Invoke();
            return Task.CompletedTask;
        }
        return Search(Applied, ActiveSource, true, target: index);
    }

    public async Task Search(Filter f, string source, bool append = false, bool all = false,
        int? target = null, ICatalog? catalogOverride = null, bool refresh = false)
    {
        if (Searching || append && source != ActiveSource)
            return;
        SearchInterrupted = false;
        if (!append)
        {
            bool reuse = TrackerCache.PreparingStartup ? Config.PrefetchTrackerOnStartup : Config.PrefetchTracker;
            if (source != "Mania Tracker" || !reuse) TrackerCache.CancelPending();
            SearchVersion++;
            Applied = f with { };
            RemotePage = Page = 0;
            Remote = [];
            CatalogBatchEnds.Clear();
            More = false;
            ActiveSource = source;
            Tracker = null;
            onlineCatalog = catalogOverride;
            RetryPage = null;
            Clear();
        }
        if (ActiveSource is "本地谱库" or "我的收藏" or "授权文件库")
        {
            Notice = "";
            Changed?.Invoke();
            return;
        }
        search = new();
        var ct = search.Token;
        Searching = true;
        try
        {
            if (ActiveSource == "Mania Tracker")
            {
                CountingAll = all;
                allowTrackerPreview = !append && !refresh && !all;
                Tracker ??= new TrackerPages(catalogOverride ?? NewTracker(Config.Token(), true), Applied,
                    enrich: c => Index.Enrich(c))
                {
                    Cache = TrackerCache.Open(Applied, Config.Secret, catalogOverride, refresh)
                };
                int previousReads = Tracker.Loaded - Tracker.CacheHits;
                int? destination = append ? target : 0;
                RetryPage = destination;
                try
                {
                    string details = Applied.Keys is 4 or 0 && TrackerCatalog.NeedsFourDetails(Applied)
                        ? " · 正在分批核对 4K 键型，限流时会自动等待" : "";
                    bool announced = false;
                    void Progress()
                    {
                        announced = true;
                        RemotePage = Tracker.Loaded;
                        string action = all ? "正在统计总页数" : destination is int page ? $"正在查找第 {page + 1} 页" : "正在查找谱面";
                        Notice = Tracker.Incoming != null ? "正在接收第一批谱面" : Tracker.Counting
                            ? $"{action} · 已查 {Tracker.Checked:N0} / {Tracker.Total:N0} 组" + details
                            : $"正在加载 {Tracker.Loaded + 1} / {Tracker.BatchCount} 批";
                        if (Net.TrackerWaitSeconds is > 1 and var seconds)
                            Notice += $" · 等待接口额度，约 {seconds} 秒";
                        Changed?.Invoke();
                    }
                    if (destination is int index)
                    {
                        Notice = Tracker.Cache is { Complete: true } && Tracker.Loaded == 0
                            ? "正在筛选已缓存的谱面…" : $"正在读取第 {index + 1} 页" + details;
                        // Issue the read before building a loading view. A ready
                        // first batch often finishes synchronously on submit.
                        async Task ReadPage()
                        {
                            if (!append) await TrackerCache.Adopt(Tracker, ct, Progress);
                            await Tracker.GoTo(index, ct, Progress, all);
                        }
                        var reading = ReadPage();
                        if (!announced && !reading.IsCompleted) Changed?.Invoke();
                        await reading;
                        Anchor = -1;
                    }
                    else if (Tracker.More)
                    {
                        Progress();
                        if (all) await Tracker.FillRemaining(ct, Progress);
                        else await Tracker.FillNext(ct);
                    }
                    RetryPage = null;
                    Notice = "";
                }
                finally
                {
                    if (Tracker.Cache is { } cache)
                        TrackerCache.Keep(cache, Tracker.Loaded - Tracker.CacheHits > previousReads);
                    Remote = Tracker.Snapshot();
                    RemotePage = Tracker.Loaded;
                    More = Tracker.Loaded > 0 && Tracker.More;
                    if (all && Tracker.Counting && Tracker.Loaded > 0) RetryPage = null;
                }
                return;
            }
            var catalog = onlineCatalog ??= catalogOverride ?? (ActiveSource == OsuAccount.Source
                ? new OsuCatalog(Osu) : new DirectCatalog());
            var seen = Remote.Select(m => m.Key).ToHashSet();
            int stalled = 0;
            do
            {
                Notice = $"正在查询第 {RemotePage + 1} 批";
                Changed?.Invoke();
                var batch = await Task.Run(() => catalog.Page(Applied, RemotePage, ct), ct);
                ct.ThrowIfCancellationRequested();
                int old = Remote.Count;
                Remote.AddRange(batch.Maps.Where(m => seen.Add(m.Key)));
                if (Remote.Count > old) CatalogBatchEnds.Add(Remote.Count);
                More = batch.More;
                RemotePage++;
                Notice = batch.Note;
                // A cursor may advance even when every row overlaps the previous
                // batch. Stop a stalled automatic read without treating it as EOF.
                stalled = Remote.Count == old ? stalled + 1 : 0;
                if (More && stalled >= 3)
                {
                    SearchInterrupted = true;
                    Notice = "连续三批没有新谱面，已暂停，可继续加载";
                    break;
                }
                if (all && More && RemotePage % 5 == 0)
                    Changed?.Invoke();
            } while (More && (all || append && stalled > 0));
        }
        catch (OperationCanceledException)
        {
            SearchInterrupted = true;
            Notice = ct.IsCancellationRequested ? "已停止，保留已加载结果" : "网络超时，请重试";
        }
        catch (Exception e) { SearchInterrupted = true; Notice = "搜索失败 · " + e.Message; Alert?.Invoke(Notice); }
        finally { Searching = CountingAll = false; search.Dispose(); search = null; Changed?.Invoke(); }
    }
    public IEnumerable<Chart> Source(string section) => section switch
    {
        "我的收藏" => Favorites,
        "本地谱库" => Index.Maps,
        "授权文件库" => Index.Maps.Where(c => c.Available),
        "Mania Tracker" when Tracker is { Filtered: true } => Tracker.MatchingCharts(),
        _ => Remote
    };
    public bool SupportsDan(string section) => section == "Mania Tracker" ||
        section == "我的收藏" && Favorites.Any(c => c.Dan.HasValue);
    public Filter FilterForSource(string section) => Applied.Dan.Active && !SupportsDan(section)
        ? Applied with { Dan = new() } : Applied;
    public void Clear()
    {
        Selected.Clear();
        Anchor = -1;
    }
    public void Select(int index, bool shift, bool ctrl, IReadOnlyList<int>? pageIndexes = null)
    {
        if (index < 0 || index >= Results.Count)
            return;
        string k = Results[index].Key;
        if (shift && Anchor >= 0 && Anchor < Results.Count)
        {
            if (!ctrl)
                Selected.Clear();
            int first = Math.Min(index, Anchor), last = Math.Max(index, Anchor);
            if (pageIndexes == null)
            {
                for (int i = first; i <= last; i++) Selected.Add(Results[i].Key);
            }
            else
            {
                foreach (var i in pageIndexes)
                    if (i >= first && i <= last) Selected.Add(Results[i].Key);
            }
        }
        else
        {
            if (!ctrl)
                Selected.Clear();
            if (!Selected.Add(k))
                Selected.Remove(k);
            Anchor = index;
        }
    }
    public void Pick(int count, bool random)
    {
        Clear();
        var list = Results.DistinctBy(c => c.SetKey).ToArray();
        if (random)
            Random.Shared.Shuffle(list);
        foreach (var m in list.Take(count))
            Selected.Add(m.Key);
    }
    public void Enqueue(IEnumerable<Chart> maps, PackPlan? plan = null)
    {
        if (plan != null)
        {
            plan.Validate(Config);
            if (plan.Browser) ChooseInbox(plan.Folder);
            Config = Config with { LastPack = plan };
            Store.Save("settings", Config);
        }
        Guid? browserBatch = plan is { Browser: true, Import: true, ImportAfterDownloads: true } ? Guid.NewGuid() : null;
        int added = 0, merged = 0, skipped = 0;
        var existing = Jobs.Where(j => j.State != "已取消" && j.State != "已跳过" && (!j.Finished || File.Exists(j.Output)))
            .GroupBy(j => j.Map.SetKey).ToDictionary(g => g.Key, g => g.Last());
        foreach (var group in maps.GroupBy(c => c.SetKey))
        {
            var c = group.First();
            if (plan != null && c.Set <= 0) { skipped++; continue; }
            var prev = existing.GetValueOrDefault(c.SetKey);
            if (prev != null && prev.Finished && group.Any(m => !prev.Covers(m))) prev = null;
            if (prev != null)
            {
                if (plan != null && !prev.Finished && prev.State is "待获取" or "已暂停" or "失败" or "排队中")
                {
                    prev.Include(group);
                    if (plan.Browser && prev.Pack is not { Browser: true }) prev.ImportFile = "";
                    prev.Pack = plan;
                    prev.BrowserBatchId = browserBatch;
                    Transfer.Resolve(prev, Index, Config);
                    if (prev.State == "已跳过") skipped++; else added++;
                    continue;
                }
                if (plan != null) { skipped++; continue; }
                if (!prev.Finished && prev.State is not ("获取中" or "重试中" or "导入中"))
                {
                    int count = prev.Requested.Length;
                    prev.Include(group);
                    if (count != prev.Requested.Length && prev.State == "待获取") Transfer.Resolve(prev, Index, Config);
                }
                else if (group.Any(m => !prev.Covers(m))) { skipped++; continue; }
                merged += group.Count();
                continue;
            }
            var j = new Job { Map = c, Pack = plan, BrowserBatchId = browserBatch };
            j.Include(group);
            Transfer.Resolve(j, Index, Config);
            Jobs.Add(j);
            if (j.State == "已跳过")
                skipped++;
            else
                added++;
            merged += group.Count() - 1;
        }
        Clear();
        ReviewInbox();
        SaveJobs();
        Alert?.Invoke(plan == null ? $"加入 {added} 组，合并 {merged} 个重复难度，跳过已有 {skipped} 组"
            : $"{PackPlan.Names[plan.Provider]} · 已安排 {added} 组，跳过已有或处理中 {skipped} 组");
        Changed?.Invoke();
        _ = Pump();
    }
    internal static bool CanPause(Job j) => j.State is "排队中" or "获取中" or "重试中" or "待导入" ||
        (j.ImportWhenReady || j.Pack != null) && j.State == "待获取";
    internal static bool CanResume(Job j) => j.State is "已暂停" or "失败";
    public void PauseAll()
    {
        foreach (var job in Jobs.Where(CanPause))
        {
            CancelTransfer(job);
            job.State = "已暂停";
            job.Message = "";
        }
        SaveJobs();
        Changed?.Invoke();
    }
    public void ResumeAll()
    {
        ReviewInbox();
        foreach (var j in Jobs.Where(CanResume))
            Transfer.Resolve(j, Index, Config);
        SaveJobs();
        Changed?.Invoke();
        _ = Pump();
    }
    public void Pause(Job j, bool cancel = false)
    {
        if (j.State is "获取中" or "重试中")
            CancelTransfer(j);
        if (j.State == "导入中") return;
        j.HistoryDeleted = false;
        j.State = cancel ? "已取消" : "已暂停";
        if (cancel) { j.ImportWhenReady = false; j.ImportFile = ""; }
        j.Message = "";
        if (cancel)
            try
            {
                Transfer.Discard(j);
            }
            catch (IOException) { }
        SaveJobs();
        Changed?.Invoke();
        if (j.BrowserBatchId.HasValue) _ = Pump();
    }
    public void Resume(Job j)
    {
        ReviewInbox();
        Transfer.Resolve(j, Index, Config);
        SaveJobs();
        Changed?.Invoke();
        _ = Pump();
    }
    public Task Import(List<(string file, string? id)> files, int? selectedGroups = null) =>
        ImportFiles(files.Select(f => new ImportItem(f.file, f.id)).ToList(), selectedGroups);

    internal async Task ImportFiles(List<ImportItem> files, int? selectedGroups)
    {
        if (Importing)
        {
            Alert?.Invoke("正在发送上一批谱包，请稍后再试");
            return;
        }
        if (Scanning)
        {
            Alert?.Invoke("正在检查已有谱面，完成后将发送");
            while (Scanning)
                await Task.Delay(300);
            if (Importing)
                return;
        }
        if (files.Count == 0)
        {
            Alert?.Invoke("没有可导入的谱包");
            return;
        }
        Importing = true;
        int skipCount = 0, sentCount = 0;
        var errors = new List<string>();
        try
        {
            var targets = Jobs.ToDictionary(j => j.Id);
            foreach (var (_, id, _) in files)
                if (id != null && targets.TryGetValue(id, out var job) && job.InHistory)
                    sendingFromHistory.Add(job);
            foreach (var chunk in files.DistinctBy(p => p.File, StringComparer.OrdinalIgnoreCase).Chunk(Lazer.BatchSize))
            {
                var skipped = new List<string?>();
                var sub = await Task.Run(() => Lazer.SendFiles(Config, Store.Root, chunk, launcher, Index.InLazer,
                    skipped.Add, targets, selectedGroups == null ? null :
                        (item, reason) => errors.Add($"{Path.GetFileName(item.File)} · {reason}")));
                foreach (var id in skipped)
                if (Jobs.Find(j => j.Id == id) is { } old)
                {
                    if (!sendingFromHistory.Contains(old)) old.HistoryDeleted = false;
                    old.State = "已确认";
                    old.Message = "游戏内已有，跳过发送";
                }
                skipCount += skipped.Count;
                sentCount += sub.Count;
                Sent.AddRange(sub);
                foreach (var s in sub)
                if (Jobs.Find(j => j.Id == s.JobId) is { } j)
                {
                    if (!sendingFromHistory.Contains(j)) j.HistoryDeleted = false;
                    j.State = "已发送";
                    j.Message = "已交给 lazer，等待文件识别";
                }
                SaveJobs();
                if (files.Count > Lazer.BatchSize)
                    await Task.Delay(1200);
            }
            Alert?.Invoke(selectedGroups is int total
                ? $"选中 {total} 组，已发送 {sentCount} 组，跳过 {total - sentCount} 组" +
                    (errors.Count > 0 ? $"（其中 {errors.Count} 组校验失败）  {errors[0]}" :
                        total > sentCount ? "（已安装、文件重复或缺少谱包）" : "")
                : skipCount == 0 ? "已发送给 lazer，导入结果以游戏内显示为准" : $"跳过游戏中已有的 {skipCount} 组，其余已发送");
        }
        catch (Exception e) { Alert?.Invoke("导入中断 · " + e.Message); }
        finally
        {
            Importing = false;
            bool removed = sendingFromHistory.Any(j => j.HistoryDeleted);
            sendingFromHistory.Clear();
            if (removed)
            {
                try { SaveHistoryChanges(); }
                catch (Exception e) { Alert?.Invoke("保存历史记录失败 · " + e.Message); }
            }
            Changed?.Invoke();
        }
    }
    readonly ImportCleanup importCleanup = new();
    bool confirming;
    public async Task Confirm()
    {
        var ct = shutdown.Token;
        if (confirming || Sent.Count == 0 || ct.IsCancellationRequested) return;
        confirming = true;
        try
        {
            var data = Config.DataFolder;
            var pending = Sent.ToArray();
            var detected = await Task.Run(() => pending.Where(s => Lazer.Detected(data, s)).ToArray(), ct);
            if (detected.Length == 0) return;
            var committed = await Task.Run(() => importCleanup.Check(data, detected, ct), ct);
            var jobs = Jobs.ToDictionary(j => j.Id);
            bool changed = false;
            foreach (var s in detected)
            {
                if (ct.IsCancellationRequested || data != Config.DataFolder) break;
                var job = s.JobId == null ? null : jobs.GetValueOrDefault(s.JobId);
                void Wait(string reason)
                {
                    if (job != null && job.Message != reason) { job.Message = reason; changed = true; }
                }
                if (s.Original != null && !committed.Contains(s))
                {
                    Wait("等待 lazer 写入谱库，暂时保留原谱包");
                    continue;
                }
                string message = "已在 lazer 文件目录识别谱面";
                try
                {
                    if (s.Original != null && !await Task.Run(() => ImportCleanup.Intact(data, s), ct))
                    {
                        Wait("游戏中的谱面内容不一致，已保留原谱包");
                        continue;
                    }
                    if (ct.IsCancellationRequested || Config.DataFolder != data) break;
                    if (!Lazer.Confirm(Store.Root, data, s)) continue;
                    if (s.Original is { } original && Config.DeleteImportedPacks && job?.Download == original)
                    {
                        var settings = Config;
                        var target = job.CopyForImport();
                        bool deleted = await Task.Run(() => original.Delete(settings, target, ct), ct);
                        message = deleted ? "lazer 已导入，已删除原谱包" : "lazer 已导入，原谱包已变更或无法清理";
                        if (deleted) job.Download = null;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Wait("文件暂不可用，稍后重试 · " + e.Message);
                    continue;
                }
                Sent.Remove(s);
                changed = true;
                if (job == null) continue;
                job.State = "已确认";
                job.Message = message;
                foreach (var map in job.Modes()) Index.MarkInstalled(map.Set, map.Id, map.Keys);
            }
            if (changed && !ct.IsCancellationRequested)
            {
                SaveHistoryChanges();
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { confirming = false; }
    }
}
