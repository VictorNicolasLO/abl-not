using System;
using System.Collections.Generic;

namespace AblOverlay
{
    // C# port of the shader's ABL model + ColorControl curve, used by the LUT (gamma ramp) mode.
    sealed class LutModel
    {
        static readonly double[] Win8 = Profile.Std8, Win5 = Profile.Std5;
        readonly Func<string, double, double> P;
        readonly double[] custom;     // user-chosen profile windows (null = Std8 / Classic by ProfileSet)
        public LutModel(Func<string, double, double> getter, double[] customWindows = null) { P = getter; custom = customWindows; }

        public double DisplayPeak { get { return P("DisplayPeak", 1000); } }
        // 0 = 8-point profile (1/2/5/10/25/50/75/100 %), 1 = Classic 5-point profile (2/10/25/50/100 %)
        double[] Win { get { return custom ?? (P("ProfileSet", 0) > 0.5 ? Win5 : Win8); } }
        double[] Peaks()
        {
            var w = Win; var p = new double[w.Length];
            for (int i = 0; i < w.Length; i++) p[i] = P(Profile.Uniform(w[i]), Profile.DefaultPeak(w[i]));
            return p;
        }
        double[] Means(double[] p) { var w = Win; var a = new double[w.Length]; for (int i = 0; i < w.Length; i++) a[i] = (w[i] == 100 ? 1.0 : w[i] / 100.0) * p[i]; return a; }

        double Linear(double avg, double[] p, double[] a)
        {
            int n = p.Length; double r = p[n - 1];
            for (int i = n - 1; i >= 1; i--)
                if (avg <= a[i]) { double t = Math.Min(1, Math.Max(0, (avg - a[i - 1]) / Math.Max(a[i] - a[i - 1], 1e-3))); r = p[i - 1] + (p[i] - p[i - 1]) * t; }
            if (avg <= a[0]) r = p[0];
            return r;
        }

        double Smooth(double avg, double[] y, double[] a)
        {
            int n = y.Length; var x = new double[n]; var h = new double[n - 1]; var d = new double[n - 1]; var m = new double[n];
            for (int i = 0; i < n; i++) x[i] = Math.Log(Math.Max(a[i], 1.0));
            for (int k = 0; k < n - 1; k++) { h[k] = Math.Max(x[k + 1] - x[k], 1e-3); d[k] = (y[k + 1] - y[k]) / h[k]; }
            m[0] = d[0]; m[n - 1] = d[n - 2];
            for (int j = 1; j < n - 1; j++)
            {
                if (d[j - 1] * d[j] <= 0) m[j] = 0;
                else { double w1 = 2 * h[j] + h[j - 1], w2 = h[j] + 2 * h[j - 1]; m[j] = (w1 + w2) / (w1 / d[j - 1] + w2 / d[j]); }
            }
            double tail = P("TailScale", 1), xv = Math.Log(Math.Max(avg, 1.0)), r = y[n - 1];
            if (xv <= x[0]) r = y[0] + m[0] * (xv - x[0]) * tail;
            else if (xv >= x[n - 1]) r = y[n - 1] + m[n - 1] * (xv - x[n - 1]) * tail;
            else
                for (int k = 0; k < n - 1; k++)
                    if (xv >= x[k] && xv < x[k + 1])
                    {
                        double s = (xv - x[k]) / h[k], s2 = s * s, s3 = s2 * s;
                        r = (2 * s3 - 3 * s2 + 1) * y[k] + (s3 - 2 * s2 + s) * h[k] * m[k] + (-2 * s3 + 3 * s2) * y[k + 1] + (s3 - s2) * h[k] * m[k + 1];
                    }
            return Math.Min(Math.Max(r, P("MinCurveLike", 120)), DisplayPeak);
        }

        double AllowedPeak(double avg, double[] p, double[] a) { return P("ProfileInterp", 0) < 0.5 ? Smooth(avg, p, a) : Linear(avg, p, a); }

        double WindowPeak(double w, double[] p)
        {
            var win = Win; double r = p[0];
            for (int i = 1; i < win.Length; i++)
            {
                double w0 = win[i - 1] / 100.0, w1 = win[i] / 100.0;
                if (w > w0) r = p[i - 1] + (p[i] - p[i - 1]) * Math.Min(1, Math.Max(0, (w - w0) / (w1 - w0)));
            }
            return r;
        }

        // stats: mean nits, peak nits (16x16 block peak), fraction above Thr1 / Thr2
        public double CurveLike(double mean, double peak, double f1, double f2)
        {
            double[] p = Peaks(), a = Means(p); double D = DisplayPeak, cl;
            double byMean = Math.Min(AllowedPeak(mean * P("Strength", 1), p, a), D);
            double byArea = Math.Min(D, Math.Min(WindowPeak(f1, p), WindowPeak(f2, p)));
            switch ((int)P("EstimationMode", 0))
            {
                case 1: cl = byArea; break;
                case 2: cl = Math.Min(byMean, byArea); break;
                case 3: cl = Math.Min(WindowPeak(Math.Min(1, Math.Max(0, mean / Math.Max(peak, 1.0))), p), D); break;
                default: cl = byMean; break;
            }
            double ov = P("CurveLikeOverride", 0); if (ov > 0) cl = ov;
            return Math.Max(cl, 1.0);
        }

