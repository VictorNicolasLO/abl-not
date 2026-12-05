using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace AblOverlay
{
    // In-app updater. Channels: 0 = stable (full releases only), 1 = beta (also pre-releases).
    // Updates come from the GitHub releases of the project. Only files that are inside the release zip are replaced
    // (the exe, the shipped shaders and presets); everything else in the folder (settings, photos, your own presets,
    // custom shaders) is never touched, and replaced shaders/presets are first copied to update-backup/.
    public static class Updater
    {
        public const string Repo = "VictorNicolasLO/abl-not";
#if SMALL_BUILD
        const string AssetName = "abl-not-win-x64-small-needs-dotnet8.zip";
#else
        const string AssetName = "abl-not-win-x64.zip";
#endif
        public class Release { public string Tag, Version, Notes, Url, Sha256, Sha; public bool Pre; public long Size; }

        public static string Status = "";       // shown in the main window's footer while working
        public static Release Available;        // set by a successful check when a newer version exists
        public static volatile bool Busy;
        public static List<string> KnownBranches;      // branch builds found on GitHub (filled in the background)
        public static string BranchLookupFailed;

        public static string Current
        {
            get
            {
                var a = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(Assembly.GetExecutingAssembly(), typeof(AssemblyInformationalVersionAttribute));
                string v = a != null ? a.InformationalVersion : "0.0.0";
                int plus = v.IndexOf('+'); return plus >= 0 ? v.Substring(0, plus) : v;
            }
        }
        public static string CurrentSha
        {
            get
            {
                var a = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(Assembly.GetExecutingAssembly(), typeof(AssemblyInformationalVersionAttribute));
                string v = a != null ? a.InformationalVersion : ""; int plus = v.IndexOf('+'); return plus >= 0 ? v.Substring(plus + 1) : "";
            }
        }
        public static string BranchTag(string branch) { return "branch-" + System.Text.RegularExpressions.Regex.Replace(branch ?? "", "[^A-Za-z0-9._-]", "-"); }
        public static string Display { get { string s = CurrentSha; return Current + (s.Length >= 7 ? " (" + s.Substring(0, 7) + ")" : ""); } }
        public static bool CurrentIsPre { get { return Current.Contains("-"); } }

        static HttpClient Http()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };   // downloads; lookups below use ApiHttp
            h.DefaultRequestHeaders.UserAgent.ParseAdd("abl-not-updater/" + Current);
            h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return h;
        }

        static HttpClient ApiHttp() { var h = Http(); h.Timeout = TimeSpan.FromSeconds(20); return h; }

        // SemVer-ish compare: 0.2.0 > 0.2.0-beta.2 > 0.2.0-beta.1
        public static int Compare(string a, string b)
        {
            Split(a, out int[] ca, out string[] pa); Split(b, out int[] cb, out string[] pb);
            for (int i = 0; i < 3; i++) if (ca[i] != cb[i]) return ca[i].CompareTo(cb[i]);
            if (pa.Length == 0 && pb.Length == 0) return 0;
            if (pa.Length == 0) return 1;
            if (pb.Length == 0) return -1;
            for (int i = 0; i < Math.Min(pa.Length, pb.Length); i++)
            {
                bool na = int.TryParse(pa[i], out int x), nb = int.TryParse(pb[i], out int y);
                int c = na && nb ? x.CompareTo(y) : na ? -1 : nb ? 1 : string.CompareOrdinal(pa[i], pb[i]);
                if (c != 0) return c;
            }
            return pa.Length.CompareTo(pb.Length);
        }
        static void Split(string v, out int[] core, out string[] pre)
        {
            v = (v ?? "").TrimStart('v', 'V'); int plus = v.IndexOf('+'); if (plus >= 0) v = v.Substring(0, plus);
            string p = ""; int d = v.IndexOf('-'); if (d >= 0) { p = v.Substring(d + 1); v = v.Substring(0, d); }
            core = new int[3]; var parts = v.Split('.');
            for (int i = 0; i < 3 && i < parts.Length; i++) int.TryParse(parts[i], out core[i]);
            pre = p.Length == 0 ? new string[0] : p.Split('.');
        }

        static Release FromElement(JsonElement r)
        {
            bool pre = r.TryGetProperty("prerelease", out var pr) && pr.GetBoolean();
            string tag = r.GetProperty("tag_name").GetString();
            string body = r.TryGetProperty("body", out var bd) && bd.ValueKind == JsonValueKind.String ? bd.GetString() : "";
            foreach (var a in r.GetProperty("assets").EnumerateArray())
                if (string.Equals(a.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase))
                {
                    string dg = a.TryGetProperty("digest", out var dd) && dd.ValueKind == JsonValueKind.String ? dd.GetString() : null;
                    var rel = new Release { Tag = tag, Version = tag.TrimStart('v', 'V'), Pre = pre, Url = a.GetProperty("browser_download_url").GetString(), Size = a.GetProperty("size").GetInt64(),
                        Sha256 = dg != null && dg.StartsWith("sha256:") ? dg.Substring(7) : null, Notes = body };
                    var m = System.Text.RegularExpressions.Regex.Match(body ?? "", "sha:([0-9a-f]{7,40})");
                    if (m.Success) rel.Sha = m.Groups[1].Value;
                    return rel;
                }
            return null;
        }

        // Branch builds published by CI (release tag branch-<name>); returns the branch names that have one
        public static List<string> Branches()
        {
            var l = new List<string>();
            using (var h = ApiHttp())
            {
                string json = h.GetStringAsync("https://api.github.com/repos/" + Repo + "/releases?per_page=60").GetAwaiter().GetResult();
                using (var doc = JsonDocument.Parse(json))
                    foreach (var r in doc.RootElement.EnumerateArray())
                    {
                        string tag = r.GetProperty("tag_name").GetString();
                        if (tag.StartsWith("branch-") && FromElement(r) != null) l.Add(tag.Substring(7));
                    }
            }
            return l;
        }

        // Newest build of a branch (tag branch-<name>); "newer" means a different commit than the running one
        public static Release LatestBranch(string branch)
        {
            using (var h = ApiHttp())
            {
                string json = h.GetStringAsync("https://api.github.com/repos/" + Repo + "/releases/tags/" + BranchTag(branch)).GetAwaiter().GetResult();
                using (var doc = JsonDocument.Parse(json))
                {
                    var rel = FromElement(doc.RootElement);
                    if (rel != null) rel.Version = branch + (rel.Sha != null ? "@" + rel.Sha.Substring(0, 7) : "");
                    return rel;
                }
            }
        }

        // Newest release on the channel (blocking, call from a worker thread). null = none found.
        public static Release Latest(int channel)
        {
            using (var h = ApiHttp())
            {
                string json = h.GetStringAsync("https://api.github.com/repos/" + Repo + "/releases?per_page=30").GetAwaiter().GetResult();
                Release best = null;
                using (var doc = JsonDocument.Parse(json))
                    foreach (var r in doc.RootElement.EnumerateArray())
                    {
                        if (r.TryGetProperty("draft", out var dr) && dr.GetBoolean()) continue;
                        bool pre = r.TryGetProperty("prerelease", out var pr) && pr.GetBoolean();
                        if (pre && channel == 0) continue;
                        string tag = r.GetProperty("tag_name").GetString();
                        if (!tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)) continue;
                        Release rel = null;
                        foreach (var a in r.GetProperty("assets").EnumerateArray())
                            if (string.Equals(a.GetProperty("name").GetString(), AssetName, StringComparison.OrdinalIgnoreCase))
                            {
                                string dg = a.TryGetProperty("digest", out var dd) && dd.ValueKind == JsonValueKind.String ? dd.GetString() : null;
                                rel = new Release { Tag = tag, Version = tag.TrimStart('v', 'V'), Pre = pre, Url = a.GetProperty("browser_download_url").GetString(), Size = a.GetProperty("size").GetInt64(),
                                    Sha256 = dg != null && dg.StartsWith("sha256:") ? dg.Substring(7) : null,
                                    Notes = r.TryGetProperty("body", out var bd) && bd.ValueKind == JsonValueKind.String ? bd.GetString() : "" };
                            }
                        if (rel == null) continue;
                        if (best == null || Compare(rel.Version, best.Version) > 0) best = rel;
                    }
                return best;
            }
        }

        // Check and remember the result. Returns the newer release, or null when up to date (err set when the check failed).
        public static Release Check(int channel, string branch, out string err)
        {
            err = null;
            try
            {
                Release r;
                if (channel == 2)
                {
                    r = LatestBranch(branch);
                    Available = r != null && r.Sha != null && !(CurrentSha.Length >= 7 && r.Sha.StartsWith(CurrentSha.Substring(0, 7), StringComparison.OrdinalIgnoreCase)) ? r : null;
                    return Available;
                }
                r = Latest(channel);
                Available = r != null && Compare(r.Version, Current) > 0 ? r : null;
                return Available;
            }
            catch (Exception e) { err = e.Message; Available = null; return null; }
        }

        // Downloads and installs the release into the app folder. Throws on failure (nothing half-installed: the exe is only swapped last).
        public static void Install(Release r)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "abl-not-update-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            try
            {
                string zip = Path.Combine(tmp, "update.zip");
                Status = "Downloading " + r.Tag + "…"; Gui.Repaint();
                using (var h = Http())
                using (var resp = h.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? r.Size, got = 0; int lastPct = -1;
                    using (var src = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (var dst = File.Create(zip))
                    {
                        var buf = new byte[81920]; int n;
                        while ((n = src.Read(buf, 0, buf.Length)) > 0)
                        {
                            dst.Write(buf, 0, n); got += n;
                            int pct = total > 0 ? (int)(got * 100 / total) : 0;
                            if (pct != lastPct) { lastPct = pct; Status = "Downloading " + r.Tag + " " + pct + " %"; Gui.Repaint(); }
                        }
                    }
                }
                if (r.Sha256 != null)
                {
                    Status = "Verifying…"; Gui.Repaint();
                    using (var fs = File.OpenRead(zip))
                    {
                        string got = BitConverter.ToString(SHA256.Create().ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                        if (!string.Equals(got, r.Sha256, StringComparison.OrdinalIgnoreCase)) throw new Exception("The download is corrupt (checksum mismatch).");
                    }
                }

                Status = "Installing…"; Gui.Repaint();
                string ext = Path.Combine(tmp, "x"); Directory.CreateDirectory(ext);
                string extFull = Path.GetFullPath(ext) + Path.DirectorySeparatorChar;
                using (var za = ZipFile.OpenRead(zip))
                    foreach (var e in za.Entries)
                    {
                        if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) continue;
                        string dest = Path.GetFullPath(Path.Combine(ext, e.FullName));
                        if (!dest.StartsWith(extFull, StringComparison.OrdinalIgnoreCase)) throw new Exception("Unsafe path in the update: " + e.FullName);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        e.ExtractToFile(dest, true);
                    }

                string exeName = Path.GetFileName(Environment.ProcessPath ?? "abl-not.exe");
                string newExe = Path.Combine(ext, "abl-not.exe");
                if (!File.Exists(newExe)) throw new Exception("The update has no abl-not.exe.");

                string baseDir = Paths.Base, backup = Path.Combine(baseDir, "update-backup", Current);
                // 1) data files (shaders, presets, ...): back up what changes, then overwrite. Nothing outside the zip is touched.
                foreach (var f in Directory.GetFiles(ext, "*", SearchOption.AllDirectories))
                {
                    string rel = f.Substring(extFull.Length);
                    if (string.Equals(rel, "abl-not.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string dst = Path.Combine(baseDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    if (File.Exists(dst))
                    {
                        if (SameFile(f, dst)) continue;
                        string bk = Path.Combine(backup, rel); Directory.CreateDirectory(Path.GetDirectoryName(bk)); File.Copy(dst, bk, true);
                    }
                    File.Copy(f, dst, true);
                }
                // 2) the running exe can be renamed but not overwritten: move it aside, put the new one in place
                string cur = Environment.ProcessPath, old = cur + ".old";
                try { if (File.Exists(old)) File.Delete(old); } catch { }
                File.Move(cur, old);
                try { File.Copy(newExe, Path.Combine(baseDir, exeName), true); }
                catch { try { File.Move(old, cur); } catch { } throw; }
                Status = "Updated to " + r.Tag;
            }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        static bool SameFile(string a, string b)
        {
            try
            {
                if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
                using (var sa = SHA256.Create()) using (var fa = File.OpenRead(a)) using (var fb = File.OpenRead(b))
                {
                    var sb = SHA256.Create();
                    return BitConverter.ToString(sa.ComputeHash(fa)) == BitConverter.ToString(sb.ComputeHash(fb));
                }
            }
            catch { return false; }
        }

        // leftovers of a previous update
        public static void CleanOld()
        {
            try { foreach (var f in Directory.GetFiles(Paths.Base, "*.exe.old")) { try { File.Delete(f); } catch { } } } catch { }
        }

        public static void Restart()
        {
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--after-update " + Process.GetCurrentProcess().Id) { UseShellExecute = false, WorkingDirectory = Paths.Base }); } catch { }
            Gui.ExitApp();
        }
    }
}
