using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace AblOverlay
{
    // The painted main window (glass look): anti-aliased GDI+ drawing into a back buffer. The old native controls still exist
    // (hidden) and keep all the logic; this view only draws and turns clicks into the same commands.
    static unsafe partial class Gui
    {
        // ---- GDI+ / GDI interop ----
        [StructLayout(LayoutKind.Sequential)] struct GdipInput { public uint Version; public IntPtr Debug; public int NoThread, NoCodecs; }
        [StructLayout(LayoutKind.Sequential)] struct RectF { public float X, Y, W, H; }
        [StructLayout(LayoutKind.Sequential)] struct PtF { public float X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct PAINTSTRUCT { public IntPtr Hdc; public int Erase; public RECT Rc; public int Restore, Inc; public fixed byte Res[32]; }
        [StructLayout(LayoutKind.Sequential)] struct TRACKME { public uint Size, Flags; public IntPtr Wnd; public uint Hover; }
        [DllImport("gdiplus.dll")] static extern int GdiplusStartup(out IntPtr token, ref GdipInput i, IntPtr o);
        [DllImport("gdiplus.dll")] static extern int GdipCreateFromHDC(IntPtr hdc, out IntPtr g);
        [DllImport("gdiplus.dll")] static extern int GdipDeleteGraphics(IntPtr g);
        [DllImport("gdiplus.dll")] static extern int GdipSetSmoothingMode(IntPtr g, int m);
        [DllImport("gdiplus.dll")] static extern int GdipSetTextRenderingHint(IntPtr g, int m);
        [DllImport("gdiplus.dll")] static extern int GdipCreateSolidFill(uint argb, out IntPtr b);
        [DllImport("gdiplus.dll")] static extern int GdipDeleteBrush(IntPtr b);
        [DllImport("gdiplus.dll")] static extern int GdipFillRectangle(IntPtr g, IntPtr b, float x, float y, float w, float h);
        [DllImport("gdiplus.dll")] static extern int GdipFillEllipse(IntPtr g, IntPtr b, float x, float y, float w, float h);
        [DllImport("gdiplus.dll")] static extern int GdipFillPath(IntPtr g, IntPtr b, IntPtr path);
        [DllImport("gdiplus.dll")] static extern int GdipDrawPath(IntPtr g, IntPtr pen, IntPtr path);
        [DllImport("gdiplus.dll")] static extern int GdipDrawLines(IntPtr g, IntPtr pen, PtF* pts, int n);
        [DllImport("gdiplus.dll")] static extern int GdipCreatePath(int fill, out IntPtr p);
        [DllImport("gdiplus.dll")] static extern int GdipDeletePath(IntPtr p);
        [DllImport("gdiplus.dll")] static extern int GdipAddPathArc(IntPtr p, float x, float y, float w, float h, float start, float sweep);
        [DllImport("gdiplus.dll")] static extern int GdipAddPathEllipse(IntPtr p, float x, float y, float w, float h);
        [DllImport("gdiplus.dll")] static extern int GdipClosePathFigure(IntPtr p);
        [DllImport("gdiplus.dll")] static extern int GdipCreatePen1(uint argb, float w, int unit, out IntPtr pen);
        [DllImport("gdiplus.dll")] static extern int GdipSetPenLineJoin(IntPtr pen, int j);
        [DllImport("gdiplus.dll")] static extern int GdipSetPenStartCap(IntPtr pen, int c);
        [DllImport("gdiplus.dll")] static extern int GdipSetPenEndCap(IntPtr pen, int c);
        [DllImport("gdiplus.dll")] static extern int GdipDeletePen(IntPtr pen);
        [DllImport("gdiplus.dll")] static extern int GdipCreatePathGradientFromPath(IntPtr path, out IntPtr brush);
        [DllImport("gdiplus.dll")] static extern int GdipSetPathGradientCenterColor(IntPtr brush, uint argb);
        [DllImport("gdiplus.dll")] static extern int GdipSetPathGradientSurroundColorsWithCount(IntPtr brush, uint* colors, ref int count);
        [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] static extern int GdipCreateFontFamilyFromName(string name, IntPtr coll, out IntPtr fam);
        [DllImport("gdiplus.dll")] static extern int GdipCreateFont(IntPtr fam, float em, int style, int unit, out IntPtr font);
        [DllImport("gdiplus.dll")] static extern int GdipCreateStringFormat(int attrs, int lang, out IntPtr fmt);
        [DllImport("gdiplus.dll")] static extern int GdipSetStringFormatAlign(IntPtr fmt, int a);
        [DllImport("gdiplus.dll")] static extern int GdipSetStringFormatLineAlign(IntPtr fmt, int a);
        [DllImport("gdiplus.dll")] static extern int GdipSetStringFormatFlags(IntPtr fmt, int f);
        [DllImport("gdiplus.dll")] static extern int GdipSetStringFormatTrimming(IntPtr fmt, int t);
        [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] static extern int GdipDrawString(IntPtr g, string s, int len, IntPtr font, ref RectF r, IntPtr fmt, IntPtr brush);
        [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] static extern int GdipMeasureString(IntPtr g, string s, int len, IntPtr font, ref RectF layout, IntPtr fmt, out RectF box, int* cp, int* lines);
        [DllImport("gdiplus.dll")] static extern int GdipFlush(IntPtr g, int intention);
        [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr h, out PAINTSTRUCT ps);
        [DllImport("user32.dll")] static extern bool EndPaint(IntPtr h, ref PAINTSTRUCT ps);
        [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h, IntPtr rc, bool erase);
        [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool repaint);
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKME t);
        [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr c);
        [DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr h);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
        [DllImport("gdi32.dll")] static extern uint SetTextColor(IntPtr dc, uint c);
        [DllImport("gdi32.dll")] static extern uint SetBkColor(IntPtr dc, uint c);
        [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(uint c);
        [DllImport("user32.dll")] static extern int DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, uint step, IntPtr br, uint flags);

        // ---- palette (same tokens as the design) ----
        const uint cGround = 0xFF0B0E14u, cText = 0xFFEAEFF7u, cMuted = 0xFFB4BDCCu, cAccent = 0xFFFFB547u, cAccentInk = 0xFF1A1203u, cRun = 0xFF3DD6C6u, cBad = 0xFFFF7A7Au;
        static uint Al(uint rgb, int a) { return ((uint)a << 24) | (rgb & 0xFFFFFF); }

        static IntPtr gpTok, hLog, brLog; static bool gpOk;
        static readonly Dictionary<string, IntPtr> fontCache = new Dictionary<string, IntPtr>();
        static IntPtr famUi, fmtL, fmtC, fmtR;
        static IntPtr gGfx;                                  // current Graphics while painting
        class Hit { public string Id; public float X, Y, W, H; }
        static readonly List<Hit> hits = new List<Hit>();
        static string hover = "", pressed = "";
        static bool tracking;
        static float CW = 700, CH = 820;                     // client size in design pixels

        static void ViewInit()
        {
            var gi = new GdipInput { Version = 1 };
            gpOk = GdiplusStartup(out gpTok, ref gi, IntPtr.Zero) == 0;
            if (!gpOk) return;
            GdipCreateFontFamilyFromName("Segoe UI", IntPtr.Zero, out famUi);
            GdipCreateStringFormat(0, 0, out fmtL); GdipCreateStringFormat(0, 0, out fmtC); GdipCreateStringFormat(0, 0, out fmtR);
            foreach (var f in new[] { fmtL, fmtC, fmtR }) { GdipSetStringFormatLineAlign(f, 1); GdipSetStringFormatFlags(f, 0x1000 /*no wrap*/); GdipSetStringFormatTrimming(f, 3); }
            GdipSetStringFormatAlign(fmtL, 0); GdipSetStringFormatAlign(fmtC, 1); GdipSetStringFormatAlign(fmtR, 2);
            brLog = CreateSolidBrush(0x00140E0Bu);            // BGR of #0B0E14 for the log box
        }

        static IntPtr FontOf(float px, bool bold)
        {
            string k = px.ToString("0.0", CultureInfo.InvariantCulture) + (bold ? "b" : "r");
            if (!fontCache.TryGetValue(k, out IntPtr f)) { GdipCreateFont(famUi, px, bold ? 1 : 0, 2, out f); fontCache[k] = f; }
            return f;
        }

        // ---- drawing helpers (coordinates in design pixels, scaled here) ----
        static void Rect(float x, float y, float w, float h, uint argb)
        { GdipCreateSolidFill(argb, out IntPtr b); GdipFillRectangle(gGfx, b, x * Sc, y * Sc, w * Sc, h * Sc); GdipDeleteBrush(b); }
        static IntPtr RRPath(float x, float y, float w, float h, float r)
        {
            GdipCreatePath(0, out IntPtr p); float d = r * 2 * Sc; x *= Sc; y *= Sc; w *= Sc; h *= Sc;
            GdipAddPathArc(p, x, y, d, d, 180, 90); GdipAddPathArc(p, x + w - d, y, d, d, 270, 90);
            GdipAddPathArc(p, x + w - d, y + h - d, d, d, 0, 90); GdipAddPathArc(p, x, y + h - d, d, d, 90, 90); GdipClosePathFigure(p);
            return p;
        }
        static void FillRR(float x, float y, float w, float h, float r, uint argb)
        { var p = RRPath(x, y, w, h, r); GdipCreateSolidFill(argb, out IntPtr b); GdipFillPath(gGfx, b, p); GdipDeleteBrush(b); GdipDeletePath(p); }
        static void StrokeRR(float x, float y, float w, float h, float r, uint argb, float lw = 1f)
        { var p = RRPath(x + .5f, y + .5f, w - 1, h - 1, r); GdipCreatePen1(argb, lw * Sc, 2, out IntPtr pen); GdipDrawPath(gGfx, pen, p); GdipDeletePen(pen); GdipDeletePath(p); }
        static void Glow(float cx, float cy, float r, uint rgb, int alpha)
        {
            GdipCreatePath(0, out IntPtr p); GdipAddPathEllipse(p, (cx - r) * Sc, (cy - r) * Sc, 2 * r * Sc, 2 * r * Sc);
            GdipCreatePathGradientFromPath(p, out IntPtr b); GdipSetPathGradientCenterColor(b, Al(rgb, alpha));
            uint sur = Al(rgb, 0); int n = 1; GdipSetPathGradientSurroundColorsWithCount(b, &sur, ref n);
            GdipFillPath(gGfx, b, p); GdipDeleteBrush(b); GdipDeletePath(p);
        }
        static void Text(string s, float x, float y, float w, float h, float size, uint argb, bool bold = false, int align = 0)
        {
            if (string.IsNullOrEmpty(s)) return;
            GdipCreateSolidFill(argb, out IntPtr b); var r = new RectF { X = x * Sc, Y = y * Sc, W = w * Sc, H = h * Sc };
            GdipDrawString(gGfx, s, -1, FontOf(size * Sc, bold), ref r, align == 1 ? fmtC : align == 2 ? fmtR : fmtL, b); GdipDeleteBrush(b);
        }
        static float Measure(string s, float size, bool bold = false)
        {
            var lay = new RectF { X = 0, Y = 0, W = 2000, H = 100 }; GdipMeasureString(gGfx, s, -1, FontOf(size * Sc, bold), ref lay, fmtL, out RectF box, null, null); return box.W / Sc;
        }
        static void Line(PtF[] pts, uint argb, float w)
        {
            GdipCreatePen1(argb, w * Sc, 2, out IntPtr pen); GdipSetPenLineJoin(pen, 2); GdipSetPenStartCap(pen, 2); GdipSetPenEndCap(pen, 2);
            fixed (PtF* pp = pts) GdipDrawLines(gGfx, pen, pp, pts.Length); GdipDeletePen(pen);
        }
        static void Card(float x, float y, float w, float h) { FillRR(x, y, w, h, 14, 0x12FFFFFFu); StrokeRR(x, y, w, h, 14, 0x29FFFFFFu); }
        static void Label(string s, float x, float y) { Text(s.ToUpperInvariant(), x, y, 300, 16, 11.5f, cMuted, true); }

        // widgets: drawn and registered in the same pass
        static bool Hov(string id) { return hover == id; }
        static void Field(string id, string text, float x, float y, float w, float h = 40, string prefix = null)
        {
            bool hv = Hov(id); FillRR(x, y, w, h, 10, hv ? 0x24FFFFFFu : 0x14FFFFFFu); StrokeRR(x, y, w, h, 10, hv ? 0x47FFFFFFu : 0x2EFFFFFFu);
            float tx = x + 14;
            if (prefix != null) { Text(prefix, tx, y, w, h, 14.5f, cMuted); tx += Measure(prefix + " ", 14.5f); }
            Text(text, tx, y, w - (tx - x) - 34, h, 14.5f, cText);
            PtF[] ch = { new PtF { X = (x + w - 24) * Sc, Y = (y + h / 2 - 2) * Sc }, new PtF { X = (x + w - 19) * Sc, Y = (y + h / 2 + 3) * Sc }, new PtF { X = (x + w - 14) * Sc, Y = (y + h / 2 - 2) * Sc } };
            Line(ch, cMuted, 1.6f); hits.Add(new Hit { Id = id, X = x, Y = y, W = w, H = h });
        }
        static void Btn(string id, string text, float x, float y, float w, float h, bool primary, bool accentOutline = false)
        {
            bool hv = Hov(id), pr = pressed == id;
            if (primary) { FillRR(x, y, w, h, 12, pr ? 0xFFE6A23Fu : hv ? 0xFFFFC266u : cAccent); Text(text, x, y, w, h, 16, cAccentInk, true, 1); }
            else
            {
                FillRR(x, y, w, h, 10, hv ? 0x24FFFFFFu : 0x14FFFFFFu);
                StrokeRR(x, y, w, h, 10, accentOutline ? Al(cAccent, 150) : 0x38FFFFFFu);
                Text(text, x, y, w, h, 14, accentOutline ? 0xFFFFC878u : cText, true, 1);
            }
            hits.Add(new Hit { Id = id, X = x, Y = y, W = w, H = h });
        }
        static void Link(string id, string text, float x, float y)
        {
            float w = Measure(text, 14) + 4; Text(text, x, y, w + 4, 22, 14, Hov(id) ? cText : cMuted);
            hits.Add(new Hit { Id = id, X = x - 4, Y = y - 4, W = w + 12, H = 30 });
        }

        // ---- paint ----
        static string PresetLabel()
        {
            var p = Presets.Find(Cfg.Preset); return p != null ? p.Name : Presets.CustomName;
        }
        static string DisplayLabel()
        {
            string n = Cfg.Display; if (string.IsNullOrEmpty(n)) return "Primary display";
            foreach (var d in displays) if (string.Equals(d.Name, n, StringComparison.OrdinalIgnoreCase)) return d.ToString().Replace("  ", " · ");
            return n;
        }
        static void PaintView(IntPtr g)
        {
            gGfx = g; hits.Clear();
            GdipSetSmoothingMode(g, 4); GdipSetTextRenderingHint(g, 4);
            Rect(0, 0, CW, CH, cGround);
            Glow(60, 30, 430, 0xFFB547, 96); Glow(CW, CH, 470, 0x3DD6C6, 66);
            const float L = 32, Wd = 636;
            // header
            GdipFlush(g, 1);
            DrawIconEx(gDc, (int)(L * Sc), (int)(32 * Sc), IconBig, (int)(32 * Sc), (int)(32 * Sc), 0u, IntPtr.Zero, 3u);
            Text("abl-not", L + 44, 32, 200, 32, 20, cText, true);
            bool run = Engine.Running, err = Engine.Status != null && Engine.Status.StartsWith("Error");
            string pill = err ? "Error" : run ? "Running · " + (Cfg.Mode == 1 ? "LUT only" : "Shader overlay") : "Stopped";
            uint pc = err ? cBad : run ? cRun : cMuted;
            float pw = Measure(pill, 13, true) + 44;
            FillRR(L + Wd - pw, 34, pw, 30, 15, Al(pc, 36)); StrokeRR(L + Wd - pw, 34, pw, 30, 15, Al(pc, 100));
            { GdipCreatePath(0, out IntPtr e); GdipAddPathEllipse(e, (L + Wd - pw + 14) * Sc, 45 * Sc, 8 * Sc, 8 * Sc); GdipCreateSolidFill(pc, out IntPtr bb); GdipFillPath(g, bb, e); GdipDeleteBrush(bb); GdipDeletePath(e); }
            Text(pill, L + Wd - pw + 28, 34, pw, 30, 13, pc, true);

            // monitor card
            float y = 84; Card(L, y, Wd, 222);
            Label("Monitor", L + 20, y + 20); Link("display", DisplayLabel(), L + Wd - 20 - Measure(DisplayLabel(), 14) - 4, y + 16);
            Field("preset", PresetLabel(), L + 20, y + 46, Wd - 40 - 112);
            Btn("savepreset", "Save as…", L + Wd - 20 - 100, y + 46, 100, 40, false);
            float py = y + 100;
            FillRR(L + 20, py, Wd - 40, 100, 10, Al(0x0B0E14, 90));
            DrawCurve(L + 36, py + 14, 220, 72);
            double[] wins = Profile.Current(Cfg); double[] vals = Profile.CurveValues(Cfg, wins);
            string rng = vals.Length > 0 ? Math.Round(vals[0]).ToString(CultureInfo.InvariantCulture) + " → " + Math.Round(vals[vals.Length - 1]).ToString(CultureInfo.InvariantCulture) + " nits" : "";
            Text(rng, L + 276, py + 22, 200, 24, 15, cText, true);
            Text(wins.Length + " profile points", L + 276, py + 48, 200, 22, 13, cMuted);
            Btn("points", "Edit points", L + Wd - 20 - 16 - 120, py + 12, 120, 34, false, true);
            Btn("export", "Export shader…", L + Wd - 20 - 16 - 120, py + 54, 120, 34, false);

            // mode card
            y = 322; bool shader = Cfg.Mode != 1; float h2 = 224;
            Card(L, y, Wd, h2); Label("How to apply it", L + 20, y + 20);
            float sx = L + 20, sw = Wd - 40; FillRR(sx, y + 46, sw, 46, 12, Al(0x0B0E14, 100));
            string[] seg = { "LUT only", "Shader overlay · experimental" };
            for (int i = 0; i < 2; i++)
            {
                float bx = sx + 4 + i * (sw - 8) / 2, bw = (sw - 8) / 2 - (i == 0 ? 2 : 0), by = y + 50; int mode = i == 0 ? 1 : 0; bool on = Cfg.Mode == mode;
                string id = "mode" + mode;
                if (on) { FillRR(bx, by, bw, 38, 9, 0x24FFFFFFu); StrokeRR(bx, by, bw, 38, 9, 0x33FFFFFFu); }
                Text(seg[i], bx, by, bw, 38, 14, on ? cText : (Hov(id) ? cText : cMuted), on, 1);
                hits.Add(new Hit { Id = id, X = bx, Y = by, W = bw, H = 38 });
            }
            Text(shader ? "Shader overlay (experimental): highest quality. Draws a transparent layer over the screen and reads the picture directly."
                        : "Default. Lightest and no overlay window: adjusts the display curve from the screen brightness.", L + 20, y + 100, Wd - 40, 40, 13, cMuted);
            if (shader)
            {
                Field("shader", Paths.FriendlyName(Cfg.Shader), L + 20, y + 150, Wd - 40 - 92, 40, "Curve");
                Btn("tune", "Tune…", L + Wd - 20 - 80, y + 150, 80, 40, false);
            }
            else
            {   // LUT mode has its own parameters (tone curve, strength, tail ...): same Tune button
                FillRR(L + 20, y + 150, Wd - 40 - 92, 40, 10, 0x0FFFFFFFu); StrokeRR(L + 20, y + 150, Wd - 40 - 92, 40, 10, 0x24FFFFFFu);
                Text("Tone curve, strength and the other LUT settings", L + 34, y + 150, Wd - 40 - 120, 40, 14.5f, cMuted);
                Btn("tune", "Tune…", L + Wd - 20 - 80, y + 150, 80, 40, false);
            }

            // actions
            y += h2 + 16;
            Btn("start", run ? "Stop" : "Start", L, y, 360, 52, true);
            if (Cfg.Experimental) { float hw2 = (Wd - 372 - 8) / 2; Btn("calib", "Calibrate…", L + 372, y, hw2, 52, false); Btn("cal2", "Calibrate V2", L + 372 + hw2 + 8, y, hw2, 52, false); }
            else Btn("calib", "Calibrate…", L + 372, y, Wd - 372, 52, false);
            y += 68;
            string perf = Engine.Perf ?? "";
            Text(perf.Length > 0 ? perf.Replace("|", " · ") : (Engine.Status ?? ""), L, y, Wd, 20, 13, err ? cBad : cMuted);
            y += 28;

            // log box (real EDIT control)
            float fy = CH - 32 - 22, ly = y, lh = Math.Max(60, fy - 16 - ly);
            FillRR(L, ly, Wd, lh, 14, Al(0x0B0E14, 115)); StrokeRR(L, ly, Wd, lh, 14, 0x1AFFFFFFu);
            if (hLog != IntPtr.Zero) MoveWindow(hLog, (int)((L + 14) * Sc), (int)((ly + 10) * Sc), (int)((Wd - 28) * Sc), (int)((lh - 20) * Sc), true);

            // footer
            Link("options", "Options ▾", L, fy); Link("lutdbg", "LUT live view", L + 92, fy); Link("folder", "Open folder", L + 208, fy);
            Text(Updater.Status != "" ? Updater.Status : Updater.Available != null ? "Update available: " + Updater.Available.Tag : "v" + Updater.Display, L + Wd - 260, fy, 260, 22, 12, Updater.Available != null && Updater.Status == "" ? cAccent : cMuted, false, 2);
        }
        static IntPtr gDc;
        static void DrawCurve(float x, float y, float w, float h)
        {
            double[] wins = Profile.Current(Cfg); double[] v = Profile.CurveValues(Cfg, wins);
            if (wins.Length < 2) return;
            double lo = v[0], hi = v[0]; foreach (var q in v) { lo = Math.Min(lo, q); hi = Math.Max(hi, q); }
            double x0 = Math.Log(wins[0]), x1 = Math.Log(wins[wins.Length - 1]); if (hi - lo < 1) hi = lo + 1;
            var pts = new List<PtF>();
            for (int s = 0; s <= 60; s++)
            {
                double wx = Math.Exp(x0 + (x1 - x0) * s / 60.0); double val = Curve.At(wins, v, wx);
                pts.Add(new PtF { X = (x + (float)((x1 > x0 ? (Math.Log(wx) - x0) / (x1 - x0) : 0) * w)) * Sc, Y = (y + (float)((hi - val) / (hi - lo) * (h - 6)) + 3) * Sc });
            }
            Line(pts.ToArray(), cAccent, 2.5f);
            for (int i = 0; i < wins.Length; i++)
            {
                float px = x + (float)((Math.Log(wins[i]) - x0) / (x1 - x0) * w), pyy = y + (float)((hi - v[i]) / (hi - lo) * (h - 6)) + 3;
                GdipCreatePath(0, out IntPtr e); GdipAddPathEllipse(e, (px - 3.5f) * Sc, (pyy - 3.5f) * Sc, 7 * Sc, 7 * Sc); GdipCreateSolidFill(cAccent, out IntPtr bb); GdipFillPath(gGfx, bb, e); GdipDeleteBrush(bb); GdipDeletePath(e);
            }
        }

        static void ViewPaint(IntPtr h)
        {
            var ps = new PAINTSTRUCT(); IntPtr dc = BeginPaint(h, out ps);
            try
            {
                if (!gpOk) return;
                Win.GetClientRect(h, out RECT rc); int w = rc.R - rc.L, hh = rc.B - rc.T; if (w <= 0 || hh <= 0) return;
                CW = w / Sc; CH = hh / Sc;
                IntPtr mdc = CreateCompatibleDC(dc), bmp = CreateCompatibleBitmap(dc, w, hh), old = SelectObject(mdc, bmp);
                gDc = mdc; GdipCreateFromHDC(mdc, out IntPtr g);
                PaintView(g); GdipFlush(g, 1); GdipDeleteGraphics(g);
                BitBlt(dc, 0, 0, w, hh, mdc, 0, 0, 0x00CC0020u);
                SelectObject(mdc, old); Win.DeleteObject(bmp); DeleteDC(mdc);
            }
            finally { EndPaint(h, ref ps); }
        }

        // ---- input ----
        static string HitAt(int px, int py)
        {
            float x = px / Sc, y = py / Sc;
            for (int i = hits.Count - 1; i >= 0; i--) { var t = hits[i]; if (x >= t.X && x < t.X + t.W && y >= t.Y && y < t.Y + t.H) return t.Id; }
            return "";
        }
        static void ViewMouse(IntPtr h, uint m, IntPtr l)
        {
            int px = (short)((long)l & 0xFFFF), py = (short)(((long)l >> 16) & 0xFFFF);
            if (m == 0x200)   // WM_MOUSEMOVE
            {
                string id = HitAt(px, py);
                if (!tracking) { var t = new TRACKME { Size = (uint)sizeof(TRACKME), Flags = 2, Wnd = h }; TrackMouseEvent(ref t); tracking = true; }
                if (id != hover) { hover = id; InvalidateRect(h, IntPtr.Zero, false); }
            }
            else if (m == 0x2A3) { tracking = false; if (hover != "") { hover = ""; InvalidateRect(h, IntPtr.Zero, false); } }   // WM_MOUSELEAVE
            else if (m == 0x201) { pressed = HitAt(px, py); if (pressed != "") SetCapture(h); InvalidateRect(h, IntPtr.Zero, false); }
            else if (m == 0x202)
            {
                string id = HitAt(px, py), was = pressed; pressed = ""; ReleaseCapture(); InvalidateRect(h, IntPtr.Zero, false);
                if (id != "" && id == was) ViewClick(id, h);
            }
        }
        static int Popup(IntPtr h, List<string> items, int checkedIdx, string id)
        {
            var hh = hits.Find(t => t.Id == id); var pt = new POINT { X = (int)((hh != null ? hh.X : 0) * Sc), Y = (int)((hh != null ? hh.Y + hh.H : 0) * Sc) };
            ClientToScreen(h, ref pt);
            IntPtr menu = Win.CreatePopupMenu();
            for (int i = 0; i < items.Count; i++) Win.AppendMenuW(menu, (uint)(i == checkedIdx ? 8 : 0), (UIntPtr)(i + 1), items[i]);
            Win.SetForegroundWindow(h);
            int cmd = Win.TrackPopupMenu(menu, 0x100, pt.X, pt.Y, 0, h, IntPtr.Zero);   // TPM_RETURNCMD
            Win.DestroyMenu(menu); return cmd - 1;
        }
        static void ViewClick(string id, IntPtr h)
        {
            switch (id)
            {
                case "preset":
                    {
                        var items = new List<string>(); foreach (var p in Presets.All) items.Add(p.Name); items.Add(Presets.CustomName);
                        var cur = Presets.Find(Cfg.Preset); int i = Popup(h, items, cur != null ? Presets.All.IndexOf(cur) : items.Count - 1, id);
                        if (i >= 0) { Win.SendMessageW(cbPreset, 0x14E, (IntPtr)i, IntPtr.Zero); OnCommand(ID_PRESET, 1, IntPtr.Zero); }
                        break;
                    }
                case "savepreset": OnCommand(ID_SAVEPRESET, 0, IntPtr.Zero); break;
                case "points": OnCommand(ID_POINTS, 0, IntPtr.Zero); break;
                case "export": PointsWindow.Export(h, Cfg); break;
                case "mode1": case "mode0":
                    Win.SendMessageW(cbMode, 0x14E, (IntPtr)(id == "mode1" ? 1 : 0), IntPtr.Zero); OnCommand(ID_MODE, 1, IntPtr.Zero); break;
                case "shader":
                    {
                        var items = new List<string>(); foreach (var f in shaderFiles) items.Add(Paths.FriendlyName(f));
                        int cur = shaderFiles.FindIndex(f => string.Equals(f, Cfg.Shader, StringComparison.OrdinalIgnoreCase)); int i = Popup(h, items, cur, id);
                        if (i >= 0) { Win.SendMessageW(cbShader, 0x14E, (IntPtr)i, IntPtr.Zero); OnCommand(ID_SHADER, 1, IntPtr.Zero); }
                        break;
                    }
                case "tune": OnCommand(ID_PARAMS, 0, IntPtr.Zero); break;
                case "display":
                    {
                        var items = new List<string> { "Primary display (automatic)" }; foreach (var d in displays) items.Add(d.ToString());
                        int cur = 0; for (int i = 0; i < displays.Count; i++) if (string.Equals(displays[i].Name, Cfg.Display, StringComparison.OrdinalIgnoreCase)) cur = i + 1;
                        int sel = Popup(h, items, cur, id);
                        if (sel >= 0) { Win.SendMessageW(cbDisplay, 0x14E, (IntPtr)sel, IntPtr.Zero); OnCommand(ID_DISPLAY, 1, IntPtr.Zero); }
                        break;
                    }
                case "start": ToggleEngine(); break;
                case "calib": OnCommand(ID_CALIB, 0, IntPtr.Zero); break;
                case "cal2": OnCommand(ID_CAL2, 0, IntPtr.Zero); break;
                case "lutdbg": OnCommand(ID_LUTDBG, 0, IntPtr.Zero); break;
                case "folder": OnCommand(ID_FOLDER, 0, IntPtr.Zero); break;
                case "options":
                    {
                        var items = new List<string>(); foreach (var o in opts) items.Add(o.Text); items.Add("Debug bars");
                        IntPtr menu = Win.CreatePopupMenu();
                        for (int i = 0; i < opts.Count; i++) Win.AppendMenuW(menu, (uint)(opts[i].Get() ? 8 : 0), (UIntPtr)(i + 1), opts[i].Text);
                        Win.AppendMenuW(menu, 0x800, UIntPtr.Zero, null);
                        Win.AppendMenuW(menu, (uint)(Engine.DebugOn ? 8 : 0), (UIntPtr)(opts.Count + 1), "Debug bars");
                        Win.AppendMenuW(menu, (uint)(Cfg.Experimental ? 8 : 0), (UIntPtr)(opts.Count + 2), "Experimental features (colour calibration, channel weights)");
                        Win.AppendMenuW(menu, 0x800, UIntPtr.Zero, null);
                        Win.AppendMenuW(menu, (uint)(Cfg.Channel == 0 ? 8 : 0), (UIntPtr)(opts.Count + 3), "Update channel: stable releases");
                        Win.AppendMenuW(menu, (uint)(Cfg.Channel == 1 ? 8 : 0), (UIntPtr)(opts.Count + 4), "Update channel: pre-release (beta)");
                        var kb = Updater.KnownBranches;
                        if (kb == null || kb.Count == 0) { Win.AppendMenuW(menu, 1 /*grayed*/, (UIntPtr)(opts.Count + 7), Updater.BranchLookupFailed != null ? "Update channel: branch builds (lookup failed: " + Updater.BranchLookupFailed + ")" : "Update channel: branch builds (looking up, open this menu again)"); RefreshBranches(); }
                        else for (int bi = 0; bi < kb.Count; bi++) Win.AppendMenuW(menu, (uint)(Cfg.Channel == 2 && Cfg.UpdateBranch == kb[bi] ? 8 : 0), (UIntPtr)(opts.Count + 20 + bi), "Update channel: branch \"" + kb[bi] + "\"");
                        Win.AppendMenuW(menu, (uint)(Cfg.AutoCheckUpdates ? 8 : 0), (UIntPtr)(opts.Count + 5), "Check for updates at start");
                        Win.AppendMenuW(menu, 0, (UIntPtr)(opts.Count + 6), Updater.Available != null ? "Update to " + Updater.Available.Tag + "…" : "Check for updates…");
                        Win.AppendMenuW(menu, 0x800, UIntPtr.Zero, null);
                        Win.AppendMenuW(menu, (uint)(Cfg.AutoSwitch ? 8 : 0), (UIntPtr)(opts.Count + 40), "Switch settings per game (rules below)");
                        if (GameWatch.LastExe.Length > 0 && GameWatch.Find(Cfg, GameWatch.LastExe) == null) Win.AppendMenuW(menu, 0, (UIntPtr)(opts.Count + 41), "Add the last program in front: " + GameWatch.LastExe);
                        for (int gi = 0; gi < Cfg.Games.Count && gi < 20; gi++)
                        {
                            var gr = Cfg.Games[gi];
                            Win.AppendMenuW(menu, 0, (UIntPtr)(opts.Count + 100 + gi), "Rule: " + gr.Exe + "  ->  " + GameWatch.ActionNames[Math.Min(gr.Action, 4)] + "   (click to change, after the last one it is removed)");
                            if (!string.IsNullOrEmpty(gr.Path)) Win.AppendMenuW(menu, 0, (UIntPtr)(opts.Count + 140 + gi), (ReShadeHelper.IsInstalled(gr.Path) ? "Remove the ReShade files of " : "Install the shader + preset into ReShade of ") + gr.Exe);
                        }
                        Win.AppendMenuW(menu, 0x800, UIntPtr.Zero, null);
                        Win.AppendMenuW(menu, 0, (UIntPtr)(opts.Count + 42), "Copy diagnostics to the clipboard");
                        var hh = hits.Find(t => t.Id == id); var pt = new POINT { X = (int)(hh.X * Sc), Y = (int)(hh.Y * Sc) }; ClientToScreen(h, ref pt);
                        Win.SetForegroundWindow(h);
                        int cmd = Win.TrackPopupMenu(menu, 0x100 | 0x20 /*bottom align*/, pt.X, pt.Y, 0, h, IntPtr.Zero); Win.DestroyMenu(menu);
                        if (cmd >= 1 && cmd <= opts.Count) { var o = opts[cmd - 1]; o.Set(!o.Get()); dirty = true; if (o.Restart) RestartIfRunning(); }
                        else if (cmd == opts.Count + 1) ToggleDebug();
                        else if (cmd == opts.Count + 2) { Cfg.Experimental = !Cfg.Experimental; dirty = true; CalibWindow.ExperimentalChanged(); Gui.ChannelWeightsChanged(); }
                        else if (cmd == opts.Count + 3 || cmd == opts.Count + 4) { Cfg.UpdateChannel = cmd - opts.Count - 3; Updater.Available = null; dirty = true; UpdateFlow(false); }
                        else if (cmd >= opts.Count + 20 && Updater.KnownBranches != null && cmd - opts.Count - 20 < Updater.KnownBranches.Count) { Cfg.UpdateChannel = 2; Cfg.UpdateBranch = Updater.KnownBranches[cmd - opts.Count - 20]; dirty = true; Updater.Available = null; UpdateFlow(true); }
                        else if (cmd == opts.Count + 40) { Cfg.AutoSwitch = !Cfg.AutoSwitch; dirty = true; }
                        else if (cmd == opts.Count + 41) { GameWatch.Add(Cfg); dirty = true; }
                        else if (cmd == opts.Count + 42) { bool ok = Diagnostics.ToClipboard(h, Diagnostics.Collect(Cfg)); Win.MessageBoxW(h, ok ? "Diagnostics copied. Paste them into your bug report. They contain your settings and the last log lines, nothing is sent anywhere." : "Could not copy to the clipboard.", "abl-not", ok ? 0x40u : 0x10u); }
                        else if (cmd >= opts.Count + 100 && cmd < opts.Count + 140 && cmd - opts.Count - 100 < Cfg.Games.Count) { GameWatch.Cycle(Cfg, Cfg.Games[cmd - opts.Count - 100]); dirty = true; }
                        else if (cmd >= opts.Count + 140 && cmd < opts.Count + 180 && cmd - opts.Count - 140 < Cfg.Games.Count)
                        {
                            var gr2 = Cfg.Games[cmd - opts.Count - 140];
                            try
                            {
                                if (ReShadeHelper.IsInstalled(gr2.Path)) { ReShadeHelper.Uninstall(gr2.Path); Win.MessageBoxW(h, "Removed the abl-not files from the ReShade folder of " + gr2.Exe + ".", "abl-not", 0x40); }
                                else Win.MessageBoxW(h, ReShadeHelper.Install(Cfg, gr2.Path), "abl-not", 0x40);
                            }
                            catch (Exception ex) { Win.MessageBoxW(h, "Could not do it: " + ex.Message + (ex is UnauthorizedAccessException ? "\n\nThe game folder is protected (for example Program Files). Run abl-not as administrator once, or copy the files by hand." : ""), "abl-not", 0x10); }
                        }
                        else if (cmd == opts.Count + 5) { Cfg.AutoCheckUpdates = !Cfg.AutoCheckUpdates; dirty = true; }
                        else if (cmd == opts.Count + 6) UpdateFlow(true);
                        break;
                    }
            }
            InvalidateRect(h, IntPtr.Zero, false);
        }
    
        static bool branchBusy;
        public static void RefreshBranches()
        {
            if (branchBusy) return; branchBusy = true;
            new System.Threading.Thread(() =>
            {
                try { Updater.KnownBranches = Updater.Branches(); Updater.BranchLookupFailed = null; }
                catch (Exception e) { Updater.BranchLookupFailed = e.Message.Length > 60 ? e.Message.Substring(0, 60) : e.Message; Log.Write("Branch lookup failed: " + e.Message); }
                finally { branchBusy = false; }
            }) { IsBackground = true }.Start();
        }

        public static void Repaint() { try { if (hMain != IntPtr.Zero) InvalidateRect(hMain, IntPtr.Zero, false); } catch { } }
        public static void ExitApp() { Win.PostMessageW(hMain, WM_COMMAND, (IntPtr)M_EXIT, IntPtr.Zero); }

        // silent = only check (startup); otherwise ask and install. Runs on a worker thread so the window stays responsive.
        public static void UpdateFlow(bool interactive)
        {
            if (Updater.Busy) return;
            Updater.Busy = true;
            new System.Threading.Thread(() =>
            {
                try
                {
                    Updater.Status = "Checking for updates…"; Repaint();
                    var r = Updater.Check(Cfg.Channel, Cfg.UpdateBranch, out string err); Updater.Status = ""; Repaint();
                    if (err != null) { if (interactive) Win.MessageBoxW(hMain, "Could not check for updates:\n" + err, "abl-not", 0x10); return; }
                    if (r == null) { if (interactive) Win.MessageBoxW(hMain, "You are up to date (v" + Updater.Display + ", " + (Cfg.Channel == 0 ? "stable" : Cfg.Channel == 1 ? "pre-release" : "branch " + Cfg.UpdateBranch) + " channel)." + (Cfg.Channel == 2 ? "" : "\n\nThis channel follows tagged releases only. For the newest code of a branch (for example prerelease) use Options > Update channel: branch build."), "abl-not", 0x40); return; }
                    if (!interactive) return;   // startup check: the footer shows 'Update available'
                    string notes = (r.Notes ?? "").Trim(); if (notes.Length > 600) notes = notes.Substring(0, 600) + "…";
                    int yes = Win.MessageBoxW(hMain, "Version " + r.Version + (r.Pre && Cfg.Channel != 2 ? " (pre-release)" : "") + " is available (you have " + Updater.Current + ").\n\n" + notes + "\n\nInstall it now? Your settings, photos and presets are kept.", "abl-not update", 0x24);
                    if (yes != 6) return;
                    try { Updater.Install(r); }
                    catch (Exception e) { Updater.Status = ""; Repaint(); Log.Write("Update failed: " + e); Win.MessageBoxW(hMain, "The update failed, nothing was changed:\n" + e.Message + (Paths.Base.Contains("Program Files") ? "\n\nThe app is in a protected folder: move it somewhere you can write (e.g. Documents) or run it as administrator." : ""), "abl-not", 0x10); return; }
                    Updater.Available = null; Updater.Status = ""; Repaint();
                    if (Win.MessageBoxW(hMain, "Updated to " + r.Version + ". Restart abl-not now?", "abl-not", 0x24) == 6) Updater.Restart();
                    else Updater.Status = "Restart to finish the update";
                    Repaint();
                }
                finally { Updater.Busy = false; }
            }) { IsBackground = true }.Start();
        }
}
}
