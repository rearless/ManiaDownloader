namespace Mania;

internal sealed partial class ReplayPage
{
    // Snapshot the decoded timeline and immutable artwork. The UI can load a different
    // replay immediately. Preview and queued exports share the PCM file until last use.
    sealed record ExportJob(string Path, string? Exe, ReplayTimeline Timeline, ReplayOptions Options,
        ReplayCoverStyle Style, string? Audio, string? Hits)
    {
        internal bool CoversOnly => Exe == null;
        internal TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly List<ExportJob> exports = [];
    readonly TextBlock writing = T("", 12, Pink, true);
    DockPanel exportStatus = null!;
    Button clearWaiting = null!;
    CancellationTokenSource? encoding;
    Task<string>? encoderTask;

    DockPanel ExportStatus()
    {
        clearWaiting = Flat("清空等待", ClearWaiting);
        exportStatus = Dock(writing, Row(Flat("取消当前", () => encoding?.Cancel()), clearWaiting)).Space(0, 4);
        exportStatus.Visibility = Visibility.Collapsed;
        return exportStatus;
    }

    internal Task ExportTo(string path, ReplayCoverStyle style = ReplayCoverStyle.Prism, bool coversOnly = false)
    {
        if (disposed || operation != null || timeline == null || (!coversOnly && ffmpeg == null)) return Task.CompletedTask;
        path = ReplayRecording.AvailableFolder(path, exports.Select(q => q.Path));
        var job = coversOnly
            ? new ExportJob(path, null, timeline, settings with { Skin = null }, style, null, null)
            : new ExportJob(path, ffmpeg, timeline, settings, style, wave, effects);
        exports.Add(job);
        clearWaiting.IsEnabled = exports.Count > 1;
        if (exports.Count == 1) _ = ProcessExports();
        else Notify($"已加入队列，前面还有 {exports.Count - 1} 项导出任务。");
        return job.Done.Task;
    }

    void RemoveJob(ExportJob job)
    {
        exports.Remove(job);
        if (!disposed) clearWaiting.IsEnabled = exports.Count > 1;
        var skin = job.Options.Skin;
        if (skin != null && skin != settings.Skin && !exports.Any(q => q.Options.Skin == skin)) skin.Dispose();
        if (job.Audio != wave && !exports.Any(q => q.Audio == job.Audio)) ReplaySource.RemoveTemp(job.Audio);
        if (job.Hits != effects && !exports.Any(q => q.Hits == job.Hits)) ReplaySource.RemoveTemp(job.Hits);
        job.Done.TrySetResult();
    }

    void ClearWaiting()
    {
        foreach (var job in exports.Skip(1).ToArray()) RemoveJob(job);
    }

    async Task ProcessExports()
    {
        exportStatus.Visibility = Visibility.Visible;
        List<string> failures = [];
        while (!disposed && exports.Count > 0)
        {
            var job = exports[0];
            using var stop = encoding = new CancellationTokenSource();
            string name = Path.GetFileName(job.Path);
            writing.Text = (job.CoversOnly ? "正在保存封面  " : "准备导出  ") + name;
            writing.ToolTip = job.Path;
            var o = job.Options;
            var codec = o.Presentation.Encoder;
            var selected = new Progress<VideoEncoder>(c => codec = c);
            var progress = new Progress<double>(fraction =>
            {
                if (encoding != stop || disposed) return;
                writing.Text = fraction >= .99 ? "正在保存视频和封面  " + name :
                    $"{fraction:P0}   ·   {codec}   ·   {o.Height}p{o.Fps}   ·   等待 {exports.Count - 1}   ·   {name}";
            });
            try
            {
                encoderTask = Task.Run(() => ReplayRecording.Export(job.Exe, job.Timeline, o, job.Audio,
                    job.Path, job.Style, job.CoversOnly ? null : progress, stop.Token, selected, job.Hits));
                output = await encoderTask;
                folder.ToolTip = output;
                Notify((job.CoversOnly ? "已保存两张封面" : "已保存视频和两张封面") + "   ·   " + Path.GetFileName(output));
            }
            catch (OperationCanceledException) { Notify("已取消  " + name); }
            catch (Exception e) { failures.Add(name + "  " + e.Message); }
            finally
            {
                encoding = null;
                encoderTask = null;
                if (!disposed) RemoveJob(job);
            }
        }
        if (disposed) return;
        exportStatus.Visibility = Visibility.Collapsed;
        if (failures.Count > 0) Notify($"导出失败 {failures.Count} 项   " + string.Join("\n", failures), true);
        State();
    }

    void StopExports()
    {
        ClearWaiting();
        encoding?.Cancel();
        if (encoderTask == null || exports.Count == 0) return;
        var job = exports[0];
        // The window may close before the UI dispatcher can run the await continuation.
        try { encoderTask.Wait(TimeSpan.FromSeconds(4)); } catch (AggregateException) { }
        if (encoderTask.IsCompleted) RemoveJob(job);
        else _ = encoderTask.ContinueWith(_ =>
        {
            job.Options.Skin?.Dispose();
            ReplaySource.RemoveTemp(job.Audio);
            ReplaySource.RemoveTemp(job.Hits);
            job.Done.TrySetResult();
        }, TaskScheduler.Default);
    }
}
