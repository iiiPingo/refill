using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Refill;

// Sign-in cookies stay on their own site, the Claude hook-up's limits, the browser's time limit, and the small tightening.
// Part of the downloads section: AppData is already a temp folder there.
static partial class Test
{
    // a tiny site on one loopback address: path -> where it redirects to (else one small file). Remembers each request's cookies.
    sealed class TinySite : IDisposable
    {
        readonly TcpListener listener;
        public readonly string Root;
        public readonly Dictionary<string, string> Moves = new Dictionary<string, string>();
        public readonly List<(string path, string cookie)> Seen = new List<(string, string)>();
        public readonly HashSet<string> Refuses = new HashSet<string>();

        public TinySite(string address)
        {
            listener = new TcpListener(IPAddress.Parse(address), 0);
            listener.Start();
            Root = "http://" + address + ":" + ((IPEndPoint)listener.LocalEndpoint).Port;
            new Thread(() =>
            {
                while (true)
                {
                    TcpClient c;
                    try { c = listener.AcceptTcpClient(); } catch { return; }
                    ThreadPool.QueueUserWorkItem(_ => Serve(c));
                }
            }) { IsBackground = true }.Start();
        }

        void Serve(TcpClient c)
        {
            using (c)
                try
                {
                    var s = c.GetStream();
                    var req = Http.Read(s);
                    if (req == null) return;
                    lock (Seen) Seen.Add((req.Path, req.Header("cookie")));
                    string to = null;
                    string head = Refuses.Contains(req.Path) ? "HTTP/1.1 405 Method Not Allowed\r\nContent-Length: 0\r\n"
                        : Moves.TryGetValue(req.Path, out to)
                        ? "HTTP/1.1 302 Found\r\nLocation: " + to + "\r\nContent-Length: 0\r\n"
                        : "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: 4\r\n";
                    var bytes = Encoding.ASCII.GetBytes(head + "Connection: close\r\n\r\n" + (to == null && req.Method != "HEAD" ? "data" : ""));
                    s.Write(bytes, 0, bytes.Length);
                }
                catch { }
        }

        public List<string> CookiesAt(string path) { lock (Seen) return Seen.Where(x => x.path == path).Select(x => x.cookie).ToList(); }
        public void Forget() { lock (Seen) Seen.Clear(); }
        public void Dispose() { try { listener.Stop(); } catch { } }
    }

