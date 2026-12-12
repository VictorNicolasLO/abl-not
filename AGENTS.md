# AGENTS.md: handoff for abl-not

Read this first if you are an AI agent (or a new contributor) picking up this repository. It explains what the project is, how it is laid out, how to build and verify it, how releases work, what the owner expects, and what is still unverified.

Repository: https://github.com/VictorNicolasLO/abl-not (owner: Victor, GitHub `VictorNicolasLO`).

## 1. What this project is

abl-not compensates the **ABL (automatic brightness limiter)** of QD-OLED monitors in **HDR on Windows**. When a scene gets bright, the panel dims (about 1000 nits on a small highlight, about 250 nits on a full-screen white). abl-not lifts the image by the amount the panel is about to take away, in the spirit of LG's Dynamic Tone Mapping.

The target monitor is the owner's **Alienware AW3225QF** (QD-OLED, 1000 nits). It is the only panel anything has been tested on.

It has four parts:

1. **Windows app** (C#, .NET 8, `src/`). It has two modes:
   - **LUT mode**: measures the brightness of the frame on the GPU and sends a curve to the display's gamma ramp. No overlay window, keeps G-Sync. This is the default.
   - **Shader overlay mode**: captures the HDR desktop and redraws it through a ReShade-style `.fx` shader in a click-through window. Higher quality, but it can hurt G-Sync/VRR pacing.
2. **ReShade shaders** (`shaders/ABL_DTM*.fx`). The same idea as a normal ReShade effect, so people can use it inside games that already use ReShade. The app can export a copy with the user's calibrated profile baked in (**Export shader…**).
3. **Android calibration app** (`android/`, Kotlin). It photographs test windows on the monitor with the phone camera (RAW, manual exposure) and sends the files to the PC. The PC analyses them and builds the **ABL profile** (peak nits per white-window size). Android only.
4. **GitHub Actions CI** (`.github/workflows/build.yml`).

Core concepts:
- **ABL profile**: peak nits the panel can reach per white-window size (1 %, 2 %, 5 %, … 100 %). The default one belongs to the AW3225QF (`presets/`, `Profile.cs`).
- **Profile points** (`PointsWindow.cs`): the number of window sizes is configurable (templates 5/10/15/20 or a custom list, 3 to 128 points).
- **Display peak** (`DisplayPeak`, 400 to 4000, default 1000): the ceiling nothing is lifted above. It is a shader/LUT parameter, **not** part of the exported profile block.
- **Near-point transitions** (shown in the UI as "Anti-flicker: …"): `NearSlow`, `NearSlowFactor`, `NearSlowTime`, `SnapStep`, `FarSpeed`. Slow fades between neighbouring profile points, faster for bigger jumps, to stop flicker.
- **Tone curves** (seven): ColorControl, Soft clip (default), BT.2390 EETF, Adaptive gain, PQ exposure, Log power, Filmic. LUT mode and the Hybrid/All-in-one shaders support them.
- **Calibration V1**: the normal Calibrate window with raw phone photos. **Known peak of** gives the nits scale. This is the supported flow.
- **Calibrate V2**: an experimental video-based calibration, hidden unless *Experimental* is on. Never tested on real hardware.

User-facing docs: `README.md`, `USERGUIDE.md` (calibration and shader export with screenshots, images in `docs/userguide/`), `docs/HOWTO.md`, `docs/MEASURING.md`, `docs/SHADERS.md`, `CHANGELOG.md`, `android/README.md`.

## 2. Repository layout

```
src/                 Windows app, namespace AblOverlay, about 7.7k lines, no external NuGet packages
  Program.cs         entry point; command line: --selftest, --shader <name> --dump <file> (transpile check)
  Gui.cs, GuiView.cs main window, built directly on Win32 (CreateWindow-style "BUTTON"/"STATIC" controls, not WinForms/WPF)
  ParamsWindow.cs    parameter window, driven by LutModel's uniform list (labels wrap if long)
  PointsWindow.cs    "Profile points" window
  CalibWindow.cs     Calibrate (V1) window; Calib*.cs analysis of the phone photos
  Cal2*.cs           Calibrate V2 (experimental)
  Engine*.cs         Engine.cs (modes, loop), EngineLut.cs (LUT mode), EnginePatterns.cs (test patterns),
                     EnginePhone.cs (HTTP server the phone talks to)
  LutModel.cs        the LUT-mode model: uniforms with defaults, the maths shared with the shaders
  Fx.cs              transpiles the .fx shaders to HLSL for the overlay mode
  Profile.cs         ABL profile; Rewrite() replaces only the //>>> ABL_PROFILE ... //<<< block of a shader on export
  Config.cs          settings (abl-not.json), Paths
  Updater.cs         in-app updater (stable / pre-release / branch channels)
  GameRules.cs, RampGuard.cs, GammaRamp.cs, AblFollower.cs, SceneCut.cs, Skin.cs, Native.cs
  SelfTest.cs        synthetic checks, no hardware needed (run in CI)
shaders/             ABL_DTM*.fx (12 shaders; Hybrid is the main one; All = everything in one)
presets/             monitor presets (the AW3225QF one)
android/             Kotlin app: MainActivity.kt, PcClient.kt, CameraRig.kt, Discovery.kt, ProgressRing.kt
docs/                HOWTO, MEASURING, SHADERS, userguide/ (images for USERGUIDE.md)
tools/               small Python helpers (curvelike_pass.py, to_macros.py)
build.bat            local release build (Windows, .NET 8 SDK)
```

Runtime files: `abl-not.json` (settings) lives next to the exe, or in `%APPDATA%\abl-not` if the folder is not writable. Calibration photos go to `captures/<date-time>` next to it. Shaders and presets live next to the exe. The updater never touches settings, captures, user presets or custom shaders.

Network: the PC serves HTTP for the phone on TCP 8765 and answers UDP discovery on 8766. Pairing uses a 4-digit one-time code. Endpoints include `/v2/mode` (returns `"v2"` if Calibrate V2 is armed or running, otherwise `"photos"`), `/v2/start`, `/v2/poll`.

Safety features you must not break: crash recovery (a marker file while the gamma ramp is altered; restored on next start), the panic hotkey **Ctrl+Alt+F12**, and restoring the identity ramp on Stop / mode switch / exit.

## 3. Build and verify

Windows (normal): `build.bat` (needs the .NET 8 SDK).

In the cloud sandbox the agent has used (Linux, no Windows, no NuGet access), this is the **compile + selftest recipe** that works. Run it before every push:

```
dotnet build -nologo -v q -p:RuntimeIdentifier= -p:UseAppHost=false -o /tmp/ablout --source /tmp/emptysrc
dotnet /tmp/ablout/abl-not.dll --selftest
```

(`/tmp/emptysrc` is just an empty folder so NuGet restore has nothing to fetch.) The selftest must print only PASS lines.

What cannot be verified locally:
- **HLSL / shader compilation.** There is no local HLSL compiler. CI runs a transpile check for every shader (`abl-not.exe --shader X.fx --dump`), which catches syntax errors in the transpiler only, not driver compilation.
- **Android.** Verified only by the CI job (Gradle build of the APK).
- **Anything on real hardware** (see section 6).

CI (`build.yml`) on every push to any branch: publish self-contained single-file win-x64, shader transpile check, `--selftest`, zip, plus the Android job that builds the APK.

## 4. Branches and releases

- Branches: `experimental` (daily work), `prerelease` (betas), `stable`, `main`. Work lands on `experimental` first. `prerelease` is fast-forwarded from `experimental` when the owner says so.
- A push to any branch builds a **rolling `branch-<name>` pre-release** on GitHub. The in-app updater uses these for its "branch build" channel.
- A **`v*` tag** builds a tagged release. **Never create or push `v*` tags yourself.** The owner creates releases himself through the GitHub UI (he made `v0.2.0-beta.3` that way). All current releases are pre-releases.
- Release assets are exactly two: `abl-not-win-x64.zip` and `abl-not-calibration.apk`. The old "small build needing .NET 8" zip and the shaders zip were removed. The updater looks assets up by name, so people on the old small build have to download once by hand.
- `USERGUIDE.md` links to the `v0.2.0-beta.3` assets. Update those links when a newer release is published.
- Commit trailer (always):
  ```
  Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>
  Claude-Session: https://claude.ai/code/session_01HyMFSzhVHMfbGmNeNRnYEd
  ```
  PR descriptions end with `🤖 Generated with [Claude Code](https://claude.com/claude-code)` plus the session URL. Use whatever attribution the current session instructs if it differs.

## 5. Working agreement with the owner

- **The owner tests everything himself** on his monitor. Do not claim something "works" unless it was verified; say what was only compiled or selftested.
- **Be honest about untested things.** The changelog already labels several features as untested; keep doing that.
- **Compile and selftest before every push.** Push to `experimental` only, unless told otherwise.
- Do not create tags. Do not commit secrets or personal data. A review found none; keep it that way (screenshots in `docs/userguide/` were redacted by the owner: addresses and file paths).
- He writes short messages, often with screenshots. Answer briefly and lead with the result. He likes to review drafts before anything is published ("show me before you publish").
- Keep UI text plain and short. Options that exist only for experiments stay hidden behind the *Experimental* switch.
- Docs style: simple English, no jargon where avoidable, honest limits.

## 6. Current state and known gaps

Latest pushed commit on `experimental` at handoff: `91ba034` (adds `USERGUIDE.md`, README link, and the QD-OLED-APL-FIXER entry in "Similar projects"). `prerelease` is at `cc2333d`, which is what `v0.2.0-beta.3` was cut from.

Recently done (all pushed): release reduced to the x64 zip; Calibrate window refreshes the capture list by itself; near-point options renamed "Anti-flicker: …" and long labels wrap in the parameter window; LUT mode now seeds every uniform default before applying saved config (so new options such as `NearSlow` are on when missing from an old JSON); the phone's "Start (PC decides the mode)" now takes raw photos when the PC is in the normal Calibrate window (`/v2/mode`), and closing Calibrate V2 while armed disarms it.

**Unverified or open:**
- ABL-free mode 3 (histogram tone curve, `NitsTableHist`): selftests only.
- Dynamic tone mapping (LUT mode, `Dtm*` params, `LutModel.DtmTable`, applied to the grid in `EngineLut` before the solvers and composed in `BuildRamp`): selftests only, never run on hardware.
- ABL-free mode (LUT mode, `AblFree` combo: 1 mute highlights = `NitsTableFree`/`SolveFree`, 2 keep highlights and darken the rest = `NitsTableKeep`/`SolveKeep`; knobs `AblFreeMaxDark`, `AblFreeShadow`, `AblFreeRelease`, `AblFreeKnee`): new, covered by selftests only; never run on real hardware. Whether the panel really stops dimming when the picture stays under the profile is the assumption to confirm.
- Shader-side near-point transitions (Hybrid shader) and the exported shaders: never compiled by a real HLSL compiler here, never run on hardware.
- Calibrate V2: never run on real hardware.
- Monitors above 1000 nits, and non-QD-OLED panels (mini-LED, local dimming): untested. The shader's `DisplayPeak` is the ceiling and is **not** exported with the profile; it keeps the default 1000 in an exported shader, so the user must set it in ReShade (Monitor group). The USERGUIDE says so.
- The LUT approach needs a driver that honours the gamma ramp in HDR (NVIDIA does). Other vendors are unconfirmed.
- Shader overlay breaks the game's direct flip (G-Sync/VRR pacing can suffer); exclusive fullscreen is not supported by the overlay.
- Version strings: `abl-not.csproj` still says `0.2.0-beta.2` while `v0.2.0-beta.3` is released. Check how the version is injected before the next release and fix it if the in-app version is wrong.
- `android/README.md` is out of date: it still describes "1. Lock focus + manual, 2. Start measurement". The current app has **Start (PC decides the mode)** and locks focus/manual itself. `USERGUIDE.md` is correct.
- `CHANGELOG.md` has several stacked sections (Defaults, Snap, Calibrate V2, beta.2…). A tidy-up into one version section is wanted but not done.

Optional hardening ideas (offered to the owner, not yet approved): cap `Content-Length` on the phone server (about 200 MB), reject `..` in uploaded file names, optionally use a longer pairing code.

## 7. Where to find things when you are asked for X

| Task | Start here |
|---|---|
| Change a LUT-mode or shader option | `src/LutModel.cs` (uniform list, labels, defaults), then the matching uniform in `shaders/ABL_DTM_Hybrid.fx` and `ABL_DTM_All.fx`; the parameter window builds itself from `LutModel` |
| Add or change a main-window button | `src/Gui.cs` (control IDs like `ID_POINTS`), handlers in the same file |
| Change how the profile is exported to a shader | `src/Profile.cs` (`Rewrite`, the `ABL_PROFILE` block) |
| Change the phone protocol | `src/EnginePhone.cs` and `android/.../PcClient.kt` / `MainActivity.kt`; change both sides together |
| Calibration analysis maths | `src/Calib.cs`, `CalibColor.cs`, `CalibAdaptive.cs` (V1), `Cal2Analysis.cs` (V2) |
| Update flow | `src/Updater.cs` and the release steps in `.github/workflows/build.yml` |
| Add a self-test | `src/SelfTest.cs` (`Check(ok, "what")`); CI fails on any FAIL |

When you change behaviour, update `CHANGELOG.md`, and `USERGUIDE.md` / `docs/` if the user-visible steps change.

## 8. Related material

- Similar projects are listed in `README.md` ("Similar projects"). The newest entry is QD-OLED-APL-FIXER (a single ReShade shader imitating MSI's EOTF Boost: fixed-trigger APL lift, no calibration, no profile). It was judged from its README and shader source only, not run.
- During development a private draft of the usage guide existed as a claude.ai artifact. It is superseded by `USERGUIDE.md` in the repo.
