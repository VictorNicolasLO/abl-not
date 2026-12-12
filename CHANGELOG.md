## ABL-free mode 3: histogram tone curve (experimental, LUT mode only, untested on real hardware)

**ABL-free → "Histogram tone curve"** replaces the tone curve (and the lift) with the DTM histogram curve: the scene range (histogram peak, up to 10000 nits) is squeezed into the allowed peak that the panel can hold for that very image (same fixed-point solve as the other ABL-free modes), the slope following the histogram (`DtmHist`, `DtmKnee`, `DtmPeakPct`, `DtmPeakMargin`, `DtmRelease`, `DtmSmooth`). Nothing is touched when the scene is already under the allowed peak. The separate Dynamic tone mapping checkbox is a fixed-target pre-stage and is ignored in this mode.

## Dynamic tone mapping (experimental, LUT mode only, untested on real hardware)

New independent checkbox **Dynamic tone mapping** (own group in the parameter window; it runs *before* the lift / ABL-free stage, so the modes can be combined). Each measurement builds a histogram of the frame and a scene peak (percentile `DtmPeakPct` x `DtmPeakMargin`, instant attack, `DtmRelease`). The range between `DtmKnee` x target and the scene peak is squeezed into the target peak (`DtmTarget`, up to 10000 nits, 0 = display peak); everything below the knee is untouched. `DtmHist` decides how much the slope follows the histogram (populated ranges keep more room). It never lifts: a frame whose peak is under the target is left alone. Limits: one ramp for R, G and B, so hue is only exactly kept below the knee; the 64x64 grid is coarse; selftests only.

# Changelog

## ABL-free mode, now with a second variant (experimental, LUT mode only, untested on real hardware)

