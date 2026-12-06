using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AblOverlay
{
    [StructLayout(LayoutKind.Sequential)]
    unsafe struct PAINTSTRUCT { public IntPtr Hdc; public int Erase; public RECT Paint; public int Restore, IncUpdate; public fixed byte Reserved[32]; }

    static unsafe class G
    {
        [DllImport("user32.dll")] public static extern IntPtr BeginPaint(IntPtr h, out PAINTSTRUCT ps);
        [DllImport("user32.dll")] public static extern bool EndPaint(IntPtr h, ref PAINTSTRUCT ps);
        [DllImport("user32.dll")] public static extern bool InvalidateRect(IntPtr h, ref RECT r, bool erase);
        [DllImport("user32.dll")] public static extern IntPtr SetCapture(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern int FillRect(IntPtr dc, ref RECT r, IntPtr brush);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
        [DllImport("gdi32.dll")] public static extern IntPtr CreatePen(int style, int w, uint color);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateSolidBrush(uint color);
        [DllImport("gdi32.dll")] public static extern bool Ellipse(IntPtr dc, int l, int t, int r, int b);
        [DllImport("gdi32.dll")] public static extern bool MoveToEx(IntPtr dc, int x, int y, IntPtr old);
        [DllImport("gdi32.dll")] public static extern bool LineTo(IntPtr dc, int x, int y);
        [DllImport("gdi32.dll")] public static extern bool Polyline(IntPtr dc, POINT* pts, int n);
        [DllImport("gdi32.dll")] public static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] public static extern uint SetTextColor(IntPtr dc, uint c);
        [DllImport("gdi32.dll")] public static extern uint SetTextAlign(IntPtr dc, uint a);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern bool TextOutW(IntPtr dc, int x, int y, string s, int n);
        public static uint Rgb(int r, int g, int b) { return (uint)(r | g << 8 | b << 16); }
    }

    // Calibration: analyse the phone photos into a 5-point ABL profile, show the curve, drag the points, apply as a new profile.
    static unsafe class CalibWindow
    {
        public static IntPtr Handle;
        static WndProcD proc = WndProc;
        static bool registered;
        static Config cfg;

        const int ID_FOLDER = 9101, ID_REFRESH = 9102, ID_ANCHOR = 9103, ID_ANCHORNITS = 9104, ID_ANALYZE = 9105, ID_VAL = 9200, ID_NOTES = 9120, ID_APPLY = 9130, ID_CLOSE = 9131, ID_PATS = 9140, ID_PATSTATUS = 9141, ID_VERIFY = 9142, ID_VLEVELS = 9143, ID_VWINS = 9144, ID_PCOLOR = 9145, ID_FITCH = 9146, ID_USECH = 9147, ID_ADAPT = 9148, ID_ADTOL = 9149, ID_ADMAX = 9150, ID_ADMETH = 9151, ID_ADSTEP = 9152;
        const uint WM_DONE = 0x8001, WM_FITDONE = 0x8002;
        static ChannelFit pendingFit; static IntPtr btnFit, chkUse, lblWeights;
        static IntPtr cbColor, btnPats, btnVerify, edVLevels, edVWins, lblPats, cbFolder, cbAnchor, edAnchor, lblNotes, btnAnalyze, btnApply;
        static IntPtr[] edVal = new IntPtr[10];
        static double xmin = 1; static int WW = 724; static IntPtr ownerH; static double[] carryWin, carryVals, carryMeasured; static string carryNotes;
        static List<string> folders = new List<string>();
        static int N = 10;
        static double[] vals = new double[10], measured;
        static double ymaxFix; static int drag = -1; static bool updating;
        static CalibResult pending; static bool lastVerify, lastWinList; static IntPtr lblAdTol, chkAdapt, edAdTol, edAdMax, cbAdMeth, edAdStep;
        static RECT GR;     // graph rectangle in client coordinates

        public static string CapturesRoot { get { return Path.Combine(Path.GetDirectoryName(Paths.ConfigPath) ?? Paths.Base, "captures"); } }

        static double CurrentPeak(string uni, double def)
        {
            if (cfg.Params.TryGetValue(uni, out double v)) return v;
            var p = Presets.Find(cfg.Preset);
            if (p != null && p.Values.TryGetValue(uni, out v)) return v;
            return Presets.All[0].Values.TryGetValue(uni, out v) ? v : def;
        }

        public static void Open(IntPtr owner, Config c)
        {
            if (Handle != IntPtr.Zero) { Native.ShowWindow(Handle, 9); Win.SetForegroundWindow(Handle); return; }
            cfg = c; measured = carryMeasured; carryMeasured = null;
            ownerH = owner;
            Calib.Windows = carryWin ?? Profile.Active(cfg) ?? Profile.T10;
            N = Calib.Windows.Length; edVal = new IntPtr[N]; vals = carryVals ?? Profile.CurveValues(cfg, Calib.Windows);
            xmin = Math.Min(1.0, Calib.Windows[0]);

            IntPtr inst = Native.GetModuleHandleW(null);
            if (!registered)
            {
                var wc = new WNDCLASS { Proc = proc, Inst = inst, Class = "AblOverlayCalib", Icon = Gui.IconBig, Cursor = Win.LoadCursorW(IntPtr.Zero, (IntPtr)32512), Brush = Skin.Bg };
                Native.RegisterClassW(ref wc); registered = true;
            }
            const uint style = 0x00CA0000 | 0x02000000;   // caption, system menu, minimize box, clip children
            RECT r = new RECT { L = 0, T = 0, R = Gui.S(Profile.WinWidth(N)), B = Gui.S(828 - (cfg.Experimental ? 0 : 84) + 30 * Profile.Rows(N)) };
            Win.AdjustWindowRectEx(ref r, style, false, 0);
            Handle = Native.CreateWindowExW(0, "AblOverlayCalib", "abl-not - calibrate the ABL profile", style, unchecked((int)0x80000000), unchecked((int)0x80000000), r.R - r.L, r.B - r.T, owner, IntPtr.Zero, inst, IntPtr.Zero);
            Win.SendMessageW(Handle, 0x80, (IntPtr)1, Gui.IconBig); Win.SendMessageW(Handle, 0x80, IntPtr.Zero, Gui.IconSmall);
            Build();
            Win.SetTimer(Handle, (IntPtr)1, 500, IntPtr.Zero);
            Skin.Apply(Handle);
            Native.ShowWindow(Handle, 5);
        }

        static void UpdatePats()
        {
            bool run = Engine.PatRunning;
            string bt = run && !Engine.PatVerify ? "Stop test patterns" : "Start test patterns";
            if (bt != lastBtn) { lastBtn = bt; Win.SetWindowTextW(btnPats, bt); }
            string st = run ? ((Engine.PatVerify ? "VERIFY | " : "") + Engine.PatStatus + (Engine.PhoneConnected ? "  |  phone connected, " + Engine.PhoneFiles + " photos" : "  |  waiting for the phone")) : (Engine.Status.StartsWith("Error") ? Engine.Status : "Shows the " + N + " window sizes full screen; open the phone app and point it at the monitor.");
            if (st != lastSt) { lastSt = st; Win.SetWindowTextW(lblPats, st); }
            string vb = run && Engine.PatVerify ? "Stop verify patterns" : "Start verify patterns";
            if (vb != lastVb) { lastVb = vb; if (btnVerify != IntPtr.Zero) Win.SetWindowTextW(btnVerify, vb); }
            RefreshFoldersIfChanged();
        }
        static string lastFolderSig = "";
        // new photos / folders arrive while the patterns run: keep the list current (and the selection)
        static void RefreshFoldersIfChanged()
        {
            try
            {
                if (cbFolder == IntPtr.Zero || !Directory.Exists(CapturesRoot)) return;
                var sb = new System.Text.StringBuilder();
                foreach (var d in Directory.GetDirectories(CapturesRoot)) sb.Append(d).Append(':').Append(Directory.GetFiles(d, "*.dng").Length).Append(';');
                string sig = sb.ToString();
                if (sig == lastFolderSig) return;
                lastFolderSig = sig;
                int fi = (int)Win.SendMessageW(cbFolder, 0x147, IntPtr.Zero, IntPtr.Zero);
                string keep = fi >= 0 && fi < folders.Count ? folders[fi] : null;
                FillFolders();
                if (keep != null) { int k = folders.IndexOf(keep); if (k >= 0) Win.SendMessageW(cbFolder, 0x14E, (IntPtr)k, IntPtr.Zero); }
            }
            catch { }
        }
        static string lastBtn = "", lastSt = "", lastVb = "";

        static void Build()
        {
            IntPtr hw = Handle; int y = 14; WW = Profile.WinWidth(N);
            btnFit = chkUse = lblWeights = cbColor = IntPtr.Zero;
            Gui.Make(hw, "STATIC", "1. Photos", 0, 0, 14, y + 4, 110, 20, 0);
            btnPats = Gui.Make(hw, "BUTTON", Engine.PatRunning ? "Stop test patterns" : "Start test patterns", 0x10000, 0, 130, y - 1, 170, 28, ID_PATS);
            lblPats = Gui.Make(hw, "STATIC", "Shows the " + N + " window sizes full screen; open the phone app and point it at the monitor.", 0, 0, 310, y + 1, WW - 310 - 200, 34, ID_PATSTATUS);
            if (cfg.Experimental)   // experimental: colour test patterns
            {
                Gui.Make(hw, "STATIC", "color", 0, 0, WW - 186, y + 4, 40, 20, 0);
                cbColor = Gui.Make(hw, "COMBOBOX", "", 0x3 | 0x200000 | 0x10000, 0, WW - 142, y, 130, 140, ID_PCOLOR);
                foreach (var cn in new[] { "White", "Red", "Green", "Blue" }) Win.SendMessageW(cbColor, 0x143, IntPtr.Zero, cn);
                Win.SendMessageW(cbColor, 0x14E, (IntPtr)Math.Max(0, Math.Min(3, cfg.PatternColor)), IntPtr.Zero);
            }
            y += 34;
            chkAdapt = Gui.Make(hw, "BUTTON", "Adaptive: the PC picks the windows", 0x10000 | 0x3, 0, 130, y, 240, 22, ID_ADAPT);
            lblAdTol = Gui.Make(hw, "STATIC", "tolerance %", 0, 0, 380, y + 3, 76, 20, 0);
            edAdTol = Gui.Make(hw, "EDIT", (cfg.AdaptiveMethod == 3 ? cfg.AdaptiveBudgetPct : cfg.AdaptiveTolPct).ToString("0.##", CultureInfo.InvariantCulture), 0x10000 | 0x80, 0x200, 458, y - 1, 50, 24, ID_ADTOL);
            Gui.Make(hw, "STATIC", "max points", 0, 0, 520, y + 3, 70, 20, 0);
            edAdMax = Gui.Make(hw, "EDIT", cfg.AdaptiveMaxPoints.ToString(CultureInfo.InvariantCulture), 0x10000 | 0x80, 0x200, 592, y - 1, 50, 24, ID_ADMAX);
            Win.SendMessageW(chkAdapt, 0xF1, (IntPtr)(cfg.PatternAdaptive ? 1 : 0), IntPtr.Zero);
            y += 30;
            Gui.Make(hw, "STATIC", "method", 0, 0, 130, y + 3, 50, 20, 0);
            cbAdMeth = Gui.Make(hw, "COMBOBOX", "", 0x3 | 0x200000 | 0x10000, 0, 184, y, 190, 120, ID_ADMETH);
            foreach (var mn in new[] { "Curve bends", "Step size", "Both", "Error budget" }) Win.SendMessageW(cbAdMeth, 0x143, IntPtr.Zero, mn);
            Win.SendMessageW(cbAdMeth, 0x14E, (IntPtr)Math.Max(0, Math.Min(3, cfg.AdaptiveMethod)), IntPtr.Zero);
            Gui.Make(hw, "STATIC", "step %", 0, 0, 380, y + 3, 76, 20, 0);
            edAdStep = Gui.Make(hw, "EDIT", cfg.AdaptiveStepPct.ToString("0.##", CultureInfo.InvariantCulture), 0x10000 | 0x80, 0x200, 458, y - 1, 50, 24, ID_ADSTEP);
            AdaptiveEnable();
            y += 32;
            btnVerify = IntPtr.Zero; edVLevels = edVWins = IntPtr.Zero;
            if (cfg.Experimental)   // the verify patterns row is for experimental use (Calibration V2 verifies by itself)
            {
                btnVerify = Gui.Make(hw, "BUTTON", Engine.PatRunning && Engine.PatVerify ? "Stop verify patterns" : "Start verify patterns", 0x10000, 0, 130, y - 1, 170, 28, ID_VERIFY);
                Gui.Make(hw, "STATIC", "Verify with the compensation ON (start the overlay / LUT first)", 0, 0, 14, y + 1, 112, 34, 0);
                Gui.Make(hw, "STATIC", "levels (nits)", 0, 0, 310, y + 4, 76, 20, 0);
                edVLevels = Gui.Make(hw, "EDIT", cfg.VerifyLevels ?? "", 0x10000 | 0x80, 0x200, 388, y, 110, 24, ID_VLEVELS);
                Gui.Make(hw, "STATIC", "windows (%)", 0, 0, 508, y + 4, 70, 20, 0);
                edVWins = Gui.Make(hw, "EDIT", cfg.VerifyWindows ?? "", 0x10000 | 0x80, 0x200, 580, y, WW - 594, 24, ID_VWINS);
                y += 40;
            }
            if (cfg.Experimental)   // experimental: per-channel power weights
            {
                btnFit = Gui.Make(hw, "BUTTON", "Fit channel weights", 0x10000, 0, 130, y - 1, 170, 28, ID_FITCH);
                Gui.Make(hw, "STATIC", "From the newest white, red, green and blue runs", 0, 0, 14, y + 1, 112, 34, 0);
                lblWeights = Gui.Make(hw, "STATIC", WeightsText(cfg), 0, 0, 310, y + 4, 230, 20, 0);
                chkUse = Gui.Make(hw, "BUTTON", "Use channel weights", 0x10000 | 0x3, 0, WW - 190, y + 2, 176, 22, ID_USECH);
                Win.SendMessageW(chkUse, 0xF1, (IntPtr)(cfg.UseChannelWeights ? 1 : 0), IntPtr.Zero);
                y += 44;
            }
            Gui.Make(hw, "STATIC", "Capture folder", 0, 0, 14, y + 4, 110, 20, 0);
            cbFolder = Gui.Make(hw, "COMBOBOX", "", 0x3 | 0x200000 | 0x10000, 0, 130, y, WW - 294, 220, ID_FOLDER);
            Gui.Make(hw, "BUTTON", "Refresh", 0x10000, 0, WW - 150, y - 1, 130, 26, ID_REFRESH);
            y += 36;
            Gui.Make(hw, "STATIC", "Known peak of", 0, 0, 14, y + 4, 110, 20, 0);
            cbAnchor = Gui.Make(hw, "COMBOBOX", "", 0x3 | 0x200000 | 0x10000, 0, 130, y, 80, 200, ID_ANCHOR);
            foreach (double w in Calib.Windows) Win.SendMessageW(cbAnchor, 0x143, IntPtr.Zero, w.ToString("0.##", CultureInfo.InvariantCulture) + " %");
            int ai0 = 0; while (ai0 < N - 1 && Calib.Windows[ai0] < 2) ai0++;
            Win.SendMessageW(cbAnchor, 0x14E, (IntPtr)ai0, IntPtr.Zero);
            edAnchor = Gui.Make(hw, "EDIT", vals[ai0].ToString("0", CultureInfo.InvariantCulture), 0x10000 | 0x80, 0x200, 220, y, 70, 24, ID_ANCHORNITS);
            Gui.Make(hw, "STATIC", "nits  (a value you trust: spec sheet or a review; the photos give the shape, this gives the scale)", 0, 0, 298, y + 4, 270, 34, 0);
            btnAnalyze = Gui.Make(hw, "BUTTON", "Analyze photos", 0x10000 | 0x1, 0, WW - 150, y - 1, 130, 28, ID_ANALYZE);
            y += 46;
            GR = new RECT { L = Gui.S(14), T = Gui.S(y), R = Gui.S(WW - 14), B = Gui.S(y + 300) };
            y += 306;
            for (int i = 0; i < N; i++)
            {
                int cc = Profile.Cols(N); int x = 14 + (i % cc) * 140, yy = y + (i / cc) * 30;
                Gui.Make(hw, "STATIC", Calib.Windows[i].ToString("0.##", CultureInfo.InvariantCulture) + " %", 0, 0, x, yy + 4, 40, 20, 0);
                edVal[i] = Gui.Make(hw, "EDIT", vals[i].ToString("0", CultureInfo.InvariantCulture), 0x10000 | 0x80, 0x200, x + 42, yy, 70, 24, ID_VAL + i);
            }
            y += 30 * Profile.Rows(N);
            Gui.Make(hw, "STATIC", "Drag the points up or down, or type values (peak nits of a white window of that size).", 0, 0, 14, y, WW - 34, 20, 0);
            y += 24;
            lblNotes = Gui.Make(hw, "EDIT", "", 0x4 | 0x800 | 0x200000 | 0x40 | 0x10000, 0x200, 14, y, WW - 28, 92, ID_NOTES);
            Win.SendMessageW(lblNotes, 0xC5, (IntPtr)0x7FFFFFFF, IntPtr.Zero);
            SetNotes("Take the photos with the phone app first ('Start test patterns' in this window, then the phone app). Pick the folder and press 'Analyze photos'. You can also use this window to edit the profile by hand.");
            y += 100;
            btnApply = Gui.Make(hw, "BUTTON", "Use as new calibrated profile", 0x10000, 0, 14, y, 250, 32, ID_APPLY);
            Gui.Make(hw, "BUTTON", "Close", 0x10000, 0, WW - 120, y, 106, 32, ID_CLOSE);
            FillFolders();
            if (carryNotes != null) { SetNotes(carryNotes); carryNotes = null; }
            carryWin = null; carryVals = null;
        }

        static void SetNotes(string s) { Win.SetWindowTextW(lblNotes, s.Replace("\n", "\r\n")); }
        static string Txt(IntPtr h) { char* b = stackalloc char[128]; int n = Win.GetWindowTextW(h, b, 128); return new string(b, 0, n); }

        static void FillFolders()
        {
            folders.Clear(); Win.SendMessageW(cbFolder, 0x14B, IntPtr.Zero, IntPtr.Zero);
            try
            {
                if (Directory.Exists(CapturesRoot))
                {
                    var dirs = new List<string>(Directory.GetDirectories(CapturesRoot)); dirs.Sort(); dirs.Reverse();
                    foreach (var d in dirs) { folders.Add(d); Win.SendMessageW(cbFolder, 0x143, IntPtr.Zero, Path.GetFileName(d) + "  (" + Directory.GetFiles(d, "*.dng").Length + " photos)"); }
                }
            }
            catch { }
            if (folders.Count > 0) Win.SendMessageW(cbFolder, 0x14E, IntPtr.Zero, IntPtr.Zero);
        }

        // the Experimental switch in the main window changed: rebuild this window (it has fewer / more rows)
        public static void ExperimentalChanged()
        {
            if (Handle == IntPtr.Zero) return;
            Win.DestroyWindow(Handle); Open(ownerH, cfg);
        }

        static void AdaptiveEnable()
        {
            int m = Math.Max(0, Math.Min(3, cfg.AdaptiveMethod));
            Win.EnableWindow(edAdTol, m != 1); Win.EnableWindow(edAdStep, m == 1 || m == 2);
            Win.SetWindowTextW(lblAdTol, m == 3 ? "budget %" : "tolerance %");
            Win.SetWindowTextW(edAdTol, (m == 3 ? cfg.AdaptiveBudgetPct : cfg.AdaptiveTolPct).ToString("0.##", CultureInfo.InvariantCulture));
        }

        static void Analyze()
        {
            int fi = (int)Win.SendMessageW(cbFolder, 0x147, IntPtr.Zero, IntPtr.Zero);
            if (fi < 0 || fi >= folders.Count) { SetNotes("No capture folder yet. Run the phone app first: captures are saved in\n" + CapturesRoot); return; }
            if (Calib.IsVerifyFolder(folders[fi]))
            {   // a verify run: no anchor needed, the refined profile comes from how flat the brightness is
                string vdir = folders[fi];
                Win.EnableWindow(btnAnalyze, false); SetNotes("Analyzing the verify photos...");
                new Thread(() => { var r = Calib.Verify(vdir, Profile.MaxPoints); pending = r; Win.PostMessageW(Handle, WM_DONE, IntPtr.Zero, IntPtr.Zero); }) { IsBackground = true }.Start();
                return;
            }
            if (VideoIO.IsVideoFolder(folders[fi]))
            {   // a video run is already analysed by the PC when the phone uploads it; no anchor needed
                string vd = folders[fi];
                new Thread(() => { var r = VideoIO.Load(vd, out double[] vw, out double ta, out double tr); videoW = vw; videoTa = ta; videoTr = tr; pending = r; Win.PostMessageW(Handle, WM_DONE, IntPtr.Zero, IntPtr.Zero); }) { IsBackground = true }.Start();
                return;
            }
            if (!double.TryParse(Txt(edAnchor).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double an) || an < 20 || an > 10000) { SetNotes("Enter the known peak (nits) of the chosen window, e.g. 976."); return; }
            int ai = (int)Win.SendMessageW(cbAnchor, 0x147, IntPtr.Zero, IntPtr.Zero); if (ai < 0) ai = 0;
            string dir = folders[fi]; double apct = Calib.Windows[ai];
            Win.EnableWindow(btnAnalyze, false); SetNotes("Analyzing the photos...");
            new Thread(() => { var r = Calib.IsAdaptiveFolder(dir) ? Calib.AnalyzeAdaptive(dir, apct, an) : Calib.Analyze(dir, apct, an); pending = r; Win.PostMessageW(Handle, WM_DONE, IntPtr.Zero, IntPtr.Zero); }) { IsBackground = true }.Start();
        }

        static string WeightsText(Config c)
        {
            var w = Calib.ParseWeights(c.ChannelWeights);
            return string.Format(CultureInfo.InvariantCulture, "weights R {0:0.000}  G {1:0.000}  B {2:0.000}", w[0], w[1], w[2]);
        }

        static double[] videoW; static double videoTa = double.NaN, videoTr = double.NaN;

        static void FitChannels()
        {
            string wh = null; var col = new string[3];
            foreach (var d in folders)   // newest first
            {
                string k = Calib.FolderColor(d);
                if (k == "white" && wh == null && Directory.GetFiles(d, "*.dng").Length > 3) wh = d;
                else if (k == "red" && col[0] == null) col[0] = d; else if (k == "green" && col[1] == null) col[1] = d; else if (k == "blue" && col[2] == null) col[2] = d;
            }
            var miss = new List<string>(); if (wh == null) miss.Add("white (a normal calibration)");
            if (col[0] == null) miss.Add("red"); if (col[1] == null) miss.Add("green"); if (col[2] == null) miss.Add("blue");
            if (miss.Count > 0) { SetNotes("Missing capture folders: " + string.Join(", ", miss) + ".\nChoose a color in the 'color' box, run the test patterns and the phone app for each one (compensation OFF), then press this again."); return; }
            Win.EnableWindow(btnFit, false); SetNotes("Fitting channel weights from the photos...");
            string w0 = wh, r0 = col[0], g0 = col[1], b0 = col[2];
            new Thread(() => { pendingFit = Calib.FitChannels(w0, r0, g0, b0); Win.PostMessageW(Handle, WM_FITDONE, IntPtr.Zero, IntPtr.Zero); }) { IsBackground = true }.Start();
        }

        static void FitDone()
        {
            Win.EnableWindow(btnFit, true);
            var f = pendingFit; if (f == null) return;
            var sb = new StringBuilder(); foreach (var n in f.Notes) sb.AppendLine(n);
            if (f.Error.Length > 0) { SetNotes("Could not fit: " + f.Error + "\n" + sb); return; }
            cfg.ChannelWeights = string.Format(CultureInfo.InvariantCulture, "{0:0.0000},{1:0.0000},{2:0.0000}", f.Weights[0], f.Weights[1], f.Weights[2]);
            Gui.MarkDirty(); Win.SetWindowTextW(lblWeights, WeightsText(cfg));
            sb.Append("Saved. Tick 'Use channel weights' to apply them (shader overlay and LUT mode).");
            SetNotes(sb.ToString());
        }

        static void Done()
        {
            Win.EnableWindow(btnAnalyze, true);
            var r = pending; if (r == null) return;
            if (r.Error.Length > 0) { SetNotes("Could not analyze: " + r.Error); return; }
            lastVerify = r.Verify; lastWinList = r.Windows != null;
            if (videoW != null) { cfg.ChannelWeights = string.Format(CultureInfo.InvariantCulture, "{0:0.0000},{1:0.0000},{2:0.0000}", videoW[0], videoW[1], videoW[2]); Gui.MarkDirty(); r.Notes.Add("Channel weights from the video run were saved (tick 'Use channel weights' to apply them)."); videoW = null; }
            if (!double.IsNaN(videoTa) || !double.IsNaN(videoTr)) { r.Notes.Add("Measured ABL time constants: attack " + videoTa.ToString("0.00") + " s, release " + videoTr.ToString("0.00") + " s (useful as a guide for the follower speed)."); videoTa = videoTr = double.NaN; }
            if (r.Windows != null && !Profile.Same(r.Windows, Calib.Windows))
            {   // the refined profile has more points: rebuild the window with the new list
                var nv = new double[r.Points.Count]; var nm = new double[r.Points.Count];
                for (int i = 0; i < nv.Length; i++) { nv[i] = r.Points[i].Nits; nm[i] = r.Points[i].Measured; }
                var sbn = new StringBuilder(); foreach (var nn in r.Notes) sbn.AppendLine(nn);
                sbn.Append("Check the curve; drag any point that looks wrong, then press 'Use as new calibrated profile'.");
                carryWin = r.Windows; carryVals = nv; carryMeasured = nm; carryNotes = sbn.ToString();
                Win.DestroyWindow(Handle); Open(ownerH, cfg); return;
            }
            measured = new double[N];
            for (int i = 0; i < N && i < r.Points.Count; i++) { vals[i] = Math.Round(r.Points[i].Nits); measured[i] = r.Verify ? r.Points[i].Measured : vals[i]; }
            // keep the profile non-increasing with window size (measurement noise)
            for (int i = 1; i < N; i++) if (vals[i] > vals[i - 1]) vals[i] = vals[i - 1];
            ShowVals();
            var sb = new StringBuilder();
            foreach (var n in r.Notes) sb.AppendLine(n);
            sb.Append("Check the curve; drag any point that looks wrong, then press 'Use as new calibrated profile'.");
            SetNotes(sb.ToString()); Redraw();
        }

        static void ShowVals()
        {
            updating = true;
            for (int i = 0; i < N; i++) Win.SetWindowTextW(edVal[i], vals[i].ToString("0", CultureInfo.InvariantCulture));
            updating = false;
        }

        static void Redraw() { if (Handle != IntPtr.Zero) G.InvalidateRect(Handle, ref GR, false); }

        // ---------------- apply ----------------
        static void Apply()
        {
            double dp = cfg.Params.TryGetValue("DisplayPeak", out double dpv) ? dpv : 1000;
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string name = (lastVerify ? "Refined " : "Calibrated ") + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var peaks = new Dictionary<string, double>();
            for (int i = 0; i < N; i++) peaks[Profile.Uniform(Calib.Windows[i])] = Math.Round(vals[i]);
            foreach (double sw in Profile.Std8) if (!peaks.ContainsKey(Profile.Uniform(sw))) peaks[Profile.Uniform(sw)] = Math.Round(Curve.At(Calib.Windows, vals, sw));   // the built-in 8-point shaders still get their 8 values
            var order = new List<double>(); foreach (var k in peaks.Keys) if (Profile.TryUniformWindow(k, out double kw)) order.Add(kw); order.Sort();
            string note = (lastVerify ? "Refined by verifying with the compensation on (" : "Measured with the abl-not phone camera app (") + N + " window sizes)" + (measured != null ? "" : ", edited by hand") + ".";
            string path = null;
            try
            {
                Directory.CreateDirectory(Paths.PresetDir);
                path = Path.Combine(Paths.PresetDir, "calibrated_" + stamp + ".json");
                var sb = new StringBuilder();
                sb.Append("{\n  \"name\": \"" + name + "\",\n  \"monitor\": \"" + (cfg.Display ?? "").Replace("\\", "\\\\").Replace("\"", "'") + "\",\n  \"notes\": \"" + note + "\",\n");
                sb.Append("  \"displayPeak\": " + dp.ToString("0.#", CultureInfo.InvariantCulture) + ",\n  \"peaks\": {\n");
                for (int i = 0; i < order.Count; i++) sb.Append("    \"" + order[i].ToString("0.##", CultureInfo.InvariantCulture) + "\": " + peaks[Profile.Uniform(order[i])].ToString("0", CultureInfo.InvariantCulture) + (i < order.Count - 1 ? "," : "") + "\n");
                sb.Append("  }\n}\n");
                File.WriteAllText(path, sb.ToString());
                Presets.Reload();
            }
            catch (Exception ex) { Log.Write("Could not save the preset file: " + ex.Message); path = null; }
            // a refined profile may use another list of window sizes than the one active now: switch to it first
            if ((lastVerify || lastWinList) && !Profile.Same(Profile.Active(cfg), Calib.Windows) && !(Profile.Active(cfg) == null && Profile.Same(Calib.Windows, Profile.Std8)))
            { cfg.ProfileWindows = Profile.Format(Calib.Windows); Gui.ProfileChanged(); }
            Gui.ApplyCalibrated(path != null ? name : null, peaks);
            Win.MessageBoxW(Handle, path != null
                ? "Profile \"" + name + "\" is now selected and active.\n\nSaved as:\n" + path
                : "Applied as the Custom profile (the presets folder is not writable, so no file was saved).",
                "abl-not", 0x40);
        }

        // ---------------- graph ----------------
        static double YMax() { double m = 1000; foreach (double v in vals) if (v > m) m = v; if (measured != null) foreach (double v in measured) if (v > m) m = v; return Math.Ceiling(m * 1.12 / 200.0) * 200.0; }

        struct Plot { public int X0, X1, Y0, Y1; public double YMax; }
        static Plot PlotArea(int rw, int rh, double ymax) { return new Plot { X0 = Gui.S(58), X1 = rw - Gui.S(16), Y0 = Gui.S(22), Y1 = rh - Gui.S(36), YMax = ymax }; }
        static int PX(Plot p, double pct) { return p.X0 + (int)Math.Round((Math.Log(Math.Max(pct, xmin)) - Math.Log(xmin)) / (Math.Log(100.0) - Math.Log(xmin)) * (p.X1 - p.X0)); }
        static int PY(Plot p, double v) { return p.Y1 - (int)Math.Round(v / p.YMax * (p.Y1 - p.Y0)); }

        static void Text(IntPtr dc, int x, int y, string s, bool center = false)
        {
            G.SetTextAlign(dc, center ? 6u : 0u);   // TA_CENTER | TA_TOP, or left
            G.TextOutW(dc, x, y, s, s.Length);
        }

        static void Paint(IntPtr hdc)
        {
            int rw = GR.R - GR.L, rh = GR.B - GR.T;
            IntPtr mem = G.CreateCompatibleDC(hdc), bmp = G.CreateCompatibleBitmap(hdc, rw, rh), oldBmp = G.SelectObject(mem, bmp);
            IntPtr oldFont = G.SelectObject(mem, Gui.Font);
            IntPtr white = G.CreateSolidBrush(G.Rgb(22, 27, 37)); RECT full = new RECT { L = 0, T = 0, R = rw, B = rh };
            G.FillRect(mem, ref full, white);
            double ymax = drag >= 0 ? ymaxFix : YMax();
            Plot p = PlotArea(rw, rh, ymax);
            G.SetBkMode(mem, 1);

            // grid + labels
            IntPtr grid = G.CreatePen(0, 1, G.Rgb(42, 49, 64)), axis = G.CreatePen(0, 1, G.Rgb(90, 100, 120));
            IntPtr old = G.SelectObject(mem, grid);
            G.SetTextColor(mem, G.Rgb(152, 162, 179));
            for (double v = 0; v <= ymax + 1; v += 200)
            {
                int y = PY(p, v); G.MoveToEx(mem, p.X0, y, IntPtr.Zero); G.LineTo(mem, p.X1, y);
                G.SetTextAlign(mem, 2u | 0u); G.TextOutW(mem, p.X0 - Gui.S(6), y - Gui.S(8), v.ToString("0"), v.ToString("0").Length);
            }
            double[] gx = { 0.1, 0.2, 0.5, 1, 2, 5, 10, 25, 50, 100 };
            foreach (double w in gx)
            {
                if (w < xmin - 1e-9) continue;
                int x = PX(p, w); G.MoveToEx(mem, x, p.Y0, IntPtr.Zero); G.LineTo(mem, x, p.Y1);
                Text(mem, x, p.Y1 + Gui.S(5), w.ToString("0") + " %", true);
            }
            Text(mem, p.X0, 2, "peak nits");
            Text(mem, (p.X0 + p.X1) / 2, rh - Gui.S(18), "white window size (% of the screen area)", true);
            G.SelectObject(mem, axis);
            G.MoveToEx(mem, p.X0, p.Y0, IntPtr.Zero); G.LineTo(mem, p.X0, p.Y1); G.LineTo(mem, p.X1, p.Y1);

            // curve
            IntPtr curvePen = G.CreatePen(0, Math.Max(2, Gui.S(2)), G.Rgb(255, 181, 71)); G.SelectObject(mem, curvePen);
            const int NS = 200; POINT* pts = stackalloc POINT[NS + 1];
            for (int i = 0; i <= NS; i++)
            {
                double pct = Math.Exp(Math.Log(xmin) + (Math.Log(100.0) - Math.Log(xmin)) * i / NS);
                double v = Math.Max(0, Math.Min(ymax, Curve.At(Calib.Windows, vals, pct)));
                pts[i].X = PX(p, pct); pts[i].Y = PY(p, v);
            }
            G.Polyline(mem, pts, NS + 1);

            // measured (ghost) points, then the draggable ones
            int rad = Gui.S(7);
            if (measured != null)
            {
                IntPtr gp = G.CreatePen(0, 1, G.Rgb(138, 148, 166)); G.SelectObject(mem, gp); IntPtr nb = Win.GetStockObject(5); IntPtr ob = G.SelectObject(mem, nb);
                for (int i = 0; i < N; i++) { int x = PX(p, Calib.Windows[i]), y = PY(p, measured[i]); G.Ellipse(mem, x - rad, y - rad, x + rad, y + rad); }
                G.SelectObject(mem, ob); G.SelectObject(mem, curvePen); G.DeleteObject(gp);
            }
            IntPtr ptBrush = G.CreateSolidBrush(G.Rgb(255, 200, 120)), ptPen = G.CreatePen(0, 1, G.Rgb(26, 18, 3));
            G.SelectObject(mem, ptPen); IntPtr ob2 = G.SelectObject(mem, ptBrush);
            G.SetTextColor(mem, G.Rgb(234, 239, 247));
            for (int i = 0; i < N; i++)
            {
                int x = PX(p, Calib.Windows[i]), y = PY(p, vals[i]);
                G.Ellipse(mem, x - rad, y - rad, x + rad, y + rad);
                Text(mem, x, y - rad - Gui.S(18), vals[i].ToString("0"), true);
            }
            G.SelectObject(mem, ob2); G.SelectObject(mem, old);

            G.BitBlt(hdc, GR.L, GR.T, rw, rh, mem, 0, 0, 0x00CC0020);
            G.SelectObject(mem, oldFont); G.SelectObject(mem, oldBmp);
            G.DeleteObject(bmp); G.DeleteDC(mem); G.DeleteObject(white); G.DeleteObject(grid); G.DeleteObject(axis); G.DeleteObject(curvePen); G.DeleteObject(ptBrush); G.DeleteObject(ptPen);
        }

        static int HitPoint(int mx, int my)
        {
            int rw = GR.R - GR.L, rh = GR.B - GR.T; Plot p = PlotArea(rw, rh, YMax());
            int best = -1; double bd = Gui.S(16) * Gui.S(16);
            for (int i = 0; i < N; i++)
            {
                double dx = mx - GR.L - PX(p, Calib.Windows[i]), dy = my - GR.T - PY(p, vals[i]);
                if (dx * dx + dy * dy < bd) { bd = dx * dx + dy * dy; best = i; }
            }
            return best;
        }

        static void DragTo(int my)
        {
            int rw = GR.R - GR.L, rh = GR.B - GR.T; Plot p = PlotArea(rw, rh, ymaxFix);
            double v = ymaxFix * (p.Y1 - (my - GR.T)) / (double)(p.Y1 - p.Y0);
            double hi = drag > 0 ? vals[drag - 1] : 10000, lo = drag < N - 1 ? vals[drag + 1] : 20;     // keep it non-increasing
            v = Math.Round(Math.Max(lo, Math.Min(hi, Math.Max(20, Math.Min(ymaxFix * 1.05, v)))));
            vals[drag] = v; ShowVals(); Redraw();
        }

        // ---------------- window ----------------
        static IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            try
            {
                switch (m)
                {
                    case 0x2B: case 0x133: case 0x134: case 0x138: { if (Skin.Handle(m, w, l, out IntPtr skinR)) return skinR; break; }
                    case 0xF:   // WM_PAINT
                        {
                            PAINTSTRUCT ps; IntPtr dc = G.BeginPaint(h, out ps);
                            Paint(dc); G.EndPaint(h, ref ps); return IntPtr.Zero;
                        }
                    case 0x201:   // WM_LBUTTONDOWN
                        {
                            int x = (short)((long)l & 0xFFFF), y = (short)(((long)l >> 16) & 0xFFFF);
                            int i = HitPoint(x, y);
                            if (i >= 0) { drag = i; ymaxFix = YMax(); G.SetCapture(h); }
                            return IntPtr.Zero;
                        }
                    case 0x200:   // WM_MOUSEMOVE
                        if (drag >= 0) { int y = (short)(((long)l >> 16) & 0xFFFF); DragTo(y); }
                        return IntPtr.Zero;
                    case 0x202:   // WM_LBUTTONUP
                        if (drag >= 0) { drag = -1; G.ReleaseCapture(); Redraw(); }
                        return IntPtr.Zero;
                    case 0x111:   // WM_COMMAND
                        {
                            int id = (int)((long)w & 0xFFFF), code = (int)(((long)w >> 16) & 0xFFFF);
                            if (id == ID_PATS && code == 0) { Gui.StartPatterns(); lastBtn = ""; UpdatePats(); }
                            else if (id == ID_PCOLOR && code == 1) { int ci = (int)Win.SendMessageW(cbColor, 0x147, IntPtr.Zero, IntPtr.Zero); cfg.PatternColor = Math.Max(0, ci); Gui.MarkDirty(); }
                            else if (id == ID_FITCH && code == 0) FitChannels();
                            else if (id == ID_ADAPT && code == 0) { cfg.PatternAdaptive = (int)Win.SendMessageW(chkAdapt, 0xF0, IntPtr.Zero, IntPtr.Zero) == 1; Gui.MarkDirty(); }
                            else if (id == ID_ADTOL && code == 0x300) { if (double.TryParse(Txt(edAdTol).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double tv) && tv >= 0.01 && tv <= 10) { if (cfg.AdaptiveMethod == 3) cfg.AdaptiveBudgetPct = tv; else cfg.AdaptiveTolPct = tv; Gui.MarkDirty(); } }
                            else if (id == ID_ADSTEP && code == 0x300) { if (double.TryParse(Txt(edAdStep).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double sv) && sv >= 0.01 && sv <= 100) { cfg.AdaptiveStepPct = sv; Gui.MarkDirty(); } }
                            else if (id == ID_ADMETH && code == 1) { int mi = (int)Win.SendMessageW(cbAdMeth, 0x147, IntPtr.Zero, IntPtr.Zero); if (mi >= 0) { cfg.AdaptiveMethod = mi; Gui.MarkDirty(); AdaptiveEnable(); } }
                            else if (id == ID_ADMAX && code == 0x300) { if (int.TryParse(Txt(edAdMax).Trim(), out int mv) && mv >= 10 && mv <= Profile.MaxPoints) { cfg.AdaptiveMaxPoints = mv; Gui.MarkDirty(); } }
                            else if (id == ID_USECH && code == 0) { cfg.UseChannelWeights = (int)Win.SendMessageW(chkUse, 0xF0, IntPtr.Zero, IntPtr.Zero) == 1; Gui.MarkDirty(); Gui.ChannelWeightsChanged(); }
                            else if (id == ID_VERIFY && code == 0) { Gui.StartVerify(); lastVb = ""; UpdatePats(); }
                            else if (id == ID_VLEVELS && code == 0x300) { cfg.VerifyLevels = Txt(edVLevels); Gui.MarkDirty(); }
                            else if (id == ID_VWINS && code == 0x300) { cfg.VerifyWindows = Txt(edVWins); Gui.MarkDirty(); }
                            else if (id == ID_ANALYZE && code == 0) Analyze();
                            else if (id == ID_REFRESH && code == 0) FillFolders();
                            else if (id == ID_APPLY && code == 0) Apply();
                            else if (id == ID_CLOSE && code == 0) Win.DestroyWindow(h);
                            else if (id >= ID_VAL && id < ID_VAL + N && code == 0x300 && !updating)
                            {
                                if (double.TryParse(Txt(edVal[id - ID_VAL]).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 20 && v <= 10000)
                                { vals[id - ID_VAL] = v; Redraw(); }
                            }
                            return IntPtr.Zero;
                        }
                    case 0x113: UpdatePats(); return IntPtr.Zero;   // WM_TIMER
                    case WM_DONE: Done(); return IntPtr.Zero;
                    case WM_FITDONE: FitDone(); return IntPtr.Zero;
                    case 0x2:     // WM_DESTROY
                        Win.KillTimer(h, (IntPtr)1); Handle = IntPtr.Zero; return IntPtr.Zero;
                }
            }
            catch (Exception e) { Log.Write("Calibration window error: " + e.Message); }
            return Native.DefWindowProcW(h, m, w, l);
        }
    }
}
