namespace Mania;

/// <summary>
/// Total and BatchCount describe the server's candidates. Display pages contain
/// whole sets with at least one matching difficulty, in the order returned by Tracker.
/// </summary>
public sealed class TrackerPages(ICatalog catalog, Filter filter, Func<Chart, Chart>? enrich = null)
{
    public const int PageSize = 24;
    public const int BatchSize = PageSize * 2;
    const int Limit = 5000;
    sealed record LoadedBatch(Batch Data, List<Chart> Matches, int[] MatchingSets);
    readonly SortedDictionary<int, LoadedBatch> batches = new();
    readonly HashSet<int> seenSets = [];
    readonly Dictionary<int, int> setByDifficulty = [];
    int[] matchingSets = [];
    int furthestPage;
    internal TrackerSearchCache.Entry? Cache { get; init; }
    internal int CacheHits { get; private set; }
    internal int Requests { get; private set; }
    internal Batch? Incoming { get; private set; }
    internal bool CanShow(int page, bool allowPartial = false)
    {
        if (page < 0 || page >= AvailablePages || Loaded == 0) return false;
        if (!Filtered) return batches.ContainsKey(page / 2);
        // Returning to a partial page is local. Only an explicit "补齐本页"
        // on that page should spend another request budget.
        return allowPartial || !Counting || Matched >= (page + 1) * PageSize ||
            page != Current && page <= furthestPage;
    }
    internal bool PartialPage => Counting && Matched < (Current + 1) * PageSize;
    // This is only an input bound. It is never a filtered page count.
    internal int JumpLimit => Counting ? Pages(Total) : AvailablePages;

    public int Total { get; private set; }
    public bool Capped { get; private set; }
    public int Current { get; private set; }
    // Tracker already applies keys, stars, BPM, OD, length, numeric dan (on
    // supported key counts), exact statuses and single 4K primary patterns.
    // A 7K tag can also come from a secondary skill or local analysis.
    public bool Filtered { get; private set; } = NeedsLocalFilter(filter);
    static bool NeedsLocalFilter(Filter filter) => filter.Query.Length > 0 || filter.SkipOwned || filter.ReadyOnly ||
        filter.Include.Length > 0 && TrackerCatalog.FourMainQuery(filter) == null ||
        filter.Exclude.Length > 0 || filter.Strength.Active ||
        filter.From != "" || filter.Until != "" || filter.Ln.Active ||
        filter.Status.Any(s => s is not ("Ranked" or "Loved" or "Qualified" or "Graveyard")) ||
        filter.Dan.Active && filter.Keys is not (4 or 6 or 7);

    // Before the first batch is committed, local conditions can change
    // without interrupting a request for the very same server candidates.
    internal bool TryRefilterFirst(Filter input)
    {
        if (Loaded != 0 || catalog is not TrackerCatalog || Cache is not { Complete: false, Details: false } entry ||
            input.Keys is 4 or 0 && TrackerCatalog.NeedsFourDetails(input) ||
            entry.Url != TrackerCatalog.SearchUrl(input, 0)) return false;
        filter = input;
        Filtered = NeedsLocalFilter(input);
        return true;
    }
    public int Matched => matchingSets.Length;
    public int Checked => batches.Values.Sum(b => b.Data.Tracker!.SetIds.Length);
    public bool Counting => Filtered && More;
    public int AvailablePages => Pages(Filtered ? Matched : Total);
    // No partial count is a valid denominator, even if the search was paused.
    public int PageCount => Counting ? 0 : AvailablePages;
    static int Pages(int count) => Math.Max(1, (count + PageSize - 1) / PageSize);
    public int BatchCount => Math.Max(1, (Total + BatchSize - 1) / BatchSize);
    public int Loaded => batches.Count;
    public bool More => Loaded < BatchCount;
    public int FirstMissing => Enumerable.Range(0, BatchCount).FirstOrDefault(i => !batches.ContainsKey(i), -1);

    // A preview shows one matching difficulty per group. Apply today's library
    // and all local predicates even if the earlier search used different ranges.
    internal static IEnumerable<Chart> PreviewMatches(Batch[] candidates, Filter f, LibraryIndex index)
    {
        string? primary = TrackerCatalog.FourMainQuery(f);
        return candidates.SelectMany(b => b.Maps)
            .Where(c => c.Id > 0 && c.Set > 0 && (f.Keys == 0 || c.Keys == f.Keys) &&
                (primary == null || c.Main == primary) && (!c.MainFromSearch || c.Main == primary))
            .Select(index.Enrich).Where(f.Match).DistinctBy(c => c.Set).Take(PageSize);
    }

    public HashSet<int> PageSets()
    {
        if (Filtered) return matchingSets.Skip(Current * PageSize).Take(PageSize).ToHashSet();
        if (!batches.TryGetValue(Current / 2, out var item)) return [];
        return item.Data.Tracker!.SetIds.Skip(Current % 2 * PageSize)
            .Take(Math.Min(PageSize, Total - Current * PageSize)).ToHashSet();
    }

