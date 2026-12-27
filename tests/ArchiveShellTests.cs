using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Refill;

// 3.2.0: the archive icon and what Windows is told. A pretend registry: nothing real is read or written.
static partial class Test
{
    static void ArchiveShellTests()
    {
        string ico = ArchiveIcon.WriteIco(Path.Combine(root, "shell", "a.ico"));
        foreach (int n in new[] { 16, 32, 48 }) using (var i = new Icon(ico, n, n)) using (var b = i.ToBitmap()) Check(b.Width == n && b.GetPixel(n / 2, n / 4).A > 200 && b.GetPixel(0, 0).A < 40, "archive icon: " + n + " px reads back", b.Width + "");

        var was = DefaultApp.FakeForTest;
        try
        {
            DefaultApp.FakeForTest = new Dictionary<string, string> { [@"Software\Classes\.zip|"] = "CompressedFolder" };
            const string exe = @"C:\Apps\Refill.exe";
            ArchiveShell.Make(exe, out _);
            DefaultApp.Make(exe, out _);
            Check(ArchiveShell.Opens(DefaultApp.Read) == 3 && DefaultApp.Now(exe).torrent, "archive default: both sets on");
            DefaultApp.Undo();
            Check(ArchiveShell.Opens(DefaultApp.Read) == 3 && DefaultApp.Read(DefaultApp.RegApps, "Refill") != null && !DefaultApp.Now(exe).registered, "archive default: undoing torrents leaves archives");
            DefaultApp.Make(exe, out _); ArchiveShell.Undo();
            Check(DefaultApp.Now(exe).torrent && DefaultApp.Now(exe).registered && DefaultApp.Read(@"Software\Classes\.zip", "") == "CompressedFolder", "archive default: undoing archives puts zip back and leaves torrents");
            DefaultApp.Undo();
            Check(!DefaultApp.FakeForTest.Keys.Any(k => k.Contains("Refill")), "archive default: with both undone nothing of Refill's is left", string.Join("; ", DefaultApp.FakeForTest.Keys.Where(k => k.Contains("Refill"))));

            DefaultApp.Apply(ArchiveShell.MenuPlan(true, exe));
            Check(ArchiveShell.MenuOn(DefaultApp.Read), "right-click menu: on");
            DefaultApp.Apply(ArchiveShell.RepointPlan(@"D:\Refill.exe", DefaultApp.Read));
            Check(DefaultApp.Read(@"Software\Classes\*\shell\RefillCompress\command", "").Contains(@"D:\Refill.exe"), "right-click menu: follows a moved exe");
            DefaultApp.Apply(ArchiveShell.MenuPlan(false, exe));
            Check(!DefaultApp.FakeForTest.Keys.Any(k => k.Contains("RefillCompress") || k.Contains("RefillArchive")), "right-click menu: off removes it all");
        }
        finally { DefaultApp.FakeForTest = was; }

        string one = Path.Combine(root, "shell", "one.txt"), two = Path.Combine(root, "shell", "two.txt"); File.WriteAllText(one, "1"); File.WriteAllText(two, "2");
        ArchiveCommands.Take(); ArchiveCommands.Put(one); ArchiveCommands.Put(two); ArchiveCommands.Put(one);
        Check(ArchiveCommands.Take().Count == 2 && ArchiveCommands.Take().Count == 0, "compress from Explorer: several files become one list");
        Check(ArchiveCommands.Wants(new[] { "--extract", "a.zip" }) && !ArchiveCommands.Wants(new[] { "a.zip" }) && !ArchiveCommands.Wants(new[] { "--watch" }), "command line: only the archive verbs");
    }
}

// 3.2.0: nothing sits on anything else in the new windows and the new page, at 100% and 150%
static partial class Test
{
    static void ArchiveLayoutTests()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        var wrong = new List<string>();
        void Look(string what, System.Windows.Forms.Control host)
        {
            var list = host.Controls.Cast<System.Windows.Forms.Control>().Where(c => c.Visible && c.Width > 1 && c.Height > 1).ToList();
            foreach (var c in list) if (c.Right > host.ClientSize.Width + 1) wrong.Add(what + ": " + c.GetType().Name + " " + c.Text + " past the edge");
            for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                    if (list[i].Bounds.IntersectsWith(list[j].Bounds)) wrong.Add(what + ": " + list[i].Text + " " + list[i].Bounds + " on " + list[j].Text + " " + list[j].Bounds);
        }
        foreach (float k in new[] { 1f, 1.5f })
        {
            using (var c = new CompressDialog(new[] { Path.Combine(root, "a.txt") }, k)) { c.Show(); c.SetForTest("secret", 1, true); Pump(100); Look("compress " + k, c); }
            using (var p = new ArchivePasswordDialog("a.zip", true, k)) { p.Show(); Pump(100); Look("password " + k, p); }
            using (var w = new ArchiveWindow(new ArchiveWindow.Job[0], k)) { w.Show(); Pump(100); Look("progress " + k, w); }
        }
        var st = new Settings { FilesRoot = Path.Combine(root, "Files"), WatchDownloads = false };
        var main = new MainWindow(st, new History(Path.Combine(root, "lay.log")), new Snapshot(Path.Combine(root, "lay.txt"))) { forTest = true, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(0, 0) };
        try
        {
            main.Show();
            foreach (var size in new[] { new Size(1100, 720), new Size(900, 600) })
            {
                main.ClientSize = size; main.ShowPageForTest(12); Pump(300);
                var page = (System.Windows.Forms.ScrollableControl)main.PageForTest(12);
                Look("everyday " + size.Width, page);
                page.AutoScrollPosition = new Point(0, 2000); Pump(200);
                Look("everyday scrolled " + size.Width, page);
            }
        }
        finally { main.Close(); main.Dispose(); }
        Check(wrong.Count == 0, "layout: nothing overlaps or leaves the edge", string.Join("; ", wrong.Distinct().Take(6)));
    }
}
