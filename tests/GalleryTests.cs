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

        // ---- what may change: a linked folder is look only until its switch is on
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files") };
        st.Linked.Add(new LinkedFolder { Id = "uni001", Path = uni, Name = "Uni" });
        string plan = Path.Combine(uni, "plan.txt");
        Check(!FileActions.CanAdd(st, null, course, out _) && !FileActions.CanChange(st, null, plan, out _) && !FileActions.CanChange(st, null, dir, out _), "gallery: a linked folder, and a folder holding it, can't be changed");
        FileActions.Organise = f => true;
        Check(FileActions.CanAdd(st, null, course, out _) && FileActions.CanChange(st, null, plan, out _) && !FileActions.CanChange(st, null, uni, out _), "gallery: with the switch on it can, the linked folder itself still stays put");
        FileActions.Organise = _ => false;

        // ---- clipboard: cut keeps its meaning
        var cut = FileActions.Data(new[] { plan }, true);
        var copy = FileActions.Data(new[] { plan }, false);
        Check(FileActions.IsCut(cut) && !FileActions.IsCut(copy) && FileActions.FilesOn(copy).SequenceEqual(new[] { plan }), "gallery: copy and cut go on the clipboard as Explorer packs them");

        // ---- copy and move never write over anything, and undo
        var hist = new History(Path.Combine(dir, "h.log"));
        var engine = new Engine(st, hist, new Snapshot(Path.Combine(dir, "s.txt")));
        string from = Path.Combine(dir, "From"); Directory.CreateDirectory(from);
        string a = Path.Combine(from, "a.txt"); File.WriteAllText(a, "new");
        File.WriteAllText(Path.Combine(other, "a.txt"), "old");
        FileActions.Forget();
        var copied = FileActions.Put(engine, new[] { a }, other, false);
        Check(copied.Count == 1 && File.Exists(a) && File.ReadAllText(Path.Combine(other, "a.txt")) == "old" && File.ReadAllText(Path.Combine(other, "a (2).txt")) == "new", "gallery: a taken name keeps both");
        var moved = FileActions.Put(engine, new[] { a }, other, true);
        Check(moved.Count == 1 && !File.Exists(a) && File.Exists(Path.Combine(other, "a (3).txt")), "gallery: a move takes the next free name");
        var undone = FileActions.Undo(engine);
        Check(undone.Count == 1 && File.ReadAllText(a) == "new" && !File.Exists(Path.Combine(other, "a (3).txt")), "gallery: Ctrl+Z puts a move back", string.Join(";", undone.Errors));
        Check(FileActions.Put(engine, new[] { from }, Path.Combine(from), false).Errors.Count == 1, "gallery: a folder can't be copied into itself");
        var tree = FileActions.Put(engine, new[] { uni }, other, false);
        Check(tree.Count == 1 && File.Exists(Path.Combine(other, "Uni", "CSCI 232", "Labs", "lab.java")) && !Directory.Exists(Path.Combine(other, "Uni" + Mover.PartialSuffix)), "gallery: a whole folder copies", string.Join(";", tree.Errors));
        FileActions.Forget();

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
            Check(w.GallerySaidForTest == FileActions.LookOnly && File.Exists(a) && !File.Exists(Path.Combine(course, "a.txt")), "gallery: paste into a look-only folder is refused");
            view.ClearPicked(); view.Pick(Path.Combine(course, "lecture2.pdf"));
            w.GalleryActForTest("cut");
            w.GalleryActForTest("delete");
            Check(w.GallerySaidForTest == FileActions.LookOnly && File.Exists(Path.Combine(course, "lecture2.pdf")), "gallery: and so are cut and delete");
            w.GalleryActForTest("up");
            Check(w.GalleryDirForTest != null && Paths.Same(w.GalleryDirForTest, uni), "gallery: Backspace goes up", w.GalleryDirForTest);
            Check(TreeSnapshot(uni) == before, "gallery: nothing in the linked folder changed");
            FileActions.Organise = f => true;
            w.GalleryActForTest("paste");
            Check(File.Exists(Path.Combine(uni, "a.txt")) && !File.Exists(a), "gallery: with the switch on, cut and paste moves it in", w.GallerySaidForTest);
            w.GalleryActForTest("undo");
            Check(File.Exists(a) && !File.Exists(Path.Combine(uni, "a.txt")), "gallery: and Ctrl+Z takes it back out");
        }
        finally { FileActions.Organise = _ => false; FileActions.Forget(); try { w.Close(); w.Dispose(); } catch { } }
    }
}
