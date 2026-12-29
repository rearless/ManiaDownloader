using Mania;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

static class PackTests
{
    sealed class Server : HttpMessageHandler
    {
        public List<Uri> Calls = [];
        public required Func<Uri, HttpResponseMessage> Reply;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get || request.Headers.Authorization != null || request.Headers.Contains("Cookie"))
                throw new Exception("unexpected credentials or method");
            lock (Calls) Calls.Add(request.RequestUri!);
            return Task.FromResult(Reply(request.RequestUri!));
        }
    }
    public static async Task Run(Store parent, Action<bool, string> check, Func<int, int, string, int, byte[]> chart)
    {
        byte[] Pack(int set, params int[] ids)
        {
            using var data = new MemoryStream();
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
                foreach (var id in ids)
                {
                    using var entry = zip.CreateEntry(id + ".osu").Open();
                    entry.Write(chart(id, set, "Stream", 7));
                }
            return data.ToArray();
        }
        var store = new Store(Path.Combine(parent.Root, "pack-tests"));
        var settings = new Settings { Destination = Path.Combine(store.Root, "default"), AutoImport = true,
            Game = Path.Combine(parent.Root, "client", "osu!.exe"), DataFolder = Path.Combine(store.Root, "lazer") };
        var map = new Chart { Set = 71, Id = 701, Keys = 7 };
        var second = map with { Id = 702 };
        PackPlan Plan(string folder, string id = "sayobot") => new(id, Path.Combine(store.Root, folder), false, false, false);
        Job Target(PackPlan plan)
        {
            var job = new Job { Map = map, Pack = plan };
            job.Include([map, second]);
            Transfer.Resolve(job, new(), settings);
            return job;
        }
        var archive = Pack(71, 701, 702);
        var selectionStore = new Store(Path.Combine(store.Root, "selection"));
        var good = Path.Combine(selectionStore.Root, "matching.osz");
        var changed = Path.Combine(selectionStore.Root, "changed.osz");
        File.WriteAllBytes(good, archive);
        File.WriteAllBytes(changed, Pack(73, 703));
        var selectionCalls = new List<int>();
        var selection = new Session(selectionStore, p => selectionCalls.Add(p.ArgumentList.Count)) { Config = settings };
        string summary = "";
        selection.Alert += text => summary = text;
        await selection.ImportFiles([
            new(changed, Selection: [map with { Set = 72, Id = 703 }]),
            new(good, Selection: [map, second])
        ], 2);
        check(selectionCalls.SequenceEqual([1]) && selection.Sent.Single() is { JobId: null, Original: null } sent &&
            Archive.Read(sent.File, false, true, default).All(c => c.Set == 71) && File.Exists(good) && File.Exists(changed) &&
            summary.Contains("已发送 1 组，跳过 1 组") && summary.Contains("changed.osz"),
            "a wrong set with the expected difficulty ID is skipped without blocking valid selections or claiming either original");
        selection.StopTransfers();
        HttpResponseMessage Bytes(byte[] data) => new() { Content = new ByteArrayContent(data) };
        var server = new Server { Reply = _ => Bytes(archive) };
        using var http = new HttpClient(server);
        var client = new PackClient(http, TimeSpan.Zero);
        var expected = new Dictionary<string, string>
        {
            ["sayobot"] = "https://dl.sayobot.cn/beatmaps/download/novideo/71",
            ["osudirect"] = "https://osu.direct/api/d/71?noVideo=true",
            ["nekoha"] = "https://mirror.nekoha.moe/api/download/71?noVideo=1",
            ["catboy"] = "https://catboy.best/d/71?novideo=true",
            ["nerinyan"] = "https://api.nerinyan.moe/d/71?noVideo=true",
            ["hinai"] = "https://mirror.hinamizawa.ai/api/v1/hinai/d/71?novideo=true"
        };
        foreach (var (id, url) in expected)
        {
            var job = Target(Plan(id, id));
            await client.Download(job, settings, default);
            check(server.Calls.Last().AbsoluteUri == url && job.Done == archive.Length && job.Total == job.Done &&
                File.ReadAllBytes(job.Output).SequenceEqual(archive) && job.Message.Contains(PackPlan.Names[id]) &&
                PackClient.Address(id, 71, true).AbsoluteUri == url.Split('?')[0].Replace("novideo", "full"),
                "synthetic archive, video parameters and progress for " + id);
        }
        check(server.Calls.Count == 6 && PackPlan.Names.Count == 7 &&
            !(Plan("x", "browser") with { Fallback = true }).Sources().Any() &&
            (Plan("x", "nekoha") with { Fallback = true }).Sources().SequenceEqual(["nekoha","sayobot","osudirect","catboy","nerinyan"]),
            "all seven choices, Hinai and browser only when selected");
        server.Calls.Clear();
        var reused = Target(Plan("sayobot"));
        await client.Download(reused, settings, default);
        check(server.Calls.Count == 0 && reused.Message.Contains("复用") && reused.Download == null,
            "valid existing file reused without a network call or cleanup rights");
        File.WriteAllText(reused.Output, "do not replace");
        try { await client.Download(reused, settings, default); throw new Exception("overwritten"); }
        catch (InvalidDataException) { check(File.ReadAllText(reused.Output) == "do not replace", "invalid existing file never overwritten"); }

        var fallback = Target(Plan("fallback") with { Fallback = true });
        server.Reply = u => u.Host switch
        {
            "dl.sayobot.cn" => Bytes(Pack(71, 701)),
            "osu.direct" => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://osu.direct.invalid/fake") } },
            "mirror.nekoha.moe" => new(HttpStatusCode.NotFound),
            "catboy.best" => new() { Content = new StringContent(JsonSerializer.Serialize(new { data = archive.Select(b => (int)b).ToArray() }), Encoding.UTF8, "application/json") },
            _ => throw new Exception("unexpected redirect or fallback")
        };
        await client.Download(fallback, settings, default);
        check(server.Calls.Count == 4 && fallback.Message.Contains("Catboy") && File.ReadAllBytes(fallback.Output).SequenceEqual(archive) &&
            !Directory.EnumerateFiles(fallback.Pack!.Folder, "*.part").Any(), "fallback rejects missing difficulty, external redirect, 404 and decodes valid JSON");
        server.Calls.Clear();
        server.Reply = u => u.Host == "dl.sayobot.cn" ? new(HttpStatusCode.Redirect)
            { Headers = { Location = new Uri("https://tc1.sayobot.cn:25225/example") } } : Bytes(archive);
        await client.Download(Target(Plan("redirect")), settings, default);
        check(server.Calls.Count == 2 && !PackClient.Allowed("sayobot", new Uri("http://tc1.sayobot.cn/file")) &&
            !PackClient.Allowed("osudirect", new Uri("https://a@osu.direct/file")), "approved HTTPS node followed without credentials");
        server.Calls.Clear();
        var invalid = Target(Plan("bad"));
        server.Reply = _ => Bytes(Pack(72, 701, 702));
        try { await client.Download(invalid, settings, default); throw new Exception("wrong set"); }
        catch (InvalidDataException) { check(server.Calls.Count == 1 && !File.Exists(invalid.Output), "strict source does not fall back on wrong set"); }
        using var cancel = new CancellationTokenSource();
        var cancelled = Target(Plan("cancel") with { Fallback = true });
        server.Calls.Clear();
        server.Reply = _ => { cancel.Cancel(); return Bytes(archive); };
        try { await client.Download(cancelled, settings, cancel.Token); throw new Exception("unexpected success"); }
        catch (OperationCanceledException)
        {
            check(server.Calls.Count == 1 && !Directory.EnumerateFiles(cancelled.Pack!.Folder).Any(), "cancellation removes partial and prevents other mirrors");
        }

        var limited = new PackClient(http, TimeSpan.Zero);
        server.Calls.Clear();
        server.Reply = u => u.Host == "dl.sayobot.cn"
            ? new(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromMinutes(1)) } }
            : Bytes(archive);
        await limited.Download(Target(Plan("limited") with { Fallback = true }), settings, default);
        await limited.Download(Target(Plan("limited2") with { Fallback = true }), settings, default);
        check(server.Calls.Select(u => u.Host).SequenceEqual(["dl.sayobot.cn", "osu.direct", "osu.direct"]),
            "mirror Retry-After affects only the limited provider during fallback");
        using (var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100)))
        {
            var strict = Target(Plan("limited3"));
            try { await limited.Download(strict, settings, stop.Token); throw new Exception("cooldown ignored"); }
            catch (OperationCanceledException)
            {
                check(server.Calls.Count == 3 && strict.Message.Contains("等待") && !File.Exists(strict.Output),
                    "waiting for a strict mirror respects pause without consuming retries");
            }
        }

        server.Calls.Clear();
        server.Reply = _ => Bytes(archive);
        int launches = 0;
        var vm = new Session(store, _ => launches++) { Config = settings, PackDownloads = client };
        await vm.Scan();
        var pending = new Job { Map = map, State = "待获取", ImportWhenReady = true, MissingAudio = "missing.ogg", Requested = [701] };
        vm.Jobs.Add(pending);
        var selected = Plan("queue", "osudirect");
        async Task Wait(Session model, Job job, string state)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (job.State != state || model.Importing) await Task.Delay(25, deadline.Token);
            await Task.Delay(100);
        }
        vm.Enqueue([map,second], selected);
        await Wait(vm, pending, "已保存");
        var restored = new Session(store);
        check(vm.Jobs.Count == 1 && !pending.WaitingAudio && pending.Requested.Length == 2 &&
            restored.Jobs.Single().Pack == selected && restored.Config.LastPack == selected &&
            launches == 0 && vm.Sent.Count == 0 && pending.Output == Path.Combine(selected.Folder,"71.osz"),
            "update existing task, save-only overrides global auto import, source and directory persist");
        var another = new Session(new Store(Path.Combine(store.Root,"automatic")), _ => launches++)
            { Config = settings with { AutoImport = false }, PackDownloads = client };
        await another.Scan();
        another.Enqueue([map, second], Plan("auto") with { Import = true });
        await Wait(another, another.Jobs.Single(), "已发送");
        check(launches == 1 && another.Sent.Count == 1 && File.Exists(another.Jobs.Single().Output),
            "explicit import overrides global save-only with an injected launcher");
        await ImportCleanupTests.Run(another, archive, check);
        var browser = Plan("browser", "browser");
        Directory.CreateDirectory(browser.Folder);
        int count = server.Calls.Count;
        vm.Enqueue([map with { Set = 73, Id = 703 }], browser);
        var manual = vm.Jobs.Last();
        vm.PauseAll();
        var path = Path.Combine(browser.Folder, "73 name.osz");
        File.WriteAllBytes(path, Pack(73,703));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        await vm.CheckArrivals();
        check(manual.State == "已暂停" && manual.Output == "", "paused browser save-only task does not consume a new archive");
        vm.ResumeAll();
        await vm.CheckArrivals();
        check(server.Calls.Count == count && manual.State == "已保存" && manual.Output == path && launches == 1,
            "browser option accepts verified local archive only and respects save-only");
        vm.Scanning = true;
        var old = Plan("initial", "nekoha");
        var requested = map with { Set = 74, Id = 704 };
        vm.Enqueue([requested], old);
        var switched = vm.Jobs.Last();
        vm.PauseAll();
        vm.Scanning = false;
        var replacement = Plan("replacement", "hinai") with { Video = true };
        server.Reply = _ => Bytes(Pack(74,704));
        vm.Enqueue([requested], replacement);
        await Wait(vm, switched, "已保存");
        check(switched.Pack == replacement && server.Calls.Count == count + 1 &&
            server.Calls.Last().AbsoluteUri == "https://mirror.hinamizawa.ai/api/v1/hinai/d/74" &&
            switched.Output == Path.Combine(replacement.Folder, "74.osz") && !Directory.Exists(old.Folder),
            "changing a paused job switches the source, video setting and destination without duplicating the job");

        var maps = Enumerable.Range(100, 32).Select(set => map with { Set = set, Id = set * 10 }).ToArray();
        server.Reply = url =>
        {
            int set = int.Parse(url.Segments.Last());
            return Bytes(Pack(set, set == 131 ? 1 : set * 10));
        };
        foreach (bool defer in new[] { false, true })
        {
            server.Calls.Clear();
            var events = new List<(int requests, int sent)>();
            var batchStore = new Store(Path.Combine(store.Root, "batch-" + defer));
            var batch = new Session(batchStore, p => events.Add((server.Calls.Count, p.ArgumentList.Count)))
                { Config = settings with { ImportAfterDownloads = !defer }, PackDownloads = client };
            var plan = Plan(defer ? "together" : "regular") with { Import = true, ImportAfterDownloads = defer };
            batch.Enqueue(maps, plan);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (batch.Importing || batch.Sent.Count != 31 || batch.Jobs.Last().State != "失败")
                await Task.Delay(25, timeout.Token);
            await Wait(batch, batch.Jobs[30], "已发送");
            // Several requests can already be in flight when the 30th successful package is ready.
            check(defer ? events.SequenceEqual([(32, 31)]) :
                events is [(>= 30 and <= 32, 30), (32, 1)],
                defer ? "deferred batch launches once after the final download, excluding a failed verification"
                      : "regular batch still launches after 30 and sends the remainder at queue end");
            var reopened = new Session(batchStore);
            check(reopened.Config.LastPack == plan && reopened.Jobs.All(j => j.Pack == plan) &&
                reopened.Jobs.Last().State == "失败" && reopened.Sent.Count == 31,
                $"per-download timing overrides the global setting and persists (deferred={defer})");
            batch.StopTransfers();
        }

        var autoCalls = new List<int>();
        var auto = new Session(new Store(Path.Combine(store.Root, "auto-queue")), p => autoCalls.Add(p.ArgumentList.Count))
        {
            Config = settings with { Library = Plan("together").Folder, ImportAfterDownloads = true,
                Destination = Path.Combine(store.Root, "copies") }
        };
        await auto.Scan();
        void PauseAtThirty()
        {
            if (auto.Jobs.Count(j => j.State == "待导入") != 30) return;
            auto.Changed -= PauseAtThirty;
            auto.PauseAll();
        }
        auto.Changed += PauseAtThirty;
        auto.Enqueue(maps.Take(31));
        await Wait(auto, auto.Jobs.Last(), "已暂停");
        check(autoCalls.Count == 0 && auto.Jobs.All(j => j.State == "已暂停"),
            "pause all holds the 30 completed automatic imports without starting lazer");
        auto.ResumeAll();
        await Wait(auto, auto.Jobs.Last(), "已发送");
        check(autoCalls.SequenceEqual([31]) && auto.Sent.Count == 31 &&
            auto.Sent.All(s => s.Original != null && Transfer.Inside(s.Original.Path, auto.Config.Destination)),
            "automatic imports resume together and only destination copies are eligible for cleanup");
        auto.StopTransfers();

        var inboxCalls = new List<int>();
        var inbox = new Session(new Store(Path.Combine(store.Root, "inbox-queue")), p => inboxCalls.Add(p.ArgumentList.Count))
            { Config = settings };
        var together = browser with { Import = true, ImportAfterDownloads = true };
        inbox.Enqueue(maps.Take(2), together);
        inbox.Enqueue(maps.Skip(2).Take(2), together);
        foreach (var item in maps.Take(2))
        {
            var file = Path.Combine(browser.Folder, item.Set + ".osz");
            File.WriteAllBytes(file, Pack(item.Set, item.Id));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-1));
            await inbox.CheckArrivals();
            if (item == maps[0])
                check(inbox.Jobs[0].State == "待导入" && inbox.Jobs[1].State == "待获取" && inboxCalls.Count == 0,
                    "first browser arrival waits for the other selected package");
        }
        await Wait(inbox, inbox.Jobs[1], "已发送");
        check(inboxCalls.SequenceEqual([2]) && inbox.Sent.All(s => s.Original == null),
            "browser downloads import together without waiting for an unrelated batch or scheduling originals for deletion");
        var third = Path.Combine(browser.Folder, "102.osz");
        File.WriteAllBytes(third, Pack(102, 1020));
        File.SetLastWriteTimeUtc(third, DateTime.UtcNow.AddMinutes(-1));
        await inbox.CheckArrivals();
        inbox.Pause(inbox.Jobs[3]);
        await inbox.Pump();
        check(inbox.Jobs[2].State == "待导入" && inbox.Jobs[3].State == "已暂停" && inboxCalls.SequenceEqual([2]),
            "pausing the last missing browser download holds the batch");
        inbox.Pause(inbox.Jobs[3], cancel: true);
        await Wait(inbox, inbox.Jobs[2], "已发送");
        check(inboxCalls.SequenceEqual([2, 1]), "cancelling the last missing browser download releases the remaining file");
        inbox.StopTransfers();

        foreach (bool replace in new[] { false, true })
        {
            var batchStore = new Store(Path.Combine(store.Root, "resume-browser-" + replace));
            var oldFolder = Directory.CreateDirectory(Path.Combine(batchStore.Root, "first")).FullName;
            var newFolder = Directory.CreateDirectory(Path.Combine(batchStore.Root, "next")).FullName;
            var calls = new List<int>();
            Session Open() => new(batchStore, p => calls.Add(p.ArgumentList.Count));
            var session = Open();
            session.Config = settings;
            session.Enqueue(maps.Take(2), together with { Folder = oldFolder });
            string Arrive(string folder, int set)
            {
                var file = Path.Combine(folder, set + ".osz");
                File.WriteAllBytes(file, Pack(set, set * 10));
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-1));
                return file;
            }
            string first = Arrive(oldFolder, 100);
            await session.CheckArrivals();
            check(session.Jobs[0].ImportFile == first && calls.Count == 0, "browser file is verified before pause");
            session.PauseAll();
            session.ChooseInbox(newFolder);
            session.StopTransfers();
            session = Open();
            if (replace) File.WriteAllBytes(first, Pack(100, 999));
            string last = Arrive(newFolder, 101);
            session.ResumeAll();
            await session.CheckArrivals();
            if (replace)
            {
                check(session.Jobs[0].State == "待获取" && session.Jobs[1].State == "待导入" && calls.Count == 0,
                    "a replaced browser archive cannot release a deferred batch");
                Arrive(newFolder, 100);
                await session.CheckArrivals();
            }
            await Wait(session, session.Jobs[0], "已发送");
            check(calls.SequenceEqual([2]) && session.Sent.All(s => s.Original == null) &&
                session.Jobs[0].Output == (replace ? Path.Combine(newFolder, "100.osz") : first) &&
                session.Jobs[1].Output == last && File.Exists(first) && File.Exists(last),
                $"resumed browser batch spans inbox changes and preserves originals (replacement={replace})");
            session.StopTransfers();
        }
        vm.StopTransfers();
        another.StopTransfers();
    }
}
