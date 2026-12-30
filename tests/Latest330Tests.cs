using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

static partial class Test
{
    static void Latest330()
    {
        string was = Paths.DataDir;
        try { LatestListTests(); LatestPlaceTests(); LatestKeyTests(); LatestStripTests(); }
        finally { Paths.DataDir = was; Screens.ListForTest = null; }
    }

    static void LatestListTests()
    {
        string dir = Path.Combine(root, "latest-list"); Directory.CreateDirectory(dir);
        string a = Put(dir, "a.txt", "a"), b = Put(dir, "b.txt", "b"), c = Put(dir, "c.txt", "c");
        var t = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        DlItem Done(string path, int min) => new DlItem { State = "done", Path = path, Finished = t.AddMinutes(min) };
        MoveRecord Moved(string from, string to, int min, MoveState state = MoveState.Done) => new MoveRecord { From = from, To = to, When = t.AddMinutes(min), State = state, Op = "" };
        var downloads = new[] { Done(a, 1), Done(b, 3), Done(Path.Combine(dir, "gone.txt"), 9), new DlItem { State = "active", Path = c, Finished = t.AddMinutes(20) } };
        var moves = new List<MoveRecord> { Moved(Path.Combine(dir, "x"), c, 2), Moved(Path.Combine(dir, "y"), a, 5), Moved(Path.Combine(dir, "z"), b, 8, MoveState.Undone) };
        var list = LatestFiles.List(downloads, moves);
        Check(string.Join(",", list.Select(f => Path.GetFileName(f.Path))) == "a.txt,b.txt,c.txt", "latest: newest first, one file once, gone and unfinished left out", string.Join(",", list.Select(f => f.Path)));
        // a file Refill moved again: only where it is now
        string d = Put(dir, "d.txt", "d");
        var twice = new List<MoveRecord> { Moved(Path.Combine(dir, "w"), a, 1), Moved(a, d, 2) };
        Check(LatestFiles.List(null, twice).Select(f => f.Path).SequenceEqual(new[] { d }), "latest: a file moved on shows once, where it is now");
        Check(LatestFiles.List(new DlItem[0], new List<MoveRecord>()).Count == 0, "latest: nothing yet is an empty list");
        Check(LatestFiles.List(downloads, moves, 2).Count == 2, "latest: no more than asked");
    }

    static void LatestPlaceTests()
    {
        var one = new Rectangle(0, 0, 1920, 1040); var two = new Rectangle(1920, -200, 2560, 1400);
        foreach (var area in new[] { one, two })
            foreach (int scale in new[] { 100, 150 })
            {
                var size = new Size(900 * scale / 100, 122 * scale / 100); var wrong = new List<string>();
                foreach (var m in new[] { new Point(area.Left, area.Top), new Point(area.Right - 1, area.Top), new Point(area.Left, area.Bottom - 1), new Point(area.Right - 1, area.Bottom - 1), new Point(area.Left + area.Width / 2, area.Top + area.Height / 2) })
                {
                    var r = new Rectangle(LatestFiles.Spot(m, size, area, 10), size);
                    if (!area.Contains(r) || r.Contains(m) && m.X > area.Left + 20 && m.X < area.Right - 20) wrong.Add(m + " -> " + r);
                }
                Check(wrong.Count == 0, "latest: wholly on the screen at every corner, " + area.Width + " wide, " + scale + "%", string.Join("; ", wrong));
            }
    }

