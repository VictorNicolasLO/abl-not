using System;
using System.Runtime.InteropServices;

namespace AblOverlay
{
    [StructLayout(LayoutKind.Sequential)]
    struct RAMP
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Red;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Green;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Blue;
    }

    // Classic Windows gamma ramp (SetDeviceGammaRamp) on one display.
    sealed class GammaRamp : IDisposable
    {
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDC(string driver, string device, string port, IntPtr devMode);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hDC);
        [DllImport("gdi32.dll")] static extern bool SetDeviceGammaRamp(IntPtr hDC, ref RAMP ramp);
        [DllImport("gdi32.dll")] static extern bool GetDeviceGammaRamp(IntPtr hDC, ref RAMP ramp);

        readonly IntPtr dc; readonly bool screenDc; readonly string display; bool marked;

        public GammaRamp(string display)
        {
            this.display = display ?? "";
            if (string.IsNullOrEmpty(display)) { dc = GetDC(IntPtr.Zero); screenDc = true; }
            else dc = CreateDC("DISPLAY", display, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) throw new Exception("Could not get a device context for the display.");
        }

        static RAMP Empty() { return new RAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] }; }

        public bool Apply(ushort[] v)
        {
            if (!marked) { RampGuard.MarkDirty(display); marked = true; }   // before the first change, so a crash cannot leave it altered unnoticed
            var r = new RAMP { Red = v, Green = v, Blue = v };
            return SetDeviceGammaRamp(dc, ref r);
        }
        public bool Matches(ushort[] v)
        {
            var back = Empty();
            if (!GetDeviceGammaRamp(dc, ref back)) return false;
            int m = 0; for (int i = 0; i < 256; i++) m = Math.Max(m, Math.Abs(back.Green[i] - v[i]));
            return m < 300;
        }
        // always a plain identity ramp (a "saved original" could itself be a stuck ramp from a killed run)
        public void Restore()
        {
            var id = new ushort[256]; for (int i = 0; i < 256; i++) id[i] = (ushort)(i * 257);
            var rr = new RAMP { Red = id, Green = id, Blue = id };
            if (SetDeviceGammaRamp(dc, ref rr)) { RampGuard.MarkClean(display); marked = false; }
        }
        public void Dispose() { if (dc != IntPtr.Zero) { if (screenDc) ReleaseDC(IntPtr.Zero, dc); else DeleteDC(dc); } }
    }
}
