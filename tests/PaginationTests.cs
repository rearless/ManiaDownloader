using Mania;
using System.IO;

static class PaginationTests
{
    // Numeric identifiers in isolated tests only, never used by the UI or saved to a user's profile.
    sealed class Catalog(int count) : ICatalog
    {
        public readonly List<int> Requests = [];
        public int FailAt = -1;
        public int CancelAt = -1;
        public int MismatchAt = -1;
        public Task<Batch> Page(Filter f, int page, CancellationToken token)
        {
            Requests.Add(page);
            if (FailAt == page) throw new IOException("offline");
            if (CancelAt == page) throw new OperationCanceledException(token);
            const int n = TrackerPages.BatchSize;
            int available = Math.Min(5000, count);
            var ids = Enumerable.Range(1 + page * n, Math.Clamp(available - page * n, 0, n)).ToArray();
            var maps = ids.SelectMany(id => Enumerable.Range(1, id % 4 + 1).Select(d =>
                new Chart { Set = id, Id = 10 * id + d, Keys = f.Keys, Main = "Jack", Tags = ["Jack"] })).ToList();
            var meta = new TrackerMetadata(page + (page == MismatchAt ? 2 : 1), n, available, count > available, ids);
            return Task.FromResult(new Batch(maps, (page + 1) * n < available, Tracker: meta));
        }
    }
    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    public static async Task Run(Store store, Action<bool, string> check)
    {
        var clock = new Clock();
        var source = new Catalog(5301);
        var pages = new TrackerPages(source, new(), clock);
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
        clock.Now = clock.Now.AddSeconds(61);
        await pages.GoTo(1, default);
        check(source.Requests.Count == 3, "expired navigation cache is refreshed");
        try { await pages.GoTo(209, default); throw new Exception("out of bounds"); }
        catch (ArgumentOutOfRangeException) { check(source.Requests.Count == 3 && pages.Current == 1, "range check before network"); }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { await pages.GoTo(2, cancel.Token); throw new Exception("not cancelled"); }
        catch (OperationCanceledException) { check(pages.Current == 1 && source.Requests.Count == 3, "cancel keeps prior page"); }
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
        var sparse = new Filter{Include=["Chordjack"]};
        await vm.Search(sparse,"Mania Tracker",catalogOverride:new Catalog(100));
        check(!vm.Remote.Any(sparse.Match) && vm.Tracker!.PageCount==5 && vm.More,"empty client-side page retains server navigation");
    }
}
