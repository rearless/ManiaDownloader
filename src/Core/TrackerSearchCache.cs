namespace Mania;

// One session owns this cache. Only validated, unfiltered catalog data is shared.
// Library state, visible rows, selections and page numbers belong to each search.
internal sealed class TrackerSearchCache(TimeProvider clock)
{
    internal sealed class Entry(string url, bool details)
    {
        internal readonly string Url = url;
        internal readonly bool Details = details;
        internal readonly SortedDictionary<int, Batch> Batches = [];
        internal long Stamp;
        internal bool Complete;
    }

    readonly List<Entry> recent = [];
    string? credential;
    ICatalog? source;
    sealed record Pending(string Url, string Key, ICatalog? Source, CancellationTokenSource Stop,
        Task<Entry?> Read, Task<Batch> Early, bool Startup);
    Pending? pending;
    internal bool PreparingStartup => pending is { Startup: true };

    internal void CancelPending()
    {
        var old = pending;
        pending = null;
        if (old == null) return;
        old.Stop.Cancel();
        old.Stop.Dispose();
    }

    internal bool KeepPending(Filter f, string protectedKey)
    {
        if (pending == null) return false;
        if (pending.Key == protectedKey && !(f.Keys is 4 or 0 && TrackerCatalog.NeedsFourDetails(f)) &&
            pending.Url == TrackerCatalog.SearchUrl(f, 0) && Usable(pending)) return true;
        CancelPending();
        return false;
    }

    bool Usable(Pending p) => !p.Read.IsCompleted || p.Read.IsCompletedSuccessfully && p.Read.Result is { } e && Fresh(e);

    // This is a single, expendable first batch. It never takes the active
    // search's cache entry, changes its page, or fetches details per difficulty.
    internal Task Prepare(Filter f, string protectedKey, ICatalog? catalog, Func<ICatalog> create, bool startup = false)
    {
        string url = TrackerCatalog.SearchUrl(f, 0);
        if (pending is { } p && ReferenceEquals(catalog, p.Source) && KeepPending(f, protectedKey)) return p.Read;
        CancelPending();
        if (f.Keys is 4 or 0 && TrackerCatalog.NeedsFourDetails(f) ||
            protectedKey == credential && ReferenceEquals(source, catalog) &&
            recent.Any(e => e.Url == url && !e.Details && e.Batches.ContainsKey(0) && Fresh(e))) return Task.CompletedTask;
        var stop = new CancellationTokenSource();
        var ct = stop.Token;
        var filter = f with { };
        var early = new TaskCompletionSource<Batch>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<Entry?> Read()
        {
            try
            {
                var first = new Entry(url, false);
                var pages = new TrackerPages(catalog ?? create(), filter) { Cache = first };
                await pages.FillNext(ct, () =>
                {
                    if (pages.Incoming is { } preview) early.TrySetResult(preview);
                }).ConfigureAwait(false);
                first.Stamp = clock.GetTimestamp();
                return first;
            }
            catch (Exception) { return null; } // A submitted search can report or retry a failure normally.
        }
        // Keep the first credential read and HTTP client initialization off the startup dispatcher.
        pending = new(url, protectedKey, catalog, stop, startup ? Task.Run(Read) : Read(), early.Task, startup);
        return pending.Read;
    }

    bool Fresh(Entry entry) => clock.GetElapsedTime(entry.Stamp) < TimeSpan.FromMinutes(1);

    internal async Task Adopt(TrackerPages pages, CancellationToken ct, Action progress)
    {
        if (pending is not { } p || pages.Cache is not { Details: false } target || target.Url != p.Url ||
            p.Key != credential || !ReferenceEquals(source, p.Source)) return;
        pending = null;
        using var stop = p.Stop;
        using var registration = ct.Register(stop.Cancel);
        var first = await pages.WithPreview(p.Read, p.Early, ct, progress);
        ct.ThrowIfCancellationRequested();
        if (first == null || !Fresh(first)) return;
        target.Batches[0] = first.Batches[0];
        target.Stamp = first.Stamp;
        // GoTo still validates and re-filters this batch using the submitted
        // conditions and the current ownership and availability index.
    }

    internal Entry Open(Filter filter, string protectedKey, ICatalog? catalog, bool refresh)
    {
        if (credential != protectedKey || !ReferenceEquals(source, catalog))
        {
            recent.Clear();
            credential = protectedKey;
            source = catalog;
        }
        recent.RemoveAll(e => !Fresh(e));
        string url = TrackerCatalog.SearchUrl(filter, 0);
        bool details = filter.Keys is 4 or 0 && TrackerCatalog.NeedsFourDetails(filter);
        var entry = recent.Find(e => e.Url == url && e.Details == details);
        if (pending is { } p && (refresh || details || p.Key != protectedKey || !ReferenceEquals(p.Source, catalog) ||
            p.Url != url || entry?.Batches.ContainsKey(0) == true)) CancelPending();
        if (entry != null) recent.Remove(entry);
        if (entry == null || refresh) entry = new(url, details);
        return entry;
    }

    internal void Keep(Entry entry, bool fetched)
    {
        if (entry.Batches.Count == 0) return;
        // Re-reading a snapshot must not extend its freshness.
        if (fetched) entry.Stamp = clock.GetTimestamp();
        recent.Remove(entry);
        recent.Insert(0, entry);
        int charts = 0;
        for (int i = 0; i < recent.Count; i++)
        {
            charts += recent[i].Batches.Values.Sum(b => b.Maps.Count);
            if (i < 3 && charts <= 60000) continue;
            recent.RemoveRange(i, recent.Count - i);
            break;
        }
    }

    // Only immutable candidate batches cross into the view's filtering worker.
    // These rows cannot determine membership, ordering or totals for a new URL.
    internal Batch[] PreviewBatches(Entry current, string protectedKey)
    {
        if (protectedKey != credential || current.Batches.ContainsKey(0)) return [];
        return recent.Where(e => e.Details == current.Details && Fresh(e))
            .SelectMany(e => e.Batches.Values).ToArray();
    }
}
