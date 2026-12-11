using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Refill
{
    // ---------------------------------------------------------------- a general list: group headers, rows with an optional checkbox and hover buttons
    class RowItem
    {
        public string Glyph = Glyphs.Folder, Title = "", Sub = "", Right = "";
        public bool Header, Checkable, Check = true, Dim;
        public object Tag;
        public List<(string act, string glyph, string tip)> Buttons = new List<(string act, string glyph, string tip)>();
        public string DragPath;   // drag the row out as a file (copy)
        public float Progress = -1;    // 0..1 draws a thin bar under the text (downloads); -1 = none
        public bool ProgressQuiet;     // paused or waiting: the bar is grey
        public bool Compact;           // one short line (finished downloads): name, then the detail beside it
    }

    class RowList : MbControl
    {
        public event Action<RowItem, string> Act;
        public event Action Checked;
        public event Action<RowItem, Point> Menu;   // right-click on a row (a point in this control)
        public string Empty = "Nothing here.";
        List<RowItem> rows = new List<RowItem>();
        readonly SmoothScroller sc;
        readonly Font fName, fSub, fIcon, fBtn, fHead, fCheck;
        int hover = -1; string hoverBtn;
        Point downAt; RowItem downRow;
        readonly ToolTip tip = new ToolTip();

        public RowList(float scale) : base(scale)
        {
            fName = Theme.UiSemi(10f); fSub = Theme.Ui(8.75f); fIcon = Theme.SymbolFont(12f); fBtn = Theme.SymbolFont(10.5f); fHead = Theme.UiSemi(10.5f); fCheck = Theme.SymbolFont(8.5f);
            sc = new SmoothScroller(this, () => Total() - Height) { S = v => S(v) };
        }

        public IReadOnlyList<RowItem> Rows => rows;
        public void SetRows(IEnumerable<RowItem> list) { rows = list.ToList(); sc.Fit(); Invalidate(); }

        int H(RowItem r) => r.Header ? S(40) : r.Compact ? S(44) : S(58);
        public int RowHeight(RowItem r) => H(r);
        int Total() { int t = 0; foreach (var r in rows) t += H(r); return t; }
        int Top(int i) { int t = 0; for (int k = 0; k < i; k++) t += H(rows[k]); return t; }

        Rectangle Row(int i) { var r = rows[i]; return new Rectangle(0, Top(i) - sc.Value, Width - S(14), H(r) - (r.Header ? 0 : S(6))); }
        Rectangle Box(Rectangle r, bool header) => new Rectangle(r.X + (header ? S(2) : S(14)), r.Y + (r.Height - S(20)) / 2, S(20), S(20));
        Rectangle Btn(Rectangle row, int k) { int bh = Math.Min(S(32), row.Height - S(6)); return new Rectangle(row.Right - S(8) - (k + 1) * S(34) - k * S(4), row.Y + (row.Height - bh) / 2, S(34), bh); }

        // a header's checkbox mirrors the rows under it
        IEnumerable<RowItem> Under(int header) { for (int k = header + 1; k < rows.Count && !rows[k].Header; k++) yield return rows[k]; }

        void DrawBox(Graphics g, Rectangle b, bool on, bool partial)
        {
            if (on || partial) Theme.Fill(g, b, Theme.Accent, S(5));
            else Theme.Stroke(g, b, Theme.Sub, S(5), Math.Max(1, s));
            if (on) Icons.Glyph(g, Glyphs.Check, fCheck, b, Theme.Ink);
            else if (partial) Theme.Fill(g, new Rectangle(b.X + S(5), b.Y + b.Height / 2 - S(1), b.Width - S(10), S(2)), Theme.Ink, S(1));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            if (rows.Count == 0) { TextRenderer.DrawText(g, Empty, fSub, new Rectangle(0, 0, Width, S(40)), Theme.Dim, Ux.L); return; }
            for (int i = 0; i < rows.Count; i++)
            {
                var it = rows[i];
                var r = Row(i);
                if (r.Bottom < 0) continue;
                if (r.Top > Height) break;
                if (it.Header)
                {
                    int x = r.X;
                    if (it.Checkable)
                    {
                        var under = Under(i).Where(u => u.Checkable).ToList();
                        int n = under.Count(u => u.Check);
                        DrawBox(g, Box(r, true), n > 0 && n == under.Count, n > 0 && n < under.Count);
                        x += S(32);
                    }
                    TextRenderer.DrawText(g, it.Title, fHead, new Rectangle(x, r.Y, r.Width - x - S(160), r.Height), Theme.Text, Ux.L);
                    TextRenderer.DrawText(g, it.Right, fSub, new Rectangle(r.Right - S(220), r.Y, S(210), r.Height), Theme.Sub, Ux.R);
                    continue;
                }
                Theme.Tile(g, r, i == hover ? Theme.CardHover : Theme.Card, S(8), s);
                int tx = r.X + S(12);
                if (it.Checkable) { DrawBox(g, Box(r, false), it.Check, false); tx = r.X + S(46); }
                int isz = it.Compact ? S(26) : S(32);
                var ic = new Rectangle(tx, r.Y + (r.Height - isz) / 2, isz, isz);
                Theme.Fill(g, ic, it.Dim ? Theme.CardSoft : Theme.AccentSoft, it.Compact ? S(6) : S(8));
                Icons.Glyph(g, it.Glyph, it.Compact ? fBtn : fIcon, ic, it.Dim ? Theme.Dim : Theme.AccentText);
                var buttons = i == hover ? it.Buttons : new List<(string act, string glyph, string tip)>();
                int textR = buttons.Count > 0 ? Btn(r, buttons.Count - 1).X - S(8) : r.Right - S(110);
                tx = ic.Right + S(12);
                if (it.Compact)
                {
                    // name first, the detail after it in grey, both on the one line
                    int room = Math.Max(0, textR - tx);
                    int nameW = Math.Min(TextRenderer.MeasureText(g, it.Title, fName, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(2), it.Sub.Length > 0 ? room * 2 / 3 : room);
                    TextRenderer.DrawText(g, it.Title, fName, new Rectangle(tx, r.Y, nameW, r.Height), it.Dim ? Theme.Sub : Theme.Text, Ux.L);
                    if (it.Sub.Length > 0 && room - nameW > S(40))
                        TextRenderer.DrawText(g, it.Sub, fSub, new Rectangle(tx + nameW + S(10), r.Y, room - nameW - S(10), r.Height), Theme.Sub, Ux.L);
                }
                else
                {
                    TextRenderer.DrawText(g, it.Title, fName, new Rectangle(tx, r.Y + S(8), textR - tx, S(22)), it.Dim ? Theme.Sub : Theme.Text, Ux.L);
                    TextRenderer.DrawText(g, it.Sub, fSub, new Rectangle(tx, r.Y + S(29), textR - tx, S(18)), Theme.Sub, Ux.L);
                }
                if (it.Progress >= 0)
                {
                    var bar = new Rectangle(tx, r.Bottom - S(7), Math.Max(S(20), (buttons.Count == 0 ? r.Right - S(14) : textR) - tx), Math.Max(2, S(3)));
                    Theme.Fill(g, bar, Theme.Track, bar.Height / 2);
                    int w = (int)(bar.Width * Math.Min(1f, it.Progress));
                    if (w > 0) Theme.Fill(g, new Rectangle(bar.X, bar.Y, Math.Max(bar.Height, w), bar.Height), it.ProgressQuiet ? Theme.Dim : Theme.Accent, bar.Height / 2);
                }
                if (buttons.Count == 0) TextRenderer.DrawText(g, it.Right, fSub, new Rectangle(r.Right - S(110), r.Y, S(98), r.Height), Theme.Dim, Ux.R);
                for (int k = 0; k < buttons.Count; k++)
                {
                    var br = Btn(r, k);
                    Theme.Fill(g, br, hoverBtn == buttons[k].act ? Theme.BtnHover : Theme.Btn, S(6));
                    Icons.Glyph(g, buttons[k].glyph, fBtn, br, k == buttons.Count - 1 ? Theme.AccentText : Theme.Text);
                }
            }
            sc.DrawBar(g);
        }

        int HitRow(Point p) { for (int i = 0; i < rows.Count; i++) if (Row(i).Contains(p)) return i; return -1; }
        string HitBtn(int i, Point p)
        {
            if (i < 0 || rows[i].Header) return null;
            for (int k = 0; k < rows[i].Buttons.Count; k++) if (Btn(Row(i), k).Contains(p)) return rows[i].Buttons[k].act;
            return null;
        }
        bool HitBox(int i, Point p) => i >= 0 && rows[i].Checkable && (rows[i].Header ? Box(Row(i), true) : new Rectangle(Row(i).X, Row(i).Y, S(44), Row(i).Height)).Contains(p);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) return;
            if (e.Button == MouseButtons.Left && downRow?.DragPath != null &&
                (Math.Abs(e.X - downAt.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - downAt.Y) > SystemInformation.DragSize.Height))
            {
                string f = downRow.DragPath; downRow = null;
                if (Paths.Exists(f)) try { DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { f }), DragDropEffects.Copy); } catch (Exception ex) { Log.Crash(ex); }
                return;
            }
            int h = HitRow(e.Location); string hb = HitBtn(h, e.Location);
            if (h != hover || hb != hoverBtn)
            {
                hover = h; hoverBtn = hb;
                Cursor = hb != null || HitBox(h, e.Location) ? Cursors.Hand : Cursors.Default;
                var b = h >= 0 ? rows[h].Buttons.FirstOrDefault(x => x.act == hb) : default;
                tip.SetToolTip(this, hb != null ? b.tip : h >= 0 && rows[h].DragPath != null ? "Drag it into a folder or a chat, or use Copy" : "");
                Invalidate();
            }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); hover = -1; hoverBtn = null; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (sc.MouseDown(e)) return;
            int h = HitRow(e.Location);
            downRow = h >= 0 && HitBtn(h, e.Location) == null ? rows[h] : null;
            downAt = e.Location;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            var was = downRow; downRow = null;
            if (sc.MouseUp(e)) return;
            if (e.Button == MouseButtons.Right && Menu != null) { int hr = HitRow(e.Location); if (hr >= 0 && !rows[hr].Header) Menu(rows[hr], e.Location); return; }
            if (e.Button != MouseButtons.Left) return;
            int h = HitRow(e.Location);
            if (h < 0) return;
            string b = HitBtn(h, e.Location);
            if (b != null) { Act?.Invoke(rows[h], b); return; }
            if (rows[h].Checkable && (HitBox(h, e.Location) || (!rows[h].Header && was == rows[h])))
            {
                if (rows[h].Header) { var under = Under(h).Where(u => u.Checkable).ToList(); bool all = under.All(u => u.Check); foreach (var u in under) u.Check = !all; }
                else rows[h].Check = !rows[h].Check;
                Invalidate();
                Checked?.Invoke();
            }
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int h = HitRow(e.Location);
            if (h >= 0 && !rows[h].Header && HitBtn(h, e.Location) == null && !rows[h].Checkable) Act?.Invoke(rows[h], "open");
        }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); sc.Wheel(e.Delta, S(58) * 1.5f); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); sc.Fit(); }
        protected override void Dispose(bool disposing) { if (disposing) { sc.Dispose(); tip.Dispose(); } base.Dispose(disposing); }
    }

    // ---------------------------------------------------------------- Gallery: thumbnails of the sorted images and videos
    class GalleryItem
    {
        public string Path;
        public Kind Kind;
        public bool Video, Audio, Pour;   // Video = plays in the quick player (videos and audio); Audio = a song (no picture); Pour = from Pour's download folder (browse only, never sorted)
        public DateTime When;
        public static bool IsVideo(string path) => Classifier.VideoExt.Contains(System.IO.Path.GetExtension(path) ?? "");
        public static bool IsAudio(string path) => Classifier.AudioExt.Contains(System.IO.Path.GetExtension(path) ?? "");
        public static bool IsPlayable(string path) => IsVideo(path) || IsAudio(path);
    }

    class GalleryView : MbControl
    {
        public event Action<string> Open, Recycle;
        public event Action<GalleryItem> Menu;   // right-click on a tile
        List<GalleryItem> items = new List<GalleryItem>();
        readonly ConcurrentDictionary<string, Bitmap> thumbs = new ConcurrentDictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly BlockingCollection<string> queue = new BlockingCollection<string>();
        readonly SmoothScroller sc;
        readonly Font fSub, fIcon;
        readonly ToolTip tip = new ToolTip();
        int hover = -1; Point downAt; int downIdx = -1; bool hoverBin;
        float fade; readonly System.Windows.Forms.Timer fadeT = new System.Windows.Forms.Timer { Interval = 15 };   // the bin button fades in on hover
        readonly Font fBin, fBadge;
        public string Empty = "No images sorted yet.";

        public GalleryView(float scale) : base(scale)
        {
            fSub = Theme.Ui(8.5f); fIcon = Theme.SymbolFont(20f); fBin = Theme.SymbolFont(10f); fBadge = Theme.SymbolFont(9f);
            sc = new SmoothScroller(this, () => Rows * Cell - Height) { S = v => S(v) };
            fadeT.Tick += (o, e) => { fade = Math.Min(1f, fade + 0.12f); if (fade >= 1f) fadeT.Stop(); if (hover >= 0) Invalidate(CellRect(hover)); };
            var t = new Thread(Loader) { IsBackground = true, Name = "Refill thumbnails", Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);   // the shell's video thumbnails want an STA thread (WIC is fine with it too)
            t.Start();
        }

        int Cell => S(128);
        int Cols => Math.Max(1, (Width - S(14)) / Cell);
        int Rows => (items.Count + Cols - 1) / Cols;

        public void SetItems(IEnumerable<GalleryItem> list) { items = list.ToList(); hover = Math.Min(hover, items.Count - 1); sc.Fit(); Invalidate(); }
        public int Count => items.Count;

        void Loader()
        {
            foreach (var p in queue.GetConsumingEnumerable())
            {
                try
                {
                    int max = S(116) + S(4);
                    var b = GalleryItem.IsPlayable(p) ? VideoProbe.Thumb(p, max) : ImageProbe.Thumb(p, max);   // songs: their cover art, if any
                    if (b != null) thumbs[p] = b;
                    if (IsHandleCreated) BeginInvoke((Action)Invalidate);
                }
                catch { }
            }
        }

        Rectangle CellRect(int i) { int c = Cols; return new Rectangle((i % c) * Cell, (i / c) * Cell - sc.Value, Cell - S(8), Cell - S(8)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(BackColor);
            if (items.Count == 0) { TextRenderer.DrawText(g, Empty, fSub, new Rectangle(0, 0, Width, S(40)), Theme.Dim, Ux.L); return; }
            int first = Math.Max(0, sc.Value / Cell * Cols), last = Math.Min(items.Count - 1, (sc.Value + Height) / Cell * Cols + Cols - 1);
            for (int i = first; i <= last; i++)
            {
                var r = CellRect(i);
                var it = items[i];
                string path = it.Path;
                Theme.Tile(g, r, i == hover ? Theme.CardHover : Theme.Card, S(8), s);
                if (thumbs.TryGetValue(path, out var bmp))
                {
                    var inner = Rectangle.Inflate(r, -S(6), -S(6));
                    float k = Math.Min(inner.Width / (float)bmp.Width, inner.Height / (float)bmp.Height);
                    float w = bmp.Width * k, h = bmp.Height * k;
                    g.DrawImage(bmp, inner.X + (inner.Width - w) / 2, inner.Y + (inner.Height - h) / 2, w, h);
                }
                else
                {
                    if (!it.Video || it.Audio) Icons.Glyph(g, Glyphs.Of(it.Audio ? Kind.Audio : it.Kind), fIcon, r, Theme.Dim);
                    if (!Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase) && asked.Add(path)) queue.Add(path);
                }
                if (it.Video)
                {
                    // a small play badge in the middle, so clips stand apart from photos
                    int d = S(30);
                    // songs: in the corner, so the note (or cover) stays visible
                    var badge = it.Audio ? new Rectangle(r.X + S(8), r.Y + S(8), d, d) : new Rectangle(r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
                    using (var b = new SolidBrush(Color.FromArgb(i == hover ? 210 : 150, 20, 20, 20))) g.FillEllipse(b, badge);
                    using (var pen = new Pen(Color.FromArgb(90, 255, 255, 255), Math.Max(1, s))) g.DrawEllipse(pen, badge);
                    Icons.Glyph(g, "", fBadge, new Rectangle(badge.X + S(1), badge.Y, badge.Width, badge.Height), i == hover ? Theme.Accent : Color.White);
                }
                if (i == hover)
                {
                    var bar = new Rectangle(r.X, r.Bottom - S(24), r.Width, S(24));
                    using (var b = new SolidBrush(Color.FromArgb(200, 30, 30, 30))) g.FillRectangle(b, bar);
                    TextRenderer.DrawText(g, Path.GetFileName(path), fSub, Rectangle.Inflate(bar, -S(6), 0), Theme.OnPicture, Ux.L);
                    // the Recycle Bin button, fading in
                    var bin = Bin(r);
                    int a = (int)(255 * fade);
                    Color back = hoverBin ? Color.FromArgb(a, 196, 64, 64) : Color.FromArgb((int)(220 * fade), 30, 30, 30);
                    using (var b = new SolidBrush(back)) g.FillEllipse(b, bin);
                    Icons.Glyph(g, Glyphs.Recycle, fBin, bin, Color.FromArgb(a, hoverBin ? Color.White : Theme.OnPicture));
                }
            }
            sc.DrawBar(g);
        }

        int Hit(Point p) { for (int i = 0; i < items.Count; i++) if (CellRect(i).Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) return;
            if (e.Button == MouseButtons.Left && downIdx >= 0 &&
                (Math.Abs(e.X - downAt.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - downAt.Y) > SystemInformation.DragSize.Height))
            {
                string f = items[downIdx].Path; downIdx = -1;
                if (Paths.Exists(f)) try { DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { f }), DragDropEffects.Copy); } catch (Exception ex) { Log.Crash(ex); }
                return;
            }
            int h = Hit(e.Location);
            bool hb = h >= 0 && Bin(CellRect(h)).Contains(e.Location);
            bool moved = h != hover;
            if (moved)
            {
                hover = h; fade = 0; if (h >= 0) fadeT.Start(); else fadeT.Stop();
                Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            if (hb != hoverBin || moved) { hoverBin = hb; tip.SetToolTip(this, h < 0 ? "" : hb ? "Send to the Recycle Bin" : (items[h].Video ? "Click to play" : "Click to open") + ", right-click for more, drag into Discord or a folder"); Invalidate(); }
        }
        Rectangle Bin(Rectangle cell) => new Rectangle(cell.Right - S(34), cell.Y + S(6), S(28), S(28));
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); hover = -1; hoverBin = false; fadeT.Stop(); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (sc.MouseDown(e)) return; downIdx = Hit(e.Location); if (downIdx >= 0 && Bin(CellRect(downIdx)).Contains(e.Location)) downIdx = -2 - downIdx; downAt = e.Location; }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int was = downIdx; downIdx = -1;
            if (sc.MouseUp(e)) return;
            int h = Hit(e.Location);
            if (h < 0) return;
            if (e.Button == MouseButtons.Right) { Menu?.Invoke(items[h]); return; }
            if (e.Button != MouseButtons.Left) return;
            if (was == -2 - h && Bin(CellRect(h)).Contains(e.Location)) { Recycle?.Invoke(items[h].Path); return; }
            if (h == was) Open?.Invoke(items[h].Path);
        }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); sc.Wheel(e.Delta, Cell * 1.2f); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); sc.Fit(); Invalidate(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { queue.CompleteAdding(); sc.Dispose(); tip.Dispose(); fadeT.Dispose(); fBadge.Dispose(); foreach (var b in thumbs.Values) b.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------- Stats: numbers and simple bars
    class StatsData
    {
        public int Week, Month, Total, Undone;
        public List<(string label, long value, string text)> Space = new List<(string, long, string)>();
        public List<(string label, long value, string text)> Weeks = new List<(string, long, string)>();
        public List<(string label, long value, string text)> Sites = new List<(string, long, string)>();
        public List<(string label, long value, string text)> Types = new List<(string, long, string)>();
    }

    class StatsView : MbControl
    {
        StatsData d;
        readonly SmoothScroller sc;
        readonly Font fBig, fSub, fH2, fBody;
        int contentH;

        public StatsView(float scale) : base(scale)
        {
            fBig = Theme.UiTitle(20f); fSub = Theme.Ui(8.75f); fH2 = Theme.UiSemi(10.5f); fBody = Theme.Ui(9.5f);
            sc = new SmoothScroller(this, () => contentH - Height) { S = v => S(v) };
        }

        public void SetData(StatsData data) { d = data; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            if (d == null) { TextRenderer.DrawText(g, "Counting…", fSub, new Rectangle(0, 0, Width, S(30)), Theme.Dim, Ux.L); return; }
            int w = Width - S(14), y = -sc.Value;

            // three numbers
            var nums = new[] { (d.Week.ToString(), "sorted this week"), (d.Month.ToString(), "this month"), (d.Total.ToString(), "all time" + (d.Undone > 0 ? " (" + d.Undone + " undone)" : "")) };
            int cw = (w - 2 * S(10)) / 3;
            for (int i = 0; i < 3; i++)
            {
                var r = new Rectangle(i * (cw + S(10)), y, cw, S(78));
                Theme.Tile(g, r, Theme.Card, S(8), s);
                TextRenderer.DrawText(g, nums[i].Item1, fBig, new Rectangle(r.X + S(16), r.Y + S(8), r.Width - S(20), S(38)), Theme.AccentText, Ux.L);
                TextRenderer.DrawText(g, nums[i].Item2, fSub, new Rectangle(r.X + S(16), r.Y + S(46), r.Width - S(20), S(20)), Theme.Sub, Ux.L);
            }
            y += S(98);
            y = Bars(g, "Space in each folder", d.Space, y, w, "Nothing sorted yet.");
            y = Bars(g, "Sorted per week (last 8 weeks)", d.Weeks, y, w, "Nothing sorted yet.");
            y = Bars(g, "What you download most", d.Types, y, w, "Nothing sorted yet.");
            y = Bars(g, "Top websites", d.Sites, y, w, "No website info yet (it comes from the download mark).");
            contentH = y + sc.Value;
            sc.DrawBar(g);
        }

        int Bars(Graphics g, string title, List<(string label, long value, string text)> rows, int y, int w, string empty)
        {
            TextRenderer.DrawText(g, title, fH2, new Rectangle(0, y, w, S(26)), Theme.Text, Ux.L);
            y += S(32);
            if (rows.Count == 0) { TextRenderer.DrawText(g, empty, fSub, new Rectangle(0, y, w, S(22)), Theme.Dim, Ux.L); return y + S(40); }
            long max = Math.Max(1, rows.Max(r => r.value));
            int labelW = S(150), textW = S(90), barW = w - labelW - textW - S(16);
            foreach (var (label, value, text) in rows)
            {
                TextRenderer.DrawText(g, label, fBody, new Rectangle(0, y, labelW, S(24)), Theme.Sub, Ux.L);
                var track = new Rectangle(labelW, y + S(7), barW, S(10));
                Theme.Fill(g, track, Theme.IsLight ? Theme.Border : Theme.Card, S(5));   // white on Light's canvas barely showed
                int bw = (int)(barW * (double)value / max);
                if (value > 0) Theme.Fill(g, new Rectangle(track.X, track.Y, Math.Max(S(6), bw), track.Height), Theme.Accent, S(5));
                TextRenderer.DrawText(g, text, fBody, new Rectangle(labelW + barW + S(12), y, textW, S(24)), Theme.Text, Ux.R);
                y += S(30);
            }
            return y + S(18);
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); sc.MouseMove(e); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); sc.MouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); sc.MouseUp(e); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); sc.Wheel(e.Delta, S(90)); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); sc.Fit(); }
        protected override void Dispose(bool disposing) { if (disposing) sc.Dispose(); base.Dispose(disposing); }
    }
}
