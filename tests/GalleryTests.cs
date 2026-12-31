using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Refill;

// The new Gallery: folder view, selection, clipboard and file work. All in a sandbox folder.
static partial class Test
{
    static void GalleryFolderTests()
    {
        string dir = Path.Combine(root, "gallery2"); Directory.CreateDirectory(dir);
        string uni = Path.Combine(dir, "Uni"), course = Path.Combine(uni, "CSCI 232"), labs = Path.Combine(course, "Labs"), other = Path.Combine(dir, "Other");
        Directory.CreateDirectory(labs); Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(uni, "plan.txt"), "plan");
        File.WriteAllBytes(Path.Combine(course, "lecture2.pdf"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(course, "lecture10.pptx"), new byte[] { 2 });
        File.WriteAllText(Path.Combine(labs, "lab.java"), "class A {}");
        File.WriteAllText(Path.Combine(uni, "half.zip.part"), "x");
        var none = CancellationToken.None;

        // ---- listing: one folder at a time, every type, and Recent from the whole tree
        var top = FolderListing.Folder(uni, none);
        Check(top.Count == 2 && top[0].Folder && top[0].Count == 3 && Path.GetFileName(top[1].Path) == "plan.txt", "gallery: folders first with their count, then every file type, half downloads left out", string.Join(",", top.Select(i => Path.GetFileName(i.Path) + ":" + i.Count)));
        Check(FolderListing.Recent(uni, 12, none).Count == 4, "gallery: Recent looks through every subfolder");
        Check(FolderListing.NaturalCompare("lecture2", "lecture10") < 0, "gallery: lecture2 sorts before lecture10");
        Check(FolderListing.Month(new DateTime(2025, 3, 9, 12, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 24)) == "March 2025", "gallery: month headings");

        // ---- clipboard: cut keeps its meaning
        string plan = Path.Combine(uni, "plan.txt");
        var cut = FileActions.Data(new[] { plan }, true);
        var copy = FileActions.Data(new[] { plan }, false);
        Check(FileActions.IsCut(cut) && !FileActions.IsCut(copy) && FileActions.FilesOn(copy).SequenceEqual(new[] { plan }), "gallery: copy and cut go on the clipboard as Explorer packs them");

        string from = Path.Combine(dir, "From"); Directory.CreateDirectory(from);
        string a = Path.Combine(from, "a.txt"); File.WriteAllText(a, "new");
        File.WriteAllText(Path.Combine(other, "a.txt"), "old");
        Check(FileActions.Taken(new[] { a }, other).Count == 1 && FileActions.Taken(new[] { a }, from).Count == 0, "gallery: a taken name is noticed before pasting");

        var prefsFile = Path.Combine(dir, "gallery.ini");
        var prefs = GalleryPrefs.Load(prefsFile); prefs.Tile = 160; prefs.ByMonth = true; prefs.Tag(new[] { plan }, "red");
        var again = GalleryPrefs.Load(prefsFile);
        Check(again.Tile == 160 && again.ByMonth && again.Tags[plan] == "red", "gallery: sizes and tags are kept");
        again.Followed(uni, Path.Combine(dir, "Uni 2"));
        Check(again.Tags.ContainsKey(Path.Combine(dir, "Uni 2", "plan.txt")), "gallery: tags follow a renamed folder");

        // ---- the window: folder view, going in and up, paste refused on a look-only folder, Space
        string before = TreeSnapshot(uni);
        ExplorerMenu.FakeForTest = () => false;
        var wst = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        var w = new MainWindow(wst, new History(Path.Combine(dir, "w.log")), new Snapshot(Path.Combine(dir, "w.txt"))) { forTest = true };
        try
        {
            w.StartPosition = FormStartPosition.Manual; w.Location = new System.Drawing.Point(-20000, 0); w.Show();
            w.LinkedIndexForTest.Sync = true; w.LinkedIndexForTest.UseWatchers = false;
            w.AddLinkedFolder(uni);
            w.ShowPageForTest(3);
            w.GalleryPrefsForTest.Everything = false;
            w.GalleryFilterForTest(wst.Linked[0].ChipKey);
            var view = w.GalleryForTest;
            var shown = view.Shown.Select(i => i.Section + ":" + Path.GetFileName(i.Path)).ToList();
            Check(shown.Contains("Folders:CSCI 232") && shown.Contains("Files:plan.txt") && shown.Contains("Recent:lab.java"), "gallery: a linked folder opens as folders, files and a Recent row", string.Join(",", shown));
            w.GalleryOpenForTest(course);
            Check(w.GalleryDirForTest == course && view.Shown.Select(i => Path.GetFileName(i.Path)).Contains("lecture10.pptx") && view.Shown.All(i => i.Section != "Recent"), "gallery: a folder tile goes inside");
            view.Pick(Path.Combine(course, "lecture2.pdf")); view.Pick(Path.Combine(course, "lecture10.pptx"), false);
            w.GalleryActForTest("look");
            Check(w.LookForTest != null && w.LookForTest.Compare && w.LookForTest.Files.Count == 2 && w.LookForTest.Files.All(f => w.LookForTest.MayChange(f)), "gallery: two picked and Space compares them, and they are yours to change");
            w.LookOpensForTest = true;
            view.ClearPicked(); view.Pick(Path.Combine(course, "lecture2.pdf"));
            w.GalleryActForTest("look");
            var q = w.LookViewForTest;
            Check(q != null && q.Parent == w && q.Bounds == new System.Drawing.Rectangle(0, w.CapForTest, w.ClientSize.Width, w.ClientSize.Height - w.CapForTest) && q.NameForTest == "lecture2.pdf", "gallery: Space opens quick look inside the window, over all of it but the title bar", q?.Bounds + " of " + w.ClientSize);
            q.HandleKey(System.Windows.Forms.Keys.Right, false); string at = Path.GetFileName(q.Current);
            q.HandleKey(System.Windows.Forms.Keys.Escape, false); Pump(50);
            Check(w.LookViewForTest == null && at != "lecture2.pdf" && Path.GetFileName(view.Chosen().Single().Path) == at, "gallery: closed, the Gallery stands on the file looked at last", at);
            w.LookOpensForTest = false; view.ClearPicked();
            w.GalleryClipboardForTest = FileActions.Data(new[] { a }, true);
            w.GalleryActForTest("paste");
            Check(File.Exists(Path.Combine(course, "a.txt")) && !File.Exists(a), "gallery: your own cut and paste works in a shown folder", w.GallerySaidForTest);
            w.GalleryActForTest("undo");
            Check(File.Exists(a) && !File.Exists(Path.Combine(course, "a.txt")), "gallery: with Undo");
            DeletePlan about = null; DeleteFiles.AnswerForTest = p => { about = p; return false; };
            w.GalleryActForTest("delete"); DeleteFiles.AnswerForTest = null;
            Check(about != null && about.Important.Count == 1 && File.Exists(Path.Combine(course, "lecture2.pdf")), "gallery: Delete asks the stronger question first");
            w.GalleryActForTest("up");
            Check(w.GalleryDirForTest != null && Paths.Same(w.GalleryDirForTest, uni), "gallery: Backspace goes up", w.GalleryDirForTest);
            Check(TreeSnapshot(uni) == before, "gallery: nothing in the linked folder changed");
            wst.OrganiseIds.Add(wst.Linked[0].Id);
            w.GalleryActForTest("paste");
            Check(File.Exists(Path.Combine(uni, "a.txt")) && !File.Exists(a), "gallery: with the switch on, cut and paste moves it in", w.GallerySaidForTest);
            w.GalleryActForTest("undo");
            Check(File.Exists(a) && !File.Exists(Path.Combine(uni, "a.txt")), "gallery: and Ctrl+Z takes it back out");

            // the biggest text in the smallest window with a long folder name: what doesn't fit goes behind the arrow, none is cut
            wst.Linked[0].Name = "My university folder with a very long name";
            w.SetZoom(150);
            w.LinkedFoldersChangedForTest();
            w.ClientSize = new System.Drawing.Size(10, 10); System.Windows.Forms.Application.DoEvents();
            var chips = w.GalleryChipsForTest.Where(c => c.Visible).ToList();
            int page = chips.Count > 0 ? chips[0].Parent.ClientSize.Width : 0;
            var clipped = chips.Where(c => c.Right > page || c.Width < Math.Min(page, w.ChipNameWidthForTest(c) + 12)).Select(c => c.Text + " " + c.Width + "@" + c.Left).ToList();
            Check(chips.Count >= 1 && chips.Count + w.BehindForTest.Count >= 8 && w.MoreChipForTest.Visible && clipped.Count == 0, "gallery: every pill in the row is whole in the smallest window, the rest are behind the arrow", string.Join(", ", clipped) + " of " + chips.Count + ", behind " + w.BehindForTest.Count);
            var view2 = w.GalleryForTest;
            chips.Add(w.MoreChipForTest); chips.Add(w.PlusChipForTest);
            int chipsBottom = chips.Max(c => c.Bottom);
            var over = chips.Where(c => chips.Any(d => d != c && d.Bounds.IntersectsWith(c.Bounds))).Count();
            var viewB = view2.Parent.Controls.OfType<FlatBtn>().Single(c => c.Text == "View");
            Check(viewB.Visible && viewB.Right <= page && viewB.Left >= chips.Max(c => c.Right) && viewB.Top < chipsBottom, "gallery: View stands at the end of the pills, clear of them", viewB.Bounds + " after " + chips.Max(c => c.Right));
            var tools = view2.Parent.Controls.OfType<Control>().Where(c => c.Visible && !chips.Contains(c) && c != view2 && c != viewB && c.Top >= chips.Min(x => x.Top) && c.Top < view2.Top + 1 && c.Height > 0 && c.Width > 0 && !(c is Label)).ToList();
            Check(chips.Select(c => c.Top).Distinct().Count() == 1 && chips.All(c => c.Right <= page) && over == 0 && tools.All(t => t.Top >= chipsBottom) && view2.Top >= chipsBottom, "gallery: one row of pills, with the arrow and the + inside the page", "chips to " + chipsBottom + ", pictures at " + view2.Top + ", tools " + string.Join(" ", tools.Select(t => t.GetType().Name + "@" + t.Top)));
            w.ShowPageForTest(1); System.Windows.Forms.Application.DoEvents();
            var find = w.DownloadSearchForTest;
            Check(TextRenderer.MeasureText(Ux.CueOf(find), find.Font).Width <= find.Width, "downloads: the find box's words fit it", Ux.CueOf(find) + " in " + find.Width);
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    // the row of pills: hide one, bring it back, add a folder, take it off again. Made-up folders only.
    static void PillTests()
    {
        string dir = Path.Combine(root, "pills"), course = Path.Combine(dir, "Course pictures");
        Directory.CreateDirectory(course); File.WriteAllText(Path.Combine(course, "notes.txt"), "made up");
        var before = TreeSnapshot(course);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        List<string> Rows(ToolStrip m) => m.Items.OfType<ToolStripMenuItem>().Select(x => x.Text).ToList();
        void Press(ToolStrip m, string row) { using (m) m.Items.OfType<ToolStripMenuItem>().First(x => x.Text == row).PerformClick(); Application.DoEvents(); }
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        try
        {
            w.Show(); w.ClientSize = new Size(1200, 720); w.ShowPageForTest(3); Application.DoEvents();
            FlatBtn Pill(string name) => w.GalleryChipsForTest.First(c => c.Text == name);
            List<string> Row() => w.GalleryChipsForTest.Where(c => c.Visible).Select(c => c.Text).ToList();
            var all = Row();
            Check(!w.MoreChipForTest.Visible && w.PlusChipForTest.Visible && w.PlusChipForTest.Left > w.GalleryChipsForTest.Where(c => c.Visible).Max(c => c.Right), "pills: nothing hidden means no arrow, and the + ends the row", string.Join(",", all));
            Check(!Rows(w.PillMenu(Pill("Overview"))).Any(x => x.StartsWith("Hide") || x == "Overview"), "pills: Overview can't be hidden");
            Check(!Rows(w.PillMenu(Pill("Overview"))).Contains("Open folder") && Rows(w.PillMenu(Pill("Videos")))[0] == "Open folder" && Paths.Same(w.FolderOfPill("videos"), st.TargetDir(Kind.Videos)) && Paths.Same(w.FolderOfPill("downloads"), st.DownloadDir), "pills: right-click opens the pill's own folder, All has none");
            w.GalleryFilterForTest("videos");
            Press(w.PillMenu(Pill("Videos")), "Hide Videos");
            Check(!Row().Contains("Videos") && w.MoreChipForTest.Visible && w.MoreChipForTest.Text == "" && w.GalleryShowsForTest == "all" && Pill("Overview").Primary, "pills: a hidden pill goes behind the arrow, and hiding the one on show goes back to All", string.Join(",", Row()));
            Press(w.PillMenu(Pill("Overview")), "Audio");
            Check(Rows(w.MoreMenu()).SequenceEqual(new[] { "Videos", "Audio", "Show in the row" }), "pills: the arrow lists what is hidden, in the row's order", string.Join(",", Rows(w.MoreMenu())));
            Press(w.MoreMenu(), "Audio");
            Check(w.GalleryShowsForTest == "audio" && w.MoreChipForTest.Text == "Audio" && w.MoreChipForTest.Primary && !Pill("Overview").Primary && !Row().Contains("Audio"), "pills: picking one there shows it, and the arrow carries its name", w.MoreChipForTest.Text);
            string ini = Path.Combine(dir, "settings.ini"); st.Save(ini); var again = Settings.Load(ini);
            Check(again.HiddenPills.SetEquals(new[] { "videos", "audio" }), "pills: what is hidden is remembered by name", string.Join(",", again.HiddenPills));
            Press(w.PillMenu(null), "Audio"); Press(w.MoreMenu(), "Show Videos in the row");
            Check(Row().SequenceEqual(all) && st.HiddenPills.Count == 0 && !w.MoreChipForTest.Visible, "pills: both come back where they were", string.Join(",", Row()));

            w.ShowFolderInGallery(course); Application.DoEvents();
            var lf = st.Linked.Single();
            Check(Row().Last() == "Course pictures" && Pill("Course pictures").Primary && w.GalleryShowsForTest == lf.ChipKey && !st.OrganiseIds.Contains(lf.Id), "pills: the + adds a look-only folder and shows it", string.Join(",", Row()));
            w.GalleryFilterForTest("all"); w.ShowFolderInGallery(course); Application.DoEvents();
            Check(st.Linked.Count == 1 && w.GalleryShowsForTest == lf.ChipKey && (w.GallerySaidForTest ?? "").Contains("already here"), "pills: the same folder again is not added twice", w.GallerySaidForTest);
            // a folder inside the one he wants is linked already: the folder box hands that one back, and the one around it is offered
            string asked = null; w.AroundForTest = f => { asked = f; return true; };
            Check(w.LinkAround(course) && Path.GetFileName(asked) == "pills" && st.Linked.Count == 2 && new[] { "pills", "Course pictures" }.All(n => Row().Contains(n) || w.BehindForTest.Any(c => c.Text == n)), "pills: the folder around a linked one can be linked, and both keep a pill (in the row or behind the arrow)", asked + " | " + string.Join(",", Row()));
            w.RemoveLinkedFolder(st.Linked[1]); Application.DoEvents();
            Check(!w.LinkAround(Path.Combine(dir, "Files")), "pills: a folder that isn't linked yet is just linked, with no question");
            Press(w.PillMenu(Pill("Course pictures")), "Hide Course pictures");
            w.ShowFolderInGallery(course); Application.DoEvents();
            Check(Row().Contains("Course pictures") && st.HiddenPills.Count == 0, "pills: adding a hidden folder again brings it back into the row");
            lf.Name = "A folder with a really long name that takes a lot of room"; w.LinkedFoldersChangedForTest();
            w.ClientSize = new Size(10, 10); Application.DoEvents();
            int page = w.PlusChipForTest.Parent.ClientSize.Width;
            Check(w.BehindForTest.Any(c => c.Text == lf.Name) && w.MoreChipForTest.Text == lf.Name && w.PlusChipForTest.Right <= page && w.MoreChipForTest.Right < w.PlusChipForTest.Left, "pills: in a small window the arrow takes what doesn't fit", w.MoreChipForTest.Bounds + " " + w.PlusChipForTest.Bounds + " of " + page);
            Press(w.PillMenu(w.GalleryChipsForTest.Last()), "Remove from Gallery");
            Check(st.Linked.Count == 0 && w.GalleryShowsForTest == "all" && TreeSnapshot(course) == before, "pills: taking the folder off leaves its files alone");
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    // Details, List, Tiles and Large icons on each pill: remembered, everything in its place, and picking still works
    static void GalleryViewTests()
    {
        string dir = Path.Combine(root, "views"), share = Path.Combine(dir, "Share");
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        Directory.CreateDirectory(Path.Combine(share, "Holiday")); Directory.CreateDirectory(st.TargetDir(Kind.Images));
        for (int i = 0; i < 14; i++) using (var b = new Bitmap(60 + 20 * (i % 4), 60)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.FromArgb(40 + 12 * i, 90, 160)); b.Save(Path.Combine(i < 7 ? st.TargetDir(Kind.Images) : i < 11 ? share : Path.Combine(share, "Holiday"), "Picture " + i + ".png")); }
        File.WriteAllText(Path.Combine(share, "A plan with a rather long name that has to end in dots somewhere.pdf"), "made up");
        st.Linked.Add(new LinkedFolder { Id = "bbbb2222", Name = "Share", Path = share });
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        try
        {
            w.Show(); w.ClientSize = new Size(1100, 720); w.ShowPageForTest(3); Application.DoEvents();
            var v = w.GalleryForTest;
            bool Sized() { using (var m = w.ViewMenuForTest()) return m.Items.Cast<ToolStripItem>().Any(i => i is SliderStrip); }
            w.GalleryFilterForTest("images");
            Check(v.View == RowView.Icons && Sized() && v.Shown.Count == 7, "gallery views: a pill starts as cards");
            v.Pick(v.Shown[3].Path); string held = v.Shown[3].Path;
            w.SetGalleryView(RowView.Details);
            Check(v.Picked.Single().Path == held && !Sized(), "gallery views: changing the view keeps what is picked, and the size slider goes with the cards");
            w.GalleryFilterForTest("link:bbbb2222");
            Check(v.View == RowView.Details, "gallery views: the view stays when switching pills");
            w.SetGalleryView(RowView.List); w.GalleryFilterForTest("images");
            Check(v.View == RowView.List, "gallery views: changed on one pill, the same on the others", v.View.ToString());
            string ini = Path.Combine(dir, "settings.ini"); st.Save(ini); var again = Settings.Load(ini);
            Check(ListViews.Get(again, "gallery") == RowView.List && ListViews.Get(again, "downloads") == RowView.Details, "gallery views: remembered in the settings file", again.Views);
            var wrong = new List<string>();
            foreach (var pill in new[] { "images", "link:bbbb2222" })
                foreach (var view in ListViews.All)
                    foreach (int wide in new[] { 1100, 760 })
                    {
                        w.GalleryFilterForTest(pill); w.SetGalleryView(view); w.ClientSize = new Size(wide, 720); Application.DoEvents();
                        var at = Enumerable.Range(0, v.Shown.Count).Select(i => v.CellRectForTest(i)).Where(r => r.Width > 0).ToList();
                        string what = pill + " " + view + " " + wide + ": ";
                        for (int i = 0; i < at.Count; i++)
                        {
                            if (at[i].Right > v.Width) wrong.Add(what + "past the edge");
                            for (int j = i + 1; j < at.Count; j++) if (at[i].IntersectsWith(at[j])) wrong.Add(what + i + " on " + j);
                        }
                        for (int i = 0; i < v.Shown.Count; i++) { var r = v.CellRectForTest(i); if (r.Width > 0) foreach (var part in new[] { v.BinForTest(i), v.TickForTest(i) }) if (!r.Contains(part)) wrong.Add(what + "a button outside its place"); }
                        if (view != RowView.Icons && at.Any(r => r.Width < 200)) wrong.Add(what + "too narrow");
                        using (var b = new Bitmap(v.Width, v.Height)) { v.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); Application.DoEvents(); System.Threading.Thread.Sleep(60); Application.DoEvents(); v.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); }
                    }
            Check(wrong.Count == 0, "gallery views: nothing overlaps or leaves its row, in every view and at two widths", string.Join("; ", wrong.Distinct().Take(8)));
            w.GalleryFilterForTest("images"); w.SetGalleryView(RowView.Details); v.ClearPicked(); v.Pick(v.Shown[0].Path);
            var press = typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            press.Invoke(v, new object[] { new KeyEventArgs(System.Windows.Forms.Keys.Down) }); press.Invoke(v, new object[] { new KeyEventArgs(System.Windows.Forms.Keys.Down | System.Windows.Forms.Keys.Shift) });
            Check(v.Picked.Select(x => x.Path).SequenceEqual(new[] { v.Shown[1].Path, v.Shown[2].Path }), "gallery views: the arrow keys and Shift walk down the rows", string.Join(",", v.Picked.Select(x => Path.GetFileName(x.Path))));
            Check(GalleryView.About(v.Shown[0]).StartsWith("PNG \u00b7 ") && GalleryView.About(new GalleryItem { Folder = true, Count = 1, Path = "x" }) == "1 item", "gallery views: a row says the type and size", GalleryView.About(v.Shown[0]));
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    // the folder path over the Gallery: names apart, whole, and folded in the middle when there is no room. No folder is touched.
    static void CrumbTests() => CrumbTests("");
    static void CrumbTests(string look)
    {
        var wrong = new List<string>();
        foreach (float k in new[] { 1f, 1.15f, 1.3f, 1.5f, 2f })
            using (var c = new GalleryCrumbs(k) { Size = new Size((int)(700 * k), (int)(36 * k)) })
            {
                void Look(string what, string dir, int width, params string[] want)
                {
                    c.Width = (int)(width * k); c.FoldersForTest = dir.Split('/'); c.Show("C:\\Demo\\Uni", "Uni", "C:\\Demo\\Uni");
                    var p = c.PartsForTest;
                    if (want.Length > 0 && !p.Select(x => x.text).SequenceEqual(want)) wrong.Add(k + " " + what + ": " + string.Join(" > ", p.Select(x => x.text)));
                    for (int i = 0; i < p.Count; i++)
                    {
                        // the same room left and right of the words
                        int slack = p[i].at.Width - Ux.Wide(p[i].text, c.FontForTest, Ux.L);
                        if (i < p.Count - 1 && (slack < 2 * (int)(6 * k) - 1 || slack > 16 * k)) wrong.Add(k + " " + what + ": " + p[i].text + " has " + slack + " of room");
                        if (i > 0 && p[i].at.X - p[i - 1].at.Right < (int)(15 * k)) wrong.Add(k + " " + what + ": no room for the arrow after " + p[i - 1].text);
                        if (c.Width > 60 * k && (i < p.Count - 1 || p[i].at.Right < c.Width) && Ux.Wide(p[i].text, c.FontForTest, Ux.L) > p[i].at.Width - (int)(8 * k)) wrong.Add(k + " " + what + ": " + p[i].text + " is cut");
                        if (p[i].at.Right > c.Width + 1 && c.Width > 60 * k) wrong.Add(k + " " + what + ": " + p[i].text + " runs off the end");
                    }
                }
                string deep = "Spring/Baking basics/Final";
                Look("short", deep, 700, "Uni", "Spring", "Baking basics", "Final");
                Look("tiny", deep, 40);
                // a fifth less than it needs: the middle goes, both ends stay
                foreach (var path in new[] { deep, "Spring of the second year/Baking basics and pastry/Old recipes with pictures/Final" })
                {
                    Look("whole", path, 3000);
                    Look("folded", path, (int)(c.PartsForTest.Last().at.Right * .8f / k));
                    var l = c.PartsForTest.Select(x => x.text).ToList();
                    if (l.First() != "Uni" || !l.Contains("\u2026") || l.Last() != "Final") wrong.Add(k + " folded: " + string.Join(" > ", l));
                }
            }
        Check(wrong.Count == 0, look + "gallery path: names stand apart with room for the arrow, at every size, and a long one folds in the middle", string.Join("; ", wrong));
    }

    // Back and Forward over pages, pills, a drive's map and Settings; then undo and redo. Made-up files only.
    static void TrailTests()
    {
        string dir = Path.Combine(root, "trail"), a = Path.Combine(dir, "A"), b = Path.Combine(dir, "B");
        Directory.CreateDirectory(a); Directory.CreateDirectory(b);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        try
        {
            w.Show(); w.ClientSize = new Size(1100, 700); w.ShowPageForTest(0); Application.DoEvents();
            string At() { Application.DoEvents(); return w.WhereForTest; }
            string home = At();
            Check(!w.Browse(-1) && !w.Browse(1) && At() == home, "back: nowhere to go does nothing");
            w.ShowPageForTest(8); string history = At();
            w.ShowPageForTest(3); w.PickPillForTest("videos"); string videos = At();
            w.ShowPageForTest(9); w.SelectSectionForTest("downloads"); string dls = At();
            w.SelectSectionForTest("appearance"); string looks = At();
            Check(w.Browse(-1) && At() == dls && w.Browse(-1), "back: one press goes back one Settings section", At());
            w.Browse(-1);
            Check(At() == videos, "back: then to the Gallery, on the pill he left", At() + " wanted " + videos);
            w.Browse(1); w.Browse(1); w.Browse(1);
            Check(At() == looks && !w.Browse(1), "forward: returns where back left, and stops at the end", At());
            while (w.Browse(-1)) { }
            Check(At() == home, "back: all the way home", At());
            Check(w.Browse(1) && At() == history, "forward: History again");
            w.ShowPageForTest(6);
            Check(!w.Browse(1), "forward: going somewhere new ends what was ahead");

            var tree = new DiskNode { Name = "C:\\", Size = 9 << 20 }; var users = new DiskNode { Name = "Users", Size = 8 << 20, Parent = tree }; var videosDir = new DiskNode { Name = "Videos", Size = 7 << 20, Parent = users };
            tree.Kids.Add(users); users.Kids.Add(videosDir);
            w.ShowPageForTest(4); w.OpenDrive("C:\\"); w.PickDriveTab(4); w.MapForTest.SetTree(tree);
            w.MapForTest.GoForTest("Users"); w.MapForTest.GoForTest("Videos");
            Check(w.Browse(-1) && w.MapForTest.NodeForTest.Name == "Users" && w.Browse(-1) && w.MapForTest.NodeForTest.Parent == null, "back: out of the space map's folders one at a time", w.MapForTest.NodeForTest.Name);
            Check(w.Browse(-1) && w.Browse(-1) && !w.StatsDriveOpenForTest, "back: then off the drive, to Stats", At());
            Check(w.Browse(1) && w.StatsDriveOpenForTest, "forward: into the drive again", At());

            // the buttons themselves, over a control inside the window: a press steps, its release only gets swallowed
            string was = At();
            Check(w.SideButtonForTest(w.PageForTest(4).Handle, 1) && w.SideButtonForTest(w.PageForTest(4).Handle, 1, 0x020C) && At() != was, "side buttons: the near one goes back once", At());
            Check(w.SideButtonForTest(w.PageForTest(4).Handle, 2) && At() == was, "side buttons: the far one goes forward", At());
            using (var other = new Form()) Check(!w.SideButtonForTest(other.Handle, 1) && At() == was, "side buttons: another window's press is left alone");

            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;   // file jobs know only Windows paths
            // undo and redo
            string f = Path.Combine(a, "one.txt"), g = Path.Combine(b, "one.txt");
            File.WriteAllText(f, "made up"); w.Ops.Move(new[] { f }, b);
            Check(File.Exists(g) && w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z) && File.Exists(f) && !File.Exists(g), "undo: Ctrl+Z takes back the last move", w.UndoBarForTest?.TextForTest ?? w.FlashedForTest ?? "");
            Check(w.UndoBarForTest.TextForTest.Contains("one.txt") && w.UndoBarForTest.PressTextForTest == "Redo", "undo: it says what it took back, with Redo beside it", w.UndoBarForTest.TextForTest);
            Check(w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Y) && File.Exists(g) && !File.Exists(f), "redo: Ctrl+Y does it again", w.UndoBarForTest.TextForTest);
            w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z);
            File.WriteAllText(f, "another file with that name, longer");
            w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Y);
            Check(File.Exists(f) && !File.Exists(g) && w.FlashedForTest.Contains("changed"), "redo: a file that changed since is left alone", w.FlashedForTest);
            w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Y);
            Check(w.FlashedForTest == "Nothing to redo", "redo: then there is nothing left to redo", w.FlashedForTest);

