/*
 * ABL_DTM_Histogram.fx - histogram-driven dynamic tone mapping on top of the ABL compensation (experimental)
 *
 * 1. Measures the scene's brightness histogram (32 bins in PQ) from the downsampled frame, smoothed over time.
 * 2. Base curve (any of the ABL_DTM_All curves, "Base curve") = what restores the brightness the panel's ABL removes.
 * 3. A clip-limited histogram-equalisation curve (CLAHE-style) re-spends the output range where the scene has pixels:
 *    out = lerp(base, equalised, w(x)),  w = Contrast amount * shadow keep * highlight keep.
 *    Clip limit caps the slope, so no range is crushed or blown up. The curve is rebuilt every frame in a 1024-entry
 *    texture (one texture read per channel per pixel).
 * Debug: the curve plot also shows the live histogram as blue columns.
 */

#include "ReShade.fxh"

// Color space of the game's backbuffer. 3 = HDR10 PQ (Sekiro native HDR), 2 = scRGB.
#ifndef ABL_COLORSPACE
    #define ABL_COLORSPACE 3
#endif
#ifdef BUFFER_COLOR_SPACE
    #undef BUFFER_COLOR_SPACE
#endif
#define BUFFER_COLOR_SPACE ABL_COLORSPACE

uniform float frametime < source = "frametime"; >;

// ---------------- Monitor ----------------
uniform float DisplayPeak < ui_category = "Monitor"; ui_label = "maxInputNits = maxOutputNits (display peak)"; ui_type = "drag"; ui_min = 400.0; ui_max = 4000.0; > = 1000.0;
uniform float P1 < ui_category = "Monitor"; ui_label = "Peak nits @ 1% window"; ui_type = "drag"; ui_min = 100.0; ui_max = 4000.0; > = 1014.0;
uniform float P2   < ui_category = "Monitor"; ui_label = "Peak nits @ 2% window";   ui_type = "drag"; ui_min = 100.0; ui_max = 4000.0; > = 976.0;
uniform float P5 < ui_category = "Monitor"; ui_label = "Peak nits @ 5% window"; ui_type = "drag"; ui_min = 100.0; ui_max = 4000.0; > = 748.0;
uniform float P10  < ui_category = "Monitor"; ui_label = "Peak nits @ 10% window";  ui_type = "drag"; ui_min = 100.0; ui_max = 4000.0; > = 448.0;
uniform float P25  < ui_category = "Monitor"; ui_label = "Peak nits @ 25% window";  ui_type = "drag"; ui_min = 100.0; ui_max = 4000.0; > = 355.0;
uniform float P50  < ui_category = "Monitor"; ui_label = "Peak nits @ 50% window";  ui_type = "drag"; ui_min = 100.0; ui_max = 4000.0; > = 300.0;
uniform float P75 < ui_category = "Monitor"; ui_label = "Peak nits @ 75% window"; ui_type = "drag"; ui_min = 100.0; ui_max = 4000.0; > = 271.0;
uniform float P100 < ui_category = "Monitor"; ui_label = "Peak nits @ 100% window"; ui_type = "drag"; ui_min = 100.0; ui_max = 4000.0; > = 249.0;