    static void DlSafety(string r)
    {
        // ---- which addresses may be sent a site's cookies
        Check(SiteCookies.Allowed("https://files.uni.test/a", "https://uni.test/b"), "cookies: the same site");
        Check(!SiteCookies.Allowed("https://uni.test/a", "https://cdn.other.test/b"), "cookies: never another site");
        Check(!SiteCookies.Allowed("https://uni.test/a", "http://uni.test/a"), "cookies: never down from https to plain http");
        Check(SiteCookies.Allowed("http://uni.test/a", "https://uni.test/a") && !SiteCookies.Allowed("https://uni.test/a", "ftp://uni.test/a"), "cookies: up to https is fine, other kinds of link aren't");

        using (var home = new TinySite("127.0.0.1"))
        using (var away = new TinySite("127.0.0.2"))
        {
            home.Moves["/stay"] = "/file";
            home.Moves["/leave"] = away.Root + "/file?sig=a%2Bb";
            home.Moves["/twice"] = "/leave";

            // ---- what aria2 is given
            var t = SiteCookies.ForAria(home.Root + "/stay", "s=1", "", "");
            Check(t.url == home.Root + "/stay" && t.cookie == "s=1", "cookies: a link that stays on its site keeps them", t.url + " " + t.cookie);
            t = SiteCookies.ForAria(home.Root + "/leave", "s=1", "", "");
            Check(t.url == away.Root + "/file?sig=a%2Bb" && t.cookie == "", "cookies: a link that leads elsewhere is handed over as that address, without them", t.url + " " + t.cookie);
            t = SiteCookies.ForAria(home.Root + "/twice", "s=1", "", "");
            Check(t.url == away.Root + "/file?sig=a%2Bb" && t.cookie == "" && away.Seen.Count == 0, "cookies: found after two hops, and the other site is never asked", t.url);
            var stayed = new HashSet<string>(StringComparer.Ordinal);
            SiteCookies.ForAria(home.Root + "/pics/1.jpg", "s=1", "", "", stayed);
            SiteCookies.ForAria(home.Root + "/pics/2.jpg", "s=1", "", "", stayed);
            Check(home.CookiesAt("/pics/1.jpg").Count == 1 && home.CookiesAt("/pics/2.jpg").Count == 0, "cookies: a gallery's folder is asked about once");
            home.Forget();
            t = SiteCookies.ForAria(home.Root + "/stay", "", "", "");
            Check(t.cookie == "" && home.Seen.Count == 0, "cookies: no cookies, nothing asked first");

            // ---- Refill's own requests (the size check, .torrent files)
            using (var res = SiteCookies.Open(home.Root + "/twice", "s=1", req => req.Timeout = 5000))
                Check(res.StatusCode == HttpStatusCode.OK, "cookies: redirects still followed");
            Check(home.CookiesAt("/twice").SequenceEqual(new[] { "s=1" }) && home.CookiesAt("/leave").SequenceEqual(new[] { "s=1" }) && away.CookiesAt("/file").SequenceEqual(new[] { "" }),
                "cookies: sent on their own site, left behind on the next", string.Join("|", home.Seen.Select(x => x.path + "=" + x.cookie)) + " | " + string.Join("|", away.Seen.Select(x => x.cookie)));
            var torrent = new DlItem { Kind = "torrent", Url = home.Root + "/x.torrent", Cookie = "s=1" };
            Check(Downloads.CookieTarget(torrent).cookie == "", "cookies: a torrent never carries them to trackers");
        }

        // ---- aria2's session file
        string session = "http://a.test/x\n gid=aaaa\n header=Cookie: s=SECRET\n dir=/d\nhttp://b.test/y\n gid=bbbb\n pause=true\n header=Cookie: t=SECRET\n header=X-Other: 1\n";
        var found = new Dictionary<string, Aria2.SessionEntry>();
        string clean = Aria2.CleanSession(session, new[] { "aaaa", "bbbb" }, found);
        Check(!clean.Contains("SECRET") && clean.Contains("X-Other: 1") && clean.Contains("http://a.test/x\n gid=aaaa\n dir=/d\n pause=true\n"), "session: cookies taken out, the entry waits for them", clean);
        Check(found["aaaa"].Held && !found["bbbb"].Held && found["aaaa"].Url == "http://a.test/x", "session: one he had paused stays paused");
        Check(Aria2.CleanSession(clean, null) == clean && !Aria2.CleanSession(session, null).Contains("SECRET"), "session: cleaning without a hold only removes cookies");

        DlSafetyAria(r);

        // ---- the Claude hook-up
        var st = new Settings { DlFolder = Path.Combine(r, "claude-dl"), FilesRoot = Path.Combine(r, "claude-files"), DlToken = "pair-123", DlBrowser = true };
        Check(ClaudeGuard.FolderAllowed(st, st.DlFolder) && ClaudeGuard.FolderAllowed(st, st.FilesRoot), "Claude: the download folder and the Refill folder");
        Check(!ClaudeGuard.FolderAllowed(st, Path.Combine(r, "elsewhere")) && !ClaudeGuard.FolderAllowed(st, st.DlFolder + "-other"), "Claude: nowhere else");
        Check(!ClaudeGuard.FolderAllowed(st, Path.Combine(st.DlFolder, "..", "elsewhere")), "Claude: .. can't climb out");
        Check(!ClaudeGuard.FolderAllowed(new Settings { DlFolder = Path.GetDirectoryName(Paths.DataDir) }, Paths.DataDir), "Claude: never Refill's own data folder");
        Check(new[] { "a.exe", "A.PS1", "x.lnk", "run.bat. ", "v.pdf.scr" }.All(ClaudeGuard.IsProgram) && !new[] { "a.zip", "movie.mkv", "exe", "linux.iso", "" }.Any(ClaudeGuard.IsProgram), "Claude: what counts as a program");
        Check(ClaudeGuard.IsProgramLink("https://a.test/dl/setup.exe?t=1") && !ClaudeGuard.IsProgramLink("https://example.com") && !ClaudeGuard.IsProgramLink("https://example.com/"), "Claude: a .com site isn't a .com program");
        var no = Downloads.Add(st, new DlRequest { Url = "https://a.test/setup.exe", NoPrograms = true });
        var no2 = Downloads.Add(st, new DlRequest { Url = "https://a.test/get?id=1", Name = "tool.msi", NoPrograms = true });
        Check(no.Error == ClaudeGuard.NoProgramsText && no2.Error == ClaudeGuard.NoProgramsText, "Claude: a program link or name is refused", no.Error + " / " + no2.Error);
        Directory.CreateDirectory(st.DlFolder);
        string prog = Path.Combine(st.DlFolder, "got.exe"); File.WriteAllText(prog, "MZ");
        var landed = new DlItem { Id = "c1", NoPrograms = true, State = "done", Path = prog, Name = "got.exe" };
        Check(ClaudeGuard.Block(landed) && !File.Exists(prog) && File.Exists(prog + ".blocked") && landed.State == "error", "Claude: a program that arrives anyway is renamed and shown as failed", landed.Path);
        Check(DlItem.Unpack(landed.Pack()).NoPrograms, "Claude: the limit is remembered in the list");
        string mine = Path.Combine(st.DlFolder, "mine.exe"); File.WriteAllText(mine, "MZ");
        Check(!ClaudeGuard.Block(new DlItem { Path = mine }) && File.Exists(mine), "Claude: his own downloads are untouched");

        // ---- the browser only holds its download so long
        if (File.Exists(DlStore.FilePath)) File.Delete(DlStore.FilePath);
        Downloads.EnsureAriaHook = _ => null;
        Downloads.AriaAddHook = (it, paused) => "gid-late";
        try
        {
            var ext = "chrome-extension://abcdefgh";
            var res = LocalApi.Handle(Req("POST", "/add", "{\"url\":\"https://a.test/late.zip\",\"wait\":100}", origin: ext, token: "pair-123"), st);
            Check(res.body.Contains("\"ok\":false") && res.body.Contains("too long") && DlStore.Load().Count == 0, "browser: an answer too late to matter adds nothing", res.body);
            res = LocalApi.Handle(Req("POST", "/add", "{\"url\":\"https://a.test/intime.zip\",\"wait\":60000}", origin: ext, token: "pair-123"), st);
            Check(res.body.Contains("\"ok\":true") && DlStore.Load().Count == 1, "browser: in time, it's added", res.body);
        }
        finally { Downloads.EnsureAriaHook = null; Downloads.AriaAddHook = null; if (File.Exists(DlStore.FilePath)) File.Delete(DlStore.FilePath); }

        // ---- small tightening
        Check(OpenWith.SafeArgs(new[] { "magnet:?xt=urn:btih:a", "--exit", "--convert" }).SequenceEqual(new[] { "magnet:?xt=urn:btih:a" }), "magnet: its text can't add switches");
        Check(OpenWith.SafeArgs(new[] { "--pause", "30" }).SequenceEqual(new[] { "--pause", "30" }) && OpenWith.SafeArgs(new[] { "--convert", "a.png" }).Length == 2, "magnet: Refill's own switches still work");
        string ck = VideoGrab.WriteCookies("a=1", "https://x.com/v"), ck2 = VideoGrab.WriteCookies("a=1", "http://x.test/v");
        Check(File.ReadAllText(ck).Contains("\t/\tTRUE\t") && File.ReadAllText(ck2).Contains("\t/\tFALSE\t"), "video: the cookie file is marked secure for https");
        VideoGrab.DeleteQuiet(ck); VideoGrab.DeleteQuiet(ck2);
    }

