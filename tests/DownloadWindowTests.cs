using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// The New download window: it starts at once, one press picks the folder, a slim bar, then Show and Open.
// The downloads are made up: nothing goes online and nothing reaches the real Recycle Bin.
static partial class Test
{
    static readonly List<DlRequest> asked = new List<DlRequest>();
    // stands in for the engine: the download is on the list, going, and never finishes until a test says so
    static DlResult FakeAdd(Settings st, DlRequest r)
    {
        lock (asked) asked.Add(r);
        var it = new DlItem { Id = Guid.NewGuid().ToString("N").Substring(0, 12), Url = r.Url, Name = r.Name.Length > 0 ? r.Name : QuickDl.StartName(r), Kind = "file", State = r.Paused ? "paused" : "active", Size = 1000, Have = 400, Added = DateTime.UtcNow, Hold = r.Ask, To = r.To ?? "", Asker = r.Ask ? Downloads.Here : "", UnzipPick = r.UnzipPick ?? "" };
        // settings with no folder of their own mean the real Downloads: a test never writes there
        string downloads = string.IsNullOrWhiteSpace(st.DlFolder) ? Path.Combine(root, "Downloads") : st.DownloadDir;
        it.Dir = r.Ask ? Path.Combine(Incoming.Root(downloads), it.Id) : r.Dir.Length > 0 ? r.Dir : downloads;
        if (r.Ask) Incoming.Ready(it.Dir); else Directory.CreateDirectory(it.Dir);
        it.Path = Path.Combine(it.Dir, it.Name);
        DlStore.Update(l => { l.Add(it); return true; });
        return new DlResult { Item = it };
    }
    static void FinishFake(string name)
    {
        DlStore.Update(l => { var it = l.First(x => x.Name == name); File.WriteAllText(it.Path, "made up " + name); it.Size = it.Have = new FileInfo(it.Path).Length; it.State = "place"; return true; });
    }
    static bool Until(Func<bool> done, int ms = 6000) { for (int i = 0; i < ms / 20 && !done(); i++) Pump(20); return done(); }

