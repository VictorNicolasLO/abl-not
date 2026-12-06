using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AblOverlay
{
    // Calibration V2: one run does everything. Start here, then press Start on the phone; the PC decides the steps.
    static unsafe class Cal2Window
    {
        public static IntPtr Handle; static WndProcD proc = WndProc; static bool registered; static Config cfg;
        const int ID_START = 9301, ID_STATUS = 9302, ID_REPORT = 9303, ID_APPROF = 9304, ID_APPTMP = 9305, ID_UNDO = 9306, ID_QUICK = 9307;
        static IntPtr btnStart, lblStatus, edReport, btnProf, btnTmp, btnUndo, chkQuick;
        static Cal2Result shown; static Dictionary<string, double> before; static string lastBtn = "";

        public static void Open(IntPtr owner, Config c)
        {
            if (Handle != IntPtr.Zero) { Native.ShowWindow(Handle, 9); Win.SetForegroundWindow(Handle); return; }
            cfg = c; IntPtr inst = Native.GetModuleHandleW(null);
            if (!registered)
            {
                var wc = new WNDCLASS { Proc = proc, Inst = inst, Class = "AblOverlayCal2", Icon = Gui.IconBig, Cursor = Win.LoadCursorW(IntPtr.Zero, (IntPtr)32512), Brush = Skin.Bg };
                Native.RegisterClassW(ref wc); registered = true;
            }
            const uint style = 0x00CA0000 | 0x02000000;
            RECT r = new RECT { L = 0, T = 0, R = Gui.S(640), B = Gui.S(520) };
            Win.AdjustWindowRectEx(ref r, style, false, 0);
            Handle = Native.CreateWindowExW(0, "AblOverlayCal2", "abl-not - Calibration V2 (experimental)", style, unchecked((int)0x80000000), unchecked((int)0x80000000), r.R - r.L, r.B - r.T, owner, IntPtr.Zero, inst, IntPtr.Zero);
            Win.SendMessageW(Handle, 0x80, (IntPtr)1, Gui.IconBig); Win.SendMessageW(Handle, 0x80, IntPtr.Zero, Gui.IconSmall);
            IntPtr hw = Handle;
            Gui.Make(hw, "STATIC", "Start the overlay (or LUT mode) first, then press Start here and Start in the phone app. The PC runs every step by itself (about 10-15 minutes): ABL profile, colours, the same scenes with the compensation on, and a flicker test with a resizing square. Keep the room dark and the phone still.", 0, 0, 14, 12, 612, 54, 0);
            btnStart = Gui.Make(hw, "BUTTON", "Start Calibration V2", 0x10000, 0, 14, 72, 190, 30, ID_START);
            chkQuick = Gui.Make(hw, "BUTTON", "Quick (fewer sizes, shorter)", 0x3 | 0x10000, 0, 220, 76, 220, 22, ID_QUICK);
            Win.SendMessageW(chkQuick, 0xF1, cfg.Cal2Quick ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);
            lblStatus = Gui.Make(hw, "STATIC", "", 0, 0, 14, 110, 612, 36, ID_STATUS);
            edReport = Gui.Make(hw, "EDIT", "", 0x4 | 0x800 | 0x200000 | 0x40 | 0x10000, 0, 12, 150, 616, 290, ID_REPORT);
            btnProf = Gui.Make(hw, "BUTTON", "Apply refined profile", 0x10000, 0, 14, 452, 170, 30, ID_APPROF);
            btnTmp = Gui.Make(hw, "BUTTON", "Apply best flicker setting", 0x10000, 0, 192, 452, 190, 30, ID_APPTMP);
            btnUndo = Gui.Make(hw, "BUTTON", "Undo", 0x10000, 0, 390, 452, 90, 30, ID_UNDO);
            Win.EnableWindow(btnProf, false); Win.EnableWindow(btnTmp, false); Win.EnableWindow(btnUndo, false);
            Win.SetTimer(Handle, (IntPtr)1, 500, IntPtr.Zero);
            Skin.Apply(Handle); Native.ShowWindow(Handle, 5);
        }

        static void SetReport(string t) { Win.SetWindowTextW(edReport, t.Replace("\r\n", "\n").Replace("\n", "\r\n")); }

        static void Tick()
        {
            bool active = Cal2.Armed || Cal2.Running;
            string bt = active ? "Stop" : "Start Calibration V2"; if (bt != lastBtn) { lastBtn = bt; Win.SetWindowTextW(btnStart, bt); }
            string st;
            if (Cal2.Running) st = "Running: " + Cal2.Phase + "  (" + Math.Max(0, (Stopwatch.GetTimestamp() - Engine.VidStartTicks) / (double)Stopwatch.Frequency).ToString("0") + " of " + (Cal2.Script != null ? VideoScript.Total(Cal2.Script).ToString("0") : "?") + " s)";
            else if (Cal2.Armed) st = "Waiting for the phone: open the app, enter the code " + Engine.PhoneCode + " at " + Engine.PhoneUrl.Replace("http://", "") + " and press Start.";
            else st = Cal2.Last != null ? "Done." : "Ready.";
            Win.SetWindowTextW(lblStatus, st);
            var res = Cal2.Last;
            if (res != null && !ReferenceEquals(res, shown))
            {
                shown = res; SetReport(Cal2Analyzer.Report(res));
                Win.EnableWindow(btnProf, res.NewPeaks != null); Win.EnableWindow(btnTmp, res.Best > 0);
            }
        }

        static void Start()
        {
            if (Cal2.Armed || Cal2.Running) { Cal2.Armed = false; Cal2.End(); Cal2.V2 = false; if (Engine.PatRunning) Engine.StopPatterns(); return; }
            if (!Engine.Running) { Win.MessageBoxW(Handle, "Start the overlay (or LUT mode) first: Calibration V2 checks the compensation while it is active.", "abl-not", 0x30); return; }
            Cal2.Last = null; shown = null; SetReport(""); Cal2.Armed = true;
            if (!Engine.PatRunning) Engine.StartPatterns(cfg, false, true);
        }

        static void ApplyProfile()
        {
            var r = shown; if (r == null || r.NewPeaks == null) return;
            before = new Dictionary<string, double>(); var peaks = new Dictionary<string, double>();
            for (int i = 0; i < r.Win.Length; i++) { string u = Profile.Uniform(r.Win[i]); before[u] = r.OldPeaks[i]; peaks[u] = Math.Round(r.NewPeaks[i]); }
            Gui.ApplyCalibrated(null, peaks); Win.EnableWindow(btnUndo, true);
            Win.MessageBoxW(Handle, "Refined profile applied (as Custom). Run Calibration V2 again to confirm it; use Undo to go back.", "abl-not", 0x40);
        }

        static void ApplyTemporal()
        {
            var r = shown; if (r == null || r.Best <= 0) return;
            before = new Dictionary<string, double>(); var vals = r.Flicker[r.Best].Values;
            foreach (var kv in vals) { before[kv.Key] = cfg.Params.TryGetValue(kv.Key, out double o) ? o : (LutModel.Uniforms().FirstOrDefault(u => u.Name == kv.Key)?.Def ?? 0); }
            Gui.ApplyCalibrated(null, new Dictionary<string, double>(vals)); Win.EnableWindow(btnUndo, true);
            Win.MessageBoxW(Handle, "Temporal settings applied: " + r.Flicker[r.Best].Name + ". Use Undo to go back.", "abl-not", 0x40);
        }

        static void Undo() { if (before == null) return; Gui.ApplyCalibrated(null, before); before = null; Win.EnableWindow(btnUndo, false); }

        static IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            try
            {
                switch (m)
                {
                    case 0x2B: case 0x133: case 0x134: case 0x138: { if (Skin.Handle(m, w, l, out IntPtr skinR)) return skinR; break; }
                    case 0x111:
                        {
                            int id = (int)((long)w & 0xFFFF), code = (int)(((long)w >> 16) & 0xFFFF);
                            if (id == ID_START && code == 0) Start();
                            else if (id == ID_QUICK && code == 0) { cfg.Cal2Quick = (int)Win.SendMessageW(chkQuick, 0xF0, IntPtr.Zero, IntPtr.Zero) == 1; Gui.MarkDirty(); }
                            else if (id == ID_APPROF && code == 0) ApplyProfile();
                            else if (id == ID_APPTMP && code == 0) ApplyTemporal();
                            else if (id == ID_UNDO && code == 0) Undo();
                            return IntPtr.Zero;
                        }
                    case 0x113: Tick(); return IntPtr.Zero;
                    case 0x2:
                        Win.KillTimer(h, (IntPtr)1); Handle = IntPtr.Zero;
                        if (Cal2.Armed) { Cal2.Armed = false; Cal2.V2 = false; if (Engine.PatRunning) Engine.StopPatterns(); }   // closing the window while it only waited must not leave the phone in V2 mode
                        return IntPtr.Zero;
                }
            }
            catch (Exception e) { Log.Write("Calibration V2 window error: " + e.Message); }
            return Native.DefWindowProcW(h, m, w, l);
        }
    }
}
