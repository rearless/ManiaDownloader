using Microsoft.Win32;

namespace Mania;

internal sealed partial class ReplayPage
{
    sealed record RecordingSettings(string Directory = "", ReplayCoverStyle Style = ReplayCoverStyle.Prism);

    void Save()
    {
        if (timeline == null || ffmpeg == null || operation != null) return;
        var current = timeline;
        using var background = ReplayCanvas.DecodeBackground(current);
        var saved = vm.Store.Read("replay-recording", new RecordingSettings());
        var style = Enum.IsDefined(saved.Style) ? saved.Style : ReplayCoverStyle.Prism;
        var dialog = Modal(owner, "导出录制", 908, 558);
        dialog.MinHeight = Math.Min(425, SystemParameters.WorkArea.Height);
        var styles = Row();
        var wide = new Image { Name = "WideCover" };
        var classic = new Image { Name = "ClassicCover" };
        var artwork = new Grid();
        artwork.ColumnDefinitions.Add(new() { Width = new GridLength(4, GridUnitType.Star) });
        artwork.ColumnDefinitions.Add(new() { Width = new GridLength(16) });
        artwork.ColumnDefinitions.Add(new() { Width = new GridLength(3, GridUnitType.Star) });
        void Preview(Image image, int column, string ratio, string pixels)
        {
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var caption = Dock(T(ratio, 13, Light, true), T(pixels, 12, Muted)).Space(0, 7);
            var panel = Frame(image, bottom: caption);
            SetColumn(panel, column);
            artwork.Children.Add(panel);
        }
        Preview(wide, 0, "16:9", "1920 × 1080");
        Preview(classic, 2, "4:3", "1440 × 1080");
        string summary = $"{settings.Height}p  ·  {settings.Fps} fps  ·  MP4 视频和两张 PNG 封面";
        var info = T(summary, 12, Muted);
        var name = Edit(ReplayRecording.FolderName(current));
        name.Name = "RecordingName";
        name.MaxLength = 120;
        string root = saved.Directory;
        if (!Directory.Exists(root)) root = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (!Directory.Exists(root)) root = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var location = T(root);
        location.ToolTip = root;
        var confirm = Hot("开始导出", Confirm, "\uE74E");
        confirm.IsDefault = true;
        void RestoreSummary()
        {
            if (!confirm.IsEnabled) return;
            info.Text = summary;
            info.Foreground = B(Muted);
        }
        name.TextChanged += (_, _) => RestoreSummary();
        var browse = Btn("选择目录", () =>
        {
            var picker = new OpenFolderDialog { Title = "选择录制文件夹的保存位置", InitialDirectory = root };
            if (picker.ShowDialog(dialog) != true) return;
            location.ToolTip = location.Text = root = picker.FolderName;
            RestoreSummary();
        }, icon: "\uE8B7");
        void Confirm()
        {
            if (!Directory.Exists(root) || !ReplayRecording.ValidName(name.Text.Trim()))
            {
                info.Foreground = B(Gold);
                info.Text = !Directory.Exists(root) ? "请重新选择保存位置" : "请填写有效的文件夹名，避免使用路径符号或保留名称。";
                return;
            }
            dialog.DialogResult = true;
        }
        BitmapSource Picture(int width)
        {
            using var bitmap = ReplayCover.Render(current, settings, style, background, width);
            return BitmapSource.Create(width, bitmap.Height, 96, 96, PixelFormats.Bgra32, null,
                bitmap.GetPixels(), bitmap.ByteCount, bitmap.RowBytes);
        }
        void Select(ReplayCoverStyle next)
        {
            if (next == style && wide.Source != null && confirm.IsEnabled) return;
            style = next;
            styles.Children.Clear();
            foreach (var (key, label) in new[] { (ReplayCoverStyle.Prism, "清透光影"), (ReplayCoverStyle.Glow, "大字辉光") })
                styles.Children.Add(Toggle(label, style == key, () => Select(key)).Space(6));
            try
            {
                wide.Source = Picture(1920);
                classic.Source = Picture(1440);
                confirm.IsEnabled = true;
                RestoreSummary();
            }
            catch (Exception ex)
            {
                info.Text = "封面预览失败  " + ex.Message;
                info.Foreground = B(Gold);
                confirm.IsEnabled = false;
            }
        }
        Select(style);
        var footer = Col(Rule().Space(0, 0, 0, 12),
            Dock(location, browse.Space(12), T("保存位置", 13, Muted).Space(0, 0, 18)),
            Dock(name, left: T("文件夹名", 13, Muted).Space(0, 0, 18)).Space(0, 9),
            Dock(info, Row(Flat("取消", dialog.Close), confirm.Space(10))).Space(0, 16));
        if (!dialog.ShowModal(artwork, footer, styles)) return;
        vm.Store.Save("replay-recording", new RecordingSettings(root, style));
        _ = ExportTo(Path.Combine(root, name.Text.Trim()), style);
    }
}
