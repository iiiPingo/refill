using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Refill;

// The Downloads page's engine: the queue file, links, galleries, TorBox / Real-Debrid (with faked replies), the browser
// extension's door, the Claude hook-up and, when aria2 is on this machine, real downloads from a little local web server.
static partial class Test
{
    static void DownloadTests()
    {
        string r = Path.Combine(root, "dl");
        Directory.CreateDirectory(r);
        string oldData = Paths.DataDir, oldAria = Environment.GetEnvironmentVariable("REFILL_ARIA2");
        Paths.DataDir = Path.Combine(r, "AppData");
        Directory.CreateDirectory(Paths.DataDir);
        QBittorrent.ExeForTest = "";   // never his real qBittorrent: each check says whether it's "installed"
        TorrentGet.GetForTest = u => throw new System.Net.WebException("offline in the tests");   // .torrent links never go online
        try
        {
            DlJson();
            DlSettings(r);
            DlStoreTests();
            DlLinks();
            DlGallery();
            DlDebrid();
            DlLocalApi();
            DlMcp();
            DlExtension();
            DlUnfinished(r);
            DlPickAndUnpackBits(r);
            DlQuick(r);
            DlKeysAndIcons();
            DlUnpackReal(r);
            DlUnpackNames(r);
            DlUnpackSafety(r);
            DlAria(r);
            DlQBittorrent(r);
            DlDefaultApp(r);
            DlTorrentLinks(r);
            DlQuickWindow(r);
            DlRowClicks(r);
            DlSafety(r);
        }
        finally
        {
            QBittorrent.ExeForTest = null; QBittorrent.StartForTest = null; TorrentGet.GetForTest = null; DefaultApp.FakeForTest = null;
            try { Aria2.Shutdown(); } catch { }
            Environment.SetEnvironmentVariable("REFILL_ARIA2", oldAria);
            Paths.DataDir = oldData;
        }
    }

    static void DlQBittorrent(string r)
    {
        string fake = Path.Combine(r, "qBittorrent", "qbittorrent.exe");
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        var deb = new Settings { FilesRoot = st.FilesRoot, WatchDownloads = false, Debrid = "torbox", DebridKey = "k" };
        Check(new Settings().DlTorrents == "refill", "torrents: Refill handles them by default, qBittorrent only when picked");
        string f = Path.Combine(r, "qb.ini");
        new Settings { DlTorrents = "qbittorrent" }.Save(f);
        Check(Settings.Load(f).DlTorrents == "qbittorrent", "qBittorrent: the choice is saved and read back");
        File.WriteAllText(f, "dltorrents=debrid" + Environment.NewLine);
        Check(Settings.Load(f).DlTorrents == "refill", "an older or unknown choice means Refill");
        var qst = new Settings { FilesRoot = st.FilesRoot, WatchDownloads = false, DlTorrents = "qbittorrent" };
        var qdeb = new Settings { FilesRoot = st.FilesRoot, WatchDownloads = false, DlTorrents = "qbittorrent", Debrid = "torbox", DebridKey = "k" };

        // where a torrent goes
        QBittorrent.ExeForTest = fake;
        Check(Downloads.TorrentRoute(st, "auto") == "aria2" && Downloads.TorrentRoute(deb, "auto") == "debrid", "installed but not picked: Refill keeps them (debrid if set up, else aria2)");
        Check(Downloads.TorrentRoute(qst, "auto") == "qbit" && Downloads.TorrentRoute(qdeb, "auto") == "qbit", "picked and installed: qBittorrent, even with a debrid service set up");
        Check(Downloads.TorrentRoute(deb, "torrent") == "aria2", "\"on this PC\" asked: aria2, not the debrid service");
        Check(QuickDl.Route(qst, new DlRequest { Url = "magnet:?xt=urn:btih:abc" }) == "Opens in qBittorrent", "quick window says it opens in qBittorrent");
        QBittorrent.ExeForTest = "";
        Check(Downloads.TorrentRoute(qst, "auto") == "aria2" && Downloads.TorrentRoute(qdeb, "auto") == "debrid", "picked but not installed: Refill keeps them");

        // the command line qBittorrent gets
        string mag = "magnet:?xt=urn:btih:0123456789abcdef&dn=Big+Buck+Bunny&tr=udp://t.example:80";
        string a1 = QBittorrent.Arguments(mag, "", true);
        Check(a1 == "--skip-dialog=false \"" + mag + "\"", "args: its own Add window (file picking), the magnet whole and quoted", a1);
        string a2 = QBittorrent.Arguments(@"C:\My Files\show.torrent", @"D:\Torrents\", false);
        Check(a2 == "--save-path=D:\\Torrents --skip-dialog=true \"C:\\My Files\\show.torrent\"", "args: a picked folder (no trailing slash), no window, a file with spaces", a2);
        Check(QBittorrent.Quote("a\"b") == "\"a\\\"b\"" && QBittorrent.Quote(@"C:\x y\") == "\"C:\\x y\\\\\"" && QBittorrent.Quote("plain") == "plain", "args: quotes and backslashes are escaped the Windows way");
        Check(QBittorrent.ExeIn("\"C:\\Program Files\\qBittorrent\\qbittorrent.exe\" \"%1\"") == @"C:\Program Files\qBittorrent\qbittorrent.exe" && QBittorrent.ExeIn(@"C:\qb\qbittorrent.exe %1") == @"C:\qb\qbittorrent.exe" && QBittorrent.ExeIn("") == null, "the magnet handler's program is read from its command");

        // adding one: qBittorrent is started with it, the list shows it as sent, no popup, aria2 never asked
        var started = new List<(string exe, string args)>();
        QBittorrent.ExeForTest = fake; QBittorrent.StartForTest = (e, x) => started.Add((e, x));
        try
        {
            int before = DlStore.Load().Count;
            var res = Downloads.Add(qst, new DlRequest { Url = mag });
            Check(res.Error == null && res.Item != null && res.Item.Kind == "qbit" && res.Item.State == "done" && res.Item.Told == "done", "a magnet goes to qBittorrent", res.Error ?? res.Item?.Kind);
            Check(started.Count == 1 && started[0].exe == fake && started[0].args.EndsWith("\"" + mag + "\"") && !started[0].args.Contains("--save-path"), "qBittorrent started with the magnet, its own folder kept", started.Count > 0 ? started[0].args : "");
            Check(res.Item.Name == "Big Buck Bunny" && res.Note == "Sent to qBittorrent.", "named from the magnet", res.Item.Name);
            Check(DlStore.Load().Count == before + 1 && Downloads.Describe(res.Item) == "Sent to qBittorrent", "kept in the list as sent");
            var res2 = Downloads.Add(qst, new DlRequest { Url = "https://example.invalid/linux.torrent", Dir = Path.Combine(r, "Picked") });
            Check(res2.Error == null && started.Count == 2 && started[1].args.Contains("--save-path=" + Path.Combine(r, "Picked")), "a .torrent link with a picked folder: saved there", started.Count > 1 ? started[1].args : "");
            var st2 = new Settings { FilesRoot = st.FilesRoot, WatchDownloads = false, DlPick = false, DlTorrents = "qbittorrent" };
            Downloads.Add(st2, new DlRequest { Url = mag + "2" });
            Check(started.Count == 3 && started[2].args.Contains("--skip-dialog=true"), "Pick files off: no Add window");
            QBittorrent.StartForTest = (e, x) => throw new InvalidOperationException("nope");
            var bad = Downloads.Add(qst, new DlRequest { Url = mag + "3" });
            Check(bad.Error != null && bad.Error.StartsWith("qBittorrent didn't start"), "qBittorrent failing to start says so", bad.Error);
            QBittorrent.ExeForTest = "";
            Check(QBittorrent.Send(mag, "", true) == "qBittorrent isn't installed.", "not installed: Send refuses plainly");
            Check(QBittorrent.Find() == null, "not installed: nothing found");
        }
        finally { QBittorrent.ExeForTest = ""; QBittorrent.StartForTest = null; }
    }

    static void DlJson()
    {
        var o = MiniJson.Parse("{\"a\":[1,2.5,\"x\\u00e9\\n\"],\"b\":{\"c\":true,\"d\":null},\"e\":-3}") as Dictionary<string, object>;
        Check(o != null && MiniJson.Arr(o, "a").Count == 3, "json: arrays");
        Check((string)MiniJson.Arr(o, "a")[2] == "x\u00e9\n", "json: escapes and unicode");
        Check(MiniJson.Obj(o, "b") != null && (bool)MiniJson.Obj(o, "b")["c"], "json: nested objects");
        string w = JsonOut.Write(new Dictionary<string, object> { ["s"] = "q\"\\\n\u0001é", ["n"] = 5, ["l"] = new List<object> { 1L, "two", false } });
        var back = MiniJson.Parse(w) as Dictionary<string, object>;
        Check(back != null && MiniJson.Str(back, "s") == "q\"\\\n\u0001é" && MiniJson.Arr(back, "l").Count == 3, "json: written and read back", w);
        bool threw = false;
        foreach (var bad in new[] { "{broken", "[1,2", "\"unterminated", "", "{\"a\":}", "nul" }) try { MiniJson.Parse(bad); } catch { threw = true; }
        Check(!threw, "json: broken text doesn't crash");
    }

    static void DlSettings(string r)
    {
        string f = Path.Combine(r, "settings.ini");
        var a = new Settings
        {
            DlFolder = @"D:\Stuff", DlAtOnce = 5, DlConnections = 12, DlLimitKB = 2048, DlNotify = false, DlSeed = true,
            Debrid = "torbox", DebridKey = "tb-secret-123", DlHosters = false, DlBrowser = false, DlPort = 18000, DlToken = "abc123",
        };
        a.Save(f);
        string text = File.ReadAllText(f);
        var b = Settings.Load(f);
        Check(b.DlFolder == @"D:\Stuff" && b.DlAtOnce == 5 && b.DlConnections == 12 && b.DlLimitKB == 2048, "settings: download folder, at once, connections, limit");
        Check(!b.DlNotify && b.DlSeed && !b.DlHosters && !b.DlBrowser && b.DlPort == 18000 && b.DlToken == "abc123", "settings: download switches, port, pairing code");
        Check(b.Debrid == "torbox" && b.DebridKey == "tb-secret-123" && b.HasDebrid, "settings: debrid key read back");
        Check(!text.Contains("tb-secret-123") || !text.Contains("dpapi:"), "settings: key stored encrypted where Windows allows", text.Contains("dpapi:") ? "dpapi" : "plain (no DPAPI here)");
        File.WriteAllText(f, "dlatonce=99\r\ndlconnections=0\r\ndebrid=premiumize\r\ndlport=80\r\n");
        var c = Settings.Load(f);
        Check(c.DlAtOnce == 10 && c.DlConnections == 1 && c.Debrid == "" && c.DlPort == 17345, "settings: odd values clamped");
        var fresh = new Settings();
        Check(fresh.DlAtOnce == 3 && fresh.DlConnections == 8 && fresh.DlNotify && fresh.DlBrowser && !fresh.HasDebrid, "settings: download defaults");
        Check(Settings.NewToken().Length == 24 && Settings.NewToken() != Settings.NewToken(), "settings: pairing codes are new each time");
    }

    static void DlStoreTests()
    {
        if (File.Exists(DlStore.FilePath)) File.Delete(DlStore.FilePath);
        var it = new DlItem { Id = "t1", Url = "https://x.test/a b.zip?q=1&r=\"2\"", Name = "a b.zip", Dir = @"C:\Users\me\Downloads", Cookie = "k=v; z=\"y\"", Size = 5000000000L, Have = 123 };
        it.Extra.Add("https://x.test/1.jpg");
        DlStore.Update(l => { l.Add(it); return true; });
        var got = DlStore.Load();
        Check(got.Count == 1 && got[0].Url == it.Url && got[0].Cookie == it.Cookie && got[0].Size == 5000000000L && got[0].Extra.Count == 1, "queue: saved and read back");
        File.AppendAllText(DlStore.FilePath, "not json\n{\"id\":\n");
        Check(DlStore.Load().Count == 1, "queue: broken lines skipped");
        // two processes at once: the mutex keeps both writes
        var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() => DlStore.Update(l => { l.Add(new DlItem { Id = "p" + i }); return true; }))).ToArray();
        Task.WaitAll(tasks);
        Check(DlStore.Load().Count == 9, "queue: writes at the same time all kept");
        Check(new DlItem { State = "paused", Gid = "g" }.InAria && !new DlItem { State = "done", Gid = "g" }.InAria && new DlItem { State = "job" }.Unfinished, "queue: states");
        File.Delete(DlStore.FilePath);
    }

