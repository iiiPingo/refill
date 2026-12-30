using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// Round 2: Folders, Rules, Stats and the drive page
static partial class Test
{
    // Home: every tile whole at every window and text size, Sort now over two folders with one Undo, moves by day, osu! only with osu mode
    static void HomeTests()
    {
        string dir = Path.Combine(root, "home"), one = Path.Combine(dir, "Inbox"), two = Path.Combine(dir, "Phone"); Directory.CreateDirectory(one); Directory.CreateDirectory(two);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        st.Watch.Add(one); st.Watch.Add(two);
        st.Custom.Add(new CustomType { Name = "osu!", Folder = "osu!", Exts = { ".osz" } });
        st.Custom.Add(new CustomType { Name = "Lecture recordings and slides", Folder = "Lectures", Exts = { ".lec" } });
        foreach (var k in Kinds.All.Where(k => k != Kind.Folders && k != Kind.Audio)) { Directory.CreateDirectory(st.TargetDir(k)); for (int i = 0; i < 3; i++) File.WriteAllText(Path.Combine(st.TargetDir(k), k + " " + i + ".bin"), "made up"); }
        Directory.CreateDirectory(st.TargetDir(Kind.Audio));   // there, but empty
        foreach (var c in st.Custom) { Directory.CreateDirectory(st.CustomDir(c)); File.WriteAllText(Path.Combine(st.CustomDir(c), "a.bin"), "made up"); }
        var hist = new History(Path.Combine(dir, "h.log"));
        var w = new MainWindow(st, hist, new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        try
        {
            w.Show(); w.ClientSize = new Size(1100, 720); w.osuForTest(false); w.ShowPageForTest(1); w.ShowPageForTest(0); Application.DoEvents();
            var names = w.HomeTilesForTest.NamesForTest.ToList();
            Check(names.Contains("Lecture recordings and slides") && names.Contains("Documents") && !names.Contains("Audio") && !names.Contains("osu!"), "home: a tile for each type that holds something, no osu! while osu mode is off", string.Join(",", names));
            w.osuForTest(true); w.ShowPageForTest(1); w.ShowPageForTest(0);
            Check(w.HomeTilesForTest.NamesForTest.Contains("osu!"), "home: osu! is there with osu mode on");
            var wrong = new List<string>();
            foreach (int z in new[] { 100, 115, 130, 150 })
                foreach (int wide in new[] { 1600, 1180, 980, 10 })
                {
                    w.SetZoom(z); w.ShowPageForTest(0); w.ClientSize = new Size(wide, wide == 10 ? 10 : 860); Application.DoEvents();
                    var t = w.HomeTilesForTest; string cut = t.CutForTest(), at = z + "% " + w.ClientSize + ": ";
                    if (cut.Length > 0) wrong.Add(at + "cut " + cut);
                    var b = w.SortNowForTest;
                    if (b.Left < 0 || b.Right > b.Parent.Width || b.CutForTest || ((BigSwitch)b.Parent).WordsEnd < 200 * z / 100) wrong.Add(at + "Sort now " + b.Bounds + " words end " + ((BigSwitch)b.Parent).WordsEnd);
                    if (w.HomeMovesForTest.Top <= t.Bottom || w.ViewBtnForTest("home").Right > t.Parent.ClientSize.Width) wrong.Add(at + "the moves lie on the tiles");
                }
            Check(wrong.Count == 0, "home: no name or count is cut, at every window and text size", string.Join("; ", wrong.Take(6)));
            w.SetZoom(100); w.ShowPageForTest(0); w.ClientSize = new Size(1100, 720);

            foreach (var f in new[] { Path.Combine(one, "pack.zip"), Path.Combine(one, "notes.pdf"), Path.Combine(two, "clip.mp4") }) { File.WriteAllText(f, "made up " + Path.GetFileName(f)); File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-2)); File.SetCreationTimeUtc(f, DateTime.UtcNow.AddDays(-2)); }
            var rows = w.SortMenu().Items.OfType<ToolStripMenuItem>().Select(x => x.Text).ToList();
            Check(rows.Count == 4 && rows[2] == "Another folder\u2026" && rows[3] == "Sorting folders", "home: a right click on Sort now offers each watched folder, another one, and where sorting is set up", string.Join(",", rows));
            bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;   // the mover is Windows' own
            if (windows)
            {
                w.SortThese(new[] { one, two }); Application.DoEvents();
                Check(!Directory.EnumerateFiles(one).Any() && !Directory.EnumerateFiles(two).Any() && w.UndoBarForTest != null && w.UndoBarForTest.TextForTest.StartsWith("3 files sorted: "), "home: Sort now sorts every watched folder and says what went where", (w.UndoBarForTest?.TextForTest ?? w.FlashedForTest) + " | " + string.Join(";", hist.All.Select(x => x.State + " " + x.Error)));
            }
            else { var rec = hist.Plan("b", Kind.Images, Path.Combine(one, "x.png"), Path.Combine(st.TargetDir(Kind.Images), "x.png"), 1, "photo", null, null); hist.Done(rec.Id); w.ShowPageForTest(1); w.ShowPageForTest(0); }
            var list = w.HomeMovesForTest;
            Check(list.RowsForTest.Count > 1 && list.RowsForTest[0].Header && list.RowsForTest[0].Title == "Today" && list.RowsForTest[1].Sub.EndsWith(", today") && list.RowsForTest[1].Sub.StartsWith("To "), "home: the moves stand under their day, in plain words", string.Join(" / ", list.RowsForTest.Select(x => x.Title + ": " + x.Sub)));
            if (windows)
            {
                w.UndoBarForTest.PressForTest(); Application.DoEvents();
                Check(Directory.EnumerateFiles(one).Count() == 2 && Directory.EnumerateFiles(two).Count() == 1, "home: one Undo puts all of it back");
            }
            Check(MainWindow.SortedWords(new List<MoveRecord>(), 2, null) == "Nothing to sort. 2 are still downloading or open", "home: nothing to sort says why");
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    // Stats > a drive > Big and old: tick, open, move, delete. Made-up files; a pretend bin
    static void BigFileTests()
    {
        string dir = Path.Combine(root, "big"), loose = Path.Combine(dir, "Loose"), game = Path.Combine(dir, "SteamLibrary", "steamapps", "common", "Made Up Quest"), tool = Path.Combine(dir, "Tools", "Paint Thing"), cache = Path.Combine(dir, ".thing-cache"), bin = Path.Combine(dir, "bin");
        foreach (var d in new[] { loose, game, tool, cache, bin }) Directory.CreateDirectory(d);
        string F(string where, string name, int size) { string p = Path.Combine(where, name); File.WriteAllText(p, new string('x', size)); return p; }
        string film = F(loose, "film.mkv", 5000), old = F(loose, "old.zip", 2000), pak = F(game, "world.pak", 9000), dll = F(tool, "engine.bin", 4000), video = F(cache, "video.mp4", 3000);
        var apps = new List<DiskApp> { new DiskApp { Name = "Paint Thing", InstallDir = tool } };
        Check(MainWindow.OwnerOf(pak, null)?.Name == "Made Up Quest" && MainWindow.OwnerOf(pak, null).Game && MainWindow.OwnerOf(dll, apps)?.Name == "Paint Thing" && MainWindow.OwnerOf(film, apps) == null, "big files: a file in a game or a program knows whose it is");
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        var data = new DiskResult { Root = Path.GetPathRoot(dir), When = DateTime.UtcNow, Total = 100000, Free = 1000 };
        foreach (var f in new[] { pak, film, dll, video }) data.Big.Add(new DiskFile { Path = f, Size = new FileInfo(f).Length, When = DateTime.UtcNow });
        data.Old.Add(new DiskFile { Path = old, Size = 2000, When = DateTime.UtcNow.AddYears(-2) }); data.Old.Add(new DiskFile { Path = film, Size = 5000, When = DateTime.UtcNow.AddYears(-2) });
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        var binned = new Dictionary<string, string>();
        try
        {
            w.Show(); w.ClientSize = new Size(1100, 720); w.ShowPageForTest(4);
            w.Ops.Recycler = p => { string to = Path.Combine(bin, Guid.NewGuid().ToString("N")); File.Move(p, to); binned[p] = to; return true; };
            w.Ops.Restorer = (p, size) => { if (!binned.ContainsKey(p)) return false; File.Move(binned[p], p); return true; };
            w.ShowBigForTest(data.Root, data, apps); Application.DoEvents();
            var list = w.DriveListForTest; RowItem Row(string path) => list.Rows.First(r => (r.Tag as string) == path);
            List<string> Acts(string path) => Row(path).Buttons.Select(b => b.act).ToList();
            Check(list.Rows.Count(r => !r.Header) == 6 && list.Rows.All(r => r.Checkable && !r.Check) && w.BigSaysForTest.StartsWith("Tick files"), "big files: every row can be ticked, and nothing is to start with", w.BigSaysForTest);
            Check(Acts(film).SequenceEqual(new[] { "show", "open", "move", "bin" }) && Acts(pak).SequenceEqual(new[] { "show", "open", "uninstall" }) && Acts(dll).Contains("uninstall"), "big files: a loose file can be moved or deleted, a game's offers Uninstall", string.Join(",", Acts(pak)));
            Check(Row(pak).Sub.Contains("part of Made Up Quest") && Row(video).Sub.Contains("a program's own cache (.thing-cache)") && !Row(film).Sub.Contains("part of"), "big files: a row says what a file belongs to", Row(video).Sub);
            var menu = w.BigMenu(Row(pak)).Items.OfType<ToolStripMenuItem>().Select(x => x.Text).ToList();
            Check(menu[0] == "Uninstall Made Up Quest" && !menu.Contains("Move to"), "big files: a game file's menu starts with Uninstall and has no Move", string.Join(",", menu));
            Check(w.BigMenu(Row(film)).Items.OfType<ToolStripMenuItem>().Any(x => x.Text == "Move to"), "big files: a loose one's menu has Move to");
            Row(film).Check = true; Row(old).Check = true; w.BigBarForTest();
            Check(w.BigSaysForTest.StartsWith("2 files \u00b7 "), "big files: the bar counts what is ticked, a file in both lists once", w.BigSaysForTest);
            DeletePlan asked = null; DeleteFiles.AnswerForTest = p => { asked = p; return false; };
            w.DeleteFilesAsk(new[] { pak });
            Check(asked != null && asked.Important.Count == 1 && asked.Important[0].why.Contains("Made Up Quest") && File.Exists(pak), "big files: a game's file gets the stronger question, naming the game", asked?.Important.FirstOrDefault().why);
            DeleteFiles.AnswerForTest = p => true;
            w.DeleteFilesAsk(new[] { film }); Application.DoEvents();
            Check(!File.Exists(film) && !list.Rows.Any(r => (r.Tag as string) == film) && Row(old).Check && w.UndoBarForTest.TextForTest == "Deleted film.mkv", "big files: a deleted one leaves both lists, other ticks stay, and Undo is offered", w.UndoBarForTest.TextForTest);
            w.UndoBarForTest.PressForTest(); Application.DoEvents();
            Check(File.Exists(film) && list.Rows.Count(r => (r.Tag as string) == film) == 2, "big files: Undo brings it back into the lists");
            list.Focus(); w.LookForTest = null; list.KeyForTest(System.Windows.Forms.Keys.Down); list.KeyForTest(System.Windows.Forms.Keys.Space);
            Check(w.LookForTest != null && !list.Rows.Where(r => (r.Tag as string) != old).Any(r => r.Check), "big files: Space looks at the file and ticks nothing");
            var wrong = new List<string>();
            foreach (int z in new[] { 100, 150 }) foreach (int wide in new[] { 1400, 10 })
            {
                w.SetZoom(z); w.ClientSize = new Size(wide, 760); w.ShowPageForTest(4); w.ShowBigForTest(data.Root, data, apps); Application.DoEvents();
                var p = w.DriveListForTest.Parent; var bar = p.Controls.OfType<FlatBtn>().Where(b => b.Visible).ToList();
                var title = p.Controls.OfType<Label>().First(l => l.Top == 0); var back = bar.First(b => b.Text == "Back");
                if (Math.Abs(back.Top + back.Height / 2 - (title.Top + title.Font.Height / 2)) > 3 * z / 100 + 1) wrong.Add(z + " " + wide + ": Back at " + back.Bounds + ", title " + title.Bounds + " " + title.Font.Height);
                foreach (var b in bar) { if (b.CutForTest || b.Right > p.Width) wrong.Add(z + " " + wide + ": " + b.Text + " " + b.Bounds); foreach (var o in bar) if (o != b && o.Bounds.IntersectsWith(b.Bounds)) wrong.Add(z + " " + wide + ": " + b.Text + " on " + o.Text); }
                if (bar.First(b => b.Text == "Delete").Bottom > w.DriveListForTest.Top) wrong.Add(z + " " + wide + ": the bar lies on the list");
            }
            Check(wrong.Count == 0, "drive page: Back stands on the title's line and the buttons fit, at Normal and Biggest, wide and small", string.Join("; ", wrong.Take(5)));
        }
        finally { DeleteFiles.AnswerForTest = null; try { w.Close(); w.Dispose(); } catch { } }
    }

    // the side menu's group: a click opens and closes it, a jump opens it, every row fits and answers where it stands
    static void ManageTests()
    {
        string dir = Path.Combine(root, "manage"); Directory.CreateDirectory(dir);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        try
        {
            w.Show(); w.ClientSize = new Size(1100, 720); Application.DoEvents();
            Point Mid(int i) { var r = w.NavItemForTest(i); return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); }
            void Click(int i) { w.NavMouseForTest(Mid(i), 0); w.NavMouseForTest(Mid(i), 1); w.NavMouseForTest(Mid(i), 2); Application.DoEvents(); }
            int before = w.NavItemForTest(9).Y;
            Check(!w.ManageOpenForTest && w.NavHitForTest(Mid(900)) == 900 && !new[] { 2, 6, 7, 8 }.Any(i => w.NavHitForTest(Mid(i)) == i), "manage: starts closed, with its pages out of reach");
            Click(900);
            Check(w.ManageOpenForTest && new[] { 2, 6, 7, 8 }.All(i => w.NavHitForTest(Mid(i)) == i) && w.NavItemForTest(9).Y > before, "manage: a click slides its five pages out and Settings moves down");
            Click(6);
            Check(w.PageNowForTest == 6 && Math.Abs(w.NavLensForTest.Y - w.NavItemForTest(6).Y) < 1.5 && w.NavLensForTest.X > w.NavItemForTest(0).X, "manage: the highlight rests on the page inside, a little in", w.NavLensForTest + " " + w.NavItemForTest(6));
            Click(900);
            Check(!w.ManageOpenForTest && w.PageNowForTest == 6 && Math.Abs(w.NavLensForTest.Y - w.NavItemForTest(900).Y) < 1.5, "manage: closed on a page inside, the highlight goes to the header and the page stays");
            string ini = Path.Combine(dir, "settings.ini"); st.Save(ini); bool shut = Settings.Load(ini).NavManage;
            // the strip across the top has the arrows over the side menu: the logo is clicked, the bar round it drags, the window buttons are Windows' own
            var ask = typeof(Control).GetMethod("WndProc", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new[] { typeof(Message).MakeByRefType() }, null);
            int Part(int x, int y) { var at = w.PointToScreen(new Point(x, y)); var args = new object[] { Message.Create(w.Handle, 0x84, IntPtr.Zero, (IntPtr)((at.Y << 16) | (at.X & 0xffff))) }; ask.Invoke(w, args); return (int)((Message)args[0]).Result; }
            var logo = w.FoldBoxForTest; var arrow = w.CapButtonForTest(1); var shutB = w.CapButtonForTest(20); int y0 = arrow.Y + 14, yl = logo.Y + 4;
            Check(logo.Y > w.CapForTest && Part(logo.X + logo.Width / 2, yl) == 1 && Part(arrow.X + 5, arrow.Y + 14) == 1 && Part(arrow.X + 160, y0) == 2 && Part(shutB.X + 5, y0) == 20 && arrow.X < logo.Right, "title bar: the logo and the arrows are clicked, the rest drags, close closes", Part(logo.X + logo.Width / 2, yl) + " " + Part(arrow.X + 5, arrow.Y + 14) + " " + Part(arrow.X + 160, y0) + " " + Part(shutB.X + 5, y0));
            w.ShowPageForTest(0); w.ShowPageForTest(8);
            Check(!shut && w.ManageOpenForTest && w.PageNowForTest == 8, "manage: a jump to History opens it");
            st.Save(ini); Check(Settings.Load(ini).NavManage, "manage: open is kept in the settings");
            // every row apart and inside the menu, folded or not, down to the smallest window at the biggest text
            var wrong = new List<string>();
            st.Cv.On = true;
            foreach (int z in new[] { 100, 150 }) foreach (bool fold in new[] { false, true }) foreach (bool open in new[] { true, false }) foreach (bool small in new[] { false, true })
            {
                w.SetZoom(z); w.FoldNav(fold); w.osuForTest(true); w.OpenManage(open); w.ClientSize = small ? new Size(1, 1) : new Size(1200, 940); Application.DoEvents();
                var rows = (open ? new[] { 0, 1, 3, 4, 10, 11, 900, 13, 2, 6, 7, 8, 12, 9 } : new[] { 0, 1, 3, 4, 10, 11, 900, 9 }).Select(i => w.NavItemForTest(i)).ToList();
                string what = z + (fold ? " folded" : "") + (open ? " open" : "") + (small ? " small" : "") + ": ";
                for (int i = 1; i < rows.Count; i++) if (rows[i].Top < rows[i - 1].Bottom) wrong.Add(what + "row " + i + " lies on the one above");
                if (rows.Last().Bottom > w.ClientSize.Height - 6) wrong.Add(what + "Settings ends at " + rows.Last().Bottom + " of " + w.ClientSize.Height);
                if (rows[0].Height < 24 * z / 100) wrong.Add(what + "rows only " + rows[0].Height + " high");
            }
            Check(wrong.Count == 0, "manage: every row has its own place at every size", string.Join("; ", wrong));
            // half way: the drawer shows only what has come out
            w.SetZoom(100); w.FoldNav(false); w.OpenManage(false); w.ClientSize = new Size(1100, 720);
            w.FadeForTest = true; bool off = Anim.Off; var sysWas = Anim.SystemForTest; Anim.Off = false; Anim.SystemForTest = true;
            Anim.ResetForTest(); Anim.AdvanceForTest(1);   // the clock goes by hand: a slow PC must not change what is seen
            w.OpenManage(true); var seen = new List<double>();
            for (int i = 0; i < 60 && w.ManageForTest < 1; i++) { seen.Add(w.ManageForTest); Anim.AdvanceForTest(12); Application.DoEvents(); }
            Check(seen.Count > 3 && seen.Zip(seen.Skip(1), (a, b) => b >= a).All(x => x) && w.ManageForTest == 1, "manage: it slides, and lands open", string.Join(",", seen.Select(x => x.ToString("0.00"))));
            w.OpenManage(false); Anim.AdvanceForTest(60); Application.DoEvents(); double mid = w.ManageForTest; w.OpenManage(true);
            Check(w.ManageForTest >= mid - .1 && mid < 1, "manage: turned round half way, it goes on from where it is", mid + " " + w.ManageForTest);
            Anim.ResetForTest(); Anim.Off = off; Anim.SystemForTest = sysWas; w.FadeForTest = false;
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    static void PagesTests()
    {
        // ---- what a folder was last sorted and how many files it holds
        string dir = Path.Combine(root, "pages"), inbox = Path.Combine(dir, "inbox");
        Directory.CreateDirectory(inbox);
        var t1 = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        MoveRecord Rec(DateTime when, string from, MoveState state = MoveState.Done, string op = "") => new MoveRecord { When = when, From = from, State = state, Op = op, To = from };
        var recs = new List<MoveRecord>
        {
            Rec(t1, Path.Combine(inbox, "a.txt")),
            Rec(t1.AddDays(1), Path.Combine(inbox, "b.txt")),
            Rec(t1.AddDays(2), Path.Combine(inbox, "c.txt"), MoveState.Undone),
            Rec(t1.AddDays(3), Path.Combine(inbox, "d.txt"), op: "copy"),
            Rec(t1.AddDays(4), Path.Combine(inbox, "deeper", "e.txt")),
        };
        Check(FolderFacts.LastSorted(recs, inbox) == t1.AddDays(1), "pages: last sorted is the newest real move out of that folder", "" + FolderFacts.LastSorted(recs, inbox));
        Check(FolderFacts.LastSorted(recs, Path.Combine(dir, "other")) == null, "pages: nothing sorted, no date");
        File.WriteAllText(Path.Combine(inbox, "one.txt"), "x");
        var counts = FolderFacts.Count(new[] { inbox, Path.Combine(dir, "not-there") });
        Check(counts[inbox] == 1 && counts[Path.Combine(dir, "not-there")] == 0, "pages: files are counted, a missing folder holds none");

        // ---- cloud drives: no bar, no walk
        const long G = 1L << 30;
        Check(DriveScans.LooksCloud("Google Drive", "FAT32", 900 * G, 100 * G, 900 * G, 100 * G, false), "drives: Google Drive is a cloud drive");
        Check(DriveScans.LooksCloud("", "FAT32", 900 * G, 100 * G, 900 * G, 100 * G, false), "drives: a FAT32 twin of C: is a cloud drive");
        Check(!DriveScans.LooksCloud("Games", "NTFS", 900 * G, 100 * G, 900 * G, 100 * G, false) && !DriveScans.LooksCloud("USB", "FAT32", 64 * G, 10 * G, 900 * G, 100 * G, false)
              && !DriveScans.LooksCloud("Xbox Games", "NTFS", G, G, 2 * G, G, false) && !DriveScans.LooksCloud("OneDrive", "NTFS", G, G, G, G, true), "drives: real drives and C: itself are not");
        Check(MainWindow.CloudLine("G:\\", "Google Drive (G:)").Cloud, "drives: its tile says so");

        // ---- the pages themselves
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        st.Rules.Add(new Rule { BySite = true, Pattern = "nexusmods.com", Kind = Kind.Archives });
        st.NeverTouch.Add("*invoice*");
        st.Watch.Add(inbox);
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
        try
        {
            w.StartPosition = FormStartPosition.Manual; w.Location = new Point(0, 0); w.ClientSize = new Size(1200, 800);
            w.Show(); Application.DoEvents();

            var sd = new StatsData { Week = 3, Month = 9, Total = 40 };
            sd.Drives.Add(MainWindow.Line("C:\\", "Local disk (C:)", 1000 * G, 400 * G, null));
            sd.Drives.Add(MainWindow.CloudLine("G:\\", "Google Drive (G:)"));
            foreach (var n in new[] { "Images", "Videos", "Audio", "Documents", "Archives", "Other" }) sd.Space.Add((n, 10, "10 MB"));

            foreach (var (page, name) in new[] { (2, "Folders"), (4, "Stats") })
            {
                w.ShowPageForTest(page); Application.DoEvents();
                if (page == 4) { w.ShowStatsForTest(sd); Application.DoEvents(); }
                var p = w.PageForTest(page);
                foreach (int width in new[] { 1200, 800 })
                {
                    w.ClientSize = new Size(width, 800); Application.DoEvents();
                    var shown = p.Controls.Cast<Control>().Where(c => c.Visible && c.Width > 1 && (c is FlatBtn || c is Toggle || c is PageText || c is PageLink || c is BarValue || c is Meter || c is TypeGrid || c is PageValue)).ToList();
                    var over = (from i in Enumerable.Range(0, shown.Count) from j in Enumerable.Range(i + 1, shown.Count - i - 1) where shown[i].Bounds.IntersectsWith(shown[j].Bounds) select shown[i].GetType().Name + " " + shown[i].Text + " / " + shown[j].GetType().Name + " " + shown[j].Text).Take(3).ToList();
                    Check(shown.Count > 3 && over.Count == 0, "pages: nothing overlaps on " + name + " at " + width, shown.Count + " " + string.Join("; ", over));
                    var outside = shown.Where(c => c.Right > p.ClientSize.Width).Select(c => c.GetType().Name + " " + c.Text).Take(3).ToList();
                    Check(outside.Count == 0, "pages: nothing runs off " + name + " at " + width, string.Join("; ", outside));
                }
                w.ClientSize = new Size(1200, 800); Application.DoEvents();
                Check(p.Controls.OfType<Label>().Count() == 2, "pages: " + name + " keeps its title and the line under it", "" + p.Controls.OfType<Label>().Count());
            }

            // the rules: one card at the end of Folders, a line each, folded when there are many
            var fp = w.PageForTest(2);
            List<string> Lines() => fp.Controls.OfType<PageText>().Select(t => t.Text).ToList();
            w.ClientSize = new Size(1200, 700);
            for (int i = 0; i < 8; i++) st.Rules.Add(new Rule { BySite = i % 2 == 0, Pattern = i % 2 == 0 ? "site" + i + ".example" : "*_made" + i + "_*.png", Kind = Kind.Images });
            st.SmartRules.Add(new SmartRule { Kind = Kind.Videos, MinBytes = 1L << 30, Dates = "month" });
            st.NeverTouch.Clear(); st.NeverTouch.Add("*invoice*"); st.NeverTouch.Add("C:\\Demo\\Keep\\notes.txt");
            w.ShowPageForTest(5); Application.DoEvents();
            Check(fp.Visible && w.RulesInViewForTest && w.NavChosenForTest == w.NavItemForTest(2), "rules: what opened the Rules page opens Folders at its rules");
            Check(Lines().Count(l => l.StartsWith("Files ")) == MainWindow.RulesShown && Lines().Contains("5 more") && fp.Controls.OfType<FlatBtn>().Count(b => b.Primary) == 1 && w.AddRuleForTest.Primary, "rules: the first few show, with one bright button", string.Join(" | ", Lines()));
            fp.Controls.OfType<PageLink>().First(l => l.Text == "Show all").PressForTest(); Application.DoEvents();
            Check(Lines().Count(l => l.StartsWith("Files ")) >= 8 && fp.Controls.OfType<PageLink>().Any(l => l.Text == "Show fewer") && fp.Controls.OfType<PageLink>().Any(l => l.Text.EndsWith(", by month")), "rules: Show all shows them all", string.Join(" | ", Lines()));
            using (var never = w.NeverMenuForTest())
            {
                var items = never.Items.OfType<ToolStripMenuItem>().Select(x => x.Text).ToList();
                Check(items.Contains("*invoice*") && items.Any(x => x.EndsWith("notes.txt")) && items.Count(x => x.EndsWith("\u2026")) == 3, "rules: Never touch lists what is left alone and adds more", string.Join(" | ", items));
                never.Items.OfType<ToolStripMenuItem>().First(x => x.Text == "*invoice*").DropDownItems.OfType<ToolStripMenuItem>().Single(x => x.Text == "Remove").PerformClick();
                Check(!st.NeverTouch.Contains("*invoice*") && st.NeverTouch.Count == 1, "rules: and lets go of one");
            }
            var order = Enumerable.Range(0, 9).Select(w.PageAtForTest).ToList();
            w.OpenManage(true); order = Enumerable.Range(0, 11).Select(w.PageAtForTest).ToList();
            Check(order.SequenceEqual(new[] { 0, 1, 3, 4, 900, 13, 2, 6, 7, 8, 12 }) && !w.NavShownForTest(5), "rules: the side menu and Ctrl+1 to 9 close up", string.Join(",", order));
            st.Rules.Clear(); st.SmartRules.Clear();

            // the drive page takes the cards off and hides the title; closing brings both back
            w.ShowPageForTest(4); w.ShowStatsForTest(sd); Application.DoEvents();
            var stats = w.PageForTest(4);
            w.OpenDrive(Path.GetPathRoot(dir)); Application.DoEvents();
            Check(!stats.Controls.OfType<PageText>().Any() && !w.StatsHeadShownForTest, "pages: nothing of Stats shows through the drive page");
            w.ShowStatsForTest(sd);
            Check(!stats.Controls.OfType<PageText>().Any(), "pages: a count that lands meanwhile doesn't draw over the drive page");
            w.CloseDriveForTest(); Application.DoEvents();
            Check(w.StatsHeadShownForTest, "pages: the title is back");

            // the type folder: only a name a folder can have
            Check(!w.SetTypeFolder(Kind.Images, "..") && !w.SetTypeFolder(Kind.Images, "  ") && w.SetTypeFolder(Kind.Images, @"Pictures\Saved") && st.Types[Kind.Images].Folder == @"Pictures\Saved", "pages: a type's folder is checked before it is kept", st.Types[Kind.Images].Folder);
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    // the top of Downloads: one row over the list, the buttons for what isn't there yet stay away, and it folds in a small window
    static void DownloadsBarTests()
    {
        string dir = Path.Combine(root, "dlbar");
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        var rows = new List<DlItem>();
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, DownloadsForTest = true, SampleDownloadsForTest = rows, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        try
        {
            w.Show(); w.ClientSize = new Size(1200, 760); w.ShowPageForTest(1); Application.DoEvents();
            var p = w.PageForTest(1);
            FlatBtn B(string name) => p.Controls.OfType<FlatBtn>().FirstOrDefault(b => b.Text.StartsWith(name) || (b.AccessibleName ?? "").StartsWith(name));
            var bar = p.Controls.OfType<Segmented>().First(); var find = p.Controls.OfType<DarkBox>().First(b => b.Box == w.DownloadSearchForTest);
            Check(!B("Pause all").Visible && !B("Clear finished").Visible && bar.Items[3] == "Failed", "downloads bar: with an empty list there is nothing to pause or clear");
            rows.Add(new DlItem { Id = "a", Name = "one.zip", State = "error", Url = "https://files.example.com/one.zip" });
            rows.Add(new DlItem { Id = "b", Name = "two.zip", State = "done", Url = "https://files.example.com/two.zip" });
            rows.Add(new DlItem { Id = "c", Name = "three.zip", State = "active", Gid = "1", Url = "https://files.example.com/three.zip" });
            w.ShowPageForTest(1); Application.DoEvents();
            Check(B("Clear finished").Visible && bar.Items[3] == "Failed 1" && !w.DownloadSubForTest.Contains("finish."), "downloads bar: the count of failed ones is on their pill", w.DownloadSubForTest);
            var wrong = new List<string>();
            foreach (int zoom in new[] { 100, 115, 130, 150 })
                foreach (int wide in new[] { 1500, 1200, 10 })
                    foreach (int limit in new[] { 0, 2048 })
                    {
                        w.SetZoom(zoom); st.DlLimitKB = limit; w.ShowSpeedForTest(); w.ClientSize = new Size(wide, 760); Application.DoEvents();
                        p = w.PageForTest(1); bar = p.Controls.OfType<Segmented>().First(); find = p.Controls.OfType<DarkBox>().First(b => b.Box == w.DownloadSearchForTest);
                        var on = new List<Control> { bar, find, B("Speed"), B("When everything"), B("View") };
                        string at = zoom + "% " + wide + (limit > 0 ? " limited" : "") + ": ";
                        if (on.Any(x => on.Any(y => y != x && y.Bounds.IntersectsWith(x.Bounds)))) wrong.Add(at + "overlap " + string.Join(" ", on.Select(x => x.Bounds)));
                        if (on.Any(x => x.Right > p.ClientSize.Width || x.Left < 0)) wrong.Add(at + "outside the page");
                        if (on.Any(x => x.Height != bar.Height)) wrong.Add(at + "heights " + string.Join(",", on.Select(x => x.Height)));
                        if (find.Width < 90 * zoom / 100 || bar.Width < bar.SqueezedWidth) wrong.Add(at + "too narrow: " + find.Width + ", pills " + bar.Width + " of " + bar.SqueezedWidth);
                        if (B("Speed").Text != (limit > 0 ? "2 MB/s" : "") || p.Controls.OfType<FlatBtn>().Any(b => b.Visible && b.CutForTest)) wrong.Add(at + "words cut: " + string.Join(", ", p.Controls.OfType<FlatBtn>().Where(b => b.Visible && b.CutForTest).Select(b => b.Text + " in " + b.Width)));
                        var list = p.Controls.OfType<RowList>().First();
                        if (list.Top + list.TopRoom < find.Bottom) wrong.Add(at + "the list starts under the find box");
                    }
            Check(wrong.Count == 0, "downloads bar: one height, nothing over anything, at every size", string.Join("; ", wrong.Take(8)));
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }
}