    static void DownloadWindowTests()
    {
        string r = Path.Combine(root, "newdl"), dl = Path.Combine(r, "Got"), a = Path.Combine(r, "Wallpapers"), oldData = Paths.DataDir;
        Directory.CreateDirectory(dl); Directory.CreateDirectory(a);
        Paths.DataDir = Path.Combine(r, "data"); Directory.CreateDirectory(Paths.DataDir);
        var bin = new List<string>(); string opened = "";
        Downloads.BinHook = p => { bin.Add(Path.GetFileName(p)); if (File.Exists(p)) File.Delete(p); };
        QuickWindow.LaunchHook = (p, open) => opened = (open ? "open " : "show ") + Path.GetFileName(p);
        QuickWindow W(Settings s, float sc, params string[] urls)
        {
            var w = new QuickWindow(s, new DlRequest { Url = urls[0], Source = "Edge" }, sc) { BusyForTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0) };
            w.Show(); w.Location = new Point(-20000, 0);
            foreach (var u in urls.Skip(1)) w.Enqueue(new DlRequest { Url = u, Source = "Edge" });
            return w;
        }
        DlItem Row(string name) => DlStore.Load().FirstOrDefault(x => x.Name == name);
        try
        {
            var st = new Settings { DlFolder = dl, WatchDownloads = false, FilesRoot = Path.Combine(r, "Files") };
            st.Save();
            Check(Incoming.Holds(Path.Combine(Incoming.Root(dl), "x", "a.zip")) && !Incoming.Holds(Path.Combine(dl, "a.zip")), "new download: the waiting folder is known, the Downloads folder isn't it");

            // starts by itself, a pick shrinks it, the end offers Show and Open
            var w = W(st, 1f, "https://files.example.com/view.jpg");
            Check(Until(() => Row("view.jpg") != null) && Row("view.jpg").Hold && w.StepForTest == "Pick", "new download: it starts before a folder is picked, and waits for one");
            Check((new DirectoryInfo(Incoming.Root(dl)).Attributes & FileAttributes.Hidden) != 0, "new download: the waiting folder is hidden");
            Check(w.ButtonsForTest.SequenceEqual(new[] { "*Auto: Got", "Other" }), "new download: Auto is the bright one, Other beside it", string.Join(", ", w.ButtonsForTest));
            File.WriteAllText(Path.Combine(a, "view.jpg"), "already here");
            w.PressForTest("to:" + a);
            Check(w.StepForTest == "Bar" && Until(() => Row("view.jpg").To == a), "new download: a pick shrinks it, and the pick is kept with the download");
            FinishFake("view.jpg");
            Check(Until(() => w.StepForTest == "Done") && File.Exists(Path.Combine(a, "view (2).jpg")) && File.ReadAllText(Path.Combine(a, "view.jpg")) == "already here", "new download: finished, it's in the folder and the file with the same name is left alone");
            Check(!Directory.Exists(Incoming.Root(dl)), "new download: nothing is left in the waiting folder");
            Check(w.ButtonsForTest.SequenceEqual(new[] { "*Open", "Show" }), "new download: the end offers Open and Show", string.Join(", ", w.ButtonsForTest));
            w.PressForTest("Open"); Check(opened == "open view (2).jpg", "new download: Open opens the file where it ended up", opened);
            w.Dispose();

            // a program gets no Open
            w = W(st, 1f, "https://files.example.com/setup.exe"); Until(() => Row("setup.exe") != null); w.PressForTest("Auto"); FinishFake("setup.exe");
            Check(Until(() => w.StepForTest == "Done") && w.ButtonsForTest.SequenceEqual(new[] { "*Show" }), "new download: a program only gets Show", string.Join(", ", w.ButtonsForTest));
            w.Dispose();

            // a long site name never pushes the state and the size off the line
            w = W(st, 1f, "https://a-very-long-subdomain-indeed.files-of-somebody.example.com/long.zip"); Until(() => Row("long.zip") != null); FinishFake("long.zip");
            Check(Until(() => w.SubForTest.Contains("Finished")) && w.SubFitsForTest && w.SubForTest.EndsWith(" B"), "new download: a long site still leaves the state and the size whole", w.SubForTest);
            w.PressForTest("x"); Until(() => Row("long.zip") == null);
            w.Dispose();

            // no pick: Auto, but not while the pointer is over it
            w = W(st, 1f, "https://files.example.com/none.zip"); Until(() => Row("none.zip") != null); FinishFake("none.zip");
            Check(Until(() => w.SubForTest.Contains("Finished")), "new download: finished before a pick, it says so", w.SubForTest);
            Pump(1500); Check(w.StepForTest == "Pick" && File.Exists(Row("none.zip").Path), "new download: the wait stands still while it's in use");
            w.BusyForTest = false;
            Check(Until(() => File.Exists(Path.Combine(dl, "none.zip")), 14000), "new download: with no pick it goes with Auto after a while");
            w.Dispose();

            // something on the PC marks emptied folders read-only; they still go
            string stuck = Path.Combine(Incoming.Root(dl), "stuck");
            Incoming.Ready(stuck);
            foreach (var d in new[] { stuck, Incoming.Root(dl) }) new DirectoryInfo(d).Attributes |= FileAttributes.ReadOnly;
            Incoming.Drop(stuck, f => { });
            Check(!Directory.Exists(Incoming.Root(dl)), "new download: a waiting folder marked read-only is still cleared away");

            // X: cancelled while it runs, to the Recycle Bin when it was finished
            w = W(st, 1f, "https://files.example.com/x.zip"); Until(() => Row("x.zip") != null); FinishFake("x.zip"); Until(() => w.SubForTest.Contains("Finished")); w.PressForTest("x");
            Check(Until(() => Row("x.zip") == null) && bin.Contains("x.zip") && !Directory.Exists(Incoming.Root(dl)), "new download: X on a finished one sends it to the Recycle Bin", string.Join(", ", bin));
            w.Dispose();

            // the window goes, or Refill does: it finishes as Auto
            w = W(st, 1f, "https://files.example.com/gone.zip"); Until(() => Row("gone.zip") != null); w.Close(); w.Dispose();
            Check(Until(() => Row("gone.zip").To == Downloads.Auto), "new download: closed without a pick, it goes with Auto");
            FinishFake("gone.zip"); Downloads.PlaceDue(st, DlStore.Load());
            Check(File.Exists(Path.Combine(dl, "gone.zip")), "new download: and the hidden part of Refill puts it away");
            w = W(st, 1f, "https://files.example.com/crash.zip"); Until(() => Row("crash.zip") != null); FinishFake("crash.zip");
            Downloads.PlaceDue(st, DlStore.Load());
            Check(!File.Exists(Path.Combine(dl, "crash.zip")), "new download: while the window asks, nothing else takes the file");
            DlStore.Update(l => { l.First(x => x.Name == "crash.zip").Asker = "999999|1"; return true; }); Downloads.PlaceDue(st, DlStore.Load());
            Check(File.Exists(Path.Combine(dl, "crash.zip")), "new download: after a crash with the window open, the file is put away");
            w.Dispose();

            // another drive, and a folder that can't be used
            Mover.ForceCopy = true;
            w = W(st, 1f, "https://files.example.com/far.zip"); Until(() => Row("far.zip") != null); w.PressForTest("to:" + a); FinishFake("far.zip");
            Check(Until(() => File.Exists(Path.Combine(a, "far.zip"))) && Until(() => !Directory.Exists(Incoming.Root(dl))), "new download: a folder on another drive gets the file");
            Mover.ForceCopy = false; w.Dispose();
            string bad = Path.Combine(r, "a-file"); File.WriteAllText(bad, "not a folder");
            w = W(st, 1f, "https://files.example.com/bad.zip"); Until(() => Row("bad.zip") != null); w.PressForTest("to:" + bad); FinishFake("bad.zip");
            Check(Until(() => File.Exists(Path.Combine(dl, "bad.zip"))), "new download: a folder that can't be used: the file is kept in Downloads");
            w.Dispose(); st.DlRecent = "";

            // several, a new name and a priority
            w = W(st, 1f, "https://files.example.com/one.zip", "https://files.example.com/two.zip", "https://files.example.com/three.zip", "https://files.example.com/two.zip");
            Check(Until(() => Row("one.zip") != null && Row("two.zip") != null && Row("three.zip") != null) && w.Waiting == 2, "new download: three at once all start, one window, the same one sent twice counts once", w.Waiting.ToString());
            w.PressForTest("name:first"); w.PressForTest("high");
            Check(Until(() => Row("first.zip")?.Priority == Downloads.High), "new download: Rename keeps the type, Priority reaches the download");
            w.PressForTest("to:" + a);
            Check(w.NameForTest == "two.zip" && w.Waiting == 1, "new download: the next one shows after a pick", w.NameForTest);
            w.PressForTest("All here"); w.PressForTest("Auto");
            Check(w.StepForTest == "Bar" && Until(() => Row("two.zip").To == Downloads.Auto && Row("three.zip").To == Downloads.Auto && Row("first.zip").To == a), "new download: All here sends the rest together");
            w.PressForTest("x"); Check(Until(() => DlStore.Load().All(x => x.State == "done")), "new download: X on the bar cancels all of them");
            w.Dispose();

            // these ask first
            asked.Clear();
            w = W(st, 1f, "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Some+disc"); Pump(400);
            Check(!w.BegunForTest && asked.Count == 0 && !w.BeatingForTest, "new download: a torrent waits for the press, with nothing running");
            w.Dispose();
            w = W(st, 1f, "https://files.example.com/again.zip"); w.Dispose();
            File.WriteAllText(Path.Combine(dl, "again.zip"), "here"); asked.Clear();
            w = new QuickWindow(st, new DlRequest { Url = "https://other.example.com/again.zip", Name = "again.zip", SizeHint = 4 }, 1f) { BusyForTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0) }; w.Show(); Pump(500);
            Check(!w.BegunForTest && w.SubForTest.Contains("Download again?") && w.SubFitsForTest, "new download: a file he already has asks first, the question whole", w.SubForTest);
            w.Dispose();

