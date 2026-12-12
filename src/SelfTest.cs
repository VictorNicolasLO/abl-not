using System;
using System.Collections.Generic;
using System.Linq;

namespace AblOverlay
{
    // --selftest: synthetic checks that need no hardware (run in CI)
    static unsafe class SelfTest
    {
        static int fails;
        static void Check(bool ok, string what) { if (!ok) fails++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }

        static void Window(float* g, float* gm, double pct, double nits, double bg)
        {
            int s = (int)Math.Round(64.0 * Math.Sqrt(pct / 100.0)), o = (64 - s) / 2;
            for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++)
            {
                bool inside = y >= o && y < o + s && x >= o && x < o + s;
                g[y * 64 + x] = (float)(inside ? nits : bg); gm[y * 64 + x] = g[y * 64 + x];
            }
        }

        public static int Run()
        {
            fails = 0;
            var prm = new Dictionary<string, double> { ["OutputFeedback"] = 1 };   // the solver is off by default; the tests exercise it
            var model = new LutModel((n, d) => prm.TryGetValue(n, out double v) ? v : d);
            float* g = stackalloc float[4096]; float* gm = stackalloc float[4096];
            double D = model.DisplayPeak;

            // 1. dark frame: no lift needed, no iterations
            Window(g, gm, 1, 5, 2);
            double c = model.SolveCurveLike(g, gm, 5, -1, out double mn, out double pk, out double f1, out double f2, out int it);
            Check(c > D - 5 && it == 0, "dark frame needs no solve (c=" + c.ToString("0") + ", iters " + it + ")");

            // 2. residual of the fixed point for several window sizes
            foreach (double w in new[] { 1.0, 2, 5, 7, 10, 25, 50, 100 })
            {
                Window(g, gm, w, 600, 2);
                double pkIn = 600;
                double cs = model.SolveCurveLike(g, gm, pkIn, -1, out mn, out pk, out f1, out f2, out it);
                double fc = model.FeedbackF(g, gm, pkIn, cs);
                Check(Math.Abs(fc - cs) / cs < 0.02 || it >= 8, "window " + w + "%: c=" + cs.ToString("0") + " F(c)=" + fc.ToString("0") + " iters " + it);
            }

            // 3. F is non-decreasing in c (the assumption behind the plain iteration)
            foreach (int type in new[] { 0, 1, 2, 3, 4, 5, 6 })
            {
                prm["CurveType"] = type; var mt = new LutModel((n, d) => prm.TryGetValue(n, out double v) ? v : d);
                bool mono = true; double last = -1;
                Window(g, gm, 7, 600, 2);
                for (int i = 0; i < 48; i++)
                {
                    double cc = 150 * Math.Pow(D / 150.0, i / 47.0), f = mt.FeedbackF(g, gm, 600, cc);
                    if (last >= 0 && f < last - 0.5) mono = false; last = f;
                }
                Check(mono, "F(c) monotone for curve type " + type);
            }
            prm.Remove("CurveType");

            // 4. sweeping the window up and down: warm-started solution is monotone each way (no chatter)
            var sweep = new List<double>(); double warm = -1;
            for (double w = 3; w <= 14; w += 0.25) { Window(g, gm, w, 600, 2); warm = model.SolveCurveLike(g, gm, 600, warm, out mn, out pk, out f1, out f2, out it); sweep.Add(warm); }
            bool up = true; for (int i = 1; i < sweep.Count; i++) if (sweep[i] > sweep[i - 1] + 1.0) up = false;
            var back = new List<double>();
            for (double w = 14; w >= 3; w -= 0.25) { Window(g, gm, w, 600, 2); warm = model.SolveCurveLike(g, gm, 600, warm, out mn, out pk, out f1, out f2, out it); back.Add(warm); }
            bool down = true; for (int i = 1; i < back.Count; i++) if (back[i] < back[i - 1] - 1.0) down = false;
            Check(up, "allowed peak never rises while the window grows 3% to 14%");
            Check(down, "allowed peak never falls while the window shrinks 14% to 3%");

            // 5. ramp is monotone and ends at the display peak
            var r = model.BuildRamp(400, 600); bool rm = true; for (int i = 1; i < 256; i++) if (r[i] < r[i - 1]) rm = false;
            Check(rm, "ramp monotone");

            // 5b. ABL-free mode: never above the allowed peak, untouched below the knee, identity when the scene has no highlight above it
            {
                var pf = new Dictionary<string, double> { ["AblFree"] = 1 };
                var mf = new LutModel((n, d) => pf.TryGetValue(n, out double v) ? v : d);
                foreach (double cc in new[] { 200.0, 300, 500, 800 })
                {
                    var tab = mf.NitsTableFree(cc, 600); bool mono = true, cap = true, ident = true;
                    for (int i = 0; i < 256; i++)
                    {
                        double x = LutModel.PqToNits(i / 255.0);
                        if (i > 0 && tab[i] < tab[i - 1] - 1e-9) mono = false;
                        if (tab[i] > cc + 1e-6) cap = false;
                        if (x <= 0.8 * cc && Math.Abs(tab[i] - x) > 1e-6) ident = false;
                    }
                    Check(mono && cap && ident, "ABL-free table for c=" + cc + ": monotone " + mono + ", capped at c " + cap + ", untouched below the knee " + ident);
                    double at = 0; for (int i = 0; i < 256; i++) if (LutModel.PqToNits(i / 255.0) >= 1200) { at = tab[i]; break; }
                    Check(Math.Abs(at - cc) < 0.02 * cc, "ABL-free: the frame's top level (pk x margin = 1200) lands on c=" + cc + " (got " + at.ToString("0") + ")");
                }
                var low = mf.NitsTableFree(300, 100); bool same = true;
                for (int i = 0; i < 256; i++) { double x = LutModel.PqToNits(i / 255.0); if (Math.Abs(low[i] - Math.Min(x, 300)) > 1e-6) same = false; }
                Check(same, "ABL-free: a scene with no highlight above the allowed peak is not darkened");

                // solve: a bright 25 % window at 800 nits needs darkening; the solution sits between the untouched estimate and the display peak
                Window(g, gm, 25, 800, 2);
                double cF = mf.SolveFree(g, gm, 800, out double mF, out double pF, out double a1F, out double a2F, out int itF);
                double c0 = mf.CurveLike(0.25 * 800 + 0.75 * 2, 800, 0.25, 0.25);
                Check(cF > c0 + 1 && cF <= D + 1e-6 && itF > 0, "ABL-free solve: c=" + cF.ToString("0") + " is above the untouched estimate " + c0.ToString("0") + " (iters " + itF + ")");
                Window(g, gm, 5, 150, 2);
                double cG = mf.SolveFree(g, gm, 150, out mF, out pF, out a1F, out a2F, out itF);
                Check(itF == 0 && cG > D * 0.9, "ABL-free solve: a dim scene is left alone (c=" + cG.ToString("0") + ", iters " + itF + ")");
                var rf = mf.BuildRamp(300, 600); bool rmf = true; for (int i = 1; i < 256; i++) if (rf[i] < rf[i - 1]) rmf = false;
                Check(rmf && rf[255] <= (ushort)Math.Round(LutModel.PqFromNits(300) * 65535.0) + 1, "ABL-free ramp is monotone and tops out at the allowed peak");
            }

            // 5c. ABL-free mode 2 (keep the highlights, darken the rest)
            {
                var pk2 = new Dictionary<string, double> { ["AblFree"] = 2 };
                var mk = new LutModel((n, d) => pk2.TryGetValue(n, out double v) ? v : d);
                var tab = mk.NitsTableKeep(500, 800); bool mono = true, below = true, hi = true, shadow = true;   // u = 500 -> gamma 2
                for (int i = 0; i < 256; i++)
                {
                    double x = LutModel.PqToNits(i / 255.0);
                    if (i > 0 && tab[i] < tab[i - 1] - 1e-9) mono = false;
                    if (tab[i] > x + 1e-6) below = false;
                    if (x >= 800 && Math.Abs(tab[i] - x) > 1e-6) hi = false;
                    if (x <= 20 && Math.Abs(tab[i] - x) > 1e-6) shadow = false;
                }
                Check(mono && below && hi && shadow, "keep-highlights table: monotone " + mono + ", never brighter than the input " + below + ", highlights untouched " + hi + ", shadows untouched " + shadow);
                Check(mk.NitsTableKeep(D, 800).Select((v, i) => Math.Abs(v - LutModel.PqToNits(i / 255.0)) < 1e-6).All(b => b), "keep-highlights: u = display peak means no change");

                Window(g, gm, 2, 800, 30);   // 30-nit mids with a small 800-nit highlight: darkening the mids lets the panel show the highlight
                double u2 = mk.SolveFree(g, gm, 800, out double m2s, out double p2s, out double a1s, out double a2s, out int it2);
                double gam = D / u2, Fk = mk.KeepF(g, gm, 800, gam, mk.LastKeepCap);
                Check(gam > 1.01 && gam < 2.0 && mk.LastKeepCap >= 0.95 * 800, "keep-highlights solve darkens the mids and keeps the highlight (gamma " + gam.ToString("0.00") + ", iters " + it2 + ")");
                Check(Fk >= 800 * 0.95, "keep-highlights solve: the darkened image lets the panel show the top level (F=" + Fk.ToString("0") + ")");
                Window(g, gm, 2, 800, 2);   // small highlight on black: already allowed
                double u3 = mk.SolveFree(g, gm, 800, out m2s, out p2s, out a1s, out a2s, out it2);
                Check(Math.Abs(u3 - D) < 1e-6, "keep-highlights: a frame the panel can already show is not darkened (u=" + u3.ToString("0") + ")");
                Window(g, gm, 25, 800, 2);   // the load IS the highlight: darkening the rest cannot help, so it must not darken for nothing
                double u4 = mk.SolveFree(g, gm, 800, out m2s, out p2s, out a1s, out a2s, out it2);
                Check(D / u4 < 1.05 && mk.LastKeepCap < 800, "keep-highlights: darkening that cannot help is not used, the top is rolled off instead (gamma " + (D / u4).ToString("0.00") + ", cap " + mk.LastKeepCap.ToString("0") + ")");
                var r2 = mk.BuildRamp(500, 800); bool rm2 = true; for (int i = 1; i < 256; i++) if (r2[i] < r2[i - 1]) rm2 = false;
                Check(rm2, "keep-highlights ramp is monotone");
            }

            // 5d. dynamic tone mapping (histogram)
            {
                Func<(string, double)[], LutModel> Mk = a => { var d = new Dictionary<string, double>(); foreach (var kv in a) d[kv.Item1] = kv.Item2; return new LutModel((n, dv) => d.TryGetValue(n, out double v) ? v : dv); };
                Func<int, double> PqN = i => LutModel.PqToNits(i / 255.0); Func<double, double> PqFromN = x => LutModel.PqFromNits(x);
                Func<double[], double, double> InterpT = (t, x) => LutModel.InterpTab(t, x);
                var md = Mk(new[] { ("Dtm", 1.0), ("DtmTarget", 1000.0), ("DtmKnee", 0.6), ("DtmHist", 0.5) });
                var hist = new double[256]; for (int i = 0; i < 256; i++) hist[i] = 1.0;
                var idt = md.DtmTable(hist, 900);
                bool same = true; for (int i = 0; i < 256; i++) if (Math.Abs(idt[i] - PqN(i)) > 1e-6) same = false;
                Check(same, "DTM: a scene under the target is untouched");
                double[] tb = md.DtmTable(hist, 4000); bool mono = true, ok600 = true, top = Math.Abs(InterpT(tb, 4000) - 1000) < 15, le = true;
                for (int i = 1; i < 256; i++) if (tb[i] < tb[i - 1]) mono = false;
                for (int i = 0; i < 256; i++) { double x = PqN(i); if (x <= 600 && Math.Abs(tb[i] - x) > 1e-6) ok600 = false; if (tb[i] > 1000.0001) le = false; }
                Check(mono && ok600 && top && le, "DTM: 4000 -> 1000 table: monotone " + mono + ", below knee untouched " + ok600 + ", scene peak lands on the target " + top + ", never above target " + le);
                var h2 = new double[256]; for (int i = 0; i < 256; i++) h2[i] = (PqN(i) > 2000 && PqN(i) < 3000) ? 50 : 0.1;   // lots of pixels around 2000-3000
                var tb2 = md.DtmTable(h2, 4000); var m0 = Mk(new[] { ("Dtm", 1.0), ("DtmTarget", 1000.0), ("DtmHist", 0.0) }); var tb0 = m0.DtmTable(h2, 4000);
                double sl2 = InterpT(tb2, 3000) - InterpT(tb2, 2000), sl0 = InterpT(tb0, 3000) - InterpT(tb0, 2000);
                Check(sl2 > sl0, "DTM: the histogram gives the populated range more room (" + sl2.ToString("0") + " vs " + sl0.ToString("0") + " nits)");
                var mc = Mk(new[] { ("Dtm", 1.0), ("DtmTarget", 10000.0) });
                var tc = mc.DtmTable(hist, 8000); bool idc = true; for (int i = 0; i < 256; i++) if (Math.Abs(tc[i] - PqN(i)) > 1e-6) idc = false;
                Check(idc, "DTM: target 10000 with an 8000-nit scene is untouched");
                md.DtmTab = tb; var rr = md.BuildRamp(1000, 600); bool rmm = true; for (int i = 1; i < 256; i++) if (rr[i] < rr[i - 1]) rmm = false;
                Check(rmm && rr[255] <= (ushort)Math.Round(PqFromN(1000) * 65535) + 2, "DTM + lift ramp is monotone and tops out at the target");
            }

            // 5e. AblFree mode 3: the histogram curve is the tone curve
            {
                var d3 = new Dictionary<string, double>(); d3["AblFree"] = 3; var m3 = new LutModel((n, dv) => d3.TryGetValue(n, out double v) ? v : dv);
                var hh = new double[256]; for (int i = 0; i < 256; i++) hh[i] = 1.0; m3.DtmHistCur = hh; m3.DtmSCur = 4000;
                float* g3 = stackalloc float[4096]; float* gm3 = stackalloc float[4096]; Window(g3, gm3, 10, 4000, 60);
                double u3 = m3.SolveFree(g3, gm3, 4000, out double a3, out double b3, out double c3, out double e3, out int i3);
                double D3 = m3.DisplayPeak, c0_ = m3.CurveLike(a3, b3, c3, e3);
                var tt = m3.NitsTableHist(u3); bool mo = true; for (int i = 1; i < 256; i++) if (tt[i] < tt[i - 1]) mo = false;
                Check(mo && u3 >= 1 && u3 <= D3 && Math.Abs(LutModel.InterpTab(tt, 4000) - u3) < 0.02 * u3, "mode 3: the scene peak lands on the allowed peak " + u3.ToString("0") + " (iters " + i3 + "), table monotone " + mo);
                m3.DtmSCur = 100; double u4_ = m3.SolveFree(g3, gm3, 100, out a3, out b3, out c3, out e3, out i3); var t4 = m3.NitsTableHist(u4_); bool id4 = true; for (int i = 0; i < 256; i++) if (Math.Abs(t4[i] - LutModel.PqToNits(i / 255.0)) > 1e-6) id4 = false;
                Check(id4, "mode 3: a scene under the allowed peak is untouched");
                var r3 = m3.BuildRamp(u3, 4000); bool rm3 = true; for (int i = 1; i < 256; i++) if (r3[i] < r3[i - 1]) rm3 = false; Check(rm3, "mode 3 ramp is monotone");
            }

            // 6. scene-cut detector: gain changes and flashes are not cuts, a new picture is
            {
                var det = new SceneCutDetector(); float* a = stackalloc float[4096]; float* b = stackalloc float[4096];
                for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++) { a[y * 64 + x] = (x < 32) ? 400f : 5f; b[y * 64 + x] = (y < 32) ? 400f : 5f; }   // b = a different layout
                float* dim = stackalloc float[4096]; for (int i = 0; i < 4096; i++) dim[i] = a[i] * 0.25f;
                double t = 0; bool any = false;
                for (int i = 0; i < 20; i++) { t += 0.016; det.Update(t, a, false); }
                for (int i = 0; i < 20; i++) { t += 0.016; any |= det.Update(t, dim, false); }   // fade / flash: gain only
                Check(!any, "a pure brightness change is not a cut (S=" + det.LastS.ToString("0.00") + ")");
                for (int i = 0; i < 20; i++) { t += 0.016; det.Update(t, a, false); }
                t += 1.5; det.Update(t, b, false); t += 0.016; any = det.Update(t, a, false);   // one-frame flash of a different layout
                Check(!any, "a single odd frame is not a cut");
                bool cut = false; t += 1.5;
                for (int i = 0; i < 12; i++) { t += 0.016; cut |= det.Update(t, b, false); }
                Check(cut, "a new layout that stays is a cut");
            }