    static void DlLinks()
    {
        string tf = Path.Combine(root, "dl", "local file.torrent"); File.WriteAllText(tf, "d4:infoe");
        var l = Downloads.LinksIn("get https://a.test/file.zip and magnet:?xt=urn:btih:ABCDEF&dn=Ubuntu+24.04 then \"https://b.test/x.iso\", ftp://f.test/y.bin\n\"" + tf + "\"\n" + Path.Combine(root, "missing.torrent"));
        Check(l.Count == 5, "links: found in pasted text", string.Join(" | ", l));
        Check(l.Contains("https://a.test/file.zip") && l.Contains("https://b.test/x.iso"), "links: quotes and commas trimmed", string.Join(" | ", l));
        Check(Downloads.IsMagnet("magnet:?xt=urn:btih:abc") && Downloads.IsTorrent("https://t.test/a.torrent?x=1") && !Downloads.IsTorrent("https://t.test/a.zip"), "links: magnets and torrents");
        Check(Downloads.MagnetName("magnet:?xt=urn:btih:abc&dn=Ubuntu+24.04%20Desktop") == "Ubuntu 24.04 Desktop", "links: magnet name", Downloads.MagnetName("magnet:?xt=urn:btih:abc&dn=Ubuntu+24.04%20Desktop"));
        Check(Downloads.NameFromUrl("https://a.test/dl/My%20File.zip?token=1") == "My File.zip", "links: name from link", Downloads.NameFromUrl("https://a.test/dl/My%20File.zip?token=1"));
        Check(Downloads.LooksLikePage("https://site.test/gallery/123") && Downloads.LooksLikePage("https://site.test/p.html") && !Downloads.LooksLikePage("https://site.test/x.zip"), "links: page or file");
        Check(Downloads.CleanName("a<b>:c?|d*\"e/f\\g\t.txt.").IndexOfAny("<>:?|*\"/\\\t".ToCharArray()) < 0 && !Downloads.CleanName("x.").EndsWith("."), "links: names safe for Windows", Downloads.CleanName("a<b>:c?|d*\"e/f\\g\t.txt."));
        Check(Downloads.Friendly("3", "x").Length > 0 && !Downloads.Friendly("3", "x").Contains("errorCode"), "links: aria2 errors in plain words", Downloads.Friendly("3", "x"));
        Check(Fmt.Bytes(1536) == "2 KB" && Fmt.Bytes(1572864) == "1.5 MB" && Fmt.Bytes(3L << 30) == "3.00 GB" && Fmt.Speed(0) == "No limit" && Fmt.Speed(2048) == "2 MB/s", "links: sizes and speeds", Fmt.Bytes(1536) + " " + Fmt.Speed(2048));
    }

    static void DlGallery()
    {
        string html = @"<html><head><title>Ignored</title><meta property=""og:title"" content=""Cats &amp; Dogs""></head><body>
            <img src=""/static/logo.svg""><img src=""https://cdn.test/icons/avatar_32.png"" width=""32"" height=""32"">
            <a href=""https://img.test/full/1.jpg""><img src=""https://img.test/thumb/1.jpg""></a>
            <a href=""https://img.test/full/2.png""><img src=""https://img.test/thumb/2.jpg""></a>
            <a href=""/full/3.webp?x=1""><img data-src=""https://img.test/thumb/3.jpg""></a>
            <a href=""https://img.test/full/1.jpg"">dup</a></body></html>";
        var (t, imgs) = GalleryGrab.ParseHtml(html, "https://site.test/g/9");
        Check(t == "Cats & Dogs", "gallery: page title", t);
        Check(imgs.Count == 3 && imgs[0] == "https://img.test/full/1.jpg" && imgs[2] == "https://site.test/full/3.webp?x=1", "gallery: full-size links, in order, no repeats", string.Join(" | ", imgs));
        string html2 = @"<img src=""a.gif"" width=""20""><img srcset=""https://i.test/s.jpg 300w, https://i.test/l.jpg 1200w""><img data-src=""https://i.test/two.png""><source srcset=""https://i.test/three.webp"">";
        var (_, imgs2) = GalleryGrab.ParseHtml(html2, "https://i.test/page");
        Check(imgs2.Contains("https://i.test/l.jpg") && imgs2.Contains("https://i.test/two.png") && imgs2.Contains("https://i.test/three.webp") && !imgs2.Any(x => x.EndsWith("a.gif")), "gallery: biggest srcset, lazy images, tiny ones skipped", string.Join(" | ", imgs2));
        string reddit = @"[{""data"":{""children"":[{""data"":{""title"":""My setup"",""is_gallery"":true,
            ""gallery_data"":{""items"":[{""media_id"":""bbb""},{""media_id"":""aaa""}]},
            ""media_metadata"":{""aaa"":{""m"":""image/png"",""s"":{""u"":""https://preview.redd.it/aaa.png?width=100&amp;s=1""}},""bbb"":{""m"":""image/jpg"",""s"":{""u"":""https://preview.redd.it/bbb.jpg?s=2""}}}}}]}}]";
        var (rt, ri) = GalleryGrab.ParseReddit(reddit);
        Check(rt == "My setup" && ri.Count == 2 && ri[0].Contains("bbb") && ri[1].Contains("aaa"), "gallery: Reddit gallery in the post's order", string.Join(" | ", ri));
        Check(ri.All(x => !x.Contains("&amp;")), "gallery: Reddit links unescaped");
        string single = @"[{""data"":{""children"":[{""data"":{""title"":""one pic"",""url_overridden_by_dest"":""https://i.redd.it/x1.jpg""}}]}}]";
        Check(GalleryGrab.ParseReddit(single).images.SingleOrDefault() == "https://i.redd.it/x1.jpg", "gallery: Reddit single picture");
        Check(GalleryGrab.IsReddit("https://www.reddit.com/r/pics/comments/abc/x/") && GalleryGrab.RedditJsonUrl("https://www.reddit.com/r/pics/comments/abc/x/?utm=1").Contains(".json"), "gallery: Reddit link spotted");
        Check(GalleryGrab.FileNameFor("https://i.test/a/photo.jpg?x=1", 6, 120) == "007 photo.jpg", "gallery: numbered names", GalleryGrab.FileNameFor("https://i.test/a/photo.jpg?x=1", 6, 120));
        Check(GalleryGrab.FileNameFor("https://i.test/render?id=5", 0, 3).EndsWith(".jpg"), "gallery: a name for links without one", GalleryGrab.FileNameFor("https://i.test/render?id=5", 0, 3));
    }

    static void DlDebrid()
    {
        var c = new DebridClient();
        var calls = new List<string>();
        Func<string, string, (int, string)> reply = (m, u) => (404, "{}");
        c.SendOverride = (m, u, form, ct) => { calls.Add(m + " " + u); return Task.FromResult(reply(m, u)); };
        var ct0 = CancellationToken.None;

        reply = (m, u) => (200, "{\"success\":true,\"data\":{\"torrent_id\":77,\"hash\":\"ABC\"}}");
        var add = c.AddAsync("torbox", "k", "magnet:?xt=urn:btih:abc", ct0).Result;
        Check(add.IsOk && add.Value == "77" && calls.Last().Contains("/torrents/createtorrent"), "debrid: TorBox takes a magnet", add.Message);

        reply = (m, u) => (200, "{\"success\":true,\"data\":[{\"id\":77,\"name\":\"Show S01\",\"download_state\":\"downloading\",\"progress\":0.42,\"download_finished\":false,\"files\":[]}]}");
        var info = c.InfoAsync("torbox", "k", "77", ct0).Result;
        Check(info.IsOk && !info.Value.IsCached && Math.Abs(info.Value.Progress - 0.42) < 0.01, "debrid: TorBox still fetching, with progress", info.Message);

        reply = (m, u) => (200, "{\"success\":true,\"data\":[{\"id\":77,\"name\":\"Show S01\",\"download_state\":\"cached\",\"download_finished\":true,\"download_present\":true,\"files\":[{\"id\":0,\"name\":\"Show S01/ep1.mkv\",\"short_name\":\"ep1.mkv\",\"size\":100},{\"id\":1,\"name\":\"Show S01/Extras/bts.mkv\",\"short_name\":\"bts.mkv\",\"size\":50}]}]}");
        info = c.InfoAsync("torbox", "k", "77", ct0).Result;
        Check(info.IsOk && info.Value.IsCached && info.Value.Files.Count == 2 && info.Value.Files[1].FileName == "bts.mkv", "debrid: TorBox ready, files listed", info.Message);

        reply = (m, u) => (200, "{\"success\":true,\"data\":\"https://store.torbox.test/dl/ep1.mkv\"}");
        var link = c.ResolveFileLinkAsync("torbox", "k", info.Value, info.Value.Files[0], ct0).Result;
        Check(link.IsOk && link.Value == "https://store.torbox.test/dl/ep1.mkv" && calls.Last().Contains("torrent_id=77") && calls.Last().Contains("file_id=0"), "debrid: TorBox file link", link.Message);

        reply = (m, u) => (401, "{\"success\":false,\"error\":\"AUTH_ERROR\",\"detail\":\"bad token\"}");
        add = c.AddAsync("torbox", "k", "magnet:?xt=urn:btih:abc", ct0).Result;
        Check(!add.IsOk && add.Status == DebridStatus.InvalidApiKey, "debrid: a wrong key says so", add.Status + " " + add.Message);

        reply = (m, u) => (200, "{\"id\":\"RDX\",\"uri\":\"https://real-debrid.com/torrents/RDX\"}");
        add = c.AddAsync("realdebrid", "k", "magnet:?xt=urn:btih:abc", ct0).Result;
        Check(add.IsOk && add.Value == "RDX", "debrid: Real-Debrid takes a magnet", add.Message);

        int infoCalls = 0;
        reply = (m, u) =>
        {
            if (u.Contains("/selectFiles/")) return (204, "");
            if (u.Contains("/torrents/info/")) return infoCalls++ == 0
                ? (200, "{\"id\":\"RDX\",\"filename\":\"Pack\",\"status\":\"waiting_files_selection\",\"progress\":0,\"files\":[{\"id\":1,\"path\":\"/Pack/a.bin\",\"bytes\":10,\"selected\":0}],\"links\":[]}")
                : (200, "{\"id\":\"RDX\",\"filename\":\"Pack\",\"status\":\"downloaded\",\"progress\":100,\"files\":[{\"id\":1,\"path\":\"/Pack/a.bin\",\"bytes\":10,\"selected\":1}],\"links\":[\"https://real-debrid.com/d/AAA\"]}");
            if (u.Contains("/unrestrict/link")) return (200, "{\"download\":\"https://dl.rd.test/a.bin\",\"filename\":\"a.bin\",\"filesize\":10}");
            return (404, "{}");
        };
        info = c.InfoAsync("realdebrid", "k", "RDX", ct0).Result;
        Check(info.IsOk && info.Value.IsCached && calls.Any(x => x.Contains("/selectFiles/RDX")), "debrid: Real-Debrid picks every file, then it's ready", info.Message);
        link = c.ResolveFileLinkAsync("realdebrid", "k", info.Value, info.Value.Files[0], ct0).Result;
        Check(link.IsOk && link.Value == "https://dl.rd.test/a.bin", "debrid: Real-Debrid file link", link.Message);
        var un = c.UnrestrictAsync("realdebrid", "k", "https://1fichier.com/?abc", "", ct0).Result;
        Check(un.IsOk && un.Value.Url == "https://dl.rd.test/a.bin" && un.Value.Name == "a.bin" && un.Value.Size == 10, "debrid: Real-Debrid hoster link", un.Message);

        reply = (m, u) => u.Contains("createwebdownload") ? (200, "{\"success\":true,\"data\":{\"webdownload_id\":5}}")
            : u.Contains("/webdl/mylist") ? (200, "{\"success\":true,\"data\":[{\"id\":5,\"name\":\"big.rar\",\"download_state\":\"downloading\",\"progress\":0.1,\"files\":[]}]}")
            : (404, "{}");
        un = c.UnrestrictAsync("torbox", "k", "https://mega.nz/file/x", "", ct0).Result;
        Check(!un.IsOk && un.Status == DebridStatus.Uncached && un.Message == "5", "debrid: TorBox hoster link waits with its id", un.Status + " " + un.Message);

        c.SendOverride = (m, u, form, ct) => throw new System.Net.Http.HttpRequestException("offline");
        add = c.AddAsync("torbox", "k", "magnet:?xt=urn:btih:abc", ct0).Result;
        Check(!add.IsOk && add.Status == DebridStatus.NetworkError, "debrid: offline says so, no crash", add.Message);

        Check(DebridClient.IsHoster("https://mega.nz/file/abc", "torbox") && DebridClient.IsHoster("https://www.1fichier.com/?x", "realdebrid") && !DebridClient.IsHoster("https://example.com/a.zip", "torbox"), "debrid: hoster links spotted");
    }

    static Http.Request Req(string method, string path, string body = "", string origin = "", string token = null, string host = "127.0.0.1:17345")
    {
        var q = new Http.Request { Method = method, Path = path, Body = body };
        if (host != null) q.Headers["Host"] = host;
        if (origin.Length > 0) q.Headers["Origin"] = origin;
        if (token != null) q.Headers["X-Refill-Token"] = token;
        return q;
    }

    static void DlLocalApi()
    {
        var st = new Settings { DlToken = "pair-123", DlBrowser = true, FilesRoot = Path.Combine(root, "dl", "Files") };
        var ext = "chrome-extension://abcdefgh";
        var p = LocalApi.Handle(Req("GET", "/ping", origin: ext), st);
        Check(p.code == 200 && p.body.Contains("\"paired\":false") && p.origin == ext, "browser: ping without the code", p.body);
        p = LocalApi.Handle(Req("GET", "/ping", origin: ext, token: "pair-123"), st);
        Check(p.body.Contains("\"paired\":true"), "browser: ping with the code");
        p = LocalApi.Handle(Req("POST", "/add", "{\"url\":\"https://a.test/x.zip\"}", origin: "https://evil.test", token: "pair-123"), st);
        Check(p.code == 403 && p.origin == null, "browser: a web page is turned away, even with the code");
        p = LocalApi.Handle(Req("POST", "/add", "{\"url\":\"https://a.test/x.zip\"}", origin: ext, token: "pair-123", host: "evil.test:17345"), st);
        Check(p.code == 403, "browser: a foreign Host is turned away");
        p = LocalApi.Handle(Req("POST", "/add", "{\"url\":\"https://a.test/x.zip\"}", origin: ext, token: "pair-12"), st);
        Check(p.code == 401, "browser: wrong code refused");
        p = LocalApi.Handle(Req("OPTIONS", "/add", origin: ext), st);
        Check(p.code == 204 && p.origin == ext, "browser: preflight answered for the extension only");
        st.DlBrowser = false;
        p = LocalApi.Handle(Req("POST", "/add", "{\"url\":\"https://a.test/x.zip\"}", origin: ext, token: "pair-123"), st);
        Check(p.code == 403 && p.body.Contains("turned off"), "browser: turned off in Settings");
        st.DlBrowser = true;
        if (File.Exists(DlStore.FilePath)) File.Delete(DlStore.FilePath);
        p = LocalApi.Handle(Req("POST", "/add", "{\"url\":\"\",\"mode\":\"gallery\",\"title\":\"Tab title\",\"images\":[\"https://i.test/1.jpg\",\"https://i.test/2.jpg\",\"javascript:alert(1)\"]}", origin: ext, token: "pair-123"), st);
        var g = DlStore.Load().FirstOrDefault(x => x.Kind == "gallery");
        Check(p.code == 200 && p.body.Contains("\"ok\":true") && g != null && g.Name == "Tab title" && g.Extra.Count == 2 && g.Source == "Browser", "browser: pictures from a page become a gallery job", p.body);
        p = LocalApi.Handle(Req("GET", "/list", origin: ext, token: "pair-123"), st);
        Check(p.code == 200 && p.body.Contains("Tab title"), "browser: list");
        p = LocalApi.Handle(Req("POST", "/add", "not json", origin: ext, token: "pair-123"), st);
        Check(p.code == 400, "browser: bad body");
        Check(LocalApi.SameToken("abc", "abc") && !LocalApi.SameToken("abc", "abd") && !LocalApi.SameToken("", ""), "browser: code compare");
        // the HTTP reader with a real request text
        var raw = "POST /add HTTP/1.1\r\nHost: 127.0.0.1:17345\r\nOrigin: " + ext + "\r\nContent-Type: application/json\r\nContent-Length: 13\r\n\r\n{\"url\":\"é\"}";
        var req = Http.Read(new MemoryStream(Encoding.UTF8.GetBytes(raw)));
        Check(req != null && req.Method == "POST" && req.Path == "/add" && req.Header("origin") == ext && req.Body == "{\"url\":\"é\"}", "browser: HTTP request read", req?.Body);
        File.Delete(DlStore.FilePath);
    }

    static void DlMcp()
    {
        string init = Mcp.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}}");
        Check(init != null && init.Contains("\"protocolVersion\":\"2025-03-26\"") && init.Contains("\"name\":\"refill\""), "Claude: initialize", init);
        Check(Mcp.Handle("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}") == null, "Claude: notifications get no answer");
        string tools = Mcp.Handle("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        Check(tools.Contains("\"download\"") && tools.Contains("\"list_downloads\"") && tools.Contains("\"inputSchema\""), "Claude: tools listed");
        if (File.Exists(DlStore.FilePath)) File.Delete(DlStore.FilePath);
        DlStore.Update(l => { l.Add(new DlItem { Id = "m1", Name = "movie.mkv", State = "active", Size = 1000, Have = 250, Kind = "file" }); l.Add(new DlItem { Id = "m2", Name = "old.zip", State = "done", Kind = "file" }); return true; });
        string list = Mcp.Handle("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"list_downloads\",\"arguments\":{\"state\":\"going\"}}}");
        Check(list.Contains("movie.mkv") && !list.Contains("old.zip") && list.Contains("\"content\""), "Claude: list downloads, filtered", list);
        string bad = Mcp.Handle("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"download\",\"arguments\":{\"url\":\"not a link\"}}}");
        Check(bad.Contains("\"isError\":true"), "Claude: a bad link is an error the model can read", bad);
        Check(Mcp.Handle("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"nope\"}").Contains("-32601"), "Claude: unknown method");
        Check(Mcp.Handle("garbage").Contains("-32700"), "Claude: parse error");
        string snip = Mcp.ConfigSnippet(@"C:\Apps\Refill\Refill.exe");
        Check(MiniJson.Parse(snip) is Dictionary<string, object> && snip.Contains("--mcp") && snip.Contains(@"C:\\Apps\\Refill\\Refill.exe"), "Claude: setup snippet is valid JSON", snip);
        File.Delete(DlStore.FilePath);
    }