    // with aria2 on this machine: cookies really sent, not left in its session file, and back after a restart
    static void DlSafetyAria(string r)
    {
        string aria = File.Exists("/usr/bin/aria2c") ? "/usr/bin/aria2c" : Environment.GetEnvironmentVariable("REFILL_TEST_ARIA2") ?? Environment.GetEnvironmentVariable("REFILL_ARIA2");
        if (string.IsNullOrEmpty(aria) || !File.Exists(aria)) { Console.WriteLine("  skip  aria2 isn't on this machine"); return; }
        string oldAria = Environment.GetEnvironmentVariable("REFILL_ARIA2");
        Environment.SetEnvironmentVariable("REFILL_ARIA2", aria);
        var st = new Settings { DlFolder = Path.Combine(r, "signed-in"), FilesRoot = Path.Combine(r, "Files") };
        if (File.Exists(DlStore.FilePath)) File.Delete(DlStore.FilePath);
        try
        {
            using (var home = new TinySite("127.0.0.1"))
            using (var away = new TinySite("127.0.0.2"))
            {
                home.Moves["/leave"] = away.Root + "/cdn.bin";
                Check(!string.Join(" ", Aria2.StartArgs(st, 1, "PASSWORD123", 1)).Contains("PASSWORD123"), "aria2: its password isn't on the command line");

                var left = Downloads.Add(st, new DlRequest { Url = home.Root + "/leave", Cookie = "s=SECRET" });
                Check(left.Error == null && Until(() => Item(left.Item.Id)?.State == "done", 30, st), "aria2: a redirected sign-in download finishes", left.Error ?? Item(left.Item.Id)?.Error);
                Check(away.Seen.Count > 0 && away.Seen.All(x => x.cookie == ""), "aria2: the other site never gets the cookie", string.Join("|", away.Seen.Select(x => x.cookie)));

                var wait = Downloads.Add(st, new DlRequest { Url = home.Root + "/mine.bin", Cookie = "s=SECRET", Paused = true });
                Check(wait.Error == null, "aria2: a paused sign-in download", wait.Error);
                Aria2.Shutdown();
                string saved = File.ReadAllText(Aria2.SessionFile);
                Check(saved.Contains("/mine.bin") && !saved.Contains("SECRET"), "aria2: closed, its session file holds no cookie", saved);
                home.Forget();
                string err = Downloads.Resume(st, wait.Item.Id);
                Check(err == null && Until(() => Item(wait.Item.Id)?.State == "done", 30, st), "aria2: resumed after a restart", err ?? Item(wait.Item.Id)?.Error);
                Check(home.CookiesAt("/mine.bin").Count > 0 && home.CookiesAt("/mine.bin").All(c => c == "s=SECRET"), "aria2: with its cookie back", string.Join("|", home.CookiesAt("/mine.bin")));
            }
        }
        finally
        {
            try { Aria2.Shutdown(); } catch { }
            Environment.SetEnvironmentVariable("REFILL_ARIA2", oldAria);
            if (File.Exists(DlStore.FilePath)) File.Delete(DlStore.FilePath);
        }
    }
}
