using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The starred list in the side menu, under a thin line, on every page: three show, the rest behind "3 more", and nothing
    // at all while nothing is starred. A press opens one; a file dropped on a starred folder moves there, with Undo.
    partial class MainWindow
    {
        const int StarsShown = 3;
        internal sealed class StarRow { public string Path; public Rectangle R; public bool More; public int Left; }
        bool starsAll; int starTop;          // where the line over them is
        string starHover, starDown, starDrop;   // a row's path, or "" for the "3 more" row
        Font fStar; bool starsHooked;   // made with the other fonts, so a new text size or screen reaches it
        public float StarFontForTest => fStar.Height;
        public string StarOpenedForTest;

        int StarRowH => S(28);
        int StarHeadH => NavNarrow ? S(10) : S(26);

        internal List<StarRow> StarRows()
        {
            var res = new List<StarRow>();
            if (!SetUp || run != null) return res;
            var stars = Stars.Now;
            if (stars.Count == 0) return res;
            starTop = NavItem(SettingsPage).Bottom + S(10);
            int want = starsAll ? stars.Count : Math.Min(StarsShown, stars.Count);
            bool tail = stars.Count > StarsShown;
            int Fits(int bottom) => Math.Max(0, (bottom - starTop - StarHeadH) / StarRowH);
            int fits = Fits((UpdateShown ? UpdateRect.Top : VersionRect.Top) - S(4));
            if (!UpdateShown && fits < want + (tail ? 1 : 0)) fits = Fits(ClientSize.Height - S(8));   // the version gives way
            if (fits == 0) return res;
            int show = want;
            if (show + (tail ? 1 : 0) > fits) { show = fits - 1; tail = true; }
            int y = starTop + StarHeadH;
            Rectangle Next() { var r = new Rectangle(NavPad, y, NavW - 2 * NavPad, StarRowH - S(1)); y += StarRowH; return r; }
            foreach (var p in stars.Take(show)) res.Add(new StarRow { Path = p, R = Next() });
            if (tail) res.Add(new StarRow { Path = "", More = true, Left = stars.Count - show, R = Next() });
            return res;
        }
        internal int StarsBottom { get { var rows = StarRows(); return rows.Count == 0 ? 0 : rows[rows.Count - 1].R.Bottom; } }
        StarRow StarAt(Point p) => p.X >= NavW ? null : StarRows().FirstOrDefault(r => r.R.Contains(p));

        // asked at most every two seconds: a starred file may sit on a drive that is slow or unplugged
        readonly Dictionary<string, (bool there, bool dir, DateTime at)> starSeen = new Dictionary<string, (bool, bool, DateTime)>(StringComparer.OrdinalIgnoreCase);
        (bool there, bool dir) StarThere(string path)
        {
            if (starSeen.TryGetValue(path, out var v) && DateTime.UtcNow - v.at < TimeSpan.FromSeconds(2)) return (v.there, v.dir);
            bool dir = Directory.Exists(path), there = dir || File.Exists(path);
            starSeen[path] = (there, dir, DateTime.UtcNow);
            return (there, dir);
        }

        void StarsChanged()
        {
            if (IsDisposed) return;
            starSeen.Clear();
            Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height));
            if (!SetUp || gallery == null) return;
            if (page == PGallery) RefreshGallery(); else LayoutChips();
        }
        void HookStars()
        {
            if (starsHooked) return;
            starsHooked = true;
            Action on = StarsChanged;
            Stars.Changed += on;
            FormClosed += (o, e) => Stars.Changed -= on;
            Disposed += (o, e) => { Stars.Changed -= on; fStar?.Dispose(); };
        }

        void DrawStars(Graphics g)
        {
            HookStars();
            var rows = StarRows();
            if (rows.Count == 0) return;
            bool narrow = NavNarrow;
            double open = NavOpen;
            Kit.Fill(g, new RectangleF(NavPad + S(6), starTop - S(5), NavW - 2 * NavPad - S(12), Math.Max(1, s)), 0, Theme.Border);
            var left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            int box = S(16);
            int IconX(Rectangle r) => (int)Math.Round(r.X + (r.Width - box) / 2.0 * (1 - open) + S(10) * open);
            if (!narrow)
            {
                var head = new Rectangle(NavPad, starTop, NavW - 2 * NavPad, StarHeadH);
                Icons.Draw(g, "\uE735", new Rectangle(IconX(head), head.Y + (head.Height - box) / 2, box, box), Theme.Sub, S(12));
                Kit.Label(g, "Starred", fVer, new RectangleF(head.X + S(36), head.Y, Math.Max(0, head.Width - S(38)), head.Height), Theme.Sub, left);
            }
            foreach (var row in rows)
            {
                var r = row.R;
                string key = row.Path;
                // on the glass the same light as on the pages above: asked with no link of its own, so it glides from one list to the other
                if (GlassPen.Of(g) != null) Kit.Hover(g, r, S(13), key == starHover);
                else if (HoverFade.At(this, "star " + key, key == starHover) is double lit && lit > 0) Kit.Fill(g, r, S(10), Kit.Alpha(Theme.Accent, .12 * lit));
                if (key == starDrop) { Kit.Fill(g, r, S(10), Theme.Inner); Kit.Stroke(g, r, S(10), Theme.Accent, Math.Max(1.5f, 1.5f * s)); }
                if (row.More)
                {
                    string say = row.Left == 0 ? "Less" : narrow ? "+" + row.Left : row.Left + " more";
                    Kit.Label(g, say, fVer, new RectangleF(r.X + (narrow ? 0 : S(10)), r.Y, r.Width - (narrow ? 0 : S(12)), r.Height), key == starHover ? Theme.Text : Theme.Sub, narrow ? left | TextFormatFlags.HorizontalCenter : left);
                    continue;
                }
                var (there, dir) = StarThere(row.Path);
                var ib = new Rectangle(IconX(r), r.Y + (r.Height - box) / 2, box, box);
                Color ink = there ? Theme.Text : Theme.Dim;
                var kind = dir ? Kind.Folders : Classifier.ByExtension(row.Path) ?? Kind.Other;
                var thumb = there && !dir && (kind == Kind.Videos || GalleryItem.IsPicture(row.Path)) ? RowThumbs.Get(row.Path, S(18), StarRepaint) : null;
                if (dir) FolderArt.Draw(g, new RectangleF(ib.X - S(2), ib.Y - S(2), S(21), S(19)), FolderPeek.Get(row.Path, StarRepaint), FolderArt.Lift(g, this, row.Path, key == starHover), StarRepaint);
                else if (thumb != null) RowThumbs.Draw(g, thumb, new Rectangle(ib.X - S(1), ib.Y - S(1), S(18), S(18)), S(4));
                else
                {
                    string glyph = dir || !there && Path.GetExtension(row.Path).Length == 0 ? "\uE8B7" : Glyphs.Of(kind);
                    if (Icons.Has(glyph)) Icons.Draw(g, glyph, ib, there ? Theme.Sub : Theme.Dim, box);
                    else Icons.Glyph(g, glyph, fNavIcon, ib, there ? Theme.Sub : Theme.Dim);
                }
                if (narrow) continue;
                int gone = there ? 0 : Ux.Wide("Missing", fVer) + S(4);
                string name = Path.GetFileName(row.Path);
                Kit.Label(g, name.Length == 0 ? row.Path : name, fStar, new RectangleF(r.X + S(36), r.Y, Math.Max(0, r.Width - S(38) - gone), r.Height), ink, left);
                if (!there) Kit.Label(g, "Missing", fVer, new RectangleF(r.Right - gone - S(2), r.Y, gone, r.Height), Theme.Dim, left);
            }
        }
        void StarRepaint() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height)))); } catch (Exception hid) { Log.Hidden(hid); } }

        // ------------------------------------------------------------ the mouse
        bool StarHover(Point p)
        {
            var row = StarAt(p);
            string now = row?.Path;
            if (now != starHover)
            {
                starHover = now;
                Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height));
                navTip.Hide(this);
                string tip = row == null || row.More ? "" : !StarThere(row.Path).there ? "Missing: " + row.Path : NavNarrow ? Path.GetFileName(row.Path) : "";
                Hints.Set(navTip, this, tip);
            }
            return row != null;
        }

        void StarPress(Point p, MouseButtons button)
        {
            string down = starDown; starDown = null;
            var row = StarAt(p);
            if (row == null) return;
            if (button == MouseButtons.Right) { if (!row.More) StarMenu(row.Path).Pop(); return; }
            if (button != MouseButtons.Left || row.Path != down) return;
            if (!row.More) { OpenStar(row.Path); return; }
            // all of them, or three again; a window too short for them all shows them in the Gallery
            if (row.Left > 0 && (starsAll || Stars.Now.Count <= StarsShown)) { OpenStarred(); return; }
            starsAll = !starsAll;
            var rows = StarRows();
            if (starsAll && rows.Any(r => r.More && r.Left > 0)) { starsAll = false; OpenStarred(); }
            Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height));
        }
        void OpenStarred() { if (run == null) Trip(() => { galleryFilter = "starred"; ShowPage(PGallery); RefreshGallery(); }); }

        internal ToolStripDropDown StarMenu(string path)
        {
            var m = Menus.Make(s);
            var (there, dir) = StarThere(path);
            if (!there) m.Head("Missing", s);
            else
            {
                m.Item("Open", () => OpenStar(path), s);
                if (dir) m.Item("Open in File Explorer", () => OpenPath(path), s);
                else m.Item("Show in folder", () => ShowInFolder(path), s);
            }
            m.Item("Unstar", () => { Stars.Set(new[] { path }, false); StarsChanged(); }, s);
            return m;
        }

        internal void OpenStar(string path)
        {
            if (!Directory.Exists(path) && !File.Exists(path)) { Flash("It's missing: " + path); return; }
            if (Directory.Exists(path)) { if (forTest) StarOpenedForTest = "here:" + path; OpenFolderHere(path); return; }
            bool program = GalleryItem.IsProgram(path), quick = !program && QuickLookView.CanShow(path);
            if (forTest) StarOpenedForTest = (program ? "folder:" : quick ? "look:" : "open:") + path;
            if (quick)
            {
                var req = NewLook();   // over the page he is on; the arrows go through the starred ones
                req.Files.AddRange(Stars.All().Where(f => File.Exists(f) && !GalleryItem.IsProgram(f) && QuickLookView.CanShow(f)));
                req.Index = req.Files.FindIndex(f => Paths.Same(f, path));
                if (req.Index < 0) { req.Files.Insert(0, path); req.Index = 0; }
                req.Back = at => PageNow?.Focus();
                StartLook(req, false);
                return;
            }
            if (forTest) return;
            if (program) ShowInFolder(path);   // a click never starts an installer
            else OpenPath(path);
        }

        public DragDropEffects StarDragForTest(IDataObject d, Point screen, bool drop, bool ctrl = false, DragDropEffects allowed = DragDropEffects.Copy | DragDropEffects.Move)
        {
            var e = new DragEventArgs(d, ctrl ? 8 : 0, screen.X, screen.Y, allowed, DragDropEffects.None);
            if (drop) OnDragDrop(this, e); else OnDragOver(this, e);
            return e.Effect;
        }
        internal string StarDropForTest => starDrop;

        // ------------------------------------------------------------ drop a file on a starred folder: it moves there
        internal string StarRefusal(string dir, IList<string> files, bool copy)
        {
            if (!Directory.Exists(dir)) return "That folder isn't there";
            foreach (var f in files) if (Directory.Exists(f) && Paths.Under(dir, f)) return "A folder can't go into itself";
            if (files.All(f => Paths.Same(Path.GetDirectoryName(f.TrimEnd('\\')), dir))) return "They're there already";
            if (!Ops.MayPutInto(dir, out var why)) return why;
            if (!copy) foreach (var f in files) if (!Ops.MayChange(f, out why)) return why + " Ctrl copies.";
            return null;
        }

        // true: the drag is over the starred list, so nothing else (Drop to sort) takes it
        bool StarDrag(DragEventArgs e, out DragDropEffects effect, out string dir)
        {
            effect = DragDropEffects.None; dir = null;
            var at = new Point(e.X, e.Y);
            var row = e.Data.GetDataPresent(DataFormats.FileDrop) ? StarAt(PointToClient(at)) : null;
            string over = row != null && !row.More && Directory.Exists(row.Path) ? row.Path : null;
            var files = over == null ? null : FileActions.FilesOn(e.Data);
            bool copy = (e.KeyState & 8) != 0 && (e.AllowedEffect & DragDropEffects.Copy) != 0 || (e.AllowedEffect & DragDropEffects.Move) == 0;
            string no = over == null ? null : files.Count == 0 ? "Nothing to move" : StarRefusal(over, files, copy);
            if (over != null && no == null) { effect = e.AllowedEffect & (copy ? DragDropEffects.Copy : DragDropEffects.Move); dir = over; }
            if (starDrop != (dir ?? null)) { starDrop = dir; Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height)); }
            if (row == null) return false;
            WatchDrag();
            if (over == null) { banner?.Away(); return true; }
            if (banner == null) { banner = new DropBanner(s); Controls.Add(banner); }
            banner.Say(no ?? (copy ? "Copy to " : "Move to ") + Path.GetFileName(over), 0, PointToClient(at));
            return true;
        }
        void StarDragEnd() { if (starDrop != null) { starDrop = null; Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height)); } }

        bool StarDrop(DragEventArgs e)
        {
            if (!StarDrag(e, out var effect, out var dir)) return false;
            // None back to the source on a move: Refill does it, so the source must not delete anything
            e.Effect = effect == DragDropEffects.Move ? DragDropEffects.None : effect;
            if (effect == DragDropEffects.None || dir == null) return true;
            var files = FileActions.FilesOn(e.Data);
            bool copy = effect != DragDropEffects.Move;
            if (forTest) StarMove(files, dir, copy);
            else BeginInvoke((Action)(() => StarMove(files, dir, copy)));
            return true;
        }

        void StarMove(List<string> files, string dir, bool copy)
        {
            if (StarRefusal(dir, files, copy) != null) return;
            string label = Path.GetFileName(dir), tight = null;
            FileJobHere(copy ? "Copy" : "Move", c =>
            {
                tight = NoRoom(files, dir, !copy, c);
                return tight != null ? new OpResult() : copy ? Ops.Copy(files, dir, c) : Ops.Move(files, dir, c);
            }, r =>
            {
                if (tight != null) { Say(tight); return; }
                foreach (var m in hist.Everything.Where(x => x.Batch == r.Batch && x.Op.Length == 0 && x.State == MoveState.Done).ToList()) GPrefs.Followed(m.From, m.To);
                gallery?.SetCut(null); gallery?.ClearPicked(); BigChanged(); StarsChanged();
                string text = r.Paths.Count == 0 ? string.Join(" ", r.Errors.Distinct().Take(2))
                    : (copy ? "Copied " : "Moved ") + Many(r.Paths.Count) + " to " + label + (r.Ok ? "" : ", " + (files.Count - r.Paths.Count) + " stayed");
                if (text.Length > 0) NoteMoved(r.Paths.Count > 0 ? r.Batch : null, text, null, label);
            });
        }
    }
}
