namespace Mania;

/// <summary>Single UI-thread owner of search results, selection and persisted tasks.</summary>
public sealed partial class Session
{
    public Settings Config;
    public Store Store;
    public LibraryIndex Index = new();
    public List<Chart> Favorites;
    public List<Preset> Presets;
    public List<Job> Jobs;
    public List<Submission> Sent;
    public List<Chart> Remote = [];
    public List<Chart> Results = [];
    public HashSet<string> Selected = [];
    public Filter Applied = new();
    public int Page, RemotePage, Anchor = -1;
    public TrackerPages? Tracker { get; private set; }
    public bool TrackerActive => ActiveSource == "Mania Tracker" && Tracker != null;
    public int? RetryPage { get; private set; }
    public bool More, Scanning, Searching, Importing;
    public string ActiveSource = "", Notice = "", ScanStatus = "尚未扫描";
    public event Action? Changed;
    public event Action? ScanProgress;
    public event Action<string>? Alert;
    CancellationTokenSource? transfer, search;
    bool processing;
    readonly Action<ProcessStartInfo>? launcher;
    internal PackClient PackDownloads { get; init; } = PackClient.Shared;
    internal OsuAccount Osu { get; init; }
    internal AlphaOsu Alpha { get; init; } = new();
    internal TimeSpan PpCheckInterval { get; init; } = TimeSpan.FromMinutes(1);
    OsuCatalog? osuCatalog;
    public Session(Store store, Action<ProcessStartInfo>? testLauncher = null)
    {
        launcher = testLauncher;
        Store = store;
        Osu = new(store);
        Config = store.LoadSettings();
        Presets = Preset.Load(store);
        Applied = new Filter { Keys = Config.PreferredKeys == 4 ? 4 : 7 };
        Favorites = store.Read("favorites", new List<Chart>());
        Jobs = store.Read("jobs", new List<Job>());
        Sent = store.Read("sent", new List<Submission>());
        foreach (var j in Jobs.Where(j => j.State is "获取中" or "重试中" or "排队中" or "待导入" or "导入中"))
            j.State = "已暂停";
    }
    public void SavePresets()
    {
        Store.Save("presets", Presets);
        Store.Save("four-presets-v1", true);
    }
    public void RememberKeys(int keys)
    {
        if (keys is not (4 or 7) || Config.PreferredKeys == keys) return;
        Config = Config with { PreferredKeys = keys };
        Store.Save("preferred-keys", keys);
    }
    public void SaveJobs()
    {
        Store.Save("jobs", Jobs);
        Store.Save("sent", Sent);
    }
    public void CancelSearch() => search?.Cancel();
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
    public Task GoToTracker(int index) => Search(Applied, ActiveSource, true, target: index);

