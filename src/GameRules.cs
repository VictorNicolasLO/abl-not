using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AblOverlay
{
    // A rule that applies while a program is the foreground window.
    public class GameRule
    {
        public string Exe { get; set; } = "";      // file name, e.g. eldenring.exe
        public string Path { get; set; } = "";     // full path (for the ReShade helper)
        public int Action { get; set; } = 0;       // 0 no change, 1 shader overlay, 2 LUT mode, 3 pause abl-not, 4 stabilise (flat profile: ABL never engages)
    }

    static class GameWatch
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder sb, ref uint size);

        public static readonly string[] ActionNames = { "no change", "shader overlay", "LUT mode", "pause abl-not", "stabilise (no ABL)" };
        public static string LastExe = "", LastPath = "";      // last real program that was in the foreground (not abl-not, not the shell)
        public static string ActiveRule = "";                  // shown in the status when a rule is applied

        static string pendingKey = "", appliedKey = ""; static int stable; static long lastApply = -1000000;
        static bool paused, usingEff;

        public static string Foreground(out string fullPath)
        {
            fullPath = "";
            try
            {
                IntPtr h = GetForegroundWindow(); if (h == IntPtr.Zero) return "";
                GetWindowThreadProcessId(h, out uint pid); if (pid == 0 || pid == (uint)Environment.ProcessId) return "";
                IntPtr ph = OpenProcess(0x1000, false, pid); if (ph == IntPtr.Zero) return "";
                try
                {
                    var sb = new StringBuilder(1024); uint n = 1024;
                    if (!QueryFullProcessImageNameW(ph, 0, sb, ref n)) return "";
                    fullPath = sb.ToString(); return System.IO.Path.GetFileName(fullPath);
                }
                finally { CloseHandle(ph); }
            }
            catch { return ""; }
        }

        static bool IsShell(string exe) { return exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("searchhost.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("shellexperiencehost.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("startmenuexperiencehost.exe", StringComparison.OrdinalIgnoreCase); }

        public static GameRule Find(Config c, string exe)
        {
            if (c.Games == null) return null;
            foreach (var r in c.Games) if (string.Equals(r.Exe, exe, StringComparison.OrdinalIgnoreCase)) return r;
            return null;
        }

        // Called about once a second from the UI timer
        public static void Tick(Config cfg, long nowMs)
        {
            string exe = Foreground(out string path);
            if (exe.Length == 0 || IsShell(exe)) return;           // desktop / our own window: keep whatever is applied
            LastExe = exe; LastPath = path;
            if (!cfg.AutoSwitch) { if (appliedKey != "") Revert(cfg); return; }
            var rule = Find(cfg, exe);
            string key = rule != null && rule.Action != 0 ? rule.Exe.ToLowerInvariant() + ":" + rule.Action : "";
            if (key == appliedKey) { pendingKey = key; stable = 0; return; }
            if (key != pendingKey) { pendingKey = key; stable = 0; return; }
            if (++stable < 3 || nowMs - lastApply < 10000) return;   // 3 s stable, at most one switch every 10 s
            lastApply = nowMs; appliedKey = key;
            if (rule == null || rule.Action == 0) Revert(cfg); else Apply(cfg, rule);
        }

        static Config Clone(Config c)
        {
            var x = JsonSerializer.Deserialize<Config>(JsonSerializer.Serialize(c)); x.Path = c.Path; return x;
        }

        static void Apply(Config cfg, GameRule r)
        {
            ActiveRule = r.Exe + " -> " + ActionNames[Math.Min(r.Action, 4)];
            Log.Write("Game rule: " + ActiveRule);
            if (r.Action == 3) { if (Engine.Running) { Engine.Enabled = false; paused = true; } return; }
            if (paused) { Engine.Enabled = true; paused = false; }
            if (!Engine.Running) return;                            // respect a stopped engine
            var eff = Clone(cfg);
            if (r.Action == 1) eff.Mode = 0; else if (r.Action == 2) eff.Mode = 1;
            else if (r.Action == 4)
            {
                double p100 = Profile.Value(cfg, 100);
                foreach (double w in Profile.Current(cfg)) eff.Params[Profile.Uniform(w)] = p100;
            }
            Engine.Stop(); Engine.Start(eff); usingEff = true;
        }

        static void Revert(Config cfg)
        {
            appliedKey = ""; ActiveRule = "";
            if (paused) { Engine.Enabled = true; paused = false; }
            if (usingEff) { usingEff = false; if (Engine.Running) { Engine.Stop(); Engine.Start(cfg); } }
            Log.Write("Game rule: back to the normal settings.");
        }

        public static void Cycle(Config cfg, GameRule r)
        {
            r.Action++;
            if (r.Action > 4) { cfg.Games.Remove(r); }
            appliedKey = "\u0001"; pendingKey = ""; stable = 0; lastApply = -1000000;   // re-evaluate
        }
        public static void Add(Config cfg)
        {
            if (LastExe.Length == 0 || Find(cfg, LastExe) != null) return;
            if (cfg.Games == null) cfg.Games = new List<GameRule>();
            cfg.Games.Add(new GameRule { Exe = LastExe, Path = LastPath, Action = 2 });
        }
    }

    // Copies shader + preset into the folder of a game that uses ReShade. Only adds files in a folder named abl-not; never touches ReShade or the game.
    static class ReShadeHelper
    {
        public static string Install(Config cfg, string exePath)
        {
            string dir = System.IO.Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) throw new Exception("The game folder was not found.");
            string target = System.IO.Path.Combine(dir, "reshade-shaders", "Shaders", "abl-not");
            var w = Profile.Current(cfg);
            string src = Paths.ShaderPath(cfg.Shader);
            string fx = Profile.Rewrite(File.ReadAllText(src), w, x => Profile.Value(cfg, x)).Replace("\r\n", "\n");
            string fxName = System.IO.Path.GetFileName(src);
            var tm = Regex.Match(fx, @"technique\s+(\w+)");
            if (!tm.Success) throw new Exception("No technique found in the shader.");
            Directory.CreateDirectory(target);
            string fxPath = System.IO.Path.Combine(target, fxName); File.WriteAllText(fxPath, fx);

            var sb = new StringBuilder();
            sb.Append("PreprocessorDefinitions=\nTechniques=").Append(tm.Groups[1].Value).Append('@').Append(fxName).Append("\nTechniqueSorting=").Append(tm.Groups[1].Value).Append('@').Append(fxName).Append("\n\n[").Append(fxName).Append("]\n");
            foreach (Match u in Regex.Matches(fx, @"^uniform\s+(?:float|int|bool)\s+(\w+)", RegexOptions.Multiline))
            {
                string n = u.Groups[1].Value;
                if (cfg.Params.TryGetValue(n, out double v)) sb.Append(n).Append('=').Append(v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
            }
            string presetPath = System.IO.Path.Combine(target, "abl-not-preset.ini"); File.WriteAllText(presetPath, sb.ToString());
            File.WriteAllText(System.IO.Path.Combine(target, "abl-not-installed.txt"), fxPath + "\n" + presetPath + "\n");

            string note = "Installed into:\n" + target + "\n\nIn the game: open ReShade, make sure the shader folder is searched (reshade-shaders\\Shaders\\**), switch HDR support on for the game, then load abl-not-preset.ini (or just enable the technique " + tm.Groups[1].Value + ").";
            string ini = System.IO.Path.Combine(dir, "ReShade.ini");
            if (!File.Exists(ini)) note += "\n\nNo ReShade.ini was found next to the game: ReShade may not be installed for it.";
            return note;
        }

        public static bool IsInstalled(string exePath)
        {
            try { return File.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(exePath), "reshade-shaders", "Shaders", "abl-not", "abl-not-installed.txt")); } catch { return false; }
        }

        public static void Uninstall(string exePath)
        {
            string target = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(exePath), "reshade-shaders", "Shaders", "abl-not");
            string man = System.IO.Path.Combine(target, "abl-not-installed.txt");
            if (!File.Exists(man)) return;
            foreach (var f in File.ReadAllLines(man)) { try { if (f.Length > 0 && f.StartsWith(target, StringComparison.OrdinalIgnoreCase) && File.Exists(f)) File.Delete(f); } catch { } }
            try { File.Delete(man); if (Directory.GetFileSystemEntries(target).Length == 0) Directory.Delete(target); } catch { }
        }
    }

    static class Diagnostics
    {
        [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr h);
        [DllImport("user32.dll")] static extern bool EmptyClipboard();
        [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint fmt, IntPtr h);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint f, UIntPtr n);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);

        public static string Collect(Config c)
        {
            var sb = new StringBuilder();
            sb.AppendLine("abl-not " + Updater.Display + (Updater.CurrentIsPre ? " (pre-release)" : ""));
            sb.AppendLine(Environment.OSVersion + " / .NET " + Environment.Version + " / " + (Environment.Is64BitProcess ? "x64" : "x86"));
            try { foreach (var d in Engine.ListDisplays()) sb.AppendLine("Display: " + d + (d.MaxNits > 0 ? "  peak " + d.MaxNits.ToString("0") + " nits" : "")); } catch (Exception e) { sb.AppendLine("Displays: " + e.Message); }
            sb.AppendLine("Mode " + c.Mode + ", shader " + c.Shader + ", channel " + c.Channel + (c.Channel == 2 ? " " + c.UpdateBranch : ""));
            sb.AppendLine("--- settings ---");
            try { sb.AppendLine(JsonSerializer.Serialize(c, new JsonSerializerOptions { WriteIndented = true })); } catch { }
            sb.AppendLine("--- log ---");
            sb.AppendLine(Log.Text(80));
            string crash = ""; try { string cp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Paths.ConfigPath) ?? Paths.Base, "crash.log"); if (File.Exists(cp)) { var t = File.ReadAllText(cp); crash = t.Substring(Math.Max(0, t.Length - 3000)); } } catch { }
            if (crash.Length > 0) { sb.AppendLine("--- crash.log (tail) ---"); sb.AppendLine(crash); }
            string s = sb.ToString();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrEmpty(home) ? s : s.Replace(home, "~");
        }

        public static bool ToClipboard(IntPtr owner, string s)
        {
            try
            {
                if (!OpenClipboard(owner)) return false;
                try
                {
                    EmptyClipboard();
                    byte[] b = Encoding.Unicode.GetBytes(s + "\0");
                    IntPtr g = GlobalAlloc(0x2 /*GMEM_MOVEABLE*/, (UIntPtr)b.Length); IntPtr p = GlobalLock(g);
                    Marshal.Copy(b, 0, p, b.Length); GlobalUnlock(g);
                    return SetClipboardData(13, g) != IntPtr.Zero;
                }
                finally { CloseClipboard(); }
            }
            catch { return false; }
        }
    }
}
