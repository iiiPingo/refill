using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;
using K = System.Windows.Forms.Keys;

// quick look, Edit and the Shelf key from every list. Every file here is made up.
static partial class Test
{
    static void LookListTests()
    {
        string was = Paths.DataDir, dir = Path.Combine(root, "looklists"); Directory.CreateDirectory(dir); Paths.DataDir = dir;
        string files = Path.Combine(dir, "Files"), pics = Path.Combine(files, "Images"); Directory.CreateDirectory(pics);
        var p = Enumerable.Range(1, 4).Select(i => MakePicture(Path.Combine(pics, "pic " + i + ".png"), 400, 300, ImageFormat.Png)).ToArray();
        string note = Path.Combine(files, "note.txt"); File.WriteAllText(note, "made up");
        var st = new Settings { FilesRoot = files, WatchDownloads = false };
        var hist = new History(Path.Combine(dir, "h.log"));
        void Moved(string from, string to) => hist.Done(hist.Plan(History.NewId(), Kind.Images, from, to, 1, "test", "").Id);
        foreach (var f in p.Concat(new[] { note })) Moved(Path.Combine(dir, "in", Path.GetFileName(f)), f);
        DlStore.Update<int>(l => { l.Clear(); foreach (var f in p.Take(3)) l.Add(new DlItem { Id = Path.GetFileName(f), State = "done", Name = Path.GetFileName(f), Dir = pics, Path = f, Finished = DateTime.UtcNow }); return (true, 0); });
        var w = new MainWindow(st, hist, new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, LookOpensForTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), Text = "TEST" };
        try
        {
            w.Show(); w.ClientSize = new Size(1000, 660); Application.DoEvents();
            RowList On(int page) { w.ShowPageForTest(page); Application.DoEvents(); return page == 0 ? w.HomeListForTest : page == 1 ? w.DownloadListForTest : page == 8 ? w.HistoryListForTest : w.ConvertListForTest; }
            foreach (var (page, name) in new[] { (8, "History"), (0, "Home"), (1, "Downloads"), (10, "Convert") })
            {
                if (page == 10) w.ConvertFiles(p);
                var l = On(page); l.Focus();
                l.KeyForTest(K.Home); l.KeyForTest(K.Down);
                string at = l.PathOf(l.Selected.First());
                l.KeyForTest(K.Space); Application.DoEvents();
                var v = w.LookViewForTest;
                Check(v != null && Paths.Same(v.Current, at), "look: Space in " + name + " opens the picked file", v?.Current ?? "nothing");
                if (v == null) continue;
                v.HandleKey(K.Right, false); string next = v.Current;
                Check(!Paths.Same(next, at) && l.Rows.Select(l.PathOf).Contains(next), "look: the arrows walk " + name);
                v.HandleKey(K.Escape, false); Till(() => w.LookViewForTest == null, 2000);
                Check(w.LookViewForTest == null && l.Selected.Count() == 1 && Paths.Same(l.PathOf(l.Selected.First()), next), "look: closing it comes back to that row in " + name);
            }

            // a file sorted while it is open, one that is gone, the editor straight from a list
            var dl = On(1); dl.Focus(); dl.KeyForTest(K.Home);
            string first = dl.PathOf(dl.Selected.First()), moved = Path.Combine(files, "Sorted " + Path.GetFileName(first));
            dl.KeyForTest(K.Space); Application.DoEvents();
            var view = w.LookViewForTest; Till(() => view.ViewsForTest.Count > 0, 1000);
            Till(() => { try { File.Move(first, moved); return true; } catch (IOException) { return false; } });
            Moved(first, moved);
            view.Step(1); view.Step(-1);
            Check(Paths.Same(view.Current, moved) && view.NameForTest == Path.GetFileName(moved), "look: a download the sorter moved is followed", view.Current);
            Till(() => { try { File.Delete(p[1]); return true; } catch (IOException) { return false; } });
            while (!Paths.Same(view.Current, p[1])) { view.Step(1); }
            Check(view.ViewsForTest.OfType<LookCard>().Any(c => (c.WhyForTest ?? "").Contains("isn't there")) && !view.ButtonsForTest.Any(), "look: a file that is gone says so, with nothing to press", string.Join(",", view.ButtonsForTest));
            view.HandleKey(K.Escape, false); Till(() => w.LookViewForTest == null, 2000);

            var h = On(8); h.Focus(); h.LookedAt(p[2]);
            Check(w.PageKeyForTest(K.E) && w.LookViewForTest != null && w.LookViewForTest.Editing, "edit: E on a picked picture opens the editor");
            w.LookViewForTest.EditForTest.Leave(); Till(() => w.LookViewForTest == null, 2000);
            Check(w.LookViewForTest == null, "edit: leaving it is back on the page, not in quick look");
            h.LookedAt(note);
            Check(!w.PageKeyForTest(K.E) && w.LookViewForTest == null, "edit: E does nothing on a text file");

            // S
            h.LookedAt(p[2]); w.ShelfShownForTest = false;
            Check(w.PageKeyForTest(K.S) && ShelfStore.Load().SequenceEqual(new[] { p[2] }) && !w.ShelfShownForTest, "shelf key: S puts the picked file on the Shelf and stays here", string.Join(",", ShelfStore.Load()));
            h.ClearSelection();
            Check(w.PageKeyForTest(K.S) && w.ShelfShownForTest && ShelfStore.Load().Count == 1, "shelf key: with nothing picked it opens the Shelf");
            w.HistoryBoxForTest.Box.Focus(); Application.DoEvents();
            Check(!w.PageKeyForTest(K.S) && !w.PageKeyForTest(K.Control | K.S), "shelf key: never while typing, or with Ctrl");

            // the pencil: on pictures only, clear of the tick
            w.ShowPageForTest(3); Application.DoEvents(); var g = w.GalleryForTest; Till(() => g.Shown.Count > 0, 4000);
            foreach (RowView rv in Enum.GetValues(typeof(RowView)))
            {
                g.View = rv; Application.DoEvents();
                int i = g.Shown.ToList().FindIndex(x => x.Path.EndsWith("pic 3.png"));
                var r = i < 0 ? Rectangle.Empty : g.EditRectForTest(i);
                Check(!r.IsEmpty, "pencil: there in " + rv, i + " " + r);
            }

            // the Shelf and quick search show the same view in a window of its own
            ShelfStore.Add(new[] { p[3], note });
            using (var shelf = new ShelfForm(hist, 1f) { Text = "TEST" })
            {
                shelf.Show(); shelf.Reload(); Application.DoEvents();
                shelf.KeyForTest(K.Space); Application.DoEvents();
                var lw = LookWindow.Current;
                Check(lw != null && Paths.Same(lw.ViewForTest.Current, p[2]), "look: Space on the Shelf");
                lw?.ViewForTest.HandleKey(K.Right, false);
                Check(lw != null && Paths.Same(lw.ViewForTest.Current, p[3]) && !lw.ViewForTest.ButtonsForTest.Contains("Edit"), "look: the arrows walk the Shelf");
                lw?.ViewForTest.HandleKey(K.Space, false); Till(() => LookWindow.Current == null, 2000);
                Check(LookWindow.Current == null && !shelf.IsDisposed, "look: Space again closes it, the Shelf stays");
                shelf.KeyForTest(K.S); Application.DoEvents();
                Check(!shelf.Visible, "shelf key: S on the Shelf closes it");
            }
        }
        finally { LookWindow.Current?.Close(); w.Close(); w.Dispose(); Paths.DataDir = was; }
    }
}