            // the pin, the corner and the remembered folder
            var ps = Settings.Load(); ps.DlFolder = dl; ps.DlQuickFolder = a;
            w = W(ps, 1f, "https://files.example.com/pin.zip");
            Check(w.ButtonsForTest[0].StartsWith("Auto: ") && w.ButtonsForTest[1] == "*Wallpapers", "new download: a remembered folder is the bright one", string.Join(", ", w.ButtonsForTest));
            if (!w.PinnedForTest) w.PressForTest("pin");
            Check(w.PinnedForTest && w.TopMost && Settings.Load().DlQuickPin, "new download: keep window open is kept, and it is on top");
            w.PressForTest("Auto");
            Check(w.StepForTest == "Paste" && w.Visible, "new download: pinned, it stays for the next link");
            Check(w.Enqueue(new DlRequest { Url = "https://files.example.com/next.mp4" }) && w.StepForTest == "Pick" && w.NameForTest == "next.mp4", "new download: and the next one shows straight away", w.NameForTest);
            w.PressForTest("pin"); w.Dispose();
            var home = Screen.PrimaryScreen.WorkingArea;
            using (var q = new QuickWindow(ps, new DlRequest { Url = "https://files.example.com/c.zip" }, 1f))
            {
                var spot = q.PlaceForTest(0);
                Check(spot.X > home.Left + home.Width / 2 && spot.Y > home.Top + home.Height / 2, "new download: opens in the bottom right corner by default", spot.ToString());
                var sq = Settings.Load(); sq.DlQuickCorner = "top-left"; sq.Save(); spot = q.PlaceForTest(0);
                Check(spot.X < home.Left + home.Width / 2 && spot.Y < home.Top + home.Height / 2, "new download: opens in the corner picked in Settings", spot.ToString());
            }

