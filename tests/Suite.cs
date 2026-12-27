using Mania;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Diagnostics;

static class Suite
{
    public static async Task Run(Store store, Action<bool, string> check)
    {
        string root = store.Root;
        var s = new Settings
        {
            DataFolder = Path.Combine(root, "game data"),
            Library = Path.Combine(root, "source"),
            Destination = Path.Combine(root, "destination"),
            Game = Path.Combine(root, "client", "osu!.exe"),
            Covers = false
        };
        Directory.CreateDirectory(s.Library);
        Directory.CreateDirectory(s.DataFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(s.Game)!);
        File.WriteAllText(s.Game, "Inert path for an injected process launcher");
        s.SetToken("private-test");
        store.Save("settings", s);
        check(store.LoadSettings().Token() == "private-test" && !s.Secret.Contains("private-test"), "Windows protected settings");
        byte[] Data(int id, int setId, string type, int keys = 7)
        {
            var text = new StringBuilder($"osu file format v14\n[General]\nMode:3\n[Metadata]\nTitle:Unit Fixture\nArtist:Tester\nVersion:{type}\nCreator:Unit\nBeatmapID:{id}\nBeatmapSetID:{setId}\n[Difficulty]\nCircleSize:{keys}\nOverallDifficulty:8\n[TimingPoints]\n0,333.33333,4,2,1,80,1,0\n[HitObjects]\n");
            for (int i = 0; i < 100; i++)
            {
                bool ln = type == "Hold";
                int t = 1000 + i * (type == "Vibro" ? 60 : 120);
                var cols = type switch
                {
                    "Jack" or "Vibro" => new[] { 1 },
                    "Chord" => new[] { i % 3, i % 3 + 3 },
                    _ => new[] { i % keys }
                };
                foreach (int c in cols)
                    text.AppendLine($"{(c * 512 + 256) / keys},192,{t},{(ln ? 128 : 1)},0,{(ln ? t + 430 : 0)}:0:0:0:");
            }
            return Encoding.UTF8.GetBytes(text.ToString());
        }
        Chart Get(string kind) => Analyzer.Parse(Data(1, 101, kind), "", false, false)!;
        var single = Get("Stream");
        var jack = Get("Jack");
        var chord = Get("Chord");
        var hold = Get("Hold");
        check(single.Main == "Stream" && single.Analysis!.Peak == 9 && single.Ln == 0, "stream / rolling NPS / rice");
        check(jack.Tags.Contains("Jack") && jack.Analysis!.Repeat > 95, "same column jack");
        check(chord.Main == "Chordstream" && chord.Analysis!.Chords == 100, "rotating chords");
        check(hold.Tags.Contains("LN") && hold.Ln == 100 && hold.Analysis!.Overlap > 90, "overlapping holds");
        check(Get("Vibro").Tags.Contains("Vibro"), "fast repeat");
        check(Analyzer.Parse(Data(6, 102, "Stream", 4), "", true, false)!.Keys == 4, "4K columns");
        check(Analyzer.Parse([0, 1, 2], "", false, false) == null, "ignore malformed input");
        var f = new Filter { Include = ["Chordstream"], Exclude = ["LN", "SV"], Role = "主键型", Stars = new(5, 6.5), Bpm = new(160, 220) };
        var sample = chord with
        {
            Stars = 5.5
        };
        check(f.Match(sample) && !f.Match(sample with
        {
            Tags = ["Chordstream", "SV"]
        }), "7K primary + range + exclusion");
        check(!(f with
        {
            Role = "次要键型"
        }).Match(sample), "secondary separation");
        var and = f with
        {
            Include = ["Chordstream", "Speed"],
            Role = "不限",
            RequireAll = true
        };
        check(!and.Match(sample) && (and with
        {
            RequireAll = false
        }).Match(sample), "AND / OR");
        check(!new Filter { Ln = new(0, 5) }.Match(sample with
        {
            Ln = null
        }) && !new Filter { Exclude = ["SV"] }.Match(sample with
        {
            Tags = []
        }), "unknown fields stay unknown");
        check(new Filter { From = "2020-01-01", Until = "2020-01-01", Query = "fixture chord", Status = ["Ranked"], Strength = new(90) }.Match(sample with
        {
            Status = "Ranked",
            Date = "2020-01-01"
        }), "date inclusive / keyword / status / percentage");
        check(!Preset.Defaults()[3].Filter.Match(sample with
        {
            Ln = 5
        }) && !Preset.Defaults()[4].Filter.Match(sample with
        {
            Ln = 50
        }), "strict LN presets");
        var tr = TrackerCatalog.Parse("""
          {"total":54,"page":1,"pageSize":48,"sets":[{"beatmapsetId":101,"beatmaps":[{"beatmapId":1,"patterns":["lnrelease","ln"],"keyCount":7,"primaryPattern":"ln","dan":{"value":9.6,"label":"test"},"patternStrengths":{"ln":0.77},"lnShare":0.62}]}]}
          """u8.ToArray());
        check(tr.More && tr.Maps.Single().Strength["LN"] == 77 && tr.Maps[0].Tags.Contains("Release") && tr.Maps[0].Ln == 62 && tr.Maps[0].Dan == 9.6, "tracker response contract (fixture)");
        string MakePackage(int setId)
        {
            var path = Path.Combine(s.Library, "map " + setId + ".osz");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (int i in new[] { 1, 2 })
            {
                using var st = zip.CreateEntry(i + ".osu", CompressionLevel.NoCompression).Open();
                st.Write(Data(setId * 10 + i, setId, i == 1 ? "Chord" : "Jack"));
            }
            return path;
        }
        var path = MakePackage(100);
        var second = MakePackage(101);
        var idx = LibraryIndex.Scan(s, store, _ => { }, default);
        check(idx.Maps.Count == 4 && idx.Maps.All(c => c.Available && !idx.Has(c)), "authorized package indexing independent of ownership");
        var first = idx.Maps.First(c => c.Set == 100);
        var waiting = new Job { Map = first };
        Transfer.Resolve(waiting, new(), s);
        check(waiting.State == "待获取", "no file source");
        Transfer.Resolve(waiting, idx, s);
        check(waiting.State == "排队中", "match by set");
        var bytes = File.ReadAllBytes(path);
        Directory.CreateDirectory(s.Destination);
        File.WriteAllBytes(waiting.Part, bytes[..200]);
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            try
            {
                await Transfer.Copy(waiting, s, cancel.Token);
                throw new Exception("unexpected copy");
            }
            catch (OperationCanceledException) { }
            check(new FileInfo(waiting.Part).Length == 200, "cancel preserves resumable prefix");
        }
        await Transfer.Copy(waiting, s, default);
        check(File.ReadAllBytes(waiting.Output).SequenceEqual(bytes) && File.Exists(path), "resume and checksum / original preserved");
        try
        {
            await Transfer.Copy(waiting, s, default);
            throw new Exception("overwrote file");
        }
        catch (IOException) { check(true, "never overwrite"); }
        var detected = LibraryIndex.Scan(s, store, _ => { }, default);
        check(detected.Has(first) && detected.Has(first with
        {
            Id = 9001
        }), "owned set excludes sibling difficulties");
        var j2 = new Job { Map = idx.Maps.First(c => c.Set == 101) };
        Transfer.Resolve(j2, idx, s);
        File.WriteAllBytes(j2.Part, Enumerable.Repeat((byte)255, 112).ToArray());
        await Transfer.Copy(j2, s, default);
        check(File.ReadAllBytes(j2.Output).SequenceEqual(File.ReadAllBytes(second)), "changed prefix recovered");
        var bad = Path.Combine(root, "bad.osz");
        bytes[50] ^= 1;
        File.WriteAllBytes(bad, bytes);
        try
        {
            Archive.Read(bad, false, true, default);
            throw new Exception("corrupt accepted");
        }
        catch (InvalidDataException) { check(true, "CRC failure"); }
        try
        {
            Transfer.Validate(s with
            {
                Destination = Path.Combine(s.DataFolder, "files")
            });
            throw new Exception("game destination accepted");
        }
        catch (IOException) { check(true, "game storage write guard"); }
        var transferSession = new Session(store) { Index = idx, Scanning = true, Results = idx.Maps };
        transferSession.Select(0, false, false);
        transferSession.Select(2, true, false);
        check(transferSession.Selected.Count == 3, "shift select");
        transferSession.Select(1, false, true);
        check(transferSession.Selected.Count == 2, "ctrl toggle");
        transferSession.Pick(10, true);
        check(transferSession.Selected.Count == 2, "random distinct sets");
        transferSession.Enqueue(idx.Maps);
        check(transferSession.Jobs.Count == 2 && transferSession.Jobs.All(j => j.Requested.Length == 2), "coalesce difficulties");
        transferSession.Pause(transferSession.Jobs[0]);
        transferSession.Pause(transferSession.Jobs[1], true);
        check(new Session(store).Jobs.Select(j => j.State).SequenceEqual(new[] { "已暂停", "已取消" }), "queue persistence");
        ProcessStartInfo? info = null;
        var sent = Lazer.Send(s, root, [(path, null), (second, null)], x => info = x);
        check(info!.ArgumentList.Count == 2 && sent.Count == 2 && sent.All(a => File.Exists(a.File)), "lazer arguments with injectable launch (no game writes)");
        var sub = sent[0];
        check(!Lazer.Confirm(root, s.DataFolder, sub) && File.Exists(sub.File), "no early clean");
        foreach (var hash in sub.Hashes)
        {
            string dir = Path.Combine(s.DataFolder, "files", hash[..1], hash[..2]);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, hash), []);
        }
        check(Lazer.Confirm(root, s.DataFolder, sub) && !File.Exists(sub.File) && File.Exists(path) && File.Exists(waiting.Output), "only confirmed staging copy removed in simulated game directory");
        var stable = new Session(store);
        stable.Index = detected;
        stable.Jobs.Clear();
        stable.Enqueue([first]);
        check(stable.Jobs.Single().State == "已跳过", "skip existing in actual queue");
        // Fully exercise the queue with isolated data and a process capture.
        var fresh = MakePackage(102);
        var local = Data(1041, 104, "Stream");
        string localHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(local));
        string gameFiles = Path.Combine(s.DataFolder, "files", localHash[..1], localHash[..2]);
        Directory.CreateDirectory(gameFiles);
        File.WriteAllBytes(Path.Combine(gameFiles, localHash), local);
        var existingPack = MakePackage(104);
        var captured = new List<ProcessStartInfo>();
        var flow = new Session(store, captured.Add) { Config = s with { AutoImport = true } };
        flow.Jobs.Clear();
        flow.Index = LibraryIndex.Scan(flow.Config, store, _ => { }, default);
        check(flow.Index.InLazer(flow.Index.Maps.First(c => c.Set == 104)) && !flow.Index.InLazer(first), "installed separate from saved");
        await flow.Import([(existingPack, null)]);
        check(captured.Count == 0 && File.Exists(existingPack), "already installed skips manual import");
        // Sent is populated before SaveJobs. Wait for the completion notification
        // so reopening the database below cannot race the two persistence writes.
        var imported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        flow.Changed += () => { if (!flow.Importing && flow.Sent.Count > 0) imported.TrySetResult(); };
        flow.Enqueue(flow.Index.Maps.Where(c => c.Set == 102));
        await imported.Task.WaitAsync(TimeSpan.FromSeconds(8));
        check(flow.Jobs.Count == 1 && flow.Jobs.Single().State == "已发送" && captured.Single().ArgumentList.Count == 1, "automatic queue through staged dispatch");
        check(flow.Index.Has(flow.Jobs.Single().Map) && File.Exists(fresh) && File.Exists(flow.Jobs.Single().Output), "immediate dedup and preservation");
        var newSession = new Session(store);
        check(newSession.Jobs.Single().State == "已发送" && newSession.Sent.Count == 1, "outstanding imports persist");
        check(flow.Index.Maps.SelectMany(c => c.Strength.Values).All(v => v >= 0 && v <= 100), "coverage bounded");
        var retry = new Job { Map = single with { Set = 22 }, State = "排队中", Source = Path.Combine(s.Library, "missing.osz"), Output = Path.Combine(s.Destination, "missing.osz") };
        stable.Jobs.Add(retry);
        await stable.Pump();
        check(retry.Retries == 2 && retry.State == "失败", "2 timed retries");
        await FourKeyTests.Run(store,check,Data);
        await BulkImportTests.Run(store,check,Data);
        await NetworkTests.Run(store,check,Data);
        await SayoTests.Run(store,check,Data);
        await ChartSourceTests.Run(store,check,Data);
        await PackTests.Run(store,check,Data);
    }
}
