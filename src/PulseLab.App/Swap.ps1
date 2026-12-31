function Confirm-PulseStage([string]$Dir, [string]$Digest) {
    $manifest = Join-Path $Dir 'SHA256SUMS.txt'
    if ((Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash -ne $Digest) { throw 'Stage manifest changed' }
    $expected = @{}
    foreach ($line in Get-Content -LiteralPath $manifest) {
        if ($line -notmatch '^([a-fA-F0-9]{64})  (.+)$' -or $expected.ContainsKey($Matches[2])) { throw 'Invalid stage manifest' }
        $expected[$Matches[2]] = $Matches[1]
    }
    foreach ($item in Get-ChildItem -LiteralPath $Dir -Recurse -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link in stage' }
        if ($item.PSIsContainer -or $item.FullName -eq $manifest) { continue }
        $name = $item.FullName.Substring($Dir.Length+1) -replace '\\','/'
        if (-not $expected.ContainsKey($name) -or (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne $expected[$name]) {
            throw "Stage mismatch for $name"
        }
        $expected.Remove($name)
    }
    if ($expected.Count) { throw 'Missing staged files' }
}

# Loaded by the updater or dot-sourced by scripts/test-swap.ps1. Never remove the only original.
function Invoke-PulseSwap {
    param([string]$Install, [string]$Stage, [scriptblock]$WaitForExit, [scriptblock]$StartNew,
          [scriptblock]$RestartOld, [scriptblock]$Move = { param($a,$b) [IO.Directory]::Move($a,$b) })
    $pending = "$Install.pending"
    if (-not (& $WaitForExit)) { throw 'Previous process still running' }
    if (Test-Path -LiteralPath $pending) {
        if (-not (Test-Path -LiteralPath "$pending\PulseLab.exe" -PathType Leaf)) { throw 'Invalid pending backup' }
        if (Test-Path -LiteralPath $Install) { & $Move $Install "$Install.failed-$([Guid]::NewGuid())" }
        & $Move $pending $Install
        & $RestartOld
        throw 'Recovered interrupted update. Retry from the restored application.'
    }
    foreach ($dir in @($Install, $Stage)) {
        if (-not (Test-Path -LiteralPath "$dir\PulseLab.exe" -PathType Leaf)) { throw 'Missing application' }
    }
    & $Move $Install $pending
    try {
        & $Move $Stage $Install
        if (-not (& $StartNew)) { throw 'New version exited early or timed out' }
    } catch {
        if (Test-Path -LiteralPath $Install) { & $Move $Install "$Install.failed-$([Guid]::NewGuid())" }
        & $Move $pending $Install
        & $RestartOld
        throw
    }
    & $Move $pending "$Install.old-$([Guid]::NewGuid())"
}

function Start-PulseSwap([int]$OldPid, [string]$Install, [string]$Stage, [string]$Log, [string]$Digest) {
    $ErrorActionPreference = 'Stop'
    $exe = Join-Path $Install 'PulseLab.exe'
    try {
        Invoke-PulseSwap $Install $Stage {
            $old = Get-Process -Id $OldPid -ErrorAction SilentlyContinue
            return (-not $old -or $old.WaitForExit(120000))
        } {
            Confirm-PulseStage $Install $Digest
            $app = Start-Process -FilePath $exe -WorkingDirectory $Install -PassThru
            if ($app.WaitForExit(4000)) { return $false }
            for ($i = 0; $i -lt 32; $i++) {
                $app.Refresh()
                if ($app.MainWindowHandle -ne 0 -and $app.Responding) { return $true }
                if ($app.WaitForExit(500)) { return $false }
            }
            if (-not $app.HasExited) { $app.Kill(); [void]$app.WaitForExit(10000) }
            return $false
        } { Start-Process -FilePath $exe -WorkingDirectory $Install }
        Add-Content -LiteralPath $Log -Value 'New version running. Previous folder retained.'
    } catch {
        Add-Content -LiteralPath $Log -Value $_.Exception.Message
        exit 1
    }
}
