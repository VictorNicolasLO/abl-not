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

## Test patterns (Calibrate... > Start test patterns)

The **Start test patterns** button in the **Calibrate...** window stops the overlay (it comes back when you close the patterns) and shows white windows of different size, centred on black, full screen on the selected display, in HDR. Use them to read the ABL profile with a camera or a meter.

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

While the Patterns window is open, abl-not also starts a small server (default port 8765, `PhoneServer` / `PhonePort` in `abl-not.json`). The status line shows the address. The **abl-not calibration** Android app (`android/`) connects to it, steps through the windows, takes a manually exposed RAW photo of each and sends them back; they are saved in `captures/<date-time>/` next to `abl-not.json`. See `android/README.md`. The server listens on all interfaces (0.0.0.0) only while the patterns are open. A small window on the monitor shows the address and a random 4-digit pairing code; every request must carry the code (5 wrong codes lock it for a minute), and the window closes when a phone connects. The phone app finds the PC by a UDP broadcast on port 8766 (answers carry only the port and the PC name, never the code). Photos are not encrypted on the network, so use it on a network you trust.

## Calibrate... (analyze the phone photos)

**Calibrate...** in the main window opens the analyzer:

1. Pick the capture folder (the newest is selected) and the window whose peak you know for sure (default 2 %), with its value in nits. The photos give the *shape* of the curve; this one value gives the scale. A spec-sheet or review value for the 2 % or 10 % window is fine.
2. **Analyze photos** reads every DNG (16-bit uncompressed, what the Android app writes), finds the white window in each, averages the central part of it (all Bayer sites), subtracts the dark frame, divides by exposure and scales to your anchor.
3. The graph shows the 10-point profile (1 / 2 / 5 / 10 / 15 / 25 / 35 / 50 / 75 / 100 %) with the smooth curve abl-not uses. The grey rings are the first measured values. **Drag the points up/down** or type values; points stay non-increasing with window size.
4. **Use as new calibrated profile** saves `presets/calibrated_<time>.json` (1 %, 5 % and 75 % are interpolated from the curve), selects it and applies it immediately. It then appears in the "Monitor profile" list; share the json!

The graph also works as a hand editor: without photos it starts from the current profile.

Limits: veiling glare in the lens is not subtracted (large windows can read a few percent too high, which flattens the curve a little), and the curve between measured points is interpolated (ten windows keep that error small; the 2/10/25/50/100 % photos are the minimum, skipped windows are taken from the curve). A full run is about 5 minutes. Photos taken with an ND filter or at a different ISO are fine as long as exposure and ISO are in the `.json` next to each photo.


## Adaptive calibration (default for white runs)

With "Adaptive" ticked in Calibrate..., the PC decides which window sizes the phone photographs instead of walking a fixed list. It starts with a dark frame, then seed windows, and every photo is analysed on the PC as it arrives. A gap between two measured windows is split at its geometric middle (the profile is interpolated in log window size) by one of four methods (the "method" box):

- **Curve bends**: seeds 1, 2, 5, 10, 25, 50, 100 % (10 % twice to measure the photo noise). Every gap wider than 1.8x is split once; beyond that the middle is measured and the gap is split further only if the measurement differs from what the interpolation predicted by more than the **tolerance** % (default 2).
- **Step size**: seeds 1 and 100 % only. If the two ends of a gap differ by more than the **step** % (default 15; the difference is the ratio of the brightness, any value up to 100), the middle is measured and both halves are tested the same way, until no neighbouring pair differs by more than the step. This guarantees the curve between two points never changes by more than the step, but spends windows on steep smooth parts (a 5 % step needs about 30 windows).
- **Error budget** (default): seeds 1, 3.2, 10, 31.6, 100 % (10 % twice). The PC estimates the interpolation error of every gap from how much the curve bends at its two ends, and always measures the middle of the gap with the largest estimated error, until every gap is under the **budget** % (default 0.5; the same box as the tolerance). Gaps wider than 3.3x are always split. Typically 9-20 windows, with the best accuracy per window in simulation, and the best choice when max points is low because the first windows go where they matter most. Gaps are not split below a 1.15x ratio.
- **Both**: split a gap if either rule says so. Catches a bend hidden in a flat part that "Curve bends" can miss, for a few extra windows.

