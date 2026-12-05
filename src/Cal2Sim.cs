using System;
using System.Collections.Generic;
using System.Linq;

namespace AblOverlay
{
    // Calibration V2 simulator: a panel with global-gain ABL (what a QD-OLED does: the whole picture is scaled by one gain that depends on
    // the load), the real LUT-mode compensation (LutModel solve + AblFollower + NitsTable) and a reference trace for the analysers.

    sealed class SimScene
    {
        public double Pct = 100, Level = 0, Bg = 0, RefPct = 0, RefLevel = 0;   // main window (% of the screen) at Level nits, white background Bg, small reference patch
        public int Color;                                                          // 0 white, 1 red, 2 green, 3 blue (main window)
    }

    static class Cal2Model
    {
        public static LutModel Make(double[] w, double[] p, IDictionary<string, double> extra = null)
        {
            var d = new Dictionary<string, double>();
            if (extra != null) foreach (var kv in extra) d[kv.Key] = kv.Value;
            for (int i = 0; i < w.Length; i++) d[Profile.Uniform(w[i])] = p[i];
            return new LutModel((n, def) => d.TryGetValue(n, out double v) ? v : def, w);
        }
        public static double TableAt(double[] tab, double x)
        {
            double j = Math.Min(255, Math.Max(0, LutModel.PqFromNits(x) * 255.0)); int i0 = (int)Math.Floor(j); int i1 = Math.Min(255, i0 + 1);
            return tab[i0] + (tab[i1] - tab[i0]) * (j - i0);
        }
    }

    sealed unsafe class SimPanel
    {
        public readonly LutModel Truth; public readonly double[] W; public double TauAtt, TauRel, K = 1;
        public SimPanel(LutModel truth, double[] weights, double tauAtt, double tauRel) { Truth = truth; W = weights; TauAtt = tauAtt; TauRel = tauRel; }
        public double Solve(double driveLoad)
        {   // K*D = allowed peak at the output load K*load: the left side rises with K, the right side falls, so there is exactly one root (plain iteration would oscillate on steep parts)
            double D = Truth.DisplayPeak;
            if (Truth.ProfileAt(driveLoad) >= D - 1e-9) return 1.0;
            double lo = 1e-4, hi = 1.0;
            for (int i = 0; i < 50; i++) { double mid = 0.5 * (lo + hi); if (mid * D > Truth.ProfileAt(mid * driveLoad)) hi = mid; else lo = mid; }
            return 0.5 * (lo + hi);
        }
        public void Step(double dt, double driveLoad)
        {
            double kt = Solve(driveLoad), tau = kt < K ? TauAtt : TauRel;
            K += (kt - K) * (1 - Math.Exp(-dt / Math.Max(tau, 1e-4)));
        }
    }

    sealed unsafe class SimComp
    {
        public readonly LutModel Model; readonly AblFollower fol; readonly Func<string, double, double> P;
        double solvedC = -1; readonly Queue<double[]> q = new Queue<double[]>(); public int LatencySteps; public double[] Table;
        public double C, Pk;
        public SimComp(LutModel model, Func<string, double, double> p) { Model = model; P = p; fol = new AblFollower(p); Table = model.NitsTable(model.DisplayPeak, model.DisplayPeak); }
        public void Reset() { fol.Reset(); solvedC = -1; q.Clear(); }

        public void Step(double nowMs, double dt, float[] grid, float[] gridMax)
        {
            double pkc = 0;
            for (int by = 0; by < 16; by++) for (int bx = 0; bx < 16; bx++)
            {
                double bc = 0; for (int j = 0; j < 4; j++) for (int i = 0; i < 4; i++) bc += gridMax[(by * 4 + j) * 64 + bx * 4 + i];
                if (bc / 16.0 > pkc) pkc = bc / 16.0;
            }
            double c;
            fixed (float* g = grid) fixed (float* gm = gridMax)
                c = Model.SolveCurveLike(g, gm, fol.FPk < 0 ? pkc : fol.FPk, solvedC, out double m, out double pk, out double f1, out double f2, out int it);
            solvedC = c;
            fol.Step(nowMs, dt, c, pkc, false, P("TauUp", 0), P("TauDown", 0), P("TauPeakRelease", 0));
            q.Enqueue(new[] { fol.FT, fol.FPk });
            while (q.Count > LatencySteps + 1) q.Dequeue();
            var cur = q.Peek(); C = cur[0]; Pk = cur[1];
            Table = Model.NitsTable(C, Pk);
        }
    }

