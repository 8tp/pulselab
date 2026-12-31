# How scores work

Every test ends in a score from 0 to 10 with one decimal. Hover the (i) beside a score to see how it
came about. The app, the command line and the exports use the same formulas.

A score sums up one run. It does not name a cause and is no measurement of its own. The numbers beside it are.

| Score | ID | Where |
|---|---|---|
| Timing | `pulselab-timing-4` | Result page, Runs page, saved image, reports, `_summary.csv`, `analyze` |
| Buttons and wheel | `pulselab-buttons-1` | Buttons page after a guided test, JSON export |
| Reaction | `pulselab-reaction-2` | Reaction page, saved sessions, JSON and CSV export |

Scores are worked out from the saved data each time. A run saved by an older version therefore gets the
current formula too, and all runs can be compared. The ID names the formula. Any change to a formula, limit or rounding needs a new ID.

## Timing

Ten points for the reports that should have arrived, less what goes wrong.

| Part | Points |
|---|---|
| Reports delivered | `10 × min(1, arrived / expected)` |
| Late reports | `−4 × √min(1, share of late reports / 2 %)` |
| Longest late report | `−10 × min(1, log10(1 + longest − 2 × period) / 3)`, in milliseconds |
| Timing error | `−2 × min(1, timing error / 50 %)` |
| Buffered | `−2 × min(1, share of buffered reports / 5 %)` |

The sum is limited to 0–10 and rounded to one decimal, halves up.

- *Expected* is the declared rate, or the measured one when the rate is set to Auto. The score rates how well a mouse keeps
  its own rate, so a steady 1,000 Hz mouse can reach 10. A mouse set to 8,000 Hz that sends 1,000 gets about 1 when 8,000 is declared, and
  up to 10 on Auto. The page then says that [the USB port allows more](measurement-model.md#issues-of-a-run).
- *Period* is the time between two reports at the [rate of the mouse](measurement-model.md#the-numbers).
- A report is *late* when it comes more than two periods after the one before, while the mouse is moving. This also holds next to
  reports from the queue, so a stop that ends in a large batch is counted. A pause of
  the hand counts neither as late nor as missing time. The rule for a pause is below.
- *Timing error* is the average of `|interval − period| / period` over all timed intervals but pauses. It also sees reports
  that are almost late. At 50 % the reports come in pairs instead of evenly, and more costs no extra points. On the 8,000 Hz mouse we
  tried, it was 3 % on a quiet PC, which costs 0.1, and 15 % with a screen recorder running, which costs 0.6.
- The root keeps small counts visible. On an 8,000 Hz run of ten seconds, 1 late report costs 0.1, 40 cost 0.6,
  400 cost 2 and 1,600 or more cost 4. Ten points are for a run without any.
- The length of the longest late report counts from two periods on, where a report becomes late. 0.5 ms past that limit cost 0.6, 1 ms costs 1,
  9 ms cost 3.3, 99 ms cost 6.7, and from one second on it costs all ten points: the pointer stands still for that time.

There is no score below 32 timed intervals. The score is shown dimmed and marked `Limited` when the run itself is in
doubt: [too few reports](measurement-model.md#the-numbers) have a time of their own, the mouse moved too slowly for its rate or for less than 80 % of
the recording, more than one mouse moved, or PulseLab lost reports. [All rules](measurement-model.md#issues-of-a-run)

### What counts as a pause

Let `T` be the measured period in milliseconds, `F = 1000 / T`, and `c[j] = abs(dx) + abs(dy)` the counts of report `j`.
Buttons and wheel steps carry no counts. `d[j]` is the interval from report `j−1` to `j`. An interval `d[j] > 2T` is a pause when either rule holds.

1. Both reports carry no movement, `c[j−1] = c[j] = 0`.
2. Both carry at most one count, the two intervals on each side were timed, and both rates are strictly below `0.75 F`:

   ```text
   before = 1000 × (c[j−2] + c[j−1]) / (d[j−2] + d[j−1])
   after  = 1000 × (c[j+1] + c[j+2]) / (d[j+1] + d[j+2])
   ```

   Where the recording begins or ends, there can be only one interval on that side, or none. Then the ones that exist decide.

The length of the interval itself is not used, so a long delay cannot excuse itself. The rule is careful in one
direction: a mouse that stops sending at rest and resumes with a large movement still counts as late. It does not prove that the hand stopped.

## Buttons and wheel

`10 × min(1, reached / goal)`, less one point for each fault. Goals are 30 clicks, 5 holds, 5 double-clicks,
10 slow or 20 fast wheel steps.

- Clicks and double-clicks: a press less than 15 ms after a release.
- Holds: a press less than 250 ms after a release, which means that the hold broke.
- All buttons: a press or release out of order.
- Wheel: each step against the direction of the test. High-resolution wheels count parts of a step. The counter on screen goes
  down with a step back, the score's *reached* does not. So it costs one point, not two: ten steps forward and one back give 9.

Free use has no score. A test without any input has none either, nor has one that lost reports.

## Reaction

`10 × min(1, 150 ms / median)`, less 0.5 for each false start. 150 ms gives 10, 200 ms 7.5 and 300 ms 5.
At least five trials are needed. [What counts as a false start](diagnostics.md#reaction).

The time includes the person, the display and USB. Compare sessions by the same person on the same display.

## Examples

`ScoringTests` fixes these values. The timing traces are two seconds from `SyntheticTrace.GenerateMouse` with seed 12345.

| Trace | 1,000 Hz | 8,000 Hz | |
|---|---:|---:|---|
| Steady | 10 | 10 | |
| Jittery | 9.7 | 9.7 | Normal spread of 8 % |
| Dropping | 5.2 | 6.4 | Three of every hundred reports missing |
| Bursty | 2 | 3.5 | Limited. 7 % arrive from the queue, and nothing for five periods after each batch |

One stop in ten otherwise perfect seconds at 8,000 Hz gives 9.1 for 1 ms, 6.4 for 10 ms, 3.1 for 100 ms and 0 for two seconds.
When every tenth report comes 0.9 periods late, which is just within the limit, the score is 9.3.

One case by hand, from `LateReportTests`: at 8,000 Hz, 996 of 1,000 intervals are 0.125 ms and four are 0.3125 ms, three
of them pauses. 997 reports arrived in 124.8 ms, where 998.5 were due: 9.98 points. One late report in 1,000 costs 0.89 and
its length 0.09, the timing error 0.01. The score is 9.0.

These are fixed examples, not a calibration against a reference clock or against what people notice.