        // for the live view: the profile points and the allowed peak for a mean brightness
        public double[] ProfileWindows { get { return Win; } }
        public double[] ProfilePeaks() { return Peaks(); }
        public double ProfileAt(double mean) { double[] p = Peaks(), a = Means(p); return Math.Min(AllowedPeak(mean * P("Strength", 1), p, a), DisplayPeak); }
        public double[] ProfileMeans() { return Means(Peaks()); }
        public double Param(string n, double d) { return P(n, d); }

        public bool HybridOn { get { return P("HybridOn", 1) > 0.5; } }
        // ABL-free (experimental): instead of lifting the image to make up for what the panel will dim, darken the highlights so the
        // displayed picture never asks for more than the panel can do at that load (the panel's ABL then never engages)
        public int AblFreeMode { get { return (int)Math.Round(P("AblFree", 0)); } }   // 0 off, 1 mute the highlights, 2 keep the highlights and darken the rest, 3 histogram tone curve (DTM curve replaces the tone curve)
        public bool AblFreeOn { get { return AblFreeMode > 0; } }

        // The shader's tone curves (CurveType): f(x) for input nits x, total gain g = D / curve_like, display peak D. x -> D maps to D for all of them.
        double Core(double x, double g, double D)
        {
            int type = (int)P("CurveType", 0);
            switch (type)
            {
                case 1:
                    {   // soft clip
                        double p = P("HardnessSC", 2), L = g * x, K = g * D / Math.Pow(Math.Pow(g, p) - 1.0, 1.0 / p);
                        return L / Math.Pow(1.0 + Math.Pow(L / K, p), 1.0 / p);
                    }
                case 2:
                    {   // BT.2390 EETF shoulder in PQ
                        double k = P("ShoulderK", 0.5), Ps = PqFromNits(g * D), ml = PqFromNits(D) / Ps, KS = Math.Max((1.0 + k) * ml - k, 0.0);
                        double e = Math.Min(Math.Max(PqFromNits(g * x) / Ps, 0), 1);
                        double t = Math.Min(Math.Max((e - KS) / Math.Max(1.0 - KS, 1e-4), 0), 1), t2 = t * t, t3 = t2 * t;
                        double h = (2 * t3 - 3 * t2 + 1) * KS + (t3 - 2 * t2 + t) * (1.0 - KS) + (-2 * t3 + 3 * t2) * ml;
                        return PqToNits((e >= KS ? h : e) * Ps);
                    }
                case 3:
                    {   // adaptive gain
                        double q = P("FadeSharp", 2), kc = P("FadeCenter", 1) * (D / g), wD = 1.0 / (1.0 + Math.Pow(D / kc, q)), w = 1.0 / (1.0 + Math.Pow(x / kc, q));
                        double gw = Math.Min(Math.Max((w - wD) / Math.Max(1.0 - wD, 1e-4), 0), 1);
                        return x * Math.Pow(2.0, Math.Log(g, 2.0) * gw);
                    }
                case 4:
                    {   // PQ exposure
                        double p = P("HardnessPQ", 4), c = D / g, Em = PqFromNits(D), s = Em / PqFromNits(c), E = PqFromNits(x) * s;
                        double K = Em * s / Math.Pow(Math.Max(Math.Pow(s, p) - 1.0, 1e-4), 1.0 / p);
                        return PqToNits(E / Math.Pow(1.0 + Math.Pow(E / K, p), 1.0 / p));
                    }
                case 5:
                    {   // log power
                        double gam = Math.Pow(1.0 / g, P("LiftExp", 0.5));
                        return D * Math.Pow(Math.Max(x, 0.0) / D, gam);
                    }
                case 6:
                    {   // filmic (Hable)
                        double W = P("WhitePoint", 6), A = P("ToeStrength", 0.15);
                        Func<double, double> hable = v => ((v * (A * v + 0.1 * 0.5) + 0.2 * 0.02) / (v * (A * v + 0.5) + 0.2 * 0.3)) - 0.02 / 0.3;
                        double f = D * hable(W * g * x / D) / hable(W * g);
                        return x + (f - x) * Math.Min(Math.Max((g - 1.0) * 2.0, 0), 1);
                    }
                default:
                    { double L = x * g; return L * (D + L / (g * g)) / (D + L); }   // ColorControl
            }
        }

