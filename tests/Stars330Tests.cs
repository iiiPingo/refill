using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Refill;

// stars: the list, what it follows, the backup, the side menu and dropping files on a starred folder
static partial class Test
{
    static void Stars330()
    {
        string was = Paths.DataDir;
        try { StarListTests(); StarFollowTests(); StarBackupTests(); StarWindowTests(); }
        finally { Paths.DataDir = was; }
    }

    static string Listed() => string.Join("|", Stars.All().Select(Path.GetFileName));

    static void StarListTests()
    {
        string dir = Path.Combine(root, "stars-list"); Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        string a = Put(dir, "a.txt", "a"), b = Put(dir, "b.txt", "b");
        Check(Stars.All().Count == 0 && !Stars.Is(a), "stars: nothing to start with");
        Stars.Set(new[] { a }, true); Stars.Set(new[] { b, a.ToUpperInvariant() }, true);
        Check(Listed() == "b.txt|a.txt" && Stars.Is(a) && File.ReadAllText(a) == "a", "stars: newest first, once each, the file untouched", Listed());
        using (var m = new ContextMenuStrip())
            Check(m.StarItem(new[] { a, b }, 1f).Text == "Unstar" && m.StarItem(new[] { a, Path.Combine(dir, "c") }, 1f).Text == "Star", "stars: the menu says Unstar only when all picked have one");
        var items = new[] { "notes one.txt", "notes two.txt", "old notes.txt", "other.txt" }.Select(n => new FindItem { Path = Path.Combine(dir, n), Name = n, When = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) }).ToList();
        Func<string> found = () => string.Join("|", FindRank.Run(items, FindQuery.Parse("notes"), null, 9, CancellationToken.None).Select(h => h.Item.Name));
        Stars.Set(new[] { items[1].Path, items[2].Path, items[3].Path }, true);
        Check(found() == "notes two.txt|notes one.txt|old notes.txt", "stars: in search a star settles a near tie, and brings up nothing that doesn't match", found());
        Stars.Set(new[] { items[1].Path, items[2].Path, items[3].Path }, false);
        File.Delete(a);
        Check(Stars.Is(a) && Stars.All().Count == 2, "stars: a missing file keeps its star");
        Stars.Set(new[] { a }, false);
        Check(Listed() == "b.txt", "stars: and it can be taken off", Listed());
        // the window and the watcher write at the same moment
        var writers = Enumerable.Range(0, 2).Select(w => new Thread(() => { for (int i = 0; i < 40; i++) Stars.Set(new[] { Path.Combine(dir, "w" + w + "-" + i) }, true); })).ToList();
        writers.ForEach(t => t.Start()); writers.ForEach(t => t.Join());
        Check(Stars.All().Count == 81, "stars: two writers at once lose none", Stars.All().Count.ToString());
        using (File.Open(Stars.File_, FileMode.Open, FileAccess.Read, FileShare.None)) Stars.Set(new[] { a }, true);
        Check(Stars.All().Count == 81, "stars: a list that can't be read is never written over", Stars.All().Count.ToString());
    }

    static void StarFollowTests()
    {
        string dir = Path.Combine(root, "stars-follow"); Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        var hist = new History(Path.Combine(Paths.DataDir, "h.log"));
        string from = Path.Combine(dir, "dl", "pic.png"), to = Path.Combine(dir, "Images", "pic.png"), back = Path.Combine(dir, "dl", "pic (2).png");
        Stars.Set(new[] { from }, true);
        var m = hist.Plan("1", Kind.Images, from, to, 1, "", "");
        Check(Stars.Is(from), "stars follow: nothing moves before the move is done");
        hist.Done(m.Id);
        Check(Stars.Is(to) && !Stars.Is(from), "stars follow: a move or rename takes the star along", Listed());
        hist.Undone(m.Id, back);
        Check(Stars.Is(back) && !Stars.Is(to), "stars follow: Undo brings it back, to the name the file got", Listed());
        var copy = hist.PlanOp("2", "copy", back, to, 1); hist.Done(copy.Id);
        Check(Stars.Is(back) && !Stars.Is(to), "stars follow: a copy gets no star");

        string folder = Path.Combine(dir, "Course"), inside = Path.Combine(folder, "week 1", "notes.txt"), alike = Path.Combine(dir, "Course 2", "x.txt"), moved = Path.Combine(dir, "School", "Course");
        Stars.Set(new[] { inside, alike, folder }, true);
        var f = hist.Plan("3", Kind.Folders, folder, moved, 0, "", ""); hist.Done(f.Id);
        Check(Stars.Is(moved) && Stars.Is(Path.Combine(moved, "week 1", "notes.txt")) && Stars.Is(alike) && !Stars.Is(folder) && !Stars.Is(inside),
            "stars follow: a folder takes the stars inside it, and only those", string.Join("|", Stars.All()));
        hist.Rebase(Path.Combine(dir, "School"), Path.Combine(dir, "Uni"));
        Check(Stars.Is(Path.Combine(dir, "Uni", "Course", "week 1", "notes.txt")), "stars follow: a type folder that moved");
    }

    static void StarBackupTests()
    {
        string dir = Path.Combine(root, "stars-backup"); Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        File.WriteAllText(Paths.SettingsFile, "theme=oled\n");
        string here = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), old = @"C:\Users\someone-else";
        Stars.Set(new[] { old + @"\Pictures\cat.png", @"D:\kept.txt" }, true);
        string zip = Path.Combine(dir, "b.zip");
        Check(Backup.Save(zip) == null, "stars backup: saved");
        Stars.Set(Stars.All(), false); Stars.Set(new[] { @"D:\other.txt" }, true);
        Check(Backup.Prepare(zip) == null, "stars backup: ready to restore");
        File.WriteAllText(Path.Combine(Paths.DataDir, "restore-pending", "profile.txt"), old);
        Check(Backup.ApplyPending() && Stars.Is(here + @"\Pictures\cat.png") && Stars.Is(@"D:\kept.txt") && Stars.All().Count == 2, "stars backup: they come back, and follow to the new user folder", string.Join("|", Stars.All()));
        // a backup from before stars
        File.Delete(zip); File.Delete(Stars.File_);
        Backup.Save(zip); Stars.Set(new[] { @"D:\other.txt" }, true);
        Check(Backup.Prepare(zip) == null && Backup.ApplyPending() && Stars.Is(@"D:\other.txt"), "stars backup: an older one without stars still restores, and leaves them");
    }

    static void StarWindowTests()
    {
        string dir = Path.Combine(root, "stars-window"), outside = Path.Combine(dir, "from explorer"), course = Path.Combine(dir, "CSCI 211");
        Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        Directory.CreateDirectory(outside); Directory.CreateDirectory(course);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), DlFolder = Path.Combine(dir, "Downloads"), WatchDownloads = false };
        Directory.CreateDirectory(st.DownloadDir);
        var hist = new History(Path.Combine(dir, "h.log"));
        var w = new MainWindow(st, hist, new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
        try
        {
            w.Show(); w.ClientSize = new Size(1300, 760); w.ShowPageForTest(3); Pump(100);
            FlatBtn Chip() => w.GalleryChipsForTest.FirstOrDefault(c => c.Text == "Starred");
            Check(w.StarRows().Count == 0 && (Chip() == null || !Chip().Visible), "stars window: nothing starred, no list and no pill");
            string beach = Put(outside, "Beach.jpg", "not really"), setup = Put(outside, "setup.exe", "x"), gone = Path.Combine(outside, "gone.txt");
            Stars.Set(new[] { course, beach, setup, gone }, true);
            w.RefreshGalleryForTest(); Pump(100);
            var rows = w.StarRows();
            Check(rows.Count == 4 && rows.Take(3).Select(r => r.Path).SequenceEqual(new[] { course, beach, setup }) && rows[3].More && rows[3].Left == 1, "stars window: three show, the rest behind 1 more", rows.Count + " " + string.Join("|", rows.Select(r => r.Path)));
            Check(Chip() != null && Chip().Visible, "stars window: the Gallery has a Starred pill");
            var items = w.GalleryItemsForTest("starred");
            Check(items.Count == 3 && items[0].Folder && !items.Any(i => i.Path == gone), "stars window: the pill lists them, never a deleted one", string.Join("|", items.Select(i => i.Path + (i.Gone ? " (gone)" : ""))));

            Point Mid(Rectangle r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            void Press(Rectangle r) { w.NavMouseForTest(Mid(r), 0); w.NavMouseForTest(Mid(r), 1); w.NavMouseForTest(Mid(r), 2); Pump(50); }
            Press(rows[1].R);
            Check(w.StarOpenedForTest == "look:" + beach && w.LookForTest?.Files[w.LookForTest.Index] == beach, "stars window: a press on a picture opens Quick look", w.StarOpenedForTest);
            Press(rows[2].R);
            Check(w.StarOpenedForTest == "folder:" + setup, "stars window: a press never starts a program", w.StarOpenedForTest);
            Press(rows[3].R);
            rows = w.StarRows();
            Check(rows.Count == 5 && rows[4].More && rows[4].Left == 0, "stars window: 1 more opens the rest, with Less", rows.Count.ToString());
            Press(rows[4].R);
            Check(w.StarRows().Count == 4, "stars window: Less goes back to three");

            // ---- drop on a starred folder
            rows = w.StarRows();
            DataObject Files(params string[] p) => new DataObject(DataFormats.FileDrop, p);
            string a = Put(outside, "a.txt", "a");
            var effect = w.StarDragForTest(Files(a), w.PointToScreen(Mid(rows[0].R)), false);
            Check(effect == DragDropEffects.Move && w.StarDropForTest == course, "stars drop: a starred folder takes it", effect + " " + w.StarDropForTest);
            effect = w.StarDragForTest(Files(a), w.PointToScreen(Mid(rows[1].R)), false);
            Check(effect == DragDropEffects.None && w.StarDropForTest == null, "stars drop: a starred file takes nothing", effect.ToString());
            effect = w.StarDragForTest(Files(course), w.PointToScreen(Mid(rows[0].R)), false);
            Check(effect == DragDropEffects.None, "stars drop: a folder never goes into itself", effect.ToString());
            w.StarDragForTest(Files(a), w.PointToScreen(Mid(rows[0].R)), true); Pump(150);
            string there = Path.Combine(course, "a.txt");
            Check(!File.Exists(a) && File.Exists(there), "stars drop: moved there");
            var note = w.MoveNoteForTest;
            Check(note != null && note.TextForTest == "Moved 1 item to CSCI 211" && note.UndoForTest, "stars drop: a note with Undo", note?.TextForTest);
            note.PressForTest("undo"); Pump(150);
            Check(File.Exists(a) && !File.Exists(there), "stars drop: Undo puts it back");
            effect = w.StarDragForTest(Files(a), w.PointToScreen(Mid(rows[0].R)), true, true); Pump(150);
            Check(effect == DragDropEffects.Copy && File.Exists(a) && File.Exists(there), "stars drop: Ctrl copies");

            // ---- another text size, as on a second screen: the names come along (they kept the letters of the first)
            float small = w.StarFontForTest; w.SetZoom(150); Pump(200); float big = w.StarFontForTest; w.SetZoom(100); Pump(200);
            Check(big > small * 1.25f && Math.Abs(w.StarFontForTest - small) < 0.5f, "stars window: the names follow the text size", small + " " + big + " " + w.StarFontForTest);

            // ---- unstar all: everything goes away again
            Stars.Set(Stars.All(), false); w.GalleryFilterForTest("starred"); Pump(100);
            Check(w.StarRows().Count == 0 && (Chip() == null || !Chip().Visible), "stars window: the last star off, the list and the pill go");
        }
        finally { w.Close(); w.Dispose(); }
    }
}