            // a copy: binned by undo only while it is still the copy
            var binned = new List<string>(); w.Ops.Recycler = p => { binned.Add(p); File.Delete(p); return true; };
            w.Ops.Copy(new[] { f }, b);
            File.WriteAllText(g, "he wrote something new here");
            w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z);
            Check(File.Exists(g) && binned.Count == 0 && w.FlashedForTest.Contains("changed"), "undo: a copy he has changed since is not binned", w.FlashedForTest);
            File.Delete(g); w.Ops.Copy(new[] { f }, b); w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z);
            Check(!File.Exists(g) && binned.Count == 1, "undo: an untouched copy goes to the bin");
            w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Y);
            Check(File.Exists(g) && File.Exists(f), "redo: and the copy is made again");
            w.Ops.Rename(f, "two.txt");
            w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z); w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z);
            w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Y); w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Y);
            Check(File.Exists(Path.Combine(a, "two.txt")) && File.Exists(g), "undo twice, redo twice: both steps are back, in order", string.Join(", ", Directory.GetFiles(dir, "*.txt", SearchOption.AllDirectories).Select(Path.GetFileName)));
            string two = Path.Combine(a, "two.txt"), moved = Path.Combine(b, "two.txt");
            w.Ops.Move(new[] { two }, b); File.Delete(moved);
            System.Threading.Thread.Sleep(2500);
            File.WriteAllText(moved, "a different file that took its name"); File.SetCreationTimeUtc(moved, DateTime.UtcNow);
            w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z);
            Check(File.Exists(moved) && !File.Exists(two), "undo: another file that took the name later is not moved", w.FlashedForTest ?? "");

            // typing keeps its own undo
            w.ShowPageForTest(1); w.DownloadSearchForTest.Focus(); Application.DoEvents();
            Check(!w.DownloadSearchForTest.Focused || !w.TrailKeyForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z), "undo: a text box keeps its own Ctrl+Z");
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    // After its size changes the window comes to rest: nothing is laid out again while the size stays the same. A drive's page
    // on Stats kept making its scroll bar come and go, and the window shook until it was closed.
    static void RestTests()
    {
        string dir = Path.Combine(root, "rest");
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        for (int i = 0; i < 12; i++) st.Rules.Add(new Rule { BySite = true, Pattern = "site" + i + ".example", Kind = Kind.Images });
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        var wrong = new List<string>(); int sizes = 0;
        try
        {
            w.Show(); Application.DoEvents();
            var tree = new DiskNode { Name = "C:\\", Size = 9 << 20 }; tree.Kids.Add(new DiskNode { Name = "Users", Size = 8 << 20, Parent = tree });
            void Sweep(string what)
            {
                foreach (var z in new[] { new Size(1180, 860), new Size(1100, 700), new Size(1101, 1000), new Size(1500, 560), new Size(900, 980), new Size(899, 979), new Size(1300, 1010), new Size(1280, 640), new Size(1500, 1010), new Size(820, 560) })
                {
                    int before = OverlayScroll.SyncsForTest; OverlayScroll.StopForTest = before + 400;
                    w.ClientSize = z; sizes++;
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(2); }
                    int at = OverlayScroll.SyncsForTest, moved = 0;
                    LayoutEventHandler count = (o, e) => moved++;
                    var pages = AllControls(w).OfType<Panel>().Where(p => p.Visible).ToList();
                    foreach (var p in pages) p.Layout += count;
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(2); }
                    foreach (var p in pages) p.Layout -= count;
                    OverlayScroll.StopForTest = int.MaxValue;
                    if (at - before > 390 || OverlayScroll.SyncsForTest != at || moved > 0) wrong.Add(what + " at " + z.Width + " x " + z.Height + ": " + (OverlayScroll.SyncsForTest - before) + " placings, " + moved + " layouts at rest");
                }
            }
            foreach (int page in new[] { 0, 1, 2, 3, 4, 6, 7, 8, 9 }) { w.ShowPageForTest(page); Sweep("page " + page); }
            foreach (var key in new[] { "appearance", "gallery", "downloads" }) { w.ShowPageForTest(9); w.SelectSectionForTest(key); Sweep("Settings " + key); }
            w.ShowPageForTest(4); w.OpenDrive("C:\\");
            for (int tab = 0; tab < 5; tab++) { w.PickDriveTab(tab); if (tab == 4) w.MapForTest.SetTree(tree); Sweep("drive tab " + tab); }
            Check(wrong.Count == 0, "resize: every page comes to rest once the size stands still (" + sizes + " sizes)", string.Join("; ", wrong.Take(12)) + (wrong.Count > 12 ? " and " + (wrong.Count - 12) + " more" : ""));

            // text size: built again at the same place
            w.ClientSize = new Size(1300, 900); w.PickDriveTab(4); w.MapForTest.SetTree(tree); w.MapForTest.GoForTest("Users");
            string At() { Application.DoEvents(); return w.WhereForTest; }
            string was = At();
            var moves = new List<string>();
            foreach (int zoom in new[] { 115, 150, 130, 100 }) { w.SetZoom(zoom); if (At() != was || !w.StatsDriveOpenForTest) moves.Add(zoom + "%: " + At()); }
            Check(moves.Count == 0 && w.MapForTest.NodeForTest?.Name == "Users", "text size: Look inside stays open, on its tab and folder", was + " | " + string.Join("; ", moves));
            Check(w.Browse(-1) && w.MapForTest.NodeForTest.Parent == null, "text size: and Back still knows the way");
            w.ShowPageForTest(9); w.SelectSectionForTest("downloads"); was = At(); w.SetZoom(130);
            Check(At() == was, "text size: Settings stays on its section", At());
            w.ShowPageForTest(2); var folders = (Panel)w.PageForTest(2); folders.AutoScrollPosition = new Point(0, 9999); Application.DoEvents();
            Check(-folders.AutoScrollPosition.Y > 0, "text size: (Folders is scrolled)");
            w.SetZoom(150); Application.DoEvents(); folders = (Panel)w.PageForTest(2);
            Check(-folders.AutoScrollPosition.Y > 0, "text size: Folders stays scrolled down", "" + folders.AutoScrollPosition);
            w.ShowPageForTest(1); w.DownloadSearchForTest.Text = "ubuntu"; w.SetZoom(100); Application.DoEvents();
            Check(w.DownloadSearchForTest.Text == "ubuntu", "text size: what is typed in a find box stays");
        }
        finally { OverlayScroll.StopForTest = int.MaxValue; try { w.Close(); w.Dispose(); } catch { } }
    }
}
