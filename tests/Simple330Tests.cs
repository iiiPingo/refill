using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// The simple fixes of 3.3.0
static partial class Test
{
    static void SimpleFixTests()
    {
        SimpleViewTests();
        SimpleBinTests();
        SimpleOsuQueueTests();
    }

    static void SimpleOsuQueueTests()
    {
        string dir = Path.Combine(root, "osuclear"); Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        string kept = Path.Combine(dir, "made up.osz"); File.WriteAllText(kept, "x");
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false, DlFolder = dir };
        DlItem Row(string id, string kind, string state) => new DlItem { Id = id, Kind = kind, State = state, Name = id, Path = kept, Added = DateTime.UtcNow };
        void Fill() => DlStore.Update(l =>
        {
            l.Clear();
            for (int i = 0; i < 40; i++) l.Add(Row("d" + i, "osu", "done"));
            l.Add(Row("w", "osu", "waiting")); l.Add(Row("a", "osu", "active")); l.Add(Row("f", "osu", "error")); l.Add(Row("n", "file", "done"));
            return true;
        });
        string Left() => string.Join(",", DlStore.Load().Select(x => x.Id).OrderBy(x => x, StringComparer.Ordinal));
        Fill();
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), Text = "TEST" };
        try
        {
            w.Show(); w.ClientSize = new Size(1100, 720); w.ShowPageForTest(11); w.OsuTabForTest(MainWindow.OsuDownloadsTab); Pump(100);
            Check(w.OsuClearForTest.Visible, "osu queue: Clear finished shows when something is done");
            var waiting = w.OsuQueueRowsForTest.First(r => r.Key == "w"); var done = w.OsuQueueRowsForTest.First(r => r.Key.StartsWith("d"));
            using (var m = w.OsuQueueMenuForTest(waiting)) Check(!m.Items.OfType<ToolStripMenuItem>().Single().Enabled, "osu queue: a waiting row can't be removed from the menu");
            w.OsuQueueForTest.PickedKeys = new List<string> { "w", done.Key }; int before = DlStore.Load().Count;
            w.OsuDeleteKeyForTest();
            Check(DlStore.Load().Count == before - 1 && !DlStore.Load().Any(x => x.Id == done.Key) && DlStore.Load().Any(x => x.Id == "w") && File.Exists(kept), "osu queue: Delete takes off the finished one only, the file stays");
            w.OsuClearFinishedForTest();
            Check(Left() == "a,f,n,w" && !w.OsuClearForTest.Visible && File.Exists(kept), "osu queue: Clear finished leaves waiting, running, failed and other downloads", Left());
        }
        finally { w.Close(); w.Dispose(); DlStore.Update(l => { l.Clear(); return true; }); }
    }

    static void SimpleBinTests()
    {
        string dir = Path.Combine(root, "bin"), bin = Path.Combine(dir, "$Recycle.Bin", "S-1-5-21-1"), book = Path.Combine(dir, "landed.jsonl");
        Directory.CreateDirectory(bin);
        string file = Path.Combine(dir, "made up.zip"), binned = Path.Combine(bin, "$RLI1GJD.zip"); File.WriteAllText(file, "x");
        DlHistory.Note(file, DateTime.UtcNow, book);
        var f = DlHistory.Load(book).Single();
        File.Move(file, binned);
        bool changed = DlHistory.Follow(f, (p, s) => binned);
        Check(changed && f.Gone && DlHistory.Status(f) == "Deleted" && Path.GetFileName(f.Path) == "made up.zip", "recycle bin: a file thrown away says Deleted and keeps its name", f.Gone + " " + f.Path);
        f.Path = binned; f.Gone = false;
        Check(DlHistory.Follow(f, null) && f.Gone && f.Path == file, "recycle bin: a row saved with the bin's path heals", f.Path);
        File.Move(binned, file);
        Check(DlHistory.Follow(f, null) && !f.Gone && f.Path == file, "recycle bin: restored, it is there again", f.Gone + " " + f.Path);
    }

    static void SimpleViewTests()
    {
        string once = ListViews.Tidy("gallery images:details|downloads:tiles|gallery link bbbb2222:list");
        Check(once == "downloads:tiles|gallery:list" && ListViews.Tidy(once) == once, "one gallery view: the pill changed last is kept, once", once);
        Check(ListViews.Tidy("gallery:tiles|gallery images:list") == "gallery:tiles", "one gallery view: the new one already there wins");
    }
}
