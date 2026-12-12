# abl-not usage guide: calibration and shader export

This guide covers two things: **calibrating** abl-not to your own monitor and **exporting a shader** with your calibration for ReShade.

## Download

- **abl-not for Windows (x64):** [abl-not-win-x64.zip](https://github.com/VictorNicolasLO/abl-not/releases/download/v0.2.0-beta.3/abl-not-win-x64.zip). Unzip it anywhere and run `abl-not.exe`. Nothing to install.
- **Calibration app for the phone:** [abl-not-calibration.apk](https://github.com/VictorNicolasLO/abl-not/releases/download/v0.2.0-beta.3/abl-not-calibration.apk). To install it, allow "install unknown apps" for your browser or file manager.

> **Note:** the calibration app is **Android only** for now. There is no iPhone version yet.

Newer versions are on the [releases page](https://github.com/VictorNicolasLO/abl-not/releases). The links above point to version v0.2.0-beta.3.

## 1. Calibration

Calibration measures how bright *your* panel can be for each white-window size. That table is your **ABL profile**, and everything abl-not does is built on it.

![The four calibration steps](docs/userguide/calibration-flow.png)

### Before you start
- Windows **HDR on** for the monitor, and the monitor warmed up for about 30 minutes.
- The monitor in its **HGIG** or **HDR game** mode (the name depends on the model). Avoid modes that add their own tone mapping or dynamic brightness: they change the brightness on top of what abl-not measures and corrects, so both the calibration and the compensation work best with the plain game mode.
- A **dark room**, and the phone on a stand or tripod aimed at the **centre of the screen** (the largest window must fit in the frame). Do not touch the phone during the run.
- An **Android** 8+ phone (the app is Android only) with RAW and manual camera support, and the **abl-not calibration** app installed (`abl-not-calibration.apk`, from the release).
- Phone and PC on the same Wi-Fi (not a guest network). Allow abl-not through the Windows firewall (private network) the first time.
- Compensation **off** while measuring: press **Stop** in the main window if abl-not is running.

### Step by step
1. In the main window press **Calibrate…** (1).

   ![Main window: the Calibrate… button](docs/userguide/main-window.png)

2. In the calibration window fill in **Known peak of** (1): choose one window size and type the peak nits you trust for it (spec sheet, a review, or your own meter). The photos give the *shape* of the curve, this value gives the *scale*.
3. Press **Start test patterns** (2). The screen shows a small box in the corner with the **4-digit code** (the PC address is in it too), and then white windows of different sizes.

   ![Calibration window with the buttons to press](docs/userguide/calibrate-window.png)
   ![The code box shown on the monitor](docs/userguide/pc-code.jpg)
   *The box on the monitor (a photo taken by the phone; the address line is hidden here).*

4. **On the phone:** open the abl-not calibration app and aim the camera at the monitor, with the screen centred. Type the code (1) and tap **Find PC** (2); the app can also find the PC by itself. Then tap **Start (PC decides the mode)** (3). The app locks focus and manual exposure by itself. The phone takes one raw photo per window size and sends it to the PC.

   ![Phone app: code, Find PC and Start](docs/userguide/phone-app.jpg)

5. When the photos are in, pick the newest **Capture folder** in the calibration window (it updates by itself).
6. Press **Analyze photos** (3). The curve and the table of values appear. Drag the points, or type values, if one looks wrong.
7. Press **Use as new calibrated profile** (4). The profile is now your active one.

### Alternative: type the points by hand

You do not have to measure. If you do not have an Android phone, or you just want a quick start, you can type the profile in yourself. Monitor reviews such as **RTINGS** and **TFTCentral** publish the peak brightness of a panel at several window sizes (for example 2 %, 10 %, 25 %, 50 % and 100 %). Those numbers are exactly what abl-not needs.

1. In the main window press **Profile points…**.
2. Choose how many points you want. Press a **Template** (*5 points* matches the sizes most reviews publish), or type your own window sizes in **Windows (%)** and press **Apply list**. For example `2, 10, 25, 50, 100`. (100 % is always included; you can use 3 to 128 points.)
3. Type the review's peak brightness (in nits) into the box of each window size. The boxes change the profile live.
4. Optional: press **Calibrate…** later and measure with the phone to replace these numbers with your own.

![The Profile points window (example with 21 points)](docs/userguide/profile-points-window.png)
*Example with 21 points. Every box is the peak brightness, in nits, that the panel reaches at that window size.*

> **Keep in mind:** a review measures one unit, with its own settings. Your panel can differ a little, and the HDR mode and brightness settings used in the review must be similar to yours. Measuring your own panel with the phone is always more accurate.

Good to know:
- If a window is reported as clipped during a phone calibration, the phone cannot expose short enough: put an **ND filter** (ND8 is a good start) in front of the lens.
- It has been tested only on a 1000-nit QD-OLED so far. Panels that do not behave like a QD-OLED (mini-LED, local dimming) may get little or the wrong compensation.

## 2. Export a shader with your calibration

You can take your calibrated profile into **ReShade** (for games that already use ReShade). The game keeps its own G-Sync and gets no overlay.

![Export: button, file, ReShade folder, ReShade overlay](docs/userguide/export-flow.png)

1. Pick the shader you want in the **Shader** list (for example *ABL_DTM_Hybrid*). The export uses the one currently selected.
2. In the main window press **Export shader…** (1).

   ![Main window: Export shader… and Stop](docs/userguide/main-window-export.png)

3. abl-not saves a copy of that shader with **your profile points baked in** and shows where, for example `ABL_DTM_Hybrid_p21pt.fx` for a 21-point profile.

   ![Confirmation with the saved file name](docs/userguide/export-saved.png)

4. Copy the file into the game's `reshade-shaders\Shaders` folder, and enable it in ReShade (with HDR support on).

> **Tip:** also keep the monitor in its **HGIG** or **HDR game** mode, as for the calibration, so the monitor does not tone-map the picture a second time.

> **Important:** to use the shader in a game, **stop abl-not** first (**Stop** (2) in the main window). If abl-not's own LUT or overlay is still running, the brightness is compensated twice and the picture will be wrong.

### What is exported and what is not
- **Exported:** the peak value of each window size (*Peak nits @ n % window*), as the shader's defaults.
- **Not exported:** the other settings of your abl-not session (display peak, smoothing, anti-flicker, tone curve). The exported shader starts with the defaults written in the shader file.

### What the exported file looks like
The export is a normal ReShade shader file. It is named after the shader and your number of profile points (here `ABL_DTM_Hybrid_p21pt.fx`, a 21-point profile), and it is a single text file of about 50 KB.

![The exported shader file in Windows Explorer](docs/userguide/exported-file.png)

### Check the peak brightness inside the shader
Because the display peak is not part of the export, **always check it in ReShade**: open the shader's settings, group **Monitor**.

![The Monitor group in the ReShade menu (representation, not a real screenshot)](docs/userguide/reshade-monitor.png)
*Just a representation of the ReShade menu. The first box is the display peak: type your monitor's peak there.*

- **maxInputNits = maxOutputNits (display peak)** must be your monitor's peak (default 1000, range 400 to 4000). This matters most on a monitor that is not 1000 nits.
- The **Peak nits @ n % window** values below it are your calibration. You can fine-tune them here too.
