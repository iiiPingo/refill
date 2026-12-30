using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // one file on the quick look pane. Everything about the file is read off the window's thread and kept in memory.
    interface ILook
    {
        void Begin();                  // laid out: it knows its size now
        void Wheel(int delta, Point at, bool ctrl);   // at: on this control
        void Key(Keys k);
        event Action<string> Failed;   // can't show it, and why
    }

    // a full-size picture on the graphics card, sent there once
    sealed class LookTex : IDisposable
    {
        GlassTex t; GlassGpu on; Bitmap of;
        public GlassTex Take(GlassPen p, Bitmap b)
        {
            var gpu = GlassUi.Gpu;
            if (t != null && (on != gpu || t.W != b.Width || t.H != b.Height)) Dispose();
            if (t == null) { t = gpu.Make(b.Width, b.Height, false); on = gpu; }
            if (of != b) { gpu.Upload(t, Point.Empty, b); of = b; p.Host.Fresh(); }
            return t;
        }
        public void Anew() => of = null;   // the same bitmap, drawn on again
        public void Dispose() { t?.Dispose(); t = null; of = null; }
    }

    static class LookIo
    {
        static readonly bool Mono = Type.GetType("Mono.Runtime") != null;
        const long MostPicture = 600L << 20, MostGif = 80L << 20;
        public const int Patience = 10000;   // ms before a file that won't open gives way to a card saying so
        // no more than three pictures are worked out at once, however fast the arrows go
        public static readonly SemaphoreSlim Gate = new SemaphoreSlim(3);

        public static bool Moves(string path) => Formats.Ext(path) == "gif" && new FileInfo(path).Length < MostGif;

        // the picture at the size it is shown at (Windows' own reader, the one the Gallery's previews use), and its full size
        public static Bitmap Picture(string path, Size box, out Size full)
        {
            full = Size.Empty;
            if (!File.Exists(path)) throw new IOException("It isn't there any more.");
            if (new FileInfo(path).Length > MostPicture) throw new IOException("This picture is too big to preview.");
            Bitmap b = null;
            if (!Mono) b = ImageProbe.Fit(path, box.Width, box.Height, out full);
            if (b != null) return b;
            try { using (var img = ImageIo.Load(path)) { full = img.Size; return Sized(img, box); } }
            catch (Exception hid) { Log.Hidden(hid); }
            if (!Mono) b = VideoProbe.Thumb(path, Math.Min(1600, Math.Max(box.Width, box.Height)));   // a design file: Windows may have a preview of it
            if (b == null) throw new IOException("Couldn't open this picture.");
            return b;
        }

        public static Bitmap Sized(Image img, Size box)
        {
            double k = Math.Min(1, Math.Min(box.Width / (double)img.Width, box.Height / (double)img.Height));
            var b = new Bitmap(Math.Max(1, (int)Math.Round(img.Width * k)), Math.Max(1, (int)Math.Round(img.Height * k)), PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, b.Width, b.Height), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel);
            }
            return b;
        }
    }

    // a picture, fitted; a GIF keeps moving
    sealed class LookPicture : Control, IGlassy, ILook, ILookMore
    {
        readonly float s;
        readonly string path;
        readonly CancellationToken stop;
        CancellationTokenSource mine;
        readonly Stopwatch since;
        readonly LookTex tex = new LookTex();
        readonly System.Windows.Forms.Timer again = new System.Windows.Forms.Timer { Interval = 180 };
        Bitmap now; bool small, begun;
        Size asked;
        int due;       // 1 while a frame waits to be taken: the GIF never gets ahead of the window
        public Size Full { get; private set; }
        public event Action<string> Failed;
        public event Action Known;
        // for tests: when the first picture, and the sharp one, were on screen, in ms after quick look was opened
        public double FirstMs = -1, SharpMs = -1;
        public int FramesForTest;
        public int Frame { get; private set; }   // of a GIF: the one on screen
        public bool HasPicture => now != null;

        public LookPicture(float scale, string path, Bitmap thumb, Stopwatch since, CancellationToken stop)
        {
            s = scale; this.path = path; this.stop = stop; this.since = since;
            now = thumb; small = thumb != null;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Enabled = false;   // the mouse goes to the pane
            again.Tick += (o, e) => { again.Stop(); if (zoomer.Moving) again.Start(); else if (Coarse()) Load(); };
            zoomer = new Zoomer(1, Most, ZoomTo);
        }

        public void Begin() { begun = true; Load(); }
        public void Wheel(int delta, Point at, bool ctrl) { if (now != null) zoomer.Wheel(delta, at); }
        public void Key(Keys k) { }

        // ---- closer: the wheel at the mouse, a drag moves it about, a double click there and back
        readonly Zoomer zoomer;
        PointF pan;      // how far its middle is from the view's
        const int MostSide = 8192; const long MostDots = 40_000_000;   // what is kept of a huge picture while it is looked at closely
        public event Action Changed;
        public float ZoomForTest => zoomer.Now;
        public RectangleF PlaceForTest => Place();
        public Size DotsForTest => now == null ? Size.Empty : now.Size;
        public bool Zoomed => zoomer.Now > 1;
        // up to eight screen dots for each of the picture's own
        float Most() { var f = Fitted(); return now == null || f.Width < 1 ? 1 : Math.Min(60, Math.Max(8, 8f * Math.Max(Full.Width, now.Width) / f.Width)); }
        public string ZoomText => !Zoomed || Full.IsEmpty ? "" : (int)Math.Round(100 * Place().Width / Full.Width) + "%";
        void ZoomTo(float z, Point at)
        {
            if (now == null || IsDisposed) return;
            // the spot under the mouse, kept for as long as the mouse stays: while the picture is smaller than the pane it is held in the middle
            if (spot == null || spotAt != at) { var was = shownAt.IsEmpty ? Fitted() : shownAt; spot = new PointF((at.X - was.X) / was.Width, (at.Y - was.Y) / was.Height); spotAt = at; }
            float fx = spot.Value.X, fy = spot.Value.Y;
            if (z <= 1) spot = null;
            var f = Fitted(); float w = f.Width * z, h = f.Height * z;
            pan = new PointF(at.X - fx * w + w / 2 - Width / 2f, at.Y - fy * h + h / 2 - Height / 2f);
            Hold(); Invalidate();
            if (!LookIo.Moves(path)) { again.Stop(); again.Start(); }   // sharper once it rests
            Changed?.Invoke();
        }
        // never pulled away from the view's edge, and in the middle while it fits
        void Hold()
        {
            var f = Fitted(); float x = Math.Max(0, (f.Width * zoomer.Now - Width) / 2), y = Math.Max(0, (f.Height * zoomer.Now - Height) / 2);
            pan = new PointF(Math.Max(-x, Math.Min(x, pan.X)), Math.Max(-y, Math.Min(y, pan.Y)));
            shownAt = Place();
        }
        RectangleF shownAt;
        PointF? spot; Point spotAt;
        public void Move(int dx, int dy) { spot = null; pan = new PointF(pan.X + dx, pan.Y + dy); Hold(); Invalidate(); }
        public void Zoom(int steps) => Zoom(steps, new Point(Width / 2, Height / 2));
        void Zoom(int steps, Point at) { if (now == null) return; if (steps == 0) zoomer.To(1, at); else zoomer.Wheel(120 * steps, at); }
        // there and back: its own size, or closer when it is shown at that already
        public void Toggle(Point at)
        {
            if (now == null) return;
            float own = Full.IsEmpty ? 1 : Full.Width / Math.Max(1, Fitted().Width);
            zoomer.To(Zoomed ? 1 : own > 1.3f ? own : 2.5f, at);
        }
        Size Wanted()
        {
            double w = Math.Max(1, Width), h = Math.Max(1, Height);
            if (Zoomed && !LookIo.Moves(path))
            {
                var p = Place();
                double k = Math.Min(1, Math.Min(MostSide / (double)Math.Max(p.Width, p.Height), Math.Sqrt(MostDots / ((double)p.Width * p.Height))));
                w = Math.Max(w, Math.Ceiling(p.Width * k)); h = Math.Max(h, Math.Ceiling(p.Height * k));
            }
            return new Size((int)w, (int)h);
        }
        bool Coarse()
        {
            var box = Wanted();
            if (box.Width <= asked.Width * 1.05 && box.Height <= asked.Height * 1.05) return false;
            return small || now == null || Full.IsEmpty || now.Width < Full.Width;   // all of it is there already: nothing sharper to get
        }

        // ---- the words on it
        public readonly LookWords Words = new LookWords();
        PointF On(Point at) { var p = Place(); return new PointF((at.X - p.X) / Math.Max(1, p.Width), (at.Y - p.Y) / Math.Max(1, p.Height)); }
        public bool OverWord(Point at) => now != null && Words.Over(0, On(at), Place().Size);
        public bool BeginPick(Point at) { bool had = Words.None(); bool on = now != null && Words.Begin(0, On(at), Place().Size); if (had) { Invalidate(); Changed?.Invoke(); } return on; }
        public void Pick(Point at) { Words.Extend(0, On(at), Place().Size); Invalidate(); Changed?.Invoke(); }
        public void PickWord(Point at) { Words.PickWord(0, On(at), Place().Size); Invalidate(); Changed?.Invoke(); }
        public string Picked => Words.Picking ? Words.Text : null;
        public bool PickAll() { if (!Words.All()) return false; Invalidate(); Changed?.Invoke(); return true; }
        public void PickNone() { if (Words.None()) { Invalidate(); Changed?.Invoke(); } }

        // a window made bigger wants a sharper one
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (zoomer != null && now != null) { spot = null; Hold(); }
            if (!begun || asked.IsEmpty || Width <= asked.Width * 1.05 && Height <= asked.Height * 1.05) return;
            again.Stop(); again.Start();
        }

        void Load()
        {
            var box = asked = Wanted();
            mine?.Cancel();
            mine = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var ct = mine.Token;
            var ui = UiTasks.Here;
            void Ui(Action a) => Task.Factory.StartNew(a, CancellationToken.None, TaskCreationOptions.None, ui);
            Task.Delay(LookIo.Patience, ct).ContinueWith(t => { if (!t.IsCanceled && !IsDisposed && now == null) Failed?.Invoke("This picture takes too long to open."); }, ui);
            Task.Run(() =>
            {
                LookIo.Gate.Wait(ct);
                try
                {
                    ct.ThrowIfCancellationRequested();   // already walked past
                    var b = LookIo.Picture(path, box, out var full);
                    Ui(() => Take(b, full, ct));
                }
                finally { LookIo.Gate.Release(); }
                if (LookIo.Moves(path)) Play(box, ct, Ui);
            }).ContinueWith(t =>
            {
                if (IsDisposed || ct.IsCancellationRequested || !t.IsFaulted) return;
                var why = t.Exception.GetBaseException();
                if (now != null && !small) { Log.Hidden(why); return; }   // a GIF whose later frames are broken keeps its first
                Failed?.Invoke(why is IOException && why.Message.Length < 60 ? why.Message : "Couldn't open this picture.");
            }, ui);
        }

        void Take(Bitmap b, Size full, CancellationToken ct, int frame = 0)
        {
            if (IsDisposed || ct.IsCancellationRequested) { b.Dispose(); return; }
            var old = now;
            now = b; small = false; FramesForTest++; Frame = frame;
            old?.Dispose();
            if (!full.IsEmpty && full != Full) { Full = full; Known?.Invoke(); }
            Hold();
            Invalidate();
        }

        // a GIF's frames, each worked out just before it is due; only the shown one is kept
        void Play(Size box, CancellationToken ct, Action<Action> ui)
        {
            using (var ms = new MemoryStream(File.ReadAllBytes(path)))
            using (var img = Image.FromStream(ms))
            {
                int n = 1;
                try { n = img.GetFrameCount(FrameDimension.Time); } catch (Exception hid) { Log.Hidden(hid); }
                if (n < 2) return;
                byte[] waits = null;
                try { waits = img.GetPropertyItem(0x5100)?.Value; } catch (Exception hid) { Log.Hidden(hid); }
                var full = img.Size;
                var clock = Stopwatch.StartNew();
                double at = 0;
                for (int i = 1; !ct.IsCancellationRequested; i = (i + 1) % n)
                {
                    int was = (i + n - 1) % n, wait = waits != null && waits.Length >= was * 4 + 4 ? BitConverter.ToInt32(waits, was * 4) * 10 : 100;
                    at += wait < 20 ? 100 : wait;   // as browsers do with a GIF that gives no time
                    img.SelectActiveFrame(FrameDimension.Time, i);
                    var b = LookIo.Sized(img, box);
                    double left = at - clock.Elapsed.TotalMilliseconds;
                    if (left < -500) at -= left;   // too heavy for its own pace: slower, never a rush to catch up
                    if (left > 0 && ct.WaitHandle.WaitOne((int)left)) { b.Dispose(); return; }
                    while (Volatile.Read(ref due) != 0) if (ct.WaitHandle.WaitOne(15)) { b.Dispose(); return; }   // not drawn yet (a hidden window): it waits
                    Volatile.Write(ref due, 1);
                    int shown = i;
                    ui(() => Take(b, full, ct, shown));
                }
            }
        }

        RectangleF Place()
        {
            var f = Fitted();
            if (!Zoomed) return f;
            float w = f.Width * zoomer.Now, h = f.Height * zoomer.Now;
            return new RectangleF((Width - w) / 2 + pan.X, (Height - h) / 2 + pan.Y, w, h);
        }
        RectangleF Fitted()
        {
            if (now == null) return new RectangleF(0, 0, 1, 1);
            float w = now.Width, h = now.Height;
            if (!Full.IsEmpty) { w = Full.Width; h = Full.Height; }
            else if (small && Math.Max(w, h) >= S(90)) { w *= 100; h *= 100; }   // the small preview of a picture whose own size isn't known yet: assume a big one
            float k = Math.Min(Math.Min(Width / w, Height / h), Math.Max(1, Math.Min(3, 300 * s / Math.Max(w, h))));   // tiny ones up to three times
            w *= k; h *= k;
            return new RectangleF((float)Math.Round((Width - w) / 2), (float)Math.Round((Height - h) / 2), (float)Math.Round(w), (float)Math.Round(h));
        }
        int S(float v) => (int)Math.Round(v * s);

        void Seen()
        {
            Volatile.Write(ref due, 0);
            if (FirstMs < 0) FirstMs = since.Elapsed.TotalMilliseconds;
            if (SharpMs < 0 && !small) SharpMs = since.Elapsed.TotalMilliseconds;
        }

        // what it was made from: shown in the same frame while the button is held on it
        public string MadeFrom;
        Bitmap before; readonly LookTex oldTex = new LookTex(); bool peek, asking;
        public bool PeekingForTest => peek && before != null;
        public bool Over(Point inMe) => now != null && Place().Contains(inMe);
        public event Action NoOriginal;
        public void Peek(bool on)
        {
            if (on == peek) return;
            peek = on;
            if (on && before == null && !asking && MadeFrom != null)
            {
                asking = true;
                var box = new Size(Math.Max(1, Width), Math.Max(1, Height)); string from = MadeFrom;
                Task.Run(() => { try { return LookIo.Picture(from, box, out _); } catch (Exception hid) { Log.Hidden(hid); return null; } })
                    .ContinueWith(t =>
                    {
                        asking = false;
                        if (IsDisposed) { t.Result?.Dispose(); return; }
                        before = t.Result;
                        if (before == null) NoOriginal?.Invoke();   // the picture itself is fine, so it stays
                        Invalidate();
                    }, UiTasks.Here);
            }
            Invalidate();
        }

        // the small "Original" label: at the top of the picture it names
        internal static RectangleF TagOn(RectangleF picture, Font f, float s, PointF origin)
        {
            var z = TextRenderer.MeasureText("Original", f, Size.Empty, TextFormatFlags.NoPrefix);
            float w = z.Width + 16 * s, h = z.Height + 6 * s;
            return new RectangleF(origin.X + picture.X + (picture.Width - w) / 2, origin.Y + picture.Y + 8 * s, w, h);
        }
        internal static void Tag(GlassPen p, RectangleF r, Font f)
        {
            p.Fill(r, r.Height / 2, Color.FromArgb(238, 22, 22, 24));
            p.Text("Original", f, r, Color.White, Ux.C);
        }
        internal static void Tag(Graphics g, RectangleF r, Font f)
        {
            Kit.Fill(g, r, r.Height / 2, Color.FromArgb(238, 22, 22, 24));
            Ux.Text(g, "Original", f, Rectangle.Round(r), Color.White, Ux.C);
        }
        Font tagFont;
        Font TagFont => tagFont ?? (tagFont = Theme.Body(9f));

        void IGlassy.Compose(GlassPen p)
        {
            if (Width < 2 || Height < 2) return;
            if (now == null) { float w = Math.Min(Width, Height * 1.5f); p.Loading(new RectangleF((Width - w) / 2, 0, w, Height), S(12), .05f); return; }
            var at = Place();
            using (p.Cut(new RectangleF(0, 0, Width, Height)))
            {
                if (PeekingForTest) { p.Whole(oldTex.Take(p, before), at, S(10)); Tag(p, TagOn(RectangleF.Intersect(at, ClientRectangle), TagFont, s, PointF.Empty), TagFont); }
                else p.Whole(tex.Take(p, now), at, S(10));
                foreach (var r in Words.Lit(0, at)) p.Fill(r, S(3), LookWords.Light);
            }
            Seen();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (now == null) return;
            g.InterpolationMode = zoomer.Moving ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
            var at = Place();
            g.DrawImage(PeekingForTest ? before : now, at);
            using (var lit = new SolidBrush(LookWords.Light)) foreach (var r in Words.Lit(0, at)) g.FillRectangle(lit, r);
            if (PeekingForTest) Tag(g, TagOn(RectangleF.Intersect(at, ClientRectangle), TagFont, s, PointF.Empty), TagFont);
            Seen();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { mine?.Cancel(); again.Dispose(); zoomer.Dispose(); tex.Dispose(); now?.Dispose(); now = null; oldTex.Dispose(); before?.Dispose(); before = null; tagFont?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // words that scroll: the start of a text file, or what an archive holds
    sealed class LookText : Control, IGlassy, ILook, ILookMore
    {
        readonly float s;
        readonly Func<string> read;
        readonly bool code;
        readonly CancellationToken stop;
        Font font;
        readonly SmoothScroller sc;
        string[] source = { "Loading…" };
        List<string> lines = new List<string>();
        List<(int row, int at)> from = new List<(int, int)>();   // where in the file each shown line begins
        int wrappedAt = -1;
        public event Action<string> Failed;
        public IReadOnlyList<string> LinesForTest => lines;
        int S(float v) => (int)Math.Round(v * s);
        int Lh => (int)Math.Ceiling(font.GetHeight(96) * 1.12f);
        int Tall => lines.Count * Lh + 2 * S(14);

        public LookText(float scale, Func<string> read, bool code, CancellationToken stop)
        {
            s = scale; this.read = read; this.code = code; this.stop = stop;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            font = Letters(1);
            sc = new SmoothScroller(this, () => Tall - Height) { S = S };
            edge = new EdgeScroll(this, sc, To);
        }

        public void Begin()
        {
            var ui = UiTasks.Here;
            Task.Run(read).ContinueWith(t =>
            {
                if (stop.IsCancellationRequested || IsDisposed) return;
                if (t.IsFaulted) { Failed?.Invoke("Couldn't read this file."); return; }
                source = t.Result.Replace("\r\n", "\n").Replace("\t", "    ").Split('\n'); here = true;
                wrappedAt = -1; Wrap(); sc.JumpTo(0); Invalidate();
            }, ui);
        }

        // long lines go on under themselves
        void Wrap()
        {
            int w = Math.Max(S(60), Math.Min(1900, Width - 2 * S(18)));
            if (w == wrappedAt) return;
            wrappedAt = w;
            float one = TextRenderer.MeasureText(new string('n', 40), font, Size.Empty, Ux.L & ~TextFormatFlags.EndEllipsis).Width / 40f;
            int most = Math.Max(8, (int)(w / Math.Max(1, one)));
            var to = new List<string>(); var begins = new List<(int, int)>();
            for (int row = 0; row < source.Length; row++)
            {
                string left = source[row]; int start = 0;
                while (left.Length > most)
                {
                    int at = left.LastIndexOf(' ', most - 1, most / 2);
                    at = at <= 0 ? most : at + 1;
                    if (at < left.Length && char.IsLowSurrogate(left[at])) at--;
                    to.Add(left.Substring(0, at)); begins.Add((row, start)); left = left.Substring(at); start += at;
                }
                to.Add(left); begins.Add((row, start));
            }
            lines = to; from = begins;
            sc.Fit();
        }

        public void Wheel(int delta, Point at, bool ctrl)
        {
            if (!ctrl) { sc.Wheel(delta, Lh * 3); return; }
            Letter(zoom * (float)Math.Pow(1.12, delta / 120.0), at.Y);
        }

        // ---- bigger letters
        float zoom = 1;
        bool here;     // the file's own words are shown
        public event Action Changed;
        public string ZoomText => Math.Abs(zoom - 1) < .01f ? "" : (int)Math.Round(zoom * 100) + "%";
        public float LetterForTest => font.Size;
        Font Letters(float z) => code ? new Font("Consolas", 10f * z * s * 96 / 72, GraphicsUnit.Pixel) : Theme.Body(10f * z);
        public void Zoom(int steps) => Letter(steps == 0 ? 1 : zoom * (float)Math.Pow(1.12, steps), Height / 2);
        void Letter(float to, int y)
        {
            to = Math.Max(.6f, Math.Min(5, to));
            if (Math.Abs(to - 1) < .03f && Math.Abs(to - zoom) > .05f) to = 1;
            if (to == zoom || lines.Count == 0) return;
            zoom = to;
            var next = Letters(to);
            if (Math.Abs(next.Size - font.Size) < .2f) { next.Dispose(); return; }
            // the line under the mouse stays there
            int line = Math.Max(0, Math.Min(lines.Count - 1, (y - S(14) + sc.Value) / Lh)); var keep = from[line];
            font.Dispose(); font = next;
            wrappedAt = -1; Wrap();
            int now = from.FindLastIndex(f => f.CompareTo(keep) <= 0);
            sc.JumpTo(Math.Max(0, now) * Lh + S(14) - y + Lh / 2);
            Invalidate(); Changed?.Invoke();
        }

        // ---- picking words: places are kept as in the file (row, letter), so they stay when the lines wrap anew
        (int row, int at) pickA, pickB; bool pressed, picked;
        readonly EdgeScroll edge;
        const TextFormatFlags Plain = Ux.L & ~TextFormatFlags.EndEllipsis;
        // the glass sets its letters a little closer than plain Windows drawing does
        int Wide(string t) => t.Length == 0 ? 0 : GlassUi.On && GlassUi.Of(FindForm()) != null ? (int)Math.Round(GlassPen.Wide(t, font)) : TextRenderer.MeasureText(t, font, Size.Empty, Plain).Width;
        (int row, int at) PlaceAt(Point p)
        {
            if (lines.Count == 0) return (0, 0);
            int i = (int)Math.Floor((p.Y - S(14) + sc.Value) / (double)Lh);
            if (i < 0) return (0, 0);
            if (i >= lines.Count) return (source.Length - 1, source[source.Length - 1].Length);
            string t = lines[i]; int x = p.X - S(18), lo = 0, hi = t.Length;
            while (lo < hi) { int mid = (lo + hi + 1) / 2; if (Wide(t.Substring(0, mid)) <= x) lo = mid; else hi = mid - 1; }
            if (lo < t.Length && x > (Wide(t.Substring(0, lo)) + Wide(t.Substring(0, lo + 1))) / 2) lo++;
            if (lo > 0 && lo < t.Length && char.IsLowSurrogate(t[lo])) lo++;
            return (from[i].row, from[i].at + lo);
        }
        void To(Point p) { pickB = PlaceAt(p); picked = pickA != pickB; Invalidate(); Changed?.Invoke(); }
        ((int row, int at) a, (int row, int at) b) Ends => pickA.CompareTo(pickB) <= 0 ? (pickA, pickB) : (pickB, pickA);
        public string Picked
        {
            get
            {
                if (!picked) return null;
                var (a, b) = Ends;
                if (a.row == b.row) return source[a.row].Substring(a.at, b.at - a.at);
                var sb = new StringBuilder(source[a.row].Substring(a.at));
                for (int r = a.row + 1; r < b.row; r++) sb.Append("\r\n").Append(source[r]);
                return sb.Append("\r\n").Append(source[b.row].Substring(0, b.at)).ToString();
            }
        }
        public bool PickAll()
        {
            if (!here) return false;
            pickA = (0, 0); pickB = (source.Length - 1, source[source.Length - 1].Length); picked = pickA != pickB;
            Invalidate(); Changed?.Invoke(); return picked;
        }
        public void PickNone() { if (!picked) return; picked = false; Invalidate(); Changed?.Invoke(); }
        void PickWord(Point p)
        {
            var (row, at) = PlaceAt(p); string t = source[row];
            bool Part(char c) => char.IsLetterOrDigit(c) || c == '_';
            int a = at, b = at;
            while (a > 0 && Part(t[a - 1])) a--;
            while (b < t.Length && Part(t[b])) b++;
            pickA = (row, a); pickB = (row, b); picked = a != b; Invalidate(); Changed?.Invoke();
        }
        // the part of a shown line that is picked
        bool Lit(int i, Rectangle at, out Rectangle r)
        {
            r = Rectangle.Empty;
            if (!picked) return false;
            var (a, b) = Ends; var f = from[i]; int len = lines[i].Length;
            if (f.row < a.row || f.row > b.row) return false;
            int x = f.row == a.row ? Math.Max(0, a.at - f.at) : 0, y = f.row == b.row ? Math.Min(len, b.at - f.at) : len;
            if (x > len || y < 0 || x > y || x == y && len > 0) return false;
            int left = Wide(lines[i].Substring(0, x)), right = Wide(lines[i].Substring(0, y));
            r = new Rectangle(at.X + left, at.Y, Math.Max(S(4), right - left), at.Height);
            return true;
        }
        public void Key(Keys k)
        {
            int page = Math.Max(1, Height - 2 * Lh);
            if (k == Keys.Down) sc.Wheel(-120, Lh * 2);
            else if (k == Keys.Up) sc.Wheel(120, Lh * 2);
            else if (k == Keys.PageDown) sc.Wheel(-120, page);
            else if (k == Keys.PageUp) sc.Wheel(120, page);
            else if (k == Keys.Home) sc.JumpTo(0);
            else if (k == Keys.End) sc.JumpTo(int.MaxValue / 4);
        }

        IEnumerable<(int line, string text, Rectangle at)> Seen()
        {
            int lh = Lh, top = S(14) - sc.Value;
            for (int i = Math.Max(0, (-top) / lh); i < lines.Count && top + i * lh < Height; i++)
                yield return (i, lines[i], new Rectangle(S(18), top + i * lh, Math.Max(1, Width - 2 * S(18)), lh));
        }

        void IGlassy.Compose(GlassPen p)
        {
            p.Fill(new RectangleF(0, 0, Width, Height), S(14), Kit.Alpha(Color.Black, .28));
            using (p.Fade(new RectangleF(0, 0, Width, Height), sc.Value, Tall - Height - sc.Value))
            foreach (var (line, text, at) in Seen())
            {
                if (Lit(line, at, out var lit)) p.Fill(lit, 0, LookWords.Light);
                p.Text(text, font, at, Kit.Mix(Theme.Sub, Theme.Text, .75), Plain);
            }
            p.Record(g => sc.DrawBar(g));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            using (ListEnds.Fade(e.Graphics, this, ClientRectangle, sc.Value, Tall - Height - sc.Value, s))
            using (var light = new SolidBrush(LookWords.Light))
            foreach (var (line, text, at) in Seen())
            {
                if (Lit(line, at, out var lit)) e.Graphics.FillRectangle(light, lit);
                if (text.Length > 0) Ux.Text(e.Graphics, text, font, at, Theme.Text, Plain);
            }
            sc.DrawBar(e.Graphics);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (sc != null) { Wrap(); sc.Fit(); } }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (sc.MouseDown(e) || e.Button != MouseButtons.Left || !here) return;
            if (e.Clicks == 2) { PickWord(e.Location); return; }
            PickNone(); pickA = pickB = PlaceAt(e.Location); pressed = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool bar = sc.MouseMove(e);
            var want = here && !bar ? Cursors.IBeam : Cursors.Default;
            if (Cursor != want) Cursor = want;
            if (!pressed) return;
            To(e.Location); edge.Follow(e.Y);
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); sc.MouseUp(e); pressed = false; edge.Stop(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); if (!Capture) { pressed = false; edge.Stop(); } }
        protected override void Dispose(bool disposing) { if (disposing) { edge.Dispose(); sc.Dispose(); font.Dispose(); } base.Dispose(disposing); }
    }

    // a PDF's pages. A PDF is too risky to take apart inside Refill, so Windows' own PDF reader does it in a process of its
    // own (Windows.Data.Pdf, through PowerShell like the OCR) and hands over pictures, one by one. Until the first one
    // arrives the Gallery's small preview stands in for it.
    sealed class LookPages : Control, IGlassy, ILook, ILookMore
    {
        public const int MaxPages = 40;
        sealed class Leaf { public string File; public Size Size; public Bitmap B; public bool Asked, Read; public int For, Finer; public readonly LookTex Tex = new LookTex(); public void Free() { B?.Dispose(); B = null; Asked = false; For = 0; Tex.Dispose(); } }
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 60 };
        readonly string dir = Path.Combine(Path.GetTempPath(), "Refill-pages-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        readonly List<Leaf> pages = new List<Leaf>();
        readonly Leaf stand = new Leaf();
        readonly SmoothScroller sc;
        readonly Font fNote;
        readonly float s;
        readonly string path;
        readonly CancellationToken stop;
        string note = "Loading pages…";
        bool finished;
        int total = -1;
        public event Action<string> Failed;
        public int PagesForTest => pages.Count;
        public bool ShowsForTest => pages.Any(l => l.B != null);
        public double FirstMs = -1;    // tests: when the first real page was on screen, in ms after quick look was opened
        readonly Stopwatch since = Stopwatch.StartNew();
        int S(float v) => (int)Math.Round(v * s);

        internal const string Script = @"param([string]$src, [string]$dir, [int]$max, [int]$width, [int]$first = 0)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
$null = [Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType = WindowsRuntime]
$null = [Windows.Data.Pdf.PdfPageRenderOptions, Windows.Data.Pdf, ContentType = WindowsRuntime]
$null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]
$methods = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 }
$asTask = ($methods | Where-Object { $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
$asAction = ($methods | Where-Object { $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' })[0]
function Await($op, [Type]$t) { $task = $asTask.MakeGenericMethod($t).Invoke($null, @($op)); $task.Wait(-1) | Out-Null; $task.Result }
$file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($src)) ([Windows.Storage.StorageFile])
$doc = Await ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
[IO.File]::WriteAllText((Join-Path $dir 'count.txt'), [string]$doc.PageCount)
for ($i = $first; $i -lt [Math]::Min($doc.PageCount, $max); $i++) {
  $page = $doc.GetPage($i)
  $stream = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
  $opt = New-Object Windows.Data.Pdf.PdfPageRenderOptions
  $opt.DestinationWidth = $width
  $asAction.Invoke($null, @($page.RenderToStreamAsync($stream, $opt))).Wait(-1) | Out-Null
  $net = [System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($stream.GetInputStreamAt(0))
  $tmp = Join-Path $dir ('p' + $i + '.tmp')
  $out = [IO.File]::Create($tmp); $net.CopyTo($out); $out.Close()
  [IO.File]::Move($tmp, (Join-Path $dir ('p' + $i + '.png')))
  $page.Dispose(); $stream.Dispose()
}
";

        public LookPages(float scale, string path, Bitmap thumb, CancellationToken stop)
        {
            s = scale; this.path = path; this.stop = stop;
            stand.B = thumb; if (thumb != null) stand.Size = thumb.Size;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            fNote = Theme.Body(10f);
            sc = new SmoothScroller(this, () => Tall - Height) { S = S };
            zoomer = new Zoomer(.5f, () => 4, ZoomTo);
            edge = new EdgeScroll(this, sc, p => Pick(p));
            rest.Tick += (o, e) => { rest.Stop(); Rested(); };
            poll.Tick += (o, e) => { try { Take(); } catch (Exception ex) { Log.Crash(ex); poll.Stop(); } };
        }

        public void Begin()
        {
            var ui = UiTasks.Here;
            int width = Math.Max(700, Math.Min(1800, Leafs));
            if (Reader != null) { width = Math.Max(1400, width); rest.Start(); }   // small letters are read well from this size on
            Task.Run(() =>
            {
                try
                {
                    // a quick walk with the arrows starts no PDF reader for each one passed
                    if (stop.WaitHandle.WaitOne(120)) return;
                    Directory.CreateDirectory(dir);
                    string script = Path.Combine(dir, "pages.ps1");
                    File.WriteAllText(script, Script, new UTF8Encoding(false));
                    var r = Proc.Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + EnginePacks.Q(script) + " -src " + EnginePacks.Q(Path.GetFullPath(path)) + " -dir " + EnginePacks.Q(dir) + " -max " + MaxPages + " -width " + width, stop, null, 180000);
                    if (r.Exit != 0) Log.Write("quick look pdf: " + r.Err);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Write("quick look pdf: " + ex.Message); }
            }).ContinueWith(_ => { finished = true; if (IsDisposed) Clean(); }, ui);
            poll.Start();
        }

        // the pages that have arrived since the last look
        void Take()
        {
            if (total < 0 && File.Exists(Path.Combine(dir, "count.txt")) && int.TryParse(File.ReadAllText(Path.Combine(dir, "count.txt")).Trim(), out var n)) total = n;
            bool was = finished;
            while (pages.Count < MaxPages)
            {
                string f = Path.Combine(dir, "p" + pages.Count + ".png");
                if (!File.Exists(f)) break;
                pages.Add(new Leaf { File = f, Size = PngSize(f) });
                Invalidate();
            }
            if (!was) return;
            poll.Stop();
            // Windows couldn't take it apart (a password, a damaged file)
            if (pages.Count == 0) { Failed?.Invoke("Couldn't show the pages. It may need a password."); return; }
            note = total > pages.Count ? "The first " + pages.Count + " of " + total + " pages. Open it to see the rest." : null;
            sc.Fit(); Invalidate();
        }

        static Size PngSize(string f)
        {
            var h = new byte[24];
            using (var fs = File.OpenRead(f)) if (fs.Read(h, 0, 24) < 24) return new Size(100, 141);
            return new Size(Math.Max(1, h[16] << 24 | h[17] << 16 | h[18] << 8 | h[19]), Math.Max(1, h[20] << 24 | h[21] << 16 | h[22] << 8 | h[23]));
        }

        int Gap => S(12);
        int Leafs => Math.Max(1, Math.Min(S(980), Width - 2 * S(20)));
        List<(Leaf leaf, Rectangle at)> Laid()
        {
            var to = new List<(Leaf, Rectangle)>();
            int w = (int)Math.Round(Leafs * zoom), x = (Width - w) / 2 + (int)Math.Round(pan), y = 0;
            foreach (var l in pages.Count > 0 ? pages : stand.B != null ? new List<Leaf> { stand } : new List<Leaf>())
            {
                int h = (int)((long)w * l.Size.Height / Math.Max(1, l.Size.Width));
                to.Add((l, new Rectangle(x, y, w, h)));
                y += h + Gap;
            }
            return to;
        }
        int Tall { get { var l = Laid(); return (l.Count > 0 ? l[l.Count - 1].at.Bottom : 0) + (finished && note != null ? S(44) : 0); } }

        // pages near the view are kept ready, the rest are let go of
        List<(Leaf leaf, Rectangle at)> Near()
        {
            var seen = new List<(Leaf, Rectangle)>();
            foreach (var (l, r0) in Laid())
            {
                var r = r0; r.Offset(0, -sc.Value);
                bool near = r.Bottom > -Height && r.Top < 2 * Height;
                if (!near) { if (l != stand && l.B != null) l.Free(); continue; }
                Want(l, r.Size);
                if (r.Bottom > 0 && r.Top < Height) seen.Add((l, r));
            }
            return seen;
        }

        void Want(Leaf l, Size box)
        {
            if (l == stand || l.Asked && (zoomer.Moving || box.Width <= l.For * 1.1 || l.For >= l.Size.Width)) return;
            l.Asked = true; l.For = box.Width; string from = l.File;
            var ui = UiTasks.Here;
            bool first = pages.Count > 0 && l == pages[0], blank = false;
            Task.Run(() => { var b = LookIo.Picture(from, box, out _); blank = first && Blank(b); return b; }).ContinueWith(t =>
            {
                if (t.IsFaulted) { Log.Hidden(t.Exception.GetBaseException()); return; }
                if (IsDisposed || !l.Asked || l.For != box.Width) { t.Result.Dispose(); return; }
                l.B?.Dispose(); l.B = t.Result;
                // a first page with nothing to see on it (white words on no background, say) is said, never shown as a silent white sheet
                if (blank) empty = "This page comes out empty here. Open shows it in its own app.";
                Invalidate();
            }, ui);
        }
        string empty;
        public string EmptyForTest => empty;

        static bool Blank(Bitmap b)
        {
            int one = b.GetPixel(b.Width / 2, b.Height / 2).ToArgb(), stepX = Math.Max(1, b.Width / 160), stepY = Math.Max(1, b.Height / 400);
            for (int y = 0; y < b.Height; y += stepY)
                for (int x = 0; x < b.Width; x += stepX)
                {
                    var c = b.GetPixel(x, y); var m = Color.FromArgb(one);
                    if (Math.Abs(c.R - m.R) + Math.Abs(c.G - m.G) + Math.Abs(c.B - m.B) > 12) return false;
                }
            return true;
        }

        public void Wheel(int delta, Point at, bool ctrl)
        {
            if (ctrl) { if (pages.Count > 0) zoomer.Wheel(delta, at); return; }
            sc.Wheel(delta, S(110)); Rest();
        }

        // ---- closer
        readonly Zoomer zoomer; float zoom = 1, pan;
        public event Action Changed;
        public float ZoomForTest => zoomer.Now;
        public Rectangle PageForTest(int i) { var r = Laid()[i].at; r.Offset(0, -sc.Value); return r; }
        public int DotsForTest(int i) => pages[i].Size.Width;
        public string ZoomText => zoomer.Now == 1 ? "" : (int)Math.Round(zoomer.Now * 100) + "%";
        public void Zoom(int steps) { if (pages.Count == 0) return; var mid = new Point(Width / 2, Height / 2); if (steps == 0) zoomer.To(1, mid); else zoomer.Wheel(120 * steps, mid); }
        (int page, float x, float y)? held; Point heldAt;
        void ZoomTo(float z, Point at)
        {
            if (IsDisposed || pages.Count == 0) return;
            // the spot under the mouse, found once for the whole glide, stays under it
            if (held == null || heldAt != at) { held = Spot(at, Now()); heldAt = at; }
            var (page, fx, fy) = held.Value; zoom = z;
            var laid = Laid(); if (page >= laid.Count) { held = null; return; }
            var r = laid[page].at;
            pan += at.X - (r.X + fx * r.Width); Sideways();
            sc.JumpTo((int)Math.Round(r.Y + fy * r.Height - at.Y));
            if (!zoomer.Moving) held = null;
            Invalidate(); Rest(); Changed?.Invoke();
        }
        List<Rectangle> Now() => Laid().Select(l => { var r = l.at; r.Offset(0, -sc.Value); return r; }).ToList();
        void Sideways() { float most = Math.Max(0, (Leafs * zoom - Width) / 2 + S(20)); if (Leafs * zoom <= Width) most = 0; pan = Math.Max(-most, Math.Min(most, pan)); }
        static (int page, float x, float y) Spot(Point at, List<Rectangle> on)
        {
            int best = 0; float least = float.MaxValue;
            for (int i = 0; i < on.Count; i++) { float d = Math.Max(0, Math.Max(on[i].Y - at.Y, at.Y - on[i].Bottom)); if (d < least) { least = d; best = i; } }
            var r = on[best];
            return (best, (at.X - r.X) / (float)Math.Max(1, r.Width), (at.Y - r.Y) / (float)Math.Max(1, r.Height));
        }

        // ---- once it rests: pages looked at closely are drawn again finer, and the words on the pages in view are read
        readonly System.Windows.Forms.Timer rest = new System.Windows.Forms.Timer { Interval = 500 };
        public Func<string, CancellationToken, OcrPage> Reader;
        bool working;
        void Rest() { rest.Stop(); rest.Start(); }
        void Rested()
        {
            if (IsDisposed || working || stop.IsCancellationRequested) return;
            if (zoomer.Moving || pages.Count == 0) { rest.Start(); return; }
            var ui = UiTasks.Here;
            var at = Now();
            for (int i = 0; i < pages.Count; i++)
            {
                if (at[i].Bottom <= 0 || at[i].Top >= Height) continue;
                var l = pages[i]; int n = i;
                int want = Math.Min(4000, at[i].Width);
                if (want > l.Size.Width * 1.15 && want > l.Finer * 1.1)
                {
                    l.Finer = want; working = true;
                    Task.Run(() => Finer(n, want)).ContinueWith(t =>
                    {
                        working = false;
                        if (IsDisposed) { Clean(); return; }
                        if (!t.IsFaulted && t.Result != null) { l.File = t.Result; l.Size = PngSize(t.Result); l.For = 1; Invalidate(); }
                        rest.Start();
                    }, ui);
                    return;
                }
                if (Reader != null && !l.Read)
                {
                    l.Read = true; working = true; string file = l.File;
                    Task.Run(() => Reader(file, stop)).ContinueWith(t =>
                    {
                        working = false;
                        if (IsDisposed) { Clean(); return; }
                        if (t.IsFaulted) Log.Write("quick look words: " + t.Exception.GetBaseException().Message);
                        else if (!t.IsCanceled) { Words.Put(n, t.Result); Changed?.Invoke(); }
                        rest.Start();
                    }, ui);
                    return;
                }
            }
        }
        string Finer(int page, int width)
        {
            string to = Path.Combine(dir, "z" + page + "-" + width);
            try
            {
                Directory.CreateDirectory(to);
                var r = Proc.Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + EnginePacks.Q(Path.Combine(dir, "pages.ps1")) + " -src " + EnginePacks.Q(Path.GetFullPath(path)) + " -dir " + EnginePacks.Q(to) + " -first " + page + " -max " + (page + 1) + " -width " + width, stop, null, 60000);
                string made = Path.Combine(to, "p" + page + ".png");
                if (File.Exists(made)) return made;
                Log.Write("quick look pdf, closer: " + r.Err);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Write("quick look pdf, closer: " + ex.Message); }
            return null;
        }

        // ---- the words on them
        public readonly LookWords Words = new LookWords();
        readonly EdgeScroll edge; bool picking, moving; Point last;
        bool At(Point p, out int page, out PointF on, out SizeF size)
        {
            page = 0; on = PointF.Empty; size = SizeF.Empty;
            if (pages.Count == 0) return false;
            var at = Now(); var (i, x, y) = Spot(p, at);
            page = i; on = new PointF(x, y); size = at[i].Size; return true;
        }
        bool OverWord(Point p) => At(p, out int n, out var on, out var z) && Words.Over(n, on, z);
        void Pick(Point p) { if (At(p, out int n, out var on, out var z)) { Words.Extend(n, on, z); Invalidate(); Changed?.Invoke(); } }
        public string Picked => Words.Picking ? Words.Text : null;
        public bool PickAll() { if (!Words.All()) return false; Invalidate(); Changed?.Invoke(); return true; }
        public void PickNone() { if (Words.None()) { Invalidate(); Changed?.Invoke(); } }
        public void Key(Keys k)
        {
            if (k == Keys.Down) sc.Wheel(-120, S(90));
            else if (k == Keys.Up) sc.Wheel(120, S(90));
            else if (k == Keys.PageDown) sc.Wheel(-120, Height * .9f);
            else if (k == Keys.PageUp) sc.Wheel(120, Height * .9f);
            else if (k == Keys.Home) sc.JumpTo(0);
            else if (k == Keys.End) sc.JumpTo(int.MaxValue / 4);
        }

        Rectangle NoteBox(bool any) => any ? new Rectangle(0, Tall - sc.Value - S(36), Width, S(28)) : new Rectangle(0, 0, Width, Height);

        void IGlassy.Compose(GlassPen p)
        {
            var near = Near();
            using (p.Fade(new RectangleF(0, 0, Width, Height), sc.Value, Tall - Height - sc.Value))
            foreach (var (l, r) in near)
            {
                p.Fill(r, S(6), l.B != null && l != stand ? Color.White : Kit.Alpha(Color.White, .1));
                if (l.B != null) { p.Whole(l.Tex.Take(p, l.B), r, S(6)); if (l != stand && FirstMs < 0) FirstMs = since.Elapsed.TotalMilliseconds; }
                else p.Loading(r, S(6), .05f);
                foreach (var lit in Words.Lit(pages.IndexOf(l), r)) p.Fill(lit, S(3), LookWords.Light);
                if (empty != null && pages.Count > 0 && l == pages[0]) p.Text(empty, fNote, new RectangleF(r.X, Math.Max(r.Y, 0) + S(40), r.Width, S(28)), Color.FromArgb(110, 110, 116), Ux.C);
            }
            if (note != null && (near.Count == 0 || finished)) p.Text(note, fNote, NoteBox(near.Count > 0), Theme.Sub, Ux.C);
            p.Record(g => sc.DrawBar(g));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var near = Near();
            using (ListEnds.Fade(g, this, ClientRectangle, sc.Value, Tall - Height - sc.Value, s))
            using (var light = new SolidBrush(LookWords.Light))
            foreach (var (l, r) in near)
            {
                if (l.B != null) g.DrawImage(l.B, r); else Theme.Fill(g, r, Theme.CardHover, S(4));
                foreach (var lit in Words.Lit(pages.IndexOf(l), r)) g.FillRectangle(light, lit);
            }
            if (empty != null && near.Count > 0 && pages.Count > 0 && near[0].leaf == pages[0]) Ux.Text(g, empty, fNote, new Rectangle(near[0].at.X, Math.Max(near[0].at.Y, 0) + S(40), near[0].at.Width, S(28)), Color.FromArgb(110, 110, 116), Ux.C);
            if (note != null && (near.Count == 0 || finished)) Ux.Text(g, note, fNote, NoteBox(near.Count > 0), Theme.Sub, Ux.C);
            sc.DrawBar(g);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (zoomer == null) return; Sideways(); sc.Fit(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (sc.MouseDown(e) || e.Button != MouseButtons.Left || !At(e.Location, out int n, out var on, out var z)) return;
            if (e.Clicks == 2)
            {
                if (Words.PickWord(n, on, z)) { Invalidate(); Changed?.Invoke(); } else zoomer.To(zoomer.Now > 1 ? 1 : 2, e.Location);
                return;
            }
            PickNone();
            if (Words.Begin(n, on, z)) picking = true; else { moving = true; last = e.Location; }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool bar = sc.MouseMove(e);
            if (picking) { Pick(e.Location); edge.Follow(e.Y); return; }
            if (moving) { if (!zoomer.Moving) { pan += e.X - last.X; Sideways(); sc.JumpTo(sc.Value - (e.Y - last.Y)); Invalidate(); } last = e.Location; return; }
            var want = bar ? Cursors.Default : OverWord(e.Location) ? Cursors.IBeam : zoomer.Now > 1 ? Cursors.SizeAll : Cursors.Default;
            if (Cursor != want) Cursor = want;
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); sc.MouseUp(e); LetGo(); Rest(); }
        void LetGo() { picking = moving = false; edge.Stop(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); if (!Capture) LetGo(); }

        void Clean() { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception hid) { Log.Hidden(hid); } }   // our own temp pages

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                poll.Dispose(); rest.Dispose(); edge.Dispose(); zoomer.Dispose(); sc.Dispose(); fNote.Dispose(); stand.Free();
                foreach (var p in pages) p.Free();
                pages.Clear();
            }
            base.Dispose(disposing);
            if (disposing) Clean();
        }
    }

    // a font file: its name and a few sample lines in it. Read into memory, so the file itself stays free.
    sealed class LookFont : Control, IPictured, ILook, ILookMore
    {
        const long Most = 60L << 20;
        PrivateFontCollection fonts; IntPtr held;
        readonly float s;
        readonly string path;
        readonly CancellationToken stop;
        public event Action<string> Failed;
        public LookFont(float scale, string path, CancellationToken stop)
        {
            s = scale; this.path = path; this.stop = stop;
            Enabled = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        public void Begin()
        {
            var ui = UiTasks.Here;
            Task.Run(() => new FileInfo(path).Length > Most ? null : File.ReadAllBytes(path)).ContinueWith(t =>
            {
                if (IsDisposed || stop.IsCancellationRequested) return;
                try
                {
                    var b = t.Result ?? throw new IOException("too big");
                    held = Marshal.AllocCoTaskMem(b.Length);
                    Marshal.Copy(b, 0, held, b.Length);
                    fonts = new PrivateFontCollection();
                    fonts.AddMemoryFont(held, b.Length);
                    if (fonts.Families.Length == 0) throw new IOException("no family in it");
                    Invalidate();
                }
                catch (Exception ex) { Log.Write("quick look font: " + ex.Message); Failed?.Invoke("Windows can't draw this font."); }
            }, ui);
        }
        float zoom = 1;
        public event Action Changed;
        public string ZoomText => Math.Abs(zoom - 1) < .01f ? "" : (int)Math.Round(zoom * 100) + "%";
        public string Picked => null;
        public bool PickAll() => false;
        public void PickNone() { }
        void Letter(float to) { to = Math.Max(1, Math.Min(6, to)); if (to == zoom || fonts == null) return; zoom = to; Invalidate(); Changed?.Invoke(); }
        public void Zoom(int steps) => Letter(steps == 0 ? 1 : zoom * (float)Math.Pow(1.15, steps));
        public void Wheel(int delta, Point at, bool ctrl) => Letter(zoom * (float)Math.Pow(1.15, delta / 120.0));
        public void Key(Keys k) { }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (!GlassPen.Baking) g.Clear(BackColor);
            var family = fonts?.Families.FirstOrDefault();
            if (family == null) return;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float x = 20 * s, y = 20 * s;
            using (var brush = new SolidBrush(Theme.Text))
                try
                {
                    var style = new[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic }.First(family.IsStyleAvailable);
                    foreach (var (text, size) in new[] { (family.Name, 30f), ("AaBbCcDdEeFfGgHhIiJjKkLlMm", 24f), ("NnOoPpQqRrSsTtUuVvWwXxYyZz", 24f), ("0123456789  . , ; : ! ? & @ # %", 20f), ("The quick brown fox jumps over the lazy dog", 18f), ("أبجد هوز حطي كلمن", 20f) })
                        using (var f = new Font(family, size * s * zoom, style, GraphicsUnit.Pixel))
                        {
                            g.DrawString(text, f, brush, x, y);
                            y += f.GetHeight(g) + 10 * s;
                        }
                }
                catch (Exception ex) { Log.Write("quick look font: " + Path.GetFileName(path) + ": " + ex.Message); }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { fonts?.Dispose(); fonts = null; if (held != IntPtr.Zero) { Marshal.FreeCoTaskMem(held); held = IntPtr.Zero; } }
            base.Dispose(disposing);
        }
    }

    // anything else, or a file that wouldn't open: Windows' own preview if it has one, else its ending, with a line saying why
    sealed class LookCard : Control, IPictured, ILook
    {
        readonly float s;
        readonly string path, why;
        readonly CancellationToken stop;
        Bitmap thumb;
        public event Action IsText;    // it turned out to be plain words
        public event Action<string> Failed { add { } remove { } }
        public string WhyForTest => why;
        public LookCard(float scale, string path, string why, CancellationToken stop)
        {
            s = scale; this.path = path; this.why = why; this.stop = stop;
            Enabled = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        public void Begin()
        {
            if (why != null) return;
            var ui = UiTasks.Here;
            Task.Run(() =>
            {
                if (LooksLikeText(path)) return (true, (Bitmap)null);
                return (false, RowThumbs.KindOf(path) != null ? RowThumbs.LoadAny(path, 700) : VideoProbe.Thumb(path, 700));
            }).ContinueWith(t =>
            {
                if (t.IsFaulted) { Log.Hidden(t.Exception.GetBaseException()); return; }
                if (IsDisposed || stop.IsCancellationRequested) { t.Result.Item2?.Dispose(); return; }
                if (t.Result.Item1) IsText?.Invoke();
                else { thumb = t.Result.Item2; Invalidate(); }
            }, ui);
        }
        public void Wheel(int delta, Point at, bool ctrl) { }
        public void Key(Keys k) { }

        static bool LooksLikeText(string path)
        {
            try
            {
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var buf = new byte[4096];
                    int n = f.Read(buf, 0, buf.Length);
                    return n > 0 && Array.IndexOf(buf, (byte)0, 0, n) < 0;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (!GlassPen.Baking) g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var area = new Rectangle(0, 0, Width, Math.Max(1, Height - (int)(60 * s)));
            if (thumb != null)
            {
                float k = Math.Min(1f, Math.Min((area.Width - 40 * s) / thumb.Width, (area.Height - 40 * s) / thumb.Height));
                float w = thumb.Width * k, h = thumb.Height * k;
                g.DrawImage(thumb, (area.Width - w) / 2, (area.Height - h) / 2, w, h);
            }
            else
                using (var big = Theme.UiSemi(28f))
                    Ux.Text(g, Formats.Ext(path).Length > 0 ? Formats.Ext(path).ToUpperInvariant() : "FILE", big, area, GalleryView.TypeColour(path), Ux.C);
            using (var f = Theme.Body(10.5f))
                Ux.Text(g, why ?? "No preview for this kind of file. Open shows it in its app.", f, new Rectangle((int)(12 * s), Height - (int)(52 * s), Width - (int)(24 * s), (int)(28 * s)), Theme.Sub, Ux.C);
        }
        protected override void Dispose(bool disposing) { if (disposing) { thumb?.Dispose(); thumb = null; } base.Dispose(disposing); }
    }
}
