using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace AblOverlay
{
    // LUT live view: the ABL profile with the current operating point, the tone curve the gamma ramp applies right now, and a short history.
    static unsafe class LutDebugWindow
    {
        public static IntPtr Handle;
        static WndProcD proc = WndProc;
        static bool registered;
        static Config cfg;
        const double HistorySec = 20;
        static RECT AreaR, AreaC, AreaTxt;       // chart rectangles in client coordinates (set in Open)

        public static void Open(IntPtr owner, Config c)
        {
            if (Handle != IntPtr.Zero) { Native.ShowWindow(Handle, 9); Win.SetForegroundWindow(Handle); return; }
            cfg = c;
            IntPtr inst = Native.GetModuleHandleW(null);
            if (!registered)
            {
                var wc = new WNDCLASS { Proc = proc, Inst = inst, Class = "AblOverlayLutDbg", Icon = Gui.IconBig, Cursor = Win.LoadCursorW(IntPtr.Zero, (IntPtr)32512), Brush = Skin.Bg };
                Native.RegisterClassW(ref wc); registered = true;
            }
            const uint style = 0x00CA0000 | 0x02000000;
            RECT r = new RECT { L = 0, T = 0, R = Gui.S(924), B = Gui.S(700) };
            Win.AdjustWindowRectEx(ref r, style, false, 0);
            Handle = Native.CreateWindowExW(0, "AblOverlayLutDbg", "abl-not - LUT live view", style, unchecked((int)0x80000000), unchecked((int)0x80000000), r.R - r.L, r.B - r.T, owner, IntPtr.Zero, inst, IntPtr.Zero);
            Win.SendMessageW(Handle, 0x80, (IntPtr)1, Gui.IconBig); Win.SendMessageW(Handle, 0x80, IntPtr.Zero, Gui.IconSmall);
            Win.SetTimer(Handle, (IntPtr)1, 50, IntPtr.Zero);
            Skin.Apply(Handle);
            Native.ShowWindow(Handle, 5);
        }

        struct Pl { public int X0, Y0, X1, Y1; public double Xmin, Xmax, Ymin, Ymax; public bool LogX; }
        static int PX(Pl p, double x)
        {
            double t = p.LogX ? (Math.Log(Math.Max(x, p.Xmin)) - Math.Log(p.Xmin)) / (Math.Log(p.Xmax) - Math.Log(p.Xmin)) : (x - p.Xmin) / (p.Xmax - p.Xmin);
            return p.X0 + (int)Math.Round(Math.Max(-0.05, Math.Min(1.05, t)) * (p.X1 - p.X0));
        }
        static int PY(Pl p, double y) { double t = (y - p.Ymin) / (p.Ymax - p.Ymin); return p.Y1 - (int)Math.Round(Math.Max(-0.05, Math.Min(1.05, t)) * (p.Y1 - p.Y0)); }

        static void Txt(IntPtr dc, int x, int y, string s, uint align = 0) { G.SetTextAlign(dc, align); G.TextOutW(dc, x, y, s, s.Length); }
        static string N0(double v) { return v.ToString("0", CultureInfo.InvariantCulture); }

        static void Frame(IntPtr dc, Pl p, string title, string xl, string yl, double[] xt, double[] yt)
        {
            IntPtr grid = G.CreatePen(0, 1, G.Rgb(42, 49, 64)), axis = G.CreatePen(0, 1, G.Rgb(90, 100, 120)); IntPtr old = G.SelectObject(dc, grid);
            G.SetTextColor(dc, G.Rgb(152, 162, 179));
            foreach (double v in yt) { int y = PY(p, v); G.MoveToEx(dc, p.X0, y, IntPtr.Zero); G.LineTo(dc, p.X1, y); Txt(dc, p.X0 - Gui.S(5), y - Gui.S(8), N0(v), 2); }
            foreach (double v in xt) { int x = PX(p, v); G.MoveToEx(dc, x, p.Y0, IntPtr.Zero); G.LineTo(dc, x, p.Y1); Txt(dc, x, p.Y1 + Gui.S(4), N0(v), 6); }
            G.SelectObject(dc, axis); G.MoveToEx(dc, p.X0, p.Y0, IntPtr.Zero); G.LineTo(dc, p.X0, p.Y1); G.LineTo(dc, p.X1, p.Y1);
            G.SetTextColor(dc, G.Rgb(234, 239, 247)); Txt(dc, p.X0, p.Y0 - Gui.S(20), title);
            G.SetTextColor(dc, G.Rgb(152, 162, 179)); Txt(dc, (p.X0 + p.X1) / 2, p.Y1 + Gui.S(20), xl, 6); Txt(dc, p.X1, p.Y0 - Gui.S(20), yl, 2);
            G.SelectObject(dc, old); G.DeleteObject(grid); G.DeleteObject(axis);
        }

        static void Line(IntPtr dc, Pl p, IList<double> xs, IList<double> ys, uint col, int w)
        {
            int n = xs.Count; if (n < 2) return;
            IntPtr pen = G.CreatePen(0, w, col), old = G.SelectObject(dc, pen);
            POINT* pts = stackalloc POINT[n];
            for (int i = 0; i < n; i++) { pts[i].X = PX(p, xs[i]); pts[i].Y = PY(p, ys[i]); }
            G.Polyline(dc, pts, n);
            G.SelectObject(dc, old); G.DeleteObject(pen);
        }
        static void VLine(IntPtr dc, Pl p, double x, uint col, int style)
        {
            IntPtr pen = G.CreatePen(style, 1, col), old = G.SelectObject(dc, pen); int px = PX(p, x);
            G.MoveToEx(dc, px, p.Y0, IntPtr.Zero); G.LineTo(dc, px, p.Y1); G.SelectObject(dc, old); G.DeleteObject(pen);
        }
        static void HLine(IntPtr dc, Pl p, double y, uint col, int style)
        {
            IntPtr pen = G.CreatePen(style, 1, col), old = G.SelectObject(dc, pen); int py = PY(p, y);
            G.MoveToEx(dc, p.X0, py, IntPtr.Zero); G.LineTo(dc, p.X1, py); G.SelectObject(dc, old); G.DeleteObject(pen);
        }
        static void Dot(IntPtr dc, Pl p, double x, double y, uint fill, uint edge, int r)
        {
            IntPtr b = G.CreateSolidBrush(fill), pen = G.CreatePen(0, 1, edge), ob = G.SelectObject(dc, b), op = G.SelectObject(dc, pen);
            int px = PX(p, x), py = PY(p, y); G.Ellipse(dc, px - r, py - r, px + r, py + r);
            G.SelectObject(dc, ob); G.SelectObject(dc, op); G.DeleteObject(b); G.DeleteObject(pen);
        }

        static void Paint(IntPtr hdc, int cw, int ch)
        {
            IntPtr mem = G.CreateCompatibleDC(hdc), bmp = G.CreateCompatibleBitmap(hdc, cw, ch), oldBmp = G.SelectObject(mem, bmp), oldFont = G.SelectObject(mem, Gui.Font);
            IntPtr white = G.CreateSolidBrush(G.Rgb(22, 27, 37)); RECT full = new RECT { L = 0, T = 0, R = cw, B = ch }; G.FillRect(mem, ref full, white);
            G.SetBkMode(mem, 1);

            var model = new LutModel((n, d) => cfg.Params.TryGetValue(n, out double v) ? v : d, Profile.Active(cfg));
            double D = model.DisplayPeak;
            var s = LutDebug.Recent(HistorySec, out ushort[] ramp, out double f1, out double f2);
            bool live = LutDebug.Active && s.Length > 0;
            LutDebug.Sample cur = live ? s[s.Length - 1] : new LutDebug.Sample();
            double ymax = Math.Ceiling(D * 1.08 / 200.0) * 200.0; var yt = new List<double>(); for (double v = 0; v <= ymax + 1; v += 200) yt.Add(v);

            int m = Gui.S(14), mid = cw / 2, topH = Gui.S(300), top = Gui.S(34);
            // ---- A: ABL profile (allowed peak vs mean brightness) ----
            Pl A = new Pl { X0 = Gui.S(62), Y0 = top, X1 = mid - Gui.S(16), Y1 = top + topH, Xmin = 5, Xmax = 1000, Ymin = 0, Ymax = ymax, LogX = true };
            Frame(mem, A, "ABL profile: allowed peak for the scene's mean brightness", "mean scene brightness (nits, log)", "peak nits", new[] { 10.0, 20, 50, 100, 200, 500, 1000 }, yt.ToArray());
            { // profile curve + points
                var xs = new List<double>(); var ys = new List<double>();
                for (int i = 0; i <= 160; i++) { double mean = Math.Exp(Math.Log(5) + (Math.Log(1000) - Math.Log(5)) * i / 160); xs.Add(mean); ys.Add(model.ProfileAt(mean)); }
                Line(mem, A, xs, ys, G.Rgb(120, 170, 255), Math.Max(2, Gui.S(2)));
                double[] pm = model.ProfileMeans(), pp = model.ProfilePeaks();
                for (int i = 0; i < pm.Length; i++) Dot(mem, A, pm[i], pp[i], G.Rgb(255, 200, 120), G.Rgb(26, 18, 3), Gui.S(4));
                HLine(mem, A, D, G.Rgb(58, 67, 87), 2);
                if (live)
                {
                    VLine(mem, A, cur.Mean, G.Rgb(61, 214, 198), 2);
                    Dot(mem, A, cur.Mean, model.ProfileAt(cur.Mean), G.Rgb(22, 27, 37), G.Rgb(120, 170, 255), Gui.S(6));
                    Dot(mem, A, cur.Mean, cur.Target, G.Rgb(61, 214, 198), G.Rgb(30, 120, 112), Gui.S(6));
                }
            }
            // ---- B: tone curve applied now ----
            Pl B = new Pl { X0 = mid + Gui.S(56), Y0 = top, X1 = cw - m, Y1 = top + topH, Xmin = 0, Xmax = ymax, Ymin = 0, Ymax = ymax };
            Frame(mem, B, "Tone curve now (the gamma ramp)", "input (nits)", "output nits", yt.ToArray(), yt.ToArray());
            {
                var ix = new List<double>(); var iy = new List<double>();
                for (double v = 0; v <= ymax; v += ymax / 100.0) { ix.Add(v); iy.Add(v); }
                Line(mem, B, ix, iy, G.Rgb(74, 84, 102), 1);
                var xs = new List<double>(); var ys = new List<double>();
                if (ramp != null)
                    for (int i = 0; i < 256; i++) { double x = LutModel.PqToNits(i / 255.0); if (x > ymax * 1.02) break; xs.Add(x); ys.Add(LutModel.PqToNits(ramp[i] / 65535.0)); }
                else { xs.AddRange(ix); ys.AddRange(iy); }
                Line(mem, B, xs, ys, G.Rgb(255, 122, 122), Math.Max(2, Gui.S(2)));
                HLine(mem, B, D, G.Rgb(58, 67, 87), 2);
                if (live) { VLine(mem, B, cur.PeakCh, G.Rgb(61, 214, 198), 2); G.SetTextColor(mem, G.Rgb(40, 150, 140)); Txt(mem, PX(B, cur.PeakCh) + Gui.S(4), B.Y0 + Gui.S(4), "frame peak " + N0(cur.PeakCh)); }
            }
            // ---- C: history ----
            Pl C = new Pl { X0 = Gui.S(62), Y0 = top + topH + Gui.S(62), X1 = cw - m, Y1 = top + topH + Gui.S(62) + Gui.S(190), Xmin = -HistorySec, Xmax = 0, Ymin = 0, Ymax = ymax };
            Frame(mem, C, "Last " + HistorySec.ToString("0") + " seconds", "seconds", "nits", new[] { -20.0, -15, -10, -5, 0 }, yt.ToArray());
            if (live)
            {
                var tx = new List<double>(); var a1 = new List<double>(); var a2 = new List<double>(); var a3 = new List<double>();
                foreach (var q in s) { tx.Add(q.T - cur.T); a1.Add(q.Mean); a2.Add(q.PeakCh); a3.Add(q.Target); }
                Line(mem, C, tx, a1, G.Rgb(120, 170, 255), 1); Line(mem, C, tx, a2, G.Rgb(255, 122, 122), 1); Line(mem, C, tx, a3, G.Rgb(61, 214, 198), Math.Max(2, Gui.S(2)));
            }
            { int lx = C.X0 + Gui.S(8), ly = C.Y0 + Gui.S(4);
              G.SetTextColor(mem, G.Rgb(120, 170, 255)); Txt(mem, lx, ly, "mean");
              G.SetTextColor(mem, G.Rgb(255, 122, 122)); Txt(mem, lx + Gui.S(60), ly, "frame peak (brightest channel)");
              G.SetTextColor(mem, G.Rgb(61, 214, 198)); Txt(mem, lx + Gui.S(260), ly, "curve_like (allowed peak)"); }

            // ---- readout ----
            G.SetTextColor(mem, G.Rgb(234, 239, 247));
            int ty = C.Y1 + Gui.S(34);
            if (!live)
                Txt(mem, m, ty, "No data: set Mode to LUT and start the overlay. (Shader mode has its own debug display: Debug button / Ctrl+Alt+F11.)");
            else
            {
                double c = Math.Max(Math.Min(D + (cur.Target - D) * model.Param("CompStrength", 1), D), 1.0), g = D / c;
                double gl = 1.0;
                if (model.HybridOn && g > 1.0001) { gl = Math.Min(Math.Max(D / (Math.Max(cur.PeakCh, 1.0) * model.Param("PeakMargin", 2.0)), 1.0), g); gl = 1.0 + (gl - 1.0) * Math.Min(1.0, model.Param("HybridAmount", 0)); }
                double win = Math.Min(1, Math.Max(0, cur.Mean / Math.Max(cur.Peak, 1.0))) * 100.0;
                Txt(mem, m, ty, "mean " + N0(cur.Mean) + " nits   |   frame peak " + N0(cur.PeakCh) + " nits (area peak " + N0(cur.Peak) + ")   |   equivalent window ~" + N0(win) + " %   |   above thresholds: " + N0(f1 * 100) + " % / " + N0(f2 * 100) + " %");
                Txt(mem, m, ty + Gui.S(22), "curve_like " + N0(cur.Target) + " nits   |   gain " + g.ToString("0.00", CultureInfo.InvariantCulture) + "x" + (model.HybridOn ? " = linear " + gl.ToString("0.00", CultureInfo.InvariantCulture) + "x * curve " + (g / gl).ToString("0.00", CultureInfo.InvariantCulture) + "x" : "") + "   |   " + Engine.Perf);
            }
            Txt(mem, m, ty + Gui.S(46), "Orange dots: your profile points. Blue: allowed peak from the profile. White dot: profile value at the current mean; green dot: final curve_like (differs when the area method is used).");

            G.BitBlt(hdc, 0, 0, cw, ch, mem, 0, 0, 0x00CC0020);
            G.SelectObject(mem, oldFont); G.SelectObject(mem, oldBmp); G.DeleteObject(bmp); G.DeleteDC(mem); G.DeleteObject(white);
        }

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
                            RECT cr; Win.GetClientRect(h, out cr); Paint(dc, cr.R - cr.L, cr.B - cr.T);
                            G.EndPaint(h, ref ps); return IntPtr.Zero;
                        }
                    case 0x14: return (IntPtr)1;   // WM_ERASEBKGND: we paint everything
                    case 0x113: { RECT cr; Win.GetClientRect(h, out cr); G.InvalidateRect(h, ref cr, false); return IntPtr.Zero; }   // WM_TIMER
                    case 0x2: Win.KillTimer(h, (IntPtr)1); Handle = IntPtr.Zero; return IntPtr.Zero;
                }
            }
            catch (Exception e) { Log.Write("LUT live view error: " + e.Message); }
            return Native.DefWindowProcW(h, m, w, l);
        }
    }
}