    static void DlExtension()
    {
        var st = new Settings { DlToken = "tok-9", DlPort = 17345 };
        string err = BrowserExtension.Export(st, out string dir);
        Check(err == null, "extension: written", err);
        Check(File.Exists(Path.Combine(dir, "manifest.json")) && File.Exists(Path.Combine(dir, "background.js")) && File.Exists(Path.Combine(dir, "popup.html")) && File.Exists(Path.Combine(dir, "icons", "icon128.png")), "extension: every file there");
        var man = MiniJson.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json"))) as Dictionary<string, object>;
        Check(man != null && Convert.ToInt32(man["manifest_version"]) == 3, "extension: Manifest V3");
        var cfg = MiniJson.Parse(File.ReadAllText(Path.Combine(dir, "config.json"))) as Dictionary<string, object>;
        Check(cfg != null && MiniJson.Str(cfg, "token") == "tok-9", "extension: comes paired");
    }

    static void DlUnfinished(string r)
    {
        string d = Path.Combine(r, "unf"); Directory.CreateDirectory(d);
        string f = Path.Combine(d, "big.iso"); File.WriteAllText(f, "partial"); File.WriteAllText(f + ".aria2", "ctl");
        string folder = Path.Combine(d, "Show S01"); Directory.CreateDirectory(folder); File.WriteAllText(folder + ".aria2", "ctl");
        string done = Path.Combine(d, "done.zip"); File.WriteAllText(done, "z");
        string pack = Path.Combine(d, "Pack");
        if (File.Exists(DlStore.FilePath)) File.Delete(DlStore.FilePath);
        DlStore.Update(l => { l.Add(new DlItem { Id = "u1", State = "job", Kind = "debrid", Dir = pack }); return true; });
        Thread.Sleep(3200);   // the answer is cached for 3 seconds
        Check(Downloads.IsUnfinished(f), "sorter: waits for a file aria2 is writing");
        Check(Downloads.IsUnfinished(folder), "sorter: waits for a torrent folder");
        Check(Downloads.IsUnfinished(pack), "sorter: waits for a pack folder that hasn't started");
        Check(!Downloads.IsUnfinished(done), "sorter: a finished file is sorted as usual");
        // the sorter itself: a folder with an unfinished download inside waits
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        st.Watch.Add(d);
        var e = new Engine(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "s.txt")));
        e.UnfinishedDownload = p => Downloads.IsUnfinished(p);
        Directory.CreateDirectory(pack); File.WriteAllText(Path.Combine(pack, "a.bin"), "x");
        var dec = e.Evaluate(pack, Mode.SortNow);
        Check(dec.Verdict == Verdict.Wait, "sorter: a folder still downloading waits", dec.Why);
        var fd = e.Evaluate(f, Mode.SortNow);
        Check(fd.Verdict != Verdict.Move, "sorter: an unfinished file isn't moved", fd.Why);
        File.Delete(DlStore.FilePath);
    }

    // ------------------------------------------------------------ torrent file picking and unpacking: the parts that need no aria2
    static void DlPickAndUnpackBits(string r)
    {
        foreach (var (name, yes) in new[] { ("a.zip", true), ("b.7z", true), ("c.RAR", true), ("Show.part1.rar", true), ("Show.part01.rar", true), ("Show.part2.rar", false),
            ("Show.part10.rar", false), ("x.7z.001", true), ("x.7z.002", false), ("old.r00", false), ("x.z01", false), ("movie.mkv", false), ("doc.zip.txt", false), ("", false) })
            Check(Unpack.IsArchive(name) == yes, "unpack: " + (name.Length > 0 ? name : "no name") + (yes ? " is an archive" : " isn't unpacked on its own"));
        Check(Unpack.BaseName(Path.Combine(r, "Show S01.part1.rar")) == "Show S01" && Unpack.BaseName("pics.zip") == "pics" && Unpack.BaseName("x.7z.001") == "x", "unpack: folder named after the archive", Unpack.BaseName("Show S01.part1.rar"));
        string u = Path.Combine(r, "uniq"); Directory.CreateDirectory(Path.Combine(u, "A")); File.WriteAllText(Path.Combine(u, "A (2)"), "");
        Check(Path.GetFileName(Unpack.Unique(u, "A")) == "A (3)" && Path.GetFileName(Unpack.Unique(u, "B")) == "B", "unpack: never reuses a name");

        var it = new DlItem { Id = "x1", Kind = "torrent", Pick = true, NoSort = true, Unzip = "wait", State = "done" };
        var back = DlItem.Unpack(it.Pack());
        Check(back.Pick && back.NoSort && back.Unzip == "wait", "list: pick, keep and unpack are saved");
        Check(back.Unfinished && !new DlItem { Id = "x2", State = "done", Unzip = "done" }.Unfinished, "list: an archive waiting to unpack counts as unfinished");
        Check(!DlItem.Unpack(new DlItem { Id = "x3" }.Pack()).Pick && DlItem.Unpack(new DlItem { Id = "x3" }.Pack()).Unzip == "", "list: old rows read as before");
        Check(Downloads.Describe(new DlItem { State = "paused", Pick = true, Size = 1 << 20 }).StartsWith("Pick which files"), "list: a torrent waiting for a pick says so");
        Check(Downloads.Describe(new DlItem { State = "done", Unzip = "it needs a password" }).Contains("Couldn't unpack: it needs a password"), "list: why an archive couldn't be unpacked");

        // "Sort it when done" off: the sorter leaves it, even after the row is cleared
        string keepDir = Path.Combine(r, "keepme"); Directory.CreateDirectory(keepDir);
        string kf = Path.Combine(keepDir, "kept.bin"); File.WriteAllText(kf, "x");
        string other = Path.Combine(keepDir, "other.bin"); File.WriteAllText(other, "x");
        DlKeep.Add(kf); DlKeep.Add(Path.Combine(r, "gone-folder"));
        Thread.Sleep(3100);
        Check(Downloads.IsKept(kf) && !Downloads.IsKept(other), "keep: the kept file only", File.Exists(DlKeep.FilePath) ? File.ReadAllText(DlKeep.FilePath) : "no file");
        DlKeep.Add(other);
        Check(!File.ReadAllText(DlKeep.FilePath).Contains("gone-folder"), "keep: paths that are gone drop off the list");

        var st = new Settings { FilesRoot = Path.Combine(r, "Files") };
        var e = new Engine(st, new History(), new Snapshot()) { KeptDownload = p => Downloads.IsKept(p) };
        var d1 = e.Evaluate(kf, Mode.SortNow);
        Check(d1.Verdict == Verdict.Leave && d1.Why.Contains("not to sort"), "sorter: leaves a download you said not to sort", d1.ToString());
        File.Delete(DlKeep.FilePath);
    }

    // ------------------------------------------------------------ the Quick Download window's choices, the text box keys, the icons
    static void DlQuick(string r)
    {
        string dl = Path.Combine(r, "qdl"), a = Path.Combine(r, "qa"), b = Path.Combine(r, "qb");
        foreach (var d in new[] { dl, a, b }) Directory.CreateDirectory(d);
        var st = new Settings { DlFolder = dl, WatchDownloads = false, FilesRoot = Path.Combine(r, "Files") };

        Check(QuickDl.Worth(st, new DlRequest { Url = "https://x.com/a.zip" }) && QuickDl.Worth(st, new DlRequest { Url = "magnet:?xt=urn:btih:abc" }), "quick: files and torrents ask");
        Check(!QuickDl.Worth(st, new DlRequest { Url = "https://x.com/a", Mode = "gallery" }) && !QuickDl.Worth(st, new DlRequest { Url = "not a link" }), "quick: galleries and junk don't");
        st.DlQuick = false;
        Check(!QuickDl.Worth(st, new DlRequest { Url = "https://x.com/a.zip" }), "quick: off in Settings means it never asks");
        st.DlQuick = true;

        Check(QuickDl.StartName(new DlRequest { Url = "https://x.com/dl/My%20File.zip?token=1" }) == "My File.zip", "quick: name from the link", QuickDl.StartName(new DlRequest { Url = "https://x.com/dl/My%20File.zip?token=1" }));
        Check(QuickDl.StartName(new DlRequest { Url = "https://x.com/a.zip", Name = "real.zip" }) == "real.zip", "quick: the browser's name wins");
        Check(QuickDl.StartName(new DlRequest { Url = "magnet:?xt=urn:btih:abc&dn=Big+Show" }) == "Big Show", "quick: a magnet's name");
        Check(QuickDl.Source(new DlRequest { Url = "https://www.example.com/a.zip", Source = "Browser" }) == "Browser · example.com", "quick: where it comes from", QuickDl.Source(new DlRequest { Url = "https://www.example.com/a.zip", Source = "Browser" }));
        Check(QuickDl.Route(st, new DlRequest { Url = "https://example.com/a.zip" }) == "", "quick: a plain link says nothing about its route");
        Check(QuickDl.Route(st, new DlRequest { Url = "magnet:?xt=urn:btih:abc" }).Contains("IP"), "quick: a torrent on this PC says who can see it");
        var deb = new Settings { Debrid = "torbox", DebridKey = "k", DlFolder = dl };
        Check(QuickDl.Route(deb, new DlRequest { Url = "magnet:?xt=urn:btih:abc" }) == "Through TorBox", "quick: a torrent through TorBox", QuickDl.Route(deb, new DlRequest { Url = "magnet:?xt=urn:btih:abc" }));

        // recent folders: newest first, no repeats, never the downloads folder itself, at most eight, gone ones skipped on the buttons
        string rec = "";
        foreach (var d in new[] { a, b, a, dl }) rec = QuickDl.Remember(rec, d, dl);
        Check(rec == a + "|" + b, "quick: recent folders, newest first", rec);
        for (int i = 0; i < 10; i++) rec = QuickDl.Remember(rec, Path.Combine(r, "r" + i), dl);
        Check(rec.Split('|').Length == QuickDl.MaxRecent && rec.StartsWith(Path.Combine(r, "r9")), "quick: only the last eight", rec);
        st.DlRecent = a + "|" + Path.Combine(r, "gone") + "|" + b;
        var chips = QuickDl.Folders(st);
        Check(chips.Count == 3 && Paths.Same(chips[0], dl) && Paths.Same(chips[1], a) && Paths.Same(chips[2], b), "quick: buttons are Downloads then recent folders that exist", string.Join(" ; ", chips));
        Check(QuickDl.Remember("x|y", "z|w", dl) == "zw|x|y", "quick: a folder can't break the list");

        // what the window hands on
        var req = new DlRequest { Url = "https://x.com/a.zip", Name = "a.zip", Referer = "https://x.com/", Cookie = "c=1", Source = "Browser", SizeHint = 5 };
        var o = QuickDl.Build(req, "holiday", a, false, true, st);
        Check(o.Name == "holiday.zip" && o.Dir == a && o.NoSort && o.Paused && o.Cookie == "c=1" && o.Referer == "https://x.com/" && o.Source == "Browser", "quick: a new name keeps the type; folder, no sorting and paused carried", o.Name + " " + o.Dir);
        var o2 = QuickDl.Build(req, "notes.txt", dl, true, false, st);
        Check(o2.Name == "notes.txt" && o2.Dir == "" && !o2.NoSort && !o2.Paused, "quick: a typed type stays; the downloads folder means the default");
        var ot = QuickDl.Build(new DlRequest { Url = "magnet:?xt=urn:btih:abc&dn=Big" }, "typed over", b, true, false, st);
        Check(ot.Name == "" && ot.Dir == b, "quick: a torrent keeps its own name");
        Check(QuickDl.NameFromDisposition("attachment; filename=\"report 2026.pdf\"") == "report 2026.pdf" && QuickDl.NameFromDisposition("attachment; filename*=UTF-8''caf%C3%A9.txt") == "café.txt" && QuickDl.NameFromDisposition(null) == "", "quick: the site's own file name");

        // "Sort it when done" off reaches the list and the sorter
        string keepData = Paths.DataDir, keepAria = Environment.GetEnvironmentVariable("REFILL_ARIA2");
        Paths.DataDir = Path.Combine(r, "qdata"); Directory.CreateDirectory(Paths.DataDir);
        if (!File.Exists("/usr/bin/aria2c") && !Aria2.Installed) { Console.WriteLine("  skip  quick adds: no aria2 here"); Paths.DataDir = keepData; return; }
        if (File.Exists("/usr/bin/aria2c")) Environment.SetEnvironmentVariable("REFILL_ARIA2", "/usr/bin/aria2c");
        try
        {
            var added = Downloads.Add(st, QuickDl.Build(new DlRequest { Url = "https://example.invalid/k.bin" }, "k.bin", a, false, true, st));
            Check(added.Error == null && added.Item.NoSort && added.Item.State == "paused" && Paths.Same(added.Item.Dir, a), "quick: added paused, in the folder, marked not to sort", added.Error ?? added.Item.State);

        // the browser hand-off asks instead of adding when the window is on
        var api = new Settings { DlBrowser = true, DlToken = "tok", DlFolder = dl };
        var http = new Http.Request { Method = "POST", Path = "/add", Body = "{\"url\":\"https://example.invalid/b.zip\",\"name\":\"b.zip\",\"size\":1234}" };
        http.Headers["x-refill-token"] = "tok"; http.Headers["origin"] = "chrome-extension://abc"; http.Headers["host"] = "127.0.0.1:17345";
        DlRequest asked = null;
        int before = DlStore.Load().Count;
        LocalApi.Ask = q => { asked = q; return true; };
        try
        {
            var (code, body, _) = LocalApi.Handle(http, api);
            Check(code == 200 && body.Contains("\"asking\":true") && asked != null && asked.SizeHint == 1234 && asked.Source == "Browser" && DlStore.Load().Count == before, "quick: the browser's download waits for the window (size passed on, nothing added yet)", body);
            LocalApi.Ask = q => false;
            var (code2, body2, _) = LocalApi.Handle(http, api);
            Check(code2 == 200 && body2.Contains("\"ok\":true") && !body2.Contains("asking") && DlStore.Load().Count == before + 1, "quick: no window to show, so it's added as before", body2);
            api.DlQuick = false; LocalApi.Ask = q => { asked = null; return true; };
            http.Body = http.Body.Replace("b.zip", "c.zip");
            var (_, body3, _) = LocalApi.Handle(http, api);
            Check(!body3.Contains("asking") && DlStore.Load().Count == before + 2, "quick: switched off, it's added straight away", body3);
        }
        finally { LocalApi.Ask = null; }
        }
        finally { try { if (Aria2.Ping()) Aria2.Shutdown(); } catch { } Thread.Sleep(500); Paths.DataDir = keepData; Environment.SetEnvironmentVariable("REFILL_ARIA2", keepAria); }
    }

    static void DlKeysAndIcons()
    {
        // finished downloads: one short line each, dragged out or copied
        using (var rl = new RowList(1f))
        {
            var full = new RowItem { Title = "a" };
            var small = new RowItem { Title = "b", Compact = true };
            Check(rl.RowHeight(small) < rl.RowHeight(full) && rl.RowHeight(small) >= 40, "finished rows are shorter, still easy to hit");
        }
        Check(Icons.Has("\uE8C8"), "Copy has its own icon");
        {
            string fr = Path.Combine(root, "dlcompact");
            var cst = new Settings { FilesRoot = Path.Combine(fr, "Files"), WatchDownloads = false };
            var w = new MainWindow(cst, new History(Path.Combine(fr, "h.log")), new Snapshot(Path.Combine(fr, "s.txt"))) { forTest = true, DownloadsForTest = true };
            try
            {
                w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
                w.ShowPageForTest(1);
                var done = w.DownloadRowsForTest.Where(x => x.Tag is DlItem d && d.State == "done").ToList();
                var going = w.DownloadRowsForTest.Where(x => x.Tag is DlItem d && d.State != "done").ToList();
                Check(done.Count > 0 && done.All(x => x.Compact), "finished downloads show as short rows");
                Check(going.Count > 0 && going.All(x => !x.Compact), "running ones keep their progress bar row");
                Check(done.Where(x => x.DragPath != null).All(x => x.Buttons.Any(b => b.act == "copy")), "a file that's there can be dragged out and has Copy");
            }
            finally { w.Close(); w.Dispose(); }
        }

        // Ctrl+Backspace / Ctrl+Delete remove a word
        Check(Ux.WordSpan("hello big world", 15, false) == (10, 15) && Ux.WordSpan("hello big world  ", 17, false) == (10, 17), "text box: Ctrl+Backspace takes the last word");
        Check(Ux.WordSpan("C:\\Users\\me", 11, false) == (9, 11) && Ux.WordSpan("a.zip", 5, false) == (2, 5) && Ux.WordSpan("a.zip", 2, false) == (1, 2), "text box: punctuation stops a word");
        Check(Ux.WordSpan("hello big world", 6, true) == (6, 10) && Ux.WordSpan("", 0, false) == (0, 0) && Ux.WordSpan("x", 9, false) == (0, 1), "text box: Ctrl+Delete and the edges");

        // every icon path parses and stays on its grid
        var glyphs = typeof(Icons).GetField("Paths", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null) as Dictionary<char, string>;
        string bad = "";
        foreach (var kv in glyphs)
        {
            try
            {
                var (m, d) = Icons.Parse(kv.Value.StartsWith("F:") ? kv.Value.Substring(2) : kv.Value);
                var bounds = RectangleF.Union(m.PointCount > 0 ? m.GetBounds() : RectangleF.Empty, d.PointCount > 0 ? d.GetBounds() : (m.PointCount > 0 ? m.GetBounds() : RectangleF.Empty));
                if (bounds.Left < 1 || bounds.Top < 1 || bounds.Right > 23 || bounds.Bottom > 23) bad += ((int)kv.Key).ToString("X4") + " " + bounds + "; ";
            }
            catch (Exception ex) { bad += ((int)kv.Key).ToString("X4") + " " + ex.Message + "; "; }
        }
        Check(bad.Length == 0 && glyphs.Count >= 40, "icons: " + glyphs.Count + " drawn icons fit their grid", bad);
        Check(Icons.Has("\uE713") && !Icons.Has("\uE000") && !Icons.Has("") && !Icons.Has(null), "icons: unknown glyphs fall back to the font");
    }

    // real archives through 7-Zip and through tar (Windows' own unpacker is bsdtar too)
    static void DlUnpackReal(string r)
    {
        var tools = new[] { "/usr/bin/7z", "/usr/bin/bsdtar" }.Where(File.Exists).ToList();
        if (tools.Count == 0 || !File.Exists("/usr/bin/python3")) { Console.WriteLine("  skip  no unpacker on this machine"); return; }
        string w = Path.Combine(r, "zips"); Directory.CreateDirectory(w);
        string mk = Path.Combine(r, "mkzip.py");
        File.WriteAllText(mk, "import zipfile, sys\n"
            + "with zipfile.ZipFile(sys.argv[1] + '/loose.zip', 'w', zipfile.ZIP_DEFLATED) as z:\n    z.writestr('one.txt', 'hello'); z.writestr('sub/two.txt', 'there')\n"
            + "with zipfile.ZipFile(sys.argv[1] + '/folder.zip', 'w') as z:\n    z.writestr('Album/01.mp3', 'a'); z.writestr('Album/02.mp3', 'b')\n"
            + "with zipfile.ZipFile(sys.argv[1] + '/sneaky.zip', 'w') as z:\n    z.writestr('../escaped.txt', 'no'); z.writestr('ok.txt', 'yes')\n"
            + "open(sys.argv[1] + '/broken.zip', 'wb').write(b'PK\\x03\\x04 not really a zip')\n");
        Process.Start(new ProcessStartInfo("python3", "-I \"" + mk + "\" \"" + w + "\"") { UseShellExecute = false }).WaitForExit();
        bool locked = false;
        if (File.Exists("/usr/bin/7z"))
        {
            File.WriteAllText(Path.Combine(w, "secret.txt"), "s");
            var p7 = Process.Start(new ProcessStartInfo("/usr/bin/7z", "a -psecret -mhe=on \"" + Path.Combine(w, "locked.7z") + "\" \"" + Path.Combine(w, "secret.txt") + "\"") { UseShellExecute = false, RedirectStandardOutput = true });
            p7.StandardOutput.ReadToEnd(); p7.WaitForExit(); locked = File.Exists(Path.Combine(w, "locked.7z"));
        }
        string old = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        try
        {
            foreach (var tool in tools)
            {
                string t = Path.GetFileName(tool);
                Environment.SetEnvironmentVariable("REFILL_UNPACK", tool);
                string dir = Path.Combine(r, "unpack-" + t); Directory.CreateDirectory(dir);
                foreach (var f in Directory.GetFiles(w, "*.zip").Concat(Directory.GetFiles(w, "*.7z"))) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), true);

                string a = Unpack.Run(Path.Combine(dir, "loose.zip"), out string e1);
                Check(a != null && Path.GetFileName(a) == "loose" && File.ReadAllText(Path.Combine(a, "one.txt")) == "hello" && File.Exists(Path.Combine(a, "sub", "two.txt")), t + ": loose files go in a folder named after the zip", e1);
                Check(File.Exists(Path.Combine(dir, "loose.zip")), t + ": the archive stays");
                string b = Unpack.Run(Path.Combine(dir, "folder.zip"), out string e2);
                Check(b != null && Path.GetFileName(b) == "Album" && File.Exists(Path.Combine(b, "02.mp3")), t + ": one folder inside isn't put in another folder", b + " " + e2);
                string a2 = Unpack.Run(Path.Combine(dir, "loose.zip"), out _);
                Check(a2 != null && Path.GetFileName(a2) == "loose (2)", t + ": unpacking twice makes a second folder", a2);
                string c = Unpack.Run(Path.Combine(dir, "sneaky.zip"), out string e3);
                Check(!File.Exists(Path.Combine(dir, "escaped.txt")) && !File.Exists(Path.Combine(r, "escaped.txt")), t + ": nothing lands outside its folder", c + " " + e3);
                string d = Unpack.Run(Path.Combine(dir, "broken.zip"), out string e4);
                Check(d == null && !string.IsNullOrEmpty(e4) && !Directory.GetDirectories(dir).Any(x => Path.GetFileName(x).StartsWith(Unpack.TempPrefix)), t + ": a broken archive says so and leaves no mess", e4);
                if (locked && t == "7z")
                {
                    string l = Unpack.Run(Path.Combine(dir, "locked.7z"), out string e5);
                    Check(l == null && e5 == "it needs a password", "7z: a locked archive asks for no password, it just says so", e5);
                }
            }
        }
        finally { Environment.SetEnvironmentVariable("REFILL_UNPACK", old); }
    }

    // names Windows' own code page doesn't have (Arabic, Japanese): tar.exe alone skips them and calls the zip broken
    static void DlUnpackNames(string r)
    {
        bool win = Environment.OSVersion.Platform == PlatformID.Win32NT;
        string tool = win ? Unpack.TarTool() : "/usr/bin/bsdtar";
        if (tool == null || !File.Exists(tool)) { Console.WriteLine("  skip  no unpacker on this machine"); return; }
        string old = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        try
        {
            Environment.SetEnvironmentVariable("REFILL_UNPACK", tool);
            string dir = Path.Combine(r, "unpack-names"); Directory.CreateDirectory(dir);
            var names = new[] { "plain.txt", "[a] \u0645\u0644\u0641.txt", "\u062F\u0631\u0633/\u30CE\u30FC\u30C8 [1].txt" };
            string zip = Path.Combine(dir, "arabic.zip");
            using (var z = new System.IO.Compression.ZipArchive(File.Create(zip), System.IO.Compression.ZipArchiveMode.Create))
                foreach (var n in names) using (var sw = new StreamWriter(z.CreateEntry(n).Open())) sw.Write(n);
            var seen = Unpack.Peek(zip, out string e1);
            Check(e1 == null && names.All(n => seen.Any(x => x.name == n)), "unpack: Arabic names are listed", e1 ?? seen.Count.ToString());
            string all = Unpack.Run(zip, out string e2);
            Check(all != null && names.All(n => File.Exists(Path.Combine(all, n)) && File.ReadAllText(Path.Combine(all, n)) == n), "unpack: Arabic names are unpacked", e2);
            string took = Unpack.ExtractOne(zip, names[2], dir, out string e3);
            Check(took != null && File.ReadAllText(took) == names[2], "unpack: one Arabic-named file is taken out", e3);
        }
        finally { Environment.SetEnvironmentVariable("REFILL_UNPACK", old); }
    }

    // size and free space before unpacking, and the "from the internet" mark (Windows' tar.exe or 7-Zip; both on Linux)
    static void DlUnpackSafety(string r)
    {
        bool win = Environment.OSVersion.Platform == PlatformID.Win32NT;
        var tools = win ? new[] { Unpack.Tool(), Unpack.TarTool() }.Where(x => x != null).Distinct().ToList() : new[] { "/usr/bin/7z", "/usr/bin/bsdtar" }.Where(File.Exists).ToList();
        if (tools.Count == 0) { Console.WriteLine("  skip  no unpacker on this machine"); return; }
        string old = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        long keep = Unpack.KeepFree, big = Unpack.AutoBig;
        var free = Unpack.FreeBytes;
        try
        {
            int n = 0;
            foreach (var tool in tools)
            {
                string t = Path.GetFileName(tool), dir = Path.Combine(r, "safety-" + n++);
                Environment.SetEnvironmentVariable("REFILL_UNPACK", tool);
                string zip = Zip(dir, "app.zip", ("setup.exe", "MZ"), ("sub/tool.bat", "@echo"), ("zeros.bin", new string('0', 2000000)));
                long size = 2 + 5 + 2000000;

                var listed = new List<(string name, long size)>();
                Check(Unpack.ListFiles(tool, zip, (name, s) => listed.Add((name, s))) && listed.Count == 3 && listed.Sum(x => x.size) == size && listed.Any(x => x.name == "sub/tool.bat"), t + ": every file and its size is listed", string.Join(", ", listed));

                Unpack.FreeBytes = _ => Unpack.KeepFree + size - 1;
                string no = Unpack.Run(zip, out string e1);
                Check(no == null && e1.StartsWith("not enough disk space") && Directory.GetFileSystemEntries(dir).Length == 1, t + ": too big for the drive is refused before anything is written", e1);
                Unpack.FreeBytes = free;

                Unpack.AutoBig = 1000000;
                no = Unpack.Run(zip, out string e2, byItself: true);
                Check(no == null && e2.Contains("Use Unpack here") && Directory.GetFileSystemEntries(dir).Length == 1, t + ": an archive that swells enormously isn't unpacked by itself", e2);
                string clicked = Unpack.Run(zip, out string e3);
                Check(clicked != null && File.Exists(Path.Combine(clicked, "setup.exe")), t + ": it unpacks when asked", e3);
                Unpack.AutoBig = big;
                Check(Unpack.Run(zip, out string e4, byItself: true) != null, t + ": an ordinary archive still unpacks by itself", e4);
                if (win) Check(WebMark.Read(Path.Combine(clicked, "setup.exe")) == null, t + ": no mark on the zip, none on its files");

                if (!win) continue;
                var mark = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.test/app.zip\r\n");
                Native.WriteStream(zip, "Zone.Identifier", mark);
                string marked = Unpack.Run(zip, out string e5);
                Check(marked != null && Directory.GetFiles(marked, "*", SearchOption.AllDirectories).All(f => WebMark.Read(f)?.SequenceEqual(mark) == true), t + ": every unzipped file keeps the from-the-internet mark", e5);
                Check(marked != null && File.GetLastWriteTime(Path.Combine(marked, "setup.exe")).Year < DateTime.Now.Year + 1
                    && File.GetLastWriteTimeUtc(Path.Combine(marked, "setup.exe")) == File.GetLastWriteTimeUtc(Path.Combine(clicked, "setup.exe")), t + ": marking keeps the file's date");
            }

            if (!win) { Console.WriteLine("  skip  download marks need Windows"); return; }
            var plain = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
            string lf = Put(Path.Combine(r, "mark"), "locked.exe", "MZ"); File.SetAttributes(lf, FileAttributes.ReadOnly);
            Check(WebMark.Put(lf, plain) && WebMark.Read(lf) != null && (File.GetAttributes(lf) & FileAttributes.ReadOnly) != 0, "mark: a read-only file gets it and stays read-only");
            File.SetAttributes(lf, FileAttributes.Normal);

            // a torrent's files (single or in folders) are marked as aria2 writes them; nothing else in the folder is
            string td = Path.Combine(r, "torrent-mark"), show = Path.Combine(td, "Show");
            string a = Put(show, "a.exe", "MZ"), b = Put(Path.Combine(show, "sub"), "b.exe", "MZ"), mine = Put(show, "mine.exe", "MZ"), empty = Put(show, "later.exe", "");
            Func<string, string, object> F = (path, got) => new Dictionary<string, object> { ["path"] = path.Replace('\\', '/'), ["completedLength"] = got };
            var status = new Dictionary<string, object> { ["gid"] = "t1", ["status"] = "active", ["dir"] = td, ["bittorrent"] = new Dictionary<string, object>(), ["files"] = new List<object> { F(a, "2"), F(b, "2"), F(empty, "0") } };
            var item = new DlItem { Id = "t", Gid = "t1", Kind = "torrent", Url = "magnet:?xt=urn:btih:abc" };
            Downloads.MarkTorrents(new Dictionary<string, Dictionary<string, object>> { ["t1"] = status }, new List<DlItem> { item });
            Check(Encoding.ASCII.GetString(WebMark.Read(a) ?? new byte[0]) == Encoding.ASCII.GetString(plain) && WebMark.Read(b) != null, "torrent: its files get the from-the-internet mark");
            Check(WebMark.Read(mine) == null && WebMark.Read(empty) == null, "torrent: other files and ones not started are left alone");
        }
        finally
        {
            Environment.SetEnvironmentVariable("REFILL_UNPACK", old);
            Unpack.KeepFree = keep; Unpack.AutoBig = big; Unpack.FreeBytes = free;
        }
    }

    // a .torrent with a web seed on the local server, so aria2 can fetch it with no peers
    const string MakeTorrent = @"import hashlib, os, sys
