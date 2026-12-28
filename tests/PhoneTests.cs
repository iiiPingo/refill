using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Refill;

// 3.0.0: Send to phone. Everything here talks to this PC's own address (127.0.0.1), so Windows never asks about the network.
static partial class Test
{
    static (int code, string head, byte[] body) PhoneAsk(PhoneServer s, string path, string extra = "", string method = "GET", byte[] send = null, string host = null)
    {
        using (var c = new TcpClient())
        {
            c.Connect(IPAddress.Loopback, int.Parse(s.Host.Split(':')[1])); c.ReceiveTimeout = 10000;
            var n = c.GetStream();
            var top = Encoding.ASCII.GetBytes(method + " " + path + " HTTP/1.1\r\nHost: " + (host ?? s.Host) + "\r\n" + (send != null ? "Content-Length: " + send.Length + "\r\n" : "") + extra + "\r\n");
            n.Write(top, 0, top.Length); if (send != null) n.Write(send, 0, send.Length);
            var all = new MemoryStream(); var buf = new byte[1 << 16]; int at = -1; long need = -1;
            while (true)
            {
                int k; try { k = n.Read(buf, 0, buf.Length); } catch (IOException) { break; }
                if (k <= 0) break; all.Write(buf, 0, k);
                if (at < 0)
                {
                    string h = Encoding.ASCII.GetString(all.GetBuffer(), 0, (int)Math.Min(all.Length, 9000)); at = h.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (at >= 0) need = long.Parse(System.Text.RegularExpressions.Regex.Match(h.Substring(0, at), @"Content-Length: (\d+)").Groups[1].Value);
                }
                if (at >= 0 && (method == "HEAD" || all.Length >= at + 4 + need)) break;
            }
            if (at < 0) return (0, "", new byte[0]);
            var raw = all.ToArray(); string head = Encoding.ASCII.GetString(raw, 0, at);
            return (int.Parse(head.Split(' ')[1]), head, raw.Skip(at + 4).ToArray());
        }
    }

