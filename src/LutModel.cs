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

        public bool HybridOn { get { return P("HybridAmount", 0) > 0.0001; } }

        static double CC(double x, double gr, double D) { double L = x * gr; return L * (D + L / (gr * gr)) / (D + L); }

        // ColorControl curve for the gamma ramp (ramp acts on the PQ-encoded signal).
        // Hybrid (optional): pk = brightest channel of the frame; part of the gain is a linear lift, the curve handles the rest.
        public ushort[] BuildRamp(double curveLike, double pk)
        {
            double D = DisplayPeak, c = Math.Max(Math.Min(D + (curveLike - D) * P("CompStrength", 1), D), 1.0);
            double g = D / c, gl = 1.0;
            if (HybridOn && g > 1.0001)
            {
                gl = Math.Min(Math.Max(D / (Math.Max(pk, 1.0) * P("PeakMargin", 2.0)), 1.0), g);
                gl = 1.0 + (gl - 1.0) * Math.Min(1.0, P("HybridAmount", 0));
            }
            double gr = g / gl;
            double x0 = D / gl, xk = P("HybridKnee", 0.85) * x0, fk = 0, sk = 0, dl = 0, b = 0, sD = 0;
            bool shoulder = gl > 1.0001 && gr > 1.0001;
            if (shoulder)
            {
                double e = 0.002 * D; fk = CC(xk * gl, gr, D);
                sk = Math.Max((CC((xk + e) * gl, gr, D) - CC((xk - e) * gl, gr, D)) / (2 * e), 1e-3);
                dl = Math.Max(D - xk, 1e-3); double rm = Math.Max(D - fk, 1e-3);
                b = (sk * dl / rm - 1.0) / dl; sD = sk / ((1.0 + b * dl) * (1.0 + b * dl));
            }
            var ramp = new ushort[256];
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
                else f = CC(x * gl, gr, D);
                double Ld = Math.Min(10000, Math.Max(0, f));
                ramp[i] = (ushort)Math.Round(Math.Min(1.0, Math.Max(0.0, PqFromNits(Ld))) * 65535.0);
            }
            for (int i = 1; i < 256; i++) if (ramp[i] < ramp[i - 1]) ramp[i] = ramp[i - 1];
            return ramp;
        }

        const double m1 = 0.1593017578125, m2 = 78.84375, c1 = 0.8359375, c2 = 18.8515625, c3 = 18.6875;
        public static double PqToNits(double e) { double p = Math.Pow(Math.Max(e, 0), 1 / m2); return 10000 * Math.Pow(Math.Max(p - c1, 0) / (c2 - c3 * p), 1 / m1); }
        static double PqFromNits(double n) { double y = Math.Pow(Math.Max(n, 0) / 10000, m1); return Math.Pow((c1 + c2 * y) / (1 + c3 * y), m2); }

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
            add("ProfileInterp", "Profile interpolation", "Curve", "int", 0, 0, 1, new[] { "Smooth, extended (no clamping)", "Linear, clamped" });
            add("TailScale", "Extension strength beyond the profile", "Curve", "float", 1, 0, 2, null);
            add("MinCurveLike", "Lowest allowed peak (nits)", "Curve", "float", 120, 50, 500, null);
            add("CurveLikeOverride", "curve_like manual override (0 = automatic)", "Curve", "float", 0, 0, 1000, null);
            add("HybridAmount", "Linear share (0 = off, plain curve)", "Hybrid (linear + curve)", "float", 0, 0, 1, null);
            add("PeakMargin", "Peak margin (x)", "Hybrid (linear + curve)", "float", 2, 1, 4, null);
            add("HybridKnee", "Shoulder start (fraction of the linear range)", "Hybrid (linear + curve)", "float", 0.85, 0.5, 0.98, null);
            add("TauPeakRelease", "Peak release time (s)", "Hybrid (linear + curve)", "float", 0, 0, 8, null);
            add("EstimationMode", "Method", "Window estimation", "int", 0, 0, 3, new[] { "Mean brightness (stable)", "Area above thresholds", "Both (most restrictive)", "Equivalent window (mean/peak)" });
            add("Thr1", "Area threshold 1 (nits)", "Window estimation", "float", 250, 50, 2000, null);
            add("Thr2", "Area threshold 2 (nits)", "Window estimation", "float", 500, 50, 3000, null);
            add("TauUp", "Attack time, scene gets brighter (s)", "Temporal", "float", 0, 0, 3, null);
            add("TauDown", "Release time, scene gets darker (s)", "Temporal", "float", 0, 0, 5, null);
            add("LutSyncReadback", "Wait for each measurement (lowest latency)", "LUT", "bool", 1, 0, 1, null);
            add("LutPollNoWait", "Don't sleep between frames (busy-poll, uses a CPU core)", "LUT", "bool", 0, 0, 1, null);
            add("LutMaxHz", "Max ramp updates per second", "LUT", "float", 60, 1, 480, null);
            add("LutMinChange", "Skip ramp updates smaller than (nits)", "LUT", "float", 2, 0, 50, null);
            return l;
        }
    }
}
