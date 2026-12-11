using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        string oldData = Paths.DataDir;
        Paths.DataDir = Path.Combine(r, "AppData");
        Directory.CreateDirectory(Paths.DataDir);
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
            DlAria(r);
        }
        finally
        {
            try { Aria2.Shutdown(); } catch { }
            Paths.DataDir = oldData;
        }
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
        p = os.path.join(root, os.path.basename(self.path.split('?')[0]))
        if not os.path.isfile(p):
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
        string aria = File.Exists("/usr/bin/aria2c") ? "/usr/bin/aria2c" : Environment.GetEnvironmentVariable("REFILL_ARIA2");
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
}