            // 7. game rules + ReShade helper (temp folder)
            {
                var cfg = new Config(); cfg.Games.Add(new GameRule { Exe = "Game.exe", Action = 2 });
                Check(GameWatch.Find(cfg, "game.EXE") != null && GameWatch.Find(cfg, "other.exe") == null, "rule lookup ignores case");
                string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ablnot-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                System.IO.Directory.CreateDirectory(tmp); string exe = System.IO.Path.Combine(tmp, "game.exe"); System.IO.File.WriteAllText(exe, "x");
                try
                {
                    if (System.IO.File.Exists(Paths.ShaderPath(cfg.Shader)))
                    {
                        string note = ReShadeHelper.Install(cfg, exe);
                        string dir = System.IO.Path.Combine(tmp, "reshade-shaders", "Shaders", "abl-not");
                        Check(ReShadeHelper.IsInstalled(exe) && System.IO.File.Exists(System.IO.Path.Combine(dir, "abl-not-preset.ini")), "ReShade helper writes the shader and preset");
                        ReShadeHelper.Uninstall(exe);
                        Check(!ReShadeHelper.IsInstalled(exe) && !System.IO.Directory.Exists(dir) && System.IO.File.Exists(exe), "ReShade helper removes only its own files");
                    }
                    else Console.WriteLine("SKIP ReShade helper (shader folder not found)");
                }
                finally { try { System.IO.Directory.Delete(tmp, true); } catch { } }
            }