    static void PhoneServerTests()
    {
        string dir = Path.Combine(root, "phone"), save = Path.Combine(dir, "Downloads"), was = Paths.DataDir;
        Directory.CreateDirectory(save); Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        try
        {
            var clip = new byte[300000]; new Random(3).NextBytes(clip);
            string a = Path.Combine(dir, "Clip é.mp4"), b = Path.Combine(dir, "note.txt"), html = Path.Combine(dir, "page.html"); Paint(Path.Combine(dir, "Hill.png"), 640, 400, 4);
            File.WriteAllBytes(a, clip); File.WriteAllText(b, "hello"); File.WriteAllText(html, "<script>1</script>");
            string bad = null; try { new PhoneServer(new[] { a }, save).Open(IPAddress.Any); } catch (ArgumentException) { bad = "no"; }
            Check(bad == "no" && !PhoneNet.IsHome(IPAddress.Parse("8.8.8.8")) && !PhoneNet.IsHome(IPAddress.Parse("172.32.0.1")) && PhoneNet.IsHome(IPAddress.Parse("172.20.1.4")) && PhoneNet.IsHome(IPAddress.Parse("192.168.1.9")), "phone: only a home address, never every address");
            using (var s = new PhoneServer(new[] { a }, save)) using (var s2 = new PhoneServer(new[] { a, b, html, Path.Combine(dir, "Hill.png") }, save))
            {
                s.Open(IPAddress.Loopback); s2.Open(IPAddress.Loopback);
                Check(s.Code != s2.Code && s.Code.Length == 24 && s.Host != s2.Host, "phone: a new code and port each time");
                var go = PhoneAsk(s, "/" + s.Code);
                string to = System.Text.RegularExpressions.Regex.Match(go.head, @"Location: (\S+)").Groups[1].Value;
                Check(go.code == 302 && to.StartsWith("/" + s.Code + "/f/0/"), "phone: one file, the scan goes straight to it", go.head);
                var full = PhoneAsk(s, to); Check(full.code == 200 && full.body.SequenceEqual(clip) && full.head.Contains("video/mp4") && full.head.Contains("inline"), "phone: the whole file arrives, shown by the phone");
                for (int i = 0; i < 200 && !s.Files[0].Done; i++) System.Threading.Thread.Sleep(10);   // the server notes it after its last write, which the phone can beat
                Check(s.Files[0].Done && s.Seen, "phone: and it knows it is there");
                var mid = PhoneAsk(s, to, "Range: bytes=1000-1999\r\n"); Check(mid.code == 206 && mid.body.SequenceEqual(clip.Skip(1000).Take(1000)) && mid.head.Contains("bytes 1000-1999/300000"), "phone: a piece of it");
                Check(PhoneAsk(s, to, "Range: bytes=-5\r\n").body.SequenceEqual(clip.Skip(299995)) && PhoneAsk(s, to, "Range: bytes=299990-\r\n").body.Length == 10 && PhoneAsk(s, to, "Range: bytes=400000-\r\n").code == 416, "phone: its end, and past its end");

                Check(PhoneAsk(s, "/").code == 404 && PhoneAsk(s, "/" + s2.Code).code == 404 && PhoneAsk(s, "/" + s.Code, host: "evil.example").code == 404 && PhoneAsk(s, "/" + s.Code + "/f/1/x").code == 404 && PhoneAsk(s, "/" + s.Code + "/f/0/../../note.txt").code != 0 && !Encoding.ASCII.GetString(PhoneAsk(s, "/" + s.Code + "/f/0/../../note.txt").body).Contains("hello"), "phone: nothing without the code, by another name, or beside the file");
                var page = Encoding.UTF8.GetString(PhoneAsk(s2, "/" + s2.Code).body);
                Check(page.Contains("4 files") && page.Contains("note.txt") && page.Contains("Save all") && page.Contains("Send to PC") && !page.Contains("http://") && !page.Contains("https://"), "phone: several files, one page, nothing from the internet");
                Check(PhoneAsk(s2, "/" + s2.Code + "/f/2/page.html").head.Contains("attachment"), "phone: a web page is saved, never run");
                var th = PhoneAsk(s2, "/" + s2.Code + "/t/3"); Check(th.code == 200 && th.body.Length > 500 && th.body[0] == 0xFF, "phone: a small picture for the page");
                var zip = PhoneAsk(s2, "/" + s2.Code + "/z"); string zp = Path.Combine(dir, "all.zip"), unz = Path.Combine(dir, "unz"); File.WriteAllBytes(zp, zip.body); Directory.CreateDirectory(unz);
                using (var p = Process.Start(new ProcessStartInfo(@"C:\Windows\System32\tar.exe", "-xf \"" + zp + "\" -C \"" + unz + "\"") { UseShellExecute = false, CreateNoWindow = true })) { p.WaitForExit(20000); Check(p.ExitCode == 0 && Directory.GetFiles(unz).Length == 4 && File.ReadAllBytes(Directory.GetFiles(unz, "Clip*")[0]).SequenceEqual(clip), "phone: Save all as one zip that opens", string.Join(", ", Directory.GetFiles(unz).Select(Path.GetFileName))); }

                // from the phone
                var pic = Encoding.ASCII.GetBytes("a photo"); string u = "/" + s2.Code + "/u"; string hdr(string n) => "X-Refill: 1\r\nX-Name: " + Uri.EscapeDataString(n) + "\r\n";
                var saved = new List<string>(); s2.Saved = saved.Add;
                Check(PhoneAsk(s2, u, hdr("IMG 1.jpg"), "POST", pic).code == 200 && PhoneAsk(s2, u, hdr("IMG 1.jpg"), "POST", pic).code == 200 && saved.Count == 2 && File.Exists(Path.Combine(save, "IMG 1.jpg")) && saved[0] != saved[1] && File.ReadAllText(saved[1]) == "a photo", "phone: Send to PC saves it, and a second one beside it", string.Join(", ", saved.Select(Path.GetFileName)));
                Check(DlKeep.Has(saved[0]) && WebMark.Read(saved[0])?.Length > 0, "phone: it stays in Downloads, marked as from outside");
                PhoneAsk(s2, u, hdr(@"..\..\evil.txt"), "POST", pic); PhoneAsk(s2, u, hdr("con.txt"), "POST", pic); PhoneAsk(s2, u, hdr("a/b:c?.txt"), "POST", pic);
                Check(!File.Exists(Path.Combine(root, "evil.txt")) && !File.Exists(Path.Combine(dir, "evil.txt")) && saved.All(p => Paths.Same(Path.GetDirectoryName(p), save)) && saved.Any(p => Path.GetFileName(p) == "_con.txt"), "phone: a wicked name can't leave the folder", string.Join(", ", saved.Select(Path.GetFileName)));
                Check(PhoneAsk(s2, u, "X-Name: x.txt\r\n", "POST", pic).code == 404 && PhoneAsk(s2, u, hdr("x.txt") + "Origin: http://evil.example\r\n", "POST", pic).code == 404, "phone: another web page can't send anything");
                s2.FreeSpace = d => 1000; Check(PhoneAsk(s2, u, hdr("big.bin"), "POST", pic).code == 507, "phone: a full drive is said, not filled"); s2.FreeSpace = d => long.MaxValue;
                using (var c = new TcpClient()) { c.Connect(IPAddress.Loopback, int.Parse(s2.Host.Split(':')[1])); c.ReceiveTimeout = 5000; c.GetStream().Write(new byte[] { 22, 3, 1, 0, 5, 1, 2, 3 }, 0, 8); int got = -1; var sw = Stopwatch.StartNew(); try { got = c.GetStream().Read(new byte[9], 0, 9); } catch (IOException) { got = 0; } Check(got == 0 && sw.ElapsedMilliseconds < 1000, "phone: a try over https is turned away at once"); }

                // closed halfway: the port is dead and no half file stays
                var c2 = new TcpClient(); c2.Connect(IPAddress.Loopback, int.Parse(s2.Host.Split(':')[1]));
                var part = Encoding.ASCII.GetBytes("POST " + u + " HTTP/1.1\r\nHost: " + s2.Host + "\r\nContent-Length: 1000000\r\n" + hdr("half.bin") + "\r\nhalf"); c2.GetStream().Write(part, 0, part.Length);
                for (int i = 0; i < 100 && !s2.Busy; i++) Thread.Sleep(20);
                bool mid1 = s2.Busy && Directory.GetFiles(save, "*.part").Length == 1; s2.Dispose();
                for (int i = 0; i < 100 && Directory.GetFiles(save, "*.part").Length > 0; i++) Thread.Sleep(20);
                bool dead = false; try { using (var c3 = new TcpClient()) c3.Connect(IPAddress.Loopback, int.Parse(s2.Host.Split(':')[1])); } catch (SocketException) { dead = true; }
                Check(mid1 && dead && Directory.GetFiles(save, "*.part").Length == 0 && !File.Exists(Path.Combine(save, "half.bin")), "phone: closing the window ends it at once and leaves no half file"); c2.Close();
                File.Delete(a); var gone = PhoneAsk(s, to); Check(gone.code == 404 && Encoding.UTF8.GetString(gone.body).Contains("on your PC any more") && s.Trouble.Contains("isn't there"), "phone: a file that went away is said on both sides");
            }
            var pf = new PhoneFile { Size = 100 }; pf.Sent(50, 100); pf.Sent(0, 20); pf.Sent(10, 40); bool not = !pf.Done; pf.Sent(40, 50); Check(not && pf.Done && pf.Have == 100, "phone: pieces in any order add up once");
            Check(PhoneNet.Judge(new List<(bool, int)>(), 2, false) == PhoneDoor.Asking && PhoneNet.Judge(new List<(bool, int)> { (true, 2) }, 4, false) == PhoneDoor.PublicOnly && PhoneNet.Judge(new List<(bool, int)> { (true, 6), (false, 2) }, 2, false) == PhoneDoor.Blocked && PhoneNet.Judge(new List<(bool, int)> { (true, 6) }, 4, false) == PhoneDoor.Open, "phone: what Windows Firewall says is read right");
            var order = PhoneNet.Sorted(new[] { new NetCard { Name = "vEthernet (WSL)", Virtual = true, Gateway = true }, new NetCard { Name = "Ethernet 2" }, new NetCard { Name = "Ethernet", Gateway = true }, new NetCard { Name = "Wi-Fi", Gateway = true } });
            Check(string.Join(",", order.Select(c => c.Name)) == "Wi-Fi,Ethernet,Ethernet 2,vEthernet (WSL)", "phone: the real card first, made-up ones last");
        }
        finally { Paths.DataDir = was; }
    }

