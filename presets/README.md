# Monitor presets

Drop `*.json` files here (next to `abl-not.exe`) and they show up in the **Monitor profile** list after a restart.

```json
{
  "name": "Example monitor - HDR 1000",
  "monitor": "Example Co. XYZ123 (27\" 4K QD-OLED)",
  "notes": "Measured with a colorimeter, white window on black, HDR 1000 mode, firmware 1.2",
  "displayPeak": 1000,
  "peaks": { "1": 1000, "2": 980, "5": 750, "10": 450, "25": 360, "50": 300, "75": 270, "100": 250 }
}
```

`peaks` maps the white-window size (% of the screen area) to the peak luminance in nits. All eight sizes are recommended. `displayPeak` is the brightest the panel gets at all.

The easiest way to create one is **Custom** → type the numbers → **Save as preset...** in the app. Pull requests with presets for new monitors are very welcome; please say how the numbers were measured.
