using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Refill
{
    // small controls for PageKit rows: a number at the right edge, a choice with a chevron, bars, and the type cards

    sealed class PageValue : MbControl
    {
        readonly Font f;
        readonly bool strong;
        public PageValue(float scale, string text, bool strong = true) : base(scale)
        {
            this.strong = strong;
            Text = text ?? ""; TakesFocus = false;
            f = strong ? Theme.UiSemi(12f) : Theme.Body(9.5f);
            Size = new Size(Ux.Wide(Text, f) + S(8), S(30));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            Theme.Back(e.Graphics, this);
            Ux.Text(e.Graphics, Text, f, ClientRectangle, strong ? Theme.AccentText : Theme.Sub, Ux.R);
        }
        protected override void Dispose(bool disposing) { if (disposing) f.Dispose(); base.Dispose(disposing); }
    }

    // "where it goes" at the right of a row: the words and a chevron; a click opens what can be done with it
    sealed class PageLink : MbControl
    {
        readonly Font f, fArrow;
        bool hot;
        public PageLink(float scale, string text, Action act) : base(scale)
        {
            Text = text ?? ""; Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            f = Theme.Word(10f); fArrow = Theme.Ui(12f);
            int w = Ux.Wide(Text, f) + S(44);
            Size = new Size(Math.Min(S(320), Math.Max(S(80), w)), S(34));
            Click += (o, e) => { try { act(); } catch (Exception ex) { Log.Crash(ex); } };
        }
        public void PressForTest() => OnClick(EventArgs.Empty);
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); }
        }
        protected override bool IsInputKey(Keys k) => k == Keys.Enter || base.IsInputKey(k);
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var r = new Rectangle(0, 0, Width, Height);
            double lit = HoverFade.At(this, "link", hot);
            if (lit > 0) { var over = Theme.Glass(Theme.CardHover); Theme.Fill(g, r, lit >= 1 ? over : Color.FromArgb((int)Math.Round(over.A * lit), over), Height / 2); }
            Kit.Hover(g, r, Height / 2f, hot);
            if (Ring) Kit.Stroke(g, new RectangleF(1, 1, Width - 2, Height - 2), Height / 2f, Theme.Sub, Math.Max(1, s));
            Ux.Text(g, Text, f, new Rectangle(S(10), 0, Math.Max(0, Width - S(34)), Height), hot ? Theme.Text : Theme.Sub, Ux.R);
            Ux.Text(g, "\u203A", fArrow, new Rectangle(Width - S(22), 0, S(14), Height), Theme.Dim, Ux.C);
        }
        protected override void Dispose(bool disposing) { if (disposing) { f.Dispose(); fArrow.Dispose(); } base.Dispose(disposing); }
    }

    // a bar with its figure after it, the same width in every row so the bars line up
    sealed class BarValue : MbControl
    {
        readonly Font f;
        readonly float part;
        public BarValue(float scale, double part, string text) : base(scale)
        {
            this.part = (float)Math.Max(0, Math.Min(1, part));
            Text = text ?? ""; TakesFocus = false;
            f = Theme.Body(9.5f);
            Size = new Size(S(360), S(28));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            int textW = S(96), barW = Math.Max(S(20), Width - textW - S(12));
            var track = new Rectangle(0, (Height - S(8)) / 2, barW, S(8));
            Theme.Well(g, track, S(4), s);
            if (part > 0) Theme.AccentFill(g, new Rectangle(track.X, track.Y, Math.Max(S(8), (int)(barW * part)), track.Height), S(4));
            Ux.Text(g, Text, f, new Rectangle(Width - textW, 0, textW, Height), Theme.Text, Ux.R);
        }
        protected override void Dispose(bool disposing) { if (disposing) f.Dispose(); base.Dispose(disposing); }
    }

    // a drive's used part, across the card, with its own room above and below so no words touch it
    sealed class Meter : MbControl
    {
        readonly float part;
        public Meter(float scale, double part) : base(scale)
        {
            this.part = (float)Math.Max(0, Math.Min(1, part));
            TakesFocus = false;
            Height = S(16);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var track = new Rectangle(0, S(2), Width - 1, S(8));
            Theme.Well(g, track, S(4), s);
            if (part > 0) Theme.AccentFill(g, new Rectangle(0, track.Y, Math.Max(S(8), (int)(track.Width * part)), track.Height), S(4));
        }
    }

    class TypeCard
    {
        public string Name = "", Folder = "", Glyph = "", Dir = "";   // Folder: shown only when it differs from the name
        public bool On;
        public int Count = -1;                                        // -1 = still counting
        public Action<bool> Set;
        public Action Change, More;                                   // More: right-click or the menu key (his own types)
    }

    // the types as compact cards in two columns: icon, name, how many files, a switch; a click changes the folder
    sealed class TypeGrid : MbControl
    {
        public readonly List<TypeCard> Cards;
        readonly Font fName, fSub, fIcon;
        readonly ToolTip tip = new ToolTip();
        int hover = -1, at = 0;
        public TypeGrid(float scale, List<TypeCard> cards) : base(scale)
        {
            Cards = cards;
            SetStyle(ControlStyles.Selectable, true);
            fName = Theme.Word(10.5f); fSub = Theme.Body(9f); fIcon = Theme.SymbolFont(12f);
            // worked out once: the page can still be laid out while it is being torn down, when the fonts are gone
            tall = Math.Max(S(56), fName.Height + fSub.Height + S(14));
            nameH = fName.Height; subH = fSub.Height;
            Height = HeightFor(S(600));
        }
        int Columns(int width) => width >= S(520) ? 2 : 1;
        readonly int tall, nameH, subH;
        int Tall => tall;
        int HeightFor(int width)
        {
            int rows = (Cards.Count + Columns(width) - 1) / Columns(width);
            return Math.Max(0, rows * (Tall + S(8)) - S(8)) + S(2);
        }
        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if (tall > 0 && width > 0) { height = HeightFor(width); specified |= BoundsSpecified.Height; }
            base.SetBoundsCore(x, y, width, height, specified);
        }
        public Rectangle CardRect(int i)
        {
            int cols = Columns(Width), w = (Width - (cols - 1) * S(8)) / cols;
            return new Rectangle(i % cols * (w + S(8)), i / cols * (Tall + S(8)), w, Tall);
        }
        public Rectangle SwitchRect(int i) { var r = CardRect(i); return new Rectangle(r.Right - S(54), r.Y + (r.Height - S(22)) / 2, S(40), S(22)); }
        int Hit(Point p) { for (int i = 0; i < Cards.Count; i++) if (CardRect(i).Contains(p)) return i; return -1; }

        public void Toggle(int i)
        {
            if (i < 0 || i >= Cards.Count) return;
            Cards[i].On = !Cards[i].On;
            Invalidate();
            try { Cards[i].Set?.Invoke(Cards[i].On); } catch (Exception ex) { Log.Crash(ex); }
        }
        void Run(Action a) { try { a?.Invoke(); } catch (Exception ex) { Log.Crash(ex); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            for (int i = 0; i < Cards.Count; i++)
            {
                var c = Cards[i];
                var r = CardRect(i);
                Theme.Tile(g, r, HoverFade.Mix(this, i, i == hover, Theme.CardSoft, Theme.CardHover), S(12), s);
                Kit.Hover(g, r, S(12), i == hover, i);
                if (Ring && i == at) Kit.Stroke(g, new RectangleF(r.X + 1.5f, r.Y + 1.5f, r.Width - 3, r.Height - 3), S(11), Theme.Sub, Math.Max(1, s));
                Icons.Glyph(g, c.Glyph, fIcon, new Rectangle(r.X + S(10), r.Y + (r.Height - S(26)) / 2, S(26), S(26)), c.On ? Theme.AccentText : Theme.Dim);
                var sw = SwitchRect(i);
                string count = c.Count < 0 ? "\u2026" : FolderFacts.Files(c.Count);
                int countW = Ux.Wide(count, fSub) + S(6);
                int tx = r.X + S(46), tw = Math.Max(0, sw.X - S(10) - countW - S(8) - tx);
                var ink = c.On ? Theme.Text : Theme.Dim;
                if (c.Folder.Length == 0) Ux.Text(g, c.Name, fName, new Rectangle(tx, r.Y, tw, r.Height), ink, Ux.L);
                else
                {
                    int block = nameH + S(2) + subH, ty = r.Y + (r.Height - block) / 2;
                    Ux.Text(g, c.Name, fName, new Rectangle(tx, ty, tw, nameH), ink, Ux.L);
                    Ux.Text(g, c.Folder, fSub, new Rectangle(tx, ty + nameH + S(2), tw, subH), Theme.Sub, Ux.L);
                }
                Ux.Text(g, count, fSub, new Rectangle(sw.X - S(10) - countW, r.Y, countW, r.Height), Theme.Sub, Ux.R);
                if (c.On) Theme.AccentFill(g, sw, sw.Height / 2);
                else Theme.Fill(g, sw, Theme.Track, sw.Height / 2);
                int d = sw.Height - S(6);
                Kit.Dot(g, c.On ? Theme.Ink : Theme.Text, new Rectangle(c.On ? sw.Right - d - S(3) : sw.X + S(3), sw.Y + S(3), d, d));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = Hit(e.Location);
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            if (h == hover) return;
            hover = h;
            Hints.Set(tip, this, h < 0 ? "" : "Click to change its folder" + (Cards[h].More != null ? ", right-click to change or remove the type" : ""), h < 0 ? (Rectangle?)null : CardRect(h));
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover != -1) { hover = -1; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int h = Hit(e.Location);
            if (h < 0) return;
            at = h;
            if (e.Button == MouseButtons.Right) { Run(Cards[h].More ?? Cards[h].Change); return; }
            if (e.Button != MouseButtons.Left) return;
            if (Rectangle.Inflate(SwitchRect(h), S(8), S(12)).Contains(e.Location)) Toggle(h);
            else Run(Cards[h].Change);
        }
        protected override bool IsInputKey(Keys k) => k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || k == Keys.Enter || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Cards.Count == 0) return;
            int cols = Columns(Width), to = at;
            switch (e.KeyCode)
            {
                case Keys.Left: to--; break;
                case Keys.Right: to++; break;
                case Keys.Up: to -= cols; break;
                case Keys.Down: to += cols; break;
                case Keys.Space: e.Handled = true; Toggle(at); return;
                case Keys.Enter: e.Handled = true; Run(Cards[at].Change); return;
                case Keys.Apps: e.Handled = true; Run(Cards[at].More); return;
                default: return;
            }
            e.Handled = true;
            at = Math.Max(0, Math.Min(Cards.Count - 1, to));
            (Parent as ScrollableControl)?.ScrollControlIntoView(this);
            Invalidate();
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) { fName.Dispose(); fSub.Dispose(); fIcon.Dispose(); tip.Dispose(); } base.Dispose(disposing); }
    }
}
