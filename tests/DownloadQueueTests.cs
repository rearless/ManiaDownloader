using Mania;
using Microsoft.Data.Sqlite;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;

static class DownloadQueueTests
{
    static Chart Map(int set) => new() { Set = set, Id = set * 10, Keys = 4, Title = $"Test song {set}", Tags = ["Jack", "LN"] };

    static void Storage(Store store, Action<bool, string> check)
    {
        var old = new Job { Map = Map(9), State = "获取中", Validator = "revision", Done = 200, Total = 500,
            Requested = [90, 91], RequestedKeys = new() { [90] = 4, [91] = 7 }, ImportWhenReady = true };
        var sent = new Submission("staged.osz", ["hash"], old.Id, true);
        store.Save("jobs", new[] { old, new Job { Map = Map(7), State = "已取消" } });
        store.Save("sent", new[] { sent });
        using var db = store.Open();
        using var q = db.CreateCommand();
        long Count(string sql)
        {
            q.CommandText = sql;
            return (long)q.ExecuteScalar()!;
        }
        void Execute(string sql) { q.CommandText = sql; q.ExecuteNonQuery(); }
        const string legacy = "SELECT count(*) FROM data WHERE k IN ('jobs','sent')";
        check(QueueStore.ReadJobs(new Store(store.Root, readOnly: true)).Count == 2 && Count(legacy) == 2,
            "read-only queue diagnostics do not migrate old profiles");
        Execute("CREATE TRIGGER stop_upgrade BEFORE DELETE ON data WHEN old.k='sent' BEGIN SELECT RAISE(ABORT,'stop'); END");
        try { _ = new Session(store); throw new Exception("migration should have failed"); }
        catch (SqliteException) { }
        check(Count(legacy) == 2 && Count("SELECT count(*) FROM sqlite_master WHERE name IN ('queue_jobs','queue_sent')") == 0,
            "interrupted queue migration rolls back both tables and both legacy keys");
        Execute("DROP TRIGGER stop_upgrade");
        var vm = new Session(store);
        var first = vm.Jobs[0];
        check(Count(legacy) == 0 && vm.Jobs.Count == 2 && first.Id == old.Id && first.State == "已暂停" &&
            first.Done == 200 && first.Validator == old.Validator && first.KeysFor(91) == 7 && first.ImportWhenReady &&
            vm.Jobs[1].State == "已取消" && vm.Sent.Single().JobId == first.Id, "migration preserves order, mode, resume and staged imports");
        var plan = new PackPlan("sayobot", Path.Combine(store.Root, "maps"), true, true, false, true);
        for (int i = 0; i < 4998; i++)
        {
            var item = new Job { Map = Map(i + 10000), Pack = plan };
            item.Include([item.Map]);
            plan.Resolve(item, vm.Index);
            vm.Jobs.Add(item);
        }
        vm.SaveJobs();
        Execute("""
            CREATE TABLE writes(id TEXT);
            CREATE TRIGGER log_update AFTER UPDATE ON queue_jobs BEGIN INSERT INTO writes VALUES(new.id); END;
            CREATE TRIGGER log_insert AFTER INSERT ON queue_jobs BEGIN INSERT INTO writes VALUES(new.id); END;
            CREATE TRIGGER log_delete AFTER DELETE ON queue_jobs BEGIN INSERT INTO writes VALUES(old.id); END;
            """);
        vm.SaveJobs();
        check(Count("SELECT count(*) FROM queue_jobs") == 5000 && Count("SELECT count(*) FROM writes") == 0,
            "unchanged 5000-job queue causes no row writes");
        var times = new List<double>();
        for (int i = 1; i <= 9; i++)
        {
            vm.Jobs[i].State = "已保存";
            var timer = Stopwatch.StartNew();
            vm.SaveJobs();
            times.Add(timer.Elapsed.TotalMilliseconds);
        }
        check(Count("SELECT count(*) FROM writes") == 9 && Count("SELECT count(DISTINCT id) FROM writes") == 9,
            $"5000 jobs, nine single changes write exactly nine rows, median {times.Order().ElementAt(4):F2} ms");
        Execute("CREATE TRIGGER fail_sent BEFORE DELETE ON queue_sent BEGIN SELECT RAISE(ABORT,'stop'); END");
        vm.Sent.Clear();
        first.State = "已确认";
        try { vm.SaveJobs(); throw new Exception("commit should have failed"); }
        catch (SqliteException) { }
        check(Count("SELECT count(*) FROM writes") == 9 && Count("SELECT count(*) FROM queue_sent") == 1,
            "submission cleanup and job state roll back together");
        Execute("DROP TRIGGER fail_sent");
        vm.SaveJobs();
        var reloaded = new Session(store);
        check(Count("SELECT count(*) FROM writes") == 10 && reloaded.Sent.Count == 0 &&
            reloaded.Jobs[0].State == "已确认" && reloaded.Jobs[9].State == "已保存" &&
            reloaded.Jobs[10].State == "已暂停" && reloaded.Jobs.Last().Id == vm.Jobs.Last().Id,
            "failed dirty row is retried and original queue order survives restart");
    }

