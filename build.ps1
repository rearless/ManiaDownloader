param([switch]$Live,[switch]$SayoTest,[switch]$SkipTests,[switch]$UiTest,[switch]$TrackerTest,[switch]$PlayerTest)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$dotnet = if (Test-Path '.work/dotnet/dotnet.exe') { (Resolve-Path '.work/dotnet/dotnet.exe').Path } else { (Get-Command dotnet).Source }
function Invoke-CheckedDotnet {
    & $dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet exit code $LASTEXITCODE" }
}
Invoke-CheckedDotnet restore tests/Tests.csproj '-p:NuGetAudit=false'
Invoke-CheckedDotnet build src/ManiaDownloader.csproj -c Release --no-restore
if (!$SkipTests) {
    if ($Live) { Invoke-CheckedDotnet run -c Release --project tests --no-restore -- --live }
    else { Invoke-CheckedDotnet run -c Release --project tests --no-restore }
}
if ($SayoTest) { Invoke-CheckedDotnet run -c Release --project tests --no-restore -- --sayo }
Invoke-CheckedDotnet publish src/ManiaDownloader.csproj -c Release --no-restore -o dist/1.5 '-p:DebugType=None' '-p:DebugSymbols=false'
if ($SayoTest) {
    $tmp = '.work/sayo-ui-' + [guid]::NewGuid().ToString('N')
    $p = Start-Process -FilePath (Resolve-Path 'dist/1.5/ManiaDownloader.exe') -ArgumentList "--ui-test-sayo $tmp" -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0 -or !(Test-Path "$tmp/done.txt")) { throw "SayoBot UI test failed. See $tmp" }
    Get-Content "$tmp/done.txt"
}
if ($UiTest) {
    $tmp = '.work/ui-' + [guid]::NewGuid().ToString('N')
    $p = Start-Process -FilePath (Resolve-Path 'dist/1.5/ManiaDownloader.exe') -ArgumentList "--ui-test $tmp" -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0 -or !(Test-Path "$tmp/done.txt")) { throw "UI test failed. See $tmp" }
    Get-Content "$tmp/done.txt"
}
if ($TrackerTest) {
    $tmp = '.work/tracker-' + [guid]::NewGuid().ToString('N')
    $p = Start-Process -FilePath (Resolve-Path 'dist/1.5/ManiaDownloader.exe') -ArgumentList "--ui-test-tracker $tmp" -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0 -or !(Test-Path "$tmp/done.txt")) { throw "Tracker UI test failed. See $tmp" }
    Get-Content "$tmp/done.txt"
}
if ($PlayerTest) {
    $tmp = '.work/player-' + [guid]::NewGuid().ToString('N')
    $p = Start-Process -FilePath (Resolve-Path 'dist/1.5/ManiaDownloader.exe') -ArgumentList "--ui-test-player $tmp" -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0 -or !(Test-Path "$tmp/done.txt")) { throw "Player UI test failed. See $tmp" }
    Get-Content "$tmp/done.txt"
}
Get-FileHash dist/1.5/ManiaDownloader.exe -Algorithm SHA256
