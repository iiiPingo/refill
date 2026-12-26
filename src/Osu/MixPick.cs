using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // one thing the picker offers: a skin, a preset, or one of the plain answers (keep, with the cursor)
    sealed class MixChoice
    {
        public string Title, Note, Badge, Path;     // Path null: a plain answer
        public string Key;                          // which plain answer
    }

    // The skin picker: search, and resting the mouse on a skin shows it in the play area before anything is chosen.
    // With ticks on it takes several skins.
    sealed class MixPick : Form
    {
        readonly float s;
        readonly bool multi;
        readonly List<MixChoice> all;
        List<MixChoice> shown;
        readonly List<MixChoice> ticked;
        readonly TextBox search;
        readonly Action<List<MixChoice>> done;
        readonly Action<MixChoice> hovering;
        readonly Font fName, fNote, fFind;
        int hover = -1, scroll;
        bool finished;

        int S(float v) => (int)Math.Round(v * s);
        int RowH => S(46);
        Rectangle List => new Rectangle(S(5), S(48), Width - S(10), Height - S(54));
        int Max => Math.Max(0, shown.Count * RowH - List.Height);

        public MixPick(float scale, Rectangle anchor, List<MixChoice> items, IEnumerable<MixChoice> selected, bool multi,
            Action<List<MixChoice>> done, Action<MixChoice> hovering)
        {
            s = scale;
            this.multi = multi;
            this.done = done;
            this.hovering = hovering;
            all = items;
            shown = items;
            ticked = selected?.ToList() ?? new List<MixChoice>();
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Card;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            fName = Theme.Word(10.5f); fFind = Theme.Body(10.5f);
            fNote = Theme.Body(9f);

            var wa = Screen.FromRectangle(anchor).WorkingArea;
            int w = S(380), h = Math.Min(S(54) + RowH * Math.Max(3, Math.Min(7, items.Count)), wa.Height - S(16));
            int x = Math.Max(wa.Left + S(4), Math.Min(anchor.Right - w, wa.Right - w - S(4)));
            // under the button; above it when there is no room, so the play area stays in sight as long as it can
            int y = anchor.Bottom + S(4) + h <= wa.Bottom ? anchor.Bottom + S(4) : Math.Max(wa.Top + S(4), anchor.Top - h - S(4));
            Bounds = new Rectangle(x, y, w, h);

            search = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = fFind };
            search.SetBounds(S(14), S(14), w - S(28), search.PreferredHeight);
            Ux.Cue(search, "Search by name");
            search.TextChanged += (o, e) =>
            {
                var words = search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                shown = words.Length == 0 ? all : all.Where(c => words.All(word => (c.Title + " " + c.Note + " " + c.Badge).IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToList();
                hover = -1;
                scroll = 0;
                Invalidate();
            };
            Controls.Add(search);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;       // a soft shadow
                return cp;
            }
        }

        protected override void OnLoad(EventArgs e) { base.OnLoad(e); if (GlassUi.Wear(this) == null) Solid(); }
        // with no glass to give it a shape it is rounded by Windows, like every other small window
        void Solid()
        {
            try
            {
                int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
                int edge = Theme.EdgeRef(Theme.Card); Native.DwmSetWindowAttribute(Handle, 34, ref edge, 4);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            search.Focus();
        }

        void Finish(bool apply)
        {
            if (finished) return;
            finished = true;
            var result = apply ? ticked.ToList() : null;
            try
            {
                hovering?.Invoke(null);
                if (result != null) done?.Invoke(result);
            }
            catch (Exception ex) { Log.Crash(ex); }
            try { Close(); Dispose(); } catch (Exception ex) { Log.Hidden(ex); }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Finish(multi);      // clicking away keeps the ticks; Esc leaves things as they were
        }

        void Choose(int i)
        {
            if (i < 0 || i >= shown.Count) return;
            var c = shown[i];
            if (!multi) { ticked.Clear(); ticked.Add(c); Finish(true); return; }
            int at = ticked.FindIndex(t => t.Path == c.Path);
            if (at >= 0) ticked.RemoveAt(at); else ticked.Add(c);
            Invalidate();
        }

        void Hover(int i)
        {
            if (i == hover) return;
            hover = i;
            Invalidate();
            try { hovering?.Invoke(i >= 0 && i < shown.Count ? shown[i] : null); }
            catch (Exception ex) { Log.Crash(ex); }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape) { Finish(false); return true; }
            if (key == Keys.Enter)
            {
                if (multi && hover < 0) Finish(true);
                else Choose(hover >= 0 ? hover : 0);
                return true;
            }
            if (key == Keys.Down || key == Keys.Up)
            {
                if (shown.Count == 0) return true;
                int next = Math.Max(0, Math.Min(shown.Count - 1, hover + (key == Keys.Down ? 1 : -1)));
                if (next * RowH < scroll) scroll = next * RowH;
                else if ((next + 1) * RowH > scroll + List.Height) scroll = (next + 1) * RowH - List.Height;
                Hover(next);
                return true;
            }
            return base.ProcessCmdKey(ref msg, key);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            scroll = Math.Max(0, Math.Min(Max, scroll - e.Delta * RowH / 120));
            Invalidate();
        }

        int At(Point p)
        {
            if (!List.Contains(p)) return -1;
            int i = (p.Y - List.Y + scroll) / RowH;
            return i < shown.Count ? i : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = At(e.Location);
            Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
            Hover(i);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) Choose(At(e.Location));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            try
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                if (GlassPen.Of(g) == null) g.Clear(Theme.Card); else Kit.Box(g, Theme.Glass(Theme.Card), ClientRectangle);
                Theme.Fill(g, new Rectangle(S(6), S(6), Width - S(12), S(36)), Theme.Field, S(8));
                Theme.Stroke(g, new Rectangle(0, 0, Width - 1, Height - 1), Theme.Border, 0, Math.Max(1, s));
                const TextFormatFlags f = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
                var list = List;
                g.SetClip(list);
                if (shown.Count == 0) Ux.Text(g, "Nothing matches", fNote, list, Theme.Dim, f | TextFormatFlags.HorizontalCenter);
                for (int i = Math.Max(0, scroll / RowH); i < shown.Count; i++)
                {
                    var r = new Rectangle(list.X, list.Y + i * RowH - scroll, list.Width, RowH);
                    if (r.Y > list.Bottom) break;
                    var c = shown[i];
                    if (i == hover) Theme.Fill(g, Rectangle.Inflate(r, 0, -S(1)), Theme.CardHover, S(8));
                    Kit.Hover(g, Rectangle.Inflate(r, 0, -S(1)), S(8), i == hover, "row");
                    int x = r.X + S(10);
                    if (multi)
                    {
                        var box = new Rectangle(x, r.Y + (RowH - S(18)) / 2, S(18), S(18));
                        bool on = ticked.Any(t => t.Path == c.Path);
                        if (on)
                        {
                            Theme.Fill(g, box, Theme.Accent, S(5));
                            using (var p = new Pen(Kit.Ink(Theme.Accent), Math.Max(2, S(2))))
                                Kit.Lines(g, p.Color, p.Width, new[] { new PointF(box.X + S(4), box.Y + S(9)), new PointF(box.X + S(8), box.Y + S(13)), new PointF(box.X + S(14), box.Y + S(5)) });
                        }
                        else Theme.Stroke(g, box, Theme.Dim, S(5), Math.Max(1, s));
                        x += S(28);
                    }
                    int badgeW = string.IsNullOrEmpty(c.Badge) ? 0 : Ux.Wide(c.Badge, fNote, TextFormatFlags.Default) + S(8);
                    int w = r.Right - x - badgeW - S(8);
                    var typed = search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (string.IsNullOrEmpty(c.Note)) Marker.Line(g, c.Title, fName, new Rectangle(x, r.Y, w, r.Height), Theme.Text, f, typed, s);
                    else
                    {
                        Marker.Line(g, c.Title, fName, new Rectangle(x, r.Y + S(3), w, S(22)), Theme.Text, f, typed, s);
                        Marker.Line(g, c.Note, fNote, new Rectangle(x, r.Y + S(24), w, S(18)), Theme.Sub, f, typed, s);
                    }
                    if (badgeW > 0) Ux.Text(g, c.Badge, fNote, new Rectangle(r.Right - badgeW - S(6), r.Y, badgeW, r.Height), Theme.Sub, f);
                }
                g.ResetClip();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fName.Dispose(); fNote.Dispose(); fFind.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // a colour to set in the tweaks: click to pick, right-click or Delete to leave the skin's own
    sealed class MixSwatch : MbControl, IPictured, ILit
    {
        RectangleF ILit.LitPart(out float rad) { rad = S(9); return new RectangleF(S(2), S(2), Width - S(4) - 1, Height - S(4) - 1); }
        Color? value;
        public Color? Value { get => value; set { if (this.value != value) { this.value = value; Invalidate(); } } }
        public event Action Cleared;
        bool over;
        public MixSwatch(float scale) : base(scale)
        {
            Size = new Size(S(34), S(34));
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); over = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = false; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Right) Cleared?.Invoke(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Delete) Cleared?.Invoke();
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) OnClick(EventArgs.Empty);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var r = new RectangleF(S(2), S(2), Width - S(4) - 1, Height - S(4) - 1);
            Theme.Fill(g, r, value ?? Theme.Field, S(9));
            Theme.Stroke(g, r, over || Ring ? Theme.Text : Theme.Border, S(9), Math.Max(1, S(1)));     // a ring only for the keyboard
            if (value == null)
                using (var p = new Pen(Theme.Dim, Math.Max(1.5f, S(1.6f))))
                {
                    float cx = Width / 2f, cy = Height / 2f, d = S(5);
                    g.DrawLine(p, cx - d, cy, cx + d, cy);
                    g.DrawLine(p, cx, cy - d, cx, cy + d);
                }
        }
    }

    // what scrolls under the play area: a panel moved inside its window, with the lists' own smooth scroll and thumb
    sealed class MixWell : SPanel, IScrolls
    {
        public readonly SPanel Content = new SPanel();
        readonly SmoothScroller scroll;
        readonly float s;
        int S(float v) => (int)Math.Round(v * s);
        public int Value => scroll.Value;
        void IScrolls.Hidden(out float above, out float below) { above = scroll.Value; below = Content.Height - Height - scroll.Value; }

        public MixWell(float scale)
        {
            s = scale;
            BackColor = Content.BackColor = Theme.Bg;
            scroll = new SmoothScroller(this, () => Content.Height - Height) { S = v => S(v) };
            Controls.Add(Content);
            Content.SizeChanged += (o, e) => { scroll.Fit(); Place(); Invalidate(); };
        }

        void Place() { if (Content.Top != -scroll.Value) Content.Top = -scroll.Value; }
        public void ScrollTo(int y) { scroll.JumpTo(y); Place(); Invalidate(); }

        // a control reached with the keyboard comes into view
        public void Show(Control c)
        {
            if (c.Top < scroll.Value) ScrollTo(c.Top - S(12));
            else if (c.Bottom > scroll.Value + Height) ScrollTo(c.Bottom - Height + S(12));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Content.Width = Math.Max(1, Width - S(14));
            scroll.Fit();
            Place();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            // Ctrl + wheel stays the text size
            if ((ModifierKeys & Keys.Control) != 0) { base.OnMouseWheel(e); return; }
            scroll.Wheel(e.Delta, S(90));
            Place();
            if (e is HandledMouseEventArgs handled) handled.Handled = true;    // the page behind stays put
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Place();
            scroll.DrawBar(e.Graphics);
        }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (scroll.MouseDown(e)) Place(); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (scroll.MouseMove(e)) Place(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); scroll.MouseUp(e); Place(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); scroll.Leave(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) scroll.Dispose();
            base.Dispose(disposing);
        }
    }
}
