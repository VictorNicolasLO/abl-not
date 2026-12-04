# abl-not calibration (Android)

Photographs the abl-not test patterns with the phone camera (RAW, manual exposure) and sends the files to the PC.

Needs an Android 8+ phone whose main back camera supports **RAW** and **manual sensor control** (Camera2 FULL/LEVEL_3 phones: most recent Pixel, Samsung S/Note/A5x+, OnePlus, Xiaomi...).

## Use

1. PC: open abl-not, open **Calibrate...** and press **Start test patterns** (HDR must be on). The status line shows the address, e.g. `http://192.168.1.20:8765`. Allow abl-not through the Windows firewall (private network) the first time, for both the server (TCP 8765) and the PC discovery (UDP 8766).
2. The PC shows a small window in the corner of the screen with its address and a **4-digit code** (it closes by itself when the phone connects, so it does not disturb the measurement). Phone on the same Wi-Fi (not a guest network): open **abl-not calibration**. It finds the PC by itself (UDP broadcast on port 8766; or tap **Find PC**, or type the address). Type the code.
3. Tripod, dark room, monitor warmed up for about 30 minutes. Aim at the centre of the screen so the largest window fits in the frame, and let autofocus settle on the screen.
4. Tap **1. Lock focus + manual**, then **2. Start measurement**.

For each window size the app: shows black for 3 s, shows the window, waits (default 4 s) for the panel's ABL to settle, fits the exposure so the brightest area sits at about 60 % of the sensor range (no clipping), takes the RAW photo, sends it. A dark frame at the end captures ambient light and sensor offset.

The PC saves everything to a `captures/<date-time>` folder next to `abl-not.json`: one `.dng` per window plus a `.json` with exposure, ISO, aperture, focus, peak level and flags (`Clipped`).

If a window is reported as clipped, the phone cannot go short enough: use an ND filter in front of the lens (ND8 is a good start).

## Build

GitHub Actions builds `abl-not-calibration.apk` (debug-signed; enable "install unknown apps" to sideload). Locally: `cd android && gradle assembleDebug` with the Android SDK installed.
