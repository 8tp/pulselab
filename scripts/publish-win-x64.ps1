param(
    [string]$Runtime = 'win-x64',
    [string]$Output = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Output) { $Output = Join-Path $root "publish\$Runtime" }

if ((Test-Path -LiteralPath $Output) -and (Get-ChildItem -LiteralPath $Output -Force | Select-Object -First 1)) {
    throw "Choose a new empty publish folder: $Output"
}
Write-Host "Publishing PulseLab app ($Runtime, self-contained) -> $Output"
dotnet publish (Join-Path $root 'src\PulseLab.App\PulseLab.App.csproj') -c Release -r $Runtime --self-contained true -p:PublishReadyToRun=true -p:DebugType=embedded -o $Output
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (App) failed' }

$cliOut = Join-Path $Output 'cli'
Write-Host "Publishing pulselab CLI -> $cliOut"
dotnet publish (Join-Path $root 'src\PulseLab.Cli\PulseLab.Cli.csproj') -c Release -r $Runtime --self-contained true -p:PublishReadyToRun=true -p:DebugType=embedded -o $cliOut
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (CLI) failed' }

"PulseLab portable $Runtime" | Set-Content (Join-Path $Output 'PulseLab.install') -Encoding ascii
foreach ($file in 'README.md', 'CHANGELOG.md', 'LICENSE', 'CONTRIBUTING.md', 'SECURITY.md', 'CODE_OF_CONDUCT.md', 'THIRD-PARTY-NOTICES.md') {
    Copy-Item (Join-Path $root $file) $Output -Force
}
$docs = New-Item -ItemType Directory -Path (Join-Path $Output 'docs')
foreach ($name in 'building.md','measurement-model.md','releasing.md','scoring.md','diagnostics.md','integrations.md','architecture.md','gallery.md','images') {
    Copy-Item -LiteralPath (Join-Path $root "docs\$name") -Destination $docs.FullName -Recurse
}
Copy-Item -LiteralPath (Join-Path $root 'assets') -Destination (Join-Path $Output 'assets') -Recurse

Get-ChildItem $Output -Filter '*.exe' | Select-Object Name, Length | Format-Table -AutoSize
Write-Host "Done. Run: $(Join-Path $Output 'PulseLab.exe')"
