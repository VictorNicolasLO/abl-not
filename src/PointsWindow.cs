using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AblOverlay
{
    // "Profile points" (experimental): choose how many window sizes the ABL profile has (templates 5 / 10 / 15 / 20 or your own list),
    // edit the peak of each, export the generated shader. Shaders are rewritten on the fly (see Profile.cs).
    static unsafe class PointsWindow
    {
        public static IntPtr Handle;
        static WndProcD proc = WndProc;
        static bool registered;
        static Config cfg;
        static IntPtr edList, lblNote;
        static IntPtr[] edVal = new IntPtr[0];
        static double[] win = new double[0];
        static bool updating;

        const int ID_BUILTIN = 9301, ID_T5 = 9305, ID_T10 = 9310, ID_T15 = 9315, ID_T20 = 9320, ID_LIST = 9330, ID_APPLYLIST = 9331, ID_EXPORT = 9332, ID_CLOSE = 9333, ID_VAL = 9400;

        public static void Open(IntPtr owner, Config c)
        {
            if (Handle != IntPtr.Zero) { Win.DestroyWindow(Handle); Handle = IntPtr.Zero; }
            cfg = c;
            var act = Profile.Active(c);
            win = act ?? Profile.Std8; edVal = new IntPtr[win.Length];
            IntPtr inst = Native.GetModuleHandleW(null);
            if (!registered)
            {
                var wc = new WNDCLASS { Proc = proc, Inst = inst, Class = "AblOverlayPoints", Icon = Gui.IconBig, Cursor = Win.LoadCursorW(IntPtr.Zero, (IntPtr)32512), Brush = Skin.Bg };
                Native.RegisterClassW(ref wc); registered = true;
            }
            int rows = Profile.Rows(win.Length);
            const uint style = 0x00CA0000 | 0x02000000;
            RECT r = new RECT { L = 0, T = 0, R = Gui.S(Profile.WinWidth(win.Length)), B = Gui.S(250 + 30 * rows) };
            Win.AdjustWindowRectEx(ref r, style, false, 0);
            Handle = Native.CreateWindowExW(0, "AblOverlayPoints", "abl-not - profile points (experimental)", style, unchecked((int)0x80000000), unchecked((int)0x80000000), r.R - r.L, r.B - r.T, owner, IntPtr.Zero, inst, IntPtr.Zero);
            Win.SendMessageW(Handle, 0x80, (IntPtr)1, Gui.IconBig); Win.SendMessageW(Handle, 0x80, IntPtr.Zero, Gui.IconSmall);
            Build(act != null);
            Skin.Apply(Handle);
            Native.ShowWindow(Handle, 5);
        }

        static string Txt(IntPtr h) { char* b = stackalloc char[512]; int n = Win.GetWindowTextW(h, b, 512); return new string(b, 0, n); }

        static void Build(bool custom)
        {
            IntPtr hw = Handle; int y = 14;
            Gui.Make(hw, "STATIC", "How many window sizes the ABL profile has. More points follow the real curve more closely (and need more photos to measure). Applies to the shaders, LUT mode and the phone measurement.", 0, 0, 14, y, 690, 36, 0);
            y += 42;
            Gui.Make(hw, "STATIC", "Template", 0, 0, 14, y + 4, 70, 20, 0);
            Gui.Make(hw, "BUTTON", "Built-in", 0x10000, 0, 90, y, 90, 26, ID_BUILTIN);
            Gui.Make(hw, "BUTTON", "5 points", 0x10000, 0, 188, y, 90, 26, ID_T5);
            Gui.Make(hw, "BUTTON", "10 points", 0x10000, 0, 286, y, 90, 26, ID_T10);
            Gui.Make(hw, "BUTTON", "15 points", 0x10000, 0, 384, y, 90, 26, ID_T15);
            Gui.Make(hw, "BUTTON", "20 points", 0x10000, 0, 482, y, 90, 26, ID_T20);
            y += 36;
            Gui.Make(hw, "STATIC", "Windows (%)", 0, 0, 14, y + 4, 90, 20, 0);
            edList = Gui.Make(hw, "EDIT", Profile.Format(win), 0x80 | 0x10000, 0x200, 104, y, 470, 24, ID_LIST);
            Gui.Make(hw, "BUTTON", "Apply list", 0x10000 | 0x1, 0, 584, y - 1, 120, 26, ID_APPLYLIST);
            y += 30;
            Gui.Make(hw, "STATIC", "Comma separated, 0.1 to 100 (100 is always included), 3 to " + Profile.MaxPoints + " points. Add or remove sizes as you like, e.g. 0.5, 1, 2, 3, 5, 10 ...", 0, 0, 14, y, 690, 34, 0);
            y += 38;
            var vals = Profile.CurveValues(cfg, win);
            for (int i = 0; i < win.Length; i++)
            {
                int cc = Profile.Cols(win.Length); int x = 14 + (i % cc) * 140, yy = y + (i / cc) * 30;
                Gui.Make(hw, "STATIC", win[i].ToString("0.##", CultureInfo.InvariantCulture) + " %", 0, 0, x, yy + 4, 44, 20, 0);
                edVal[i] = Gui.Make(hw, "EDIT", vals[i].ToString("0", CultureInfo.InvariantCulture), 0x10000 | 0x80, 0x200, x + 46, yy, 68, 24, ID_VAL + i);
                if (!custom) Win.EnableWindow(edVal[i], false);
            }
            y += 30 * Profile.Rows(win.Length) + 6;
            lblNote = Gui.Make(hw, "STATIC", custom
                ? "Peak nits for each window size (edit live). New points start on the curve through your current profile; measure them with Calibrate... (test patterns + the phone app)."
                : "Built-in profile: each shader uses its own points (8 for most, 5 for the Classic ones). Choose a template or type a list to switch to custom points.",
                0, 0, 14, y, 690, 36, 0);
            y += 44;
            Gui.Make(hw, "BUTTON", "Export shader (.fx)...", 0x10000, 0, 14, y, 200, 30, ID_EXPORT);
            Gui.Make(hw, "BUTTON", "Close", 0x10000, 0, 598, y, 106, 30, ID_CLOSE);
        }

        static void Choose(double[] w)
        {
            string name = w == null ? "" : Profile.Format(w);
            if (w != null)
            {   // new points get a value on the curve through the current profile (computed before the list changes)
                var v = Profile.CurveValues(cfg, w);
                for (int i = 0; i < w.Length; i++) { string u = Profile.Uniform(w[i]); if (!cfg.Params.ContainsKey(u)) cfg.Params[u] = v[i]; }
            }
            cfg.ProfileWindows = name;
            Gui.ProfileChanged();
            Open(Gui.MainHandle, cfg);
        }

        static void Export()
        {
            try
            {
                var w = Profile.Current(cfg);
                string src = Paths.ShaderPath(cfg.Shader);
                string fx = Profile.Rewrite(File.ReadAllText(src), w, x => Profile.Value(cfg, x));
                string name = Path.GetFileNameWithoutExtension(src);
                int us = name.LastIndexOf("_p"); if (us > 6 && name.EndsWith("pt")) name = name.Substring(0, us);
                string dst = Path.Combine(Paths.ShaderDir, name + "_p" + w.Length + "pt.fx");
                File.WriteAllText(dst, fx.Replace("\r\n", "\n"));
                Win.MessageBoxW(Handle, "Saved the " + w.Length + "-point shader:\n" + dst + "\n\nIt works in ReShade too (copy it to your reshade-shaders folder). In abl-not it shows in the Shader list after a restart.", "abl-not", 0x40);
            }
            catch (Exception e) { Win.MessageBoxW(Handle, "Could not export: " + e.Message, "abl-not", 0x10); }
        }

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
                            if (code == 0 && id == ID_BUILTIN) Choose(null);
                            else if (code == 0 && id == ID_T5) Choose(Profile.Std5);
                            else if (code == 0 && id == ID_T10) Choose(Profile.T10);
                            else if (code == 0 && id == ID_T15) Choose(Profile.T15);
                            else if (code == 0 && id == ID_T20) Choose(Profile.T20);
                            else if (code == 0 && id == ID_APPLYLIST)
                            {
                                var p = Profile.Parse(Txt(edList));
                                if (p == null) Win.MessageBoxW(h, "Could not read the list. Use numbers between 0.1 and 100 separated by commas, 3 to " + Profile.MaxPoints + " points.", "abl-not", 0x30);
                                else Choose(p);
                            }
                            else if (code == 0 && id == ID_EXPORT) Export();
                            else if (code == 0 && id == ID_CLOSE) Win.DestroyWindow(h);
                            else if (id >= ID_VAL && id < ID_VAL + win.Length && code == 0x300 && !updating)
                            {
                                int i = id - ID_VAL;
                                if (double.TryParse(Txt(edVal[i]).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 20 && v <= 10000)
                                    Gui.SetPoint(Profile.Uniform(win[i]), v);
                            }
                            return IntPtr.Zero;
                        }
                    case 0x2: Handle = IntPtr.Zero; return IntPtr.Zero;
                }
            }
            catch (Exception e) { Log.Write("Profile points window error: " + e.Message); }
            return Native.DefWindowProcW(h, m, w, l);
        }
    }
}
