using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Refill;

static partial class Test
{
    // the leftovers from the bug hunt, second pass: everything here runs in its own temp folder
    static void SecondPassTests()
    {
        string r = Path.Combine(root, "secondpass");
        if (Directory.Exists(r)) Directory.Delete(r, true);
        Directory.CreateDirectory(r);
        string keepData = Paths.DataDir; Paths.DataDir = Path.Combine(r, "data");
        Directory.CreateDirectory(Paths.DataDir);
        try
        {
            SecondTorrentHash();
            SecondMcp();
            SecondRecycle();
            SecondQbit();
            SecondCookie();
            SecondPort(r);
            SecondGallery();
            SecondMenus();
            SecondStats(r);
            SecondPage(r);
            SecondRetheme(r);
            SecondSource();
        }
        finally { Paths.DataDir = keepData; WhenDone.ResetForTest(); }
    }

    static void SecondTorrentHash()
    {
        const string hex = "c12fe1c06bba254a9dc9f519b335aa7c1367a88a";
        Check(Downloads.TorrentHash("magnet:?xt=urn:btih:" + hex.ToUpperInvariant() + "&dn=x") == hex, "torrent hash: a hex magnet, in lower case");
        Check(Downloads.TorrentHash("magnet:?xt=urn:btih:YEX6DQDLXISUVHOJ6UM3GNNKPQJWPKEK&tr=udp://t") == hex, "torrent hash: the 32-letter form becomes the same hex", Downloads.TorrentHash("magnet:?xt=urn:btih:YEX6DQDLXISUVHOJ6UM3GNNKPQJWPKEK"));
        Check(Downloads.TorrentHash("https://example.com/a.torrent") == "" && Downloads.TorrentHash(null) == "", "torrent hash: nothing for a web link");

        DlStore.Update(l => { l.Clear(); l.Add(new DlItem { Id = "t1", Kind = "torrent", State = "active", Url = "magnet:?xt=urn:btih:" + hex + "&dn=Old+name" }); return true; });
        var st = new Settings { FilesRoot = Path.Combine(Paths.DataDir, "Files"), WatchDownloads = false, DlFolder = Path.Combine(Paths.DataDir, "dl") };
        var res = Downloads.Add(st, new DlRequest { Url = "magnet:?xt=urn:btih:YEX6DQDLXISUVHOJ6UM3GNNKPQJWPKEK&dn=Other+name&tr=udp://x", Source = "Test" });
        Check(res.Duplicate && res.Item != null && res.Item.Id == "t1", "torrent hash: the same torrent with another name and trackers is 'Already downloading'", res.Error ?? res.Note);
        DlStore.Update(l => { l.Clear(); return true; });
    }

