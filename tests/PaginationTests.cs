using Mania;
using System.IO;
using System.Text.Json;

static class PaginationTests
{
    // Synthetic groups for isolated pagination and window tests.
    internal sealed class Catalog(int count) : ICatalog
    {
        public readonly List<int> Requests = [];
        public int FailAt = -1;
        public int CancelAt = -1;
        public int MismatchAt = -1;
        public int RepeatAt = -1;
        public Task? WaitAtFirstBatch;
        public Task? WaitAtSecondBatch;
        public Func<int, bool> IsJack = _ => true;
        public async Task<Batch> Page(Filter f, int page, CancellationToken token)
        {
            Requests.Add(page);
            if (page == 0 && WaitAtFirstBatch != null) await WaitAtFirstBatch.WaitAsync(token);
            if (page == 1 && WaitAtSecondBatch != null) await WaitAtSecondBatch.WaitAsync(token);
            if (FailAt == page) throw new IOException("offline");
            if (CancelAt == page) throw new OperationCanceledException(token);
            const int n = TrackerPages.BatchSize;
            int available = Math.Min(5000, count);
            var ids = Enumerable.Range(1 + page * n, Math.Clamp(available - page * n, 0, n)).ToArray();
            if (page == RepeatAt) ids = Enumerable.Range(1, ids.Length).ToArray();
            var maps = ids.SelectMany(id => Enumerable.Range(1, id % 4 + 1).Select(d =>
            {
                string tag = IsJack(id) ? "Jack" : "Stream";
                return new Chart { Set = id, Id = 10 * id + d, Keys = f.Keys, Title = $"Group {id}", Main = tag, Tags = [tag] };
            })).ToList();
            var meta = new TrackerMetadata(page + (page == MismatchAt ? 2 : 1), n, available, count > available, ids);
            return new Batch(maps, (page + 1) * n < available, Tracker: meta);
        }
    }
    internal sealed class CatalogPages(Func<int, Batch> fetch) : ICatalog
    {
        public readonly List<int> Requests = [];
        public Task<Batch> Page(Filter filter, int page, CancellationToken token)
        {
            Requests.Add(page);
            return Task.FromResult(fetch(page));
        }
    }
    internal static Catalog AlternatingPages() =>
        new(288) { IsJack = id => id <= 168 || id is > 192 and <= 216 or > 240 and <= 268 };
    sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    static async Task CheckCache(Store store, Action<bool, string> check)
    {
        var urls = new List<string>();
        var flaky = new TrackerCatalog("fixture")
        {
            FetchPage = (url, _, _, _) =>
            {
                urls.Add(url);
                if (urls.Count == 1) throw new TaskCanceledException("timeout");
                return Task.FromResult("""{"page":1,"pageSize":48,"total":0,"sets":[]}"""u8.ToArray());
            }
        };
        var recovered = await flaky.Page(new(), 0, default);
        check(urls.Count == 2 && urls[0] == urls[1] && recovered.Tracker?.Total == 0,
            "Tracker retries the same timed-out search batch once");
        using var stop = new CancellationTokenSource();
        int attempts = 0;
        var cancelled = new TrackerCatalog("fixture")
        {
            FetchPage = (_, _, ct, _) =>
            {
                attempts++;
                stop.Cancel();
                throw new OperationCanceledException(ct);
            }
        };
        try { await cancelled.Page(new(), 0, stop.Token); throw new Exception("user stop ignored"); }
        catch (OperationCanceledException) { check(attempts == 1, "user cancellation never retries a search request"); }

        var clock = new Clock();
        var vm = new Session(store) { TrackerCache = new(clock) };
        var source = AlternatingPages();
        var jack = new Filter { Include = ["Jack"] };
        Task Search(Filter f, bool refresh = false) => vm.Search(f, "Mania Tracker", all: true, catalogOverride: source, refresh: refresh);
        await Search(jack);
        await vm.GoToTracker(7);
        vm.Selected.Add(vm.Remote[0].Key);
        clock.Seconds = 50;
        await Search(jack);
        check(vm.Tracker is { Requests: 0, CacheHits: 6, PageCount: 10, Current: 0, Matched: 220 } &&
            vm.Selected.Count == 0 && source.Requests.Count == 6, "warm query resets navigation and selection without refetching");
        var warm = vm.Tracker!;
        var seen = new HashSet<int>();
        for (int i = 0; i < warm.PageCount; i++)
        {
            await vm.GoToTracker(i);
            var page = warm.PageSets();
            if (page.Count == 0 || seen.Overlaps(page) || warm.PageCount != 10) throw new Exception("bad cached page");
            seen.UnionWith(page);
        }
        check(seen.SetEquals(vm.Remote.Where(jack.Match).Select(c => c.Set)) && source.Requests.Count == 6,
            "cached pages are complete, disjoint and stable");
        await Search(new() { Include = ["Stream"] });
        check(vm.Tracker is { Requests: 0, Matched: 68, PageCount: 3 } && vm.Tracker.PageSets().Min() == 169,
            "different local pattern reuses candidates but recalculates every hit");
        vm.Index.MarkInstalled(1, 11, 7);
        await Search(jack with { SkipOwned = true });
        check(vm.Tracker is { Requests: 0, Matched: 219 } && !vm.Tracker.PageSets().Contains(1),
            "warm skip-owned uses current library");
        await Search(jack with { ReadyOnly = true });
        check(vm.Tracker is { Matched: 0, Requests: 0 } && !vm.More, "availability filtering cannot leak old matches");
        clock.Seconds = 61;
        await Search(jack);
        check(vm.Tracker is { Requests: 6, CacheHits: 0 }, "cache hits do not extend the one-minute lifetime");
        await Search(jack, refresh: true);
        check(vm.Tracker is { Requests: 6, CacheHits: 0 }, "manual refresh bypasses the cache");
        vm.Config.SetToken("test-cache-key-rotation");
        await Search(jack);
        check(vm.Tracker is { Requests: 6, CacheHits: 0 }, "credential changes invalidate previous snapshots");
        // The 4K request includes patterns=jack. Unlike the mixed 7K
        // candidates above, each returned set must have that primary pattern.
        var mixed = source.IsJack;
        source.IsJack = _ => true;
        await Search(jack with { Keys = 4 });
        check(vm.Tracker is { Requests: 6, CacheHits: 0, Matched: 288 } && vm.Remote.All(c => c.Keys == 4),
            "4K primary query is distinct from 7K");
        await Search(jack with { Keys = 4, Strength = new(80) });
        check(vm.Tracker is { Requests: 6, CacheHits: 0 }, "4K detail requirements cannot reuse a summary snapshot");
        source.IsJack = mixed;
        await Search(jack with { Query = "Group", Stars = new(3, 5) });
        check(vm.Tracker is { Requests: 6, CacheHits: 0 }, "keyword and server range changes fetch a new snapshot");
        await Search(jack);
        check(vm.Tracker is { Requests: 6, CacheHits: 0 }, "least recently used search evicted at capacity");
        var partial = new Catalog(160) { FailAt = 2 };
        await vm.Search(jack, "Mania Tracker", all: true, catalogOverride: partial);
        partial.FailAt = -1;
        await vm.Search(jack, "Mania Tracker", all: true, catalogOverride: partial);
        check(vm.Tracker is { CacheHits: 2, Requests: 2, PageCount: 7 } && partial.Requests.SequenceEqual([0,1,2,2,3]),
            "failed batches are not cached, valid batches survive an interrupted search");
        var direct = new Catalog(160);
        await vm.Search(new(), "Mania Tracker", catalogOverride: direct);
        await vm.GoToTracker(6);
        await vm.Search(new(), "Mania Tracker", catalogOverride: direct);
        await vm.GoToTracker(6);
        check(vm.Tracker is { CacheHits: 2, Requests: 0, PageCount: 7, Current: 6 } &&
            direct.Requests.SequenceEqual([0,3]), "sparse direct jumps reuse only the visited batches");
        await vm.Search(jack, "Mania Tracker", all: true, catalogOverride: direct);
        check(direct.Requests.SequenceEqual([0,3,1,2]) && vm.Tracker is { Matched: 160, PageCount: 7 },
            "a local filter after a direct jump fills only missing batches");
    }
    static byte[] SearchPage(int page, int total, int missing = -1)
    {
        const int size = TrackerPages.BatchSize;
        int start = (page - 1) * size;
        var sets = Enumerable.Range(start + 1, Math.Min(total - start, size)).Select(id => new
        {
            beatmapsetId = id,
            beatmaps = new[] { new { beatmapId = id * 10, keyCount = 7, stars = id == missing ? 3 : 6.5,
                bpm = 180, od = 8, length = 120, status = "ranked", dan = new { value = 7.5 }, patterns = new[] { "jack" } } }
        });
        return JsonSerializer.SerializeToUtf8Bytes(new { page, pageSize = size, total, sets });
    }

