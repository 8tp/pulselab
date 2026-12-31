# The tests in detail

How to use each test, how to read it, and how to undo a change to Windows. The rules behind the timing numbers are in
[what the numbers mean](measurement-model.md), the formulas in [how scores work](scoring.md).

## Reading a timing run

Move the mouse in fast, even circles for the whole ten seconds. Then look at the page from top to bottom:

| On the page | What it tells you |
|---|---|
| **Report rate** | Should be close to the rate set on the mouse. If it is lower, move faster and repeat. If it stays low, check the battery, the receiver and the USB port |
| **Late reports** | How often the pointer had to wait more than twice as long as usual. At 8,000 Hz a run has 80,000 reports, and a few late ones say little. How many are usual depends on the PC, so compare with your own runs |
| A sentence below the score | In red: something is wrong with this run, and it says what. Otherwise a hint, for example that the USB port allows a higher rate |
| **Score**, dimmed | The run is `Limited`. The number is there, but do not compare it |
| **Timing error** | How far the reports were from an even rhythm on average. It also shows reports that are almost late. 0 % is perfect |
| The list of late reports | Select one to see it in the plot. *Moving: no* means that the hand was probably at rest |

One run says little. Do three. What is still there in all of them is worth a look at [what to try](#what-to-try).

On Auto, PulseLab takes the rate that it measures as the right one, so a steady mouse gets a high score at any rate. **If you know which rate
the mouse is set to, choose it under Rate.** Missing reports then count.

## Comparing two things

Record three runs, change one thing, record three more, then change it back and record again. [Did it help?](#did-it-help) leads you
through this and works out the answer. Use the same mouse, the same
load and the same kind of movement. If the difference is no larger than the spread within three runs, you have not found one.

## Buttons and wheel

The left side follows the first mouse whose button or wheel you use, until you press **Reset**. A guided test uses the same
mouse. Press the name of the mouse in the toolbar to choose one yourself.

Pick a test, press **Start** and wait for the three-second countdown. The page of the test has nothing to click or scroll.
**Esc** or changing to another window cancels it.

| Test | What to do | What to look for |
|---|---|---|
| Single clicks | 30 separate clicks in 35 seconds, with any of the five buttons | Fewer clicks than you made: missed. **Extra clicks**: the switch clicks twice, and that can hide missed ones |
| Holds | Five holds of 2–3 seconds in 20 seconds | A press less than 250 ms after a release means that the hold broke |
| Double-clicks | Five pairs in 15 seconds, with a pause between pairs | A pair counts when the second press comes within 500 ms. The setting in Windows does not matter |
| Slow scroll | Ten steps in ten seconds, one direction | Steps back show in red |
| Fast scroll | 20 steps in five seconds, one direction | Steps back, and the longest gap |

- **M3** is the wheel click, **M4** and **M5** are the side buttons. A side button that types a key does not appear here.
- **Possible bounce** is a press less than 15 ms after a release. A worn switch does this. So can a very fast finger, and the
  mouse's firmware may hide it. Repeat the test before you blame the switch.
- **Wheel steps** are parts of 120, as Windows sends them. A high-resolution wheel sends parts of a step. *Steps* adds up all
  movement, *net steps* takes off the way back. Up and right are positive.
- **Without exact time** counts reports that arrived together. The time between them is unknown and is not used.
- A wheel that sends nothing looks the same as a wheel that was not turned. Repeat the test with a mouse you trust.

The last 32 tests stay in memory. **Export** saves one as JSON with the reports, the presses and their times from the start
of the test, without movement, serial numbers or paths. After 32,768 reports the test stops recording and says so.

`pulselab buttons run.plab` reads buttons and wheel from a saved timing run.

## Reaction

The whole screen changes colour, and you click. The time runs from the change of the screen to the moment Windows hands your
click to PulseLab. That includes you, the mouse, USB and Windows. It cannot say how much each of them took, and it does not
see when the panel lights up. The time from a click to the screen is a different thing, and PulseLab does not measure it.

**Skip this test if you are sensitive to flashes.**

1. Choose the display, two colours, the number of trials and the random wait. Any mouse that sends the chosen button counts.
2. Press **Start**, then press and release the button to begin. Press again as soon as the colour changes.
3. A press before the change, or within 100 ms of it, is a false start. Nobody sees a colour and presses that fast: athletics uses the
   same limit for sprint starts. It is counted, and the trial starts again with a new wait.
4. After 3 seconds without a press the trial is repeated too. The page shows how often that happened, and it costs no points.
5. **Esc** or another window in front ends the test, and nothing is saved.

Finished sessions are saved in `Documents\PulseLab\Reaction` as JSON, with the clock values of every trial. Select one in the list to
see it again. All trials between those two limits count, slow ones too. `pulselab reaction-analyze session.json --csv trials.csv` works the numbers
out again. A name you gave to a session and the name of the display are in the file, so look before you share it.

**How the start is timed.** PulseLab draws with Direct3D 11 and asks for exclusive full screen, or uses a borderless window. If
Windows reports when that exact frame went to the display, that time is used. If not, it is the moment `Present` returned, which can
be a frame or more earlier than the picture. One session never mixes the two. *DXGI 10/10* at the bottom of the page means that all
ten trials had the better time and use it. With 9/10, all ten use `Present`. Sessions with different clocks are not quite
comparable. The CSV file names the clock. The colours go to the display as sRGB. HDR, colour profiles and the monitor's own processing can change them.

**Comparing two settings.** Warm up first, then take turns: A, B, B, A, with at least ten trials each. Compare the medians. Practice,
tiredness and the day change them more than most settings do.

## USB chain

**System › USB** draws how each device reaches the CPU: chipset, controller, hubs, device. The way of the mouse you
are moving is highlighted. Bright dots run to the CPU while the mouse sends reports. At rest, faint dots run from the
controller to the mouse, because the PC keeps asking and the mouse has nothing to say. Dots are closer together at a higher
poll rate, but they are a drawing and not a measurement.

The small squares on a controller or hub are its ports: filled ones are taken, outlined ones are free. Plug something in and
it slides into its place and is framed for a few seconds, which tells you which socket belongs to which controller. Point at a
hint to see it in the drawing. For a free port, the mouse moves there and shows the way it would take.

| Hint | When it appears |
|---|---|
| Goes through a hub | A hub sits between the mouse and the PC. It can be on the mainboard. |
| A port straight to the CPU is free | The mouse goes through the chipset and a controller in the CPU has an empty socket. |
| Ports straight to the CPU are in use | The same, but every such socket is taken. |
| Shares a controller with | An audio or video device is on the same controller and another controller has room. |

These are things to try. None of them helps on every PC, and the difference can be too small to measure.

- CPU or chipset comes from the PCI IDs and positions of the controller and the bridges above it. AMD Ryzen and Intel Core
  boards follow known patterns. Anything else is shown without a route.
- Many Intel desktops have no USB port on the CPU, so that hint never appears there. The Type-C controller inside Intel
  processors only carries USB 3. The USB 2 pair of the same socket, which a mouse uses, goes to the chipset.
- Which ports are sockets, and which are only on the board, comes from the mainboard's firmware. Some boards get it wrong.
- The rate beside a mouse is what it asks for in its USB descriptor. The Timing page measures what arrives.
- The picture of a device comes from its USB class. An unknown kind gets a plain plug.

`pulselab usb` prints the same tree and hints. `--details` adds device IDs, which can hold serial numbers.

## USB activity

**System › USB activity** records ten seconds of USB traffic, of Windows' own mouse handling and of the reports PulseLab received, on
one clock. It needs administrator rights. Rest the mouse for two seconds, move it for six, rest it again.

It shows where a late report was held up. Red marks in the last row are late reports, by the same rule as on the Timing page. Click one, or
zoom in with the wheel until every transfer and report is a line of its own. The red band is the time without a report. Look at the rows above it:

| In the red band | Then |
|---|---|
| The first row has the same gap | No transfer of this mouse was finished in that time. Look at the mouse, its battery, the receiver, the cable, the hub and the port. A driver that keeps a CPU busy can also delay this row, so look at [Drivers](#drivers) too |
| The first row goes on | The reports were most likely in the PC already, and Windows or a program passed them on late. Look at [Drivers](#drivers) and at what else is running |

This works when the first row says *this mouse*. It is a picture and no measurement of delay: Windows does not say which transfer belongs to
which report, and it notes the time when it finished a transfer, not the time on the cable.

- Drag to move, double-click to see everything again. From afar each row is drawn as 200 bars and has its own scale. The band below a row marks movement.
- The first row shows this mouse alone if PulseLab could work out its port and endpoint. Otherwise it shows all USB traffic,
  and its title says so.
- Reports that waited in a queue have no time of their own and are left out of the last row, which can look like a gap. They are counted at
  the bottom and never marked as late.
- Do not plug anything in during the recording.

The JSON file is saved in `Documents\PulseLab`. `pulselab usb-activity --device 0 --out activity.json` writes the same.

| Field | Meaning |
|---|---|
| `SelectedMouse` | The mouse's number in this recording. Null means all mice |
| `UsbTicks`, `UcxCount`, `UsbPortCount` | USB transfers of all devices |
| `DeviceInterruptTicks` | Transfers of the chosen mouse. Empty: none seen. Null: its port could not be worked out |
| `MouseApcTicks` | Windows' mouse handling, for all mice |
| `ReceiptTicks`, `MotionTicks` | Reports with a time of their own, and those with movement |
| `LateTicks` | Late reports while the mouse moved. Null when all mice were recorded |
| `Motion` | How many of the 200 bars had movement together with USB traffic or mouse handling |

[Where these events come from](measurement-model.md#usb-activity).

## Drivers

**System › Drivers** records ten seconds of interrupt work (DPC and ISR) and shows which driver did it on which CPU. It needs
administrator rights. Move the mouse in circles while it records.

A driver is marked when it took at least 1 ms and 5 % of all interrupt time. That makes it a suspect and nothing more: the
recording cannot show that it held up a mouse report. `Wdf01000.sys` runs work for many drivers, often for USB too, so it is
never marked.

**Edit assignment** chooses which CPUs handle the interrupts of a USB controller. It concerns everything on that controller, needs a restart, and
can make things worse. Measure before and after. A second change is possible only after **Undo assignment**.

To check on a test PC what Windows made of it:

1. `pulselab verify-affinity --out before.json`, then change the assignment and restart.
2. `pulselab verify-affinity --out after.json`. `ExactAllocation` means that Windows assigned exactly the CPUs you asked for.
   `DifferentAllocation` means others, or only some of them. `Unknown` means that it could not be read.
3. Undo, restart, and compare again.

The files contain device paths, which can hold serial numbers. They show how interrupts are assigned, not where one ran.

## What to try

**System › What to try** lists what can be done about late reports, from harmless to risky, with what PulseLab found on your PC
beside each step. The link **What to try** on a result opens the same page. The page itself changes nothing.
[Did it help?](#did-it-help) shows whether a step made a difference, and the page repeats the result beside the step.

| Step | What is known about it |
|---|---|
| 1. Repeat the run | One late report can be chance. The page shows the last five runs of the same setup. Close programs that draw all the time or follow the mouse, such as recorders, overlays, music players and mouse software. [They can hold reports up](measurement-model.md#good-to-know) |
| 2. Battery and receiver | USB 3 devices send noise in the 2.4 GHz band that wireless mice use ([Intel](https://www.intel.com/content/www/us/en/content-details/841692/usb-3-0-radio-frequency-interference-impact-on-2-4-ghz-wireless-devices-white-paper.html)) |
| 3. USB port | For high rates, Corsair recommends a port on the mainboard and no hub ([Corsair](https://help.corsair.com/hc/en-us/articles/4405984374157-Higher-polling-rates-for-keyboards-and-mice)) |
| 4. Power saving | Windows can put USB devices, PCI Express links and CPU cores to sleep. Whether that delays a mouse depends on the PC |
| 5. Busy drivers | A driver can hold a CPU while a mouse report waits. **Drivers** shows how long each one took |
| 6. USB interrupts on other cores | Windows allows it ([Microsoft](https://learn.microsoft.com/windows-hardware/drivers/kernel/interrupt-affinity-and-priority)) and advises to keep the default where it works. See [Drivers](#drivers) |
| 7. BIOS version | AMD fixed [USB dropouts](https://www.pcworld.com/article/394242/amd-has-solved-ryzen-usb-issues-update-fix-coming-soon.html) and [short freezes](https://www.amd.com/en/resources/support-articles/faqs/pa-410.html) on Ryzen boards with BIOS updates |
| 8. CPU sleep states | Often recommended, mostly by sellers of such mice. We found no published measurements |

**Finding out whether CPU sleep matters.** Set **PC** to *Idle*, close everything and record three runs. Start a game, set **PC** to
*Gaming* and record three more. The page shows both numbers once there are runs for both.

This is a hint and no proof. A running game keeps the cores busier, so they sleep less, but it also gives the graphics driver, the
sound and the network more to do. Fewer late reports with the game fit with sleeping cores. Then the BIOS setting in step 8 is worth a
try: *Global C-state Control* on AMD boards, *CPU C-states* or *Package C State Limit* on Intel boards. As many or more late reports
with the game rule nothing out, because the game may add late reports of its own. Look at the drivers first. Only
[nine runs](#did-it-help) with the BIOS setting as the one change can show whether it helps on your PC.

**What to leave alone.** Secure Boot, TPM, virtualization and memory integrity protect the PC, and
[some games need them](https://support.riotgames.com/en-us/riot/performance/vanguard-security-requirements). Tools that raise
the rate of a USB port or write to the registers of a USB controller need their own kernel driver. Windows or an anti-cheat may block it.

## Did it help?

**System › Did it help?** compares runs before and after one change. Three runs as things are, three with the change, three after
it was undone. The last three matter: a PC can get better or worse on its own, and going back shows whether it was the change.

1. Choose what you want to change and press **Record run 1 of 9**. The mouse, its rate and the PC load of the first run
   count for the whole test.
2. After run 3, make the change. After run 6, undo it. You can close PulseLab and restart the PC in between, for example to change the BIOS.
3. Move the mouse in the same way in all runs. A `Limited` run, one with another mouse or one at another rate does not count and has to be repeated.
   PulseLab knows the mouse by its name here, because another port can change everything else. It cannot tell two mice of the same model apart.

The number of late reports decides. Call the three runs with the change `B` and the six without it `A`. Two numbers are *close* when they
differ by no more than a quarter of the median of `A`, or by no more than 5 if that is more.

| Result | Rule |
|---|---|
| Fewer late reports with the change | The highest `B` is below the lowest `A`, and their medians are not close |
| More late reports with the change | The lowest `B` is above the highest `A`, and their medians are not close |
| No difference found | Every `B` is close to every `A`, or all `B` lie on one side of all `A` with medians that are close |
| Cannot tell | Everything else. Either the runs differ too much, or the number changed but did not go back |

So a step from four late reports to one is no difference. Numbers that small come and go by themselves.

A run in which the mouse moves for less than 80 % of the time is `Limited`. Moving for a shorter time means fewer late reports, but among runs that count
this can only take away a fifth, and that is close.

If a change does nothing, any order of the nine numbers is as likely as any other, and at most 1 of 84 tests says *fewer* and another one
*more*. Whoever tests ten things that do nothing gets at least one such result with a chance of about 1 in 5. This holds when the PC
stays the same for all nine runs. If it gets busier or calmer in between, the result can be wrong, which is why the change is undone for the
last three. Repeat a test before you rely on it.

*No difference found* does not prove that a change does nothing. The page says how far apart the runs were. A smaller effect can hide in there.
The test does not look at how late a report was. The table shows the longest one of each run.

Each run carries its test in the file, so there is nothing else to save. Deleting a run of an earlier part ends the test.

## Recovery

This is everything that PulseLab can change in Windows. Each change needs a press of a button, and the old value is saved first. Removing PulseLab
does not restore it, so do that before.

| Change | What it does | Restore it with | Old values are in |
|---|---|---|---|
| Five settings of the power plan in use: USB selective suspend, USB 3 link power, PCIe link power, minimum processor state, minimum active cores | Keeps USB, PCI Express or the CPU from saving power | **System › Power**: **Restore** beside the setting, or **Restore all** | `%LocalAppData%\PulseLab` |
| *Allow the computer to turn off this device* for a USB or HID device. Needs administrator rights | Keeps the device powered | The same | `C:\ProgramData\PulseLab\device-originals` |
| Interrupt policy and CPU list of a USB controller, in the registry. Needs administrator rights | Chooses which CPUs handle its interrupts | **System › Drivers › Undo assignment**, then a restart | `C:\ProgramData\PulseLab\interrupt-originals` |

If the app does not start, run this from a terminal with administrator rights and restart Windows:

```powershell
.\PulseLab.exe --undo-assignment
```

It restores the interrupt assignment. Exit code 0 means done or nothing to do, 4 means that some values could not be restored. What
happened is in `undo-log.txt` beside the saved values.

- What could not be restored stays saved. Plug the device back in and try again.
- Without a saved value PulseLab changes nothing. Device Manager has the same setting for each device: **Properties › Power Management**.
- Do not delete these folders while something is changed. PulseLab refuses a change that it cannot save first.
- Only administrators can write to the folders in `ProgramData`. PulseLab does not use a file there that somebody else owns. It
  renames it to `….untrusted-…`.
