namespace Mania;

/// <summary>
/// One search snapshot. The API pages sets, not individual difficulty rows.
/// Each response supplies two display pages. Total is the server count before local filters.
/// </summary>
public sealed class TrackerPages(ICatalog catalog, Filter filter, TimeProvider? time = null)
{
    public const int PageSize = 24;
    public const int BatchSize = PageSize * 2;
    const int Limit = 5000;
    static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);
    readonly TimeProvider clock = time ?? TimeProvider.System;
    readonly SortedDictionary<int, (Batch Batch, DateTimeOffset Received)> batches = new();

    public int Total { get; private set; }
    public bool Capped { get; private set; }
    public int Current { get; private set; }
    public int PageCount => Math.Max(1, (Total + PageSize - 1) / PageSize);
    public int BatchCount => Math.Max(1, (Total + BatchSize - 1) / BatchSize);
    public int Loaded => batches.Count;
    public bool More => Loaded < BatchCount;
    public int FirstMissing => Enumerable.Range(0, BatchCount).FirstOrDefault(i => !batches.ContainsKey(i), -1);

    public HashSet<int> PageSets()
    {
        if (!batches.TryGetValue(Current / 2, out var item)) return [];
        return item.Batch.Tracker!.SetIds.Skip(Current % 2 * PageSize)
            .Take(Math.Min(PageSize, Total - Current * PageSize)).ToHashSet();
    }

    // Retain the active search results for selection even after their navigation cache expires.
    public List<Chart> Snapshot() => batches.Values.SelectMany(x => x.Batch.Maps)
        .Where(c => c.Id > 0 && c.Set > 0).DistinctBy(c => c.Key).ToList();

    public async Task GoTo(int page, CancellationToken ct)
    {
        if (page < 0 || page >= PageCount) throw new ArgumentOutOfRangeException(nameof(page));
        await Load(page / 2, ct, page);
        Current = page;
    }

    public async Task FillNext(CancellationToken ct)
    {
        int gap = FirstMissing;
        if (gap >= 0) await Load(gap, ct);
    }

    async Task Load(int index, CancellationToken ct, int? target = null)
    {
        ct.ThrowIfCancellationRequested();
        if (batches.TryGetValue(index, out var prev) && clock.GetUtcNow() - prev.Received < Lifetime)
            return;
        var batch = await Task.Run(() => catalog.Page(filter, index, ct), ct);
        ct.ThrowIfCancellationRequested();
        var meta = batch.Tracker ?? throw new InvalidDataException("缺少 Tracker 分页数据");
        if (meta.Number != index + 1 || meta.PageSize != BatchSize || meta.Total < 0 ||
            meta.SetIds.Length > BatchSize || meta.SetIds.Any(id => id <= 0))
            throw new InvalidDataException("Tracker 返回的页码或每页数量不匹配，请重新搜索");
        int total = Math.Min(meta.Total, Limit);
        int expected = Math.Min(total - index * BatchSize, BatchSize);
        if (expected < 0 || meta.SetIds.Length < expected || (target ?? Current) * PageSize >= total && (target ?? Current) > 0)
            throw new InvalidDataException("Tracker 结果已变化，请重新搜索");
        if (meta.SetIds.Length > expected)
        {
            var allowed = meta.SetIds.Take(expected).ToHashSet();
            batch = batch with { Maps = batch.Maps.Where(c => allowed.Contains(c.Set)).ToList() };
        }
        Total = total;
        Capped = meta.Capped || meta.Total > Limit;
        batches[index] = (batch, clock.GetUtcNow());
        foreach (var old in batches.Keys.Where(k => k >= BatchCount).ToArray()) batches.Remove(old);
    }
}
