using System;

namespace AblOverlay
{
    // Scene-cut detector on the 64x64 measurement grid. A cut changes the STRUCTURE of the picture (which areas are bright), while a flash,
    // a fade or an explosion mostly changes the global gain. Signature = 8x8 block means in stops (log2 nits). Per frame:
    //   d_i = a_i - r_i, g = median(d) (global gain), S = mean|d_i - g| (structure change in stops), F = fraction of cells with |d_i - g| > 1 stop.
    // A candidate (S and F above the thresholds) must still look like itself after CutConfirm seconds (>= 2 measurements), otherwise it is a flash.
    sealed class SceneCutDetector
    {
        public double CutStruct = 0.75, CutFrac = 0.4, CutConfirm = 0.08, MinGap = 1.0, RefTau = 0.5;
        public double LastS, LastF, LastGain;
        readonly double[] r = new double[64], cand = new double[64], a = new double[64], tmp = new double[64];
        bool haveRef, haveCand; double candT, lastCut = -1e9, lastT; int candCount;

        public unsafe void Signature(float* grid, double[] o)
        {
            for (int by = 0; by < 8; by++) for (int bx = 0; bx < 8; bx++)
            {
                double s = 0; for (int j = 0; j < 8; j++) for (int i = 0; i < 8; i++) s += grid[(by * 8 + j) * 64 + bx * 8 + i];
                o[by * 8 + bx] = Math.Log(Math.Max(s / 64.0, 0.5), 2.0);
            }
        }

        // structure distance between two signatures (gain removed)
        public static double Dist(double[] x, double[] y, double[] scratch, out double frac, out double gain)
        {
            for (int i = 0; i < 64; i++) scratch[i] = x[i] - y[i];
            var s = (double[])scratch.Clone(); Array.Sort(s); gain = 0.5 * (s[31] + s[32]);
            double sum = 0; int n = 0;
            for (int i = 0; i < 64; i++) { double d = Math.Abs(scratch[i] - gain); sum += d; if (d > 1.0) n++; }
            frac = n / 64.0; return sum / 64.0;
        }

        // returns true when a cut is confirmed on this measurement
        public unsafe bool Update(double tSec, float* grid, bool damped)
        {
            Signature(grid, a);
            double dt = Math.Min(Math.Max(tSec - lastT, 0), 1.0); lastT = tSec;
            if (!haveRef) { Array.Copy(a, r, 64); haveRef = true; return false; }
            double F, G; double S = Dist(a, r, tmp, out F, out G); LastS = S; LastF = F; LastGain = G;
            if (!haveCand)
            {
                if (S >= CutStruct && F >= CutFrac && tSec - lastCut >= MinGap) { Array.Copy(a, cand, 64); haveCand = true; candT = tSec; candCount = 1; return false; }
                double k = 1.0 - Math.Exp(-dt / RefTau); for (int i = 0; i < 64; i++) r[i] += (a[i] - r[i]) * k;   // reference follows slow changes (fades, panning)
                return false;
            }
            double f2, g2; double Sc = Dist(a, cand, tmp, out f2, out g2);
            if (Sc < 0.35)
            {   // still the new picture
                candCount++; Array.Copy(a, cand, 64);
                if (tSec - candT >= CutConfirm && candCount >= 2)
                {
                    Array.Copy(cand, r, 64); haveCand = false; lastCut = tSec; return true;
                }
                return false;
            }
            // not the candidate any more: back to the old picture (flash) -> drop; otherwise a new candidate
            if (S < CutStruct * 0.5 || F < CutFrac * 0.5) { haveCand = false; return false; }
            Array.Copy(a, cand, 64); candT = tSec; candCount = 1; return false;
        }
    }
}
