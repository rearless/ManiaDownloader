namespace Mania;

public sealed partial class Session
{
    // Workers own their I/O and progress. Only the pump commits results to the live
    // queue, so pausing and immediately changing source cannot redirect an old write.
    sealed class Attempt
    {
        readonly Job job;
        public readonly Job Work;
        public readonly CancellationTokenSource Stop;
        public readonly bool Backoff;
        public readonly Task<bool> Result;

        public Attempt(Job job, Settings settings, PackClient client, CancellationToken shutdown)
        {
            this.job = job;
            Work = job.CopyForImport();
            Stop = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
            Backoff = job.State == "重试中";
            Result = Task.Run(() => Run(client, settings));
        }

        async Task<bool> Run(PackClient client, Settings settings)
        {
            var ct = Stop.Token;
            if (Backoff)
            {
                await Task.Delay(1000 << Work.Retries, ct);
                return false;
            }
            if (Work.Pack is { Browser: false }) await client.Download(Work, settings, ct);
            else if (Work.Sayo) return await SayoCharts.Download(Work, settings, ct);
            else if (Work.Network != null) await WebDav.Download(Work, settings, ct);
            else await Transfer.Copy(Work, settings, ct);
            return true;
        }

        public void CaptureProgress()
        {
            job.Done = Work.Done;
            job.Total = Work.Total;
            job.Validator = Work.Validator;
            job.SheetFolder = Work.SheetFolder;
            job.SheetCount = Work.SheetCount;
            job.MissingAudio = Work.MissingAudio;
            job.NeedsFullPack = Work.NeedsFullPack;
        }
    }

    readonly Dictionary<Job, Attempt> active = [];
    TaskCompletionSource? wake;
    internal void NotifyDownloadLimitChanged() => wake?.TrySetResult();
    internal Job ProgressFor(Job job) => active.TryGetValue(job, out var a) ? a.Work : job;

    void CancelTransfer(Job job)
    {
        if (!active.TryGetValue(job, out var a) || a.Stop.IsCancellationRequested) return;
        a.Stop.Cancel();
        a.CaptureProgress();
    }

    void StartAttempt(Job job) => active.Add(job, new Attempt(job, Config, PackDownloads, shutdown.Token));

    bool CanSchedule => !Scanning && !PreparingImport && !shutdown.IsCancellationRequested;

    // Choose a free slot as soon as one transfer finishes. Queuing more items or
    // raising the limit also wakes an otherwise blocked pump.
    public async Task Pump()
    {
        if (processing) { wake?.TrySetResult(); return; }
        if (!CanSchedule) return;
        processing = true;
        try
        {
            if (Config.Inbox != "" && Jobs.Any(j => j.Sayo && j.State == "排队中"))
                await CheckArrivals();
            bool justSent = false;
            while (CanSchedule || active.Count > 0)
            {
                if (CanSchedule)
                {
                    var batch = NextImportBatch(active.Count > 0 || Jobs.Any(j => j.State == "排队中"));
                    if (batch.Count > 0 && !Importing)
                    {
                        if (justSent) { justSent = false; await Task.Delay(1200); continue; }
                        await SendImportBatch(batch);
                        justSent = true;
                        continue;
                    }
                    if (active.Count < Config.ConcurrentDownloads && FillSlots())
                    {
                        justSent = false;
                        SaveJobs();
                        Changed?.Invoke();
                        // All remaining tasks may have been skipped. Recheck deferred imports.
                        if (active.Count == 0) continue;
                    }
                    if (active.Count == 0 && batch.Count > 0) { await Task.Delay(200); continue; }
                }
                if (active.Count == 0) break;

                wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var completed = await Task.WhenAny(active.Values.Select(a => (Task)a.Result).Append(wake.Task));
                wake = null;
                var pair = active.FirstOrDefault(p => p.Value.Result == completed);
                if (pair.Key == null) continue;
                active.Remove(pair.Key);
                await FinishAttempt(pair.Key, pair.Value);
                SaveJobs();
                Changed?.Invoke();
            }
        }
        catch (Exception e)
        {
            foreach (var job in active.Keys)
            {
                CancelTransfer(job);
                if (job.State is "获取中" or "重试中") job.State = "已暂停";
            }
            foreach (var attempt in active.Values)
            {
                try { await attempt.Result; } catch (Exception) { }
                attempt.Stop.Dispose();
            }
            active.Clear();
            Alert?.Invoke(e.Message);
        }
        finally
        {
            processing = false;
            Changed?.Invoke();
        }
    }

