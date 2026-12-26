namespace Mania;

public partial class MainView
{
    Button? importAllButton;
    CancellationTokenSource? bulkStop;
    TextBlock? importStep;
    ProgressBar? importProgress;

    void ShowImportProgress()
    {
        if (importStep == null || importProgress == null) return;
        importStep.Text = vm.Searching ? vm.Notice : vm.Scanning ? vm.ScanStatus : vm.PreparationStage;
        var pages = vm.Tracker;
        importProgress.IsIndeterminate = !vm.Searching || !vm.TrackerActive || pages == null || pages.BatchCount == 0;
        if (!importProgress.IsIndeterminate)
        {
            importProgress.Maximum = pages!.BatchCount;
            importProgress.Value = pages.Loaded;
        }
    }

    async void ImportEverything()
    {
        if (bulkStop != null || vm.Searching) { Say("请等当前搜索完成"); return; }
        if (!ReadQuick()) return;
        if (draft with { Query = keyword.Text.Trim() } != vm.Applied)
        {
            Say("条件已更改，请先点击搜索，再导入结果");
            return;
        }

        using var stop = new CancellationTokenSource();
        bulkStop = stop;
        var workspace = shell.Children[0];
        workspace.IsEnabled = false;
        importStep = T("正在准备全部搜索结果", 14, Light, true);
        importProgress = new ProgressBar { Height = 5, Foreground = B(Pink), Background = B(Soft), IsIndeterminate = true };
        var cancel = Btn("停止", stop.Cancel, Soft, Light, "\uE71A");
        var panel = Box(Col(Dock(T("全部导入", 19, Light, true), cancel), importStep.Space(0, 20),
            importProgress.Space(0, 14), Para("读取所有匹配页后按谱面组去重。现在停止不会提交本次任务。").Space(0, 16)), Ui.Panel, 24, 14);
        panel.Width = 455;
        panel.VerticalAlignment = VerticalAlignment.Center;
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        var overlay = Box(panel, "#BF101018", 0, 0);
        shell.Children.Add(overlay);
        ImportReport? result = null;
        vm.ScanProgress += ShowImportProgress;
        try
        {
            result = await vm.ImportAllResults(Current, stop.Token);
        }
        catch (OperationCanceledException) { Say("已停止，本次没有新增导入任务"); }
        catch (Exception e) { Say(e.Message); }
        finally
        {
            vm.ScanProgress -= ShowImportProgress;
            workspace.IsEnabled = true;
            shell.Children.Remove(overlay);
            bulkStop = null;
            importStep = null;
            importProgress = null;
            Refresh();
        }
        if (result == null) return;
        if (result.Items.Count == 0)
        {
            Say(result.Groups == 0 ? "全部页面都没有匹配的谱面" : $"已跳过 {result.Skipped:N0} 组，游戏中已有或已发送");
            return;
        }
        taskPage = 0;
        Navigate(1);
    }

    void ChooseImportFolder()
    {
        if (vm.Scanning || vm.Importing || vm.Jobs.Any(j => j.State is "获取中" or "重试中"))
        {
            Say("请等扫描或当前批次完成后再选择文件夹");
            return;
        }
        var picker = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择你有权使用的 .osz 谱包文件夹（设为授权文件库并自动匹配）"
        };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var settings = vm.Config with { Library = picker.FolderName };
            Transfer.Validate(settings);
            if (!Directory.Exists(settings.Library)) throw new IOException("无法读取该文件夹");
            vm.Store.Save("settings", settings);
            vm.Config = settings;
            Say("已设置授权文件库，正在匹配待获取项");
            _ = vm.Scan();
        }
        catch (Exception e) { Say(e.Message); }
    }
}
