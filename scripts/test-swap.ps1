$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/../src/PulseLab.App/Swap.ps1"
$root = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid())
try {
    foreach ($case in 'success','missing','timeout','locked','failedmove','launch','earlyexit','afterbackup','afterinstall','rollbacklocked') {
        $install = Join-Path $root "$case/app"
        $stage = "$install.stage"
        $pending = "$install.pending"
        [void][IO.Directory]::CreateDirectory($install)
        [void][IO.Directory]::CreateDirectory($stage)
        'old' | Set-Content "$install/PulseLab.exe"
        if ($case -ne 'missing') { 'new' | Set-Content "$stage/PulseLab.exe" }
        if ($case -in 'afterbackup','afterinstall') { [IO.Directory]::Move($install,$pending) }
        if ($case -eq 'afterinstall') { [IO.Directory]::Move($stage,$install) }
        $state = @{ restarted = $false }
        $failed = $false
        try {
            Invoke-PulseSwap $install $stage { $case -ne 'timeout' } {
                if ($case -eq 'launch') { throw 'Failed to start' }
                $case -notin 'earlyexit','rollbacklocked'
            } { $state.restarted = $true } {
                param($a,$b)
                if (($case -eq 'locked' -and $b -eq $pending) -or ($case -eq 'failedmove' -and $a -eq $stage) -or
                    ($case -eq 'rollbacklocked' -and $a -eq $pending)) { throw 'Simulated file lock' }
                [IO.Directory]::Move($a,$b)
            }
        } catch { $failed = $true }
        if ($failed -eq ($case -eq 'success')) { throw "Unexpected status for $case" }
        if ($case -eq 'rollbacklocked') {
            if ((Get-Content "$pending/PulseLab.exe") -ne 'old') { throw 'Lost pending backup' }
            continue
        }
        $expected = if ($case -eq 'success') { 'new' } else { 'old' }
        if ((Get-Content "$install/PulseLab.exe") -ne $expected) { throw "Wrong version for $case" }
        if ($state.restarted -ne ($case -in 'failedmove','launch','earlyexit','afterbackup','afterinstall')) { throw "Restart mismatch for $case" }
    }
    $dir = Join-Path $root 'integrity'
    [void][IO.Directory]::CreateDirectory($dir)
    'expected' | Set-Content "$dir/PulseLab.exe"
    "$((Get-FileHash "$dir/PulseLab.exe").Hash)  PulseLab.exe" | Set-Content "$dir/SHA256SUMS.txt"
    $digest = (Get-FileHash "$dir/SHA256SUMS.txt").Hash
    Confirm-PulseStage $dir $digest
    'changed' | Set-Content "$dir/PulseLab.exe"
    $rejected = $false
    try { Confirm-PulseStage $dir $digest } catch { $rejected = $true }
    if (-not $rejected) { throw 'Staging tampering went undetected' }
    '10 swap scenarios and staged file integrity passed'
} finally { if (Test-Path $root) { Remove-Item $root -Recurse -Force } }
