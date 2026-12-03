using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AblOverlay
{
    // Dark look for the secondary windows (Calibrate, Profile points, Parameters, LUT live view): dark background and fields,
    // amber primary buttons, rounded outline buttons. Applied after a window builds its native controls.
    static unsafe class Skin
    {
        [StructLayout(LayoutKind.Sequential)] struct DRAWITEM { public uint CtlType, CtlId, ItemId, ItemAction, ItemState; public IntPtr Hwnd, Hdc; public RECT Rc; public IntPtr Data; }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWL(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWL(IntPtr h, int i, IntPtr v);
        [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr h, IntPtr rc, bool erase);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawTextW(IntPtr dc, string s, int n, ref RECT r, uint f);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string list);
        [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(uint c);
        [DllImport("gdi32.dll")] static extern IntPtr CreatePen(int style, int w, uint c);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern bool RoundRect(IntPtr dc, int l, int t, int r, int b, int w, int h);
        [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int m);
        [DllImport("gdi32.dll")] static extern uint SetTextColor(IntPtr dc, uint c);
        [DllImport("gdi32.dll")] static extern uint SetBkColor(IntPtr dc, uint c);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int sz);

        static uint Rgb(int r, int g, int b) { return (uint)(r | g << 8 | b << 16); }
        public static readonly IntPtr Bg = CreateSolidBrush(Rgb(11, 14, 20));             // window ground  #0B0E14
        static readonly IntPtr brField = CreateSolidBrush(Rgb(22, 27, 37));               // fields         #161B25
        static EnumProc cb = Child;

        static bool IsPrimaryText(string t)
        {
            return t.StartsWith("Start") || t.StartsWith("Apply") || t.StartsWith("Use as new") || t.StartsWith("Analyze") || t.StartsWith("OK");
        }

        public static void Apply(IntPtr hwnd)
        {
            try { int dark = 1; DwmSetWindowAttribute(hwnd, 20, ref dark, 4); } catch { }
            try { SetWindowTheme(hwnd, "DarkMode_Explorer", null); } catch { }
            EnumChildWindows(hwnd, cb, IntPtr.Zero);
            InvalidateRect(hwnd, IntPtr.Zero, true);
        }

        static bool Child(IntPtr h, IntPtr l)
        {
            var sb = new StringBuilder(64); GetClassNameW(h, sb, 64); string cls = sb.ToString().ToUpperInvariant();
            try { SetWindowTheme(h, "DarkMode_Explorer", null); } catch { }
            if (cls == "BUTTON")
            {
                long st = (long)GetWL(h, -16); int kind = (int)(st & 0xF);
                if (kind == 0 || kind == 1) SetWL(h, -16, (IntPtr)((st & ~0xFL) | 0xB));   // push button -> owner draw
            }
            return true;
        }

        // returns true when the message was handled (result in r)
        public static bool Handle(uint m, IntPtr w, IntPtr l, out IntPtr r)
        {
            r = IntPtr.Zero;
            switch (m)
            {
                case 0x138:   // WM_CTLCOLORSTATIC
                    SetTextColor(w, Rgb(203, 211, 225)); SetBkColor(w, Rgb(11, 14, 20)); SetBkMode(w, 2); r = Bg; return true;
                case 0x133: case 0x134:   // WM_CTLCOLOREDIT / LISTBOX
                    SetTextColor(w, Rgb(234, 239, 247)); SetBkColor(w, Rgb(22, 27, 37)); r = brField; return true;
                case 0x2B:    // WM_DRAWITEM (owner-draw push buttons)
                    {
                        var d = (DRAWITEM*)l; if (d->CtlType != 4) return false;
                        var sb = new StringBuilder(128); GetWindowTextW(d->Hwnd, sb, 128); string t = sb.ToString();
                        bool dis = (d->ItemState & 4) != 0, sel = (d->ItemState & 1) != 0, foc = (d->ItemState & 0x10) != 0;
                        bool prim = (((long)GetWL(d->Hwnd, -16)) & 0xF) == 1 || IsPrimaryText(t);
                        uint fill = dis ? Rgb(30, 36, 48) : prim ? (sel ? Rgb(230, 162, 63) : Rgb(255, 181, 71)) : (sel ? Rgb(44, 52, 68) : Rgb(30, 36, 48));
                        uint edge = prim ? fill : foc ? Rgb(255, 181, 71) : Rgb(58, 67, 87);
                        uint ink = dis ? Rgb(110, 120, 138) : prim ? Rgb(26, 18, 3) : Rgb(234, 239, 247);
                        // background first (the window ground), then the rounded button
                        IntPtr bgb = Bg; var rc = d->Rc; FillBg(d->Hdc, ref rc, bgb);
                        IntPtr br = CreateSolidBrush(fill), pen = CreatePen(0, 1, edge), ob = SelectObject(d->Hdc, br), op = SelectObject(d->Hdc, pen);
                        int rad = Math.Max(8, (rc.B - rc.T) / 3);
                        RoundRect(d->Hdc, rc.L, rc.T, rc.R, rc.B, rad, rad);
                        SelectObject(d->Hdc, ob); SelectObject(d->Hdc, op); DeleteObject(br); DeleteObject(pen);
                        IntPtr of = SelectObject(d->Hdc, Gui.FontBold); SetBkMode(d->Hdc, 1); SetTextColor(d->Hdc, ink);
                        DrawTextW(d->Hdc, t, -1, ref rc, 0x25 /*center, vcenter, single line*/);
                        SelectObject(d->Hdc, of);
                        r = (IntPtr)1; return true;
                    }
            }
            return false;
        }
        [DllImport("user32.dll")] static extern int FillRect(IntPtr dc, ref RECT r, IntPtr b);
        static void FillBg(IntPtr dc, ref RECT r, IntPtr b) { FillRect(dc, ref r, b); }
    }
}
