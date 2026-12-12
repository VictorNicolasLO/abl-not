<p align="center"><img src="assets/icon.png" width="96" alt="abl-not icon"></p>

# abl-not

**HDR brightness compensation for OLED monitors with aggressive ABL.** *abl-not: because the panel should not dim your picture.*

QD-OLED monitors can hit ~1000 nits on a small highlight, but the panel dims hard as soon as a scene gets bright (about 250 nits for a full-screen white). Most monitors do nothing about it, so bright scenes look flat and dim next to small highlights. LG TVs fight this with *Dynamic Tone Mapping* (DTM). This project does something similar on the PC side:

1. measures how bright the scene is (like the monitor's ABL does),
2. looks up how much brightness the panel can actually sustain for that scene, from a **profile of your monitor**,
3. re-maps the image so the contrast you lose to ABL is lifted back, instead of everything being squashed by the panel.

It ships as

* **abl-not** – a small Windows app that applies the effect to the *whole HDR desktop* (games included, no injection, so it works with anti-cheat titles) and
* **ReShade shaders** (`shaders/ABL_DTM*.fx`) – the same effect for ReShade, if you prefer to run it inside a game.

> **Status: early / experimental.** Made by one person on one monitor (Alienware AW3225QF). It is a research tool, not a polished product. Feedback, measurements for other monitors and bug reports are exactly what this release is for.

## Features

* **Two modes**: *Shader overlay* (best quality, all curves) or *LUT only* (fastest: no overlay window, no per-pixel pass)
* GUI with tray icon (minimize to tray like Steam, start with Windows, start minimized)
* **Monitor profiles**: Alienware AW3225QF built in, **Custom** mode for any monitor, drop-in JSON presets
* 8-point ABL model (1 / 2 / 5 / 10 / 25 / 50 / 75 / 100 % white window) with smooth, non-clamped interpolation
* Instant response by default (0 s attack/release); optional smoothing
* 9 shaders: your choice of tone curve, plus an LG-like histogram DTM (see [docs/SHADERS.md](docs/SHADERS.md))
* Every shader parameter editable live from the app
* HDR only: waits while Windows HDR is off. VSync or tearing/VRR (G-Sync) presentation, low-latency settings
* Debug bars + curve plot to see what the shader measures and does

## Modes

| | Shader overlay | LUT only |
|---|---|---|
| How | captures the HDR desktop and re-draws it through the shader in a click-through window | measures brightness on the GPU, sends the curve to the display's gamma ramp |
| Cost | one full-screen pass per frame + present | one tiny 64x64 pass, a 16 KB async readback and a ramp update (rate-limited) |
| Quality | all 9 curves, hue handling, histogram DTM | the ColorControl curve only, applied per channel by the driver (no hue protection) |
| Cursor / taskbar | processed (except the hardware cursor) | **everything** is affected, including the cursor and the taskbar |
| Overlay window / anti-cheat | needs borderless; one more window | no overlay window. It measures what Windows composes, so borderless / fullscreen-optimized games work; true exclusive fullscreen may not be measurable |
| Needs | nothing special | a driver that honours the gamma ramp in HDR (NVIDIA does for the ColorControl approach) |

In LUT mode the display's ramp is restored to identity when you stop, switch mode or exit. If the app is killed and the image looks off, start it in LUT mode and press Stop once. LUT mode measures the signal *before* the ramp, so there is no feedback.

LUT mode also has the optional **hybrid (linear + curve)** lift (Parameters > *Hybrid*, on by default: untick *Hybrid: linear + curve* for the plain curve). It uses the brightest channel of the frame to decide how much of the lift is a plain linear gain; the ColorControl curve handles the rest. Because the ramp is the same for R, G and B, it works per channel.

**Profile points (experimental):** choose 5 / 10 / 15 / 20 points or your own list of window sizes for the shaders, LUT mode and the phone measurement (see docs/MEASURING.md).

**LUT mode tone curves:** the same seven curves as the shaders (ColorControl, Soft clip, BT.2390 EETF, Adaptive gain, PQ exposure, Log power, Filmic) are available in LUT mode: Parameters > *Tone curve*. They work per channel, like the "Per channel" color mode of the shaders, and combine with the Hybrid option.

**LUT live view** (main window, LUT mode): real-time charts of the ABL profile with the current operating point, the tone curve the gamma ramp applies right now, and the last 20 seconds of mean / frame peak / curve_like.

LUT mode can also use the **Classic 5-point profile** (2/10/25/50/100 %): Parameters > *ABL profile*. For the Classic feel, also set attack 0.25 s and release 1.5 s.

## Requirements

* Windows 10 2004+ / Windows 11, **HDR turned on** for the monitor (Settings > Display > HDR)
* A DirectX 11 GPU (the shader cost is small: ~4 passes at 4K)
* Play in **borderless / windowed** mode. The overlay cannot sit on top of *exclusive* fullscreen.

## Install

Download the latest zip from [Releases](../../releases), unzip anywhere and run `abl-not.exe`. Settings are saved next to the exe (`abl-not.json`).

* `abl-not-win-x64.zip` – self-contained, nothing to install

Windows SmartScreen may warn about an unsigned exe; the full source is here and CI builds the release.

## Quick start

1. Turn HDR on in Windows.
2. Run `abl-not.exe`, pick your **Monitor profile** (or **Custom** and type your own measured peaks).
3. Leave the shader on *Hybrid* (the default; shader overlay is experimental) and press **Start overlay**. Use **Debug bars** to see the measured brightness.
4. Hotkeys: `Ctrl+Alt+F10` overlay on/off, `Ctrl+Alt+F11` debug bars. The window can be minimized to the tray.

### Using another monitor

You need the panel's peak brightness for a white window on black at 1, 2, 5, 10, 25, 50, 75 and 100 % of the screen, in the HDR mode you use. Rtings/TFTCentral/Monitors Unboxed-style reviews often publish these; otherwise measure with a colorimeter (see [docs/MEASURING.md](docs/MEASURING.md)). Choose **Custom**, type the numbers, and use **Save as preset...** to write a JSON file you can share (see [presets/README.md](presets/README.md)).

## Building

```
build.bat          # needs the .NET 8 SDK; output in dist\abl-not
```
or just push a tag `vX.Y.Z`: the GitHub Action builds and attaches the zips to a release.

## ReShade

Copy `shaders/ABL_DTM_All.fx` (or any `ABL_DTM*.fx`) into `reshade-shaders/Shaders`, enable HDR in the game and the monitor profile appears under *Monitor*. Works with ReShade's HDR (scRGB or PQ) back buffers.

## How it works (short)

*Capture* the HDR desktop (DXGI Desktop Duplication, FP16 scRGB) → *measure* mean/peak brightness with a small downsample chain → *model* the ABL: window-size → sustainable peak (monotone cubic through your profile, in log space) → *tone-map* so the display peak is reached with the contrast the panel can really show → draw in a click-through, topmost, flip-model window that is excluded from capture (so it never sees itself). More in [docs/SHADERS.md](docs/SHADERS.md).

## Limitations / honest notes

* The ABL model is a **white-window approximation**. Real ABL also depends on colour, background level and time; expect the compensation to be imperfect on some content. Tuning knobs: *ABL aggressiveness*, *Estimate on output (feedback)*, power weights.
* Not tested on other monitors yet, nor on AMD/Intel GPUs. Hybrid-GPU laptops must run on the GPU that drives the display.
* Desktop capture can't see DRM-protected video. It does not inject into games, but any anti-cheat policy is the vendor's call: **use at your own risk**.
* HDR video with hue shifts: use *Color application = Luminance only* (the overlay default) and keep *Hue-preserving peak clip* on.

## Similar projects (so you can compare)

I found no tool that does *ABL-aware dynamic tone mapping* on the PC side. Related work solves neighbouring problems:

* [Lilium HDR shaders](https://github.com/EndlesslyFlowering/ReShade_HDR_shaders) and [RenoDX](https://github.com/clshortfuse/renodx) – ReShade shaders for analysing HDR, post-processing it and inverse tone mapping
* [PumboAutoHDR](https://github.com/Filoppi/PumboAutoHDR) – SDR→HDR ReShade shader
* [ShaderGlass](https://github.com/mausimus/ShaderGlass) – the overlay-a-shader-on-the-desktop idea this app's capture approach follows
* [DWM_LUT](https://github.com/ledoge/dwm_lut) – 3D LUTs on the Windows desktop (static, no scene analysis)
* [QD-OLED-APL-FIXER (ReShade EOTF Boost)](https://github.com/DespairArdor/QD-OLED-APL-FIXER) – a single ReShade shader that imitates MSI's EOTF Boost: it measures the average picture level (a 16×16 grid of the back buffer) and, above a fixed trigger, lifts the mid-tones with a gamma-style curve and a soft knee. Same goal as this project, but a much simpler approach. It has no calibration or panel profile (no nits, no window-size curve), so the boost is a fixed amount you tune by eye, and it works as a ReShade effect only (no desktop/LUT mode or app). It is a good lightweight option if you just want a quick lift in bright scenes. (Based on a read of its README and shader source, not run by me.)
* MSI's *EOTF Boost* firmware mode – a manufacturer-side approach that raises brightness at the same APL on some MSI QD-OLEDs

## License

MIT, see [LICENSE](LICENSE).

## Using it

**New here? Start with the [usage guide](USERGUIDE.md)** (calibration and shader export, with screenshots). More: [docs/HOWTO.md](docs/HOWTO.md) and [CHANGELOG.md](CHANGELOG.md).

## Updating

Options ▾ → **Check for updates…** downloads the newest release from GitHub and installs it in place, then offers to restart. Choose the channel in the same menu: *stable* (full releases), *pre-release* (betas too) or a *branch build* picked by name (CI publishes a rolling build for every branch pushed; for testing work in progress). The app also checks at start (switch it off in the menu) and shows "Update available" in the footer; it never installs by itself. Only the exe and the files shipped in the release (shaders, presets) are replaced; your settings, calibration photos, your own presets and custom shaders are never touched. Replaced shaders/presets are copied to `update-backup/<old version>/` first.
