using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // "Pick files" for a torrent: tick the files to get. All are ticked to start with (or what aria2 has picked so far).
    class PickFilesDialog : DarkDialog
    {
        readonly CheckRows rows;
        readonly Label total;
        readonly FlatBtn ok;
        public List<int> Picked => rows.Items.Where(i => i.On).Select(i => i.Index).ToList();

        public PickFilesDialog(string name, List<Downloads.TorrentFile> files, float s) : base("Pick files", s, 492)
        {
            var sub = new SLabel
            {
                Text = (name ?? "").Length > 0 ? name : "Torrent", Font = Theme.Body(9.5f), ForeColor = Theme.Sub, BackColor = Theme.Bg,
                Location = new Point(S(24), S(54)), Size = new Size(S(412), S(22)), AutoEllipsis = true, UseMnemonic = false,
            };
            Controls.Add(sub);
            rows = new CheckRows(s) { Location = new Point(S(24), S(84)), Size = new Size(S(412), S(290)) };
            foreach (var f in files) rows.Items.Add(new CheckRows.Item { Index = f.Index, Text = f.Path, Right = Fmt.Bytes(f.Size), Size = f.Size, On = f.Selected });
            if (!rows.Items.Any(i => i.On)) foreach (var i in rows.Items) i.On = true;
            Controls.Add(rows);

            var all = new FlatBtn("All", s) { Location = new Point(S(24), S(386)), Width = S(70) };
            all.Click += (o, e) => { foreach (var i in rows.Items) i.On = true; rows.Invalidate(); Totals(); };
            var none = new FlatBtn("None", s) { Location = new Point(S(102), S(386)), Width = S(70) };
            none.Click += (o, e) => { foreach (var i in rows.Items) i.On = false; rows.Invalidate(); Totals(); };
            Controls.Add(all); Controls.Add(none);
            total = new SLabel { Font = Theme.Body(9f), ForeColor = Theme.Sub, BackColor = Theme.Bg, Location = new Point(S(184), S(392)), Size = new Size(S(252), S(22)), TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false };
            Controls.Add(total);

            Buttons("Download", "Cancel", S(440));
            ok = Controls.OfType<FlatBtn>().Last(b => b.Text == "Download");
            rows.Changed += Totals;
            Totals();
        }

        void Totals()
        {
            var on = rows.Items.Where(i => i.On).ToList();
            total.Text = on.Count + " of " + rows.Items.Count + " files · " + Fmt.Bytes(on.Sum(i => i.Size));
            if (ok != null) { ok.Enabled = on.Count > 0; ok.Invalidate(); }
        }
    }

    // a list of tick boxes drawn by hand: no native checkboxes or scroll bar. Wheel and drag scroll it smoothly.
    class CheckRows : Control
    {
        public class Item { public int Index; public string Text = "", Right = ""; public long Size; public bool On; }
        public readonly List<Item> Items = new List<Item>();
        public event Action Changed;
        readonly float s;
        readonly Font font, small;
        readonly SmoothScroller scroller;
        int hover = -1;
        int S(float v) => (int)Math.Round(v * s);
        int RowH => S(32);
        int MaxScroll => Math.Max(0, Items.Count * RowH - Height);

        public CheckRows(float scale)
        {
            s = scale;
            font = Theme.Word(9.5f);
            small = Theme.Body(8.5f);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Bg;
            scroller = new SmoothScroller(this, () => MaxScroll) { S = v => S(v) };
            TabStop = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { scroller.Dispose(); font.Dispose(); small.Dispose(); }
            base.Dispose(disposing);
        }

        int At(Point p) { int i = (p.Y + scroller.Value) / RowH; return i >= 0 && i < Items.Count ? i : -1; }

        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); scroller.Wheel(e.Delta, RowH * 3); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); scroller.CaptureLost(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); scroller.Fit(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); scroller.MouseUp(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (scroller.MouseMove(e)) { if (hover != -1) { hover = -1; Invalidate(); } return; }
            int h = At(e.Location); if (h != hover) { hover = h; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); scroller.Leave(); hover = -1; Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Control && e.KeyCode == Keys.A) { bool all = Items.Any(i => !i.On); foreach (var i in Items) i.On = all; Invalidate(); Changed?.Invoke(); e.Handled = true; }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (scroller.MouseDown(e)) return;
            int i = At(e.Location);
            if (i < 0 || e.Button != MouseButtons.Left) return;
            Items[i].On = !Items[i].On;
            Invalidate();
            Changed?.Invoke();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Back(g, this);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Fill(g, new RectangleF(0, 0, Width, Height), Theme.Glass(Theme.Card), S(14));   // one card with round corners
            int off = scroller.Value;
            int first = Math.Max(0, off / RowH), last = Math.Min(Items.Count - 1, (off + Height) / RowH);
            var pen = GlassPen.Of(g);
            using (pen?.Fade(new RectangleF(0, 0, Width, Height), off, MaxScroll - off))
            for (int i = first; i <= last; i++)
            {
                var it = Items[i];
                var r = new Rectangle(0, i * RowH - off, Width, RowH);
                double lit = HoverFade.At(this, i, i == hover);
                if (lit > 0) { var under = Theme.Glass(Theme.CardHover); Kit.Fill(g, RectangleF.Inflate(r, -S(2), -S(1)), S(9), Color.FromArgb((int)Math.Round(under.A * lit), under)); }
                Kit.Hover(g, RectangleF.Inflate(r, -S(2), -S(1)), S(9), i == hover, i);
                var box = new Rectangle(S(12), r.Y + (RowH - S(16)) / 2, S(16), S(16));
                if (it.On) Kit.Fill(g, box, S(4), Theme.Accent);
                else Kit.Stroke(g, box, S(4), Theme.Dim, Math.Max(1f, s * 1.2f));
                if (it.On)
                    Kit.Lines(g, Theme.Bg, Math.Max(1.5f, s * 1.8f), new[] { new PointF(box.X + box.Width * 0.24f, box.Y + box.Height * 0.52f), new PointF(box.X + box.Width * 0.43f, box.Y + box.Height * 0.70f), new PointF(box.X + box.Width * 0.77f, box.Y + box.Height * 0.32f) });
                int rw = Ux.Wide(it.Right, small);
                var tr = new Rectangle(S(38), r.Y, Width - S(38) - rw - S(24), RowH);
                Ux.Text(g, it.Text, font, tr, it.On ? Theme.Text : Theme.Sub, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.PathEllipsis);
                Ux.Text(g, it.Right, small, new Rectangle(Width - rw - S(14), r.Y, rw + S(4), RowH), Theme.Dim, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
            }
            if (pen == null) ListEnds.Over(g, new RectangleF(S(10), 0, Width - S(20), Height), Theme.Card, off, MaxScroll - off, s);
            scroller.DrawBar(g);
        }
    }
}
