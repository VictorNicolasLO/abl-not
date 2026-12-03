using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace AblOverlay
{
    [StructLayout(LayoutKind.Sequential)] struct TD { public uint W, H, Mip, Arr, Fmt, SC, SQ, Usage, Bind, Cpu, Misc; }
    [StructLayout(LayoutKind.Sequential)] struct BD { public uint ByteWidth, Usage, Bind, Cpu, Misc, Stride; }
    [StructLayout(LayoutKind.Sequential)] struct SD { public uint Filter, U, V, W; public float Bias; public uint Aniso, Comp; public float B0, B1, B2, B3, MinLod, MaxLod; }
    [StructLayout(LayoutKind.Sequential)] struct VP { public float X, Y, W, H, Min, Max; }
    [StructLayout(LayoutKind.Sequential)] struct SCD1 { public uint W, H, Fmt, Stereo, SC, SQ, Usage, Buffers, Scaling, Effect, Alpha, Flags; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    unsafe struct OUTDESC1
    {
        public fixed char Name[32]; public RECT Rc; public int Attached, Rot; public IntPtr Mon; public uint Bits, ColorSpace;
        public fixed float Prim[8]; public float MinL, MaxL, MaxFull;
    }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr Hwnd; public uint Msg; public IntPtr W, L; public uint Time; public int X, Y; }
    delegate IntPtr WndProcD(IntPtr h, uint m, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASS { public uint Style; public WndProcD Proc; public int Extra, WExtra; public IntPtr Inst, Icon, Cursor, Brush; public string Menu, Class; }

    static unsafe class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern ushort RegisterClassW(ref WNDCLASS c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
        [DllImport("user32.dll")] public static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool PeekMessageW(out MSG m, IntPtr h, uint a, uint b, uint remove);
        [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll")] public static extern IntPtr DispatchMessageW(ref MSG m);
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte a, uint flags);
        [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKeyW(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int h2, uint f);
        [DllImport("kernel32.dll")] public static extern IntPtr GetModuleHandleW(string n);
        [DllImport("kernel32.dll")] public static extern uint WaitForSingleObjectEx(IntPtr h, uint ms, bool alertable);
        [DllImport("kernel32.dll")] public static extern bool SetPriorityClass(IntPtr h, uint c);
        [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
        [DllImport("dxgi.dll")] public static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr f);
        [DllImport("dxgi.dll")] public static extern int CreateDXGIFactory2(uint flags, ref Guid riid, out IntPtr f);
        [DllImport("d3d11.dll")] public static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr sw, uint flags, IntPtr fl, uint n, uint sdk, out IntPtr dev, out int level, out IntPtr ctx);
        [DllImport("d3dcompiler_47.dll")] public static extern int D3DCompile(byte* src, UIntPtr len, string name, IntPtr defs, IntPtr inc, string entry, string target, uint f1, uint f2, out IntPtr code, out IntPtr err);
        [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
    }

    static unsafe class Com
    {
        public static IntPtr S(IntPtr o, int i) { return ((IntPtr*)(*(IntPtr*)o))[i]; }
        public static void Rel(IntPtr o) { if (o != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)S(o, 2))(o); }
        public static int QI(IntPtr o, Guid iid, out IntPtr r)
        {
            IntPtr t; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)S(o, 0))(o, &iid, &t);
            r = hr >= 0 ? t : IntPtr.Zero; return hr;
        }
        public static void Ck(int hr, string what) { if (hr < 0) throw new Exception(what + " failed: 0x" + hr.ToString("X8")); }
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SCROLLINFO { public uint Size, Mask; public int Min, Max; public uint Page; public int Pos, TrackPos; }
    [StructLayout(LayoutKind.Sequential)] struct INITCC { public uint Size, ICC; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    unsafe struct NOTIFYICONDATA
    {
        public uint Size; public IntPtr Wnd; public uint Id, Flags, CallbackMsg; public IntPtr Icon;
        public fixed char Tip[128]; public uint State, StateMask; public fixed char Info[256]; public uint Timeout;
        public fixed char InfoTitle[64]; public uint InfoFlags; public Guid Item; public IntPtr BalloonIcon;
    }

    static unsafe class Win
    {
        [DllImport("user32.dll")] public static extern int GetMessageW(out MSG m, IntPtr h, uint a, uint b);
        [DllImport("user32.dll")] public static extern void PostQuitMessage(int code);
        [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageW(IntPtr h, uint m, IntPtr w, string l);
        [DllImport("user32.dll")] public static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
        [DllImport("user32.dll")] public static extern bool KillTimer(IntPtr h, IntPtr id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetWindowTextW(IntPtr h, string t);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, char* buf, int max);
        [DllImport("user32.dll")] public static extern bool EnableWindow(IntPtr h, bool e);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr LoadCursorW(IntPtr inst, IntPtr id);
        [DllImport("user32.dll")] public static extern bool AdjustWindowRectEx(ref RECT r, uint style, bool menu, uint ex);
        [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool AppendMenuW(IntPtr m, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")] public static extern int TrackPopupMenu(IntPtr m, uint flags, int x, int y, int r, IntPtr h, IntPtr rc);
        [DllImport("user32.dll")] public static extern bool DestroyMenu(IntPtr m);
        [DllImport("user32.dll")] public static extern IntPtr CreateIconFromResourceEx(byte* bits, uint size, bool icon, uint ver, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr i);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessageW(string s);
        [DllImport("user32.dll")] public static extern int ScrollWindowEx(IntPtr h, int dx, int dy, IntPtr r1, IntPtr r2, IntPtr rgn, IntPtr upd, uint flags);
        [DllImport("user32.dll")] public static extern int SetScrollInfo(IntPtr h, int bar, ref SCROLLINFO si, bool redraw);
        [DllImport("user32.dll")] public static extern bool GetScrollInfo(IntPtr h, int bar, ref SCROLLINFO si);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [DllImport("user32.dll")] public static extern bool IsDialogMessageW(IntPtr h, ref MSG m);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool UnregisterClassW(string cls, IntPtr inst);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int h2, uint f);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateFontW(int h, int w, int esc, int ori, int weight, uint it, uint ul, uint so, uint cs, uint op, uint cp, uint q, uint pf, string face);
        [DllImport("gdi32.dll")] public static extern IntPtr GetStockObject(int i);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern bool Shell_NotifyIconW(uint msg, ref NOTIFYICONDATA d);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr ShellExecuteW(IntPtr h, string verb, string file, string args, string dir, int show);
        [DllImport("comctl32.dll")] public static extern bool InitCommonControlsEx(ref INITCC c);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    }
}
