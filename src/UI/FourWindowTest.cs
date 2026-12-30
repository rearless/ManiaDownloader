namespace Mania;

public partial class MainView
{
    // Only --ui-test-four enters this route, with a separate store and no game launcher.
    async Task FourWindowTest(Func<string, Task> save)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var log = new List<string>();
        async Task Ready(int keys)
        {
            while (vm.Searching || filtering) await Task.Delay(60, deadline.Token);
            if (vm.Applied.Keys != keys || draft.Keys != keys || !vm.Results.Any() ||
                vm.Results.Any(c => c.Keys != keys) || vm.Notice != "")
                throw new Exception($"Expected {keys}K rows: {vm.Notice} ({vm.Results.Count})");
        }
        static void Click(Button? b)
        {
            if (b is not { IsLoaded:true }) throw new Exception("未找到键数按钮");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        await Ready(7);
        vm.Pick(2,false);
        Click(fourKeyButton);
        await Ready(4);
        if (vm.Selected.Count != 0 || vm.Store.LoadSettings().PreferredKeys!=4 || Tracker==null)
            throw new Exception("4K 切换或偏好失败");
        log.Add($"4K UI | switched 7K to 4K, cleared selection | {Tracker.PageCount} pages | {vm.Results.Count} initial rows");
        await save("four-search");
        Navigate(5);
        await save("four-presets");
        LoadPreset(vm.Presets.FindIndex(p=>p.Name=="4K 双押练习"),false);
        await Ready(4);
        if (vm.Results.Any(c=>c.Main!="Jumpstream")) throw new Exception("4K JS 预设包含其他键型");
        log.Add($"4K UI | Jumpstream preset {vm.Results.Count} difficulties");
        await save("four-js");
        Width=930; Height=615;
        await save("four-compact");
        Width=1340; Height=872;
        ResetFilters();
        await Ready(4);
        if (vm.Applied.Include.Length>0 || vm.Applied.Keys!=4) throw new Exception("重置丢失 4K");
        log.Add("4K UI | reset retained key count");
        Navigate(7);
        while (playerRequest != null) await Task.Delay(50,deadline.Token);
        if (playerKeys!=4 || player == null || playerError.Length>0 || trendError.Length>0 || bestError.Length>0 || recentError.Length>0)
            throw new Exception($"4K 个人数据检查失败 {playerError} {trendError} {bestError} {recentError}");
        if (player.Modes.ContainsKey(4))
        {
            if (bestPlays==null || recentPlays==null || historyPoints==null ||
                bestPlays.Concat(recentPlays).Any(p=>p.Keys!=4)) throw new Exception("其他键数混入 4K 成绩");
            log.Add("4K UI | 4K player profile, history and scores isolated");
        }
        else log.Add("4K UI | explicit missing mode state");
        Navigate(FilterPage);
        await Ready(4);
        Click(sevenKeyButton);
        await Ready(7);
        log.Add("4K UI | restored 7K results");
        File.WriteAllLines(Path.Combine(preview!,"done.txt"),log);
        Close();
    }
}
