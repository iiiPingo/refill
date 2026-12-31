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
        readonly SmoothScroller sc;
        int scroll => sc.Value;
        Point downAt;
        int downRow = -1;
        const TextFormatFlags F = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        // a run of letters inside a name: no ellipsis, nothing trimmed
        const TextFormatFlags Piece = F | TextFormatFlags.VerticalCenter | TextFormatFlags.NoClipping;

        public FindList(float scale) : base(scale)
        {
            fName = Theme.Ui(10f); fBold = Theme.UiSemi(10f); fSub = Theme.Body(8.5f); fHead = Theme.UiSemi(8.75f); fIcon = Theme.SymbolFont(12f);
            SetStyle(ControlStyles.Selectable, false);
            sc = new SmoothScroller(this, () => MaxScroll) { S = v => S(v), Top = () => StatusH, Foot = () => FooterH };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) sc.Dispose();
            if (disposing) foreach (var f in new[] { fName, fBold, fSub, fHead, fIcon }) f.Dispose();
            base.Dispose(disposing);
        }

        int RowH(FindRow r) => r.Header != null ? S(26) : S(46);
        int StatusH => Status.Length > 0 ? S(20) : 0;
        int FooterH => Footer.Length > 0 ? S(30) : 0;
        // one left and one right edge: the rows end where the search field does, the scroll bar runs in the margin beside them,
        // and what is written in a row, a heading or the foot starts at the same place
        public const int BarRoom = 10, In = 10;
        int RowW => Math.Max(1, Width - S(BarRoom));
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
            sc.JumpTo(kept ? Math.Min(was, MaxScroll) : 0);
            if (kept) Reveal(Picked);
            Invalidate();
        }

        Rectangle RectOf(int i)
        {
            int y = StatusH - scroll;
            for (int k = 0; k < i; k++) y += RowH(Rows[k]);
            return new Rectangle(0, y, RowW, RowH(Rows[i]));
        }

        int At(Point p)
        {
            if (p.Y < StatusH || p.Y >= Height - FooterH) return -1;
            for (int i = 0; i < Rows.Count; i++) if (RectOf(i).Contains(p)) return Rows[i].Pickable ? i : -1;
            return -1;
        }

        public void PickOne(int i) { if (i < 0 || i >= Rows.Count) return; Marked.Clear(); if (Multi) Marked.Add(i); Picked = i; Step(0); Invalidate(); }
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
            if (r.Y - head < StatusH) sc.JumpTo(scroll - (StatusH - (r.Y - head)));
            else if (r.Bottom > Height - FooterH) sc.JumpTo(scroll + r.Bottom - (Height - FooterH));
        }

        public FindRow Current => Picked >= 0 && Picked < Rows.Count ? Rows[Picked] : null;
        public List<FindRow> Chosen => Multi && Marked.Count > 0 ? Marked.Where(i => i < Rows.Count).OrderBy(i => i).Select(i => Rows[i]).ToList()
            : Current != null ? new List<FindRow> { Current } : new List<FindRow>();
        public void MarkAll() { for (int i = 0; i < Rows.Count; i++) if (Rows[i].Pickable) Marked.Add(i); Invalidate(); }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); sc.Wheel(e.Delta, S(46) * 2); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); sc?.Fit(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (sc.MouseDown(e)) return;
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
            if (sc.MouseMove(e)) { Cursor = Cursors.Default; return; }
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
            if (sc.MouseUp(e)) return;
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

        // in the flat look Windows' text goes past the list's edge unless it is told not to
        static void Say(Graphics g, string t, Font f, Rectangle r, Color c, TextFormatFlags flags) => Ux.Text(g, t, f, r, c, GlassPen.Of(g) != null ? flags : flags & ~TextFormatFlags.NoClipping | TextFormatFlags.PreserveGraphicsClipping);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Back(g, this);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Width <= 0 || Height <= 0) return;
            if (Status.Length > 0) Say(g, Status, fSub, new Rectangle(S(In), 0, RowW - 2 * S(In), S(20)), Theme.Sub, Ux.L);
            var state = g.Save();
            g.SetClip(new Rectangle(0, StatusH, Width, ViewH), CombineMode.Intersect);
            if (Rows.Count == 0 && DropArea) DropHere(g, new Rectangle(0, StatusH, RowW, ViewH));
            else if (Rows.Count == 0) Say(g, Empty, fSub, new Rectangle(S(In), StatusH, RowW - 2 * S(In), S(56)), Theme.Dim, Ux.C);
            int y = StatusH - scroll;
            var pen = GlassPen.Of(g); var ends = default(GlassPen.Ends); bool asked = false;
            using (ListEnds.Fade(g, this, new Rectangle(0, StatusH, RowW, ViewH), scroll, MaxScroll - scroll, s))
            for (int i = 0; i < Rows.Count; i++)
            {
                var row = Rows[i];
                var r = new Rectangle(0, y, RowW, RowH(row));
                y += r.Height;
                if (r.Bottom <= StatusH || r.Top >= StatusH + ViewH) continue;
                if (pen != null) { if (!asked) { ends = pen.Soft; asked = true; } pen.Soft = ends.Near(pen.Glide(100 + i, i == Picked ? 1 : 0, 24, 1)); }
                if (row.Header != null) { Say(g, row.Header, fHead, new Rectangle(S(In), r.Y + S(5), RowW - 2 * S(In), S(20)), Theme.Dim, Ux.L); continue; }
                bool on = i == Picked || Marked.Contains(i);
                var tile = new RectangleF(r.X, r.Y + S(1), r.Width, r.Height - S(2));
                if (on) Theme.Fill(g, tile, Theme.Inner, S(12));
                Kit.Hover(g, tile, S(12), i == Picked, "row");
                if (Marked.Contains(i)) Theme.Stroke(g, new RectangleF(tile.X + .5f, tile.Y + .5f, tile.Width - 1, tile.Height - 1), Theme.Accent, S(12));
                Picture(g, row, new Rectangle(S(In), r.Y + (r.Height - S(32)) / 2, S(32), S(32)));
                int left = S(In + 32 + 12), right = RowW - S(In);
                if (on && i == Picked && row.Path != null && !Multi)
                {
                    const string hint = "Enter";
                    int hw = Ux.Wide(hint, fSub, F);
                    Say(g, hint, fSub, new Rectangle(right - hw - S(2), r.Y, hw + S(2), r.Height), Theme.Dim, Ux.R);
                    right -= hw + S(10);
                }
                if (row.Hit != null)
                {
                    DrawName(g, row.Hit, left, right, r.Y + S(6));
                    Say(g, ShortSub(row, right - left), fSub, new Rectangle(left, r.Y + S(26), right - left, S(18)), Theme.Dim, Ux.L);
                }
                else
                {
                    Say(g, row.Title, fName, new Rectangle(left, r.Y + S(6), right - left, S(20)), Theme.Text, Ux.L);
                    Say(g, row.Sub, fSub, new Rectangle(left, r.Y + S(26), right - left, S(18)), Theme.Dim, Ux.L);
                }
            }
            g.Restore(state);
            sc.DrawBar(g);
            if (Footer.Length > 0) Say(g, Footer, fSub, new Rectangle(S(In), Height - S(22), RowW - 2 * S(In), S(20)), Theme.Dim, Ux.L);
        }

        // a folder too long for the line keeps its last two names, the part that tells where the file is
        string ShortSub(FindRow row, int room)
        {
            string sub = row.Sub, dir = row.Hit.Item.Folder.TrimEnd('\\');
            if (Ux.Wide(sub, fSub) <= room || dir.Length < 4) return sub;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
            foreach (var said in new[] { dir, home.Length > 3 && dir.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + dir.Substring(home.Length) : dir })
            {
                int at = sub.IndexOf(said, StringComparison.OrdinalIgnoreCase);
                if (at < 0) continue;
                string last = System.IO.Path.GetFileName(dir), before = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(dir) ?? "");
                if (last.Length == 0 || before.Length == 0) return sub;
                string Put(string p) => sub.Substring(0, at) + p + sub.Substring(at + said.Length);
                string two = Put("\u2026\\" + before + "\\" + last);
                return Ux.Wide(two, fSub) <= room ? two : Put("\u2026\\" + last);
            }
            return sub;
        }

        // the Shelf with nothing on it: a place to drop files, which lights up while some are held over it
        public bool DropArea;
        bool over;
        public bool Over { get => over; set { if (over == value) return; over = value; Invalidate(); } }
        void DropHere(Graphics g, Rectangle r)
        {
            var pen = GlassPen.Of(g);
            float lit = pen != null ? pen.Glide("drop", 1, over ? 1 : 0, 19, .8f) : over ? 1 : 0;
            Kit.Fill(g, r, S(14), pen != null ? Kit.Alpha(Color.White, .05 + .07 * lit) : Kit.Mix(Theme.Card, Theme.CardHover, lit));
            Kit.Stroke(g, new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), S(14), pen != null ? Kit.Alpha(Color.White, .14 + .5 * lit) : over ? Theme.Accent : Theme.Border, Math.Max(1, s));
            int y = r.Y + (r.Height - S(92)) / 2;
            Icons.Draw(g, "\uE896", new RectangleF(r.X, y, r.Width, S(32)), Kit.Mix(Theme.Sub, Theme.Text, lit), S(28));
            Say(g, "Drag files here,", fBold, new Rectangle(r.X + S(In), y + S(44), r.Width - 2 * S(In), S(22)), Theme.Text, Ux.C);
            Say(g, "then drag them out where you need them", fSub, new Rectangle(r.X + S(In), y + S(68), r.Width - 2 * S(In), S(20)), Theme.Sub, Ux.C);
        }

        void Picture(Graphics g, FindRow row, Rectangle box)
        {
            string path = row.Path;
            if (path != null && !row.Hit.Item.IsDir && RowThumbs.KindOf(path) != null)
            {
                var thumb = RowThumbs.Get(path, box.Width, Repaint);
                if (thumb != null) { RowThumbs.Draw(g, thumb, box, S(7)); return; }
            }
            // text files get Refill's own icon: Windows shows whatever app took them over (a PDF reader for .md)
            bool words = path != null && !row.Hit.Item.IsDir && QuickLookView.TextEndings.Contains((row.Hit.Item.Ext ?? "").TrimStart('.').ToLowerInvariant());
            if (row.Hit != null && row.Hit.Item.IsDir) { FolderArt.Draw(g, RectangleF.Inflate(box, S(3), S(3)), FolderPeek.Get(path, Repaint), FolderArt.Lift(g, this, path, false), Repaint); return; }
            if (row.Hit != null && !words)
            {
                var icon = FileIcons.Get(row.Hit.Item.Ext, row.Hit.Item.IsDir);
                if (icon != null) { RowThumbs.Draw(g, icon, box, 0); return; }
            }
            var kind = words ? Kind.Documents : row.Hit == null ? Kind.Other : row.Hit.Item.IsDir ? Kind.Folders : Classifier.ByExtension(path) ?? Kind.Other;
            var tint = Theme.KindTint(kind);
            Theme.Fill(g, box, Color.FromArgb(40, tint), S(8));
            string glyph = row.Download != null ? "\uE896" : row.Do != null ? Glyphs.Settings : row.Hit != null && row.Hit.Item.IsDir ? Glyphs.Folder : Glyphs.Of(kind);
            Icons.Glyph(g, glyph, fIcon, box, tint);
        }

        void Repaint() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate); } catch (Exception hid) { Log.Hidden(hid); } }

        // the name in pieces, the matched letters bold on the marker
        void DrawName(Graphics g, FindHit hit, int left, int right, int y)
        {
            string name = hit.Item.Name;
            foreach (char c in name)
                if (c >= '\u0590' && c <= '\u08FF')   // right to left: keep the whole word together so letters join and order stays intact
                {
                    Say(g, name, fName, new Rectangle(left, y, Math.Max(0, right - left), S(20)), Theme.Text, Ux.L);
                    return;
                }
            var lit = new bool[name.Length];
            foreach (var (at, len) in hit.Marks) for (int k = Math.Max(0, at); k < Math.Min(name.Length, at + len); k++) lit[k] = true;
            int x = left;
            for (int a = 0; a < name.Length && x < right;)
            {
                int b = a + 1;
                while (b < name.Length && lit[b] == lit[a]) b++;
                var font = lit[a] ? fBold : fName;
                string piece = name.Substring(a, b - a);
                int w = GlassPen.Of(g) != null ? (int)Math.Round(GlassPen.Wide(piece, font)) : Ux.Wide(piece + piece, font, F) - Ux.Wide(piece, font, F);   // Windows adds a margin to each measure: this leaves it out
                var at = new Rectangle(x, y, Math.Min(w + 1, right - x), S(20));
                var how = x + w > right ? Ux.L : Piece;
                Say(g, piece, font, at, Theme.Text, how);
                if (lit[a]) Marker.Over(g, new RectangleF(x, y + S(1), Math.Min(w, right - x), S(18)), S(4), (ink, more) => Say(g, piece, font, at, ink, how | more));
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
            ClientSize = new Size(S(660), Tall(lastH > 0 ? lastH : 470));
            WindowRise.Ready(this);
            box = new DarkBox(s) { Location = new Point(S(14), S(14)), Size = new Size(S(632), S(40)) };
            box.Box.HandleCreated += (o, e) => Ux.Cue(box.Box, "Search your files. Try: pdf last week, big video, from youtube");
            box.Box.TextChanged += (o, e) => { lastMove = lastDelete = null; Ask(); };
            box.Box.KeyDown += OnKey;
            Controls.Add(box);
            List = new FindList(s) { Location = new Point(S(14), S(62)), Size = new Size(S(632 + FindList.BarRoom), S(470)), Footer = "Enter opens · Ctrl+Enter shows in folder · Ctrl+Space quick look · Ctrl+S Shelf · right-click for more" };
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
            // it comes up at its final size: with the first rows in it, or as tall as last time when they take longer than a blink
            var wait = new System.Windows.Forms.Timer { Interval = 90 };
            wait.Tick += (o, a) => { wait.Dispose(); ComeUp(); };
            wait.Start();
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); box.Box.Focus(); }
        protected override void OnPaintBackground(PaintEventArgs e) => Theme.Back(e.Graphics, this);

        bool up, leaving;
        void ComeUp() { if (up || IsDisposed) return; up = true; WindowRise.In(this, s); }

        // gone for everyone at once (the key opens a new one, what was picked opens); only the picture takes a moment to fade
        public new void Close()
        {
            if (leaving || IsDisposed) return;
            leaving = true;
            cts?.Cancel();
            host.Closed(this);
            WindowRise.Out(this, () => { if (!IsDisposed) base.Close(); });
        }

        void LostFocusCheck()
        {
            if (IsDisposed || leaving || holding || ActiveForm == this) return;
            if (menu != null && KitMenu.IsOpen(menu)) return;
            // its own quick look is still up: a rename or a delete from there ends the hold, not the quick look
            if (LookWindow.Current is LookWindow look && !look.IsDisposed && look.Owner == this) return;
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
            if (IsDisposed || leaving || !IsHandleCreated) return;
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
            if (first) { lastH = (int)Math.Round(List.Height / s); first = false; }
            ComeUp();
        }

        static int lastH;          // how tall the list was when it last opened, in units
        bool first = true;
        int Tall(int list) => S(62) + S(list) + S(8);
        void Fit()
        {
            int h = Math.Min(S(470), List.Wanted);
            List.Size = new Size(S(632 + FindList.BarRoom), h);
            ClientSize = new Size(ClientSize.Width, S(62) + h + S(8));
            List.Invalidate();
        }

        void Say(string text) { if (IsDisposed) return; List.Status = text; Fit(); }
        void Back(string text) { if (IsDisposed) return; Activate(); Say(text); }   // from a menu: the box takes the keys again

        // ------------------------------------------------------------ keys
        // the same quick look as in Refill's own window; this box waits behind it
        void Look(FindRow row)
        {
            if (System.IO.Directory.Exists(row.Path)) { Say("That's a folder. Enter opens it."); return; }
            var files = List.Rows.Select(r => r.Path).Where(p => p != null && !System.IO.Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            holding = true;
            LookWindow.Open(this, files, Math.Max(0, files.IndexOf(row.Path)), s, (verb, path) =>
            {
                var at = List.Rows.FirstOrDefault(r => r.Path == path);
                if (at == null || IsDisposed) return;
                if (verb == "open") Open(at); else if (verb == "rename") Rename(at); else if (verb == "delete") Delete(at); else if (verb == "move") MoveTo(at);
            }, path =>
            {
                holding = false;
                int i = List.Rows.FindIndex(r => r.Path == path);
                if (i >= 0) List.PickOne(i);
                Activate(); box.Box.Focus();
            });
        }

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
            else if (ctrl && e.KeyCode == Keys.S)
            {
                // puts the file on it; pressed again (or with nothing to put there) it opens
                if (row?.Path == null || ShelfStore.Add(new[] { row.Path }) == 0) { host.ShowShelf(); Close(); }
                else Say("Put on the Shelf. Ctrl+S again opens it.");
            }
            else if (ctrl && e.KeyCode == Keys.Space) { if (row?.Path != null) Look(row); }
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
            if (!row.Hit.Item.IsDir) m.Item("Quick look  (Ctrl+Space)", () => Look(row), s);
            if (may) m.Item("Move to…", () => MoveTo(row), s);
            m.StarItem(new[] { path }, s);
            m.SendToPhone(new[] { path }, s);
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
