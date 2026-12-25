param([string]$MsysRoot)
$ErrorActionPreference = 'Stop'
$tools = Join-Path $PSScriptRoot '.tools'
if (!$MsysRoot) {
    if (Test-Path 'C:\msys64\usr\bin\bash.exe') { $MsysRoot = 'C:\msys64' }
    else { $MsysRoot = Join-Path $tools 'msys64' }
}
$bash = Join-Path $MsysRoot 'usr\bin\bash.exe'
if (!(Test-Path -LiteralPath $bash)) {
    $expected = Join-Path $tools 'msys64'
    if ($MsysRoot -ne $expected) { throw "MSYS2 not found at $MsysRoot" }
    New-Item -ItemType Directory -Force -Path $tools | Out-Null
    $archive = Join-Path $tools 'msys2-base.tar.xz'
    . (Join-Path $PSScriptRoot 'download-resumable.ps1')
    Get-ResumableFile -Uri 'https://repo.msys2.org/distrib/x86_64/msys2-base-x86_64-20261216.tar.xz' -Destination $archive -ExpectedBytes 43212840
    if (Test-Path -LiteralPath $MsysRoot) { throw "Incomplete MSYS2 folder exists at $MsysRoot. Rename it and retry." }
    $staging = Join-Path $tools ("msys2-extract-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $staging | Out-Null
    $extractor = Join-Path $PSScriptRoot 'extract-msys2.py'
    $launcher = Get-Command py.exe -ErrorAction SilentlyContinue
    if ($launcher) {
        & $launcher.Source -3 $extractor $archive $staging
    } else {
        $python = Get-Command python.exe -ErrorAction SilentlyContinue
        if (!$python) { throw 'Python 3.9 or newer is required to extract this archive. Install Python, then retry. The download is preserved.' }
        & $python.Source $extractor $archive $staging
    }
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $staging 'msys64\usr\bin\bash.exe'))) { throw "MSYS2 extraction failed. The archive is preserved; staging files are at $staging." }
    Move-Item -LiteralPath (Join-Path $staging 'msys64') -Destination $MsysRoot
    Remove-Item -LiteralPath $staging
}
$source = Join-Path $PSScriptRoot 'vendor\UxPlay'
if (!(Test-Path -LiteralPath (Join-Path $source 'CMakeLists.txt'))) { throw 'UxPlay source missing.' }
$env:MSYSTEM = 'UCRT64'
$env:CHERE_INVOKING = '1'
$env:POPCORNAIRPLAY_SOURCE = $source
& $bash --login -c 'pacman -Syu --noconfirm'
if ($LASTEXITCODE -ne 0) {
    # Core updates can require a fresh MSYS2 shell.
    & $bash --login -c 'pacman -Syu --noconfirm'
    if ($LASTEXITCODE -ne 0) { throw 'MSYS2 update failed. See output above.' }
}
$buildScript = Join-Path $PSScriptRoot 'build-engine.sh'
$unixScript = (& (Join-Path $MsysRoot 'usr\bin\cygpath.exe') -u $buildScript).Trim()
& $bash --login $unixScript
if ($LASTEXITCODE -ne 0) { throw 'MSYS2 package installation or UxPlay build failed. See output above.' }
$engine = Join-Path $PSScriptRoot 'engine\current'
New-Item -ItemType Directory -Force -Path $engine | Out-Null
Copy-Item -LiteralPath (Join-Path $source 'build\uxplay.exe') -Destination $engine -Force
Copy-Item -LiteralPath (Join-Path $source 'build\renderers\popcornairplay-fingerprint.exe') -Destination $engine -Force
if ($MsysRoot -eq (Join-Path $tools 'msys64')) { $MsysRoot = '..\..\.tools\msys64' }
Set-Content -LiteralPath (Join-Path $engine 'runtime.txt') -Value $MsysRoot -Encoding UTF8
Write-Host 'Build complete. Start PopCornAirplay and select Start receiver.'
