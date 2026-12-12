using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace AblOverlay
{
    // LUT mode: no overlay window and no per-frame shader on the whole desktop.
    // The GPU reduces each captured frame to a 64x64 brightness grid (one tiny pass), only that grid is read back
    // (asynchronously, no GPU stall), the ABL model picks curve_like, and the matching tone curve is written to the
    // display's gamma ramp.
    static unsafe partial class Engine
    {
        [StructLayout(LayoutKind.Sequential)] struct MAPD { public IntPtr Data; public uint RowPitch, DepthPitch; }

        static readonly ConcurrentDictionary<string, double> lutP = new ConcurrentDictionary<string, double>();

        const string MeasureHlsl = @"
Texture2D<float4> src : register(t0);
cbuffer C : register(b0) { float4 wgt; int2 size; int2 pad; };
float2 main(float4 pos : SV_Position) : SV_Target
{
    int2 cell = int2(pos.xy);
    float2 cs = float2(size) / 64.0;
    float sum = 0, sumMax = 0;
    [unroll] for (int j = 0; j < 12; j++)
    [unroll] for (int i = 0; i < 12; i++)
    {
        int2 p = min(int2((float2(cell) + (float2(i, j) + 0.5) / 12.0) * cs), size - 1);
        float3 c = src.Load(int3(p, 0)).rgb;
        float m = 80.0 * dot(c, wgt.rgb);
        sum += isnan(m) ? 0.0 : clamp(m, 0.0, 10000.0);
        float mx = 80.0 * max(c.r, max(c.g, c.b));   // brightest channel (hybrid peak)
        sumMax += isnan(mx) ? 0.0 : clamp(mx, 0.0, 10000.0);
    }
    return float2(sum, sumMax) / 144.0;
}";

        static string RunLutOnce(Config cfg)
        {
            var rel = new List<IntPtr>();
            dev = ctx = IntPtr.Zero;
            GammaRamp ramp = null; bool rampTouched = false;
            try
            {
                if (cfg.HighPriority) Native.SetPriorityClass(Native.GetCurrentProcess(), 0x80);
                Native.timeBeginPeriod(1);
                lutP.Clear(); foreach (var u in LutModel.Uniforms()) lutP[u.Name] = u.Def;   // the defaults the window shows, so an option never saved in the config still behaves as displayed
                foreach (var kv in cfg.Params) lutP[kv.Key] = kv.Value;
                lutP["Debug"] = 0;
                var model = new LutModel((n, d) => lutP.TryGetValue(n, out double v) ? v : d, Profile.Active(cfg));
                RunningShader = "LUT";

                IntPtr adapter, out6; string dname; RECT rc; bool hdr; float maxNits;
                while (true)
                {
                    if (!FindOutput(cfg.Display, out adapter, out out6, out dname, out rc, out hdr, out maxNits))
                    {
                        Status = "Display not found: " + (string.IsNullOrEmpty(cfg.Display) ? "(primary)" : cfg.Display) + " (retrying)";
                        for (int i = 0; i < 20 && !Quit; i++) Thread.Sleep(100);
                        if (Quit) return "stop"; continue;
                    }
                    if (hdr || !cfg.IdleWhenSdr) break;
                    Status = "Waiting: HDR is OFF on " + dname + " (turn it on in Windows display settings)";
                    Com.Rel(adapter); Com.Rel(out6);
                    for (int i = 0; i < 20 && !Quit; i++) Thread.Sleep(100);
                    if (Quit) return "stop";
                }
                rel.Add(adapter); rel.Add(out6);
                int W = rc.R - rc.L, H = rc.B - rc.T;
                Log.Write("LUT mode on " + dname + " " + W + "x" + H + ", HDR " + (hdr ? "on" : "OFF") + ".");

                Com.Ck(Native.D3D11CreateDevice(adapter, 0, IntPtr.Zero, 1, IntPtr.Zero, 0, 7, out dev, out _, out ctx), "D3D11CreateDevice");
                rel.Add(ctx); rel.Add(dev);
                if (cfg.GpuPriority && Com.QI(dev, IID_DxgiDevice, out IntPtr dxd) >= 0) { ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Com.S(dxd, 10))(dxd, 7); Com.Rel(dxd); }
                Com.Ck(Com.QI(out6, IID_Output5, out IntPtr out5), "IDXGIOutput5 (needs Windows 10 1803+)"); rel.Add(out5);
                uint dfmt = 10; IntPtr dup;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint*, IntPtr*, int>)Com.S(out5, 26))(out5, dev, 0, 1, &dfmt, &dup),
                    "DuplicateOutput1 (HDR must be ON; on hybrid-GPU laptops run on the GPU that drives this display)");
                rel.Add(dup);

                // GPU resources: capture copy, 64x64 R32G32F grid (mean luma, brightest channel), 3 staging textures, shaders, constants
                IntPtr capTex = MakeTex(W, H, 10, 1, 8, 0), capSrv = MakeSrv(capTex); rel.Add(capTex); rel.Add(capSrv);
                IntPtr cell = MakeTex(64, 64, 16, 1, 8 | 32, 0), cellRtv = MakeRtv(cell); rel.Add(cell); rel.Add(cellRtv);
                const int N = 3; var stg = new IntPtr[N];
                for (int i = 0; i < N; i++)
                {
                    TD d = new TD { W = 64, H = 64, Mip = 1, Arr = 1, Fmt = 16, SC = 1, Usage = 3, Bind = 0, Cpu = 0x20000 }; IntPtr t;
                    Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, TD*, IntPtr, IntPtr*, int>)Com.S(dev, 5))(dev, &d, IntPtr.Zero, &t), "CreateTexture2D(staging)");
                    stg[i] = t; rel.Add(t);
                }
                IntPtr ps = MakePs(MeasureHlsl, "main"); rel.Add(ps);
                string vsSrc = "struct O{float4 p:SV_Position;float2 uv:TEXCOORD;};O main(uint id:SV_VertexID){O o;o.uv=float2((id<<1)&2,id&2);o.p=float4(o.uv*float2(2,-2)+float2(-1,1),0,1);return o;}";
                IntPtr vsBlob = Compile(vsSrc, "main", "vs_5_0"), vs;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, void*, UIntPtr, IntPtr, IntPtr*, int>)Com.S(dev, 12))(dev,
                    (void*)((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.S(vsBlob, 3))(vsBlob),
                    ((delegate* unmanaged[Stdcall]<IntPtr, UIntPtr>)Com.S(vsBlob, 4))(vsBlob), IntPtr.Zero, &vs), "CreateVertexShader");
                rel.Add(vs); Com.Rel(vsBlob);
                BD bd = new BD { ByteWidth = 32, Bind = 4 }; IntPtr cbuf;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, BD*, IntPtr, IntPtr*, int>)Com.S(dev, 3))(dev, &bd, IntPtr.Zero, &cbuf), "CreateBuffer"); rel.Add(cbuf);
                float* cb = stackalloc float[8]; cb[0] = 0.2126f; cb[1] = 0.7152f; cb[2] = 0.0722f; if (cfg.UseChannelWeights && cfg.Experimental) { var cw = Calib.ParseWeights(cfg.ChannelWeights); cb[0] = (float)cw[0]; cb[1] = (float)cw[1]; cb[2] = (float)cw[2]; } cb[3] = 0; ((int*)cb)[4] = W; ((int*)cb)[5] = H; cb[6] = 0; cb[7] = 0;
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void*, void*, uint, uint, void>)Com.S(ctx, 48))(ctx, cbuf, 0, null, cb, 0, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, void>)Com.S(ctx, 24))(ctx, 4);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint, void>)Com.S(ctx, 11))(ctx, vs, null, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.S(ctx, 16))(ctx, 0, 1, &cbuf);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint, void>)Com.S(ctx, 9))(ctx, ps, null, 0);
                VP vp = new VP { W = 64, H = 64, Max = 1 };
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, VP*, void>)Com.S(ctx, 44))(ctx, 1, &vp);

                ramp = new GammaRamp(dname);
                Status = "Running - LUT mode (gamma ramp) on " + dname + " (" + W + "x" + H + ")";
                Log.Write("LUT mode running: capture -> 64x64 GPU grid -> gamma ramp.");

                var sw = Stopwatch.StartNew(); LutDebug.Begin();
                byte* info = stackalloc byte[64];
                float* grid = stackalloc float[4096]; float* gridMax = stackalloc float[4096];
                int head = 0, tail = 0, count = 0;
                bool haveSmooth = false; double sMean = 0, sPeak = 0, sF1 = 0, sF2 = 0, lastT = 0, rMean = 0, rPeak = 0, rF1 = 0, rF2 = 0, sPkc = 0, rPkc = 0, lastPkc = -1, fT = -1, fPk = -1, flkPivot = 0, flkDir = 0, flkScore = 0; bool flkDamped = false;
                var cutDet = new SceneCutDetector(); var follower = new AblFollower((n, d) => (model.AblFreeOn && (n == "NearSlow" || n == "SnapStep" || n == "AntiFlicker")) ? 0 : (lutP.TryGetValue(n, out double fv) ? fv : d)); double cutBoostUntil = -1; bool cutNow = false; double lastMeasT = -1e9, solvedC = -1, dMean = 0, dPeak = 0, dF1 = 0, dF2 = 0; int dIters = 0; double target = model.DisplayPeak, lastApplied = -1, lastSetT = -1e9, lastCheckT = 0, fpsT = 0; int measures = 0, updates = 0; bool warned = false;
                string result = "stop"; double[] dtmRaw = new double[256], dtmHist = new double[256]; double dtmS = 0, dtmLastT = 0, dtmLastDirtyS = 0, dtmLastDirtyT = 0; bool dtmDirty = false;

                ushort[] lastRamp = null; string runStatus = "Running - LUT mode (gamma ramp) on " + dname + " (" + W + "x" + H + ")", pausedStatus = "Paused (overlay off) - LUT mode on " + dname;
                while (!Quit)
                {
                    if (!Enabled)
                    {   // paused: put the display back to identity
                        if (rampTouched) { ramp.Restore(); rampTouched = false; lastApplied = -1; lastRamp = null; }
                        Status = pausedStatus; Thread.Sleep(50); continue;
                    }
                    Status = runStatus;

                    bool poll = lutP.TryGetValue("LutPollNoWait", out double pw) && pw > 0.5;
                    // wake up every ramp period even when no new desktop frame arrives, so the attack/release fades keep stepping at LutMaxHz
                    uint tickMs = (uint)Math.Max(1, Math.Min(16, Math.Round(1000.0 / Math.Max(1, lutP.TryGetValue("LutMaxHz", out double thz) ? thz : 60))));   // busy-poll instead of sleeping until the next frame
                    IntPtr res = IntPtr.Zero;
                    double measHz0 = lutP.TryGetValue("LutMeasHz", out double mz0) ? mz0 : 0, tDue = sw.Elapsed.TotalMilliseconds - lastMeasT;
                    int hr;
                    if (measHz0 >= 0.05 && tDue < 1000.0 / measHz0 - 1)
                    {   // low measurement rate: no need to touch the desktop duplication until the next measurement is due (saves the per-frame acquire/release while a game runs at 100+ fps)
                        Thread.Sleep((int)Math.Max(1, Math.Min(tickMs, 1000.0 / measHz0 - tDue)));
                        hr = unchecked((int)0x887A0027);
                    }
                    else hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, byte*, IntPtr*, int>)Com.S(dup, 8))(dup, poll ? 0u : tickMs, info, &res);
                    if (hr == unchecked((int)0x887A0026)) { Log.Write("Desktop duplication lost (display mode change?). Restarting..."); result = "restart"; break; }
                    if (hr >= 0)
                    {
                        uint accumulated = *(uint*)(info + 16);
                        double measHz = lutP.TryGetValue("LutMeasHz", out double mzv) ? mzv : 0, tNow = sw.Elapsed.TotalMilliseconds;   // low rates: skip the GPU measurement for most frames
                        bool measDue = measHz < 0.05 || tNow - lastMeasT >= 1000.0 / measHz;
                        if (accumulated > 0 && measDue && count < N && Com.QI(res, IID_Tex2D, out IntPtr ft) >= 0)
                        {
                            lastMeasT = tNow;
                            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Com.S(ctx, 47))(ctx, capTex, ft);   // CopyResource
                            Com.Rel(ft);
                            IntPtr srv = capSrv, rtv = cellRtv;
                            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.S(ctx, 8))(ctx, 0, 1, &srv);               // PSSetShaderResources
                            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Com.S(ctx, 33))(ctx, 1, &rtv, IntPtr.Zero); // OMSetRenderTargets
                            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)Com.S(ctx, 13))(ctx, 3, 0);                           // Draw
                            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Com.S(ctx, 47))(ctx, stg[head], cell);           // copy grid to staging
                            head = (head + 1) % N; count++; measures++;
                        }
                        Com.Rel(res);
                        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.S(dup, 14))(dup);   // ReleaseFrame
                    }
                    else if (hr != unchecked((int)0x887A0027)) { Log.Write("AcquireNextFrame 0x" + hr.ToString("X8")); Thread.Sleep(100); }
                    else if (poll) Thread.Yield();

                    // read back finished grids without waiting (newest wins)
                    bool fresh = false;
                    double mzS = lutP.TryGetValue("LutMeasHz", out double mzs) ? mzs : 0; bool sync = lutP.TryGetValue("LutSyncReadback", out double sv) ? sv > 0.5 : !(mzS >= 0.05 && mzS <= 15);   // low measurement rates: do not block the CPU waiting for the GPU (a 1-frame lag does not matter there)   // wait for this frame's measurement (no 1-frame lag)
                    while (count > 0)
                    {
                        MAPD m;
                        int mh = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, MAPD*, int>)Com.S(ctx, 14))(ctx, stg[tail], 0, 1, sync ? 0u : 0x100000u, &m);   // Map(READ) - waits for the GPU when sync, else DO_NOT_WAIT
                        if (mh == unchecked((int)0x887A000A)) break;                     // still being written by the GPU
                        if (mh >= 0)
                        {
                            for (int y = 0; y < 64; y++) { float* row = (float*)((byte*)m.Data + (long)y * m.RowPitch); for (int x = 0; x < 64; x++) { grid[y * 64 + x] = row[x * 2]; gridMax[y * 64 + x] = row[x * 2 + 1]; } }
                            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Com.S(ctx, 15))(ctx, stg[tail], 0);      // Unmap
                            fresh = true;
                            if (model.DtmOn || model.AblFreeMode == 3)
                            {   // dynamic tone mapping first: the scene histogram and peak (smoothed in time), then the grid goes through the table so the later stages see the compressed image
                                double dtn = Math.Min(Math.Max((sw.Elapsed.TotalMilliseconds - dtmLastT) / 1000.0, 0), 1.0); dtmLastT = sw.Elapsed.TotalMilliseconds;
                                double raw = model.DtmHistogram(gridMax, dtmRaw, lutP.TryGetValue("DtmPeakPct", out double dpp) ? dpp : 99.9) * (lutP.TryGetValue("DtmPeakMargin", out double dpm) ? dpm : 1.5);
                                double dsm = lutP.TryGetValue("DtmSmooth", out double dsv) ? dsv : 0.3, da = dsm <= 0 ? 1.0 : 1.0 - Math.Exp(-dtn / dsm);
                                if (dtmS <= 0) da = 1.0; for (int b = 0; b < 256; b++) dtmHist[b] += (dtmRaw[b] - dtmHist[b]) * da;
                                double drl = lutP.TryGetValue("DtmRelease", out double drv) ? drv : 1.0;
                                raw = Math.Min(raw, 10000.0); dtmS = raw >= dtmS ? raw : Math.Max(raw, dtmS * Math.Exp(-dtn / Math.Max(drl, 1e-3) * 1.386));   // instant attack, release = s per 4x change
                                model.DtmHistCur = dtmHist; model.DtmSCur = dtmS; bool pre = model.DtmOn && model.AblFreeMode != 3; model.DtmTab = pre ? model.DtmTable(dtmHist, dtmS) : null; if (Math.Abs(dtmS - dtmLastDirtyS) > 0.01 * dtmS || sw.Elapsed.TotalMilliseconds - dtmLastDirtyT > 150) { dtmDirty = true; dtmLastDirtyS = dtmS; dtmLastDirtyT = sw.Elapsed.TotalMilliseconds; }
                                if (pre) { model.DtmApply(grid, model.DtmTab); model.DtmApply(gridMax, model.DtmTab); }
                            }
                            else model.DtmTab = null;
                        }
                        tail = (tail + 1) % N; count--;
                    }
                    double now = sw.Elapsed.TotalMilliseconds;

                    double maxHz = lutP.TryGetValue("LutMaxHz", out double mhz) ? Math.Max(1, mhz) : 60, minChg = lutP.TryGetValue("LutMinChange", out double mc) ? mc : 2;
                    double interval = 1000.0 / maxHz;
                    if (fresh)
                    {
                        double sum = 0, thr1 = lutP.TryGetValue("Thr1", out double t1) ? t1 : 250, thr2 = lutP.TryGetValue("Thr2", out double t2) ? t2 : 500; int n1 = 0, n2 = 0;
                        for (int i = 0; i < 4096; i++) { float v = grid[i]; sum += v; if (v > thr1) n1++; if (v > thr2) n2++; }
                        double pk = 0, pkc = 0;
                        for (int by = 0; by < 16; by++) for (int bx = 0; bx < 16; bx++)
                        {
                            double b = 0; for (int j = 0; j < 4; j++) for (int i = 0; i < 4; i++) b += grid[(by * 4 + j) * 64 + bx * 4 + i];
                            if (b / 16.0 > pk) pk = b / 16.0;
                            double bc = 0; for (int j = 0; j < 4; j++) for (int i = 0; i < 4; i++) bc += gridMax[(by * 4 + j) * 64 + bx * 4 + i];
                            if (bc / 16.0 > pkc) pkc = bc / 16.0;
                        }
                        {
                            int cm = (int)(lutP.TryGetValue("CutMode", out double cmv) ? cmv : 0);
                            if (cm > 0)
                            {
                                cutDet.CutStruct = lutP.TryGetValue("CutStruct", out double c1v) ? c1v : 0.75; cutDet.CutFrac = lutP.TryGetValue("CutFrac", out double c2v) ? c2v : 0.4;
                                cutDet.CutConfirm = lutP.TryGetValue("CutConfirm", out double c3v) ? c3v : 0.08; cutDet.MinGap = lutP.TryGetValue("CutMinGap", out double c4v) ? c4v : 1.0;
                                if (cutDet.Update(now / 1000.0, grid, flkDamped)) cutNow = true;
                            }
                        }
                        rMean = sum / 4096.0; rPeak = pk; rPkc = pkc; rF1 = n1 / 4096.0; rF2 = n2 / 4096.0;
                        if (!haveSmooth) { sMean = rMean; sPeak = rPeak; sPkc = rPkc; sF1 = rF1; sF2 = rF2; haveSmooth = true; lastT = now; }
                    }
                    if (haveSmooth && (fresh || now - lastSetT >= interval))
                    {
                        // smoothing runs on elapsed time, not on measurements, so a high update rate also gives smoother fades
                        double dt = Math.Min((now - lastT) / 1000.0, 5.0); lastT = now;
                        double tauU = lutP.TryGetValue("TauUp", out double tu) ? tu : 0, tauD = lutP.TryGetValue("TauDown", out double td) ? td : 0;
                        double tauR = lutP.TryGetValue("TauPeakRelease", out double tpr) ? tpr : 0;
                        if (model.AblFreeOn) { tauU = 0; tauD = lutP.TryGetValue("AblFreeRelease", out double afr) ? afr : 1.0; }   // darken at once when the scene gets brighter; brighten back at this speed
                        if (model.AblFreeOn || (lutP.TryGetValue("LinearFollow", out double lf) ? lf > 0.5 : true))
                        {
                            // raw measurement, then the allowed peak follows its target at constant speed in log brightness
                            // (time = seconds for a 4x change); the peak rises instantly and falls at constant speed
                            sMean = rMean; sPeak = rPeak; sF1 = rF1; sF2 = rF2;
                            if (fresh || solvedC < 0) solvedC = model.AblFreeOn ? model.SolveFree(grid, gridMax, fPk < 0 ? rPkc : fPk, out dMean, out dPeak, out dF1, out dF2, out dIters) : model.SolveCurveLike(grid, gridMax, fPk < 0 ? rPkc : fPk, solvedC, out dMean, out dPeak, out dF1, out dF2, out dIters);   // allowed peak consistent with the lifted image
                            double tRaw = solvedC;
                            follower.Step(now, dt, tRaw, rPkc, cutNow, tauU, tauD, tauR, rMean);
                            if (cutNow) cutNow = false;
                            fT = follower.FT; fPk = follower.FPk; flkDamped = follower.Damped;
                            sPkc = fPk; target = fT;
                        }
                        else
                        {
                            double tau = rMean > sMean ? tauU : tauD;
                            double a = tau <= 0 ? 1.0 : 1.0 - Math.Exp(-dt / tau);
                            sMean += (rMean - sMean) * a; sPeak += (rPeak - sPeak) * a; sF1 += (rF1 - sF1) * a; sF2 += (rF2 - sF2) * a;
                            double ar = tauR <= 0 ? 1.0 : 1.0 - Math.Exp(-dt / Math.Max(tauR, 1e-3));
                            sPkc = rPkc >= sPkc ? rPkc : sPkc + (rPkc - sPkc) * ar;   // peak: instant attack, slow release
                            target = model.CurveLike(sMean, sPeak, sF1, sF2);
                        }
                        LutDebug.Push(now / 1000.0, sMean, sPeak, sPkc, target, sF1, sF2);
                        if (now - lastSetT >= interval && (lastApplied < 0 || Math.Abs(target - lastApplied) >= minChg || ((model.HybridOn || model.AblFreeOn) && Math.Abs(sPkc - lastPkc) >= minChg) || ((model.DtmOn || model.AblFreeMode == 3) && dtmDirty)))
                        {
                            lastRamp = model.BuildRamp(target, sPkc); LutDebug.SetRamp(lastRamp);
                            bool ok = ramp.Apply(lastRamp); rampTouched = true;
                            if (!ok && !warned) { Log.Write("Windows did not accept the gamma ramp (rejected or overwritten)."); warned = true; }
                            lastApplied = target; lastPkc = sPkc; lastSetT = now; updates++; dtmDirty = false;
                        }
                    }
                    if (rampTouched && lastRamp != null && now - lastCheckT > 3000)
                    {   // Windows/drivers can reset the ramp: re-apply if it no longer matches
                        lastCheckT = now;
                        if (!ramp.Matches(lastRamp)) ramp.Apply(lastRamp);
                    }
                    if (now - fpsT > 1000)
                    {
                        double sec = (now - fpsT) / 1000.0;
                        double win = Math.Min(1, Math.Max(0, sMean / Math.Max(sPeak, 1.0))) * 100.0;
                        Perf = (measures / sec).ToString("0") + " meas/s | " + (updates / sec).ToString("0") + " ramp/s | curve_like " + lastApplied.ToString("0") + " nits | mean " + sMean.ToString("0") + " nits | window ~" + win.ToString("0") + "%" + ((model.DtmOn || model.AblFreeMode == 3) ? " | DTM scene peak " + dtmS.ToString("0") + " -> target " + (model.AblFreeMode == 3 ? lastApplied : model.DtmTarget).ToString("0") + (dtmS <= (model.AblFreeMode == 3 ? lastApplied : model.DtmTarget) * 1.0005 ? " (nothing above the target: no change)" : " (compressing)") : "");
                        fpsT = now; measures = updates = 0;
                    }
                }
                return result;
            }
            finally
            {
                try { if (ramp != null) { ramp.Restore(); ramp.Dispose(); } } catch { }
                lutP.Clear(); Perf = ""; LutDebug.End();
                for (int i = rel.Count - 1; i >= 0; i--) { try { Com.Rel(rel[i]); } catch { } }
            }
        }
    }
}

