using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace AblOverlay
{
    // Scrollable window with one control per shader uniform (built from the .fx annotations).
    static unsafe class ParamsWindow
    {
        public static IntPtr Handle;
        static WndProcD proc = WndProc;
        static bool registered;
        static Config cfg;
        static List<Uni> unis;
        static readonly Dictionary<IntPtr, Uni> sliders = new Dictionary<IntPtr, Uni>(), combos = new Dictionary<IntPtr, Uni>(), checks = new Dictionary<IntPtr, Uni>();
        static readonly Dictionary<IntPtr, IntPtr> labels = new Dictionary<IntPtr, IntPtr>();
        static readonly Dictionary<IntPtr, IntPtr> sliderEdit = new Dictionary<IntPtr, IntPtr>();           // slider -> its number box (stepped sliders)
        static readonly Dictionary<IntPtr, KeyValuePair<Uni, IntPtr>> setButtons = new Dictionary<IntPtr, KeyValuePair<Uni, IntPtr>>();   // Set button -> (uniform, number box)
        static readonly Dictionary<string, IntPtr> sliderByName = new Dictionary<string, IntPtr>();
        static int contentH, pos;
        const int ID_RESET = 9000, RANGE = 10000;

        static double Cur(Uni u)
        {
            double v = cfg.Params.TryGetValue(u.Name, out double sv) ? sv : u.Def;
            if (u.Name == "TargetPeak" && v <= 0) v = DispPeak();   // shows the monitor's own peak while the scale is off
            return v;
        }
        static double DispPeak() { foreach (var q in unis) if (q.Name == "DisplayPeak") return cfg.Params.TryGetValue("DisplayPeak", out double d) ? d : q.Def; return 1000; }
        static void Range(Uni u, out double mn, out double mx) { mn = u.HasRange ? u.Min : 0; mx = u.HasRange ? u.Max : Math.Max(1, Math.Abs(u.Def) * 4); if (u.Name == "TargetPeak") mn = 100; }
        // value for a stepped slider: snapped to the step; the scale parameter is stored as 0 (off) when it equals the display peak
        static double Snap(Uni u, double v) { Range(u, out double mn, out double mx); if (u.Step > 0) v = Math.Round(v / u.Step) * u.Step; return Math.Max(mn, Math.Min(mx, v)); }
        static void SetValue(Uni u, double v) { Set(u, (u.Name == "TargetPeak" && Math.Abs(v - DispPeak()) < 0.5) ? 0 : v); }
        static bool Skip(Uni u)
        {
            if (u.Category == "Anti-flicker" || u.Category == "Scene cut") return true;   // replaced by the near-point transitions; still stored and still off by default
            if (u.Name == "Debug" || u.Name == "frametime" || u.Name.StartsWith("Stat")) return true;
            if (u.Name.Length >= 2 && u.Name[0] == 'P' && char.IsDigit(u.Name[1])) return true;    // monitor profile lives in the main window
            return false;
        }

        public static void Close() { if (Handle != IntPtr.Zero) Win.DestroyWindow(Handle); }

        public static void Open(IntPtr owner, Config c)
        {
            if (Handle != IntPtr.Zero) { Native.ShowWindow(Handle, 9); Win.SetForegroundWindow(Handle); return; }
            cfg = c;
            unis = new List<Uni>();
            if (c.Mode == 1) unis = LutModel.Uniforms();
            else
            {
                try { Fx.Transpile(Profile.LoadShader(c, Paths.ShaderPath(c.Shader)), unis, new List<Tex>(), new List<PassInfo>()); }
                catch (Exception e) { Win.MessageBoxW(owner, "Could not read the shader:\n" + e.Message, "abl-not", 0x10); return; }
            }

            IntPtr inst = Native.GetModuleHandleW(null);
            if (!registered)
            {
                var wc = new WNDCLASS { Proc = proc, Inst = inst, Class = "AblOverlayParams", Icon = Gui.IconBig, Cursor = Win.LoadCursorW(IntPtr.Zero, (IntPtr)32512), Brush = Skin.Bg };
                Native.RegisterClassW(ref wc); registered = true;
            }
            const uint style = 0x00CF0000 | 0x00200000 | 0x02000000;   // overlapped window, vertical scroll, clip children
            RECT r = new RECT { L = 0, T = 0, R = Gui.S(540), B = Gui.S(640) };
            Win.AdjustWindowRectEx(ref r, style, false, 0);
            Handle = Native.CreateWindowExW(0, "AblOverlayParams", (c.Mode == 1 ? "LUT mode parameters" : "Shader parameters - " + Paths.FriendlyName(c.Shader)), style, unchecked((int)0x80000000), unchecked((int)0x80000000), r.R - r.L, r.B - r.T, owner, IntPtr.Zero, inst, IntPtr.Zero);
            Win.SendMessageW(Handle, 0x80, (IntPtr)1, Gui.IconBig); Win.SendMessageW(Handle, 0x80, IntPtr.Zero, Gui.IconSmall);
            Build();
            Skin.Apply(Handle);
            Native.ShowWindow(Handle, 5);
        }

        static void Build()
        {
            sliders.Clear(); combos.Clear(); checks.Clear(); labels.Clear(); sliderEdit.Clear(); setButtons.Clear(); sliderByName.Clear();
            IntPtr hw = Handle; int y = 10;
            Gui.Make(hw, "BUTTON", "Reset all to defaults", 0x10000, 0, 12, y, 170, 28, ID_RESET);
            Gui.Make(hw, "STATIC", "Changes apply live. 0 s = instant response.", 0, 0, 192, y + 6, 330, 20, 0);
            y += 40;

            var cats = new List<string>(); foreach (var u in unis) if (!Skip(u) && !cats.Contains(u.Category)) cats.Add(u.Category);
            foreach (var cat in cats)
            {
                IntPtr hd = Gui.Make(hw, "STATIC", cat.Length > 0 ? cat : "General", 0, 0, 12, y, 500, 20, 0);
                Win.SendMessageW(hd, 0x30, Gui.FontBold, (IntPtr)1);
                y += 24;
                foreach (var u in unis)
                {
                    if (Skip(u) || u.Category != cat) continue;
                    double cur = Cur(u);
                    if (u.Type == "bool")
                    {
                        bool two = u.Label.Length > 62;   // long text wraps instead of being cut off
                        IntPtr cb = Gui.Make(hw, "BUTTON", u.Label, 0x3 | 0x2000 | 0x10000, 0, 20, y, 490, two ? 40 : 22, 0);
                        Win.SendMessageW(cb, 0xF1, cur > 0.5 ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);
                        checks[cb] = u; y += two ? 44 : 26;
                    }
                    else if (u.Items != null && u.Items.Length > 0)
                    {
                        bool two = u.Label.Length > 66; Gui.Make(hw, "STATIC", u.Label, 0, 0, 20, y, 490, two ? 36 : 18, 0); y += two ? 38 : 20;
                        IntPtr cb = Gui.Make(hw, "COMBOBOX", "", 0x3 | 0x200000 | 0x10000, 0, 20, y, 440, 220, 0);
                        foreach (var it in u.Items) Win.SendMessageW(cb, 0x143, IntPtr.Zero, it);
                        Win.SendMessageW(cb, 0x14E, (IntPtr)(int)Math.Max(0, Math.Min(u.Items.Length - 1, Math.Round(cur))), IntPtr.Zero);
                        combos[cb] = u; y += 32;
                    }
                    else
                    {
                        Range(u, out double mn, out double mx);
                        bool two = u.Label.Length > 62; IntPtr lb = Gui.Make(hw, "STATIC", "", 0, 0, 20, y, 490, two ? 36 : 18, 0); y += two ? 38 : 20;
                        bool stepped = u.Step > 0;
                        IntPtr tb = Gui.Make(hw, "msctls_trackbar32", "", 0x10 | 0x10000, 0, 14, y, stepped ? 340 : 470, 28, 0);
                        Win.SendMessageW(tb, 0x406, (IntPtr)1, (IntPtr)(RANGE << 16));          // TBM_SETRANGE (0..RANGE)
                        double t = mx > mn ? (cur - mn) / (mx - mn) : 0;
                        Win.SendMessageW(tb, 0x405, (IntPtr)1, (IntPtr)(int)Math.Round(Math.Max(0, Math.Min(1, t)) * RANGE));
                        Win.SendMessageW(tb, 0x415, IntPtr.Zero, (IntPtr)(RANGE / 20));        // page size
                        sliders[tb] = u; labels[tb] = lb; sliderByName[u.Name] = tb;
                        if (stepped)
                        {   // a number box (type a value, then Set or click away) next to the slider
                            IntPtr eb = Gui.Make(hw, "EDIT", Fmt(cur), 0x10000 | 0x80, 0x200, 360, y + 2, 70, 22, 0);
                            IntPtr sb = Gui.Make(hw, "BUTTON", "Set", 0x10000, 0, 436, y + 1, 50, 24, 0);
                            sliderEdit[tb] = eb; setButtons[sb] = new KeyValuePair<Uni, IntPtr>(u, eb);
                        }
                        Win.SetWindowTextW(lb, u.Label + ":  " + Fmt(cur));
                        y += 32;
                    }
                }
                y += 8;
            }
            contentH = Gui.S(y + 10);
            UpdateScroll();
        }

        static string Fmt(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        static double SliderValue(IntPtr tb, Uni u)
        {
            int p = (int)Win.SendMessageW(tb, 0x400, IntPtr.Zero, IntPtr.Zero);
            Range(u, out double mn, out double mx);
            double v = mn + (double)p / RANGE * (mx - mn);
            if (u.Step > 0) return Snap(u, v);
            return u.Type == "int" ? Math.Round(v) : v;
        }

        static void Set(Uni u, double v) { cfg.Params[u.Name] = v; Engine.SetParam(u.Name, v); Gui.MarkDirty(); }

        // ---------------- scrolling ----------------
        static void UpdateScroll()
        {
            Win.GetClientRect(Handle, out RECT rc);
            var si = new SCROLLINFO { Size = (uint)sizeof(SCROLLINFO), Mask = 0x17, Min = 0, Max = contentH, Page = (uint)(rc.B - rc.T), Pos = pos };
            Win.SetScrollInfo(Handle, 1, ref si, true);
        }
        static void ScrollTo(int np)
        {
            Win.GetClientRect(Handle, out RECT rc);
            int max = Math.Max(0, contentH - (rc.B - rc.T));
            np = Math.Max(0, Math.Min(max, np));
            if (np == pos) return;
            Win.ScrollWindowEx(Handle, 0, pos - np, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1 | 2 | 4);
            pos = np; UpdateScroll();
        }

        static IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            try
            {
                switch (m)
                {
                    case 0x2B: case 0x133: case 0x134: case 0x138: { if (Skin.Handle(m, w, l, out IntPtr skinR)) return skinR; break; }
                    case 0x114:   // WM_HSCROLL from a trackbar
                        if (sliders.TryGetValue(l, out Uni su))
                        {
                            double v = SliderValue(l, su); SetValue(su, v);
                            Win.SetWindowTextW(labels[l], su.Label + ":  " + Fmt(v));
                            if (sliderEdit.TryGetValue(l, out IntPtr ebx)) Win.SetWindowTextW(ebx, Fmt(v));
                        }
                        return IntPtr.Zero;
                    case 0x111:   // WM_COMMAND
                        {
                            int id = (int)((long)w & 0xFFFF), code = (int)(((long)w >> 16) & 0xFFFF);
                            if (id == ID_RESET && code == 0) { ResetAll(); return IntPtr.Zero; }
                            if (setButtons.TryGetValue(l, out KeyValuePair<Uni, IntPtr> sbp) && code == 0)
                            {   // typed value: parse, snap, clamp, apply, and move the slider
                                char* tbuf = stackalloc char[64]; int tn = Win.GetWindowTextW(sbp.Value, tbuf, 64);
                                if (double.TryParse(new string(tbuf, 0, tn).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double tv))
                                {
                                    Uni tu = sbp.Key; Range(tu, out double mn2, out double mx2); tv = Math.Max(mn2, Math.Min(mx2, tv));   // typed values are not forced onto the 50 nit grid
                                    SetValue(tu, tv);
                                    if (sliderByName.TryGetValue(tu.Name, out IntPtr stb))
                                    {
                                        Win.SendMessageW(stb, 0x405, (IntPtr)1, (IntPtr)(int)Math.Round(Math.Max(0, Math.Min(1, (tv - mn2) / (mx2 - mn2))) * RANGE));
                                        Win.SetWindowTextW(labels[stb], tu.Label + ":  " + Fmt(tv));
                                    }
                                    Win.SetWindowTextW(sbp.Value, Fmt(tv));
                                }
                                return IntPtr.Zero;
                            }
                            if (combos.TryGetValue(l, out Uni cu) && code == 1)
                                Set(cu, (int)Win.SendMessageW(l, 0x147, IntPtr.Zero, IntPtr.Zero));
                            else if (checks.TryGetValue(l, out Uni ku) && code == 0)
                                Set(ku, (int)Win.SendMessageW(l, 0xF0, IntPtr.Zero, IntPtr.Zero) == 1 ? 1 : 0);
                            return IntPtr.Zero;
                        }
                    case 0x115:   // WM_VSCROLL
                        {
                            Win.GetClientRect(h, out RECT rc); int page = rc.B - rc.T, line = Gui.S(30);
                            int code = (int)((long)w & 0xFFFF), np = pos;
                            if (code == 0) np -= line; else if (code == 1) np += line; else if (code == 2) np -= page; else if (code == 3) np += page;
                            else if (code == 5 || code == 4) { var si = new SCROLLINFO { Size = (uint)sizeof(SCROLLINFO), Mask = 0x10 }; Win.GetScrollInfo(h, 1, ref si); np = si.TrackPos; }
                            ScrollTo(np); return IntPtr.Zero;
                        }
                    case 0x20A:   // WM_MOUSEWHEEL
                        { int delta = (short)(((long)w >> 16) & 0xFFFF); ScrollTo(pos - delta / 120 * Gui.S(60)); return IntPtr.Zero; }
                    case 0x5:     // WM_SIZE
                        if (contentH > 0) { UpdateScroll(); ScrollTo(pos); }
                        return IntPtr.Zero;
                    case 0x2:     // WM_DESTROY
                        Handle = IntPtr.Zero; pos = 0; return IntPtr.Zero;
                }
            }
            catch (Exception e) { Log.Write("Parameter window error: " + e.Message); }
            return Native.DefWindowProcW(h, m, w, l);
        }

        static void ResetAll()
        {
            foreach (var u in unis)
            {
                if (u.Name == "Debug" || u.Name == "frametime" || u.Name.StartsWith("Stat")) continue;
                if (u.Name.Length >= 2 && u.Name[0] == 'P' && char.IsDigit(u.Name[1])) continue;   // keep the monitor profile
                cfg.Params.Remove(u.Name); Engine.SetParam(u.Name, u.Def);
            }
            if (cfg.Params.ContainsKey("ColorMode") == false) { cfg.Params["ColorMode"] = 1; Engine.SetParam("ColorMode", 1); }
            Gui.MarkDirty();
            // rebuild: destroy and reopen
            IntPtr owner = Win.FindWindowW("AblOverlayGui", null);
            Win.DestroyWindow(Handle);
            Open(owner, cfg);
        }
    }
}