    static void PhoneWindowTests()
    {
        string dir = Path.Combine(root, "phone2"), was = Paths.DataDir; Directory.CreateDirectory(dir); Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        string f = Path.Combine(dir, "note.txt"); File.WriteAllText(f, "hello");
        int shelf = 0; PhoneWindow.ShowShelf = () => shelf++; PhoneWindow.SaveDir = () => dir;
        var home = new NetCard { Name = "Wi-Fi", Network = "HomeNet", Ip = IPAddress.Loopback, Gateway = true }; var wsl = new NetCard { Name = "vEthernet", Ip = IPAddress.Parse("127.0.0.2"), Virtual = true };
        var cards = new List<NetCard> { home }; var door = PhoneDoor.Open;
        PhoneNet.CardsHook = () => cards; PhoneNet.DoorHook = c => door;
        void Until(Func<bool> ok, int ms = 5000) { var sw = Stopwatch.StartNew(); while (!ok() && sw.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(10); } }
        void Press(FlatBtn x) => typeof(FlatBtn).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(x, new object[] { EventArgs.Empty });
        PhoneWindow Open(params string[] p) { PhoneWindow.Send(p, 1f); var x = PhoneWindow.Current; x.Text = "TEST"; Until(() => !x.SaysForTest.StartsWith("Getting ready")); return x; }
        try
        {
            var w = Open(f); Check(w.HasCodeForTest && w.SaysForTest.Contains("Scan it with your camera") && w.SaysForTest.Contains("HomeNet") && w.DoneForTest.Visible, "phone window: the code, and which Wi-Fi", w.SaysForTest);
            Check(!w.ShowInTaskbar && w.TopMost, "phone window: a widget, no taskbar button, on top");
            var srv = w.ServerForTest; Task.Run(() => PhoneAsk(srv, "/" + srv.Code + "/f/0/note.txt")); Until(() => w.SaysForTest.StartsWith("Sent")); Check(w.SaysForTest == "Sent / note.txt is on your phone", "phone window: it says when it is there", w.SaysForTest);
            Task.Run(() => PhoneAsk(srv, "/" + srv.Code + "/u", "X-Refill: 1\r\nX-Name: IMG.jpg\r\n", "POST", new byte[9])); Until(() => shelf > 0); Check(shelf == 1 && ShelfStore.Load().Any(p => p.EndsWith("IMG.jpg")) && w.SaysForTest.StartsWith("Saved"), "phone window: what the phone sends shows on the Shelf", w.SaysForTest);
            w.Close(); Check(srv.Closed && PhoneWindow.Current == null, "phone window: closed, and so is the way in");
            cards = new List<NetCard> { home, wsl }; w = Open(f); Check(w.NetForTest.Visible && w.NetForTest.Text == "HomeNet (Wi-Fi)", "phone window: another network can be picked", w.NetForTest.Text); w.Close();
            cards = new List<NetCard>(); w = Open(f); Check(!w.HasCodeForTest && w.AgainForTest.Visible && w.SaysForTest.Contains("isn't on a home network"), "phone window: no network, no dead code", w.SaysForTest);
            cards = new List<NetCard> { home }; Press(w.AgainForTest); Until(() => w.HasCodeForTest); Check(w.HasCodeForTest, "phone window: Try again brings the code"); w.Close();
            door = PhoneDoor.Blocked; w = Open(f); Check(!w.HasCodeForTest && w.ServerForTest == null && w.OpenForTest.Visible && w.SaysForTest.Contains("Windows Firewall"), "phone window: the firewall says no, so no code", w.SaysForTest); w.Close();
            door = PhoneDoor.PublicOnly; w = Open(f); Check(w.SaysForTest.StartsWith("HomeNet is set to Public"), "phone window: a Public network is named", w.SaysForTest); w.Close();
            door = PhoneDoor.Asking; w = Open(f); Check(!w.HasCodeForTest && w.SaysForTest.Contains("Press Allow"), "phone window: Windows asks first", w.SaysForTest); door = PhoneDoor.Open; Until(() => w.HasCodeForTest); Check(w.HasCodeForTest, "phone window: allowed, and the code comes by itself"); w.Close();
            w = Open(Path.Combine(dir, "no such.txt")); Check(w.SaysForTest == "That file isn't there any more.", "phone window: a missing file", w.SaysForTest); w.Close();
            w = Open(); Check(w.HasCodeForTest && w.ServerForTest.Page, "phone window: with no files it is there for what the phone sends"); w.Close();
        }
        finally { PhoneWindow.Current?.Close(); PhoneNet.CardsHook = null; PhoneNet.DoorHook = null; Paths.DataDir = was; }
    }

