# Read the same version that MSBuild embeds in ManiaDownloader.exe.
$project = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src/ManiaDownloader.csproj') -Raw -Encoding UTF8)
$version = $project.Project.PropertyGroup.Version
if ($version -cnotmatch '^[0-9]+\.[0-9]+(?:\.[0-9]+)?(?:-[a-z0-9]+(?:[.-][a-z0-9]+)*)?$') {
    throw "Invalid project version: $version"
}
$version
