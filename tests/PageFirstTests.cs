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
using System.Windows.Forms;
using Refill;

// 3.0.0: a page opens with what is saved, before aria2 or a slow drive has answered
static partial class Test
{
    // something on aria2's port that answers after a while, or never
    static TcpListener SlowAria(int ms)
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        new Thread(() =>
        {
            try
            {
                while (true)
                {
                    var c = l.AcceptTcpClient();
                    new Thread(() =>
                    {
                        try
                        {
                            if (ms < 0) { Thread.Sleep(30000); return; }
                            var s = c.GetStream(); var buf = new byte[8192]; s.Read(buf, 0, buf.Length); Thread.Sleep(ms);
                            var body = "{\"id\":\"r\",\"jsonrpc\":\"2.0\",\"result\":[]}";
                            var b = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n" + body);
                            s.Write(b, 0, b.Length); c.Close();
                        }
                        catch { }
                    }) { IsBackground = true }.Start();
                }
            }
            catch { }
        }) { IsBackground = true }.Start();
        return l;
    }

    static void PageFirstTests()
    {
        string was = Paths.DataDir, dir = Path.Combine(root, "first");
        Directory.CreateDirectory(dir); Paths.DataDir = dir;
        try
        {
            foreach (var (what, ms, count) in new[] { ("answers in 5 s", 5000, 2000), ("never answers", -1, 40), ("never answers", -1, 0) })
            {
                var aria = SlowAria(ms);
                Aria2.UseForTest(((IPEndPoint)aria.LocalEndpoint).Port);
                DlStore.Update<int>(l =>
                {
                    l.Clear();
                    for (int i = 0; i < count; i++) l.Add(new DlItem { Id = "i" + i, Gid = i < 3 ? "g" + i : "", State = i < 3 ? "active" : "error", Error = "x", Name = "file " + i + ".zip", Url = "https://example.com/" + i, Added = DateTime.UtcNow.AddMinutes(-i) });
                    return (true, 0);
                });
                var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
                using (var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0) })
                {
                    w.Show(); w.ClientSize = new Size(1100, 700); Application.DoEvents();
                    int before = -1; string says = null;
                    w.PageForTest(1).VisibleChanged += (o, e) => { if (before < 0) { before = w.DownloadListForTest.RowsForTest.Count(r => !r.Header); says = w.DownloadListForTest.Empty; } };
                    var sw = Stopwatch.StartNew();
                    w.ShowPageForTest(1); long took = sw.ElapsedMilliseconds;
                    string label = "downloads page, aria2 " + what + ", " + count + " saved: ";
                    Check(before == count, label + "the list is there before the page shows", before + " rows in " + took + " ms");
                    Check(took < 1200, label + "and it opens at once", took + " ms");
                    if (count == 0) Check(says.StartsWith("Nothing here yet"), label + "it says so", says);
                    if (count == 40)
                    {
                        int least = count; while (sw.ElapsedMilliseconds < 14000 && w.FollowUpsForTest == 0) { Application.DoEvents(); Thread.Sleep(20); least = Math.Min(least, w.DownloadListForTest.RowsForTest.Count(r => !r.Header)); }
                        Check(w.FollowUpsForTest > 0 && sw.ElapsedMilliseconds < 12000, label + "it gives up on an aria2 that is stuck", sw.ElapsedMilliseconds + " ms");
                        Check(least == count, label + "and no row goes away meanwhile", least.ToString());
                    }
                    w.Close();
                }
                aria.Stop();
            }
        }
        finally { Aria2.UseForTest(0); Paths.DataDir = was; }
    }
}
