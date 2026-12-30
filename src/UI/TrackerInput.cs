namespace Mania;

public partial class MainView
{
    readonly DispatcherTimer trackerPause = new() { Interval = TimeSpan.FromMilliseconds(600) };
    Button? changedSearch;

    void CancelTrackerPreparation()
    {
        trackerPause.Stop();
        vm.TrackerCache.CancelPending();
    }

    Filter ReadTrackerInput() => draft with
    {
        Query = keyword.Text.Trim(),
        Stars = loStar == null ? draft.Stars : ReadPair(loStar, hiStar, "星数"),
        Bpm = loBpm == null ? draft.Bpm : ReadPair(loBpm, hiBpm, "BPM")
    };

    bool TrackerInputChanged()
    {
        if (tab != FilterPage || src != "Mania Tracker") return false;
        try { return ReadTrackerInput() != vm.Applied; }
        catch (InvalidDataException) { return true; }
    }

    void WatchFilterInput(TextBox box)
    {
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (vm.Searching && tab == FilterPage && src == "Mania Tracker")
            {
                if (TrackerInputChanged()) SubmitChangedSearch();
            }
            else Run();
        };
        box.TextChanged += (_, _) =>
        {
            if (box.IsLoaded) TrackerInputEdited();
        };
    }

    void TrackerInputEdited()
    {
        if (tab != FilterPage || src != "Mania Tracker") return;
        trackerPause.Stop();
        Filter? input = null;
        try { input = ReadTrackerInput(); }
        catch (InvalidDataException) { } // The user may still be typing a range.
        if (changedSearch != null) changedSearch.Visibility = input != vm.Applied ? Visibility.Visible : Visibility.Collapsed;
        if (input != null && input != vm.Applied && vm.Config.PrefetchTracker && preview == null && vm.Config.Secret.Length > 0)
        {
            if (!vm.TrackerCache.KeepPending(input, vm.Config.Secret)) trackerPause.Start();
            return;
        }
        vm.TrackerCache.CancelPending();
    }

    void PrepareTrackerInput()
    {
        trackerPause.Stop();
        if (!IsLoaded || tab != FilterPage || src != "Mania Tracker" || settingsPanel != null ||
            WindowState == WindowState.Minimized || bulkStop != null || pendingKeys != null) return;
        try
        {
            var input = ReadTrackerInput();
            if (input == vm.Applied || input.Query == "" && !input.Stars.Active && !input.Bpm.Active) return;
            _ = vm.PrepareTracker(input);
        }
        catch (InvalidDataException) { } // Incomplete ranges are normal while typing.
    }

    // The default query on entering the page can still be in flight when the
    // user submits. Cancel only that query, retaining the new prepared batch.
    async void SubmitChangedSearch()
    {
        if (!ReadQuick()) return;
        var input = ReadTrackerInput();
        bool refresh = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        trackerPause.Stop();
        int request = ++keyRequest, version = vm.SearchVersion;
        pendingKeys = null;
        autoPick = 0;
        StopSongPreview();
        if (!refresh && vm.TryRefilterTracker(input))
        {
            draft.Query = input.Query;
            if (changedSearch != null) changedSearch.Visibility = Visibility.Collapsed;
            return;
        }
        vm.CancelSearch();
        while (vm.Searching && request == keyRequest) await Task.Delay(15);
        if (request != keyRequest || !IsLoaded || tab != FilterPage || src != "Mania Tracker" ||
            bulkStop != null || vm.SearchVersion != version) return;
        vm.RememberKeys(input.Keys);
        draft.Query = input.Query;
        await vm.Search(input, src, refresh: refresh);
    }
}