        // ColorControl curve for the gamma ramp (ramp acts on the PQ-encoded signal).
        // Hybrid (optional): pk = brightest channel of the frame; part of the gain is a linear lift, the curve handles the rest.
        public ushort[] BuildRamp(double curveLike, double pk)
        {
            double[] f = AblFreeMode == 3 ? NitsTableHist(curveLike) : AblFreeMode == 2 ? NitsTableKeep(curveLike, pk) : AblFreeMode == 1 ? NitsTableFree(curveLike, pk) : NitsTable(curveLike, pk);
            var dt = DtmTab; if (DtmOn && AblFreeMode != 3 && dt != null) { var f2 = new double[256]; for (int i = 0; i < 256; i++) f2[i] = InterpTab(f, dt[i]); f = f2; }   // DTM first, then the ABL stage
            var ramp = new ushort[256];
            for (int i = 0; i < 256; i++)
            {
                double Ld = Math.Min(10000, Math.Max(0, f[i]));
                ramp[i] = (ushort)Math.Round(Math.Min(1.0, Math.Max(0.0, PqFromNits(Ld))) * 65535.0);
            }
            for (int i = 1; i < 256; i++) if (ramp[i] < ramp[i - 1]) ramp[i] = ramp[i - 1];
            return ramp;
        }

        // The applied lift as a table: output nits for the 256 ramp inputs x_j = PqToNits(j / 255)
        public double[] NitsTable(double curveLike, double pk)
        {
            double D = DisplayPeak, c = Math.Max(Math.Min(D + (curveLike - D) * P("CompStrength", 1), D), 1.0);
            double g = D / c, gl = 1.0;
            if (HybridOn && g > 1.0001)
            {
                gl = Math.Min(Math.Max(D / (Math.Max(pk, 1.0) * P("PeakMargin", 2.0)), 1.0), g);
            }
            double gr = g / gl;
            double x0 = D / gl, xk = P("HybridKnee", 0.85) * x0, fk = 0, sk = 0, dl = 0, b = 0, sD = 0;
            bool shoulder = gl > 1.0001 && gr > 1.0001;
            if (shoulder)
            {
                double e = 0.002 * D; fk = Core(xk * gl, gr, D);
                sk = Math.Max((Core((xk + e) * gl, gr, D) - Core((xk - e) * gl, gr, D)) / (2 * e), 1e-3);
                dl = Math.Max(D - xk, 1e-3); double rm = Math.Max(D - fk, 1e-3);
                b = (sk * dl / rm - 1.0) / dl; sD = sk / ((1.0 + b * dl) * (1.0 + b * dl));
            }
            var tab = new double[256];
            for (int i = 0; i < 256; i++)
            {
                double x = PqToNits(i / 255.0), f;
                if (g <= 1.0001) f = x;
                else if (gr <= 1.0001) f = x * g;
                else if (shoulder && x >= xk)
                {
                    double t = x - xk, tc = Math.Min(t, dl);
                    f = fk + sk * tc / (1.0 + b * tc) + sD * (t - tc);
                }
                else f = Core(x * gl, gr, D);
                tab[i] = f;
            }
            return tab;
        }

        // ---- Dynamic tone mapping (histogram) ----
        // Runs before the lift / ABL-free stage: the measured grid is mapped through this table first, so every later stage sees the compressed image.
        // Below knee*target the image is untouched (shadows, mids and colours are kept). Above it the range [knee, scene peak] is squeezed into
        // [knee, target]; the slope follows the histogram of the frame (levels that many pixels use keep more room, empty ranges are squeezed).
        // The ramp is the same for R, G and B, so colours are only exactly kept where all channels are below the knee.
        public bool DtmOn { get { return P("Dtm", 0) > 0.5; } }
        public double DtmTarget { get { double v = P("DtmTarget", 0); return v <= 0 ? DisplayPeak : Math.Min(v, 10000); } }
        public double[] DtmTab;       // set by the engine
        public static double InterpTab(double[] tab, double nits)
        {
            double q = Math.Min(Math.Max(PqFromNits(Math.Max(nits, 0)), 0), 1) * 255.0; int i = (int)q; if (i >= 255) return tab[255];
            double t = q - i; return tab[i] + (tab[i + 1] - tab[i]) * t;
        }
        // 256-bin histogram (PQ domain) of the per-cell brightest channel; returns the level of the given percentile (nits)
        public unsafe double DtmHistogram(float* gridMax, double[] counts, double pct)
        {
            Array.Clear(counts, 0, 256);
            for (int i = 0; i < 4096; i++) { int b = (int)Math.Min(255, Math.Max(0, PqFromNits(Math.Max(gridMax[i], 0)) * 256.0)); counts[b] += 1.0; }
            double need = 4096.0 * (1.0 - Math.Min(Math.Max(pct, 50.0), 100.0) / 100.0), acc = 0; int top = 255;
            for (int b = 255; b >= 0; b--) { acc += counts[b]; if (acc > need) { top = b; break; } top = b; }
            return PqToNits((top + 1) / 256.0);
        }
        public double[] DtmTable(double[] hist, double S) { return DtmTableT(hist, S, DtmTarget); }
        public double[] DtmHistCur; public double DtmSCur;   // set by the engine: smoothed histogram and scene peak of the frame (used by AblFree mode 3)
        public double[] NitsTableHist(double c) { return DtmTableT(DtmHistCur ?? new double[256], DtmSCur, Math.Min(Math.Max(c, 1.0), DisplayPeak)); }
        public double[] DtmTableT(double[] hist, double S, double T)
        {
            double k = T * Math.Min(Math.Max(P("DtmKnee", 0.6), 0.1), 0.95), al = Math.Min(Math.Max(P("DtmHist", 0.5), 0), 1);
            var tab = new double[256]; for (int i = 0; i < 256; i++) tab[i] = PqToNits(i / 255.0);
            S = Math.Min(S, 10000.0); if (S <= T * 1.0005) return tab;   // nothing above the target in this frame: never lifts, never touches
            double uk = PqFromNits(k), us = PqFromNits(S), ut = PqFromNits(T), span = us - uk; if (span <= 1e-6) return tab;
            var mass = new double[256]; var ov = new double[256]; double hr = 0;
            for (int j = 0; j < 256; j++) { double a = Math.Max(j / 256.0, uk), b = Math.Min((j + 1) / 256.0, us); ov[j] = Math.Max(0, b - a); hr += hist[j] * (ov[j] * 256.0); }
            for (int j = 0; j < 256; j++) mass[j] = (1.0 - al) * ov[j] / span + (hr > 1e-9 ? al * hist[j] * ov[j] * 256.0 / hr : al * ov[j] / span);
            double tot = 0; for (int j = 0; j < 256; j++) tot += mass[j]; if (tot < 1e-9) return tab;
            for (int i = 0; i < 256; i++)
            {
                double x = tab[i]; if (x <= k) continue;
                double p = Math.Min(PqFromNits(x), us), c = 0;
                for (int j = 0; j < 256; j++)
                {
                    if (ov[j] <= 0) continue; double a = Math.Max(j / 256.0, uk);
                    c += mass[j] * Math.Min(Math.Max((p - a) / ov[j], 0), 1);
                }
                double f = PqToNits(uk + (ut - uk) * Math.Min(c / tot, 1.0));
                tab[i] = Math.Min(f, T);
            }
            for (int i = 1; i < 256; i++) if (tab[i] < tab[i - 1]) tab[i] = tab[i - 1];
            return tab;
        }
        public unsafe void DtmApply(float* g, double[] tab) { for (int i = 0; i < 4096; i++) g[i] = (float)InterpTab(tab, g[i]); }

