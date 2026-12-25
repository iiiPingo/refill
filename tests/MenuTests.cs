using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// The compact file menus and the one "Delete file". All in a sandbox folder, with a stand-in for the Recycle Bin.
static partial class Test
{
    static void MenuTests()
    {
        string dir = Path.Combine(root, "menus"), bin = Path.Combine(dir, "bin"), uni = Path.Combine(dir, "Uni"), loose = Path.Combine(dir, "Loose"), held = Path.Combine(dir, "Held");
        foreach (var d in new[] { bin, uni, loose, held, Path.Combine(held, "inner") }) Directory.CreateDirectory(d);
        string F(string where, string name) { string p = Path.Combine(where, name); File.WriteAllText(p, name); return p; }
        string lecture = F(uni, "lecture.pdf"), plain = F(loose, "plain.txt"), secret = F(loose, "keys.kdbx"), inner = F(Path.Combine(held, "inner"), "old.kdbx"), code = F(held, "main.cs");

        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        st.NeverTouch.Add("*.kdbx");
        st.NeverTouch.Add(Path.Combine(held, "inner"));
        var linked = new LinkedFolder { Path = uni, Id = "uni1" };
        st.Linked.Add(linked);
        var hist = new History(Path.Combine(dir, "h.log"));
        var engine = new Engine(st, hist, null);
        engine.Protected = new List<string> { held };
        var ops = new FileOps(engine);
        var binned = new Dictionary<string, string>();
        ops.Recycler = p => { string to = Path.Combine(bin, Guid.NewGuid().ToString("N")); File.Move(p, to); binned[p] = to; return true; };
        ops.Restorer = (p, size) => { if (!binned.ContainsKey(p)) return false; File.Move(binned[p], p); return true; };

        // ---- what may be deleted, and which get the stronger question
        var plan = DeleteFiles.Plan(ops, st, engine.Protected, new[] { lecture, plain, secret, code, held, dir + Path.DirectorySeparatorChar + "gone.txt" });
        Check(plan.Go.SequenceEqual(new[] { lecture, plain, secret, code }), "delete: plain, linked, never-touch and protected files may go; a protected folder and a missing file stay", string.Join(",", plan.Go.Select(Path.GetFileName)));
        Check(plan.Stay.Count == 2 && !ops.MayChange(lecture, out _) && !ops.Rename(lecture, "x.pdf").Ok && !ops.Move(new[] { lecture }, loose).Ok && ops.Recycle(new[] { lecture }).Errors.Count == 1 && File.Exists(lecture), "delete: in a look-only folder nothing else is allowed, and no delete without the question", plan.StayLines());
        string week = Path.Combine(uni, "Week 1"); Directory.CreateDirectory(week); F(week, "in.txt");
        Check(DeleteFiles.Refusal(ops, week) != null && DeleteFiles.Refusal(ops, uni) != null, "delete: a folder in a look-only folder stays, and so does the linked folder");
        DeleteFiles.OneDriveForTest = () => new[] { uni }; DeleteFiles.RoomForTest = d => 15;
        try
        {
            var small = DeleteFiles.Plan(ops, st, engine.Protected, new[] { lecture, plain });
            Check(small.Go.SequenceEqual(new[] { lecture }) && small.Stay.Single().why.Contains("no room"), "delete: what the bin has no room for beside the rest stays", small.StayLines());
            Check(small.Online == 1 && DeleteFiles.Words(small).Contains("in OneDrive, so the online copy goes too"), "delete: a OneDrive file says the online copy goes too", DeleteFiles.Words(small));
            using (var box1 = new ImportantDelete(small, 1f))
            {
                string words = string.Join("\n", box1.Controls.OfType<Label>().Select(x => x.Text)).Replace("\n", "");
                Check(words.Contains("In your linked folder") && words.Contains(lecture) && words.Contains("OneDrive") && box1.AcceptButton == null, "delete: the stronger question gives the whole path, the linked folder and OneDrive", words);
            }
        }
        finally { DeleteFiles.OneDriveForTest = null; DeleteFiles.RoomForTest = null; }
        Check(plan.Important.Select(x => x.path).SequenceEqual(new[] { lecture, secret, code }), "delete: linked, never-touch and protected files get the stronger question", string.Join(",", plan.Important.Select(x => x.why)));
        Check(DeleteFiles.Words(plan).Contains("These stay") && DeleteFiles.Title(plan) == "Delete 4 files?", "delete: the question names what goes and what stays");
        Check(!ops.MayChange(secret, out _) && !ops.MayChange(code, out _) && !ops.Rename(secret, "x.kdbx").Ok, "delete: rename, move and cut still refuse never-touch and protected files");
        Check(ops.Recycle(new[] { secret }).Errors.Count == 1 && File.Exists(secret), "delete: and so does a recycle that wasn't asked about");
        Check(!ops.MayChange(held, true, out _), "delete: a protected folder itself never goes");
        Check(DeleteFiles.Refusal(ops, Path.GetPathRoot(Path.GetFullPath(dir))) != null, "delete: never a whole drive");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Check(DeleteFiles.Refusal(ops, home) != null, "delete: never the user's own main folder");

        var box = Path.Combine(dir, "Box"); Directory.CreateDirectory(box); F(box, "old.kdbx");
        var folder1 = DeleteFiles.Plan(ops, st, engine.Protected, new[] { box });
        Check(folder1.Folders == 1 && folder1.Inside == 1 && folder1.Important.Count == 1, "delete: a folder holding a never-touch file gets the stronger question", folder1.Inside.ToString());

        st.OrganiseIds.Add(linked.Id);
        var mine = DeleteFiles.Plan(ops, st, engine.Protected, new[] { lecture });
        Check(mine.Go.Count == 1 && mine.Important.Count == 1 && mine.Important[0].why.Contains("linked folder"), "delete: with organising on, a linked file may go after the stronger question");
        st.UniFolder = loose;
        Check(DeleteFiles.Important(st, engine.Protected, plain) == "In your class folder", "delete: class files are important");
        st.UniFolder = "";
        Check(DeleteFiles.Important(st, engine.Protected, plain) == null, "delete: an ordinary file isn't");
        st.FilesRoot = Path.Combine(dir, "Files");
        string doc = Path.Combine(st.TargetDir(Kind.Documents), "cv.pdf");
        Check(DeleteFiles.Important(st, engine.Protected, doc) == "In your sorted Documents", "delete: sorted documents are important", DeleteFiles.Important(st, engine.Protected, doc) ?? "not said");

        // ---- to the Recycle Bin, and Undo brings it back
        var r = ops.Recycle(new[] { plain, secret }, null, true);
        Check(r.Ok && !File.Exists(plain) && !File.Exists(secret) && binned.Count == 2, "delete: both go to the bin", string.Join(";", r.Errors));
        var u = ops.Undo(r.Batch);
        Check(u.Ok && File.ReadAllText(plain) == "plain.txt" && File.ReadAllText(secret) == "keys.kdbx", "delete: Undo brings both back", string.Join(";", u.Errors));

        // ---- a path with no spaces still fits the stronger question
        using (var f = Theme.Ui(10f))
        {
            string longPath = "C:" + string.Join("\\", Enumerable.Repeat("averyveryveryveryverylongfoldername", 6)) + "\\" + new string('x', 140) + ".pdf";
            var lines = ImportantDelete.Wrap(longPath, f, 412);
            Check(lines.Count > 2 && string.Join("", lines) == longPath && lines.All(l => TextRenderer.MeasureText(l, f).Width <= 412), "delete: a long path is wrapped, not cut off", lines.Count + " lines");
        }

        // ---- the menu: five icons on top, side menus, letters
        using (var m = Menus.Make(1f))
        {
            int did = 0;
            m.Head("lecture.pdf", 1f);
            var icons = m.Icons(1f, () => did = 1, () => did = 2, null, () => did = 4, () => did = 5, "look only");
            m.Item("Show in folder", () => { }, 1f);
            var sub = m.Sub("Move to", 1f);
            sub.DropDown.Item("Documents", () => did = 9, 1f);
            var none = m.Sub("Convert to", 1f);
            m.DropIfEmpty(none);
            m.Sub("More", 1f).DropDown.Item("Copy path", () => { }, 1f);
            Menus.Even(m);
            Check(icons.Acts.Select(a => a.Name).SequenceEqual(new[] { "Open", "Copy", "Cut", "Rename", "Delete file" }), "menu: the five actions, in one order");
            Check(!icons.Act("Cut").On && icons.Act("Cut").Hint == "look only" && icons.Act("Delete file").Red && icons.Act("Copy").Hint.Contains("Ctrl+C"), "menu: one that can't be done is greyed and says why");
            Check(!m.Items.Contains(none) && sub.HasDropDownItems, "menu: a side menu with nothing in it is left out");
            var size = KitMenu.SizeForTest(m);
            Check(size.Height <= 6 * 2 + 28 + 36 + 3 * 28 && size.Width <= 280, "menu: compact (a name, the icons and three rows)", size.ToString());
            Check(KitMenu.LetterForTest(m, 'd') == "Delete file" && KitMenu.LetterForTest(m, 's') == "Show in folder", "menu: a letter picks what starts with it", KitMenu.LetterForTest(m, 'd') + " / " + KitMenu.LetterForTest(m, 's'));
            Check(KitMenu.LetterForTest(m, 'm') == "~Rename" && KitMenu.LetterForTest(m, 't') == "", "menu: a shared letter walks, a greyed action is skipped", KitMenu.LetterForTest(m, 'm') + " / " + KitMenu.LetterForTest(m, 't'));
            using (var shot = KitMenu.RenderForTest(m, 1, 1))
                if (Environment.GetEnvironmentVariable("REFILL_MENU_SHOTS") is string outDir) shot.Save(Path.Combine(outDir, "menu.png"), System.Drawing.Imaging.ImageFormat.Png);
        }

        // ---- the window: the Gallery's menu and its Delete
        ExplorerMenu.FakeForTest = () => false;
        var folder = Path.Combine(dir, "Linked"); Directory.CreateDirectory(folder);
        string a = F(folder, "a.txt"), b = F(folder, "b.txt");
        var wst = new Settings { FilesRoot = Path.Combine(dir, "WFiles"), WatchDownloads = false };
        var w = new MainWindow(wst, new History(Path.Combine(dir, "w.log")), new Snapshot(Path.Combine(dir, "w.txt"))) { forTest = true };
        try
        {
            w.Ops.Recycler = ops.Recycler; w.Ops.Restorer = ops.Restorer;
            w.StartPosition = FormStartPosition.Manual; w.Location = new System.Drawing.Point(-20000, 0); w.Show();
            w.LinkedIndexForTest.Sync = true; w.LinkedIndexForTest.UseWatchers = false;
            w.AddLinkedFolder(folder);
            w.ShowPageForTest(3);
            w.GalleryFilterForTest(wst.Linked[0].ChipKey);
            var item = w.GalleryForTest.Shown.First(i => Path.GetFileName(i.Path) == "a.txt" && i.Section != "Recent");
            using (var m = w.GalleryMenuForTest(item))
            {
                var strip = m.Items.OfType<IconStrip>().Single();
                var rows = m.Items.OfType<ToolStripMenuItem>().Select(i => i.Text).ToList();
                Menus.Even(m);
                var size = KitMenu.SizeForTest(m);
                Check(strip.Act("Delete file").On && !strip.Act("Cut").On && !strip.Act("Rename").On && size.Height < 260, "gallery menu: look only greys Cut and Rename, keeps Delete, and stays short", size + " " + string.Join(",", rows));
                Check(rows.Contains("Show in folder") && rows.Contains("More") && !rows.Contains("Send to Recycle Bin"), "gallery menu: a few rows, the rest under More", string.Join(",", rows));
                w.GallerySaidForTest = null;
                DeletePlan about = null; DeleteFiles.AnswerForTest = p => { about = p; return false; };
                strip.Act("Delete file").Run();
                Check(File.Exists(a) && about != null && about.Important.Count == 1 && about.Important[0].why.StartsWith("In your linked folder"), "gallery menu: Delete in a look-only folder asks the stronger question, and a no leaves the file", w.GallerySaidForTest);
            }
            wst.OrganiseIds.Add(wst.Linked[0].Id);
            DeletePlan asked = null;
            DeleteFiles.AnswerForTest = p => { asked = p; return false; };
            w.DeleteFilesAsk(new[] { a, b });
            Check(asked != null && asked.Important.Count == 2 && File.Exists(a) && File.Exists(b), "delete: saying no leaves everything");
            DeleteFiles.AnswerForTest = p => true;
            w.DeleteFilesAsk(new[] { a, b });
            Check(!File.Exists(a) && !File.Exists(b) && w.UndoBarForTest != null && w.UndoBarForTest.TextForTest == "Deleted 2 items", "delete: yes takes both and offers Undo", w.UndoBarForTest?.TextForTest);
            w.UndoBarForTest.PressForTest();
            Check(File.Exists(a) && File.Exists(b), "delete: the Undo button brings them back");
        }
        finally { DeleteFiles.AnswerForTest = null; try { w.Close(); w.Dispose(); } catch { } }

        // ---- a file on the Desktop gets the stronger question, and Enter alone does not delete: Cancel holds the focus
        string onDesktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "refill-check.txt");   // only the path: nothing is made
        Check(DeleteFiles.Important(wst, new List<string>(), onDesktop) == "On your Desktop", "delete: a Desktop file is important", DeleteFiles.Important(wst, new List<string>(), onDesktop) ?? "not said");
        var ask = new DeletePlan(); ask.Go.Add(onDesktop); ask.Important.Add((onDesktop, "On your Desktop"));
        using (var d = new ImportantDelete(ask, 1f) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(-20000, 0) })
        {
            d.Show(); Application.DoEvents();
            Check(d.ActiveControl != null && d.ActiveControl.Text == "Cancel", "delete: the stronger question opens on Cancel", d.ActiveControl?.Text ?? "nothing");
        }

        // ---- a long answer is read whole: the button grows instead of ending in "..."
        using (var d = new DarkConfirm("Share this video?", "Text", "Upload and copy link", 1f) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(-20000, 0) })
        {
            d.Show(); Application.DoEvents();
            var buttons = d.Controls.OfType<FlatBtn>().ToList();
            var cut = buttons.Where(b => TextRenderer.MeasureText(b.Text, b.Font, System.Drawing.Size.Empty, TextFormatFlags.NoPadding).Width > b.ShapeForTest.Width - 12).ToList();
            Check(buttons.Count == 2 && cut.Count == 0, "questions: a long button label is not cut", string.Join(", ", cut.Select(b => b.Text + " in " + b.Width)));
            var no = buttons.First(b => b.Text == "Cancel"); var yes = buttons.First(b => b.Text != "Cancel");
            Check(no.Right < yes.Left && yes.Right <= d.ClientSize.Width, "questions: the wider button stays beside Cancel, inside the box", no.Bounds + " " + yes.Bounds);
        }

        // ---- the smallest window with every page on (125%): the version under the side menu gives way, it does not lie over Settings
        bool convertWas = wst.Cv.On;
        wst.Cv.On = true;
        OsuSettings.Load().Set("mode", "on");
        using (var small = new MainWindow(wst, new History(Path.Combine(dir, "s.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true })
        {
            small.CreateControl(); small.SetZoom(125);
            small.ClientSize = new System.Drawing.Size(small.ClientSize.Width, 1400);
            bool tall = small.VersionFitsForTest;
            small.ClientSize = small.MinimumSize.IsEmpty ? new System.Drawing.Size(975, 650) : new System.Drawing.Size(1, 1);
            int settings = small.NavItemForTest(9).Bottom;
            Check(tall && (!small.VersionFitsForTest || settings < small.ClientSize.Height - 50), "side menu: the version never lies over a page's name", "tall " + tall + ", client " + small.ClientSize + ", Settings ends at " + settings);
            small.SetZoom(100);
            // every row of the Gallery's menus is there whole, ticked or not, at every text size
            foreach (int z in new[] { 100, 115, 130, 150 })
            {
                small.SetZoom(z); small.GalleryForTest.ByMonth = small.GalleryForTest.Natural = true;
                var it = new GalleryItem { Path = plain, Doc = true };
                foreach (var (name, menu) in new[] { ("View", small.ViewMenuForTest()), ("right-click", small.GalleryMenuForTest(it)) })
                    using (menu)
                    {
                        var all = new List<ToolStripDropDown> { menu }; all.AddRange(menu.Items.OfType<ToolStripMenuItem>().Where(x => x.HasDropDownItems).Select(x => (ToolStripDropDown)x.DropDown));
                        var cut = all.SelectMany(KitMenu.CutForTest).ToList();
                        var signs = all.SelectMany(x => x.Items.Cast<ToolStripItem>()).Select(x => x.Text ?? "").Where(x => x.Length > 0 && char.IsSymbol(x[0])).ToList();
                        Check(cut.Count == 0 && signs.Count == 0, "menus: every row of the Gallery's " + name + " menu shows its whole name at " + z + "%", string.Join(" | ", cut.Concat(signs)));
                        if (name == "View") Check(menu.Items.OfType<ToolStripMenuItem>().Count(x => x.ForeColor == Theme.Accent) == 4, "menus: what is on has the menu's own tick");
                    }
            }
            small.SetZoom(100);
        }
        OsuSettings.Load().Set("mode", "");
        wst.Cv.On = convertWas;
    }
}
