param([Parameter(Mandatory=$true)][string]$MediaDirectory)
$ErrorActionPreference = 'Stop'
$media = (Resolve-Path -LiteralPath $MediaDirectory).Path
foreach ($locale in @('unset', 'malformed')) {
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $media 'uxplay.exe'
    $start.WorkingDirectory = $media
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.RedirectStandardInput = $true
    foreach ($name in @('LANGUAGE', 'LC_ALL', 'LC_MESSAGES', 'LANG')) { $start.EnvironmentVariables.Remove($name) }
    if ($locale -eq 'malformed') { $start.EnvironmentVariables['LANG'] = '.UTF-8' }
    $start.EnvironmentVariables['PATH'] = (Join-Path $media 'bin') + ';' + (Join-Path $env:SystemRoot 'System32')
    $start.EnvironmentVariables['GST_PLUGIN_SYSTEM_PATH_1_0'] = Join-Path $media 'lib/gstreamer-1.0'
    $start.EnvironmentVariables['GST_PLUGIN_PATH_1_0'] = ''
    $start.EnvironmentVariables['GST_PLUGIN_SCANNER_1_0'] = Join-Path $media 'bin/gst-plugin-scanner.exe'
    $start.EnvironmentVariables['GIO_EXTRA_MODULES'] = Join-Path $media 'lib/gio/modules'
    $start.EnvironmentVariables['SSL_CERT_FILE'] = Join-Path $media 'etc/ssl/certs/ca-bundle.crt'
    $start.EnvironmentVariables['POPCORNAIRPLAY_PLAYER_CONTROL'] = '1'
    $start.Arguments = '-n PopCornAirplayRegression -nh -pin -h265 -fps 60 -hls -vs d3d11videosink -d'
    $process = [System.Diagnostics.Process]::Start($start)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    try {
        Start-Sleep -Seconds 8
        if ($process.HasExited) { throw "Receiver exited with code $($process.ExitCode) for $locale" }
    } finally {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $output = $stdout.GetAwaiter().GetResult() + "`n" + $stderr.GetAwaiter().GetResult()
        $process.Dispose()
        if ($output -match 'assertion failed|Bail out!') { throw "Assertion failed for $locale" }
    }
    if ($output -notmatch 'advertised AirPlay service') { throw "AirPlay advertisement missing for $locale" }
    Write-Host "Receiver startup and AirPlay advertisement passed with locale $locale"
}