            VideoTests();
            Cal2Tests();

            Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
            return fails == 0 ? 0 : 1;
        }

        static void VideoTests()
        {
            var sc = VideoScript.Build(1000);
            var o = new VideoSynth.Opt();
            var fr = VideoSynth.Make(sc, o, out double coarse);
            var r = VideoAnalyzer.Analyze(sc, fr, coarse);
            Check(r.Error.Length == 0, "video: analysis runs (" + r.Error + ")");
            if (r.Error.Length == 0)
            {
                double lagErr = Math.Abs(r.ClockOffset - o.ClockOff);
                Check(lagErr < 0.005, "video: clock offset within 5 ms (" + (lagErr * 1000).ToString("0.0") + " ms)");
                double worst = 0;
                foreach (var p in r.Profile.Points) worst = Math.Max(worst, Math.Abs(p.Nits - VideoSynth.PanelLimit(p.Pct, o.Peak)) / VideoSynth.PanelLimit(p.Pct, o.Peak));
                Check(worst < 0.03, "video: profile within 3 % (worst " + (worst * 100).ToString("0.0") + " %)");
                Check(Math.Abs(r.TauAttack - o.TauAtt) / o.TauAtt < 0.25, "video: attack time " + r.TauAttack.ToString("0.00") + " s (true " + o.TauAtt + ")");
                Check(Math.Abs(r.TauRelease - o.TauRel) / o.TauRel < 0.25, "video: release time " + r.TauRelease.ToString("0.00") + " s (true " + o.TauRel + ")");
                double wd = 0; for (int c = 0; c < 3; c++) wd = Math.Max(wd, Math.Abs(r.Channels.Weights[c] - o.W[c]));
                Check(wd < 0.05, "video: channel weights within 0.05 (" + string.Join("/", r.Channels.Weights.Select(x => x.ToString("0.00"))) + ")");
            }
            var o2 = new VideoSynth.Opt { NoSync = true, Seed = 2 };
            var r2 = VideoAnalyzer.Analyze(sc, VideoSynth.Make(sc, o2, out double c2), c2);
            Check(r2.Error.Contains("sync"), "video: missing sync flashes are reported (" + r2.Error + ")");
            var o3 = new VideoSynth.Opt { Seed = 3, ClockOff = -0.05, Drift = 700e-6 };
            var r3 = VideoAnalyzer.Analyze(sc, VideoSynth.Make(sc, o3, out double c3), c3);
            Check(r3.Error.Contains("drift"), "video: clock drift is rejected (" + r3.Error + ")");
            var o4 = new VideoSynth.Opt { Seed = 4, Clip = true };
            var r4 = VideoAnalyzer.Analyze(sc, VideoSynth.Make(sc, o4, out double c4), c4);
            Check(r4.Notes.Exists(n => n.Contains("clipped")), "video: clipping is flagged");
        }

        static readonly double[] TW = { 1, 2, 5, 10, 25, 50, 75, 100 };
        static readonly double[] TP = { 1014, 976, 748, 448, 355, 300, 271, 249 };

        static double Tail(double[] y, double sec, double dt) { int n = (int)(sec / dt); double a = 0; for (int i = y.Length - n; i < y.Length; i++) a += y[i]; return a / n; }

        static List<VerifyPoint> VerifyRun(SimPanel panel, double[] curP, Dictionary<string, double> prm, Func<string, double, double> P, Random rnd, double hold = 6)
        {
            var comp = new SimComp(Cal2Model.Make(TW, curP, prm), P); var pts = new List<VerifyPoint>();
            for (int wi = 0; wi < TW.Length; wi++) foreach (double lv in new[] { 100.0, 200, 0.7 * curP[wi], 0.9 * curP[wi] })
            {
                double w = TW[wi]; Func<double, SimScene> sc = t => new SimScene { Pct = w, Level = lv };
                var on = SimWorld.Run(panel, comp, sc, hold, 1.0 / 30); var off = SimWorld.Run(panel, null, sc, hold, 1.0 / 30);
                int e = on.YMain.Length - 1;
                pts.Add(new VerifyPoint { Pct = w, Level = lv, YOn = Tail(on.YMain, 1, on.Dt) * (1 + 0.01 * (rnd.NextDouble() - 0.5) * 2), YOff = Tail(off.YMain, 1, off.Dt), C = on.C[e], Pk = on.Pk[e], Sigma = 0.01 });
            }
            return pts;
        }

        static void Cal2Tests()
        {
            {
                var pr = new Dictionary<string, double> { ["TauUp"] = 1.2, ["TauDown"] = 4, ["SnapStep"] = 0.25 };
                var fo = new AblFollower((n, d) => pr.TryGetValue(n, out double v) ? v : d); fo.Step(0, 0.016, 400, 400, false, 1.2, 4, 0);
                fo.Step(16, 0.016, 440, 440, false, 1.2, 4, 0);   // +10 %: smoothed
                Check(fo.FT > 400 && fo.FT < 430, "snap: a 10 % change is still smoothed (" + fo.FT.ToString("0.0") + ")");
                fo.Step(32, 0.016, 700, 700, false, 1.2, 4, 0);   // +75 %: snaps
                Check(Math.Abs(fo.FT - 700) < 1e-6, "snap: a big change is followed at once");
                {
                    var q = new Dictionary<string, double> { ["NearSlow"] = 1, ["NearSlowFactor"] = 3, ["SnapStep"] = 0.4 };
                    double Move(double target) { var f = new AblFollower((n, d) => q.TryGetValue(n, out double v) ? v : d); f.Step(0, 0.016, 400, 400, false, 1.2, 4, 0); f.Step(16, 0.016, target, target, false, 1.2, 4, 0); return f.FT; }
                    double tiny = Move(404) - 400, mid = Move(400 * Math.Exp(0.17)) - 400, big = Move(400 * 2.0);
                    q["NearSlow"] = 0; double midPlain = Move(400 * Math.Exp(0.17)) - 400;
                    Check(Math.Abs(big - 400) < 1e-6 + 400 && Math.Abs(Move(800) - 800) < 1e-6, "near-point fades: a big change (x2) still snaps");
                    Check(mid < midPlain * 0.6, "near-point fades: a medium change fades slower than before (" + mid.ToString("0.000") + " vs " + midPlain.ToString("0.000") + ")");
                    { var z = new Dictionary<string, double> { ["NearSlow"] = 1, ["NearSlowTime"] = 1 }; var f2 = new AblFollower((n, d) => z.TryGetValue(n, out double v) ? v : d); f2.Step(0, 0.016, 400, 400, false, 0, 0, 0); f2.Step(16, 0.016, 400 * Math.Exp(0.17), 400 * Math.Exp(0.17), false, 0, 0, 0);
                      Check(f2.FT > 400 && f2.FT < 400 * Math.Exp(0.17) - 1, "near-point fades: works with attack/release at 0 (" + f2.FT.ToString("0.0") + ")"); }
                    Check(tiny > 0, "near-point fades: tiny changes still move");
                }
                {   // a profile cliff: the scene hardly changes (43 -> 45 nits mean) but the allowed peak falls by 36 %: must fade, not snap
                    var q = new Dictionary<string, double> { ["NearSlow"] = 1, ["NearSlowFactor"] = 3, ["SnapStep"] = 0.4 };
                    var f3 = new AblFollower((n, d) => q.TryGetValue(n, out double v) ? v : d); f3.Step(0, 0.016, 658, 80, false, 0, 0, 0, 43); f3.Step(16, 0.016, 419, 80, false, 0, 0, 0, 45);
                    Check(f3.FT > 600, "cliff: a tiny scene change with a big output change fades (" + f3.FT.ToString("0") + ")");
                    f3.Step(32, 0.016, 419, 80, false, 0, 0, 0, 200);
                    Check(Math.Abs(f3.FT - 419) < 1e-6, "cliff: a real scene change (mean x4) still snaps");
                }
                {
                    var q = new Dictionary<string, double> { ["NearSlow"] = 1, ["NearSlowFactor"] = 1, ["NearSlowTime"] = 1.5, ["SnapStep"] = 0.4, ["FarSpeed"] = 6 };
                    double Mv(double ratio) { var f = new AblFollower((n, d) => q.TryGetValue(n, out double v) ? v : d); f.Step(0, 0.016, 400, 400, false, 0, 0, 0, 100); f.Step(16, 0.016, 400 / ratio, 400 / ratio, false, 0, 0, 0, 100 * ratio); return Math.Log(400 / f.FT) / Math.Log(ratio); }
                    double nearF = Mv(1.2), farF = Mv(3.0), vfarF = Mv(10.0);
                    Check(nearF < farF && farF < vfarF && vfarF <= 1.0001, "far speed: faster for farther changes, a huge change is done within a frame or two (" + nearF.ToString("0.000") + " < " + farF.ToString("0.000") + " < " + vfarF.ToString("0.000") + ")");
                }
                pr["SnapStep"] = 0; fo.Step(48, 0.016, 300, 300, false, 1.2, 4, 0);
                Check(fo.FT > 600, "snap off: smoothing as before");
            }
            {
                var sc = Cal2Script.Build(1000, TW, TP, new Cal2Opts());
                bool mono = true; for (int i = 1; i < sc.Count; i++) if (Math.Abs(sc[i].T - (sc[i - 1].T + sc[i - 1].Dur)) > 1e-6) mono = false;
                Check(mono && sc.Count > 100, "v2 script: contiguous timeline, " + sc.Count + " steps, " + VideoScript.Total(sc).ToString("0") + " s");
                Check(sc.Any(x => x.Kind == "verify" && !x.Comp) && sc.Any(x => x.Kind == "verify" && x.Color == 2) && sc.Any(x => x.Kind == "anim" && x.ParamSet == -1) && sc.Any(x => x.Kind == "anim" && x.ParamSet == 4), "v2 script: has OFF steps, colours, baseline and every flicker candidate");
                int ex = 0; bool linkOk = true; for (int i = 1; i < sc.Count; i++) if (sc[i].Exp != sc[i - 1].Exp && !(sc[i].Kind == "black")) linkOk = false;
                Check(linkOk, "v2 script: exposure changes only start at a black step");
                Check(sc.Where(x => x.Kind == "verify" && x.Exp == 0).All(x => x.Nits > 250) && sc.Where(x => x.Kind == "verify" && x.Exp == 1).All(x => x.Nits <= 250), "v2 script: bright levels on the short exposure, dim ones on the long one");
            }
            var truth = Cal2Model.Make(TW, TP); var cw = new[] { 0.4, 0.45, 0.15 };
            var panel = new SimPanel(truth, cw, 0.45, 2.2);
            var prm = new Dictionary<string, double> { ["TauUp"] = 0, ["TauDown"] = 0 };
            Func<string, double, double> P = (n, d) => prm.TryGetValue(n, out double v) ? v : d;
            var rnd = new Random(5);

            // 1. verification: the right profile passes (headroom scenes), a tilted profile is detected and refined within a few passes
            var good = VerifyRun(panel, TP, prm, P, rnd); var rg = Cal2Verify.Evaluate(good, TW, TP, prm, cw);
            Check(rg.WorstProf < 0.04, "verify: correct profile gives small profile error (worst " + (100 * rg.WorstProf).ToString("0.0") + " %, " + rg.Headroom + " scenes, " + rg.NoHeadroom + " without headroom)");
            var cur = TP.Select((v, i) => Math.Min(1000.0, v * Math.Pow(TW[i] / 10.0, 0.1))).ToArray(); double first = 0, last = 0; int passes = 0;
            for (int pass = 0; pass < 5; pass++)
            {
                var pts = VerifyRun(panel, cur, prm, P, rnd); var r = Cal2Verify.Evaluate(pts, TW, cur, prm, cw);
                Console.WriteLine("  pass " + pass + " worst " + (100 * r.WorstProf).ToString("0.0") + " mean " + (100 * r.MeanProf).ToString("0.0") + " p " + string.Join(" ", cur.Select(x => x.ToString("0"))));
                if (pass == 0) first = r.WorstProf; last = r.WorstProf; passes = pass;
                if (r.Pass) break;
                cur = Cal2Verify.Refine(r, TW, cur, prm, cw);
            }
            double maxNode = 0; for (int i = 0; i < TW.Length; i++) maxNode = Math.Max(maxNode, Math.Abs(Math.Log(cur[i] / TP[i])));
            Check(first > 0.08, "verify: a tilted profile is detected (worst " + (100 * first).ToString("0.0") + " %)");
            Check(last < 0.04 && passes <= 4, "verify: refinement converges (worst " + (100 * last).ToString("0.0") + " % after " + (passes + 1) + " passes, nodes within " + (100 * maxNode).ToString("0.0") + " %)");

            // 2. flicker: the square grows and shrinks; the reference patch must stay constant
            Func<double, Func<double, SimScene>> tri = per => t => { double ph = (t % per) / per, f = ph < 0.5 ? ph * 2 : 2 - ph * 2; return new SimScene { Pct = 2 + 58 * f, Level = 500, RefPct = 2, RefLevel = 150 }; };
            Func<Dictionary<string, double>, double> fsOf = extra =>
            {
                var pp = new Dictionary<string, double>(extra); Func<string, double, double> PP = (n, d) => pp.TryGetValue(n, out double v) ? v : d;
                var cmp = new SimComp(Cal2Model.Make(TW, TP, pp), PP); var l = new List<FlickerSpeed>();
                foreach (double per in new[] { 4.0, 1.0 }) { var tr = SimWorld.Run(panel, cmp, tri(per), per * 4, 1.0 / 60); l.Add(Cal2Flicker.Score(tr.YRef, tr.Dt, per)); }
                return Cal2Flicker.Combine(l).FS;
            };
            double delta = Math.Log(model0Delta(truth));
            var cands = Cal2Flicker.Candidates(0.45, 2.2, delta, new Dictionary<string, double> { ["TauUp"] = 0, ["TauDown"] = 0 });
            var fs = cands.Select(fsOf).ToArray();
            Console.WriteLine("  flicker FS: " + string.Join(", ", fs.Select(x => x.ToString("0.00"))));
            int best = Cal2Flicker.Pick(fs, 0.05);
            Check(fs[0] > 1.5, "flicker: instant follower on this panel is flagged (FS " + fs[0].ToString("0.00") + ")");
            Check(best > 0 && fs[best] < 0.7 * fs[0], "flicker: a candidate setting is found that cuts the score (" + fs[0].ToString("0.00") + " -> " + fs[best].ToString("0.00") + ")");

            // 3. channel weights from the colour sweeps (shift fit)
            var ws = new[] { 1.0, 2, 5, 10, 25, 50, 75, 100 }; var relW = new double[ws.Length]; var relC = new double[3][]; for (int c = 0; c < 3; c++) relC[c] = new double[ws.Length];
            for (int i = 0; i < ws.Length; i++)
            {
                var pw = new SimPanel(truth, cw, 1e-3, 1e-3);
                foreach (int col in new[] { 0, 1, 2, 3 })
                {
                    var tr = SimWorld.Run(pw, null, t => new SimScene { Pct = ws[i], Level = 1000, Color = col }, 1.0, 1.0 / 30);
                    double y = Tail(tr.YMain, 0.3, tr.Dt); if (col == 0) relW[i] = y; else relC[col - 1][i] = y;
                }
            }
            double w0 = relW[0]; for (int i = 0; i < ws.Length; i++) relW[i] /= w0; for (int c = 0; c < 3; c++) { double c0 = relC[c][0]; for (int i = 0; i < ws.Length; i++) relC[c][i] /= c0; }
            var notes = new List<string>(); var fw = Cal2Channels.Fit(ws, relW, relC, out double frms, notes);
            double wd = fw == null ? 9 : Math.Max(Math.Abs(fw[0] - cw[0]), Math.Max(Math.Abs(fw[1] - cw[1]), Math.Abs(fw[2] - cw[2])));
            Check(fw != null && wd < 0.06, "channels: shift fit finds the weights (" + (fw == null ? "none" : string.Join("/", fw.Select(x => x.ToString("0.00")))) + " vs 0.40/0.45/0.15, rms " + (100 * frms).ToString("0.0") + " %)");
        }

        static double model0Delta(LutModel m) { return m.ProfileAt(0.02 * 500) / Math.Max(m.ProfileAt(0.6 * 500), 1); }
    }
}
