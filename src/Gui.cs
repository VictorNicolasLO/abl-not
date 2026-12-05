using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AblOverlay
{
    // Plain Win32 front end (no WinForms dependency): main window, tray icon, presets, options, status/log.
    static unsafe partial class Gui
    {
        // window messages / ids
        const uint WM_COMMAND = 0x111, WM_TIMER = 0x113, WM_CLOSE = 0x10, WM_DESTROY = 0x2, WM_SIZE = 0x5, WM_SETFONT = 0x30, WM_SETICON = 0x80, WM_APP = 0x8000;
        const uint WM_TRAY = WM_APP + 1, WM_SHOWME = WM_APP + 2;
        const int ID_PRESET = 100, ID_SAVEPRESET = 101, ID_PEAK = 110 /*..117*/, ID_SHADER = 130, ID_DISPLAY = 131, ID_PARAMS = 132, ID_MODE = 133, ID_START = 140, ID_DEBUG = 141, ID_FOLDER = 142, ID_PATTERNS = 143, ID_CALIB = 144, ID_POINTS = 145, ID_LUTDBG = 146, ID_CAL2 = 147, ID_OPT = 200 /*..*/;
        const int M_SHOW = 1, M_START = 2, M_VISIBLE = 3, M_DEBUG = 4, M_EXIT = 5;

        public static Config Cfg;
        public static IntPtr Font, FontBold, IconBig, IconSmall;
        public static float Sc = 1f;
        public static int S(int v) { return (int)Math.Round(v * Sc); }
        static IntPtr hMain;
        public static IntPtr MainHandle { get { return hMain; } }
        static WndProcD proc = WndProc;
        static uint taskbarCreated;
        static bool dirty, updating;
        static readonly List<IntPtr> legacy = new List<IntPtr>();   // the old native controls: kept (hidden) as the model behind the painted view

        // controls
        static IntPtr cbPreset, cbMode, cbShader, cbDisplay, btnStart, btnDebug, lblStatus, lblPerf, edLog, lblPresetNote;
        static IntPtr[] edPeak = new IntPtr[8];
        static List<string> shaderFiles = new List<string>();
        static List<DisplayInfo> displays = new List<DisplayInfo>();

        class Opt { public string Text; public Func<bool> Get; public Action<bool> Set; public bool Restart; public IntPtr H; }
        static List<Opt> opts = new List<Opt>();

        public static void MarkDirty() { dirty = true; }

        // ---------------- helpers ----------------
        public static IntPtr Make(IntPtr parent, string cls, string text, uint style, uint ex, int x, int y, int w, int h, int id)
        {
            IntPtr c = Native.CreateWindowExW(ex, cls, text, 0x40000000 | 0x10000000 | style, S(x), S(y), S(w), S(h), parent, (IntPtr)id, Native.GetModuleHandleW(null), IntPtr.Zero);
            if (parent == hMain && hMain != IntPtr.Zero) legacy.Add(c);
            Win.SendMessageW(c, WM_SETFONT, Font, (IntPtr)1);
            return c;
        }
        static void SetText(IntPtr h, string t) { Win.SetWindowTextW(h, t); }
        static string GetText(IntPtr h) { char* b = stackalloc char[64]; int n = Win.GetWindowTextW(h, b, 64); return new string(b, 0, n); }
        static string F(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }
        static int Lo(IntPtr w) { return (int)((long)w & 0xFFFF); }
        static int Hi(IntPtr w) { return (int)(((long)w >> 16) & 0xFFFF); }

        public static IntPtr LoadIcon(int px)
        {
            try
            {
                using (var s = typeof(Gui).Assembly.GetManifestResourceStream("app.ico"))
                {
                    if (s == null) return IntPtr.Zero;
                    byte[] d = new byte[s.Length]; int got = 0; while (got < d.Length) { int n = s.Read(d, got, d.Length - got); if (n <= 0) break; got += n; }
                    int count = BitConverter.ToUInt16(d, 4), best = -1, bestW = 0;
                    for (int i = 0; i < count; i++)
                    {
                        int w = d[6 + 16 * i]; if (w == 0) w = 256;
                        if (best < 0 || (bestW < px && w > bestW) || (w >= px && w < bestW)) { best = i; bestW = w; }
                    }
                    uint size = BitConverter.ToUInt32(d, 6 + 16 * best + 8), off = BitConverter.ToUInt32(d, 6 + 16 * best + 12);
                    fixed (byte* p = &d[off]) return Win.CreateIconFromResourceEx(p, size, true, 0x00030000, px, px, 0);
                }
            }
            catch { return IntPtr.Zero; }
        }

        // ---------------- start ----------------
        public static int Run(Config cfg, bool startMinimized)
        {
            Cfg = cfg;
            if (cfg.AutoCheckUpdates) new System.Threading.Thread(() => { System.Threading.Thread.Sleep(4000); UpdateFlow(false); }) { IsBackground = true }.Start();
            RefreshBranches();
            var icc = new INITCC { Size = 8, ICC = 0x4 /*BAR*/ | 0x20 /*STANDARD*/ | 0x2 /*LISTVIEW*/ };
            Win.InitCommonControlsEx(ref icc);
            uint dpi = 96; try { dpi = Win.GetDpiForSystem(); } catch { }
            Sc = dpi / 96f;
            Font = Win.CreateFontW(-(int)Math.Round(9 * dpi / 72.0), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
            FontBold = Win.CreateFontW(-(int)Math.Round(9 * dpi / 72.0), 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
            IconBig = LoadIcon(32); IconSmall = LoadIcon(16);
            taskbarCreated = Win.RegisterWindowMessageW("TaskbarCreated");

            var wc = new WNDCLASS { Proc = proc, Inst = Native.GetModuleHandleW(null), Class = "AblOverlayGui", Icon = IconBig, Cursor = Win.LoadCursorW(IntPtr.Zero, (IntPtr)32512), Brush = (IntPtr)16 };
            Native.RegisterClassW(ref wc);

            const uint style = 0x00C00000 | 0x00080000 | 0x00020000 | 0x02000000;   // caption, sysmenu, minimize box, clip children
            int cw = 700, ch = 820;
            { int avail = Win.GetSystemMetrics(1) - 90; if (S(ch) > avail) ch = Math.Max(740, (int)(avail / Sc)); }   // small screens: shorter window (the log box absorbs it)
            RECT r = new RECT { L = 0, T = 0, R = S(cw), B = S(ch) };
            Win.AdjustWindowRectEx(ref r, style, false, 0);
            hMain = Native.CreateWindowExW(0, "AblOverlayGui", "abl-not - HDR brightness compensation", style, unchecked((int)0x80000000), unchecked((int)0x80000000), r.R - r.L, r.B - r.T, IntPtr.Zero, IntPtr.Zero, wc.Inst, IntPtr.Zero);
            if (hMain == IntPtr.Zero) throw new Exception("Could not create the main window.");
            Win.SendMessageW(hMain, WM_SETICON, (IntPtr)1, IconBig); Win.SendMessageW(hMain, WM_SETICON, IntPtr.Zero, IconSmall);
            ViewInit();
            try { int dark = 1; Win.DwmSetWindowAttribute(hMain, 20, ref dark, 4); } catch { }   // dark title bar (Windows 10 1903+ / 11)
            BuildControls();
            foreach (var c in legacy) if (c != hLog) Native.ShowWindow(c, 0);
            TrayAdd();
            try { if (!Native.RegisterHotKey(hMain, 10, 0x2 | 0x1 | 0x4000, (uint)cfg.HotkeyPanic)) Log.Write("Panic hotkey (Ctrl+Alt+F12) is in use by another program."); } catch { }
            Win.SetTimer(hMain, (IntPtr)1, 500, IntPtr.Zero);

            if (!startMinimized && !cfg.StartMinimized) { Native.ShowWindow(hMain, 5); Win.SetForegroundWindow(hMain); }
            if (cfg.StartOverlayOnLaunch) Engine.Start(cfg);
            Refresh();

            while (Win.GetMessageW(out MSG m, IntPtr.Zero, 0, 0) > 0)
            {
                if (Win.IsDialogMessageW(hMain, ref m)) continue;
                if (ParamsWindow.Handle != IntPtr.Zero && Win.IsDialogMessageW(ParamsWindow.Handle, ref m)) continue;
                if (CalibWindow.Handle != IntPtr.Zero && Win.IsDialogMessageW(CalibWindow.Handle, ref m)) continue;
                if (PointsWindow.Handle != IntPtr.Zero && Win.IsDialogMessageW(PointsWindow.Handle, ref m)) continue;
                Native.TranslateMessage(ref m); Native.DispatchMessageW(ref m);
            }
            Shutdown();
            return 0;
        }

        // Panic hotkey: stop the engine, put the display back to a plain ramp
        static void Panic()
        {
            try { Engine.Stop(); } catch { }
            RampGuard.RestoreNow(Cfg.Display);
            try { RampGuard.Recover(); } catch { }
            Log.Write("Panic hotkey: engine stopped, display restored.");
            TrayTip("abl-not - display restored, engine stopped");
            Refresh();
        }

        static void Shutdown()
        {
            try { Native.UnregisterHotKeyW(hMain, 10); } catch { }
            try { if (Engine.PatRunning) Engine.StopPatterns(); Engine.Stop(); } catch { }
            TrayRemove();
            Cfg.Save();
        }

        // ---------------- layout ----------------
        static void BuildControls()
        {
            int y = 12;
            Make(hMain, "STATIC", "Monitor profile", 0, 0, 14, y + 4, 120, 20, 0);
            cbPreset = Make(hMain, "COMBOBOX", "", 0x3 | 0x200000 | 0x10000, 0, 138, y, 300, 220, ID_PRESET);
            Make(hMain, "BUTTON", "Save as preset...", 0x10000, 0, 446, y - 1, 106, 26, ID_SAVEPRESET);
            y += 34;
            lblPresetNote = Make(hMain, "STATIC", "", 0, 0, 14, y, 538, 34, 0);
            y += 38;

            Make(hMain, "BUTTON", "Peak brightness per white-window size (nits)", 0x7, 0, 12, y, 542, 92, 0);
            for (int i = 0; i < 8; i++)
            {
                int col = i % 4, row = i / 4;
                int x = 24 + col * 132, yy = y + 24 + row * 32;
                Make(hMain, "STATIC", Preset.Windows[i] + "%", 0, 0, x, yy + 3, 34, 20, 0);
                edPeak[i] = Make(hMain, "EDIT", "", 0x80 | 0x10000, 0x200, x + 36, yy, 76, 24, ID_PEAK + i);
            }
            y += 102;

            Make(hMain, "STATIC", "Mode", 0, 0, 14, y + 4, 120, 20, 0);
            cbMode = Make(hMain, "COMBOBOX", "", 0x3 | 0x200000 | 0x10000, 0, 138, y, 300, 220, ID_MODE);
            Make(hMain, "BUTTON", "Profile points...", 0x10000, 0, 446, y - 1, 106, 26, ID_POINTS);
            y += 32;
            Make(hMain, "STATIC", "Shader", 0, 0, 14, y + 4, 120, 20, 0);
            cbShader = Make(hMain, "COMBOBOX", "", 0x3 | 0x200000 | 0x10000, 0, 138, y, 300, 220, ID_SHADER);
            Make(hMain, "BUTTON", "Parameters...", 0x10000, 0, 446, y - 1, 106, 26, ID_PARAMS);
            y += 32;
            Make(hMain, "STATIC", "Display", 0, 0, 14, y + 4, 120, 20, 0);
            cbDisplay = Make(hMain, "COMBOBOX", "", 0x3 | 0x200000 | 0x10000, 0, 138, y, 300, 220, ID_DISPLAY);
            Make(hMain, "BUTTON", "LUT live view...", 0x10000, 0, 446, y - 1, 106, 26, ID_LUTDBG);
            y += 38;

            Make(hMain, "BUTTON", "Options", 0x7, 0, 12, y, 542, 150, 0);
            opts.Clear();
            var c = Cfg;
            AddOpt("VSync (smoothest)", () => c.VSync, v => c.VSync = v, true);
            AddOpt("Allow tearing / VRR (G-Sync, needs VSync off)", () => c.AllowTearing, v => c.AllowTearing = v, true);
            AddOpt("Wait while HDR is off", () => c.IdleWhenSdr, v => c.IdleWhenSdr = v, true);
            AddOpt("Hide overlay from screen capture", () => c.ExcludeFromCapture, v => c.ExcludeFromCapture = v, true);
            AddOpt("High process priority", () => c.HighPriority, v => c.HighPriority = v, true);
            AddOpt("High GPU priority", () => c.GpuPriority, v => c.GpuPriority = v, true);
            AddOpt("Start overlay when the app opens", () => c.StartOverlayOnLaunch, v => c.StartOverlayOnLaunch = v, false);
            AddOpt("Start minimized to tray", () => c.StartMinimized, v => c.StartMinimized = v, false);
            AddOpt("Close button hides to tray", () => c.CloseToTray, v => c.CloseToTray = v, false);
            AddOpt("Run at Windows startup", () => IsRunAtStartup(), v => SetRunAtStartup(v), false);
            for (int i = 0; i < opts.Count; i++)
            {
                int col = i < 5 ? 0 : 1, row = i < 5 ? i : i - 5;   // two columns, 5 each
                opts[i].H = Make(hMain, "BUTTON", opts[i].Text, 0x3 | 0x10000, 0, 24 + col * 262, y + 22 + row * 24, 256, 22, ID_OPT + i);
                Win.SendMessageW(opts[i].H, 0xF1, opts[i].Get() ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);
            }
            y += 160;

            btnStart = Make(hMain, "BUTTON", "Start overlay", 0x10000 | 0x1, 0, 14, y, 150, 32, ID_START);
            btnDebug = Make(hMain, "BUTTON", "Debug bars", 0x3 | 0x10000, 0, 178, y + 5, 110, 22, ID_DEBUG);
            Make(hMain, "BUTTON", "Calibrate...", 0x10000, 0, 300, y + 3, 96, 26, ID_CALIB);
            Make(hMain, "BUTTON", "Calibrate V2", 0x10000, 0, 400, y + 3, 96, 26, ID_CAL2);
            Make(hMain, "BUTTON", "Folder", 0x10000, 0, 500, y + 3, 54, 26, ID_FOLDER);
            y += 42;
            lblStatus = Make(hMain, "STATIC", "", 0, 0, 14, y, 538, 36, 0);
            y += 38;
            lblPerf = Make(hMain, "STATIC", "", 0, 0, 14, y, 538, 18, 0);
            y += 24;
            edLog = Make(hMain, "EDIT", "", 0x4 | 0x800 | 0x200000 | 0x40 | 0x10000, 0, 12, y, 542, 100, 0); hLog = edLog;
            Win.SendMessageW(edLog, 0xC5, (IntPtr)0x7FFFFFFF, IntPtr.Zero);   // EM_LIMITTEXT

            // fill lists
            foreach (var p in Presets.All) Win.SendMessageW(cbPreset, 0x143, IntPtr.Zero, p.Name);
            Win.SendMessageW(cbPreset, 0x143, IntPtr.Zero, Presets.CustomName);
            Win.SendMessageW(cbMode, 0x143, IntPtr.Zero, "Shader overlay (best quality)");
            Win.SendMessageW(cbMode, 0x143, IntPtr.Zero, "LUT only (fastest, no overlay window)");
            Win.SendMessageW(cbMode, 0x14E, (IntPtr)(Cfg.Mode == 1 ? 1 : 0), IntPtr.Zero);
            Win.EnableWindow(cbShader, Cfg.Mode != 1);
            shaderFiles = Paths.ListShaders();
            foreach (var f in shaderFiles) Win.SendMessageW(cbShader, 0x143, IntPtr.Zero, Paths.FriendlyName(f));
            int si = shaderFiles.FindIndex(f => string.Equals(f, Cfg.Shader, StringComparison.OrdinalIgnoreCase));
            if (si < 0 && shaderFiles.Count > 0) { si = 0; Cfg.Shader = shaderFiles[0]; }
            Win.SendMessageW(cbShader, 0x14E, (IntPtr)si, IntPtr.Zero);
            FillDisplays();
            SelectPreset(Cfg.Preset, false);
        }

        // called by the calibration window: select the new preset (or apply the peaks as Custom if it could not be saved)
        public static void ApplyCalibrated(string presetName, Dictionary<string, double> peaks)
        {
            Win.SendMessageW(cbPreset, 0x14B, IntPtr.Zero, IntPtr.Zero);   // reset list
            foreach (var p in Presets.All) Win.SendMessageW(cbPreset, 0x143, IntPtr.Zero, p.Name);
            Win.SendMessageW(cbPreset, 0x143, IntPtr.Zero, Presets.CustomName);
            if (presetName != null && Presets.Find(presetName) != null) { SelectPreset(presetName, true); return; }
            foreach (var kv in peaks) { Cfg.Params[kv.Key] = kv.Value; Engine.SetParam(kv.Key, kv.Value); }
            SelectPreset(Presets.CustomName, false); dirty = true;
        }

        static void AddOpt(string t, Func<bool> g, Action<bool> s, bool restart) { opts.Add(new Opt { Text = t, Get = g, Set = s, Restart = restart }); }

        static void FillDisplays()
        {
            Win.SendMessageW(cbDisplay, 0x14B, IntPtr.Zero, IntPtr.Zero);   // CB_RESETCONTENT
            Win.SendMessageW(cbDisplay, 0x143, IntPtr.Zero, "Primary display (automatic)");
            displays = Engine.ListDisplays();
            int sel = 0;
            for (int i = 0; i < displays.Count; i++)
            {
                Win.SendMessageW(cbDisplay, 0x143, IntPtr.Zero, displays[i].ToString());
                if (string.Equals(displays[i].Name, Cfg.Display, StringComparison.OrdinalIgnoreCase)) sel = i + 1;
            }
            Win.SendMessageW(cbDisplay, 0x14E, (IntPtr)sel, IntPtr.Zero);
        }

        // ---------------- presets ----------------
        static double PeakValue(string uni, Preset p)
        {
            if (Cfg.Params.TryGetValue(uni, out double v)) return v;
            if (p != null && p.Values.TryGetValue(uni, out v)) return v;
            return Presets.All[0].Values.TryGetValue(uni, out v) ? v : 0;
        }

        static void SelectPreset(string name, bool apply)
        {
            Preset p = Presets.Find(name);
            int idx = p != null ? Presets.All.IndexOf(p) : Presets.All.Count;   // last = Custom
            Cfg.Preset = p != null ? p.Name : Presets.CustomName;
            Win.SendMessageW(cbPreset, 0x14E, (IntPtr)idx, IntPtr.Zero);
            if (p != null && apply)
            {
                Cfg.Apply(p);
                foreach (var kv in p.Values) Engine.SetParam(kv.Key, kv.Value);
                foreach (var kv in Cfg.Params) if (Profile.TryUniformWindow(kv.Key, out double _w)) Engine.SetParam(kv.Key, kv.Value);
                dirty = true;
            }
            bool custom = p == null, pts = Profile.Active(Cfg) != null;
            updating = true;
            double[] std = pts ? Profile.CurveValues(Cfg, Profile.Std8) : null;
            for (int i = 0; i < 8; i++)
            {
                SetText(edPeak[i], F(pts ? std[i] : PeakValue(Preset.UniformFor(Preset.Windows[i]), p)));
                Win.EnableWindow(edPeak[i], custom && !pts);
            }
            updating = false;
            SetText(lblPresetNote, (p != null ? (p.Monitor + (p.Notes.Length > 0 ? " - " + p.Notes : "")) : "Custom: type your own measured peaks (white window on black, nits). Use 'Save as preset...' to keep or share them.")
                + (pts ? "  [Custom profile points: " + Profile.Active(Cfg).Length + " (the boxes below show the curve; edit them in Profile points...)]" : ""));
        }

        static void OnPeakEdited(int i)
        {
            if (updating) return;
            string t = GetText(edPeak[i]).Trim().Replace(',', '.');
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v < 20 || v > 10000) return;
            string uni = Preset.UniformFor(Preset.Windows[i]);
            Cfg.Params[uni] = v; Engine.SetParam(uni, v); dirty = true;
        }

        static void SavePresetFile()
        {
            var peaks = new Dictionary<string, double>();
            var sw = Profile.Current(Cfg);
            if (Profile.Active(Cfg) != null) { var cv = Profile.CurveValues(Cfg, sw); for (int i = 0; i < sw.Length; i++) peaks[Preset.UniformFor(sw[i])] = cv[i]; }
            else foreach (int w in Preset.Windows) peaks[Preset.UniformFor(w)] = PeakValue(Preset.UniformFor(w), Presets.Find(Cfg.Preset));
            double dp = Cfg.Params.TryGetValue("DisplayPeak", out double d) ? d : 1000;
            try
            {
                string path = Presets.SaveCustom(peaks, dp, sw);
                Presets.Reload();
                Win.MessageBoxW(hMain, "Saved:\n" + path + "\n\nEdit the name/monitor/notes inside it, then restart the app so it shows in the list. Share it with others!", "Preset saved", 0x40);
            }
            catch (Exception e) { Win.MessageBoxW(hMain, "Could not save: " + e.Message, "abl-not", 0x10); }
        }

        // ---------------- engine control ----------------
        static void ToggleEngine()
        {
            if (Engine.Running) Engine.Stop(); else Engine.Start(Cfg);
            Refresh();
        }
        // measurement test patterns: windows of different size on black, full screen on the selected display
        public static void StartPatterns()
        {
            if (Engine.PatRunning) { Engine.StopPatterns(); Refresh(); return; }
            bool was = Engine.Running; if (was) Engine.Stop();
            Engine.StartPatterns(Cfg, was);
            Refresh();
        }
        // verify run: white windows at several levels beneath the running overlay / LUT, to check how well the compensation holds the brightness
        public static void StartVerify()
        {
            if (Engine.PatRunning) { Engine.StopPatterns(); Refresh(); return; }
            if (!Engine.Running) { Win.MessageBoxW(hMain, "Start the overlay (or LUT mode) first: the verify run checks the compensation while it is active.", "abl-not", 0x30); return; }
            Engine.StartPatterns(Cfg, false, true);
            Refresh();
        }
        // the profile point list changed (Profile points window): refresh the boxes and restart the engine so the shader is rebuilt
        // channel weights toggled / refitted: the weights live in the shader (uniforms) and the LUT model, so rebuild
        public static void ChannelWeightsChanged() { dirty = true; RestartIfRunning(); }
        public static void ProfileChanged()
        {
            dirty = true; ParamsWindow.Close();
            foreach (var kv in Cfg.Params) if (Profile.TryUniformWindow(kv.Key, out double _w)) Engine.SetParam(kv.Key, kv.Value);
            SelectPreset(Cfg.Preset, false);
            RestartIfRunning();
        }
        public static void SetPoint(string uni, double v)
        {
            Cfg.Params[uni] = v; Engine.SetParam(uni, v); dirty = true;
            if (!string.Equals(Cfg.Preset, Presets.CustomName, StringComparison.OrdinalIgnoreCase)) SelectPreset(Presets.CustomName, false);
        }
        static void RestartIfRunning() { if (Engine.Running) { Engine.Stop(); Engine.Start(Cfg); } }

        // ---------------- run at startup ----------------
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static bool IsRunAtStartup() { try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("abl-not") != null; } catch { return false; } }
        static void SetRunAtStartup(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (on)
                    {
                        string exe = Environment.ProcessPath ?? "";
                        bool viaDotnet = Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
                        k.SetValue("abl-not", viaDotnet ? "\"" + exe + "\" \"" + typeof(Gui).Assembly.Location + "\" --minimized" : "\"" + exe + "\" --minimized");
                    }
                    else k.DeleteValue("abl-not", false);
                }
            }
            catch (Exception e) { Log.Write("Startup setting failed: " + e.Message); }
        }

        // ---------------- tray ----------------
        static void TrayAdd()
        {
            NOTIFYICONDATA d = default(NOTIFYICONDATA);
            d.Size = (uint)sizeof(NOTIFYICONDATA); d.Wnd = hMain; d.Id = 1; d.Flags = 1 | 2 | 4; d.CallbackMsg = WM_TRAY; d.Icon = IconSmall;
            string t = "abl-not"; for (int i = 0; i < t.Length; i++) d.Tip[i] = t[i];
            Win.Shell_NotifyIconW(0, ref d);
        }
        static string lastTip = "";
        static void TrayTip(string t)
        {
            if (t == lastTip) return; lastTip = t;
            NOTIFYICONDATA d = default(NOTIFYICONDATA);
            d.Size = (uint)sizeof(NOTIFYICONDATA); d.Wnd = hMain; d.Id = 1; d.Flags = 4;
            for (int i = 0; i < t.Length && i < 120; i++) d.Tip[i] = t[i];
            Win.Shell_NotifyIconW(1, ref d);
        }
        static void TrayRemove()
        {
            NOTIFYICONDATA d = default(NOTIFYICONDATA);
            d.Size = (uint)sizeof(NOTIFYICONDATA); d.Wnd = hMain; d.Id = 1;
            Win.Shell_NotifyIconW(2, ref d);
        }
        static void ShowMain() { Native.ShowWindow(hMain, 9); Win.SetForegroundWindow(hMain); }
        static void TrayMenu()
        {
            IntPtr m = Win.CreatePopupMenu();
            Win.AppendMenuW(m, 0, (UIntPtr)M_SHOW, "Show window");
            Win.AppendMenuW(m, 0x800, UIntPtr.Zero, null);
            Win.AppendMenuW(m, 0, (UIntPtr)M_START, Engine.Running ? "Stop overlay" : "Start overlay");
            Win.AppendMenuW(m, (uint)(Engine.Enabled ? 8 : 0), (UIntPtr)M_VISIBLE, "Overlay visible (Ctrl+Alt+F10)");
            Win.AppendMenuW(m, (uint)(Engine.DebugOn ? 8 : 0), (UIntPtr)M_DEBUG, "Debug bars (Ctrl+Alt+F11)");
            Win.AppendMenuW(m, 0x800, UIntPtr.Zero, null);
            Win.AppendMenuW(m, 0, (UIntPtr)M_EXIT, "Exit");
            Win.GetCursorPos(out POINT p);
            Win.SetForegroundWindow(hMain);
            int cmd = Win.TrackPopupMenu(m, 0x2 | 0x100, p.X, p.Y, 0, hMain, IntPtr.Zero);
            Win.PostMessageW(hMain, 0, IntPtr.Zero, IntPtr.Zero);
            Win.DestroyMenu(m);
            switch (cmd)
            {
                case M_SHOW: ShowMain(); break;
                case M_START: ToggleEngine(); break;
                case M_VISIBLE: Engine.Enabled = !Engine.Enabled; break;
                case M_DEBUG: ToggleDebug(); break;
                case M_EXIT: Win.DestroyWindow(hMain); break;
            }
        }
        static void ToggleDebug()
        {
            bool v = !Engine.DebugOn; Engine.DebugOn = v; Cfg.Params["Debug"] = v ? 1 : 0; Engine.SetParam("Debug", v ? 1 : 0); dirty = true;
            Refresh();
        }

        // ---------------- periodic refresh ----------------
        static string lStatus = "", lPerf = "", lBtn = "";
        static int lLog = -1, ticks;
        static void Refresh()
        {
            bool run = Engine.Running;
            string st = run || Engine.PatRunning || Engine.Status.StartsWith("Error") ? Engine.Status : "Stopped";
            if (st != lStatus) { lStatus = st; SetText(lblStatus, "Status: " + st); }
            InvalidateRect(hMain, IntPtr.Zero, false);
            string pf = Engine.Perf; if (pf != lPerf) { lPerf = pf; SetText(lblPerf, pf); }
            string bt = run ? "Stop overlay" : "Start overlay"; if (bt != lBtn) { lBtn = bt; SetText(btnStart, bt); }
            Win.SendMessageW(btnDebug, 0xF1, Engine.DebugOn ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);
            TrayTip(run ? "abl-not - running" + (Engine.Perf.Length > 0 ? " (" + Engine.Perf.Split('|')[0].Trim() + ")" : "") : "abl-not - stopped");
            if (Log.Version != lLog)
            {
                lLog = Log.Version; SetText(edLog, Log.Text(40));
                Win.SendMessageW(edLog, 0xB1, (IntPtr)0x7FFFFFF, (IntPtr)0x7FFFFFF); Win.SendMessageW(edLog, 0xB7, IntPtr.Zero, IntPtr.Zero);
            }
        }

        // ---------------- window procedure ----------------
        static IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            try
            {
                if (m == taskbarCreated && taskbarCreated != 0) { TrayAdd(); return IntPtr.Zero; }
                switch (m)
                {
                    case 0x14: return (IntPtr)1;                                   // WM_ERASEBKGND: the view paints everything
                    case 0xF: ViewPaint(h); return IntPtr.Zero;                    // WM_PAINT
                    case 0x200: case 0x201: case 0x202: case 0x2A3: ViewMouse(h, m, l); return IntPtr.Zero;
                    case 0x20: if (hover != "" && (int)((long)l & 0xFFFF) == 1) { SetCursor(Win.LoadCursorW(IntPtr.Zero, (IntPtr)32649)); return (IntPtr)1; } break;   // WM_SETCURSOR: hand over widgets
                    case 0x133: case 0x138:                                        // log box colours
                        if (l == hLog) { SetTextColor(w, 0x00CCBDB4); SetBkColor(w, 0x00140E0B); return brLog; }
                        break;
                    case WM_COMMAND: OnCommand(Lo(w), Hi(w), l); return IntPtr.Zero;
                    case WM_TIMER:
                        ticks++; Refresh();
                        if (ticks % 2 == 0) { try { GameWatch.Tick(Cfg, Environment.TickCount64); } catch (Exception ge) { Log.Write("Game rules: " + ge.Message); } }
                        if (dirty && ticks % 2 == 0) { dirty = false; Cfg.Save(); }
                        return IntPtr.Zero;
                    case WM_SIZE:
                        if ((int)w == 1) Native.ShowWindow(h, 0);   // minimized -> hide to tray (like Steam)
                        return IntPtr.Zero;
                    case WM_CLOSE:
                        if (Cfg.CloseToTray) { Native.ShowWindow(h, 0); Cfg.Save(); return IntPtr.Zero; }
                        Win.DestroyWindow(h); return IntPtr.Zero;
                    case WM_DESTROY: Win.PostQuitMessage(0); return IntPtr.Zero;
                    case WM_TRAY:
                        { int ev = Lo(l); if (ev == 0x202 || ev == 0x203) ShowMain(); else if (ev == 0x205) TrayMenu(); return IntPtr.Zero; }
                    case 0x312: if ((int)w == 10) Panic(); return IntPtr.Zero;   // WM_HOTKEY
                    case WM_SHOWME: ShowMain(); return IntPtr.Zero;
                }
            }
            catch (Exception e) { Log.Write("UI error: " + e.Message); }
            return Native.DefWindowProcW(h, m, w, l);
        }

        static void OnCommand(int id, int code, IntPtr ctl)
        {
            if (id == ID_PRESET && code == 1)
            {
                int i = (int)Win.SendMessageW(cbPreset, 0x147, IntPtr.Zero, IntPtr.Zero);
                if (i >= 0 && i < Presets.All.Count) SelectPreset(Presets.All[i].Name, true); else SelectPreset(Presets.CustomName, false);
            }
            else if (id == ID_SAVEPRESET) SavePresetFile();
            else if (id >= ID_PEAK && id < ID_PEAK + 8 && code == 0x300) OnPeakEdited(id - ID_PEAK);
            else if (id == ID_MODE && code == 1)
            {
                int i = (int)Win.SendMessageW(cbMode, 0x147, IntPtr.Zero, IntPtr.Zero);
                Cfg.Mode = i == 1 ? 1 : 0; dirty = true;
                Win.EnableWindow(cbShader, Cfg.Mode != 1);
                ParamsWindow.Close(); RestartIfRunning();
            }
            else if (id == ID_SHADER && code == 1)
            {
                int i = (int)Win.SendMessageW(cbShader, 0x147, IntPtr.Zero, IntPtr.Zero);
                if (i >= 0 && i < shaderFiles.Count && !string.Equals(shaderFiles[i], Cfg.Shader, StringComparison.OrdinalIgnoreCase))
                { Cfg.Shader = shaderFiles[i]; dirty = true; ParamsWindow.Close(); RestartIfRunning(); }
            }
            else if (id == ID_DISPLAY && code == 1)
            {
                int i = (int)Win.SendMessageW(cbDisplay, 0x147, IntPtr.Zero, IntPtr.Zero);
                Cfg.Display = i <= 0 || i > displays.Count ? "" : displays[i - 1].Name; dirty = true; RestartIfRunning();
            }
            else if (id == ID_PARAMS) ParamsWindow.Open(hMain, Cfg);
            else if (id == ID_START) ToggleEngine();
            else if (id == ID_DEBUG) ToggleDebug();
            else if (id == ID_PATTERNS) StartPatterns();
            else if (id == ID_CALIB) CalibWindow.Open(hMain, Cfg);
            else if (id == ID_CAL2) Cal2Window.Open(hMain, Cfg);
            else if (id == ID_POINTS) PointsWindow.Open(hMain, Cfg);
            else if (id == ID_LUTDBG) LutDebugWindow.Open(hMain, Cfg);
            else if (id == ID_FOLDER) Win.ShellExecuteW(IntPtr.Zero, "open", Paths.Base, null, null, 1);
            else if (id >= ID_OPT && id < ID_OPT + opts.Count)
            {
                var o = opts[id - ID_OPT];
                bool v = (int)Win.SendMessageW(o.H, 0xF0, IntPtr.Zero, IntPtr.Zero) == 1;
                o.Set(v); dirty = true;
                if (o.Restart) RestartIfRunning();
            }
        }

        // second instance asks the running one to show itself
        public static bool ActivateExisting()
        {
            IntPtr h = Win.FindWindowW("AblOverlayGui", null);
            if (h == IntPtr.Zero) return false;
            Win.PostMessageW(h, WM_SHOWME, IntPtr.Zero, IntPtr.Zero); return true;
        }
    }
}