    static void History(Store store, Action<bool, string> check)
    {
        var vm = new Session(store);
        var done = new Job { Map = Map(1), State = "已确认" };
        var saved = new Job { Map = Map(2), State = "已保存", Output = Path.Combine(store.Root, "2.osz") };
        var failed = new Job { Map = Map(3), State = "失败", Output = Path.Combine(store.Root, "3.osz") };
        var paused = new Job { Map = Map(4), State = "已暂停" };
        var canceled = new Job { Map = Map(5), State = "已取消" };
        File.WriteAllText(saved.Output, "saved");
        File.WriteAllText(failed.Part, "partial");
        vm.Jobs.AddRange([done, saved, failed, paused, canceled]);
        vm.SaveJobs();
        vm.DeleteHistory([done]);
        check(vm.Jobs.SequenceEqual([saved, failed, paused, canceled]) && new Session(store).Jobs.Count == 4,
            "deleting one finished record persists without disturbing the queue order");

        using var db = store.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TRIGGER block_delete BEFORE DELETE ON queue_jobs BEGIN SELECT RAISE(ABORT,'stop'); END";
        cmd.ExecuteNonQuery();
        string error = "";
        vm.Alert += message => error = message;
        vm.DeleteHistory(vm.Jobs);
        check(error != "" && vm.Jobs.Count(j => j.InHistory) == 3 && new Session(store).Jobs.Count(j => j.InHistory) == 3,
            "a failed history clear leaves both the view and the database intact");
        cmd.CommandText = "DROP TRIGGER block_delete";
        cmd.ExecuteNonQuery();

        var snapshot = vm.Jobs.ToList();
        var recent = new Job { Map = Map(6), State = "已跳过" };
        vm.Jobs.Add(recent);
        vm.DeleteHistory(snapshot);
        var restored = new Session(store);
        check(restored.Jobs.Where(j => j.InHistory).Single().Id == recent.Id &&
            restored.Jobs.Select(j => j.Id).SequenceEqual([saved.Id, failed.Id, paused.Id, recent.Id]) &&
            File.ReadAllText(saved.Output) == "saved" && File.ReadAllText(failed.Part) == "partial",
            "clearing a history snapshot keeps new results, queued jobs and their files across restart");
        var retry = restored.Jobs.Single(j => j.Id == failed.Id);
        restored.Resume(retry);
        restored.Pause(retry, true);
        check(retry.InHistory && retry.State == "已取消", "retrying a removed failure records its new outcome");
    }

