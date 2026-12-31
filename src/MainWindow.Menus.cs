using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // What the window's file menus share (FileMenu.cs builds the look): the five icons, the "Convert to" and "Move to"
    // side menus, and the one "Delete file" with its Undo.
    partial class MainWindow
    {
        // the icons for one file or several, doing what lists do by default; a list passes its own where it does more
        IconStrip IconsFor(ToolStripDropDown m, List<string> there, Action open = null, Action copy = null, Action rename = null, Action delete = null, Action cut = null, string openName = FileMenu.OpenName)
        {
            string why = null;
            bool can = there.Count > 0 && there.All(p => Ops.MayChange(p, out why));
            if (open == null && there.Count == 1) open = () => OpenPath(there[0]);
            if (copy == null) copy = () => { CopyFiles(there); Flash(there.Count == 1 ? "Copied " + Path.GetFileName(there[0]) : "Copied " + there.Count + " files"); };
            if (rename == null && there.Count == 1) rename = () => RenamePath(there[0]);
            else if (rename == null && there.Count > 1) rename = () => BulkRenameBox(there);
            if (cut == null) cut = () => CutFiles(there);
            if (delete == null) delete = () => DeleteFilesAsk(there);
            var strip = m.Icons(s, there.Count > 0 ? open : null, there.Count > 0 ? copy : null, can ? cut : null, can ? rename : null, there.Count > 0 ? delete : null, why, openName);
            if (page == PGallery) { Keyed(strip, FileMenu.RenameName, "F2"); Keyed(strip, FileMenu.DeleteName, "Del"); }   // those keys work in the Gallery
            return strip;
        }

        public IconStrip IconsForTest(ToolStripDropDown m, string path) => IconsFor(m, new List<string> { path }, open: () => { });

        static void Keyed(IconStrip strip, string name, string key)
        {
            var a = strip.Act(name);
            if (a != null && a.On) a.Hint += "  (" + key + ")";
        }

        void CutFiles(List<string> paths)
        {
            foreach (var p in paths) if (!Ops.MayChange(p, out string why)) { Flash(why); return; }
            if (FileActions.ToClipboard(paths, true)) Flash("Cut " + (paths.Count == 1 ? Path.GetFileName(paths[0]) : paths.Count + " files") + ". Paste it where it should go.");
            else Flash("Another app is holding the clipboard. Try again.");
        }

        // a short line at the bottom of the window
        public string FlashedForTest;
        void Offer(string what, Action back)
        {
            if (undoBar == null) { undoBar = new UndoBar(s); Controls.Add(undoBar); }
            undoBar.Offer(what, back);
        }

        void Flash(string text)
        {
            FlashedForTest = text;
            if (forTest) return;
            if (banner == null) { banner = new DropBanner(s); Controls.Add(banner); }
            banner.Say(text, 3500);
        }

        // "Convert to": every kind all the picked files can become. Nothing to offer (or the converter is off): no row
        void ConvertToSub(ToolStripDropDown m, List<string> paths) { ArchiveRows(m, paths); ConvertRows(m, paths); UpscaleSub(m, paths); }
        // archives: extract and test. Anything: compress
        void ArchiveRows(ToolStripDropDown m, List<string> paths)
        {
            var there = paths.Where(Paths.Exists).ToList();
            if (there.Count == 0) return;
            // the later parts of a split set stand for the same archive
            var archives = there.Where(p => File.Exists(p) && ArchiveSet.IsAnyPart(p)).Select(ArchiveSet.First).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (there.All(p => File.Exists(p) && ArchiveSet.IsAnyPart(p)))
            {
                m.Item("Extract to a new folder", () => ExtractArchives(archives, null), s);
                m.Item("Extract to...", () =>
                {
                    string into = FolderPicker.Pick(this, "Extract to", Path.GetDirectoryName(archives[0]));
                    if (into != null) ExtractArchives(archives, into);
                }, s);
                m.Item(ArchiveShell.CheckWords, () => ShowArchiveWindow(archives.Select(ArchiveWindow.TestJob)), s);
            }
            m.Item("Compress...", () => CompressPaths(there), s);
        }

        // into == null: each beside its own archive, in a new folder
        void ExtractArchives(List<string> archives, string into)
        {
            foreach (var a in archives)
            {
                string folder = into ?? Path.GetDirectoryName(a);
                if (!Ops.MayPutInto(folder, out string why)) { DarkDialog.Tell(this, "Can't extract here", why, s); return; }
            }
            ShowArchiveWindow(archives.Select(a => ArchiveWindow.ExtractJob(a, into)));
        }
        internal ToolStripDropDown ArchiveMenuForTest(List<string> paths) { var m = new ContextMenuStrip(); ArchiveRows(m, paths); return m; }
        internal bool CanExtractHereForTest(string folder, out string why) => Ops.MayPutInto(folder, out why);

        void CompressPaths(List<string> paths)
        {
            using (var d = new CompressDialog(paths, s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string folder = Path.GetDirectoryName(paths[0]);
                if (!Ops.MayPutInto(folder, out string why)) { DarkDialog.Tell(this, "Can't compress here", why, s); return; }
                ShowArchiveWindow(new[] { ArchiveWindow.CompressJob(d.Ask) });
            }
        }

        void ShowArchiveWindow(IEnumerable<ArchiveWindow.Job> jobs)
        {
            var w = new ArchiveWindow(jobs, s);
            // what it made can be undone like any other new file, and the lists show it
            var ops = Ops;   // it outlives this window: a job that ends after it closed still gets its way back
            w.Made += made => { ops.Archived(made, File.Exists(made)); if (IsDisposed) return; if (page == PGallery) RefreshGallery(); };
            w.OnlyCopy += made => { if (!IsDisposed && page == PGallery) RefreshGallery(); };   // its archive is gone: no Undo that would throw the files away
            if (!forTest) w.Show();
            else w.Dispose();
        }

        void ConvertRows(ToolStripDropDown m, List<string> paths)
        {
            var pictures = paths.Where(p => Formats.FamilyOf(Formats.Ext(p)) == Family.Image && File.Exists(p)).ToList();
            var files = st.Cv.On ? paths.Where(p => File.Exists(p) && Formats.CanConvert(p)).ToList() : new List<string>();
            var targets = files.Count == paths.Count && files.Count > 0 ? CommonTargets(files) : new List<string>();
            bool pdf = pictures.Count >= 2 && pictures.Count == paths.Count;
            if (targets.Count == 0 && !pdf) return;
            var sub = m.Sub("Convert to", s);
            var d = sub.DropDown;
            if (targets.Count > 0)
            {
                string from = Formats.Ext(files[0]);
                foreach (var t in targets.Take(10)) { var target = t; d.Item(Formats.TargetLabel(target, from), () => ConvertHere(files, target), s); }
                d.Sep(s);
                if (files.Count == 1 && Presets.Smaller(from) != null) d.Item("Compress…", () => CompressFile(files[0]), s);
                d.Item("More choices…", () => ConvertFiles(files), s);
            }
            if (pdf) d.Item("One PDF from " + pictures.Count + " photos", () => PhotosToPdf(pictures), s);
        }

        // "Move to": his type folders (for one kind, where the list knows it) and any other folder
        void MoveSub(ToolStripDropDown m, List<string> paths, IEnumerable<(string name, Action run)> places = null)
        {
            if (paths.Count == 0 || !paths.All(p => Ops.MayChange(p, out _))) return;
            var sub = m.Sub("Move to", s);
            var d = sub.DropDown;
            if (places == null)
            {
                var here = Path.GetDirectoryName(paths[0]);
                var list = new List<(string, Action)>();
                foreach (var k in Kinds.All.Where(k => k != Kind.Folders && k != Kind.Custom && st.Types[k].On && !Paths.Same(st.TargetDir(k), here)))
                {
                    string dir = st.TargetDir(k);
                    list.Add((st.Name(k), () => MoveInto(paths, dir)));
                }
                foreach (var c in MyTypes.Where(c => c.On && !Paths.Same(st.CustomDir(c), here)))
                {
                    string dir = st.CustomDir(c);
                    list.Add((c.Name, () => MoveInto(paths, dir)));
                }
                places = string.IsNullOrEmpty(st.FilesRoot) ? new List<(string, Action)>() : list;
            }
            foreach (var (name, run) in places) d.Item(name, run, s);
            d.Sep(s);
            d.Item("Another folder…", () => MoveMany(paths), s);
        }

        void MoveInto(List<string> paths, string dir)
        {
            if (!Ops.MayPutInto(dir, out var why)) { DarkDialog.Tell(this, "Can't move it there", why, s); return; }
            Transfer(paths, dir, true, false);
        }

        // ------------------------------------------------------------ Delete file
        // every list's "Delete file" comes here (and the Delete key in the Gallery and quick look)
        public void DeleteFilesAsk(IEnumerable<string> paths, Action<OpResult> after = null)
        {
            var list = paths.ToList();
            if (player != null) ClosePlayer();   // the player and quick look let go of the file first
            CloseLook(false);
            Action<Func<OpResult>, Action<OpResult>> run = (job, then) => { if (forTest) then(job()); else FileJob("Delete", c => job(), then); };
            Action<string> say = why => { if (forTest) { GallerySaidForTest = why; FlashedForTest = why; } else DarkDialog.Tell(this, "Not deleted", why, s); };
            DeleteFiles.Start(this, Ops, st, engine.Protected, list, s, say, r => { if (r != null) Deleted(r, after); }, run, forTest, PartOf);
        }

        UndoBar undoBar;
        public UndoBar UndoBarForTest => undoBar;
        void Deleted(OpResult r, Action<OpResult> after)
        {
            after?.Invoke(r);
            if (suggestions != null && r.Paths.Count > 0 && suggestions.RemoveAll(x => r.Paths.Contains(x.Path, StringComparer.OrdinalIgnoreCase)) > 0) ScanCleanup();
            RefreshGallery(); BigChanged();
            if (SetUp) { RefreshMoves(true); RefreshLeft(true); RefreshDownloads(true); }
            if (r.Errors.Count > 0 && !forTest) DarkDialog.Tell(this, "Couldn't delete everything", Lines(r.Errors), s);
            else if (r.Errors.Count > 0) GallerySaidForTest = r.Errors[0];
            if (r.Paths.Count == 0) return;
            string what = r.Paths.Count == 1 ? "Deleted " + Path.GetFileName(r.Paths[0].TrimEnd('\\', '/')) : "Deleted " + r.Paths.Count + " items";
            string batch = r.Batch;
            Offer(what, () => UndoDelete(batch));
        }

        void UndoDelete(string batch)
        {
            Action<OpResult> then = r =>
            {
                RefreshGallery(); BigChanged();
                if (SetUp) { RefreshMoves(true); RefreshLeft(true); RefreshDownloads(true); }
                if (r.Errors.Count > 0 && !forTest) DarkDialog.Tell(this, "Couldn't bring everything back", Lines(r.Errors), s);
                else Flash(r.Paths.Count == 1 ? "Brought back " + Path.GetFileName(r.Paths[0].TrimEnd('\\', '/')) : "Brought back " + r.Paths.Count + " items");
            };
            if (forTest) then(Ops.Undo(batch));
            else FileJob("Undo", c => Ops.Undo(batch), then);
        }
    }

    // "Deleted notes.pdf   Undo" at the bottom of a window for a few seconds
    sealed class UndoBar : MbControl
    {
        string text = "", press = "Undo";
        Action undo;
        readonly Timer hide = new Timer { Interval = 9000 };
        Rectangle word;
        bool over;
        readonly Font fSay;
        public string TextForTest => text;
        public string PressTextForTest => press;
        public void PressForTest() => Press();

        public UndoBar(float scale) : base(scale)
        {
            Visible = false; TakesFocus = false;
            Font = Theme.UiSemi(10f); fSay = Theme.Body(10f);
            Cursor = Cursors.Default;
            hide.Tick += (o, e) => { if (!over) Away(); };
        }

        public void Offer(string what, Action back, string name = "Undo")
        {
            text = what; undo = back; press = name;
            int link = Ux.Wide(press, Font, TextFormatFlags.Default) + S(24);
            int w = Ux.Wide(what, fSay) + link + S(40);
            if (Parent != null) w = Math.Min(w, Parent.ClientSize.Width - S(40));
            Size = new Size(Math.Max(S(200), w), S(40));
            word = new Rectangle(Width - link - S(10), S(6), link, Height - S(12));
            if (Parent != null) Location = new Point((Parent.ClientSize.Width - Width) / 2, Parent.ClientSize.Height - Height - S(22));
            Anchor = AnchorStyles.Bottom;
            BringToFront();
            Visible = true;
            hide.Stop(); hide.Start();
            Invalidate();
        }

        public void Away() { hide.Stop(); Visible = false; undo = null; }
        void Press() { var u = undo; Away(); u?.Invoke(); }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); bool on = word.Contains(e.Location); Cursor = on ? Cursors.Hand : Cursors.Default; if (on != over) { over = on; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = false; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && word.Contains(e.Location)) Press(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try
            {
                var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Theme.Back(g, this);
                var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
                Kit.Fill(g, r, r.Height / 2, Theme.Raised);
                Kit.Stroke(g, r, r.Height / 2, Theme.KitEdge, Math.Max(1, s));
                Kit.Label(g, text, fSay, new RectangleF(S(16), 0, Math.Max(1, word.X - S(20)), Height), Theme.Text, Ux.L | TextFormatFlags.EndEllipsis);
                if (over) Kit.Fill(g, word, word.Height / 2f, Theme.MenuHi);
                Kit.Hover(g, word, word.Height / 2f, over);
                Kit.Label(g, press, Font, word, Theme.AccentText, Ux.C);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
        protected override void Dispose(bool disposing) { if (disposing) { hide.Dispose(); fSay.Dispose(); } base.Dispose(disposing); }
    }
}
