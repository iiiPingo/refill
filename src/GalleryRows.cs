using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Refill
{
    // The Gallery as Details, List or Tiles: the same views, sizes and names as the lists on Downloads. Large icons is the wall of cards.
    partial class GalleryView
    {
        RowView view = RowView.Icons;
        bool Cards => view == RowView.Icons;
        Font fName;
        Font NameFont { get { if (fName == null) { fName = Theme.UiSemi(10f); Disposed += (o, e) => fName.Dispose(); } return fName; } }

        public RowView View
        {
            get => view;
            set
            {
                if (view == value) return;
                // what was at the top stays in view
                EnsureLaid();
                string top = null;
                for (int i = 0; i < boxes.Length && sc.Value > 0; i++) if (!boxes[i].IsEmpty && boxes[i].Bottom > sc.Value) { top = items[i].Path; break; }
                if (picked.Count > 0 && atPath != null) top = atPath;
                view = value; hover = -1; hoverBin = hoverHide = hoverEdit = false; Hints.Set(tip, this, "");
                Arrange(); Measure(); Relayout(); sc.Fit();
                int at = top == null ? -1 : items.FindIndex(x => Same(x.Path, top) && !x.Twice);
                EnsureLaid();
                sc.JumpTo(at < 0 || boxes[at].IsEmpty ? 0 : Math.Max(0, boxes[at].Y - HeadH));
                Invalidate();
            }
        }

        public Rectangle BinForTest(int i) => Bin(CellRect(i), i);
        public Rectangle TickForTest(int i) => TickRect(CellRect(i), i);

        // the size of one place, gap left out: a whole row, or a tile as wide as makes the rows end even
        Size RowSize(int right, int gap)
        {
            if (view != RowView.Tiles) return new Size(Math.Max(S(60), right), (view == RowView.List ? S(44) : S(58)) - gap);
            int n = Math.Max(1, (right + gap) / (S(290) + gap));
            return new Size(Math.Max(S(60), (right - (n - 1) * gap) / n), S(78));
        }

        Rectangle RowIcon(Rectangle r)
        {
            int isz = view == RowView.Tiles ? S(56) : view == RowView.List ? S(26) : S(36);
            return new Rectangle(r.X + (view == RowView.Tiles ? S(11) : S(42)), r.Y + (r.Height - isz) / 2, isz, isz);
        }

        void Repaint() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate); } catch (Exception hid) { Log.Hidden(hid); } }

        static string When(DateTime utc) => utc.Year < 1980 ? "" : utc.ToLocalTime().Year == DateTime.Now.Year ? Glyphs.When(utc) : utc.ToLocalTime().ToString("d MMM yyyy");

        // what a row says under or after its name
        internal static string About(GalleryItem it)
        {
            if (it.Folder) return it.Count < 0 ? "Can't open it" : it.Count == 0 ? "Empty folder" : it.Count == 1 ? "1 item" : it.Count + " items";
            string t = (Path.GetExtension(it.Path) ?? "").TrimStart('.').ToUpperInvariant();
            t = t.Length == 0 ? "File" : t;
            if (it.Size > 0) t += " · " + Fmt.Bytes(it.Size);
            if (it.Status.Length > 0) t += " · " + it.Status;
            else if (it.From.Length > 0) t += " · from " + it.From;
            return t;
        }

        void PaintRow(Graphics g, GalleryItem it, Rectangle r, bool hot, int i)
        {
            var pen = GlassPen.Of(g);
            bool on = picked.Contains(it.Path);
            Kit.Hover(g, r, S(10), hot && !hoverBin && !hoverHide && !hoverEdit, "row" + i);
            if (on) Kit.Fill(g, r, S(10), Kit.Alpha(Theme.Accent, .16));
            if (DropOn != null && Same(it.Path, DropOn)) Kit.Stroke(g, new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), S(10), Theme.Accent, Math.Max(2, 2 * s));
            else if (keyboard && Same(it.Path, atPath)) Kit.Stroke(g, new RectangleF(r.X + S(1.5f), r.Y + S(1.5f), r.Width - S(3), r.Height - S(3)), S(9), Theme.Sub, Math.Max(1, s));

            var ic = RowIcon(r);
            float rad = view == RowView.Tiles ? S(10) : view == RowView.List ? S(6) : S(8);
            string show = it.Folder || it.Gone ? null : it.Path;
            if (it.Folder)
            {
                var room = RectangleF.Inflate(ic, view == RowView.Tiles ? S(3) : S(4), view == RowView.Tiles ? S(3) : S(4));
                if (view == RowView.List) room.X += S(2);
                FolderArt.Draw(g, room, it.Peek, FolderArt.Lift(g, this, it.Path, hot), Repaint, it.Count < 0);
            }
            else if (show != null && thumbs.TryGetValue(show, out var bmp))
            {
                float side = Math.Min(bmp.Width, bmp.Height);   // the middle of it, as in every list
                Kit.Image(g, bmp, ic, new RectangleF((bmp.Width - side) / 2, (bmp.Height - side) / 2, side, side), rad);
            }
            else
            {
                Color c = it.Doc ? TypeColour(it.Path) : Theme.KindTint(it.Kind);
                Kit.Grad(g, ic, rad, Color.FromArgb(Theme.IsLight ? 52 : 74, c), Color.FromArgb(Theme.IsLight ? 26 : 34, c), false);
                if (!it.Gone && Unpack.IsArchive(it.Path)) Theme.DrawIcon(g, ArchiveIcon.Get(ic.Width), ic, 1);
                else Icons.Glyph(g, it.Doc ? TypeGlyph(it.Path) : Glyphs.Of(it.Audio ? Kind.Audio : it.Kind), view == RowView.Tiles ? fIcon : fBin, ic, it.Gone ? Theme.Dim : c);
                if (show != null && Ask(show)) queue.Add(show);
                if (pen != null && show != null && !it.Audio && Asked(show) && (!it.Doc || Classifier.DocumentExt.Contains(Path.GetExtension(show) ?? ""))) pen.Loading(ic, rad, .06f);
            }
            if (it.Video && !it.Audio && view != RowView.List)
            {
                int d = Math.Min(S(22), ic.Width * 6 / 10);
                var badge = new Rectangle(ic.X + (ic.Width - d) / 2, ic.Y + (ic.Height - d) / 2, d, d);
                Kit.Dot(g, Color.FromArgb(150, 20, 20, 20), badge);
                Icons.Glyph(g, "\uE768", fBadge, badge, Color.White);
            }

            // the round tick: before the preview in a row, on its corner in a tile
            bool lit = on || hot || picked.Count > 0;
            if (lit || view != RowView.Tiles)   // a row always shows a faint ring, so its place isn't just a gap
            {
                var t = TickRect(r, i);
                if (lit) Kit.Dot(g, on ? Theme.Accent : Color.FromArgb(view == RowView.Tiles ? 150 : 40, 20, 20, 20), t);
                Kit.Stroke(g, t, 999, on ? Theme.Accent : Color.FromArgb(lit ? 170 : 60, Theme.Sub), Math.Max(1, s));
                if (on) Icons.Glyph(g, Glyphs.Check, fBadge, t, Theme.Ink);
            }

            // hover: the bin (and Hide) at the end; the date slides out of their way
            bool bin = !it.Folder && !it.Gone, hide = !it.Folder && it.Key.Length > 0;
            int end = r.Right - S(12);
            if (hot && (bin || hide))
            {
                int a = (int)(255 * fade);
                if (bin) { var b = Bin(r, i); Chip(g, b, hoverBin, "bin" + i); Icons.Glyph(g, Glyphs.Recycle, fBin, b, Color.FromArgb(a, hoverBin ? Theme.Red : Theme.OnPicture)); }
                if (hide) { var h = HideRect(r, it, i); Chip(g, h, hoverHide, "hide" + i); Icons.Glyph(g, Glyphs.Hide, fBin, h, Color.FromArgb(a, hoverHide ? Color.White : Theme.OnPicture)); }
                end = (hide ? HideRect(r, it, i) : Bin(r, i)).X - S(10);
            }
            PaintPencil(g, it, r, i, hot);
            var pencil = EditRect(r, it, i);
            if (!pencil.IsEmpty && (hot || keyboard && Focused && Same(it.Path, atPath))) end = Math.Min(end, pencil.X - S(10));
            if (Stars.Is(it.Path))
            {
                Icons.Draw(g, "\uE735", new Rectangle(end - S(14), r.Y + (r.Height - S(14)) / 2, S(14), S(14)), Theme.Sub, S(13));
                end -= S(22);
            }
            if (Tags != null && Tags.TryGetValue(it.Path, out var tag))
            {
                Kit.Dot(g, TagColour(tag), new Rectangle(end - S(10), r.Y + (r.Height - S(10)) / 2, S(10), S(10)));
                end -= S(20);
            }

            string name = Path.GetFileName(it.Path), about = About(it), when = When(it.When);
            Color ink = it.Gone ? Theme.Dim : Theme.Text;
            int tx = ic.Right + S(12);
            if (view == RowView.Tiles)
            {
                int tw = r.Right - S(10) - tx, low = Math.Max(0, end - tx);
                Ux.Text(g, name, NameFont, new Rectangle(tx, r.Y + S(9), tw, S(22)), ink, Ux.L);
                Ux.Text(g, about, fSub, new Rectangle(tx, r.Y + S(30), low, S(18)), Theme.Sub, Ux.L);
                Ux.Text(g, when, fSub, new Rectangle(tx, r.Y + S(48), low, S(18)), Theme.Dim, Ux.L);
            }
            else
            {
                int dw = when.Length > 0 ? Math.Min(Ux.Wide(when, fSub) + S(4), Math.Max(0, (end - tx) / 3)) : 0;
                Ux.Text(g, when, fSub, new Rectangle(end - dw, r.Y, dw, r.Height), Theme.Dim, Ux.R);
                int room = Math.Max(0, end - dw - S(12) - tx);
                if (view == RowView.List)
                {
                    int nw = Math.Min(Ux.Wide(name, NameFont) + S(2), room * 2 / 3);
                    Ux.Text(g, name, NameFont, new Rectangle(tx, r.Y, nw, r.Height), ink, Ux.L);
                    if (room - nw > S(50)) Ux.Text(g, about, fSub, new Rectangle(tx + nw + S(10), r.Y, room - nw - S(10), r.Height), Theme.Sub, Ux.L);
                }
                else
                {
                    int h = S(22) + S(18), y = r.Y + (r.Height - h) / 2;
                    Ux.Text(g, name, NameFont, new Rectangle(tx, y, room, S(22)), ink, Ux.L);
                    Ux.Text(g, about, fSub, new Rectangle(tx, y + S(21), room, S(18)), Theme.Sub, Ux.L);
                }
            }
            if (cut.Contains(it.Path)) Theme.Fill(g, r, Color.FromArgb(140, Theme.Bg), S(10));
        }
    }
}
