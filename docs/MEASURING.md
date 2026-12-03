# Measuring your monitor's ABL profile

The only thing the app needs from you is the peak brightness (nits) the panel reaches for a **white window on a black background**, per window size, in the HDR mode you use.

| Window | 1% | 2% | 5% | 10% | 25% | 50% | 75% | 100% |
|---|---|---|---|---|---|---|---|---|

## Option A: take it from a review

Reviews from sites such as RTINGS, TFTCentral, Monitors Unboxed or Tom's Hardware often publish the numbers or a chart. Use the same HDR mode as the review (for example "HDR Peak 1000"). Reviewers do not always use the same window sizes, so fill the gaps from the nearest values.

## Option B: measure it

1. Windows HDR on, monitor in the HDR mode you want to profile, brightness at maximum, any OLED care/dimming features that you would normally have on.
2. Show white windows (HDR 10,000-nit-mastered test patterns at the target level, or a calibration tool that offers APL windows) on black, centered, covering 1 / 2 / 5 / 10 / 25 / 50 / 75 / 100 % of the **area**, not of the width.
3. Read the luminance with a colorimeter/spectro (for example in HCFR, DisplayCAL or Calman) after the value settles, since ABL can ramp down for a few seconds.
4. Enter the numbers under **Custom** in the app and press **Save as preset...**.

Tips: do the 100 % window last (hot panel) and re-measure the first one to check drift.

## Test patterns (Patterns... button)

The main window's **Patterns...** button stops the overlay (it comes back when you close the patterns) and shows white windows of different size, centred on black, full screen on the selected display, in HDR. Use them to read the ABL profile with a camera or a meter.

Keys in the pattern window: **Right / Space** next window, **Left** previous, **Home** restart, **B** black, **A** automatic sequence on/off, **Esc / Q** close.

Automatic sequence: black (5 s) -> window (8 s) -> black ... A low beep announces a new window, a high beep means "take the photo now" (5 s after the window appears, when ABL has settled). A long low beep ends the sequence.

A row of small dim squares in the bottom-left corner (about 50 nits, 0.1 % of the area, so it does not disturb ABL) tells an analyzer which window is shown: the first square is always on, the other four are the window index in binary (all on = black).

Settings in `abl-not.json`:

| Field | Default | Meaning |
|---|---|---|
| `PatternWindows` | `"1,2,5,10,25,50,75,100"` | window sizes, % of the screen area |
| `PatternLevelNits` | 1000 | level of the white windows |
| `PatternHoldSec` | 8 | auto mode: seconds each window stays on |
| `PatternBlackSec` | 5 | auto mode: black time between windows |
| `PatternCaptureAtSec` | 5 | auto mode: seconds after the window appears when the capture beep sounds |

For photos use RAW, manual and fixed ISO/shutter/white balance/focus on a tripod, in a dark room, after the monitor has warmed up for about 30 minutes. Because the exposure data is stored with each photo, larger (dimmer) windows can use a longer exposure for less noise as long as the 1 % window does not clip.

## Phone camera app (Android)

While the Patterns window is open, abl-not also starts a small server (default port 8765, `PhoneServer` / `PhonePort` in `abl-not.json`). The status line shows the address. The **abl-not camera** Android app (`android/`) connects to it, steps through the windows, takes a manually exposed RAW photo of each and sends them back; they are saved in `captures/<date-time>/` next to `abl-not.json`. See `android/README.md`. The server only answers while the patterns are open and accepts any device on your network, so use it on a network you trust.
