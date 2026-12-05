# How to use abl-not (0.2.0 beta)

## 1. Install and update
1. Unzip `abl-not-win-x64.zip` into a folder you can write to (not Program Files). Run `abl-not.exe`.
2. Turn **HDR on** in Windows for the monitor.
3. Later updates: **Options > Check for updates...** Pick the channel in the same menu: stable, pre-release, or a branch build (for testing work in progress). Your settings, photos and presets stay.

## 2. First run
1. Choose your **display** and the **preset** closest to your monitor (the AW3225QF has one).
2. Pick a **mode**:
   - **LUT mode** (default): no overlay window, keeps G-Sync, works in borderless and desktop. Best for most games and for the desktop.
   - **Shader overlay**: highest quality shaders, but it draws a window on top, so G-Sync/VRR pacing and anti-cheat can be a problem. Use it for videos, desktop work, or games without VRR.
3. Press **Start**.

## 3. Calibrate (recommended)
Calibrate... > use the phone app ("abl-not calibration") to photograph test windows. Adaptive mode picks the windows for you. The result is your profile (peak nits for each window size) and it is what makes the lift precise.

### Video run (experimental)
Same setup as a normal calibration (phone on a stand, dark room, compensation OFF, test patterns running, phone paired). In the phone app press **Video run**. It sets the exposure, finds the window, then records the whole script (about 6 minutes) without touching anything. When it says the PC analysed the run, open Calibrate..., pick the newest folder and press Analyze. Notes tell you about problems (clipping, drift, sync not found). Needs a phone that streams RAW frames; if it records fewer than 100 frames, use the normal measurement.

## 4. Settings that matter for flicker and precision
Open the parameters (LUT live view or the shader parameters):
- **Estimate on the displayed image: solved** (`OutputFeedback`): off by default. Set it to 1 to try the solved feedback; if it looks worse, put it back to 0.
- **Linear follower** on; attack and release in seconds per 4x change. Start with attack 0.2 and release 1; raise only if you still see pumping.
- **Anti-flicker** on if flashes or strobes pump the picture.
- **Scene cut** (LUT mode): try mode 1 (snap) for games with hard cuts.
- **Measurements per second** (LUT mode): 0 = every frame. With long times 2 to 10 is plenty and uses far fewer resources.
- With everything new off (feedback 0, anti-flicker off, scene cut off, dither 0) the result is the same as the previous build.

## 5. Per-game rules
Play a game, tab back to abl-not, open **Options > Add the last program in front**. Click the rule to cycle: LUT mode, shader overlay, pause abl-not, stabilise (flat profile so the ABL never engages), no change. After the last one the rule is removed. Rules apply about 3 seconds after the program is in front; **Switch settings per game** turns them all off.

## 6. Games that use ReShade
With the rule in place, **Install the shader + preset into ReShade of <game>** copies the shader (with your profile) and `abl-not-preset.ini` into `<game>\reshade-shaders\Shaders\abl-not`. In the game: ReShade menu > enable HDR support, load the preset, and set the rule to **pause abl-not** so the two do not stack. The same menu entry removes the files again. abl-not never changes ReShade or the game files.

## 7. If the screen looks wrong
- **Ctrl+Alt+F12** stops abl-not and puts the display back.
- After a crash, just start abl-not once: it restores the display by itself.
- **Options > Copy diagnostics** and paste it in a bug report.

## 8. Known limits
See the end of `CHANGELOG.md`. In short: the shader overlay cannot keep G-Sync, exclusive fullscreen is not supported, and the new solver and scene-cut settings need testing on the real monitor.
