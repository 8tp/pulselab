# How it is built

C# on .NET 10. The app uses WPF, and there are no packages besides .NET.

| Project | Job | Runs on |
|---|---|---|
| [`PulseLab.Core`](../src/PulseLab.Core) | Analysis, scores, file formats, texts. No Windows calls: the same reports always give the same result | Any system |
| [`PulseLab.Windows`](../src/PulseLab.Windows) | Recording, USB tree, power settings, kernel traces, full-screen reaction test | Windows |
| [`PulseLab.App`](../src/PulseLab.App) | The app | Windows |
| [`PulseLab.Cli`](../src/PulseLab.Cli) | The `pulselab` command | Analysis on any system, the rest on Windows |
| [`PulseLab.Tests`](../tests/PulseLab.Tests) | Tests of Core everywhere, of the Windows parts on Windows | Any system |

## From the mouse to the screen

```mermaid
flowchart LR
    W[WM_INPUT] --> T[Read the clock]
    T --> D[Read this report]
    D --> B[Take what waits in the queue]
    B --> E[Reports with time and batch]
    E --> F[(.plab file)]
    E --> P[Busiest mouse]
    P --> V{Both reports timed?}
    V -->|yes| I[Interval]
    V -->|no| X[Counted apart]
    I --> M[Numbers and issues]
    X --> M
    M --> S[Score]
    M --> A[Page, report, image]
    S --> A
```

A thread of its own waits for [Raw Input](https://learn.microsoft.com/windows/win32/inputdev/using-raw-input) and does nothing but read the clock and store the report. Only a report that starts a
message has an exact time. Whatever waited behind it shares one time, so no interval is taken from it:

![Which intervals count: the first of three lies between two reports with their own time, the other two touch a buffered report and are left out](images/intervals.svg)

The file keeps the reports themselves. Every number, plot and score is worked out from them when a run is opened, so a better
rule also applies to old runs. [All rules](measurement-model.md).

## Buttons and reaction

- `LabRecorder` keeps presses, releases and wheel steps of one mouse in the order of arrival. The page reads a snapshot from it
  a few times a second. `pulselab buttons` feeds a saved run through the same code.
- The reaction test draws with Direct3D 11 in a window of its own and saves clock values, not results. `ReactionStats` works out
  the rest.

## Did it help?

`ChangeTest` holds the rule and works out the answer from the runs. There is no test file: each run carries a `TestMark` with the test, the part
and the name of the change, and the page finds its tests in the list of runs. That is why a test survives a restart of the PC.

## USB page

`UsbMapProbe` reads the device tree and the hubs' answers from Windows, `UsbChain` turns it into the drawing and the hints. Both
use only what Windows already knows, so no administrator rights are needed. `UsbWatch` looks again when Windows reports a new device.

## Administrator rights

The app never runs with administrator rights as a whole. For a task that needs them, it starts itself once more after the Windows
prompt. That second process does one thing, answers over a named pipe and ends.

```mermaid
flowchart LR
    A[PulseLab] -->|prompt| H[Helper with rights]
    H --> K[Trace drivers or USB]
    H --> R[Change one device, old value saved first]
    K -->|pipe| A
    R -->|pipe| A
```

- The task is in the arguments and is checked again by the helper. It never opens a file whose name came from the app.
- The pipe has a random name, accepts one connection and is open only to this user and to administrators.
- Old values lie in a folder in `ProgramData` that only administrators can write to. [Recovery](diagnostics.md#recovery).
- [`TraceTurn`](../src/PulseLab.Windows/System/TraceTurn.cs) makes sure that one trace runs at a time and none is left behind.

## Texts

All texts are in [`Localization`](../src/PulseLab.Core/Localization), one JSON file for each of the 11 languages. A missing text falls back to
English. The tests compare the keys of all languages with the code and check that every placeholder survived the translation.
