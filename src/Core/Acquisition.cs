using System.Collections.Concurrent;
using System.Net.Http;

namespace Mania;

public static class Official
{
    public static string Website(Chart c) => c.Set > 0 ?
        $"https://osu.ppy.sh/beatmapsets/{c.Set}" + (c.Id>0 ? $"#mania/{c.Id}" : "") :
        throw new InvalidDataException("缺少谱面组 ID");
    public static ProcessStartInfo InGame(Settings s,Chart c)
    {
        if(c.Set<=0)throw new InvalidDataException("缺少谱面组 ID");
        var p=Lazer.StartInfo(s.Game,[]);
        p.ArgumentList.Add(c.Id>0 ? $"osu://b/{c.Id}" : $"osu://s/{c.Set}");
        return p;
    }
}

public sealed partial class Session
{
    readonly CancellationTokenSource shutdown = new();
    public string RemoteIssue { get; private set; } = "";
    public string InboxIssue { get; private set; } = "";
    public static string NetworkError(Exception e) => e switch
    {
        HttpRequestException => "联网文件库读取失败，请检查地址、证书与连接",
        System.Security.Cryptography.CryptographicException => "请重新输入文件库应用密码",
        System.Xml.XmlException => "目录未返回有效的 WebDAV 列表",
        OperationCanceledException => "连接已取消或超时",
        _ => e.Message
    };
    public bool BusyFiles => Scanning || PreparingImport || Importing || Jobs.Any(j=>j.State is "获取中" or "重试中");
    public void StopTransfers()
    {
        foreach (var job in active.Keys.ToArray()) CancelTransfer(job);
        shutdown.Cancel();
        gameWatcher?.Dispose();
        gameWatcher=null;
        musicWatcher?.Dispose();
        musicWatcher=null;
    }
    public async Task SetRemote(RemoteLibrary source,RemoteCatalog? listing)
    {
        if(BusyFiles)throw new InvalidOperationException("正在处理文件，请稍后再连接");
        if (source.Enabled && (listing==null || source.Root().AbsoluteUri!=listing.Folder))
            throw new InvalidOperationException("请先读取联网目录");
        if (!Scanned)
        {
            await Scan();
            if(!Scanned || shutdown.IsCancellationRequested)throw new IOException("请先完成本机谱库扫描");
        }
        if(BusyFiles)throw new InvalidOperationException("正在处理本地谱包，请稍后再试");
        Config = Config with { Remote=source };
        Store.Save("settings",Config);
        Index.Remote=source.Enabled ? listing : null;
        RemoteIssue="";
        foreach(var j in Jobs.Where(j=>j.State=="待获取" || j.State=="排队中" && j.Network!=null))
            Transfer.Resolve(j,Index,Config);
        SaveJobs();
        Changed?.Invoke();
        _=Pump();
    }

    static bool RecheckSingleChart(Job j, bool enabled) => j.Pack == null &&
        (j.State == "待获取" || j.Sayo && (j.State == "排队中" || enabled && j.State == "失败"));

    internal (int Count, int Automatic) PreviewSingleCharts(string music)
    {
        var settings = Config with { SayoEnabled = true, SayoMusic = music };
        int count = 0, automatic = 0;
        foreach (var job in Jobs.Where(j => RecheckSingleChart(j, true)))
        {
            var copy = job.CopyForImport();
            Transfer.Resolve(copy, Index, settings);
            if (!copy.Sayo || copy.State != "排队中") continue;
            count++;
            if (copy.ImportWhenReady || settings.AutoImport) automatic++;
        }
        return (count, automatic);
    }

    public async Task ConfigureSayo(bool enabled, string music, ChartRoute? route = null)
    {
        if (BusyFiles) throw new InvalidOperationException("请等扫描结束，或先暂停当前下载");
        if (enabled && music != "" && (!Path.IsPathFullyQualified(music) || !Directory.Exists(music) ||
            Transfer.Inside(music,Config.DataFolder)))
            throw new IOException("请选择可读取的音频目录，避开游戏内部目录");
        var updated = Config with { SayoEnabled = enabled, SayoMusic = music, ChartSource = route ?? Config.ChartSource };
        if (enabled) Transfer.Validate(updated);
        if (enabled && !Scanned)
        {
            await Scan();
            if (!Scanned || shutdown.IsCancellationRequested) throw new IOException("请先完成本地扫描");
            if (BusyFiles) throw new InvalidOperationException("正在处理本地谱包，完成后请重试");
        }
        Store.Save("settings", updated);
        Config = updated;
        WatchMusic();
        foreach (var j in Jobs.Where(j => RecheckSingleChart(j, enabled)))
            Transfer.Resolve(j, Index, Config);
        SaveJobs();
        Changed?.Invoke();
        _ = Pump();
    }