    // Hold each request independently so overlap is proven without relying on network speed.
    sealed class Mirror : HttpMessageHandler
    {
        public readonly ConcurrentDictionary<int, TaskCompletionSource> Running = [];
        public readonly ConcurrentDictionary<int, int> Calls = [];
        public int Peak;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            int set = int.Parse(request.RequestUri!.Segments.Last());
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Running.TryAdd(set, ready)) throw new Exception("duplicate request");
            Calls.AddOrUpdate(set, 1, (_, n) => n + 1);
            lock (Running) Peak = Math.Max(Peak, Running.Count);
            try
            {
                await ready.Task.WaitAsync(ct);
                using var bytes = new MemoryStream();
                using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
                {
                    using var w = new StreamWriter(zip.CreateEntry("map.osu").Open());
                    w.WriteLine($"osu file format v14\n[General]\nMode:3\n[Metadata]\nTitle:Test\nBeatmapID:{set * 10}\nBeatmapSetID:{set}\n[Difficulty]\nCircleSize:4\n[HitObjects]");
                    for (int i = 0; i < 30; i++) w.WriteLine($"64,192,{1000 + i * 150},1,0,0:0:0:0:");
                }
                return new() { Content = new ByteArrayContent(bytes.ToArray()) };
            }
            finally { Running.TryRemove(set, out _); }
        }
    }

    static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(15, timeout.Token);
    }

    public static async Task Run(Store parent, Action<bool, string> check)
    {
        Storage(new Store(Path.Combine(parent.Root, "migration")), check);
        History(new Store(Path.Combine(parent.Root, "history")), check);
        check(new Settings().ConcurrentDownloads == 3 && new Settings { ConcurrentDownloads = -1 }.ConcurrentDownloads == 1 &&
            new Settings { ConcurrentDownloads = 100 }.ConcurrentDownloads == 6, "default and bounds of parallel downloads");
        var store = new Store(Path.Combine(parent.Root, "concurrent"));
        var mirror = new Mirror();
        using var http = new HttpClient(mirror);
        var launches = new ConcurrentQueue<int>();
        var game = Path.Combine(store.Root, "client", "osu!.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(game)!);
        File.WriteAllText(game, "Inert path for injected launcher");
        var vm = new Session(store, p => launches.Enqueue(p.ArgumentList.Count))
        {
            Config = new Settings { Game = game, DataFolder = Path.Combine(store.Root, "data") },
            PackDownloads = new PackClient(http, TimeSpan.Zero)
        };
        var plan = new PackPlan("sayobot", Path.Combine(store.Root, "maps"), true, false, false, true);
        vm.Enqueue(Enumerable.Range(1, 6).Select(Map), plan);
        await Until(() => mirror.Running.Count == 3);
        check(mirror.Running.Keys.Order().SequenceEqual([1,2,3]) && vm.Jobs.Count(j => j.State == "排队中") == 3,
            "three distinct packages in flight before any response");
        mirror.Running[2].SetResult();
        await Until(() => mirror.Running.ContainsKey(4));
        check(vm.Jobs[1].State == "待导入" && launches.IsEmpty && mirror.Running.Keys.Order().SequenceEqual([1,3,4]),
            "out-of-order completion refills one slot without early import");
        vm.Pause(vm.Jobs[0]);
        await Until(() => mirror.Running.ContainsKey(5));
        vm.Pause(vm.Jobs[2], cancel: true);
        await Until(() => mirror.Running.ContainsKey(6));
        check(vm.Jobs[0].State == "已暂停" && vm.Jobs[2].State == "已取消" && mirror.Running.Keys.Order().SequenceEqual([4,5,6]),
            "pause and cancellation target only their own workers");
        mirror.Running[5].SetResult();
        mirror.Running[6].SetResult();
        await Until(() => vm.Jobs.Count(j => j.State == "待导入") == 3);
        check(launches.IsEmpty && vm.Jobs[3].State == "获取中", "deferred import waits for last active transfer even when no tasks are queued");
        mirror.Running[4].SetResult();
        await Until(() => !vm.Importing && vm.Sent.Count == 4);
        check(launches.SequenceEqual([4]) && mirror.Peak == 3 && !Directory.EnumerateFiles(plan.Folder, "*.part").Any(),
            "deferred import excludes paused and cancelled jobs and cleans temporary files");
        vm.Resume(vm.Jobs[0]);
        await Until(() => mirror.Running.ContainsKey(1));
        mirror.Running[1].SetResult();
        await Until(() => !vm.Importing && vm.Sent.Count == 5);
        check(launches.SequenceEqual([4,1]) && mirror.Calls[1] == 2 && mirror.Calls[3] == 1, "resume restarts just the selected package");

        vm.Config.ConcurrentDownloads = 1;
        vm.Enqueue(Enumerable.Range(10, 4).Select(Map), plan with { Import = false });
        await Until(() => mirror.Running.ContainsKey(10));
        check(vm.Jobs.Count(j => j.State == "排队中") == 3, "one-slot setting keeps serial mode");
        vm.Config.ConcurrentDownloads = 3;
        vm.NotifyDownloadLimitChanged();
        await Until(() => mirror.Running.Count == 3);
        vm.PauseAll();
        await Until(() => mirror.Running.IsEmpty && !Directory.EnumerateFiles(plan.Folder, "*.part").Any());
        check(vm.Jobs.Skip(6).All(j => j.State == "已暂停") && new Session(store).Jobs.Skip(6).All(j => j.State == "已暂停"),
            "raising the limit fills open slots and pause-all persists every worker");
        vm.ResumeAll();
        await Until(() => mirror.Running.Count == 3);
        vm.Config.ConcurrentDownloads = 1;
        mirror.Running[10].SetResult();
        mirror.Running[11].SetResult();
        await Until(() => vm.Jobs[6].State == "已保存" && vm.Jobs[7].State == "已保存");
        check(mirror.Running.Keys.SequenceEqual([12]) && vm.Jobs[9].State == "排队中", "lowering the limit drains active jobs without cancelling them");
        mirror.Running[12].SetResult();
        await Until(() => mirror.Running.ContainsKey(13));
        mirror.Running[13].SetResult();
        await Until(() => vm.Jobs[9].State == "已保存");
        vm.StopTransfers();

        var throttle = new DownloadThrottle(TimeSpan.FromMilliseconds(80));
        await throttle.TryStart(default);
        var followers = Enumerable.Range(1, 3).Select(_ => throttle.TryStart(default)).ToArray();
        throttle.Defer(TimeSpan.FromMinutes(1));
        var until = throttle.RetryAt;
        throttle.Defer(TimeSpan.FromSeconds(2));
        check(!(await Task.WhenAll(followers)).Any(x => x) && throttle.RetryAt == until,
            "concurrent waiters honor a new rate limit and a shorter cooldown cannot erase it");

        var restartStore = new Store(Path.Combine(parent.Root, "restart-workers"));
        var restart = new Session(restartStore)
        {
            Config = new Settings { DataFolder = vm.Config.DataFolder },
            PackDownloads = new PackClient(http, TimeSpan.Zero),
            Scanning = true
        };
        restart.Enqueue(Enumerable.Range(20, 5).Select(Map), plan with { Import = false });
        restart.Scanning = false;
        var drain = restart.Pump();
        await Until(() => mirror.Running.Count == 3);
        restart.Pause(restart.Jobs[0]);
        restart.Resume(restart.Jobs[0]);
        await Until(() => mirror.Calls.GetValueOrDefault(20) == 2 ||
            mirror.Running.Count == 3 && mirror.Running.ContainsKey(23));
        if (mirror.Running.TryGetValue(23, out var later)) later.SetResult();
        await Until(() => mirror.Calls.GetValueOrDefault(20) == 2);
        check(mirror.Running.Count == 3 && mirror.Running.ContainsKey(20) && mirror.Peak == 3,
            "rapid pause and resume never overlaps two attempts for the same set");
        restart.StopTransfers();
        await drain.WaitAsync(TimeSpan.FromSeconds(4));
        restart.SaveJobs();
        var recovered = new Session(restartStore);
        check(mirror.Running.IsEmpty && recovered.Jobs.Count == 5 && recovered.Jobs[0].State == "已暂停" &&
            recovered.Jobs.All(j => j.State is "已暂停" or "已保存") && !Directory.EnumerateFiles(plan.Folder, "*.part").Any(),
            "shutdown cancels all transfers and reopening restores interrupted packages as paused");
    }
}