It stops when no gap is left, at **max points** (default 60) or when you press Stop (the windows measured so far are kept). Lower tolerance / step give more points; values near the photo noise (about 0.5-1 %) mostly add noise, so the PC only notes it when a value is below about 3x the measured noise and the maximum number of points limits the run. Typically 13-25 windows instead of 10-50. In the first three methods a gap is never split below a 1.32x ratio between windows, and in Step mode a gap wider than 10x is always split at least once.

The result is a normal calibration: Analyze (pick the anchor window and its nits as usual) gives the points, and the window list of the profile becomes the list that was measured. The phone shows progress (windows done, the window being measured, upload progress, time left). Each photo is uploaded in the background while the next window is shown, and the exposure of the next window is predicted from the previous ones, so usually one shot is enough. Untick "Adaptive" to use the fixed list. Verify and colour runs always use the fixed list.

## Profile points (experimental): more or fewer than 8 points

By default every shader has its own built-in profile (8 points; the Classic shaders 5). **Profile points...** on the main window lets you choose the number of window sizes instead:

- Templates: **5** (2/10/25/50/100), **10** (1/2/5/10/15/25/35/50/75/100), **15** and **20** points (denser where the ABL curve is steepest, at small windows).
- Or type your own list of window sizes in percent (0.1 to 100, 3 to 40 points; 100 is always included).
- The shader is rewritten on the fly (the `//>>> ABL_PROFILE` block at the top of every `.fx`), so **all** tone curves, the Hybrid shaders, LUT mode, the *Patterns...* measurement and the *Calibrate...* graph use the same points. Existing profiles keep working: points they do not have are read off their curve.
- Each point's peak is edited in the same window (live). The main window's *Export shader…* button writes the generated shader (with your current values) into the shaders folder, e.g. `ABL_DTM_Hybrid_p20pt.fx`, so it also works in ReShade.
- *Built-in* goes back to each shader's own points.

Measuring: with custom points, the test patterns show exactly those windows, so the phone app photographs them all (about 25 s per window: 20 points = 8 to 9 minutes). In *Calibrate...* only the largest window is mandatory, plus at least 4 photographed windows: windows you skip are taken from the curve through the measured ones. More points than about 12 only help when your photos are good (noise is around 3 to 5 percent), so 10 is the sensible default and 15/20 are for experiments.

## Verify and refine (compensation on)

After calibrating, start the overlay (or LUT mode), open **Calibrate** and press **Start verify patterns**. The PC shows white windows of several sizes at several brightness levels (levels and window sizes are editable next to the button; defaults 60/120/200 nits and a spread of your profile's windows). Photograph them with the phone app exactly as for calibration (RAW, manual), then pick the verify folder and press **Analyze**.

The analyzer compares each scene with the smallest window of the same level (which should show the true level). Where the compensation does not hold the brightness, it corrects the profile and, where the curve cannot follow the corrected shape, inserts extra points (adaptive, up to 128). Press **Use as new calibrated profile** and repeat until the largest deviation is small.

Assumptions: mean-brightness estimation mode, low-level lift roughly linear, small glare bias on large windows.

## Channel power weights (optional, experimental)

This is hidden by default: turn on **Options > Experimental features** in the main window. It adds the colour selector next to "Start test patterns" and the "Fit channel weights" row in Calibrate..., and only then are fitted weights used.

The panel's ABL limits the power load, and red, green and blue cost different power. Instead of plain luma, the scene load can be measured as `wR*R + wG*G + wB*B` (weights sum to 1, so white behaves as before).

1. Do the normal white calibration (compensation OFF).
2. In **Calibrate**, pick **color = Red**, press **Start test patterns**, run the phone app, stop. Repeat for **Green** and **Blue**. Use a high pattern level (3000+ nits): a lone color window has to be driven hard enough for ABL to limit it.
3. Press **Fit channel weights**. It uses the newest white, red, green and blue folders. The raw weights should sum to about 1 (the notes warn if not). If one channel is never power-limited its weight is taken as 1 minus the other two.
4. Tick **Use channel weights**. It applies to the shader overlay (UsePowerWeights / WeightR/G/B are set) and to LUT mode. Unticked, nothing changes.

The phone reads the Bayer red/green/blue photosites separately, so a red window is measured by its red sites only.
