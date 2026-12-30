param([switch]$BuildOnly)

$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$cache = Join-Path $PSScriptRoot '.work\local-launch'
$output = Join-Path $cache 'app'
$exe = Join-Path $output 'ManiaDownloader.exe'
$log = Join-Path $cache 'build.log'
$stamp = Join-Path $cache 'build.inputs'
$title = 'Mania Downloader · 本地启动'

function Get-ManiaInputs {
    # Include names as well as times so deleting or renaming a file also invalidates the build.
    $src = [IO.DirectoryInfo](Join-Path $PSScriptRoot 'src')
    $files = @($src.EnumerateFiles())
    foreach ($dir in $src.EnumerateDirectories()) {
        if ($dir.Name -notin 'bin', 'obj') { $files += @($dir.EnumerateFiles('*', 'AllDirectories')) }
    }
    $files += [IO.FileInfo](Join-Path $PSScriptRoot 'config\defaults.json')
    $files += [IO.FileInfo]$PSCommandPath
    $files += @(Get-ChildItem -LiteralPath $PSScriptRoot -File | Where-Object {
        $_.Name -like 'Directory.*' -or $_.Name -in 'global.json','NuGet.Config'
    })
    $rows = foreach ($file in $files) {
        "$($file.FullName)|$($file.Length)|$($file.LastWriteTimeUtc.Ticks)"
    }
    ($rows | Sort-Object) -join "`n"
}

function Test-ManiaBuild {
    param([string]$Inputs)
    if (![IO.File]::Exists($stamp) -or [IO.File]::ReadAllText($stamp) -cne $Inputs) { return $false }
    foreach ($file in 'ManiaDownloader.exe','ManiaDownloader.dll','ManiaDownloader.deps.json',
                      'ManiaDownloader.runtimeconfig.json','coreclr.dll','defaults.json') {
        if (![IO.File]::Exists((Join-Path $output $file))) { return $false }
    }
    return $true
}

function Test-ManiaRunning {
    # Match the application's per-session mutex, excluding isolated UI tests.
    $appMutex = $null
    if (![Threading.Mutex]::TryOpenExisting('Local\ManiaDownloader-main', [ref]$appMutex)) { return $false }
    $appMutex.Dispose()
    return $true
}

