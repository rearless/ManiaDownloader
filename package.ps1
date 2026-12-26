param([switch]$UseExistingBuild)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
if (!$UseExistingBuild) { & ./build.ps1 }
Copy-Item -LiteralPath 'README.md' -Destination 'dist/README.md' -Force
Copy-Item -LiteralPath 'docs' -Destination 'dist' -Recurse -Force
Compress-Archive -Path 'dist/ManiaDownloader.exe','dist/defaults.json','dist/README.md','dist/docs' -DestinationPath 'ManiaDownloader-win-x64.zip' -Force
$sourcePath = Join-Path $PSScriptRoot 'ManiaDownloader-source.zip'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$out=[IO.File]::Create($sourcePath)
$archive=[IO.Compression.ZipArchive]::new($out,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in (Get-ChildItem -LiteralPath 'src','tests','config','docs','README.md','build.ps1','package.ps1','.editorconfig','.gitignore' -Recurse -File)) {
        $relative=$file.FullName.Substring($PSScriptRoot.Length + 1).Replace('\','/')
        if ($relative -match '^(src|tests)/(obj|bin)/') { continue }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$file.FullName,$relative)
    }
} finally { $archive.Dispose(); $out.Dispose() }
Get-FileHash -Path 'ManiaDownloader-win-x64.zip','ManiaDownloader-source.zip'
