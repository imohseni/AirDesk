param(
    [string]$MsysRoot,
    [string]$Output,
    [string]$Archive
)
$ErrorActionPreference = 'Stop'
if (!$Output) {
    [xml]$project = Get-Content (Join-Path $PSScriptRoot 'PopCornAirplay\PopCornAirplay.csproj') -Raw
    $version = $project.Project.PropertyGroup.Version
    $Output = Join-Path $PSScriptRoot "dist\PopCornAirplay-v$version"
}
if (!$MsysRoot) {
    $MsysRoot = (Get-Content (Join-Path $PSScriptRoot 'engine\current\runtime.txt') -Raw).Trim()
    if (![IO.Path]::IsPathRooted($MsysRoot)) {
        $MsysRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot "engine\current\$MsysRoot"))
    }
}
$Output = [System.IO.Path]::GetFullPath($Output)
if (!$Archive) { $Archive = Join-Path (Split-Path $Output -Parent) ((Split-Path $Output -Leaf) + '-win-x64.zip') }
if ((Test-Path -LiteralPath $Output) -or (Test-Path -LiteralPath $Archive) -or (Test-Path -LiteralPath ($Archive + '.partial'))) {
    throw 'Output and archive must be new paths. Choose a different -Output or -Archive.'
}
$launcher = (Get-Command py.exe -ErrorAction Stop).Source
$engine = Join-Path $PSScriptRoot 'engine\current\uxplay.exe'
& dotnet publish (Join-Path $PSScriptRoot 'PopCornAirplay\PopCornAirplay.csproj') -c Release -r win-x64 --self-contained true -o $Output -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:SatelliteResourceLanguages=en -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
& $launcher -3 (Join-Path $PSScriptRoot 'scripts\package-media.py') --ucrt (Join-Path $MsysRoot 'ucrt64') --engine $engine --output (Join-Path $Output 'media')
if ($LASTEXITCODE -ne 0) { throw 'Media packaging failed' }
& $launcher -3 (Join-Path $PSScriptRoot 'scripts\package-sources.py') --output $Output
if ($LASTEXITCODE -ne 0) { throw 'Source packaging failed' }
& $launcher -3 (Join-Path $PSScriptRoot 'scripts\archive-offline.py') --folder $Output --zip $Archive
if ($LASTEXITCODE -ne 0) { throw 'Archive creation failed' }
Write-Host "Offline package: $Archive"
