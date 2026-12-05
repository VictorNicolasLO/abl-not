using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AblOverlay
{
    // ---- closed-loop verification: measured brightness with compensation ON versus the target ----
    sealed class VerifyPoint
    {
        public double Pct, Level, Bg, YOn, YOff, Sigma = 0.01, C, Pk; public int Color;
        public double EProf, ETotal, K, A; public string Class = "";
    }

    sealed class VerifyResult
    {
        public List<VerifyPoint> Points = new List<VerifyPoint>();
        public double WorstProf, MeanProf, WorstTotal, MeanTotal; public int Headroom, NoHeadroom;
        public bool Pass; public bool ModelMismatch; public string Summary = "";
    }

    static class Cal2Verify
    {
        public static double Interp(double[] w, double[] p, double pct)
        {
            if (pct <= w[0]) return p[0]; if (pct >= w[w.Length - 1]) return p[p.Length - 1];
            for (int i = 1; i < w.Length; i++) if (pct <= w[i]) { double t = Math.Log(pct / w[i - 1]) / Math.Log(w[i] / w[i - 1]); return p[i - 1] + (p[i] - p[i - 1]) * t; }
            return p[p.Length - 1];
        }

        // pts: YOn/YOff in nits, C/Pk = what the engine applied during the hold (telemetry)
        public static VerifyResult Evaluate(List<VerifyPoint> pts, double[] w, double[] p, IDictionary<string, double> extra, double[] chanW)
        {
            var res = new VerifyResult { Points = pts }; var model = Cal2Model.Make(w, p, extra); double D = model.DisplayPeak;
            double sp = 0, st = 0; int n = 0;
            foreach (var q in pts)
            {
                var tab = model.NitsTable(q.C, q.Pk); double F = Cal2Model.TableAt(tab, q.Level), fr = q.Pct / 100.0, cw = q.Color == 0 ? 1.0 : chanW[q.Color - 1];
                q.K = q.YOn / Math.Max(F, 1e-6);
                double load = fr * F * cw + (1 - fr) * Cal2Model.TableAt(tab, q.Bg) * 1.0;
                q.A = q.K * load;
                q.ETotal = Math.Log(Math.Max(q.YOn, 1e-6) / Math.Max(q.Level, 1e-6));
                q.EProf = Math.Log(Math.Max(D * q.K, 1e-6) / Math.Max(model.ProfileAt(q.A), 1e-6));
                bool noHead = F >= 0.97 * D || (q.Color == 0 && q.Level > 0.95 * Interp(w, p, q.Pct));
                q.Class = noHead ? "NoHeadroom" : Math.Abs(q.EProf) >= 0.03 ? "WrongProfile" : Math.Abs(q.ETotal) < 0.05 ? "OK" : "OK*";
                if (noHead) { res.NoHeadroom++; continue; }
                res.Headroom++; n++;
                res.WorstProf = Math.Max(res.WorstProf, Math.Abs(q.EProf)); res.WorstTotal = Math.Max(res.WorstTotal, Math.Abs(q.ETotal)); sp += Math.Abs(q.EProf); st += Math.Abs(q.ETotal);
            }
            if (n > 0) { res.MeanProf = sp / n; res.MeanTotal = st / n; }
            res.Pass = n > 0 && res.WorstProf < 0.03 && res.MeanProf < 0.015;
            // a limiter panel does not dim a 200 nit window at all: OFF stays flat where the gain model predicts a large drop
            var flat = pts.Where(q => q.Color == 0 && q.Level <= 250 && q.Pct >= 25 && q.YOff > 0 && q.YOff / q.Level > 0.95 && Interp(w, p, q.Pct) < 0.8 * q.Level).ToList();
            if (flat.Count >= 2) { res.ModelMismatch = true; res.Summary = "The panel does not dim the test windows the way the model expects (it looks like a hard limiter): refinement skipped."; }
            else res.Summary = (res.Pass ? "Pass: " : "Needs refinement: ") + "worst profile error " + (100 * (Math.Exp(res.WorstProf) - 1)).ToString("0.0", CultureInfo.InvariantCulture) + " %, mean " + (100 * (Math.Exp(res.MeanProf) - 1)).ToString("0.0", CultureInfo.InvariantCulture) + " % over " + res.Headroom + " scenes" + (res.NoHeadroom > 0 ? "; " + res.NoHeadroom + " scenes are beyond what the monitor can reach (expected)" : "") + ".";
            return res;
        }

        // one damped update of the profile peaks from the verification samples (new peaks, same windows)
        public static double[] Refine(VerifyResult r, double[] w, double[] p, IDictionary<string, double> extra, double[] chanW, double lambda = 0.85)
        {
            var model = Cal2Model.Make(w, p, extra); double D = model.DisplayPeak; int n = w.Length;
            var a = new double[n]; for (int i = 0; i < n; i++) a[i] = Math.Log(Math.Max(w[i] / 100.0 * p[i], 1.0));
            var num = new double[n]; var den = new double[n]; double om0 = 1.0 / (0.02 * 0.02);
            foreach (var q in r.Points)
            {
                if (q.Class == "NoHeadroom" || q.A <= 0) continue;
                double delta = Math.Log(Math.Max(D * q.K, 1e-6) / Math.Max(model.ProfileAt(q.A), 1e-6)), la = Math.Log(Math.Max(q.A, 1.0)), om = 1.0 / Math.Pow(Math.Max(q.Sigma, 0.005), 2);
                for (int i = 0; i < n; i++)
                {
                    double d = la - a[i], span = d >= 0 ? (i + 1 < n ? Math.Abs(a[i + 1] - a[i]) : 1.0) : (i > 0 ? Math.Abs(a[i] - a[i - 1]) : 1.0); span = Math.Max(span, 0.05);
                    double phi = Math.Max(0, 1 - Math.Abs(d) / span); if (phi <= 0) continue;
                    num[i] += phi * om * delta; den[i] += phi * om;
                }
            }
            var np = (double[])p.Clone();
            for (int i = 0; i < n; i++) np[i] = Math.Min(D, p[i] * Math.Exp(lambda * num[i] / (den[i] + om0)));
            // the peak can only fall with the window size: weighted pool-adjacent-violators, so nodes with more evidence move less
            var wt = new double[n]; for (int i = 0; i < n; i++) wt[i] = den[i] + om0;
            var vals = new List<double>(); var wts = new List<double>(); var cnts = new List<int>();
            for (int i = 0; i < n; i++)
            {
                vals.Add(np[i]); wts.Add(wt[i]); cnts.Add(1);
                while (vals.Count > 1 && vals[vals.Count - 1] > vals[vals.Count - 2])
                {
                    int k = vals.Count - 1; double ws = wts[k] + wts[k - 1], v = (vals[k] * wts[k] + vals[k - 1] * wts[k - 1]) / ws;
                    vals[k - 1] = v; wts[k - 1] = ws; cnts[k - 1] += cnts[k]; vals.RemoveAt(k); wts.RemoveAt(k); cnts.RemoveAt(k);
                }
            }
            int pos = 0; for (int g = 0; g < vals.Count; g++) for (int j = 0; j < cnts[g]; j++) np[pos++] = vals[g];
            return np;
        }
    }

    // ---- flicker / dynamics ----
    sealed class FlickerSpeed { public double Period, DipPct, OverPct, TExcPct, PerCycle, Fw, Score; }
    sealed class FlickerResult { public List<FlickerSpeed> Speeds = new List<FlickerSpeed>(); public double FS; }

    static class Cal2Flicker
    {
        // y: luminance of the fixed reference patch sampled every dt seconds; skip the first cycle; floorFw = flicker of a static hold (quadrature-subtracted)
        public static FlickerSpeed Score(double[] y, double dt, double period, double floorFw = 0)
        {
            int skip = (int)Math.Min(y.Length / 3, Math.Round(period / dt)), n = y.Length - skip; var d = new double[n];
            var s = new double[n]; Array.Copy(y, skip, s, 0, n); Array.Sort(s); double med = s[n / 2];
            for (int i = 0; i < n; i++) d[i] = Math.Log(Math.Max(y[skip + i], 1e-6) / Math.Max(med, 1e-6));
            var ds = (double[])d.Clone(); Array.Sort(ds);
            double lo = ds[(int)(0.01 * (n - 1))], hi = ds[(int)(0.99 * (n - 1))];
            var r = new FlickerSpeed { Period = period, DipPct = 100 * (1 - Math.Exp(Math.Min(0, lo))), OverPct = 100 * (Math.Exp(Math.Max(0, hi)) - 1) };
            int exc = 0, count = 0; bool inEx = false;
            for (int i = 0; i < n; i++)
            {
                double ad = Math.Abs(d[i]);
                if (ad > 0.02) exc++;
                if (!inEx && ad > 0.02) { inEx = true; count++; } else if (inEx && ad < 0.01) inEx = false;
            }
            r.TExcPct = 100.0 * exc / n; double cycles = Math.Max(1.0, n * dt / period); r.PerCycle = count / cycles;
            double mean = d.Average(), acc = 0;
            for (double f = 1; f <= 15.0001; f += 0.25)
            {
                double re = 0, im = 0, w = 2 * Math.PI * f * dt;
                for (int i = 0; i < n; i++) { double v = d[i] - mean; re += v * Math.Cos(w * i); im -= v * Math.Sin(w * i); }
                double amp = 2.0 / n * Math.Sqrt(re * re + im * im), W = (f / 8) * Math.Exp(1 - f / 8);
                // the programmed motion itself (the square growing and shrinking) is at f = 1/period and its harmonics: those are the signal under test, kept
                acc += (W * amp) * (W * amp);
            }
            r.Fw = Math.Sqrt(Math.Max(0, 100 * 100 * acc - floorFw * floorFw));
            r.Score = Math.Max(r.DipPct, r.OverPct) / 3.0 + r.Fw / 1.0 * 0.25 + 0.25 * r.PerCycle;
            return r;
        }

        public static FlickerResult Combine(List<FlickerSpeed> l) { var r = new FlickerResult { Speeds = l }; r.FS = l.Count == 0 ? 0 : l.Max(x => x.Score); return r; }

        // candidate temporal settings from the measured panel time constants (seconds) and the log-brightness swing of the test
        public static List<Dictionary<string, double>> Candidates(double tauAtt, double tauRel, double delta, Dictionary<string, double> current)
        {
            var l = new List<Dictionary<string, double>>(); l.Add(new Dictionary<string, double>(current));
            double ln4 = Math.Log(4), up = 1.5 * tauAtt * ln4 / Math.Max(delta, 0.2), dn = 1.5 * tauRel * ln4 / Math.Max(delta, 0.2);
            foreach (double s in new[] { 1.0, 0.6, 1.6 })
                l.Add(new Dictionary<string, double> { ["TauUp"] = up * s, ["TauDown"] = dn * s, ["LinearFollow"] = 1, ["AntiFlicker"] = 0 });
            l.Add(new Dictionary<string, double> { ["TauUp"] = up, ["TauDown"] = dn, ["LinearFollow"] = 1, ["AntiFlicker"] = 1, ["FlickerSwing"] = Math.Max(0.3, 0.7 * delta / 0.6931), ["FlickerCount"] = 3, ["FlickerWindow"] = 2.5, ["FlickerRelease"] = Math.Max(2, 2 * tauRel * ln4 / Math.Max(delta, 0.2)) });
            return l;
        }
        // best candidate, but only when it beats the current settings by more than 2 sigma of the repeat noise
        public static int Pick(double[] fs, double sigma) { int b = 0; for (int i = 1; i < fs.Length; i++) if (fs[i] < fs[b]) b = i; return fs[0] - fs[b] > 2 * sigma ? b : 0; }
    }

    // ---- channel weights from the colour sweeps: a colour window of area w loads the panel like a white window of area h*w ----
    static class Cal2Channels
    {
        static double Pw(double[] ws, double[] rel, double w)
        {
            if (w <= ws[0]) return rel[0]; if (w >= ws[ws.Length - 1]) return rel[rel.Length - 1];
            for (int i = 1; i < ws.Length; i++) if (w <= ws[i]) { double t = Math.Log(w / ws[i - 1]) / Math.Log(ws[i] / ws[i - 1]); return Math.Exp(Math.Log(Math.Max(rel[i - 1], 1e-6)) * (1 - t) + Math.Log(Math.Max(rel[i], 1e-6)) * t); }
            return rel[rel.Length - 1];
        }

        // ws: windows (%), relWhite: white sweep relative to its smallest window; relCol[c]: colour sweeps relative to their own smallest window (null = missing)
        public static double[] Fit(double[] ws, double[] relWhite, double[][] relCol, out double rms, List<string> notes)
        {
            rms = 0; var h = new double[3]; var known = new bool[3]; int cnt = 0; double se = 0; int sn = 0;
            for (int c = 0; c < 3; c++)
            {
                if (relCol[c] == null || relCol[c].Min() > 0.92) continue;
                double best = double.MaxValue, bh = 1;
                for (double lh = Math.Log(0.03); lh <= 0.0001; lh += 0.01)
                {
                    double hh = Math.Exp(lh), e = 0; int m = 0; double r0 = Pw(ws, relWhite, hh * ws[0]);
                    for (int i = 0; i < ws.Length; i++) { double mod = Pw(ws, relWhite, hh * ws[i]) / r0, d = Math.Log(Math.Max(relCol[c][i], 1e-6)) - Math.Log(Math.Max(mod, 1e-6)); e += d * d; m++; }
                    if (e < best) { best = e; bh = hh; se += e; }
                }
                h[c] = bh; known[c] = true; cnt++; se = best; sn = ws.Length; rms = Math.Max(rms, Math.Sqrt(best / Math.Max(sn, 1)));
            }
            if (cnt < 2) { notes?.Add("Not enough colour curves are limited by the ABL to fit channel weights."); return null; }
            double used = 0; for (int c = 0; c < 3; c++) if (known[c]) used += h[c];
            var wt = new double[3];
            if (cnt == 2) { int m = Array.IndexOf(known, false); double rest = Math.Max(0.02, 1 - used); h[m] = rest; used += rest; }
            for (int c = 0; c < 3; c++) wt[c] = h[c] / used;
            if (rms > 0.04) notes?.Add("The colour sweeps fit the power model only roughly (" + (100 * rms).ToString("0.0") + " % rms): the per-channel weights may be off.");
            return wt;
        }
    }
}
