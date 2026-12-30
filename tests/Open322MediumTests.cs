using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Refill;

// 3.2.2: the medium items of the 3.1.0 audit. Made-up files only, a stand-in for the Recycle Bin, nothing online.
// (A line that ends in //NEW uses something the version before didn't have: leave those out to try the rest on it.)
static partial class Test
{
    static void Open322Medium()
    {
        string dir = Path.Combine(root, "medium322"), was = Paths.DataDir; Directory.CreateDirectory(dir);
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            Medium322Files(dir); Medium322Marks(dir); Medium322Hostile(dir); Medium322Status(); Medium322Web(); Medium322Index(dir); Medium322Window(dir);
        }
        finally { Paths.DataDir = was; }
    }

    static void Hop(string link, string to)
    {
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + to + "\"") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit(10000);
    }

    static void Medium322Files(string dir)
    {
        // M-03
        string deep = Path.Combine(dir, "long"); while (deep.Length < 280) deep = Path.Combine(deep, new string('d', 40));
        string why = ""; bool made = false;
        try { Directory.CreateDirectory(deep); File.WriteAllText(Path.Combine(deep, "x.txt"), "x"); made = File.Exists(Path.Combine(deep, "x.txt")); } catch (Exception ex) { why = ex.Message; }
        if (made || Convert.ToInt32(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", 0) ?? 0) == 1) Check(made, "files: a path longer than 260 letters works", why);
        else Skipped("files: a path longer than 260 letters works", "long paths are off in this Windows");

        // M-04
        var st = new Settings { FilesRoot = Path.Combine(dir, "sorted"), WatchDownloads = false }; st.Types[Kind.Folders].On = true;
        var e = new Engine(st, new History(Path.Combine(dir, "m.log")), new Snapshot(Path.Combine(dir, "ms.txt")));
        var ops = new FileOps(e);
        string src = Path.Combine(dir, "src"), into = Path.Combine(dir, "into"); Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "a.txt"), new string('a', 4000)); File.WriteAllText(Path.Combine(src, "b.txt"), new string('b', 4000));
        Mover.ForceCopy = true;
        try
        {
            ops.FreeBytes = d => (50L << 20) + 5000;
            var r = ops.Move(new[] { src }, into);
            Check(!r.Ok && r.Errors[0].StartsWith("Not enough disk space") && Directory.GetFiles(src).Length == 2 && !Directory.Exists(Path.Combine(into, "src")), "files: a move to a full drive moves nothing at all", string.Join(" ", r.Errors));
            ops.FreeBytes = d => 1L << 40;
            r = ops.Move(new[] { src }, into);
            Check(r.Ok && Directory.GetFiles(Path.Combine(into, "src")).Length == 2, "files: with room it goes", string.Join(" ", r.Errors));
        }
        finally { Mover.ForceCopy = false; }

        string other = Path.Combine(dir, "somewhere"), hop = Path.Combine(dir, "hop"); Directory.CreateDirectory(other); File.WriteAllText(Path.Combine(other, "mine.txt"), "x"); Hop(hop, other);
        var d1 = e.Evaluate(hop, Mode.Explicit);
        Check(FileOps.IsLink(hop) && d1.Verdict == Verdict.Leave && d1.Why.Contains("shortcut"), "sort: a folder that only points at another one stays", d1.Verdict + " " + d1.Why);
        string cloud = Path.Combine(dir, "cloud"), away = Path.Combine(cloud, "away.txt"), shut = Path.Combine(cloud, "zz shut"); Directory.CreateDirectory(shut); File.WriteAllText(away, "x"); File.WriteAllText(Path.Combine(cloud, "here.txt"), "x");
        File.SetAttributes(away, FileAttributes.Offline);
        var d2 = e.Evaluate(cloud, Mode.Explicit);
        Check(d2.Verdict == Verdict.Leave && d2.Why.Contains("online-only"), "sort: a folder with files that are only online isn't looked into", d2.Verdict + " " + d2.Why);
        Directory.Move(shut, shut = Path.Combine(cloud, "a shut")); string sub = Path.Combine(cloud, "0 sub"); Directory.CreateDirectory(sub); File.Move(away, away = Path.Combine(sub, "away.txt"));
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = Directory.GetAccessControl(shut); acl.AddAccessRule(rule); Directory.SetAccessControl(shut, acl);
        try { Check(FileOps.OnlineOnly(cloud), "files: a folder that can't be read doesn't hide an online-only file in another"); }
        finally { acl.RemoveAccessRule(rule); Directory.SetAccessControl(shut, acl); }

        // Clean up: a folder with a link in it is not an empty one
        string inbox = Path.Combine(dir, "inbox"), holds = Path.Combine(inbox, "holds a link"), bare = Path.Combine(inbox, "bare"), nothing = Path.Combine(dir, "nothing");
        foreach (var x in new[] { holds, bare, nothing }) { Directory.CreateDirectory(x); }
        Hop(Path.Combine(holds, "to"), nothing);
        foreach (var x in new[] { holds, bare }) Directory.SetLastWriteTimeUtc(x, DateTime.UtcNow.AddDays(-90));
        var found = Cleanup.Scan(new Settings { FilesRoot = Path.Combine(dir, "sorted"), WatchDownloads = false }, new[] { inbox }, new List<string>(), DateTime.UtcNow.AddDays(40)).Where(s => s.Why == "empty folder").Select(s => Path.GetFileName(s.Path)).ToList();
        Check(found.Contains("bare") && !found.Contains("holds a link"), "clean up: an empty folder is offered, one with a link in it isn't", string.Join(",", found));
        Directory.Delete(Path.Combine(holds, "to")); Directory.Delete(hop);

        // a copy that was edited to the same size
        string one = Path.Combine(dir, "one.txt"); File.WriteAllText(one, "aaaa"); File.SetLastWriteTimeUtc(one, DateTime.UtcNow.AddHours(-1)); string looked = Watcher.Look(one);   //NEW
        Check(Watcher.Look(one) == looked, "copies: the same file is known again"); File.WriteAllText(one, "bbbb"); Check(Watcher.Look(one) != looked, "copies: edited to the same size, it is another file");   //NEW

        // M-07
        string tmp = Path.Combine(dir, "vt"); Directory.CreateDirectory(tmp); string mine = Path.Combine(tmp, "v.mp4"), not = Path.Combine(dir, "not yours.mp4"); File.WriteAllText(mine, "v"); File.WriteAllText(not, "n");
        Check(VideoQueue.MadeIn(tmp, not) == mine && VideoQueue.MadeIn(tmp, "a|<bad") == mine && VideoQueue.MadeIn(tmp, mine) == mine, "video: only a file from its own folder is taken as the video");   //NEW
    }

    // M-05
    static void Medium322Marks(string dir)
    {
        var mark = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
        string pic = MakePicture(Path.Combine(dir, "web.png"), 60, 40, System.Drawing.Imaging.ImageFormat.Png), home = MakePicture(Path.Combine(dir, "home.png"), 60, 40, System.Drawing.Imaging.ImageFormat.Png);
        Native.WriteStream(pic, "Zone.Identifier", mark);
        string To(string f) => Converter.Run(new ConvertJob { Src = f, Target = "jpg" }, new ConvertOptions(), null, CancellationToken.None);
        string a = To(pic), b = To(home);
        Check(Native.ReadStream(a, "Zone.Identifier") != null && Native.ReadStream(b, "Zone.Identifier") == null, "convert: what is made from a download counts as one, the rest doesn't");
        string locked = Path.Combine(dir, "locked.bin"); File.WriteAllText(locked, "x"); File.SetAttributes(locked, FileAttributes.ReadOnly);
        Downloads.MarkFromWeb(locked, "https://example.com/locked.bin", "");
        bool marked = Native.ReadStream(locked, "Zone.Identifier") != null && (File.GetAttributes(locked) & FileAttributes.ReadOnly) != 0; File.SetAttributes(locked, FileAttributes.Normal);
        Check(marked, "download: a read-only file is marked too, and stays read-only");
    }

    // M-09, M-17, M-23
    static void Medium322Hostile(string dir)
    {
        // a small file that says it is 30000 × 30000: only its first lines are real
        string bomb = Path.Combine(dir, "bomb.png");
        using (var f = File.Create(bomb))
        {
            void Chunk(string kind, byte[] data)
            {
                byte[] Big(uint v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
                var body = Encoding.ASCII.GetBytes(kind).Concat(data).ToArray(); uint c = 0xFFFFFFFF;
                foreach (var x in body) { c ^= x; for (int i = 0; i < 8; i++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
                foreach (var part in new[] { Big((uint)data.Length), body, Big(~c) }) f.Write(part, 0, part.Length);
            }
            f.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
            Chunk("IHDR", new byte[] { 0, 0, 0x75, 0x30, 0, 0, 0x75, 0x30, 1, 0, 0, 0, 0 });
            var z = new MemoryStream(); z.Write(new byte[] { 0x78, 0x9C }, 0, 2); using (var df = new DeflateStream(z, CompressionLevel.Fastest, true)) df.Write(new byte[3751 * 4], 0, 3751 * 4);
            Chunk("IDAT", z.ToArray()); Chunk("IEND", new byte[0]);
        }
        string says = "opened"; try { ImageIo.Load(bomb).Dispose(); } catch (ConvertError ex) { says = ex.Message; } catch (Exception ex) { says = ex.GetType().Name; }
        Check(says.Contains("too big") && says.Contains("30000"), "pictures: a tiny file that says it is enormous is turned away by its size", says);
        Check(ImageProbe.Size(bomb) == new Size(30000, 30000), "pictures: the size is read without opening it");   //NEW

        string words = "crash"; try { words = FindText.Words(null); } catch (NullReferenceException) { }
        Check(words == "", "inside files: no text is no words", words);

        string exe = Path.Combine(dir, "cut.exe"); var head = new byte[0x80]; head[0] = 0x4D; head[1] = 0x5A; head[0x3C] = 0xF0; head[0x3D] = head[0x3E] = head[0x3F] = 0xFF; File.WriteAllBytes(exe, head);
        int n = -1; try { n = ExeProbe.Sections(exe).Count; } catch (Exception ex) { says = ex.GetType().Name; }
        Check(n == 0, "programs: a file cut short, pointing past its end, is no program", says);
    }

    // M-15
    static void Medium322Status()
    {
        var st = new Settings { FilesRoot = "" }; var h = new History(Path.Combine(Paths.DataDir, "st.log")); if (File.Exists(Log.ErrorLog)) File.Delete(Log.ErrorLog);
        Task.WaitAll(Enumerable.Range(0, 2).Select(t => Task.Run(() => { for (int i = 0; i < 100; i++) StatusFile.Write(st, h, "C:\\" + t + "-" + i + ".exe"); })).ToArray());
        string log = File.Exists(Log.ErrorLog) ? File.ReadAllText(Log.ErrorLog) : "";
        Check(log.Length == 0 && File.ReadAllText(StatusFile.FilePath).Contains("exe=C:\\") && Directory.GetFiles(Paths.DataDir, "status*").Length == 1, "status: two writers at once don't trip over each other", Directory.GetFiles(Paths.DataDir, "status*").Length + " files, " + log.Split('\n')[0]);
    }

    // M-21
    static void Medium322Web()
    {
        int port; var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        var st = new Settings { DlBrowser = true, DlPort = port, DlToken = "made-up-code" };
        var api = LocalApi.Start(() => st);
        string Send(string origin, string token, int length)
        {
            using (var c = new TcpClient("127.0.0.1", port))
            {
                var s = c.GetStream(); s.ReadTimeout = 2500;
                var b = Encoding.ASCII.GetBytes("POST /add HTTP/1.1\r\nHost: 127.0.0.1:" + port + "\r\n" + (origin == null ? "" : "Origin: " + origin + "\r\n") + (token == null ? "" : "X-Refill-Token: " + token + "\r\n") + "Content-Length: " + length + "\r\n\r\n"); s.Write(b, 0, b.Length);
                var buf = new byte[64]; try { int n = s.Read(buf, 0, 64); return Encoding.ASCII.GetString(buf, 0, n); } catch (IOException) { return "no answer"; }
            }
        }
        try
        {
            string a = Send("https://evil.example", null, 4000000), b = Send(null, null, 4000000), c = Send(null, "made-up-code", 4000000);
            Check(a.StartsWith("HTTP/1.1 403"), "browser link: a web page is turned away before it has sent anything", a);
            Check(b.StartsWith("HTTP/1.1 401"), "browser link: and so is a long message without the code", b);
            Check(c == "no answer", "browser link: with the code it is waited for", c);
            var open = new List<TcpClient>();
            try
            {
                for (int i = 0; i < 40; i++) open.Add(new TcpClient("127.0.0.1", port));
                Thread.Sleep(400);
                int shut = open.Count(x => x.Client.Poll(0, SelectMode.SelectRead) && x.Available == 0);
                Check(shut >= 8 && shut < 40, "browser link: only so many are let in at once", shut + " of 40 turned away");
            }
            finally { foreach (var x in open) x.Close(); }
            string again = ""; for (int i = 0; i < 40 && !again.StartsWith("HTTP"); i++) { Thread.Sleep(100); try { again = Send("https://evil.example", null, 10); } catch (IOException) { } }
            Check(again.StartsWith("HTTP/1.1 403"), "browser link: and there is room again once they are gone", again);
        }
        finally { api.Stop(); }
    }

    // M-22
    static void Medium322Index(string dir)
    {
        var none = CancellationToken.None; string file = Path.Combine(dir, "c.idx"), doc = Path.Combine(dir, "doc.txt"); File.WriteAllText(doc, "x");
        var files = new List<FindItem> { new FindItem { Path = doc, Name = "doc.txt", Size = 10, Ticks = 5 } };
        var ix = new ContentIndex(file) { Reader = (p, c) => "hello" }; ix.Update(files, false, null, none);
        var was = ContentIndex.DriveThere; bool answered = false;
        try
        {
            ContentIndex.DriveThere = d => { answered = Task.Run(() => ix.Search(new[] { "hello" }, 5).Count).Wait(1500); return true; };
            ix.Update(new List<FindItem>(), false, null, none);
            Check(answered && ix.Count == 0, "inside files: a search doesn't wait for a slow drive");
        }
        finally { ContentIndex.DriveThere = was; }
        ix.Update(files, false, null, none); ix.Drop(); ContentIndex.Delete(file); ix.Save();   //NEW
        Check(!File.Exists(file), "inside files: once cleared, a pass still at work doesn't bring it back");   //NEW
    }

    // M-10, M-16, M-17, M-18, M-19, M-20
    static void Medium322Window(string dir)
    {
        const BindingFlags all = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
        var st = new Settings { FilesRoot = Path.Combine(dir, "wfiles"), Glass = false }; Directory.CreateDirectory(st.TargetDir(Kind.Images));
        using (var w = new MainWindow(st, new History(Path.Combine(dir, "w.log")), new Snapshot(Path.Combine(dir, "ws.txt"))) { forTest = true, ShowInTaskbar = false })
        {
            w.CreateControl(); var ops = w.Ops; var host = (ILookHost)w;
            string bin = Path.Combine(dir, "wbin"), pics = Path.Combine(dir, "wpics"); Directory.CreateDirectory(bin); Directory.CreateDirectory(pics);
            string original = Path.Combine(pics, "a.png"), made = Path.Combine(pics, "a (edited).png"); File.WriteAllText(original, "old"); File.WriteAllText(made, "edit!");
            string there = Path.Combine(bin, "it");
            // the original won't go
            ops.Recycler = p => false; ops.Restorer = (p, size) => false;
            var r = host.Replaced(made, original);
            Check(File.ReadAllText(original) == "old" && File.Exists(made) && r.Ok, "replace: a file that won't go stays, and the edit lies beside it", string.Join(" ", r.Errors));
            Check(r.KeptBoth, "replace: and it isn't called replaced");   //NEW
            // it went, but the edit couldn't take its place
            ops.Recycler = p => { File.Move(p, there); return true; }; ops.Restorer = (p, size) => { if (!File.Exists(there)) return false; File.Move(there, p); return true; };
            using (File.Open(made, FileMode.Open, FileAccess.Read, FileShare.Read)) r = host.Replaced(made, original);
            Check(File.Exists(original) && File.ReadAllText(original) == "old" && File.Exists(made), "replace: when the edit can't take its place, the original comes back", string.Join(" ", r.Errors));

            // the list of what can be redone, from two threads
            Exception trip = null;
            var redo = Enumerable.Range(0, 2).Select(t => Task.Run(() => { try { for (int i = 0; i < 300; i++) { var x = ops.Undo("none-" + t + "-" + i); var y = ops.LastUndone; if (i % 7 == 0) ops.Move(new string[0], pics); } } catch (Exception ex) { trip = ex; } })).ToArray();
            Task.WaitAll(redo); Check(trip == null, "undo: two at once don't trip", trip?.GetType().Name);

            string mb = "crash"; try { mb = w.BigMenu(new RowItem { Tag = Path.Combine(dir, "gone.iso") }) == null ? "none" : "a menu"; } catch (ArgumentOutOfRangeException) { }
            Check(mb == "none", "big files: no menu for a file that has just gone", mb);

            w.ShowPageForTest(4);
            var list = (RowList)typeof(MainWindow).GetField("driveList", all).GetValue(w); var page = (int)typeof(MainWindow).GetField("page", all).GetValue(w);
            typeof(System.Windows.Forms.Control).GetMethod("SetState", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(list, new object[] { 2, true });   // "visible", without a window on the screen
            for (var p = list.Parent; p != null; p = p.Parent) typeof(System.Windows.Forms.Control).GetMethod("SetState", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(p, new object[] { 2, true });
            Check(page == 4 && typeof(MainWindow).GetMethod("ListHere", all).Invoke(w, null) == list, "stats: the shortcuts work on the drive's own list", "page " + page + ", visible " + list.Visible);

            // his types change while they are counted
            st.Custom.Add(new CustomType { Name = "Maps", Folder = "Maps", Exts = new List<string> { ".osz" } });
            var mine = st.Custom.ToList(); st.Custom.Clear();   //NEW
            Check(MainWindow.MakeStats(new List<MoveRecord>(), st, null, mine).Space.Any(x => x.Item1 == "Maps"), "stats: counted with his types as they were when it began");   //NEW
        }

        // the Gallery goes while its previews are being read
        var pictures = Enumerable.Range(0, 12).Select(i => MakePicture(Path.Combine(dir, "g" + i + ".jpg"), 1600, 1200, System.Drawing.Imaging.ImageFormat.Jpeg)).ToList();
        using (var host = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0), ClientSize = new Size(700, 500) })
        {
            var v = new GalleryView(1f) { Dock = System.Windows.Forms.DockStyle.Fill }; host.Controls.Add(v); host.Show();
            v.SetItems(pictures.Select(p => new GalleryItem { Path = p, Kind = Kind.Images, When = DateTime.UtcNow, Size = 1 }));
            v.DrawToBitmap(new Bitmap(700, 500), new Rectangle(0, 0, 700, 500)); Thread.Sleep(60);
            host.Controls.Remove(v); v.Dispose(); Thread.Sleep(700);
            Check(v.KeptForTest == 0, "gallery: closed while it reads, it keeps no picture", v.KeptForTest.ToString());   //NEW
        }

        var full = PeekPlayer.FullScreen;   //NEW
        try { PeekPlayer.FullScreen = () => true; bool late = PeekPlayer.Late(TimeSpan.FromSeconds(20)), soon = PeekPlayer.Late(TimeSpan.FromSeconds(1)); PeekPlayer.FullScreen = () => false; Check(late && !soon && !PeekPlayer.Late(TimeSpan.FromSeconds(20)), "watch: after a wait it doesn't open over a game"); }   //NEW
        finally { PeekPlayer.FullScreen = full; }   //NEW

        // closed while a phone is being sent to, then opened again: closing the phone's window leaves it open
        PhoneNet.CardsHook = () => new List<NetCard>(); PhoneNet.DoorHook = c => PhoneDoor.Open;
        try
        {
            using (var w = new MainWindow(st, new History(Path.Combine(dir, "w2.log")), new Snapshot(Path.Combine(dir, "ws2.txt"))) { forTest = true, ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0) })
            {
                w.Show(); int closed = 0; w.FormClosed += (o, a) => closed++;
                PhoneWindow Phone() { PhoneWindow.Send(new string[0], 1f); PhoneWindow.Current.Text = "TEST"; return PhoneWindow.Current; }
                var p1 = Phone(); w.WaitFor(p1); w.WaitFor(p1);   //NEW
                var show = System.Windows.Forms.Message.Create(w.Handle, Native.WM_SHOW, IntPtr.Zero, IntPtr.Zero); typeof(MainWindow).GetMethod("WndProc", all).Invoke(w, new object[] { show }); p1.Close(); Pump(200); Check(closed == 0 && !w.IsDisposed, "phone: the window opened again meanwhile stays open");   //NEW
                var p2 = Phone(); w.WaitFor(p2); p2.Close(); Pump(300); Check(closed == 1, "phone: and one still closed goes with it", closed.ToString());   //NEW
            }
        }
        finally { PhoneWindow.Current?.Close(); PhoneNet.CardsHook = null; PhoneNet.DoorHook = null; }
    }
}
