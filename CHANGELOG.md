# Changelog

## 0.0.1 - pilot release

The first public version. Please [tell us](https://github.com/8tp/pulselab/issues/new/choose) what does not work.

- **Timing:** ten-second recording of every mouse report, with rate, spread, late reports, distribution, counts and a
  plot that zooms. Late reports are told apart from pauses of the hand.
- The mouse you move is found by itself, and every run says what it was connected through.
- **Buttons:** guided tests for clicks, holds, double-clicks and the wheel, and a live view.
- **Reaction:** full-screen colour change to click, on the display and with the colours you choose.
- **Runs:** all recordings, scored with the same formula, comparable by mouse, rate and load.
- **System:** the USB way from the mouse to the CPU with things to try, power settings with restore, driver time (DPC and
  ISR), and USB activity, which shows whether a late report was late on USB already.
- **What to try** about late reports, with what PulseLab found on the PC, and **Did it help?**, which compares nine runs
  before, with and after a change.
- A score out of 10 for every test, with its parts behind the (i). It is dimmed when something was wrong with the run, for example
  when the mouse moved for too short a time.
- Command line for recording, analysis and diagnosis.
- Dark and light theme, 11 languages.
