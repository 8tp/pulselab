param([Parameter(Mandatory)][string]$Zip, [Parameter(Mandatory)][string]$Manifest,
      [string]$Tag, [string]$Signer, [string]$Signature)
$ErrorActionPreference = 'Stop'
$hash = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
if ((Get-Content -Raw -LiteralPath $Manifest).TrimEnd() -cne "$hash  $([IO.Path]::GetFileName($Zip))") {
    throw 'Archive checksum or filename mismatch'
}
if (-not $Tag) { return }
if ($Tag -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' -or
    $Zip -cne "PulseLab-$Tag-win-x64.zip" -or -not $Signer -or -not $Signature) { throw 'Missing release identity' }
$key = [Security.Cryptography.RSA]::Create()
$key.ImportFromPem((Get-Content -Raw "$PSScriptRoot/../src/PulseLab.App/UpdatePublicKey.pem"))
if ($key.KeySize -lt 2048 -or -not $key.VerifyData([IO.File]::ReadAllBytes((Resolve-Path $Manifest).Path),
    [IO.File]::ReadAllBytes((Resolve-Path $Signature).Path), [Security.Cryptography.HashAlgorithmName]::SHA256,
    [Security.Cryptography.RSASignaturePadding]::Pkcs1)) { throw 'Manifest verification failed' }
$root = Join-Path $env:RUNNER_TEMP ([Guid]::NewGuid())
try {
    Expand-Archive -LiteralPath $Zip -DestinationPath $root
    foreach ($binary in 'PulseLab.exe','cli/pulselab.exe','PulseLab.dll','cli/pulselab.dll') {
        $file = Get-Item (Join-Path $root $binary)
        if ($file.VersionInfo.FileVersion -ne "$($Tag.Substring(1)).0") { throw "Version mismatch for $file" }
        $sig = Get-AuthenticodeSignature -LiteralPath $file.FullName
        if (-not $sig.TimeStamperCertificate -or $sig.Status -ne 'Valid' -or $sig.SignerCertificate.Thumbprint -ne $Signer) { throw "Invalid publisher on $file" }
    }
    $actual = Get-ChildItem $root -Recurse -File | Where-Object Name -ne 'SHA256SUMS.txt' | ForEach-Object {
        "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), ($_.FullName.Substring($root.Length+1) -replace '\\','/')
    }
    if (Compare-Object $actual (Get-Content "$root/SHA256SUMS.txt") -CaseSensitive) { throw 'File manifest mismatch' }
} finally { if (Test-Path $root) { Remove-Item $root -Recurse -Force } }