    // Keep one snapshot until the next search, including on back navigation.
    public List<Chart> Snapshot() => batches.Values.SelectMany(x => x.Data.Maps)
        .Where(c => c.Id > 0 && c.Set > 0).DistinctBy(c => c.Key).ToList();

    // Keep membership fixed for this search. The view still refreshes ownership
    // and availability, and bulk actions recheck the original candidates.
    internal IEnumerable<Chart> MatchingCharts() =>
        batches.Values.SelectMany(b => b.Matches).DistinctBy(c => c.Id);

    internal void ShowPage(int page)
    {
        if (page < 0 || page >= AvailablePages) throw new ArgumentOutOfRangeException(nameof(page));
        Current = page;
        furthestPage = Math.Max(furthestPage, page);
    }

    async Task Restore(TrackerSearchCache.Entry snapshot, CancellationToken ct)
    {
        // Re-filter once off the dispatcher, then publish the entire result in
        // one step. A cancelled restore cannot publish a partial denominator.
        var restored = await Task.Run(() => snapshot.Batches.Values.Select(batch =>
        {
            ct.ThrowIfCancellationRequested();
            return MatchBatch(batch);
        }).ToArray(), ct);
        ct.ThrowIfCancellationRequested();
        var meta = restored[0].Data.Tracker!;
        Total = Math.Min(meta.Total, Limit);
        Capped = meta.Capped || meta.Total > Limit;
        for (int i = 0; i < restored.Length; i++) batches.Add(i, restored[i]);
        CacheHits = restored.Length;
        matchingSets = restored.SelectMany(b => b.MatchingSets).Distinct().ToArray();
        Filtered |= Matched < Total;
    }

    public async Task GoTo(int page, CancellationToken ct, Action? progress = null, bool all = false)
    {
        if (page < 0 || page >= JumpLimit) throw new ArgumentOutOfRangeException(nameof(page));
        ct.ThrowIfCancellationRequested();
        if (Loaded == 0 && Cache is { Complete: true } snapshot)
        {
            await Restore(snapshot, ct);
            return;
        }
        if (all)
        {
            await FillRemaining(ct, progress);
            return;
        }
        if (CanShow(page))
        {
            ShowPage(page);
            return;
        }
        int before = Requests;
        if (!Filtered)
        {
            Commit(page / 2, await Read(page / 2, ct, progress), ct, page);
            if (!Filtered) { Current = page; return; }
        }

        // Normal browsing has a bounded cost even if the first matching set is
        // far away. A deliberate jump reads through the requested page only.
        int wanted = (page + 1) * PageSize;
        if (page > Current + 1)
            await FillRemaining(ct, progress, wanted);
        else
        {
            int budget = NeedsDetails ? 1 : 3;
            while (More && Matched < wanted)
            {
                int index = FirstMissing;
                if (Cache?.Batches.ContainsKey(index) != true)
                {
                    if (Requests - before >= budget) break;
                    if (Loaded > 0) progress?.Invoke();
                }
                Commit(index, await Read(index, ct, progress), ct);
            }
        }
        // Never move onto an empty page if no further set matched.
        ShowPage(Math.Min(page, AvailablePages - 1));
    }

    bool NeedsDetails => filter.Keys is 4 or 0 && TrackerCatalog.NeedsFourDetails(filter);

