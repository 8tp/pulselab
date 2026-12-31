# Contributing to PulseLab

Thank you for helping. You do not need to ask before you open an issue or a small pull request. For something large, open
an issue first so that we can agree on the direction before you spend time on it.

## Ways to help

- **Report a bug.** Use the [bug form](https://github.com/8tp/pulselab/issues/new/choose). An anonymous trace helps a lot when a number looks wrong.
- **Check a translation.** The texts are in [`src/PulseLab.Core/Localization`](src/PulseLab.Core/Localization), one JSON file per
  language. Most have never been read by a native speaker.
- **Test your hardware.** The USB page recognises AMD Ryzen and Intel Core boards. If your route is drawn wrong or not at
  all, send the output of `pulselab usb`.
- **Fix or add something.** Issues marked [good first issue](https://github.com/8tp/pulselab/labels/good%20first%20issue) are a start.

## Set up

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and nothing else.

```sh
git clone https://github.com/8tp/pulselab.git
cd pulselab
dotnet build PulseLab.slnx
dotnet test tests/PulseLab.Tests/PulseLab.Tests.csproj
```

Everything compiles on Windows, Linux and macOS. The app, recording and the probes run only on 64-bit Windows. On other
systems you can still work on the analysis, the scores, the texts and the command line with made-up traces:

```sh
dotnet src/PulseLab.Cli/bin/Debug/net10.0-windows10.0.17763.0/pulselab.dll make-trace --preset dropping --out demo.plab
dotnet src/PulseLab.Cli/bin/Debug/net10.0-windows10.0.17763.0/pulselab.dll analyze demo.plab
```

[How it is built](docs/architecture.md) shows where things are. [Build and package](docs/building.md) covers previews and the installer.

## Ground rules

- **Say only what was measured.** PulseLab sees when reports reach Windows. This is not what the mouse does
  inside, and not the time from a click to the screen, so do not call it that. Never hide a reason to doubt a run.
- **Core stays pure.** `PulseLab.Core` uses no Windows API and gives the same result for the same reports. Anything that
  touches Windows belongs in `PulseLab.Windows`.
- **Few words on screen.** Labels and numbers stay visible. Explanations go behind the (i), in all 11 languages.
- **A plain instrument.** Neutral surfaces and one-pixel lines. Colour means data: blue for measurements, ochre for a second
  series or a hint, red for a problem. No gauges, glow, gradients or cards.
- **No telemetry and no network access,** except for the update check, which is off, and links the user clicks.
- **No new packages** without talking about it first. The app has none besides .NET.
- **Mice only.** Keyboards and game controllers are out of scope.

A change to a score, a limit or a rule needs three things: the new text in [scoring.md](docs/scoring.md) or
[measurement-model.md](docs/measurement-model.md), tests with fixed values, and a new score ID if any number changes.

## Pull requests

- One topic each. Say what changed and how you checked it.
- `dotnet build` must finish without warnings and all tests must pass. CI also runs the app's pages and the installer on Windows.
- For a visible change, add a picture. `PulseLab.exe --render-preview` makes one without a mouse, see
  [previews](docs/building.md#previews).
- Do not attach traces with your own name, serial numbers or program names in them.
- Your contribution is under the [MIT license](LICENSE), like the rest.

Please be kind. The [code of conduct](CODE_OF_CONDUCT.md) applies everywhere in this project.
