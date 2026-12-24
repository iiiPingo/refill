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
        readonly FlatBtn copy, copyTo, moveTo, clear;
        bool dragging;
        string lastDelete;     // Ctrl+Z brings back what Delete file took (its History batch)

        public ShelfForm(History history, float scale)
        {
            hist = history; s = scale;
            Text = "Refill Shelf";
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            AllowDrop = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            ClientSize = new Size(S(420), S(420));
            MinimumSize = new Size(S(400), S(300));
            StartPosition = FormStartPosition.Manual;
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(wa.Right - Width - S(20), wa.Bottom - Height - S(20));

            list = new FindList(s) { Multi = true, AllowDrop = true, Empty = "Drag files here, or paste them with Ctrl+V." };
            list.Run += r => { if (r.Path != null) FindActions.Open(r.Path); };
            list.DragOut += DragFrom;
            list.Menu += (r, at) => RowMenu(at);
            Controls.Add(list);
            copy = Button("Copy", () => Say(FindActions.Copy(Chosen()) ?? "Copied. Paste it anywhere."), true);
            copyTo = Button("Copy to…", () => CopyToFolder());
            moveTo = Button("Move to…", () => MoveToFolder());
            clear = Button("Clear", () => { ShelfStore.Remove(ShelfStore.Load()); Reload(); });

            foreach (Control c in new Control[] { this, list })
            {
                c.DragEnter += OnDragOver;
                c.DragOver += OnDragOver;
                c.DragDrop += (o, e) =>
                {
                    if (dragging || !(e.Data.GetData(DataFormats.FileDrop) is string[] files)) return;
                    ShelfStore.Add(files); Reload();
                };
            }
            KeyDown += OnKey;
            Activated += (o, e) => Reload();
            Resize += (o, e) => Layout_();
            Layout_();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); try { Theme.ApplyTitleBar(Handle); } catch (Exception hid) { Log.Hidden(hid); } }
        protected override void OnLoad(EventArgs e) { base.OnLoad(e); GlassUi.Wear(this); }
        protected override void OnPaintBackground(PaintEventArgs e) => Theme.Back(e.Graphics, this);

        FlatBtn Button(string text, Action click, bool primary = false)
        {
            var b = new FlatBtn(text, s, primary) { Height = S(32) };
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            Controls.Add(b);
            return b;
        }

        void Layout_()
        {
            if (list == null || ClientSize.Width <= 0) return;
            int pad = S(10), gap = S(8), y = ClientSize.Height - S(42);
            list.SetBounds(pad, pad, Math.Max(1, ClientSize.Width - 2 * pad), Math.Max(1, y - pad - S(6)));
            int w = (ClientSize.Width - 2 * pad - 3 * gap) / 4, x = pad;
            foreach (var b in new[] { copy, copyTo, moveTo, clear }) { b.SetBounds(x, y, Math.Max(1, w), S(32)); x += w + gap; }
            list.Invalidate();
        }

        public void Reload()
        {
            var rows = new List<FindRow>();
            var links = Settings.Load().Linked;
            foreach (var p in ShelfStore.Load())
            {
                bool dir = Directory.Exists(p), there = dir || File.Exists(p);
                var it = new FindItem { Path = p, Name = Path.GetFileName(p.TrimEnd('\\', '/')), IsDir = dir, Linked = LinkedFolders.Owner(p, links) != null };
                string sub = (there ? "" : "Not there anymore · ") + (it.Folder.Length > 0 ? it.Folder : p) + (it.Linked && there && !FindActions.MayChange(p) ? " · linked, copies only" : "");
                rows.Add(new FindRow { Hit = new FindHit { Item = it }, Sub = sub });
            }
            var keep = list.Chosen.Select(r => r.Path).ToList();
            list.Set(rows);
            int at = rows.FindIndex(r => keep.Contains(r.Path));
            if (at >= 0) list.Picked = at;
            list.Footer = rows.Count == 0 ? "" : "Drag out to copy, Shift+drag to move · Delete takes it off the Shelf";
            Text = rows.Count == 0 ? "Refill Shelf" : "Refill Shelf (" + rows.Count + ")";
            list.Invalidate();
        }

        // what the buttons act on: what he marked, else everything
        List<string> Chosen() => list.Marked.Count > 0 ? list.Chosen.Select(r => r.Path).ToList() : ShelfStore.Load().Where(Paths.Exists).ToList();

        void Say(string text) { list.Status = text ?? ""; list.Invalidate(); }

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

        void OnDragOver(object o, DragEventArgs e) => e.Effect = !dragging && e.Data.GetDataPresent(DataFormats.FileDrop) && (e.AllowedEffect & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.None;

        void CopyToFolder(List<string> only = null)
        {
            var paths = only ?? Chosen();
            if (paths.Count == 0) return;
            string dir = FolderPicker.Pick(this, "Copy to", null);
            if (dir == null) return;
            Say("Copying");
            Task.Run(() =>
            {
                string error = FindActions.CopyTo(paths, dir);
                try { BeginInvoke((Action)(() => Say(error ?? "Copied to " + Path.GetFileName(dir.TrimEnd('\\'))))); } catch (Exception hid) { Log.Hidden(hid); }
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
                var moved = new List<string>();
                string error = null;
                foreach (var p in paths)
                {
                    if (FindActions.Move(hist, p, dir, out string e) != null) moved.Add(p);
                    else error = e;
                }
                ShelfStore.Remove(moved);
                try { Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero); } catch (Exception hid) { Log.Hidden(hid); }
                try { BeginInvoke((Action)(() => { Reload(); Say(error ?? "Moved " + moved.Count + ". Undo is in History."); })); } catch (Exception hid) { Log.Hidden(hid); }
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
                if (why == null) m.Item("Move to…", () => MoveToFolder(there), s);
                m.Item("Copy to…", () => CopyToFolder(there), s);
            }
            m.Item("Take off the Shelf", () => { ShelfStore.Remove(paths); Reload(); }, s);
            if (there.Count > 0)
                m.Item(there.Count == 1 ? "Copy path" : "Copy paths", () => { try { Clipboard.SetText(string.Join(Environment.NewLine, there)); Say("Path copied"); } catch (Exception hid) { Log.Hidden(hid); } }, s);
            KitMenu.Open(m, at);
        }

        void Delete(List<string> paths) => FileByHand.Delete(this, hist, paths, s, why => Say(why), r =>
        {
            if (r == null || IsDisposed) return;
            if (r.Paths.Count > 0) { lastDelete = r.Batch; ShelfStore.Remove(r.Paths); Reload(); }
            Say(r.Errors.Count > 0 ? r.Errors[0] : "Deleted. Ctrl+Z brings it back.");
        });

        void UndoDelete()
        {
            string batch = lastDelete; lastDelete = null;
            Task.Run(() =>
            {
                var r = FileByHand.Undo(hist, batch);
                try { BeginInvoke((Action)(() => { ShelfStore.Add(r.Paths); Reload(); Say(r.Ok ? "Brought back" : r.Errors[0]); })); } catch (Exception hid) { Log.Hidden(hid); }
            });
        }

        void Rename(string path)
        {
            string to = FileByHand.Rename(this, hist, path, s, why => Say(why));
            if (to == null) return;
            ShelfStore.Remove(new[] { path });
            ShelfStore.Add(new[] { to });
            Reload();
        }

        void OnKey(object o, KeyEventArgs e)
        {
            bool handled = true;
            var chosen = list.Chosen.Select(r => r.Path).ToList();
            if (e.KeyCode == Keys.Escape) Close();
            else if (e.KeyCode == Keys.Down) list.Step(1);
            else if (e.KeyCode == Keys.Up) list.Step(-1);
            else if (e.KeyCode == Keys.Enter) { if (chosen.Count > 0) FindActions.Open(chosen[0]); }
            else if (e.KeyCode == Keys.Delete) { ShelfStore.Remove(chosen); Reload(); }
            else if (e.Control && e.KeyCode == Keys.Z && lastDelete != null) UndoDelete();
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
