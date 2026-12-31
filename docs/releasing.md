# Releasing

Versions 0.0.x are pilot releases. They are not signed, and GitHub marks them as pre-releases. From 0.1.0 on a release has to be signed.

The app's update check has no address (`UpdateService.Feed` is null) and no key, so it is off. Settings has a button that opens the
releases page instead.

## Pilot release

1. Set the version in `Directory.Build.props` and add it to `CHANGELOG.md`. The release page shows that section.
2. Check [a recording](building.md#check-a-recording) and the installer on a real PC.
3. Push the tag `v0.0.X` for a commit on `main`. [`pilot.yml`](../.github/workflows/pilot.yml) runs all of CI on it and publishes the installer,
   the ZIP and `SHA256SUMS.txt`. In a public repository it also records where the files were built, which is how
   [a download can be checked](../SECURITY.md#downloads).

A pilot does not update itself and the installer does not replace an older one: uninstall it, then run the new Setup file. Runs and settings stay.

## Signed release

[`release.yml`](../.github/workflows/release.yml) runs for a tag `vX.Y.Z` and stops if a certificate, key or matching version is missing.

### Once

1. Get a code signing certificate. Store it as the secrets `WINDOWS_CSC_LINK` (PFX as Base64) and `WINDOWS_CSC_KEY_PASSWORD`, and its thumbprint as
   the variable `WINDOWS_SIGNER_THUMBPRINT`.
2. Make a separate RSA key for updates, 2048 bits or more. Store the private key as the secret `UPDATE_SIGNING_KEY_PEM` and put the public
   key into `src/PulseLab.App/UpdatePublicKey.pem`. An app accepts only updates signed with the key it was built with, so a new key
   needs one release that is still signed with the old one.
3. Protect the tags and the secrets.

### For each release

1. Set the version in `Directory.Build.props` and add it to `CHANGELOG.md`.
2. Check [a recording](building.md#check-a-recording) and the installer on a real PC.
3. Push the tag. The workflow tests, signs, checks its own result with the code the app uses for updates, and publishes three files:

| File | |
|---|---|
| `PulseLab-vX.Y.Z-win-x64.zip` | The app. Inside, `SHA256SUMS.txt` lists all files |
| `SHA256SUMS.txt` | The checksum of the ZIP |
| `SHA256SUMS.sig` | The signature of that line, made with the update key |

## How an update works

The app takes only a newer version from the repository it was built for. It checks the signature, the checksum and every file in the ZIP. Then
a script waits for the app to end, moves the old folder to `….pending`, moves the new one into its place and starts it. If the new version does
not open a window, the old one comes back. The log is `%LocalAppData%\PulseLab\updates\<id>\swap.log`.

An app that was installed with the installer does not update itself.

`scripts/test-swap.ps1` tests failed moves, locked files and interruptions. Before the update check is switched on, a signed update also has to
pass on a test PC: from one version to the next, with a wrong key, with a changed file, and with the power gone halfway.
