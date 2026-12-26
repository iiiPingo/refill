using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The card at the top of the Replays tab: the replay on show with its picture, everything done with it (render, progress,
    // the video) and how its video should look. The picture stands left, as high as what is beside it; when the actions would
    // need a third line, the picture goes on top and everything under it.
    sealed class OsuHero : SPanel
    {
        readonly float s;
        readonly Font big, small;
        public readonly OsuPicture Shot;
        public readonly PageText Title, Score, Status, Edited;
        public readonly OsuBar Bar;
        public FlatBtn Render, Preview, Newest, Cancel, Anyway, Open, Copy, Share, Save;
        public readonly List<FlatBtn> Looks = new List<FlatBtn>();
        readonly HashSet<Control> off = new HashSet<Control>();
        bool arranging;

        public OsuHero(float scale)
        {
            s = scale; BackColor = Theme.Card;
            big = Theme.UiSemi(13.5f); small = Theme.Body(10f);
            Shot = new OsuPicture(scale);
            Title = new PageText(scale, "", null, big, small) { MaxLines = 2 };
            Score = new PageText(scale, "", null, small, small);
            Status = new PageText(scale, "", null, small, small);
            Edited = new PageText(scale, "Edited", null, small, small) { Size = new Size((int)(60 * scale), (int)(20 * scale)) };
            Bar = new OsuBar(scale);
            foreach (var c in new Control[] { Shot, Title, Score, Status, Edited, Bar }) Put(c);
            Score.ForeColor = Status.ForeColor = Edited.ForeColor = Theme.Sub;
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
        int Flow(int x, int y, int w, out int lines, out int end, params Control[] cs)
        {
            int at = x, line = 0; lines = 0; end = x;
            foreach (var c in cs.Where(Wanted))
            {
                int inset = c is FlatBtn b ? b.Inset : 0, width = c.Width;
                if (at > x && at - inset + width > x + w + inset) { y += line + S(6); at = x; line = 0; }
                if (at == x) lines++;
                c.SetBounds(at - inset, y + Math.Max(0, (S(34) - c.Height) / 2), width, c.Height);
                end = at + width - 2 * inset;
                at = end + S(8);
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

        // everything but the picture, from (x, y) down: where it ends, and how many lines the actions took
        int Column(int x, int y, int w, out int lines)
        {
            y = Words(Title, x, y, w) + S(4);
            y = Words(Score, x, y, w) + S(12);
            var looks = Looks.Cast<Control>().ToList();
            looks.Add(Save); looks.Add(Edited);
            Edited.Height = Edited.HeightFor(Edited.Width);
            y = Flow(x, y, w, out _, out _, looks.ToArray()) + S(12);
            int top = y;
            y = Flow(x, y, w, out lines, out int end, Cancel, Anyway, Open, Copy, Share, Render, Preview);
            if (!Wanted(Status)) return y;
            // what is going on: beside the buttons when there is room for it, else under them
            int bar = Wanted(Bar) ? S(10) : 0, sx = end + S(12), room = x + w - sx;
            bool beside = lines == 1 && room >= S(170) && Status.HeightFor(room) + bar <= S(34);
            if (!beside) { sx = x; room = w; }
            int th = Status.HeightFor(room), sy = beside ? top + (S(34) - th - bar) / 2 : y + S(8);
            Status.SetBounds(sx, sy, room, th);
            if (bar > 0) Bar.SetBounds(sx, sy + th + S(4), room, S(6));
            return beside ? y : sy + th + bar;
        }

        public void Arrange()
        {
            if (arranging || Width < S(100)) return;
            arranging = true;
            try
            {
                int w = Width, gap = S(12), h = 0;
                bool side = w >= S(420);     // on top only when the buttons would need three rows
                if (side)
                {
                    int Wide(int tall) => Math.Max(w * 38 / 100, Math.Min(w / 2, tall * 16 / 9));
                    int shotW = w * 44 / 100;
                    h = Column(shotW + gap, 0, w - shotW - gap, out int lines);
                    int fit = Wide(h);
                    if (fit != shotW) { shotW = fit; h = Column(shotW + gap, 0, w - shotW - gap, out lines); }
                    side = lines < 3;
                    if (side) Shot.SetBounds(0, 0, shotW, h);
                }
                if (!side)
                {
                    Shot.SetBounds(0, 0, w, Math.Min(w * 9 / 16, S(300)));
                    h = Column(0, Shot.Bottom + gap, w, out _);
                }
                if (Height != h + S(4)) Height = h + S(4);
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
