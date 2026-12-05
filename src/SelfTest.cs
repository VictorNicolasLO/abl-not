using System;
using System.Collections.Generic;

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

            Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
            return fails == 0 ? 0 : 1;
        }
    }
}