    static class SimWorld
    {
        public static void Grid(SimScene s, double[] W, float[] g, float[] gm, out int nWin, out int nRef)
        {
            int side = (int)Math.Round(64.0 * Math.Sqrt(s.Pct / 100.0)), o = (64 - side) / 2;
            int rs = s.RefPct > 0 ? Math.Max(1, (int)Math.Round(64.0 * Math.Sqrt(s.RefPct / 100.0))) : 0, ro = (64 - rs) / 2; nWin = 0; nRef = 0;
            double wsum = s.Color == 0 ? 1.0 : W[s.Color - 1];
            for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++)
            {
                bool inWin = y >= o && y < o + side && x >= o && x < o + side, inRef = rs > 0 && y >= ro && y < ro + rs && x >= ro && x < ro + rs;
                double v, mx;
                if (inRef) { v = s.RefLevel; mx = s.RefLevel; nRef++; }
                else if (inWin) { v = s.Level * wsum; mx = s.Level; nWin++; }
                else { v = s.Bg; mx = s.Bg; }
                g[y * 64 + x] = (float)v; gm[y * 64 + x] = (float)mx;
            }
        }

        // drive load seen by the panel (sum over channels of W_c * mean drive of channel c, in nits) for the table applied
        public static double DriveLoad(SimScene s, double[] W, double[] tab, int nWin, int nRef)
        {
            double wsum = s.Color == 0 ? 1.0 : W[s.Color - 1];
            double win = Cal2Model.TableAt(tab, s.Level) * wsum * nWin, rf = Cal2Model.TableAt(tab, s.RefLevel) * nRef;
            double bg = Cal2Model.TableAt(tab, s.Bg) * (4096 - nWin - nRef);
            return (win + rf + bg) / 4096.0;
        }

        public sealed class Trace { public double[] T, YMain, YRef, K, C, Pk; public double Dt; }

        // plays a scene function for dur seconds; comp == null means compensation OFF (identity table)
        public static Trace Run(SimPanel panel, SimComp comp, Func<double, SimScene> scene, double dur, double dt = 1.0 / 60)
        {
            int n = (int)(dur / dt); var tr = new Trace { T = new double[n], YMain = new double[n], YRef = new double[n], K = new double[n], C = new double[n], Pk = new double[n], Dt = dt };
            var g = new float[4096]; var gm = new float[4096]; var ident = Cal2Model.Make(new[] { 100.0 }, new[] { panel.Truth.DisplayPeak }).NitsTable(panel.Truth.DisplayPeak, panel.Truth.DisplayPeak);
            comp?.Reset(); panel.K = 1;
            for (int i = 0; i < n; i++)
            {
                double t = i * dt; var s = scene(t);
                Grid(s, panel.W, g, gm, out int nw, out int nr);
                if (comp != null) comp.Step(t * 1000.0, dt, g, gm);
                var tab = comp != null ? comp.Table : ident;
                panel.Step(dt, DriveLoad(s, panel.W, tab, nw, nr));
                tr.T[i] = t; tr.K[i] = panel.K; tr.C[i] = comp != null ? comp.C : 0; tr.Pk[i] = comp != null ? comp.Pk : 0;
                tr.YMain[i] = Cal2Model.TableAt(tab, s.Level) * panel.K;
                tr.YRef[i] = s.RefPct > 0 ? Cal2Model.TableAt(tab, s.RefLevel) * panel.K : tr.YMain[i];
            }
            return tr;
        }
    }
}
