using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Refill;

// Quick search, search inside files, the Shelf and watching while downloading. Sandbox folders only.
static partial class Test
{
    static void FindTests()
    {
        string dir = Path.Combine(root, "find"), sorted = Path.Combine(dir, "Sorted"), rec = Path.Combine(dir, "Recordings"), watched = Path.Combine(dir, "Downloads");
        foreach (var d in new[] { sorted, rec, watched, Path.Combine(sorted, "Documents"), Path.Combine(sorted, ".hidden") }) Directory.CreateDirectory(d);
        var st = new Settings { FilesRoot = sorted, DlFolder = watched, WatchDownloads = false };
        st.Watch.Add(watched);
        st.Linked.Add(new LinkedFolder { Id = "r1", Path = rec });
        string hw = Put(Path.Combine(sorted, "Documents"), "DataStructures_Assignment2.pdf", "%PDF-1.4");
        string clip = Put(rec, "osu replay.mp4", "v");
        string shot = Put(watched, "screenshot.png", "p");
        Put(Path.Combine(sorted, ".hidden"), "secret.txt");
        Put(watched, "half.bin.aria2");

        // the list and what Refill knows about each file
        var hist = new History(Path.Combine(dir, "history.log"));
        var m = hist.Plan("", Kind.Documents, Path.Combine(watched, "hw2 final(1).pdf"), hw, 8, "type", "bb.school.test");
        hist.Done(m.Id);
        var items = FindIndex.Build(st, hist.All.ToList(), null, CancellationToken.None);
        var one = items.FirstOrDefault(i => i.Path == hw);
        Check(one != null && one.Site == "bb.school.test" && one.Was == "hw2 final(1).pdf", "find: a sorted file keeps its website and old name");
        Check(items.Any(i => i.Path == clip && i.Linked) && items.Any(i => i.Path == shot && !i.Linked), "find: linked and watched folders are listed");
        Check(!items.Any(i => i.Name == "secret.txt" || i.Name.EndsWith(".aria2")), "find: dot folders and part files are left out");
        Check(items.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == items.Count, "find: nothing twice");

        var opened = new Dictionary<string, (int, DateTime)>(StringComparer.OrdinalIgnoreCase);
        Func<string, List<string>> ask = q => FindRank.Run(items, FindQuery.Parse(q), opened, 10, CancellationToken.None).Select(h => h.Item.Name).ToList();
        Check(ask("assignment").FirstOrDefault() == "DataStructures_Assignment2.pdf", "find: a word of the name");
        Check(ask("dsa").FirstOrDefault() == "DataStructures_Assignment2.pdf", "find: initials");
        Check(ask("asignment").FirstOrDefault() == "DataStructures_Assignment2.pdf" && ask("scrensho").FirstOrDefault() == "screenshot.png", "find: a typo still finds it", string.Join(",", ask("scrensho")));
        Check(ask("hw2").FirstOrDefault() == "DataStructures_Assignment2.pdf", "find: the name it had before");
        Check(ask("pdf from school").SequenceEqual(new[] { "DataStructures_Assignment2.pdf" }), "find: kind and website filters");
        Check(ask("video").Contains("osu replay.mp4") && !ask("video").Contains("screenshot.png"), "find: a kind alone");
        Check(ask("zzqqxx").Count == 0, "find: nonsense finds nothing");
        var q2 = FindQuery.Parse("big pdf last week", new DateTime(2026, 12, 24));
        Check(q2.Terms.Count == 0 && q2.Filters.Count == 3, "find: filters in plain words", q2.FilterText);
        var bigName = new FindItem { Name = "big-o notes.txt", Path = "x", Size = 10 };
        Check(FindQuery.Parse("big").Filters[0].Passes(bigName), "find: a filter word in the name still counts");
        var a = new FindItem { Path = "a", Name = "notes a.txt" }; var b = new FindItem { Path = "b", Name = "notes b.txt" };
        opened["b"] = (3, DateTime.UtcNow);
        Check(FindRank.Run(new[] { a, b }, FindQuery.Parse("notes"), opened, 5, CancellationToken.None)[0].Item == b, "find: what he opens comes first");
        Check(FindRank.Distance("asignment", "assignment", 2) == 1 && FindRank.Distance("teh", "the", 1) == 1 && FindRank.Distance("cat", "dog", 1) == 2, "find: edit distance");

        // hotkeys and the settings file
        Check(HotKey.Parse("Alt+Space", out int mods, out int vk) && mods == 1 && vk == 32 && HotKey.Choices.All(c => HotKey.Parse(c, out _, out _)) && !HotKey.Parse("Space", out _, out _), "find: search keys are understood");
        var cfg = new FindSettings { Key = "Ctrl+Space", Content = true, Photos = false, Hotkey = false, Cleared = 7 };
        cfg.Save();
        var back = FindSettings.Load();
        Check(back.Key == "Ctrl+Space" && back.Content && !back.Photos && !back.Hotkey && back.Cleared == 7, "find: settings are kept");
        File.Delete(FindSettings.File_);
        Check(!FindSettings.Load().Content && FindSettings.Load().Hotkey, "find: inside-files search starts off, the key on");
    }