    internal async Task FillRemaining(CancellationToken ct, Action? progress = null, int wanted = int.MaxValue)
    {
        // The first response determines BatchCount. After that, overlap one
        // list request with the current one, but validate and publish in order.
        // Detail batches spend quota per difficulty and must stay serial.
        bool prefetch = catalog is TrackerCatalog && !NeedsDetails;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = new Queue<(int Index, Task<Batch> Read)>();
        int next = FirstMissing;
        try
        {
            while (More && Matched < wanted)
            {
                ct.ThrowIfCancellationRequested();
                // Avoid reaching past the target even when every candidate hits.
                int window = prefetch && wanted - Matched > BatchSize && Net.CanPrefetchTracker ? 2 : 1;
                while (next < BatchCount && pending.Count < window)
                {
                    int index = next++;
                    if (!batches.ContainsKey(index))
                        pending.Enqueue((index, Read(index, stop.Token)));
                }
                var (number, read) = pending.Dequeue();
                Commit(number, await read, ct);
                if (More && Matched < wanted && Cache?.Batches.ContainsKey(FirstMissing) != true) progress?.Invoke();
            }
        }
        finally
        {
            // A cancelled or malformed earlier batch leaves every later one
            // uncommitted. Observe the outstanding read before allowing retry.
            if (pending.TryDequeue(out var extra))
            {
                stop.Cancel();
                await ((Task)extra.Read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    public async Task FillNext(CancellationToken ct, Action? progress = null)
    {
        int gap = FirstMissing;
        if (gap >= 0) Commit(gap, await Read(gap, ct, progress), ct);
    }

    LoadedBatch MatchBatch(Batch batch)
    {
        var matches = batch.Maps.Where(c => c.Id > 0 && c.Set > 0 && filter.Match(enrich?.Invoke(c) ?? c)).ToList();
        var hitSets = matches.Select(c => c.Set).ToHashSet();
        return new(batch, matches, batch.Tracker!.SetIds.Where(hitSets.Contains).ToArray());
    }

    Task<Batch> Read(int index, CancellationToken ct, Action? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        if (Cache != null && Cache.Batches.TryGetValue(index, out var cached))
            return Task.FromResult(cached);
        Requests++;
        if (index == 0 && Loaded == 0 && progress != null && catalog is TrackerCatalog tracker)
            return ReadFirst(tracker, ct, progress);
        return Task.Run(() => catalog.Page(filter, index, ct), ct);
    }

    Task<Batch> ReadFirst(TrackerCatalog tracker, CancellationToken ct, Action progress)
    {
        var early = new TaskCompletionSource<Batch>(TaskCreationOptions.RunContinuationsAsynchronously);
        var original = filter;
        var full = Task.Run(() => tracker.Page(original, 0, ct, b => early.TrySetResult(b)), ct);
        return WithPreview(full, early.Task, ct, progress);
    }

    internal async Task<T> WithPreview<T>(Task<T> full, Task<Batch> early, CancellationToken ct, Action progress)
    {
        try
        {
            if (!full.IsCompleted && await Task.WhenAny(full, early) == early && !full.IsCompleted && !ct.IsCancellationRequested)
            {
                Incoming = await early;
                progress();
            }
            return await full;
        }
        finally { Incoming = null; }
    }

    void Commit(int index, Batch batch, CancellationToken ct, int? target = null)
    {
        ct.ThrowIfCancellationRequested();
        // A sparse cached batch may now conflict with a newly fetched neighbour.
        // Only put it back after checking it against the current search.
        bool cached = Cache?.Batches.Remove(index) == true;
        var meta = batch.Tracker ?? throw new InvalidDataException("缺少 Tracker 分页数据");
        if (meta.Number != index + 1 || meta.PageSize != BatchSize || meta.Total < 0 ||
            meta.SetIds.Length > BatchSize || meta.SetIds.Any(id => id <= 0))
            throw new InvalidDataException("Tracker 返回的页码或每页数量不匹配，请重新搜索");
        int total = Loaded == 0 ? Math.Min(meta.Total, Limit) : Total;
        int expected = Math.Min(total - index * BatchSize, BatchSize);
        if (expected < 0 || meta.SetIds.Length < expected || (target ?? Current) * PageSize >= total && (target ?? Current) > 0)
            throw new InvalidDataException("Tracker 结果已变化，请重新搜索");
        if (meta.SetIds.Length > expected)
        {
            meta = meta with { SetIds = meta.SetIds.Take(expected).ToArray() };
            var allowed = meta.SetIds.ToHashSet();
            batch = batch with { Maps = batch.Maps.Where(c => allowed.Contains(c.Set)).ToList(), Tracker = meta };
        }
        // Never replace an advertised direct page with a different page or start a
        // full scan in the middle of a jump. Leave the batch missing for retry.
        var ids = meta.SetIds.ToHashSet();
        if (ids.Count != expected ||
            ids.Count > 0 && ids.IsSubsetOf(seenSets) || !Filtered && ids.Overlaps(seenSets))
            throw new InvalidDataException("Tracker 返回了重复或错位的谱面组，请重试或重新搜索");
        // Results are deduplicated by difficulty ID. Every such ID must belong
        // to a single group, both within this batch and across batches.
        var incoming = new Dictionary<int, int>();
        foreach (var c in batch.Maps)
        {
            if (c.Id <= 0) continue;
            if (!ids.Contains(c.Set) || (incoming.TryGetValue(c.Id, out int set) ||
                setByDifficulty.TryGetValue(c.Id, out set)) && set != c.Set)
                throw new InvalidDataException("Tracker 返回的难度与谱面组不一致，请重试或重新搜索");
            incoming[c.Id] = c.Set;
        }
        var item = MatchBatch(batch);
        if (!Filtered && Loaded > 0 && item.MatchingSets.Length != expected)
            throw new InvalidDataException("Tracker 返回的谱面组缺少匹配难度，请重试或重新搜索");
        Total = total;
        if (Loaded == 0) Capped = meta.Capped || meta.Total > Limit;
        seenSets.UnionWith(ids);
        foreach (var (id, set) in incoming) setByDifficulty[id] = set;
        batches[index] = item;
        if (Cache != null)
        {
            if (cached) CacheHits++;
            Cache.Batches[index] = batch;
            Cache.Complete = !More;
        }
        Filtered |= item.MatchingSets.Length < expected;
        // Scans or installations may have changed the library between batches.
        // Recheck the earlier batches once, then freeze the completed search.
        if (Filtered && !More && enrich != null)
            foreach (int key in batches.Keys.Where(k => k != index).ToArray())
                batches[key] = MatchBatch(batches[key].Data);
        matchingSets = batches.Values.SelectMany(b => b.MatchingSets).Distinct().ToArray();
        Current = Math.Min(Current, AvailablePages - 1);
    }
}