// ---------------- Curve ----------------
uniform int ProfileInterp < ui_category = "Curve"; ui_label = "Profile interpolation"; ui_type = "combo"; ui_items = "Smooth, extended (no clamping)\0Linear, clamped\0"; ui_tooltip = "How the mean brightness is turned into an allowed peak. Smooth: monotone cubic through your 5 profile points on a log scale, continuing past both ends. Linear: straight lines between the points, flat outside them."; > = 0;
uniform float TailScale < ui_category = "Curve"; ui_label = "Extension strength beyond the profile"; ui_tooltip = "Smooth mode only. How much the curve keeps falling past the 100% window point (and rising before the 2% point). 0 = flat like the clamped version."; ui_type = "slider"; ui_min = 0.0; ui_max = 2.0; > = 1.0;
uniform float MinCurveLike < ui_category = "Curve"; ui_label = "Lowest allowed peak (nits)"; ui_tooltip = "Smooth mode only. The extended curve never goes below this."; ui_type = "slider"; ui_min = 50.0; ui_max = 500.0; > = 120.0;
uniform float Strength < ui_category = "Curve"; ui_label = "ABL aggressiveness"; ui_tooltip = "Scales the measured average before the profile lookup. >1 assumes the panel dims earlier than your profile."; ui_type = "slider"; ui_min = 0.5; ui_max = 2.0; > = 1.0;
uniform int CurveType < ui_category = "Tone curve"; ui_label = "Base curve"; ui_type = "combo"; ui_items = "0 ColorControl (default)\0 1 Soft clip\0 2 BT.2390 EETF\0 3 Adaptive gain\0 4 PQ exposure\0 5 Log power\0 6 Filmic (Hable)\0"; > = 0;
uniform float HistAmount < ui_category = "Histogram DTM"; ui_label = "Contrast amount"; ui_tooltip = "0 = just the base curve, 1 = fully histogram-equalised (clip limited)."; ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.5;
uniform float ClipLimit < ui_category = "Histogram DTM"; ui_label = "Clip limit (max contrast gain)"; ui_tooltip = "Caps how much any brightness range can be stretched, relative to flat. 1 = flat (no equalisation), 2-3 = natural, 6 = aggressive."; ui_type = "slider"; ui_min = 1.0; ui_max = 6.0; > = 2.0;
uniform float ShadowKeep < ui_category = "Histogram DTM"; ui_label = "Shadow keep (nits)"; ui_tooltip = "Equalisation fades in above this level, so shadows follow the base curve."; ui_type = "slider"; ui_min = 0.0; ui_max = 50.0; > = 5.0;
uniform float HighlightKeep < ui_category = "Histogram DTM"; ui_label = "Highlight keep"; ui_tooltip = "Fades the equalisation out toward the display peak, so highlights follow the base curve."; ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.5;
uniform float HistTau < ui_category = "Histogram DTM"; ui_label = "Histogram smoothing time (s)"; ui_tooltip = "Higher = steadier contrast, lower = follows the scene faster."; ui_type = "slider"; ui_min = 0.0; ui_max = 5.0; > = 0.0;
uniform float HardnessSC < ui_category = "Tone curve"; ui_label = "[1 Soft clip] Shoulder hardness p"; ui_type = "slider"; ui_min = 1.0; ui_max = 6.0; > = 2.0;
uniform float ShoulderK < ui_category = "Tone curve"; ui_label = "[2 EETF] Shoulder width k"; ui_type = "slider"; ui_min = 0.2; ui_max = 1.5; > = 0.5;
uniform float FadeSharp < ui_category = "Tone curve"; ui_label = "[3 Adaptive] Fade sharpness q"; ui_type = "slider"; ui_min = 1.0; ui_max = 2.5; > = 2.0;
uniform float FadeCenter < ui_category = "Tone curve"; ui_label = "[3 Adaptive] Fade center (x curve_like)"; ui_type = "slider"; ui_min = 0.5; ui_max = 2.0; > = 1.0;
uniform float HardnessPQ < ui_category = "Tone curve"; ui_label = "[4 PQ exposure] Shoulder hardness p"; ui_type = "slider"; ui_min = 1.0; ui_max = 8.0; > = 4.0;
uniform float LiftExp < ui_category = "Tone curve"; ui_label = "[5 Log power] Lift exponent s"; ui_type = "slider"; ui_min = 0.1; ui_max = 1.5; > = 0.5;
uniform float WhitePoint < ui_category = "Tone curve"; ui_label = "[6 Filmic] White point W"; ui_type = "slider"; ui_min = 1.5; ui_max = 11.2; > = 6.0;
uniform float ToeStrength < ui_category = "Tone curve"; ui_label = "[6 Filmic] Shoulder strength A"; ui_type = "slider"; ui_min = 0.05; ui_max = 0.4; > = 0.15;
uniform float CompStrength < ui_category = "Compensation"; ui_label = "Compensation strength"; ui_tooltip = "0 = no change, 1 = full compensation. Blends the scene's allowed peak toward the display peak: c_eff = lerp(display peak, curve_like, strength)."; ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 1.0;
uniform float BlackProtect < ui_category = "Compensation"; ui_label = "Black protection range (nits)"; ui_tooltip = "Fades the lift in over the first few nits so near-black noise is not amplified. 0 = full lift down to black (maximum shadow lift)."; ui_type = "slider"; ui_min = 0.0; ui_max = 5.0; > = 0.0;
uniform float OutputCap < ui_category = "Compensation"; ui_label = "Output peak cap (nits)"; ui_tooltip = "Limits the output brightness, e.g. 950 so the panel's own clip at the very top does not flatten the last few percent. 10000 = off."; ui_type = "drag"; ui_min = 200.0; ui_max = 10000.0; > = 10000.0;
uniform float Contrast < ui_category = "Compensation"; ui_label = "Extra contrast"; ui_tooltip = "S-curve in PQ space around the pivot, applied after the lift. 1 = off, >1 = deeper darks and brighter brights (more contrast), <1 = flatter."; ui_type = "slider"; ui_min = 0.7; ui_max = 1.8; > = 1.0;
uniform float ContrastPivot < ui_category = "Compensation"; ui_label = "Contrast pivot (nits)"; ui_tooltip = "Level that stays fixed when Extra contrast is changed."; ui_type = "drag"; ui_min = 5.0; ui_max = 1000.0; > = 100.0;
uniform int ColorMode < ui_category = "Color application"; ui_label = "Color application"; ui_type = "combo"; ui_items = "Per channel (like the LUT)\0Luminance only (keeps hue/saturation)\0Hybrid (Reinhard-Jodie style)\0Manual blend\0"; ui_tooltip = "Per channel: R, G, B each go through the curve (stronger color, hue shifts). Luminance: the curve is applied to luminance and RGB is rescaled by new/old luminance. Hybrid: blends the two, using the per-channel result itself as the weight. Manual blend: you choose the mix."; > = 0;
uniform float ColorBlend < ui_category = "Color application"; ui_label = "Manual blend (0 = luminance, 1 = per channel)"; ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.5;
uniform bool HueClip < ui_category = "Color application"; ui_label = "Hue-preserving peak clip"; ui_tooltip = "If any channel would exceed the display peak, scales all three down together instead of clipping each channel separately. Stops bright saturated areas (sand, skin, fire) from turning flat orange/yellow."; > = true;
uniform int EstimationMode < ui_category = "Window estimation"; ui_label = "Method"; ui_type = "combo"; ui_items = "Mean brightness (stable)\0Area above thresholds\0Both (most conservative)\0Equivalent window (mean / peak)\0"; ui_tooltip = "Mean: ABL from the average brightness of the frame. Area: how much of the screen is above 2 brightness levels, looked up in your profile. Both: lowest of mean and area. Equivalent window: window size = mean / peak (the size of a window at peak brightness that has the same energy), looked up in your profile."; > = 0;
uniform float Thr1 < ui_category = "Window estimation"; ui_label = "Area threshold 1 (nits)"; ui_type = "drag"; ui_min = 50.0; ui_max = 2000.0; > = 250.0;
uniform float Thr2 < ui_category = "Window estimation"; ui_label = "Area threshold 2 (nits)"; ui_type = "drag"; ui_min = 50.0; ui_max = 3000.0; > = 500.0;
uniform bool UsePowerWeights < ui_category = "Window estimation"; ui_label = "Power-weighted brightness (instead of luma)"; ui_tooltip = "Measures brightness as (R*wR + G*wG + B*wB) / (wR + wG + wB) nits, so you can weight the channels by how much power each emitter costs on your panel. Weights are normalised, so white measures the same as with luma."; > = false;
uniform float WeightR < ui_category = "Window estimation"; ui_label = "Power weight R"; ui_type = "slider"; ui_min = 0.0; ui_max = 1.5; > = 0.2627;
uniform float WeightG < ui_category = "Window estimation"; ui_label = "Power weight G"; ui_type = "slider"; ui_min = 0.0; ui_max = 1.5; > = 0.6780;
uniform float WeightB < ui_category = "Window estimation"; ui_label = "Power weight B"; ui_type = "slider"; ui_min = 0.0; ui_max = 1.5; > = 0.0593;
uniform bool SceneCut < ui_category = "Experimental"; ui_label = "Scene-cut reset"; ui_tooltip = "Skips the smoothing when the measured brightness jumps suddenly (cuts, loading, menus)."; > = false;
uniform float SceneCutThreshold < ui_category = "Experimental"; ui_label = "Scene-cut sensitivity (relative jump)"; ui_type = "slider"; ui_min = 0.1; ui_max = 2.0; > = 0.6;
uniform float CurveLikeOverride < ui_category = "Curve"; ui_label = "curve_like manual override (0 = automatic)"; ui_tooltip = "For testing: forces curve_like to this many nits, for testing the curve at a fixed scene brightness."; ui_type = "drag"; ui_min = 0.0; ui_max = 4000.0; > = 0.0;