    static void SecondMcp()
    {
        string Init(string v) => Mcp.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + v + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}}");
        Check(Init("2024-11-05").Contains("\"2024-11-05\""), "MCP: a version Refill speaks is answered with that version");
        string odd = Init("1999-01-01");
        Check(!odd.Contains("1999-01-01") && odd.Contains("\"" + Mcp.Proto + "\""), "MCP: an unknown version gets Refill's own, not an echo", odd);
    }

    static void SecondRecycle()
    {
        Check(Native.FitsBin(500L << 20, 1000, 0), "Recycle Bin: a file smaller than the bin fits");
        Check(!Native.FitsBin(2000L << 20, 1000, 0), "Recycle Bin: a file bigger than the bin's size is left where it is");
        Check(!Native.FitsBin(1, 1000, 1), "Recycle Bin: a drive set to delete right away never takes it");
        Check(Native.FitsBin(50L << 30, null, null), "Recycle Bin: no setting read means Windows' default, which fits");
        Check(Native.SameBinned(@"C:\d\report.pdf", "report.pdf", @"C:\$Recycle.Bin\S\$RAB12.pdf", 1000, 1000), "Unrecycle: same name, ending and size is the file");
        Check(!Native.SameBinned(@"C:\d\report.pdf", "report", @"C:\$Recycle.Bin\S\$RAB12.txt", 1000, 1000), "Unrecycle: a report.txt with its ending hidden isn't report.pdf");
        Check(!Native.SameBinned(@"C:\d\report.pdf", "report.pdf", @"C:\$Recycle.Bin\S\$RAB12.pdf", 1000, 2000), "Unrecycle: another size is another file");
        Check(Native.SameBinned(@"C:\d\report.pdf", "report", @"C:\$Recycle.Bin\S\$RAB12.pdf", 1000, -1), "Unrecycle: a hidden ending is read from the bin's own file");
    }

    static void SecondQbit()
    {
        WhenDone.ResetForTest();
        WhenDone.Set("sleep");
        var list = new List<DlItem> { new DlItem { Id = "q", Kind = "file", State = "active" } };
        Check(WhenDone.Due(list) == null, "When done: nothing while it's busy");
        list = new List<DlItem> { new DlItem { Id = "q", Kind = "qbit", State = "done", Finished = DateTime.UtcNow } };
        Check(WhenDone.Due(list) == null, "When done: a torrent handed to qBittorrent hasn't landed, so the PC doesn't sleep");
        WhenDone.Set("nothing"); WhenDone.ResetForTest();
        var stats = DlStats.Since(new[] { new DlItem { Kind = "qbit", State = "done", Size = 999, Finished = DateTime.UtcNow }, new DlItem { Kind = "file", State = "done", Size = 10, Finished = DateTime.UtcNow } }, DateTime.MinValue);
        Check(stats.files == 1 && stats.bytes == 10, "stats: a qBittorrent hand-off isn't counted as downloaded", stats.files + " " + stats.bytes);
    }

    static void SecondCookie()
    {
        var it = new DlItem { Id = "c1", Kind = "file", State = "active", Url = "https://x.example/a.zip", Cookie = "sid=SECRET123", Agent = "Agent/1", Group = "Pack", Referer = "https://x.example/" };
        string line = it.Pack();
        var back = DlItem.Unpack(line);
        Check(back != null && back.Cookie == "sid=SECRET123", "sign-in: the site's cookie comes back the same after a save", back?.Cookie);
        Check(back != null && back.Agent == "Agent/1" && back.Group == "Pack" && back.Referer == "https://x.example/", "sign-in: the fields saved beside it come back too", back == null ? "null" : back.Agent + "|" + back.Group + "|" + back.Referer);
        Check(back != null && back.Pack() == line, "sign-in: saved again unchanged, the line is the same (not locked anew each save)");
        Check(!line.Contains("dpapi:") || !line.Contains("SECRET123"), "sign-in: when Windows can lock it, the cookie isn't in the file as plain text");
        var old = DlItem.Unpack(line.Replace(line.Contains("dpapi:") ? System.Text.RegularExpressions.Regex.Match(line, "dpapi:[A-Za-z0-9+/=]+").Value : "sid=SECRET123", "plain=1"));
        Check(old != null && old.Cookie == "plain=1", "sign-in: an older list with a plain cookie still reads");
    }

    static void SecondPort(string r)
    {
        Check(!BrowserExtension.FollowPort(5050), "extension port: nothing to do when the extension was never saved");
        Directory.CreateDirectory(BrowserExtension.Folder);
        string cfg = Path.Combine(BrowserExtension.Folder, "config.json");
        File.WriteAllText(cfg, "{\"port\":4848,\"token\":\"abc123\"}");
        Check(BrowserExtension.FollowPort(5050), "extension port: a new port is written to the saved extension");
        var c = MiniJson.Parse(File.ReadAllText(cfg)) as Dictionary<string, object>;
        Check(c != null && Convert.ToInt32(c["port"]) == 5050 && MiniJson.Str(c, "token") == "abc123", "extension port: the pairing code stays the same", File.ReadAllText(cfg));
        Check(!BrowserExtension.FollowPort(5050), "extension port: the same port again changes nothing");
        string bg = File.ReadAllText(Path.Combine(SrcDir(), "..", "extension", "background.js"));
        Check(bg.Contains("portFromConfig") && bg.Contains("config.json") && bg.Contains("return await once(moved)"), "extension port: the extension reads config.json again when Refill can't be reached, then tries once more");
    }

    static void SecondGallery()
    {
        var keepLimit = GalleryGrab.PageLimitMs;
        var keepProxy = WebRequest.DefaultWebProxy;
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        bool stop = false;
        var t = new Thread(() =>
        {
            try
            {
                using (var c = l.AcceptTcpClient())
                using (var s = c.GetStream())
                {
                    var buf = new byte[4096]; s.Read(buf, 0, buf.Length);
                    var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 100000\r\n\r\n<html><body>");
                    s.Write(head, 0, head.Length);
                    for (int i = 0; i < 60 && !stop; i++) { s.Write(new[] { (byte)' ' }, 0, 1); s.Flush(); Thread.Sleep(100); }
                }
            }
            catch { }
        }) { IsBackground = true };
        t.Start();
        try
        {
            GalleryGrab.PageLimitMs = 1200;
            WebRequest.DefaultWebProxy = null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var got = GalleryGrab.Find("http://127.0.0.1:" + port + "/slow");
            clock.Stop();
            Check(got.error != null && got.error.Contains("too long") && clock.ElapsedMilliseconds < 5000, "Gallery: a page that trickles forever stops with a plain reason", (got.error ?? "no error") + " after " + clock.ElapsedMilliseconds + " ms");
        }
        finally { stop = true; GalleryGrab.PageLimitMs = keepLimit; WebRequest.DefaultWebProxy = keepProxy; try { l.Stop(); } catch { } }
    }

    static void SecondMenus()
    {
        var m = Menus.Make(1f);
        m.Head("A heading", 1f);
        m.Item("One", () => { }, 1f);
        var font = m.Font;
        Menus.Free(m);
        Check(m.IsDisposed, "menus: a closed right-click menu is let go");
        bool freed = false;
        try { font.ToHfont(); } catch { freed = true; }
        Check(freed || Type.GetType("Mono.Runtime") != null, "menus: its font is given back too");
    }

    static void SecondStats(string r)
    {
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        var now = DateTime.UtcNow;
        var items = new List<DlItem>
        {
            new DlItem { Kind = "file", State = "done", Size = 3L << 20, Finished = now },
            new DlItem { Kind = "file", State = "done", Size = 1L << 20, Finished = now.AddDays(-40) },
            new DlItem { Kind = "qbit", State = "done", Size = 9L << 30, Finished = now },
        };
        var d = MainWindow.MakeStats(new List<MoveRecord>(), st, items);
        Check(d.Downloaded.Count == 4 && d.Downloaded[0].label.StartsWith("Today, 1 file") && d.Downloaded[3].label.StartsWith("In the list, 2 files"), "Stats: downloads today, this week, this month and in the list", string.Join(" | ", d.Downloaded.Select(x => x.label + " " + x.text)));
        Check(MainWindow.MakeStats(new List<MoveRecord>(), st, new List<DlItem>()).Downloaded.Count == 0, "Stats: no Downloads part until something was downloaded");
    }

    static void SecondPage(string r)
    {
        string pr = Path.Combine(r, "page");
        Directory.CreateDirectory(pr);
        var st = new Settings { FilesRoot = Path.Combine(pr, "Files"), WatchDownloads = false };
        string file = Path.Combine(pr, "notes.txt");
        File.WriteAllText(file, "hello");
        var now = DateTime.UtcNow;
        using (var w = new MainWindow(st, new History(Path.Combine(pr, "h.log")), new Snapshot(Path.Combine(pr, "s.txt"))) { forTest = true, DownloadsForTest = true })
        {
            w.SampleDownloadsForTest = new List<DlItem>
            {
                new DlItem { Id = "1", Kind = "torrent", State = "active", Name = "Linux ISO", Url = "magnet:?xt=urn:btih:c12fe1c06bba254a9dc9f519b335aa7c1367a88a", Added = now },
                new DlItem { Id = "2", Kind = "file", State = "active", Name = "setup.exe", Url = "https://x.example/setup.exe", Added = now },
                new DlItem { Id = "3", Kind = "qbit", State = "done", Name = "Movie", Url = "magnet:?xt=urn:btih:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Finished = now },
                new DlItem { Id = "4", Kind = "file", State = "done", Name = "notes.txt", Path = file, Dir = pr, Url = "https://x.example/notes.txt", Finished = now },
            };
            w.StartPosition = FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
            w.ShowDownloadsForTest();
            w.FindForTest("", 4);
            var rows = w.DownloadRowsForTest.Where(x => !x.Header).Select(x => (DlItem)x.Tag).ToList();
            Check(rows.Count == 2 && rows.All(MainWindow.IsTorrentItem), "Torrents pill: only torrents, running and finished", string.Join(", ", rows.Select(x => x.Name)));
            w.FindForTest("", 0);
            Check(w.DownloadRowsForTest.Count(x => !x.Header) == 4, "Torrents pill: All shows everything again");

            var done = w.DownloadRowsForTest.First(x => x.Tag is DlItem d && d.Id == "4");
            w.ChecksumAnswerForTest = p => "";
            w.ChecksumSaidForTest = null;
            w.DownloadActForTest(done, "checksum");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (w.ChecksumSaidForTest == null && clock.ElapsedMilliseconds < 5000) { Application.DoEvents(); Thread.Sleep(10); }
            const string sha = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";
            Check((w.ChecksumSaidForTest ?? "").Contains(sha), "checksum: left empty, it shows the file's own SHA-256", w.ChecksumSaidForTest);
        }
    }

    static void SecondRetheme(string r)
    {
        var keepMode = Theme.Mode;
        try
        {
            Theme.SetMode(ThemeMode.Dark);
            var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false, DlFolder = Path.Combine(r, "dl") };
            using (var q = new QuickWindow(st, new DlRequest { Url = "https://files.example.com/a.zip" }, 1f))
            {
                q.CreateControl();
                var old = Theme.P; var oldAccent = Theme.Accent;
                Color darkBg = q.BackColor;
                Theme.SetMode(ThemeMode.Oled);
                q.Retheme(old, oldAccent);
                Check(q.BackColor == Theme.Card && q.BackColor != darkBg, "Quick window: a theme change reaches a window that's open", q.BackColor + " vs " + Theme.Card);
                var stale = new List<string>();
                void Walk(Control c) { foreach (Control k in c.Controls) { if (k.BackColor == darkBg) stale.Add(k.GetType().Name); Walk(k); } }
                Walk(q);
                Check(stale.Count == 0, "Quick window: none of its parts keep the old colour", string.Join(", ", stale));
            }
        }
        finally { Theme.SetMode(keepMode); }
    }

    static void SecondSource()
    {
        var bad = new List<string>();
        foreach (var f in new[] { "Surface.cs", "Theme.cs", "Native.cs", "MainWindow.cs", "MainWindow.Downloads.cs", "MainWindow.Pages.cs", "Views2.cs", "Downloads/Mcp.cs", "Downloads/Unpack.cs", "Downloads/PowerUps.cs", "Downloads/GalleryGrab.cs", "Downloads/DownloadStore.cs", "Downloads/QuickDownload.cs", "../extension/background.js" })
        {
            string p = Path.Combine(SrcDir(), f);
            var b = File.ReadAllBytes(p);
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) bad.Add(f + " (BOM)");
            if (Encoding.UTF8.GetString(b).Contains("\u2014")) bad.Add(f + " (em dash)");
        }
        Check(bad.Count == 0, "second pass: no BOM and no em dash in the files it changed", string.Join(", ", bad));
    }
}