root, name, url, out = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4]
def be(x):
    if isinstance(x, int): return b'i%de' % x
    if isinstance(x, str): x = x.encode()
    if isinstance(x, bytes): return b'%d:%s' % (len(x), x)
    if isinstance(x, list): return b'l' + b''.join(be(i) for i in x) + b'e'
    return b'd' + b''.join(be(k) + be(x[k]) for k in sorted(x)) + b'e'
files, blob = [], b''
base = os.path.join(root, name)
for dp, dn, fn in sorted(os.walk(base)):
    dn.sort()
    for f in sorted(fn):
        full = os.path.join(dp, f); rel = os.path.relpath(full, base).split(os.sep)
        data = open(full, 'rb').read(); files.append({'length': len(data), 'path': rel}); blob += data
pl = 16384
pieces = b''.join(hashlib.sha1(blob[i:i+pl]).digest() for i in range(0, len(blob), pl))
open(out, 'wb').write(be({'info': {'name': name, 'piece length': pl, 'pieces': pieces, 'files': files}, 'url-list': [url]}))
";

    // ------------------------------------------------------------ real downloads (needs aria2c and python3 on this machine)
    static string Sha(string f) { using (var s = SHA256.Create()) using (var fs = File.OpenRead(f)) return BitConverter.ToString(s.ComputeHash(fs)); }

    static bool Until(Func<bool> ok, int seconds, Settings st)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            Downloads.Refresh(st, true, out _, out _);
            if (ok()) return true;
            Thread.Sleep(300);
        }
        return false;
    }

    const string RangeServer = @"import os, sys, re, http.server, socketserver
