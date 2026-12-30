using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Refill
{
    // what quick look can do with a file besides showing it: come closer, and have its words picked
    interface ILookMore
    {
        void Zoom(int steps);          // from the keyboard: about the middle; 0 = back to how it opened
        string ZoomText { get; }       // "" as it opened
        string Picked { get; }         // the words picked, or null
        bool PickAll();
        void PickNone();
        event Action Changed;          // the zoom or the picked words
    }

    // how close something is looked at. It glides there, and what is under the mouse stays under the mouse
    sealed class Zoomer : IDisposable
    {
        readonly Ticker tick = new Ticker { Interval = 10 };
        readonly Action<float, Point> set;
        readonly Func<float> most;
        readonly float least;
        float want = 1; Point at;
        public float Now { get; private set; } = 1;
        public bool Moving => tick.Enabled;

        public Zoomer(float least, Func<float> most, Action<float, Point> set)
        {
            this.least = least; this.most = most; this.set = set;
            tick.Tick += (o, e) => Step();
        }

        public void Wheel(int delta, Point p)
        {
            bool notch = Math.Abs(delta) >= 120;   // a touchpad's small steps are followed as they come
            float to = want * (float)Math.Pow(1.25, delta / 120.0);
            To(notch && Math.Abs(to - 1) < .06f ? 1 : to, p, !notch);
        }

        public void To(float zoom, Point p, bool now = false)
        {
            want = Math.Max(least, Math.Min(Math.Max(least, most()), zoom)); at = p;
            if (now || !Anim.Enabled) { tick.Stop(); Land(); return; }
            tick.Start();
        }

        void Land() { Now = want; set(Now, at); }

        void Step()
        {
            double dt = Math.Min(.05, tick.Dt);
            float to = Now * (float)Math.Pow(want / Now, 1 - Math.Exp(-22 * dt));
            if (Math.Abs(to / want - 1) < .003f) { tick.Stop(); Land(); return; }
            Now = to; set(Now, at);
        }

        public void Dispose() => tick.Dispose();
    }

    // the words read off a picture or off a PDF's pages (each one a sheet), and the ones he has picked.
    // Places are parts of the sheet (0 to 1), so they stay right at any zoom.
    sealed class LookWords
    {
        sealed class Word { public string Text; public RectangleF At; public int Line; }
        readonly SortedDictionary<int, List<Word>> sheets = new SortedDictionary<int, List<Word>>();
        (int sheet, int word) from, to;
        public bool Picking { get; private set; }
        public static readonly Color Light = Color.FromArgb(110, 51, 144, 255);

        public bool Any => sheets.Values.Any(l => l.Count > 0);
        public bool Has(int sheet) => sheets.ContainsKey(sheet);

        public void Put(int sheet, OcrPage page)
        {
            var list = new List<Word>();
            float w = Math.Max(1, page.Width), h = Math.Max(1, page.Height);
            for (int i = 0; i < page.Lines.Count; i++)
                foreach (var x in page.Lines[i].Words)
                    if (!string.IsNullOrWhiteSpace(x.Text)) list.Add(new Word { Text = x.Text, Line = i, At = new RectangleF(x.X / w, x.Y / h, x.W / w, x.H / h) });
            sheets[sheet] = list;
        }

        // the word at a place on a sheet shown at this size; with near, the closest one when there is none right there. -1: none
        int Find(int sheet, PointF p, SizeF size, bool near)
        {
            if (!sheets.TryGetValue(sheet, out var list)) return -1;
            int best = -1; float least = float.MaxValue;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i].At;
                float dx = Math.Max(0, Math.Max(r.X - p.X, p.X - r.Right)) * size.Width, dy = Math.Max(0, Math.Max(r.Y - p.Y, p.Y - r.Bottom)) * size.Height;
                float d = dx + 4 * dy;   // the same line comes before a nearer word on another one
                if (d < least) { least = d; best = i; }
            }
            return near || least <= 5 ? best : -1;
        }
        public bool Over(int sheet, PointF p, SizeF size) => Find(sheet, p, size, false) >= 0;

        // pressed on a word: nothing is picked until the mouse moves on
        public bool Begin(int sheet, PointF p, SizeF size)
        {
            Picking = false;
            int i = Find(sheet, p, size, false);
            if (i < 0) return false;
            from = to = (sheet, i);
            return true;
        }
        public void Extend(int sheet, PointF p, SizeF size)
        {
            int i = Find(sheet, p, size, true);
            if (i >= 0) { to = (sheet, i); Picking = true; }
        }
        public bool PickWord(int sheet, PointF p, SizeF size) => Picking = Begin(sheet, p, size);
        public bool None() { bool had = Picking; Picking = false; return had; }
        public bool All()
        {
            var full = sheets.Where(x => x.Value.Count > 0).ToList();
            if (full.Count == 0) return false;
            from = (full[0].Key, 0); to = (full[full.Count - 1].Key, full[full.Count - 1].Value.Count - 1);
            return Picking = true;
        }

        IEnumerable<Word> In(int sheet)
        {
            if (!Picking || !sheets.TryGetValue(sheet, out var list)) yield break;
            var (a, b) = from.CompareTo(to) <= 0 ? (from, to) : (to, from);
            for (int i = 0; i < list.Count; i++) if ((sheet, i).CompareTo(a) >= 0 && (sheet, i).CompareTo(b) <= 0) yield return list[i];
        }

        // what to light up on a sheet: one bar for each line
        public IEnumerable<RectangleF> Lit(int sheet, RectangleF on) => In(sheet).GroupBy(w => w.Line).Select(g =>
        {
            var r = g.Select(w => w.At).Aggregate(RectangleF.Union);
            return RectangleF.Inflate(new RectangleF(on.X + r.X * on.Width, on.Y + r.Y * on.Height, r.Width * on.Width, r.Height * on.Height), 2, 2);
        });

        public string Text
        {
            get
            {
                var lines = sheets.Keys.SelectMany(s => In(s).GroupBy(w => w.Line).Select(g => string.Join(" ", g.Select(w => w.Text)))).ToList();
                return lines.Count == 0 ? null : string.Join("\r\n", lines);
            }
        }
    }

    // words are being picked and the mouse is past the top or bottom: the page goes on under it
    sealed class EdgeScroll : IDisposable
    {
        readonly Timer t = new Timer { Interval = 30 };
        readonly Control on; readonly SmoothScroller sc; readonly Action<Point> moved;
        public EdgeScroll(Control on, SmoothScroller sc, Action<Point> moved) { this.on = on; this.sc = sc; this.moved = moved; t.Tick += (o, e) => Go(); }
        public void Follow(int y) => t.Enabled = y < 0 || y > on.Height;
        public void Stop() => t.Stop();
        void Go()
        {
            var p = on.PointToClient(Cursor.Position);
            int past = p.Y < 0 ? p.Y : p.Y > on.Height ? p.Y - on.Height : 0;
            if (past == 0) { t.Stop(); return; }
            sc.JumpTo(sc.Value + Math.Sign(past) * Math.Min(60, 6 + Math.Abs(past) / 3));
            moved(p);
        }
        public void Dispose() => t.Dispose();
    }
}
