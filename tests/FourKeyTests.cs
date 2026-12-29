using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Mania;

internal static class FourKeyTests
{
    internal static async Task Run(Store parent, Action<bool,string> check, Func<int,int,string,int,byte[]> data)
    {
        var store = new Store(Path.Combine(parent.Root, "four"));
        var settings = new Settings
        {
            Game = Path.Combine(parent.Root, "client", "osu!.exe"),
            DataFolder = Path.Combine(store.Root,"lazer"),
            Library = Path.Combine(store.Root,"source"),
            Destination = Path.Combine(store.Root,"out"), Covers = false
        };
        Directory.CreateDirectory(settings.Library);
        store.Save("settings",settings);
        var before = new List<Preset> { new("7K 个人筛选", new Filter { Query="custom" }),
            new("4K 多押纵连", new Filter { Keys=4, Query="keep" }) };
        store.Save("presets",before);
        int sends = 0;
        var vm = new Session(store,p => sends += p.ArgumentList.Count);
        check(vm.Applied.Keys==7 && vm.Presets.Count==11 && vm.Presets[0].Filter.Query=="custom" &&
            vm.Presets.Single(p=>p.Name=="4K 多押纵连").Filter.Query=="keep", "7K default; preserve user presets and merge missing 4K entries");
        vm.Presets.RemoveAll(p=>p.Name=="4K 综合练习");
        vm.SavePresets();
        vm.RememberKeys(4);
        var restart = new Session(store);
        check(restart.Applied.Keys==4 && restart.Presets.Count==10 && restart.Presets.All(p=>p.Name!="4K 综合练习"),
            "remember 4K on restart and respect deleted practice presets");
        var four = Preset.FourDefaults();
        check(four.Length==10 && four.All(p=>p.Filter.Keys==4) && four.Single(p=>p.Random>0).Random==100,
            "all ten practice presets target 4K only");
        Chart Pattern(params int[][] cycle)
        {
            var text = new StringBuilder("osu file format v14\n[General]\nMode:3\n[Metadata]\nBeatmapID:401\nBeatmapSetID:40\n[Difficulty]\nCircleSize:4\n[HitObjects]\n");
            for (int i=0;i<128;i++)
            foreach(int lane in cycle[i%cycle.Length])
                text.AppendLine($"{64+lane*128},192,{i*110},1,0,0:0:0:0:");
            return Analyzer.Parse(Encoding.UTF8.GetBytes(text.ToString()), "",false,false)!;
        }
        var stream = Pattern([0],[2],[1],[3]);
        var jump = Pattern([0,2],[1],[0],[1,3],[2],[3]);
        var hand = Pattern([0,1,2],[2,3],[0,1,3],[0,2]);
        var jack = Pattern([1,2],[1,2]);
        var quad = Pattern([0,1,2,3],[0],[1],[2]);
        check(stream.Main=="Stream" && stream.Analysis is {Left:50,Right:50} && stream.Keys==4, "four columns and equal hand load");
        check(jump.Main=="Jumpstream" && !jump.Tags.Contains("Chordjack") && four[1].Filter.Match(jump), "4K jumpstream preset matches double/single alternation");
        check(hand.Main=="Handstream" && !hand.Tags.Contains("Jack") && four[2].Filter.Match(hand), "forced overlap in 4K chords is not automatically a jack");
        check(jack.Main=="Chordjack" && jack.Tags.Contains("Jack") && Pattern([0,1,2]).Tags.Contains("Handjack"),
            "4K repeated chords and repeated hands");
        check(quad.Main=="Quadstream" && !quad.Tags.Contains("Handstream"), "4K quadstream with alternating single rows");
        check(Pattern([0],[0]).Tags.Contains("Speedjack") && !Pattern([0],[0]).Tags.Contains("Bracket"), "4K fast single-column repeats");
        check(!four[7].Filter.Match(jump with {Ln=5}) && !four[8].Filter.Match(jump with {Ln=50}) &&
            !four[1].Filter.Match(jump with {Keys=7}), "strict LN boundaries and no 7K leakage");
        var query = four[1].Filter;
        check(TrackerCatalog.FourMainQuery(query)=="Jumpstream" && !TrackerCatalog.NeedsFourDetails(query) &&
            !TrackerCatalog.NeedsFourDetails(new Filter {Keys=4}) && TrackerCatalog.NeedsFourDetails(query with {Strength=new(80)}),
            "4K primary and ordinary searches avoid expensive detail batches");
        var parsed = TrackerCatalog.Parse("""
            {"total":1,"page":1,"pageSize":48,"sets":[{"beatmapsetId":40,"beatmaps":[
            {"beatmapId":401,"patterns":["quadstream","lnspeed"],"skillsets":["tech"],"keyCount":4},
            {"beatmapId":402,"keyCount":4},{"beatmapId":403,"keyCount":7}]}]}
            """u8.ToArray()).Maps;
        check(parsed[0].Main==null && parsed[0].Tags.SequenceEqual(new[]{"Quadstream","LN Speed","Technical"}),
            "4K detected tags kept separate from absent primary field");
        var fromQuery = TrackerCatalog.FromSinglePattern(parsed[0],"Jumpstream");
        check(fromQuery.MainFromSearch && query.Match(fromQuery) && !fromQuery.Raw.Contains("Jumpstream") &&
            TrackerCatalog.FromSinglePattern(parsed[2],"Jumpstream").Main == null, "4K query provenance; no fabricated raw tag or wrong mode");
        JsonElement Detail(string json) => JsonSerializer.Deserialize<JsonElement>(json);
        TrackerCatalog.ApplyFourDetails(parsed, new()
        {
            [401]=Detail("""{"beatmapId":401,"beatmapsetId":40,"keyCount":4,"primaryPattern":"jumpstream","patternStrengths":{"jumpstream":0.91,"tech":0.66,"jack":1.55}}"""),
            [402]=Detail("""{"beatmapId":402,"beatmapsetId":41,"keyCount":4,"primaryPattern":"handstream"}"""),
            [403]=Detail("""{"beatmapId":403,"beatmapsetId":40,"keyCount":4,"primaryPattern":"stream"}""")
        });
        check(parsed[0].Main=="Jumpstream" && parsed[0].Strength["Jumpstream"]==91 && !parsed[0].Strength.ContainsKey("Jack") &&
            parsed[1].Main==null && parsed[2].Main==null, "detail batch ignores wrong set, mode and invalid strengths");
        check((query with {Strength=new(90),Role="主键型"}).Match(parsed[0]) &&
            (query with {Include=["Technical"],Role="次要键型"}).Match(parsed[0]) &&
            !(query with {Exclude=["Technical"]}).Match(parsed[0]), "4K primary, secondary, strength and exclusion");
        var seven = new Chart { Keys=7, Id=407, Set=40 };
        var installed = data(407,40,"Stream",7);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(installed));
        var dir = Directory.CreateDirectory(Path.Combine(settings.DataFolder,"files",hash[..1],hash[..2]));
        File.WriteAllBytes(Path.Combine(dir.FullName,hash),installed);
        var path = Path.Combine(settings.Library,"40.osz");
        using (var archive=ZipFile.Open(path,ZipArchiveMode.Create))
        {
            using (var output=archive.CreateEntry("4.osu").Open()) output.Write(data(401,40,"Stream",4));
            using (var output=archive.CreateEntry("7.osu").Open()) output.Write(installed);
        }
        await vm.Scan();
        var idx = vm.Index;
        check(idx.InLazer(seven) && idx.Has(seven) && !idx.InLazer(stream) && !idx.Has(stream) &&
            idx.Package(stream)?.Keys==4 && idx.Package(seven)?.Keys==7, "7K installation does not hide the 4K member of a mixed set");
        var skip = new Filter {Keys=4, SkipOwned=true};
        check(skip.Match(idx.Enrich(stream)) && !skip.Match(idx.Enrich(seven)), "4K exclude-owned keeps uninstalled key modes");
        vm.Jobs.Add(new Job { Map=seven, State="已确认" });
        vm.Favorites = [stream,seven];
        await vm.Search(skip,"我的收藏");
        var report = await vm.ImportAllResults("我的收藏",default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (vm.Importing || report.Items.Any(j=>j.State is "待导入" or "导入中")) await Task.Delay(40,timeout.Token);
        check(sends==1 && report.Sent==1 && report.Matches==1 && report.Items.Single().Requested.SequenceEqual([401]) &&
            vm.Jobs.Count==2 && vm.Jobs[0].State=="已确认", "4K-only bulk import after 7K history preserves older job and dispatches once");
        var combined = new Job { Map=seven };
        combined.Include([seven,stream]);
        check(combined.ModeLabel=="4K + 7K" && !combined.Modes().All(idx.InLazer), "mixed set keeps both requested modes in one job");
        try { Transfer.VerifyTarget(combined,[seven,stream with {Keys=7}]); throw new Exception("wrong mode accepted"); }
        catch (InvalidDataException) { check(true,"wrong key count rejected for secondary difficulty"); }
        foreach (var (first, other) in new[] { (seven, stream), (stream, seven) })
        {
            var plan = new PackPlan("browser", settings.Library, true, false, false);
            var pending = new Session(new Store(Path.Combine(store.Root, "mixed-" + first.Keys)), _ => throw new Exception("unexpected launch"))
                { Config = settings };
            pending.Enqueue([first], plan);
            pending.Enqueue([other], plan);
            await pending.Scan();
            var job = pending.Jobs.Single();
            check(job.State == "待获取" && job.ModeLabel == "4K + 7K" && pending.NextOfficialJob() == job,
                $"rescan retains missing 4K when {first.Keys}K was requested first");
            pending.Pause(job);
            pending.Index.MarkInstalled(40,401,4);
            pending.Resume(job);
            check(job.State == "已跳过" && !job.InQueue, "the full mixed request is skipped only after both modes are installed");
            pending.StopTransfers();
        }
        var saveOnly = new PackPlan("sayobot", settings.Destination, false, false, false);
        saveOnly.Resolve(combined, idx);
        check(combined.State == "排队中", "a save-only mirror request still needs the missing mode");
        idx.MarkInstalled(40,401,4);
        check(combined.Modes().All(idx.InLazer), "both modes installed after 4K arrives");
        vm.StopTransfers();
    }
}
