namespace Mania;

public sealed record ImportReport(int Matches, int Groups, int Skipped, List<Job> Items)
{
    public int Waiting => Items.Count(j => j.State == "待获取");
    public int Audio => Items.Count(j => j.WaitingAudio);
    public int FullPacks => Items.Count(j => j.WaitingPack);
    public int Sent => Items.Count(j => j.State is "已发送" or "已确认");
    public int Failed => Items.Count(j => j.State == "失败");
    public string Summary => $"全部导入  ·  匹配 {Matches:N0} 张 / {Groups:N0} 组    已发送 {Sent:N0}    待获取 {Waiting - Audio - FullPacks:N0}    待音频 {Audio:N0}    待完整包 {FullPacks:N0}    跳过 {Skipped:N0}    失败 {Failed:N0}"
        + (Items.Count(j => j.State == "已暂停") is > 0 and var paused ? $"    暂停 {paused:N0}" : "")
        + (Items.Count(j => j.State == "已取消") is > 0 and var canceled ? $"    取消 {canceled:N0}" : "");
}

public sealed partial class Session
{
    public bool Scanned { get; private set; }
    public bool PreparingImport { get; private set; }
    public ImportReport? LastImport { get; private set; }
    public string PreparationStage { get; private set; } = "";

    // The request covers all filtered rows, independently of the displayed page or checkbox state.
    public async Task<ImportReport> ImportAllResults(string section, CancellationToken token,
        ICatalog? catalogOverride = null)
    {
        if (PreparingImport || Searching) throw new InvalidOperationException("请等待当前查询完成");
        bool remote = section is "Mania Tracker" or "公开目录" or OsuAccount.Source;
        if (remote && (section != ActiveSource || RemotePage == 0))
            throw new InvalidOperationException("请先成功搜索一次");
        PreparingImport = true;
        var filter = FilterForSource(section) with { };
        void Stage(string text)
        {
            PreparationStage = text;
            Changed?.Invoke();
        }
        try
        {
            token.ThrowIfCancellationRequested();
            if (remote && More)
            {
                Stage("正在读取全部搜索结果");
                using var registration = token.Register(CancelSearch);
                await Search(filter, section, append: true, all: true, catalogOverride: catalogOverride);
                token.ThrowIfCancellationRequested();
                if (More) throw new IOException($"未读取全部页面，本次未导入。再次点击可继续。{Notice}");
            }
            Stage("正在核对本地谱库和授权文件库");
            while (processing || Importing || Scanning)
                await Task.Delay(100, token);
            if (!Scanned)
            {
                await Scan().WaitAsync(token);
                if (!Scanned) throw new IOException("本地扫描失败，检查文件夹设置后重试");
            }
            token.ThrowIfCancellationRequested();
            Stage("正在按筛选条件匹配和去重");
            var pool = Source(section).ToArray();
            var index = Index;
            var groups = await Task.Run(() => pool.Select(index.Enrich).Where(filter.Match)
                .DistinctBy(c => c.Key).GroupBy(c => c.SetKey, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.ToArray()).ToList(), token);
            token.ThrowIfCancellationRequested();
            // Commit only after the final response and filtering have succeeded.
            var existing = Jobs.Where(j => j.State is not ("已取消" or "已跳过"))
                .GroupBy(j => j.Map.SetKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            var items = new List<Job>();
            var replacements = new Dictionary<Job, Job>();
            var added = new List<Job>();
            int skipped = 0;
            foreach (var group in groups)
            {
                var first = group[0];
                var prior = existing.GetValueOrDefault(first.SetKey);
                var remaining = group.Where(c => !index.InLazer(c) &&
                    !(prior?.State is "已发送" or "已确认" && prior.Covers(c))).ToArray();
                if (remaining.Length == 0)
                {
                    skipped++;
                    continue;
                }
                if (prior != null && prior.Finished && remaining.Any(c => !prior.Covers(c)) &&
                    !(prior.State == "已保存" && prior.Map.Keys == 0 && remaining.Any(c => c.Id == prior.Map.Id)))
                    prior = null;
                var job = prior?.CopyForImport() ?? new Job { Map = remaining[0] };
                job.Include(remaining);
                // A previous batch choice must not silently opt a new "import all" into mirror downloads.
                job.Pack = null;
                job.BrowserBatchId = null;
                job.ImportWhenReady = true;
                Transfer.Resolve(job, index, Config);
                if (prior == null) added.Add(job);
                else replacements[prior] = job;
                items.Add(job);
            }
            token.ThrowIfCancellationRequested();
            if (items.Count > 0)
            {
                var planned = Jobs.Select(j => replacements.GetValueOrDefault(j, j)).Concat(added).ToList();
                queue.Save(planned, Sent);
                Jobs = planned;
                ReviewInbox();
            }
            LastImport = new(groups.Sum(g => g.Length), groups.Count, skipped, items);
            return LastImport;
        }
        finally
        {
            PreparingImport = false;
            PreparationStage = "";
            Changed?.Invoke();
            _ = Pump();
        }
    }

    internal bool ImportAfterDownloads(Job job) => job.Pack?.ImportAfterDownloads ?? Config.ImportAfterDownloads;

    List<Job> NextImportBatch(bool downloading)
    {
        var ready = Jobs.Where(j => j.State == "待导入");
        var regular = ready.Where(j => !ImportAfterDownloads(j)).Take(Lazer.BatchSize).ToList();
        if (downloading) return regular.Count == Lazer.BatchSize ? regular : [];
        if (regular.Count > 0) return regular;

        // Browser downloads arrive through the inbox, without a queued transfer.
        // Missing files from unrelated searches must not hold up completed downloads.
        // A pause keeps the item in its batch. Only cancellation withdraws it.
        var receiving = Jobs.Where(j => j.BrowserBatchId.HasValue && j.State is "待获取" or "已暂停")
            .Select(j => j.BrowserBatchId).ToHashSet();
        return ready.Where(j => !receiving.Contains(j.BrowserBatchId))
            .Take(Lazer.FilesPerLaunch(Config.Game, Store.Root)).ToList();
    }

    async Task SendImportBatch(List<Job> batch)
    {
        var settings = Config with { };
        var index = Index;
        var targets = batch.ToDictionary(j => j.Id);
        var errors = new Dictionary<string, string>();
        var skipped = new HashSet<string>();
        Importing = true;
        try
        {
            foreach (var j in batch)
            {
                j.State = "导入中";
                j.Message = "正在校验并发送给 lazer";
            }
            Changed?.Invoke();
            var files = batch.Select(j => (j.ImportFile, (string?)j.Id)).ToList();
            var sent = await Task.Run(() => Lazer.Send(settings, Store.Root, files, launcher, index.InLazer,
                id => skipped.Add(id!), targets, (id, message) => errors[id] = message));
            Sent.AddRange(sent);
            var submitted = sent.Select(s => s.JobId).ToHashSet();
            foreach (var j in batch)
            {
                if (submitted.Contains(j.Id) || skipped.Contains(j.Id))
                {
                    j.State = skipped.Contains(j.Id) ? "已确认" : "已发送";
                    j.Message = skipped.Contains(j.Id) ? "游戏中已有" : "已交给 lazer，等待文件识别";
                    j.ImportWhenReady = false;
                    j.ImportFile = "";
                }
                else
                {
                    j.State = "失败";
                    j.Message = errors.GetValueOrDefault(j.Id, "谱包重复或不可用，请重新匹配");
                }
            }
        }
        catch (Exception e)
        {
            foreach (var j in batch)
            {
                j.State = "失败";
                j.Message = errors.GetValueOrDefault(j.Id, e.Message);
            }
            foreach (var j in Jobs.Where(j => j.State == "待导入")) j.State = "已暂停";
            Alert?.Invoke($"导入中断，修复后可点全部继续。{e.Message}");
        }
        finally
        {
            Importing = false;
            SaveJobs();
            Changed?.Invoke();
        }
    }
}
