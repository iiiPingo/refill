using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The Shelf: files parked from different folders, to be dropped somewhere together. It only remembers where they are
    // (shelf.txt); putting something on it or taking it off never touches the file.
    static class ShelfStore
    {
        public static string File_ => Path.Combine(Paths.DataDir, "shelf.txt");
        public const int Max = 200;

        static T Locked<T>(Func<T> f) => DataFile.Locked("Local\\Refill.Shelf.v1", 5000, f);

        public static List<string> Load()
        {
            try { return File.Exists(File_) ? File.ReadAllLines(File_, Encoding.UTF8).Where(l => l.Trim().Length > 0).ToList() : new List<string>(); }
            catch (Exception hid) { Log.Hidden(hid); return new List<string>(); }
        }

        static void Save(List<string> list)
        {
            Directory.CreateDirectory(Paths.DataDir);
            DataFile.Write(File_, string.Concat(list.Select(p => p + "\n")));
        }

        // for any menu in Refill: ShelfStore.Add(paths), then Show()
        public static int Add(IEnumerable<string> paths)
        {
            try
            {
                return Locked(() =>
                {
                    var list = Load();
                    int added = 0;
                    foreach (var p in paths)
                        if (Paths.Exists(p) && list.Count < Max && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) { list.Add(p); added++; }
                    if (added > 0) Save(list);
                    return added;
                });
            }
            catch (Exception ex) { Log.Write("shelf: " + ex.Message); return 0; }
        }

        public static void Remove(IEnumerable<string> paths)
        {
            try
            {
                var gone = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
                Locked(() => { Save(Load().Where(p => !gone.Contains(p)).ToList()); return true; });
            }
            catch (Exception ex) { Log.Write("shelf: " + ex.Message); }
        }

        public static void Show() => FindMessages.Send(FindMessages.Shelf);
    }

    class ShelfForm : Form, IScaled
    {
        readonly float s;
        public float GlassScale => s;
        int S(float v) => (int)Math.Round(v * s);
        readonly History hist;
        readonly FindList list;
        readonly FlatBtn copyTo, moveTo, clear, phone;
        readonly Font fTitle, fSub;
        const string About = "Holds files while you find where they go";
        string said = "";      // what just happened, in place of that line for a few seconds
        readonly System.Windows.Forms.Timer quiet = new System.Windows.Forms.Timer { Interval = 5000 };
        readonly ToolTip hint = new ToolTip();
        bool dragging;
        string lastJob;        // Ctrl+Z takes back the last delete, move or copy made here (its History batch)

        public ShelfForm(History history, float scale)
        {
            hist = history; s = scale;
            Text = "Refill Shelf";
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            AllowDrop = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            MaximizeBox = false;
            fTitle = Theme.UiTitle(12.5f); fSub = Theme.Body(9f);
            MinimumSize = new Size(S(420), S(320));
            StartPosition = FormStartPosition.Manual;
            Place();
            WindowRise.Ready(this);
            quiet.Tick += (o, e) => { quiet.Stop(); said = ""; Invalidate(); };

            list = new FindList(s) { Multi = true, AllowDrop = true, DropArea = true };
            list.Run += r => { if (r.Path != null) FindActions.Open(r.Path); };
            list.DragOut += DragFrom;
            list.Menu += (r, at) => RowMenu(at);
            Controls.Add(list);
            moveTo = Button("Move to…", () => MoveToFolder(), true);
            copyTo = Button("Copy to…", () => CopyToFolder());
            // all of it (or what he marked); on an empty Shelf it opens for what the phone sends
            phone = Button("", () => PhoneWindow.Send(Chosen(), s)); phone.Glyph = "\uE8EA"; phone.AccessibleName = PhoneWindow.Name_;
            Hints.Set(hint, phone, PhoneWindow.Name_);
            clear = Button("Clear", () => { ShelfStore.Remove(ShelfStore.Load()); Reload(); });

            foreach (Control c in new Control[] { this, list })
            {
                c.DragEnter += OnDragOver;
                c.DragOver += OnDragOver;
                c.DragLeave += (o, e) => list.Over = false;
                c.DragDrop += (o, e) =>
                {
                    list.Over = false;
                    if (dragging || !(e.Data.GetData(DataFormats.FileDrop) is string[] files)) return;
                    ShelfStore.Add(files); Reload();
                };
            }
            KeyDown += OnKey;
            Activated += (o, e) => Reload();
            Resize += (o, e) => Layout_();
            Layout_();
        }

        // ------------------------------------------------------------ a window of Refill's own, like New download
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ClassStyle |= 0x00020000; return cp; } }   // CS_DROPSHADOW
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
                int edge = Theme.EdgeRef(Theme.Bg); Native.DwmSetWindowAttribute(Handle, 34, ref edge, 4);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        protected override void OnLoad(EventArgs e) { base.OnLoad(e); GlassUi.Wear(this); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); WindowRise.In(this, s, 10, 180); }
        protected override void Dispose(bool disposing) { if (disposing) { quiet.Dispose(); hint.Dispose(); fTitle?.Dispose(); fSub?.Dispose(); } base.Dispose(disposing); }

        // where it was and how big, in a small file of its own
        static string PlaceFile => Path.Combine(Paths.DataDir, "shelf-place.txt");
        void Place()
        {
            Size = new Size(S(420), S(440));
            try
            {
                var n = File.Exists(PlaceFile) ? File.ReadAllText(PlaceFile).Split(',').Select(x => int.TryParse(x.Trim(), out int v) ? v : int.MinValue).ToArray() : new int[0];
                if (n.Length == 4 && n.All(v => Math.Abs((long)v) < 100000))
                {
                    var size = new Size(Math.Max(MinimumSize.Width, n[2]), Math.Max(MinimumSize.Height, n[3]));
                    var at = QuickDl.Placement(new Rectangle(new Point(n[0], n[1]), size), Screen.AllScreens.Select(x => x.WorkingArea).ToList());
                    if (at != null) { Bounds = placed = new Rectangle(at.Value, size); return; }
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Bounds = placed = new Rectangle(wa.Right - Width - S(20), wa.Bottom - Height - S(20), Width, Height);
        }
        Rectangle placed;
        // moved or resized by hand
        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            if (Bounds == placed || WindowState != FormWindowState.Normal) return;
            placed = Bounds;
            try { Directory.CreateDirectory(Paths.DataDir); DataFile.Write(PlaceFile, string.Join(",", new[] { Left, Top, Width, Height })); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // its edges resize it, its head moves it
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84)   // WM_NCHITTEST
            {
                long l = m.LParam.ToInt64();
                m.Result = (IntPtr)HitAt(PointToClient(new Point(unchecked((short)(l & 0xffff)), unchecked((short)(l >> 16 & 0xffff)))));
                return;
            }
            base.WndProc(ref m);
        }
        int HitAt(Point p)
        {
            int e = S(6), corner = S(14);
            bool l = p.X < e, r = p.X >= ClientSize.Width - e, t = p.Y < e, b = p.Y >= ClientSize.Height - e;
            bool nl = p.X < corner, nr = p.X >= ClientSize.Width - corner, nt = p.Y < corner, nb = p.Y >= ClientSize.Height - corner;
            if ((l || t) && nl && nt) return 13;
            if ((r || t) && nr && nt) return 14;
            if ((l || b) && nl && nb) return 16;
            if ((r || b) && nr && nb) return 17;
            if (l) return 10; if (r) return 11; if (t) return 12; if (b) return 15;
            return p.Y < S(Head) && !CloseBox.Contains(p) ? 2 : 1;
        }

        const int Pad = 20, Head = 74;
        Rectangle CloseBox => new Rectangle(ClientSize.Width - S(Pad) - S(30), S(14), S(30), S(30));
        bool closeHover, pressed;
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); bool h = CloseBox.Contains(e.Location); if (h != closeHover) { closeHover = h; Invalidate(CloseBox); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (closeHover) { closeHover = false; Invalidate(CloseBox); } }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left && closeHover) { pressed = true; Invalidate(CloseBox); } }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool go = pressed && CloseBox.Contains(e.Location);
            if (pressed) { pressed = false; Invalidate(CloseBox); }
            if (go) Close();
        }

        protected override void OnPaintBackground(PaintEventArgs e) => Theme.Back(e.Graphics, this);
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Theme.DrawLogo(g, new RectangleF(S(Pad), S(20), S(36), S(36)));
            int w = ClientSize.Width - S(68) - S(Pad) - S(30) - S(8);
            Ux.Text(g, "Shelf", fTitle, new Rectangle(S(68), S(16), w, S(28)), Theme.Text, Ux.L);
            Ux.Text(g, said.Length > 0 ? said : About, fSub, new Rectangle(S(68), S(42), ClientSize.Width - S(68) - S(Pad), S(20)), said.Length > 0 ? Theme.Text : Theme.Sub, Ux.L);
            RoundButton.Draw(g, CloseBox, "\uE711", s, 1, closeHover, closeHover && pressed);
        }

        FlatBtn Button(string text, Action click, bool primary = false)
        {
            var b = new FlatBtn(text, s, primary) { Height = S(36) };
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            Controls.Add(b);
            return b;
        }

        void Layout_()
        {
            if (list == null || ClientSize.Width <= 0) return;
            int y = ClientSize.Height - S(Pad) - S(36), right = ClientSize.Width - S(Pad);
            list.SetBounds(S(Pad), S(Head), Math.Max(1, ClientSize.Width - 2 * S(Pad) + S(FindList.BarRoom)), Math.Max(1, y - S(Head) - S(12)));
            int air = S(1.5f);   // a button is drawn this much inside its own box: its edge, not the box, lines up with the list
            moveTo.SetBounds(right + air - S(112), y, S(112), S(36));
            copyTo.SetBounds(moveTo.Left - S(10) - S(108), y, S(108), S(36));
            clear.SetBounds(S(Pad) - air, y, S(84), S(36));
            phone.SetBounds(copyTo.Left - S(6) - S(40), y, S(40), S(36));
            list.Invalidate();
        }

        public void Reload()
        {
            if (IsDisposed) return;
            var rows = new List<FindRow>();
            var links = Settings.Load().Linked;
            foreach (var p in ShelfStore.Load())
            {
                bool dir = Directory.Exists(p), there = dir || File.Exists(p);
                var it = new FindItem { Path = p, Name = Path.GetFileName(p.TrimEnd('\\', '/')), IsDir = dir, Linked = LinkedFolders.Owner(p, links) != null };
                string sub = (there ? "" : "Not there anymore · ") + (it.Folder.Length > 0 ? it.Folder : p) + (it.Linked && there && !FindActions.MayChange(p) ? " · copies only" : "");
                rows.Add(new FindRow { Hit = new FindHit { Item = it }, Sub = sub });
            }
            var keep = list.Chosen.Select(r => r.Path).ToList();
            list.Set(rows);
            int at = rows.FindIndex(r => keep.Contains(r.Path));
            if (at >= 0) list.Picked = at;
            list.Footer = rows.Count == 0 ? "" : "Drag out to copy, Shift+drag to move";
            Text = rows.Count == 0 ? "Refill Shelf" : "Refill Shelf (" + rows.Count + ")";
            foreach (var b in new[] { moveTo, copyTo, clear }) if (b.Enabled != rows.Count > 0) { b.Enabled = rows.Count > 0; b.Invalidate(); }
            list.Invalidate();
        }

        // what the buttons act on: what he marked, else everything
        List<string> Chosen() => list.Marked.Count > 0 ? list.Chosen.Select(r => r.Path).ToList() : ShelfStore.Load().Where(Paths.Exists).ToList();

        void Say(string text) { if (IsDisposed) return; said = text ?? ""; quiet.Stop(); if (said.Length > 0) quiet.Start(); Invalidate(); }

        void DragFrom(FindRow from)
        {
            var paths = list.Marked.Contains(list.Rows.IndexOf(from)) ? list.Chosen.Select(r => r.Path).ToList() : new List<string> { from.Path };
            // a plain drag only ever copies; holding Shift as it starts lets it move (never out of a linked folder)
            bool move = (ModifierKeys & Keys.Shift) != 0 && paths.All(FindActions.MayChange);
            dragging = true;
            try
            {
                var effect = FindActions.Drag(list, paths, move);
                if (effect != DragDropEffects.None && move)
                {
                    var moved = paths.Where(p => !Paths.Exists(p)).ToList();
                    if (moved.Count > 0) ShelfStore.Remove(moved);
                }
            }
            finally { dragging = false; Reload(); }
        }

        void OnDragOver(object o, DragEventArgs e)
        {
            e.Effect = !dragging && e.Data.GetDataPresent(DataFormats.FileDrop) && (e.AllowedEffect & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;
            list.Over = e.Effect != DragDropEffects.None;
        }

        void CopyToFolder(List<string> only = null)
        {
            var paths = only ?? Chosen();
            if (paths.Count == 0) return;
            string dir = FolderPicker.Pick(this, "Copy to", null);
            if (dir == null) return;
            Say("Copying");
            Task.Run(() =>
            {
                var r = FindActions.CopyTo(hist, paths, dir);
                try { BeginInvoke((Action)(() => { if (r.Paths.Count > 0) lastJob = r.Batch; Say(r.Errors.FirstOrDefault() ?? "Copied to " + Path.GetFileName(dir.TrimEnd('\\'))); })); } catch (Exception hid) { Log.Hidden(hid); }
            });
        }

        void MoveToFolder(List<string> only = null)
        {
            var paths = only ?? Chosen();
            if (paths.Count == 0) return;
            string dir = FolderPicker.Pick(this, "Move to", null);
            if (dir == null) return;
            Say("Moving");
            Task.Run(() =>
            {
                var r = FindActions.Move(hist, paths, dir);
                ShelfStore.Remove(paths.Where(p => !Paths.Exists(p)).ToList());
                Native.TellChanged();
                try { BeginInvoke((Action)(() => { if (r.Paths.Count > 0) lastJob = r.Batch; Reload(); Say(r.Errors.FirstOrDefault() ?? "Moved " + r.Paths.Count + ". Ctrl+Z puts them back."); })); } catch (Exception hid) { Log.Hidden(hid); }
            });
        }

        void RowMenu(Point at)
        {
            var paths = list.Chosen.Select(r => r.Path).ToList();
            if (paths.Count == 0) return;
            var m = Menus.Make(s);
            var there = paths.Where(Paths.Exists).ToList();
            string name = Path.GetFileName(paths[0].TrimEnd('\\', '/'));
            m.Head(paths.Count > 1 ? paths.Count + " selected" : name.Length > 48 ? name.Substring(0, 45) + "…" : name, s);
            if (there.Count > 0)
            {
                string why = there.FirstOrDefault(p => !FindActions.MayChange(p));
                why = why == null ? null : FindActions.WhyNot(why);
                var icons = m.Icons(s, () => FindActions.Open(there[0]),
                    () => Say(FindActions.Copy(there) ?? "Copied"),
                    why == null ? () => Say(FindActions.Cut(there) ?? "Cut. Paste it where it should go.") : (Action)null,
                    why == null && there.Count == 1 ? () => Rename(there[0]) : (Action)null,
                    () => Delete(there), why);
                icons.Act(FileMenu.DeleteName).Shortcut = Keys.None;   // on the Shelf the Delete key only takes it off
                m.Item("Show in folder", () => FindActions.Reveal(there[0]), s);
                if (there.Count == 1 && !Directory.Exists(there[0])) m.Item("Quick look  (Space)", Look, s);
                if (why == null) m.Item("Move to…", () => MoveToFolder(there), s);
                m.Item("Copy to…", () => CopyToFolder(there), s);
                m.StarItem(there, s);
                m.SendToPhone(there, s);
            }
            m.Item("Take off the Shelf", () => { ShelfStore.Remove(paths); Reload(); }, s);
            if (there.Count > 0)
                m.Item(there.Count == 1 ? "Copy path" : "Copy paths", () => { try { Clipboard.SetText(string.Join(Environment.NewLine, there)); Say("Path copied"); } catch (Exception hid) { Log.Hidden(hid); } }, s);
            KitMenu.Open(m, at);
        }

        void Delete(List<string> paths) => FileByHand.Delete(this, hist, paths, s, why => Say(why), r =>
        {
            if (r == null || IsDisposed) return;
            if (r.Paths.Count > 0) { lastJob = r.Batch; ShelfStore.Remove(r.Paths); Reload(); }
            Say(r.Errors.Count > 0 ? r.Errors[0] : "Deleted. Ctrl+Z brings it back.");
        });

        void UndoJob()
        {
            string batch = lastJob; lastJob = null;
            Task.Run(() =>
            {
                var r = FileByHand.Undo(hist, batch);
                ShelfStore.Add(r.Paths.Where(Paths.Exists));   // here, so it is kept even when the Shelf has been closed
                try { BeginInvoke((Action)(() => { Reload(); Say(r.Ok ? "Put back" : r.Errors[0]); })); } catch (Exception hid) { Log.Hidden(hid); }
            });
        }

        void Look()
        {
            var at = list.Chosen.FirstOrDefault(r => r.Path != null) ?? list.Rows.FirstOrDefault(r => r.Path != null);
            if (at == null) return;
            if (Directory.Exists(at.Path)) { Say("That's a folder. Enter opens it."); return; }
            var files = list.Rows.Select(r => r.Path).Where(p => p != null && !Directory.Exists(p)).ToList();
            LookWindow.Open(this, files, Math.Max(0, files.IndexOf(at.Path)), s, (verb, path) =>
            {
                if (verb == "open") FindActions.Open(path);
                else if (verb == "rename") Rename(path);
                else if (verb == "delete") Delete(new List<string> { path });
                else if (verb == "move") MoveToFolder(new List<string> { path });
            }, path => { int i = list.Rows.FindIndex(r => r.Path == path); if (i >= 0) list.PickOne(i); });
        }

        void Rename(string path)
        {
            string to = FileByHand.Rename(this, hist, path, s, why => Say(why));
            if (to == null) return;
            ShelfStore.Remove(new[] { path });
            ShelfStore.Add(new[] { to });
            Reload();
        }

        bool tabbed;   // Tab moved to a button: Space presses it, as it does everywhere
        protected override bool ProcessDialogKey(Keys k) { if ((k & Keys.KeyCode) == Keys.Tab) tabbed = true; else if ((k & Keys.KeyCode) == Keys.Up || (k & Keys.KeyCode) == Keys.Down) tabbed = false; return base.ProcessDialogKey(k); }
        public void KeyForTest(Keys k) => OnKey(this, new KeyEventArgs(k));
        void OnKey(object o, KeyEventArgs e)
        {
            bool handled = true;
            var chosen = list.Chosen.Select(r => r.Path).ToList();
            if (e.KeyCode == Keys.Escape || e.KeyData == Keys.S) Close();   // S opened it from the main window
            else if (e.KeyData == Keys.Space && !(tabbed && ActiveControl is FlatBtn)) Look();
            else if (e.KeyCode == Keys.Down) list.Step(1);
            else if (e.KeyCode == Keys.Up) list.Step(-1);
            else if (e.KeyCode == Keys.Enter) { if (chosen.Count > 0) FindActions.Open(chosen[0]); }
            else if (e.KeyCode == Keys.Delete) { ShelfStore.Remove(chosen); Reload(); }
            else if (e.Control && e.KeyCode == Keys.Z && lastJob != null) UndoJob();
            else if (e.Control && e.KeyCode == Keys.A) list.MarkAll();
            else if (e.Control && e.KeyCode == Keys.C) { if (chosen.Count > 0) Say(FindActions.Copy(chosen) ?? "Copied"); }
            else if (e.Control && e.KeyCode == Keys.V)
            {
                try { if (Clipboard.ContainsFileDropList()) { ShelfStore.Add(Clipboard.GetFileDropList().Cast<string>().ToArray()); Reload(); } }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            else handled = false;
            if (handled) { e.Handled = true; e.SuppressKeyPress = true; }
        }
    }
}