    bool FillSlots()
    {
        bool changed = false;
        foreach (var job in Jobs)
        {
            if (active.Count >= Config.ConcurrentDownloads) break;
            if (job.State != "排队中") continue;
            if (active.Values.Any(a => a.Work.Map.SetKey == job.Map.SetKey ||
                a.Work.Output.Length > 0 && string.Equals(a.Work.Output, job.Output, StringComparison.OrdinalIgnoreCase)))
                continue;
            changed = true;
            if (job.ImportWhenReady || job.Pack != null ? job.Modes().All(Index.InLazer) : job.Modes().All(Index.Has))
            {
                job.State = "已跳过";
                job.Message = "已在本地谱库";
                continue;
            }
            job.State = "获取中";
            job.Message = "";
            StartAttempt(job);
        }
        return changed;
    }

    async Task FinishAttempt(Job job, Attempt attempt)
    {
        using var stop = attempt.Stop;
        if (stop.IsCancellationRequested)
        {
            // Observe an exception even when cancellation raced the last I/O.
            _ = attempt.Result.Exception;
            // A different worker can finish its atomic rename while the pump is
            // dispatching an import. Preserve that verified file across pause/resume.
            if (attempt.Result.IsCompletedSuccessfully && attempt.Result.Result &&
                job.State is "已暂停" or "排队中" && job.Output == attempt.Work.Output &&
                job.Pack == attempt.Work.Pack && job.Requested == attempt.Work.Requested &&
                job.RequestedKeys == attempt.Work.RequestedKeys)
            {
                bool paused = job.State == "已暂停";
                job.Download = attempt.Work.Download;
                Index.MarkSaved(job);
                job.MarkDownloaded(job.Output, Config.AutoImport);
                if (paused && job.ImportWhenReady) job.State = "已暂停";
            }
            if (job.State == "已取消")
            {
                try { Transfer.Discard(attempt.Work); }
                catch (IOException e) { job.Message = e.Message; }
                catch (UnauthorizedAccessException e) { job.Message = e.Message; }
            }
            return;
        }
        attempt.CaptureProgress();
        try
        {
            bool packed = await attempt.Result;
            if (attempt.Backoff)
            {
                job.State = "排队中";
                return;
            }
            if (!packed)
            {
                job.State = "待获取";
                job.Message = SayoCharts.Waiting(job);
                if (job.SheetCount != job.Requested.Append(job.Map.Id).Distinct().Count())
                    Transfer.Resolve(job, Index, Config);
                return;
            }
            job.Download = attempt.Work.Download;
            Index.MarkSaved(job);
            job.MarkDownloaded(job.Output, Config.AutoImport);
            job.Message = job.Pack is { Browser: false } ? attempt.Work.Message : "已通过完整性校验";
        }
        catch (MissingPack e)
        {
            job.State = "待获取";
            job.Message = e.Message;
            if (Index.Remote is { } directory)
                Index.Remote = new RemoteCatalog(directory.Folder, directory.Files.Where(p => p.Key != job.Map.Set).ToDictionary());
        }
        catch (Exception e)
        {
            job.Message = job.Sayo ? SayoCharts.Error(e) : job.Network != null ? NetworkError(e) : e.Message;
            if (job.Retries < 2 && e is not (InvalidDataException or LibraryUnavailable))
            {
                job.Retries++;
                job.State = "重试中";
                StartAttempt(job);
                return;
            }
            job.State = "失败";
            if (e is not InvalidDataException) PauseSource(job);
        }
    }

    void PauseSource(Job failed)
    {
        bool Related(Job other) => failed.Pack != null ? other.Pack == failed.Pack :
            failed.Sayo ? other.Sayo : failed.Network != null && other.Network != null;
        if (failed.Pack == null && !failed.Sayo && failed.Network == null) return;
        foreach (var next in Jobs.Where(j => (j.State is "排队中" or "获取中" or "重试中") && Related(j)))
        {
            CancelTransfer(next);
            next.State = "已暂停";
        }
        if (failed.Network != null) RemoteIssue = failed.Message;
        Alert?.Invoke(failed.Pack != null ? "所选下载源连续失败，已暂停同配置任务，可换源后继续" :
            failed.Sayo ? "谱面下载连续失败，已暂停其他谱面下载任务" : RemoteIssue);
    }
}
