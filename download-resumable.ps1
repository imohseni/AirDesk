function Get-ResumableFile {
    param(
        [Parameter(Mandatory)][string]$Uri,
        [Parameter(Mandatory)][string]$Destination,
        [Parameter(Mandatory)][long]$ExpectedBytes
    )
    $noProgress = 0
    while ($true) {
        $before = if (Test-Path -LiteralPath $Destination) { (Get-Item -LiteralPath $Destination).Length } else { 0L }
        if ($before -eq $ExpectedBytes) { return }
        if ($before -gt $ExpectedBytes) { throw "Download exceeds expected size. Rename the partial file and retry: $Destination" }
        Write-Host ("Downloading MSYS2, {0:N1} / {1:N1} MB. Interrupted transfers will resume." -f ($before / 1MB), ($ExpectedBytes / 1MB))
        & curl.exe --fail --location --show-error --progress-bar --connect-timeout 25 --speed-limit 1024 --speed-time 90 --continue-at - $Uri --output $Destination
        $result = $LASTEXITCODE
        $after = if (Test-Path -LiteralPath $Destination) { (Get-Item -LiteralPath $Destination).Length } else { 0L }
        if ($after -eq $ExpectedBytes) { return }
        if ($after -gt $ExpectedBytes) { throw "Download exceeds expected size. Rename the partial file and retry: $Destination" }
        if ($result -eq 33 -and $before -gt 0) {
            throw "The server or proxy refused to resume the download. Partial file kept at $Destination."
        }
        if ($after -gt $before) { $noProgress = 0 } else { $noProgress++ }
        if ($noProgress -ge 6) {
            throw "Download made no progress after 6 attempts. Partial file kept at $Destination. Run setup again to resume."
        }
        Write-Host "Transfer interrupted (curl exit $result). Resuming in a moment..."
        Start-Sleep -Seconds ([Math]::Min(30, 2 * [Math]::Max(1, $noProgress)))
    }
}