    // --phone <seconds> <folder to save in> [files]: the way in, on 127.0.0.1, for a look at its page in a browser. Prints the link
    static int PhoneTool(int seconds, string save, string[] files)
    {
        Paths.DataDir = Path.Combine(save, "data"); Directory.CreateDirectory(Paths.DataDir);
        using (var s = new PhoneServer(files, save)) { s.Open(IPAddress.Loopback); Console.WriteLine(s.Url); Console.Out.Flush(); for (int i = 0; i < seconds * 10 && !File.Exists(Path.Combine(save, "stop")); i++) Thread.Sleep(100); }
        return 0;
    }

    // --qr <text> <file.txt>: the squares as 0 and 1, for a check with someone else's reader
    static int QrTool(string dir)
    {
        foreach (int n in new[] { 5, 14, 20, 40, 60, 80, 100, 120, 150, 178, 210 })
        {
            string t = "http://192.168.1.23:51234/" + string.Concat(Enumerable.Range(0, 200).Select(i => (char)('A' + i * 7 % 26))); t = t.Substring(0, n);
            var q = new Qr(t); File.WriteAllText(Path.Combine(dir, "qr-" + n + ".txt"), t + "\n" + string.Join("\n", Enumerable.Range(0, q.Size).Select(y => string.Concat(Enumerable.Range(0, q.Size).Select(x => q.Dark[y, x] ? '1' : '0')))));
        }
        return 0;
    }
}