# The launcher can run before the application has been built.
function Show-ManiaLaunchPrompt {
    param([string]$Message, [switch]$Retry)

    try {
        Add-Type -AssemblyName PresentationFramework
        $dialog = [Windows.Markup.XamlReader]::Parse(@'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        Width="480" SizeToContent="Height" WindowStartupLocation="CenterScreen"
        WindowStyle="None" ResizeMode="NoResize" AllowsTransparency="True" Background="Transparent"
        FontFamily="Microsoft YaHei UI" FontSize="13" Foreground="#F7F7FC" UseLayoutRounding="True">
    <Window.Resources>
        <Style TargetType="Button">
            <Setter Property="Height" Value="36"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Background" Value="Transparent"/>
            <Setter Property="Foreground" Value="#ABB1C2"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border Background="{TemplateBinding Background}" CornerRadius="8">
                            <Border Name="Tint" CornerRadius="8" Padding="13,0">
                                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                            </Border>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Tint" Property="Background" Value="#12FFFFFF"/></Trigger>
                            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Tint" Property="Background" Value="#20000000"/></Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>
    <Border CornerRadius="14" Background="#14161D" BorderBrush="#343745" BorderThickness="1" Padding="22">
        <StackPanel>
            <DockPanel Name="Header" Background="Transparent">
                <Button DockPanel.Dock="Right" Content="&#xE711;" FontFamily="Segoe MDL2 Assets" IsCancel="True" AutomationProperties.Name="关闭"/>
                <TextBlock Name="Heading" FontSize="19" FontWeight="SemiBold" VerticalAlignment="Center"/>
            </DockPanel>
            <TextBox Name="Details" IsReadOnly="True" TextWrapping="Wrap" VerticalScrollBarVisibility="Auto"
                     Background="Transparent" BorderThickness="0" Foreground="#ABB1C2" Margin="0,14,0,20"/>
            <StackPanel Orientation="Horizontal" HorizontalAlignment="Right">
                <Button Name="Cancel" Content="取消" Margin="0,0,10,0" Visibility="Collapsed"/>
                <Button Name="Accept" Content="知道了" Background="#FF7889" Foreground="#241317" FontWeight="SemiBold" IsDefault="True"/>
            </StackPanel>
        </StackPanel>
    </Border>
</Window>
'@)
    }
    catch {
        # A non-STA host or a missing WPF runtime still needs to report the original error.
        Add-Type -AssemblyName System.Windows.Forms
        if ($Retry) { return [Windows.Forms.MessageBox]::Show($Message, $title, 'RetryCancel', 'Information') -eq 'Retry' }
        [void][Windows.Forms.MessageBox]::Show($Message, $title, 'OK', 'Error')
        return $false
    }
    $dialog.Title = $title
    $dialog.FindName('Header').Add_MouseLeftButtonDown({ $dialog.DragMove() })
    $dialog.FindName('Heading').Text = if ($Retry) { 'Mania Downloader 已在运行' } else { 'Mania Downloader 启动失败' }
    $dialog.FindName('Details').MaxHeight = [Windows.SystemParameters]::WorkArea.Height * 0.5
    $dialog.FindName('Details').Text = $Message
    if ($Retry) {
        $dialog.FindName('Cancel').Visibility = 'Visible'
        $dialog.FindName('Cancel').Add_Click({ $dialog.Close() })
        $dialog.FindName('Accept').Content = '重试'
    }
    $dialog.FindName('Accept').Add_Click({ $dialog.DialogResult = $true })
    return $dialog.ShowDialog() -eq $true
}

$first = $false
$launcher = [Threading.Mutex]::new($true, 'Local\ManiaDownloader-local-launch', [ref]$first)
try {
    if (!$first) {
        if ($BuildOnly) { throw '本地启动器正在运行。' }
        return
    }
    while (!$BuildOnly -and (Test-ManiaRunning)) {
        $restore = $null
        if ([Threading.EventWaitHandle]::TryOpenExisting('Local\ManiaDownloader-restore', [ref]$restore)) {
            try { [void]$restore.Set() } finally { $restore.Dispose() }
            return
        }
        $message = "请先退出正在运行的 Mania Downloader。如果窗口已隐藏，请右键点击系统托盘图标，选择「退出软件」。`n`n退出后点「重试」即可编译并打开本地最新版。"
        if (!(Show-ManiaLaunchPrompt -Message $message -Retry)) { return }
    }

    Set-Location -LiteralPath $PSScriptRoot
    [void][IO.Directory]::CreateDirectory($cache)
    $inputs = Get-ManiaInputs
    if (!(Test-ManiaBuild $inputs)) {
        $dotnet = Join-Path $PSScriptRoot '.work\dotnet\dotnet.exe'
        if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe).Source }

        # A failed or interrupted build must never make a previous binary look current.
        [IO.File]::Delete($stamp)
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        & $dotnet build src/ManiaDownloader.csproj -c Release --artifacts-path $cache --output $output '-p:NuGetAudit=false' --nologo 2>&1 |
            Out-File -LiteralPath $log -Encoding utf8
        if ($LASTEXITCODE -ne 0 -or ![IO.File]::Exists($exe)) {
            $detail = Get-Content -LiteralPath $log -Encoding utf8 -Tail 6 | Out-String
            throw "本次编译失败，未启动旧版。`n`n$detail`n完整日志：$log"
        }
        [IO.File]::WriteAllText($stamp, $inputs)
    }

    if ($BuildOnly) { return $exe }
    # --local uses the same AppUserModelID as the desktop and taskbar shortcuts.
    Start-Process -FilePath $exe -WorkingDirectory $output -WindowStyle Normal -ArgumentList '--local'
}
catch {
    if ($BuildOnly) { throw }
    [void](Show-ManiaLaunchPrompt -Message $_.Exception.Message)
    exit 1
}
finally {
    if ($first) { $launcher.ReleaseMutex() }
    $launcher.Dispose()
}
