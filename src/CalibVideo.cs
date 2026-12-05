using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AblOverlay
{
    // Video-style calibration: the PC plays a timed script of test patterns while the phone films the screen with a locked
    // exposure and reports one mean RGB value per frame. This file has the script, the analysis and a synthetic generator
    // for the self-test. No Windows dependencies.

    public class VideoStep
    {
        public int I;
        public double T, Dur;
        public string Kind = "black";     // black | sync | grey | hold | dyn
        public string Group = "";         // hold: white-peak, white-500, white-200, blue, red, green; dyn: up / down
        public double Pct, Nits;          // window size (% of the screen) and commanded level (0 = black)
        public int Color;                 // 0 white, 1 red, 2 green, 3 blue
        public double Settle;             // seconds at the start of a hold that are not measured
        // Calibration V2 additions
        public bool Comp;                 // compensation ON during this step (verify / flicker phases)
        public double Bg;                 // white background level (nits) around the window
        public int Exp;                   // exposure class (0 = base, 1 = 4x, 2 = 16x): the phone changes exposure in the black gap before
        public double Mul = 1;            // exposure multiplier of that class
        public string Params = "";        // "Name=value;Name=value" applied when the step starts ("restore" puts the user's values back)
        public double PctMax, Period;     // anim: the load square grows PctMin(Pct) <-> PctMax with this period (triangle)
        public double RefPct, RefLevel;   // anim: fixed reference patch in the centre
        public int ParamSet;              // flicker candidate index
    }

    public class VideoFrame { public double T, Exp, Iso = 100, R, G, B; public double Sat; }

    public class VideoResult
    {
        public string Error = "";
        public CalibResult Profile = new CalibResult();
        public ChannelFit Channels = new ChannelFit();
        public double TauAttack = double.NaN, TauRelease = double.NaN;   // seconds (time constant of the ABL gain)
        public double Delay = double.NaN;                                 // seconds before the gain starts moving
        public double ClockOffset, ClockDrift, SyncQuality;
        public double Linearity = double.NaN;
        public List<string> Notes = new List<string>();
        public VideoCtx Ctx;
    }

    public class VideoCtx { public Func<VideoStep, int, double> Steady; public double NitsPerS; public Func<VideoFrame, double> ScriptTime; public List<VideoFrame> Frames; public Func<VideoFrame, int, double> Sig; }

    public static class VideoScript
    {
        public static readonly int[] Barker13 = { 1, 1, 1, 1, 1, 0, 0, 1, 1, 0, 1, 0, 1 };
        public static readonly double[] DefaultWindows = { 0.5, 1, 2, 3, 5, 7, 10, 15, 20, 25, 35, 50, 65, 80, 100 };
        public const double SlotSec = 0.1, SyncPct = 2, SyncNits = 100, BlackBetween = 10;   // the ABL gain recovers slowly after a big window; black between sweeps lets it get back to 1

        public static List<VideoStep> Build(double peakNits, double[] windows = null, double holdSec = 2.5, int dynCycles = 3)
        {
            windows = windows ?? DefaultWindows;
            var L = new List<VideoStep>(); double t = 0;
            Action<VideoStep> add = s => { s.I = L.Count; s.T = t; L.Add(s); t += s.Dur; };
            Action<double> black = d => add(new VideoStep { Kind = "black", Dur = d });
            Action sync = () => { foreach (int on in Barker13) add(new VideoStep { Kind = "sync", Dur = SlotSec, Pct = SyncPct, Nits = on == 1 ? SyncNits : 0 }); };
            black(2.0); sync(); black(1.0);
            double[] greys = { 5, 10, 20, 40, 80, 120, 200, 300, 450, 600, 800, 1000 };
            foreach (double g in greys) if (g <= peakNits * 1.001) add(new VideoStep { Kind = "grey", Dur = 0.6, Pct = 2, Nits = g });
            black(BlackBetween);
            Action<string, double, int> sweep = (grp, nits, col) =>
            {
                foreach (double w in windows) add(new VideoStep { Kind = "hold", Group = grp, Dur = holdSec, Pct = w, Nits = nits, Color = col, Settle = Math.Min(1.2, holdSec * 0.5) });
                black(BlackBetween);
            };
            sweep("white-peak", peakNits, 0); sweep("white-500", Math.Min(500, peakNits), 0); sweep("white-200", 200, 0);
            for (int c = 0; c < dynCycles; c++)
            {
                add(new VideoStep { Kind = "dyn", Group = "down", Dur = 3, Pct = 2, Nits = peakNits });
                add(new VideoStep { Kind = "dyn", Group = "up", Dur = 4, Pct = 100, Nits = peakNits });
            }
            add(new VideoStep { Kind = "dyn", Group = "down", Dur = 5, Pct = 2, Nits = peakNits });
            black(BlackBetween);
            sweep("blue", peakNits, 3); sweep("red", peakNits, 1); sweep("green", peakNits, 2);
            sync(); black(1.0);
            return L;
        }

        public static double Total(List<VideoStep> s) { var l = s[s.Count - 1]; return l.T + l.Dur; }

        public static string ToJson(List<VideoStep> s)
        {
            var sb = new StringBuilder("{\"v\":1,\"steps\":[");
            for (int i = 0; i < s.Count; i++)
            {
                var x = s[i]; if (i > 0) sb.Append(',');
                sb.Append(string.Format(CultureInfo.InvariantCulture, "{{\"i\":{0},\"t\":{1:0.###},\"dur\":{2:0.###},\"kind\":\"{3}\",\"group\":\"{4}\",\"pct\":{5:0.###},\"nits\":{6:0.#},\"color\":{7}}}", x.I, x.T, x.Dur, x.Kind, x.Group, x.Pct, x.Nits, x.Color));
            }
            return sb.Append("]}").ToString();
        }
    }

    public static class VideoAnalyzer
    {
        static double Median(IList<double> v) { if (v.Count == 0) return double.NaN; var a = v.OrderBy(x => x).ToArray(); int n = a.Length; return n % 2 == 1 ? a[n / 2] : 0.5 * (a[n / 2 - 1] + a[n / 2]); }

        // fraction of [t0, t1] during which the sync burst starting at 'start' (script time) is on
        static double SyncModel(List<VideoStep> sc, int first, double t0, double t1)
        {
            double on = 0;
            for (int i = first; i < first + VideoScript.Barker13.Length; i++)
            {
                var s = sc[i]; if (s.Nits <= 0) continue;
                double a = Math.Max(t0, s.T), b = Math.Min(t1, s.T + s.Dur); if (b > a) on += b - a;
            }
            return on / Math.Max(1e-9, t1 - t0);
        }

        // best lag (script time = phone time + a) for one sync burst; returns correlation
        static double FindLag(List<VideoFrame> fr, List<double> sig, List<VideoStep> sc, int first, double a0, out double lag)
        {
            double t0 = sc[first].T - 0.5, t1 = sc[first + 12].T + 1.0;
            double best = -2; lag = 0;
            for (double l = -0.4; l <= 0.4001; l += 0.002)
            {
                var xs = new List<double>(); var ys = new List<double>();
                for (int i = 0; i < fr.Count; i++)
                {
                    double ts = fr[i].T + a0 + l;
                    if (ts < t0 || ts > t1) continue;
                    xs.Add(sig[i]); ys.Add(SyncModel(sc, first, ts, ts + fr[i].Exp));
                }
                if (xs.Count < 20) continue;
                double mx = xs.Average(), my = ys.Average(), sxy = 0, sxx = 0, syy = 0;
                for (int i = 0; i < xs.Count; i++) { sxy += (xs[i] - mx) * (ys[i] - my); sxx += (xs[i] - mx) * (xs[i] - mx); syy += (ys[i] - my) * (ys[i] - my); }
                double r = sxy / Math.Sqrt(Math.Max(1e-18, sxx * syy));
                if (r > best) { best = r; lag = l; }
            }
            return best;
        }

        // y = yInf + (y0-yInf)*e(t), e = 1 before t0+d, exp(-(t-t0-d)/tau) after; grid over d and tau, LS for y0 and yInf
        public static bool FitStep(List<double> ts, List<double> ys, double t0, double frame, out double tau, out double delay, out double rms, out double amp, out double yInf)
        {
            yInf = tau = delay = rms = amp = double.NaN; int n = ts.Count; if (n < 12) return false;
            double bestSse = double.MaxValue;
            for (double d = 0; d <= 0.4001; d += 0.01)
                for (int k = 0; k < 70; k++)
                {
                    double ta = 0.01 * Math.Pow(2000, k / 69.0);
                    double s11 = 0, s12 = 0, s22 = 0, b1 = 0, b2 = 0;
                    for (int i = 0; i < n; i++)
                    {
                        double e = ts[i] < t0 + d ? 1 : Math.Exp(-(ts[i] - t0 - d) / ta), f = 1 - e;
                        s11 += e * e; s12 += e * f; s22 += f * f; b1 += e * ys[i]; b2 += f * ys[i];
                    }
                    double det = s11 * s22 - s12 * s12; if (det < 1e-12) continue;
                    double y0 = (b1 * s22 - b2 * s12) / det, yi = (b2 * s11 - b1 * s12) / det, sse = 0;
                    for (int i = 0; i < n; i++)
                    {
                        double e = ts[i] < t0 + d ? 1 : Math.Exp(-(ts[i] - t0 - d) / ta), r = ys[i] - (y0 * e + yi * (1 - e)); sse += r * r;
                    }
                    if (sse < bestSse) { bestSse = sse; tau = ta; delay = d; rms = Math.Sqrt(sse / n); amp = yi - y0; yInf = yi; }
                }
            return bestSse < double.MaxValue;
        }

        public static VideoResult Analyze(List<VideoStep> sc, List<VideoFrame> fr, double coarseOffset)
        {
            var res = new VideoResult(); var N = res.Notes;
            if (fr.Count < 100) { res.Error = "Too few video frames (" + fr.Count + ")."; return res; }
            fr = fr.OrderBy(f => f.T).ToList();
            { int satN = fr.Count(f => f.G >= 4000 || f.R >= 4000); if (satN > 0.2 * fr.Count) { res.Error = "The camera image was saturated in " + (100 * satN / fr.Count) + " % of the frames (exposure " + (Median(fr.Select(f => f.Exp / 1e6).ToList())).ToString("0.#") + " ms is too long). The exposure is set from a small bright window at the start of the run: keep the room dark, aim at the centre of the screen, and run again."; return res; } }
            double frameDt = Median(Enumerable.Range(1, fr.Count - 1).Select(i => fr[i].T - fr[i - 1].T).ToList());
            int sync1 = sc.FindIndex(s => s.Kind == "sync"), sync2 = sc.FindLastIndex(s => s.Kind == "sync") - 12;
            if (sync1 < 0 || sync2 <= sync1) { res.Error = "Script has no sync bursts."; return res; }

            // dark level: the first black slot (script time 0.3 .. 1.9 s) with the coarse clock
            var dk = new double[3][]; for (int c = 0; c < 3; c++) dk[c] = new double[0];
            var dkl = new List<double>[] { new List<double>(), new List<double>(), new List<double>() };
            foreach (var f in fr) { double ts = f.T + coarseOffset; if (ts > 0.3 && ts < 1.6) { dkl[0].Add(f.R); dkl[1].Add(f.G); dkl[2].Add(f.B); } }
            if (dkl[1].Count < 5) { res.Error = "The recording does not cover the first black slot."; return res; }
            double[] dark = { Median(dkl[0]), Median(dkl[1]), Median(dkl[2]) };
            Func<VideoFrame, int, double> sig = (f, c) => ((c == 0 ? f.R : c == 1 ? f.G : f.B) - dark[c]) / (f.Exp * f.Iso / 100.0);
            var g = fr.Select(f => sig(f, 1)).ToList();

            // clock: fine lag for both bursts
            double l1, l2; double q1 = FindLag(fr, g, sc, sync1, coarseOffset, out l1), q2 = FindLag(fr, g, sc, sync2, coarseOffset, out l2);
            res.SyncQuality = Math.Min(q1, q2);
            double covered = fr[fr.Count - 1].T + coarseOffset, scriptEnd = VideoScript.Total(sc);
            if (q1 >= 0.85 && q2 < 0.85 && covered < sc[sync2].T + 14)
            {   // the recording ended before the closing sync burst: continue with the opening burst alone (no drift correction)
                N.Add("The recording stopped at " + covered.ToString("0") + " s of " + scriptEnd.ToString("0") + " s, before the closing sync flashes; using the opening ones only (clock drift not corrected).");
                l2 = l1; q2 = q1; sync2 = -1;
            }
            else if (q1 >= 0.85 && q2 < 0.85)
            {   // the closing burst was not recognised although the recording covers it: trust the opening one (clocks drift by only a few ppm)
                N.Add("The closing sync flashes were not recognised (match " + q2.ToString("0.00") + "); using the opening ones only (clock drift not corrected). Recording covered " + covered.ToString("0") + " s of " + scriptEnd.ToString("0") + " s.");
                l2 = l1; q2 = q1; sync2 = -1;
            }
            if (q1 < 0.85 || q2 < 0.85) { res.Error = "Could not find the sync flashes in the video (match " + q1.ToString("0.00") + " / " + q2.ToString("0.00") + "; recording covered " + covered.ToString("0") + " s of " + scriptEnd.ToString("0") + " s). Is the screen in view?"; return res; }
            double c1 = sc[sync1].T + 0.65, c2 = sync2 >= 0 ? sc[sync2].T + 0.65 : c1 + 100;           // burst centres in script time
            double p1 = c1 - coarseOffset - l1, p2 = c2 - coarseOffset - l2;   // the same instants in phone time
            double k = (c2 - c1) / (p2 - p1), a = c1 - k * p1;
            res.ClockOffset = a; res.ClockDrift = k - 1;
            if (Math.Abs(k - 1) > 5e-4) { res.Error = "The phone and PC clocks drift by " + ((k - 1) * 1e6).ToString("0") + " ppm; run again."; return res; }
            N.Add("clock offset " + (a * 1000).ToString("0") + " ms, drift " + ((k - 1) * 1e6).ToString("0") + " ppm, sync match " + res.SyncQuality.ToString("0.00"));
            Func<VideoFrame, double> st = f => a + k * f.T;
            // exposure classes: a 2 % / 200 nit link patch is shown in every class; its level (per second of exposure) ties the classes together
            var scale = new Dictionary<int, double>();
            {
                var lv = new Dictionary<int, List<double>>();
                foreach (var ls in sc.Where(x => x.Kind == "link"))
                {
                    var v = new List<double>();
                    foreach (var f in fr) { double ts = st(f); if (ts >= ls.T + 0.25 && ts + f.Exp <= ls.T + ls.Dur - 0.03) v.Add(sig(f, 1)); }
                    if (v.Count >= 3) { if (!lv.ContainsKey(ls.Exp)) lv[ls.Exp] = new List<double>(); lv[ls.Exp].AddRange(v); }
                }
                if (lv.ContainsKey(0)) { double r0 = Median(lv[0]); foreach (var kv in lv) { double sc1 = Median(kv.Value) / r0; scale[kv.Key] = sc1; if (kv.Key > 0) N.Add("exposure class " + kv.Key + " scale " + sc1.ToString("0.000") + (Math.Abs(Math.Log(sc1)) > 0.1 ? " (the camera does not follow the exposure change exactly)" : "")); } }
            }
            var stepT = sc.Select(x => x.T).ToArray();
            Func<double, int> expAt = t => { int lo = 0, hi = sc.Count - 1; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (stepT[mid] <= t) lo = mid; else hi = mid - 1; } return sc[lo].Exp; };
            Func<VideoFrame, int, double> sigS = (f, c) => { double v = sig(f, c); return scale.TryGetValue(expAt(st(f)), out double q) && q > 0 ? v / q : v; };

            // steady value of a hold: median of the frames fully inside its measured part
            Func<VideoStep, int, double> steady = (s, c) =>
            {
                var v = new List<double>(); var vv = new List<double>();
                double t0 = s.T + s.Settle, t1 = s.T + s.Dur - 0.03;
                foreach (var f in fr) { double ts = st(f); if (ts >= t0 && ts + f.Exp <= t1) { v.Add(sigS(f, c)); } }
                if (v.Count < 4) return double.NaN;
                int h = v.Count / 2; double m1 = Median(v.Take(h).ToList()), m2 = Median(v.Skip(h).ToList()), m = Median(v);
                double mad = 1.4826 * Median(v.Select(x => Math.Abs(x - m)).ToList()), se = mad / Math.Sqrt(Math.Max(1, h)) * 1.6;
                if (m > 0 && Math.Abs(m1 - m2) / m > 0.015 && Math.Abs(m1 - m2) > 4 * se)
                {   // still settling: take the value the exponential is heading to
                    var tt = new List<double>(); var yy = new List<double>();
                    foreach (var f in fr) { double ts = st(f); if (ts >= s.T + 0.05 && ts + f.Exp <= s.T + s.Dur - 0.03) { tt.Add(ts); yy.Add(sigS(f, c)); } }
                    if (FitStep(tt, yy, s.T, 0.0167, out double ta, out double dd, out double rr, out double aa, out double yinf) && ta < s.Dur * 0.6 && Math.Abs(yinf - m) / m < 0.25) m = yinf;
                }
                if (m > 0 && Math.Abs(m1 - m2) / m > 0.03 && Math.Abs(m1 - m2) > 4 * se) N.Add(s.Group + " " + s.Pct.ToString("0.#") + " %: not settled (" + (100 * Math.Abs(m1 - m2) / m).ToString("0.0") + " % drift)");
                return m;
            };
            Func<string, int, List<VideoStep>> holds = (grp, c) => sc.Where(s => s.Kind == "hold" && s.Group == grp).ToList();
            var sat = fr.Where(f => f.Sat > 0.005).Count(); if (sat > fr.Count * 0.02) N.Add("Warning: " + sat + " frames have clipped pixels; lower the exposure.");

            // linearity from the grey steps
            var gs = sc.Where(s => s.Kind == "grey").ToList(); var lx = new List<double>(); var ly = new List<double>(); double gmax = 0;
            foreach (var s in gs) { double v = steady2(s); if (v > gmax) gmax = v; }
            foreach (var s in gs) { double v = steady2(s); if (v > 0.03 * gmax && v < 0.7 * gmax) { lx.Add(Math.Log(s.Nits)); ly.Add(Math.Log(v)); } }
            double steady2(VideoStep s)
            {
                var v = new List<double>(); double t0 = s.T + 0.2, t1 = s.T + s.Dur - 0.03;
                foreach (var f in fr) { double ts = st(f); if (ts >= t0 && ts + f.Exp <= t1) v.Add(sigS(f, 1)); }
                return v.Count >= 3 ? Median(v) : double.NaN;
            }
            if (lx.Count >= 4)
            {
                double mx = lx.Average(), my = ly.Average(), sxy = 0, sxx = 0;
                for (int i = 0; i < lx.Count; i++) { sxy += (lx[i] - mx) * (ly[i] - my); sxx += (lx[i] - mx) * (lx[i] - mx); }
                res.Linearity = sxy / sxx;
                N.Add("linearity (log-log slope of the grey steps) " + res.Linearity.ToString("0.000"));
                if (Math.Abs(res.Linearity - 1) > 0.1) N.Add("Warning: the camera or the display is not linear here (slope " + res.Linearity.ToString("0.00") + "); the numbers are less reliable.");
            }
            else N.Add("Warning: too few usable grey steps to check linearity.");

            // peak profile
            var hp = holds("white-peak", 0); var h2 = holds("white-200", 0); var h5 = holds("white-500", 0);
            if (hp.Count < 5) { res.Error = "The script has no white peak sweep."; return res; }
            var ws = hp.Select(s => s.Pct).ToArray(); var sp = hp.Select(s => steady(s, 1)).ToArray();
            if (double.IsNaN(sp[0]) || sp[0] <= 0) { res.Error = "No usable frames in the smallest peak window."; return res; }
            double ref0 = sp[0]; var rel = new double[ws.Length]; double runmin = 1;
            for (int i = 0; i < ws.Length; i++)
            {
                double r = double.IsNaN(sp[i]) ? runmin : sp[i] / ref0; if (r > runmin + 0.02) N.Add("Warning: brightness rises with window size at " + ws[i] + " % (" + r.ToString("0.00") + ").");
                runmin = Math.Min(runmin, r); rel[i] = runmin;
            }
            double s200 = h2.Count > 0 ? steady(h2[0], 1) : double.NaN, s500 = h5.Count > 0 ? steady(h5[0], 1) : double.NaN;
            double n0 = double.NaN;
            if (!double.IsNaN(s200) && s200 > 0) n0 = 200 * ref0 / s200;
            double n0b = !double.IsNaN(s500) && s500 > 0 ? 500 * ref0 / s500 : double.NaN;
            if (double.IsNaN(n0)) { res.Error = "No usable 200 nit reference."; return res; }
            if (!double.IsNaN(n0b) && n0 > 600 && Math.Abs(n0b - n0) / n0 > 0.08) N.Add("Warning: the 200 and 500 nit references disagree (" + n0.ToString("0") + " vs " + n0b.ToString("0") + " nits at " + ws[0] + " %).");
            res.Ctx = new VideoCtx { Steady = steady, NitsPerS = 200.0 / s200, ScriptTime = st, Frames = fr, Sig = sigS };
            N.Add("smallest window peak " + n0.ToString("0") + " nits");
            for (int i = 0; i < ws.Length; i++) res.Profile.Points.Add(new CalibPoint { Pct = ws[i], Rel = rel[i], Nits = n0 * rel[i], Measured = n0 * rel[i] });
            res.Profile.Windows = ws; res.Profile.Notes.AddRange(N);

            // channels: colour sweeps relative to themselves
            var rc = new double[3][]; var colGrp = new[] { "red", "green", "blue" }; bool[] have = new bool[3];
            for (int c = 0; c < 3; c++)
            {
                var hc = holds(colGrp[c], c); if (hc.Count != ws.Length) continue;
                var v = hc.Select(s => steady(s, c)).ToArray(); if (double.IsNaN(v[0]) || v[0] <= 0) continue;
                rc[c] = v.Select(x => x / v[0]).ToArray(); have[c] = true;
            }
            var wts = new double[3]; double[] frac = { double.NaN, double.NaN, double.NaN }; double raw = 0;
            for (int c = 0; c < 3; c++)
            {
                if (!have[c]) continue; var q = new List<double>();
                for (int i = 0; i < ws.Length; i++) if (rc[c][i] < 0.92 && rel[i] < 0.92 && rc[c][i] > 0.02) q.Add(rel[i] / rc[c][i]);
                if (q.Count >= 2) frac[c] = Math.Min(1, Median(q));
                else N.Add(colGrp[c] + ": never limited by ABL in this test (low power channel).");
            }
            int known = frac.Count(x => !double.IsNaN(x));
            if (known == 3) { raw = frac.Sum(); }
            else if (known == 2) { int m = Array.FindIndex(frac, double.IsNaN); frac[m] = Math.Max(0.02, 1 - frac.Where(x => !double.IsNaN(x)).Sum()); raw = frac.Sum(); }
            if (known >= 2)
            {
                double sum = frac.Sum(); for (int c = 0; c < 3; c++) wts[c] = frac[c] / sum;
                res.Channels.Weights = wts; res.Channels.RawSum = raw;
                if (raw < 0.7 || raw > 1.4) res.Channels.Notes.Add("The channel fractions add up to " + raw.ToString("0.00") + "; the power model fits poorly.");
                N.Add("channel weights R " + wts[0].ToString("0.00") + " G " + wts[1].ToString("0.00") + " B " + wts[2].ToString("0.00"));
            }
            else { res.Channels.Error = "Not enough colour data."; N.Add("Channel weights: not enough limited colour windows."); }

            // dynamics: the 2 % -> 100 % steps (gain falls) and the 100 % -> 2 % steps (gain recovers)
            var taus = new Dictionary<string, List<double>> { ["up"] = new List<double>(), ["down"] = new List<double>() }; var dl = new List<double>();
            foreach (var s in sc.Where(x => x.Kind == "dyn"))
            {
                var ts = new List<double>(); var ys = new List<double>();
                foreach (var f in fr) { double t = st(f); if (t >= s.T + 0.05 && t + f.Exp <= s.T + s.Dur - 0.02) { ts.Add(t); ys.Add(sigS(f, 1)); } }
                if (s.Group == "down" && s.Dur < 4) continue;   // the 2 % holds before a rise are only the starting level
                if (FitStep(ts, ys, s.T, frameDt, out double tau, out double dly, out double rms, out double amp, out double yinf))
                {
                    double noise = rms; if (Math.Abs(amp) < 5 * noise || tau < 2 * frameDt) continue;
                    taus[s.Group].Add(tau); dl.Add(dly);
                }
            }
            if (taus["up"].Count > 0) { res.TauAttack = Median(taus["up"]); N.Add("ABL attack (brightness falling) time constant " + res.TauAttack.ToString("0.00") + " s (" + taus["up"].Count + " runs)"); }
            else N.Add("ABL attack time: no clear transient found.");
            if (taus["down"].Count > 0) { res.TauRelease = Median(taus["down"]); N.Add("ABL release (brightness recovering) time constant " + res.TauRelease.ToString("0.00") + " s (" + taus["down"].Count + " runs)"); }
            else N.Add("ABL release time: no clear transient found.");
            if (dl.Count > 0) res.Delay = Median(dl);
            if (!double.IsNaN(res.TauRelease) && res.TauRelease * 3 > VideoScript.BlackBetween) N.Add("Warning: the ABL recovers slowly (" + res.TauRelease.ToString("0.0") + " s); the black pauses between sweeps may be too short and the first points of each sweep read a little low.");
            return res;
        }
    }

    public static class VideoIO
    {
        public static List<VideoFrame> ParseCsv(string text)
        {
            var l = new List<VideoFrame>();
            foreach (var line in text.Split('\n'))
            {
                var p = line.Trim().Split(',');
                if (p.Length < 6) continue;
                var v = new double[7]; bool ok = true;
                for (int i = 0; i < 7 && i < p.Length; i++) if (!double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) { ok = false; break; }
                if (!ok) continue;
                l.Add(new VideoFrame { T = v[0] / 1e9, Exp = v[1] / 1e9, Iso = v[2] > 0 ? v[2] : 100, R = v[3], G = v[4], B = v[5], Sat = v[6] });
            }
            return l;
        }

        public static string ToJson(VideoResult r)
        {
            var d = new Dictionary<string, object>
            {
                ["error"] = r.Error, ["notes"] = r.Notes, ["tauAttack"] = double.IsNaN(r.TauAttack) ? (object)null : r.TauAttack, ["tauRelease"] = double.IsNaN(r.TauRelease) ? (object)null : r.TauRelease,
                ["windows"] = r.Profile.Points.Select(p => p.Pct).ToArray(), ["nits"] = r.Profile.Points.Select(p => Math.Round(p.Nits, 1)).ToArray(),
                ["weights"] = r.Channels.Error.Length == 0 ? r.Channels.Weights : null
            };
            return System.Text.Json.JsonSerializer.Serialize(d, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        }

        public static bool IsVideoFolder(string dir) { try { return System.IO.File.Exists(System.IO.Path.Combine(dir, "video.json")); } catch { return false; } }

        // result of a video run as the calibration window shows it; Weights is null when the colour sweeps did not give any
        public static CalibResult Load(string dir, out double[] weights, out double tauAtt, out double tauRel)
        {
            var res = new CalibResult(); weights = null; tauAtt = tauRel = double.NaN;
            try
            {
                using (var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "video.json"))))
                {
                    var r = doc.RootElement;
                    if (r.TryGetProperty("error", out var e) && e.GetString().Length > 0) { res.Error = e.GetString(); return res; }
                    var w = r.GetProperty("windows").EnumerateArray().Select(x => x.GetDouble()).ToArray(); var n = r.GetProperty("nits").EnumerateArray().Select(x => x.GetDouble()).ToArray();
                    for (int i = 0; i < w.Length && i < n.Length; i++) res.Points.Add(new CalibPoint { Pct = w[i], Nits = n[i], Measured = n[i], Rel = n[i] / n[0] });
                    res.Windows = w;
                    foreach (var x in r.GetProperty("notes").EnumerateArray()) res.Notes.Add(x.GetString());
                    if (r.TryGetProperty("weights", out var wt) && wt.ValueKind == System.Text.Json.JsonValueKind.Array) weights = wt.EnumerateArray().Select(x => x.GetDouble()).ToArray();
                    if (r.TryGetProperty("tauAttack", out var ta) && ta.ValueKind == System.Text.Json.JsonValueKind.Number) tauAtt = ta.GetDouble();
                    if (r.TryGetProperty("tauRelease", out var tr) && tr.ValueKind == System.Text.Json.JsonValueKind.Number) tauRel = tr.GetDouble();
                }
            }
            catch (Exception ex) { res.Error = "video.json: " + ex.Message; }
            return res;
        }
    }

    // Synthetic panel + camera + clock, for the self test
    public static class VideoSynth
    {
        public class Opt
        {
            public int Seed = 1; public double FPS = 60, Exp = 1.0 / 60, ClockOff = 0.137, Drift = 120e-6, Drop = 0.02, Noise = 0.004;
            public double TauAtt = 0.45, TauRel = 2.2, Peak = 1000; public bool NoSync, Clip; public double[] W = { 0.4, 0.45, 0.15 };
        }

        public static double PanelLimit(double pct, double peak) { return peak * Math.Min(1, Math.Pow(Math.Max(pct, 2) / 2.0, -0.35)); }

        public static List<VideoFrame> Make(List<VideoStep> sc, Opt o, out double coarse)
        {
            var rnd = new Random(o.Seed); double total = VideoScript.Total(sc);
            double dt = 0.001; int n = (int)(total / dt) + 1; var y = new double[3][]; for (int c = 0; c < 3; c++) y[c] = new double[n];
            double g = 1;
            for (int i = 0; i < n; i++)
            {
                double t = i * dt; var s = sc.LastOrDefault(x => x.T <= t) ?? sc[0];
                double tgt = 1, L = s.Nits;
                if (L > 0 && s.Kind != "sync")
                {
                    double lim = PanelLimit(s.Pct, o.Peak);
                    if (s.Color == 0) tgt = Math.Min(1, lim / L); else tgt = Math.Min(1, lim / o.W[s.Color - 1] / L);
                }
                double tau = tgt < g ? o.TauAtt : o.TauRel; g += (tgt - g) * (1 - Math.Exp(-dt / tau)); if (Math.Abs(tgt - g) < 1e-9) g = tgt;
                double lum = L * (s.Kind == "sync" ? 1 : g);
                if (s.Color == 0 || s.Kind == "sync" || s.Kind == "grey" || s.Kind == "dyn") { y[0][i] = lum * 0.95; y[1][i] = lum; y[2][i] = lum * 0.8; }
                else { int c = s.Color - 1; double[] x = new double[3]; x[c] = lum; for (int q = 0; q < 3; q++) y[q][i] = q == c ? lum : 0.04 * lum; }
            }
            double gain = (o.Clip ? 1.6 : 0.8) * 1023 / (o.Peak * o.Exp);
            var fr = new List<VideoFrame>(); double tp = 0;
            coarse = o.ClockOff - 0.12;
            for (double tph = -1; ; tph += 1.0 / o.FPS)
            {
                double ts = o.ClockOff + tph * (1 + o.Drift); if (ts + o.Exp >= total) break; if (ts < 0) continue;
                if (rnd.NextDouble() < o.Drop) continue;
                var f = new VideoFrame { T = tph, Exp = o.Exp, Iso = 100 };
                double[] v = new double[3];
                for (int c = 0; c < 3; c++)
                {
                    int i0 = (int)(ts / dt), i1 = Math.Min(n - 1, (int)((ts + o.Exp) / dt)); double a = 0; for (int i = i0; i <= i1; i++) a += y[c][i]; a /= (i1 - i0 + 1);
                    double val = 64 + gain * o.Exp * a; val += (rnd.NextDouble() + rnd.NextDouble() + rnd.NextDouble() - 1.5) * 2 * o.Noise * 1023;
                    if (val > 1023) { val = 1023; f.Sat = 0.5; }
                    v[c] = val;
                }
                f.R = v[0]; f.G = v[1]; f.B = v[2]; fr.Add(f);
            }
            if (o.NoSync) foreach (var f in fr) { f.R = 64 + rnd.NextDouble() * 5; f.G = 64 + rnd.NextDouble() * 5; f.B = 64 + rnd.NextDouble() * 5; }
            return fr;
        }
    }
}
