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
        SimpleSortTests();
        SimpleBarTests();
        SimpleStripTests();
        SimpleGalleryTests();
        SimpleArchiveTests();
        SimpleRestTests();
        SimplePopupTests();
        var run = new SetupRun { C = new SetupChoices(Path.Combine(root, "setup-skip")) };
        run.C.Latest = false; run.C.Picker = null; run.Enter(); run.C.Latest = true; run.C.Picker = true; run.Undo();
        Check(run.C.Latest == false && run.C.Picker == null, "setup: Skip puts back the latest files and file bar switches", run.C.Latest + " " + run.C.Picker);
    }

    static void SimpleGalleryTests()
    {
        string dir = Path.Combine(root, "simple-gallery"), outside = Path.Combine(dir, "out"), course = Path.Combine(dir, "course");
        Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir); Directory.CreateDirectory(outside); Directory.CreateDirectory(course);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), DlFolder = Path.Combine(dir, "Downloads"), WatchDownloads = false };
        Directory.CreateDirectory(st.DownloadDir);
        st.Linked.Add(new LinkedFolder { Id = "cccc3333", Name = "Share", Path = outside });
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
        try
        {
            w.Show(); w.ClientSize = new Size(1300, 760); w.ShowPageForTest(3); Pump(100);
            string off = Enumerable.Range(0, 20).Select(i => (char)('Z' - i) + ":\\").First(d => !Directory.Exists(d) && !DriveInfo.GetDrives().Any(x => x.Name == d));   // a drive that isn't plugged in: its cards stay, greyed
            string one = off + "one.txt", two = off + "two.txt", pdf = Put(outside, "a.pdf", "x");
            Stars.Set(new[] { one, two }, true); w.RefreshGalleryForTest(); Pump(100); w.GalleryFilterForTest("starred"); Pump(100);
            w.GalleryForTest.PickAll();
            var card = w.GalleryForTest.Shown.First(i => i.Path == one);
            using (var m = w.GalleryMenuForTest(card))
            {
                var items = m == null ? new List<ToolStripMenuItem>() : m.Items.OfType<ToolStripMenuItem>().ToList();
                Check(items.Count == 1 && items[0].Text == "Unstar", "gallery: a missing starred card has Unstar, also with two picked", string.Join(",", items.Select(i => i.Text)));
                if (items.Count == 1) items[0].PerformClick();
                Check(!Stars.Is(one) && Stars.Is(two), "gallery: and it takes the star off");
            }
            var wrong = new List<string>();
            foreach (var pill in new[] { "starred", "downloads", "link:cccc3333" })
            {
                w.GalleryFilterForTest(pill);
                foreach (var (name, want) in new[] { ("x.hta", "folder"), ("x.cpl", "folder"), ("a.pdf", "open") })
                {
                    w.GalleryRouteForTest = null; w.GalleryOpenForTest(Path.Combine(outside, name));
                    if (w.GalleryRouteForTest != want) wrong.Add(pill + " " + name + " " + w.GalleryRouteForTest);
                }
            }
            Check(wrong.Count == 0, "gallery: a click never starts a program, a pdf still opens", string.Join(", ", wrong));
            string shown = null, opened = null;
            var screens = new List<Screens.Info> { new Screens.Info { Name = "1", Primary = true, Bounds = new Rectangle(0, 0, 1920, 1080), Work = new Rectangle(0, 0, 1920, 1040) } };
            using (var strip = LatestStrip.At_(new History(Path.Combine(dir, "h2.log")), new List<LatestFile> { new LatestFile { Path = Put(outside, "run.hta", "x") } }, screens, new Point(900, 500)))
            {
                strip.ShowFile = p => shown = p; strip.OpenFile = p => opened = p; strip.Key(System.Windows.Forms.Keys.Enter);
                Check(shown != null && opened == null, "latest strip: a program shows in its folder", shown + " / " + opened);
            }

            Stars.Set(new[] { course }, true); w.RefreshGalleryForTest(); Pump(100);
            var row = w.StarRows().First(r => r.Path == course);
            var effect = w.StarDragForTest(new DataObject(DataFormats.FileDrop, new[] { pdf }), w.PointToScreen(new Point(row.R.X + row.R.Width / 2, row.R.Y + row.R.Height / 2)), false, false, DragDropEffects.Copy);
            Check(effect == DragDropEffects.Copy, "stars drop: a drag that only copies is taken", effect.ToString());
        }
        finally { w.Close(); w.Dispose(); }
    }

    static void SimpleArchiveTests()
    {
        ShrinkTry(() =>
        {
            var m = ShrinkZip("peek half out", bigs: 4, small: 0, stored: true); Unpack.FreeBytes = _ => long.MaxValue / 2; int n = 0;
            Shrink.Step = s => { if (s == "noted" && ++n == 2) throw new IOException("stop here"); };
            Shrink.Run(m.Zip, null, null); Shrink.Step = null;
            var list = Unpack.Peek(m.Zip, out string error);
            Check(list.Count == 0 && error != null && error == Shrink.HalfOut(m.Zip), "what's inside: a half unpacked ZIP says so", error ?? list.Count + " listed");
        });

        string dir = Path.Combine(root, "simple-disk"), was = Paths.DataDir; Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        var ops = new FileOps(new Engine(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt")))) { FreeBytes = _ => 10 };
        var copied = ops.Copy(new[] { Put(Path.Combine(dir, "from"), "a.txt", "1234567") }, Directory.CreateDirectory(Path.Combine(dir, "to")).FullName);
        string said = copied.Errors.FirstOrDefault() ?? "";
        Check(said.Contains("50") && said.Contains("kept free") && !said.Contains("needs 7 B"), "disk space: the need shown counts the room kept free", said);

        // back up and restore
        string find = Path.Combine(Paths.DataDir, "find.ini"), osu = Path.Combine(Paths.DataDir, "osu.ini"), gal = Path.Combine(Paths.DataDir, "gallery.ini"), zip = Path.Combine(dir, "b.zip"), old = Path.Combine(dir, "old.zip");
        File.WriteAllText(Paths.SettingsFile, "theme=dark"); Backup.Save(old);
        File.WriteAllText(find, "latest=1"); File.WriteAllText(osu, "osutarget=lazer\r\nosulazerapp=C:\\made up\r\nosudim=40\r\n"); File.WriteAllText(gal, "size=2");
        Check(Backup.Save(zip) == null, "back up: saved");
        File.WriteAllText(find, "latest=0"); File.Delete(osu); File.Delete(gal);
        Check(Backup.Prepare(zip) == null && Backup.ApplyPending() && File.ReadAllText(find).Contains("latest=1") && File.ReadAllText(gal).Contains("size=2"), "back up: search and Gallery settings come back");
        string got = File.Exists(osu) ? File.ReadAllText(osu) : "";
        Check(got.Contains("osutarget=lazer") && got.Contains("osudim=40") && !got.Contains("osulazerapp"), "back up: osu! settings come back without the program folder", got);
        Check(Backup.Prepare(old) == null && Backup.ApplyPending() && File.ReadAllText(find).Contains("latest=1") && File.Exists(osu) && File.Exists(gal), "back up: an older one without them leaves them alone");
        Paths.DataDir = was;
    }

    static void SimpleRestTests()
    {
        InstallSet("claude-only", (dir, d, log) =>
        {
            string oldDir = Path.Combine(dir, "Tools", "Refill"), old = Path.Combine(oldDir, "Refill.exe"); Directory.CreateDirectory(oldDir); File.WriteAllBytes(old, MadeUpRefill("3.2.0", "good"));
            d.ClaudeUses = () => new List<string> { "\"" + old + "\" --mcp" };
            var done = Installer.Install(Installer.Start(d), SetupFiles(), "3.3.0", d, x => { }); string exe = Path.Combine(d.Home, "Refill.exe");
            Check(done.Error == null && done.Old.SequenceEqual(new[] { old }) && log.Contains("claude " + exe), "installer: a copy only Claude points to is found, and Claude moves to the new one", done.Error + " " + string.Join(",", done.Old) + " " + string.Join(",", log));
        });

        string was = Paths.DataDir, local = ClaudeLink.LocalForTest, roaming = ClaudeLink.RoamingForTest;
        try
        {
            string dir = Path.Combine(root, "two-homes"); Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            ClaudeLink.LocalForTest = Path.Combine(dir, "Local"); ClaudeLink.RoamingForTest = Path.Combine(dir, "Roaming");
            Directory.CreateDirectory(Path.Combine(ClaudeLink.LocalForTest, "Packages", "Claude_made", "LocalCache", "Roaming", "Claude")); Directory.CreateDirectory(Path.Combine(ClaudeLink.RoamingForTest, "Claude"));
            var homes = ClaudeLink.HomesForTest(); string exe = Path.Combine(dir, "Refill.exe");
            if (homes.Count < 2) Check(false, "claude: two made-up homes", homes.Count.ToString());
            else
            {
                var files = homes.Where(h => h.EndsWith("Claude-3p") || h.StartsWith(ClaudeLink.RoamingForTest)).Select(h => Path.Combine(h, ClaudeLink.FileName)).ToList();
                string entry = "{\"mcpServers\":{\"refill\":{\"command\":\"" + exe.Replace("\\", "\\\\") + "\",\"args\":[\"--mcp\"]}}}";
                foreach (var f in files) { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, entry); }
                File.WriteAllText(files[0], "{ not json");
                var state = ClaudeLink.Disconnect(exe);
                Check(!File.Exists(files[1]) || !File.ReadAllText(files[1]).ToLowerInvariant().Contains("refill"), "claude: one unreadable settings file doesn't stop the others", state.ToString());
                Check(state == ClaudeLink.State.Broken, "claude: and the problem is still said", state.ToString());
            }
        }
        finally { Paths.DataDir = was; ClaudeLink.LocalForTest = local; ClaudeLink.RoamingForTest = roaming; }

        foreach (var (text, ok) in new[] { ("img/a.png", true), ("./a.png", true), ("a..b.png", true), ("../a.png", false), ("x/../../a.png", false), ("%2e%2e/a.png", false) })
            if (Markdown.SafePicture(text) != ok) Check(false, "markdown pictures: " + text);
        Check(true, "markdown pictures: beside the file yes, above it no");

        using (var site = new TinySite("127.0.0.1"))
        {
            site.Refuses.Add("/file");
            var t = SiteCookies.ForAria(site.Root + "/file", "s=1", "", "");
            Check(t.url == site.Root + "/file" && t.cookie == "" && site.Seen.Count > 0, "downloads: a refused check hands over no sign-in", t.url + " " + t.cookie);
        }

        SimpleCloseTest();
    }

    static void SimpleCloseTest()
    {
        string dir = Path.Combine(root, "close-when-done"), was = Paths.DataDir; Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        var w = new MainWindow(new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false }, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
        try
        {
            w.Show(); Pump(100);
            bool ran = false, quiet = false;
            w.WorkForTest(() => { System.Threading.Thread.Sleep(200); return null; }, _ => { ran = true; quiet = w.ClosingQuietlyForTest; }, true);
            var t = System.Diagnostics.Stopwatch.StartNew(); while (!w.IsDisposed && t.ElapsedMilliseconds < 8000) Pump(50);
            Check(ran && quiet && w.IsDisposed, "window: closed during a job that went well, it says nothing and closes", ran + " " + quiet + " " + w.IsDisposed);
        }
        finally { if (!w.IsDisposed) { w.Close(); w.Dispose(); } Paths.DataDir = was; }
    }

    static void SimplePopupTests()
    {
        string f = Path.Combine(root, "pop-four.ini");
        var fresh = new Settings();
        Check(fresh.Pop["move"].Seconds == 4 && fresh.Pop["done"].Seconds == 4 && fresh.Pop["link"].Seconds == 4 && fresh.Pop["failed"].Seconds == 0 && fresh.Pop["window"].Seconds == 0, "popups: 4 seconds by default");
        File.WriteAllText(f, "popup=move|bottom-right|5\r\npopup=done|bottom-right|8\r\npopup=link|top|10\r\n");
        var old = Settings.Load(f);
        Check(old.Pop["move"].Seconds == 4 && old.Pop["done"].Seconds == 4 && old.Pop["link"].Seconds == 10, "popups: the old usual times become 4, his own stays");
        old.Pop["done"].Seconds = 8; old.Save(f);
        Check(Settings.Load(f).Pop["done"].Seconds == 8 && Settings.Load(f).Pop["move"].Seconds == 4, "popups: only once, an 8 picked afterwards stays");
    }

    static void SimpleStripTests()
    {
        var files = new List<LatestFile> { new LatestFile { Path = Put(Path.Combine(root, "strip-menu"), "one.txt", "x") } };
        var hist = new History(Path.Combine(root, "strip-menu", "h.log"));
        var screens = new List<Screens.Info> { new Screens.Info { Name = "1", Primary = true, Bounds = new Rectangle(0, 0, 1920, 1080), Work = new Rectangle(0, 0, 1920, 1040) } };
        using (var w = LatestStrip.At_(hist, files, screens, new Point(900, 500)))
        {
            var menu = w.MenuForTest(); bool held = w.HoldingForTest;
            menu.Dispose();
            Check(held && !w.HoldingForTest, "latest strip: after its menu it can close again");
        }
        var gone = LatestStrip.At_(hist, files, screens, new Point(900, 500));
        var late = gone.MenuForTest(); gone.Dispose(); late.Dispose(); Application.DoEvents();
        Check(gone.IsDisposed, "latest strip: a menu that goes after the strip does no harm");
    }

    static void SimpleBarTests()
    {
        var screen = Screens.All().First();
        Bitmap Drawn(PickerBar bar) { var b = new Bitmap(bar.ClientSize.Width, bar.ClientSize.Height); bar.DrawToBitmap(b, new Rectangle(Point.Empty, b.Size)); return b; }
        using (var open = PickerBar.On(screen, true, "x", new List<string>(), new List<string> { root }))
        using (var shut = PickerBar.On(screen, false, "x", new List<string>(), new List<string> { root }))
        using (var a = Drawn(open))
        using (var z = Drawn(shut))
        {
            var r = shut.StarRect; var plain = z.GetPixel(r.X - 2, r.Y + r.Height / 2);
            int Other(Bitmap b) { int n = 0; for (int x = r.X; x < r.Right; x++) for (int y = r.Y; y < r.Bottom; y++) if (b.GetPixel(x, y) != plain) n++; return n; }
            Check(Other(z) == 0 && Other(a) > 50, "picker bar: no star on a bar where it can't be clicked", Other(z) + " " + Other(a));
        }
        string home = Path.Combine(root, "bad-newest"), start = Path.Combine(home, "start"); Directory.CreateDirectory(start);
        var front = IntPtr.Zero;
        using (var j = Jumper(() => front, new List<string>(), new List<string> { home }))
        {
            j.NewFiles = () => throw new IOException("made up");
            j.Set(true, null);
            using (var x = PickOpen("open", start))
            {
                front = x.H; j.Front(x.H);
                Check(Soon(() => j.BarForTest?.Visible == true) && j.BarForTest.ShownForTest.SequenceEqual(new[] { home }) , "picker bar: a bad newest file leaves the folders", j.BarForTest == null ? "no bar" : string.Join(", ", j.BarForTest.ShownForTest));
            }
        }
    }

    static void SimpleSortTests()
    {
        var b = new GroupBox("simple-sort", groups: false);
        try
        {
            // a date far ahead
            DateTime start = DateTime.UtcNow; b.St.WaitMinutes = 1; b.E.Now = () => start;
            string ahead = Put(b.Dl, "from a camera.pdf", "made up");
            File.SetCreationTimeUtc(ahead, start.AddDays(400)); File.SetLastWriteTimeUtc(ahead, start.AddDays(400));
            var first = b.See(ahead); b.E.Now = () => start.AddMinutes(2); var later = b.See(ahead);
            Check(first.Verdict == Verdict.Wait && later.Verdict == Verdict.Move, "sorting: a file dated in the future waits the quiet time, no longer", first.Why + " / " + later.Why);
            File.Delete(ahead); b.St.WaitMinutes = 0; b.E.Now = () => DateTime.UtcNow.AddMinutes(1);

            // one that can't be moved
            string docs = b.St.TargetDir(Kind.Documents); Directory.CreateDirectory(Path.GetDirectoryName(docs)); File.WriteAllText(docs, "a file where the folder should be");
            string inbox = Path.Combine(b.Dir, "inbox");
            Put(inbox, "a.pdf", "one"); Put(inbox, "b.zip", "two two"); Put(inbox, "c.mp3", "three three three");
            b.E.SortFolderNow(inbox, out var moved, out int waiting);
            Check(moved.Count == 2 && File.Exists(Path.Combine(inbox, "a.pdf")), "sorting: one file that can't be moved doesn't stop Sort this folder now", moved.Count + " moved");
            File.Delete(docs);

            // groups: what he takes away stays away, and the preview agrees with the real thing
            string ex = Path.Combine(b.Dir, "examples");
            var bills = new[] { "Amber", "Birch" }.Select((n, i) => b.From(GroupPdf(ex, n + " " + i + ".pdf", "Invoice number " + i + " " + n), "shop.example.com")).ToList();
            using (var d = new GroupDialog(b.E, null, null, 1f))
            {
                d.Take(b.E.Propose(bills, System.Threading.CancellationToken.None));
                var gone = d.Group.Find(SignKind.Word, "invoice");
                if (gone != null) d.ChipsForTest.Remove(gone);
                Check(gone != null && d.Group.Find(SignKind.Word, "invoice") == null && d.Group.Forgotten.Any(x => x.Is(SignKind.Word, "invoice")), "groups: a sign taken away while making is remembered as taken away");
            }

            Sign S(SignKind k, string t) => new Sign { Kind = k, Text = t, Hits = 3 };
            var sheets = b.Save("Sheets", Path.Combine(b.St.FilesRoot, "Sheets"), S(SignKind.Name, "Sheet #"));
            var dance = b.Save("Dance", Path.Combine(b.St.FilesRoot, "Dance"), S(SignKind.Word, "tango"));
            string sheet = GroupPdf(Path.Combine(b.St.FilesRoot, "Documents"), "Sheet 5.pdf", "a tango sheet");
            var live = b.See(GroupPdf(b.Dl, "Sheet 5.pdf", "a tango sheet"));
            bool preview = b.E.WouldCatch(sheets, new string[0], System.Threading.CancellationToken.None).Any(x => x.From == sheet);
            Check(preview == (live.Into != null && live.Custom == "Sheets"), "groups: the preview reads the files the real thing reads", preview + " / " + (live.Into == null ? "not sorted: " + live.Why : live.Custom));

            var asked = new AskItem { Path = sheet, Guesses = new List<string> { sheets.Id, dance.Id } };
            var two = new List<Group> { sheets, dance };
            bool Other(List<Group> all)
            {
                using (var c = new AskCard(1f, new List<AskItem> { asked }, id => all.FirstOrDefault(g => g.Id == id), true, a => all.Any(g => !a.Guesses.Contains(g.Id))))
                    return c.ButtonsForTest.Any(x => x.Text == "Other");
            }
            Check(!Other(two) && Other(new List<Group> { sheets, dance, new Group { Name = "Third" } }), "groups: Other only when there is another group");
        }
        finally { b.Away(); }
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
