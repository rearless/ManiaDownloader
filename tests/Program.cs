using Mania;
using System.IO;
using System.Text;
using System.IO.Compression;
using System.Diagnostics;

if (args is ["--update-probe"] or ["--updated", ..])
{
    UpdateTests.Probe(args);
    return;
}

var root = Path.Combine(Path.GetTempPath(), "Mania-test-" + Guid.NewGuid().ToString("N"));
var store = new Store(root);
int count = 0;
void Check(bool test, string label)
{
    if (!test)
        throw new Exception("FAILED " + label);
    Console.WriteLine($"PASS {++count}  {label}");
}

if (args.Contains("--replay-judge"))
{
    ReplayJudgeTests.Run(store, Check);
    return;
}
if (args.Contains("--update-handoff"))
{
    await UpdateTests.Handoff(Check);
    return;
}

if (args.Contains("--onboarding-ui"))
{
    Console.WriteLine("Onboarding UI | " + root);
    await OnboardingTests.Run(store, Check).WaitAsync(TimeSpan.FromSeconds(45));
    Console.WriteLine($"Onboarding UI | completed {count}");
    return;
}
// Other window fixtures exercise a returning user with automatic tips turned off.
if (args.Any(a => a is "--pp-ui" or "--replay-ui" or "--skin-local" or "--preview-ui" or "--music-ui" or "--settings-ui" or "--oauth-ui" or "--close" or "--page-actions-ui"))
    store.Save("onboarding", new Onboarding { Entered = true, Automatic = false });

