using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace AblOverlay
{
    // Small HTTP server for the phone camera app: the phone steps through the test patterns and uploads RAW photos.
    // Runs only while the pattern window is open. Plain TCP (no HttpListener) so no admin rights / URL reservation are needed.
    static partial class Engine
    {
        static TcpListener phoneSrv; static Thread phoneThread; static volatile bool phoneStop;
        public static volatile string PhoneUrl = "";
        public static volatile string CaptureDir = "";
        public static volatile int PhoneFiles;
        public static volatile string PhoneCode = "";         // 4-digit pairing code the phone has to send
        public static volatile bool PhoneConnected;           // a phone has authenticated
        public const int DiscoveryPort = 8766;                // UDP: the phone app broadcasts "ABLNOT?" and gets "ABLNOT1 <port> <pc name>"
        static UdpClient phoneUdp; static Thread udpThread; static int badCodes; static long lockUntil;
        static List<double> patWins = new List<double>(), patLvls = new List<double>();
        static AdaptivePlanner planner; static RawImage adDark; static double adDarkExpNs; static readonly object adLock = new object(); static string adDir = "";
        public static volatile int AdaptiveDone, AdaptivePlanned;   // for the status line on the PC

        public static List<string> LocalAddresses()
        {
            var l = new List<string>(); var pref = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string s = ua.Address.ToString();
                        if (s.StartsWith("169.254.")) continue;
                        (s.StartsWith("192.168.") || s.StartsWith("10.") || s.StartsWith("172.") ? pref : l).Add(s);
                    }
                }
            }
            catch { }
            pref.AddRange(l); return pref;
        }

        static void StartPhoneServer(Config cfg, List<double> wins, List<double> lvls)
        {
            StopPhoneServer();
            patWins = wins; patLvls = lvls; PhoneFiles = 0; adDark = null; planner = (cfg.PatternAdaptive && !PatVerify && PatColor == 0) ? new AdaptivePlanner(null, Math.Max(0.01, Math.Min(10, cfg.AdaptiveMethod == 3 ? cfg.AdaptiveBudgetPct : cfg.AdaptiveTolPct)) / 100.0, Math.Max(10, Math.Min(Profile.MaxPoints, cfg.AdaptiveMaxPoints)), (AdaptivePlanner.Rule)Math.Max(0, Math.Min(3, cfg.AdaptiveMethod)), cfg.AdaptiveStepPct) : null; AdaptiveDone = 0; AdaptivePlanned = 0; phoneStop = false; PhoneConnected = false; badCodes = 0; lockUntil = 0;
            PhoneCode = System.Security.Cryptography.RandomNumberGenerator.GetInt32(10000).ToString("0000");
            string root = Path.Combine(Path.GetDirectoryName(Paths.ConfigPath) ?? Paths.Base, "captures");
            CaptureDir = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            int port = cfg.PhonePort;
            try
            {
                Directory.CreateDirectory(CaptureDir);
                adDir = CaptureDir;
                if (PatVerify || PatColor != 0 || planner != null) WriteSession(cfg, wins, lvls);
                phoneSrv = new TcpListener(IPAddress.Any, port); phoneSrv.Start();
            }
            catch (Exception e) { Log.Write("Phone server could not start on port " + port + ": " + e.Message); PhoneUrl = ""; phoneSrv = null; return; }
            var addrs = LocalAddresses();
            PhoneUrl = addrs.Count > 0 ? "http://" + addrs[0] + ":" + port : "port " + port;
            StartDiscovery(port);
            Log.Write("Phone server listening (0.0.0.0:" + port + "): " + PhoneUrl + ", pairing code " + PhoneCode + (addrs.Count > 1 ? " (other addresses: " + string.Join(", ", addrs.GetRange(1, addrs.Count - 1)) + ")" : "") + "; photos go to " + CaptureDir);
            var srv = phoneSrv;
            phoneThread = new Thread(() =>
            {
                while (!phoneStop)
                {
                    TcpClient c;
                    try { c = srv.AcceptTcpClient(); } catch { break; }
                    ThreadPool.QueueUserWorkItem(_ => { try { HandlePhone(c); } catch (Exception e) { Log.Write("Phone request: " + e.Message); } finally { try { c.Close(); } catch { } } });
                }
            }) { IsBackground = true, Name = "AblPhoneServer" };
            phoneThread.Start();
        }

        static void StartDiscovery(int port)
        {
            try
            {
                var u = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort)); phoneUdp = u;
                string reply = "ABLNOT1 " + port + " " + Environment.MachineName;
                udpThread = new Thread(() =>
                {
                    while (!phoneStop)
                    {
                        try
                        {
                            var ep = new IPEndPoint(IPAddress.Any, 0); byte[] b = u.Receive(ref ep);
                            if (Encoding.ASCII.GetString(b).StartsWith("ABLNOT?")) { byte[] r = Encoding.UTF8.GetBytes(reply); u.Send(r, r.Length, ep); }
                        }
                        catch { if (phoneStop) break; Thread.Sleep(50); }
                    }
                }) { IsBackground = true, Name = "AblPhoneDiscovery" };
                udpThread.Start();
            }
            catch (Exception e) { Log.Write("Phone discovery (UDP " + DiscoveryPort + ") not available: " + e.Message); phoneUdp = null; }
        }

        static void StopPhoneServer()
        {
            phoneStop = true;
            try { if (phoneUdp != null) phoneUdp.Close(); } catch { }
            phoneUdp = null;
            try { if (phoneSrv != null) phoneSrv.Stop(); } catch { }
            phoneSrv = null; PhoneUrl = ""; lock (adLock) { adDark = null; }
        }

        // verify runs: what compensation was active (the analysis needs the profile that was in use)
        static void WriteSession(Config cfg, List<double> wins, List<double> lvls)
        {
            try
            {
                var prof = Profile.Current(cfg); var vals = Profile.CurveValues(cfg, prof);
                var pars = new Dictionary<string, double>();
                string[] names = { "DisplayPeak", "Strength", "ProfileInterp", "TailScale", "MinCurveLike", "CompStrength", "EstimationMode" };
                double[] defs = { 1000, 1, 0, 1, 120, 1, 0 };
                for (int i = 0; i < names.Length; i++) pars[names[i]] = cfg.Params.TryGetValue(names[i], out double v) ? v : defs[i];
                for (int i = 0; i < prof.Length; i++) pars[Profile.Uniform(prof[i])] = vals[i];
                var scenes = new List<Dictionary<string, double>>();
                for (int i = 0; i < wins.Count; i++) scenes.Add(new Dictionary<string, double> { ["pct"] = wins[i], ["level"] = lvls[i] });
                var doc = new Dictionary<string, object>
                {
                    ["mode"] = PatVerify ? "verify" : planner != null ? "adaptive" : "color", ["color"] = PatColorNames[PatColor], ["time"] = DateTime.Now.ToString("s"), ["lutMode"] = cfg.Mode == 1, ["shader"] = cfg.Shader,
                    ["windows"] = prof, ["params"] = pars, ["scenes"] = scenes
                };
                File.WriteAllText(Path.Combine(CaptureDir, "session.json"), System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception e) { Log.Write("Could not write session.json: " + e.Message); }
        }

        static int patShownSeqWanted;

        static void WriteAdaptive()
        {
            try { var pl = planner; if (pl != null && adDir.Length > 0) File.WriteAllText(Path.Combine(adDir, "adaptive.json"), pl.ToJson()); } catch (Exception e) { Log.Write("adaptive.json: " + e.Message); }
        }

        // An uploaded photo of an adaptive run: analyse it now and tell the planner (the PC decides the next window from the result).
        static void AdaptivePhoto(int jobId, string fp, Dictionary<string, string> hdr)
        {
            var pl = planner; if (pl == null || pl.Seen(jobId)) return;
            double D(string k, double d) { return hdr.TryGetValue(k, out string v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ? r : d; }
            string kind = hdr.TryGetValue("X-Kind", out string kk) ? kk : "window";
            double expNs = D("X-ExposureNs", 0), iso = D("X-Iso", 100); bool clipped = hdr.TryGetValue("X-Clipped", out string cc) && cc == "true";
            lock (adLock)
            {
                try
                {
                    if (kind == "black") { adDark = DngReader.Read(fp); adDarkExpNs = expNs; pl.Report(jobId, 1, ""); }
                    else
                    {
                        double rel = Calib.RelSignal(fp, expNs, iso, clipped, adDark, adDarkExpNs, out string problem, out double scale);
                        pl.Report(jobId, rel, problem, scale);
                        if (!double.IsNaN(rel)) Log.Write(string.Format(CultureInfo.InvariantCulture, "Adaptive: {0:0.##} % measured ({1} windows so far)", D("X-Pct", 0), pl.Done));
                        else Log.Write("Adaptive: photo of job " + jobId + " not usable (" + problem + "), asking the phone again");
                    }
                }
                catch (Exception e) { Log.Write("Adaptive analysis: " + e.Message); pl.Report(jobId, double.NaN, "unreadable photo"); }
                AdaptiveDone = pl.Done; AdaptivePlanned = pl.Planned;
                WriteAdaptive();
            }
        }

        static string StateJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\"ok\":true,\"running\":").Append(PatRunning ? "true" : "false");
            sb.Append(",\"index\":").Append(PatIndex).Append(",\"count\":").Append(patWins.Count);
            sb.Append(",\"level\":").Append(PatLevelNits.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"auto\":").Append(PatAuto ? "true" : "false").Append(",\"windows\":[");
            for (int i = 0; i < patWins.Count; i++) { if (i > 0) sb.Append(','); sb.Append(patWins[i].ToString(CultureInfo.InvariantCulture)); }
            sb.Append("],\"levels\":[");
            for (int i = 0; i < patLvls.Count; i++) { if (i > 0) sb.Append(','); sb.Append(patLvls[i].ToString(CultureInfo.InvariantCulture)); }
            sb.Append("],\"verify\":").Append(PatVerify ? "true" : "false");
            sb.Append(",\"mode\":\"").Append(planner != null ? "adaptive" : "list").Append("\",\"shown\":").Append(patShownSeq);
            sb.Append(",\"color\":\"").Append(PatColorNames[Math.Max(0, Math.Min(3, PatColor))]).Append("\"");
            sb.Append(",\"video\":").Append(VidState);
            sb.Append(",\"files\":").Append(PhoneFiles).Append('}');
            return sb.ToString();
        }

        static void HandlePhone(TcpClient c)
        {
            c.ReceiveTimeout = 30000; c.SendTimeout = 30000;
            var ns = c.GetStream();
            // header block
            var hb = new List<byte>(); int b3 = 0; int prev = 0;
            while (hb.Count < 16384)
            {
                int ch = ns.ReadByte(); if (ch < 0) return; hb.Add((byte)ch);
                if (ch == '\n' && prev == '\r' && hb.Count >= 4 && hb[hb.Count - 3] == '\n') break;
                prev = ch; b3++;
            }
            string[] lines = Encoding.ASCII.GetString(hb.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] rl = lines[0].Split(' ');
            if (rl.Length < 2) return;
            string method = rl[0], target = rl[1], path = target, query = "";
            int qi = target.IndexOf('?'); if (qi >= 0) { path = target.Substring(0, qi); query = target.Substring(qi + 1); }
            var hdr = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++) { int k = lines[i].IndexOf(':'); if (k > 0) hdr[lines[i].Substring(0, k).Trim()] = lines[i].Substring(k + 1).Trim(); }
            long len = hdr.TryGetValue("Content-Length", out string cl) && long.TryParse(cl, out long lv) ? lv : 0;
            var q = new Dictionary<string, string>();
            foreach (var kv in query.Split('&')) { int e = kv.IndexOf('='); if (e > 0) q[kv.Substring(0, e)] = Uri.UnescapeDataString(kv.Substring(e + 1)); }

            string body = "{\"ok\":false,\"error\":\"not found\"}"; int code = 404;
            bool authed = false;
            if (path != "/")
            {
                string sent; if (!hdr.TryGetValue("X-Code", out sent)) q.TryGetValue("code", out sent);
                long now = Environment.TickCount64;
                if (now < lockUntil) { body = "{\"ok\":false,\"error\":\"too many wrong codes, wait a minute\"}"; code = 429; path = "/denied"; }
                else if (sent == PhoneCode && PhoneCode.Length > 0) { authed = true; badCodes = 0; PhoneConnected = true; }
                else
                {
                    if (++badCodes >= 5) { lockUntil = now + 60000; badCodes = 0; Log.Write("Phone: 5 wrong pairing codes, locked for 60 s"); }
                    body = "{\"ok\":false,\"error\":\"wrong code\"}"; code = 401; path = "/denied";
                }
            }
            if (!authed && path == "/denied") { }
            else if (path == "/state") { body = StateJson(); code = 200; }
            else if (path == "/cmd")
            {
                string cmd; q.TryGetValue("c", out cmd); cmd = cmd ?? "";
                if (cmd == "next") PatNext(); else if (cmd == "prev") PatPrev(); else if (cmd == "restart") PatRestart();
                else if (cmd == "black") patCmd = 6;
                else if (cmd == "show" && q.TryGetValue("pct", out string sp) && double.TryParse(sp, NumberStyles.Float, CultureInfo.InvariantCulture, out double spv) && spv >= 0.1 && spv <= 100)
                { PatShowPct = Math.Round(spv, 2); patShownSeqWanted = Interlocked.Increment(ref patReqSeq); patCmd = 7; }
                else if (cmd == "play") { if (VidScript == null) VidScript = VideoScript.Build(Math.Max(400, Math.Min(2000, PatMaxNits))); patCmd = 8; Thread.Sleep(80); body = "{\"ok\":true,\"startNs\":" + VidStartNs() + ",\"totalSec\":" + VideoScript.Total(VidScript).ToString("0.###", CultureInfo.InvariantCulture) + "}"; code = 200; }
                else if (cmd == "stopvideo") patCmd = 9;
                else if (cmd == "finish" && planner != null) { planner.Finish(); WriteAdaptive(); }
                else if (cmd == "goto" && q.TryGetValue("i", out string si) && int.TryParse(si, out int gi)) patCmd = 100 + Math.Max(0, Math.Min(patWins.Count - 1, gi));
                else { body = "{\"ok\":false,\"error\":\"bad command\"}"; code = 400; }
                if (code != 400 && cmd != "play") { Thread.Sleep(30); body = StateJson(); if (cmd == "show") body = body.TrimEnd('}') + ",\"seq\":" + patShownSeqWanted + "}"; code = 200; }
            }
            else if (path == "/v2/mode")
            {   // what the PC is set up for: Calibrate V2 (armed) or the normal Calibrate window (raw photos)
                body = "{\"ok\":true,\"mode\":\"" + (Cal2.Armed || Cal2.Running ? "v2" : "photos") + "\"}"; code = 200;
            }
            else if (path == "/v2/start")
            {   // the phone only says "start"; the PC decides the mode
                if (Cal2.Armed)
                {
                    Cal2.Prepare(Gui.Cfg); VidScript = Cal2.Script;
                    body = "{\"ok\":true,\"mode\":\"v2\",\"script\":" + VideoScript.ToJson(VidScript) + "}"; code = 200;
                    try { File.WriteAllText(Path.Combine(CaptureDir, "script.json"), body); } catch { }
                }
                else { Cal2.V2 = false; body = "{\"ok\":true,\"mode\":\"none\"}"; code = 200; }
            }
            else if (path == "/v2/poll")
            {
                body = Cal2.PhoneCmds.TryDequeue(out string pc2) ? pc2 : "{}"; code = 200;
            }
            else if (path == "/script")
            {
                Cal2.V2 = false; VidScript = VideoScript.Build(Math.Max(400, Math.Min(2000, PatMaxNits)));
                body = VideoScript.ToJson(VidScript); code = 200;
                try { File.WriteAllText(Path.Combine(CaptureDir, "script.json"), body); } catch { }
            }
            else if (path == "/clock") { body = "{\"ok\":true,\"pc\":" + PcClockNs() + "}"; code = 200; }
            else if (path == "/stream" && method == "POST")
            {
                long left = Math.Min(len, 64L * 1024 * 1024); var ms = new MemoryStream(); var buf = new byte[65536];
                while (left > 0) { int n = ns.Read(buf, 0, (int)Math.Min(buf.Length, left)); if (n <= 0) break; ms.Write(buf, 0, n); left -= n; }
                VideoResult vr;
                try
                {
                    string csv = Encoding.ASCII.GetString(ms.ToArray()); File.WriteAllText(Path.Combine(CaptureDir, "stream.csv"), csv);
                    double d = hdr.TryGetValue("X-PcMinusPhoneNs", out string xd) && double.TryParse(xd, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv) ? dv : 0;
                    var vsc = VidScript; if (vsc == null) { vr = new VideoResult { Error = "No script was played." }; }
                    else if (Cal2.V2)
                    {
                        string err = Cal2.Handle(csv, d, CaptureDir); vr = new VideoResult { Error = err }; if (err.Length == 0 && Cal2.Last != null) vr.Notes.AddRange(Cal2.Last.Lines);
                    }
                    else vr = VideoAnalyzer.Analyze(vsc, VideoIO.ParseCsv(csv), (d - VidStartNs()) / 1e9);
                }
                catch (Exception e) { vr = new VideoResult { Error = "Analysis failed: " + e.Message }; }
                try { File.WriteAllText(Path.Combine(CaptureDir, "video.json"), VideoIO.ToJson(vr)); } catch { }
                Log.Write("Video run: " + (vr.Error.Length > 0 ? vr.Error : "analysed, " + vr.Profile.Points.Count + " points"));
                body = "{\"ok\":" + (vr.Error.Length == 0 ? "true" : "false") + ",\"error\":\"" + vr.Error.Replace("\"", "'") + "\",\"notes\":" + System.Text.Json.JsonSerializer.Serialize(vr.Notes) + "}"; code = 200;
            }
            else if (path == "/next")
            {
                var pl = planner;
                if (pl == null) { body = "{\"ok\":false,\"error\":\"not an adaptive run\"}"; code = 400; }
                else
                {
                    if (q.TryGetValue("done", out string sd) && int.TryParse(sd, out int did)) pl.Captured(did);
                    var rep = pl.Next(); AdaptiveDone = pl.Done; AdaptivePlanned = pl.Planned;
                    var sb = new StringBuilder("{\"ok\":true,\"action\":\"" + rep.Action + "\"");
                    if (rep.Job != null) sb.Append(",\"job\":").Append(rep.Job.Id).Append(",\"pct\":").Append(rep.Job.Pct.ToString(CultureInfo.InvariantCulture)).Append(",\"expScale\":").Append(rep.Job.ExpScale.ToString(CultureInfo.InvariantCulture)).Append(",\"note\":\"").Append((rep.Job.Note ?? "").Replace("\"", "")).Append("\"");
                    sb.Append(",\"done\":").Append(AdaptiveDone).Append(",\"planned\":").Append(AdaptivePlanned).Append(",\"cap\":").Append(pl.Cap).Append(",\"retryMs\":1500}");
                    body = sb.ToString(); code = 200;
                }
            }
            else if (path == "/photo" && method == "POST")
            {
                string name = hdr.TryGetValue("X-Name", out string xn) ? xn : "photo.dng";
                foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
                string fp = Path.Combine(CaptureDir, name);
                long left = Math.Min(len, 400L * 1024 * 1024); var buf = new byte[65536];
                using (var fs = File.Create(fp))
                    while (left > 0) { int n = ns.Read(buf, 0, (int)Math.Min(buf.Length, left)); if (n <= 0) break; fs.Write(buf, 0, n); left -= n; }
                var meta = new StringBuilder("{");
                bool first = true;
                foreach (var kv in hdr) if (kv.Key.StartsWith("X-", StringComparison.OrdinalIgnoreCase)) { if (!first) meta.Append(','); first = false; meta.Append('"').Append(kv.Key.Substring(2).Replace("\"", "")).Append("\":\"").Append(kv.Value.Replace("\\", "").Replace("\"", "")).Append('"'); }
                meta.Append('}');
                File.WriteAllText(Path.ChangeExtension(fp, ".json"), meta.ToString());
                PhoneFiles++; Log.Write("Phone photo saved: " + name + " (" + (len / 1024) + " KB)");
                if (planner != null && hdr.TryGetValue("X-Job", out string xj) && int.TryParse(xj, out int jobId)) AdaptivePhoto(jobId, fp, hdr);
                body = StateJson(); code = 200;
            }
            else if (path == "/") { body = "{\"ok\":true,\"app\":\"abl-not\"}"; code = 200; }
            byte[] bb = Encoding.UTF8.GetBytes(body);
            string head = "HTTP/1.1 " + code + (code == 200 ? " OK" : code == 401 ? " Unauthorized" : " Error") + "\r\nContent-Type: application/json\r\nContent-Length: " + bb.Length + "\r\nConnection: close\r\n\r\n";
            byte[] hh = Encoding.ASCII.GetBytes(head); ns.Write(hh, 0, hh.Length); ns.Write(bb, 0, bb.Length); ns.Flush();
        }
    }
}