            // nothing on top of anything else, at 100% and 150%
            foreach (float sc in new[] { 1f, 1.5f })
            {
                w = W(new Settings { DlFolder = dl, WatchDownloads = false, FilesRoot = st.FilesRoot, DlRecent = a + "|" + r }, sc, "https://files.example.com/p" + sc + ".jpg", "https://files.example.com/q" + sc + ".zip");
                var b = w.Controls.OfType<FlatBtn>().Select(x => Rectangle.Inflate(x.Bounds, -x.Inset, -x.GlowRoom)).ToList();
                Check(b.Count >= 4 && !b.Any(x => b.Any(y => x != y && x.IntersectsWith(y))) && b.All(x => w.ClientRectangle.Contains(x)), "new download: the buttons don't overlap and stay inside at " + (int)(sc * 100) + "%", string.Join(" ", b));
                Check(!w.Controls.OfType<FlatBtn>().Any(x => x.CutForTest && x.Text != Path.GetFileName(r) && x.Text != Path.GetFileName(a)), "new download: their own words fit at " + (int)(sc * 100) + "%");
                w.Dispose();
            }

            var saved = DlItem.Unpack(new DlItem { Id = "h", Hold = true, To = a, As = "n.zip", Asker = "1|2" }.Pack());
            Check(saved != null && saved.Hold && saved.To == a && saved.As == "n.zip" && saved.Asker == "1|2", "new download: the pick and the name survive a restart");
        }
        finally { Mover.ForceCopy = false; Downloads.BinHook = null; QuickWindow.LaunchHook = null; Paths.DataDir = oldData; }
    }
}