if (args.Contains("--page-actions-ui"))
{
    await PageActionTests.Run(store, Check).WaitAsync(TimeSpan.FromSeconds(45));
    return;
}
if (args.Contains("--music-ui"))
{
    await MusicTests.Window(store, Check).WaitAsync(TimeSpan.FromSeconds(30));
    return;
}
if (args.Contains("--preview-ui"))
{
    Console.WriteLine("Song preview UI | " + root);
    await OnlinePreviewTests.Core(store, Check);
    await PreviewTests.Run(store, Check).WaitAsync(TimeSpan.FromSeconds(30));
    return;
}
if (args.Contains("--local-pp-live"))
{
    await LocalPpTests.Live(store, Check);
    return;
}
if (args.Contains("--local-pp"))
{
    await LocalPpTests.Run(store, Check);
    return;
}
if (args.Contains("--pp-ui"))
{
    Console.WriteLine("PP UI | " + root);
    await PpUiTests.Run(store, Check).WaitAsync(TimeSpan.FromSeconds(40));
    return;
}
if (args.Contains("--pp-live"))
{
    await PpTests.Live(Check);
    return;
}
if (args.Contains("--replay-ui") || args.Contains("--skin-local"))
{
    Console.WriteLine(root);
    bool localCovers = args.Contains("--local-covers");
    await ReplayTests.Window(store, Check, args.Contains("--skin-local"), localCovers).WaitAsync(TimeSpan.FromSeconds(localCovers ? 240 : 100));
    return;
}
if (args.Contains("--replay-formats"))
{
    Console.WriteLine(root);
    var (_, path, pack) = ReplayTests.Sample(root);
    var replay = Osr.Load(path);
    using var source = ReplaySource.Open(pack, replay.Header.Md5, "", default);
    var timeline = new ReplayTimeline(source, replay, scenes: true);
    var exe = ReplayVideo.Locate() ?? throw new IOException("FFmpeg is required");
    foreach (var (height, fps) in new[] { (720, 240), (1440, 120), (2160, 60) })
    {
        var file = Path.Combine(root, $"sample-{height}-{fps}.mp4");
        var options = new ReplayOptions(height, fps) { Presentation = new() { Layout = ReplayLayout.Modern, Scenes = false } };
        await ReplayVideo.Export(exe, timeline, options, null, file, null, default);
        Check(new FileInfo(file).Length > 1000, $"{height}p{fps} export");
    }
    return;
}
if (args.Contains("--replay-local"))
{
    foreach (var path in args.Skip(1))
    {
        var parsed = Osr.Load(path);
        Check(parsed.Frames.Length > 100 && parsed.Frames.Any(k => k.Mask != 0), "stable replay fixture decoded");
    }
    var config = new Settings { DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu") };
    var library = LibraryIndex.Scan(config, store, _ => { }, default);
    int countParsed = 0, paired = 0, audio = 0, rendered = 0, rewound = 0;
    var comparisons = new List<(ReplayRules Rules, int Difference, int Combo, int Score, bool SameTotal)>();
    int inferred = 0, partial = 0;
    var errors = new Dictionary<string,int>();
    foreach (var (path, header) in library.Replays)
    {
        try
        {
            var replay = Osr.Load(path);
            countParsed++;
            if (replay.Rewound) rewound++;
            if (ReplaySource.Find(library, header.Md5) is not string map) continue;
            paired++;
            using var source = ReplaySource.Open(map, header.Md5, paired <= 5 ? config.DataFolder : store.Root, default);
            var timeline = new ReplayTimeline(source, replay);
            var final = timeline.Judge.Final;
            if (timeline.Judge.InferredTails > 0) inferred++;
            if (timeline.Judge.FailedAt.HasValue) partial++;
            comparisons.Add((timeline.Judge.Rules, final.Counts.Zip(header.Counts, (a,b) => Math.Abs(a-b)).Sum(),
                Math.Abs(final.Best - header.Combo), Math.Abs(final.Score - header.Score), final.Judged == header.Counts.Sum()));
            using var surface = new ReplayCanvas(timeline, 640, 360, new ReplayOptions { Presentation = new() });
            surface.Draw(1400);
            rendered++;
            if (source.Audio != null && ReplayVideo.Locate() is string ffmpeg)
            {
                var prepared = await ReplayVideo.PrepareAudio(ffmpeg, source.Audio, timeline, default);
                ReplaySource.RemoveTemp(prepared);
                audio++;
            }
        }
        catch(Exception e)
        {
            var key = e.GetType().Name + " " + e.Message;
            errors[key] = errors.GetValueOrDefault(key) + 1;
        }
    }
    Console.WriteLine($"library {library.Replays.Length}, parsed {countParsed}, rewound {rewound}, matched {paired}, rendered {rendered}, audio (first 5) {audio}");
    Console.WriteLine($"Rounded lazer releases reconciled with recorded totals in {inferred} replays, stopped at failure in {partial}");
    foreach (var group in comparisons.GroupBy(c => c.Rules))
    {
        Console.WriteLine($"{group.Key} of {group.Count()} | same total {group.Count(c => c.SameTotal)}, identical counts {group.Count(c => c.Difference == 0)}, within one grade change {group.Count(c => c.Difference <= 2)}, identical combo {group.Count(c => c.Combo == 0)}, identical score {group.Count(c => c.Score == 0)}");
        Console.WriteLine($"  absolute score error: <=100 {group.Count(c => c.Score <= 100)}, <=1000 {group.Count(c => c.Score <= 1000)}, max {group.Max(c => c.Score)}");
    }
    Console.WriteLine($"Compared {comparisons.Count}: identical counts {comparisons.Count(c => c.Difference == 0)}, identical combo {comparisons.Count(c => c.Combo == 0)}, identical score {comparisons.Count(c => c.Score == 0)}");
    foreach (var e in errors.Take(8)) Console.WriteLine(e);
    Check(countParsed > 0 && paired > 0 && audio > 0, "local replay data and lazer resources");
    return;
}
if (args.Contains("--settings-ui"))
{
    Console.WriteLine("Settings UI | " + root);
    await SettingsUiTests.Run(store, Check).WaitAsync(TimeSpan.FromSeconds(35));
    Console.WriteLine($"Settings UI | completed {count}");
    return;
}
if (args.Contains("--oauth-ui"))
{
    Console.WriteLine("OAuth UI | " + root);
    await OsuUiTests.Run(store, Check).WaitAsync(TimeSpan.FromSeconds(30));
    Console.WriteLine($"OAuth UI | completed {count}");
    return;
}
if (args.Contains("--close"))
{
    Console.WriteLine("Close UI | " + root);
    await CloseTests.Run(store, Check).WaitAsync(TimeSpan.FromSeconds(25));
    Console.WriteLine($"Close UI | completed {count}");
    return;
}
if (args.Contains("--sayo") || args.Contains("--official"))
{
    bool official = args.Contains("--official");
    string source = official ? "osu! official" : "SayoBot";
    var settings = new Settings { Destination = Path.Combine(root, "sayo"), SayoEnabled = true,
        ChartSource = official ? ChartRoute.OfficialOnly : ChartRoute.SayoOnly };
    var j = new Job { Map = new Chart { Set = 2524578, Id = 5575749, Keys = 7 }, Requested = [5575749] };
    Transfer.Resolve(j, new(), settings);
    Check(j.Sayo && j.State == "排队中", source + " route");
    Check(!await SayoCharts.Download(j, settings, default), $"live {source} chart only, no package without local audio");
    var path = Path.Combine(j.SheetFolder, "5575749.osu");
    var chart = Analyzer.Parse(File.ReadAllBytes(path), path, false, false);
    Console.WriteLine($"Live {source} {chart?.Set}/{chart?.Id}, {chart?.Keys}K, {chart?.Analysis?.Count} notes, {new FileInfo(path).Length} bytes");
    Check(chart is { Id:5575749, Set:2524578, Keys:7 } && chart.Analysis!.Count > 0 && !File.Exists(j.Output), $"verified {source} text and IDs");
    var stamp = File.GetLastWriteTimeUtc(path);
    Check(!await SayoCharts.Download(j,settings,default) && File.GetLastWriteTimeUtc(path)==stamp, "chart cache reused");
    return;
}
// Explicit integration test. Only a few public chart IDs are queried. No access to
// the live session, its credentials, its music or the game during the download.
if (args.Contains("--sayo-sample"))
{
    var profile = new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManiaDownloader"), readOnly: true);
    var pending = QueueStore.ReadJobs(profile).Where(j => j.State == "待获取" && j.Map.Keys == 7 && j.Map.Id > 0 && j.Map.Set > 0).ToArray();
    var sample = Enumerable.Range(0, 5).Select(i => pending[i * (pending.Length - 1) / 4]).Distinct().ToArray();
    var settings = new Settings { Destination = Path.Combine(root, "sample"), SayoEnabled = true, DataFolder = Path.Combine(root, "data") };
    var session = new Session(store, _ => throw new Exception("No import expected")) { Config = settings };
    await session.Scan();
    session.Jobs = sample.Select(j => new Job { Map = new Chart { Id = j.Map.Id, Set = j.Map.Set, Keys = 7 },
        Requested = j.Requested, ImportWhenReady = true }).ToList();
    foreach (var j in session.Jobs) Transfer.Resolve(j, session.Index, settings);
    await session.Pump();
    foreach (var j in session.Jobs)
        Console.WriteLine($"SayoBot sample {j.Map.Set}/{j.Map.Id} | {j.Label} | {j.SheetCount}/{j.Requested.Append(j.Map.Id).Distinct().Count()} charts" +
            (j.WaitingAudio || j.WaitingPack ? "" : " | " + j.Message));
    Check(session.Jobs.All(j => (j.WaitingAudio || j.WaitingPack) && j.SheetCount == j.Requested.Append(j.Map.Id).Distinct().Count()), "sample: all difficulties validated");
    Check(session.Jobs.Any(j => j.WaitingAudio) && session.Jobs.All(j => !File.Exists(j.Output)) && session.Sent.Count == 0, "live sample: verified .osu only, no game submissions");
    return;
}
if (args.Contains("--queue"))
{
    var profile = new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManiaDownloader"), readOnly: true);
    var settings = profile.LoadSettings();
    var pending = QueueStore.ReadJobs(profile).Where(j=>j.State=="待获取").ToList();
    var sayo = settings with { SayoEnabled = true };
    foreach (var job in pending) SayoCharts.Plan(job, sayo);
    Console.WriteLine($"SayoBot plan only | eligible {pending.Count(j=>j.Sayo)} | distinct requested IDs {pending.SelectMany(j=>j.Requested.Append(j.Map.Id)).Where(i=>i>0).Distinct().Count()}");
    int websites = pending.Count(j=>j.Map.Set>0 && new Uri(Official.Website(j.Map)).Host=="osu.ppy.sh");
    int games = pending.Count(j=>j.Map.Set>0 && Official.InGame(settings,j.Map).ArgumentList.Single().StartsWith("osu://"));
    Console.WriteLine($"Read-only queue | waiting {pending.Count} | website links {websites} | lazer arguments {games} | auto-import {pending.Count(j=>j.ImportWhenReady)}");
    Check(websites==pending.Count && games==pending.Count && pending.Count>0,"current queue compatibility without starting any processes");
    return;
}

if (args.Contains("--four-live"))
{
    var profile = new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManiaDownloader"), readOnly: true);
    var settings = profile.LoadSettings();
    var vm = new Session(store) { Config = new Settings { Secret = settings.Secret, DataFolder = Path.Combine(root, "empty"),
        Destination = Path.Combine(root, "out"), SayoEnabled = true, ChartSource = ChartRoute.OfficialOnly } };
    var filter = new Filter { Keys = 4 };
    await vm.Search(filter, "Mania Tracker");
    var tracker = vm.Tracker ?? throw new Exception(vm.Notice);
    if (vm.Notice.Length != 0) throw new Exception(vm.Notice);
    Console.WriteLine($"4K sets {tracker.Total}, capped {tracker.Capped}, pages {tracker.PageCount}, batch charts {vm.Remote.Count}");
    Console.WriteLine("4K raw patterns: " + string.Join(", ",vm.Remote.SelectMany(c=>c.Raw).Distinct().Order()));
    Console.WriteLine("4K raw strengths: " + string.Join(", ",vm.Remote.SelectMany(c=>c.Strength.Keys).Distinct().Order()));
    foreach (int page in new[] { 1, 2, 9, tracker.PageCount })
    {
        await vm.GoToTracker(page-1);
        var groups = tracker.PageSets();
        var rows = vm.Remote.Where(c => groups.Contains(c.Set) && vm.Applied.Match(c)).ToList();
        Console.WriteLine($"4K page {page} | {groups.Count} sets | {rows.Count} matching difficulties");
        Check(vm.Notice == "" && tracker.Current == page-1 && rows.Count > 0 && rows.All(c => c.Keys == 4), $"Tracker 4K page {page}");
    }
    var js = filter with { Include = ["Jumpstream"], Role = "主键型" };
    await vm.Search(js, "Mania Tracker");
    var selected = vm.Remote.Where(js.Match).ToList();
    Console.WriteLine($"4K JS: {selected.Count} rows, {selected.Count(c=>c.Dan.HasValue)} with dan, {selected.Count(c=>c.Strength.Count>0)} with strengths");
    Check(selected.Count > 0 && selected.All(c => c.Keys == 4 && c.Main == "Jumpstream"), "Tracker 4K primary Jumpstream query");
    var f = filter with { Stars = new(3.5,5.5), Status = ["Ranked","Loved"] };
    await vm.Search(f, "公开目录");
    var fromPublic = vm.Remote.Where(f.Match).ToList();
    Check(fromPublic.Count > 0 && fromPublic.All(c=>c.Keys==4), "public search 4K + stars + status");
    var verified = selected.Where(c=>c.Id>0 && c.Set>0).Take(4).ToList();
    await TrackerCatalog.LoadFourDetails(verified,settings.Token(),default);
    Check(verified.All(c=>c.Main=="Jumpstream" && !c.MainFromSearch && c.Strength.Count > 0), "4K detail batch confirms server pattern and strengths");
    var m = verified.First();
    var j = new Job { Map = m };
    j.Include([m]);
    Transfer.Resolve(j, new(), vm.Config);
    Check(!await SayoCharts.Download(j,vm.Config,default), "public chart text only, no audio, no game");
    var idx = LibraryIndex.Scan(vm.Config,store,_=>{},default);
    var chart = idx.Maps.Single(c=>c.Id == m.Id && c.Set == m.Set);
    Console.WriteLine($"4K chart {m.Set}/{m.Id}: {chart.Analysis?.Count} notes | local tags {string.Join(", ",chart.Tags)}");
    Check(chart.Keys == 4 && chart.Analysis is {Count: > 0} && !chart.Owned && !File.Exists(j.Output), "live 4K ID and analysis verified");
    return;
}
if (args.Contains("--pagination"))
{
    await PaginationTests.Run(store, Check);
    return;
}
if (args.Contains("--tracker-timing") || args.Contains("--tracker-startup") || args.Contains("--tracker-layout"))
{
    bool layout = args.Contains("--tracker-layout");
    await TrackerTiming.Run(store, layout || args.Contains("--tracker-startup"), args.Contains("--immediate"), layout);
    return;
}
if (args.Contains("--tracker-range"))
{
    var profile = new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManiaDownloader"), readOnly: true);
    var vm = new Session(store) { Config = profile.LoadSettings() };
    var ranges = new Filter { Keys = 7, Stars = new(6, 9), Bpm = new(100, 250) };
    var watch = Stopwatch.StartNew();
    await vm.Search(ranges, "Mania Tracker");
    var tracker = vm.Tracker ?? throw new Exception(vm.Notice);
    if (vm.Notice.Length > 0) throw new Exception(vm.Notice);
    Console.WriteLine($"7K ranges | {watch.Elapsed.TotalSeconds:F2}s, {tracker.Total} sets, {tracker.PageCount} pages, requests {tracker.Requests}");
    CheckPage(0, 1);
    await vm.GoToTracker(tracker.PageCount - 1);
    CheckPage(tracker.PageCount - 1, tracker.BatchCount > 1 ? 2 : 1);
    var primary = new Filter { Keys = 4, Include = ["Jumpstream"], Role = "主键型" };
    await vm.Search(primary, "Mania Tracker");
    if (vm.Notice.Length > 0) throw new Exception(vm.Notice);
    var four = vm.Tracker!;
    Check(four.PageCount > 2 && four.Requests == 1, "4K primary query uses the server count immediately");
    await vm.GoToTracker(four.PageCount - 1);
    Check(vm.Notice.Length == 0 && four.Requests == 2 && four.Current == four.PageCount - 1 &&
        four.PageSets().Count > 0 && four.PageSets().IsSubsetOf(vm.Remote.Where(primary.Match).Select(c => c.Set)),
        "4K primary last page directly contains matching difficulties");
    void CheckPage(int page, int requests)
    {
        if (vm.Notice.Length > 0) throw new Exception(vm.Notice);
        var groups = tracker.PageSets();
        Check(groups.Count > 0 && tracker.Current == page && tracker.Requests == requests &&
            groups.Count == Math.Min(TrackerPages.PageSize, tracker.Total - page * TrackerPages.PageSize) &&
            groups.SetEquals(vm.Remote.Where(c => groups.Contains(c.Set) && ranges.Match(c)).Select(c => c.Set)),
            $"7K ranges page {page + 1} without a full count");
    }
    return;
}
if (args.Contains("--tracker-stream") || args.Contains("--tracker-quick"))
{
    var profile = new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManiaDownloader"), readOnly: true);
    var vm = new Session(store) { Config = profile.LoadSettings() };
    var watch = Stopwatch.StartNew();
    bool first = true;
    vm.Changed += () =>
    {
        if (first && vm.Tracker is { Matched: > 0 })
        {
            Console.WriteLine($"First matches at {watch.Elapsed.TotalSeconds:F2}s");
            first = false;
        }
        if (vm.Tracker is { Counting: true } t && t.Loaded % 10 == 0)
            Console.WriteLine($"7K Stream | checked {t.Checked} groups");
    };
    var stream = new Filter { Keys = 7, Include = ["Stream"] };
    await vm.Search(stream, "Mania Tracker");
    var tracker = vm.Tracker ?? throw new Exception(vm.Notice);
    if (vm.Notice.Length > 0) throw new Exception(vm.Notice);
    var initial = tracker.PageSets();
    Console.WriteLine($"7K Stream | first page {watch.Elapsed.TotalSeconds:F2}s, {initial.Count} sets, {tracker.Requests} batches, {tracker.Checked}/{tracker.Total} checked");
    Check(!vm.Searching && tracker.Requests <= 3 && initial.Count == 24 &&
        initial.SetEquals(vm.Remote.Where(stream.Match).Select(c => c.Set).Distinct().Take(24)), "on-demand first page");
    if (args.Contains("--tracker-quick"))
    {
        await vm.GoToTracker(1);
        Check(tracker.Current == 1 && tracker.PageSets().Count == 24 && !initial.Overlaps(tracker.PageSets()), "on-demand second page");
        int reads = tracker.Requests;
        await vm.GoToTracker(0);
        Check(tracker.Requests == reads && initial.SetEquals(tracker.PageSets()), "on-demand back without requests");
        watch.Restart();
        await vm.Search(stream, "Mania Tracker");
        Console.WriteLine($"7K Stream | cached first page {watch.Elapsed.TotalMilliseconds:F1}ms");
        Check(vm.Tracker is { Requests: 0 } && vm.Tracker.PageSets().SetEquals(initial), "cached first page without network");
        return;
    }
    if (vm.More) await vm.Search(stream, "Mania Tracker", append: true, all: true);
    if (vm.Notice.Length > 0) throw new Exception(vm.Notice);
    Console.WriteLine($"Full count {watch.Elapsed.TotalSeconds:F2}s");
    Check(initial.SetEquals(tracker.PageSets()), "the complete count preserves the on-demand first page");
    int pages = tracker.PageCount, requests = tracker.Loaded;
    var ids = vm.Remote.Where(vm.Applied.Match).Select(c => c.Set).Distinct().ToArray();
    Check(!vm.More && pages == (ids.Length + 23) / 24 && pages >= 7, "complete 7K Stream count");
    Console.WriteLine($"7K Stream | matched {ids.Length}/{tracker.Total}, pages {pages}, batches {requests}");
    foreach (int page in new[] { 6, 7, 8, 9, 10, pages, 1, 6 })
    {
        await vm.GoToTracker(page - 1);
        Check(tracker.Current == page - 1 && tracker.PageCount == pages && tracker.Loaded == requests &&
            tracker.PageSets().SetEquals(ids.Skip((page - 1) * 24).Take(24)), $"7K Stream page {page}/{pages}");
    }
    foreach (var query in new[] {stream, stream with { Include = ["Chordstream"] }})
    {
        watch.Restart();
        await vm.Search(query, "Mania Tracker");
        var warm = vm.Tracker!;
        Console.WriteLine($"Warm {query.Include[0]} {watch.Elapsed.TotalMilliseconds:F1}ms | hits {warm.CacheHits}, requests {warm.Requests}");
        var expected = vm.Remote.Where(query.Match).Select(c => c.Set).Distinct().ToArray();
        Check(!vm.More && warm.CacheHits == requests && warm.Requests == 0 &&
            warm.PageCount == (expected.Length + 23) / 24 && (query != stream || ids.SequenceEqual(expected)),
            "warm search recomputes matches without network requests");
        var seen = new HashSet<int>();
        watch.Restart();
        for (int i = 0; i < warm.PageCount; i++)
        {
            await vm.GoToTracker(i);
            var sets = warm.PageSets();
            if (sets.Count == 0 || seen.Overlaps(sets)) throw new Exception("empty or duplicate page");
            seen.UnionWith(sets);
        }
        Console.WriteLine($"Core navigation: {warm.PageCount} pages in {watch.Elapsed.TotalMilliseconds:F1}ms");
        Check(seen.SetEquals(expected) && warm.Requests == 0, "warm pages cover each matching set once");
    }
    return;
}
if (args.Contains("--tracker"))
{
    var profile = new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManiaDownloader"), readOnly: true);
    var vm = new Session(store) { Config = profile.LoadSettings() };
    await vm.Search(new Filter(), "Mania Tracker");
    var tracker = vm.Tracker ?? throw new Exception(vm.Notice);
    if (vm.Notice.Length > 0) throw new Exception(vm.Notice);
    Console.WriteLine($"7K sets {tracker.Total}, capped {tracker.Capped}, pages {tracker.PageCount}, batch charts {vm.Remote.Count}");
    Check(tracker.PageCount > 8 && tracker.PageSets().Count == 24, "first page / server count");
    var excluded = new HashSet<int>();
    foreach (var page in new[] {2, 8, 9, 10, tracker.PageCount, 1})
    {
        await vm.GoToTracker(page - 1);
        if (vm.Notice.Length > 0) throw new Exception(vm.Notice);
        var ids = tracker.PageSets();
        if (page is 8 or 10) excluded.UnionWith(ids);
        var items = vm.Remote.Where(c => ids.Contains(c.Set) && vm.Applied.Match(c)).ToList();
        Console.WriteLine($"page {page}, sets {ids.Count}, matches {items.Count}, batches {tracker.Loaded}");
        Check(tracker.Current == page - 1 && items.Count > 0 && ids.Count == Math.Min(24,tracker.Total - (page - 1) * 24), "tracker page " + page);
    }
    // Only the temporary in-memory library marks these real groups as installed.
    foreach (int set in excluded) vm.Index.MarkInstalled(set, 0, 7);
    var skip = new Filter { SkipOwned = true };
    await vm.Search(skip, "Mania Tracker");
    var filtered = vm.Tracker ?? throw new Exception(vm.Notice);
    var seen = new HashSet<int>();
    foreach (int page in new[] { 8, 9, 10 })
    {
        await vm.GoToTracker(page - 1);
        if (vm.Notice.Length > 0) throw new Exception(vm.Notice);
        var ids = filtered.PageSets();
        var rows = vm.Remote.Where(c => ids.Contains(c.Set)).Select(vm.Index.Enrich).Where(skip.Match).ToArray();
        Console.WriteLine($"filtered page {page}, sets {ids.Count}, matches {rows.Length}, checked {filtered.Checked}");
        Check(filtered.Current == page - 1 && ids.Count == 24 && !ids.Overlaps(excluded) && !ids.Overlaps(seen)
            && ids.SetEquals(rows.Select(c => c.Set)), $"Tracker skip-owned page {page} is distinct and complete");
        seen.UnionWith(ids);
    }
    Console.WriteLine("live tracker completed " + count);
    return;
}
if (args.Contains("--updates"))
{
    await UpdateTests.Run(store, Check);
    return;
}
if (args.Contains("--download-queue"))
{
    await DownloadQueueTests.Run(store, Check);
    return;
}
await OsuTests.Run(store, Check);
if (args.Contains("--oauth")) return;
await UpdateTests.Run(store, Check);
await PpTests.Run(Check);
await LocalPpTests.Run(new Store(Path.Combine(root, "local-pp")), Check);
await DownloadQueueTests.Run(store, Check);
await Suite.Run(store, Check);
await PaginationTests.Run(store, Check);
await PlayerTests.Run(store, Check);
MusicTests.Core(store, Check);
ReplayJudgeTests.Run(store, Check);
await OnlinePreviewTests.Core(store, Check);
await ReplayTests.Core(store, Check);
if (args.Contains("--live"))
{
    var settings = new Settings();
    settings.Detect();
    Console.WriteLine("lazer detected " + File.Exists(settings.Game));
    var sw = Stopwatch.StartNew();
    var idx = LibraryIndex.Scan(settings, store, _ => { }, default);
    Console.WriteLine($"scan {sw.Elapsed.TotalSeconds:0.00}s, maps {idx.Maps.Count} 4K {idx.Maps.Count(c => c.Keys == 4)} 7K {idx.Maps.Count(c => c.Keys == 7)}, community {idx.Community.Count}, dates {idx.Dates.Count}, errors {idx.Skipped} {idx.Warning}");
    // The default destination also contains standalone .osu files with no playable package.
    bool TextCache(Chart c) => c.Path is string path && path.EndsWith(".osu",StringComparison.OrdinalIgnoreCase)
        && Transfer.Inside(path, SayoCharts.Root(settings));
    var playable = idx.Maps.Where(c => !TextCache(c)).ToArray();
    var cacheOnly = idx.Maps.Where(TextCache).ToArray();
    Console.WriteLine($"local ownership: {playable.Length} library entries, {cacheOnly.Length} chart cache entries, {cacheOnly.Count(c=>!idx.Has(c))} without an owned match");
    Check(playable.Length > 0 && playable.All(c=>c.Owned && idx.Has(c)), "real local mania ownership");
    Check(cacheOnly.All(c=> !c.Owned && (!idx.Has(c) || playable.Any(m=>m.Key==c.Key || m.ModeKey==c.ModeKey))),
        "standalone charts require a matching owned difficulty or same-key set");
    Check(idx.Community.Count > 0, "cache read only");
    var localFour = idx.Maps.Where(m => m.Keys == 4).ToArray();
    if (localFour.Length > 0)
    {
        Check(localFour.All(c=>c.Analysis is { Count: > 0 } stats && Math.Abs(stats.Left + stats.Right - 100) < .01),
            "local 4K per-hand load and note counts");
        Console.WriteLine("4K local preset hits: " + string.Join(", ",Preset.FourDefaults().Select(p=>p.Name + "=" + localFour.Count(p.Filter.Match))));
    }
    Console.WriteLine(string.Join(", ", idx.Maps.Where(c => c.Keys == 7).SelectMany(c => c.Tags).GroupBy(t => t).OrderByDescending(t => t.Count()).Select(t => t.Key + " " + t.Count())));
    var f = new Filter { Stars = new(5, 6.5), Bpm = new(160, 220), Status = ["Ranked", "Loved"] };
    var b = await new DirectCatalog().Page(f, 0, default);
    var results = b.Maps.Select(idx.Enrich).Where(f.Match).ToList();
    Console.WriteLine($"direct results {results.Count}  tagged {results.Count(c => c.Tags.Length > 0)}  LN {results.Count(c => c.Ln != null)}");
    Check(results.Count > 0 && results.All(c => c.Keys == 7 && c.Id > 0 && c.Set > 0), "live search 7k + stars + bpm");
    var precise = f with { Status = [], Role = "主键型", Include = ["Chordstream"], Exclude = ["LN","SV"] };
    var matches = idx.Maps.Select(idx.Enrich).Where(precise.Match).ToList();
    Console.WriteLine($"practice example on local library {matches.Count}");
    var next = await new DirectCatalog().Page(f, 1, default);
    Check(next.Maps.Any(m=>b.Maps.All(first=>first.Id!=m.Id)), "live second batch distinct");
    var album = results.First();
    Console.WriteLine($"example ids {album.Id}/{album.Set}");
    var found = await new DirectCatalog().Page(new()
    {
        Query = album.Title
    }, 0, default);
    Check(found.Maps.Any(c => c.Id == album.Id), "live title search");
}
Console.WriteLine("completed " + count);