namespace AblOverlay
{
    // live numbers from the LUT engine for the "LUT live view" window
    static class LutDebug
    {
        public struct Sample { public double T, Mean, Peak, PeakCh, Target; }
        const int Cap = 16384;
        static readonly object lk = new object();
        static Sample[] ring = new Sample[Cap]; static int count;
        static ushort[] ramp; static double f1, f2;
        public static volatile bool Active;
        public static void Begin() { lock (lk) { count = 0; ramp = null; } Active = true; }
        public static void End() { Active = false; }
        public static void Push(double t, double mean, double peak, double peakCh, double target, double a1, double a2)
        {
            lock (lk) { ring[count % Cap] = new Sample { T = t, Mean = mean, Peak = peak, PeakCh = peakCh, Target = target }; count++; f1 = a1; f2 = a2; }
        }
        public static void SetRamp(ushort[] r) { lock (lk) ramp = (ushort[])r.Clone(); }
        // samples of the last `seconds`, oldest first
        public static Sample[] Recent(double seconds, out ushort[] rampCopy, out double area1, out double area2)
        {
            lock (lk)
            {
                rampCopy = ramp; area1 = f1; area2 = f2;
                int n = Math.Min(count, Cap); if (n == 0) return new Sample[0];
                var l = new System.Collections.Generic.List<Sample>(); double tn = ring[(count - 1) % Cap].T;
                for (int i = count - n; i < count; i++) { var s = ring[i % Cap]; if (tn - s.T <= seconds) l.Add(s); }
                return l.ToArray();
            }
        }
    }
}
