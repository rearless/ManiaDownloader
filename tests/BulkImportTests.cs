using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using Mania;

static class BulkImportTests
{
    sealed class Catalog(int count, bool tracker = true) : ICatalog
    {
        public List<int> Calls = [];
        public int Fail = -1;
        public Action<int>? OnPage;
        public Task<Batch> Page(Filter f, int page, CancellationToken ct)
        {
            Calls.Add(page);
            OnPage?.Invoke(page);
            ct.ThrowIfCancellationRequested();
            if (page == Fail) throw new IOException("test interrupted");
            int size = TrackerPages.BatchSize;
            var sets = Enumerable.Range(1 + size * page, Math.Min(count - size * page, size)).ToArray();
            var maps = sets.SelectMany(i => Enumerable.Range(1,3).Select(d => new Chart
            {
                Id = i * 10 + d, Set = i, Keys = d == 3 ? 4 : 7,
                Tags = i <= 37 || i == count ? ["Jack"] : ["Stream"], Source = "Mania Tracker"
            })).ToList();
            return Task.FromResult(new Batch(maps, (page + 1) * size < count, Tracker: tracker ?
                new TrackerMetadata(page+1, size, count, count == 5000, sets) : null));
        }
    }
    static async Task Until(Func<bool> condition)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition()) await Task.Delay(25, cancel.Token);
    }
    public static async Task Run(Store root, Action<bool,string> check, Func<int,int,string,int,byte[]> data)
    {
        var store = new Store(Path.Combine(root.Root, "bulk"));
        var settings = new Settings {
            DataFolder = Path.Combine(store.Root, "game"),
            Library = Path.Combine(store.Root, "authorized"),
            Destination = Path.Combine(store.Root, "saved"),
            Game = Path.Combine(store.Root, "client", "osu!.exe"), AutoImport = false, AutoScan = false
        };
        Directory.CreateDirectory(Path.GetDirectoryName(settings.Game)!);
        File.WriteAllText(settings.Game,"test path only");
        Directory.CreateDirectory(settings.Destination);
        Directory.CreateDirectory(settings.Library);
        store.Save("settings",settings);
        string Make(int id, string? folder = null, bool incomplete = false)
        {
            string file = Path.Combine(folder ?? settings.Library, id + ".osz");
            using var zip = ZipFile.Open(file,ZipArchiveMode.Create);
            foreach (int n in Enumerable.Range(1, incomplete ? 1 : 2))
            {
                using var stream = zip.CreateEntry(n + ".osu").Open();
                stream.Write(data(id*10+n,id,"Jack",7));
            }
            return file;
        }
        for (int i=1;i<=32;i++) Make(i);
        var installed = data(331,33,"Jack",7);
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(installed));
        string dir = Path.Combine(settings.DataFolder,"files",hash[..1],hash[..2]);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir,hash), installed);
        Make(33);
        string saved = Make(34,settings.Destination);
        var corrupt = Make(36);
        Make(37,incomplete:true);
        var launches = new List<ProcessStartInfo>();
        var vm = new Session(store,launches.Add);
        await vm.Scan();
        File.WriteAllText(corrupt,"corrupt");
        var filter = new Filter { Include=["Jack"] };
        var catalog = new Catalog(101) { Fail = 1 };
        await vm.Search(filter,"Mania Tracker",catalogOverride:catalog);
        check(vm.More && !vm.SearchInterrupted && catalog.Calls.SequenceEqual([0]),
            "ordinary browsing does not fetch a later batch until needed");
        await vm.Search(filter,"Mania Tracker",append:true,all:true);
        vm.Results = vm.Remote.Where(filter.Match).ToList();
        check(vm.Selected.Count == 0 && vm.More && vm.Tracker is { Matched: 37, AvailablePages: 2, PageCount: 0 },
            "bulk starts with unselected, partially loaded filtered results");
        try { await vm.ImportAllResults("Mania Tracker",default); throw new Exception("partial import committed"); }
        catch (IOException) { check(vm.Jobs.Count == 0 && launches.Count == 0 && vm.More,"failed middle page never commits partial results"); }
        catalog.Fail = -1;
        using (var stop = new CancellationTokenSource())
        {
            catalog.OnPage = _ => stop.Cancel();
            try { await vm.ImportAllResults("Mania Tracker",stop.Token); throw new Exception("not stopped"); }
            catch (OperationCanceledException) { check(vm.Jobs.Count == 0 && !vm.PreparingImport && vm.More,"cancel leaves queue unchanged and pages resumable"); }
            catalog.OnPage = null;
        }
        vm.Jobs.Add(new Job { Map = new Chart { Set=34,Id=341 }, State="已保存", Output=saved });
        var report = await vm.ImportAllResults("Mania Tracker",default);
        check(report.Groups == 38 && report.Matches == 76 && report.Skipped == 1 && !vm.More && catalog.Calls.SequenceEqual(new[]{0,1,1,1,1,2}),
            "filters reapplied across all pages and installed set skipped");
        check(report.Items.All(j => j.Requested.Length == 2) && report.Items.Count == 37 &&
            report.Items.Any(j=>j.Map.Set==101) && vm.Jobs.Count==37, "one job per matching set, including last page");
        await Until(() => !vm.Importing && vm.Sent.Count==30);
        vm.PauseAll();
        check(vm.Jobs.Count(j=>j.State=="已暂停")==7 && vm.Jobs.Count(j=>j.State=="待获取")==0,"pause stops remaining import batches including missing packages");
        vm.ResumeAll();
        await Until(() => !vm.Importing && !vm.Jobs.Any(j => j.State is "待导入" or "导入中"));
        check(launches.Select(p=>p.ArgumentList.Count).SequenceEqual(new[]{30,3}) && report.Sent==33,
            "staged dispatch in batches of 30 with global auto import off");
        check(report.Failed==2 && vm.Sent.All(s=>File.Exists(s.File)) && vm.Jobs.Single(j=>j.Map.Set==34).State=="已发送",
            "damaged and wrong-version packages isolated from good saved and authorized packages");
        check(report.Waiting==2 && vm.Jobs.Single(j=>j.Map.Set==101).ImportWhenReady &&
            !vm.Config.AutoImport && Directory.GetFiles(settings.Destination).Length==1 && File.Exists(saved),
            "missing source preserves intent, original files and global preferences unchanged");
        var restored = new Session(store,launches.Add);
        check(restored.Jobs.Count(j=>j.State=="待获取" && j.ImportWhenReady)==2, "waiting import intent survives restart");
        Make(101);
        await restored.Scan();
        await Until(()=>!restored.Importing && restored.Sent.Count==34);
        check(launches.Last().ArgumentList.Count==1 && restored.Jobs.Single(j=>j.Map.Set==101).State=="已发送",
            "one folder scan automatically sends newly matched packages");
        restored.Favorites = vm.Remote.Where(c=>c.Set is 1 or 33 or 101).ToList();
        var dup = await restored.ImportAllResults("我的收藏",default);
        check(dup.Skipped==3 && dup.Items.Count==0 && launches.Count==3,"already sent and installed sets never resubmitted");
        var isolated = new Store(Path.Combine(store.Root,"isolated"));
        var noSource = settings with { DataFolder=isolated.Root, Library="", Destination=Path.Combine(isolated.Root,"save") };
        isolated.Save("settings", noSource);
        var fresh = new Session(isolated, _=>throw new Exception("unexpected game launch"));
        var direct = new Catalog(120,false);
        await fresh.Search(new Filter(),"公开目录",catalogOverride:direct);
        fresh.Selected.Add(fresh.Remote.First().Key);
        var all = await fresh.ImportAllResults("公开目录",default,direct);
        check(all.Waiting==120 && all.Matches==240 && direct.Calls.Count==3, "public catalog loads all pages regardless of partial selection");
        var large = new Catalog(5000);
        await fresh.Search(new Filter(),"Mania Tracker",catalogOverride:large);
        await fresh.GoToTracker(208);
        check(fresh.Tracker is { Current: 208, FirstMissing: 1 } && fresh.Selected.Count == 0,
            "bulk import after a direct last-page jump starts with missing middle batches");
        var full = await fresh.ImportAllResults("Mania Tracker",default);
        check(full.Groups==5000 && full.Waiting==5000 && fresh.Jobs.Count==5000 && large.Calls.Count==105 &&
            fresh.Tracker!.PageCount==209 && fresh.Sent.Count==0,"209-page simulated search retains all 5000 missing sets once without fake submissions");

        var largeStore = new Store(Path.Combine(root.Root, "large import"));
        var batches = new List<ProcessStartInfo>();
        var deferred = new Session(largeStore, batches.Add) { Config = settings with { ImportAfterDownloads = true } };
        int limit = Lazer.FilesPerLaunch(settings.Game, largeStore.Root);
        for (int i = 1; i <= limit + 1; i++)
            deferred.Jobs.Add(new Job { Map = new Chart { Set = i, Id = i * 10 + 1 }, State = "待导入",
                ImportWhenReady = true, ImportFile = Make(i, largeStore.Root) });
        await deferred.Pump();
        check(limit > 30 && batches.Select(p => p.ArgumentList.Count).SequenceEqual([limit, 1]) &&
              batches.All(p => p.FileName.Length + 3 + p.ArgumentList.Sum(path => path.Length + 3) <= 32767) &&
              deferred.Sent.Count == limit + 1, "large deferred imports split only at the command line budget");
    }
}
