using System;
using System.Collections.Generic;
using System.IO;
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

        var req = new QuickLookRequest { Index = 1, Compare = true, Converter = true, Parent = 7, Scale = 1.5f };
        req.Files.Add((plan, false)); req.Files.Add((a, true));
        var back = QuickLookRequest.Unpack(req.Pack());
        Check(back.Index == 1 && back.Compare && back.Converter && back.Parent == 7 && back.Scale == 1.5f && back.Files.SequenceEqual(req.Files), "gallery: the quick look list survives the trip to its process");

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
            Check(w.LookForTest != null && w.LookForTest.Compare && w.LookForTest.Files.Count == 2 && w.LookForTest.Files.All(f => !f.canChange), "gallery: two picked and Space compares them, look only");
            w.GalleryClipboardForTest = FileActions.Data(new[] { a }, true);
            w.GalleryActForTest("paste");
            Check((w.GallerySaidForTest ?? "").Contains("look only") && File.Exists(a) && !File.Exists(Path.Combine(course, "a.txt")), "gallery: paste into a look-only folder is refused");
            view.ClearPicked(); view.Pick(Path.Combine(course, "lecture2.pdf"));
            w.GalleryActForTest("cut");
            w.GalleryActForTest("delete");
            Check((w.GallerySaidForTest ?? "").Contains("look only") && File.Exists(Path.Combine(course, "lecture2.pdf")), "gallery: and so are cut and delete");
            w.GalleryActForTest("up");
            Check(w.GalleryDirForTest != null && Paths.Same(w.GalleryDirForTest, uni), "gallery: Backspace goes up", w.GalleryDirForTest);
            Check(TreeSnapshot(uni) == before, "gallery: nothing in the linked folder changed");
            wst.OrganiseIds.Add(wst.Linked[0].Id);
            w.GalleryActForTest("paste");
            Check(File.Exists(Path.Combine(uni, "a.txt")) && !File.Exists(a), "gallery: with the switch on, cut and paste moves it in", w.GallerySaidForTest);
            w.GalleryActForTest("undo");
            Check(File.Exists(a) && !File.Exists(Path.Combine(uni, "a.txt")), "gallery: and Ctrl+Z takes it back out");

            // the biggest text in the smallest window with a long folder name: the chips take another row, none is cut
            wst.Linked[0].Name = "My university folder with a very long name";
            w.SetZoom(150);
            w.LinkedFoldersChangedForTest();
            w.ClientSize = new System.Drawing.Size(10, 10); System.Windows.Forms.Application.DoEvents();
            var chips = w.GalleryChipsForTest.Where(c => c.Visible).ToList();
            int page = chips.Count > 0 ? chips[0].Parent.ClientSize.Width : 0;
            var clipped = chips.Where(c => c.Right > page || c.Width < Math.Min(page, w.ChipNameWidthForTest(c) + 12)).Select(c => c.Text + " " + c.Width + "@" + c.Left).ToList();
            Check(chips.Count >= 8 && clipped.Count == 0, "gallery: every chip name is whole in the smallest window", string.Join(", ", clipped) + " of " + chips.Count);
            var view2 = w.GalleryForTest;
            int chipsBottom = chips.Max(c => c.Bottom);
            var over = chips.Where(c => chips.Any(d => d != c && d.Bounds.IntersectsWith(c.Bounds))).Count();
            var tools = view2.Parent.Controls.OfType<Control>().Where(c => c.Visible && !chips.Contains(c) && c != view2 && c.Top >= chips.Min(x => x.Top) && c.Top < view2.Top + 1 && c.Height > 0 && c.Width > 0 && !(c is Label)).ToList();
            Check(chips.Select(c => c.Top).Distinct().Count() > 1 && over == 0 && tools.All(t => t.Top >= chipsBottom) && view2.Top >= chipsBottom, "gallery: a second row of chips pushes the tools and pictures down", "chips to " + chipsBottom + ", pictures at " + view2.Top + ", tools " + string.Join(" ", tools.Select(t => t.GetType().Name + "@" + t.Top)));
            w.ShowPageForTest(1); System.Windows.Forms.Application.DoEvents();
            var find = w.DownloadSearchForTest;
            Check(TextRenderer.MeasureText(Ux.CueOf(find), find.Font).Width <= find.Width, "downloads: the find box's words fit it", Ux.CueOf(find) + " in " + find.Width);
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }
}
