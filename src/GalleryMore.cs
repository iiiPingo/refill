using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    partial class GalleryItem
    {
        public bool Folder;              // a folder tile in a linked folder's view
        public int Count;                // how many things are in it (-1: can't be read)
        public List<string> Peek;        // up to three files whose pictures show on the tile
        public string Section = "";      // "Recent", "Folders", "Files": the headings in folder view
    }

    // Folder tiles, headings, month groups, natural shapes, selection, keys, tags and drag, on top of the Gallery's tiles
    partial class GalleryView : IKeepsPlace, ILifts
    {
        Padding ILifts.Room => new Padding(S(12), sc.Value == 0 ? S(12) : 0, S(12), 0);   // a row half scrolled away is cut at the top of the list
        public int TileSize { get => tileSize; set { value = Math.Max(GalleryPrefs.MinTile, Math.Min(GalleryPrefs.MaxTile, value)); if (value == tileSize) return; Resize_(value); } }
        // what is at the top of the page stays there while the size changes; kept through a burst, so it doesn't creep
        int holdAt = -1, holdOff, holdDown;
        void Resize_(int value)
        {
            EnsureLaid();
            if (holdAt < 0 || holdAt >= boxes.Length || sc.Value != holdDown)
            {
                holdAt = -1;
                if (sc.Value > 0) for (int i = 0; i < boxes.Length; i++) if (!boxes[i].IsEmpty && boxes[i].Bottom > sc.Value) { holdAt = i; holdOff = boxes[i].Y - sc.Value; break; }
            }
            tileSize = value; Relayout(); EnsureLaid(); sc.Fit();
            if (holdAt >= 0 && !boxes[holdAt].IsEmpty) sc.JumpTo(Math.Max(0, boxes[holdAt].Y - holdOff));
            holdDown = sc.Value; Invalidate();
        }
        // the piles and the file cards follow the slider too, within sizes their words still fit; 1 at the usual size
        float Grown(float least, float most) => Math.Max(least, Math.Min(most, tileSize / 128f));
        // once a size is settled: bigger tiles get bigger previews (not on every step of the slider)
        public void Sharpen() { if (tileSize > loadedFor) { Reload(tileSize); Invalidate(); } }
        public bool ByMonth { get => byMonth; set { byMonth = value; Arrange(); Relayout(); sc.Fit(); Invalidate(); } }
        public bool Natural { get => natural; set { natural = value; Relayout(); sc.Fit(); Invalidate(); } }
        public IDictionary<string, string> Tags;
        public event Action<string> Act;                     // "look", "open", "copy", "cut", "paste", "undo", "delete", "rename", "up"
        public Func<IList<string>, bool> MayDragMove;
        public string DropOn;                                // the folder tile a drag is over

        int tileSize = 128, loadedFor = 128;
        bool byMonth, natural, keyboard;
        Rectangle[] boxes = new Rectangle[0];
        readonly List<(string text, string note, int y, int h)> heads = new List<(string, string, int, int)>();
        readonly HashSet<string> picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> cut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string atPath, anchorPath;
        bool laid; int laidWidth, contentH;
        Font fHead;

        int HeadH => S(30);

        // bigger tiles need bigger previews
        void Reload(int size)
        {
            loadedFor = size;
            foreach (var k in thumbs.Keys.ToList()) if (thumbs.TryRemove(k, out var b)) b.Dispose();
            lock (asked) asked.Clear();
        }

        // ------------------------------------------------------------ layout
        void Relayout() => laid = false;

        void EnsureLaid()
        {
            if (laid && laidWidth == Width && boxes.Length == items.Count && (flow == GalleryFlow.None || laidHeight == Height)) return;
            laid = true; laidWidth = Width;
            heads.Clear(); marksW = 0; marks.Clear();
            boxes = new Rectangle[items.Count]; styles = new CardShape[items.Count];
            if (groups.Length == items.Count && flow != GalleryFlow.None && !Choosing) { LayFlow(); return; }
            if (!Cards) for (int i = 0; i < styles.Length; i++) styles[i] = CardShape.Row;
            int gap = Cards ? S(8) : S(6), right = Width - S(14), x = 0, y = 0;
            var row = Cards ? Size.Empty : RowSize(right, gap);
            int cell = Cards ? Cell : row.Height + gap, side = Cards ? cell - gap : row.Width, recent = 0;
            string section = null, month = null;
            var now = DateTime.Now;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                string head = null;
                if (it.Section != section) { section = it.Section; month = null; if (section.Length > 0) head = section; }
                if (byMonth && !it.Folder && section != "Recent")
                {
                    string m = FolderListing.Month(it.When, now);
                    if (m != month) { month = m; head = m; }
                }
                if (head != null) { if (x > 0) { y += cell; x = 0; } heads.Add((head, "", y, HeadH)); y += HeadH; }
                int w = side;
                if (Cards && natural && !it.Folder && !it.Doc && shapes.TryGetValue(it.Path, out var shape))
                    w = Math.Max(side * 6 / 10, Math.Min(side * 18 / 10, (int)(side * shape + .01f)));
                if (x > 0 && x + w + (Cards ? gap : 0) > right)
                {
                    if (section == "Recent" && (view == RowView.Icons || view == RowView.Tiles)) continue;   // Recent is one row: what doesn't fit isn't shown
                    x = 0; y += cell;
                }
                if (section == "Recent" && (view == RowView.Details || view == RowView.List) && ++recent > 4) continue;   // as a list: the four newest
                boxes[i] = new Rectangle(x, y, w, Cards ? side : row.Height);
                x += w + gap;
            }
            contentH = y + (x > 0 ? cell : 0);
        }

        int ContentHeight { get { EnsureLaid(); return contentH; } }

        Rectangle CellRect(int i)
        {
            EnsureLaid();
            var b = boxes[i];
            if (b.IsEmpty) return new Rectangle(-10000, -10000, 0, 0);
            b.Y -= sc.Value;
            return b;
        }
        public Rectangle CellRectForTest(int i) => CellRect(i);

        public void ToTop() => sc.JumpTo(0);

        // Back and Forward: how far down and what was picked, put back when that folder's tiles arrive (they are read off the disk)
        int settleDown; List<string> settlePicked; int settleTill;
        public int Down { get => sc.Value; set => sc.JumpTo(value); }
        public List<string> PickedKeys
        {
            get { var l = picked.ToList(); if (atPath != null) { l.Remove(atPath); l.Insert(0, atPath); if (!picked.Contains(atPath)) l.Insert(0, ""); } return l; }
            set
            {
                picked.Clear();
                bool only = value.Count > 0 && value[0] == "";   // the keys stood on one, without picking it
                foreach (var p in value.Skip(only ? 2 : 0)) picked.Add(p);
                atPath = anchorPath = value.Count > (only ? 1 : 0) ? value[only ? 1 : 0] : null;
                KeepPicks(); Invalidate();
            }
        }
        public void Settle(int down, List<string> picks) { settleDown = down; settlePicked = picks; settleTill = Environment.TickCount + 3000; }
        void SettleNow()
        {
            if (settlePicked == null || items.Count == 0) return;
            if (Environment.TickCount - settleTill > 0) { settlePicked = null; return; }
            PickedKeys = settlePicked; sc.JumpTo(settleDown);
        }

        // ------------------------------------------------------------ selection
        public List<GalleryItem> Picked => items.Where(x => picked.Contains(x.Path)).GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        bool ticked;   // picked by the round tick, Ctrl or Shift
        public void ClearPicked() { if (picked.Count == 0) return; picked.Clear(); Invalidate(); }

        public void DropPicks() { ClearPicked(); atPath = anchorPath = null; atNow = anchorNow = -1; ticked = false; keyboard = false; }   // another section: nothing comes along

        // the bar at the foot while something is picked (never while he is choosing a picture for the editor)
        bool pickHot, pickDown;
        PickBar pickBar;
        bool PickShown => picked.Count > 0 && !Choosing;
        Rectangle PickBounds(out Rectangle button)
        {
            button = Rectangle.Empty;
            if (!PickShown) return Rectangle.Empty;
            PickBar.Layout(PickBar.InSight(this), picked.Count, fSub, s, out var bar, out button);
            return bar;
        }
        public Rectangle PickButtonForTest { get { PickBounds(out var b); return b; } }
        public void PickAll() { ticked = true; EnsureLaid(); for (int i = 0; i < items.Count; i++) if (items[i].Pile == null && !boxes[i].IsEmpty) picked.Add(items[i].Path); Invalidate(); }   // what is on show: not the ones behind a Show all
        public void Pick(string path, bool only = true) { ticked = !only; if (only) picked.Clear(); picked.Add(path); atPath = anchorPath = path; Invalidate(); }
        public void SetCut(IEnumerable<string> paths) { cut.Clear(); if (paths != null) foreach (var p in paths) cut.Add(p); Invalidate(); }

        // what an action is about: the selection; else the tile under the mouse (only for looking), else the keyboard's tile
        public List<GalleryItem> Chosen(bool hoverToo = false)
        {
            var list = Picked;
            if (list.Count > 0) return list;
            var one = hoverToo && hover >= 0 && hover < items.Count ? items[hover] : items.FirstOrDefault(x => Same(x.Path, atPath));
            if (one != null) list.Add(one);
            return list;
        }
        public IReadOnlyList<GalleryItem> Shown => items;
        // the small preview it already has, as a copy (null if none yet)
        public Bitmap ThumbCopy(string path) { try { return thumbs.TryGetValue(path, out var b) || (b = RowThumbs.Have(path)) != null ? new Bitmap(b) : null; } catch (Exception hid) { Log.Hidden(hid); return null; } }
        // back from quick look: the tile that was on it last becomes the one the keys work on, and is in view; what is picked stays
        public void LookedAt(string path)
        {
            int at = Reach(path);
            if (at < 0) return;
            // the one the keys are on follows to what was looked at; a ticked one stays ticked
            if (!ticked && picked.Count == 1 && !picked.Contains(path)) { picked.Clear(); picked.Add(items[at].Path); }
            if (!Same(atPath, path)) Go(at, false, true); else Invalidate();
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // a file just made: picked and in view as soon as the list has it
        string want; int wantTill;
        public void Want(string path) { want = path; wantTill = Environment.TickCount + 6000; WantNow(); }
        void WantNow()
        {
            if (want == null) return;
            if (Environment.TickCount - wantTill > 0) { want = null; return; }
            int at = Reach(want);
            if (at < 0) return;
            want = null;
            Pick(items[at].Path); Go(at, false);
        }

        // the list changed: a selection or cursor on something no longer shown goes
        void KeepPicks()
        {
            if (picked.Count > 0) { var have = new HashSet<string>(items.Select(x => x.Path), StringComparer.OrdinalIgnoreCase); picked.RemoveWhere(p => !have.Contains(p)); }
            if (atPath != null && !items.Any(x => Same(x.Path, atPath))) atPath = null;
        }

        Rectangle TickRect(Rectangle cell, int i) => styles[i] == CardShape.Small || styles[i] == CardShape.Row ? AtEnd(cell, i) : styles[i] == CardShape.Pic ? new Rectangle(cell.X + (cell.Width < S(76) ? S(4) : S(10)), cell.Y + S(10), S(22), S(22)) : new Rectangle(cell.X + S(10), cell.Y + S(10), S(22), S(22));   // on a card: level with the bin, as far from its side
        // in a row or a file's card: at its right end, left of the buttons a hover brings, never on the preview
        Rectangle AtEnd(Rectangle cell, int i)
        {
            var it = items[i]; var b = Bin(cell, i); int x = b.X, d = styles[i] == CardShape.Small ? b.Width : S(22);
            if (it.Folder) x = b.Right;
            else
            {
                if (it.Key.Length > 0) x = HideRect(cell, it, i).X;
                var pencil = EditRect(cell, it, i); if (!pencil.IsEmpty) x = pencil.X;
                x = it.Gone && it.Key.Length == 0 ? b.Right : x - S(6);
            }
            return new Rectangle(x - d, b.Y + (b.Height - d) / 2, d, d);
        }

        // Ctrl adds or removes one, Shift takes the run, the round tick adds or removes; a plain click opens and what is picked stays
        bool PickClick(int h, Point at)
        {
            var it = items[h];
            var mods = ModifierKeys;
            keyboard = false; atNow = h;
            if (it.Pile != null) { atPath = it.Path; return false; }
            if ((mods & Keys.Control) != 0 || (TickRect(CellRect(h), h).Contains(at) && mods == Keys.None))
            {
                if (!picked.Remove(it.Path)) picked.Add(it.Path);
                ticked = true;
                atPath = anchorPath = it.Path; anchorNow = h; Invalidate(); return true;
            }
            if ((mods & Keys.Shift) != 0) { Run(h); return true; }
            atPath = anchorPath = it.Path; anchorNow = h; Invalidate();
            return false;
        }

        // a file can be on show twice (New, and its day): the one the keys or the mouse were on, else the one in its day
        int atNow = -1, anchorNow = -1;
        int Find(string path, int near)
        {
            if (path == null) return -1;
            if (near >= 0 && near < items.Count && Same(items[near].Path, path) && !(near < boxes.Length && boxes[near].IsEmpty)) return near;
            return Place(path);
        }

        // where a file is drawn: in its day, else in the row above that has it instead
        int Place(string path)
        {
            EnsureLaid();
            int any = -1, seen = -1;
            for (int i = 0; i < items.Count; i++)
            {
                if (!Same(items[i].Path, path)) continue;
                if (!boxes[i].IsEmpty) { if (!items[i].Twice) return i; if (seen < 0) seen = i; }
                else if (any < 0 || !items[i].Twice) any = i;
            }
            return seen >= 0 ? seen : any;
        }
        // the same, and a day that keeps it behind Show all is opened
        int Reach(string path)
        {
            int at = Place(path);
            if (at < 0 || !boxes[at].IsEmpty || !Wall || !opened.Add(groups[at])) return at;
            Relayout(); sc.Fit(); return Place(path);
        }

        void Run(int to)
        {
            int from = Find(anchorPath, anchorNow);
            if (from < 0) from = to;
            ticked = true; picked.Clear();
            for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++) if (!boxes[i].IsEmpty && items[i].Pile == null && (i == to || !items[i].Twice || items[i].Section == NewHead)) picked.Add(items[i].Path);
            atPath = items[to].Path; atNow = to; Invalidate();
        }

        // right-click: a tile inside the selection keeps it; another one becomes the selection
        void RightOn(int h)
        {
            atNow = anchorNow = h;
            if (items[h].Pile != null) return;
            if (!picked.Contains(items[h].Path)) { ticked = false; picked.Clear(); picked.Add(items[h].Path); }
            atPath = anchorPath = items[h].Path; Invalidate();
        }

        // ------------------------------------------------------------ keys (only while the Gallery itself has the focus)
        protected override bool IsInputKey(Keys k)
        {
            var key = k & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || key == Keys.Space || key == Keys.Enter
                || (key == Keys.Escape && picked.Count > 0) || base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            string act = null;
            if (e.Control && !e.Alt)
                act = e.KeyCode == Keys.C || e.KeyCode == Keys.Insert ? "copy" : e.KeyCode == Keys.X ? "cut" : e.KeyCode == Keys.V ? "paste" : e.KeyCode == Keys.Z ? "undo" : e.KeyCode == Keys.Y ? "redo" : null;
            if (e.Control && e.KeyCode == Keys.A) { PickAll(); e.Handled = true; return; }
            if (e.Shift && e.KeyCode == Keys.Insert) act = "paste";
            if (act == null && !e.Control)
                switch (e.KeyCode)
                {
                    case Keys.Space: act = "look"; break;
                    case Keys.Enter: act = "open"; break;
                    case Keys.Delete: act = "delete"; break;
                    case Keys.F2: act = "rename"; break;
                    case Keys.Back: act = "up"; break;
                    case Keys.Up when e.Alt: act = "up"; break;
                    case Keys.Escape: ClearPicked(); e.Handled = true; return;
                    case Keys.Left: Step(-1, e.Shift); e.Handled = true; return;
                    case Keys.Right: Step(1, e.Shift); e.Handled = true; return;
                    case Keys.Up: StepRow(-1, e.Shift); e.Handled = true; return;
                    case Keys.Down: StepRow(1, e.Shift); e.Handled = true; return;
                    case Keys.Home: Go(Next(-1, 1), e.Shift); e.Handled = true; return;
                    case Keys.End: Go(Next(items.Count, -1), e.Shift); e.Handled = true; return;
                }
            if (act == null) return;
            e.Handled = e.SuppressKeyPress = true;
            Act?.Invoke(act);
        }

        // the next tile that is shown, from i in a direction (-1 none)
        int Next(int i, int dir)
        {
            EnsureLaid();
            for (i += dir; i >= 0 && i < items.Count; i += dir) if (!boxes[i].IsEmpty) return i;
            return -1;
        }

        void Step(int dir, bool shift)
        {
            int at = Find(atPath, atNow);
            Go(at < 0 ? Next(-1, 1) : Next(at, dir), shift);
        }

        void StepRow(int dir, bool shift)
        {
            EnsureLaid();
            int at = Find(atPath, atNow);
            if (at < 0 || boxes[at].IsEmpty) { Go(Next(-1, 1), shift); return; }
            var from = boxes[at];
            int best = -1;
            for (int i = 0; i < items.Count; i++)
            {
                var b = boxes[i];
                if (b.IsEmpty || (dir > 0 ? b.Y <= from.Y : b.Y >= from.Y)) continue;
                if (best < 0) { best = i; continue; }
                int dy = Math.Abs(b.Y - from.Y), by = Math.Abs(boxes[best].Y - from.Y);
                if (dy < by || dy == by && Math.Abs(b.X - from.X) < Math.Abs(boxes[best].X - from.X)) best = i;
            }
            Go(best, shift);
        }

        void Go(int i, bool shift, bool keep = false)
        {
            if (i < 0) return;
            keyboard = true;
            if (shift) Run(i);
            else { if (!keep) { picked.Clear(); ticked = false; } atPath = anchorPath = items[i].Path; atNow = anchorNow = i; }
            var b = boxes[i];
            if (b.Y < sc.Value) sc.JumpTo(Math.Max(0, b.Y - HeadH));
            else if (b.Bottom > sc.Value + Height) sc.JumpTo(b.Bottom - Height + S(8));
            Invalidate();
        }

        // ------------------------------------------------------------ drag
        void DragPicked(GalleryItem it)
        {
            var files = picked.Contains(it.Path) ? Picked.Select(x => x.Path).ToList() : new List<string> { it.Path };
            FileActions.DragOut(this, files, MayDragMove?.Invoke(files) ?? false);
        }

        public GalleryItem FolderAt(Point p)
        {
            int h = Hit(p);
            return h >= 0 && items[h].Folder && items[h].Pile == null ? items[h] : null;
        }

        // ------------------------------------------------------------ painting
        internal static Color TagColour(string name) =>
            name == "red" ? Color.FromArgb(232, 84, 76) : name == "orange" ? Color.FromArgb(240, 140, 50) : name == "green" ? Color.FromArgb(62, 186, 110)
            : name == "blue" ? Color.FromArgb(76, 140, 240) : Color.FromArgb(160, 120, 230);

        void PaintHeads(Graphics g)
        {
            if (heads.Count == 0) return;
            if (fHead == null) { fHead = Theme.UiSemi(9.5f); Disposed += (o, e) => fHead.Dispose(); }
            bool big = flow != GalleryFlow.None && !Choosing;
            if (big && fBig == null) { fBig = Theme.UiSemi(12.7f); Disposed += (o, e) => fBig.Dispose(); }
            foreach (var (text, note, y, h) in heads)
            {
                int at = y - sc.Value;
                if (at + h < 0 || at > Height) continue;
                if (!big) { Ux.Text(g, text, fHead, new Rectangle(S(2), at, Width - S(16), h - S(4)), Theme.Sub, Ux.L); continue; }
                int w = Ux.Wide(text, fBig, Ux.L), top = at + h - S(32);
                Ux.Text(g, text, fBig, new Rectangle(S(1), top, w + S(4), S(26)), Theme.Text, Ux.L);
                Ux.Text(g, note, fSub, new Rectangle(S(1) + w + S(3), top + S(1), Math.Max(0, Width - w - S(34)), S(26)), Theme.Sub, Ux.L);
            }
        }
        Font fBig;

        // the selection, the tick, the tag dot, the dimming of cut files and the drop target, over a tile
        void PaintMarks(Graphics g, GalleryItem it, Rectangle r, bool hot, int radius, int i)
        {
            bool on = picked.Contains(it.Path);
            if (cut.Contains(it.Path)) Theme.Fill(g, r, Color.FromArgb(140, Theme.Card), radius);
            if (on || (keyboard && Same(it.Path, atPath)) || (DropOn != null && Same(it.Path, DropOn)))
                Theme.Stroke(g, Rectangle.Inflate(r, -1, -1), Theme.Accent, radius, Math.Max(2, 2 * s));
            if (on || hot || picked.Count > 0)
            {
                var t = TickRect(r, i);
                Kit.Dot(g, on ? Theme.Accent : Color.FromArgb(150, 20, 20, 20), t);
                Kit.Stroke(g, t, 999, Color.FromArgb(180, 255, 255, 255), Math.Max(1, s));
                if (on) Icons.Glyph(g, Glyphs.Check, fBadge, t, Theme.Ink);
            }
            if (!hot && Stars.Is(it.Path))   // top right, out of the way of the buttons a hover brings
            {
                var at = new Rectangle(r.Right - S(26), r.Y + S(8), S(18), S(18));
                Kit.Dot(g, Color.FromArgb(120, 20, 20, 20), at);
                Icons.Draw(g, "\uE735", at, Color.White, S(12));
            }
            if (Tags != null && Tags.TryGetValue(it.Path, out var tag))
            {
                var d = new Rectangle(r.Right - S(16), r.Bottom - (hot || it.Folder ? S(40) : S(16)), S(10), S(10));
                Kit.Dot(g, TagColour(tag), d);
                Kit.Stroke(g, d, 999, Color.FromArgb(160, 255, 255, 255), Math.Max(1, s));
            }
        }

        // a folder: its tab and front in the accent, a peek at what's inside, its name and how much is in it
        void PaintFolder(Graphics g, GalleryItem it, Rectangle r, bool hot)
        {
            var area = new RectangleF(r.X + S(12), r.Y + S(8), r.Width - S(24), r.Height - S(56));
            FolderArt.Draw(g, area, it.Peek, FolderArt.Lift(g, this, it.Path, hot), Repaint, it.Count < 0);
            var flags = Ux.L | TextFormatFlags.HorizontalCenter;
            Ux.Text(g, Path.GetFileName(it.Path), NameFont, new Rectangle(r.X + S(6), r.Bottom - S(45), r.Width - S(12), S(20)), Theme.Text, flags);
            string count = it.Count < 0 ? "Can't open it" : it.Count == 0 ? "Empty" : it.Count == 1 ? "1 item" : it.Count + " items";
            Ux.Text(g, count, fSub, new Rectangle(r.X + S(6), r.Bottom - S(26), r.Width - S(12), S(17)), Theme.Sub, flags);
        }
    }
}
