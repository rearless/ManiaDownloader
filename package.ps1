param([switch]$UseExistingBuild)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$version = & ./version.ps1
$publishDir = "dist/$version"
$winPath = Join-Path $PSScriptRoot "ManiaDownloader-$version-win-x64.zip"
$sourcePath = Join-Path $PSScriptRoot "ManiaDownloader-$version-source.zip"
if (!$UseExistingBuild) { & ./build.ps1 }
$exe = Get-Item -LiteralPath "$publishDir/ManiaDownloader.exe"
if ($exe.VersionInfo.ProductVersion.Split('+')[0] -cne $version) {
    throw "Published executable version does not match $version"
}
Copy-Item -LiteralPath 'README.md','docs' -Destination $publishDir -Recurse -Force
Compress-Archive -LiteralPath $exe.FullName,"$publishDir/defaults.json",'README.md','docs' -DestinationPath $winPath -Force
Add-Type -AssemblyName System.IO.Compression.FileSystem
$out=[IO.File]::Create($sourcePath)
$archive=[IO.Compression.ZipArchive]::new($out,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in (Get-ChildItem -LiteralPath 'src','tests','config','docs','README.md','build.ps1','package.ps1','version.ps1','.github/workflows','.editorconfig','.gitignore' -Recurse -File)) {
        $relative=$file.FullName.Substring($PSScriptRoot.Length + 1).Replace('\','/')
        if ($relative -match '^(src|tests)/(obj|bin)/') { continue }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.FullName,$relative)
    }
} finally { $archive.Dispose(); $out.Dispose() }
Get-FileHash -LiteralPath $winPath,$sourcePath -Algorithm SHA256