    sealed class PausedBody(byte[] bytes, Task release) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position == 0) buffer = buffer[..((int)Length / 2)];
            else await release.WaitAsync(ct);
            return await base.ReadAsync(buffer, ct);
        }
    }

    static async Task CheckIncoming(Store store, Action<bool, string> check)
    {
        var bytes = SearchPage(1, 96);
        var expected = TrackerCatalog.Parse(bytes).Maps;
        var prefix = TrackerCatalog.ReadPrefix(bytes.AsSpan(0, bytes.Length / 2));
        check(prefix.Count is > 0 and < 48 && prefix.Select(c => c.Id).SequenceEqual(expected.Take(prefix.Count).Select(c => c.Id)),
            "a split response previews only complete groups in server order");
        check(TrackerCatalog.ReadPrefix(SearchPage(2, 96)).Count == 0 &&
            TrackerCatalog.ReadPrefix("""{"page":1,"pageSize":48,"total":3,"sets":[{"beatmapsetId":2,"beatmaps":[{"beatmapId":1}]},"""u8).Count == 1 &&
            TrackerCatalog.ReadPrefix("""{"page":1,"pageSize":48,"total":2,"sets":[{"beatmapsetId":1},{"beatmapsetId":1}]}"""u8).Count == 0,
            "prefix parser accepts an unfinished array but rejects wrong pages and duplicate groups");
        foreach (var (preload, truncate) in new[] { (false, false), (false, true), (true, false) })
        {
            var vm = new Session(store);
            vm.Config.SetToken("fixture");
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var visible = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int requests = 0;
            var catalog = new TrackerCatalog("fixture")
            {
                FetchPage = async (_, _, ct, onPause) =>
                {
                    Interlocked.Increment(ref requests);
                    using var stream = new PausedBody(bytes, release.Task);
                    var body = await Net.ReadBody(stream, 12000000, ct, onPause);
                    return truncate ? body[..^1] : body;
                }
            };
            var filter = new Filter { Include = ["Jack"] };
            vm.Changed += () =>
            {
                if (vm.Tracker is { Incoming: not null }) visible.TrySetResult();
            };
            if (preload) _ = vm.PrepareTracker(filter, catalog);
            var submitted = vm.Search(filter, "Mania Tracker", catalogOverride: catalog);
            try
            {
                await visible.Task.WaitAsync(TimeSpan.FromSeconds(3));
                check(vm.Tracker is { Loaded: 0, Matched: 0, Cache.Batches.Count: 0 } && !submitted.IsCompleted &&
                    vm.TrackerPreviewBatches().Single().Maps.Count == prefix.Count && vm.Remote.Count == 0,
                    $"slow {(preload ? "prepared" : "direct")} response can preview before the second read, without committing");
            }
            finally { release.TrySetResult(); }
            await submitted;
            check(vm.TrackerPreviewBatches().Length == 0 && requests == 1 && (truncate
                ? vm.SearchInterrupted && vm.Tracker is { Loaded: 0, Cache.Batches.Count: 0 }
                : vm.Tracker is { Loaded: 1, Matched: 48, Cache.Batches.Count: 1 } && vm.Remote.Count == 48),
                truncate ? "truncated response leaves no partial page or cache" : "final validated batch replaces preview exactly once");
        }
    }

    static async Task CheckStartup(Store store, Action<bool, string> check)
    {
        var settings = new Settings { Source = "Mania Tracker", PreferredKeys = 7, PrefetchTrackerOnStartup = true };
        settings.SetToken("fixture");
        int attempts = 0;
        string? requested = null;
        var vm = new Session(store)
        {
            NewTracker = (key, retry) => new(key, retry)
            {
                FetchPage = (url, _, _, _) =>
                {
                    requested = url;
                    if (Interlocked.Increment(ref attempts) == 1) throw new TaskCanceledException("timeout");
                    return Task.FromResult(SearchPage(1, 96));
                }
            }
        };
        foreach (var skip in new[] { settings with { Source = "公开目录" }, settings with { Secret = "" },
                     settings with { PrefetchTrackerOnStartup = false }, settings with { HiddenSidebar = ["filters"] } })
        {
            vm.Config = skip;
            await vm.PrepareTrackerStartup();
        }
        check(attempts == 0, "startup requires opt-in, Tracker as source, a key and visible filters");
        vm.Config = settings;
        vm.Applied = new Filter { Query = "never transmit", Stars = new(3, 5), Include = ["Jack"] };
        await vm.PrepareTrackerStartup();
        check(attempts == 1 && requested == TrackerCatalog.SearchUrl(new Filter { Keys = 7 }, 0) &&
            vm.Notice == "" && vm.ActiveSource == "" && vm.Tracker == null && !vm.SearchInterrupted,
            "startup sends only the preferred key count, without retries, keywords, presets or errors on the home page");
        await vm.Search(new Filter { Keys = 7 }, "Mania Tracker");
        check(attempts == 2 && vm.Tracker is { Requests: 1, Matched: 48 } && !vm.SearchInterrupted,
            "a failed startup request still permits a normal first search");
        var clock = new Clock();
        var expiry = new Session(store) { Config = settings, NewTracker = vm.NewTracker, TrackerCache = new(clock) };
        await expiry.PrepareTrackerStartup();
        clock.Seconds = 60;
        await expiry.Search(new(), "Mania Tracker");
        check(attempts == 4 && expiry.Tracker is { Requests: 1, CacheHits: 0 }, "stale startup data cannot override a fresh first page");
    }

    static async Task CheckPreparation(Store store, Action<bool, string> check)
    {
        var clock = new Clock();
        var vm = new Session(store) { TrackerCache = new(clock) };
        vm.Config.SetToken("fake");
        var source = new Catalog(96);
        var filter = new Filter { Query = "Group" };
        vm.Selected.Add("keep");
        await vm.PrepareTracker(filter, source);
        await vm.PrepareTracker(filter, source);
        check(!vm.Searching && vm.Tracker == null && vm.Selected.SetEquals(["keep"]) &&
            source.Requests.SequenceEqual([0]), "typing prepares a single hidden batch and keeps the current selection");
        clock.Seconds = 50;
        await vm.Search(filter with { Include = ["Jack"] }, "Mania Tracker", catalogOverride: source);
        check(vm.Tracker is { CacheHits: 1, Requests: 0, Matched: 48 } && vm.Selected.Count == 0 &&
            source.Requests.Count == 1, "submission reuses prepared candidates with the final local filter");
        await vm.PrepareTracker(filter, source);
        check(source.Requests.Count == 1, "recently submitted searches do not need preloading again");
        clock.Seconds = 61;
        await vm.Search(filter, "Mania Tracker", catalogOverride: source);
        check(source.Requests.Count == 2, "a prepared result starts aging before the user submits it");
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.WaitAtFirstBatch = waiting.Task;
        var next = filter with { Query = "Group 1" };
        var preparing = vm.PrepareTracker(next, source);
        var submitted = vm.Search(next, "Mania Tracker", catalogOverride: source);
        check(vm.Searching && !submitted.IsCompleted, "the submitted search joins an outstanding request");
        waiting.SetResult();
        await Task.WhenAll(preparing, submitted).WaitAsync(TimeSpan.FromSeconds(3));
        check(source.Requests.Count == 3 && vm.Tracker is { Requests: 0, CacheHits: 1 },
            "preparing and submitting together cost one request");
        var old = next with { Query = "Group 2" };
        source.WaitAtFirstBatch = new TaskCompletionSource().Task;
        preparing = vm.PrepareTracker(old, source);
        submitted = vm.Search(old, "Mania Tracker", catalogOverride: source);
        vm.CancelSearch();
        await Task.WhenAll(preparing, submitted).WaitAsync(TimeSpan.FromSeconds(3));
        check(vm.SearchInterrupted && !vm.Remote.Any() && vm.Tracker is { Requests: 0, Loaded: 0 },
            "stop cancels an adopted request without a fallback or stale result");
        source.WaitAtFirstBatch = null;
        source.FailAt = 0;
        await vm.PrepareTracker(old, source);
        check(!vm.Searching && vm.SearchInterrupted && !vm.Remote.Any(), "background errors do not replace the displayed state");
        source.FailAt = -1;
        await vm.Search(old, "Mania Tracker", catalogOverride: source);
        check(vm.Tracker is { Requests: > 0, CacheHits: 0 } && !vm.SearchInterrupted,
            "failed preparation falls back to an ordinary search");
        var other = new Catalog(16);
        await vm.PrepareTracker(next, other);
        await vm.Search(next, "Mania Tracker", catalogOverride: other, refresh: true);
        check(other.Requests.Count == 2 && vm.Tracker?.CacheHits == 0, "Shift refresh bypasses a prepared batch");
        await vm.PrepareTracker(old, other);
        vm.Config.SetToken("rotated");
        await vm.Search(old, "Mania Tracker", catalogOverride: other);
        check(other.Requests.Count == 4 && vm.Tracker?.CacheHits == 0, "a credential change discards an unsubmitted batch");
        await vm.PrepareTracker(new Filter { Keys = 4, Strength = new(60) }, other);
        vm.Config.PrefetchTracker = false;
        await vm.PrepareTracker(filter, other);
        check(other.Requests.Count == 4, "no speculative detail charges or prefetch when disabled");
    }

    static async Task CheckPreview(Store store, Action<bool, string> check)
    {
        var clock = new Clock();
        var vm = new Session(store) { TrackerCache = new(clock) };
        var source = new PaginationTests.Catalog(96) { IsJack = i => i % 2 == 1 };
        await vm.Search(new(), "Mania Tracker", catalogOverride: source);
        vm.Index.MarkInstalled(1, 11, 7);
        vm.Index.MarkInstalled(1, 12, 7);
        var filter = new Filter { Query = "Group 1", Include = ["Jack"], SkipOwned = true };
        var expected = vm.Remote.Select(vm.Index.Enrich).Where(filter.Match).Select(c => c.Set).Distinct().ToArray();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.WaitAtFirstBatch = hold.Task;
        async Task<int[]> Peek(bool refresh = false)
        {
            var search = vm.Search(filter, "Mania Tracker", catalogOverride: source, refresh: refresh);
            var matches = TrackerPages.PreviewMatches(vm.TrackerPreviewBatches(), vm.Applied, vm.Index).ToList();
            if (!matches.All(filter.Match) || vm.Remote.Count != 0 || vm.Source("Mania Tracker").Any() ||
                vm.Tracker is not { Loaded: 0, Matched: 0, CacheHits: 0 } || vm.Selected.Count > 0)
                throw new Exception("Preview leaked into results");
            vm.CancelSearch();
            await search;
            if (vm.TrackerPreviewBatches().Length > 0) throw new Exception("Preview survived cancellation");
            return matches.Select(c => c.Set).ToArray();
        }
        check(expected.Length > 0 && !expected.Contains(1) && (await Peek()).SequenceEqual(expected),
            "instant preview checks new words, current ownership and tags once per set without committing a page");
        check((await Peek(true)).Length == 0, "forced refresh bypasses previews");
        check((await Peek()).Length == expected.Length, "stopping a preview does not discard its original source");
        clock.Seconds = 60;
        check((await Peek()).Length == 0, "previews expire without extending the one-minute cache");
        hold.SetResult();
        await vm.Search(new(), "Mania Tracker", catalogOverride: source);
        source.WaitAtFirstBatch = new TaskCompletionSource().Task;
        vm.Config.SetToken("replacement-fixture");
        check((await Peek()).Length == 0, "credential changes hide any earlier preview");
    }

    static async Task CheckFastSearch(Store store, Action<bool, string> check)
    {
        static int PageNumber(string url) => int.Parse(System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)["page"]!);
        var vm = new Session(store);
        var ranges = new Filter { Keys = 7, Stars = new(6, 9), Bpm = new(160, 220), Seconds = new(90, 180),
            Od = new(7, 9), Dan = new(7, 8), Status = ["Ranked"] };
        var source = new TrackerCatalog("fixture")
        {
            FetchPage = (url, _, _, _) => Task.FromResult(SearchPage(PageNumber(url), 5000))
        };
        await vm.Search(ranges, "Mania Tracker", catalogOverride: source);
        check(vm.Tracker is { Requests: 1, PageCount: 209, Counting: false } && vm.More,
            "Tracker range search publishes all 209 page numbers after one request");
        await vm.GoToTracker(208);
        check(vm.Tracker is { Requests: 2, Current: 208 } && vm.Tracker.PageSets().SetEquals(Enumerable.Range(4993, 8)),
            "Tracker range search jumps to the last page without reading intervening batches");
        await vm.Search(ranges with { Include = ["Jack"] }, "Mania Tracker", catalogOverride: source);
        check(vm.Tracker is { CacheHits: 1, Requests: 0, Matched: 48, PageCount: 0 } && vm.More,
            "a cached range supplies the first pattern page without fetching the rest");
        await vm.Search(vm.Applied, "Mania Tracker", append: true, all: true);
        check(vm.Tracker is { CacheHits: 2, Requests: 103, Matched: 5000, PageCount: 209 } && !vm.More,
            "adding a local pattern reads only the missing range batches");
        var inconsistent = new TrackerCatalog("fixture")
        {
            FetchPage = (url, _, _, _) => Task.FromResult(SearchPage(PageNumber(url), 49, missing: 1))
        };
        await vm.Search(ranges, "Mania Tracker", catalogOverride: inconsistent);
        check(vm.Tracker is { Filtered: true, Requests: 1, Matched: 47, PageCount: 0 },
            "first batch mismatch switches to on-demand filtering without scanning the rest");
        await vm.Search(vm.Applied, "Mania Tracker", append: true, all: true);
        check(vm.Tracker is { Requests: 2, Matched: 48, PageCount: 2 } && vm.Tracker.PageSets().Min() == 2,
            "a first batch with a locally rejected group falls back to a full count");
        check(new TrackerPages(source, ranges with { SkipOwned = true }).Filtered &&
            new TrackerPages(source, ranges with { Status = ["WIP"] }).Filtered &&
            new TrackerPages(source, ranges with { Keys = 5 }).Filtered &&
            new TrackerPages(source, ranges with { Query = "jack" }).Filtered &&
            new TrackerPages(source, ranges with { Ln = new(20) }).Filtered,
            "conditions that can remove whole groups locally still require counting");

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TrackerCatalog("fixture")
        {
            FetchPage = async (url, _, ct, _) =>
            {
                int page = PageNumber(url);
                if (page == 2) await release.Task.WaitAsync(ct);
                if (page == 3) third.TrySetResult();
                return SearchPage(page, 150);
            }
        };
        var jack = new Filter { Include = ["Jack"] };
        var search = vm.Search(jack, "Mania Tracker", all: true, catalogOverride: delayed);
        await third.Task.WaitAsync(TimeSpan.FromSeconds(5));
        check(vm.Tracker is { Loaded: 1, Requests: 3, Matched: 48, PageCount: 0 } && vm.Tracker.Cache?.Batches.Count == 1,
            "at most one batch ahead, no out-of-order results or premature caching");
        vm.CancelSearch();
        await search.WaitAsync(TimeSpan.FromSeconds(5));
        check(vm.Tracker is { Loaded: 1, FirstMissing: 1, PageCount: 0 } && vm.SearchInterrupted,
            "stop discards the unvalidated lookahead");
        release.SetResult();
        await vm.Search(jack, "Mania Tracker", true, true);
        check(vm.Tracker is { Loaded: 4, Matched: 150, PageCount: 7 } &&
            vm.Remote.Select(c => c.Set).SequenceEqual(Enumerable.Range(1, 150)),
            "a resumed count commits batches in server order through the partial tail");

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool cancelled = false;
        var malformed = new TrackerCatalog("fixture")
        {
            FetchPage = async (url, _, ct, _) =>
            {
                int page = PageNumber(url);
                if (page == 2)
                {
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                    return SearchPage(1, 144);
                }
                if (page == 3)
                {
                    started.SetResult();
                    try { await Task.Delay(Timeout.Infinite, ct); }
                    finally { cancelled = ct.IsCancellationRequested; }
                }
                return SearchPage(page, 144);
            }
        };
        await vm.Search(jack, "Mania Tracker", all: true, catalogOverride: malformed).WaitAsync(TimeSpan.FromSeconds(6));
        check(cancelled && vm.Notice.Contains("页码") && vm.Tracker is { Loaded: 1, FirstMissing: 1 } &&
            vm.Tracker.Cache?.Batches.Count == 1, "a bad response cancels the pending read and retains the original error");

        var gate = new Net.RequestGate();
        check(gate.DelayOrReserve(0, 500, 1) == 0 && gate.DelayOrReserve(200, 500, 1) == 300,
            "overlapping reads respect Tracker spacing");
        gate.BackOff(2000);
        gate.BackOff(1000);
        check(gate.DelayOrReserve(500, 500, 1) == 1500 && gate.DelayOrReserve(2000, 1150, 50) == 0 &&
            gate.DelayOrReserve(3150, 1150, 7) == 0 && gate.DelayOrReserve(4300, 500, 1) == 56700 &&
            gate.DelayOrReserve(61000, 500, 1) == 0 && gate.DelayOrReserve(61500, 500, 1) == 1500,
            "Retry-After never shortens another backoff and details share the rolling budget at send time");
    }

    static async Task CheckOnDemand(Store store, Action<bool, string> check)
    {
        var vm = new Session(store);
        var jack = new Filter { Include = ["Jack"] };
        var dense = new Catalog(5500) { FailAt = 1 };
        await vm.Search(jack, "Mania Tracker", catalogOverride: dense);
        check(!vm.Searching && !vm.SearchInterrupted && vm.More && vm.Notice == "" && dense.Requests.SequenceEqual([0]) &&
            vm.Tracker is { PageCount: 0, Loaded: 1, Matched: 48, Current: 0 } && vm.Tracker.PageSets().Count == 24,
            "filtered search stops as soon as page one is ready, even with 5000 candidates");
        var tracker = vm.Tracker!;
        vm.Selected.Add(vm.Remote[0].Key);
        await vm.GoToTracker(1);
        check(dense.Requests.SequenceEqual([0]) && tracker.PageSets().SetEquals(Enumerable.Range(25, 24)),
            "the rest of a loaded batch is immediately browsable");
        await vm.GoToTracker(2);
        check(vm.SearchInterrupted && vm.RetryPage == 2 && tracker.Current == 1 && vm.Selected.Count == 1,
            "failed on-demand navigation retains selection and the last good page");
        dense.FailAt = -1;
        await vm.GoToTracker(2);
        check(dense.Requests.SequenceEqual([0,1,1]) && tracker.PageSets().SetEquals(Enumerable.Range(49, 24)) &&
            vm.RetryPage == null && !vm.SearchInterrupted, "retry loads only the missing page");
        await vm.GoToTracker(10);
        check(tracker.Current == 10 && tracker.Loaded == 6 && tracker.PageCount == 0 &&
            tracker.PageSets().SetEquals(Enumerable.Range(241, 24)), "jump to an unseen page reads only through its matches");
        await vm.GoToTracker(0);
        await vm.GoToTracker(10);
        check(dense.Requests.Count == 7 && vm.Selected.Count == 1, "returning to a page uses the loaded groups");

        var sparse = new Catalog(5000) { IsJack = id => id > 144 };
        await vm.Search(jack, "Mania Tracker", catalogOverride: sparse);
        check(!vm.SearchInterrupted && vm.More && vm.Tracker is { Loaded: 3, Matched: 0, PageCount: 0 },
            "a sparse filter pauses after three fresh batches without reporting a final empty result");
        await vm.GoToTracker(0);
        check(vm.Tracker is { Loaded: 4, Current: 0 } && vm.Tracker.PageSets().SetEquals(Enumerable.Range(145, 24)),
            "continue a sparse search from the first unread batch");
        await vm.Search(jack, "Mania Tracker", catalogOverride: sparse);
        check(vm.Tracker is { CacheHits: 4, Requests: 0 } && sparse.Requests.Count == 4,
            "cached batches cost no network budget when replaying a sparse search");

        var tail = new Catalog(170) { IsJack = id => id <= 11 || id >= 145 };
        await vm.Search(jack, "Mania Tracker", catalogOverride: tail);
        check(vm.Tracker is { Current: 0, Matched: 11, PageCount: 0 } && vm.More, "a partial page is usable");
        await vm.GoToTracker(0);
        check(vm.Tracker is { Current: 0, Matched: 37, PageCount: 2 } &&
            vm.Tracker.PageSets().SetEquals(Enumerable.Range(1, 11).Concat(Enumerable.Range(145, 13))),
            "continuing fills the partial page and skips empty candidate batches");
        await vm.GoToTracker(1);
        check(vm.Tracker!.PageSets().SetEquals(Enumerable.Range(158, 13)), "a short final page remains reachable");

        var skinny = new Catalog(5000) { IsJack = id => id <= 30 || id > 192 };
        await vm.Search(jack, "Mania Tracker", catalogOverride: skinny);
        await vm.GoToTracker(1);
        var six = vm.Tracker!.PageSets();
        await vm.GoToTracker(0);
        await vm.GoToTracker(1);
        check(six.Count == 6 && vm.Tracker.PageSets().SetEquals(six) && skinny.Requests.SequenceEqual([0,1,2,3]),
            "a previously visited partial page opens immediately without reading ahead");
        await vm.GoToTracker(1);
        check(vm.Tracker.PageSets().Count == 24 && six.IsSubsetOf(vm.Tracker.PageSets()) && skinny.Requests.Count == 5,
            "explicitly continuing a partial page reads more without losing earlier sets");

        var holes = AlternatingPages();
        await vm.Search(jack, "Mania Tracker", catalogOverride: holes);
        await vm.GoToTracker(7);
        check(vm.Tracker is { Current: 7, Loaded: 5, PageCount: 0 } &&
            vm.Tracker.PageSets().SetEquals(Enumerable.Range(193, 24)), "on-demand jump skips a hole");
        await vm.GoToTracker(8);
        check(vm.Tracker is { Current: 8, Loaded: 6, PageCount: 10 } &&
            vm.Tracker.PageSets().SetEquals(Enumerable.Range(241, 24)), "next crosses the second hole and finalizes the count");
        var last = new Catalog(96) { IsJack = id => id <= 24 };
        await vm.Search(jack, "Mania Tracker", catalogOverride: last);
        await vm.GoToTracker(1);
        check(vm.Tracker is { Current: 0, Matched: 24, PageCount: 1 } && !vm.More && !vm.SearchInterrupted,
            "no later matches keeps the real last page without a phantom page or error");

        var four = new Catalog(5000);
        var primary = jack with { Keys = 4, Role = "主键型" };
        await vm.Search(primary, "Mania Tracker", catalogOverride: four);
        await vm.GoToTracker(208);
        check(vm.Tracker is { Current: 208, PageCount: 209 } && four.Requests.SequenceEqual([0,104]),
            "a single 4K primary pattern uses server pages");
        check(new TrackerPages(four, primary with { Role = "次要键型" }).Filtered &&
            new TrackerPages(four, primary with { Strength = new(70) }).Filtered &&
            new TrackerPages(four, primary with { Include = ["Jack", "Stream"] }).Filtered &&
            new TrackerPages(four, primary with { Keys = 7 }).Filtered,
            "secondary, strength, multiple and 7K patterns still need matching");
    }

    public static async Task Run(Store store, Action<bool, string> check)
    {
        await CheckOnDemand(store, check);
        await CheckCache(store, check);
        await CheckStartup(store, check);
        await CheckPreparation(store, check);
        await CheckIncoming(store, check);
        await CheckPreview(store, check);
        await CheckFastSearch(store, check);
        var source = new Catalog(5301);
        var pages = new TrackerPages(source, new());
        await pages.GoTo(0, default);
        check(pages.Total == 5000 && pages.Capped && pages.PageCount == 209, "capped set count determines 209 display pages");
        var first = pages.PageSets();
        await pages.GoTo(1, default);
        check(first.Count == 24 && pages.PageSets().Count == 24 && !first.Overlaps(pages.PageSets()) && source.Requests.Count == 1,
            "pair of 24-set pages in one request");
        await pages.GoTo(208, default);
        check(pages.PageSets().SetEquals(Enumerable.Range(4993, 8)) && source.Requests.SequenceEqual(new[]{0,104}),
            "direct jump to final eight sets");
        await pages.GoTo(0, default);
        check(source.Requests.Count == 2, "cached back navigation");
        source.FailAt = 0;
        await pages.GoTo(1, default);
        check(source.Requests.Count == 2 && pages.PageSets().SetEquals(Enumerable.Range(25, 24)),
            "visited pages remain available offline until a new search");
        try { await pages.GoTo(209, default); throw new Exception("out of bounds"); }
        catch (ArgumentOutOfRangeException) { check(source.Requests.Count == 2 && pages.Current == 1, "range check before network"); }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { await pages.GoTo(2, cancel.Token); throw new Exception("not cancelled"); }
        catch (OperationCanceledException) { check(pages.Current == 1 && source.Requests.Count == 2, "cancel keeps prior page"); }
        foreach (int n in new[] {0, 1, 24, 25, 48, 49, 5000})
        {
            var p = new TrackerPages(new Catalog(n),new());
            await p.GoTo(0, default);
            await p.GoTo(p.PageCount - 1, default);
            check(p.PageSets().Count == (n == 0 ? 0 : 1 + (n-1)%24) && !p.Capped, "set count boundary " + n);
        }
        var vm = new Session(store);
        var data = new Catalog(137);
        var filter = new Filter();
        await vm.Search(filter,"Mania Tracker",catalogOverride:data);
        vm.Results = vm.Remote.ToList();
        vm.Select(0,false,false);
        var selectedKey = vm.Results[0].Key;
        data.FailAt = 2;
        await vm.GoToTracker(5);
        check(vm.Tracker!.Current == 0 && vm.RetryPage == 5 && vm.Selected.Contains(selectedKey) && !vm.Searching,
            "failed jump keeps page and selection");
        data.FailAt = -1;
        await vm.GoToTracker(5);
        check(vm.Tracker.Current == 5 && vm.RetryPage == null && vm.More && vm.Tracker.FirstMissing == 1,
            "retry recovers with intermediate gap");
        data.MismatchAt = 1;
        await vm.GoToTracker(3);
        check(vm.Tracker.Current == 5 && vm.RetryPage == 3 && vm.More, "reject mismatched response");
        data.MismatchAt = -1;
        await vm.Search(filter,"Mania Tracker",true,true);
        check(!vm.More && vm.Remote.Select(c=>c.Set).Distinct().Count() == 137 &&
            vm.Remote.DistinctBy(c=>c.Key).Count() == vm.Remote.Count && vm.Tracker.Current == 5 && vm.Selected.Contains(selectedKey),
            "load all after random jump covers all intervening batches");
        vm.Results = vm.Remote.ToList();
        vm.Pick(100,true);
        check(vm.Selected.Count == 100 && vm.Results.Where(m=>vm.Selected.Contains(m.Key)).DistinctBy(m=>m.SetKey).Count()==100,
            "pick across batches");
        vm.Select(1,false,false);
        vm.Select(7,true,false,new[]{1,4,7});
        check(vm.Selected.Count == 3, "shift selects displayed indexes only");
        await vm.Search(new(){ Keys=4 },"Mania Tracker",catalogOverride:new Catalog(24));
        check(vm.Selected.Count==0 && vm.Tracker!.PageCount==1 && vm.Remote.All(m=>m.Keys==4), "fresh query resets stale totals and selection");
        var partial = new Catalog(160){CancelAt=2};
        await vm.Search(filter,"Mania Tracker",catalogOverride:partial);
        await vm.Search(filter,"Mania Tracker",true,true);
        check(vm.More && vm.Tracker!.Loaded==2 && vm.Tracker.FirstMissing==2 && !vm.Searching, "interrupted bulk read is resumable");
        partial.CancelAt=-1;
        await vm.Search(filter,"Mania Tracker",true,true);
        check(!vm.More && partial.Requests.SequenceEqual(new[]{0,1,2,2,3}), "resume only fills gaps");
        var jack = new Filter { Include = ["Jack"] };
        // Raw pages 8 and 10 are empty. Page 9 and the tail both contain matches.
        var holes = AlternatingPages();
        await vm.Search(jack, "Mania Tracker", all: true, catalogOverride: holes);
        var filtered = vm.Tracker!;
        check(filtered.PageCount == 10 && !vm.More && holes.Requests.SequenceEqual([0,1,2,3,4,5]),
            "search publishes the complete filtered page count before navigation");
        foreach (int page in new[] { 6, 7, 6, 1, 10 })
        {
            await vm.GoToTracker(page - 1);
            check(filtered.Current == page - 1 && filtered.PageCount == 10 && filtered.Matched == 220 &&
                holes.Requests.Count == 6, $"filtered page {page} keeps a fixed total without fetching");
        }
        await vm.GoToTracker(7);
        check(filtered.Current == 7 && filtered.PageSets().SetEquals(Enumerable.Range(193, 24)),
            "filtered page 8 takes the matches from raw page 9");
        await vm.GoToTracker(8);
        check(filtered.Current == 8 && filtered.PageSets().SetEquals(Enumerable.Range(241, 24)),
            "next skips raw page 10 without repeating a set");
        await vm.GoToTracker(9);
        check(!vm.More && filtered.PageCount == 10 && filtered.PageSets().SetEquals(Enumerable.Range(265, 4)),
            "final filtered page count excludes empty groups");
        await vm.GoToTracker(7);
        check(holes.Requests.SequenceEqual([0,1,2,3,4,5]) && filtered.PageSets().SetEquals(Enumerable.Range(193, 24)),
            "previous filtered pages retain their groups without more requests");
        var sparse = new Filter { Include = ["Chordjack"] };
        await vm.Search(sparse, "Mania Tracker", catalogOverride: new Catalog(100));
        check(!vm.Remote.Any(sparse.Match) && vm.Tracker!.PageCount == 1 && !vm.More && vm.Tracker.PageSets().Count == 0,
            "exhausting an empty search leaves a single empty state");

        var delayed = new Catalog(5200) { IsJack = id => id > 144, CancelAt = 3 };
        await vm.Search(jack, "Mania Tracker", all: true, catalogOverride: delayed);
        var pending = vm.Tracker!;
        check(pending is { Counting: true, Capped: true, PageCount: 0, Matched: 0, Loaded: 3 },
            "paused sparse query does not advertise an incomplete count");
        delayed.CancelAt = -1;
        await vm.Search(jack, "Mania Tracker", true, true);
        check(pending.Current == 0 && pending.PageSets().SetEquals(Enumerable.Range(145, 24)) &&
            pending.PageCount == 203 && pending.Matched == 4856 && delayed.Requests.Count == 106,
            "resumed count includes the last partial batch and starts at the first hit");

        var interrupted = new Catalog(230) { IsJack = id => id <= 24 || id > 192, FailAt = 2 };
        await vm.Search(jack, "Mania Tracker", all: true, catalogOverride: interrupted);
        var resumable = vm.Tracker!;
        vm.Selected.Add(vm.Remote[0].Key);
        check(resumable is { Current: 0, Loaded: 2, PageCount: 0 } && vm.More && vm.Notice.Contains("offline"),
            "failed count retains the successful batches without claiming a final total");
        interrupted.FailAt = -1;
        interrupted.CancelAt = 3;
        await vm.Search(jack, "Mania Tracker", true, true);
        check(resumable is { Current: 0, Loaded: 3, PageCount: 0 } && vm.Selected.Count == 1 && !vm.Searching,
            "cancelled count retains the previous page and selection");
        interrupted.CancelAt = -1;
        await vm.Search(jack, "Mania Tracker", true, true);
        await vm.GoToTracker(1);
        check(resumable.PageSets().SetEquals(Enumerable.Range(193, 24)) && vm.RetryPage == null &&
            interrupted.Requests.SequenceEqual([0,1,2,2,3,3,4]), "retry resumes at first unread batch");

        var skip = new Filter { SkipOwned = true };
        vm.Index = LibraryIndex.Create(Enumerable.Range(10, 24).Select(id =>
            new Chart { Id = id * 10 + 1, Set = id, Keys = 7, Owned = true }));
        await vm.Search(skip, "Mania Tracker", all: true, catalogOverride: new Catalog(49));
        var owned = vm.Tracker!;
        check(owned.PageSets().SetEquals(Enumerable.Range(1, 9).Concat(Enumerable.Range(34, 15))),
            "local ownership removes whole sets before slicing pages");
        await vm.GoToTracker(1);
        check(owned.PageSets().SetEquals([49]) && owned.Matched == 25, "last matching set remains reachable");
        vm.Index.MarkInstalled(49, 491, 7);
        await vm.GoToTracker(0);
        await vm.GoToTracker(1);
        check(owned is { Matched: 25, Current: 1, PageCount: 2 } && owned.PageSets().SetEquals([49]),
            "library changes do not renumber a completed search");
        await vm.Search(skip, "Mania Tracker", all: true, catalogOverride: new Catalog(49));
        check(vm.Tracker is { Matched: 24, Current: 0, PageCount: 1 },
            "a new search refreshes ownership and computes a new total");

        var moved = new Catalog(160) { RepeatAt = 1 };
        await vm.Search(new(), "Mania Tracker", catalogOverride: moved);
        await vm.GoToTracker(3);
        check(vm.Tracker is { Current: 0, PageCount: 7, Loaded: 1 } && vm.RetryPage == 3 &&
            moved.Requests.SequenceEqual([0, 1]), "repeated Tracker response cannot renumber pages or trigger a full scan");
        moved.RepeatAt = -1;
        await vm.GoToTracker(3);
        check(vm.Tracker!.PageSets().SetEquals(Enumerable.Range(73, 24)) && vm.RetryPage == null,
            "retry reads the missing Tracker batch rather than a cached duplicate");

        bool wrongIds = true;
        var collisions = new CatalogPages(page =>
        {
            var ids = Enumerable.Range(1 + page * 48, 48).ToArray();
            var maps = ids.Select(id => new Chart { Set = id, Id = wrongIds ? id - 48 * page : id, Keys = 7 }).ToList();
            return new(maps, page == 0, Tracker: new(page + 1, 48, 96, false, ids));
        });
        await vm.Search(new(), "Mania Tracker", catalogOverride: collisions);
        await vm.GoToTracker(2);
        check(vm.Tracker is { Current: 0, Loaded: 1 } && vm.RetryPage == 2,
            "duplicate difficulty IDs under new group IDs cannot produce a blank page after deduplication");
        wrongIds = false;
        await vm.GoToTracker(2);
        check(vm.Tracker is { Current: 2, Loaded: 2 } && vm.Remote.Count == 96 && collisions.Requests.SequenceEqual([0,1,1]),
            "a conflicting batch is not cached and a corrected response can fill the page");

        vm.Index = new();
        var paused = new Catalog(50) { CancelAt = 1 };
        await vm.Search(skip, "Mania Tracker", all: true, catalogOverride: paused);
        vm.Index.MarkInstalled(1, 11, 7);
        vm.Index.MarkInstalled(2, 21, 7);
        paused.CancelAt = -1;
        await vm.Search(skip, "Mania Tracker", true, true);
        check(vm.Tracker is { Matched: 48, PageCount: 2 } && vm.Tracker.PageSets().Min() == 3,
            "resuming a count checks all batches against the same library before publishing");

        var firstRow = new Chart { Id = 11, Set = 1, Keys = 7 };
        var lastRow = firstRow with { Id = 21, Set = 2 };
        var overlap = new CatalogPages(page => page < 2 ? new([firstRow], true) : new([lastRow], false));
        await vm.Search(new(), "公开目录", all: true, catalogOverride: overlap);
        check(vm.Remote.SequenceEqual([firstRow, lastRow]) && !vm.More && overlap.Requests.SequenceEqual([0, 1, 2]),
            "one duplicate catalog batch does not hide later matches");
        var empty = new CatalogPages(page => page < 10 ? new([], true) : throw new IOException("runaway pagination"));
        await vm.Search(new(), "公开目录", all: true, catalogOverride: empty);
        check(empty.Requests.Count < 10 && vm.More && vm.Notice.Length > 0,
            "repeated empty catalog batches pause an automatic read without claiming completion");
        var late = new CatalogPages(_ => { vm.CancelSearch(); return new([firstRow], true); });
        await vm.Search(new(), "公开目录", catalogOverride: late);
        check(vm.Remote.Count == 0 && vm.RemotePage == 0 && vm.Notice.Contains("停止"),
            "late responses cannot replace results after stop");
    }
}
