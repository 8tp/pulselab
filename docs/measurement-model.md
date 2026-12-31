# What the numbers mean

This page is the agreement between recording and analysis. If the code does something else, the code has a bug.
Names in `code` are the names in the source, in `analyze --json` and, in lower case, in the `_summary.csv` file.

## What is measured

The time between mouse reports **as Windows delivers them to PulseLab**. PulseLab reads the clock itself, with
[QueryPerformanceCounter](https://learn.microsoft.com/windows/win32/sysinfo/acquiring-high-resolution-time-stamps), and stores the clock's frequency in every trace. A trace gives the same numbers on any PC.

Not measured: the mouse's own polling, the sensor, the time on the USB cable or in the driver before a report reaches
PulseLab, and the time from a click to the screen.

## How a report gets its time

| `StampKind` | When the clock is read | Used for intervals |
|---|---|---|
| `Own` | First thing when Windows hands over this report (`WM_INPUT`), before it is read | yes |
| `Shared` | Once for a whole batch of reports that waited in the queue (`GetRawInputBuffer`) | no |

PulseLab reads in the order that [Microsoft's guide to Raw Input](https://learn.microsoft.com/windows/win32/inputdev/using-raw-input) recommends for fast mice: first the
report that the message is about, then everything in the queue with [`GetRawInputBuffer`](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-getrawinputbuffer).
The times are PulseLab's own, because Raw Input has none.

A report also carries its mouse (`DeviceId`), its batch, its place in the batch and the size of the batch.

## Which mouse

PulseLab looks at the mouse with the most reports, and all numbers are about this one alone. `ReportsPerDevice` lists how much
the others sent.

## Which intervals count

An interval runs from one report to the next of the same mouse. It counts when both reports have their own time and the clock
moved forward. Everything else is counted apart and never dropped in silence:

- `SkippedQueuedCount`: a report on either side came out of the queue. The time between the two is no interval, but it is one in which
  PulseLab got nothing. When it is longer than two periods it counts as late, so a stop cannot hide behind a batch.
- `SkippedClockCount`: the clock did not move forward.

## The numbers

| Name | On screen | Meaning |
|---|---|---|
| `PeriodMs`, `PeriodRateHz` | | The time between two reports at the rate of the mouse, and that rate, see below |
| `KnownRate` | | The rate is one that USB allows |
| `TimingError` | Timing error | Average of `abs(interval − period) / period`, without [pauses of the hand](scoring.md#what-counts-as-a-pause) |
| `MedianMs` | Median | Half of the intervals are shorter |
| `IqrMs` | Middle 50 % | Distance between the 25th and the 75th percentile |
| `P01Ms`, `P95Ms`, `P99Ms`, `P999Ms` | 99 %, 99.9 % | Percentiles, with a straight line between neighbours |
| `LongestMs` | Longest | The longest interval, or a longer late time next to the queue |
| `ReportRateHz` | Report rate | Reports per second, from the first report to the last. The first one only starts the clock |
| `WindowRateHz` | | Reports per second over the whole recording |
| `LateCount` | | Times without reports longer than two periods, see below |
| `LatePausedCount` | shown in grey | Those around a [pause of the hand](scoring.md#what-counts-as-a-pause) |
| `LateMovingCount` | Late | All others, including the doubtful ones |
| `FarLateShare` | | Share of intervals longer than three periods |
| `EarlyCount`, `EarlyShare` | | Intervals shorter than half a period |
| `BufferedReportCount`, `BufferedShare` | Buffered | Reports that came out of the queue |
| `LargestBatch` | behind the (i) of Buffered | Most reports of this mouse in one batch |
| `PointerCounts` | | Sum of `abs(dx) + abs(dy)` |
| `CountsPerSecond` | | The same per second, from the first report to the last |
| `MovingReportCount`, `CountsPerMovingReport` | | Reports with movement, and how far each one moved |
| `MovingMs` | | How long the mouse was moving: all timed intervals but pauses, and but those more than 50 ms after the last movement |

**The period.** Windows asks a USB mouse every 1, 2, 4, 8, 16 or 32 microframes of 125 µs, or every 1, 2, 4, 8, 16 or 32 ms at full and low speed
([Microsoft's table](https://learn.microsoft.com/windows-hardware/drivers/ddi/usbspec/ns-usbspec-_usb_endpoint_descriptor)). PulseLab does not
estimate a rate freely but takes the one of these from 125 to 8,000 Hz that fits the reports. When the port is asked at most 1,000 times a second, the list ends there. The rest is
up to the reports, because a mouse, a receiver or a hub can be slower than its port.

1. *Pace.* Take the average interval of every hundred in a row. If at least half of these averages are within 2 % of a rate, that is the rate. Reports that
   come alternately late and early have the right pace, even when no single interval has the right length.
2. *Steps.* A slow hand leaves reports out. The others still come a whole number of periods apart. A rate fits when the reports are no faster than it, at
   least a tenth of the intervals are one period long, and all are on average within a fifth of the period of a whole number of periods, and within
   0.1 ms. If several fit, the one with the smallest distance for its period is taken.

   A wireless mouse can be half as fast as its receiver. A report that slips to the receiver's next turn then leaves a gap of only one turn to the
   report after it, which looks like the faster rate. In the places of the receiver's turns, counted from the first report, such gaps all begin
   at even or all at odd ones. If that holds for 80 % of them, counted in stretches of a hundred intervals, the slower rate is taken.
3. *Neither.* The median interval is used, `KnownRate` is false and the run gets the hint `UnusualRate`. Bluetooth mice, remote desktops and mice that
   answer only every third time end up here. With a median below 0.0625 ms there is no period and no score.

**Trust.** `TimingTrusted` is true when there are at least ten intervals and at least 95 % of the reports have a time of their own.

## Issues of a run

`RunIssues.Find` lists what a reader has to know first.

| `RunIssue` | Rule |
|---|---|
| `ReportsLost` | PulseLab's own buffer was full |
| `SecondMouse` | Another mouse sent at least ten reports and at least 5 % as many as the busiest |
| `TooFewReports` | Fewer than 32 intervals |
| `ManyQueued` | Fewer than 95 % of the reports have a time of their own |
| `NoPeriod` | No period was found |
| `UnusualRate` | No rate that USB allows fits, so the measured one is used |
| `LittleMovement` | `MovingMs` is less than 80 % of the recording |
| `SlowHand` | `CountsPerSecond` is below 75 % of the rate the mouse was set to, for rates from 500 Hz. On Auto, of the measured rate |
| `OtherRate` | The rate the mouse was set to differs by more than 25 % from the measured one |
| `BelowPortRate` | On Auto only: the USB port asks for reports more often than the mouse sent them, by more than 25 % |

`UnusualRate` and the last two are hints. With any of the others the score is marked `Limited`.

**Why a slow hand matters.** At 8,000 Hz a report is due every 125 µs. The mouse needs about one count for each of them, which at
800 DPI is a hand speed of about 250 mm/s. Below that, some reports have nothing to say and are not sent. That looks like a
late report but is not a fault of the mouse. On Auto PulseLab only knows the rate that fits the reports. A hand so slow that hardly two reports
follow each other can lower that rate too, and then the check finds nothing. `BelowPortRate` is there for this case.

**Why the port matters.** On Auto a mouse is judged by its own rate. One that is set to 8,000 Hz and sends a steady 1,000 looks perfect. PulseLab
cannot read the setting, but it knows how often Windows asks the mouse, and says so when that is much more often. This is fine
for a mouse that is set to less than its port allows.

## Good to know

- Raw Input has no time from the mouse itself. The time PulseLab takes includes any wait before Windows hands the report over.
- At 8,000 Hz, a single delay of 1 ms is eight periods long. It shows up clearly, whoever caused it.
- Other programs can hold a report up in the same way. On the Windows 11 PC we traced, reports arrived over USB on time and then waited in
  `dwm.exe`, which draws the desktop, while other programs that draw or follow the mouse held that lock. Late reports then came in step with the
  refresh of the display.
- When the mouse is unplugged during a run, the app keeps nothing. `pulselab capture` saves the recording and prints a warning.
- A run whose reports all came out of the queue has no intervals and says nothing about the rate.

## Recording

- Before the three-second countdown PulseLab reserves room for 100,000 reports and asks .NET to hold back garbage
  collection for the length of the run (up to 128 MiB, `SustainedLowLatency` otherwise). It is undone when the run ends.
- A thread of its own takes the reports and their times. Another one updates the screen, only once a second because drawing
  can delay a report: with ten updates a second, all 30 late reports of a run at 8,000 Hz came less than 4 ms after one.
  [How to check that the page does not disturb a run](building.md).
- During a run PulseLab turns off ordinary pointer messages for its own windows ([`RIDEV_NOLEGACY`](https://learn.microsoft.com/windows/win32/api/winuser/ns-winuser-rawinputdevice)). Handling them takes a lock that
  Windows also needs to hand over the next report. In our tests at 8,000 Hz this made late reports about 40 % rarer.
- The full-screen page hides the pointer with Win32 calls, because WPF's own way can start a garbage collection.
- A run holds up to 2,000,000 reports. Any more are counted and give `ReportsLost`.
- Before and after a run in the app, PulseLab notes how busy the PC was: CPU, DPC and interrupt time, its own CPU
  time and the four busiest other programs. This is stored with the run and never enters the score. Windows works these times out by
  looking who runs at each clock tick, which can be far off for a program that wakes up with every report. PulseLab's own time comes from the CPU cycles it used.

## The trace file

A run is saved as a `.plab` file and a `_summary.csv` file with the numbers above, the issues and the parts of the score.

| Part of the `.plab` file | Content |
|---|---|
| Header, 52 bytes | `PLAB`, version, flags, clock frequency, creation time, number of reports, length, error counters |
| Details | JSON: mouse name, rate, load, version, way to the CPU, rate of the USB port, how busy the PC was, and the place in a [test](diagnostics.md#did-it-help) |
| Reports | 40 bytes each, little-endian: time, mouse, dx, dy, buttons, kind of time, batch, wheel, raw buttons |

The reports are usually compressed with Brotli. Version 1 files, with 30 bytes for each report and no wheel, can still be read.
[`TraceFile.cs`](../src/PulseLab.Core/TraceFile.cs) is short and is the full description.

## Driver time (DPC and ISR)

**System › Drivers** and `pulselab interrupts` record what the Windows kernel says about its interrupt work. PulseLab starts a
kernel trace of its own, called *PulseLab drivers*, with `EVENT_TRACE_FLAG_DPC` and `EVENT_TRACE_FLAG_INTERRUPT`. It
does not touch the traces of other tools. Only one PulseLab trace runs at a time, and one that was left behind by a crash is stopped
before the next. Administrator rights are needed.

| Event | Kind |
|---|---|
| 50 | Interrupt by message (ISR) |
| 66, 68, 69 | DPC: threaded, ordinary, timer |
| 67 | Interrupt by line (ISR) |

Microsoft describes these events under [DPC](https://learn.microsoft.com/windows/win32/etw/dpc) and [ISR](https://learn.microsoft.com/windows/win32/etw/isr), all but number 50.

- **Time** is the clock at the end of a routine less the clock at its start, both QPC. Durations below zero or above one second are left
  out and counted. When one routine interrupts another on the same CPU, that time counts for the inner one only. This holds for totals and
  for single events.
- **Driver** is the loaded kernel module whose address lies next below the routine's address. No symbols are used. A framework such as
  `Wdf01000.sys` stands for all the drivers that run inside it.
- **Marked** are drivers outside the USB list with at least 1 ms and 5 % of all time, three at most. Single events above 1 ms are a
  warning, above 0.5 ms a note.
- **No USB driver identified** is a warning, but only a note when `Wdf01000.sys` took part, because it may have done the USB work.
- **Quiet processors** are those with the least interrupt time besides USB: two on a PC with 16 or more logical CPUs, one otherwise. CPU 0
  is left out because Windows uses it for its own work. Efficiency cores and shared cores are not taken into account.
- **Lost events and buffers** make a recording partial. A buffer holds many events, so it is counted apart.

## Anonymous traces

**Export → Anonymous trace** writes a copy of the run on screen without what could lead back to you:

- The mouse is called `Anonymous mouse`. Its code, revisions, product name and way to the CPU are removed. Mice are numbered from zero.
- All times are shifted so that the first report is at zero. Intervals stay the same.
- The creation time is rounded down to five minutes.
- The names of other programs are removed, and so are a load name of your own and the test the run belongs to.

Movement and clicks stay in the file.

## The plots

A report is drawn at the time it arrived, so a long pause takes up its real width. Buffered reports leave an empty stretch.
Where many intervals share one pixel, the longest is drawn. Zooming changes the drawing and none of the numbers.

## Which runs can be compared

Runs belong together when they have the same mouse, the same load and the same **Rate** setting. With **Rate** on Auto, their measured
rates must also be within 25 % of each other. Runs with an issue other than `BelowPortRate` and `UnusualRate`, made-up
traces and anonymous ones are left out. The Runs page lists them all.

PulseLab recognises a mouse by a code made from its Windows device ID, which can contain a serial number or the port. The code
does not reveal either, but it links runs of the same mouse, and it can change with the port. Without a code, the name decides.
A different USB revision, `bcdDevice` or HID version separates runs too, because a firmware update can change them. These numbers
can belong to the receiver, and only the maker's tool shows the firmware version for certain.

## USB activity

An administrator helper starts a trace called *PulseLab USB* with QPC time. It uses
[USB event tracing](https://learn.microsoft.com/windows-hardware/drivers/usbcon/usb-event-tracing-for-windows), which is part of Windows. All rows use the same clock and the same ten seconds.

| Provider | Events | Meaning |
|---|---|---|
| Microsoft-Windows-USB-UCX | 27, and 3, 5, 6 to find the port | A bulk or interrupt transfer finished |
| Microsoft-Windows-USB-USBPORT | 70, 71 | The same on USB 2 controllers |
| Microsoft-Windows-Win32k | 234 | Windows handles mouse input |

- PulseLab reads the port, the endpoint and the time of a transfer, and skips its data.
- To show one mouse alone, the USB port of the mouse must match the port in the trace, and the endpoint must be an interrupt endpoint. If
  one of them is missing, if a device was plugged in, or if events were lost, all USB traffic is shown.
- A receiver or a mouse with several functions can send other things through the same endpoint.
- Windows' mouse handling has no number that leads to a transfer, and several transfers can end in one report. That is why the rows
  can be compared by eye but not paired. [How to read the file](diagnostics.md#usb-activity).

## The display

For a reaction session and `pulselab display`, PulseLab asks Windows for the refresh rate of the signal, the graphics driver and
the setting for hardware scheduling. This is what is configured. Variable refresh and what the graphics card really does are not measured.
