using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Refill
{
    // aria2 (https://aria2.github.io, GPL-2.0, its own exe) does the downloading. Refill runs aria2c.exe as a separate,
    // hidden process and talks to it over JSON-RPC on 127.0.0.1 with a secret token. aria2 keeps its own session file,
    // so unfinished downloads (same ids, headers and all) come back after a restart.
    //
    // Files in %APPDATA%\Refill\aria2:  aria2c.exe (Install), session.txt (aria2's queue), rpc.txt (port, secret, pid), dht.dat
    static class Aria2
    {
        // the build Install downloads, pinned by hash (checked 2026-12-11)
        public const string Version = "1.37.0";
        public const string ZipUrl = "https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip";
        public const string ZipSha256 = "67d015301eef0b612191212d564c5bb0a14b5b9c4796b76454276a4d28d9b288";

        public static string Dir => Path.Combine(Paths.DataDir, "aria2");
        public static string SessionFile => Path.Combine(Dir, "session.txt");
        internal static string RpcFile => Path.Combine(Dir, "rpc.txt");
        static string ConfFile => Path.Combine(Dir, "start.conf");   // only there while aria2 starts
        public static string WatcherPidFile => Path.Combine(Paths.DataDir, "watcher.pid");

        // REFILL_ARIA2 (tests, or his own build) > %APPDATA%\Refill\aria2\aria2c.exe > aria2c.exe beside Refill.exe
        public static string ExePath
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("REFILL_ARIA2");
                if (!string.IsNullOrWhiteSpace(env)) return env;
                string mine = Path.Combine(Dir, "aria2c.exe");
                if (File.Exists(mine)) return mine;
                try
                {
                    string beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "aria2c.exe");
                    if (File.Exists(beside)) return beside;
                }
                catch (Exception hid) { Log.Hidden(hid); }
                return mine;
            }
        }

        public static bool Installed => File.Exists(ExePath);

        // ------------------------------------------------------------ JSON-RPC
        class Endpoint { public int Port; public string Secret; public int Pid; }
        static Endpoint ep;
        static readonly object gate = new object();

        internal static void UseForTest(int port) { ep = null; fake = port > 0 ? new Endpoint { Port = port, Secret = "x" } : null; }
        static Endpoint fake;
        static Endpoint ReadEndpoint()
        {
            if (fake != null) return fake;
            try
            {
                var p = File.ReadAllText(RpcFile).Trim().Split(' ');
                if (p.Length >= 2 && int.TryParse(p[0], out int port))
                    return new Endpoint { Port = port, Secret = p[1], Pid = p.Length > 2 && int.TryParse(p[2], out int pid) ? pid : 0 };
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return null;
        }

        public class RpcException : Exception { public int Code; public RpcException(int code, string m) : base(m) { Code = code; } }

        // one call; throws RpcException (aria2 said no) or WebException / IOException (not running)
        public static object Call(string method, params object[] args)
        {
            var e = ep ?? (ep = ReadEndpoint());
            if (e == null) throw new IOException("aria2 isn't running");
            return CallAt(e, method, 4000, args);
        }

        static object CallAt(Endpoint e, string method, int timeoutMs, params object[] args)
        {
            var prm = new List<object> { "token:" + e.Secret };
            prm.AddRange(args);
            string body = JsonOut.Write(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = "r", ["method"] = method, ["params"] = prm });
            var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + e.Port.ToString(CultureInfo.InvariantCulture) + "/jsonrpc");
            req.Method = "POST";
            req.ContentType = "application/json";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.Proxy = null;   // never send the secret through a system proxy
            req.KeepAlive = false;
            byte[] data = Encoding.UTF8.GetBytes(body);
            req.ContentLength = data.Length;
            string text;
            try
            {
                using (var s = req.GetRequestStream()) s.Write(data, 0, data.Length);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) text = r.ReadToEnd();
            }
            catch (WebException we) when (we.Response is HttpWebResponse hr)
            {
                // aria2 answers errors with HTTP 400 and a JSON error body
                using (var r = new StreamReader(hr.GetResponseStream(), Encoding.UTF8)) text = r.ReadToEnd();
                hr.Dispose();
            }
            var root = MiniJson.Parse(text) as Dictionary<string, object>;
            if (root == null) throw new IOException("aria2 sent something odd");
            if (root.TryGetValue("error", out var err) && err is Dictionary<string, object> ed)
                throw new RpcException((int)MiniJson.Num(ed, "code"), MiniJson.Str(ed, "message") ?? "aria2 error");
            return root.TryGetValue("result", out var res) ? res : null;
        }

        public static bool Ping()
        {
            var cached = ep;
            if (cached != null) try { CallAt(cached, "aria2.getVersion", 1500); return true; } catch (Exception hid) { Log.Hidden(hid); }
            // it may have been stopped and started again since (a new port and password): read where it is now
            var e = ReadEndpoint();
            if (e == null || cached != null && e.Port == cached.Port && e.Secret == cached.Secret) return false;
            try { CallAt(e, "aria2.getVersion", 1500); ep = e; return true; }
            catch { return false; }
        }

        // ------------------------------------------------------------ running it
        // Starts aria2 if it isn't answering. Tied to the watcher's process (--stop-with-process), so aria2 saves its
        // session and quits when Refill closes; the watcher starts it again next time and the downloads carry on.
        public static string EnsureRunning(Settings st)
        {
            if (Ping()) return null;
            if (!Installed) return "Downloads need aria2. Click Install on the Downloads page.";
            using (var m = new Mutex(false, "Local\\Refill.Aria2.v1"))
            {
                bool mine = false;
                try { mine = m.WaitOne(8000); } catch (AbandonedMutexException) { mine = true; }
                try
                {
                    ep = null;
                    if (Ping()) return null;   // another Refill process started it while we waited
                    if (!mine) return "aria2 is still starting. Try again in a moment.";   // never start a second one
                    return Start(st);
                }
                finally { if (mine) m.ReleaseMutex(); }
            }
        }

        static int FreePort()
        {
            for (int port = 16810; port < 16900; port++)
            {
                try { var l = new TcpListener(IPAddress.Loopback, port); l.Start(); l.Stop(); return port; } catch (Exception hid) { Log.Hidden(hid); }
            }
            var any = new TcpListener(IPAddress.Loopback, 0); any.Start(); int p = ((IPEndPoint)any.LocalEndpoint).Port; any.Stop(); return p;
        }

        static string NewSecret()
        {
            var b = new byte[18];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
            return string.Concat(b.Select(x => x.ToString("x2")));
        }

        static int OwnerPid()
        {
            try
            {
                if (int.TryParse(File.ReadAllText(WatcherPidFile).Trim(), out int pid))
                    using (var p = Process.GetProcessById(pid)) if (!p.HasExited) return pid;
            }
            catch (Exception hid) { Log.Hidden(hid); }
            using (var me = Process.GetCurrentProcess()) return me.Id;
        }

        // quoted for the command line; a trailing \ is doubled so it doesn't swallow the closing quote ("D:\")
        static string Q(string v) { v = (v ?? "").Replace("\"", ""); return "\"" + (v.EndsWith("\\") ? v + "\\" : v) + "\""; }

        public static List<string> StartArgs(Settings st, int port, string secret, int owner)
        {
            Directory.CreateDirectory(Dir);
            if (!File.Exists(SessionFile)) File.WriteAllText(SessionFile, "");
            File.WriteAllText(ConfFile, "rpc-secret=" + secret + "\n");
            var a = new List<string>
            {
                // the password goes in a settings file, not on the command line, where any program could read it from the process list.
                // Naming our own file also keeps aria2 from reading anyone else's aria2.conf.
                "--conf-path=" + Q(ConfFile), "--enable-rpc=true", "--rpc-listen-all=false", "--rpc-allow-origin-all=false",
                "--rpc-listen-port=" + port.ToString(CultureInfo.InvariantCulture),
                "--input-file=" + Q(SessionFile), "--save-session=" + Q(SessionFile), "--save-session-interval=15",
                "--dir=" + Q(st.DownloadDir), "--continue=false", "--auto-file-renaming=true", "--allow-overwrite=false",
                "--max-concurrent-downloads=" + Math.Max(1, Math.Min(10, st.DlAtOnce)).ToString(CultureInfo.InvariantCulture),
                "--max-connection-per-server=" + Math.Max(1, Math.Min(16, st.DlConnections)).ToString(CultureInfo.InvariantCulture),
                "--split=" + Math.Max(1, Math.Min(16, st.DlConnections)).ToString(CultureInfo.InvariantCulture), "--min-split-size=4M",
                "--max-overall-download-limit=" + Limit(st.DlLimitKB), "--file-allocation=none", "--disk-cache=16M",
                "--max-tries=5", "--retry-wait=5", "--connect-timeout=30", "--timeout=60", "--max-download-result=5000",
                "--user-agent=" + Q(DefaultAgent), "--content-disposition-default-utf8=true",
                "--seed-time=" + (st.DlSeed ? "60" : "0"), "--bt-save-metadata=false", "--follow-torrent=true",
                "--dht-file-path=" + Q(Path.Combine(Dir, "dht.dat")), "--dht-file-path6=" + Q(Path.Combine(Dir, "dht6.dat")),
                "--console-log-level=error", "--quiet=true", "--summary-interval=0",
                "--disable-ipv6=" + (OnlyV4() ? "true" : "false"),
                "--stop-with-process=" + owner.ToString(CultureInfo.InvariantCulture),
            };
            return a;
        }

        public const string DefaultAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        // this PC has an IPv4 address and no IPv6 one that leaves the house: aria2 would still try a site's IPv6 address first and fail on it
        static bool OnlyV4()
        {
            try
            {
                var mine = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => a.Address)).ToList();
                return mine.Any(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    && !mine.Any(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal && !a.IsIPv6SiteLocal && (a.GetAddressBytes()[0] & 0xE0) == 0x20);
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        public static string Limit(int kb) => kb <= 0 ? "0" : kb.ToString(CultureInfo.InvariantCulture) + "K";

        static string Start(Settings st)
        {
            try
            {
                int port = FreePort();
                string secret = NewSecret();
                int owner = OwnerPid();
                var args = StartArgs(st, port, secret, owner);
                // downloads that need a sign-in start paused, get their cookies back over RPC, then carry on
                var signedIn = DlStore.Load().Where(x => x.InAria && x.Kind != "torrent" && x.Cookie.Length > 0).ToList();
                var session = CleanSessionFile(signedIn.Select(x => x.Gid));
                try { Directory.CreateDirectory(st.DownloadDir); } catch (Exception hid) { Log.Hidden(hid); }
                var psi = new ProcessStartInfo(ExePath, string.Join(" ", args))
                {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardOutput = false, RedirectStandardError = false, WorkingDirectory = Dir,
                };
                using (var p = Process.Start(psi))
                {
                    File.WriteAllText(RpcFile, port.ToString(CultureInfo.InvariantCulture) + " " + secret + " " + p.Id.ToString(CultureInfo.InvariantCulture));
                    var e = new Endpoint { Port = port, Secret = secret, Pid = p.Id };
                    for (var waited = Stopwatch.StartNew(); waited.ElapsedMilliseconds < 10000;)   // 10 s: a busy disk or an antivirus can hold a first start a while
                    {
                        Thread.Sleep(100);
                        if (p.HasExited) return "aria2 stopped right away (exit code " + p.ExitCode + ").";
                        try { CallAt(e, "aria2.getVersion", 1000); ep = e; GiveCookies(signedIn, session); return null; } catch (Exception hid) { Log.Hidden(hid); }
                    }
                }
                return "aria2 didn't answer.";
            }
            catch (Exception ex) { Log.Write("aria2 start: " + ex.Message); return "Couldn't start aria2: " + ex.Message; }
            finally { try { File.Delete(ConfFile); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        // ------------------------------------------------------------ cookies and aria2's session file
        // aria2 writes each download's headers into session.txt as plain text, cookies included. Refill keeps its own
        // locked copy (downloads.jsonl), so the plain one is taken out whenever aria2 isn't running.
        public class SessionEntry { public string Url = ""; public bool Held; }

        // text without any cookie header. Entries whose gid is in hold are also set to start paused (Held = it wasn't already)
        public static string CleanSession(string text, ICollection<string> hold, Dictionary<string, SessionEntry> found = null)
        {
            var sb = new StringBuilder();
            var entry = new List<string>();
            void Flush()
            {
                if (entry.Count == 0) return;
                string gid = entry.FirstOrDefault(l => l.StartsWith(" gid=", StringComparison.Ordinal))?.Substring(5).Trim() ?? "";
                if (hold != null && gid.Length > 0 && hold.Contains(gid))
                {
                    bool paused = entry.Contains(" pause=true");
                    if (!paused) entry.Add(" pause=true");
                    if (found != null) found[gid] = new SessionEntry { Url = entry[0].Split('\t')[0], Held = !paused };
                }
                foreach (var l in entry) sb.Append(l).Append('\n');
                entry.Clear();
            }
            foreach (var raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;
                if (line.StartsWith(" header=Cookie:", StringComparison.OrdinalIgnoreCase)) continue;
                if (line[0] != ' ') Flush();
                entry.Add(line);
            }
            Flush();
            return sb.ToString();
        }

        // only while aria2 isn't running (else it writes the file again)
        public static Dictionary<string, SessionEntry> CleanSessionFile(IEnumerable<string> hold = null)
        {
            var found = new Dictionary<string, SessionEntry>();
            try
            {
                if (!File.Exists(SessionFile)) return found;
                string text = File.ReadAllText(SessionFile, Encoding.UTF8);
                string clean = CleanSession(text, hold == null ? null : new HashSet<string>(hold), found);
                if (clean != text) DataFile.Write(SessionFile, clean);
            }
            catch (Exception ex) { Log.Write("aria2 session: " + ex.Message); }
            return found;
        }

        // as the watcher starts: cookies left in the file by a crash or by Windows shutting down
        public static void CleanSessionIfStopped()
        {
            var e = ReadEndpoint();
            if (e != null && e.Pid > 0)
                try { using (var p = Process.GetProcessById(e.Pid)) if (p.ProcessName.IndexOf("aria2", StringComparison.OrdinalIgnoreCase) >= 0) return; }
                catch (Exception hid) { Log.Hidden(hid); }   // no such process: it isn't running
            CleanSessionFile();
        }

        static void GiveCookies(List<DlItem> items, Dictionary<string, SessionEntry> session)
        {
            foreach (var it in items)
            {
                if (!session.TryGetValue(it.Gid, out var entry)) continue;
                // an entry that points at another site (where a redirect led) gets none
                if (SiteCookies.Allowed(it.Url, entry.Url))
                    try { Call("aria2.changeOption", it.Gid, new Dictionary<string, object> { ["header"] = new List<object> { "Cookie: " + Downloads.OneLine(it.Cookie) } }); }
                    catch (Exception ex) { Log.Write("aria2 cookies: " + ex.Message); }
                // held here, or left held by a start that failed (his own paused ones say "paused" in the list)
                if (entry.Held || it.State != "paused") try { Call("aria2.unpause", it.Gid); } catch (Exception ex) { Log.Write("aria2 resume: " + ex.Message); }
            }
        }

        // aria2 writes its queue down every 15 seconds. One just added is written within a second or so (many at once: once),
        // so a crash or a power cut right after doesn't lose it
        static Timer saveSoon;
        static readonly object saveGate = new object();
        public static void SaveSoon()
        {
            lock (saveGate)
            {
                if (saveSoon == null) saveSoon = new Timer(_ => { try { Call("aria2.saveSession"); } catch (Exception hid) { Log.Hidden(hid); } });
                saveSoon.Change(1200, Timeout.Infinite);
            }
        }

        // the watcher closing (Refill's Exit, Minibar's Stop): aria2 saves its queue and quits
        public static void Shutdown()
        {
            try
            {
                if (!Ping()) return;
                Call("aria2.saveSession");
                int pid = ep?.Pid ?? 0;
                Call("aria2.forceShutdown");   // the session is saved, so no need to wait for open connections to close
                for (int i = 0; i < 30 && Ping(); i++) Thread.Sleep(100);
                // it writes the session once more on its way out: clean it after that
                try { if (pid > 0) using (var p = Process.GetProcessById(pid)) p.WaitForExit(3000); } catch (ArgumentException) { }
                CleanSessionFile();
            }
            catch (Exception hid) { Log.Hidden(hid); }
            ep = null;
        }

        // "Slow down while a game is full screen" (off by default): the overall limit drops to DlGameKB and comes back after
        static bool throttled;
        public static bool Throttled => throttled;
        public static Func<bool> FullScreen = Native.SomethingFullScreen;
        public static int EffectiveKB(Settings st) => !throttled ? st.DlLimitKB : st.DlLimitKB > 0 ? Math.Min(st.DlLimitKB, st.DlGameKB) : st.DlGameKB;

        // true when it changed (so the page can say so)
        public static bool GameCheck(Settings st)
        {
            bool want = st.DlGameThrottle && FullScreen();
            if (want == throttled) return false;
            throttled = want;
            try { if (Ping()) Call("aria2.changeGlobalOption", new Dictionary<string, object> { ["max-overall-download-limit"] = Limit(EffectiveKB(st)) }); }
            catch (Exception ex) { Log.Write("aria2 game limit: " + ex.Message); }
            Log.Write(want ? "a game is full screen: downloads slowed to " + st.DlGameKB + " KB/s" : "game closed: downloads back to full speed");
            return true;
        }
        public static void ResetThrottleForTest() => throttled = false;

        // global options that change live (Settings, the Downloads page's speed menu)
        public static void ApplyGlobal(Settings st)
        {
            try
            {
                if (!Ping()) return;
                Call("aria2.changeGlobalOption", new Dictionary<string, object>
                {
                    ["max-overall-download-limit"] = Limit(EffectiveKB(st)),
                    ["max-concurrent-downloads"] = Math.Max(1, Math.Min(10, st.DlAtOnce)).ToString(CultureInfo.InvariantCulture),
                    ["seed-time"] = st.DlSeed ? "60" : "0",
                });
            }
            catch (Exception ex) { Log.Write("aria2 options: " + ex.Message); }
        }

        // ------------------------------------------------------------ Install: download the pinned zip, check its hash, unzip aria2c.exe
        public static string Install(Action<string> progress = null)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "refill-aria2-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(tmp);
                string zip = Path.Combine(tmp, "aria2.zip");
                progress?.Invoke("Downloading aria2…");
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception hid) { Log.Hidden(hid); }
                var req = (HttpWebRequest)WebRequest.Create(ZipUrl);
                req.UserAgent = "Refill";
                req.Timeout = 30000;
                req.AllowAutoRedirect = true;
                using (var resp = req.GetResponse())
                using (var src = resp.GetResponseStream())
                using (var dst = File.Create(zip)) src.CopyTo(dst);
                string hash;
                using (var sha = SHA256.Create()) using (var f = File.OpenRead(zip)) hash = string.Concat(sha.ComputeHash(f).Select(b => b.ToString("x2")));
                if (!string.Equals(hash, ZipSha256, StringComparison.OrdinalIgnoreCase))
                    return "The aria2 download didn't match the expected file, so Refill didn't use it.";
                progress?.Invoke("Unpacking…");
                string outDir = Path.Combine(tmp, "x");
                Directory.CreateDirectory(outDir);
                // Windows 10+ tar.exe unpacks zips; PowerShell as a fallback (no System.IO.Compression: Mono's differs)
                if (!RunHidden("tar.exe", "-xf \"" + zip + "\" -C \"" + outDir + "\"") || !Directory.EnumerateFiles(outDir, "aria2c.exe", SearchOption.AllDirectories).Any())
                    RunHidden("powershell.exe", EnginePacks.UnzipArgs(zip, outDir));
                string exe = Directory.EnumerateFiles(outDir, "aria2c.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (exe == null) return "Couldn't unpack aria2.";
                Directory.CreateDirectory(Dir);
                string target = Path.Combine(Dir, "aria2c.exe");
                if (File.Exists(target)) File.Delete(target);
                File.Move(exe, target);
                foreach (var name in new[] { "COPYING", "AUTHORS", "README.html", "LICENSE.OpenSSL" })
                {
                    string extra = Directory.EnumerateFiles(outDir, name, SearchOption.AllDirectories).FirstOrDefault();
                    if (extra != null) try { File.Copy(extra, Path.Combine(Dir, name), true); } catch (Exception hid) { Log.Hidden(hid); }
                }
                return null;
            }
            catch (Exception ex) { Log.Write("aria2 install: " + ex.Message); return "Couldn't install aria2: " + ex.Message; }
            finally { try { Directory.Delete(tmp, true); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        static bool RunHidden(string exe, string args)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(EnginePacks.SystemTool(exe), args) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden }))
                {
                    if (!p.WaitForExit(120000)) { try { p.Kill(); } catch (Exception hid) { Log.Hidden(hid); } return false; }
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }
    }
}
