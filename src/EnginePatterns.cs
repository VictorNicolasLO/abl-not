using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace AblOverlay
{
    // Measurement test patterns: centred white windows of different area on black, full screen, HDR (scRGB FP16).
    // Used to measure the display's ABL profile (window size -> peak nits), e.g. by photographing the screen.
    // Keys (pattern window): Right/Space next, Left back, A auto sequence on/off, B black, Home restart, Esc/Q quit.
    static unsafe partial class Engine
    {
        // ---------------- public surface ----------------
        public static volatile bool PatRunning;
        public static volatile string PatStatus = "";
        public static volatile int PatIndex = -1;          // -1 = black
        public static volatile int PatCount;
        public static volatile bool PatAuto;
        public static volatile bool PatVerify;             // verify run: the overlay / LUT stays on and the windows are drawn beneath it
        public static double PatWindowPct, PatLevelNits;
        public static volatile int PatColor;               // 0 white, 1 red, 2 green, 3 blue: channel the test windows drive (same drive value as a white window of that level)
        public static readonly string[] PatColorNames = { "white", "red", "green", "blue" };
        public static double PatShowPct; static int patReqSeq; static volatile int patShownSeq;   // ad-hoc window size asked by the phone (adaptive calibration)
        static volatile bool patQuit; static volatile int patCmd; // 1 next, 2 prev, 3 auto toggle, 4 black toggle, 5 restart
        static Thread patThread;
        // video calibration: the PC plays a timed script (VideoScript) while the phone films the screen
        public static volatile List<VideoStep> VidScript; public static volatile int VidState;   // 0 idle, 1 counting down / playing, 2 finished
        public static long VidStartTicks; public static float PatMaxNits = 1000;
        public static long PcClockNs() { return (long)(Stopwatch.GetTimestamp() * (1e9 / Stopwatch.Frequency)); }
        public static long VidStartNs() { return (long)(VidStartTicks * (1e9 / Stopwatch.Frequency)); }

        [DllImport("kernel32.dll")] static extern bool Beep(uint freq, uint ms);
        [DllImport("user32.dll")] static extern int ShowCursor(bool show);
        static IntPtr infoWnd, infoFont;
        static IntPtr phwnd; static bool patClassRegistered; static WndProcD patProc = PatWndProc;

        public static List<double> ParseWindows(string s)
        {
            var l = new List<double>();
            foreach (var t in (s ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                if (double.TryParse(t.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 && v <= 100) l.Add(v);
            if (l.Count == 0) l.AddRange(new double[] { 1, 2, 5, 10, 25, 50, 75, 100 });
            return l;
        }

        // resumeOverlay: start the normal engine again when the patterns close
        public static void StartPatterns(Config cfg, bool resumeOverlay, bool verify = false)
        {
            if (PatRunning) return;
            PatVerify = verify; PatColor = cfg.Experimental ? Math.Max(0, Math.Min(3, cfg.PatternColor)) : 0;
            Quit = false;   // Engine.Stop() (called just before, to free the display) leaves Quit set, which would end the pattern loop at once
            patQuit = false; patCmd = 0; PatRunning = true; PatStatus = "Starting patterns...";
            var c = cfg;
            patThread = new Thread(() =>
            {
                try { RunPatterns(c); }
                catch (Exception e)
                {
                    Log.Write("Patterns error: " + e.Message); PatStatus = ""; Status = "Error: " + (e.Message.Split('\n')[0]);
                    try { Win.MessageBoxW(IntPtr.Zero, "The test patterns could not start:\n\n" + e.Message, "abl-not - patterns", 0x10 | 0x10000); } catch { }
                }
                finally
                {
                    PatRunning = false; PatIndex = -1;
                    if (resumeOverlay && !Quit) { try { Start(c); } catch { } }
                }
            }) { IsBackground = true, Name = "AblPatterns" };
            patThread.Start();
        }
        public static void StopPatterns() { patQuit = true; var t = patThread; if (t != null && t.IsAlive) t.Join(4000); }
        public static void PatNext() { patCmd = 1; }
        public static void PatPrev() { patCmd = 2; }
        public static void PatToggleAuto() { patCmd = 3; }
        public static void PatToggleBlack() { patCmd = 4; }
        public static void PatRestart() { patCmd = 5; }

        static IntPtr PatWndProc(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            if (m == 0x100)   // WM_KEYDOWN
            {
                switch ((int)w)
                {
                    case 0x27: case 0x20: patCmd = 1; break;     // right, space
                    case 0x25: patCmd = 2; break;                // left
                    case 0x41: patCmd = 3; break;                // A
                    case 0x42: patCmd = 4; break;                // B
                    case 0x24: patCmd = 5; break;                // Home
                    case 0x1B: case 0x51: patQuit = true; break; // Esc, Q
                }
                return IntPtr.Zero;
            }
            if (m == 0x10) { patQuit = true; return IntPtr.Zero; }   // WM_CLOSE
            return Native.DefWindowProcW(h, m, w, l);
        }

        const string PatHlsl = @"
cbuffer C : register(b0) { float4 rect; float4 p; float4 m; float4 r2; float4 p2; };
float4 main(float4 pos : SV_Position) : SV_Target
{
    float2 q = pos.xy;
    float v = (q.x >= rect.x && q.x < rect.z && q.y >= rect.y && q.y < rect.w) ? p.x : 0.0;
    if (q.x >= r2.x && q.x < r2.z && q.y >= r2.y && q.y < r2.w) v = p2.x;
    int ch = (int)p.w;   // 0 white, 1 red, 2 green, 3 blue: which channels the window drives
    float3 win = float3(v, v, v);
    if (ch == 1) win = float3(v, 0, 0); else if (ch == 2) win = float3(0, v, 0); else if (ch == 3) win = float3(0, 0, v);
    int bits = (int)p.z;
    [unroll] for (int i = 0; i < 5; i++)
    {
        float x0 = m.w + i * m.z, y0 = m.x - m.y * 1.5;
        if (q.x >= x0 && q.x < x0 + m.y && q.y >= y0 && q.y < y0 + m.y)
        {
            bool on = (i == 0) || (((bits >> (i - 1)) & 1) != 0);
            v = on ? p.y : 0.0; win = float3(v, v, v);
        }
    }
    return float4(win, 1.0);
}";

        static void RunPatterns(Config cfg)
        {
            var rel = new List<IntPtr>(); phwnd = IntPtr.Zero; dev = ctx = IntPtr.Zero; bool cursorHidden = false;
            try
            {
                Native.timeBeginPeriod(1);
                double level = Math.Max(10, Math.Min(10000, cfg.PatternLevelNits)); PatLevelNits = level;
                List<double> wins, lvls;
                if (PatVerify) Profile.VerifyScenes(cfg, out wins, out lvls);
                else
                {
                    var pw = Profile.Active(cfg); wins = pw != null ? new List<double>(pw) : ParseWindows(cfg.PatternWindows);
                    lvls = new List<double>(); foreach (var _w in wins) lvls.Add(level);
                }
                PatCount = wins.Count;
                double hold = Math.Max(1, cfg.PatternHoldSec), blackT = Math.Max(0, cfg.PatternBlackSec), capAt = Math.Max(0.5, Math.Min(hold, cfg.PatternCaptureAtSec));

                IntPtr adapter, out6; string dname; RECT rc; bool hdr; float maxNits;
                if (!FindOutput(cfg.Display, out adapter, out out6, out dname, out rc, out hdr, out maxNits)) throw new Exception("Display not found: " + (string.IsNullOrEmpty(cfg.Display) ? "(primary)" : cfg.Display));
                rel.Add(adapter); rel.Add(out6); PatMaxNits = maxNits;
                if (!hdr) throw new Exception("HDR is OFF on " + dname + " (turn it on in Windows display settings)");
                int W = rc.R - rc.L, H = rc.B - rc.T;

                Com.Ck(Native.D3D11CreateDevice(adapter, 0, IntPtr.Zero, 1, IntPtr.Zero, 0, 7, out dev, out _, out ctx), "D3D11CreateDevice");
                rel.Add(ctx); rel.Add(dev);

                IntPtr inst = Native.GetModuleHandleW(null);
                if (!patClassRegistered) { var wc = new WNDCLASS { Proc = patProc, Inst = inst, Class = "AblPatternWnd" }; Native.RegisterClassW(ref wc); patClassRegistered = true; }
                phwnd = Native.CreateWindowExW(PatVerify ? 0u : 0x08u, "AblPatternWnd", "abl-not patterns", 0x80000000, rc.L, rc.T, W, H, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
                Native.ShowWindow(phwnd, 5);
                Native.SetWindowPos(phwnd, new IntPtr(PatVerify ? 0 : -1), rc.L, rc.T, W, H, 0x40);   // verify: not topmost, so the overlay (topmost) sits above and compensates it
                Win.SetForegroundWindow(phwnd);
                ShowCursor(false); cursorHidden = true;

                IntPtr fac2; Guid f2id = IID_Factory2;
                int fhr = Native.CreateDXGIFactory2(0, ref f2id, out fac2);
                if (fhr < 0 || fac2 == IntPtr.Zero) fhr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.S(adapter, 6))(adapter, &f2id, &fac2);
                Com.Ck(fhr, "IDXGIFactory2"); rel.Add(fac2);
                SCD1 sd = new SCD1 { W = (uint)W, H = (uint)H, Fmt = 10, SC = 1, Usage = 0x20, Buffers = 2, Scaling = 1, Effect = 4, Alpha = 3, Flags = 0 }; IntPtr sc1;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, SCD1*, IntPtr, IntPtr, IntPtr*, int>)Com.S(fac2, 15))(fac2, dev, phwnd, &sd, IntPtr.Zero, IntPtr.Zero, &sc1), "CreateSwapChainForHwnd");
                rel.Add(sc1);
                Com.Ck(Com.QI(sc1, IID_SC3, out IntPtr sc3), "IDXGISwapChain3"); rel.Add(sc3);
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.S(sc3, 38))(sc3, 1), "SetColorSpace1(scRGB)");
                IntPtr back; Guid tid = IID_Tex2D;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Com.S(sc1, 9))(sc1, 0, &tid, &back), "GetBuffer"); rel.Add(back);
                IntPtr rtv = MakeRtv(back); rel.Add(rtv);

                IntPtr ps = MakePs(PatHlsl, "main"); rel.Add(ps);
                string vsSrc = "struct O{float4 p:SV_Position;float2 uv:TEXCOORD;};O main(uint id:SV_VertexID){O o;o.uv=float2((id<<1)&2,id&2);o.p=float4(o.uv*float2(2,-2)+float2(-1,1),0,1);return o;}";
                IntPtr vsBlob = Compile(vsSrc, "main", "vs_5_0"), vs;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, void*, UIntPtr, IntPtr, IntPtr*, int>)Com.S(dev, 12))(dev,
                    (void*)((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Com.S(vsBlob, 3))(vsBlob),
                    ((delegate* unmanaged[Stdcall]<IntPtr, UIntPtr>)Com.S(vsBlob, 4))(vsBlob), IntPtr.Zero, &vs), "CreateVertexShader");
                rel.Add(vs); Com.Rel(vsBlob);
                BD bd = new BD { ByteWidth = 80, Bind = 4 }; IntPtr cbuf;
                Com.Ck(((delegate* unmanaged[Stdcall]<IntPtr, BD*, IntPtr, IntPtr*, int>)Com.S(dev, 3))(dev, &bd, IntPtr.Zero, &cbuf), "CreateBuffer"); rel.Add(cbuf);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, void>)Com.S(ctx, 24))(ctx, 4);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint, void>)Com.S(ctx, 11))(ctx, vs, null, 0);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Com.S(ctx, 16))(ctx, 0, 1, &cbuf);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint, void>)Com.S(ctx, 9))(ctx, ps, null, 0);
                VP vp = new VP { W = W, H = H, Max = 1 };
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, VP*, void>)Com.S(ctx, 44))(ctx, 1, &vp);

                float mk = (float)(50.0 / 80.0), lv = (float)(level / 80.0);
                float msz = (float)Math.Max(16, Math.Round(H / 45.0)), mgap = msz * 1.33f, mx0 = msz * 0.5f;
                if (cfg.PhoneServer) StartPhoneServer(cfg, wins, lvls);
                if (cfg.PhoneServer && PhoneUrl.Length > 0)
                {   // small window with the address + pairing code until a phone connects (or a key is pressed); it would disturb the measurement otherwise
                    infoFont = Win.CreateFontW(-34, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
                    string txt = "abl-not calibration app\r\n" + PhoneUrl.Replace("http://", "") + "\r\nCODE   " + PhoneCode + "\r\n(the app can also find this PC by itself)";
                    infoWnd = Native.CreateWindowExW(0x08 | 0x80 | 0x08000000, "STATIC", txt, 0x80000000 | 0x10000000 | 0x800000 | 0x1, rc.L + 40, rc.T + 40, 760, 250, IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
                    Win.SendMessageW(infoWnd, 0x30, infoFont, (IntPtr)1);
                    Native.SetWindowPos(infoWnd, new IntPtr(-1), rc.L + 40, rc.T + 40, 760, 250, 0x10 | 0x40);
                }
                Log.Write("Patterns on " + dname + " " + W + "x" + H + ": " + string.Join(",", wins) + " % at " + level.ToString("0") + " nits.");

                var sw = Stopwatch.StartNew();
                float* cb = stackalloc float[20];   // once, not per frame (stackalloc in a loop is never freed -> stack overflow after minutes)
                int idx = 0; bool black = false, auto = false; double phaseStart = 0; bool capBeeped = false; double adhoc = 0;
                PatAuto = false; PatIndex = 0;
                Action<int> setIdx = i => { adhoc = 0; idx = Math.Max(0, Math.Min(wins.Count - 1, i)); black = false; capBeeped = false; phaseStart = sw.Elapsed.TotalSeconds; };
                setIdx(0);
                while (!patQuit && (!Quit || PatVerify))   // a verify run keeps going when the engine restarts
                {
                    while (Native.PeekMessageW(out MSG msg, IntPtr.Zero, 0, 0, 1)) { Native.TranslateMessage(ref msg); Native.DispatchMessageW(ref msg); }
                    int cmd = patCmd; patCmd = 0;
                    if (infoWnd != IntPtr.Zero && (PhoneConnected || cmd != 0)) { Win.DestroyWindow(infoWnd); infoWnd = IntPtr.Zero; }
                    double now = sw.Elapsed.TotalSeconds;
                    if (cmd == 1) { setIdx(idx + 1); auto = false; }
                    else if (cmd == 2) { setIdx(idx - 1); auto = false; }
                    else if (cmd == 4) { black = !black; auto = false; }
                    else if (cmd == 5) { setIdx(0); auto = false; }
                    else if (cmd == 6) { black = true; auto = false; }
                    else if (cmd == 7) { adhoc = Math.Max(0.1, Math.Min(100, PatShowPct)); black = false; auto = false; capBeeped = false; phaseStart = now; patShownSeq = patReqSeq; }
                    else if (cmd == 8) { if (Cal2.V2 && Cal2.Script != null) { Cal2.Begin(cfg); VidScript = Cal2.Script; } else VidScript = VideoScript.Build(Math.Max(400, Math.Min(2000, PatMaxNits))); VidStartTicks = Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency; VidState = 1; auto = false; black = true; Log.Write("Video script starts in 3 s (" + VideoScript.Total(VidScript).ToString("0") + " s long)"); }
                    else if (cmd == 9) { VidState = 0; }
                    else if (cmd >= 100) { setIdx(cmd - 100); auto = false; }
                    else if (cmd == 3)
                    {
                        auto = !auto;
                        if (auto) { idx = 0; black = true; phaseStart = now; capBeeped = false; ThreadPool.QueueUserWorkItem(_ => Beep(600, 150)); }
                    }
                    if (auto)
                    {   // timeline: black (blackT) -> window (hold) -> black ...
                        double el = now - phaseStart;
                        if (black && el >= blackT) { black = false; phaseStart = now; capBeeped = false; ThreadPool.QueueUserWorkItem(_ => Beep(500, 60)); }
                        else if (!black)
                        {
                            if (!capBeeped && el >= capAt) { capBeeped = true; ThreadPool.QueueUserWorkItem(_ => Beep(1200, 150)); }
                            if (el >= hold)
                            {
                                if (idx + 1 >= wins.Count) { auto = false; black = true; ThreadPool.QueueUserWorkItem(_ => Beep(400, 400)); }
                                else { idx++; black = true; phaseStart = now; capBeeped = false; }
                            }
                        }
                    }
                    double curPct = adhoc > 0 ? adhoc : wins[idx]; double lvlNow = lvls[idx];
                    if (adhoc > 0 && (Cal2.Armed || Cal2.V2 || Cal2.Running)) lvlNow = Math.Max(400, Math.Min(2000, PatMaxNits));   // the phone sets its exposure on this window: it must be as bright as the script's brightest scene, not the verify scene's level int colNow = PatColor; bool hideMarks = false; double refPct = 0, refLvl = 0;
                    if (VidState == 1 && VidScript != null)
                    {   // script playback: the step for this instant decides everything
                        var vscr = VidScript; double te = (Stopwatch.GetTimestamp() - VidStartTicks) / (double)Stopwatch.Frequency; hideMarks = true;
                        if (te >= VideoScript.Total(vscr)) { VidState = 2; black = true; Log.Write("Video script finished"); if (Cal2.Running) Cal2.End(); }
                        else if (te < 0) black = true;
                        else
                        {
                            int lo = 0, hi = vscr.Count - 1; while (lo < hi) { int mid = (lo + hi + 1) / 2; if (vscr[mid].T <= te) lo = mid; else hi = mid - 1; }
                            var st = vscr[lo]; black = st.Nits <= 0; curPct = Math.Max(0.1, st.Pct); lvlNow = st.Nits; colNow = st.Color; adhoc = 0; PatIndex = lo;
                            if (Cal2.Running) Cal2.OnStep(st);
                            if (st.Kind == "anim" && st.Period > 0)
                            {   // growing and shrinking square (triangle in area) with a fixed reference patch in the centre
                                double aph = ((te - st.T) / st.Period) % 1.0, tri = 1 - Math.Abs(2 * aph - 1);
                                curPct = st.Pct + (st.PctMax - st.Pct) * tri; refPct = st.RefPct; refLvl = st.RefLevel;
                            }
                        }
                    }
                    else if (VidState == 2) black = true;
                    PatAuto = auto; if (!hideMarks) PatIndex = black ? -1 : (adhoc > 0 ? 1000 : idx); PatWindowPct = curPct;

                    double f = curPct / 100.0, s = Math.Sqrt(f);
                    float rw = (float)Math.Round(W * s), rh = (float)Math.Round(H * s);
                    float x0 = (float)Math.Floor((W - rw) / 2), y0 = (float)Math.Floor((H - rh) / 2);
                    cb[0] = black ? 0 : x0; cb[1] = black ? 0 : y0; cb[2] = black ? 0 : x0 + rw; cb[3] = black ? 0 : y0 + rh;
                    PatLevelNits = lvlNow; cb[4] = (float)(lvlNow / 80.0); cb[5] = hideMarks ? 0 : mk; cb[6] = black ? 15 : ((adhoc > 0 ? patShownSeq : idx) & 15); cb[7] = colNow;
                    cb[8] = H; cb[9] = msz; cb[10] = mgap; cb[11] = mx0;
                    if (refPct > 0 && !black)
                    {
                        double sr = Math.Sqrt(refPct / 100.0); float qw = (float)Math.Round(W * sr), qh = (float)Math.Round(H * sr);
                        float qx = (float)Math.Floor((W - qw) / 2), qy = (float)Math.Floor((H - qh) / 2);
                        cb[12] = qx; cb[13] = qy; cb[14] = qx + qw; cb[15] = qy + qh; cb[16] = (float)(refLvl / 80.0);
                    }
                    else { cb[12] = cb[13] = cb[14] = cb[15] = 0; cb[16] = 0; }
                    cb[17] = cb[18] = cb[19] = 0;
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void*, void*, uint, uint, void>)Com.S(ctx, 48))(ctx, cbuf, 0, null, cb, 0, 0);
                    IntPtr r = rtv;
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Com.S(ctx, 33))(ctx, 1, &r, IntPtr.Zero);
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)Com.S(ctx, 13))(ctx, 3, 0);
                    int ph = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Com.S(sc1, 8))(sc1, 1, 0);
                    if (ph < 0 && ph != 0x087A0001) { Log.Write("Present 0x" + ph.ToString("X8")); Thread.Sleep(50); }

                    PatStatus = (black ? "Black" : adhoc > 0 ? "Window " + adhoc.ToString("0.##") + "% (adaptive)" : "Window " + wins[idx].ToString("0.##") + "% (" + (idx + 1) + "/" + wins.Count + ")" + (PatVerify ? " at " + lvls[idx].ToString("0") + " nits (verify)" : "")) + (auto ? " - auto" : " - manual") + " | " + lvls[idx].ToString("0") + " nits" + (PhoneUrl.Length > 0 ? " | phone: " + PhoneUrl.Replace("http://", "") + " code " + PhoneCode : "");
                    if (!PatVerify) Status = "Patterns: " + PatStatus + "  (Right/Space next, Left back, A auto, B black, Esc quit)";
                    Thread.Sleep(2);
                }
            }
            finally
            {
                StopPhoneServer();
                if (infoWnd != IntPtr.Zero) { Win.DestroyWindow(infoWnd); infoWnd = IntPtr.Zero; }
                if (infoFont != IntPtr.Zero) { Win.DeleteObject(infoFont); infoFont = IntPtr.Zero; }
                if (cursorHidden) ShowCursor(true);
                for (int i = rel.Count - 1; i >= 0; i--) { try { Com.Rel(rel[i]); } catch { } }
                if (phwnd != IntPtr.Zero) { Win.DestroyWindow(phwnd); phwnd = IntPtr.Zero; }
                dev = ctx = IntPtr.Zero; PatStatus = ""; if (!PatVerify && !Quit && !Status.StartsWith("Error")) Status = "Stopped";
            }
        }
    }
}