        // ---- ABL-free mode ----
        // Output table (same layout as NitsTable) that never lifts: below a knee the image is untouched, above it the levels are rolled off so
        // that the brightest level of the frame (pk x PeakMargin) lands exactly on c, the allowed peak, and nothing goes above c.
        // The roll-off is f(x) = k + t / (1 + t / L), t = x - k: slope 1 at the knee, monotone, f(top) = c with L = (c-k)(top-k)/(top-c).
        // When the scene has no level above c the table is the identity: nothing is darkened.
        public double[] NitsTableFree(double c, double pk)
        {
            double D = DisplayPeak; c = Math.Min(Math.Max(c, 1.0), D);
            double top = pk * P("PeakMargin", 2.0), k = c * Math.Min(Math.Max(P("AblFreeKnee", 0.8), 0.3), 0.99);
            double L = top > c * 1.0005 ? (c - k) * (top - k) / (top - c) : double.PositiveInfinity;   // no level above c in this frame: untouched
            var tab = new double[256];
            for (int i = 0; i < 256; i++)
            {
                double x = PqToNits(i / 255.0), f = x;
                if (x > k && !double.IsInfinity(L)) { double t = x - k; f = k + t / (1.0 + t / L); }
                tab[i] = Math.Min(f, c);
            }
            for (int i = 1; i < 256; i++) if (tab[i] < tab[i - 1]) tab[i] = tab[i - 1];
            return tab;
        }

        // Allowed peak c consistent with the DARKENED image: c = F(c) where F(c) = allowed peak for the load of the image after the table for c.
        // F is non-increasing in c (more darkening -> less load -> higher allowed peak), so the fixed point is unique and bisection finds it
        // without oscillating. Lower bound c0 = allowed peak for the untouched image; upper bound D.
        public unsafe double SolveFree(float* grid, float* gridMax, double pk, out double mean, out double peak, out double f1, out double f2, out int iters)
        {
            if (AblFreeMode == 2) return SolveKeep(grid, gridMax, pk, out mean, out peak, out f1, out f2, out iters);
            double D = DisplayPeak, thr1 = P("Thr1", 250), thr2 = P("Thr2", 500);
            Stats(grid, null, null, 0, thr1, thr2, out mean, out peak, out f1, out f2);
            double c0 = CurveLike(mean, peak, f1, f2);
            iters = 0;
            if (P("CurveLikeOverride", 0) > 0 || (AblFreeMode == 3 ? DtmSCur <= c0 * 1.0005 : pk * P("PeakMargin", 2.0) <= c0) || c0 >= D - 1.0) return c0;   // the scene has no level above the allowed peak: nothing to darken
            const int cells = 4096;
            if (kCell == null || kCell.Length != cells) kCell = new double[cells];
            for (int i = 0; i < cells; i++) kCell[i] = 255.0 * PqFromNits(Math.Max(gridMax[i], 0.0));
            double lo = c0, hi = D; int maxIt = (int)Math.Max(1, Math.Min(16, P("FeedbackIters", 8)));
            for (int it = 0; it < maxIt; it++)
            {
                double c = 0.5 * (lo + hi);
                double[] tab = AblFreeMode == 3 ? NitsTableHist(c) : NitsTableFree(c, pk);
                Stats(grid, gridMax, tab, 1.0, thr1, thr2, out double m2_, out double p2_, out double a1, out double a2);
                double F = CurveLike(m2_, p2_, a1, a2);
                iters = it + 1; mean = m2_; peak = p2_; f1 = a1; f2 = a2;
                if (F >= c) lo = c; else hi = c;
                if (hi - lo < 0.004 * lo) break;
            }
            return lo;
        }

