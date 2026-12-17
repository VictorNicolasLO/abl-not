using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AblOverlay
{
    public class Config
    {
        // --- what to run ---
        public string Shader { get; set; } = "ABL_DTM_Hybrid.fx";   // file name inside the shaders folder (or a full path)
        public string Display { get; set; } = "";                // "" = primary, or e.g. \\.\DISPLAY1
        public int Mode { get; set; } = 1;                       // default LUT. 0 = shader overlay (full quality), 1 = LUT / gamma ramp (fastest, no overlay)
        public string Preset { get; set; } = Presets.DefaultName; // monitor profile name, or "Custom"

        // --- presentation / latency ---
        public bool VSync { get; set; } = true;
        public bool AllowTearing { get; set; } = false;          // only used when VSync is off (G-Sync / VRR)
        public int MaxFrameLatency { get; set; } = 1;
        public int BufferCount { get; set; } = 2;
        public int CaptureTimeoutMs { get; set; } = 8;
        public int MaxFps { get; set; } = 0;                     // 0 = follow the desktop / game
        public bool IdleWhenSdr { get; set; } = true;            // wait while HDR is off for the display
        public bool HighPriority { get; set; } = false;
        public int MeasureEveryNFrames { get; set; } = 1;
        public bool ExcludeFromCapture { get; set; } = true;
        public bool UseWaitable { get; set; } = false;
        public bool GpuPriority { get; set; } = false;

        // --- ABL profile points (experimental): "" = each shader's own built-in profile, otherwise the window sizes (% of the screen) used by the shaders, LUT mode and the measurement ---
        public string ProfileWindows { get; set; } = "";

        // --- measurement test patterns (Calibrate... window, "Start test patterns") ---
        public string PatternWindows { get; set; } = "1,2,5,10,15,25,35,50,75,100";   // window sizes, % of the screen area
        public double PatternLevelNits { get; set; } = 1000;                     // signal level of the white windows
        public double PatternHoldSec { get; set; } = 8;                          // auto mode: time each window stays on
        public double PatternBlackSec { get; set; } = 5;                         // auto mode: black between windows
        public double PatternCaptureAtSec { get; set; } = 5;                     // auto mode: beep (take the photo) this long after the window appears

        // --- verify with the compensation on (Calibrate... > Verify): white windows at several brightness levels ---
        public string VerifyLevels { get; set; } = "60, 120, 200";               // nits of the white windows
        public string ChannelWeights { get; set; } = "0.3333,0.3333,0.3333";   // power weights of R, G, B (sum 1), fitted by Calibrate > Fit channel weights
        public bool UseChannelWeights { get; set; } = false;
        public bool Cal2Quick { get; set; } = false;
        public bool PatternAdaptive { get; set; } = true;   // the PC picks the window sizes while measuring (white runs): few seed windows, then only where the curve bends
        public double AdaptiveTolPct { get; set; } = 2;     // adaptive: split a gap when the measured middle differs from the prediction by more than this (lower = more points)
        public int AdaptiveMethod { get; set; } = 3;         // 0 curve bends, 1 step size, 2 both, 3 error budget
        public double AdaptiveStepPct { get; set; } = 15;    // step size / both: windows whose values differ by more than this are split (up to 100)
        public double AdaptiveBudgetPct { get; set; } = 0.5;   // error budget method: split until the estimated interpolation error of every gap is below this
        public int AdaptiveMaxPoints { get; set; } = 60;
        public int UpdateChannel { get; set; } = -1;          // 0 = stable releases only, 1 = also betas, -1 = not chosen yet (follows the installed version)
        public string UpdateBranch { get; set; } = "";          // used when UpdateChannel = 2: follow the CI build of this branch
        public List<GameRule> Games { get; set; } = new List<GameRule>();   // per-program rules (see GameRules.cs)
        public bool AutoSwitch { get; set; } = true;            // apply the rules while those programs are in the foreground
        public bool AutoCheckUpdates { get; set; } = true;     // look for a new version at start (only checks, never installs by itself)
        [System.Text.Json.Serialization.JsonIgnore] public int Channel { get { return UpdateChannel == 2 && string.IsNullOrEmpty(UpdateBranch) ? 1 : UpdateChannel >= 0 ? UpdateChannel : (Updater.CurrentIsPre ? 1 : 0); } }
        public bool Experimental { get; set; } = false;      // shows the experimental settings (colour test patterns, channel power weights); off = hidden and not applied
        public int PatternColor { get; set; } = 0;   // 0 white, 1 red, 2 green, 3 blue
        public string VerifyWindows { get; set; } = "";                          // "" = automatic subset of the profile windows

        public bool PhoneServer { get; set; } = true;                            // let the phone camera app connect while the patterns are open
        public int PhonePort { get; set; } = 8765;

        // --- app behaviour ---
        public bool StartOverlayOnLaunch { get; set; } = true;
        public bool StartMinimized { get; set; } = false;
        public bool CloseToTray { get; set; } = true;
        public int HotkeyToggle { get; set; } = 0x79;            // Ctrl+Alt+F10 : overlay on/off
        public int HotkeyPanic { get; set; } = 0x7B;             // Ctrl+Alt+F12 : restore the display and pause (works in every mode)
        public int HotkeyDebug { get; set; } = 0x7A;             // Ctrl+Alt+F11 : debug display on/off

        // --- shader parameters changed by the user (anything missing uses the shader default) ---
        public Dictionary<string, double> Params { get; set; } = new Dictionary<string, double> { ["ColorMode"] = 1, ["Debug"] = 0 };

        [System.Text.Json.Serialization.JsonIgnore] public string Path;

        static readonly JsonSerializerOptions Jo = new JsonSerializerOptions { WriteIndented = true };

        public static Config Load()
        {
            string p = Paths.ConfigPath;
            Config c = null;
            try { if (File.Exists(p) && new FileInfo(p).Length > 2) c = JsonSerializer.Deserialize<Config>(File.ReadAllText(p)); } catch (Exception e) { Log.Write("Config unreadable, using defaults: " + e.Message); }
            if (c == null) { c = new Config(); c.Path = p; c.Apply(Presets.Find(c.Preset) ?? Presets.All[0]); c.Save(); return c; }
            c.Path = p;
            if (c.Params == null) c.Params = new Dictionary<string, double>();
            if (c.Games == null) c.Games = new List<GameRule>();
            return c;
        }

        public void Save()
        {
            try { File.WriteAllText(Path ?? Paths.ConfigPath, JsonSerializer.Serialize(this, Jo)); }
            catch (Exception e) { Log.Write("Could not save settings: " + e.Message); }
        }

        // writes a preset's peaks into Params
        public void Apply(Preset p)
        {
            foreach (var kv in p.Values) Params[kv.Key] = kv.Value;
            if (Profile.Active(this) != null) Profile.Fill(this, p.Values);   // custom points the preset does not have: taken from its curve
        }
    }

    // A monitor profile = the panel's peak brightness per white-window size (ABL behaviour).
    public class Preset
    {
        public string Name = "", Monitor = "", Notes = "";
        public bool Builtin;
        public Dictionary<string, double> Values = new Dictionary<string, double>();   // shader uniform name -> value
        public static readonly int[] Windows = { 1, 2, 5, 10, 25, 50, 75, 100 };
        public static string UniformFor(double windowPercent) { return Profile.Uniform(windowPercent); }

        public static Preset FromPeaks(string name, string monitor, string notes, double displayPeak, params double[] peaks)
        {
            var p = new Preset { Name = name, Monitor = monitor, Notes = notes };
            for (int i = 0; i < Windows.Length && i < peaks.Length; i++) p.Values[UniformFor(Windows[i])] = peaks[i];
            if (displayPeak > 0) p.Values["DisplayPeak"] = displayPeak;
            return p;
        }
    }

    public static class Presets
    {
        public const string CustomName = "Custom";
        public const string DefaultName = "Alienware AW3225QF - HDR Peak 1000";
        public static List<Preset> All = new List<Preset>();

        static Presets() { Reload(); }

        // Built-in profiles + any *.json in the "presets" folder (share yours!).
        public static void Reload()
        {
            All = new List<Preset>();
            var a = Preset.FromPeaks(DefaultName, "Alienware AW3225QF (32\" 4K QD-OLED)",
                "Measured by the author: 2% 976, 10% 448, 25% 355, 50% 300, 100% 249 nits. 1% / 5% / 75% from a published Peak 1000 table.",
                1000, 1014, 976, 748, 448, 355, 300, 271, 249);
            a.Builtin = true; All.Add(a);
            var b = Preset.FromPeaks("Alienware AW3225QF - HDR Peak 1000 (alt. table)", "Alienware AW3225QF",
                "Published table: 1% 1014, 5% 748, 10% 459, 25% 362, 50% 300, 75% 271, 100% 250 nits; 2% from the same panel.",
                1000, 1014, 976, 748, 459, 362, 300, 271, 250);
            b.Builtin = true; All.Add(b);
            try
            {
                string dir = Paths.PresetDir;
                if (Directory.Exists(dir))
                    foreach (var f in Directory.GetFiles(dir, "*.json"))
                    {
                        try
                        {
                            using (var doc = JsonDocument.Parse(File.ReadAllText(f)))
                            {
                                var r = doc.RootElement;
                                var p = new Preset { Name = Str(r, "name", System.IO.Path.GetFileNameWithoutExtension(f)), Monitor = Str(r, "monitor", ""), Notes = Str(r, "notes", "") };
                                if (r.TryGetProperty("peaks", out var pk))
                                    foreach (var w in pk.EnumerateObject())
                                        if (double.TryParse(w.Name, NumberStyles.Float, CultureInfo.InvariantCulture, out double pct) && pct > 0 && pct <= 100 && w.Value.TryGetDouble(out double v)) p.Values[Preset.UniformFor(pct)] = v;
                                if (r.TryGetProperty("displayPeak", out var dp) && dp.TryGetDouble(out double dv)) p.Values["DisplayPeak"] = dv;
                                if (p.Values.Count > 0 && Find(p.Name) == null) All.Add(p);
                            }
                        }
                        catch (Exception e) { Log.Write("Preset " + System.IO.Path.GetFileName(f) + " skipped: " + e.Message); }
                    }
            }
            catch { }
        }

        static string Str(JsonElement r, string k, string d) { return r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : d; }
        public static Preset Find(string name) { foreach (var p in All) if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p; return null; }

        // writes the current peaks as a shareable preset file, returns its path
        public static string SaveCustom(Dictionary<string, double> peaks, double displayPeak, double[] windows = null)
        {
            if (windows == null) windows = Profile.Std8;
            Directory.CreateDirectory(Paths.PresetDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string path = System.IO.Path.Combine(Paths.PresetDir, "my_monitor_" + stamp + ".json");
            var sb = new StringBuilder();
            sb.Append("{\n  \"name\": \"My monitor " + stamp + "\",\n  \"monitor\": \"<model name here>\",\n  \"notes\": \"<how you measured it>\",\n");
            sb.Append("  \"displayPeak\": " + displayPeak.ToString("0.#", CultureInfo.InvariantCulture) + ",\n  \"peaks\": {\n");
            for (int i = 0; i < windows.Length; i++)
            {
                double v = peaks.TryGetValue(Preset.UniformFor(windows[i]), out double pv) ? pv : 0;
                sb.Append("    \"" + windows[i].ToString("0.##", CultureInfo.InvariantCulture) + "\": " + v.ToString("0.#", CultureInfo.InvariantCulture) + (i < windows.Length - 1 ? "," : "") + "\n");
            }
            sb.Append("  }\n}\n");
            File.WriteAllText(path, sb.ToString());
            return path;
        }
    }

    public static class Paths
    {
        public static readonly string Base = AppContext.BaseDirectory;
        public static string ShaderDir { get { string d = System.IO.Path.Combine(Base, "shaders"); return Directory.Exists(d) ? d : Base; } }
        public static string PresetDir { get { return System.IO.Path.Combine(Base, "presets"); } }
        static string cfg;
        public static string ConfigPath
        {
            get
            {
                if (cfg != null) return cfg;
                string p = System.IO.Path.Combine(Base, "abl-not.json");
                try { using (File.Open(p, FileMode.OpenOrCreate, FileAccess.ReadWrite)) { } }
                catch
                {
                    string d = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "abl-not");
                    Directory.CreateDirectory(d); p = System.IO.Path.Combine(d, "abl-not.json");
                }
                return cfg = p;
            }
        }
        public static string ShaderPath(string name) { return System.IO.Path.IsPathRooted(name) ? name : System.IO.Path.Combine(ShaderDir, name); }

        static readonly Dictionary<string, string> Friendly = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ABL_DTM_All.fx"] = "All-in-one (pick the curve in parameters)",
            ["ABL_DTM_Classic.fx"] = "Classic: 5-point profile + smoothing 0.25 s / 1.5 s",
            ["ABL_DTM_Hybrid.fx"] = "Hybrid: linear + curve (default)",
            ["ABL_DTM_HybridClassic.fx"] = "Hybrid Classic: linear + curve, 5-point profile + smoothing",
            ["ABL_DTM.fx"] = "ColorControl curve (default)",
            ["ABL_DTM_Histogram.fx"] = "Histogram DTM (LG-like contrast)",
            ["ABL_DTM_SoftClip.fx"] = "Soft clip",
            ["ABL_DTM_EETF.fx"] = "BT.2390 EETF",
            ["ABL_DTM_Adaptive.fx"] = "Adaptive gain",
            ["ABL_DTM_PQExposure.fx"] = "PQ exposure",
            ["ABL_DTM_LogPower.fx"] = "Log power",
            ["ABL_DTM_Filmic.fx"] = "Filmic (Hable)",
        };
        public static string FriendlyName(string file) { string f = System.IO.Path.GetFileName(file); return Friendly.TryGetValue(f, out var n) ? n : f; }
        public static List<string> ListShaders()
        {
            var l = new List<string>();
            try { foreach (var f in Directory.GetFiles(ShaderDir, "ABL_DTM*.fx")) l.Add(System.IO.Path.GetFileName(f)); } catch { }
            l.Sort(StringComparer.OrdinalIgnoreCase);
            int i = l.IndexOf("ABL_DTM_Hybrid.fx"); if (i > 0) { l.RemoveAt(i); l.Insert(0, "ABL_DTM_Hybrid.fx"); }
            return l;
        }
    }

    public static class Log
    {
        static readonly object lk = new object();
        static readonly List<string> lines = new List<string>();
        public static int Version;
        public static void Write(string s)
        {
            lock (lk)
            {
                foreach (var l in s.Replace("\r", "").Split('\n')) lines.Add(DateTime.Now.ToString("HH:mm:ss ") + l);
                while (lines.Count > 200) lines.RemoveAt(0);
                Version++;
            }
            try { Console.WriteLine(s); } catch { }
        }
        public static string Text(int last)
        {
            lock (lk)
            {
                int from = Math.Max(0, lines.Count - last);
                return string.Join("\r\n", lines.GetRange(from, lines.Count - from));
            }
        }
    }
}
