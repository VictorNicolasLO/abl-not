# Shaders

All shaders share the same monitor-profile model and the same controls; they differ in the tone curve.

**How the lift is computed.** The measured scene brightness picks how many nits the panel can sustain (`curve_like`, `c`) from the profile. The gain is `g = D / c` where `D` is the display peak. Pixels are then remapped so that the panel's reduced capability is spread over the range instead of being cut at the top.

| File | Curve |
|---|---|
| `ABL_DTM_All.fx` | everything below in one shader (pick with *Tone curve*) |
| `ABL_DTM_Classic.fx` | the all-in-one shader with the original 5-point profile (2/10/25/50/100%) and the original smoothing (0.25 s attack, 1.5 s release) |
| `ABL_DTM_Hybrid.fx` | hybrid "linear + curve": while ABL limits, the frame's brightest pixel decides how much of the lift is a plain linear gain; the ColorControl curve only handles the rest. Every tone curve is selectable; own params under *Hybrid* (linear share, peak margin, shoulder start, peak release). 8-point profile; smoothing defaults to 0.2 s attack, 1 s release, 0.7 s peak release |
| `ABL_DTM_HybridClassic.fx` | the same hybrid logic on the Classic base (5-point profile, 0.25 s / 1.5 s smoothing, 0.7 s peak release) |
| `ABL_DTM.fx` | ColorControl LUT curve (Reinhard-shaped): `L_d = L·(maxIn + L/(maxOut/c)²) / (maxIn + L)` |
| `ABL_DTM_SoftClip.fx` | p-norm soft clip; hardness `p` |
| `ABL_DTM_EETF.fx` | BT.2390 EETF Hermite shoulder in PQ |
| `ABL_DTM_Adaptive.fx` | gain that fades out toward the peak |
| `ABL_DTM_PQExposure.fx` | exposure in PQ with a normalised clip so input peak = output peak |
| `ABL_DTM_LogPower.fx` | log/power lift |
| `ABL_DTM_Filmic.fx` | Hable filmic shoulder |
| `ABL_DTM_Histogram.fx` | LG-style histogram DTM: 32 PQ bins, clip-limited equalisation (CLAHE-like), temporal smoothing |

## Shared controls

* **Monitor**: display peak and the 8 profile points. *Profile interpolation*: smooth/extended (default) or linear/clamped.
* **Compensation**: strength, black protection, output cap, extra contrast + pivot.
* **Color application**: per channel, luminance only (keeps hue), hybrid, manual blend; *Hue-preserving peak clip*.
* **Window estimation**: mean brightness (stable), area above thresholds, both, equivalent window; *Estimate on output (feedback)* models that the panel reacts to the brightness actually shown.
* **Temporal**: attack/release time. **0 s = instant** (default).
* **Debug**: bars showing measured brightness, window %, curve_like, and a plot of the curve.


## The profile block

Every shader keeps its ABL profile (window size -> peak nits) in one generated block:

```
//>>> ABL_PROFILE
uniform float P1 < ... > = 1014.0;     // one uniform per window, named P<percent> (0.5 % -> P0p5)
...
#define ABL_N 8                          // number of points (ABL_M = N-1, ABL_M1 = N-2)
#define ABL_LIST_A { 0.01 * P1, ... }    // window fraction * peak (mean nits at that peak)
#define ABL_LIST_P { P1, ... }           // peaks
#define ABL_LIST_W { 0.01, ... }         // window fractions
//<<< ABL_PROFILE
```

The profile functions only use `ABL_N` and the lists, so the block can hold any number of points. abl-not rewrites it for the points chosen in *Profile points...*; in ReShade just edit the block (or export a ready-made shader from the app). `tools/to_macros.py` is the one-off script that converted the original hard-coded 8/5-point shaders.

## Linear follower (Hybrid shaders and LUT mode)

Attack, release and the hybrid peak release now work like one slider following another at a constant speed, instead of an exponential (fast start, slow tail). The measurement is used raw; the allowed peak (`curve_like`) follows its target at constant speed in log brightness. The times are the seconds a 4x (2 stop) change takes, so a change twice as big takes twice as long. The peak rises instantly and falls at constant speed over `Peak release time`. 0 s is instant. The `Linear follower` checkbox turns this off to get the old exponential behaviour.

## Anti-flicker (Hybrid shaders and LUT mode, off by default)

Normal operation uses your attack/release times (set them to 0 for fully immediate). With **Anti-flicker** on, the allowed peak is watched for big up/down steps (at least *Minimum swing* stops each). When *Steps needed* of them happen within about *Detection window*, the damping switches on: a drop of the allowed peak (scene gets brighter) is still followed at the normal attack, but the rise back up (and the hybrid peak release) goes at the constant speed *Damped release time*, never faster than the normal release. It switches off after about one window without steps. Needs the linear follower.

## Debug bars: frame statistics (shader overlay)

The number row of the debug bars now also shows, to the right of the window / curve_like / mean numbers: **green** = input fps (frames the game produced, as seen by the desktop capture), **cyan** = output fps (frames the overlay presented), **red** = processing delay in ms (from the captured frame to the end of Present). They update once per second.

The debug bars are now labelled: a legend to the right of the five bars (MEAN, ALLOWED = curve_like, PEAK, AREA, BY MEAN) and a name under each number (WINDOW, ALLOWED, MEAN, FPS IN, FPS OUT, DELAY MS).

## LUT mode: measurement rate

`Measurements per second` (LUT group, 0 = every frame, the old behaviour) limits how often LUT mode captures and measures the screen. At 1 or 2 per second the GPU/CPU work is almost nothing; between measurements the linear follower keeps moving the ramp at `Max ramp updates per second`, so long attack/release times stay smooth. Shader overlay mode is not affected.