        // ---- ABL-free, mode 2: keep the highlights, darken the rest ----
        // The opposite of the roll-off: the brightest level of the frame (pk) stays where it is and the levels below it are pulled down with a power
        // curve anchored at pk, so the picture's load drops, the allowed peak rises and the highlight fits. Deep shadows are left alone (blended in
        // from AblFreeShadow nits). The scalar the follower tracks is u = D / gamma (u = D means no darkening), so "darken at once" is the same
        // direction as in the lift mode.
        double Gamma(double u) { return Math.Min(Math.Max(DisplayPeak / Math.Max(u, 1.0), 1.0), Math.Max(P("AblFreeMaxDark", 2.0), 1.0)); }

        double keepCap = double.PositiveInfinity;   // set by SolveKeep: the highest level it could keep (infinity = the whole frame top level)
        public double LastKeepCap { get { return keepCap; } }

        public double[] NitsTableKeep(double u, double pk) { return NitsTableKeep(u, pk, keepCap); }

        // cap: when the panel cannot show the top level even with the strongest darkening, the levels above `cap` are rolled off to it
        // (the same shoulder as mode 1, so mode 2 degrades into mode 1 instead of darkening for nothing)
        public double[] NitsTableKeep(double u, double pk, double cap)
        {
            double gam = Gamma(u), top = Math.Max(pk, 1.0), xs = Math.Max(P("AblFreeShadow", 20.0), 0.0);
            bool capOn = cap < top * 0.9995; double kk = capOn ? cap * Math.Min(Math.Max(P("AblFreeKnee", 0.8), 0.3), 0.99) : 0, L = capOn ? (cap - kk) * (top - kk) / (top - cap) : 0;
            var tab = new double[256];
            for (int i = 0; i < 256; i++)
            {
                double x = PqToNits(i / 255.0), f = x;
                if (gam > 1.0001 && x < top)
                {
                    // identity below xs, then a power curve from (xs, xs) to (top, top): continuous, monotone, never above the input
                    if (x > xs) { double span = Math.Max(top - xs, 1e-6); f = xs + span * Math.Pow((x - xs) / span, gam); }
                }
                if (capOn && f > kk) { double t = f - kk; f = Math.Min(kk + t / (1.0 + t / L), cap); }
                tab[i] = f;
            }
            for (int i = 1; i < 256; i++) if (tab[i] < tab[i - 1]) tab[i] = tab[i - 1];
            return tab;
        }

        // Allowed peak of the image after the keep-highlights table for gamma g and cap (for the solver and the self test)
        public unsafe double KeepF(float* grid, float* gridMax, double pk, double gam, double cap)
        {
            const int cells = 4096;
            if (kCell == null || kCell.Length != cells) kCell = new double[cells];
            for (int i = 0; i < cells; i++) kCell[i] = 255.0 * PqFromNits(Math.Max(gridMax[i], 0.0));
            double[] tab = NitsTableKeep(DisplayPeak / Math.Max(gam, 1.0), pk, cap);
            Stats(grid, gridMax, tab, 1.0, P("Thr1", 250), P("Thr2", 500), out double mn, out double pkk, out double a1, out double a2);
            return CurveLike(mn, pkk, a1, a2);
        }

        // Smallest darkening (gamma) at which the allowed peak of the darkened image reaches A, the highest level the strongest darkening can
        // keep (A = the frame's top level pk when that is reachable, else less, and the levels above A are rolled off). F(gamma) never falls as gamma
        // grows, so bisection is unique and cannot oscillate.
        public unsafe double SolveKeep(float* grid, float* gridMax, double pk, out double mean, out double peak, out double f1, out double f2, out int iters)
        {
            double D = DisplayPeak, thr1 = P("Thr1", 250), thr2 = P("Thr2", 500), T = Math.Min(Math.Max(pk, 1.0), D);
            Stats(grid, null, null, 0, thr1, thr2, out mean, out peak, out f1, out f2);
            double c0 = CurveLike(mean, peak, f1, f2); iters = 0; keepCap = double.PositiveInfinity;
            double gmax = Math.Max(P("AblFreeMaxDark", 2.0), 1.0);
            if (P("CurveLikeOverride", 0) > 0 || c0 >= T || gmax <= 1.0001) return D;   // the panel can already show the frame's top level: no darkening (u = D)
            double A = Math.Min(T, KeepF(grid, gridMax, pk, gmax, double.PositiveInfinity));
            if (A <= c0 + 1.0) { keepCap = c0; return D; }                              // darkening would not help: only the roll-off to the allowed peak
            keepCap = A >= T - 0.5 ? double.PositiveInfinity : A;
            double lo = 1.0, hi = gmax; int maxIt = (int)Math.Max(1, Math.Min(16, P("FeedbackIters", 8)));
            for (int it = 0; it < maxIt; it++)
            {
                double g = 0.5 * (lo + hi);
                if (KeepF(grid, gridMax, pk, g, keepCap) >= A) hi = g; else lo = g;
                iters = it + 1; if (hi - lo < 0.003) break;
            }
            return D / hi;
        }

