using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Refill;

// 3.2.2: what was still open of the 3.1.0 audit. Made-up files only, nothing online.
static partial class Test
{
    static void Open322Web()
    {
        string dir = Path.Combine(root, "open322"), was = Paths.DataDir; Directory.CreateDirectory(dir);
        var ensure = Downloads.EnsureAriaHook; var add = Downloads.AriaAddHook;
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            Open322Claude(dir); Open322Cookies(); Open322Markdown(); Open322Zips(dir); Open322Words();
        }
        finally { Paths.DataDir = was; Downloads.EnsureAriaHook = ensure; Downloads.AriaAddHook = add; TorrentGet.GetForTest = null; }
    }

    static byte[] TorrentOf(string name, params string[] files)
    {
        string S(string s) => Encoding.UTF8.GetByteCount(s) + ":" + s;
        string list = string.Concat(files.Select(f => "d6:lengthi5e4:pathl" + S(f) + "ee"));
        return Encoding.UTF8.GetBytes("d4:infod5:filesl" + list + "e4:name" + S(name) + "12:piece lengthi16384e6:pieces20:aaaaaaaaaaaaaaaaaaaaee");
    }

    // H-02, M-08, L-01
    static void Open322Claude(string dir)
    {
        string dl = Path.Combine(dir, "dl"); Directory.CreateDirectory(dl);
        var st = new Settings { DlFolder = dl, FilesRoot = Path.Combine(dir, "files") };
        Downloads.EnsureAriaHook = s => null; Downloads.AriaAddHook = (i, p) => "gid" + i.Id;

        // a .torrent file Claude downloaded is opened by Refill itself: still Claude's
        string tor = Path.Combine(dl, "a.torrent"); File.WriteAllBytes(tor, TorrentOf("Holiday", "a.jpg"));
        typeof(Downloads).GetMethod("After", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { st, new List<DlItem> { new DlItem { Id = "x1", Kind = "file", Path = tor, Name = "a.torrent", NoPrograms = true, State = "done" } } });
        var row = DlStore.Load().FirstOrDefault(x => x.Kind == "torrent");
        Check(row != null && row.NoPrograms, "Claude: the torrent inside a .torrent it downloaded is held to the same rule", row == null ? "not added" : "");

        TorrentGet.GetForTest = u => TorrentOf("Game", "readme.txt", "setup.exe");
        var r = Downloads.Add(st, new DlRequest { Url = "https://tracker.example.test/1.torrent", NoPrograms = true });
        Check(r.Error == ClaudeGuard.NoProgramsText, "Claude: a torrent with a program in it isn't started", r.Error);
        r = Downloads.Add(st, new DlRequest { Url = "https://tracker.example.test/2.torrent" });
        Check(r.Error == null, "a torrent with a program in it is fine when the user adds it", r.Error);

        // a magnet only shows its files when they are here. The folder was there before, with a program of the user's own
        string folder = Path.Combine(dl, "Game"); Directory.CreateDirectory(folder);
        string bad = Path.Combine(folder, "setup.exe"), mine = Path.Combine(folder, "mine.exe"), txt = Path.Combine(folder, "readme.txt"); foreach (var f in new[] { bad, mine, txt }) File.WriteAllText(f, "x");
        var it = new DlItem { Kind = "torrent", Torrent = true, Path = folder, NoPrograms = true, State = "done" };
        Check(ClaudeGuard.Block(it, new[] { bad.Replace('\\', '/'), txt }) && it.State == "error" && !File.Exists(bad) && File.Exists(bad + ".blocked") && File.Exists(txt), "Claude: a program in a torrent's folder is blocked", it.State + " " + it.Error);
        Check(File.Exists(mine), "Claude: a program that was in that folder already is left alone");
        foreach (var n in new[] { "a.xll", "a.msu", "a.diagcab", "a.rdp", "a.website" }) Check(ClaudeGuard.IsProgram(n), "Claude: " + n + " counts as a program");

        foreach (var u in new[] { "http://127.0.0.1:8080/a.zip", "http://192.168.1.1/reboot", "http://169.254.169.254/x", "http://[::1]/x", "ftp://10.0.0.5/a.zip", Path.Combine(dir, "elsewhere", "x.torrent") })
            Check(ClaudeGuard.LinkRefused(st, u) != null, "Claude: refused " + u);
        foreach (var u in new[] { "https://8.8.8.8/a.zip", "magnet:?xt=urn:btih:" + new string('a', 40), tor })
            Check(ClaudeGuard.LinkRefused(st, u) == null, "Claude: allowed " + u, ClaudeGuard.LinkRefused(st, u));

        foreach (var n in new[] { @"..\..\Desktop\Target", "../x", "..", @"a\b", "." }) Check(Downloads.TopPath(@"C:\dl", n, null) == "", "torrent name " + n + " can't lead out of the folder", Downloads.TopPath(@"C:\dl", n, null));
        Check(Downloads.TopPath(@"C:\dl", "Show S01", null) == @"C:\dl\Show S01", "torrent name: a normal one still works");
    }

    // H-04
    static void Open322Cookies()
    {
        Check(!SiteCookies.Allowed("https://victim.pages.dev/a", "https://other.pages.dev/b") && !SiteCookies.Allowed("https://me.github.io/a", "https://you.github.io/b"), "cookies: two people's pages on one host are two sites");
        Check(SiteCookies.Allowed("https://me.github.io/a", "https://me.github.io/b"), "cookies: the same page's host still counts");
    }

    // H-06
    static void Open322Markdown()
    {
        string H(string src) => Markdown.ToHtml("![pic](" + src + ")", "t", @"C:\notes");
        foreach (var s in new[] { "../img/a.png", "img/%2E%2E/%2E%2E/a.png", "file://server/share/a.png", "file:///C:/Users/secret.png", @"\\server\share\a.png", "//server/a.png", "%5C%5Cserver/a.png", "/%2Fserver/a.png", "C:/a.png", "http://192.168.1.1/a.png", "http://localhost/a.png" })
        {
            string h = H(s); Check(!h.Contains("<img") && h.Contains("pic"), "Markdown: " + s + " isn't fetched, its text stays", h.Substring(h.IndexOf("<body")));
        }
        foreach (var s in new[] { "a.png", "img/a.png", "img/a%20b.png", "https://8.8.8.8/a.png" }) Check(H(s).Contains("<img"), "Markdown: " + s + " still shows");
        string odd = "a \u0001999\u0002 b \u0001999999999999\u0002 c", why = null;
        try { if (!Markdown.ToHtml(odd, "t").Contains("999") || !Markdown.ToText(odd).Contains("999")) why = "text lost"; } catch (Exception ex) { why = ex.GetType().Name; }
        Check(why == null, "Markdown: control characters in the file don't stop it", why);
    }

    static string ZipWith(string path, params (string, string)[] files)
    {
        if (File.Exists(path)) File.Delete(path);
        using (var z = ZipFile.Open(path, ZipArchiveMode.Create)) foreach (var (n, t) in files) using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write(t);
        return path;
    }

    // H-08, M-11, M-12, M-13, M-14, L-10
    static void Open322Zips(string dir)
    {
        string d = Path.Combine(dir, "zips"), zip = Path.Combine(d, "m.osz"), stage = Path.Combine(d, "s", "stage"), dest = Path.Combine(d, "s", "dest"); Directory.CreateDirectory(d);
        var osz = typeof(OsuEngine).GetMethod("ExtractOszZip", BindingFlags.NonPublic | BindingFlags.Static);
        void Try(string z) { try { osz.Invoke(null, new object[] { z, stage, dest }); } catch (TargetInvocationException) { } }
        Try(ZipWith(zip, ("a.osu", "x"), (@"..\escape.txt", "x")));
        Check(!Directory.Exists(dest) && !File.Exists(Path.Combine(d, "s", "escape.txt")), "a map with a file that leads outside is refused whole");
        Try(ZipWith(zip, ("a.osu", "x"), ("run.bat", "x")));
        Check(!Directory.Exists(dest), "a map with a program in it is refused");
        Try(ZipWith(zip, ("a.osu", "x"), ("sb/b.png", "y"), ("maker.url", "z")));
        Check(File.Exists(Path.Combine(dest, "a.osu")) && File.Exists(Path.Combine(dest, "sb", "b.png")), "a normal map still unpacks");

        foreach (var n in new[] { "a.bat", "b.ps1", "c.lnk", "d.scr", "e.exe" })
            Check(!ZipCheck.Looks(ZipWith(Path.Combine(d, "s.osk"), ("skin.ini", "x"), ("cursor.png", "x"), (n, "x")), OsuKind.Skin), "a skin with " + n + " in it is refused");
        Check(ZipCheck.Looks(ZipWith(Path.Combine(d, "s.osk"), ("skin.ini", "x"), ("cursor.png", "x"), ("site.url", "x")), OsuKind.Skin), "a skin with its maker's link is fine");

        // the size a zip gives for a file is only a claim: here 10 bytes for 3 MB
        string bomb = ZipWith(Path.Combine(d, "bomb.zip"), ("skin.ini", new string('a', 3 << 20)));
        var b = File.ReadAllBytes(bomb); int at = -1;
        for (int i = b.Length - 4; i >= 0; i--) if (b[i] == 0x50 && b[i + 1] == 0x4b && b[i + 2] == 1 && b[i + 3] == 2) { at = i; break; }
        BitConverter.GetBytes(10).CopyTo(b, at + 24); File.WriteAllBytes(bomb, b);
        string said = null, to = Path.Combine(d, "bomb");
        try { ZipCheck.Unpack(bomb, to, 1 << 20); } catch (InvalidDataException ex) { said = ex.Message; }
        long wrote = Directory.Exists(to) ? Directory.GetFiles(to).Sum(f => new FileInfo(f).Length) : 0;
        Check(said != null && wrote <= 1 << 20, "a zip that lies about its size stops at the limit", (said ?? "no word") + ", " + wrote);

        Check(!OsuEngine.IsValidUploadUrl("http://dl.example.test/a.osk") && !OsuEngine.IsValidUploadUrl("https://127.0.0.1/a.osk") && OsuEngine.IsValidUploadUrl("https://dl.issou.best/ordr/skins/a.osk"), "skins: only a real https site");
        Check(!OsuUpload.IsDirectMp4Url("http://127.0.0.1:8080/a.mp4") && !OsuUpload.IsDirectMp4Url("https://evil.example/a.mp4") && !OsuUpload.IsDirectMp4Url("https://evilcatbox.moe/a.mp4"), "video link: only from the site it was sent to");
        Check(OsuUpload.IsDirectMp4Url("https://files.catbox.moe/abc.mp4") && OsuUpload.IsDirectMp4Url("https://litter.catbox.moe/abc.mp4"), "video link: both real ones work");

        // on a thread with little stack, where the old one would have ended the whole program
        object deep = "x"; var t = new Thread(() => { deep = OsuJson.ParseValue(new string('[', 400) + new string(']', 400)); }, 4 << 20); t.Start(); t.Join();
        int levels = 0; while (deep is List<object> l && l.Count > 0) { deep = l[0]; levels++; }
        Check(levels > 0 && levels <= 128, "osu! answers: nesting stops at a limit", levels.ToString());
        Check((OsuJson.ParseObject("{\"a\":[true,false,null,{\"b\":2}]}")["a"] as List<object>)?.Count == 4, "osu! answers: normal ones read as before");
    }

    // H-12: typing while a save draws the same words on its own thread
    static void Open322Words()
    {
        var words = typeof(LookEdit).Assembly.GetTypes().First(x => x.Name == "Words" && x.GetMethod("Caret") != null);
        var of = words.GetMethod("Of", new[] { typeof(string), typeof(float) }); var caret = words.GetMethod("Caret");
        var w = of.Invoke(null, new object[] { "typing here", 0f }); int bad = 0; string first = null;
        void Run(Action<int> a) { for (int i = 0; i < 1500; i++) try { a(i); } catch (TargetInvocationException ex) { Interlocked.Increment(ref bad); first = ex.InnerException?.GetType().Name; } }
        Task.WaitAll(Task.Run(() => Run(i => of.Invoke(null, new object[] { "words " + i, 0f }))), Task.Run(() => Run(i => caret.Invoke(w, new object[] { i % 11 }))), Task.Run(() => Run(i => caret.Invoke(w, new object[] { i % 7 }))));
        Check(bad == 0, "picture editor: typing while it saves doesn't clash", bad + " " + first);
    }
}