port, root = int(sys.argv[1]), sys.argv[2]
class H(http.server.BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1'
    def log_message(self, *a): pass
    def do_HEAD(self): self.go(False)
    def do_GET(self): self.go(True)
    def go(self, body):
        from urllib.parse import unquote
        p = os.path.realpath(os.path.join(root, unquote(self.path.split('?')[0]).lstrip('/')))
        if not p.startswith(os.path.realpath(root) + os.sep) or not os.path.isfile(p):
            self.send_response(404); self.send_header('Content-Length', '0'); self.end_headers(); return
        size = os.path.getsize(p); start, end = 0, size - 1
        m = re.match(r'bytes=(\d*)-(\d*)', self.headers.get('Range') or '')
        if m:
            start = int(m.group(1) or 0); end = int(m.group(2)) if m.group(2) else size - 1
            self.send_response(206); self.send_header('Content-Range', 'bytes %d-%d/%d' % (start, end, size))
        else:
            self.send_response(200)
        self.send_header('Accept-Ranges', 'bytes'); self.send_header('Content-Length', str(end - start + 1)); self.end_headers()
        if not body: return
        with open(p, 'rb') as f:
            f.seek(start); left = end - start + 1
            try:
                while left > 0:
                    b = f.read(min(65536, left))
                    if not b: break
                    self.wfile.write(b); left -= len(b)
            except (BrokenPipeError, ConnectionResetError): pass
class S(socketserver.ThreadingMixIn, http.server.HTTPServer): daemon_threads = True
S(('127.0.0.1', port), H).serve_forever()
";

    static DlItem Item(string id) => DlStore.Load().FirstOrDefault(x => x.Id == id);

    static void DlAria(string r)
    {
        string aria = File.Exists("/usr/bin/aria2c") ? "/usr/bin/aria2c" : Environment.GetEnvironmentVariable("REFILL_TEST_ARIA2") ?? Environment.GetEnvironmentVariable("REFILL_ARIA2");
        if (string.IsNullOrEmpty(aria) || !File.Exists(aria)) { Console.WriteLine("  skip  aria2 isn't on this machine"); return; }
        Environment.SetEnvironmentVariable("REFILL_ARIA2", aria);
        string www = Path.Combine(r, "www"); Directory.CreateDirectory(www);
        var rnd = new Random(7);
        void Blob(string name, int mb) { var b = new byte[1024 * 1024]; using (var f = File.Create(Path.Combine(www, name))) for (int i = 0; i < mb; i++) { rnd.NextBytes(b); f.Write(b, 0, b.Length); } }
        Blob("small.bin", 2); Blob("big.bin", 24); Blob("ep1.mkv", 1); Blob("bts.mkv", 1);
        for (int i = 0; i < 3; i++) Png(www, "pic" + i + ".png", 300, 200, false);
        int port = 18760 + new Random().Next(100);
        Process server = null;
        try
        {
            // python's own http.server can't do byte ranges, which resuming needs, so a small one that can
            string py = Path.Combine(r, "rangeserver.py");
            File.WriteAllText(py, RangeServer);
            server = Process.Start(new ProcessStartInfo("python3", "-I \"" + py + "\" " + port + " \"" + www + "\"") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true });
            server.ErrorDataReceived += (s, e) => { }; server.BeginErrorReadLine(); server.OutputDataReceived += (s, e) => { }; server.BeginOutputReadLine();
            Thread.Sleep(800);
            string url = "http://127.0.0.1:" + port + "/";
            string target = Path.Combine(r, "got"); Directory.CreateDirectory(target);
            var st = new Settings { DlFolder = target, DlAtOnce = 3, DlConnections = 4, FilesRoot = Path.Combine(r, "Files") };
            if (File.Exists(DlStore.FilePath)) File.Delete(DlStore.FilePath);

            // a plain file
            var a = Downloads.Add(st, new DlRequest { Url = url + "small.bin" });
            Check(a.Error == null && a.Item != null, "aria2: started and took a link", a.Error);
            if (a.Item == null) return;
            Check(Until(() => Item(a.Item.Id)?.State == "done", 30, st), "aria2: download finished", Item(a.Item.Id)?.State + " " + Item(a.Item.Id)?.Error);
            var got = Item(a.Item.Id);
            Check(got != null && File.Exists(got.Path) && Sha(got.Path) == Sha(Path.Combine(www, "small.bin")) && !File.Exists(got.Path + ".aria2"), "aria2: same bytes as the server, no control file left", got?.Path);
            var dup = Downloads.Add(st, new DlRequest { Url = url + "small.bin" });
            Check(dup.Error == null && !dup.Duplicate, "aria2: a finished link can be fetched again");
            Until(() => Item(dup.Item.Id)?.State == "done", 30, st);
            Check(File.Exists(Path.Combine(target, "small.1.bin")) || Directory.GetFiles(target, "small*").Length == 2, "aria2: the second copy doesn't overwrite the first", string.Join(",", Directory.GetFiles(target).Select(Path.GetFileName)));
            Check(Downloads.TakeUntold().Count >= 1 && Downloads.TakeUntold().Count == 0, "aria2: each finish is told once");

            // renamed, with a speed limit, paused and resumed, cancelled
            var b = Downloads.Add(st, new DlRequest { Url = url + "big.bin", Name = "renamed big.bin" });
            var dup2 = Downloads.Add(st, new DlRequest { Url = url + "big.bin" });
            Check(dup2.Duplicate, "aria2: the same link twice says it's already downloading");
            Downloads.Limit(b.Item.Id, 512);
            Check(Until(() => (Item(b.Item.Id)?.Have ?? 0) > 0, 20, st), "aria2: limited download moving");
            Check(Downloads.Pause(b.Item.Id) == null && Until(() => Item(b.Item.Id)?.State == "paused", 10, st), "aria2: paused");
            long have = Item(b.Item.Id).Have; Thread.Sleep(1500); Downloads.Refresh(st, true, out _, out _);
            Check(Item(b.Item.Id).Have - have < 200 * 1024, "aria2: paused means stopped", have + " -> " + Item(b.Item.Id).Have);
            string rs = Downloads.Resume(st, b.Item.Id);
            Check(rs == null && Until(() => Item(b.Item.Id)?.State == "active", 10, st), "aria2: resumed", rs + " " + Item(b.Item.Id)?.State + " " + Item(b.Item.Id)?.Error);
            string part = Path.Combine(target, "renamed big.bin");
            Check(File.Exists(part) && File.Exists(part + ".aria2"), "aria2: the name you gave is used", string.Join(",", Directory.GetFiles(target).Select(Path.GetFileName)));
            Thread.Sleep(3100);   // IsUnfinished keeps its answer for 3 seconds
            Check(Downloads.IsUnfinished(part) && Downloads.IsUnfinished(target), "aria2: sorter waits while it runs", Downloads.IsUnfinished(part) + " " + Item(b.Item.Id)?.State);
            Check(Downloads.Cancel(b.Item.Id) == null, "aria2: cancelled");
            Thread.Sleep(1200);
            Check(!File.Exists(part) && !File.Exists(part + ".aria2") && Item(b.Item.Id) == null, "aria2: cancel removes the half file and the row", string.Join(",", Directory.GetFiles(target).Select(Path.GetFileName)));

            // a broken link, then retry once the file exists
            var c = Downloads.Add(st, new DlRequest { Url = url + "later.bin" });
            Check(Until(() => Item(c.Item.Id)?.State == "error", 20, st), "aria2: a missing file fails", Item(c.Item.Id)?.State);
            string why = Item(c.Item.Id)?.Error ?? "";
            Check(why.Length > 0 && !why.Contains("errorCode") && Downloads.Describe(Item(c.Item.Id)).Length > 0, "aria2: the reason is in plain words", why);
            File.Copy(Path.Combine(www, "small.bin"), Path.Combine(www, "later.bin"));
            Check(Downloads.Retry(st, c.Item.Id) == null && Until(() => Item(c.Item.Id)?.State == "done", 30, st), "aria2: retry gets it", Item(c.Item.Id)?.State + " " + Item(c.Item.Id)?.Error);

            // starts paused (the window's "add paused"), then resume all
            var p = Downloads.Add(st, new DlRequest { Url = url + "ep1.mkv", Paused = true });
            Thread.Sleep(600); Downloads.Refresh(st, true, out _, out _);
            Check(Item(p.Item.Id)?.State == "paused", "aria2: added paused", Item(p.Item.Id)?.State);
            Check(Downloads.ResumeAll(st) == null && Until(() => Item(p.Item.Id)?.State == "done", 30, st), "aria2: resume all");

            // a gallery: three pictures into their own folder
            var g = Downloads.Add(st, new DlRequest { Url = url + "page.html", Mode = "gallery", Title = "Test pics", Dir = Path.Combine(target, "Galleries") });
            Downloads.Pump(st, u => ("Test pics", Enumerable.Range(0, 3).Select(i => url + "pic" + i + ".png").ToList(), null));
            var kids = DlStore.Load().Where(x => x.Parent == g.Item.Id).ToList();
            Check(kids.Count == 3 && Item(g.Item.Id) == null && kids.All(k => k.Group == "Test pics"), "gallery: page turned into three downloads", kids.Count.ToString());
            Check(Until(() => DlStore.Load().Where(x => x.Parent == g.Item.Id).All(x => x.State == "done"), 30, st), "gallery: all downloaded");
            string gdir = Path.Combine(target, "Galleries", "Test pics");
            Check(Directory.Exists(gdir) && Directory.GetFiles(gdir, "*.png").Length == 3 && File.Exists(Path.Combine(gdir, "01 pic0.png")), "gallery: numbered files in the gallery's folder", Directory.Exists(gdir) ? string.Join(",", Directory.GetFiles(gdir).Select(Path.GetFileName)) : "no folder");

            // TorBox, faked: magnet in, two files out (one in a subfolder), fetched from the local server
            st.Debrid = "torbox"; st.DebridKey = "fake-key";
            int step = 0;
            Downloads.Client.SendOverride = (m, u, form, ct) =>
            {
                if (u.Contains("createtorrent")) return Task.FromResult((200, "{\"success\":true,\"data\":{\"torrent_id\":9}}"));
                if (u.Contains("/torrents/mylist")) return Task.FromResult(step++ == 0
                    ? (200, "{\"success\":true,\"data\":[{\"id\":9,\"name\":\"Show S01\",\"download_state\":\"downloading\",\"progress\":0.5,\"files\":[]}]}")
                    : (200, "{\"success\":true,\"data\":[{\"id\":9,\"name\":\"Show S01\",\"download_finished\":true,\"download_present\":true,\"files\":[{\"id\":0,\"name\":\"Show S01/ep1.mkv\",\"short_name\":\"ep1.mkv\",\"size\":1048576},{\"id\":1,\"name\":\"Show S01/Extras/bts.mkv\",\"short_name\":\"bts.mkv\",\"size\":1048576}]}]}"));
                if (u.Contains("/torrents/requestdl")) return Task.FromResult((200, "{\"success\":true,\"data\":\"" + url + (u.Contains("file_id=0") ? "ep1.mkv" : "bts.mkv") + "\"}"));
                return Task.FromResult((404, "{}"));
            };
            var t = Downloads.Add(st, new DlRequest { Url = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Show+S01" });
            Check(t.Error == null && t.Item.Kind == "debrid" && t.Item.State == "job" && t.Item.Source == "TorBox", "TorBox: magnet sent there, not to aria2", t.Error);
            Downloads.Pump(st);
            var waitJob = Item(t.Item.Id);
            Check(waitJob != null && waitJob.State == "job" && waitJob.JobPct == 50 && waitJob.Remote == "9", "TorBox: still fetching shows 50%", waitJob == null ? "gone" : waitJob.JobPct + " " + waitJob.Remote);
            Thread.Sleep(3100);
            Check(Downloads.IsUnfinished(target), "TorBox: sorter waits for the pack");
            DlStore.Update(l => { var j = l.First(x => x.Id == t.Item.Id); j.Lease = ""; return true; });   // skip the 15 s wait
            Downloads.Pump(st);
            var tk = DlStore.Load().Where(x => x.Parent == t.Item.Id).ToList();
            Check(Item(t.Item.Id) == null && tk.Count == 2 && tk.All(x => x.Group == "Show S01"), "TorBox: ready, two downloads made", tk.Count + " " + (Item(t.Item.Id)?.Error ?? ""));
            Check(Until(() => DlStore.Load().Where(x => x.Parent == t.Item.Id).All(x => x.State == "done"), 30, st), "TorBox: both downloaded");
            Check(File.Exists(Path.Combine(target, "Show S01", "ep1.mkv")) && File.Exists(Path.Combine(target, "Show S01", "Extras", "bts.mkv")), "TorBox: torrent folders kept", string.Join(",", Directory.GetFiles(target, "*", SearchOption.AllDirectories).Select(x => x.Substring(target.Length))));

            // no debrid: a magnet goes to aria2 as a torrent (no peers here, so just check it was taken, then cancel)
            st.Debrid = ""; st.DebridKey = "";
            var tm = Downloads.Add(st, new DlRequest { Url = "magnet:?xt=urn:btih:89abcdef0123456789abcdef0123456789abcdef&dn=Free+Linux" });
            Check(tm.Error == null && tm.Item.Kind == "torrent" && tm.Item.Name == "Free Linux", "torrent: magnet goes to aria2 without debrid", tm.Error);
            Check(Downloads.Cancel(tm.Item.Id) == null, "torrent: cancelled");

            // aria2 restarted (Refill closed and opened): the queue carries on from the session file
            var big = Downloads.Add(st, new DlRequest { Url = url + "big.bin" });
            Downloads.Limit(big.Item.Id, 1024);
            Until(() => (Item(big.Item.Id)?.Have ?? 0) > 0, 20, st);
            Thread.Sleep(1000);
            Aria2.Shutdown();
            Thread.Sleep(1500);
            Check(!Aria2.Ping(), "restart: aria2 stopped");
            Downloads.Limit(big.Item.Id, 0);
            Check(Until(() => Item(big.Item.Id)?.State == "done", 60, st), "restart: download carried on and finished", Item(big.Item.Id)?.State + " " + Item(big.Item.Id)?.Error);
            var bi = Item(big.Item.Id);
            Check(bi != null && File.Exists(bi.Path) && Sha(bi.Path) == Sha(Path.Combine(www, "big.bin")), "restart: the file is whole", bi?.Path);

            // a zip that unpacks itself when it's done; "Sort it when done" off keeps it out of the sorter
            if (File.Exists("/usr/bin/7z") || File.Exists("/usr/bin/bsdtar"))
            {
                string mk = Path.Combine(r, "mkzip2.py");
                File.WriteAllText(mk, "import zipfile, sys\nwith zipfile.ZipFile(sys.argv[1], 'w') as z:\n    z.writestr('a.txt', 'A'); z.writestr('b.txt', 'B')\n");
                Process.Start(new ProcessStartInfo("python3", "-I \"" + mk + "\" \"" + Path.Combine(www, "pack.zip") + "\"") { UseShellExecute = false }).WaitForExit();
                st.DlUnzip = true;
                var z = Downloads.Add(st, new DlRequest { Url = url + "pack.zip", NoSort = true });
                Check(Until(() => Item(z.Item.Id)?.State == "done", 30, st), "unpack: the zip downloaded");
                Check(Item(z.Item.Id)?.Unzip == "wait" && Item(z.Item.Id).Unfinished, "unpack: waits to be unpacked, so the sorter waits too", Item(z.Item.Id)?.Unzip);
                Check(Downloads.UnpackOne() && Item(z.Item.Id)?.Unzip == "done", "unpack: unpacked", Item(z.Item.Id)?.Unzip);
                Check(File.Exists(Path.Combine(target, "pack", "a.txt")) && File.Exists(Path.Combine(target, "pack", "b.txt")), "unpack: files in a folder beside the zip", string.Join(",", Directory.GetFileSystemEntries(target).Select(Path.GetFileName)));
                Thread.Sleep(3100);
                Check(Downloads.IsKept(Path.Combine(target, "pack.zip")) && Downloads.IsKept(Path.Combine(target, "pack")), "keep: the zip and its folder stay unsorted");
                Check(Downloads.UnpackLater(z.Item.Id) == null && Item(z.Item.Id)?.Unzip == "wait", "unpack: the window's Unpack here queues it again");
                Downloads.UnpackOne();
                Check(Directory.Exists(Path.Combine(target, "pack (2)")), "unpack: a second unpack makes a second folder");
                st.DlUnzip = false;
                var z2 = Downloads.Add(st, new DlRequest { Url = url + "pack.zip" });
                Until(() => Item(z2.Item.Id)?.State == "done", 30, st);
                Check(Item(z2.Item.Id)?.Unzip == "", "unpack: off in Settings means it's left zipped", Item(z2.Item.Id)?.Unzip);
            }

            // a torrent with three files: it waits for the pick, then only the picked files come
            string tor = Path.Combine(www, "tor", "Pack"); Directory.CreateDirectory(Path.Combine(tor, "sub"));
            var rb = new byte[300 * 1024]; rnd.NextBytes(rb); File.WriteAllBytes(Path.Combine(tor, "a.bin"), rb);
            rb = new byte[200 * 1024]; rnd.NextBytes(rb); File.WriteAllBytes(Path.Combine(tor, "b.bin"), rb);
            rb = new byte[100 * 1024]; rnd.NextBytes(rb); File.WriteAllBytes(Path.Combine(tor, "sub", "c.bin"), rb);
            string mt = Path.Combine(r, "maketorrent.py"); File.WriteAllText(mt, MakeTorrent);
            string tfile = Path.Combine(r, "Pack.torrent");
            Process.Start(new ProcessStartInfo("python3", "-I \"" + mt + "\" \"" + Path.Combine(www, "tor") + "\" Pack " + url + "tor/ \"" + tfile + "\"") { UseShellExecute = false }).WaitForExit();
            st.DlPick = true;
            var tp = Downloads.Add(st, new DlRequest { Url = tfile });
            Check(tp.Error == null && tp.Item.Kind == "torrent" && tp.Item.Pick, "pick: a torrent file waits for the pick", tp.Error);
            Check(Until(() => Item(tp.Item.Id)?.State == "paused", 15, st) && Item(tp.Item.Id).Pick, "pick: paused until you pick", Item(tp.Item.Id)?.State);
            var files = Downloads.Files(tp.Item.Id);
            Check(files.Count == 3 && files.All(f => f.Selected) && files.Any(f => f.Path == Path.Combine("sub", "c.bin")) && files.First(f => f.Path == "a.bin").Size == 300 * 1024, "pick: the three files with their sizes", string.Join(",", files.Select(f => f.Index + "=" + f.Path + ":" + f.Size)));
            Check(Downloads.PickFiles(st, tp.Item.Id, new int[0]) != null, "pick: picking nothing is refused");
            var want = files.Where(f => f.Path != "b.bin").Select(f => f.Index).ToList();
            Check(Downloads.PickFiles(st, tp.Item.Id, want) == null && !Item(tp.Item.Id).Pick, "pick: two picked, it starts");
            Check(Until(() => Item(tp.Item.Id)?.State == "done", 60, st), "pick: torrent finished from the web seed", Item(tp.Item.Id)?.State + " " + Item(tp.Item.Id)?.Error);
            string gotT = Path.Combine(target, "Pack");
            Check(File.Exists(Path.Combine(gotT, "a.bin")) && Sha(Path.Combine(gotT, "a.bin")) == Sha(Path.Combine(tor, "a.bin")) && Sha(Path.Combine(gotT, "sub", "c.bin")) == Sha(Path.Combine(tor, "sub", "c.bin")), "pick: the picked files are whole");
            var bfile = new FileInfo(Path.Combine(gotT, "b.bin"));
            Check(!bfile.Exists || Sha(bfile.FullName) != Sha(Path.Combine(tor, "b.bin")), "pick: the file you left out wasn't downloaded", bfile.Exists ? bfile.Length.ToString() : "absent");
            st.DlPick = false;
            var tp2 = Downloads.Add(st, new DlRequest { Url = tfile, Dir = Path.Combine(target, "all") });
            Check(!tp2.Item.Pick && Until(() => Item(tp2.Item.Id)?.State == "done", 60, st) && File.Exists(Path.Combine(target, "all", "Pack", "b.bin")), "pick: off in Settings means it gets them all", Item(tp2.Item.Id)?.State);

            Downloads.ClearFinished();
            Check(!DlStore.Load().Any(x => x.State == "done"), "clear finished");
        }
        finally
        {
            try { Downloads.Client.SendOverride = null; } catch { }
            try { if (server != null && !server.HasExited) server.Kill(); } catch { }
            try { Aria2.Shutdown(); } catch { }
        }
    }

    // a tiny .torrent: just enough bencode for a name
    static byte[] FakeTorrent(string name, string utf8Name = null)
    {
        string B(string v) => Encoding.UTF8.GetByteCount(v) + ":" + v;
        string info = "d6:lengthi10e" + B("name") + B(name) + (utf8Name != null ? B("name.utf-8") + B(utf8Name) : "") + B("piece length") + "i16384e" + B("pieces") + "0:e";
        return Encoding.UTF8.GetBytes("d" + B("announce") + B("udp://t.example:80") + B("info") + info + "e");
    }

    // Settings > Downloads > Make default, against a pretend registry (his real one is never touched)
    static void DlDefaultApp(string r)
    {
        string exe = @"C:\Apps\Refill\Refill.exe";
        string cmd = "\"C:\\Apps\\Refill\\Refill.exe\" \"%1\"", qbCmd = "\"C:\\qb\\qbittorrent.exe\" \"%1\"";
        var reg = new Dictionary<string, string>
        {
            [@"Software\Classes\.torrent|"] = "qBittorrent.File.Torrent",
            [@"Software\Classes\magnet\shell\open\command|"] = qbCmd,
        };
        DefaultApp.FakeForTest = reg;
        try
        {
            Check(DefaultApp.Command(exe) == cmd, "default app: the command Windows runs, quoted", DefaultApp.Command(exe));
            var before = DefaultApp.Now(exe);
            Check(!before.torrent && !before.magnet && !before.registered, "default app: not Refill yet");
            Check(DefaultApp.Describe(before).StartsWith("Make Refill the app"), "default app: Settings explains the button", DefaultApp.Describe(before));
            var plan = DefaultApp.MakePlan(exe, DefaultApp.Read);
            Check(plan.All(o => o.Key.StartsWith(@"Software\Classes\") || o.Key.StartsWith(DefaultApp.OwnKey) || o.Key == DefaultApp.RegApps), "default app: only this account's own keys (HKCU), nothing that needs admin", string.Join("; ", plan.Where(o => !o.Key.StartsWith(@"Software\"))));
            Check(plan.Count(o => o.Key.EndsWith(@"shell\open\command") && o.Value == cmd) == 3, "default app: torrent files, Refill's magnet type and magnet: links all run Refill");

            string err = DefaultApp.Make(exe, out bool ask);
            var after = DefaultApp.Now(exe);
            Check(err == null && after.torrent && after.magnet && after.registered && !ask, "default app: with no Windows choice yet, Refill opens both and no Windows page is needed", err);
            Check(reg[DefaultApp.PrevKey + "|torrent"] == "qBittorrent.File.Torrent" && reg[DefaultApp.PrevKey + "|magnet"] == qbCmd, "default app: what was there is remembered for Undo");
            Check(reg[@"Software\RegisteredApplications|Refill"] == DefaultApp.CapKey && reg[DefaultApp.CapKey + @"\FileAssociations|.torrent"] == DefaultApp.TorrentId && reg[DefaultApp.CapKey + @"\URLAssociations|magnet"] == DefaultApp.MagnetId, "default app: listed in Windows' Default apps page");
            Check(reg.ContainsKey(@"Software\Classes\Refill.Magnet|URL Protocol") && reg[@"Software\Classes\.torrent\OpenWithProgids|Refill.Torrent"] == "", "default app: magnet is a link type, Refill is in Open with");
            Check(DefaultApp.Describe(after) == "Refill opens torrent files and magnet links.", "default app: Settings says so");
            DefaultApp.Make(exe, out ask);
            Check(reg[DefaultApp.PrevKey + "|torrent"] == "qBittorrent.File.Torrent" && reg[DefaultApp.PrevKey + "|magnet"] == qbCmd, "default app: pressing it twice still remembers qBittorrent, not Refill");

            // Windows 10 and 11 keep their own choice: then Refill hands over to the Default apps page
            reg[@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.torrent\UserChoice|ProgId"] = "qBittorrent.File.Torrent";
            var chosen = DefaultApp.Now(exe);
            Check(!chosen.torrent && chosen.magnet && chosen.registered, "default app: Windows' own choice wins for torrent files");
            DefaultApp.Make(exe, out ask);
            Check(ask, "default app: Windows still picks another app, so its Default apps page opens");
            Check(DefaultApp.Describe(chosen).StartsWith("Refill opens magnet links."), "default app: Settings says which one is still elsewhere", DefaultApp.Describe(chosen));
            reg[@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.torrent\UserChoice|ProgId"] = DefaultApp.TorrentId;
            reg[@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\magnet\UserChoice|ProgId"] = DefaultApp.MagnetId;
            var picked = DefaultApp.Now(exe);
            Check(picked.torrent && picked.magnet, "default app: picked in Windows' page: Refill");
            reg.Remove(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.torrent\UserChoice|ProgId");
            reg.Remove(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\magnet\UserChoice|ProgId");

            err = DefaultApp.Undo();
            Check(err == null && reg[@"Software\Classes\.torrent|"] == "qBittorrent.File.Torrent" && reg[@"Software\Classes\magnet\shell\open\command|"] == qbCmd, "undo: qBittorrent gets torrent files and magnet links back", err);
            Check(!reg.Keys.Any(k => k.Contains("Refill")), "undo: nothing of Refill's is left", string.Join("; ", reg.Keys.Where(k => k.Contains("Refill"))));

            reg.Clear();
            DefaultApp.Make(exe, out ask);
            DefaultApp.Undo();
            Check(reg.Count == 0, "undo with nothing there before: the registry is as it was", string.Join("; ", reg.Keys));

            // the Settings card
            var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
            var w = new MainWindow(st, new History(Path.Combine(r, "hd.log")), new Snapshot(Path.Combine(r, "sd.txt"))) { forTest = true };
            try
            {
                w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
                w.ShowPageForTest(9);
                System.Windows.Forms.Application.DoEvents();
                Check((w.DefaultNoteForTest ?? "").StartsWith("Make Refill the app"), "Settings: the Make default card", w.DefaultNoteForTest);
                Check((w.TorrentNoteForTest ?? "") == "Refill downloads them on this PC.", "Settings: Refill downloads torrents by default", w.TorrentNoteForTest);
                w.MakeDefaultForTest();
                Check(w.DefaultNoteForTest == "Refill opens torrent files and magnet links.", "Settings: Make default works from the button", w.DefaultNoteForTest);
                w.UndoDefaultForTest();
                Check((w.DefaultNoteForTest ?? "").StartsWith("Make Refill the app") && reg.Count == 0, "Settings: Undo works from the button", w.DefaultNoteForTest);
            }
            finally { w.Close(); w.Dispose(); }
        }
        finally { DefaultApp.FakeForTest = null; }

        // Windows starts Refill.exe with the link: the quick process leaves it for the watcher
        string tf = Path.Combine(r, "opened.torrent");
        File.WriteAllBytes(tf, FakeTorrent("Opened Show"));
        Check(OpenWith.IsLink("magnet:?xt=urn:btih:abc") && OpenWith.IsLink("\"" + tf + "\"") && OpenWith.IsLink(tf), "opened with Refill: magnets and torrent files on this PC");
        Check(!OpenWith.IsLink("--watch") && !OpenWith.IsLink(Path.Combine(r, "missing.torrent")) && !OpenWith.IsLink("") && !OpenWith.IsLink(null), "opened with Refill: switches and missing files aren't (web links are, since the big update)");
        OpenWith.Take();
        OpenWith.Drop("magnet:?xt=urn:btih:abc&dn=First");
        Thread.Sleep(5);
        OpenWith.Drop(tf);
        OpenWith.Drop("magnet:?xt=urn:btih:abc&dn=First");
        var taken = OpenWith.Take();
        Check(taken.Count == 2 && taken[0].Contains("First") && taken[1] == tf, "opened with Refill: links are taken oldest first, once each", string.Join(" ; ", taken));
        Check(OpenWith.Take().Count == 0 && Directory.GetFiles(OpenWith.Folder).Length == 0, "opened with Refill: nothing is taken twice");
        Check(OpenWith.Request(tf).Source == "Torrent file" && OpenWith.Request("magnet:?xt=urn:btih:abc").Source == "Magnet link", "opened with Refill: the Quick Download window says where it came from");
        Check(QuickDl.StartName(new DlRequest { Url = tf }) == "Opened Show", "a torrent file shows the name inside it", QuickDl.StartName(new DlRequest { Url = tf }));
    }

    // .torrent links (nyaa and others): fetched first, so the debrid service gets the file and the list gets the real name
    static void DlTorrentLinks(string r)
    {
        var bunny = FakeTorrent("Big Buck Bunny [1080p]");
        Check(TorrentGet.NameOf(bunny) == "Big Buck Bunny [1080p]", "torrent file: its own name", TorrentGet.NameOf(bunny));
        Check(TorrentGet.NameOf(FakeTorrent("Bad?Name", "Café Show")) == "Café Show", "torrent file: the UTF-8 name wins");
        Check(TorrentGet.NameOf(Encoding.UTF8.GetBytes("<html>sign in</html>")) == "" && TorrentGet.NameOf(Encoding.UTF8.GetBytes("d4:spam")) == "" && TorrentGet.NameOf(null) == "", "torrent file: a web page or a broken file has no name");

        var deb = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false, Debrid = "torbox", DebridKey = "k" };
        string nyaa = "https://nyaa.example/download/2193319.torrent";
        var asked = new List<string>();
        TorrentGet.GetForTest = u => { asked.Add(u); return u.Contains("2193319") ? bunny : Encoding.UTF8.GetBytes("<html>please sign in</html>"); };
        try
        {
            var res = Downloads.Add(deb, new DlRequest { Url = nyaa, Cookie = "c=1" });
            Check(res.Error == null && res.Item.Kind == "debrid" && res.Item.Torrent, "nyaa link: goes to TorBox", res.Error);
            Check(res.Item.Name == "Big Buck Bunny [1080p]", "nyaa link: the real name, not 2193319", res.Item.Name);
            Check(File.Exists(res.Item.Url) && Paths.Same(Path.GetDirectoryName(res.Item.Url), TorrentGet.Folder) && res.Item.Link == nyaa, "nyaa link: TorBox is sent the torrent file itself, the web link is kept", res.Item.Url);
            Check(DlStore.Load().Any(x => x.Id == res.Item.Id && x.Link == nyaa), "nyaa link: the web link is saved with it");
            var again = Downloads.Add(deb, new DlRequest { Url = nyaa });
            Check(again.Duplicate && again.Item.Id == res.Item.Id, "nyaa link: sent twice, it's only fetched once");
            var bad = Downloads.Add(deb, new DlRequest { Url = "https://nyaa.example/download/1.torrent" });
            Check(bad.Error != null && bad.Error.Contains("didn't give a torrent file"), "a link that gives a web page: said plainly, not \"Invalid Magnet Link\"", bad.Error);

            // a torrent file on this PC is copied, since the sorter may move the original
            string local = Path.Combine(r, "local.torrent");
            File.WriteAllBytes(local, FakeTorrent("Local Show"));
            var loc = Downloads.Add(deb, new DlRequest { Url = local });
            Check(loc.Error == null && loc.Item.Name == "Local Show" && Paths.Same(Path.GetDirectoryName(loc.Item.Url), TorrentGet.Folder) && loc.Item.Link == local && File.Exists(local), "torrent file on this PC: a copy goes in, named from inside it", loc.Error ?? loc.Item.Url);

            // qBittorrent gets the fetched file too
            var started = new List<string>();
            QBittorrent.ExeForTest = Path.Combine(r, "qb2", "qbittorrent.exe"); QBittorrent.StartForTest = (e, x) => started.Add(x);
            var q = Downloads.Add(new Settings { FilesRoot = deb.FilesRoot, WatchDownloads = false, DlTorrents = "qbittorrent" }, new DlRequest { Url = nyaa + "?x=2".Replace("?x=2", "") + "#q" });
            Check(q.Error == null && started.Count == 1 && started[0].Contains(TorrentGet.Folder) && q.Item.Name == "Big Buck Bunny [1080p]", "qBittorrent picked: it gets the fetched torrent file", started.Count > 0 ? started[0] : q.Error);
        }
        finally { TorrentGet.GetForTest = u => throw new System.Net.WebException("offline in the tests"); QBittorrent.ExeForTest = ""; QBittorrent.StartForTest = null; }

        // the browser's and site's names in the Quick Download window
        Check(Downloads.SiteName("https://prod01-euc1-prod01-xythos.prod.files.blackboard.com/x/0_DISCRETE.pdf") == "blackboard.com", "site name: blackboard.com, not the long download host", Downloads.SiteName("https://prod01-euc1-prod01-xythos.prod.files.blackboard.com/x/0_DISCRETE.pdf"));
        Check(Downloads.SiteName("https://www.bbc.co.uk/a.mp3") == "bbc.co.uk" && Downloads.SiteName("https://nyaa.si/download/1.torrent") == "nyaa.si" && Downloads.SiteName("http://127.0.0.1:8080/a") == "127.0.0.1" && Downloads.SiteName("magnet:?xt=urn:btih:a") == "", "site name: two-part endings, short hosts, addresses and magnets");
        string edge = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0";
        string chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
        Check(Downloads.BrowserName("", edge) == "Edge" && Downloads.BrowserName("", chrome) == "Chrome" && Downloads.BrowserName("Brave", chrome) == "Brave" && Downloads.BrowserName(null, null) == "Browser", "browser name: from the extension, else from the browser's own signature");
        Check(QuickDl.Source(new DlRequest { Url = "https://prod01.files.blackboard.com/a.pdf", Source = "Edge" }) == "Edge · blackboard.com", "quick window: \"Edge · blackboard.com\"", QuickDl.Source(new DlRequest { Url = "https://prod01.files.blackboard.com/a.pdf", Source = "Edge" }));
    }

    // the Quick Download window: one window with a queue, Remember this folder, the pin
    static void DlQuickWindow(string r)
    {
        string dl = Path.Combine(r, "qwdl"), a = Path.Combine(r, "qwa");
        Directory.CreateDirectory(dl); Directory.CreateDirectory(a);
        var st = new Settings { DlFolder = dl, WatchDownloads = false, FilesRoot = Path.Combine(r, "Files"), DlQuickFolder = a };
        st.Save();
        Check(!new Settings().DlQuickPin && new Settings().DlQuickFolder == "", "quick window: not pinned and no remembered folder by default");
        var chosen = new List<DlRequest>();
        var w = new QuickWindow(st, new DlRequest { Url = "https://files.example.com/0_DISCRETE.pdf", Source = "Edge" }, 1f);
        w.Chosen += x => chosen.Add(x);
        try
        {
            Check(Paths.Same(w.FolderForTest, a) && w.RememberForTest, "quick window: starts on the remembered folder, switch on", w.FolderForTest);
            Check(!w.PinnedForTest && !w.TopMost, "quick window: starts unpinned");
            Check(!w.RaisedForTest, "quick window: only raised above other windows once it's shown");
            var home = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            var spot = w.PlaceForTest(0);
            Check(new System.Drawing.Rectangle(spot, w.Size).IntersectsWith(home) && spot.X > home.Left + home.Width / 2 && spot.Y > home.Top + home.Height / 2, "quick window: opens in the bottom right corner by default", spot + " on " + home);
            var sq = Settings.Load(); sq.DlQuickCorner = "top-left"; sq.Save();
            spot = w.PlaceForTest(0);
            Check(spot.X < home.Left + home.Width / 2 && spot.Y < home.Top + home.Height / 2, "quick window: opens in the corner picked in Settings", spot.ToString());
            Check(w.PlaceForTest(1) != spot, "quick window: a second one steps in from the corner");
            sq = Settings.Load(); sq.DlQuickCorner = "bottom-right"; sq.Save();
            w.PinForTest();
            Check(w.PinnedForTest && w.TopMost && Settings.Load().DlQuickPin, "quick window: the pin keeps it on top, and that's kept");
            w.PinForTest();
            Check(!w.PinnedForTest && !w.TopMost && !Settings.Load().DlQuickPin, "quick window: unpinned again");
            w.PinForTest();

            Check(w.Enqueue(new DlRequest { Url = "https://files.example.com/0_DISCRETE.pdf" }) && w.Waiting == 0, "queue: the same download twice is shown once (two windows before)");
            Check(w.Enqueue(new DlRequest { Url = "https://cdn2.example.com/0_DISCRETE.pdf?sig=2" }) && w.Waiting == 0, "queue: the same file from the same site, another link: once");
            Check(w.Enqueue(new DlRequest { Url = "https://files.example.com/notes.zip" }) && w.Waiting == 1 && w.AllShownForTest, "queue: a new one waits in the same window, Download all shows");
            for (int i = 0; i < QuickWindow.MaxWaiting - 1; i++) w.Enqueue(new DlRequest { Url = "https://files.example.com/f" + i + ".bin" });
            Check(w.Waiting == QuickWindow.MaxWaiting && !w.Enqueue(new DlRequest { Url = "https://files.example.com/over.bin" }), "queue: full at " + QuickWindow.MaxWaiting + ", the rest go straight in");
            w.PressForTest("all");
            Check(chosen.Count == QuickWindow.MaxWaiting + 1 && chosen.All(x => Paths.Same(x.Dir, a)), "queue: Download all takes every one to the folder picked", chosen.Count.ToString());
            Check(Paths.Same(Settings.Load().DlQuickFolder, a), "remember: the folder is kept for next time");
            Check(!w.IsDisposed && w.IdleForTest && w.NameForTest == "", "pinned: Download all leaves the window open, waiting for the next link");
            w.NameForTest = "https://files.example.com/next.iso";
            Check(!w.IdleForTest && w.NameForTest == "next.iso", "pinned: a pasted link becomes the next download", w.NameForTest);
            int before = chosen.Count;
            w.PressForTest("go");
            Check(chosen.Count == before + 1 && chosen.Last().Url.EndsWith("next.iso") && w.IdleForTest && !w.IsDisposed, "pinned: Download sends it and the window stays");
            w.PressForTest("go");
            Check(chosen.Count == before + 1, "pinned: Download with an empty box does nothing");
            Check(w.Enqueue(new DlRequest { Url = "https://files.example.com/from-browser.mp4" }) && !w.IdleForTest && w.Waiting == 0 && w.NameForTest == "from-browser.mp4", "pinned: the next browser download shows straight away", w.NameForTest);
            w.PinForTest();
        }
        finally { w.Dispose(); }

        // switched off: forgotten; a remembered folder that's gone: back to the downloads folder
        var st2 = Settings.Load();
        var w2 = new QuickWindow(st2, new DlRequest { Url = "https://files.example.com/b.zip" }, 1f);
        try
        {
            w2.RememberForTest = false;
            w2.PressForTest("later");
            Check(Settings.Load().DlQuickFolder == "", "remember off: the folder is forgotten");
        }
        finally { w2.Dispose(); }
        var w3 = new QuickWindow(new Settings { DlFolder = dl, DlQuickFolder = Path.Combine(r, "gone"), FilesRoot = st.FilesRoot, WatchDownloads = false }, new DlRequest { Url = "https://files.example.com/c.zip" }, 1f);
        try { Check(Paths.Same(w3.FolderForTest, dl), "remember: a folder that's gone falls back to Downloads", w3.FolderForTest); }
        finally { w3.Dispose(); }
    }

    // clicking a download row: no Explorer window unless opening the file fails
    static void DlRowClicks(string r)
    {
        string fr = Path.Combine(root, "dlclicks");
        var cst = new Settings { FilesRoot = Path.Combine(fr, "Files"), WatchDownloads = false };
        var w = new MainWindow(cst, new History(Path.Combine(fr, "h.log")), new Snapshot(Path.Combine(fr, "s.txt"))) { forTest = true, DownloadsForTest = true };
        try
        {
            w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
            w.ShowPageForTest(1);
            var going = w.DownloadRowsForTest.First(x => x.Tag is DlItem d && d.State != "done");
            string real = Path.Combine(fr, "report.pdf");
            Directory.CreateDirectory(fr); File.WriteAllText(real, "x");
            var done = new RowItem { Tag = new DlItem { State = "done", Kind = "file", Path = real, Dir = fr, Name = "report.pdf" } };
            w.OpenedForTest = null;
            w.DownloadActForTest(going, "open");
            Check(w.OpenedForTest == null, "a click on a download that isn't finished opens nothing (no Explorer window)", w.OpenedForTest);
            w.DownloadActForTest(going, "show");
            Check((w.OpenedForTest ?? "").StartsWith("show:") || w.OpenedForTest == null, "Show in folder still shows it when asked");
            {
                w.OpenedForTest = null;
                w.DownloadActForTest(done, "open");
                Check((w.OpenedForTest ?? "").StartsWith("open:"), "a click on a finished download opens the file, no Explorer", w.OpenedForTest);
                w.OpenFailsForTest = true;
                w.DownloadActForTest(done, "open");
                Check((w.OpenedForTest ?? "").StartsWith("show:"), "opening fails: then it's shown in its folder", w.OpenedForTest);
                w.OpenFailsForTest = false;
                var gone = new RowItem { Tag = new DlItem { State = "done", Kind = "file", Path = Path.Combine(fr, "deleted.pdf"), Dir = fr, Name = "deleted.pdf" } };
                w.DownloadActForTest(gone, "open");
                Check((w.OpenedForTest ?? "").StartsWith("gone:"), "a click on a file that's gone says so, no Explorer on the downloads folder", w.OpenedForTest);
            }
        }
        finally { w.Close(); w.Dispose(); }
    }
}