    FileSystemWatcher? musicWatcher;
    string watchedMusic = "";
    readonly ConcurrentDictionary<int, long> musicChanged = new();

    // File notifications are hints. Resolve rechecks the selected library, all requested
    // chart IDs and the exact audio reference before packaging anything.
    void WatchMusic()
    {
        var root = Config.SayoEnabled ? Config.SayoMusic : "";
        if (root == watchedMusic && musicWatcher != null) return;
        musicWatcher?.Dispose();
        musicWatcher = null;
        musicChanged.Clear();
        watchedMusic = root;
        if (root == "" || shutdown.IsCancellationRequested) return;
        try
        {
            if (Transfer.Inside(root, Config.DataFolder) || !Directory.Exists(root))
                throw new IOException("音频目录已失效");
            var watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            musicWatcher = watcher;
            void ChangedMusic(object sender, FileSystemEventArgs e)
            {
                if (sender != musicWatcher || e.Name is not string file) return;
                var split = file.Split(Path.DirectorySeparatorChar);
                if (split.Length > 2) return;
                string top = split[0];
                int digits = 0;
                while (digits < top.Length && char.IsAsciiDigit(top[digits])) digits++;
                if (digits == 0 || digits < top.Length && top[digits] is not (' ' or '.')) return;
                if (int.TryParse(top.AsSpan(0, digits), out int id) && id > 0)
                    musicChanged[id] = Environment.TickCount64;
            }
            watcher.Created += ChangedMusic;
            watcher.Changed += ChangedMusic;
            watcher.Renamed += ChangedMusic;
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            musicWatcher?.Dispose();
            musicWatcher = null;
            Alert?.Invoke("无法监听音频目录，补齐文件后请点重新匹配");
        }
    }

    FileSystemWatcher? gameWatcher;
    string gameRoot="";
    public bool WatchingGame=>gameWatcher!=null;
    public Job? NextOfficialJob()=>Jobs.LastOrDefault(x=>x.State=="待获取" && x.Map.Set>0 && !x.Modes().All(Index.InLazer));
    readonly ConcurrentDictionary<string,long> gameCandidates=new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string,(long size,long stamp)> inboxSeen=new(StringComparer.OrdinalIgnoreCase);
    bool readingInbox;
    string inboxRoot="";
    // Observe only new content-addressed files, never open the game's database.
    public void WatchGame()
    {
        var folder=Path.Combine(Config.DataFolder,"files");
        if (Config.DataFolder.Length==0 || gameRoot==folder && gameWatcher!=null) return;
        gameWatcher?.Dispose(); gameWatcher=null;
        gameCandidates.Clear();
        if (!Directory.Exists(folder))return;
        try
        {
            gameRoot=folder;
            gameWatcher=new FileSystemWatcher(folder){IncludeSubdirectories=true,
                NotifyFilter=NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size};
            void Observe(object sender,FileSystemEventArgs e)
            {
                var name=Path.GetFileName(e.FullPath);
                if(name.Length==64 && name.All(Uri.IsHexDigit))gameCandidates[e.FullPath]=Environment.TickCount64;
            }
            gameWatcher.Created+=Observe;
            gameWatcher.Renamed+=Observe;
            gameWatcher.Changed+=Observe;
            gameWatcher.EnableRaisingEvents=true;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            gameWatcher?.Dispose(); gameWatcher=null;
            Alert?.Invoke("无法自动识别游戏内新增谱面，可点击重新匹配");
        }
    }
    public void ChooseInbox(string path)
    {
        if(path!="" && (!Path.IsPathFullyQualified(path) || !Directory.Exists(path) ||
            Transfer.Inside(path,Config.DataFolder)))throw new IOException("请选择可访问的 .osz 下载目录");
        Config=Config with {Inbox=path};
        Store.Save("settings",Config);
        InboxIssue="";
        ReviewInbox();
        Changed?.Invoke();
    }
    public void ReviewInbox() => inboxSeen = new(StringComparer.OrdinalIgnoreCase);

