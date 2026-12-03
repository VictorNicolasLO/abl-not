using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AblOverlay
{
    // ------------------------------------------------------------------------------------------------
    // Analysis of the RAW photos taken by the abl-not camera app: window size -> relative brightness.
    // No Windows dependencies (testable anywhere).
    // ------------------------------------------------------------------------------------------------
    public class RawImage { public int W, H; public ushort[] Data; public int Black = -1, White = -1; }

    public static class DngReader
    {
        class Ifd { public Dictionary<int, long[]> Tags = new Dictionary<int, long[]>(); public Dictionary<int, int> Types = new Dictionary<int, int>(); }

        // minimal TIFF/DNG reader: uncompressed 16-bit CFA image (what Android DngCreator writes)
        public static RawImage Read(string path)
        {
            byte[] d = File.ReadAllBytes(path);
            if (d.Length < 16) throw new Exception("not a DNG/TIFF file");
            bool le = d[0] == 'I' && d[1] == 'I';
            if (!le && !(d[0] == 'M' && d[1] == 'M')) throw new Exception("not a TIFF/DNG file");
            Func<int, int> u16 = o => le ? d[o] | d[o + 1] << 8 : d[o] << 8 | d[o + 1];
            Func<int, long> u32 = o => le ? (long)(uint)(d[o] | d[o + 1] << 8 | d[o + 2] << 16 | d[o + 3] << 24) : (long)(uint)(d[o] << 24 | d[o + 1] << 16 | d[o + 2] << 8 | d[o + 3]);
            if (u16(2) != 42) throw new Exception("bad TIFF header");

            var all = new List<Ifd>(); var queue = new Queue<long>(); var seen = new HashSet<long>();
            queue.Enqueue(u32(4));
            while (queue.Count > 0 && all.Count < 16)
            {
                long off = queue.Dequeue();
                if (off <= 0 || off + 2 > d.Length || !seen.Add(off)) continue;
                int n = u16((int)off); var ifd = new Ifd();
                for (int i = 0; i < n; i++)
                {
                    int e = (int)off + 2 + i * 12; if (e + 12 > d.Length) break;
                    int tag = u16(e), type = u16(e + 2); long cnt = u32(e + 4);
                    int sz = type == 3 || type == 8 ? 2 : type == 4 || type == 9 || type == 11 ? 4 : type == 5 || type == 10 || type == 12 ? 8 : 1;
                    long total = sz * cnt; long vo = total <= 4 ? e + 8 : u32(e + 8);
                    if (cnt > 1000000 || vo < 0 || vo + total > d.Length) continue;
                    var vals = new long[cnt];
                    for (int k = 0; k < cnt; k++)
                    {
                        int p = (int)(vo + k * sz);
                        if (type == 3 || type == 8) vals[k] = u16(p);
                        else if (type == 4 || type == 9 || type == 13) vals[k] = u32(p);
                        else if (type == 5 || type == 10) { long nu = u32(p), de = u32(p + 4); vals[k] = de != 0 ? nu / de : 0; }
                        else vals[k] = d[p];
                    }
                    ifd.Tags[tag] = vals; ifd.Types[tag] = type;
                }
                all.Add(ifd);
                if (ifd.Tags.TryGetValue(0x14A, out var subs)) foreach (var s in subs) queue.Enqueue(s);
                long next = u32((int)off + 2 + n * 12); if (next > 0) queue.Enqueue(next);
            }

            // the raw image: the IFD with the most pixels that is a CFA / 16-bit uncompressed image
            Ifd raw = null; long best = 0;
            foreach (var f in all)
            {
                if (!f.Tags.ContainsKey(0x100) || !f.Tags.ContainsKey(0x101) || !f.Tags.ContainsKey(0x111)) continue;
                long px = f.Tags[0x100][0] * f.Tags[0x101][0];
                bool cfa = f.Tags.TryGetValue(0x106, out var ph) && ph[0] == 32803;
                if (cfa || (f.Tags.TryGetValue(0x102, out var bps) && bps[0] == 16 && px > best)) { if (px >= best) { raw = f; best = px; } }
            }
            if (raw == null) throw new Exception("no raw image found in the file");
            int w = (int)raw.Tags[0x100][0], h = (int)raw.Tags[0x101][0];
            int bits = raw.Tags.TryGetValue(0x102, out var b2) ? (int)b2[0] : 16;
            int comp = raw.Tags.TryGetValue(0x103, out var c2) ? (int)c2[0] : 1;
            if (comp != 1) throw new Exception("compressed DNG (" + comp + ") is not supported");
            if (bits != 16) throw new Exception(bits + "-bit packed DNG is not supported (need 16-bit)");
            long[] so = raw.Tags[0x111], sc = raw.Tags.ContainsKey(0x117) ? raw.Tags[0x117] : null;
            long rps = raw.Tags.TryGetValue(0x116, out var r2) ? r2[0] : h;
            var img = new RawImage { W = w, H = h, Data = new ushort[(long)w * h] };
            long pos = 0, total2 = (long)w * h;
            for (int s = 0; s < so.Length && pos < total2; s++)
            {
                long bytes = sc != null ? sc[s] : Math.Min(rps * w * 2, (total2 - pos) * 2);
                long cnt = Math.Min(bytes / 2, total2 - pos);
                int o = (int)so[s];
                if (o + cnt * 2 > d.Length) throw new Exception("truncated file");
                for (long k = 0; k < cnt; k++) { int p = o + (int)(k * 2); img.Data[pos + k] = (ushort)(le ? d[p] | d[p + 1] << 8 : d[p] << 8 | d[p + 1]); }
                pos += cnt;
            }
            if (raw.Tags.TryGetValue(0xC61A, out var bl) && bl.Length > 0) img.Black = (int)bl[0];
            if (raw.Tags.TryGetValue(0xC61D, out var wl) && wl.Length > 0) img.White = (int)wl[0];
            if (img.Black < 0) foreach (var f in all) if (f.Tags.TryGetValue(0xC61A, out var b3) && b3.Length > 0) { img.Black = (int)b3[0]; break; }
            if (img.White < 0) foreach (var f in all) if (f.Tags.TryGetValue(0xC61D, out var w3) && w3.Length > 0) { img.White = (int)w3[0]; break; }
            return img;
        }
    }

    public class CalibPoint
    {
        public double Pct;          // window size, % of the screen area
        public double Rel;          // relative brightness (exposure and dark frame corrected)
        public double Nits;         // scaled to the anchor
        public double Measured;     // Nits as first measured (before the user drags the points)
        public string File, Warn = "";
    }

    public class CalibResult
    {
        public List<CalibPoint> Points = new List<CalibPoint>();   // the 5 profile points, in window order
        public List<string> Notes = new List<string>();
        public string Error = "";
    }

    public static class Calib
    {
        public static double[] Windows = { 1, 2, 5, 10, 15, 25, 35, 50, 75, 100 };   // the profile windows to analyse (set by the calibrate window)

        class Meta { public string File; public double Pct = -1, ExposureNs, Iso = 1; public bool Black, Clipped; }

        static double D(JsonElement r, string k, double d)
        {
            foreach (var p in r.EnumerateObject())
                if (string.Equals(p.Name, k, StringComparison.OrdinalIgnoreCase))
                {
                    if (p.Value.ValueKind == JsonValueKind.Number) return p.Value.GetDouble();
                    if (p.Value.ValueKind == JsonValueKind.String && double.TryParse(p.Value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return v;
                }
            return d;
        }
        static string S(JsonElement r, string k)
        {
            foreach (var p in r.EnumerateObject()) if (string.Equals(p.Name, k, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String) return p.Value.GetString();
            return "";
        }

        // Folder of the app's captures: *.dng + *.json sidecars. anchorPct / anchorNits: the window whose peak you know.
        public static CalibResult Analyze(string dir, double anchorPct, double anchorNits)
        {
            var res = new CalibResult();
            try
            {
                var metas = new List<Meta>();
                foreach (var jf in Directory.GetFiles(dir, "*.json"))
                {
                    string dng = Path.ChangeExtension(jf, ".dng");
                    if (!File.Exists(dng)) continue;
                    using (var doc = JsonDocument.Parse(File.ReadAllText(jf)))
                    {
                        var r = doc.RootElement;
                        metas.Add(new Meta { File = dng, Pct = D(r, "Pct", -1), ExposureNs = D(r, "ExposureNs", 0), Iso = D(r, "Iso", 1), Black = S(r, "Kind") == "black", Clipped = S(r, "Clipped") == "true" });
                    }
                }
                if (metas.Count == 0) { res.Error = "No photos (.dng + .json) in that folder."; return res; }

                Meta dark = null;
                foreach (var m in metas) if (m.Black) dark = m;
                RawImage darkImg = dark != null ? DngReader.Read(dark.File) : null;
                var sig = new Dictionary<double, double>(); var pts = new List<CalibPoint>();

                var missing = new List<double>();
                foreach (double target in Windows)
                {
                    Meta m = null;
                    foreach (var c in metas) if (!c.Black && Math.Abs(c.Pct - target) < 0.06) m = c;
                    if (m == null)
                    {
                        if (target == Windows[Windows.Length - 1]) { res.Error = "Missing the " + target + " % window photo."; return res; }
                        missing.Add(target); continue;
                    }
                    var img = DngReader.Read(m.File);
                    int black = img.Black >= 0 ? img.Black : 0, white = img.White > 0 ? img.White : 65535;
                    Region reg = FindWindow(img, black);
                    double mean = RegionMean(img, reg, black, white, out double satFrac);
                    double darkMean = 0;
                    if (darkImg != null && darkImg.W == img.W && darkImg.H == img.H)
                        darkMean = RegionMean(darkImg, reg, darkImg.Black >= 0 ? darkImg.Black : black, white, out double _s) * (m.ExposureNs / Math.Max(dark.ExposureNs, 1));
                    double s = Math.Max(mean - darkMean, 1e-6) / (Math.Max(m.ExposureNs, 1) * 1e-9 * Math.Max(m.Iso, 1) / 100.0);
                    var p = new CalibPoint { Pct = target, Rel = s, File = Path.GetFileName(m.File) };
                    if (m.Clipped || satFrac > 0.01) p.Warn = "clipped (use an ND filter or shorter exposure)";
                    else if (mean < white * 0.02) p.Warn = "very dark: low signal";
                    pts.Add(p);
                    res.Notes.Add(string.Format(CultureInfo.InvariantCulture, "{0,5:0.#} %: region {1}x{2} px, mean {3:0} counts, exposure 1/{4:0} s{5}", target, reg.X1 - reg.X0, reg.Y1 - reg.Y0, mean, 1e9 / Math.Max(m.ExposureNs, 1), p.Warn.Length > 0 ? "  WARNING: " + p.Warn : ""));
                }

                CalibPoint anchor = pts[0]; double bd = 1e9;
                foreach (var p in pts) if (Math.Abs(p.Pct - anchorPct) < bd) { bd = Math.Abs(p.Pct - anchorPct); anchor = p; }
                foreach (var p in pts) { p.Nits = p.Rel / anchor.Rel * anchorNits; p.Measured = p.Nits; }
                if (Windows.Length - missing.Count < Math.Min(4, Windows.Length)) { res.Error = "Too few window photos (" + (Windows.Length - missing.Count) + " of " + Windows.Length + ")."; return res; }
                if (missing.Count > 0)
                {   // optional windows without a photo: on the curve through the measured ones
                    var wx = new double[pts.Count]; var vy = new double[pts.Count];
                    for (int i = 0; i < pts.Count; i++) { wx[i] = pts[i].Pct; vy[i] = pts[i].Nits; }
                    foreach (double mw in missing)
                    {
                        double v = Curve.At(wx, vy, mw);
                        pts.Add(new CalibPoint { Pct = mw, Rel = 0, Nits = v, Measured = v, File = "", Warn = "not photographed: taken from the curve" });
                        res.Notes.Add(string.Format(CultureInfo.InvariantCulture, "{0,5:0.#} %: no photo, taken from the curve (~{1:0} nits)", mw, v));
                    }
                    pts.Sort((a, b) => a.Pct.CompareTo(b.Pct));
                }
                res.Points = pts;
                res.Notes.Add(string.Format(CultureInfo.InvariantCulture, "Scaled so the {0:0.#} % window = {1:0.#} nits.", anchor.Pct, anchorNits));
            }
            catch (Exception e) { res.Error = e.Message; }
            return res;
        }

        public struct Region { public int X0, Y0, X1, Y1; }

        // Bright window: 16x16-pixel blocks of the raw (all 4 Bayer sites averaged), the connected area above half of the brightest block
        // around the brightest block, then the central half of that box.
        public static Region FindWindow(RawImage img, int black)
        {
            const int B = 16;
            int bw = img.W / B, bh = img.H / B;
            var bin = new float[bw * bh];
            for (int by = 0; by < bh; by++)
                for (int bx = 0; bx < bw; bx++)
                {
                    long sum = 0;
                    for (int y = 0; y < B; y += 2) { int row = (by * B + y) * img.W + bx * B; for (int x = 0; x < B; x += 2) sum += img.Data[row + x]; }
                    bin[by * bw + bx] = Math.Max(0f, sum / (float)(B * B / 4) - black);
                }
            // brightest block, ignoring single hot blocks: use the block whose 3x3 neighbourhood mean is highest
            int bi = 0; float bv = -1;
            for (int by = 1; by < bh - 1; by++)
                for (int bx = 1; bx < bw - 1; bx++)
                {
                    float s = 0; for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++) s += bin[(by + j) * bw + bx + i];
                    if (s > bv) { bv = s; bi = by * bw + bx; }
                }
            float thr = 0.5f * (bv / 9f);
            var inside = new bool[bw * bh]; var q = new Queue<int>(); q.Enqueue(bi); inside[bi] = true;
            int x0 = bw, y0 = bh, x1 = 0, y1 = 0;
            while (q.Count > 0)
            {
                int c = q.Dequeue(); int cx = c % bw, cy = c / bw;
                if (cx < x0) x0 = cx; if (cx > x1) x1 = cx; if (cy < y0) y0 = cy; if (cy > y1) y1 = cy;
                for (int k = 0; k < 4; k++)
                {
                    int nx = cx + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = cy + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (nx < 0 || ny < 0 || nx >= bw || ny >= bh) continue;
                    int n = ny * bw + nx; if (inside[n] || bin[n] < thr) continue;
                    inside[n] = true; q.Enqueue(n);
                }
            }
            // central half of the bounding box (the window is a centred rectangle; this stays clear of its blurry edge and of glare)
            double cw = (x1 - x0 + 1) * B, ch = (y1 - y0 + 1) * B, ccx = (x0 + x1 + 1) * B / 2.0, ccy = (y0 + y1 + 1) * B / 2.0;
            var r = new Region { X0 = (int)(ccx - cw * 0.25), X1 = (int)(ccx + cw * 0.25), Y0 = (int)(ccy - ch * 0.25), Y1 = (int)(ccy + ch * 0.25) };
            if (r.X1 - r.X0 < 8) { r.X0 = (int)ccx - 4; r.X1 = (int)ccx + 4; }
            if (r.Y1 - r.Y0 < 8) { r.Y0 = (int)ccy - 4; r.Y1 = (int)ccy + 4; }
            r.X0 = Math.Max(0, r.X0); r.Y0 = Math.Max(0, r.Y0); r.X1 = Math.Min(img.W, r.X1); r.Y1 = Math.Min(img.H, r.Y1);
            return r;
        }

        // mean of (raw - black) over the region, all Bayer sites; satFrac = share of pixels near full scale
        public static double RegionMean(RawImage img, Region r, int black, int white, out double satFrac)
        {
            double sum = 0; long n = 0, sat = 0; int lim = (int)(white * 0.98);
            for (int y = r.Y0; y < r.Y1; y++)
            {
                int row = y * img.W;
                for (int x = r.X0; x < r.X1; x++) { int v = img.Data[row + x]; sum += Math.Max(0, v - black); n++; if (v >= lim) sat++; }
            }
            satFrac = n > 0 ? sat / (double)n : 0;
            return n > 0 ? sum / n : 0;
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Smooth curve through the profile points: monotone cubic (PCHIP) in log(window size).
    // ------------------------------------------------------------------------------------------------
    public static class Curve
    {
        public static double[] Slopes(double[] x, double[] y)
        {
            int n = x.Length; var d = new double[n - 1]; var m = new double[n];
            for (int i = 0; i < n - 1; i++) d[i] = (y[i + 1] - y[i]) / (x[i + 1] - x[i]);
            m[0] = d[0]; m[n - 1] = d[n - 2];
            for (int i = 1; i < n - 1; i++)
            {
                if (d[i - 1] * d[i] <= 0) { m[i] = 0; continue; }
                double h0 = x[i] - x[i - 1], h1 = x[i + 1] - x[i], w1 = 2 * h1 + h0, w2 = h1 + 2 * h0;
                m[i] = (w1 + w2) / (w1 / d[i - 1] + w2 / d[i]);
            }
            return m;
        }

        // value at window size pct (%) given the points at windows[]; extrapolates with the end slope
        public static double At(double[] windows, double[] values, double pct)
        {
            int n = windows.Length; var x = new double[n];
            for (int i = 0; i < n; i++) x[i] = Math.Log(windows[i]);
            double xv = Math.Log(Math.Max(pct, 0.01));
            var m = Slopes(x, values);
            if (xv <= x[0]) return values[0] + m[0] * (xv - x[0]);
            if (xv >= x[n - 1]) return values[n - 1];
            for (int k = 0; k < n - 1; k++)
                if (xv < x[k + 1])
                {
                    double h = x[k + 1] - x[k], s = (xv - x[k]) / h, s2 = s * s, s3 = s2 * s;
                    return (2 * s3 - 3 * s2 + 1) * values[k] + (s3 - 2 * s2 + s) * h * m[k] + (-2 * s3 + 3 * s2) * values[k + 1] + (s3 - s2) * h * m[k + 1];
                }
            return values[n - 1];
        }

        // the 8 standard windows (1/2/5/10/25/50/75/100 %) from the profile points (exact where a point exists)
        public static double[] Eight(double[] windows, double[] values)
        {
            int[] w8 = { 1, 2, 5, 10, 25, 50, 75, 100 }; var o = new double[8];
            for (int i = 0; i < 8; i++)
            {
                double v = At(windows, values, w8[i]);
                if (w8[i] == 1 && windows[0] > 1.5) v = Math.Min(Math.Max(v, values[0]), values[0] * 1.08);   // no 1 % photo: do not extrapolate far
                o[i] = v;
            }
            return o;
        }
    }
}
