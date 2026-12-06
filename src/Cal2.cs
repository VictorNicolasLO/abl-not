using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace AblOverlay
{
    sealed class Cal2Opts
    {
        public double Hold = 2.5, Settle = 1.5;
        public double[] VerifyWin = { 1, 2, 5, 10, 25, 50, 75, 100 };
        public double[] ColorWin = { 5, 25, 50, 100 };
        public double RefLevel = 150, LoadLevel = 500, LoadMin = 2, LoadMax = 60;
        public double[] Periods = { 3, 1 }; public int[] Cycles = { 3, 6 };
        public bool Quick;
    }

    sealed class Cal2FlickerSet { public string Name; public string Params; public Dictionary<string, double> Values = new Dictionary<string, double>(); }

    // The whole Calibration V2 timeline, in script time. Phase A (compensation off) is the existing video script.
    static class Cal2Script
    {
        const string VerifyParams = "TauUp=0;TauDown=0;TauPeakRelease=0;LutMeasHz=0;AntiFlicker=0";

        public static List<Cal2FlickerSet> FlickerSets()
        {
            Func<string, string, Cal2FlickerSet> mk = (n, p) =>
            {
                var s = new Cal2FlickerSet { Name = n, Params = p };
                foreach (var kv in p.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) { var a = kv.Split('='); if (a.Length == 2 && double.TryParse(a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) s.Values[a[0]] = v; }
                return s;
            };
            return new List<Cal2FlickerSet>
            {
                mk("your settings", "restore"),
                mk("fast follow (0.6 s / 2 s)", "TauUp=0.6;TauDown=2;TauPeakRelease=0;LinearFollow=1;AntiFlicker=0"),
                mk("medium (1.2 s / 4 s)", "TauUp=1.2;TauDown=4;TauPeakRelease=0;LinearFollow=1;AntiFlicker=0"),
                mk("slow (2.5 s / 8 s)", "TauUp=2.5;TauDown=8;TauPeakRelease=0;LinearFollow=1;AntiFlicker=0"),
                mk("medium + snap big changes (25%)", "TauUp=1.2;TauDown=4;TauPeakRelease=0;LinearFollow=1;AntiFlicker=0;SnapStep=0.25"),
                mk("medium + near-point fades", "TauUp=1.2;TauDown=4;TauPeakRelease=0;LinearFollow=1;AntiFlicker=0;SnapStep=0.4;NearSlow=1;NearSlowFactor=2.5"),
                mk("medium + anti-flicker", "TauUp=1.2;TauDown=4;TauPeakRelease=0;LinearFollow=1;AntiFlicker=1;FlickerSwing=0.6;FlickerCount=3;FlickerWindow=2.5;FlickerRelease=3")
            };
        }

        public static List<VideoStep> Build(double peak, double[] pw, double[] pp, Cal2Opts o)
        {
            var L = VideoScript.Build(peak, o.Quick ? new[] { 0.5, 2, 5, 10, 25, 50, 100 } : null, 2.5, o.Quick ? 2 : 3);
            double t = VideoScript.Total(L);
            Action<VideoStep> add = s => { s.I = L.Count; s.T = t; L.Add(s); t += s.Dur; };
            // link patch at the base exposure (the phase A script ends in a black gap at class 0)
            add(new VideoStep { Kind = "link", Dur = 1.2, Pct = 2, Nits = 200, Exp = 0 });
            Func<double, double> pAt = w => Cal2Verify.Interp(pw, pp, w);

            // ---- verification, compensation ON, temporal settings off so a hold of 2.5 s is enough ----
            var hi = new List<VideoStep>(); var lo = new List<VideoStep>();
            foreach (double w in o.VerifyWin)
            {
                double p = pAt(w);
                var lv = new List<double> { 100, 200, Math.Round(0.7 * p), Math.Round(0.9 * p) }.Distinct().ToList();
                foreach (double l in lv) (l > 250 ? hi : lo).Add(new VideoStep { Kind = "verify", Group = "on", Dur = o.Hold, Settle = o.Settle, Pct = w, Nits = l, Comp = true });
            }
            foreach (double w in o.VerifyWin.Where(x => x >= 25)) lo.Add(new VideoStep { Kind = "verify", Group = "off", Dur = o.Hold, Settle = o.Settle, Pct = w, Nits = 200, Comp = false });
            foreach (int c in new[] { 1, 2, 3 }) foreach (double w in o.ColorWin) lo.Add(new VideoStep { Kind = "verify", Group = "on", Dur = o.Hold, Settle = o.Settle, Pct = w, Nits = 200, Color = c, Comp = true });
            Action<List<VideoStep>, int, double> emit = (list, exp, mul) =>
            {
                if (list.Count == 0) return;
                add(new VideoStep { Kind = "black", Dur = 1.5, Exp = exp, Mul = mul, Comp = false });
                add(new VideoStep { Kind = "link", Dur = 1.2, Pct = 2, Nits = 200, Exp = exp, Mul = mul });
                bool first = true;
                foreach (var s in list) { s.Exp = exp; s.Mul = mul; if (first && s.Comp) { s.Settle = Math.Max(s.Settle, 3.0); s.Params = VerifyParams; first = false; } add(s); }
            };
            // the first ON step of the whole verification carries the parameter switch; later groups keep it (params stay until "restore")
            emit(hi, 0, 1); emit(lo, 1, 4);

            // ---- flicker: a growing / shrinking white square, a fixed reference patch in the middle ----
            add(new VideoStep { Kind = "black", Dur = 1.5, Exp = 1, Mul = 4, Params = "restore" });
            add(new VideoStep { Kind = "link", Dur = 1.2, Pct = 2, Nits = 200, Exp = 1, Mul = 4 });
            var sets = FlickerSets();
            for (int k = -1; k < sets.Count; k++)
            {
                bool firstOfSet = true;
                for (int pi = 0; pi < o.Periods.Length; pi++)
                {
                    var s = new VideoStep { Kind = "anim", Dur = o.Periods[pi] * o.Cycles[pi], Pct = o.LoadMin, PctMax = o.LoadMax, Period = o.Periods[pi], Nits = o.LoadLevel, RefPct = 2, RefLevel = o.RefLevel, Comp = k >= 0, ParamSet = k, Exp = 1, Mul = 4 };
                    if (firstOfSet && k >= 0) { s.Params = sets[k].Params; firstOfSet = false; }
                    add(s);
                }
                add(new VideoStep { Kind = "black", Dur = 1.0, Exp = 1, Mul = 4, Comp = false });
            }
            // restore, closing link and sync (compensation off, base exposure)
            add(new VideoStep { Kind = "black", Dur = 1.5, Exp = 0, Mul = 1, Params = "restore" });
            add(new VideoStep { Kind = "link", Dur = 1.2, Pct = 2, Nits = 200, Exp = 0 });
            foreach (int on in VideoScript.Barker13) add(new VideoStep { Kind = "sync", Dur = VideoScript.SlotSec, Pct = VideoScript.SyncPct, Nits = on == 1 ? VideoScript.SyncNits : 0, Exp = 0 });
            add(new VideoStep { Kind = "black", Dur = 1.0, Exp = 0 });
            return L;
        }
    }

    sealed class FlickerRow { public string Name; public double FS = double.NaN, WorstDip, WorstOver; public Dictionary<string, double> Values; }

    sealed class Cal2Result
    {
        public VideoResult Video; public VerifyResult Verify; public double[] Win, OldPeaks, NewPeaks;
        public List<FlickerRow> Flicker = new List<FlickerRow>(); public double BaselineFS = double.NaN; public int Best = -1;
        public string Error = ""; public List<string> Lines = new List<string>(); public bool VerifyMismatch;
    }

    static class Cal2Analyzer
    {
        // fr: frames; coarse: script time - phone time; pw/pp: the profile in use; extra: user parameters (the real compensation settings)
        public static Cal2Result Run(List<VideoStep> sc, List<VideoFrame> fr, double coarse, double[] pw, double[] pp, IDictionary<string, double> extra, double[] chanW)
        {
            var res = new Cal2Result { Win = pw, OldPeaks = pp };
            var v = VideoAnalyzer.Analyze(sc, fr, coarse); res.Video = v;
            if (v.Error.Length > 0) { res.Error = v.Error; return res; }
            var ctx = v.Ctx; var L = res.Lines;
            foreach (var n in v.Notes) L.Add(n);
            if (v.Channels.Error.Length == 0 && v.Channels.Weights != null) chanW = v.Channels.Weights;

            // ---- verification points ----
            var model = Cal2Model.Make(pw, pp, extra); double D = model.DisplayPeak; var pts = new List<VerifyPoint>(); var offs = new Dictionary<string, double>();
            var g = new float[4096]; var gm = new float[4096];
            foreach (var s in sc.Where(x => x.Kind == "verify"))
            {
                int ch = s.Color == 0 ? 1 : s.Color - 1; double y = ctx.Steady(s, ch) * ctx.NitsPerS; if (double.IsNaN(y)) continue;
                string key = s.Pct + "/" + s.Nits + "/" + s.Color;
                if (s.Group == "off") { offs[key] = y; continue; }
                var q = new VerifyPoint { Pct = s.Pct, Level = s.Nits, Color = s.Color, YOn = y, Sigma = 0.01 };
                var sc1 = new SimScene { Pct = s.Pct, Level = s.Nits, Color = s.Color };
                SimWorld.Grid(sc1, chanW, g, gm, out int nw, out int nr);
                var (c, pk) = SteadyCP(model, g, gm); q.C = c; q.Pk = pk; pts.Add(q);
            }
            foreach (var q in pts) if (offs.TryGetValue(q.Pct + "/" + q.Level + "/" + q.Color, out double yo)) q.YOff = yo;
            if (pts.Count >= 8)
            {
                var vr = Cal2Verify.Evaluate(pts, pw, pp, extra, chanW); res.Verify = vr; L.Add(vr.Summary); res.VerifyMismatch = vr.ModelMismatch;
                bool unreliable = vr.WorstProf > 0.5 || vr.MeanProf > 0.25;
                if (unreliable) { L.Add("The verification scenes do not agree with the profile by far more than a real compensation error could explain (worst " + (vr.WorstProf * 100).ToString("0") + " %). That points to a bad measurement (exposure, window position or timing), not to the profile, so no correction is proposed. Do not apply anything from this run; run again with the phone still and the screen centred."); }
                else if (!vr.ModelMismatch && !vr.Pass) { res.NewPeaks = Cal2Verify.Refine(vr, pw, pp, extra, chanW); L.Add("A refined profile is ready (one correction step). Apply it and run Calibration V2 again to confirm."); }
            }
            else L.Add("Verification: too few usable scenes (" + pts.Count + ").");

            // ---- flicker ----
            var sets = Cal2Script.FlickerSets(); var scores = new Dictionary<int, List<FlickerSpeed>>();
            foreach (var s in sc.Where(x => x.Kind == "anim"))
            {
                var tt = new List<double>(); var yy = new List<double>();
                foreach (var f in ctx.Frames) { double t = ctx.ScriptTime(f); if (t >= s.T && t + f.Exp <= s.T + s.Dur) { tt.Add(t); yy.Add(Math.Max(ctx.Sig(f, 1), 1e-9)); } }
                if (tt.Count < 20) continue;
                double dt = 1.0 / 30; int n = (int)((tt[tt.Count - 1] - tt[0]) / dt); if (n < 30) continue;
                var u = new double[n];
                for (int i = 0, j = 0; i < n; i++) { double t = tt[0] + i * dt; while (j + 1 < tt.Count - 1 && tt[j + 1] < t) j++; double w = (t - tt[j]) / Math.Max(tt[j + 1] - tt[j], 1e-6); u[i] = yy[j] + (yy[j + 1] - yy[j]) * Math.Min(1, Math.Max(0, w)); }
                if (!scores.ContainsKey(s.ParamSet)) scores[s.ParamSet] = new List<FlickerSpeed>();
                scores[s.ParamSet].Add(Cal2Flicker.Score(u, dt, s.Period));
            }
            if (scores.ContainsKey(-1)) res.BaselineFS = Cal2Flicker.Combine(scores[-1]).FS;
            var fsArr = new double[sets.Count];
            for (int k = 0; k < sets.Count; k++)
            {
                var row = new FlickerRow { Name = sets[k].Name, Values = sets[k].Values };
                if (scores.ContainsKey(k)) { var c = Cal2Flicker.Combine(scores[k]); row.FS = c.FS; row.WorstDip = c.Speeds.Max(x => x.DipPct); row.WorstOver = c.Speeds.Max(x => x.OverPct); }
                res.Flicker.Add(row); fsArr[k] = double.IsNaN(row.FS) ? double.MaxValue : row.FS;
            }
            if (scores.Count > 1)
            {
                res.Best = Cal2Flicker.Pick(fsArr, 0.15);
                L.Add("Flicker (resizing square, reference patch brightness): " + (double.IsNaN(res.BaselineFS) ? "" : "no compensation " + res.BaselineFS.ToString("0.0") + ", ") + string.Join(", ", res.Flicker.Select(r => r.Name + " " + (double.IsNaN(r.FS) ? "n/a" : r.FS.ToString("0.0")))) + ". (below 1 is invisible, above 2 is visible)");
                L.Add(res.Best > 0 ? "Best temporal setting: " + res.Flicker[res.Best].Name + "." : "Your current temporal settings are already the best of those tried.");
            }
            else L.Add("Flicker test: no usable data.");
            return res;
        }

        static unsafe (double, double) SteadyCP(LutModel model, float[] g, float[] gm)
        {
            double pkc = 0;
            for (int by = 0; by < 16; by++) for (int bx = 0; bx < 16; bx++)
            {
                double bc = 0; for (int j = 0; j < 4; j++) for (int i = 0; i < 4; i++) bc += gm[(by * 4 + j) * 64 + bx * 4 + i];
                if (bc / 16.0 > pkc) pkc = bc / 16.0;
            }
            double c;
            fixed (float* gp = g) fixed (float* gmp = gm) c = model.SolveCurveLike(gp, gmp, pkc, -1, out double m, out double pk, out double f1, out double f2, out int it);
            return (c, pkc);
        }

        public static string Report(Cal2Result r)
        {
            var sb = new StringBuilder();
            if (r.Error.Length > 0) return "Calibration V2 could not use this run: " + r.Error;
            foreach (var l in r.Lines) sb.AppendLine("- " + l);
            return sb.ToString();
        }

        public static string ToJson(Cal2Result r)
        {
            var d = new Dictionary<string, object>
            {
                ["error"] = r.Error, ["lines"] = r.Lines, ["windows"] = r.Win, ["oldPeaks"] = r.OldPeaks, ["newPeaks"] = r.NewPeaks,
                ["weights"] = r.Video != null && r.Video.Channels.Error.Length == 0 ? r.Video.Channels.Weights : null,
                ["tauAttack"] = r.Video == null || double.IsNaN(r.Video.TauAttack) ? (object)null : r.Video.TauAttack, ["tauRelease"] = r.Video == null || double.IsNaN(r.Video.TauRelease) ? (object)null : r.Video.TauRelease,
                ["best"] = r.Best, ["baselineFS"] = double.IsNaN(r.BaselineFS) ? (object)null : r.BaselineFS,
                ["flicker"] = r.Flicker.Select(f => new Dictionary<string, object> { ["name"] = f.Name, ["fs"] = double.IsNaN(f.FS) ? (object)null : f.FS, ["values"] = f.Values }).ToList()
            };
            return JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true });
        }
    }

    // State of a Calibration V2 run on the PC (the pattern thread and the phone server both use it)
    static class Cal2
    {
        public static volatile bool Armed, Running; public static List<VideoStep> Script; public static string Phase = ""; public static Cal2Result Last; public static string LastFolder = "";
        public static readonly ConcurrentQueue<string> PhoneCmds = new ConcurrentQueue<string>();
        static readonly Dictionary<string, double> saved = new Dictionary<string, double>(); static bool enabledBefore = true; static int lastExp = 0, lastIdx = -1;
        static readonly string[] touched = { "TauUp", "TauDown", "TauPeakRelease", "LutMeasHz", "AntiFlicker", "LinearFollow", "FlickerSwing", "FlickerCount", "FlickerWindow", "FlickerRelease", "SnapStep", "NearSlow", "NearSlowFactor", "NearSlowTime", "FarSpeed" };

        public static volatile bool V2;   // the script in VidScript is a V2 script (the stream goes to the V2 analyzer)
        public static void Prepare(Config cfg)
        {
            double peak = Math.Max(400, Math.Min(2000, Engine.PatMaxNits));
            var pw = Profile.Current(cfg); var pp = pw.Select(w => Profile.Value(cfg, w)).ToArray();
            Script = Cal2Script.Build(peak, pw, pp, new Cal2Opts { Quick = cfg.Cal2Quick }); V2 = true;
            while (PhoneCmds.TryDequeue(out _)) { }
            saved.Clear(); var defs = LutModel.Uniforms().ToDictionary(u => u.Name, u => u.Def);
            foreach (var n in touched) saved[n] = cfg.Params.TryGetValue(n, out double v) ? v : (defs.TryGetValue(n, out double d) ? d : 0);
            Last = null; Log.Write("Calibration V2 prepared: " + Script.Count + " steps, " + VideoScript.Total(Script).ToString("0") + " s");
        }

        public static void Begin(Config cfg)
        {
            if (Script == null) Prepare(cfg);
            enabledBefore = Engine.Enabled; lastExp = 0; lastIdx = -1; Running = true; Armed = false;
        }

        static void Apply(string p)
        {
            if (string.IsNullOrEmpty(p)) return;
            if (p == "restore") { foreach (var kv in saved) Engine.SetParam(kv.Key, kv.Value); return; }
            foreach (var kv in p.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) { var a = kv.Split('='); if (a.Length == 2 && double.TryParse(a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) Engine.SetParam(a[0], v); }
        }

        // called from the pattern thread when the script enters a step
        public static void OnStep(VideoStep s)
        {
            if (!Running || s.I == lastIdx) return; lastIdx = s.I;
            Engine.Enabled = s.Comp;
            if (s.Params.Length > 0) Apply(s.Params);
            if (s.Exp != lastExp) { lastExp = s.Exp; PhoneCmds.Enqueue("{\"cmd\":\"exposure\",\"mul\":" + s.Mul.ToString("0.###", CultureInfo.InvariantCulture) + "}"); }
            Phase = s.Kind == "verify" ? "Verification" : s.Kind == "anim" ? "Flicker test" : s.Group.StartsWith("white") || s.Kind == "dyn" || s.Group == "blue" || s.Group == "red" || s.Group == "green" ? "ABL profile and colours" : s.Kind == "grey" ? "Linearity" : Phase;
        }

        public static void End()
        {
            if (!Running) return; Running = false;
            Apply("restore"); Engine.Enabled = enabledBefore; PhoneCmds.Enqueue("{\"cmd\":\"done\"}");
        }

        public static string Handle(string csv, double pcMinusPhoneNs, string folder)
        {
            var cfg = Gui.Cfg; var sc = Script; if (sc == null) return "No script was played.";
            var pw = Profile.Current(cfg); var pp = pw.Select(w => Profile.Value(cfg, w)).ToArray();
            double[] cw = { 0.4, 0.45, 0.15 }; if (cfg.UseChannelWeights) { var p = Profile.ParseList(cfg.ChannelWeights, 0, 1); if (p != null && p.Length == 3) cw = p; }
            var res = Cal2Analyzer.Run(sc, VideoIO.ParseCsv(csv), (pcMinusPhoneNs - Engine.VidStartNs()) / 1e9, pw, pp, cfg.Params, cw);
            Last = res; LastFolder = folder;
            try { File.WriteAllText(Path.Combine(folder, "cal2_report.json"), Cal2Analyzer.ToJson(res)); File.WriteAllText(Path.Combine(folder, "cal2_report.txt"), Cal2Analyzer.Report(res)); } catch { }
            return res.Error;
        }
    }
}