    static void LatestKeyTests()
    {
        Paths.DataDir = Path.Combine(root, "latest-key"); Directory.CreateDirectory(Paths.DataDir);
        var cfg = new FindSettings();
        Check(!cfg.Latest, "latest key: off until turned on");
        cfg.Latest = true; cfg.LatestKey = "Ctrl+Alt+L"; cfg.Save();
        var back = FindSettings.Load();
        Check(back.Latest && back.LatestKey == "Ctrl+Alt+L" && back.Hotkey && back.Key == "Alt+Space", "latest key: saved and read, the search key untouched");
        Check(HotKey.LatestChoices.All(k => !HotKey.Choices.Contains(k) && HotKey.Parse(k, out _, out _)), "latest key: every choice is understood and is never a search key");
        var said = new List<PopupItem>();
        using (var host = new FindHost(new History(Path.Combine(Paths.DataDir, "h.log")), said.Add))
        {
            var held = new List<int>();
            host.Take = (h, id, mods, vk) => { if (id == 2) return false; held.Add(id); return true; };
            host.Give = (h, id) => held.Remove(id);
            host.RegisterForTest(back); host.RegisterForTest(back);
            Check(held.SequenceEqual(new[] { 1 }) && said.Count == 1 && said[0].Title == "Ctrl+Alt+L is used by another app" && HotKey.Taken("Ctrl+Alt+L", HotKey.LatestStateFile) && !HotKey.Taken("Alt+Space"),
                "latest key: a taken key is said once, and search keeps its own", said.Count + " " + (said.Count > 0 ? said[0].Title : ""));
            back.Latest = false; host.RegisterForTest(back);
            Check(!HotKey.Taken("Ctrl+Alt+L", HotKey.LatestStateFile), "latest key: off, the complaint goes");
            host.FullScreen = () => true; host.ToggleLatest();
            Check(host.LatestForTest == null, "latest: nothing over a full screen game");
        }
    }

    static void LatestStripTests()
    {
        Paths.DataDir = Path.Combine(root, "latest-strip"); Directory.CreateDirectory(Paths.DataDir);
        var files = Enumerable.Range(1, 11).Select(i => new LatestFile { Path = Put(Paths.DataDir, "file " + i + ".txt", "x") }).ToList();
        var screens = new List<Screens.Info> { new Screens.Info { Name = "1", Primary = true, Bounds = new Rectangle(0, 0, 1920, 1080), Work = new Rectangle(0, 0, 1920, 1040) } };
        var hist = new History(Path.Combine(Paths.DataDir, "h.log"));
        using (var w = LatestStrip.At_(hist, files, screens, new Point(900, 500)))
        {
            Check(w.Shown == LatestStrip.Across && w.Files.Count == 11, "latest strip: six across, the rest behind the arrows", w.Shown + " " + w.ClientSize);
            foreach (var (room, scale) in new[] { (1920, 1f), (1366, 1f), (1366, 1.5f), (1280, 1.5f), (800, 1.5f) })   // a small screen shows fewer, never smaller
                using (var small = new LatestStrip(hist, files, scale, room))
                    Check(small.ClientSize.Width <= room && small.Shown >= 3 && small.Shown <= 6 && (small.Shown == 6 || scale > 1) && small.TileAt(0).Width >= (int)(122 * scale), "latest strip: fits " + room + " at " + scale + " with whole pictures", small.Shown + " " + small.ClientSize);
            string opened = null; w.OpenFile = p => opened = p;
            for (int i = 0; i < 20; i++) w.Key(System.Windows.Forms.Keys.Right);
            Check(w.At == 10 && w.First == 5, "latest strip: the arrows reach the oldest and stop", w.At + " " + w.First);
            w.Key(System.Windows.Forms.Keys.Home); w.Key(System.Windows.Forms.Keys.Right);
            Check(w.At == 1 && w.First == 0, "latest strip: and back");
            var menu = w.BuildMenu();
            Check(menu.Items.Cast<ToolStripItem>().Select(i => i.Text).Contains("Copy") && menu.Items.Cast<ToolStripItem>().Select(i => i.Text).Contains("Show in folder"), "latest strip: right click has Copy and Show in folder");
            menu.Dispose();
            w.Key(System.Windows.Forms.Keys.Enter);
            Check(opened == files[1].Path, "latest strip: Enter opens the one picked", opened);
        }
        using (var w = LatestStrip.At_(hist, new List<LatestFile>(), screens, new Point(5, 5)))
            Check(w.ClientSize.Width < 320 && !w.Key(System.Windows.Forms.Keys.A), "latest strip: with no files it is small and still opens", w.ClientSize.ToString());
        using (var w = LatestStrip.At_(hist, files, new List<Screens.Info> { new Screens.Info { Name = "small", Primary = true, Dpi = 144, Bounds = new Rectangle(0, 0, 1280, 720), Work = new Rectangle(0, 0, 1280, 680) } }, new Point(600, 600)))
            Check(w.Width <= 1280 && w.Shown >= 1 && w.Shown < LatestStrip.Across, "latest strip: a narrow screen at 150% shows fewer, never past its edge", w.Width + " " + w.Shown);
    }
}
