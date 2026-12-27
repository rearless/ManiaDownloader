param([switch]$Live,[switch]$FourTest,[switch]$SayoTest,[switch]$SkipTests,[switch]$UiTest,[switch]$TrackerTest,[switch]$PlayerTest,[switch]$OfficialTest,[switch]$PackTest,[switch]$CloseTest,[switch]$AccountTest,[switch]$SettingsTest,[switch]$ReplayTest)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$version = & ./version.ps1
$publishDir = "dist/$version"
$executable = Join-Path $publishDir 'ManiaDownloader.exe'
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
if ($FourTest) { Invoke-CheckedDotnet run -c Release --project tests --no-restore -- --four-live }
if ($SayoTest) { Invoke-CheckedDotnet run -c Release --project tests --no-restore -- --sayo }
if ($OfficialTest) { Invoke-CheckedDotnet run -c Release --project tests --no-restore -- --official }
if ($AccountTest) { Invoke-CheckedDotnet run -c Release --project tests --no-restore -- --oauth-ui }
if ($ReplayTest) { Invoke-CheckedDotnet run -c Release --project tests --no-restore -- --replay-ui }
if ($SettingsTest) { Invoke-CheckedDotnet run -c Release --project tests --no-restore -- --settings-ui }
if ($CloseTest) { Invoke-CheckedDotnet run -c Release --project tests --no-restore -- --close }
Invoke-CheckedDotnet publish src/ManiaDownloader.csproj -c Release --no-restore -o $publishDir '-p:DebugType=None' '-p:DebugSymbols=false'
$checks = @()
if ($FourTest) { $checks += "four" }
if ($PackTest) { $checks += 'packs' }
if ($OfficialTest) { $checks += 'official' }
if ($SayoTest) { $checks += 'sayo' }
foreach ($provider in $checks) {
    $tmp = ".work/$provider-ui-" + [guid]::NewGuid().ToString('N')
    $p = Start-Process -FilePath (Resolve-Path -LiteralPath $executable) -ArgumentList "--ui-test-$provider $tmp" -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0 -or !(Test-Path "$tmp/done.txt")) { throw "$provider UI test failed. See $tmp" }
    Get-Content "$tmp/done.txt"
}
if ($UiTest) {
    $tmp = '.work/ui-' + [guid]::NewGuid().ToString('N')
    $p = Start-Process -FilePath (Resolve-Path -LiteralPath $executable) -ArgumentList "--ui-test $tmp" -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0 -or !(Test-Path "$tmp/done.txt")) { throw "UI test failed. See $tmp" }
    Get-Content "$tmp/done.txt"
}
if ($TrackerTest) {
    $tmp = '.work/tracker-' + [guid]::NewGuid().ToString('N')
    $p = Start-Process -FilePath (Resolve-Path -LiteralPath $executable) -ArgumentList "--ui-test-tracker $tmp" -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0 -or !(Test-Path "$tmp/done.txt")) { throw "Tracker UI test failed. See $tmp" }
    Get-Content "$tmp/done.txt"
}
if ($PlayerTest) {
    $tmp = '.work/player-' + [guid]::NewGuid().ToString('N')
    $p = Start-Process -FilePath (Resolve-Path -LiteralPath $executable) -ArgumentList "--ui-test-player $tmp" -WindowStyle Hidden -PassThru -Wait
    if ($p.ExitCode -ne 0 -or !(Test-Path "$tmp/done.txt")) { throw "Player UI test failed. See $tmp" }
    Get-Content "$tmp/done.txt"
}
Get-FileHash -LiteralPath $executable -Algorithm SHA256
