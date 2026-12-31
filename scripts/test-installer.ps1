param([Parameter(Mandatory)][string]$Setup)
$ErrorActionPreference = 'Stop'
$setupPath = (Resolve-Path -LiteralPath $Setup).Path
$dir = "$env:LOCALAPPDATA\Programs\PulseLab"
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PulseLab'
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'PulseLab.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'PulseLab.lnk'
function Assert-CleanProfile {
    foreach ($path in $dir,$key,$menu,$desktop) {
        if (Test-Path -LiteralPath $path) { throw "Unexpected existing install or shortcut: $path" }
    }
}
function Invoke-SetupProgram([string]$File, [string]$Options) {
    $process = Start-Process -FilePath $File -ArgumentList $Options -Wait -PassThru
    return $process.ExitCode
}
Assert-CleanProfile
$version = ([xml](Get-Content -Raw "$PSScriptRoot\..\Directory.Build.props")).Project.PropertyGroup.Version
$identity = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
"Elevated process: $($identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))"
foreach ($withDesktop in $false,$true) {
    $options = if ($withDesktop) { '/S /DESKTOP' } else { '/S' }
    if ((Invoke-SetupProgram $setupPath $options) -ne 0) { throw 'Installation failed' }
    try {
        $registration = Get-ItemProperty -LiteralPath $key
        if ($registration.InstallLocation -ne $dir -or $registration.DisplayVersion -ne $version -or
            $registration.UninstallString -ne ('"'+$dir+'\Uninstall.exe"')) { throw 'Registration mismatch' }
        if ((Test-Path -LiteralPath $desktop) -ne $withDesktop) { throw 'Desktop option mismatch' }
        $shell = New-Object -ComObject WScript.Shell
        foreach ($link in $menu,$desktop) {
            if ($link -eq $desktop -and !$withDesktop) { continue }
            if ($shell.CreateShortcut($link).TargetPath -ne "$dir\PulseLab.exe") { throw "Invalid shortcut $link" }
        }
        if ((& "$dir\cli\pulselab.exe" --version) -ne "pulselab $version") { throw 'Installed version mismatch' }
        if ((Invoke-SetupProgram $setupPath $options) -eq 0) { throw 'Duplicate install was accepted' }
        if (!$withDesktop) {
            $manifest = Get-Content "$dir\SHA256SUMS.txt"
            foreach ($line in $manifest) {
                $path = Join-Path $dir $line.Substring(66)
                if ($line.Substring(0,64) -ne (Get-FileHash -LiteralPath $path).Hash) { throw 'Installed payload mismatch' }
            }
            $hold = [IO.File]::Open("$dir\cli\pulselab.exe", 'Open', 'Read', 'None')
            try {
                [void](Invoke-SetupProgram "$dir\Uninstall.exe" '/S')
                if (!(Test-Path "$dir\PulseLab.exe") -or !(Test-Path $key) -or !(Test-Path "$dir\Uninstall.exe")) {
                    throw 'Uninstall removed files despite a locked CLI'
                }
            } finally { $hold.Dispose() }
            "$($manifest.Count) installed file hashes and locked CLI refusal passed"
        }
        $sentinel = Join-Path $dir ([guid]::NewGuid().ToString('N') + '.txt')
        Set-Content -LiteralPath $sentinel -Value 'preserve'
    } finally {
        if ((Invoke-SetupProgram "$dir\Uninstall.exe" '/S') -ne 0) { throw 'Uninstall failed' }
        for ($i=0; $i -lt 100 -and (Test-Path "$dir\Uninstall.exe"); $i++) { Start-Sleep -Milliseconds 100 }
    }
    if ((Get-Content -LiteralPath $sentinel) -ne 'preserve') { throw 'Uninstaller removed an unrelated file' }
    Remove-Item -LiteralPath $sentinel
    [IO.Directory]::Delete($dir, $false)
    Assert-CleanProfile
    "Install, shortcuts (desktop=$withDesktop), CLI, duplicate rejection, uninstall and retention passed"
}