        // ---- ABL feedback solve ----
        // The panel's ABL reacts to the DISPLAYED image, which the lift has brightened. Solves c = F(c): the allowed peak that is consistent
        // with the load of the image after the lift built for c. F is non-decreasing in c (more lift -> more load -> lower peak) and the profile can be
        // steep, so there can be two solutions; plain iteration from the previous solution is monotone, cannot oscillate and keeps its branch (hysteresis).
        double[] kCell;
        public unsafe double SolveCurveLike(float* grid, float* gridMax, double pk, double cPrev, out double mean, out double peak, out double f1, out double f2, out int iters)
        {
            double D = DisplayPeak, fb = Math.Min(1.0, Math.Max(0.0, P("OutputFeedback", 0)));
            double thr1 = P("Thr1", 250), thr2 = P("Thr2", 500);
            Stats(grid, null, null, 0, thr1, thr2, out mean, out peak, out f1, out f2);
            double f0 = CurveLike(mean, peak, f1, f2);
            iters = 0;
            if (fb <= 0.001 || P("CurveLikeOverride", 0) > 0 || f0 >= D - 1.0) return f0;
            const int cells = 4096;
            if (kCell == null || kCell.Length != cells) kCell = new double[cells];
            for (int i = 0; i < cells; i++) kCell[i] = 255.0 * PqFromNits(Math.Max(gridMax[i], 0.0));
            int maxIt = (int)Math.Max(1, Math.Min(16, P("FeedbackIters", 8)));
            double c = cPrev > 0 ? Math.Min(cPrev, f0) : f0;
            for (int it = 0; it < maxIt; it++)
            {
                double[] tab = NitsTable(c, pk);
                double m2_, p2_, a1, a2;
                Stats(grid, gridMax, tab, fb, thr1, thr2, out m2_, out p2_, out a1, out a2);
                double cn = Math.Min(CurveLike(m2_, p2_, a1, a2), f0);   // never above the input-only estimate
                iters = it + 1; mean = m2_; peak = p2_; f1 = a1; f2 = a2;
                bool done = Math.Abs(Math.Log(Math.Max(cn, 1.0) / Math.Max(c, 1.0))) < 0.002;
                c = cn; if (done) break;
            }
            return c;
        }

        // F(c): allowed peak consistent with the image lifted by the curve built for c (for the solver and the self test)
        public unsafe double FeedbackF(float* grid, float* gridMax, double pk, double c)
        {
            const int cells = 4096;
            if (kCell == null || kCell.Length != cells) kCell = new double[cells];
            for (int i = 0; i < cells; i++) kCell[i] = 255.0 * PqFromNits(Math.Max(gridMax[i], 0.0));
            double[] tab = NitsTable(c, pk);
            Stats(grid, gridMax, tab, Math.Min(1.0, Math.Max(0.0, P("OutputFeedback", 0))), P("Thr1", 250), P("Thr2", 500), out double mn, out double pkk, out double a1, out double a2);
            return CurveLike(mn, pkk, a1, a2);
        }

        // mean / 16x16 block peak / area fractions of the (optionally lifted) 64x64 grid
        unsafe void Stats(float* grid, float* gridMax, double[] tab, double fb, double thr1, double thr2, out double mean, out double peak, out double f1, out double f2)
        {
            const int n = 4096; double sum = 0; int n1 = 0, n2 = 0;
            var blk = new double[256];
            for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++)
            {
                int i = y * 64 + x; double v = grid[i];
                if (tab != null)
                {
                    double xm = Math.Max(gridMax[i], 1e-3), k = Math.Min(255.0, kCell[i]);
                    int j = (int)k; if (j > 254) j = 254; double fr = k - j;
                    double fo = tab[j] + (tab[j + 1] - tab[j]) * fr;
                    double outv = v * fo / xm; if (outv > 10000) outv = 10000;
                    v = v + (outv - v) * fb;
                }
                sum += v; if (v > thr1) n1++; if (v > thr2) n2++;
                blk[(y / 4) * 16 + (x / 4)] += v;
            }
            double pk = 0; for (int i = 0; i < 256; i++) if (blk[i] / 16.0 > pk) pk = blk[i] / 16.0;
            mean = sum / n; peak = pk; f1 = n1 / (double)n; f2 = n2 / (double)n;
        }