    static (int set,int id,int keys)? ReadNewMap(string file)
    {
        var info=new FileInfo(file);
        if(!info.Exists || info.Length is <20 or >16777216 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
        using var input=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        Span<byte> prefix=stackalloc byte[32];
        int n=input.Read(prefix);
        if(prefix[..n].IndexOf("osu file format"u8)<0)return null;
        input.Position=0;
        byte[] data=new byte[info.Length];
        input.ReadExactly(data);
        var map=Analyzer.Parse(data,file,true,false);
        return map!=null ? (map.Set,map.Id,map.Keys) : null;
    }

    static bool CanReceivePack(Job job) => job.Map.Set > 0 &&
        (job.State == "待获取" || job.Sayo && job.State is "排队中" or "失败");

    static bool RecheckBrowserFile(Job job) =>
        job.Pack is { Browser: true, Import: true } && job.ImportFile != "" && job.ImportFile == job.Output;

    static bool UsableArchive(FileInfo file) => file.Exists && file.Length is > 0 and <= 2147483648L &&
        !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Extension.Equals(".osz", StringComparison.OrdinalIgnoreCase);

    // Called on the UI timer and before starting chart downloads. Keep a snapshot
    // of requested IDs so the worker never reads a partially updated selection.
    public async Task CheckArrivals()
    {
        if(readingInbox || Scanning || PreparingImport || shutdown.IsCancellationRequested)return;
        var eligibleJobs = Jobs.Where(CanReceivePack).ToArray();
        if(eligibleJobs.Length==0){gameCandidates.Clear();musicChanged.Clear();return;}
        var arrivals = new HashSet<int>();
        if (Config.SayoEnabled && Config.SayoMusic != "")
            foreach (var entry in musicChanged.Where(x => Environment.TickCount64 - x.Value > 2000))
                if (musicChanged.TryRemove(entry)) arrivals.Add(entry.Key);
        string inbox=Config.Inbox;
        if(inbox=="" && gameCandidates.IsEmpty && arrivals.Count==0 && !eligibleJobs.Any(RecheckBrowserFile))return;
        if(inbox!=inboxRoot){ReviewInbox();inboxRoot=inbox;}
        var known=inboxSeen;
        var pending=eligibleJobs.Select(j=>j.CopyForImport()).ToArray();
        var targets=pending.ToLookup(j=>j.Map.Set);
        var data=Config.DataFolder;
        var game=gameRoot;
        var ct=shutdown.Token;
        readingInbox=true;
        try
        {
            var files=new Dictionary<string,string>();
            var invalidated = new HashSet<string>();
            var installed=new List<(int set,int id,int keys)>();
            var seen=new Dictionary<string,(long size,long stamp)>(StringComparer.OrdinalIgnoreCase);
            await Task.Run(()=>
            {
                foreach(var row in gameCandidates.Where(x=>Environment.TickCount64-x.Value>1200).Take(256))
                {
                    ct.ThrowIfCancellationRequested();
                    if(!gameCandidates.TryRemove(row.Key,out _))continue;
                    try
                    {
                        if(Transfer.Inside(row.Key,game) && ReadNewMap(row.Key) is { } m && targets.Contains(m.set))
                            installed.Add(m);
                    }
                    catch(IOException) { }
                    catch(UnauthorizedAccessException) { }
                }
                // Reopen only the previously accepted file, never its old directory.
                // An invalid candidate must not hide a replacement in the new inbox.
                foreach (var target in pending.Where(RecheckBrowserFile))
                {
                    ct.ThrowIfCancellationRequested();
                    string path = target.ImportFile;
                    try
                    {
                        if (!UsableArchive(new FileInfo(path)) || Transfer.Inside(path, data))
                        {
                            invalidated.Add(target.Id);
                            continue;
                        }
                        using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                        Transfer.VerifyTarget(target, Archive.Read(path, false, true, ct));
                        files.Add(target.Id, path);
                    }
                    catch (InvalidDataException) { invalidated.Add(target.Id); }
                    catch (IOException) { } // A temporarily locked file can be retried on the next tick.
                    catch (UnauthorizedAccessException) { }
                }
                if(inbox=="" || files.Count == pending.Length)return;
                foreach(var file in Directory.EnumerateFiles(inbox,"*.osz",SearchOption.TopDirectoryOnly))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var info=new FileInfo(file);
                        if(!UsableArchive(info))continue;
                        var signature=(info.Length,info.LastWriteTimeUtc.Ticks);
                        if(known.TryGetValue(file,out var old) && signature==old)continue;
                        int id=WebDav.SetFromName(info.Name);
                        if(id>0 && (!targets.Contains(id) || targets[id].All(t => files.ContainsKey(t.Id))))continue;
                        if(DateTime.UtcNow-info.LastWriteTimeUtc<TimeSpan.FromSeconds(1))continue;
                        using var locked=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                        // An OPP or browser directory can contain several revisions of a set.
                        // A stale or damaged archive must not hide another matching file.
                        var charts=Archive.Read(file,false,id>0,ct);
                        var ids=charts.Select(c=>c.Set).Where(i=>i>0).Distinct().ToArray();
                        if(ids.Length==1 && targets.Contains(ids[0]) && (id<=0 || id==ids[0]))
                        {
                            if(id<=0) charts=Archive.Read(file,false,true,ct);
                            foreach(var target in targets[ids[0]])
                            {
                                try { Transfer.VerifyTarget(target,charts); }
                                catch(InvalidDataException) { continue; }
                                files.TryAdd(target.Id,file);
                            }
                        }
                        seen[file]=signature;
                    }
                    catch(InvalidDataException)
                    {
                        var changedFile=new FileInfo(file);
                        if(changedFile.Exists)seen[file]=(changedFile.Length,changedFile.LastWriteTimeUtc.Ticks);
                    }
                    catch(IOException) { }
                    catch(UnauthorizedAccessException) { }
                }
            },ct);
            if(ct.IsCancellationRequested || Scanning || PreparingImport || Config.Inbox!=inbox ||
                Config.DataFolder!=data || gameRoot!=game)return;
            InboxIssue="";
            if(known!=inboxSeen) { files.Clear(); invalidated.Clear(); }
            else
            {
                // If a queued chart started downloading while we checked the ZIP,
                // keep its pack eligible for the next poll after the transfer.
                var eligible=Jobs.Where(CanReceivePack).Select(j=>j.Id).ToHashSet();
                foreach(var entry in files)
                    if(!eligible.Contains(entry.Key))seen.Remove(entry.Value);
                foreach(var entry in seen)inboxSeen[entry.Key]=entry.Value;
            }
            if(files.Count==0 && installed.Count==0 && arrivals.Count==0 && invalidated.Count==0)return;
            foreach (var hit in installed) Index.MarkInstalled(hit.set, hit.id, hit.keys);
            bool changed=false;
            foreach(var j in Jobs.Where(CanReceivePack))
            {
                if(j.State=="待获取" && installed.Any(m=>m.set==j.Map.Set) && j.Modes().All(Index.InLazer))
                {
                    j.State="已确认";j.Message="已在 lazer 识别到该谱面组";
                    j.ImportWhenReady=false;
                }
                else if(files.TryGetValue(j.Id,out var path))
                {
                    if(j.Modes().All(Index.InLazer)) {j.State="已跳过";j.Message="游戏中已有";}
                    else if(j.ImportWhenReady || j.Pack is { Browser: true } || Transfer.Inside(path,Config.Destination))
                    {
                        if (j.Pack is { Browser: true } || !j.ImportWhenReady) j.Output = path;
                        j.MarkDownloaded(path, Config.AutoImport);
                        if (!j.ImportWhenReady) Index.MarkSaved(j);
                        j.Message="已接收并校验 .osz";
                    }
                    else
                    {
                        j.Source=path;
                        j.Output=Path.Combine(Config.Destination,j.Map.Set+".osz");
                        j.State="排队中";j.Message="已匹配下载目录中的 .osz";
                    }
                    j.Network=null;
                    j.Sayo=false;
                    j.Retries=0;
                    j.MissingAudio="";
                    j.NeedsFullPack=false;
                }
                else if (invalidated.Contains(j.Id))
                {
                    j.ImportFile = j.Output = "";
                    j.Message = "原接收文件不存在或不匹配，等待重新接收 .osz";
                }
                else if (j.WaitingAudio && arrivals.Contains(j.Map.Set) && Config.SayoEnabled && Config.SayoMusic != "")
                    Transfer.Resolve(j, Index, Config);
                else continue;
                changed=true;
            }
            if(changed){SaveJobs();Changed?.Invoke();_=Pump();}
        }
        catch(OperationCanceledException) { }
        catch(Exception e)
        {
            if(InboxIssue!=e.Message){InboxIssue=e.Message;Changed?.Invoke();}
        }
        finally {readingInbox=false;}
    }
}
