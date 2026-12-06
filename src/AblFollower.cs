using System;

namespace AblOverlay
{
    // The allowed-peak follower of LUT mode as a plain class: raw target in, followed value out. Used by the LUT engine and by the
    // calibration simulator, so both run the very same code.
    public sealed class AblFollower
    {
        public double FT = -1, FPk = -1;            // followed curve_like and followed peak
        public double Pivot, Dir, Score; public bool Damped; public double BoostUntil = -1;
        readonly Func<string, double, double> P;
        public AblFollower(Func<string, double, double> getter) { P = getter; }

        public void Reset() { FT = FPk = -1; Pivot = Dir = Score = 0; Damped = false; BoostUntil = -1; }

        // nowMs: clock in ms; dt: seconds since the last step; tRaw: solved raw target; rPkc: raw peak; cutNow: scene cut flagged
        public void Step(double nowMs, double dt, double tRaw, double rPkc, bool cutNow, double tauU, double tauD, double tauR)
        {
            int cutMode = (int)P("CutMode", 0);
            if (cutNow && cutMode > 0)
            {
                if (cutMode == 1 && !Damped) { FT = tRaw; FPk = rPkc; Dir = 0; }   // snap: the picture is new, no point in fading from the old one
                else BoostUntil = nowMs + 1000.0 * P("CutBoostTime", 0.4);
            }
            if (FT < 0) { FT = tRaw; FPk = rPkc; return; }
            double ln4 = 1.3862944, lt = Math.Log(Math.Max(tRaw, 1.0)), ls = Math.Log(Math.Max(FT, 1.0));
            bool af = P("AntiFlicker", 0) > 0.5;
            double fRel = P("FlickerRelease", 2);
            if (af)
            {   // counts big up/down steps of the raw allowed peak; while damped only the rise back is slowed
                double fs = P("FlickerSwing", 0.8) * 0.6931472, fc = P("FlickerCount", 4), fw = Math.Max(P("FlickerWindow", 1.5), 0.05);
                Score = Math.Max(0, Score - dt * fc / fw);
                if (Dir == 0) { Pivot = lt; Dir = 1; }
                else if (Dir > 0) { if (lt > Pivot) Pivot = lt; else if (Pivot - lt >= fs) { Score += 1; Dir = -1; Pivot = lt; } }
                else { if (lt < Pivot) Pivot = lt; else if (lt - Pivot >= fs) { Score += 1; Dir = 1; Pivot = lt; } }
                if (Score >= fc) Damped = true; else if (Score <= 0.5) Damped = false;
            }
            else { Damped = false; Score = 0; Dir = 0; }
            if (Damped) { tauD = Math.Max(tauD, fRel); tauR = Math.Max(tauR, fRel); }
            if (nowMs < BoostUntil) { double cs = P("CutSpeed", 0.15); tauU *= cs; tauD *= cs; tauR *= cs; }
            double snap = P("SnapStep", 0);
            if (snap > 0.001 && !Damped && Math.Abs(lt - ls) >= Math.Log(1 + snap))
            {   // a big change (far from the followed value, which also catches many small steps adding up): follow at once; small ones keep the smoothing
                FT = tRaw; FPk = rPkc; return;
            }
            double tau = lt < ls ? tauU : tauD, stp = tau <= 0 ? 1e4 : ln4 * dt / tau;
            FT = Math.Exp(ls + Math.Max(-stp, Math.Min(stp, lt - ls)));
            if (rPkc >= FPk || tauR <= 0) FPk = rPkc;
            else { double lp = Math.Log(Math.Max(rPkc, 1.0)), lq = Math.Log(Math.Max(FPk, 1.0)), sp = ln4 * dt / tauR; FPk = Math.Exp(lq + Math.Max(-sp, Math.Min(0, lp - lq))); }
        }
    }
}
