using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    sealed class LatestFile
    {
        public string Path = "";
        public DateTime When;   // UTC
    }

    // The newest files: what finished downloading, and where Refill sorted it. Read when the strip opens, never kept up.
    static class LatestFiles
    {
        public const int Most = 40;

        public static List<LatestFile> List(IEnumerable<DlItem> downloads, IReadOnlyList<MoveRecord> moves, int most = Most)
        {
            var found = new Dictionary<string, LatestFile>(StringComparer.OrdinalIgnoreCase);
            void Add(string path, DateTime when)
            {
                if (string.IsNullOrEmpty(path)) return;
                if (!found.TryGetValue(path, out var had)) found[path] = new LatestFile { Path = path, When = when };
                else if (when > had.When) had.When = when;
            }
            foreach (var d in downloads ?? Enumerable.Empty<DlItem>())
                if (d.State == "done") Add(d.Path, d.Finished);
            if (moves != null)
            {
                History.MarkMovedOn(moves);
                foreach (var m in moves)
                    if (m.State == MoveState.Done && !m.MovedOn) Add(m.To, m.When);
            }
            var list = new List<LatestFile>();
            foreach (var f in found.Values.OrderByDescending(f => f.When).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
            {
                if (!Paths.Exists(f.Path)) continue;   // moved or deleted since
                list.Add(f);
                if (list.Count >= most) break;
            }
            return list;
        }

        // under the mouse when there is room, else over it, and always wholly on that screen
        public static Point Spot(Point mouse, Size size, Rectangle area, int gap)
        {
            int x = mouse.X - size.Width / 2;
            x = Math.Max(area.Left + gap, Math.Min(x, area.Right - size.Width - gap));
            int y = mouse.Y + gap;
            if (y + size.Height > area.Bottom - gap) y = mouse.Y - gap - size.Height;
            y = Math.Max(area.Top + gap, Math.Min(y, area.Bottom - size.Height - gap));
            return new Point(x, y);
        }

        // Where he put it, kept as a share of the room it had: an edge stays an edge when the strip is wider, the screen
        // is set to another size or the taskbar moves. Both ways it ends up wholly inside the area
        const int Whole = 10000;
        public static Point Inside(Point at, Size size, Rectangle area) => new Point(Math.Max(area.Left, Math.Min(at.X, area.Right - size.Width)), Math.Max(area.Top, Math.Min(at.Y, area.Bottom - size.Height)));
        public static Point Share(Point at, Size size, Rectangle area)
        {
            at = Inside(at, size, area);
            int Of(int from, int room) => room <= 0 ? 0 : (int)Math.Round(from * (double)Whole / room);
            return new Point(Of(at.X - area.Left, area.Width - size.Width), Of(at.Y - area.Top, area.Height - size.Height));
        }
        public static Point From(Point share, Size size, Rectangle area)
        {
            int Of(int part, int room) => (int)Math.Round(Math.Max(0, Math.Min(Whole, part)) * (double)Math.Max(0, room) / Whole);
            return Inside(new Point(area.Left + Of(share.X, area.Width - size.Width), area.Top + Of(share.Y, area.Height - size.Height)), size, area);
        }
    }

    // One row at the mouse: a picture and a name each, a title over them and "All files" top right. Drag one out, Enter or a double click
    // opens it, Ctrl+C copies it, Space looks, Esc, the X or a click elsewhere closes. Arrows and the wheel go to older ones.
    // The top strip or an empty spot moves it, and it opens there again on that screen; a double click there puts it back at the mouse.
    sealed class LatestStrip : Form, IScaled
    {
        public const int Across = 6;
        readonly float s;
        public float GlassScale => s;
        int S(float v) => (int)Math.Round(v * s);
        readonly History hist;
        readonly Font fTitle, fName, fSay, fGlyph;
        readonly Dictionary<Bitmap, Bitmap> wide = new Dictionary<Bitmap, Bitmap>();   // the square previews, cut to the tile's shape
        internal List<LatestFile> Files;
        internal int First, At, Shown;
        int over = -1;
        Point down; int downAt = -1;
        bool holding, leaving;
        const int OnAll = -2, OnClose = -3, OnEmpty = -4;   // what the mouse is on, when it is not a file
        int pressed = -1;
        bool moving; Point grip;           // where in the window it was taken hold of
        Rectangle area; Point usual; string screen = "";   // the screen it is on: it stays there
        ToolStripDropDown menu;
        string lastJob, said;
        public Action AllFiles = () => OpenAllFiles();
        public Action<string> OpenFile = FindActions.Open;
        public Action<string> ShowFile = FindActions.Reveal;

        int PicW => S(122); int PicH => S(80); int Across_ => S(136); int Pad => S(16); int Top_ => S(44); int TileH => PicH + S(24);

        public LatestStrip(History history, List<LatestFile> files, float scale, int roomWidth)
        {
            hist = history; Files = files; s = scale;
            Text = "Refill latest files";
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            fTitle = Theme.UiSemi(10f); fName = Theme.UiSemi(8f); fSay = Theme.Body(8.75f); fGlyph = Theme.SymbolFont(15f);
            Shown = Math.Max(1, Math.Min(Across, (roomWidth - 2 * Pad - S(24) + Across_ - PicW) / Across_));
            int tiles = Math.Min(Shown, Files.Count);
            ClientSize = new Size(Math.Max(S(300), tiles == 0 ? 0 : 2 * Pad + tiles * Across_ - (Across_ - PicW)), Top_ + TileH + S(14));
            Deactivate += (o, e) => BeginInvoke((Action)LostFocus_);
        }

        int Visible_ => Math.Min(Shown, Files.Count);
        public Rectangle TileAt(int i) => new Rectangle(Pad + (i - First) * Across_, Top_, PicW, TileH);
        public Rectangle CloseRect => new Rectangle(ClientSize.Width - S(9) - S(28), S(8), S(28), S(28));
        public Rectangle AllRect => new Rectangle(CloseRect.X - S(8) - S(72), S(10), S(72), S(24));
        int Hit(Point p)
        {
            for (int i = First; i < First + Visible_; i++) if (TileAt(i).Contains(p)) return i;
            return -1;
        }
        int On(Point p) => CloseRect.Contains(p) ? OnClose : AllRect.Contains(p) ? OnAll : Hit(p) is int i && i >= 0 ? i : ClientRectangle.Contains(p) ? OnEmpty : -1;
        string Current => At >= 0 && At < Files.Count ? Files[At].Path : null;

        // ------------------------------------------------------------ keys and mouse
        public void Step(int by)
        {
            if (Files.Count == 0) return;
            At = Math.Max(0, Math.Min(Files.Count - 1, At + by));
            if (At < First) First = At;
            if (At >= First + Shown) First = At - Shown + 1;
            said = null;
            Invalidate();
        }

        protected override bool ProcessDialogKey(Keys k) => Key(k) || base.ProcessDialogKey(k);
        public bool Key(Keys k)
        {
            var path = Current;
            if (k == Keys.Escape) Close();
            else if (k == Keys.Left || k == Keys.Up) Step(-1);
            else if (k == Keys.Right || k == Keys.Down) Step(1);
            else if (k == Keys.Home) Step(-Files.Count);
            else if (k == Keys.End) Step(Files.Count);
            else if (k == Keys.Enter) Open(path);
            else if (k == Keys.Space) Look();
            else if (k == (Keys.Control | Keys.C)) Copy(path);
            else if (k == (Keys.Control | Keys.Z) && lastJob != null) UndoJob();
            else return false;
            return true;
        }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Step(e.Delta > 0 ? -1 : 1); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (pressed == OnEmpty)
            {
                if (!moving && Math.Abs(e.X - grip.X) <= SystemInformation.DragSize.Width && Math.Abs(e.Y - grip.Y) <= SystemInformation.DragSize.Height) return;
                moving = true;
                var to = PointToScreen(e.Location);
                Location = LatestFiles.Inside(new Point(to.X - grip.X, to.Y - grip.Y), Size, area);
                return;
            }
            int i = On(e.Location);
            var hand = i == OnEmpty ? e.Y < Top_ - S(6) ? Cursors.SizeAll : Cursors.Default : i == -1 ? Cursors.Default : Cursors.Hand;
            if (Cursor != hand) Cursor = hand;
            if (i != over) { over = i; Invalidate(); }
            if (downAt >= 0 && e.Button == MouseButtons.Left && (Math.Abs(e.X - down.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - down.Y) > SystemInformation.DragSize.Height))
            {
                var path = Files[downAt].Path; downAt = -1;
                holding = true;
                var effect = FileActions.DragOut(this, new[] { path }, false);
                holding = false;
                if (effect != DragDropEffects.None) { FindOpened.Note(path); Close(); }
                else Activate();
            }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = -1; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            downAt = -1; moving = false;
            int i = On(e.Location);
            pressed = e.Button == MouseButtons.Left ? i : -1;
            if (pressed == OnClose) Invalidate();
            if (pressed == OnEmpty && e.Clicks == 2) { pressed = -1; Keep(null); Location = usual; return; }   // back to the usual place
            if (pressed == OnEmpty) grip = e.Location;
            if (i < 0) return;
            At = i; said = null; Invalidate();
            if (e.Button == MouseButtons.Left) { down = e.Location; downAt = i; }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int was = pressed; bool moved = moving;
            downAt = pressed = -1; moving = false;
            if (moved) { Keep(LatestFiles.Share(Location, Size, area)); return; }
            if (was == OnClose) Invalidate();
            if (e.Button == MouseButtons.Left && was == OnClose && CloseRect.Contains(e.Location)) Close();
            else if (e.Button == MouseButtons.Left && was == OnAll && AllRect.Contains(e.Location)) { AllFiles(); Close(); }
            else if (e.Button == MouseButtons.Right && Hit(e.Location) >= 0) Menu_(PointToScreen(e.Location));
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && Hit(e.Location) >= 0) Open(Current);
        }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (Capture) return; if (moving) Keep(LatestFiles.Share(Location, Size, area)); moving = false; pressed = -1; }

        void Keep(Point? share)
        {
            if (screen.Length > 0) FindSettings.Change(f => { if (share is Point p) f.LatestAt[screen] = p; else f.LatestAt.Remove(screen); });
        }

        // ------------------------------------------------------------ what can be done with one
        void Open(string path)
        {
            if (path == null) return;
            FindOpened.Note(path);
            if (GalleryItem.IsProgram(path)) ShowFile(path); else OpenFile(path);   // a click never starts a program
            Close();
        }
        void Copy(string path)
        {
            if (path == null) return;
            said = FindActions.Copy(new List<string> { path }) ?? "Copied";
            Invalidate();
        }
        internal ToolStripDropDown BuildMenu()
        {
            var path = Current;
            var m = Menus.Make(s);
            m.Item("Copy", () => { Copy(path); Activate(); }, s).ImageKey = "\uE8C8";
            m.Item("Show in folder", () => { FindActions.Reveal(path); Close(); }, s).ImageKey = "\uE8B7";
            var star = m.StarItem(new[] { path }, s);
            star.ImageKey = star.Text == "Star" ? "\uE734" : "\uE735";
            star.Click += (o, e) => { if (!IsDisposed) Activate(); };   // the menu had the focus: without this the strip closes and "Copied" is never seen
            return m;
        }
        void Menu_(Point at)
        {
            menu = BuildMenu();
            holding = true;
            // the kit's menu is disposed rather than closed, so either one ends the hold, once
            bool ended = false;
            Action over = () =>
            {
                if (ended || IsDisposed || !IsHandleCreated) return;
                ended = true; holding = false; BeginInvoke((Action)LostFocus_);
            };
            menu.Closed += (o, e) => over();
            menu.Disposed += (o, e) => over();
            KitMenu.Open(menu, at);
        }
        internal ToolStripDropDown MenuForTest() { Menu_(PointToScreen(new Point(S(40), S(40)))); return menu; }
        internal bool HoldingForTest => holding;

        void Look()
        {
            var path = Current;
            if (path == null) return;
            if (Directory.Exists(path)) { said = "That's a folder. Enter opens it."; Invalidate(); return; }
            var files = Files.Select(f => f.Path).Where(p => !Directory.Exists(p)).ToList();
            LookWindow.Open(this, files, Math.Max(0, files.IndexOf(path)), s, (verb, p) =>
            {
                if (verb == "open") Open(p);
                else if (verb == "rename") { if (FileByHand.Rename(this, hist, p, s, Say) != null) Reload(); }
                else if (verb == "delete") FileByHand.Delete(this, hist, new[] { p }, s, Say, r => { if (r != null && !IsDisposed) { if (r.Paths.Count > 0) lastJob = r.Batch; Reload(); } });
                else if (verb == "move")
                {
                    var dir = FolderPicker.Pick(this, "Move to", null);
                    if (dir == null) return;
                    var r = FindActions.Move(hist, new List<string> { p }, dir);
                    if (r.Paths.Count > 0) lastJob = r.Batch;
                    Native.TellChanged();
                    Reload();
                    Say(r.Errors.FirstOrDefault() ?? "Moved");
                }
            }, p => { int i = Files.FindIndex(f => f.Path == p); if (i >= 0) Step(i - At); });
        }
        void Say(string what) { said = what; if (!IsDisposed) Invalidate(); }
        void UndoJob()
        {
            var batch = lastJob; lastJob = null;
            var r = FileByHand.Undo(hist, batch);
            Native.TellChanged();
            Reload();
            Say(r.Ok ? "Put back" : r.Errors[0]);
        }
        void Reload()
        {
            if (IsDisposed) return;
            Files = LatestFiles.List(DlStore.Load(), hist.All);
            At = Math.Max(0, Math.Min(At, Files.Count - 1));
            First = Math.Max(0, Math.Min(First, Files.Count - Shown));
            Invalidate();
        }

        // made and placed by the mouse, in that screen's own pixels and at its own scale
        public static LatestStrip At_(History hist, List<LatestFile> files, IList<Screens.Info> screens, Point mouse)
        {
            var on = screens.FirstOrDefault(x => x.Bounds.Contains(mouse)) ?? screens.FirstOrDefault(x => x.Primary) ?? screens[0];
            var area = Screens.Usable(on.Work);
            using (Screens.Real())
            {
                float was = Theme.Zoom;
                LatestStrip w;
                try
                {
                    Theme.Zoom = on.Dpi / (float)Screens.SystemDpi;
                    w = new LatestStrip(hist, files, on.Dpi / 96f, area.Width);
                    var made = w.Handle;
                }
                finally { Theme.Zoom = was; }
                w.area = area; w.screen = on.Name.Replace("|", "").Replace(">", "");
                w.usual = LatestFiles.Spot(mouse, w.Size, area, w.S(10));
                w.Location = FindSettings.Load().LatestAt.TryGetValue(w.screen, out var kept) ? LatestFiles.From(kept, w.Size, area) : w.usual;
                return w;
            }
        }

        static void OpenAllFiles()
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, "--from-watcher --gallery") { UseShellExecute = false })?.Dispose(); }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ------------------------------------------------------------ the window
        void LostFocus_()
        {
            if (IsDisposed || leaving || holding || ActiveForm == this) return;
            if (LookWindow.Current is LookWindow look && !look.IsDisposed && look.Owner == this) return;
            Close();
        }

        public new void Close()
        {
            if (leaving || IsDisposed) return;
            leaving = true;
            WindowRise.Out(this, () => { if (!IsDisposed) base.Close(); });
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try { int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); int edge = Theme.EdgeRef(Theme.Bg); Native.DwmSetWindowAttribute(Handle, 34, ref edge, 4); }
            catch (Exception hid) { Log.Hidden(hid); }
            GlassUi.Wear(this);
        }
        protected override void Dispose(bool disposing) { if (disposing) { fTitle.Dispose(); fName.Dispose(); fSay.Dispose(); fGlyph.Dispose(); foreach (var b in wide.Values) b.Dispose(); wide.Clear(); } base.Dispose(disposing); }
        protected override void OnPaintBackground(PaintEventArgs e) => Theme.Back(e.Graphics, this);

        void Repaint() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate); } catch (Exception hid) { Log.Hidden(hid); } }

        // the square preview's middle band, the shape of the tile (made once: the glass keeps drawing the same picture)
        Bitmap Wide(Bitmap square)
        {
            if (wide.TryGetValue(square, out var made)) return made;
            int h = Math.Max(1, square.Width * PicH / PicW);
            made = new Bitmap(square.Width, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(made))
                g.DrawImage(square, new Rectangle(0, 0, square.Width, h), new Rectangle(0, (square.Height - h) / 2, square.Width, h), GraphicsUnit.Pixel);
            return wide[square] = made;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var line = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            var all = AllRect;
            int title = Ux.Wide("Latest files", fTitle) + S(4);
            Kit.Label(g, "Latest files", fTitle, new RectangleF(Pad, all.Y, title, all.Height), Theme.Text, line);
            if (said != null) Kit.Label(g, said, fSay, new RectangleF(Pad + title + S(8), all.Y, Math.Max(0, all.X - Pad - title - S(12)), all.Height), Theme.Sub, line);
            RoundButton.Draw(g, CloseRect, "\uE711", s, 1, over == OnClose, over == OnClose && pressed == OnClose);
            Kit.Label(g, "All files  \u203A", fSay, all, over == OnAll ? Theme.Text : Theme.Sub, line | TextFormatFlags.Right);
            if (Files.Count == 0) Kit.Label(g, "No new files yet", fSay, new RectangleF(Pad, Top_, ClientSize.Width - 2 * Pad, PicH), Theme.Sub, line | TextFormatFlags.HorizontalCenter);
            for (int i = First; i < First + Visible_ && i < Files.Count; i++)
            {
                var r = TileAt(i); var path = Files[i].Path;
                var box = new Rectangle(r.X - S(5), r.Y - S(5), r.Width + S(10), r.Height + S(9));
                if (i == At) { Kit.Fill(g, box, S(10), Kit.Alpha(Color.White, .07)); Kit.Stroke(g, box, S(10), Theme.Sub, Math.Max(1, s)); }
                else if (i == over) Kit.Fill(g, box, S(10), Kit.Alpha(Color.White, .05));
                var pic = new Rectangle(r.X, r.Y, PicW, PicH);
                bool dir = Directory.Exists(path);
                var kind = dir ? Kind.Folders : Classifier.ByExtension(path) ?? Kind.Other;
                var thumb = dir ? null : RowThumbs.Get(path, PicW, Repaint);
                if (thumb != null) RowThumbs.Draw(g, Wide(thumb), pic, S(8));
                else Kit.Fill(g, pic, S(8), Theme.Inner);
                if (dir) FolderArt.Draw(g, RectangleF.Inflate(pic, -S(8), -S(5)), FolderPeek.Get(path, Repaint), FolderArt.Lift(g, this, path, i == over || i == At), Repaint);
                if (kind == Kind.Videos) Icons.Draw(g, "\uE768", pic, thumb != null ? Color.White : Theme.Sub, S(17));
                else if (thumb == null && !dir) Icons.Glyph(g, Glyphs.Of(kind), fGlyph, pic, Theme.Sub);
                Kit.Label(g, Path.GetFileName(path), fName, new RectangleF(r.X, pic.Bottom + S(6), r.Width + S(9), S(18)), Theme.Text, line);
            }
        }
    }
}
