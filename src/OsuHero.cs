using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The card at the top of the Replays tab: the replay on show with its picture, everything done with it (render, progress,
    // the video) and how its video should look. The picture stands left and the rest beside it; narrow, one under the other.
    sealed class OsuHero : SPanel
    {
        readonly float s;
        readonly Font big, small;
        public readonly OsuPicture Shot;
        public readonly PageText Title, Score, Status, Note, Edited;
        public readonly OsuBar Bar;
        public readonly Segmented Moment;
        public FlatBtn Render, RenderOpen, Preview, Browse, Newest, Cancel, Anyway, Open, Copy, Share, Save;
        public readonly List<FlatBtn> Looks = new List<FlatBtn>();
        readonly HashSet<Control> off = new HashSet<Control>();
        bool arranging;

        public OsuHero(float scale)
        {
            s = scale; BackColor = Theme.Card;
            big = Theme.UiSemi(13.5f); small = Theme.Body(10f);
            Shot = new OsuPicture(scale);
            Title = new PageText(scale, "", null, big, small);
            Score = new PageText(scale, "", null, small, small);
            Status = new PageText(scale, "", null, small, small);
            Note = new PageText(scale, "", null, small, small);
            Edited = new PageText(scale, "Edited", null, small, small) { Size = new Size((int)(60 * scale), (int)(20 * scale)) };
            Bar = new OsuBar(scale);
            Moment = new Segmented(scale, "10 s", "30 s", "1 min", "2 min") { Index = 1 };
            foreach (var c in new Control[] { Shot, Title, Score, Status, Note, Edited, Bar, Moment }) Put(c);
            Score.ForeColor = Status.ForeColor = Note.ForeColor = Edited.ForeColor = Theme.Sub;
        }

        public void Put(Control c) { c.BackColor = Theme.Card; if (c.Parent != this) Controls.Add(c); }

        // shown or left out (the rest close up); Visible can't be asked, it is false while the page is
        public void Want(Control c, bool on)
        {
            if (on) off.Remove(c); else off.Add(c);
            c.Visible = on;
        }
        public bool Wanted(Control c) => !off.Contains(c);

        int S(float v) => (int)Math.Round(v * s);

        // one after another, on to the next line when the room runs out; returns where the last line ends
        int Flow(int x, int y, int w, params Control[] cs)
        {
            int at = x, line = 0;
            foreach (var c in cs.Where(Wanted))
            {
                int inset = c is FlatBtn b ? b.Inset : 0, width = c is Segmented g ? Math.Min(g.SnugWidth + S(12), w) : c.Width;   // its own width again after a narrow spell
                if (at > x && at - inset + width > x + w + inset) { y += line + S(6); at = x; line = 0; }
                c.SetBounds(at - inset, y + Math.Max(0, (S(34) - c.Height) / 2), width, c.Height);
                at += width - 2 * inset + S(8);
                line = Math.Max(line, Math.Max(S(34), c.Height));
            }
            return y + line;
        }

        int Words(PageText t, int x, int y, int w)
        {
            if (!Wanted(t)) return y;
            int h = t.HeightFor(w);
            t.SetBounds(x, y, w, h);
            return y + h;
        }

        public void Arrange()
        {
            if (arranging || Width < S(100)) return;
            arranging = true;
            try
            {
                int w = Width;
                bool side = w >= S(640);
                int shotW = side ? Math.Min(S(430), w * 52 / 100) : Math.Min(w, S(560));
                Shot.SetBounds(0, 0, shotW, shotW * 9 / 16);
                int x = side ? shotW + S(20) : 0, y = side ? 0 : Shot.Bottom + S(14), col = w - x;
                y = Words(Title, x, y, col) + S(4);
                y = Words(Score, x, y, col) + S(14);
                y = Flow(x, y, col, Render, RenderOpen) + S(8);
                y = Flow(x, y, col, Preview, Moment) + S(8);
                y = Flow(x, y, col, Browse, Newest);
                y = Math.Max(y, Shot.Bottom);

                if (Wanted(Status))
                {
                    y += S(14);
                    int buttons = new[] { Anyway, Cancel }.Where(Wanted).Sum(b => b.Width + S(8));
                    int top = y, th = Status.HeightFor(Math.Max(S(120), w - buttons));
                    int rowH = Math.Max(th, buttons > 0 ? S(34) : th);
                    Status.SetBounds(0, top + (rowH - th) / 2, Math.Max(S(120), w - buttons), th);
                    int right = w;
                    foreach (var b in new[] { Cancel, Anyway }.Where(Wanted)) { b.SetBounds(right - b.Width + b.Inset, top, b.Width, b.Height); right -= b.Width + S(8); }
                    y += rowH;
                    if (Wanted(Bar)) { y += S(8); Bar.SetBounds(0, y, w, S(6)); y += S(6); }
                }
                if (Wanted(Open)) { y += S(14); y = Flow(0, y, w, Open, Copy, Share); y = Words(Note, 0, y + S(4), w); }
                y += S(16);
                var row = Looks.Cast<Control>().ToList();
                row.Add(Save); row.Add(Edited);
                Edited.Height = Edited.HeightFor(Edited.Width);
                y = Flow(0, y, w, row.ToArray());
                if (Height != y + S(4)) Height = y + S(4);
            }
            finally { arranging = false; }
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Arrange(); }
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) { big.Dispose(); small.Dispose(); } }
    }

    // a render's progress: a thin line that fills
    sealed class OsuBar : MbControl
    {
        float done = -1;
        public float Done { get => done; set { if (done == value) return; done = value; Invalidate(); } }
        public OsuBar(float scale) : base(scale) { TakesFocus = false; }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try
            {
                var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.Back(g, this);
                var r = new RectangleF(0, 0, Width - 1, Height - 1);
                Kit.Fill(g, r, r.Height / 2, Theme.Track);
                if (done > 0) Kit.Fill(g, new RectangleF(0, 0, Math.Max(r.Height, r.Width * Math.Min(1, done)), r.Height), r.Height / 2, Theme.Accent);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
    }
}
