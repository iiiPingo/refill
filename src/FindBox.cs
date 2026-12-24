using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    class FindRow
    {
        public string Header;                 // a group's name (not pickable)
        public FindHit Hit;                   // a file or folder
        public DlItem Download;               // something still downloading
        public string Title = "", Sub = "";   // a download or an action
        public Action Do;                     // an action row
        public bool Pickable => Header == null;
        public string Path => Hit?.Item.Path;
    }

    // the rows of the search box and of the Shelf: header rows, then a preview or icon, the name with the matched letters
    // lit, and one line under it
    class FindList : MbControl
    {
        public List<FindRow> Rows = new List<FindRow>();
        public int Picked = -1;
        public readonly HashSet<int> Marked = new HashSet<int>();   // the Shelf's multi-selection
        public bool Multi;
        public string Status = "", Footer = "", Empty = "";
        public event Action<FindRow> Run;
        public event Action<FindRow, Point> Menu;
        public event Action<FindRow> DragOut;
        readonly Font fName, fBold, fSub, fHead, fIcon;
        int scroll;
        Point downAt;
        int downRow = -1;
        const TextFormatFlags F = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        // a run of letters inside a name: no ellipsis, nothing trimmed
        const TextFormatFlags Piece = F | TextFormatFlags.VerticalCenter | TextFormatFlags.NoClipping;

        public FindList(float scale) : base(scale)
        {
            fName = Theme.Ui(10f); fBold = Theme.UiSemi(10f); fSub = Theme.Body(8.5f); fHead = Theme.UiSemi(8.75f); fIcon = Theme.SymbolFont(12f);
            SetStyle(ControlStyles.Selectable, false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (var f in new[] { fName, fBold, fSub, fHead, fIcon }) f.Dispose();
            base.Dispose(disposing);
        }

        int RowH(FindRow r) => r.Header != null ? S(26) : S(46);
        int StatusH => Status.Length > 0 ? S(20) : 0;
        int FooterH => Footer.Length > 0 ? S(28) : 0;
        public int Wanted => StatusH + FooterH + (Rows.Count == 0 ? S(56) : Rows.Sum(RowH)) + S(4);
        int ViewH => Math.Max(1, Height - StatusH - FooterH);
        int MaxScroll => Math.Max(0, Rows.Sum(RowH) - ViewH);

        // same = the answer to the same words again (a fresher list): the row he is on stays picked, and in view
        public void Set(List<FindRow> rows, bool same = false)
        {
            string on = same ? Current?.Path : null;
            int was = scroll;
            Rows = rows;
            Picked = string.IsNullOrEmpty(on) ? -1 : rows.FindIndex(r => r.Pickable && string.Equals(r.Path, on, StringComparison.OrdinalIgnoreCase));
            bool kept = Picked >= 0;
            if (!kept) Picked = rows.FindIndex(r => r.Pickable);
            Marked.Clear();
            scroll = kept ? Math.Min(was, MaxScroll) : 0;
            if (kept) Reveal(Picked);
            Invalidate();
        }

        Rectangle RectOf(int i)
        {
            int y = StatusH - scroll;
            for (int k = 0; k < i; k++) y += RowH(Rows[k]);
            return new Rectangle(0, y, Width, RowH(Rows[i]));
        }

        int At(Point p)
        {
            if (p.Y < StatusH || p.Y >= Height - FooterH) return -1;
            for (int i = 0; i < Rows.Count; i++) if (RectOf(i).Contains(p)) return Rows[i].Pickable ? i : -1;
            return -1;
        }

        public void Step(int by)
        {
            var picks = Enumerable.Range(0, Rows.Count).Where(i => Rows[i].Pickable).ToList();
            if (picks.Count == 0) return;
            int at = Math.Max(0, picks.IndexOf(Picked));
            Picked = picks[Math.Max(0, Math.Min(picks.Count - 1, at + by))];
            Reveal(Picked);
            Invalidate();
        }

        void Reveal(int i)
        {
            var r = RectOf(i);
            int head = i > 0 && Rows[i - 1].Header != null ? RowH(Rows[i - 1]) : 0;
            if (r.Y - head < StatusH) scroll = Math.Max(0, scroll - (StatusH - (r.Y - head)));
            else if (r.Bottom > Height - FooterH) scroll = Math.Min(MaxScroll, scroll + r.Bottom - (Height - FooterH));
        }

        public FindRow Current => Picked >= 0 && Picked < Rows.Count ? Rows[Picked] : null;
        public List<FindRow> Chosen => Multi && Marked.Count > 0 ? Marked.Where(i => i < Rows.Count).OrderBy(i => i).Select(i => Rows[i]).ToList()
            : Current != null ? new List<FindRow> { Current } : new List<FindRow>();
        public void MarkAll() { for (int i = 0; i < Rows.Count; i++) if (Rows[i].Pickable) Marked.Add(i); Invalidate(); }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); scroll = Math.Max(0, Math.Min(MaxScroll, scroll - e.Delta / 2)); Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = At(e.Location);
            downRow = i; downAt = e.Location;
            if (i < 0) return;
            if (Multi && (ModifierKeys & Keys.Control) != 0) { if (!Marked.Remove(i)) Marked.Add(i); }
            else if (Multi && (ModifierKeys & Keys.Shift) != 0 && Picked >= 0) { for (int k = Math.Min(i, Picked); k <= Math.Max(i, Picked); k++) if (Rows[k].Pickable) Marked.Add(k); }
            else if (!Marked.Contains(i)) Marked.Clear();
            Picked = i;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (downRow >= 0 && e.Button == MouseButtons.Left && Rows.Count > downRow && Rows[downRow].Path != null
                && (Math.Abs(e.X - downAt.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - downAt.Y) > SystemInformation.DragSize.Height))
            {
                var r = Rows[downRow]; downRow = -1;
                DragOut?.Invoke(r);
                return;
            }
            int i = At(e.Location);
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
            if (!Multi && e.Button == MouseButtons.None && i >= 0 && i != Picked) { Picked = i; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int i = At(e.Location), was = downRow;
            downRow = -1;
            if (i < 0 || i != was) return;
            if (e.Button == MouseButtons.Right) Menu?.Invoke(Rows[i], PointToScreen(e.Location));
            else if (e.Button == MouseButtons.Left && !Multi) Run?.Invoke(Rows[i]);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int i = At(e.Location);
            if (Multi && i >= 0 && e.Button == MouseButtons.Left) Run?.Invoke(Rows[i]);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Back(g, this);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Width <= 0 || Height <= 0) return;
            if (Status.Length > 0) Ux.Text(g, Status, fSub, new Rectangle(S(4), 0, Width - S(8), S(20)), Theme.Sub, Ux.L);
            var state = g.Save();
            g.SetClip(new Rectangle(0, StatusH, Width, ViewH), CombineMode.Intersect);
            if (Rows.Count == 0) Ux.Text(g, Empty, fSub, new Rectangle(S(8), StatusH, Width - S(16), S(56)), Theme.Dim, Ux.C);
            int y = StatusH - scroll;
            var pen = GlassPen.Of(g); var ends = default(GlassPen.Ends); bool asked = false;
            using (ListEnds.Fade(g, this, new Rectangle(0, StatusH, Width, ViewH), scroll, MaxScroll - scroll, s))
            for (int i = 0; i < Rows.Count; i++)
            {
                var row = Rows[i];
                var r = new Rectangle(0, y, Width, RowH(row));
                y += r.Height;
                if (r.Bottom < StatusH || r.Top > Height - FooterH) continue;
                if (pen != null) { if (!asked) { ends = pen.Soft; asked = true; } pen.Soft = ends.Near(pen.Glide(100 + i, i == Picked ? 1 : 0, 24, 1)); }
                if (row.Header != null) { Ux.Text(g, row.Header, fHead, new Rectangle(S(8), r.Y + S(5), Width - S(16), S(20)), Theme.Dim, Ux.L); continue; }
                bool on = i == Picked || Marked.Contains(i);
                if (on) Theme.Fill(g, new RectangleF(r.X, r.Y + S(1), r.Width - 1, r.Height - S(2)), Theme.Inner, S(9));
                Kit.Hover(g, new RectangleF(r.X, r.Y + S(1), r.Width - 1, r.Height - S(2)), S(9), i == Picked, "row");
                if (Marked.Contains(i)) Theme.Stroke(g, new RectangleF(r.X, r.Y + S(1), r.Width - 1, r.Height - S(2)), Theme.Accent, S(9));
                Picture(g, row, new Rectangle(S(8), r.Y + (r.Height - S(32)) / 2, S(32), S(32)));
                int left = S(52), right = Width - S(10);
                if (on && i == Picked && row.Path != null && !Multi)
                {
                    const string hint = "Enter";
                    int hw = Ux.Wide(hint, fSub, F);
                    Ux.Text(g, hint, fSub, new Rectangle(right - hw - S(2), r.Y, hw + S(2), r.Height), Theme.Dim, Ux.R);
                    right -= hw + S(10);
                }
                if (row.Hit != null)
                {
                    DrawName(g, row.Hit, left, right, r.Y + S(6));
                    Ux.Text(g, row.Sub, fSub, new Rectangle(left, r.Y + S(26), right - left, S(18)), Theme.Dim, Ux.L);
                }
                else
                {
                    Ux.Text(g, row.Title, fName, new Rectangle(left, r.Y + S(6), right - left, S(20)), Theme.Text, Ux.L);
                    Ux.Text(g, row.Sub, fSub, new Rectangle(left, r.Y + S(26), right - left, S(18)), Theme.Dim, Ux.L);
                }
            }
            g.Restore(state);
            if (Footer.Length > 0) Ux.Text(g, Footer, fSub, new Rectangle(S(4), Height - S(22), Width - S(8), S(20)), Theme.Dim, Ux.C);
        }

        void Picture(Graphics g, FindRow row, Rectangle box)
        {
            string path = row.Path;
            if (path != null && !row.Hit.Item.IsDir && RowThumbs.KindOf(path) != null)
            {
                var thumb = RowThumbs.Get(path, box.Width, Repaint);
                if (thumb != null) { RowThumbs.Draw(g, thumb, box, S(7)); return; }
            }
            if (row.Hit != null)
            {
                var icon = FileIcons.Get(row.Hit.Item.Ext, row.Hit.Item.IsDir);
                if (icon != null) { RowThumbs.Draw(g, icon, box, 0); return; }
            }
            var kind = row.Hit == null ? Kind.Other : row.Hit.Item.IsDir ? Kind.Folders : Classifier.ByExtension(path) ?? Kind.Other;
            var tint = Theme.KindTint(kind);
            Theme.Fill(g, box, Color.FromArgb(40, tint), S(8));
            string glyph = row.Download != null ? "\uE896" : row.Do != null ? Glyphs.Settings : row.Hit != null && row.Hit.Item.IsDir ? Glyphs.Folder : Glyphs.Of(kind);
            Icons.Glyph(g, glyph, fIcon, box, tint);
        }

        void Repaint() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate); } catch (Exception hid) { Log.Hidden(hid); } }

        // the name in pieces, the matched letters bold in the accent
        void DrawName(Graphics g, FindHit hit, int left, int right, int y)
        {
            string name = hit.Item.Name;
            var lit = new bool[name.Length];
            foreach (var (at, len) in hit.Marks) for (int k = Math.Max(0, at); k < Math.Min(name.Length, at + len); k++) lit[k] = true;
            int x = left;
            for (int a = 0; a < name.Length && x < right;)
            {
                int b = a + 1;
                while (b < name.Length && lit[b] == lit[a]) b++;
                var font = lit[a] ? fBold : fName;
                string piece = name.Substring(a, b - a);
                int w = GlassPen.Of(g) != null ? (int)Math.Round(GlassPen.Wide(piece, font)) : Ux.Wide(piece, font, F);
                Ux.Text(g, piece, font, new Rectangle(x, y, Math.Min(w + 1, right - x), S(20)), lit[a] ? Theme.AccentText : Theme.Text, x + w > right ? Ux.L : Piece);
                x += w;
                a = b;
            }
        }
    }

    // ---------------------------------------------------------------- the search box itself
    class FindBox : Form, IScaled
    {
        readonly float s;
        public float GlassScale => s;
        int S(float v) => (int)Math.Round(v * s);
        readonly FindHost host;
        readonly DarkBox box;
        public readonly FindList List;
        int asked;
        CancellationTokenSource cts;
        bool holding;          // a menu, a folder picker or a drag is open: losing the focus doesn't close it
        ToolStripDropDown menu;
        System.Windows.Forms.Timer menuWatch;
        string lastMove;       // Ctrl+Z puts it back until he types again
        string lastDelete;     // and the same for a Delete (its History batch)
        int top;

        public FindBox(FindHost owner, float scale)
        {
            host = owner; s = scale;
            Text = "Refill search";
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            ClientSize = new Size(S(660), S(400));
            box = new DarkBox(s) { Location = new Point(S(14), S(14)), Size = new Size(S(632), S(40)) };
            box.Box.HandleCreated += (o, e) => Ux.Cue(box.Box, "Search your files. Try: pdf last week, big video, from youtube");
            box.Box.TextChanged += (o, e) => { lastMove = lastDelete = null; Ask(); };
            box.Box.KeyDown += OnKey;
            Controls.Add(box);
            List = new FindList(s) { Location = new Point(S(10), S(62)), Footer = "Enter opens · Ctrl+Enter shows in folder · Ctrl+C copies · Ctrl+S Shelf · right-click for more" };
            List.Run += Open;
            List.Menu += ShowMenu;
            List.DragOut += r =>
            {
                holding = true;
                var effect = FindActions.Drag(List, new[] { r.Path }, false);
                holding = false;
                if (effect != DragDropEffects.None) { FindOpened.Note(r.Path); Close(); }
                else Activate();
            };
            Controls.Add(List);
            Deactivate += (o, e) => BeginInvoke((Action)LostFocusCheck);
        }

        public void Place(Screen screen)
        {
            var wa = screen.WorkingArea;
            top = wa.Top + (int)(wa.Height * 0.16);
            Location = new Point(wa.Left + (wa.Width - Width) / 2, top);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try { int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); int edge = Theme.EdgeRef(Theme.Bg); Native.DwmSetWindowAttribute(Handle, 34, ref edge, 4); }
            catch (Exception hid) { Log.Hidden(hid); }
            GlassUi.Wear(this);
            Ask();
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); box.Box.Focus(); }
        protected override void OnPaintBackground(PaintEventArgs e) => Theme.Back(e.Graphics, this);

        void LostFocusCheck()
        {
            if (IsDisposed || holding || ActiveForm == this) return;
            if (menu != null && KitMenu.IsOpen(menu)) return;
            Close();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            cts?.Cancel();
            menuWatch?.Dispose();
            host.Closed(this);
        }

        // ------------------------------------------------------------ results (worked out off the window's thread; the newest wins)
        public void Ask()
        {
            if (IsDisposed || !IsHandleCreated) return;
            string text = box.Box.Text;
            int mine = Interlocked.Increment(ref asked);
            cts?.Cancel();
            cts = new CancellationTokenSource();
            var ct = cts.Token;
            Task.Run(() =>
            {
                try
                {
                    var rows = host.Results(text, ct, out string status, out string empty);
                    if (mine != Volatile.Read(ref asked) || IsDisposed) return;
                    BeginInvoke((Action)(() => { if (mine == asked && !IsDisposed) { Show(rows, status, empty, text == shownFor); shownFor = text; } }));
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Crash(ex); }
            });
        }

        string shownFor;
        void Show(List<FindRow> rows, string status, string empty, bool same = false)
        {
            List.Status = status; List.Empty = empty;
            foreach (var r in rows) if (r.Header == null && r.Hit == null && r.Do != null && r.Title == FindHost.InsideOff) r.Do = () => { host.TurnContentOn(); Ask(); };
            List.Set(rows, same);
            Fit();
        }

        void Fit()
        {
            int h = Math.Min(S(470), List.Wanted);
            List.Size = new Size(S(640), h);
            ClientSize = new Size(ClientSize.Width, S(62) + h + S(6));
            List.Invalidate();
        }

        void Say(string text) { if (IsDisposed) return; List.Status = text; Fit(); }
        void Back(string text) { if (IsDisposed) return; Activate(); Say(text); }   // from a menu: the box takes the keys again

        // ------------------------------------------------------------ keys
        void OnKey(object o, KeyEventArgs e)
        {
            bool ctrl = e.Control && !e.Alt, noText = box.Box.SelectionLength == 0;
            var row = List.Current;
            bool handled = true;
            if (e.KeyCode == Keys.Down) List.Step(1);
            else if (e.KeyCode == Keys.Up) List.Step(-1);
            else if (e.KeyCode == Keys.PageDown) List.Step(6);
            else if (e.KeyCode == Keys.PageUp) List.Step(-6);
            else if (e.KeyCode == Keys.Escape) { if (box.Box.Text.Length > 0) box.Box.Clear(); else Close(); }
            else if (e.KeyCode == Keys.Enter) { if (row != null) { if (ctrl && row.Path != null) Reveal(row.Path); else Open(row); } }
            else if (ctrl && e.Shift && e.KeyCode == Keys.S) { host.ShowShelf(); Close(); }
            else if (ctrl && e.KeyCode == Keys.S && row?.Path != null) { ShelfStore.Add(new[] { row.Path }); Say("Put on the Shelf. Ctrl+Shift+S shows it."); }
            else if (ctrl && e.Shift && e.KeyCode == Keys.C && row?.Path != null) { try { Clipboard.SetText(row.Path); Say("Path copied"); } catch (Exception hid) { Log.Hidden(hid); } }
            else if (ctrl && e.KeyCode == Keys.C && noText && row?.Path != null) Say(FindActions.Copy(new[] { row.Path }) ?? "Copied " + row.Hit.Item.Name);
            else if (ctrl && e.KeyCode == Keys.X && noText && row?.Path != null) Say(FindActions.Cut(new[] { row.Path }) ?? "Cut " + row.Hit.Item.Name + ". Paste it where it should go.");
            else if (ctrl && e.KeyCode == Keys.V && ClipboardName() is string name) { box.Box.Text = name; box.Box.SelectionStart = name.Length; }
            else if (ctrl && e.KeyCode == Keys.M && row?.Path != null) MoveTo(row);
            else if (ctrl && e.KeyCode == Keys.Z && lastMove != null) UndoMove();
            else if (ctrl && e.KeyCode == Keys.Z && lastDelete != null) UndoDelete();
            else if ((e.KeyCode == Keys.Apps || e.Shift && e.KeyCode == Keys.F10) && row != null) ShowMenu(row, List.PointToScreen(new Point(S(60), S(40))));
            else handled = false;
            if (handled) { e.Handled = true; e.SuppressKeyPress = true; }
        }

        // a file copied in Explorer and pasted here: search for its name
        static string ClipboardName()
        {
            try
            {
                if (!Clipboard.ContainsFileDropList()) return null;
                var first = Clipboard.GetFileDropList().Cast<string>().FirstOrDefault();
                return first == null ? null : System.IO.Path.GetFileNameWithoutExtension(first);
            }
            catch (Exception hid) { Log.Hidden(hid); return null; }
        }

        void Open(FindRow row)
        {
            if (row.Do != null) { row.Do(); return; }
            if (row.Download != null)
            {
                if (!Peek.CanWatch(row.Download)) { Say("Still downloading"); return; }
                host.Watch(row.Download.Id); Close(); return;
            }
            if (row.Path == null) return;
            if (!Paths.Exists(row.Path)) { Say("That isn't there anymore."); host.Stale(); Ask(); return; }
            FindOpened.Note(row.Path);
            Close();
            FindActions.Open(row.Path);
        }

        void Reveal(string path) { FindOpened.Note(path); Close(); FindActions.Reveal(path); }

        void MoveTo(FindRow row)
        {
            string path = row.Path;
            if (!FindActions.MayChange(path)) { Say(FindActions.WhyNot(path)); return; }
            holding = true;
            string dir = FolderPicker.Pick(this, "Move " + row.Hit.Item.Name + " to", System.IO.Path.GetDirectoryName(path));
            holding = false;
            Activate();
            if (dir == null) return;
            Say("Moving " + row.Hit.Item.Name);
            host.Move(path, dir, (batch, error) =>
            {
                if (IsDisposed) return false;
                if (batch != null) { lastDelete = null; lastMove = batch; host.Stale(); }   // some of it moved: that can be put back
                if (error != null) Say(error);
                else { host.Stale(); Say("Moved to " + System.IO.Path.GetFileName(dir.TrimEnd('\\')) + ". Ctrl+Z puts it back."); }
                return true;
            });
        }

        // the question takes the focus: the box stays open until it's answered
        void Delete(FindRow row)
        {
            holding = true;
            Activate();
            FileByHand.Delete(this, host.History, new[] { row.Path }, s, why => Say(why), r =>
            {
                if (IsDisposed) return;
                holding = false;
                Activate();
                if (r == null) return;
                if (r.Paths.Count == 0) { Say(r.Errors.FirstOrDefault() ?? "It wasn't deleted."); return; }
                lastMove = null; lastDelete = r.Batch;
                host.Stale();
                List.Set(List.Rows.Where(x => x.Path != row.Path).ToList());
                Say("Deleted " + row.Hit.Item.Name + ". Ctrl+Z brings it back.");
            });
        }

        void UndoDelete()
        {
            string batch = lastDelete; lastDelete = null;
            Undo(batch, "Brought back");
        }

        void Rename(FindRow row)
        {
            holding = true;
            string to = FileByHand.Rename(this, host.History, row.Path, s, why => Say(why));
            holding = false;
            Activate();
            if (to == null) return;
            host.Stale();
            Ask();
        }

        void UndoMove()
        {
            string batch = lastMove; lastMove = null;
            Undo(batch, "Put back");
        }

        void Undo(string batch, string said)
        {
            Say("Undoing");
            host.Undo(batch, r =>
            {
                host.Stale();
                if (IsDisposed) return;
                Ask();
                Say(r.Ok ? said : r.Errors[0]);
            });
        }

        void ShowMenu(FindRow row, Point at)
        {
            if (row.Path == null) return;
            var m = Menus.Make(s);
            string path = row.Path, name = row.Hit.Item.Name;
            bool may = FindActions.MayChange(path);
            m.Head(name.Length > 48 ? name.Substring(0, 45) + "…" : name, s);
            m.Icons(s, () => Open(row),
                () => Back(FindActions.Copy(new[] { path }) ?? "Copied " + name),
                may ? () => Back(FindActions.Cut(new[] { path }) ?? "Cut " + name) : (Action)null,
                may ? () => Rename(row) : (Action)null,
                () => Delete(row),
                may ? null : FindActions.WhyNot(path));
            m.Item("Show in folder", () => Reveal(path), s);
            if (may) m.Item("Move to…", () => MoveTo(row), s);
            var more = m.Sub("More", s).DropDown;
            more.Item("Copy path", () => { try { Clipboard.SetText(path); Back("Path copied"); } catch (Exception hid) { Log.Hidden(hid); } }, s);
            more.Item("Put on the Shelf", () => { ShelfStore.Add(new[] { path }); Back("Put on the Shelf"); }, s);
            more.Item("Open the Shelf", () => { host.ShowShelf(); Close(); }, s);
            menu = m;
            KitMenu.Open(m, at);
            // closed by a click elsewhere, this box never hears about it: look until the menu is gone
            menuWatch?.Dispose();
            menuWatch = new System.Windows.Forms.Timer { Interval = 200 };
            menuWatch.Tick += (o, e) => { if (menu == null || !KitMenu.IsOpen(menu) && !m.Visible) { menuWatch.Stop(); menu = null; LostFocusCheck(); } };
            menuWatch.Start();
        }
    }
}
