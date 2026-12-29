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
        Add-Type -AssemblyName System.Windows.Forms
        $message = "请先退出正在运行的 Mania Downloader。如果窗口已隐藏，请右键点击系统托盘图标，选择「退出软件」。`n`n退出后点「重试」即可编译并打开本地最新版。"
        if ([Windows.Forms.MessageBox]::Show($message, $title, 'RetryCancel', 'Information') -ne 'Retry') { return }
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
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, $title, 'OK', 'Error')
    exit 1
}
finally {
    if ($first) { $launcher.ReleaseMutex() }
    $launcher.Dispose()
}
