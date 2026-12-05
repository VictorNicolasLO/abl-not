using System;
using System.Collections.Generic;
using System.IO;

namespace AblOverlay
{
    // Keeps a marker file while the display gamma ramp is altered, so a killed or crashed app can never leave the screen
    // stuck: the next start (or the panic hotkey) restores the identity ramp.
    static class RampGuard
    {
        static readonly object lk = new object();
        static string MarkerPath { get { return Path.Combine(Path.GetDirectoryName(Paths.ConfigPath) ?? Paths.Base, "ramp-dirty.txt"); } }

        static void Write(List<string> l)
        {
            try
            {
                if (l.Count == 0) { if (File.Exists(MarkerPath)) File.Delete(MarkerPath); }
                else File.WriteAllLines(MarkerPath, l.ToArray());
            }
            catch (Exception e) { Log.Write("Ramp marker: " + e.Message); }
        }
        static string Key(string display) { return string.IsNullOrEmpty(display) ? "-" : display; }

        public static void MarkDirty(string display)
        {
            lock (lk)
            {
                string k = Key(display);
                var all = new List<string>(); try { if (File.Exists(MarkerPath)) all.AddRange(File.ReadAllLines(MarkerPath)); } catch { }
                if (!all.Contains(k)) { all.Add(k); try { File.WriteAllLines(MarkerPath, all.ToArray()); } catch (Exception e) { Log.Write("Ramp marker: " + e.Message); } }
            }
        }
        public static void MarkClean(string display)
        {
            lock (lk)
            {
                var all = new List<string>(); try { if (File.Exists(MarkerPath)) all.AddRange(File.ReadAllLines(MarkerPath)); } catch { }
                all.RemoveAll(s => s == Key(display) || s.Length == 0);
                Write(all);
            }
        }

        // Restores every display that is still marked (previous run died with the ramp applied). Returns how many were restored.
        public static int Recover()
        {
            var all = new List<string>(); lock (lk) { try { if (File.Exists(MarkerPath)) all.AddRange(File.ReadAllLines(MarkerPath)); } catch { } }
            int n = 0;
            foreach (var s in all)
            {
                if (s.Length == 0) continue;
                try { using (var r = new GammaRamp(s == "-" ? "" : s)) { r.Restore(); n++; } }
                catch (Exception e) { Log.Write("Could not restore the display ramp of " + s + ": " + e.Message); }
            }
            if (n > 0) Log.Write("Restored the display gamma ramp after an unclean exit (" + n + " display" + (n > 1 ? "s" : "") + ").");
            lock (lk) { try { if (File.Exists(MarkerPath)) File.Delete(MarkerPath); } catch { } }
            return n;
        }

        // Panic: put the display back, regardless of the marker (also covers a ramp set by something else we know about)
        public static void RestoreNow(string display)
        {
            try { using (var r = new GammaRamp(display)) r.Restore(); } catch (Exception e) { Log.Write("Restore failed: " + e.Message); }
            MarkClean(display);
        }
    }
}
