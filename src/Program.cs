using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace AblOverlay
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // developer helper: --dump <out.hlsl> [--shader X.fx]  -> writes the transpiled HLSL (no GUI)
            string shader = null, dump = null; bool minimized = false; int waitPid = 0;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--shader" && i + 1 < args.Length) shader = args[i + 1];
                else if (args[i] == "--dump" && i + 1 < args.Length) dump = args[i + 1];
                else if (args[i] == "--minimized") minimized = true;
                else if (args[i] == "--after-update" && i + 1 < args.Length) int.TryParse(args[i + 1], out waitPid);
            }
            if (Array.IndexOf(args, "--selftest") >= 0) return SelfTest.Run();
            if (dump != null)
            {
                var du = new List<Uni>(); var dt = new List<Tex>(); var dp = new List<PassInfo>();
                string fp = Paths.ShaderPath(shader ?? "ABL_DTM_All.fx");
                File.WriteAllText(dump, Fx.Transpile(File.ReadAllText(fp), du, dt, dp));
                Console.WriteLine(du.Count + " uniforms, " + dt.Count + " textures, " + dp.Count + " passes");
                foreach (var u in du) Console.WriteLine("  uniform " + u.Name + " [" + u.Category + "] '" + u.Label + "' " + u.Type + (u.Items != null ? " items=" + u.Items.Length : "") + (u.HasRange ? " " + u.Min + ".." + u.Max : "") + " def=" + u.Def);
                return 0;
            }

            AppDomain.CurrentDomain.UnhandledException += (s, ev) =>
            {   // leave a trace when a background thread dies (a stack overflow cannot be caught, but anything else can)
                try { File.AppendAllText(Path.Combine(Path.GetDirectoryName(Paths.ConfigPath) ?? Paths.Base, "crash.log"), DateTime.Now.ToString("s") + "\n" + ev.ExceptionObject + "\n\n"); } catch { }
                try { RampGuard.Recover(); } catch { }
            };
            if (waitPid > 0) { try { System.Diagnostics.Process.GetProcessById(waitPid).WaitForExit(15000); } catch { } }   // restart after an update: let the old instance finish
            Native.SetProcessDpiAwarenessContext(new IntPtr(-4));
            bool created;
            using (var mtx = new Mutex(true, "ablnot_SingleInstance_7c1f", out created))
            {
                if (!created) { Gui.ActivateExisting(); return 0; }
                Updater.CleanOld();
                try { RampGuard.Recover(); } catch { }
                var cfg = Config.Load();
                if (shader != null) cfg.Shader = shader;
                try { return Gui.Run(cfg, minimized); }
                catch (Exception e)
                {
                    Win.MessageBoxW(IntPtr.Zero, "abl-not crashed:\n\n" + e, "abl-not", 0x10);
                    return 1;
                }
            }
        }
    }
}