// ---------------- Temporal ----------------
uniform float TauUp   < ui_category = "Temporal"; ui_label = "Attack time, scene gets brighter (s)"; ui_type = "slider"; ui_min = 0.0; ui_max = 3.0; > = 0.0;
uniform float TauDown < ui_category = "Temporal"; ui_label = "Release time, scene gets darker (s)";  ui_type = "slider"; ui_min = 0.0;  ui_max = 8.0; > = 0.0;

uniform bool Debug < ui_label = "Debug bars"; > = true;

// ---------------- Textures ----------------
texture2D texDownHI { Width = 64; Height = 64; Format = RGBA16F; MipLevels = 7; };
sampler2D sDownHI   { Texture = texDownHI; MinFilter = LINEAR; MagFilter = LINEAR; MipFilter = LINEAR; };

texture2D texStateHI { Width = 1; Height = 1; Format = RGBA32F; };
sampler2D sStateHI   { Texture = texStateHI; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
texture2D texPrevHI  { Width = 1; Height = 1; Format = RGBA32F; };
sampler2D sPrevHI    { Texture = texPrevHI; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };

texture2D texHistRawHI  { Width = 32;   Height = 1; Format = R32F; };
sampler2D sHistRawHI    { Texture = texHistRawHI;  MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
texture2D texHistSHI    { Width = 32;   Height = 1; Format = R32F; };
sampler2D sHistSHI      { Texture = texHistSHI;    MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
texture2D texHistPrevHI { Width = 32;   Height = 1; Format = R32F; };
sampler2D sHistPrevHI   { Texture = texHistPrevHI; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
texture2D texLutHI      { Width = 1024; Height = 1; Format = R32F; };
sampler2D sLutHI        { Texture = texLutHI; MinFilter = LINEAR; MagFilter = LINEAR; MipFilter = POINT; AddressU = CLAMP; AddressV = CLAMP; };

// ---------------- Color helpers ----------------
#if BUFFER_COLOR_SPACE == 3
    static const float3 LUMA = float3(0.2627, 0.6780, 0.0593); // BT.2020
#else
    static const float3 LUMA = float3(0.2126, 0.7152, 0.0722); // BT.709
#endif

float3 PQtoNits(float3 E)
{
    const float m1 = 0.1593017578125, m2 = 78.84375;
    const float c1 = 0.8359375, c2 = 18.8515625, c3 = 18.6875;
    float3 p   = pow(max(E, 0.0), 1.0 / m2);
    float3 num = max(p - c1, 0.0);
    float3 den = c2 - c3 * p;
    return 10000.0 * pow(num / den, 1.0 / m1);
}

float3 NitsToPQ(float3 n)
{
    const float m1 = 0.1593017578125, m2 = 78.84375;
    const float c1 = 0.8359375, c2 = 18.8515625, c3 = 18.6875;
    float3 y = pow(max(n, 0.0) / 10000.0, m1);
    return pow((c1 + c2 * y) / (1.0 + c3 * y), m2);
}

float3 ToNits(float3 c)
{
#if BUFFER_COLOR_SPACE == 3
    return PQtoNits(c);
#else
    return max(c, 0.0) * 80.0; // scRGB: 1.0 = 80 nits (wide-gamut video has negative components: clamp, or the curve blows up)
#endif
}

float3 FromNits(float3 n)
{
#if BUFFER_COLOR_SPACE == 3
    return NitsToPQ(n);
#else
    return n / 80.0;
#endif
}

// ---------------- ABL profile ----------------
// Mean scene nits -> peak the panel can hold. Points are (window% * peak, peak).
float AllowedPeakLinear(float avg)
{
    float a[8] = { 0.01 * P1, 0.02 * P2, 0.05 * P5, 0.10 * P10, 0.25 * P25, 0.50 * P50, 0.75 * P75, P100 };
    float p[8] = { P1, P2, P5, P10, P25, P50, P75, P100 };

    float result = p[7];
    [unroll] for (int i = 7; i >= 1; i--)
    {
        if (avg <= a[i])
        {
            float t = saturate((avg - a[i - 1]) / max(a[i] - a[i - 1], 1e-3));
            result = lerp(p[i - 1], p[i], t);
        }
    }
    if (avg <= a[0]) result = p[0];
    return result;
}

// Monotone cubic (Fritsch-Carlson) through the profile points on a log(mean nits) axis,
// extended linearly in log space past both ends (scaled by TailScale).
float AllowedPeakSmooth(float avg)
{
    float a[8] = { 0.01 * P1, 0.02 * P2, 0.05 * P5, 0.10 * P10, 0.25 * P25, 0.50 * P50, 0.75 * P75, P100 };
    float y[8] = { P1, P2, P5, P10, P25, P50, P75, P100 };
    float x[8];
    float h[7];
    float d[7];
    float m[8];

    [unroll] for (int i = 0; i < 8; i++) x[i] = log(max(a[i], 1.0));
    [unroll] for (int k = 0; k < 7; k++)
    {
        h[k] = max(x[k + 1] - x[k], 1e-3);
        d[k] = (y[k + 1] - y[k]) / h[k];
    }
    m[0] = d[0];
    m[7] = d[6];
    [unroll] for (int j = 1; j < 7; j++)
    {
        if (d[j - 1] * d[j] <= 0.0) m[j] = 0.0;
        else
        {
            float w1 = 2.0 * h[j] + h[j - 1];
            float w2 = h[j] + 2.0 * h[j - 1];
            m[j] = (w1 + w2) / (w1 / d[j - 1] + w2 / d[j]);
        }
    }

    float xv = log(max(avg, 1.0));
    float r  = y[7];
    if (xv <= x[0])      r = y[0] + m[0] * (xv - x[0]) * TailScale;
    else if (xv >= x[7]) r = y[7] + m[7] * (xv - x[7]) * TailScale;
    else
    {
        [unroll] for (int n = 0; n < 7; n++)
        {
            if (xv >= x[n] && xv < x[n + 1])
            {
                float t  = (xv - x[n]) / h[n];
                float t2 = t * t;
                float t3 = t2 * t;
                r = (2.0 * t3 - 3.0 * t2 + 1.0) * y[n]
                  + (t3 - 2.0 * t2 + t) * h[n] * m[n]
                  + (-2.0 * t3 + 3.0 * t2) * y[n + 1]
                  + (t3 - t2) * h[n] * m[n + 1];
            }
        }
    }
    return clamp(r, MinCurveLike, DisplayPeak);
}

float AllowedPeak(float avg)
{
    return (ProfileInterp == 0) ? AllowedPeakSmooth(avg) : AllowedPeakLinear(avg);
}

// Peak the panel can hold as a function of the lit window area (0..1), from the profile
float WindowPeak(float w)
{
    float wa[8] = { 0.01, 0.02, 0.05, 0.10, 0.25, 0.50, 0.75, 1.0 };
    float p[8]  = { P1, P2, P5, P10, P25, P50, P75, P100 };
    float r = p[0];
    [unroll] for (int i = 1; i < 8; i++)
    {
        if (w > wa[i - 1])
            r = lerp(p[i - 1], p[i], saturate((w - wa[i - 1]) / (wa[i] - wa[i - 1])));
    }
    return r;
}

// Area method: f = fraction of the screen above Thr1/Thr2. Most restrictive window wins.
float CurveLikeArea(float2 f)
{
    float r = DisplayPeak;
    r = min(r, WindowPeak(f.x));
    r = min(r, WindowPeak(f.y));
    return r;
}

// Energy-equivalent window: a window at peak brightness with the same mean energy -> size = mean / peak
float EquivWindow(float4 st)
{
    return saturate(st.x / max(st.w, 1.0));
}

float CurveLikeMean(float avg)
{
    return min(AllowedPeak(avg * Strength), DisplayPeak);
}

// state = (smoothed mean nits, area>Thr1, area>Thr2, smoothed peak nits)
float GetCurveLike(float4 st)
{
    float cl;
    if (EstimationMode == 0)      cl = CurveLikeMean(st.x);
    else if (EstimationMode == 1) cl = CurveLikeArea(st.yz);
    else if (EstimationMode == 2) cl = min(CurveLikeMean(st.x), CurveLikeArea(st.yz));
    else                          cl = min(WindowPeak(EquivWindow(st)), DisplayPeak);
    if (CurveLikeOverride > 0.0) cl = CurveLikeOverride;
    return max(cl, 1.0);
}

// Inverse of WindowPeak: the window size (0..1) whose sustained peak equals cl
float WindowFromPeak(float cl)
{
    float wa[8] = { 0.01, 0.02, 0.05, 0.10, 0.25, 0.50, 0.75, 1.0 };
    float p[8]  = { P1, P2, P5, P10, P25, P50, P75, P100 };
    float w = (cl >= p[0]) ? wa[0] : 1.0;
    [unroll] for (int i = 1; i < 8; i++)
    {
        if (cl < p[i - 1] && cl >= p[i])
            w = lerp(wa[i - 1], wa[i], (p[i - 1] - cl) / max(p[i - 1] - p[i], 1e-3));
    }
    return w;
}

// --- tiny 3x5 bitmap font for the debug numbers ---
float Glyph(int d, int gx, int gy)
{
    int masks[11] = { 0x7B6F, 0x2492, 0x73E7, 0x73CF, 0x5BC9, 0x79CF, 0x79EF, 0x7249, 0x7BEF, 0x7BCF, 0x5295 }; // 0-9, '%'
    int bit = 14 - (gy * 3 + gx);
    return float((masks[d] >> bit) & 1);
}

// Number (0..9999, leading zeros hidden) with optional '%' sign. p = pixel offset from the top-left, S = pixel scale.
float NumberMask(int value, bool pct, float2 p, int S)
{
    if (p.x < 0.0 || p.y < 0.0) return 0.0;
    int2 q = int2(p);
    int cell = 4 * S;
    if (q.y >= 5 * S || q.x >= 5 * cell) return 0.0;
    int idx = q.x / cell;
    int gx  = (q.x % cell) / S;
    int gy  = q.y / S;
    if (gx > 2) return 0.0;
    if (idx == 4) return pct ? Glyph(10, gx, gy) : 0.0;
    int v   = clamp(value, 0, 9999);
    int dv  = (idx == 0) ? 1000 : ((idx == 1) ? 100 : ((idx == 2) ? 10 : 1));
    bool show = (v >= dv) || (idx == 3);
    return show ? Glyph((v / dv) % 10, gx, gy) : 0.0;
}

float3 CoreColorControl(float3 x, float g, float D)
{
    float3 L = x * g;
    return L * (D + L / (g * g)) / (D + L);
}
float3 CoreSoftClip(float3 x, float g, float D)
{
    float p  = HardnessSC;
    float3 L = g * x;
    float K  = g * D / pow(pow(g, p) - 1.0, 1.0 / p);
    return L / pow(1.0 + pow(L / K, p), 1.0 / p);
}
float3 CoreEETF(float3 x, float g, float D)
{
    float Ps  = NitsToPQ(float3(g * D, g * D, g * D)).x;
    float ml  = NitsToPQ(float3(D, D, D)).x / Ps;
    float KS  = max((1.0 + ShoulderK) * ml - ShoulderK, 0.0);
    float3 e  = saturate(NitsToPQ(g * x) / Ps);
    float3 t  = saturate((e - KS) / max(1.0 - KS, 1e-4));
    float3 t2 = t * t;
    float3 t3 = t2 * t;
    float3 h  = (2.0 * t3 - 3.0 * t2 + 1.0) * KS + (t3 - 2.0 * t2 + t) * (1.0 - KS) + (-2.0 * t3 + 3.0 * t2) * ml;
    float3 eo = lerp(e, h, step(KS, e));
    return PQtoNits(eo * Ps);
}
float3 CoreAdaptive(float3 x, float g, float D)
{
    float kc  = FadeCenter * (D / g);
    float wD  = 1.0 / (1.0 + pow(D / kc, FadeSharp));
    float3 w  = 1.0 / (1.0 + pow(x / kc, FadeSharp));
    float3 gw = saturate((w - wD) / max(1.0 - wD, 1e-4));
    return x * exp2(log2(g) * gw);
}
float3 CorePQExposure(float3 x, float g, float D)
{
    float c  = D / g;
    float Em = NitsToPQ(float3(D, D, D)).x;
    float s  = Em / NitsToPQ(float3(c, c, c)).x;
    float3 E = NitsToPQ(x) * s;
    float  K  = Em * s / pow(max(pow(s, HardnessPQ) - 1.0, 1e-4), 1.0 / HardnessPQ);   // chosen so input = peak maps exactly to the peak
    float3 eo = E / pow(1.0 + pow(E / K, HardnessPQ), 1.0 / HardnessPQ);
    return PQtoNits(eo);
}
float3 CoreLogPower(float3 x, float g, float D)
{
    float gam = pow(1.0 / g, LiftExp);
    return D * pow(max(x, 0.0) / D, gam);
}
float3 Hable(float3 x)
{
    float A = ToeStrength, B = 0.50, C = 0.10, Dd = 0.20, E = 0.02, F = 0.30;
    return ((x * (A * x + C * B) + Dd * E) / (x * (A * x + B) + Dd * F)) - E / F;
}
float3 CoreFilmic(float3 x, float g, float D)
{
    float  u0 = WhitePoint * g;
    float3 f  = D * Hable(WhitePoint * g * x / D) / Hable(float3(u0, u0, u0)).x;
    return lerp(x, f, saturate((g - 1.0) * 2.0));
}
float3 CurveCore(float3 x, float g, float D)
{
    if (CurveType == 1) return CoreSoftClip(x, g, D);
    if (CurveType == 2) return CoreEETF(x, g, D);
    if (CurveType == 3) return CoreAdaptive(x, g, D);
    if (CurveType == 4) return CorePQExposure(x, g, D);
    if (CurveType == 5) return CoreLogPower(x, g, D);
    if (CurveType == 6) return CoreFilmic(x, g, D);
    return CoreColorControl(x, g, D);
}

// ---- compensation wrapper: lift = identity at c_eff = display peak, more compensation as c_eff falls ----
float3 ToneCurve(float3 x, float curveLike)
{
    float D = DisplayPeak;
    float c = max(lerp(D, curveLike, CompStrength), 1.0);
    float g = D / c;                          // 1 (no limiting) .. ~4 (full bright frame)
    if (g <= 1.0001) return x;                // identity
    float3 f = CurveCore(x, g, D);
    f = x + (f - x) * x / max(x + BlackProtect, 1e-6);   // black protection
    if (Contrast != 1.0)
    {
        float pv = NitsToPQ(float3(ContrastPivot, ContrastPivot, ContrastPivot)).x;
        float3 e = NitsToPQ(max(f, 0.0));
        f = PQtoNits(saturate(pv + (e - pv) * Contrast));
    }
    return clamp(f, 0.0, OutputCap);
}

// ---------------- Passes ----------------
float4 PS_Down(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    float3 wp     = float3(WeightR, WeightG, WeightB);
    wp /= max(wp.x + wp.y + wp.z, 1e-4);

    float4 sum = 0.0;
    [unroll] for (int iy = 0; iy < 4; iy++)
    [unroll] for (int ix = 0; ix < 4; ix++)
    {
        float2 o = ((float2(ix, iy) + 0.5) / 4.0 - 0.5) / 64.0;
        float3 n = ToNits(tex2Dlod(ReShade::BackBuffer, float4(uv + o, 0, 0)).rgb);
        float  m = UsePowerWeights ? dot(n, wp) : dot(n, LUMA);
        m = clamp(m, 0.0, 10000.0);
        sum += float4(m, (m > Thr1) ? 1.0 : 0.0, (m > Thr2) ? 1.0 : 0.0, 0.0);
    }
    return sum / 16.0;
}

float4 PS_Smooth(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    float4 cur  = tex2Dlod(sDownHI, float4(0.5, 0.5, 0, 6)); // 1x1 mip = means
    // Peak: brightest cell of the 16x16 mip (each cell ~0.4 % of the screen)
    float pk = 0.0;
    [loop] for (int i = 0; i < 256; i++)
        pk = max(pk, tex2Dlod(sDownHI, float4((float2(i % 16, i / 16) + 0.5) / 16.0, 0, 2)).r);
    cur.w = pk;
    float4 prev = tex2Dlod(sPrevHI, float4(0.5, 0.5, 0, 0));
    if (prev.x <= 0.0) return cur;

    // Optional scene-cut: big relative jump in mean brightness -> snap
    if (SceneCut && abs(cur.x - prev.x) > SceneCutThreshold * max(prev.x, 10.0))
        return cur;

    float dt  = frametime * 0.001;
    float tau = (cur.x > prev.x) ? TauUp : TauDown;
    float a   = (tau <= 0.0) ? 1.0 : 1.0 - exp(-dt / tau);   // 0 s = instant, no smoothing
    return lerp(prev, cur, a);
}

float4 PS_Copy(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    return tex2Dlod(sStateHI, float4(0.5, 0.5, 0, 0));
}

// ---- histogram of the downsampled frame, 32 bins uniform in PQ ----
float PS_Hist(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    float k  = floor(uv.x * 32.0);
    float lo = k / 32.0, hi = (k + 1.0) / 32.0;
    float cnt = 0.0;
    [loop] for (int iy = 0; iy < 64; iy++)
    [loop] for (int ix = 0; ix < 64; ix++)
    {
        float m = tex2Dlod(sDownHI, float4((float(ix) + 0.5) / 64.0, (float(iy) + 0.5) / 64.0, 0, 0)).r;
        float q = NitsToPQ(float3(m, m, m)).x;
        cnt += (q >= lo && (q < hi || k > 30.5)) ? 1.0 : 0.0;
    }
    return cnt / 4096.0;
}

float PS_HistSmooth(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    float cur  = tex2Dlod(sHistRawHI,  float4(uv, 0, 0)).r;
    float prev = tex2Dlod(sHistPrevHI, float4(uv, 0, 0)).r;
    float a = (HistTau <= 0.0) ? 1.0 : 1.0 - exp(-(frametime * 0.001) / HistTau);
    return lerp(prev, cur, a);
}

float PS_HistCopy(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    return tex2Dlod(sHistSHI, float4(uv, 0, 0)).r;
}

// ---- curve LUT: PQ in -> PQ out, base curve blended with the clip-limited equalisation ----
float PS_BuildLutHI(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    float cl = GetCurveLike(tex2Dlod(sStateHI, float4(0.5, 0.5, 0, 0)));
    float p  = floor(uv.x * 1024.0) / 1023.0;
    float  n = PQtoNits(float3(p, p, p)).x;
    float  b  = ToneCurve(float3(n, n, n), cl).x;
    float  bp = NitsToPQ(float3(b, b, b)).x;

    float pTop = NitsToPQ(float3(DisplayPeak, DisplayPeak, DisplayPeak)).x;
    if (p >= pTop) return bp;

    float h[32];
    float clipv  = ClipLimit / 32.0;
    float excess = 0.0;
    [unroll] for (int k = 0; k < 32; k++)
    {
        float hk = tex2Dlod(sHistSHI, float4((float(k) + 0.5) / 32.0, 0.5, 0, 0)).r;
        float hc = min(hk, clipv);
        excess += hk - hc;
        h[k] = hc;
    }
    float cdf = 0.0, T = 0.0;
    [unroll] for (int j = 0; j < 32; j++)
    {
        float lo = float(j) / 32.0;
        float hj = h[j] + excess / 32.0;
        cdf += hj * saturate((p    - lo) * 32.0);
        T   += hj * saturate((pTop - lo) * 32.0);
    }
    if (T < 1e-4) return bp;

    float bTop = ToneCurve(float3(DisplayPeak, DisplayPeak, DisplayPeak), cl).x;
    float E    = NitsToPQ(float3(bTop, bTop, bTop)).x * (cdf / T);
    float w    = HistAmount * (n / (n + max(ShadowKeep, 1e-3))) * (1.0 - HighlightKeep * smoothstep(0.5 * DisplayPeak, DisplayPeak, n));
    return lerp(bp, E, w);
}

float3 HistCurve(float3 nits)
{
    float3 q = saturate(NitsToPQ(nits)) * (1023.0 / 1024.0) + 0.5 / 1024.0;
    float3 o = float3(tex2Dlod(sLutHI, float4(q.r, 0.5, 0, 0)).r,
                      tex2Dlod(sLutHI, float4(q.g, 0.5, 0, 0)).r,
                      tex2Dlod(sLutHI, float4(q.b, 0.5, 0, 0)).r);
    return PQtoNits(o);
}

float3 HueClip3(float3 n)
{
    if (!HueClip) return n;
    float mx = max(n.r, max(n.g, n.b));
    return n * min(1.0, DisplayPeak / max(mx, 1e-3));
}

float4 PS_Apply(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    float3 c    = tex2Dlod(ReShade::BackBuffer, float4(uv, 0, 0)).rgb;
    float4 st   = tex2Dlod(sStateHI, float4(0.5, 0.5, 0, 0));
    float avg   = st.x;
    float curveLike = GetCurveLike(st);

    float3 nits = ToNits(c);

    // Per-channel result
    float3 pc   = HistCurve(nits);

    // Luminance result: tone map luminance, then rescale RGB by L_out / L_in
    float  Y    = dot(nits, LUMA);
    float  Yo   = HistCurve(float3(Y, Y, Y)).x;
    float3 lum  = clamp(nits * (Yo / max(Y, 1e-4)), 0.0, 10000.0);

    float3 outN;
    if (ColorMode == 0)      outN = pc;
    else if (ColorMode == 1) outN = lum;
    else if (ColorMode == 2) outN = lerp(lum, pc, saturate(pc / DisplayPeak));   // Reinhard-Jodie: weight = per-channel result
    else                     outN = lerp(lum, pc, ColorBlend);
    float3 outEnc = FromNits(HueClip3(outN));

    if (Debug && vpos.y < 70.0 && vpos.x < 500.0)
    {
        float x = vpos.x / 500.0;
        float3 bar;
        if (vpos.y < 10.0)      bar = (x < avg / 300.0)        ? float3(0, 0, 150)    : float3(20, 20, 20);  // blue: mean nits (0-300)
        else if (vpos.y < 20.0) bar = (x < curveLike / 1000.0) ? float3(150, 80, 0)   : float3(20, 20, 20);  // orange: curve_like used
        else if (vpos.y < 30.0)
        {   // white: brightest area the game outputs (0-1000)
            float pk = 0.0;
            [loop] for (int i = 0; i < 256; i++)
                pk = max(pk, tex2Dlod(sDownHI, float4((float2(i % 16, i / 16) + 0.5) / 16.0, 0, 2)).r);
            bar = (x < pk / 1000.0) ? float3(200, 200, 200) : float3(20, 20, 20);
        }
        else if (vpos.y < 40.0) bar = (x < CurveLikeArea(st.yz) / 1000.0) ? float3(120, 0, 150)  : float3(20, 20, 20); // purple: area method
        else if (vpos.y < 50.0) bar = (x < CurveLikeMean(avg) / 1000.0)    ? float3(0, 120, 120)  : float3(20, 20, 20); // teal: mean method
        else
        {   // numbers: [approx window size %]  [curve_like nits]  [mean nits]
            bar = float3(20, 20, 20);
            if (vpos.x < 230.0)
            {
                int    wp  = int(WindowFromPeak(curveLike) * 100.0 + 0.5);   // approx window the profile maps curve_like to
                float2 p   = float2(vpos.x, vpos.y - 52.0);
                if (NumberMask(wp,               true,  p - float2(0.0,   0.0), 3) > 0.5) bar = float3(230, 200, 0);   // yellow: approx window size %
                if (NumberMask(int(curveLike + 0.5), false, p - float2(80.0,  0.0), 3) > 0.5) bar = float3(250, 130, 0);   // orange: curve_like nits
                if (NumberMask(int(avg + 0.5),       false, p - float2(150.0, 0.0), 3) > 0.5) bar = float3(110, 110, 255); // blue: mean nits
            }
        }
        outEnc = FromNits(bar);
    }


    // Curve plot: input nits (x, 0..DisplayPeak) -> output nits (y, 0..DisplayPeak), grey = identity, yellow = curve, orange tick = curve_like
    if (Debug && vpos.y >= 80.0 && vpos.y < 280.0 && vpos.x < 200.0)
    {
        float  px = vpos.x, py = 279.0 - vpos.y;                  // 0..199, y up
        float3 col = float3(15, 15, 15);
        float  xin0 = px / 200.0 * DisplayPeak;
        float  xin1 = (px + 1.0) / 200.0 * DisplayPeak;
        float  o0 = HistCurve(float3(xin0,xin0,xin0)).x / DisplayPeak * 200.0;
        float  o1 = HistCurve(float3(xin1,xin1,xin1)).x / DisplayPeak * 200.0;
        float  lo = min(o0, o1) - 0.75, hi = max(o0, o1) + 0.75;
        {   // live histogram (blue columns, uniform = 50 px)
            float  bq = NitsToPQ(float3(xin0, xin0, xin0)).x;
            float  hb = tex2Dlod(sHistSHI, float4(min(bq, 0.999), 0.5, 0, 0)).r;
            if (py < hb * 32.0 * 50.0) col = float3(0, 0, 70);
        }
        if (abs(py - px) < 0.75) col = float3(90, 90, 90);        // identity
        if (abs(px - curveLike / DisplayPeak * 200.0) < 0.75) col = float3(160, 80, 0);   // curve_like marker
        if (py >= lo && py <= hi) col = float3(230, 200, 0);      // the curve
        if (vpos.x < 1.0 || vpos.y < 81.0) col = float3(60, 60, 60);                 // frame
        outEnc = FromNits(col);
    }

    return float4(outEnc, 1.0);
}

technique ABL_Histogram
{
    pass Down   { VertexShader = PostProcessVS; PixelShader = PS_Down;   RenderTarget = texDownHI; }
    pass Smooth { VertexShader = PostProcessVS; PixelShader = PS_Smooth; RenderTarget = texStateHI; }
    pass Copy   { VertexShader = PostProcessVS; PixelShader = PS_Copy;   RenderTarget = texPrevHI; }
    pass Hist       { VertexShader = PostProcessVS; PixelShader = PS_Hist;       RenderTarget = texHistRawHI; }
    pass HistSmooth { VertexShader = PostProcessVS; PixelShader = PS_HistSmooth; RenderTarget = texHistSHI; }
    pass HistCopy   { VertexShader = PostProcessVS; PixelShader = PS_HistCopy;   RenderTarget = texHistPrevHI; }
    pass Lut        { VertexShader = PostProcessVS; PixelShader = PS_BuildLutHI; RenderTarget = texLutHI; }
    pass Apply  { VertexShader = PostProcessVS; PixelShader = PS_Apply; }
}
