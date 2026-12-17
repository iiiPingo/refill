using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Refill
{
    // the row of format buttons on the Convert page. A plain FlowLayoutPanel paints the theme's flat page colour, which showed
    // as a black slab over the page's gradient; this one paints the page under it like SPanel does.
    class ConvertFlow : FlowLayoutPanel
    {
        public ConvertFlow()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
        }
        protected override void OnPaintBackground(PaintEventArgs e) { if (!Theme.Backdrop(e.Graphics, this, ClientRectangle)) base.OnPaintBackground(e); }
    }

    // the Convert page with nothing in it: the drop target itself. A card with what to do inside; it lights up while files
    // are dragged over it, and a click (or Enter) opens the file picker. The queue takes its place once files are added.
    class ConvertDrop : MbControl
    {
        public event Action Pick;
        readonly Tween hoverT, dragT;
        readonly Font fTitle, fSub;
        int dragCount;
        public bool Dragging { get; private set; }
        // room round the card for its light; the page sets the control this much outside the card on every side
        public int Pad => S(6);
        public double DragForTest => dragT.Target;
        public string TitleForTest => Title;

        public const string Kinds = "Videos, music, pictures, PDFs, documents, sheets, ebooks and more";
        public const string Hint = "Click to pick files, or press Ctrl+V to paste one";

        public ConvertDrop(float scale) : base(scale)
        {
            fTitle = Theme.UiSemi(11f); fSub = Theme.Ui(9f);
            hoverT = Tween.For(this); dragT = Tween.For(this);
            Cursor = Cursors.Hand;
            TakesFocus = true;
            AllowDrop = true;
            AccessibleName = "Drop files to convert";
            AccessibleRole = AccessibleRole.PushButton;
        }

        string Title => Dragging ? (dragCount == 1 ? "Let go to add this file" : dragCount > 1 ? "Let go to add " + dragCount + " files" : "Let go to add them") : "Drop files to convert";

        // files are being dragged over the page (count 0 when it can't tell yet)
        public void Over(bool on, int count = 0)
        {
            if (Dragging == on && dragCount == count) return;
            Dragging = on; dragCount = on ? count : 0;
            dragT.To(on ? 1 : 0, on ? Kit.HoverIn : Kit.HoverOut, Kit.Smooth);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hoverT.Hover(true); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverT.Hover(false); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); try { Pick?.Invoke(); } catch (Exception ex) { Log.Crash(ex); } }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) OnClick(EventArgs.Empty); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); Over(false); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try { Draw(e.Graphics); } catch (Exception ex) { Log.Crash(ex); }
        }

        void Draw(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            double h = hoverT.Value, d = dragT.Value, lit = Math.Max(d, Ring ? 1 : 0);
            float pad = Pad, rad = S(14);
            var card = new RectangleF(pad, pad, Width - 1 - pad * 2, Height - 1 - pad * 2);
            if (card.Width < S(40) || card.Height < S(40)) return;

            // dragging (or focused from the keyboard): the kit's soft accent light round the card, like a focused field
            if (lit > 0.01) Theme.Halo(g, card, rad, Theme.Accent, S(4), (int)(100 * lit));
            Theme.Tile(g, card, Theme.MixA(Theme.Card, Theme.CardHover, Math.Max(h, d) * 0.6), rad, s);

            // the drop edge: a dashed line inside the card that turns solid accent while files are over it
            var edge = RectangleF.Inflate(card, -S(10), -S(10));
            if (edge.Width > S(20) && edge.Height > S(20))
                using (var path = Theme.Round(edge, rad - S(6)))
                using (var pen = new Pen(Theme.MixA(Theme.Border, Theme.Accent, d), Math.Max(1, s) * (float)(1 + 0.5 * d)))
                {
                    if (d < 0.5) { pen.DashStyle = DashStyle.Custom; pen.DashPattern = new[] { 4f, 3f }; }
                    g.DrawPath(pen, path);
                }

            // the content, centred: the convert mark in a well, what to do, what it takes, how else to add
            int iconD = S(52), gap = S(10);
            int titleH = S(24), subH = S(20), hintH = S(20);
            bool roomy = card.Height >= iconD + titleH + subH + hintH + gap * 3 + S(28);
            int total = (roomy ? iconD + gap : 0) + titleH + S(4) + subH + S(2) + hintH;
            float y = card.Y + (card.Height - total) / 2f;
            if (roomy)
            {
                var well = new RectangleF(card.X + (card.Width - iconD) / 2f, y, iconD, iconD);
                Theme.Well(g, well, iconD / 2f, s);
                Icons.Draw(g, Glyphs.Convert, well, Theme.MixA(Theme.Sub, Theme.Accent, Math.Max(d, h * 0.5)), S(22));
                y += iconD + gap;
            }
            var text = Rectangle.Round(new RectangleF(card.X + S(16), y, card.Width - S(32), titleH));
            TextRenderer.DrawText(g, Title, fTitle, text, Theme.Text, Ux.C);
            text.Y += titleH + S(4); text.Height = subH;
            // too long for a narrow card: two lines rather than a line cut at both ends
            if (TextRenderer.MeasureText(g, Kinds, fSub, Size.Empty, Ux.C).Width > text.Width) { text.Height = subH * 2; TextRenderer.DrawText(g, Kinds, fSub, text, Theme.Sub, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding); text.Y += subH; }
            else TextRenderer.DrawText(g, Kinds, fSub, text, Theme.Sub, Ux.C);
            text.Y += subH + S(2); text.Height = hintH;
            TextRenderer.DrawText(g, Hint, fSub, text, Theme.Dim, Ux.C);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { hoverT.Snap(0); dragT.Snap(0); fTitle.Dispose(); fSub.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
