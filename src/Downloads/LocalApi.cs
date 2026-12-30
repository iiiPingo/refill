using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // The browser extension's door into Refill. Listens on 127.0.0.1 only (never the network), answers only requests that carry
    // the pairing code from Settings, and refuses anything a web page could send (an Origin that isn't an extension, or a Host
    // that isn't this PC), so a website can't add downloads.
    sealed class LocalApi
    {
        readonly Func<Settings> settings;
        TcpListener listener;
        int port;
        volatile bool stopped;
        // set by the watcher: shows the Quick Download window for a browser download and returns true when it did
        public static Func<DlRequest, bool> Ask;

        LocalApi(Func<Settings> s) { settings = s; }

        public static LocalApi Start(Func<Settings> s)
        {
            var api = new LocalApi(s);
            api.Restart(s());
            return api;
        }

        public void Restart(Settings st)
        {
            bool want = st.DlBrowser && st.DlToken.Length > 0;
            if (listener != null && (!want || port != st.DlPort)) Stop();
            if (!want || listener != null) return;
            try
            {
                port = st.DlPort;
                stopped = false;
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                BrowserExtension.FollowPort(port);   // the extension Refill saved learns the new port (it reads config.json again when it can't reach us)
                var l = listener;
                Task.Run(() => Loop(l));
            }
            catch (Exception ex) { Log.Write("browser hand-off couldn't listen on port " + port + ": " + ex.Message); listener = null; }
        }

        public void Stop()
        {
            stopped = true;
            try { listener?.Stop(); } catch (Exception hid) { Log.Hidden(hid); }
            listener = null;
        }

        internal const int MostOpen = 32;
        int open;

        // how much of a request's body is worth reading, once its first lines are known: nothing from a web page, little without the code
        internal static int BodyCap(Http.Request r, Settings st)
        {
            string origin = r.Header("origin"), host = r.Header("host");
            if (origin.Length > 0 && !origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) && !origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase)) return 0;
            if (host.Length > 0 && !LocalHost(host)) return 0;
            return SameToken(r.Header("x-refill-token"), st.DlToken) ? 4 << 20 : 64 << 10;
        }

        async Task Loop(TcpListener l)
        {
            // a port change swaps the listener: this loop ends with its own one
            while (!stopped && ReferenceEquals(l, listener))
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { return; }
                catch (InvalidOperationException) { return; }
                catch { if (stopped || !ReferenceEquals(l, listener)) { try { l.Stop(); } catch (Exception hid) { Log.Hidden(hid); } return; } await Task.Delay(200).ConfigureAwait(false); continue; }
                // a page can open any number of these: more than a browser and an app ever need are turned away
                if (Interlocked.Increment(ref open) > MostOpen) { Interlocked.Decrement(ref open); try { c.Close(); } catch (Exception hid) { Log.Hidden(hid); } continue; }
                _ = Task.Run(() => { try { Serve(c); } finally { Interlocked.Decrement(ref open); } });
            }
        }

        void Serve(TcpClient c)
        {
            using (c)
            {
                try
                {
                    c.ReceiveTimeout = 5000; c.SendTimeout = 5000;
                    var s = c.GetStream();
                    Http.Request req; var st = settings();
                    // the whole request has 15 seconds (a client sending a byte now and then can't hold a thread for hours)
                    using (new System.Threading.Timer(_ => { try { c.Close(); } catch (Exception hid) { Log.Hidden(hid); } }, null, 15000, Timeout.Infinite)) req = Http.Read(s, r => BodyCap(r, st));
                    if (req == null) return;
                    var (code, body, origin) = Handle(req, st);
                    Http.Write(s, code, body, origin);
                }
                catch (Exception ex) { Log.Write("browser hand-off: " + ex.Message); }
            }
        }

        // the Host header must be this PC itself ("127.0.0.1:17345", "localhost"), not a name that only starts like it
        // a page on a video site: yt-dlp's to download, not a file
        internal static bool IsVideoPage(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && ClipCatch.IsVideoHost(u.Host) && Downloads.LooksLikePage(url);

        public static bool LocalHost(string host)
        {
            string h = (host ?? "").Trim().ToLowerInvariant();
            int colon = h.LastIndexOf(':');
            if (colon > 0 && h.IndexOf(']') < colon && h.Substring(colon + 1).All(char.IsDigit)) h = h.Substring(0, colon);
            return h == "127.0.0.1" || h == "localhost" || h == "[::1]";
        }

        public static bool SameToken(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a.Length != b.Length) return false;
            int d = 0;
            for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }

        // 2.0.3: Settings shows whether the extension is set up, from the last time a paired extension called in
        public static string SeenFile => Path.Combine(Paths.DataDir, "extension.txt");
        static DateTime lastSeenWrite = DateTime.MinValue;
        static void Seen(string browser)
        {
            if ((DateTime.UtcNow - lastSeenWrite).TotalSeconds < 60 && File.Exists(SeenFile)) return;
            lastSeenWrite = DateTime.UtcNow;
            try { Directory.CreateDirectory(Paths.DataDir); File.WriteAllText(SeenFile, browser + "\n" + DateTime.UtcNow.Ticks); } catch (Exception hid) { Log.Hidden(hid); }
        }
        public static bool LastSeen(out string browser, out DateTime utc)
        {
            browser = ""; utc = DateTime.MinValue;
            try
            {
                var lines = File.ReadAllLines(SeenFile);
                if (lines.Length < 2 || !long.TryParse(lines[1].Trim(), out long t)) return false;
                browser = lines[0].Trim(); utc = new DateTime(t, DateTimeKind.Utc);
                return browser.Length > 0;
            }
            catch { return false; }
        }
        public static void ForgetSeenForTest() { lastSeenWrite = DateTime.MinValue; try { File.Delete(SeenFile); } catch (Exception hid) { Log.Hidden(hid); } }

        // the routing, kept apart from the socket so the tests can call it
        public static (int code, string body, string origin) Handle(Http.Request r, Settings st)
        {
            string origin = r.Header("origin");
            bool fromExtension = origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) || origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase);
            string allow = fromExtension ? origin : null;
            string Err(string m) => JsonOut.Write(new Dictionary<string, object> { ["ok"] = false, ["error"] = m });

            // a web page's request carries its own Origin, and DNS tricks show up as a foreign Host: both are turned away
            if (origin.Length > 0 && !fromExtension) return (403, Err("Not allowed."), null);
            string host = r.Header("host").ToLowerInvariant();
            if (host.Length > 0 && !LocalHost(host)) return (403, Err("Not allowed."), null);
            if (r.Method == "OPTIONS") return (204, "", allow);

            if (r.Path == "/ping")
            {
                bool paired = SameToken(r.Header("x-refill-token"), st.DlToken);
                var pong = new Dictionary<string, object> { ["app"] = "Refill", ["ok"] = true, ["paired"] = paired };
                // what the browser keeps (only for the paired extension)
                if (paired)
                {
                    Seen(Downloads.BrowserName(r.Header("x-refill-browser"), r.Header("user-agent")));
                    pong["skip"] = st.DlSkipSites.Cast<object>().ToList(); pong["under"] = st.DlChromeUnderMB;
                    // the popup wears the app's own look: its theme and accent
                    pong["theme"] = st.Theme == "oled" ? "oled" : "dark";
                    pong["accent"] = st.Accent.Length > 0 && Theme.TryHex(st.Accent, out var ac) ? Theme.Hex(ac) : Theme.Hex(Theme.DefaultAccent);
                }
                return (200, JsonOut.Write(pong), allow);
            }

            if (!st.DlBrowser) return (403, Err("Browser downloads are turned off in Refill's Settings."), allow);
            if (!SameToken(r.Header("x-refill-token"), st.DlToken)) return (401, Err("Wrong pairing code. Copy it again from Refill > Settings > Downloads."), allow);

            if (r.Path == "/add" && r.Method == "POST")
            {
                Seen(Downloads.BrowserName(null, r.Header("user-agent")));
                if (!(MiniJson.Parse(r.Body) is Dictionary<string, object> o)) return (400, Err("Bad request."), allow);
                // wait: how long the browser holds its download for this answer. Later than that it has carried on by
                // itself, so adding it here too would download the file twice
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double wait = MiniJson.Num(o, "wait");
                bool Late() => wait > 0 && clock.ElapsedMilliseconds > wait - 750;
                const string TooSlow = "Refill took too long, so the browser kept this download.";
                var req = new DlRequest
                {
                    Url = MiniJson.Str(o, "url") ?? "", Name = MiniJson.Str(o, "name") ?? "", Referer = MiniJson.Str(o, "referer") ?? "",
                    Cookie = MiniJson.Str(o, "cookie") ?? "", Agent = MiniJson.Str(o, "agent") ?? "", Title = MiniJson.Str(o, "title") ?? "",
                    Mode = MiniJson.Str(o, "mode") ?? "auto", Source = Downloads.BrowserName(MiniJson.Str(o, "browser"), MiniJson.Str(o, "agent")),
                };
                if (req.Mode != "auto" && req.Mode != "file" && req.Mode != "gallery" && req.Mode != "torrent" && req.Mode != "video") req.Mode = "auto";
                req.Quality = MiniJson.Str(o, "quality") ?? "";
                // a video page handed over by the browser (with its sign-in): Refill's own video download, unless Settings sends them to Pour
                if (req.Mode == "auto" && st.VideoLinks == "refill" && IsVideoPage(req.Url)) req.Mode = "video";
                if (req.Mode == "video" && req.Quality.Length == 0) req.Quality = VideoQ.Norm(st.VideoQuality);
                var imgs = MiniJson.Arr(o, "images");
                if (imgs != null) req.Images = imgs.OfType<string>().ToList();
                if (req.Mode == "gallery" && req.Url.Length == 0 && req.Images.Count > 0) req.Url = req.Images[0];
                double size = MiniJson.Num(o, "size");
                if (size > 0) req.SizeHint = (long)size;
                // a site or size he leaves to the browser: it carries on with the download itself, no error badge
                if (req.Mode != "gallery" && BrowserKeeps.Keeps(st, req.Url, req.Referer, req.SizeHint))
                    return (200, JsonOut.Write(new Dictionary<string, object> { ["ok"] = false, ["keep"] = true, ["error"] = "" }), allow);
                if ((req.Mode == "auto" || req.Mode == "file") && Downloads.SiteRefuses(req))
                    return (200, JsonOut.Write(new Dictionary<string, object> { ["ok"] = false, ["keep"] = true, ["error"] = "" }), allow);
                // the Quick Download window asks where it goes; the browser can let go of it either way
                if (Late()) return (200, Err(TooSlow), allow);
                if (QuickDl.Worth(st, req) && Ask != null && Ask(req))
                    return (200, JsonOut.Write(new Dictionary<string, object> { ["ok"] = true, ["id"] = "", ["name"] = QuickDl.StartName(req), ["note"] = "Waiting in Refill's Quick Download window.", ["asking"] = true }), allow);
                var res = Downloads.Add(st, req);
                if (res.Error != null) return (200, Err(res.Error), allow);
                if (Late() && !res.Duplicate && res.Item.Kind != "qbit")   // qBittorrent can't be called back
                {
                    Downloads.Cancel(res.Item.Id);
                    return (200, Err(TooSlow), allow);
                }
                // a video job with no engine yet waits in the list with "Get the engine": the browser says so, or nothing would seem to happen
                bool needs = res.Item.Kind == "video" && (!VideoGrab.Ready || EnginePacks.Find(Eng.Ffmpeg) == null);
                return (200, JsonOut.Write(new Dictionary<string, object> { ["ok"] = true, ["id"] = res.Item.Id, ["name"] = res.Item.Name, ["note"] = needs ? "Waiting in Refill: open it and pick Get the engine." : res.Note ?? "", ["needs"] = needs, ["duplicate"] = res.Duplicate }), allow);
            }

            if (r.Path == "/list" && r.Method == "GET")
            {
                var items = DlStore.Load().OrderByDescending(x => x.Added).Take(50).Select(x => (object)new Dictionary<string, object>
                {
                    ["id"] = x.Id, ["name"] = x.Name, ["state"] = x.State, ["size"] = x.Size, ["have"] = x.Have, ["status"] = Downloads.Describe(x),
                }).ToList();
                return (200, JsonOut.Write(new Dictionary<string, object> { ["ok"] = true, ["items"] = items }), allow);
            }
            return (404, Err("Not found."), allow);
        }
    }

    // just enough HTTP/1.1 for one request per connection
    static class Http
    {
        public class Request
        {
            public string Method = "", Path = "", Body = "";
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Header(string n) => Headers.TryGetValue(n, out var v) ? v : "";
        }

        // most: how long a body may be, asked once the first lines are read. A longer one is left unread
        public static Request Read(Stream s, Func<Request, int> most = null)
        {
            var head = new MemoryStream();
            int b, state = 0;
            while (state < 4 && (b = s.ReadByte()) >= 0)
            {
                head.WriteByte((byte)b);
                if (head.Length > 32768) return null;
                state = (b == '\r' && (state == 0 || state == 2)) ? state + 1 : (b == '\n' && (state == 1 || state == 3)) ? state + 1 : 0;
            }
            if (state < 4) return null;
            var lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length < 2) return null;
            var r = new Request { Method = first[0].ToUpperInvariant(), Path = first[1].Split('?')[0] };
            foreach (var line in lines.Skip(1))
            {
                int c = line.IndexOf(':');
                if (c > 0) r.Headers[line.Substring(0, c).Trim()] = line.Substring(c + 1).Trim();
            }
            if (int.TryParse(r.Header("content-length"), out int len) && len > 0)
            {
                if (len > 4 * 1024 * 1024) return null;
                if (most != null && len > most(r)) return r;
                var buf = new byte[len];
                int got = 0;
                while (got < len) { int n = s.Read(buf, got, len - got); if (n <= 0) break; got += n; }
                r.Body = Encoding.UTF8.GetString(buf, 0, got);
            }
            return r;
        }

        public static void Write(Stream s, int code, string body, string allowOrigin)
        {
            string reason = code == 200 ? "OK" : code == 204 ? "No Content" : code == 400 ? "Bad Request" : code == 401 ? "Unauthorized" : code == 403 ? "Forbidden" : "Not Found";
            var bytes = Encoding.UTF8.GetBytes(body ?? "");
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(code).Append(' ').Append(reason).Append("\r\n");
            sb.Append("Content-Type: application/json; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\n");
            if (allowOrigin != null)
                sb.Append("Access-Control-Allow-Origin: ").Append(allowOrigin).Append("\r\nAccess-Control-Allow-Headers: content-type, x-refill-token\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\nVary: Origin\r\n");
            sb.Append("Content-Length: ").Append(bytes.Length).Append("\r\n\r\n");
            var h = Encoding.ASCII.GetBytes(sb.ToString());
            s.Write(h, 0, h.Length);
            s.Write(bytes, 0, bytes.Length);
            s.Flush();
        }
    }
}