    static string Zip(string path, params (string name, string text)[] entries)
    {
        using (var z = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
            foreach (var (name, text) in entries)
                using (var w = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false))) w.Write(text);
        return path;
    }

    // a small PDF the way Word writes them: compressed page, two-byte glyph codes, a ToUnicode table
    static byte[] TinyPdf(string word)
    {
        byte[] Flate(string s)
        {
            var ms = new MemoryStream();
            ms.WriteByte(0x78); ms.WriteByte(0x9C);
            using (var d = new DeflateStream(ms, CompressionMode.Compress, true)) { var raw = Encoding.GetEncoding(28591).GetBytes(s); d.Write(raw, 0, raw.Length); }
            return ms.ToArray();
        }
        var codes = string.Concat(word.Select((c, i) => (i + 1).ToString("X4")));
        var map = "begincmap " + word.Length + " beginbfchar " + string.Concat(word.Select((c, i) => "<" + (i + 1).ToString("X4") + "> <" + ((int)c).ToString("X4") + "> ")) + "endbfchar endcmap";
        var o = new MemoryStream();
        void Text(string s) { var x = Encoding.GetEncoding(28591).GetBytes(s); o.Write(x, 0, x.Length); }
        void Stream(int id, string content) { var z = Flate(content); Text(id + " 0 obj\n<< /Length " + z.Length + " /Filter /FlateDecode >>\nstream\n"); o.Write(z, 0, z.Length); Text("\nendstream\nendobj\n"); }
        Text("%PDF-1.5\n1 0 obj\n<< /Type /Pages /Kids [2 0 R] /Resources << /Font << /F1 4 0 R >> >> >>\nendobj\n2 0 obj\n<< /Type /Page /Parent 1 0 R /Contents 3 0 R >>\nendobj\n");
        Stream(3, "BT /F1 12 Tf 72 700 Td <" + codes + "> Tj ET");
        Text("4 0 obj\n<< /Type /Font /Subtype /Type0 /ToUnicode 5 0 R >>\nendobj\n");
        Stream(5, map);
        return o.ToArray();
    }

    static void ContentTests()
    {
        string dir = Path.Combine(root, "content"); Directory.CreateDirectory(dir);
        string txt = Put(dir, "notes.txt", "Today we covered recursion and memoization.");
        string docx = Zip(Path.Combine(dir, "essay.docx"), ("word/document.xml", "<w:document><w:body><w:p><w:r><w:t>Photo</w:t></w:r><w:r><w:t>synthesis</w:t></w:r></w:p><w:p><w:r><w:t>chlorophyll &amp; light</w:t></w:r></w:p></w:body></w:document>"));
        string pptx = Zip(Path.Combine(dir, "week3.pptx"), ("ppt/slides/slide1.xml", "<p:sld><a:p><a:r><a:t>Normalisation</a:t></a:r></a:p></p:sld>"), ("ppt/theme/theme1.xml", "<a:t>unrelatedword</a:t>"));
        string xlsx = Zip(Path.Combine(dir, "marks.xlsx"), ("xl/sharedStrings.xml", "<sst><si><t>Midterm</t></si><si><t>Final</t></si></sst>"));
        string pdf = Path.Combine(dir, "lecture.pdf"); File.WriteAllBytes(pdf, TinyPdf("Dijkstra"));
        Check(FindText.Words(FindText.Read(docx, CancellationToken.None)) == " photosynthesis chlorophyll light ", "inside: Word, a split word stays whole", FindText.Words(FindText.Read(docx, CancellationToken.None)));
        Check(FindText.Words(FindText.Read(pptx, CancellationToken.None)).Trim() == "normalisation", "inside: PowerPoint slides only");
        Check(FindText.Words(FindText.Read(xlsx, CancellationToken.None)).Trim() == "midterm final", "inside: Excel words");
        Check(FindText.Words(FindText.Read(pdf, CancellationToken.None)).Trim() == "dijkstra", "inside: a PDF with glyph codes", FindText.Read(pdf, CancellationToken.None));

        string file = Path.Combine(dir, "content.idx");
        var index = new ContentIndex(file);
        var st = new Settings { FilesRoot = dir, DlFolder = dir, WatchDownloads = false };   // DlFolder unset means the real Downloads
        var files = FindIndex.Build(st, null, null, CancellationToken.None);
        int read = index.Update(files, false, null, CancellationToken.None);
        Check(read == 5 && index.Count == 5, "inside: every readable file is read", read + " " + index.Count);
        Check(index.Search(new[] { "recur" }, 9).SequenceEqual(new[] { txt }), "inside: found by the start of a word");
        Check(index.Search(new[] { "photosynthesis", "light" }, 9).Count == 1 && index.Search(new[] { "photosynthesis", "midterm" }, 9).Count == 0, "inside: every word has to be there");
        var again = new ContentIndex(file);
        Check(again.Search(new[] { "dijkstra" }, 9).Count == 1 && ContentIndex.SavedCount(file) == 5, "inside: the index is kept");
        Check(again.Update(files, false, null, CancellationToken.None) == 0, "inside: unchanged files are not read twice");
        File.Delete(txt);
        again.Update(FindIndex.Build(st, null, null, CancellationToken.None), false, null, CancellationToken.None);
        Check(again.Search(new[] { "recursion" }, 9).Count == 0 && again.Count == 4, "inside: a file that is gone is forgotten");
        int waited = 0;
        var fresh = new ContentIndex(Path.Combine(dir, "x.idx"));
        fresh.Update(files, false, () => ++waited <= 1, CancellationToken.None);
        Check(fresh.Count <= 1, "inside: stops when told to (a game is full screen)");

        // real documents, when the sample folder is given (LibreOffice and reportlab output)
        var samples = Environment.GetEnvironmentVariable("REFILL_PDF_SAMPLES");
        if (samples != null)
            foreach (var f in Directory.GetFiles(samples, "*.pdf"))
            {
                var t = FindText.Read(f, CancellationToken.None);
                Console.WriteLine("        " + Path.GetFileName(f) + ": " + t);
                Check(FindText.Words(t).Length > 10, "inside: real PDF " + Path.GetFileName(f));
            }
    }

    static void ShelfTests()
    {
        string dir = Path.Combine(root, "shelf"), a = Path.Combine(dir, "a"), b = Path.Combine(dir, "b"), to = Path.Combine(dir, "to");
        foreach (var d in new[] { a, b, to }) Directory.CreateDirectory(d);
        string one = Put(a, "one.txt", "1"), two = Put(b, "two.txt", "2"), clash = Put(to, "one.txt", "old");
        try { File.Delete(ShelfStore.File_); } catch { }
        Check(ShelfStore.Add(new[] { one, two, one, Path.Combine(dir, "nothing") }) == 2 && ShelfStore.Load().SequenceEqual(new[] { one, two }), "shelf: parks files once");
        ShelfStore.Remove(new[] { one });
        Check(ShelfStore.Load().SequenceEqual(new[] { two }) && File.Exists(one), "shelf: taking off never touches the file");

        if (Environment.OSVersion.Platform == PlatformID.Win32NT) MoveChecks(dir, b, to, one, two, clash);
        else Skipped("move: History and Undo", "MoveFileEx is Windows only");
        Check(FindActions.CopyTo(new History(Path.Combine(dir, "copies.log")), new[] { one, two }, to).Ok && File.Exists(two) && Directory.GetFiles(to).Length >= 3 && File.ReadAllText(clash) == "old", "copy to: keeps both");
    }

    // its own method: Mono can't even load it (MoveFileEx)
    static void MoveChecks(string dir, string linked, string to, string one, string two, string clash)
    {
        var hist = new History(Path.Combine(dir, "history.log"));
        var may = FindActions.MayChange;
        try
        {
            FindActions.MayChange = p => !Paths.Under(p, linked);
            var moved = FindActions.Move(hist, new[] { one }, to);
            Check(moved.Ok && File.ReadAllText(clash) == "old" && moved.Paths[0] != clash && File.Exists(moved.Paths[0]), "move: keeps both, never over a file", string.Join("; ", moved.Errors));
            Check(FileByHand.Undo(hist, moved.Batch).Ok && File.Exists(one), "move: Undo puts it back");
            var no = FindActions.Move(hist, new[] { two }, to);
            Check(no.Paths.Count == 0 && no.Errors[0].Contains("Use Copy") && File.Exists(two), "move: what may not be moved says to copy");
        }
        finally { FindActions.MayChange = may; }
    }

    static void PeekTests()
    {
        // which bytes have arrived: pieces 0, 1 and 3 of 4, the file starting 5 bytes into the download
        var s = new Peek.State { Length = 30, Offset = 5, PieceLength = 10, Bits = new byte[] { 0xD0 } };
        Check(s.Run(0) == 15 && s.Run(14) == 1 && s.Run(15) == 0 && s.Run(25) == 5 && s.Run(30) == 0, "watch: only what has arrived is read", s.Run(0) + " " + s.Run(25));

        string dir = Path.Combine(root, "peek"); Directory.CreateDirectory(dir);
        var data = new byte[300000]; new Random(3).NextBytes(data);
        string file = Path.Combine(dir, "v.mkv"); File.WriteAllBytes(file, data);
        var live = new Peek.State { Path = file, Length = data.Length, PieceLength = 100000, Bits = new byte[] { 0x80 } };
        using (var server = new PeekServer(() => live, "v.mkv"))
        {
            new Thread(() => { Thread.Sleep(700); live.Bits = new byte[] { 0xE0 }; }) { IsBackground = true }.Start();
            var sw = Stopwatch.StartNew();
            var got = Fetch(server.Url, 50000, 249999, out string range);
            Check(got.SequenceEqual(data.Skip(50000).Take(200000)) && range == "bytes 50000-249999/300000" && sw.ElapsedMilliseconds > 500, "watch: waits for bytes that haven't arrived", got.Length + " " + range);
            Check(Fetch(server.Url, null, null, out _).SequenceEqual(data), "watch: the whole file");
            try { Fetch(server.Url.Replace("/v.mkv", "x/v.mkv").Replace("127.0.0.1", "127.0.0.1"), 0, 1, out _); Check(Fetch(server.Url.Substring(0, server.Url.IndexOf('/', 8)) + "/wrong/v.mkv", 0, 1, out _).Length == 0, "watch: only the secret address answers"); }
            catch (WebException) { Check(true, "watch: only the secret address answers"); }
        }

        // MP4: the index first can start early, the index at the end cannot
        byte[] Box(string type, int size) { var x = new byte[size]; x[2] = (byte)(size >> 8); x[3] = (byte)size; Encoding.ASCII.GetBytes(type).CopyTo(x, 4); return x; }
        string early = Path.Combine(dir, "early.mp4"), late = Path.Combine(dir, "late.mp4");
        File.WriteAllBytes(early, Box("ftyp", 24).Concat(Box("moov", 100)).Concat(Box("mdat", 1000)).ToArray());
        File.WriteAllBytes(late, Box("ftyp", 24).Concat(Box("mdat", 1000)).Concat(Box("moov", 100)).ToArray());
        var all = new byte[] { 0xFF };
        Check(Peek.Mp4Index(new Peek.State { Path = early, Length = 1124, PieceLength = 200, Bits = all }) == "ready", "watch: an MP4 with its index first");
        Check(Peek.Mp4Index(new Peek.State { Path = late, Length = 1124, PieceLength = 200, Bits = new byte[] { 0x80 } }) == "end", "watch: an MP4 with its index at the end");

        LiveAria(dir);
    }

    static byte[] Fetch(string url, long? from, long? to, out string range)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Proxy = null;
        if (from.HasValue) req.AddRange(from.Value, to.Value);
        using (var res = (HttpWebResponse)req.GetResponse())
        using (var ms = new MemoryStream())
        {
            res.GetResponseStream().CopyTo(ms);
            range = res.Headers["Content-Range"];
            return ms.ToArray();
        }
    }

    // the real thing, when aria2 is on the machine: a slow download, asked for in order, read while it runs
    static void LiveAria(string dir)
    {
        string aria = Environment.GetEnvironmentVariable("REFILL_TEST_ARIA2") ?? Environment.GetEnvironmentVariable("REFILL_ARIA2");   // the first is the CI's
        if (aria == null && File.Exists("/usr/bin/aria2c")) aria = "/usr/bin/aria2c";
        if (aria == null) { Skipped("watch: with real aria2", "aria2 isn't here"); return; }
        var data = new byte[24 << 20]; new Random(5).NextBytes(data);
        var web = new TcpListener(IPAddress.Loopback, 0); web.Start();
        int port = ((IPEndPoint)web.LocalEndpoint).Port;
        new Thread(() =>
        {
            try
            {
                while (true)
                {
                    var c = web.AcceptTcpClient();
                    new Thread(() =>
                    {
                        try
                        {
                            using (c)
                            {
                                var net = c.GetStream();
                                var r = new StreamReader(net, Encoding.ASCII);
                                string line; long from = 0, to = data.Length - 1; bool ranged = false;
                                while (!string.IsNullOrEmpty(line = r.ReadLine()))
                                    if (line.StartsWith("Range: bytes=")) { var p = line.Substring(13).Split('-'); from = long.Parse(p[0]); if (p[1].Length > 0) to = long.Parse(p[1]); ranged = true; }
                                var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + (ranged ? "206 Partial Content\r\nContent-Range: bytes " + from + "-" + to + "/" + data.Length : "200 OK")
                                    + "\r\nContent-Length: " + (to - from + 1) + "\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n");
                                net.Write(head, 0, head.Length);
                                for (long at = from; at <= to; at += 65536) { net.Write(data, (int)at, (int)Math.Min(65536, to - at + 1)); Thread.Sleep(30); }   // about 2 MB a second each
                            }
                        }
                        catch { }
                    }) { IsBackground = true }.Start();
                }
            }
            catch { }
        }) { IsBackground = true }.Start();

        var p2 = new TcpListener(IPAddress.Loopback, 0); p2.Start(); int rpc = ((IPEndPoint)p2.LocalEndpoint).Port; p2.Stop();
        var proc = Process.Start(new ProcessStartInfo(aria, "--enable-rpc --rpc-listen-port=" + rpc + " --dir=\"" + dir + "\" --file-allocation=none --min-split-size=1M --split=4 --max-connection-per-server=4 --disk-cache=16M --quiet=true") { UseShellExecute = false, CreateNoWindow = true });
        try
        {
            object Call(string method, params object[] prm)
            {
                var body = Encoding.UTF8.GetBytes(JsonOut.Write(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = "t", ["method"] = method, ["params"] = prm.ToList() }));
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + rpc + "/jsonrpc");
                req.Proxy = null; req.Method = "POST"; req.ContentLength = body.Length; req.KeepAlive = false;
                using (var w = req.GetRequestStream()) w.Write(body, 0, body.Length);
                using (var res = req.GetResponse())
                using (var r = new StreamReader(res.GetResponseStream())) return ((Dictionary<string, object>)MiniJson.Parse(r.ReadToEnd()))["result"];
            }
            for (int i = 0; i < 50; i++) try { Call("aria2.getVersion"); break; } catch { Thread.Sleep(100); }
            string gid = (string)Call("aria2.addUri", new List<object> { "http://127.0.0.1:" + port + "/movie.mkv" }, new Dictionary<string, object>());
            Thread.Sleep(600);
            Call("aria2.changeOption", gid, new Dictionary<string, object> { ["stream-piece-selector"] = "inorder" });
            Peek.State State() => Peek.Read(Call("aria2.tellStatus", gid) as Dictionary<string, object>);
            Peek.State st = null;
            for (int i = 0; i < 100 && (st == null || st.Run(0) < 4 << 20); i++) { Thread.Sleep(100); st = State(); }
            Check(st != null && !st.Done && st.Run(0) >= 4 << 20, "watch: aria2 gives the start of the file first", st == null ? "no status" : st.Run(0).ToString());
            long have = st.Run(0);
            var buf = new byte[1 << 20];
            int n = Peek.ReadAt(st.Path, have - buf.Length, buf, buf.Length);
            Check(n == buf.Length && buf.SequenceEqual(data.Skip((int)have - buf.Length).Take(buf.Length)), "watch: what aria2 says has arrived really is on disk");
            using (var server = new PeekServer(State, "movie.mkv") { WaitSeconds = 20 })
                Check(Fetch(server.Url, null, null, out _).SequenceEqual(data), "watch: played through while downloading, byte for byte");
        }
        finally { try { proc.Kill(); } catch { } web.Stop(); }
    }

    static void FindWindowTests()
    {
        string dir = Path.Combine(root, "findwin"); Directory.CreateDirectory(dir);
        Put(dir, "Recursion notes.txt", "words");
        var had = File.Exists(Paths.SettingsFile) ? File.ReadAllBytes(Paths.SettingsFile) : null;
        new Settings { FilesRoot = dir, DlFolder = dir, WatchDownloads = false }.Save();
        try
        {
            using (var host = new FindHost(new History(), p => { }))
            {
                var rows = host.Results("recurs", CancellationToken.None, out string status, out _);
                Check(rows.Any(r => r.Header == "Top hit") && rows.Any(r => r.Hit != null && r.Hit.Item.Name == "Recursion notes.txt" && r.Hit.Marks.Count > 0), "search box: a top hit with its letters marked");
                Check(rows.Any(r => r.Title == FindHost.InsideOff), "search box: offers to search inside files");
                using (var box = new FindBox(host, 1f))
                {
                    box.List.Set(rows);
                    box.List.Size = new Size(640, box.List.Wanted);
                    using (var bmp = new Bitmap(640, box.List.Wanted)) { box.List.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height)); }
                    Check(box.List.Current?.Hit != null, "search box: the first result is picked and draws");
                }
            }
            using (var shelf = new ShelfForm(new History(), 1f)) { ShelfStore.Add(new[] { Path.Combine(dir, "Recursion notes.txt") }); shelf.Reload(); Check(shelf.Text.StartsWith("Refill Shelf ("), "shelf window: lists what is parked", shelf.Text); }
        }
        finally { if (had != null) File.WriteAllBytes(Paths.SettingsFile, had); else File.Delete(Paths.SettingsFile); }
    }
}
