/*
 * ABL_DTM.fx - ColorControl LUT tone-mapping curve, driven by the scene's ABL window size
 *
 * Per RGB channel (same as the LUT), in nits:
 *     L   = nits * (maxInputNits / curve_like)
 *     L_d = L * (maxInputNits + L / (maxOutputNits / curve_like)^2) / (maxInputNits + L)
 *     out = clamp(L_d, 0, 10000)
 *
 *  maxInputNits = maxOutputNits = DisplayPeak (1000)
 *  curve_like   = peak the panel can sustain for the current scene (from the ABL profile
 *                 and the smoothed mean scene brightness), or a manual override.
 *
 * DEBUG BARS (top-left, 500 px wide):
 *   blue   : mean scene brightness, 0..300 nits
 *   orange : curve_like actually used (allowed peak for this scene), 0..1000 nits
 *   white  : brightest area the game is outputting, 0..1000 nits
 *   purple : curve_like from the AREA method, 0..1000 nits
 *   teal   : curve_like from the MEAN method, 0..1000 nits
 *   numbers (below the bars): yellow = approx window size in % = mean / peak (a window at peak
 *            brightness with the same energy as the frame), orange = curve_like in nits, blue = mean nits
 *
 * Defaults = the stable method (mean brightness, per-channel math, no extras).
 * Everything under "Window estimation" / "Experimental" is optional.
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
uniform int ColorMode < ui_category = "Color application"; ui_label = "Color application"; ui_type = "combo"; ui_items = "Per channel (like the LUT)\0Luminance only (keeps hue/saturation)\0Hybrid (Reinhard-Jodie style)\0Manual blend\0"; ui_tooltip = "Per channel: R, G, B each go through the curve (stronger color, hue shifts). Luminance: the curve is applied to luminance and RGB is rescaled by new/old luminance. Hybrid: blends the two, using the per-channel result itself as the weight. Manual blend: you choose the mix."; > = 0;
uniform float ColorBlend < ui_category = "Color application"; ui_label = "Manual blend (0 = luminance, 1 = per channel)"; ui_type = "slider"; ui_min = 0.0; ui_max = 1.0; > = 0.5;
uniform bool HueClip < ui_category = "Color application"; ui_label = "Hue-preserving peak clip"; ui_tooltip = "If any channel would exceed the display peak, scales all three down together instead of clipping each channel separately. Stops bright saturated areas (sand, skin, fire) from turning flat orange/yellow."; > = true;
uniform int EstimationMode < ui_category = "Window estimation"; ui_label = "Method"; ui_type = "combo"; ui_items = "Mean brightness (stable)\0Area above thresholds\0Both (most conservative)\0Equivalent window (mean / peak)\0"; ui_tooltip = "Mean: ABL from the average brightness of the frame. Area: how much of the screen is above 2 brightness levels, looked up in your profile. Both: lowest of mean and area. Equivalent window: window size = mean / peak (the size of a window at peak brightness that has the same energy), looked up in your profile."; > = 0;
uniform float Thr1 < ui_category = "Window estimation"; ui_label = "Area threshold 1 (nits)"; ui_type = "drag"; ui_min = 50.0; ui_max = 2000.0; > = 250.0;
uniform float Thr2 < ui_category = "Window estimation"; ui_label = "Area threshold 2 (nits)"; ui_type = "drag"; ui_min = 50.0; ui_max = 3000.0; > = 500.0;
uniform bool UsePowerWeights < ui_category = "Window estimation"; ui_label = "Power-weighted brightness (instead of luma)"; ui_tooltip = "Measures brightness as R*wR + G*wG + B*wB nits, so you can weight the channels by how much power each emitter costs on your panel."; > = false;
uniform float WeightR < ui_category = "Window estimation"; ui_label = "Power weight R"; ui_type = "slider"; ui_min = 0.0; ui_max = 1.5; > = 0.2627;
uniform float WeightG < ui_category = "Window estimation"; ui_label = "Power weight G"; ui_type = "slider"; ui_min = 0.0; ui_max = 1.5; > = 0.6780;
uniform float WeightB < ui_category = "Window estimation"; ui_label = "Power weight B"; ui_type = "slider"; ui_min = 0.0; ui_max = 1.5; > = 0.0593;
uniform bool SceneCut < ui_category = "Experimental"; ui_label = "Scene-cut reset"; ui_tooltip = "Skips the smoothing when the measured brightness jumps suddenly (cuts, loading, menus)."; > = false;
uniform float SceneCutThreshold < ui_category = "Experimental"; ui_label = "Scene-cut sensitivity (relative jump)"; ui_type = "slider"; ui_min = 0.1; ui_max = 2.0; > = 0.6;
uniform bool FastLut < ui_category = "Experimental"; ui_label = "Fast per-channel LUT (HDR10 PQ, per-channel mode only)"; ui_tooltip = "Builds a 1024-entry curve texture on the GPU each frame and indexes it with the PQ value, like the ColorControl LUT. No pow() in the main pass."; > = false;
uniform float CurveLikeOverride < ui_category = "Curve"; ui_label = "curve_like manual override (0 = automatic)"; ui_tooltip = "For testing: forces curve_like to this many nits, like the value you pass to ApplyToneMappingCurve."; ui_type = "drag"; ui_min = 0.0; ui_max = 4000.0; > = 0.0;

// ---------------- Temporal ----------------
uniform float TauUp   < ui_category = "Temporal"; ui_label = "Attack time, scene gets brighter (s)"; ui_type = "slider"; ui_min = 0.0; ui_max = 3.0; > = 0.0;
uniform float TauDown < ui_category = "Temporal"; ui_label = "Release time, scene gets darker (s)";  ui_type = "slider"; ui_min = 0.0;  ui_max = 8.0; > = 0.0;

uniform bool Debug < ui_label = "Debug bars"; > = true;

// ---------------- Textures ----------------
texture2D texDown { Width = 64; Height = 64; Format = RGBA16F; MipLevels = 7; };
sampler2D sDown   { Texture = texDown; MinFilter = LINEAR; MagFilter = LINEAR; MipFilter = LINEAR; };

texture2D texState { Width = 1; Height = 1; Format = RGBA32F; };
sampler2D sState   { Texture = texState; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };
texture2D texPrev  { Width = 1; Height = 1; Format = RGBA32F; };
sampler2D sPrev    { Texture = texPrev; MinFilter = POINT; MagFilter = POINT; MipFilter = POINT; };

texture2D texLut   { Width = 1024; Height = 1; Format = R32F; };
sampler2D sLut     { Texture = texLut; MinFilter = LINEAR; MagFilter = LINEAR; MipFilter = POINT; AddressU = CLAMP; AddressV = CLAMP; };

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

// ColorControl ApplyToneMappingCurve, one channel, nits in -> nits out
float3 LutCurve(float3 nits, float maxIn, float maxOut, float curveLike)
{
    float3 L   = nits * (maxIn / curveLike);
    float  r   = maxOut / curveLike;
    float3 Ld  = L * (maxIn + L / (r * r)) / (maxIn + L);
    return clamp(Ld, 0.0, 10000.0);
}

// ---------------- Passes ----------------
float4 PS_Down(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    float4 sum = 0.0;
    [unroll] for (int iy = 0; iy < 4; iy++)
    [unroll] for (int ix = 0; ix < 4; ix++)
    {
        float2 o = ((float2(ix, iy) + 0.5) / 4.0 - 0.5) / 64.0;
        float3 n = ToNits(tex2Dlod(ReShade::BackBuffer, float4(uv + o, 0, 0)).rgb);
        float  m = UsePowerWeights ? dot(n, float3(WeightR, WeightG, WeightB)) : dot(n, LUMA);
        m = clamp(m, 0.0, 10000.0);
        sum += float4(m, (m > Thr1) ? 1.0 : 0.0, (m > Thr2) ? 1.0 : 0.0, 0.0);
    }
    return sum / 16.0;
}

float4 PS_Smooth(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    float4 cur  = tex2Dlod(sDown, float4(0.5, 0.5, 0, 6)); // 1x1 mip = means
    // Peak: brightest cell of the 16x16 mip (each cell ~0.4 % of the screen)
    float pk = 0.0;
    [loop] for (int i = 0; i < 256; i++)
        pk = max(pk, tex2Dlod(sDown, float4((float2(i % 16, i / 16) + 0.5) / 16.0, 0, 2)).r);
    cur.w = pk;
    float4 prev = tex2Dlod(sPrev, float4(0.5, 0.5, 0, 0));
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
    return tex2Dlod(sState, float4(0.5, 0.5, 0, 0));
}

// 1024-entry PQ -> PQ curve (same as the ColorControl LUT), rebuilt every frame
float PS_BuildLut(float4 vpos : SV_Position, float2 uv : TEXCOORD) : SV_Target
{
    float curveLike = GetCurveLike(tex2Dlod(sState, float4(0.5, 0.5, 0, 0)));
    float N   = floor(uv.x * 1024.0) / 1023.0;
    float3 n  = PQtoNits(float3(N, N, N));
    float3 o  = LutCurve(n, DisplayPeak, DisplayPeak, curveLike);
    return NitsToPQ(o).x;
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
    float4 st   = tex2Dlod(sState, float4(0.5, 0.5, 0, 0));
    float avg   = st.x;
    float curveLike = GetCurveLike(st);

    bool fast = false;
#if BUFFER_COLOR_SPACE == 3
    fast = FastLut && (ColorMode == 0);
#endif

    float3 outEnc;
    if (fast)
    {
        float3 q = saturate(c) * (1023.0 / 1024.0) + 0.5 / 1024.0;
        outEnc = float3(tex2Dlod(sLut, float4(q.r, 0.5, 0, 0)).r,
                        tex2Dlod(sLut, float4(q.g, 0.5, 0, 0)).r,
                        tex2Dlod(sLut, float4(q.b, 0.5, 0, 0)).r);
    }
    else
    {
        float3 nits = ToNits(c);

        // Per-channel result (what the static LUT does)
        float3 pc   = LutCurve(nits, DisplayPeak, DisplayPeak, curveLike);

        // Luminance result: tone map luminance, then rescale RGB by L_out / L_in
        float  Y    = dot(nits, LUMA);
        float  Yo   = LutCurve(float3(Y, Y, Y), DisplayPeak, DisplayPeak, curveLike).x;
        float3 lum  = clamp(nits * (Yo / max(Y, 1e-4)), 0.0, 10000.0);

        float3 outN;
        if (ColorMode == 0)      outN = pc;
        else if (ColorMode == 1) outN = lum;
        else if (ColorMode == 2) outN = lerp(lum, pc, saturate(pc / DisplayPeak));   // Reinhard-Jodie: weight = per-channel result
        else                     outN = lerp(lum, pc, ColorBlend);
        outEnc = FromNits(HueClip3(outN));
    }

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
                pk = max(pk, tex2Dlod(sDown, float4((float2(i % 16, i / 16) + 0.5) / 16.0, 0, 2)).r);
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
        float  o0 = LutCurve(float3(xin0,xin0,xin0), DisplayPeak, DisplayPeak, curveLike).x / DisplayPeak * 200.0;
        float  o1 = LutCurve(float3(xin1,xin1,xin1), DisplayPeak, DisplayPeak, curveLike).x / DisplayPeak * 200.0;
        float  lo = min(o0, o1) - 0.75, hi = max(o0, o1) + 0.75;
        if (abs(py - px) < 0.75) col = float3(90, 90, 90);        // identity
        if (abs(px - curveLike / DisplayPeak * 200.0) < 0.75) col = float3(160, 80, 0);   // curve_like marker
        if (py >= lo && py <= hi) col = float3(230, 200, 0);      // the curve
        if (vpos.x < 1.0 || vpos.y < 81.0) col = float3(60, 60, 60);                 // frame
        outEnc = FromNits(col);
    }

    return float4(outEnc, 1.0);
}

technique ABL_DynamicToneMap
{
    pass Down   { VertexShader = PostProcessVS; PixelShader = PS_Down;   RenderTarget = texDown; }
    pass Smooth { VertexShader = PostProcessVS; PixelShader = PS_Smooth; RenderTarget = texState; }
    pass Copy   { VertexShader = PostProcessVS; PixelShader = PS_Copy;   RenderTarget = texPrev; }
    pass Lut    { VertexShader = PostProcessVS; PixelShader = PS_BuildLut; RenderTarget = texLut; }
    pass Apply  { VertexShader = PostProcessVS; PixelShader = PS_Apply; }
}
