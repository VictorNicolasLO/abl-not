using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AblOverlay
{
    // Adaptive calibration: the PC decides which window size the phone photographs next.
    // Start with a few seed windows; for every gap between two measured windows predict the middle with the same interpolation the
    // profile uses (PCHIP in log(window)), measure it, and split further only where the prediction was off.
    // Pure logic (no Windows / file access) so it can be tested with synthetic data. All public methods are thread safe.
    public sealed class AdaptivePlanner
    {
        public static readonly double[] DefaultSeeds = { 1, 2, 5, 10, 25, 50, 100 };
        public enum Rule { Bends, Step, Both, Budget }   // split a gap when the measured middle breaks the interpolation (Bends), when its ends differ by more than Step (Step), or either

        public class Job
        {
            public int Id; public string Action = "window";   // dark | window
            public double Pct; public int Tries; public bool Seed, Repeat, Captured;
            public double GapA, GapB; public bool Mandatory; public long CapturedAt;
            public double ExpScale = 1;                          // retry hint: <1 the last shot was clipped, >1 it was too dark
            public string Note = "";
        }
        public class Reply { public string Action = "wait"; public Job Job; }
        class Gap { public double A, B, Score; public bool Mandatory; }

        public Func<long> Clock = () => Environment.TickCount64;   // milliseconds
        public long LeaseMs = 150000;                                // a photo that was captured but never analysed (upload lost) is asked for again after this
        public Rule Method = Rule.Both; public double StepLn = Math.Log(1.15);   // Step: neighbouring windows differing by more than this (ln of the ratio) are split
        public double Tol = 0.02, MinRatio = 1.32, MandatoryRatio = 1.8, MaxGap = 3.3; public int Cap = 40;
        public double Sigma = 0.004;                              // photo noise, from the repeated window
        public readonly List<string> Notes = new List<string>();
        readonly object lk = new object();
        readonly double[] seeds;
        int nextSeed, nextId = 1; bool darkIssued, darkDone, repeatIssued, finishing, noDark;
        double repeatPct;
        readonly SortedDictionary<double, List<double>> samples = new SortedDictionary<double, List<double>>();
        readonly List<Gap> gaps = new List<Gap>();
        readonly Dictionary<int, Job> open = new Dictionary<int, Job>();
        readonly List<Job> retry = new List<Job>();
        readonly Dictionary<double, double> errAt = new Dictionary<double, double>();
        readonly HashSet<int> seedGapMade = new HashSet<int>();
        readonly HashSet<int> seen = new HashSet<int>();
        readonly HashSet<double> failed = new HashSet<double>();   // windows that could not be photographed usably (Budget does not queue them again)

        // stepPct: 15 = windows whose values differ by more than 15 % are split (Step / Both)
        public AdaptivePlanner(double[] seedList = null, double tol = 0.02, int cap = 40, Rule rule = Rule.Both, double stepPct = 15)
        {
            Method = rule; StepLn = Math.Log(1 + Math.Max(0.01, Math.Min(100, stepPct)) / 100.0);
            var s = new List<double>(seedList != null && seedList.Length >= 2 ? seedList : (rule == Rule.Step ? new[] { 1.0, 100.0 } : rule == Rule.Budget ? new[] { 1.0, 3.16, 10.0, 31.62, 100.0 } : DefaultSeeds)); s.Sort();
            if (rule == Rule.Budget) MinRatio = 1.15;
            seeds = s.ToArray(); Tol = tol; Cap = Math.Max(seeds.Length + 2, cap);
            double bd = 1e9; foreach (double v in seeds) if (Math.Abs(Math.Log(v / 10)) <= bd) { bd = Math.Abs(Math.Log(v / 10)); repeatPct = v; }   // the seed nearest 10 % (the later one on a tie)
        }
        bool UseBends { get { return Method == Rule.Bends || Method == Rule.Both; } }
        bool UseStep { get { return Method == Rule.Step || Method == Rule.Both; } }

        public double EffTol { get { return Tol; } }   // exactly what the user set (photo noise is only reported)

        // number of distinct windows measured so far
        public int Done { get { lock (lk) return samples.Count; } }
        public bool Finishing { get { lock (lk) return finishing; } }

        public int Planned
        {
            get
            {
                lock (lk)
                {
                    int total = samples.Count + open.Count + retry.Count + gaps.Count + (seeds.Length - nextSeed) + (repeatIssued ? 0 : 1);
                    if (Method == Rule.Budget) foreach (var bg in BudgetGaps()) if (bg.Score > Tol) total++;
                    if (Method != Rule.Budget) for (int i = 0; i + 1 < seeds.Length; i++) if (!seedGapMade.Contains(i) && seeds[i + 1] / seeds[i] > MandatoryRatio) total++;
                    return Math.Min(Cap, Math.Max(total, samples.Count));
                }
            }
        }

        public void Finish() { lock (lk) { finishing = true; gaps.Clear(); retry.Clear(); } }

        // The job the phone should do now (the same open job again if it has not reported it as captured).
        public Reply Next()
        {
            lock (lk)
            {
                foreach (var j in open.Values) if (j.Captured && Clock() - j.CapturedAt > LeaseMs) j.Captured = false;
                foreach (var j in open.Values) if (!j.Captured) return new Reply { Action = j.Action, Job = j };
                if (finishing) return new Reply { Action = open.Count == 0 ? "done" : "wait" };
                if (!darkIssued) { darkIssued = true; return Issue(new Job { Action = "dark" }); }
                if (retry.Count > 0) { var rj = retry[0]; retry.RemoveAt(0); return Issue(rj); }
                if (nextSeed < seeds.Length) { double p = seeds[nextSeed++]; return Issue(new Job { Pct = p, Seed = true }); }
                if (!repeatIssued && repeatPct > 0) { repeatIssued = true; return Issue(new Job { Pct = repeatPct, Repeat = true }); }
                if (samples.Count + CountOpenWindows() < Cap)
                {
                    if (Method == Rule.Budget) { var bj = PickBudget(); if (bj != null) return Issue(bj); }
                    Gap best = null;
                    foreach (var g in gaps) if (best == null || Better(g, best)) best = g;
                    if (best != null)
                    {
                        gaps.Remove(best);
                        double m = Math.Round(Math.Sqrt(best.A * best.B), 2);
                        if (m > best.A && m < best.B && !samples.ContainsKey(m))
                            return Issue(new Job { Pct = m, GapA = best.A, GapB = best.B, Mandatory = best.Mandatory });
                        return Next2();
                    }
                }
                return new Reply { Action = open.Count > 0 ? "wait" : "done" };
            }
        }
        Reply Next2() { lock (lk) return Next(); }   // a gap that cannot be split (rounding) was dropped: look again

        // Error budget: estimated interpolation error of every neighbouring pair of measured windows from the curvature at its ends
        // (h^2/8 * second derivative in ln(window), taken on ln(value) and on the relative value, the larger one); pairs wider than MaxGap come first.
        List<Gap> BudgetGaps()
        {
            var res = new List<Gap>();
            var w = new List<double>(); var v = new List<double>();
            foreach (var kv in samples) if (kv.Value.Count > 0) { w.Add(kv.Key); v.Add(Geo(kv.Value)); }
            int n = w.Count; if (n < 3) return res;
            var x = new double[n]; var ly = new double[n];
            for (int i = 0; i < n; i++) { x[i] = Math.Log(w[i]); ly[i] = Math.Log(v[i]); }
            var c = new double[n];
            for (int i = 1; i + 1 < n; i++)
            {
                double h0 = x[i] - x[i - 1], h1 = x[i + 1] - x[i];
                double da = 2 * ((ly[i + 1] - ly[i]) / h1 - (ly[i] - ly[i - 1]) / h0) / (h0 + h1);
                double db = 2 * ((v[i + 1] - v[i]) / h1 - (v[i] - v[i - 1]) / h0) / (h0 + h1) / v[i];
                c[i] = Math.Max(Math.Abs(da), Math.Abs(db));
            }
            c[0] = c[1]; c[n - 1] = c[n - 2];
            for (int i = 0; i + 1 < n; i++)
            {
                double a = w[i], b = w[i + 1]; if (b / a < MinRatio) continue;
                double m = Math.Round(Math.Sqrt(a * b), 2); if (m <= a || m >= b || samples.ContainsKey(m) || failed.Contains(m)) continue;
                bool busy = false; foreach (var j in open.Values) if (j.Action == "window" && j.Pct > a && j.Pct < b) busy = true;
                foreach (var j in retry) if (j.Action == "window" && j.Pct > a && j.Pct < b) busy = true;
                if (busy) continue;
                double h = x[i + 1] - x[i];
                res.Add(new Gap { A = a, B = b, Score = b / a > MaxGap ? 1000 * (b / a) : h * h / 8 * Math.Max(c[i], c[i + 1]) });
            }
            return res;
        }

        Job PickBudget()
        {
            int pendingSeeds = 0; foreach (var j in open.Values) if (j.Seed) pendingSeeds++;
            if (samples.Count < 3 && pendingSeeds > 0) return null;
            Gap best = null;
            foreach (var g in BudgetGaps()) if (best == null || g.Score > best.Score) best = g;
            if (best == null || best.Score <= Tol) return null;
            return new Job { Pct = Math.Round(Math.Sqrt(best.A * best.B), 2), GapA = best.A, GapB = best.B, Mandatory = best.Score >= 1000 };
        }

        static bool Better(Gap a, Gap b)
        {
            if (a.Mandatory != b.Mandatory) return a.Mandatory;
            if (a.Mandatory) return Math.Log(a.B / a.A) > Math.Log(b.B / b.A);
            return a.Score > b.Score;
        }
        int CountOpenWindows() { int n = 0; foreach (var j in open.Values) if (j.Action == "window") n++; return n; }
        Reply Issue(Job j) { if (j.Id == 0) j.Id = nextId++; j.Captured = false; open[j.Id] = j; return new Reply { Action = j.Action, Job = j }; }

        // phone: "job captured, upload follows" (stops Next() from handing it out again)
        public void Captured(int id) { lock (lk) { if (open.TryGetValue(id, out var j)) { j.Captured = true; j.CapturedAt = Clock(); } } }

        public bool Seen(int id) { lock (lk) return seen.Contains(id); }

        // analysis result of an uploaded photo. rel = relative brightness, or NaN + problem when the photo cannot be used.
        public void Report(int id, double rel, string problem, double expScale = 1)
        {
            lock (lk)
            {
                if (!open.TryGetValue(id, out var j)) return;
                open.Remove(id); seen.Add(id);
                if (j.Action == "dark")
                {
                    if (double.IsNaN(rel) && ++j.Tries < 3) { j.Captured = false; j.Id = 0; retry.Add(j); return; }
                    darkDone = true; if (double.IsNaN(rel)) { noDark = true; Notes.Add("Dark frame failed: " + problem + " (continuing without)."); }
                    return;
                }
                if (double.IsNaN(rel) || rel <= 0)
                {
                    if (++j.Tries < 3) { j.Captured = false; j.Id = 0; j.ExpScale = expScale; j.Note = problem; retry.Add(j); return; }
                    Notes.Add(string.Format(CultureInfo.InvariantCulture, "{0:0.##} %: no usable photo ({1}); skipped.", j.Pct, problem));
                    failed.Add(j.Pct);
                    if (j.Seed && Method != Rule.Budget) MakeSeedGaps();   // neighbours may now be adjacent
                    return;
                }
                if (!samples.TryGetValue(j.Pct, out var l)) samples[j.Pct] = l = new List<double>();
                double pred = double.NaN;
                if (!j.Seed && !j.Repeat && l.Count == 0 && samples.Count >= 3)
                {   // prediction for this window from the others (before it is added)
                    var ws = new List<double>(); var vs = new List<double>();
                    foreach (var kv in samples) if (kv.Key != j.Pct && kv.Value.Count > 0) { ws.Add(kv.Key); vs.Add(Geo(kv.Value)); }
                    if (ws.Count >= 2) pred = Curve.At(ws.ToArray(), vs.ToArray(), j.Pct);
                }
                l.Add(rel);
                if (j.Repeat && l.Count >= 2)
                {
                    Sigma = Math.Max(0.003, Math.Abs(Math.Log(l[0] / l[1])) / Math.Sqrt(2));
                    Notes.Add(string.Format(CultureInfo.InvariantCulture, "Repeat of {0:0.##} %: photos differ by {1:0.0} % (tolerance {2:0.0} %).", j.Pct, Math.Abs(Math.Log(l[0] / l[1])) * 100, EffTol * 100));
                    if (UseStep && Math.Exp(StepLn) - 1 < 3 * 1.22 * Sigma) Notes.Add(string.Format(CultureInfo.InvariantCulture, "Step {0:0.##} % is below about 3x the photo noise ({1:0.0} %): extra windows follow noise; the maximum number of points still limits the run.", (Math.Exp(StepLn) - 1) * 100, Sigma * 100));
                    if (UseBends && Tol < 3 * 1.22 * Sigma) Notes.Add(string.Format(CultureInfo.InvariantCulture, "Tolerance {0:0.##} % is below about 3x the photo noise ({1:0.0} %): the extra points follow noise; the maximum number of points still limits the run.", Tol * 100, Sigma * 100));
                    if (Math.Abs(Math.Log(l[0] / l[1])) > 0.03) Notes.Add("The two photos of the same window differ by more than 3 %: the screen or the room light may be drifting.");
                }
                if (Method == Rule.Budget)
                {
                    if (j.Repeat || j.Seed) { if (Tol < 1.3 * Sigma && repeatIssued && l.Count >= 2 && j.Repeat) Notes.Add(string.Format(CultureInfo.InvariantCulture, "Budget {0:0.##} % is close to the photo noise ({1:0.0} %): extra windows mostly follow noise; max points limits the run.", Tol * 100, Sigma * 100)); }
                    return;   // the next window comes from the curvature of everything measured so far (PickBudget)
                }
                if (j.Seed) { MakeSeedGaps(); return; }
                if (j.Repeat) return;
                double e = (!double.IsNaN(pred) && pred > 0) ? Math.Abs(Math.Log(rel / pred)) : 0;
                if (e > 0) errAt[j.Pct] = e;
                double mv = Geo(samples[j.Pct]);
                foreach (var side in new[] { new[] { j.GapA, j.Pct }, new[] { j.Pct, j.GapB } })
                {
                    double d = 0;
                    if (UseStep) { double other = side[0] == j.Pct ? side[1] : side[0]; if (samples.TryGetValue(other, out var ol) && ol.Count > 0) d = Math.Abs(Math.Log(mv / Geo(ol))); }
                    bool bends = UseBends && e > EffTol, step = UseStep && d > StepLn;
                    if (bends || step) AddGap(side[0], side[1], Math.Max(bends ? e : 0, step ? d : 0), false);
                }
            }
        }

        void AddGap(double a, double b, double err, bool mandatory)
        {
            if (b / a < MinRatio) return;
            gaps.Add(new Gap { A = a, B = b, Mandatory = mandatory, Score = err * Math.Log(b / a) });
        }

        // gaps between neighbouring seeds that are both measured (skipping seeds that failed)
        void MakeSeedGaps()
        {
            var have = new List<int>();
            for (int i = 0; i < seeds.Length; i++) if (samples.ContainsKey(seeds[i])) have.Add(i);
            for (int k = 0; k + 1 < have.Count; k++)
            {
                int i = have[k]; if (seedGapMade.Contains(i)) continue;
                int i2 = have[k + 1]; if (i2 > nextSeed - 1) continue;   // the neighbour must have been issued and reported
                seedGapMade.Add(i);
                double a = seeds[i], b = seeds[i2];
                double d = 0; if (UseStep && samples.TryGetValue(a, out var la) && samples.TryGetValue(b, out var lb) && la.Count > 0 && lb.Count > 0) d = Math.Abs(Math.Log(Geo(lb) / Geo(la)));
                if (b / a > (Method == Rule.Step ? 10 : MandatoryRatio)) AddGap(a, b, 1, true);   // always look in between at least once (a bend may hide there)
                else if (d > StepLn) AddGap(a, b, d, false);
            }
        }

        static double Geo(List<double> l) { double s = 0; foreach (double v in l) s += Math.Log(v); return Math.Exp(s / l.Count); }

        public List<KeyValuePair<double, double>> Points()
        {
            lock (lk)
            {
                var r = new List<KeyValuePair<double, double>>();
                foreach (var kv in samples) if (kv.Value.Count > 0) r.Add(new KeyValuePair<double, double>(kv.Key, Geo(kv.Value)));
                return r;
            }
        }

        // predicted relative brightness at a window size from the measured ones (NaN with fewer than 2)
        public double Predict(double pct)
        {
            var pts = Points(); if (pts.Count < 2) return double.NaN;
            var w = new double[pts.Count]; var v = new double[pts.Count];
            for (int i = 0; i < w.Length; i++) { w[i] = pts[i].Key; v[i] = pts[i].Value; }
            return Curve.At(w, v, pct);
        }

        public bool NoDark { get { lock (lk) return noDark; } }

        public string ToJson()
        {
            lock (lk)
            {
                var pts = new List<object>();
                foreach (var kv in samples) pts.Add(new Dictionary<string, object> { ["pct"] = kv.Key, ["rel"] = Geo(kv.Value), ["shots"] = kv.Value.Count });
                var doc = new Dictionary<string, object> { ["mode"] = "adaptive", ["points"] = pts, ["method"] = Method.ToString(), ["stepPct"] = (Math.Exp(StepLn) - 1) * 100, ["sigma"] = Sigma, ["tol"] = EffTol, ["cap"] = Cap, ["notes"] = Notes.ToArray(), ["finished"] = finishing };
                return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true });
            }
        }
    }

    public static partial class Calib
    {
        // Relative brightness (counts per second at ISO 100, dark frame removed) of the bright window in one photo; NaN + problem if unusable.
        // expScale: what to do to the exposure when it is retried (clipped -> shorter, too dark -> longer).
        public static double RelSignal(string dng, double exposureNs, double iso, bool clippedFlag, RawImage darkImg, double darkExposureNs, out string problem, out double expScale)
        {
            problem = ""; expScale = 1;
            var img = DngReader.Read(dng);
            int black = img.Black >= 0 ? img.Black : 0, white = img.White > 0 ? img.White : 65535;
            Region reg = FindWindow(img, black);
            double mean = RegionMean(img, reg, black, white, out double sat);
            if (clippedFlag || sat > 0.01) { problem = "clipped"; expScale = 0.5; return double.NaN; }
            if (mean < white * 0.02) { problem = "too dark"; expScale = 2; return double.NaN; }
            double darkMean = 0;
            if (darkImg != null && darkImg.W == img.W && darkImg.H == img.H)
                darkMean = RegionMean(darkImg, reg, darkImg.Black >= 0 ? darkImg.Black : black, white, out double _s) * (exposureNs / Math.Max(darkExposureNs, 1));
            return Math.Max(mean - darkMean, 1e-6) / (Math.Max(exposureNs, 1) * 1e-9 * Math.Max(iso, 1) / 100.0);
        }

        public static bool IsAdaptiveFolder(string dir) { try { return File.Exists(Path.Combine(dir, "adaptive.json")); } catch { return false; } }

        // Result of an adaptive run (adaptive.json written while measuring): the measured windows become the profile windows.
        public static CalibResult AnalyzeAdaptive(string dir, double anchorPct, double anchorNits)
        {
            var res = new CalibResult();
            try
            {
                var ws = new List<double>(); var rel = new List<double>();
                using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "adaptive.json"))))
                {
                    foreach (var p in doc.RootElement.GetProperty("points").EnumerateArray()) { ws.Add(p.GetProperty("pct").GetDouble()); rel.Add(p.GetProperty("rel").GetDouble()); }
                    if (doc.RootElement.TryGetProperty("notes", out var nn)) foreach (var n in nn.EnumerateArray()) res.Notes.Add(n.GetString());
                }
                if (ws.Count < 4) { res.Error = "Too few windows measured (" + ws.Count + ")."; return res; }
                int ai = 0; double bd = 1e9;
                for (int i = 0; i < ws.Count; i++) if (Math.Abs(ws[i] - anchorPct) < bd) { bd = Math.Abs(ws[i] - anchorPct); ai = i; }
                double aref = bd < 0.06 ? rel[ai] : Curve.At(ws.ToArray(), rel.ToArray(), anchorPct);
                for (int i = 0; i < ws.Count; i++)
                {
                    double n = rel[i] / aref * anchorNits;
                    res.Points.Add(new CalibPoint { Pct = ws[i], Rel = rel[i], Nits = n, Measured = n, File = "" });
                }
                res.Windows = ws.ToArray();
                res.Notes.Insert(0, ws.Count + " windows measured (adaptive).");
                res.Notes.Add(string.Format(CultureInfo.InvariantCulture, "Scaled so the {0:0.##} % window = {1:0.#} nits.", anchorPct, anchorNits));
            }
            catch (Exception e) { res.Error = e.Message; }
            return res;
        }
    }
}
