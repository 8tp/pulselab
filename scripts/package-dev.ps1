param([Parameter(Mandatory)][string]$Published, [string]$Destination = 'artifacts\dev')
$ErrorActionPreference = 'Stop'
$version = ([xml](Get-Content -Raw "$PSScriptRoot\..\Directory.Build.props")).Project.PropertyGroup.Version
$root = (Resolve-Path -LiteralPath $Published).Path.TrimEnd('\')
foreach ($name in 'PulseLab.exe','PulseLab.dll','cli\pulselab.exe','cli\pulselab.dll') {
    $file = Get-Item -LiteralPath (Join-Path $root $name)
    if ($file.VersionInfo.FileVersion -ne "$version.0") { throw "Wrong version: $file" }
}
if (!(Test-Path "$root\PulseLab.install") -or (Test-Path "$root\Uninstall.exe")) { throw 'Use a fresh portable folder' }
[void](New-Item -ItemType Directory -Path $Destination -Force)
$zip = Join-Path (Resolve-Path $Destination).Path "Unsigned-PulseLab-v$version-win-x64.zip"
if (Test-Path -LiteralPath $zip) { throw "Archive exists: $zip" }
$manifest = Join-Path $root 'SHA256SUMS.txt'
$lines = Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object FullName -ne $manifest | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant(), ($_.FullName.Substring($root.Length+1) -replace '\\','/')
}
$lines | Set-Content -LiteralPath $manifest -Encoding ascii
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File) {
        $name = $file.FullName.Substring($root.Length+1) -replace '\\','/'
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $name)
    }
} finally { $archive.Dispose() }
$hash = (Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant()
"$hash  $([IO.Path]::GetFileName($zip))" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
& "$PSScriptRoot\verify-package.ps1" -Zip $zip -Manifest "$zip.sha256"
Get-Content "$zip.sha256"