**ABL-free is now a 3-way choice** (LUT group): Off / Mute the highlights (the first version, below) / **Keep the highlights, darken the rest**. The new variant leaves the brightest levels of the frame untouched and pulls the levels below them down with a power curve (identity below `AblFreeShadow` nits, then a curve up to the frame's peak), so the average load drops and the panel can hold the highlights. It darkens only as much as needed (smallest gamma, capped by `AblFreeMaxDark`), does nothing when the panel can already show the frame's peak, and when even the strongest darkening cannot reach it, the very top is rolled off to what can be reached. Darkening is instant, release is `AblFreeRelease`. Tested by selftests only.


New checkbox **ABL-free (experimental)** in the LUT group of the parameter window (off by default; it replaces the tone curve while on). Instead of lifting the image to make up for what the panel will dim, it **darkens the highlights** so the displayed picture never asks for more than the panel can do at that load, so the panel's ABL should never engage and the brightness stays steady. The idea is to keep as much HDR punch as the panel allows:
- The allowed peak is solved for the darkened image (darkening lowers the load, which raises the allowed peak), by bisection, so there is no oscillation.
- Below a knee (`AblFreeKnee`, 0.8 of the allowed peak) nothing changes; above it the levels roll off so the frame's brightest level (measured peak x *Peak margin*) lands on the allowed peak, and nothing goes above it.
- If the scene has no level above the allowed peak, the image is not touched at all.
- Darkening is always instant when the scene gets brighter; brightening back uses `AblFreeRelease` (default 1 s per 4x change). The slow near-point fades, snap and anti-flicker are not used in this mode.
- It relies on the same ABL profile as the lift mode, so a good calibration matters.

## Defaults (experimental)

- Near-point transitions are on by default: longest fade 3.5, fade time 2.5 s, far-change speed-up 15, attack/release 0 (LUT mode, Hybrid shader, exported shaders).
- Default tone curve is Soft clip (LUT mode and the Hybrid / All-in-one shaders).
- The Anti-flicker and Scene cut groups are hidden from the parameter window (the near-point transitions replace them; their settings are still stored and off by default).
- The Calibrate V2 button and the "verify patterns" row of the calibration window only show with Experimental features on.

## Snap on big changes (experimental)

New setting `SnapStep` (Temporal): when the allowed brightness is further than this fraction from the value being followed (0.25 = 25 %), the smoothing is skipped and the compensation follows at once; smaller changes keep the attack/release smoothing. 0 = off (default). Calibration V2's flicker test now also tries 25 %.

Optional `FarSpeed` (Temporal): with a value above 0 the near-point transitions never snap; neighbours keep the slow fade and farther changes get faster the farther they are.

Optional checkbox **Near-point transitions** (LUT mode and the Hybrid shader; the shader version could not be compiled where it was written, so it is untested) (`NearSlow`, Temporal): one smooth curve of the size of the change. Tiny changes use your attack/release, medium ones fade up to `NearSlowFactor` times longer (default 2.5) plus `NearSlowTime` seconds (default 1.5 s per 4x change, so it works even when attack/release are 0); size is judged by the change of the scene mean brightness, not by the change of the allowed peak, so a cliff in the profile fades instead of snapping, and changes beyond about 1.3 times the snap threshold (`SnapStep`, 0.4 when it is 0) are followed at once. Off by default. Also tried by Calibration V2's flicker test.

## Calibration V2 (experimental branch, untested on real hardware)

One mode: press **Calibrate V2** on the PC, then Start in the phone app (the PC decides what to show). About 10 minutes, no further input:
- Phase A: the video run (ABL profile, ABL timing, channel weights).
- Phase B: the same scenes again with the compensation ON and the temporal filters off (200 nits with and without compensation, bright levels near the profile, red / green / blue at 200 nits), so the app can check that the compensated screen really holds the level. If it does not, one correction step of the profile is proposed (Apply refined profile / Undo). A limiter-style panel that stays flat even with the compensation off is reported instead of "fixed".
- Phase C: flicker test. A square grows and shrinks between 2 % and 60 % at 500 nits (like dragging a white window) while a fixed 150-nit reference patch in the middle is filmed. Your temporal settings and four alternatives are scored on the reference patch brightness; the best one can be applied (and undone).
- Phone: exposure changes during the run are commanded by the PC; linking steps keep the brightness scale across exposures.

## 0.2.0-beta.2 (prerelease branch)

Focus: a more precise ABL estimate (less flicker without long fades), easier use, and safer LUT mode.

### ABL precision
- **Solved feedback** (LUT mode and the Hybrid shader, OFF by default: set `OutputFeedback` to 1 to try it). The panel's ABL reacts to the *displayed* image, which the lift has brightened. The app now solves "the allowed peak that matches the image after the lift" each measurement instead of assuming the game image. The solver iterates from the previous solution, so it cannot oscillate and it keeps its state (hysteresis) where the profile is steep (about 5 to 10 % windows). Settings: `OutputFeedback` (0 = old behaviour), `FeedbackIters`.
- **Linear follower** for attack / release / peak release: constant speed in brightness stops instead of an exponential tail. The times mean "seconds for a 4x change". The old exponential stays as an option.
- **Anti-flicker damper**: after repeated big swings of the allowed peak, only the rise back up is slowed (attack is never slowed).
- **Scene-cut detector** (LUT mode, off by default): tells real cuts (picture structure changes) from flashes and fades, and can snap or speed up the transition.
- **Measurements per second** (LUT mode): 1 to 2 per second is enough with long attack / release times and uses almost no resources.

### Video calibration (experimental, untested on real hardware)
- New **Video run** button in the phone app: the PC plays a timed script of about 6 minutes (sync flashes, grey steps, a white window growing from 0.5 % to 100 % at peak, 500 and 200 nits, three 2 % to 100 % switches for the ABL timing, then blue, red and green sweeps) while the phone films the screen with locked exposure and sends one RAW value per frame. The PC aligns the clocks with the flashes, finds the settled brightness of every window, the ABL attack / release time constants and the channel weights, and the result opens in Calibrate... like a normal run (no anchor needed). The analysis is covered by synthetic self-tests; the phone side is only built by CI so far.

### Easier to use
- **Per-game rules**: Options > "Add the last program in front", then click the rule to choose: shader overlay, LUT mode, pause abl-not, or stabilise (flat profile, ABL never engages). Applied about 3 s after the program is in front.
- **ReShade helper**: for games that already use ReShade, copies the shader with your calibrated profile and a preset into the game's `reshade-shaders\Shaders\abl-not` folder (and removes exactly those files again). The game keeps its own G-Sync and gets no overlay and no added latency.
- **In-app updater** with stable / pre-release / branch channels. Settings, photos, presets and your own shaders are never touched.
- **Copy diagnostics** (Options): version, displays, settings and the last log lines to the clipboard. Nothing is sent anywhere.
- **Debug bars** are labelled and show input fps, output fps and processing delay.

### Safety
- **Crash recovery**: a marker file is kept while the display gamma ramp is altered; if the app was killed, the next start restores the display.
- **Panic hotkey** Ctrl+Alt+F12 (works in every mode): stops the engine and restores the display.

### Other
- Output dither in the Hybrid shader (off by default, `DitherAmp` > 0 to try it).
- `abl-not.exe --selftest` runs synthetic checks (solver, scene cut, rules, ReShade helper); CI runs it.
- Adaptive calibration with four methods, phone app renamed "abl-not calibration", experimental switch, Export shader in the main window.

### Known limits (not testable without the monitor)
- The solver assumes the panel's ABL follows the weighted load model and the calibrated profile.
- The shader overlay still breaks the game's direct flip: G-Sync / VRR pacing can suffer. Use LUT mode or the ReShade helper for those games.
- Exclusive fullscreen is not supported by the overlay.
