using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AblOverlay
{
    // Result of fitting the per-channel power weights from a white + red + green + blue calibration.
    public class ChannelFit
    {
        public string Error = "";
        public double[] Weights = { 1.0 / 3, 1.0 / 3, 1.0 / 3 };   // wR, wG, wB, sum 1 (white = the reference)
        public double RawSum;                                      // sum of the raw fractions before normalising: ~1 when the model fits
        public List<string> Notes = new List<string>();
    }

    public static partial class Calib
    {
        public static double[] ParseWeights(string s)
        {
            var w = new[] { 1.0 / 3, 1.0 / 3, 1.0 / 3 };
            try
            {
                var p = (s ?? "").Split(',');
                if (p.Length == 3)
                {
                    var v = new double[3]; double sum = 0;
                    for (int i = 0; i < 3; i++) { v[i] = double.Parse(p[i].Trim(), CultureInfo.InvariantCulture); if (!(v[i] >= 0)) return w; sum += v[i]; }
                    if (sum > 0.01) { for (int i = 0; i < 3; i++) w[i] = v[i] / sum; }
                }
            }
            catch { }
            return w;
        }

        public static string FolderColor(string dir)
        {   // "white" for a plain calibration, else the color named in session.json ("" for a verify run)
            try
            {
                string f = Path.Combine(dir, "session.json");
                if (!File.Exists(f)) return "white";
                using (var doc = JsonDocument.Parse(File.ReadAllText(f)))
                {
                    var r = doc.RootElement;
                    if (S(r, "mode") == "verify") return "";
                    string c = S(r, "color"); return c.Length == 0 ? "white" : c;
                }
            }
            catch { return ""; }
        }

        // window size -> signal of one Bayer channel (dark frame and exposure corrected) for every photographed window of a folder
        static Dictionary<double, double> ChannelSignals(string dir, int ch, List<string> notes, string label)
        {
            var metas = new List<Meta>();
            foreach (var jf in Directory.GetFiles(dir, "*.json"))
            {
                if (Path.GetFileName(jf) == "session.json") continue;
                string dng = Path.ChangeExtension(jf, ".dng"); if (!File.Exists(dng)) continue;
                using (var doc = JsonDocument.Parse(File.ReadAllText(jf)))
                {
                    var r = doc.RootElement;
                    metas.Add(new Meta { File = dng, Pct = D(r, "Pct", -1), Level = D(r, "Level", 0), ExposureNs = D(r, "ExposureNs", 0), Iso = D(r, "Iso", 1), Black = S(r, "Kind") == "black", Clipped = S(r, "Clipped") == "true" });
                }
            }
            Meta dark = null; foreach (var m in metas) if (m.Black) dark = m;
            RawImage darkImg = dark != null ? DngReader.Read(dark.File) : null;
            var res = new Dictionary<double, double>();
            foreach (var m in metas)
            {
                if (m.Black || m.Pct <= 0) continue;
                var img = DngReader.Read(m.File);
                int black = img.Black >= 0 ? img.Black : 0, white = img.White > 0 ? img.White : 65535;
                Region reg = FindWindow(img, black);
                double mean = RegionMeanCh(img, reg, black, white, ch, out double sat);
                double dm = 0;
                if (darkImg != null && darkImg.W == img.W && darkImg.H == img.H)
                    dm = RegionMeanCh(darkImg, reg, darkImg.Black >= 0 ? darkImg.Black : black, white, ch, out double _s) * (m.ExposureNs / Math.Max(dark.ExposureNs, 1));
                if (m.Clipped || sat > 0.01) { notes.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1:0.##} %: clipped, skipped", label, m.Pct)); continue; }
                res[Math.Round(m.Pct, 3)] = Math.Max(mean - dm, 1e-6) / (Math.Max(m.ExposureNs, 1) * 1e-9 * Math.Max(m.Iso, 1) / 100.0);
            }
            return res;
        }

        // mean of the photosites of one color (0 R, 1 G, 2 B) inside the region
        public static double RegionMeanCh(RawImage img, Region r, int black, int white, int ch, out double satFrac)
        {
            double sum = 0; long n = 0, sat = 0; int lim = (int)(white * 0.98);
            for (int y = r.Y0; y < r.Y1; y++)
            {
                int row = y * img.W;
                for (int x = r.X0; x < r.X1; x++)
                {
                    if (img.Cfa[((y & 1) << 1) | (x & 1)] != ch) continue;
                    int v = img.Data[row + x]; sum += Math.Max(0, v - black); n++; if (v >= lim) sat++;
                }
            }
            satFrac = n > 0 ? sat / (double)n : 0;
            return n > 0 ? sum / n : 0;
        }

        // The panel limits the scene's power load L = wR*R + wG*G + wB*B. At a limited window a lone red window can therefore be driven
        // 1/wR times as hard as a white one (white = R+G+B with weights summing to 1). Measured by the camera's red photosites:
        // frac_R = signal(white) / signal(red window), the same for green and blue; the fractions are the weights.
        public static ChannelFit FitChannels(string white, string red, string green, string blue)
        {
            var fit = new ChannelFit();
            try
            {
                string[] dirs = { red, green, blue }; string[] names = { "red", "green", "blue" };
                var fr = new double[3]; var have = new bool[3]; int nHave = 0;
                for (int c = 0; c < 3; c++)
                {
                    var sw = ChannelSignals(white, c, fit.Notes, "white");
                    var sc = ChannelSignals(dirs[c], c, fit.Notes, names[c]);
                    double cap = 0; foreach (var kv in sc) cap = Math.Max(cap, kv.Value);   // small windows are not limited: that level is what the colour reaches unlimited
                    var ratios = new List<double>(); var used = new List<string>();
                    foreach (var kv in sc)
                    {
                        if (kv.Value > 0.92 * cap) continue;                                 // not limited by the panel's power budget
                        if (!sw.TryGetValue(kv.Key, out double w0) || w0 <= 0) continue;
                        double rho = kv.Value / w0;          // how much harder the lone channel could be driven
                        if (rho > 1.05) { ratios.Add(1.0 / rho); used.Add(kv.Key.ToString("0.##", CultureInfo.InvariantCulture)); }
                    }
                    if (ratios.Count == 0) { fit.Notes.Add(names[c] + ": never power-limited (the colour reaches its own peak before ABL acts), no direct measurement."); continue; }
                    ratios.Sort(); fr[c] = ratios[ratios.Count / 2]; have[c] = true; nHave++;
                    fit.Notes.Add(string.Format(CultureInfo.InvariantCulture, "{0}: {1} limited windows ({2} %), power share {3:0.000}", names[c], ratios.Count, string.Join(", ", used), fr[c]));
                }
                if (nHave < 2) { fit.Error = "Fewer than two channels were power-limited, so the weights cannot be fitted. Use larger windows or a brighter pattern level for the colour runs."; return fit; }
                if (nHave == 2)
                {
                    int m = !have[0] ? 0 : !have[1] ? 1 : 2; fr[m] = Math.Max(0.02, 1 - (fr[0] + fr[1] + fr[2]));
                    fit.Notes.Add(names[m] + ": taken as 1 minus the other two (the weights sum to 1).");
                }
                fit.RawSum = fr[0] + fr[1] + fr[2];
                for (int c = 0; c < 3; c++) fit.Weights[c] = fr[c] / fit.RawSum;
                fit.Notes.Add(string.Format(CultureInfo.InvariantCulture, "Weights R {0:0.000}  G {1:0.000}  B {2:0.000} (raw sum {3:0.00}; close to 1 means the model fits).", fit.Weights[0], fit.Weights[1], fit.Weights[2], fit.RawSum));
                if (fit.RawSum < 0.7 || fit.RawSum > 1.4) fit.Notes.Add("WARNING: the raw sum is far from 1, so the panel does not follow a simple weighted-power model here (or a window was not limited / the pattern level was too low). Treat the weights with caution.");
            }
            catch (Exception e) { fit.Error = e.Message; }
            return fit;
        }
    }
}
