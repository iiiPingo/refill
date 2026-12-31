using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // drag files onto a Gallery pill to move them there (Ctrl copies). Pills that can take them light up, the others dim,
    // holding over the arrow opens the ones behind it, and what was done says so with Undo.
    partial class MainWindow
    {
        static readonly Dictionary<string, Kind> PillKinds = new Dictionary<string, Kind> { { "images", Kind.Images }, { "logos", Kind.Logos }, { "pfps", Kind.PFPs }, { "videos", Kind.Videos }, { "audio", Kind.Audio }, { "documents", Kind.Documents }, { "archives", Kind.Archives }, { "installers", Kind.Installers } };
        const int MoreWaits = 450;

        PillShelf shelf; long moreSince; MoveNote moved;   // ticks (TickCount goes negative after 25 days up)
        readonly Dictionary<string, string> takes = new Dictionary<string, string>();   // the answers of one drag (they read the disk)
        string takesFor; bool offering;
        public string PillSayForTest { get; private set; }
        internal PillShelf ShelfForTest => shelf != null && shelf.Visible ? shelf : null;
        internal MoveNote MoveNoteForTest => moved != null && moved.On ? moved : null;

        public DragDropEffects PillDragForTest(IDataObject d, Point screen, bool drop, bool ctrl = false)
        {
            var e = new DragEventArgs(d, ctrl ? 8 : 0, screen.X, screen.Y, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None);
            if (drop) OnDragDrop(this, e); else OnDragOver(this, e);
            return e.Effect;
        }
        public void RefreshGalleryForTest() => RefreshGallery();
        public void KeepDragForTest() => dragWatch?.Stop();   // for a picture of it: the drag stays on

        string PillText(string key) => galleryChips.FirstOrDefault(c => KeyOf(c) == key)?.Text ?? key;

        // why this pill can't take these files, in a few words; null when it can, with where they go
        internal string PillRefusal(string key, IList<string> files, bool copy, out string dir, out Kind? kind)
        {
            dir = null; kind = null;
            if (key == "all") return "Overview isn't a folder";
            if (key == "starred") return "Starred isn't a folder";
            if (key == "downloads") return "Nothing is moved into Downloads";
            if (key == "pour") return "Refill never touches Pour's folder";
            if (key == galleryFilter) return "They're here already";
            if (PillKinds.TryGetValue(key, out var k))
            {
                kind = k;
                bool Fits(string f) => !Directory.Exists(f) && (IsFileKind(key) ? Classifier.ByExtension(f) == k : k == Kind.Videos ? Classifier.VideoExt.Contains(Path.GetExtension(f)) : k == Kind.Audio ? Classifier.AudioExt.Contains(Path.GetExtension(f)) : GalleryItem.IsPicture(f));
                if (!files.All(Fits)) return IsFileKind(key) ? st.Name(k) + " only" : k == Kind.Videos ? "Videos only" : k == Kind.Audio ? "Audio only" : "Pictures only";
            }
            string to = FolderOfPill(key);
            if (to == null) return "No folder there";
            if (!kind.HasValue && !Directory.Exists(to)) return "That folder isn't there";
            if (files.All(f => Paths.Same(Path.GetDirectoryName(f.TrimEnd('\\')), to))) return "They're there already";
            if (!Ops.MayPutInto(to, out var why)) return why;
            if (!copy) foreach (var f in files) if (!Ops.MayChange(f, out why)) return why + " Ctrl copies.";
            dir = to;
            return null;
        }

        FlatBtn PillAt(Point screen)
        {
            if (chipRow == null || moreChip == null) return null;
            var p = chipRow.PointToClient(screen);
            if (moreChip.Visible && moreChip.Bounds.Contains(p)) return moreChip;
            return Pills.FirstOrDefault(c => c.Visible && c.Bounds.Contains(p));
        }

        // every drag of files over the Gallery page: the pills show what they can take. True: the pointer is on one (or on
        // the opened list), and `key` is its pill (null on the arrow itself)
        bool PillDrag(DragEventArgs e, out DragDropEffects effect, out string key)
        {
            effect = DragDropEffects.None; key = null;
            if (!SetUp || page != PGallery || gallery == null || chipRow == null) return false;
            var files = FileActions.FilesOn(e.Data);
            if (files.Count == 0) return false;
            bool copy = (e.KeyState & 8) != 0 && (e.AllowedEffect & DragDropEffects.Copy) != 0 || (e.AllowedEffect & DragDropEffects.Move) == 0;
            string drag = copy + "|" + galleryFilter + "|" + string.Join("|", files);
            if (drag != takesFor) { takesFor = drag; takes.Clear(); }
            string Refusal(string k) { if (!takes.TryGetValue(k, out var no)) takes[k] = no = PillRefusal(k, files, copy, out _, out _); return no; }

            var at = new Point(e.X, e.Y);
            var pill = PillAt(at);
            bool onShelf = ShelfForTest != null && shelf.RectangleToScreen(shelf.ClientRectangle).Contains(at);
            if (onShelf) { pill = null; key = shelf.KeyAt(shelf.PointToClient(at)); }
            else if (pill != null && pill != moreChip) key = KeyOf(pill);

            // the arrow: held over it a moment, what is behind opens
            if (pill == moreChip && moreChip != null)
            {
                if (moreSince == 0) moreSince = DateTime.UtcNow.Ticks;
                else if (DateTime.UtcNow.Ticks - moreSince >= MoreWaits * TimeSpan.TicksPerMillisecond) OpenShelf();
            }
            else moreSince = 0;
            if (ShelfForTest != null && !onShelf && pill != moreChip && !Rectangle.Inflate(shelf.RectangleToScreen(shelf.ClientRectangle), S(18), S(18)).Contains(at)) CloseShelf();

            offering = true;
            foreach (var c in Pills) c.Offer = Refusal(KeyOf(c)) != null ? 2 : c == pill ? 3 : 1;
            moreChip.Offer = behind.Any(c => Refusal(KeyOf(c)) == null) ? (pill == moreChip ? 3 : 1) : 2;
            if (ShelfForTest != null) shelf.Offer(k => Refusal(k) == null, key);
            WatchDrag();

            if (pill == null && !onShelf) { if (PillSayForTest != null) { PillSayForTest = null; banner?.Away(); } return false; }
            string say = null;
            if (key != null)
            {
                string no = Refusal(key);
                if (no == null) effect = copy ? e.AllowedEffect & DragDropEffects.Copy : e.AllowedEffect & DragDropEffects.Move;
                say = no ?? (effect == DragDropEffects.Move ? "Move to " : "Copy to ") + PillText(key);
            }
            if (gallery.DropOn != null) { gallery.DropOn = null; gallery.Invalidate(); }
            PillSayForTest = say;
            if (say == null) banner?.Away();
            else
            {
                if (banner == null) { banner = new DropBanner(s); Controls.Add(banner); }
                banner.Say(say, 0, PointToClient(at));
            }
            return true;
        }

        void OpenShelf()
        {
            if (ShelfForTest != null || behind.Count == 0) return;
            if (shelf == null || shelf.IsDisposed || shelf.Parent != chipRow)
            {
                shelf?.Dispose();
                shelf = new PillShelf(s);
                chipRow.Controls.Add(shelf);
                HookDrop(shelf);
            }
            var rows = behind.Select(c => (KeyOf(c), c.Text)).ToList();
            var size = shelf.Fit(rows);
            var under = new Point(Math.Max(0, Math.Min(moreChip.Left, chipRow.ClientSize.Width - size.Width)), moreChip.Bottom + S(4));
            shelf.SetBounds(under.X, under.Y, size.Width, size.Height);
            shelf.BringToFront(); shelf.Visible = true; shelf.Invalidate();
        }
        void CloseShelf() { if (shelf != null) shelf.Visible = false; moreSince = 0; }

        // the drag is over: the pills look as they did
        void EndPills()
        {
            CloseShelf(); takesFor = null; takes.Clear(); PillSayForTest = null;
            if (!offering) return;
            offering = false;
            foreach (var c in Pills) c.Offer = 0;
            if (moreChip != null) moreChip.Offer = 0;
        }

        // a drop on a pill; true: it was on one
        bool PillDrop(DragEventArgs e)
        {
            if (!PillDrag(e, out var effect, out var key)) return false;
            // None back to the source: Refill does the move itself, so the source must not delete anything
            e.Effect = effect == DragDropEffects.Move ? DragDropEffects.None : effect;
            if (effect == DragDropEffects.None || key == null) return true;
            var files = FileActions.FilesOn(e.Data);
            bool copy = effect != DragDropEffects.Move;
            if (forTest) PillMove(files, key, copy);
            else BeginInvoke((Action)(() => PillMove(files, key, copy)));
            return true;
        }

        void PillMove(List<string> files, string key, bool copy)
        {
            if (PillRefusal(key, files, copy, out var dir, out var kind) != null) return;
            string label = PillText(key), tight = null;
            Action<OpResult> finish = r =>
            {
                if (tight != null) { Say(tight); return; }
                var done = hist.Everything.Where(x => x.Batch == r.Batch && x.Op.Length == 0 && x.State == MoveState.Done).ToList();
                foreach (var m in done) GPrefs.Followed(m.From, m.To);
                gallery.SetCut(null); gallery.ClearPicked(); BigChanged();
                string text = r.Paths.Count == 0 ? string.Join(" ", r.Errors.Distinct().Take(2))
                    : (copy ? "Copied " : "Moved ") + Many(r.Paths.Count) + " to " + label + (r.Ok ? "" : ", " + (files.Count - r.Paths.Count) + " stayed");
                if (text.Length == 0) return;
                // Always: one rule that says the same of all of them, for a type pill
                Rule rule = null;
                if (!copy && kind.HasValue && done.Count > 0)
                {
                    var all = done.Select(m => Engine.SuggestRule(m, kind.Value)).GroupBy(x => x.BySite + "|" + x.Pattern.ToLowerInvariant()).ToList();
                    if (all.Count == 1 && !st.Rules.Any(x => x.BySite == all[0].First().BySite && string.Equals(x.Pattern, all[0].First().Pattern, StringComparison.OrdinalIgnoreCase))) rule = all[0].First();
                }
                NoteMoved(r.Paths.Count > 0 ? r.Batch : null, text, rule, label);
            };
            FileJobHere(copy ? "Copy" : "Move", c =>
            {
                tight = NoRoom(files, dir, !copy, c);
                return tight != null ? new OpResult() : copy ? Ops.Copy(files, dir, c) : Ops.Move(files, dir, c, null, kind);
            }, finish);
        }

        void NoteMoved(string batch, string text, Rule rule, string label)
        {
            if (moved == null || moved.IsDisposed) { moved = new MoveNote(s); Controls.Add(moved); }
            bool added = false;
            Action undo = batch == null ? (Action)null : () =>
            {
                moved.Away();
                if (added) { st.Rules.Remove(rule); Save(); RebuildFolders(); }
                FileJobHere("Undo", c => Ops.Undo(batch), r => { BigChanged(); if (!r.Ok) Say(string.Join(" ", r.Errors.Distinct().Take(2))); });
            };
            Action always = rule == null ? (Action)null : () =>
            {
                st.Rules.Add(rule); added = true; Save(); RebuildFolders();
                moved.Say("Files " + rule.Describe() + " go to " + label + " from now on", undo, null);
            };
            moved.Say(text, undo, always);
        }
    }
}
