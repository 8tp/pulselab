# Build and package

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Everything compiles on Windows, Linux and macOS.

```sh
git clone https://github.com/8tp/pulselab.git
cd pulselab
dotnet build PulseLab.slnx
dotnet test tests/PulseLab.Tests/PulseLab.Tests.csproj
```

On Windows, start the app or the command line from source:

```powershell
dotnet run -c Release --project src\PulseLab.App
dotnet run -c Release --project src\PulseLab.Cli -- devices
```

On other systems the analysis works with made-up traces:

```sh
dotnet src/PulseLab.Cli/bin/Debug/net10.0-windows10.0.17763.0/pulselab.dll make-trace --preset dropping --out demo.plab
dotnet src/PulseLab.Cli/bin/Debug/net10.0-windows10.0.17763.0/pulselab.dll analyze demo.plab
```

The Windows tests change nothing on your PC. They use temporary folders and a registry key of their own.

## Previews

The app can draw any page into a PNG, with sample data and without opening a window. CI does this for every change, and the
pictures in the [gallery](gallery.md) are made this way.

```powershell
PulseLab.exe --render-preview result.png --preset result --theme light --scale 2
PulseLab.exe --render-preview usb.png --preset usb --locale de --width 1080 --height 540
```

| Option | Values |
|---|---|
| `--preset` | `result`, `stall`, `zoom`, `auto`, `empty`, `picker`, `settings`, `recording`, `sheet`, `mouse-info`, `buttons`, `reaction`, `runs`, `usb`, `usb-try`, `usb-activity`, `usb-late`, `interrupts`, `power`, `try`, `test`, `test-open` |
| `--theme` | `dark`, `light` |
| `--locale` | A language code, or `qps-ploc`, which marks every translated text and makes the others stand out |
| `--width`, `--height`, `--scale` | 1080 × 540 is the smallest window |

## Check a recording

Previews do not record. After a change to the recording, use a real mouse on a desktop:

1. Press **Run** and **Esc** during the countdown, then again during the recording. Both times the pointer must come back.
2. Record a full run and move the mouse all the time.
3. Look at the log:

```powershell
Get-Content "$env:LOCALAPPDATA\PulseLab\logs\pulselab.log" -Tail 10
```

`mode=NoGCRegion` at the start and `noGc=True gc=0/0/0` at the end mean that .NET did not collect garbage during the run. `updateOffsetsUs` lists
when the page was updated. If gaps in the plot fall on these times, the page disturbs the recording.

## Package

```powershell
.\scripts\publish-win-x64.ps1                         # app, command line and docs in publish\win-x64
.\scripts\package-dev.ps1 -Published publish\win-x64  # ZIP and checksum in artifacts\dev
python scripts\build-installer.py (Get-Item artifacts\dev\*.zip).FullName
```

The last step needs Python 3.11 or later and [NSIS](https://nsis.sourceforge.io/) 3. It checks every file in the ZIP before it packs it.
`scripts\test-installer.ps1` installs and removes the result. Use a test account for it, it refuses to run where PulseLab is installed.

These files are not signed. [Releasing](releasing.md) explains how they are published and what a signed release needs.

## Website

<https://8tp.github.io/pulselab-site/> has [its own repository](https://github.com/8tp/pulselab-site). Its mockup is drawn by hand after the app.
