using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Refill
{
    // 2.2.0: a small pill at the foot of the window that says what letting go will do ("Drop to convert", "Drop to sort"),
    // and afterwards what was left out. It shows while files are dragged over the window, or for a few seconds with a note.
    sealed class DropBanner : MbControl
    {
        readonly Tween show;
        readonly Timer hide = new Timer();
        string text = "";
        public string Text2 => text;
        public bool On;   // wanted on screen (Visible also needs the window itself shown)
        public DropBanner(float scale) : base(scale)
        {
            Visible = false; TakesFocus = false; Enabled = false;
            Font = Theme.Body(10.5f);
            show = Tween.For(this);
            hide.Tick += (o, e) => { hide.Stop(); Away(); };
        }

        // while dragging: stays until Away() (or a drop)
        public void Say(string t, int forMs = 0, Point? near = null)   // near: by the pointer, not at the foot of the window
        {
            text = t;
            int w = Math.Min(Parent != null ? Parent.ClientSize.Width - S(40) : S(600), Ux.Wide(t, Font) + S(44));
            Size = new Size(Math.Max(S(160), w), S(40));
            if (Parent != null) Location = near is Point at
                ? new Point(Math.Max(S(4), Math.Min(at.X + S(16), Parent.ClientSize.Width - Width - S(4))), Math.Min(at.Y + S(22), Parent.ClientSize.Height - Height - S(4)))
                : new Point((Parent.ClientSize.Width - Width) / 2, Parent.ClientSize.Height - Height - S(22));
            BringToFront();
            On = true;
            if (!Visible) { show.Snap(0); Visible = true; }
            show.To(1, Kit.HoverIn, Kit.Smooth);
            hide.Stop();
            if (forMs > 0) { hide.Interval = forMs; hide.Start(); }
            Invalidate();
        }

        public void Away()
        {
            hide.Stop(); On = false;
            if (!Visible) return;
            show.Snap(0); Visible = false;   // gone at once (it is only a hint)
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try
            {
                var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.Back(g, this);
                var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
                Kit.Fill(g, r, r.Height / 2, Theme.Raised);
                Kit.Stroke(g, r, r.Height / 2, Kit.Mix(Theme.KitEdge, Theme.Accent, .55), Math.Max(1, s));
                Kit.Label(g, text, Font, r, Theme.Text, Ux.C | TextFormatFlags.EndEllipsis);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
        protected override void Dispose(bool disposing) { if (disposing) hide.Dispose(); base.Dispose(disposing); }
    }
}
