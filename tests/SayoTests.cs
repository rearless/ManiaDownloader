using Mania;
using System.IO;
using System.IO.Compression;
using System.Text;

static class SayoTests
{
    static async Task Until(Func<bool> ready)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!ready()) await Task.Delay(40, stop.Token);
        await Task.Delay(60);
    }

    public static async Task Run(Store parent, Action<bool, string> check, Func<int, int, string, int, byte[]> fixture)
    {
        var store = new Store(Path.Combine(parent.Root, "sayo-tests"));
        var s = new Settings { Destination = Path.Combine(store.Root, "saved"), DataFolder = Path.Combine(store.Root, "data"),
            Game = Path.Combine(parent.Root, "client", "osu!.exe"), AutoImport = false };
        Directory.CreateDirectory(Path.Combine(s.DataFolder, "files"));
        string folder = Path.Combine(SayoCharts.Root(s), "123");
        string music = Path.Combine(store.Root, "supplied");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(music);
        void Add(int id, string name = "song.wav", int set = 123)
        {
            string data = Encoding.UTF8.GetString(fixture(id, set, "Jack", 7))
                .Replace("Mode:3", $"Mode:3\nAudioFilename: {name}");
            File.WriteAllText(Path.Combine(folder, id + ".osu"), data);
        }
        Add(801); Add(802);
        var job = new Job { Map = new Chart { Id = 801, Set = 123, Keys = 7 }, Requested = [801, 802], ImportWhenReady = true };
        store.Save("settings", s);
        store.Save("jobs", new List<Job> { job });
        int launches = 0;
        var session = new Session(store, p => launches += p.ArgumentList.Count);
        await session.Scan();
        job = session.Jobs.Single();
        check(!session.Index.Has(job.Map) && job.State == "待获取" && !job.Sayo, "chart cache excluded from ownership and old queue opt-in");
        await session.ConfigureSayo(true, "");
        await Until(() => job.WaitingAudio);
        check(job.SheetCount == 2 && job.Label == "待音频" && !session.Index.Has(job.Map) &&
            launches == 0 && !File.Exists(job.Output), "two cached charts, pending audio, no submission");
        check(store.LoadSettings().SayoEnabled && QueueStore.ReadJobs(store).Single().WaitingAudio,
            "SayoBot opt-in and waiting status persisted");
        check(session.PreviewSingleCharts("").Count == 0 && session.PreviewSingleCharts(music).Count == 1 && job.WaitingAudio,
            "waiting for audio is not counted again unless a music folder is provided");
        var enabled = session.Config with { SayoMusic = music };
        Transfer.Resolve(job, session.Index, enabled);
        async Task Reject(string label)
        {
            try { await SayoCharts.Download(job, enabled, default); throw new Exception(label); }
            catch (InvalidDataException) { check(label.StartsWith("existing") ? File.Exists(job.Output) : !File.Exists(job.Output), label); }
        }
        Add(802, "..\\escape.wav");
        await Reject("reject unsafe audio reference");
        Add(802, set: 124);
        await Reject("reject mismatched cached set");
        Add(802);
        try { await SayoCharts.Download(job, enabled, new CancellationToken(true)); throw new Exception("ignored cancel"); }
        catch (OperationCanceledException) { check(!File.Exists(job.Output), "cancel before reading chart cache"); }
        byte[] pcm = new byte[2044]; // Non-musical, isolated PCM test fixture. Never launched in the game.
        using (var w = new BinaryWriter(new MemoryStream(pcm)))
        {
            w.Write("RIFF"u8); w.Write(pcm.Length-8); w.Write("WAVEfmt "u8);
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(8000); w.Write(16000);
            w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(pcm.Length-44);
        }
        File.WriteAllBytes(Path.Combine(music, "song.wav"), pcm);
        check(!await SayoCharts.Download(job, enabled, default), "no ambiguous audio lookup in library root");
        File.WriteAllBytes(Path.Combine(music, "123.wav"), pcm);
        job.State = "待获取";
        await session.ConfigureSayo(true, music);
        await Until(() => job.State is "已发送" or "失败");
        check(launches == 1 && job.State == "已发送" && session.Index.Has(job.Map) &&
            session.Sent.Single().Original?.Path == job.Output, "only the generated archive is tracked for cleanup, not the supplied audio");
        using (var zip = ZipFile.OpenRead(job.Output))
        {
            using var wav = zip.GetEntry("song.wav")!.Open();
            using var actual = new MemoryStream();
            wav.CopyTo(actual);
            check(zip.Entries.Count == 3 && actual.ToArray().SequenceEqual(pcm) &&
                Archive.Read(job.Output, false, true, default).Count == 2, "two difficulties and one unmodified supplied file in .osz");
        }
        await Reject("existing .osz protected");
        // A full set with a "virtual" track must wait for an externally supplied
        // archive, even if the other difficulties do have a matching main track.
        void Cache(int id, int set, string name)
        {
            var dir = Path.Combine(SayoCharts.Root(enabled), set.ToString());
            Directory.CreateDirectory(dir);
            var data = Encoding.UTF8.GetString(fixture(id, set, "Stream", 7))
                .Replace("Mode:3", $"Mode:3\nAudioFilename: {name}");
            File.WriteAllText(Path.Combine(dir, id + ".osu"), data);
        }
        Cache(803, 124, "virtual");
        Cache(804, 124, "song.wav");
        Cache(805, 125, "song.wav");
        var special = new Job { Map = new Chart { Set = 124, Id = 803, Keys = 7 }, Requested = [803,804] };
        var monitor = new Job { Map = new Chart { Set = 125, Id = 805, Keys = 7 }, Requested = [805], ImportWhenReady = true };
        session.Jobs.AddRange([special, monitor]);
        await session.Scan();
        await Until(() => special.WaitingPack && monitor.WaitingAudio);
        check(special.SheetCount == 2 && special.Label == "待完整包" && !File.Exists(special.Output),
            "keep all virtual track charts pending a complete package");
        check(session.Index.Maps.Any(c => c.Id == 805 && c.Source.Contains("已下载谱面") && c.Analysis?.Count == 100)
            && !session.Index.Has(monitor.Map) && session.Index.Package(monitor.Map) == null,
            "standalone chart has local analysis but no ownership or package");
        var songs = Path.Combine(music, "125 Example Song");
        Directory.CreateDirectory(songs);
        File.WriteAllBytes(Path.Combine(songs, "song.wav"), pcm);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
        {
            while (monitor.State != "已发送")
            {
                await Task.Delay(180, timeout.Token);
                await session.CheckArrivals();
            }
        }
        await Task.Delay(100);
        check(launches == 2 && File.Exists(monitor.Output) && special.WaitingPack,
            "Songs folder notification resolves and auto-submits only the matching set");
        Cache(806, 126, "song.wav");
        var ambiguous = new Job { Map = new Chart { Set = 126, Id = 806, Keys = 7 }, Requested = [806] };
        Transfer.Resolve(ambiguous, new(), enabled);
        foreach (string dir in new[] { "126 one", "126 two" })
        {
            string path = Directory.CreateDirectory(Path.Combine(music, dir)).FullName;
            File.WriteAllBytes(Path.Combine(path, "song.wav"), pcm);
        }
        check(!await SayoCharts.Download(ambiguous, enabled, default) && !File.Exists(ambiguous.Output),
            "two matching Songs directories never bind an arbitrary audio file");
        await session.ConfigureSayo(false, "");
        check(!store.LoadSettings().SayoEnabled && File.Exists(job.Output), "disable without deleting staged output");
        check(SayoCharts.ChartAddress(new Uri("https://tc1.sayobot.cn:25225/files/a%20b.osu"), "a b.osu") &&
            new[] { "https://sayobot.cn.invalid/a.osu", "https://x.sayobot.cn/a.osz", "http://tc1.sayobot.cn/a.osu",
                "https://tc1.sayobot.cn/a.osu?x=1", "https://x.sayobot.cn:8080/a.osu", "https://x.sayobot.cn/b.osu" }
            .All(u => !SayoCharts.ChartAddress(new Uri(u), "a.osu")), "SayoBot redirects restricted to expected HTTPS chart name");
    }
}
