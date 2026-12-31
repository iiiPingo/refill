using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// files dragged onto Gallery pills, and what he may do himself in a folder Refill only shows
static partial class Test
{
    static void PillDropTests()
    {
        string dir = Path.Combine(root, "pilldrop"), course = Path.Combine(dir, "Course pictures"), outside = Path.Combine(dir, "from explorer");
        Directory.CreateDirectory(course); Directory.CreateDirectory(outside);
        string Picture(string folder, string name) { string p = Path.Combine(folder, name); using (var b = new Bitmap(60, 40)) b.Save(p, ImageFormat.Png); return p; }
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), DlFolder = Path.Combine(dir, "Downloads"), WatchDownloads = false };
        Directory.CreateDirectory(st.DownloadDir);
        var hist = new History(Path.Combine(dir, "h.log"));
        var w = new MainWindow(st, hist, new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
        try
        {
            w.Show(); w.ClientSize = new Size(1300, 760); w.ShowPageForTest(3); Pump(100);
            w.ShowFolderInGallery(course); Pump(200);
            var lf = st.Linked.Single(); w.GalleryFilterForTest("all"); Pump(100);
            FlatBtn Pill(string name) => w.GalleryChipsForTest.FirstOrDefault(c => c.Text == name) ?? throw new Exception("no pill " + name + " in " + string.Join(",", w.GalleryChipsForTest.Select(c => c.Text)));
            Point On(Control c) => c.PointToScreen(new Point(c.Width / 2, c.Height / 2));
            DataObject Files(params string[] f) => new DataObject(DataFormats.FileDrop, f);

            // ---- what lights and what dims
            string a = Picture(outside, "Holiday 12.png");
            var effect = w.PillDragForTest(Files(a), On(Pill("Logos & Icons")), false);
            Check(effect == DragDropEffects.Move && w.PillSayForTest == "Move to Logos & Icons", "pill drop: over a pill it says where the files go", effect + " " + w.PillSayForTest);
            Check(Pill("Logos & Icons").Offer == 3 && Pill("Images").Offer == 1 && Pill("PFPs").Offer == 1 && Pill("Course pictures").Offer == 1 && Pill("Overview").Offer == 2 && Pill("Videos").Offer == 2 && Pill("Audio").Offer == 2 && Pill("Downloads").Offer == 2,
                "pill drop: pills that can take them light up, the others dim", string.Join(",", w.GalleryChipsForTest.Where(c => c.Visible).Select(c => c.Text + "=" + c.Offer)));
            foreach (var (pill, why) in new[] { ("Overview", "Overview isn't a folder"), ("Videos", "Videos only"), ("Audio", "Audio only"), ("Downloads", "Nothing is moved into Downloads") })
            {
                effect = w.PillDragForTest(Files(a), On(Pill(pill)), false);
                Check(effect == DragDropEffects.None && w.PillSayForTest == why, "pill drop: " + pill + " refuses a picture and says why", effect + " " + w.PillSayForTest);
            }
            w.GalleryFilterForTest("logos"); Pump(100);
            w.PillDragForTest(Files(a), On(Pill("Logos & Icons")), false);
            Check(Pill("Logos & Icons").Offer == 2 && w.PillSayForTest == "They're here already", "pill drop: its own pill takes nothing", w.PillSayForTest);
            w.GalleryFilterForTest("all"); Pump(100);

            // ---- a drop moves, records the correction, and offers Undo and Always
            w.PillDragForTest(Files(a), On(Pill("Logos & Icons")), true); Pump(100);
            string moved = Path.Combine(st.TargetDir(Kind.Logos), "Holiday 12.png");
            var rec = hist.Everything.LastOrDefault();
            Check(!File.Exists(a) && File.Exists(moved) && rec.Kind == Kind.Logos && rec.Reason == "you moved it here", "pill drop: moved, and History says you moved it to Logos", rec?.Kind + " " + rec?.Reason);
            Check(Pill("Logos & Icons").Offer == 0 && Pill("Overview").Offer == 0, "pill drop: the pills go back to normal");
            var note = w.MoveNoteForTest;
            Check(note != null && note.TextForTest == "Moved 1 item to Logos & Icons" && note.UndoForTest && note.AlwaysForTest, "pill drop: a note with Undo and Always", note?.TextForTest);
            note.PressForTest("always"); Pump(50);
            Check(st.Rules.Count == 1 && st.Rules[0].Kind == Kind.Logos && note.TextForTest.StartsWith("Files named like") && !note.AlwaysForTest, "pill drop: Always adds one rule, no dialog", note.TextForTest);
            note.PressForTest("undo"); Pump(100);
            Check(File.Exists(a) && !File.Exists(moved) && st.Rules.Count == 0, "pill drop: Undo puts it back and takes the rule away again", st.Rules.Count.ToString());

            // ---- Ctrl copies
            effect = w.PillDragForTest(Files(a), On(Pill("Images")), false, true);
            Check(effect == DragDropEffects.Copy && w.PillSayForTest == "Copy to Images", "pill drop: Ctrl copies", effect + " " + w.PillSayForTest);
            w.PillDragForTest(Files(a), On(Pill("Images")), true, true); Pump(100);
            Check(File.Exists(a) && File.Exists(Path.Combine(st.TargetDir(Kind.Images), "Holiday 12.png")) && !w.MoveNoteForTest.AlwaysForTest, "pill drop: a copy leaves the file, with no Always");

            // ---- the folder Refill only shows: into it and out of it, by hand
            string b = Picture(outside, "b.png");
            w.PillDragForTest(Files(b), On(Pill("Course pictures")), true); Pump(100);
            string inCourse = Path.Combine(course, "b.png");
            Check(!File.Exists(b) && File.Exists(inCourse), "pill drop: a shown folder takes what you drop on it");
            w.PillDragForTest(Files(inCourse), On(Pill("PFPs")), true); Pump(100);
            Check(!File.Exists(inCourse) && File.Exists(Path.Combine(st.TargetDir(Kind.PFPs), "b.png")), "pill drop: and lets you move files out of it");
            w.MoveNoteForTest.PressForTest("undo"); Pump(100);
            Check(File.Exists(inCourse), "pill drop: Undo puts it back into the shown folder");
            var ops = new FileOps(new Engine(st, hist, new Snapshot(Path.Combine(dir, "s2.txt"))));
            Check(ops.MayChange(inCourse, out _) && ops.RefillLeaves(inCourse, out var refill) && refill.StartsWith("Refill won't sort in"), "shown folder: you may change what is in it, Refill itself may not");
            var renamed = ops.Rename(inCourse, "c.png");
            Check(renamed.Ok && ops.Undo(renamed.Batch).Ok && File.Exists(inCourse), "shown folder: rename, with Undo", string.Join(";", renamed.Errors));
            var away = ops.Move(new[] { inCourse }, outside);
            Check(away.Ok && ops.Undo(away.Batch).Ok && File.Exists(inCourse), "shown folder: move away, with Undo", string.Join(";", away.Errors));
            var binned = ops.Recycle(new[] { inCourse });
            Check(binned.Errors.Count == 1 && File.Exists(inCourse), "shown folder: Refill itself bins nothing there");
            var organised = Organise.Apply(ops, new[] { new PlanStep { From = inCourse, Folder = outside } });
            Check(organised.Paths.Count == 0 && File.Exists(inCourse), "shown folder: organising leaves it alone");

            // ---- a file that may not be moved says so, and can still be copied
            string kept = Picture(outside, "keep me.png"); st.NeverTouch.Add("keep me.png");
            effect = w.PillDragForTest(Files(kept), On(Pill("Logos & Icons")), false);
            Check(effect == DragDropEffects.None && w.PillSayForTest.Contains("never-touch") && w.PillSayForTest.EndsWith("Ctrl copies."), "pill drop: never-touch keeps its rule", w.PillSayForTest);

            // ---- held over the arrow, what is behind it opens and takes drops
            st.HiddenPills.Add("videos"); w.RefreshGalleryForTest(); Pump(100);
            string clip = Path.Combine(outside, "clip.mp4"); File.WriteAllText(clip, "made up");
            var more = w.MoreChipForTest;
            w.PillDragForTest(Files(clip), On(more), false);
            Check(more.Visible && w.ShelfForTest == null && more.Offer == 3, "pill drop: the arrow lights when something behind it can take them", more.Visible + " " + more.Offer);
            for (int i = 0; i < 7; i++) { Pump(100); w.PillDragForTest(Files(clip), On(more), false); }
            var shelf = w.ShelfForTest;
            Check(shelf != null && shelf.KeysForTest.SequenceEqual(new[] { "videos" }), "pill drop: held over the arrow, the hidden pills open", shelf == null ? "none" : string.Join(",", shelf.KeysForTest));
            var there = shelf.PointToScreen(shelf.MiddleForTest("videos"));
            effect = w.PillDragForTest(Files(clip), there, false);
            Check(effect == DragDropEffects.Move && w.PillSayForTest == "Move to Videos", "pill drop: a pill in the opened list takes it", w.PillSayForTest);
            w.PillDragForTest(Files(clip), there, true); Pump(100);
            Check(File.Exists(Path.Combine(st.TargetDir(Kind.Videos), "clip.mp4")) && w.ShelfForTest == null, "pill drop: dropped there, moved, and the list closes");
        }
        finally { w.Dispose(); }
    }
}