        const double m1 = 0.1593017578125, m2 = 78.84375, c1 = 0.8359375, c2 = 18.8515625, c3 = 18.6875;
        public static double PqToNits(double e) { double p = Math.Pow(Math.Max(e, 0), 1 / m2); return 10000 * Math.Pow(Math.Max(p - c1, 0) / (c2 - c3 * p), 1 / m1); }
        public static double PqFromNits(double n) { double y = Math.Pow(Math.Max(n, 0) / 10000, m1); return Math.Pow((c1 + c2 * y) / (1 + c3 * y), m2); }

        // synthetic parameter list for the parameters window in LUT mode
        public static List<Uni> Uniforms()
        {
            var l = new List<Uni>();
            Action<string, string, string, string, double, double, double, string[]> add = (n, label, cat, type, def, mn, mx, items) =>
                l.Add(new Uni { Name = n, Label = label, Category = cat, Type = type, Def = def, Min = mn, Max = mx, HasRange = true, Items = items, UiType = "slider" });
            add("ProfileSet", "ABL profile", "Curve", "int", 0, 0, 1, new[] { "8-point (1/2/5/10/25/50/75/100 %)", "Classic 5-point (2/10/25/50/100 %)" });
            add("DisplayPeak", "Display peak (nits)", "Monitor", "float", 1000, 400, 4000, null);
            add("Strength", "ABL aggressiveness", "Curve", "float", 1, 0.5, 2, null);
            add("CompStrength", "Compensation strength", "Curve", "float", 1, 0, 1, null);
            add("CurveType", "Tone curve", "Tone curve", "int", 1, 0, 6, new[] { "0 ColorControl (default)", "1 Soft clip", "2 BT.2390 EETF", "3 Adaptive gain", "4 PQ exposure", "5 Log power", "6 Filmic (Hable)" });
            add("HardnessSC", "[1 Soft clip] Shoulder hardness p", "Tone curve", "float", 2, 1, 6, null);
            add("ShoulderK", "[2 EETF] Shoulder width k", "Tone curve", "float", 0.5, 0.2, 1.5, null);
            add("FadeSharp", "[3 Adaptive] Fade sharpness q", "Tone curve", "float", 2, 1, 2.5, null);
            add("FadeCenter", "[3 Adaptive] Fade center (x curve_like)", "Tone curve", "float", 1, 0.5, 2, null);
            add("HardnessPQ", "[4 PQ exposure] Shoulder hardness p", "Tone curve", "float", 4, 1, 8, null);
            add("LiftExp", "[5 Log power] Lift exponent s", "Tone curve", "float", 0.5, 0.1, 1.5, null);
            add("WhitePoint", "[6 Filmic] White point W", "Tone curve", "float", 6, 1.5, 11.2, null);
            add("ToeStrength", "[6 Filmic] Shoulder strength A", "Tone curve", "float", 0.15, 0.05, 0.4, null);
            add("ProfileInterp", "Profile interpolation", "Curve", "int", 0, 0, 1, new[] { "Smooth, extended (no clamping)", "Linear, clamped" });
            add("TailScale", "Extension strength beyond the profile", "Curve", "float", 1, 0, 2, null);
            add("MinCurveLike", "Lowest allowed peak (nits)", "Curve", "float", 120, 50, 500, null);
            add("CurveLikeOverride", "curve_like manual override (0 = automatic)", "Curve", "float", 0, 0, 1000, null);
            add("HybridOn", "Hybrid: linear + curve (off = plain curve)", "Hybrid (linear + curve)", "bool", 1, 0, 1, null);
            add("PeakMargin", "Peak margin (x)", "Hybrid (linear + curve)", "float", 2, 1, 4, null);
            add("HybridKnee", "Shoulder start (fraction of the linear range)", "Hybrid (linear + curve)", "float", 0.85, 0.5, 0.98, null);
            add("TauPeakRelease", "Peak release time (s)", "Hybrid (linear + curve)", "float", 0, 0, 8, null);
            add("OutputFeedback", "Estimate on the displayed (lifted) image: solved (0 = measure the game image only)", "Window estimation", "float", 0, 0, 1, null);
            add("FeedbackIters", "Solve iterations (max)", "Window estimation", "float", 8, 1, 16, null);
            add("EstimationMode", "Method", "Window estimation", "int", 0, 0, 3, new[] { "Mean brightness (stable)", "Area above thresholds", "Both (most restrictive)", "Equivalent window (mean/peak)" });
            add("Thr1", "Area threshold 1 (nits)", "Window estimation", "float", 250, 50, 2000, null);
            add("Thr2", "Area threshold 2 (nits)", "Window estimation", "float", 500, 50, 3000, null);
            add("LinearFollow", "Linear follower (constant speed; off = exponential)", "Temporal", "bool", 1, 0, 1, null);
            add("AntiFlicker", "Anti-flicker (slow the rise back after repeated big swings)", "Anti-flicker", "bool", 0, 0, 1, null);
            add("FlickerSwing", "Minimum swing (stops)", "Anti-flicker", "float", 0.8, 0.2, 3, null);
            add("FlickerCount", "Steps needed", "Anti-flicker", "float", 4, 2, 12, null);
            add("FlickerWindow", "Detection window / calm time (s)", "Anti-flicker", "float", 1.5, 0.3, 5, null);
            add("FlickerRelease", "Damped release time (s per 4x change)", "Anti-flicker", "float", 2, 0, 8, null);
            add("TauUp", "Attack time, scene gets brighter (s per 4x change)", "Temporal", "float", 0, 0, 3, null);
            add("TauDown", "Release time, scene gets darker (s per 4x change)", "Temporal", "float", 0, 0, 5, null);
            add("SnapStep", "Snap on big scene changes: change of the scene mean brightness (fraction, 0.4 = 40 %) from which the smoothing is skipped, 0 off", "Temporal", "float", 0, 0, 2, null);
            add("NearSlow", "Anti-flicker: smooth fade for medium changes, instant for big ones (uses the snap threshold, 0.4 if that is off)", "Temporal", "bool", 1, 0, 1, null);
            add("NearSlowFactor", "Anti-flicker: longest fade, times your attack/release time", "Temporal", "float", 3.5, 1, 6, null);
            add("NearSlowTime", "Anti-flicker: fade time for medium changes (s per 4x change), added to attack/release", "Temporal", "float", 2.5, 0, 6, null);
            add("FarSpeed", "Anti-flicker: speed-up for far changes (0 = snap instead; 6 = about 7x faster at twice the threshold, 25x at three times)", "Temporal", "float", 15, 0, 30, null);
            add("CutMode", "Scene cut: 0 off, 1 snap to the new level, 2 speed up the fade", "Scene cut", "int", 0, 0, 2, new[] { "Off", "Snap on a cut", "Speed up on a cut" });
            add("CutStruct", "Structure change needed (stops)", "Scene cut", "float", 0.75, 0.3, 2, null);
            add("CutFrac", "Share of the picture that must change", "Scene cut", "float", 0.4, 0.1, 0.9, null);
            add("CutConfirm", "Confirm time (s, flashes are shorter)", "Scene cut", "float", 0.08, 0.02, 0.5, null);
            add("CutMinGap", "Minimum time between cuts (s)", "Scene cut", "float", 1.0, 0.2, 5, null);
            add("CutSpeed", "Boost: times multiplied by", "Scene cut", "float", 0.15, 0.02, 1, null);
            add("CutBoostTime", "Boost duration (s)", "Scene cut", "float", 0.4, 0.1, 2, null);
            add("LutSyncReadback", "Wait for each measurement (lowest latency)", "LUT", "bool", 1, 0, 1, null);
            add("LutPollNoWait", "Don't sleep between frames (busy-poll, uses a CPU core)", "LUT", "bool", 0, 0, 1, null);
            add("LutMeasHz", "Measurements per second (0 = every frame)", "LUT", "float", 0, 0, 60, null);
            add("LutMaxHz", "Max ramp updates per second", "LUT", "float", 60, 1, 480, null);
            add("LutMinChange", "Skip ramp updates smaller than (nits)", "LUT", "float", 2, 0, 50, null);
            add("AblFree", "ABL-free (experimental, replaces the lift and the tone curve)", "LUT", "int", 0, 0, 3, new[] { "Off (lift)", "Mute the highlights to what the panel allows", "Keep the highlights, darken the rest", "Histogram tone curve (squeeze the scene range into what the panel allows)" });
            add("AblFreeMaxDark", "ABL-free (keep highlights): strongest darkening (power, 1 = none)", "LUT", "float", 2, 1.05, 3, null);
            add("AblFreeShadow", "ABL-free (keep highlights): levels below this are left alone, the curve starts here (nits)", "LUT", "float", 20, 0, 100, null);
            add("AblFreeRelease", "ABL-free: release time, scene gets darker (s per 4x change; darkening is always instant)", "LUT", "float", 1, 0, 5, null);
            add("AblFreeKnee", "ABL-free (mute): highlights start to be rolled off at this fraction of the allowed peak", "LUT", "float", 0.8, 0.3, 0.99, null);
            add("Dtm", "Dynamic tone mapping (experimental, histogram; runs before the other modes)", "Dynamic tone mapping", "bool", 0, 0, 1, null);
            add("DtmTarget", "DTM: compress the image to this peak (nits, 0 = display peak)", "Dynamic tone mapping", "float", 0, 0, 10000, null);
            add("DtmKnee", "DTM: levels below this fraction of the target are left untouched", "Dynamic tone mapping", "float", 0.6, 0.1, 0.95, null);
            add("DtmHist", "DTM: histogram weight (0 = plain compression, 1 = slope follows where the pixels are)", "Dynamic tone mapping", "float", 0.5, 0, 1, null);
            add("DtmPeakPct", "DTM: scene peak = this percentile of the frame (%)", "Dynamic tone mapping", "float", 99.9, 90, 100, null);
            add("DtmPeakMargin", "DTM: scene peak safety factor (the grid cells are averages)", "Dynamic tone mapping", "float", 1.5, 1, 4, null);
            add("DtmRelease", "DTM: scene peak release time (s)", "Dynamic tone mapping", "float", 1, 0, 5, null);
            add("DtmSmooth", "DTM: histogram smoothing time (s)", "Dynamic tone mapping", "float", 0.3, 0, 3, null);
            return l;
        }
    }
}
