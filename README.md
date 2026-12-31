<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/images/header-light.png">
  <img src="docs/images/header-dark.png" alt="PulseLab: mouse report timing for Windows">
</picture>

**PulseLab is a free, open source mouse tester for Windows.** It records when the reports from your mouse reach Windows, up
to 8,000 a second, and shows the ones that came late. It also checks buttons, wheel and reaction time, and finds
out what sits between your mouse and the CPU.

[Website with a mockup to try](https://8tp.github.io/pulselab-site/) &nbsp;|&nbsp; [Install](#install) &nbsp;|&nbsp;
[Documentation](#documentation) &nbsp;|&nbsp; [Contributing](CONTRIBUTING.md)

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/images/result-light.png">
  <img src="docs/images/result.png" alt="PulseLab after a ten-second polling rate test at 8,000 Hz: time between reports, distribution, counts, score and a list of late reports. Sample data.">
</picture>

## What it does

**Polling rate and late reports.** Move the mouse for ten seconds. You get the report rate that reached Windows, the spread, a score out of
10 and a plot of every interval. Zoom in on each late report and see whether the mouse was moving at the time.

**USB.** See how your mouse reaches the CPU: which hub, which controller, chipset or not, and which ports are free. PulseLab
follows the mouse you move and names what you could try.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/images/usb-light.png">
  <img src="docs/images/usb.png" alt="The USB page: the way from the mouse through a hub, a controller and the chipset to the CPU, with hints. Sample data.">
</picture>

**Where a late report was held up.** USB activity shows the USB traffic of your mouse, Windows' mouse handling and the reports on one clock. Click a
late report to see whether the gap was there on USB already, or whether the report was in the PC and waited.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/images/usb-late-light.png">
  <img src="docs/images/usb-late.png" alt="USB activity, zoomed in on a late report. The gap of 0.75 ms is in all three rows, so nothing came over USB in that time. Sample data.">
</picture>

**What to try.** Steps against late reports, from harmless to risky, with what PulseLab found on your PC beside each one: hubs, power
saving, busy drivers, BIOS version.

**Did it help?** Record three runs, change one thing, record three more, change it back and record the last three. PulseLab then says whether
late reports became rarer with the change, or that the runs do not show it. A difference too small to matter does not count.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/images/test-light.png">
  <img src="docs/images/test.png" alt="A finished test: about twelve late reports before, two with another USB port, thirteen after changing back. Sample data.">
</picture>

<table>
  <tr>
    <td width="50%"><img src="docs/images/buttons.png" alt="The Buttons page after a wheel test that jumped back twice"></td>
    <td width="50%"><img src="docs/images/reaction.png" alt="The Reaction page with a finished session"></td>
  </tr>
  <tr>
    <td valign="top"><b>Buttons and wheel.</b> Finds switches that click twice, holds that break and wheel steps that jump back.</td>
    <td valign="top"><b>Reaction time.</b> A full-screen colour change to your click, with your own colours, on the display you choose.</td>
  </tr>
  <tr>
    <td><img src="docs/images/runs.png" alt="The list of saved runs"></td>
    <td><img src="docs/images/interrupts.png" alt="The Drivers page with the time each driver took"></td>
  </tr>
  <tr>
    <td valign="top"><b>Runs.</b> Every recording is kept with all its reports. Compare mice, ports and settings.</td>
    <td valign="top"><b>System.</b> USB power saving, and drivers that hold up a CPU (DPC and ISR time).</td>
  </tr>
</table>

All pictures show sample data. There are more in the [gallery](docs/gallery.md).

## What it cannot tell you

PulseLab sees a report when it has come through the mouse, the cable or radio, the USB path and Windows. It cannot say how long
each part took, so a late report does not name its cause. It knows nothing about the sensor, or about the time until something
appears on screen. To narrow it down, look at USB activity. To find a cause, change one thing and compare a few runs.

## Install

You need 64-bit Windows 10 (1809 or later) or Windows 11. The first release, 0.0.1, is a pilot: it has been used on few PCs and with few
mice. [Tell us](https://github.com/8tp/pulselab/issues/new/choose) how it runs on yours, also when everything works.

| Tried on real hardware | Not tried yet |
|---|---|
| Timing runs with a wired mouse at 4,000 and 8,000 Hz, on a desktop with Windows 11 | Windows 10, laptops, wireless mice |
| The USB tree and driver recordings | USB activity in its present form, and restoring the power saving of a device |
| The reaction test, on a 480 Hz display | A whole *Did it help?* test, and unplugging the mouse during a run |

**Download it** from the [releases page](https://github.com/8tp/pulselab/releases). The **Setup** file installs PulseLab for your
user and needs no administrator rights. The **ZIP** runs from any folder.

The files are not signed yet, so Windows cannot tell who made them and shows *Windows protected your PC*. If yours is from the releases
page, press **More info** and then **Run anyway**. [How to check a download](SECURITY.md#downloads). With Smart App Control switched on, Windows 11
can block PulseLab altogether.

To update, uninstall PulseLab and run the new Setup file. This keeps your runs and settings.

**Or build it.** With the [.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
git clone https://github.com/8tp/pulselab.git
cd pulselab
dotnet run -c Release --project src\PulseLab.App
```

## First run

1. Move your mouse. PulseLab shows it with its way to the CPU. Press its name to choose another.
2. Press **Run** and draw quick circles until the time is up. **Esc** cancels.
3. Look at the report rate, the late reports and the score. [How to read them](docs/diagnostics.md#reading-a-timing-run)
4. Press the name of the mouse and set **Rate** to the rate you chose in the mouse software. PulseLab then also counts missing reports.

To see whether a change helps, for example another USB port, use **System › Did it help?**

## Command line

```powershell
.\cli\pulselab.exe devices
.\cli\pulselab.exe capture --device 0 --seconds 10 --out run.plab
.\cli\pulselab.exe analyze run.plab --json
.\cli\pulselab.exe usb
```

`pulselab help` lists the rest. From source, use `dotnet run --project src\PulseLab.Cli -- devices`.

## Privacy

PulseLab needs no account and sends no usage data. It stops when you close it. Runs stay in `Documents\PulseLab`. A run contains your mouse
movement, button presses, how the mouse was connected and the names of busy programs, so use **Export → Anonymous trace** before you share one.

Power and interrupt settings change only when you press a button, and the old values are saved first.
[Everything PulseLab can change, and how to restore it](docs/diagnostics.md#recovery).

## Documentation

| | |
|---|---|
| [What the numbers mean](docs/measurement-model.md) | Every measurement and check, with its exact rule |
| [How scores work](docs/scoring.md) | The formulas, with examples |
| [The tests in detail](docs/diagnostics.md) | How to read a run, buttons, reaction, USB, drivers, and how to undo changes |
| [Mouse details and OpenMouse](docs/integrations.md) | What PulseLab can read from a mouse |
| [How it is built](docs/architecture.md) | Projects, data flow and file format |
| [Build and package](docs/building.md) | From source to installer |

## How it is made

PulseLab is largely written with AI coding tools. You can read all of the code here, and tests run on every change.

## Contributing

Bug reports, ideas and pull requests are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) explains how to start; most of the
code can be built and tested on any system. The app comes in 11 languages, and most translations still need a native
speaker to read them. Report security problems [in private](SECURITY.md).

## License

[MIT](LICENSE). The typeface B612 is under the [SIL Open Font License](src/PulseLab.App/Assets/B612-OFL.txt). See
[third-party notices](THIRD-PARTY-NOTICES.md).
