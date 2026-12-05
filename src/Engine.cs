using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AblOverlay
{
    public class DisplayInfo { public string Name; public int W, H; public bool Hdr; public float MaxNits; public override string ToString() { return Name + "  " + W + "x" + H + (Hdr ? "  HDR on" : "  HDR off"); } }

    // Runs the shader on a background thread: capture -> shader passes -> overlay window.
    static unsafe partial class Engine
    {
        static readonly Guid IID_Factory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        static readonly Guid IID_Factory2 = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
        static readonly Guid IID_Output5 = new Guid("80A07424-AB52-42EB-833C-0C42FD282D98");
        static readonly Guid IID_Output6 = new Guid("068346e8-aaec-4b84-add7-137f513f77a1");
        static readonly Guid IID_Tex2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
        static readonly Guid IID_SC2 = new Guid("a8be2ac4-199f-4946-b331-79599fb98de7");
        static readonly Guid IID_DxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        static readonly Guid IID_SC3 = new Guid("94d99bdb-f1f8-4ab0-b236-7da0170edab1");


        // ---------------- public control surface (used by the GUI) ----------------
        public static volatile bool Quit;
        public static volatile bool Enabled = true;      // overlay visible
        public static volatile bool DebugOn;
        public static volatile string Status = "Stopped";
        public static volatile string Perf = "";
        public static volatile string RunningShader = "";
        static Thread thread;
        static float[] live; static Dictionary<string, int> liveIdx;
        public static bool Running { get { var t = thread; return t != null && t.IsAlive; } }

        public static void Start(Config cfg)
        {
            if (Running) return;
            Quit = false; Status = "Starting..."; Perf = "";
            var c = cfg;
            thread = new Thread(() => Loop(c)) { IsBackground = true, Name = "AblEngine" };
            thread.Start();
        }
        public static void Stop()
        {
            Quit = true; var t = thread;
            if (t != null && t.IsAlive) t.Join(6000);
            thread = null; Status = "Stopped"; Perf = "";
        }
        // live update of a shader uniform while running
        public static void SetParam(string name, double v)
        {
            if (name == "Debug") DebugOn = v > 0.5;
            lutP[name] = v;
            var l = live; var ix = liveIdx;
            if (l != null && ix != null && ix.TryGetValue(name, out int i)) l[i] = (float)v;
        }

        static void Loop(Config cfg)
        {
            while (!Quit)
            {
                string r;
                try { r = cfg.Mode == 1 ? RunLutOnce(cfg) : RunOnce(cfg); }
                catch (Exception e)
                {
                    Log.Write("Error: " + e.Message);
                    string first = e.Message; int nl = first.IndexOf('\n'); if (nl > 0) first = first.Substring(0, nl);
                    Status = "Error: " + first; Perf = ""; return;
                }
                if (r != "restart") break;
                Status = "Display changed, restarting..."; Thread.Sleep(1000);
            }
            if (!Quit) Status = "Stopped";
        }

        public static List<DisplayInfo> ListDisplays()
        {
            var l = new List<DisplayInfo>();
            try
            {
                Guid fid = IID_Factory1; if (Native.CreateDXGIFactory1(ref fid, out IntPtr f) < 0) return l;
                for (uint ai = 0; ; ai++)
                {
                    IntPtr ad; if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.S(f, 12))(f, ai, &ad) < 0) break;
                    for (uint oi = 0; ; oi++)
                    {
                        IntPtr o; if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.S(ad, 7))(ad, oi, &o) < 0) break;
                        if (Com.QI(o, IID_Output6, out IntPtr o6) >= 0)
                        {
                            OUTDESC1 d; ((delegate* unmanaged[Stdcall]<IntPtr, OUTDESC1*, int>)Com.S(o6, 27))(o6, &d);
                            if (d.Attached != 0) l.Add(new DisplayInfo { Name = new string(d.Name), W = d.Rc.R - d.Rc.L, H = d.Rc.B - d.Rc.T, Hdr = d.ColorSpace == 12, MaxNits = d.MaxL });
                            Com.Rel(o6);
                        }
                        Com.Rel(o);
                    }
                    Com.Rel(ad);
                }
                Com.Rel(f);
            }
            catch { }
            return l;
        }

        // ---------------- overlay window ----------------
        static IntPtr hwnd;
        static bool classRegistered;
        static WndProcD wndProc = WndProc;
        static IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            if (m == 0x312) { if ((int)w == 1) { Enabled = !Enabled; Log.Write("Overlay " + (Enabled ? "ON" : "OFF")); } else if ((int)w == 2) { DebugOn = !DebugOn; Log.Write("Debug " + (DebugOn ? "ON" : "OFF")); } return IntPtr.Zero; }
            if (m == 0x2 || m == 0x10) return IntPtr.Zero;
            return Native.DefWindowProcW(h, m, w, l);
        }

        // ---------------- display + HDR detection ----------------
        static bool FindOutput(string wanted, out IntPtr adapter, out IntPtr output6, out string name, out RECT rect, out bool hdr, out float maxNits)
        {
            adapter = output6 = IntPtr.Zero; name = ""; rect = default; hdr = false; maxNits = 0;
            Guid fid = IID_Factory1; Com.Ck(Native.CreateDXGIFactory1(ref fid, out IntPtr f), "CreateDXGIFactory1");
            try
            {
                for (uint ai = 0; ; ai++)
                {
                    IntPtr ad; if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.S(f, 12))(f, ai, &ad) < 0) break;
                    for (uint oi = 0; ; oi++)
                    {
                        IntPtr o; if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.S(ad, 7))(ad, oi, &o) < 0) break;
                        if (Com.QI(o, IID_Output6, out IntPtr o6) >= 0)
                        {
                            OUTDESC1 d; ((delegate* unmanaged[Stdcall]<IntPtr, OUTDESC1*, int>)Com.S(o6, 27))(o6, &d);
                            string nm = new string(d.Name);
                            bool primary = d.Rc.L == 0 && d.Rc.T == 0;
                            bool match = d.Attached != 0 && (string.IsNullOrEmpty(wanted) ? primary : string.Equals(nm, wanted, StringComparison.OrdinalIgnoreCase));
                            if (match) { adapter = ad; output6 = o6; name = nm; rect = d.Rc; hdr = d.ColorSpace == 12; maxNits = d.MaxL; Com.Rel(o); Com.Rel(f); return true; }
                            Com.Rel(o6);
                        }
                        Com.Rel(o);
                    }
                    Com.Rel(ad);
                }
            }
            finally { }
            Com.Rel(f); return false;
        }

        // ---------------- GPU helpers ----------------
        // per thread: the engine (overlay or LUT) and the test-pattern window run on different threads, each with its own D3D device
        [ThreadStatic] static IntPtr dev;
        [ThreadStatic] static IntPtr ctx;
        static IntPtr MakeTex(int w, int h, uint fmt, int mips, uint bind, uint misc)
        {
            TD d = new TD { W = (uint)w, H = (uint)h, Mip = (uint)mips, Arr = 1, Fmt = fmt, SC = 1, Usage = 0, Bind = bind, Misc = misc }; IntPtr t;
            Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, TD*, IntPtr, IntPtr*, int>)Com.S(dev, 5))(dev, &d, IntPtr.Zero, &t), "CreateTexture2D");
            return t;
        }
        static IntPtr MakeSrv(IntPtr res) { IntPtr v; Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Com.S(dev, 7))(dev, res, IntPtr.Zero, &v), "CreateSRV"); return v; }
        static IntPtr MakeRtv(IntPtr res) { IntPtr v; Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Com.S(dev, 9))(dev, res, IntPtr.Zero, &v), "CreateRTV"); return v; }
        static IntPtr Compile(string src, string entry, string target)
        {
            byte[] b = Encoding.ASCII.GetBytes(src); IntPtr code, err;
            int hr; fixed (byte* p = b) hr = Native.D3DCompile(p, (UIntPtr)b.Length, "abl.hlsl", IntPtr.Zero, IntPtr.Zero, entry, target, 1u << 15, 0, out code, out err);
            if (hr < 0)
            {
                string msg = "";
                if (err != IntPtr.Zero) msg = Marshal.PtrToStringAnsi(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.S(err, 3))(err));
                throw new Exception("HLSL compile failed (" + entry + "):\n" + msg);
            }
            return code;
        }
        static IntPtr MakePs(string src, string entry)
        {
            IntPtr blob = Compile(src, entry, "ps_5_0"); IntPtr ps;
            void* ptr = (void*)((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.S(blob, 3))(blob);
            UIntPtr len = ((delegate* unmanaged[Stdcall]<IntPtr, UIntPtr>)Com.S(blob, 4))(blob);
            Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, void*, UIntPtr, IntPtr, IntPtr*, int>)Com.S(dev, 15))(dev, ptr, len, IntPtr.Zero, &ps), "CreatePixelShader");
            Com.Rel(blob); return ps;
        }


        static string RunOnce(Config cfg)
        {
            var rel = new List<IntPtr>();   // COM objects to release at the end (in reverse)
            hwnd = IntPtr.Zero; dev = ctx = IntPtr.Zero;
            try
            {
                if (cfg.HighPriority) Native.SetPriorityClass(Native.GetCurrentProcess(), 0x80); // HIGH
                Native.timeBeginPeriod(1);

                // shader
                string fxPath = Paths.ShaderPath(cfg.Shader);
                if (!File.Exists(fxPath)) throw new Exception("Shader not found: " + fxPath);
                var unis = new List<Uni>(); var texs = new List<Tex>(); var passes = new List<PassInfo>();
                string hlsl = Fx.Transpile(Profile.LoadShader(cfg, fxPath), unis, texs, passes);
                var vals = new float[(2 + unis.Count / 4 + 1) * 4];
                var idx = new Dictionary<string, int>();
                foreach (var u in unis)
                {
                    double v = cfg.Params.TryGetValue(u.Name, out double pv) ? pv : u.Def;
                    if (cfg.UseChannelWeights && cfg.Experimental)
                    {   // fitted per-channel power weights (Calibrate > Fit channel weights) replace the luma estimate
                        var cw = Calib.ParseWeights(cfg.ChannelWeights);
                        if (u.Name == "UsePowerWeights") v = 1; else if (u.Name == "WeightR") v = cw[0]; else if (u.Name == "WeightG") v = cw[1]; else if (u.Name == "WeightB") v = cw[2];
                    }
                    int ix = u.Slot * 4 + "xyzw".IndexOf(u.Comp);
                    vals[ix] = (float)v; idx[u.Name] = ix;
                }
                int dbgIdx = idx.TryGetValue("Debug", out int di) ? di : -1;
                DebugOn = dbgIdx >= 0 && vals[dbgIdx] > 0.5f;
                live = vals; liveIdx = idx;
                RunningShader = cfg.Shader;

                // wait for HDR + display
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
                Log.Write("Display " + dname + " " + W + "x" + H + ", HDR " + (hdr ? "on" : "OFF") + ", panel reports " + maxNits.ToString("0") + " nits peak.");

                // device
                Com.Ck(Native.D3D11CreateDevice(adapter, 0, IntPtr.Zero, 1 /*SINGLETHREADED*/, IntPtr.Zero, 0, 7, out dev, out _, out ctx), "D3D11CreateDevice");
                rel.Add(ctx); rel.Add(dev);
                if (cfg.GpuPriority && Com.QI(dev, IID_DxgiDevice, out IntPtr dxd) >= 0)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Com.S(dxd, 10))(dxd, 7);   // SetGPUThreadPriority(7)
                    Com.Rel(dxd);
                }
                // duplication
                Com.Ck(Com.QI(out6, IID_Output5, out IntPtr out5), "IDXGIOutput5 (needs Windows 10 1803+)"); rel.Add(out5);
                uint dfmt = 10; IntPtr dup;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint*, IntPtr*, int>)Com.S(out5, 26))(out5, dev, 0, 1, &dfmt, &dup),
                    "DuplicateOutput1 (HDR must be ON; on hybrid-GPU laptops run on the GPU that drives this display)");
                rel.Add(dup);

                // window
                IntPtr inst = Native.GetModuleHandleW(null);
                if (!classRegistered) { var wc = new WNDCLASS { Proc = wndProc, Inst = inst, Class = "AblOverlayWnd" }; Native.RegisterClassW(ref wc); classRegistered = true; }
                hwnd = Native.CreateWindowExW(0x08 | 0x80000 | 0x20 | 0x80 | 0x08000000, "AblOverlayWnd", "abl-not", 0x80000000, rc.L, rc.T, W, H, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
                Native.SetLayeredWindowAttributes(hwnd, 0, 255, 2);
                if (cfg.ExcludeFromCapture && !Native.SetWindowDisplayAffinity(hwnd, 0x11)) Log.Write("Warning: could not exclude the overlay from capture (needs Windows 10 2004+). Expect a feedback loop.");
                Native.ShowWindow(hwnd, 4);
                Native.SetWindowPos(hwnd, new IntPtr(-1), rc.L, rc.T, W, H, 0x10 | 0x40);
                uint mod = 0x2 | 0x1 | 0x4000;
                Native.RegisterHotKey(hwnd, 1, mod, (uint)cfg.HotkeyToggle); Native.RegisterHotKey(hwnd, 2, mod, (uint)cfg.HotkeyDebug);
                bool shown = true;

                // swap chain (FP16 scRGB, flip model, waitable, tearing)
                IntPtr fac2 = IntPtr.Zero; Guid f2id = IID_Factory2;
                int fhr = Native.CreateDXGIFactory2(0, ref f2id, out fac2);
                if (fhr < 0 || fac2 == IntPtr.Zero)
                {   // fallback: the factory that owns the adapter
                    fhr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.S(adapter, 6))(adapter, &f2id, &fac2);
                }
                Com.Ck(fhr, "IDXGIFactory2 (Windows 8+ needed)"); rel.Add(fac2);
                bool allowTearing = cfg.AllowTearing;
                uint flags = 0x40 | (allowTearing ? 0x800u : 0u); IntPtr sc1 = IntPtr.Zero;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    SCD1 sd = new SCD1 { W = (uint)W, H = (uint)H, Fmt = 10, SC = 1, Usage = 0x20, Buffers = (uint)Math.Max(2, cfg.BufferCount), Scaling = 1, Effect = 4, Alpha = 3, Flags = flags };
                    int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, SCD1*, IntPtr, IntPtr, IntPtr*, int>)Com.S(fac2, 15))(fac2, dev, hwnd, &sd, IntPtr.Zero, IntPtr.Zero, &sc1);
                    if (hr >= 0) break;
                    if (attempt == 0) { flags &= ~0x800u; allowTearing = false; Log.Write("Tearing (VRR) not available, using plain present."); }
                    else Com.Ck(hr, "CreateSwapChainForHwnd");
                }
                rel.Add(sc1);
                IntPtr sc3, sc2;
                Com.Ck(Com.QI(sc1, IID_SC3, out sc3), "IDXGISwapChain3"); rel.Add(sc3);
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.S(sc3, 38))(sc3, 1), "SetColorSpace1(scRGB)");
                Com.QI(sc1, IID_SC2, out sc2); if (sc2 != IntPtr.Zero) rel.Add(sc2);
                IntPtr waitable = IntPtr.Zero;
                if (sc2 != IntPtr.Zero)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.S(sc2, 31))(sc2, (uint)Math.Max(1, cfg.MaxFrameLatency));
                    waitable = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.S(sc2, 33))(sc2);
                }
                IntPtr back; Guid tid = IID_Tex2D;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Com.S(sc1, 9))(sc1, 0, &tid, &back), "GetBuffer"); rel.Add(back);
                IntPtr backRtv = MakeRtv(back); rel.Add(backRtv);

                // resources
                IntPtr capTex = MakeTex(W, H, 10, 1, 8, 0), capSrv = MakeSrv(capTex); rel.Add(capTex); rel.Add(capSrv);
                foreach (var t in texs)
                {
                    if (t.W == 0) t.W = W; if (t.H == 0) t.H = H;
                    t.Res = MakeTex(t.W, t.H, t.Fmt, t.Mips, 8 | 32, t.Mips > 1 ? 1u : 0u);
                    t.Srv = MakeSrv(t.Res); t.Rtv = MakeRtv(t.Res); rel.Add(t.Res); rel.Add(t.Srv); rel.Add(t.Rtv);
                }
                var byName = new Dictionary<string, Tex>(); foreach (var t in texs) byName[t.Name] = t;
                foreach (var p in passes)
                {
                    p.Shader = MakePs(hlsl, p.Ps); rel.Add(p.Shader);
                    p.Srvs = new IntPtr[1 + texs.Count]; p.Srvs[0] = capSrv;
                    for (int i = 0; i < texs.Count; i++) p.Srvs[1 + i] = (p.Rt == texs[i].Name) ? IntPtr.Zero : texs[i].Srv;
                }
                string vsSrc = "struct O{float4 p:SV_Position;float2 uv:TEXCOORD;};O main(uint id:SV_VertexID){O o;o.uv=float2((id<<1)&2,id&2);o.p=float4(o.uv*float2(2,-2)+float2(-1,1),0,1);return o;}";
                IntPtr vsBlob = Compile(vsSrc, "main", "vs_5_0"), vs;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, void*, UIntPtr, IntPtr, IntPtr*, int>)Com.S(dev, 12))(dev,
                    (void*)((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.S(vsBlob, 3))(vsBlob),
                    ((delegate* unmanaged[Stdcall]<IntPtr, UIntPtr>)Com.S(vsBlob, 4))(vsBlob), IntPtr.Zero, &vs), "CreateVertexShader");
                rel.Add(vs); Com.Rel(vsBlob);
                SD smd = new SD { Filter = 0x15, U = 3, V = 3, W = 3, Aniso = 1, Comp = 1, MaxLod = 3.4e38f }; IntPtr smp;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, SD*, IntPtr*, int>)Com.S(dev, 23))(dev, &smd, &smp), "CreateSamplerState"); rel.Add(smp);
                BD bd = new BD { ByteWidth = (uint)(vals.Length * 4), Bind = 4 }; IntPtr cbuf;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, BD*, IntPtr, IntPtr*, int>)Com.S(dev, 3))(dev, &bd, IntPtr.Zero, &cbuf), "CreateBuffer"); rel.Add(cbuf);

                // fixed pipeline state
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, void>)Com.S(ctx, 24))(ctx, 4);                      // IASetPrimitiveTopology(TRIANGLELIST)
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint, void>)Com.S(ctx, 11))(ctx, vs, null, 0); // VSSetShader
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.S(ctx, 10))(ctx, 0, 1, &smp);   // PSSetSamplers
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.S(ctx, 16))(ctx, 0, 1, &cbuf);  // PSSetConstantBuffers

                string mode = cfg.VSync ? "VSync" : allowTearing ? "VSync off + tearing (VRR)" : "VSync off";
                Log.Write("Running: " + cfg.Shader + ", " + passes.Count + " passes, " + mode + ", frame latency " + cfg.MaxFrameLatency + ".");
                Status = "Running - " + Paths.FriendlyName(cfg.Shader) + " on " + dname + " (" + W + "x" + H + ", " + mode + ")";

                var sw = Stopwatch.StartNew(); double last = 0, minFrame = cfg.MaxFps > 0 ? 1000.0 / cfg.MaxFps : 0;
                byte* info = stackalloc byte[64];
                IntPtr* none = stackalloc IntPtr[1]; none[0] = IntPtr.Zero;   // allocated once: stackalloc inside the frame loop is never freed and overflows the stack after minutes
                double wSum = 0, wMax = 0, sSum = 0, sMax = 0, subStart = 0, aSum = 0, aMax = 0, pSum = 0, pMax = 0, gapMax = 0, lastPresent = 0; int coalesced = 0, timeouts = 0, nAcq = 0; long inAcc = 0; double tAcqEnd = 0, dSum = 0; int dN = 0; int iFi = idx.TryGetValue("StatFpsIn", out int q1) ? q1 : -1, iFo = idx.TryGetValue("StatFpsOut", out int q2) ? q2 : -1, iDl = idx.TryGetValue("StatDelay", out int q3) ? q3 : -1; long frames = 0; double dtAcc = 0; int measureCount = 0; int everyN = Math.Max(1, cfg.MeasureEveryNFrames); double fpsT = 0; int fpsN = 0;
                string result = "stop";
                while (!Quit)
                {
                    while (Native.PeekMessageW(out MSG msg, IntPtr.Zero, 0, 0, 1)) { Native.TranslateMessage(ref msg); Native.DispatchMessageW(ref msg); }
                    if (Quit) break;
                    if (Enabled != shown) { Native.ShowWindow(hwnd, Enabled ? 4 : 0); shown = Enabled; }
                    if (!Enabled) { Thread.Sleep(50); continue; }
                    double tw0 = sw.Elapsed.TotalMilliseconds; if (cfg.UseWaitable && waitable != IntPtr.Zero) Native.WaitForSingleObjectEx(waitable, 50, true); double tw = sw.Elapsed.TotalMilliseconds - tw0; wSum += tw; if (tw > wMax) wMax = tw;

                    IntPtr res; double ta0 = sw.Elapsed.TotalMilliseconds; int hr2 = ((delegate* unmanaged[Stdcall]<IntPtr, uint, byte*, IntPtr*, int>)Com.S(dup, 8))(dup, (uint)Math.Max(1, cfg.CaptureTimeoutMs), info, &res); double ta = sw.Elapsed.TotalMilliseconds - ta0;
                    if (hr2 == unchecked((int)0x887A0027)) { timeouts++; continue; }                  // timeout: no new frame
                    if (hr2 == unchecked((int)0x887A0026)) { Log.Write("Desktop duplication lost (display mode change?). Restarting..."); result = "restart"; break; }
                    if (hr2 < 0) { Log.Write("AcquireNextFrame 0x" + hr2.ToString("X8")); Thread.Sleep(100); continue; }
                    uint accumulated = *(uint*)(info + 16); tAcqEnd = sw.Elapsed.TotalMilliseconds; inAcc += accumulated; if (accumulated > 0) { aSum += ta; if (ta > aMax) aMax = ta; nAcq++; if (accumulated > 1) coalesced += (int)accumulated - 1; }
                    if (accumulated > 0 && Com.QI(res, IID_Tex2D, out IntPtr frameTex) >= 0)
                    {
                        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Com.S(ctx, 47))(ctx, capTex, frameTex); // CopyResource
                        Com.Rel(frameTex);
                    }
                    Com.Rel(res);
                    ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.S(dup, 14))(dup); // ReleaseFrame
                    if (accumulated == 0) continue;                                    // only the mouse pointer moved

                    subStart = sw.Elapsed.TotalMilliseconds; double now = subStart;
                    if (minFrame > 0 && now - last < minFrame) continue;
                    double dt = last == 0 ? 16.7 : Math.Min(now - last, 100.0); last = now;
                    dtAcc += dt; measureCount++;
                    bool measure = (measureCount % everyN) == 0 || frames < 3;
                    vals[0] = (float)dtAcc; if (measure) dtAcc = 0; if (dbgIdx >= 0) vals[dbgIdx] = DebugOn ? 1f : 0f;
                    fixed (float* pv = vals) ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void*, void*, uint, uint, void>)Com.S(ctx, 48))(ctx, cbuf, 0, null, pv, 0, 0);

                    for (int pi = 0; pi < passes.Count; pi++)
                    {
                        var p = passes[pi];
                        if (!measure && pi < passes.Count - 1) continue;      // keep last measurement, only run the final pass
                        Tex rt = p.Rt != null ? byName[p.Rt] : null;
                        IntPtr nullRt = IntPtr.Zero;   // unbind the previous pass's target first, otherwise Windows silently nulls any SRV of that texture
                        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Com.S(ctx, 33))(ctx, 1, &nullRt, IntPtr.Zero);
                        fixed (IntPtr* ps = p.Srvs) ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.S(ctx, 8))(ctx, 0, (uint)p.Srvs.Length, ps); // PSSetShaderResources
                        IntPtr rtv = rt != null ? rt.Rtv : backRtv;
                        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Com.S(ctx, 33))(ctx, 1, &rtv, IntPtr.Zero); // OMSetRenderTargets
                        VP vp = new VP { W = rt != null ? rt.W : W, H = rt != null ? rt.H : H, Max = 1 };
                        ((delegate* unmanaged[Stdcall]<IntPtr, uint, VP*, void>)Com.S(ctx, 44))(ctx, 1, &vp);
                        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint, void>)Com.S(ctx, 9))(ctx, p.Shader, null, 0);   // PSSetShader
                        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)Com.S(ctx, 13))(ctx, 3, 0);                        // Draw
                        if (rt != null && rt.Mips > 1) ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void>)Com.S(ctx, 54))(ctx, rt.Srv); // GenerateMips
                    }
                    // unbind so the next frame can write the targets
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Com.S(ctx, 33))(ctx, 1, none, IntPtr.Zero);

                    double tp0 = sw.Elapsed.TotalMilliseconds; sSum += tp0 - subStart; if (tp0 - subStart > sMax) sMax = tp0 - subStart; int ph = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Com.S(sc1, 8))(sc1, cfg.VSync ? 1u : 0u, (!cfg.VSync && allowTearing) ? 0x200u : 0u); double tp = sw.Elapsed.TotalMilliseconds - tp0; pSum += tp; if (tp > pMax) pMax = tp; if (lastPresent > 0 && tp0 - lastPresent > gapMax) gapMax = tp0 - lastPresent; lastPresent = tp0;
                    if (ph < 0 && ph != 0x087A0001) { Log.Write("Present 0x" + ph.ToString("X8")); Thread.Sleep(50); }
                    frames++; fpsN++; dSum += sw.Elapsed.TotalMilliseconds - tAcqEnd; dN++;
                    if (now - fpsT > 1000)
                    {
                        double sec = (now - fpsT) / 1000.0;
                        Perf = (fpsN / sec).ToString("0") + " fps | GPU submit " + (fpsN > 0 ? sSum / fpsN : 0).ToString("0.0") + " ms (max " + sMax.ToString("0.0") + ") | present " + (fpsN > 0 ? pSum / fpsN : 0).ToString("0.0") + " ms | longest gap " + gapMax.ToString("0") + " ms | missed " + coalesced;
                        if (iFi >= 0) vals[iFi] = (float)(inAcc / sec); if (iFo >= 0) vals[iFo] = (float)(fpsN / sec); if (iDl >= 0) vals[iDl] = dN > 0 ? (float)(dSum / dN) : 0f;
                        inAcc = 0; dSum = 0; dN = 0;
                        fpsT = now; fpsN = 0; wSum = wMax = sSum = sMax = 0; aSum = aMax = pSum = pMax = gapMax = 0; coalesced = timeouts = nAcq = 0;
                    }
                }
                return result;
            }
            finally
            {
                live = null; liveIdx = null; Perf = "";
                try { Native.UnregisterHotKeyW(hwnd, 1); Native.UnregisterHotKeyW(hwnd, 2); } catch { }
                for (int i = rel.Count - 1; i >= 0; i--) { try { Com.Rel(rel[i]); } catch { } }
                if (hwnd != IntPtr.Zero) { Win.DestroyWindow(hwnd); hwnd = IntPtr.Zero; }
            }
        }
    }
}
