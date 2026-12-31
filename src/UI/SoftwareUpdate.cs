using System.Net.Http;
using System.Windows.Automation;
using static Mania.SettingsPanel;

namespace Mania;

public partial class MainView
{
    internal AppUpdates Updates { get; init; } = AppUpdates.Shared;
    CancellationTokenSource? updateStop;
    AppUpdate? availableUpdate;
    PendingUpdate? pendingUpdate;
    bool installingUpdate, checkedUpdates;
    string updateError = "";
    int updatePercent;
    Action? refreshUpdateShortcut, refreshUpdateCard;

    Button UpdateShortcut(out StackPanel details)
    {
        var updateShortcut = Flat("", () =>
        {
            if (bulkStop != null) return;
            SettingsPage(PreferenceTab.Updates);
            if (availableUpdate == null && updateStop == null) _ = CheckUpdates();
        });
        updateShortcut.HorizontalContentAlignment = HorizontalAlignment.Left;
        updateShortcut.Padding = M(13, 0, 7);
        updateShortcut.ClipToBounds = true;
        updateShortcut.Height = 30;
        var icon = SidebarIcon("\uE895", 15, Muted);
        var label = T("", 12, Muted, true);
        details = Row(label, T($"v{App.ProductVersion}", 12, Muted).Space(12)).Space(12);
        updateShortcut.Content = Row(icon, details);
        refreshUpdateShortcut = () =>
        {
            var action = pendingUpdate != null ? "重启更新" : availableUpdate == null ? "检查更新"
                : updateStop != null ? $"下载 {updatePercent}%" : "发现新版";
            icon.Foreground = label.Foreground = B(availableUpdate == null ? Muted : Pink);
            label.Text = action;
            updateShortcut.ToolTip = availableUpdate == null ? $"{action} · v{App.ProductVersion}" : $"可更新至 {availableUpdate.Version}";
            AutomationProperties.SetName(updateShortcut, action);
        };
        refreshUpdateShortcut();
        return updateShortcut;
    }

    void RefreshUpdate()
    {
        refreshUpdateShortcut?.Invoke();
        refreshUpdateCard?.Invoke();
    }

    FrameworkElement UpdateCard(SettingsPanel panel)
    {
        var title = T("", 16, Light, true);
        var detail = Para("").Space(0, 5, 10);
        var error = Para("", "#FF91A6").Space(0, 10);
        var actions = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        var progress = new ProgressBar { Height = 5, Maximum = 100, Foreground = B(Pink), Background = B(Soft),
            BorderThickness = new Thickness(0) }.Space(0, 14);
        var current = T($"当前版本   {App.ProductVersion}    ·    Windows x64", 13, Muted);
        var card = new Border
        {
            Style = (Style)panel.Resources["Card"],
            Child = Col(current, Rule().Space(0, 14, 0, 15), Dock(Col(title, detail), actions), progress, error)
        };
        void Show(string caption, string message, string label, Action click, string icon, bool primary = false)
        {
            title.Text = caption;
            detail.Text = message;
            // Preserve focus and mouse capture across download progress updates.
            if (actions.Content is Button current && AutomationProperties.GetName(current) == label)
            {
                current.IsEnabled = !installingUpdate;
                return;
            }
            var button = primary ? Hot(label, click, icon) : ActionButton(label, click, icon);
            AutomationProperties.SetName(button, label);
            button.IsEnabled = !installingUpdate;
            actions.Content = button;
        }
        refreshUpdateCard = () =>
        {
            error.Text = updateError;
            error.Visibility = updateError == "" ? Visibility.Collapsed : Visibility.Visible;
            progress.Visibility = updateStop != null && availableUpdate != null ? Visibility.Visible : Visibility.Collapsed;
            progress.Value = updatePercent;
            if (updateStop != null)
            {
                if (availableUpdate == null)
                    Show("正在检查更新…", "正在获取最新正式版信息。", "取消", () => updateStop?.Cancel(), "\uE711");
                else
                    Show(updatePercent == 100 ? "正在校验更新…" : $"正在下载 {availableUpdate.Version}   {updatePercent}%",
                        "可以关闭设置，下载会在后台继续。", "取消下载", () => updateStop?.Cancel(), "\uE711");
            }
            else if (pendingUpdate != null)
                Show(installingUpdate ? "正在启动新版…" : $"{availableUpdate!.Version} 已准备好",
                    "重启会保存队列并暂停下载，之后可在下载队列中继续。", "重启并更新", async () => await RestartForUpdate(), "\uE777", true);
            else if (availableUpdate != null)
                Show($"发现新版本 {availableUpdate.Version}", $"下载大小 {availableUpdate.Size / 1048576d:F1} MB，校验通过后可重启安装。",
                    "下载更新", async () => await DownloadUpdate(), "\uE896", true);
            else
                Show(checkedUpdates && updateError == "" ? "已是最新版本" : "检查新版本",
                    "更新会保留设置、收藏和下载队列。", "检查更新", async () => await CheckUpdates(), "\uE895");
        };
        refreshUpdateCard();
        panel.Closed += () => refreshUpdateCard = null;
        return card;
    }

    Task CheckUpdates() => RunUpdate(async ct =>
    {
        availableUpdate = await Updates.Check(ct);
        checkedUpdates = true;
    });

    Task DownloadUpdate() => RunUpdate(async ct =>
    {
        if (!PendingUpdate.CanInstall || preview != null)
            throw new InvalidOperationException("当前为开发或测试环境，请在已发布的单文件版中更新。");
        var progress = new Progress<int>(value =>
        {
            if (updateStop?.Token != ct) return;
            updatePercent = value;
            RefreshUpdate();
        });
        pendingUpdate = await Updates.Download(availableUpdate!, AppContext.BaseDirectory, progress, ct);
    });

    async Task RunUpdate(Func<CancellationToken, Task> action)
    {
        if (updateStop != null || pendingUpdate != null) return;
        using var stop = updateStop = new CancellationTokenSource();
        updatePercent = 0;
        updateError = "";
        checkedUpdates = false;
        RefreshUpdate();
        try { await action(stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            updateError = e switch
            {
                HttpRequestException or OperationCanceledException => "无法连接 GitHub 发布服务，请检查网络后重试。",
                JsonException => "发布信息格式异常，请稍后再试。",
                UnauthorizedAccessException => "无法写入程序目录。请把软件移到有写入权限的文件夹后重试。",
                _ => e.Message
            };
        }
        finally
        {
            updateStop = null;
            RefreshUpdate();
        }
    }

    async Task RestartForUpdate()
    {
        if (installingUpdate || pendingUpdate == null || settingsPanel == null) return;
        if (settingsPanel.HasChanges) { settingsPanel.Error("请先保存或放弃设置更改，再重启更新。"); return; }
        if (vm.PreparingImport || vm.Importing || ReplayView?.Exporting == true)
        {
            settingsPanel.Error("请等谱面导入或视频导出结束后再重启。");
            return;
        }
        installingUpdate = true;
        shell.IsEnabled = false;
        RefreshUpdate();
        try
        {
            vm.SaveJobs();
            await Task.Run(() => pendingUpdate.Install(Environment.ProcessPath!));
        }
        catch (Exception e)
        {
            pendingUpdate.Dispose();
            pendingUpdate = null;
            updateError = e.Message;
            installingUpdate = false;
            shell.IsEnabled = true;
            RefreshUpdate();
            return;
        }
        Closing -= AskBeforeClosing;
        Close();
    }
}