    public async Task Search(Filter f, string source, bool append = false, bool all = false,
        int? target = null, ICatalog? catalogOverride = null)
    {
        if (Searching)
            return;
        if (!append)
        {
            Applied = f;
            RemotePage = Page = 0;
            Remote = [];
            More = false;
            ActiveSource = source;
            Tracker = null;
            osuCatalog = null;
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
                Tracker ??= new TrackerPages(catalogOverride ?? new TrackerCatalog(Config.Token()), Applied);
                int? destination = append ? target : 0;
                RetryPage = destination;
                try
                {
                    if (destination is int index)
                    {
                        Notice = $"正在读取第 {index + 1} 页" + (Applied.Keys == 4 && TrackerCatalog.NeedsFourDetails(Applied) ? " · 正在分批核对 4K 键型，限流时会自动等待" : "");
                        Changed?.Invoke();
                        await Tracker.GoTo(index, ct);
                        Anchor = -1;
                    }
                    else
                    {
                        while (Tracker.More)
                        {
                            Notice = $"正在加载 {Tracker.Loaded + 1} / {Tracker.BatchCount} 批";
                            Changed?.Invoke();
                            await Tracker.FillNext(ct);
                            RemotePage = Tracker.Loaded;
                            if (!all) break;
                        }
                    }
                    RetryPage = null;
                    Notice = "";
                }
                finally
                {
                    Remote = Tracker.Snapshot();
                    RemotePage = Tracker.Loaded;
                    More = Tracker.More;
                }
                return;
            }
            ICatalog catalog = catalogOverride ?? (ActiveSource == OsuAccount.Source
                ? osuCatalog ??= new OsuCatalog(Osu) : new DirectCatalog());
            do
            {
                Notice = $"正在查询第 {RemotePage + 1} 批";
                Changed?.Invoke();
                var batch = await Task.Run(() => catalog.Page(f, RemotePage, ct), ct);
                var seen = Remote.Select(m => m.Key).ToHashSet();
                int old = Remote.Count;
                Remote.AddRange(batch.Maps.Where(m => seen.Add(m.Key)));
                More = batch.More && (Remote.Count > old || batch.Maps.Count == 0);
                RemotePage++;
                Notice = batch.Note;
                if (batch.More && !More)
                    Notice = "来源未提供更多不同结果";
                if (all && More && RemotePage % 5 == 0)
                    Changed?.Invoke();
            } while (all && More && !ct.IsCancellationRequested);
        }
        catch (OperationCanceledException) { Notice = ct.IsCancellationRequested ? "已停止，保留已加载结果" : "网络超时，请重试"; }
        catch (Exception e) { Notice = "搜索失败 · " + e.Message; Alert?.Invoke(Notice); }
        finally { Searching = false; search.Dispose(); search = null; Changed?.Invoke(); }
    }
    public IEnumerable<Chart> Source(string section) => section switch
    {
        "我的收藏" => Favorites,
        "本地谱库" => Index.Maps,
        "授权文件库" => Index.Maps.Where(c => c.Available),
        _ => Remote
    };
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
                    prev.Pack = plan;
                    Transfer.Resolve(prev, Index, Config);
                    if (prev.State == "已跳过") skipped++; else added++;
                    continue;
                }
                if (plan != null) { skipped++; continue; }
                if (!prev.Finished)
                {
                    int count = prev.Requested.Length;
                    prev.Include(group);
                    if (count != prev.Requested.Length && prev.State == "待获取") Transfer.Resolve(prev, Index, Config);
                }
                merged += group.Count();
                continue;
            }
            var j = new Job { Map = c, Pack = plan };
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
    public void PauseAll()
    {
        transfer?.Cancel();
        foreach (var job in Jobs.Where(j => j.State is "排队中" or "获取中" or "重试中" or "待导入" ||
            (j.ImportWhenReady || j.Pack != null) && j.State == "待获取"))
        {
            job.State = "已暂停";
            job.Message = "";
        }
        SaveJobs();
        Changed?.Invoke();
    }
    public void ResumeAll()
    {
        ReviewInbox();
        foreach (var j in Jobs.Where(j => j.State is "已暂停" or "失败"))
            Transfer.Resolve(j, Index, Config);
        SaveJobs();
        Changed?.Invoke();
        _ = Pump();
    }
    public void Pause(Job j, bool cancel = false)
    {
        if (j.State is "获取中" or "重试中")
            transfer?.Cancel();
        if (j.State == "导入中") return;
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
    }
    public void Resume(Job j)
    {
        ReviewInbox();
        Transfer.Resolve(j, Index, Config);
        SaveJobs();
        Changed?.Invoke();
        _ = Pump();
    }
    public async Task Pump()
    {
        if (processing || Scanning || PreparingImport || shutdown.IsCancellationRequested)
            return;
        processing = true;
        List<(string file, string? id)> ready = [];
        try
        {
            // Prefer already downloaded .osz files to starting per-chart requests.
            if (Config.Inbox != "" && Jobs.Any(j => j.Sayo && j.State == "排队中"))
                await CheckArrivals();
            while (!Scanning && !PreparingImport && !shutdown.IsCancellationRequested)
            {
                if (Jobs.Any(x => x.State == "待导入") && (Jobs.Count(x=>x.State=="待导入")>=30 || !Jobs.Any(x=>x.State=="排队中")))
                {
                    if (Importing) { await Task.Delay(200); continue; }
                    await SendImportBatch();
                    if (Jobs.Any(x => x.State == "待导入") && (Jobs.Count(x=>x.State=="待导入")>=30 || !Jobs.Any(x=>x.State=="排队中"))) await Task.Delay(1200);
                    continue;
                }
                if (Jobs.FirstOrDefault(x => x.State == "排队中") is not { } j) break;
                if (j.ImportWhenReady || j.Pack != null ? j.Modes().All(Index.InLazer) : j.Modes().All(Index.Has))
                {
                    j.State = "已跳过";
                    j.Message = "已在本地谱库";
                    SaveJobs();
                    continue;
                }
                transfer = new();
                var ct = transfer.Token;
                while (!ct.IsCancellationRequested)
                {
                    j.State = "获取中";
                    j.Message = "";
                    Changed?.Invoke();
                    try
                    {
                        var settings=Config;
                        if (j.Pack is { Browser: false })
                            await Task.Run(() => PackDownloads.Download(j, settings, ct), ct);
                        else if (j.Sayo)
                        {
                            var packed = await Task.Run(() => SayoCharts.Download(j, settings, ct), ct);
                            ct.ThrowIfCancellationRequested();
                            if (!packed)
                            {
                                j.State = "待获取";
                                j.Message = SayoCharts.Waiting(j);
                                if (j.SheetCount != j.Requested.Append(j.Map.Id).Distinct().Count()) Transfer.Resolve(j, Index, Config);
                                break;
                            }
                        }
                        else
                            await Task.Run(() => j.Network!=null ? WebDav.Download(j,settings,ct) : Transfer.Copy(j, settings, ct), ct);
                        ct.ThrowIfCancellationRequested();
                        Index.MarkSaved(j);
                        j.State = j.ImportWhenReady ? "待导入" : "已保存";
                        if(j.ImportWhenReady) j.ImportFile=j.Output;
                        if (j.Pack is not { Browser: false }) j.Message = "已通过完整性校验";
                        break;
                    }
                    catch (OperationCanceledException) when(ct.IsCancellationRequested) { break; }
                    catch (MissingPack e)
                    {
                        j.State="待获取"; j.Message=e.Message;
                        if(Index.Remote is { } directory)
                            Index.Remote=new RemoteCatalog(directory.Folder,directory.Files.Where(p=>p.Key!=j.Map.Set).ToDictionary());
                        break;
                    }
                    catch (LibraryUnavailable e)
                    {
                        RemoteIssue=e.Message;
                        foreach(var waiting in Jobs.Where(x=>x.Network!=null && x.State=="排队中"))
                            waiting.State="已暂停";
                        j.State="失败"; j.Message=RemoteIssue;
                        Alert?.Invoke(RemoteIssue);
                        break;
                    }
                    catch (Exception e)
                    {
                        if (ct.IsCancellationRequested)
                            break;
                        j.Message = j.Sayo ? SayoCharts.Error(e) : j.Network!=null ? NetworkError(e) : e.Message;
                        if (j.Retries >= 2 || e is InvalidDataException)
                        {
                            j.State = "失败";
                            if (j.Pack is { Browser: false } plan && e is not InvalidDataException)
                            {
                                foreach (var next in Jobs.Where(x => x.Pack == plan && x.State == "排队中"))
                                    next.State = "已暂停";
                                Alert?.Invoke("所选下载源连续失败，已暂停同配置任务，可换源后继续");
                            }
                            if (j.Sayo && e is not InvalidDataException)
                            {
                                foreach (var next in Jobs.Where(x => x.Sayo && x.State == "排队中"))
                                    next.State = "已暂停";
                                Alert?.Invoke("谱面下载连续失败，已暂停其他谱面下载任务");
                            }
                            if (j.Network!=null && e is not InvalidDataException)
                            {
                                RemoteIssue=j.Message;
                                foreach(var next in Jobs.Where(x=>x.Network!=null && x.State=="排队中"))
                                    next.State="已暂停";
                                Alert?.Invoke("联网文件库不可用，其他下载已暂停");
                            }
                            break;
                        }
                        j.Retries++;
                        j.State = "重试中";
                        Changed?.Invoke();
                        try
                        {
                            await Task.Delay(1000 << j.Retries, ct);
                        }
                        catch (OperationCanceledException) { break; }
                    }
                }
                if (j.State == "已取消" && j.Output.Length>0 && Transfer.Inside(j.Output,Config.Destination))
                    Transfer.Discard(j);
                transfer.Dispose();
                transfer = null;
                SaveJobs();
                Changed?.Invoke();
                if (j.State == "已保存" && j.Pack == null && Config.AutoImport)
                    ready.Add((j.Output, j.Id));
                if (ready.Count >= 30)
                {
                    while (Importing)
                        await Task.Delay(250);
                    await Import(ready);
                    ready.Clear();
                }
            }
        }
        catch (Exception e) { Alert?.Invoke(e.Message); }
        finally
        {
            if (ready.Count > 0)
            {
                while (Importing)
                    await Task.Delay(250);
                await Import(ready);
            }
            processing = false;
            Changed?.Invoke();
            if (!Scanning && !PreparingImport && Jobs.Any(j => j.State is "排队中" or "待导入"))
                _ = Pump();
        }
    }
    public async Task Import(List<(string file, string? id)> files)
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
        int skipCount = 0;
        try
        {
            foreach (var chunk in files.DistinctBy(p => p.file, StringComparer.OrdinalIgnoreCase).Chunk(30))
            {
                var skipped = new List<string?>();
                var sub = await Task.Run(() => Lazer.Send(Config, Store.Root, chunk, launcher, skip: Index.InLazer, skipped: skipped.Add));
                foreach (var id in skipped)
                if (Jobs.Find(j => j.Id == id) is { } old)
                {
                    old.State = "已确认";
                    old.Message = "游戏内已有，跳过发送";
                }
                skipCount += skipped.Count;
                Sent.AddRange(sub);
                foreach (var s in sub)
                if (Jobs.Find(j => j.Id == s.JobId) is { } j)
                {
                    j.State = "已发送";
                    j.Message = "已交给 lazer，等待文件识别";
                }
                SaveJobs();
                if (files.Count > 30)
                    await Task.Delay(1200);
            }
            Alert?.Invoke(skipCount == 0 ? "已发送给 lazer，导入结果以游戏内显示为准" : $"跳过游戏中已有的 {skipCount} 组，其余已发送");
        }
        catch (Exception e) { Alert?.Invoke("导入中断 · " + e.Message); }
        finally { Importing = false; Changed?.Invoke(); }
    }
    public void Confirm()
    {
        int oldCount = Sent.Count;
        foreach (var s in Sent.ToArray())
        {
            if (!Lazer.Confirm(Store.Root, Config.DataFolder, s))
                continue;
            Sent.Remove(s);
            if (Jobs.Find(j => j.Id == s.JobId) is { } j)
            {
                j.State = "已确认";
                j.Message = "已在 lazer 文件目录识别谱面";
            }
        }
        if (oldCount != Sent.Count)
        {
            SaveJobs();
            Changed?.Invoke();
        }
    }
}
