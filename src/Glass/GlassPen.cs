using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // a control that draws itself on the glass (lenses, knobs, panes). Every other control is drawn by its own OnPaint, whose
    // drawing helpers (Kit, Theme, Icons, Ux.Text) hand their shapes to the pen instead of the processor.
    interface IGlassy { void Compose(GlassPen p); }
    // drawn as one picture, made again only when it changes (colour pads, charts)
    interface IPictured { }
    // a control painted as one picture (IPictured) can't ask for the light while it paints: it says where it wants it
    interface ILit { RectangleF LitPart(out float rad); }
    // it lies over the whole window: what it holds is drawn on the layer its own drawing left off on
    interface IGlassOver { }
    // it fills the window: what lies under it isn't drawn at all, so nothing of the page shows through
    interface ICovers { bool Covers { get; } }
    // parts of it grow under the mouse, past its own edge: how far they may on each side
    interface ILifts { Padding Room { get; } }
    // it scrolls the controls it holds by itself: how far it has gone, and how much more there is below
    interface IScrolls { void Hidden(out float above, out float below); }

    // a value on a spring: how fast (rad/s) and how well damped (1 = no overshoot)
    sealed class Sway
    {
        public float X, V, To;
        public long Seen;
        public bool Step(float dt, float to, float freq, float damp)
        {
            To = to;
            if (GlassUi.Still) { X = to; V = 0; return false; }
            if (GlassUi.Calm && damp < 1) damp = 1;
            for (float left = dt; left > 0; left -= .004f)
            {
                float h = Math.Min(left, .004f);
                V += (freq * freq * (To - X) - 2 * damp * freq * V) * h;
                X += V * h;
            }
            float close = Math.Max(.0008f, Math.Abs(To) * .0004f);
            if (Math.Abs(To - X) < close && Math.Abs(V) < close * 12) { X = To; V = 0; return false; }
            return true;
        }
    }

    // words, icons and small pictures, drawn once by the processor and then only copied by the graphics card
    sealed class GlassAtlas
    {
        public struct Spot { public GlassTex Tex; public Rectangle R; public bool Ok => Tex != null; }
        sealed class Page { public GlassTex T; public int X, Y, Row; }
        const int Side = 2048, Most = 4;
        readonly GlassGpu gpu;
        readonly List<Page> pages = new List<Page>();
        readonly Dictionary<object, Spot> spots = new Dictionary<object, Spot>();
        ConditionalWeakTable<Image, object> pictures = new ConditionalWeakTable<Image, object>();
        public int Epoch;
        bool full;
        public GlassAtlas(GlassGpu g) { gpu = g; }
        public bool Find(object key, out Spot s) => spots.TryGetValue(key, out s);
        public bool Find(Image i, out Spot s) { s = default; if (!pictures.TryGetValue(i, out var o)) return false; s = (Spot)o; return true; }
        public Spot Add(object key, Bitmap b) { var s = Put(b); if (s.Ok) spots[key] = s; return s; }
        public Spot Add(Image i, Bitmap b) { var s = Put(b); if (s.Ok) { pictures.Remove(i); pictures.Add(i, s); } return s; }

        Spot Put(Bitmap b)
        {
            int w = b.Width + 2, h = b.Height + 2;
            if (w > Side || h > Side) return default;
            Page p = null;
            foreach (var q in pages)
            {
                if (q.X + w <= Side && q.Y + h <= Side) { p = q; break; }
                if (q.Y + q.Row + h <= Side) { q.X = 0; q.Y += q.Row; q.Row = 0; p = q; break; }
            }
            if (p == null)
            {
                if (pages.Count >= Most) { full = true; return default; }
                pages.Add(p = new Page { T = gpu.Make(Side, Side, false) });
            }
            var r = new Rectangle(p.X + 1, p.Y + 1, b.Width, b.Height);
            gpu.Upload(p.T, r.Location, b);
            p.X += w; p.Row = Math.Max(p.Row, h);
            return new Spot { Tex = p.T, R = r };
        }

        // between frames: a full atlas starts again
        public void Tidy()
        {
            if (!full) return;
            full = false; Epoch++;
            spots.Clear(); pictures = new ConditionalWeakTable<Image, object>();
            foreach (var p in pages) p.T.Dispose();
            pages.Clear();
        }
        public void Dispose() { foreach (var p in pages) p.T.Dispose(); pages.Clear(); spots.Clear(); }
    }

    // One frame's drawing, as lists of numbers for the graphics card. Coordinates are a control's own pixels.
    sealed class GlassPen
    {
        public sealed class Batch { public GlassTex Tex; public int From, Count; }
        public sealed class Layer
        {
            public readonly List<float> Panes = new List<float>(), Sprites = new List<float>(), Drops = new List<float>();
            public readonly List<Batch> Batches = new List<Batch>();
            public void Clear() { Panes.Clear(); Sprites.Clear(); Drops.Clear(); Batches.Clear(); }
            public bool Any => Panes.Count + Sprites.Count + Drops.Count > 0;
        }
        public const int Page = 0, Chrome = 1, Top = 2, Video = 3;   // Video: drawn after the hole a video shows through
        public readonly Layer[] Layers = { new Layer(), new Layer(), new Layer(), new Layer() };
        public readonly GlassHost Host;
        public GlassAtlas Atlas => GlassUi.Atlas;
        public float Dt, S = 1;         // seconds since the last frame; pixels per unit
        public int At;                  // the layer being drawn on
        // where the drawing goes: x = Ox + x * K, faded by A, cut to Clip
        public float Ox, Oy, K = 1, A = 1;
        public RectangleF Clip;
        public RectangleF View;         // the visible part of the scrolling page (or window) the control lives in
        public Control Who;             // the control being drawn
        public float Slid;              // how far the list being drawn has scrolled inside itself (pixels)
        public bool Moving, Slow;       // something still moves (each refresh), or only a loading light does (30 a second)

        public GlassPen(GlassHost h) { Host = h; }

        // ------------------------------------------------------------ recording: an OnPaint given this Graphics draws here
        static Bitmap dot;
        public static Graphics Slate;
        static GlassPen rec;
        static bool baking;
        public static bool Baking => baking;
        public static bool Busy => rec != null || baking;
        public static GlassPen Of(Graphics g) => rec != null && ReferenceEquals(g, Slate) ? rec : null;
        sealed class Painter : Control { public void Do(Control c, PaintEventArgs e) => InvokePaint(c, e); }
        static readonly Painter painter = new Painter();

        public void Record(Control c)
        {
            if (Slate == null) { dot = new Bitmap(1, 1, PixelFormat.Format32bppPArgb); Slate = Graphics.FromImage(dot); }
            Record(g => painter.Do(c, new PaintEventArgs(g, new Rectangle(0, 0, c.Width, c.Height))));
        }
        public void Record(Action<Graphics> paint)
        {
            if (Slate == null) { dot = new Bitmap(1, 1, PixelFormat.Format32bppPArgb); Slate = Graphics.FromImage(dot); }
            var was = rec;
            var st = Slate.Save();
            Slate.ResetTransform(); Slate.ResetClip();
            rec = this;
            try { paint(Slate); } finally { rec = was; Slate.Restore(st); }
        }

        struct Where { public float X, Y, K, A, L; public RectangleF C; public Ends E; }
        Where Now => new Where { X = Ox, Y = Oy, K = K, A = A, C = Clip, E = Soft, L = Slid };
        void Back(Where w) { Ox = w.X; Oy = w.Y; K = w.K; A = w.A; Clip = w.C; Soft = w.E; Slid = w.L; }

        // runs a drawing with the Graphics' own shift, scale and cut applied
        public void Via(Graphics g, Action<GlassPen> draw)
        {
            var was = Now;
            using (var m = g.Transform)
            {
                var e = m.Elements;
                var c = g.ClipBounds;
                Ox += e[4] * K; Oy += e[5] * K; K *= e[0];
                if (c.Width < 1e6f) Clip = RectangleF.Intersect(Clip, ToPx(c));
            }
            try { if (Clip.Width > 0 && Clip.Height > 0) draw(this); } finally { Back(was); }
        }

        // a part drawn smaller or bigger about its middle, shifted or faded
        public IDisposable Part(RectangleF about, float scale, float dx = 0, float dy = 0, float fade = 1)
        {
            var was = Now;
            float cx = about.X + about.Width / 2, cy = about.Y + about.Height / 2;
            Ox += (cx * (1 - scale) + dx) * K; Oy += (cy * (1 - scale) + dy) * K; K *= scale; A *= fade;
            return new Undo { P = this, W = was };
        }
        public IDisposable Cut(RectangleF r) { var was = Now; Clip = RectangleF.Intersect(Clip, ToPx(r)); return new Undo { P = this, W = was }; }
        sealed class Undo : IDisposable { public GlassPen P; public Where W; public void Dispose() => P.Back(W); }

        // ------------------------------------------------------------ soft ends: a list fades out where more of it is hidden
        // The content itself gets fainter (never a colour painted over it), so it is right on a page, a card and a picture alike.
        // Up to 28 units, growing with the first 28 scrolled; an end with nothing behind it stays sharp.
        public struct Ends
        {
            public float Top, TopL, Foot, FootL;
            // the row he is on stays clear right up to the edge (0 = like the rest, 1 = only the last few pixels go soft)
            public Ends Near(float k) { var e = this; k = 1 - .8f * Math.Max(0, Math.Min(1, k)); e.TopL *= k; e.FootL *= k; return e; }
        }
        public Ends Soft;
        public const float FadeUnits = 28;
        Ends With(RectangleF px, float above, float below)
        {
            var e = Soft; float most = Math.Min(FadeUnits * S, px.Height / 3), t = Math.Min(most, above), b = Math.Min(most, below);
            // a list on a page that scrolls too: at each end the one that reaches further in counts
            if (t > .5f && (e.TopL <= 0 || px.Top + t > e.Top + e.TopL)) { e.Top = px.Top; e.TopL = t; }
            if (b > .5f && (e.FootL <= 0 || px.Bottom - b < e.Foot - e.FootL)) { e.Foot = px.Bottom; e.FootL = b; }
            return e;
        }
        // for a list that draws its own rows: view = where they show, in the control's own pixels
        public IDisposable Fade(RectangleF view, float above, float below)
        {
            var was = Now;
            Soft = With(ToPx(view), above * K, below * K); Slid = above * K;
            return new Undo { P = this, W = was };
        }
        internal void FadeKids(Control c, Rectangle cut)
        {
            float above, below;
            if (c is IScrolls own) own.Hidden(out above, out below);
            else if (c is ScrollableControl sc && sc.AutoScroll && !(c is Form)) { above = -sc.AutoScrollPosition.Y; below = sc.DisplayRectangle.Height - sc.ClientSize.Height - above; }
            else return;
            Soft = With(cut, above, below);
        }

        public RectangleF ToPx(RectangleF r) => new RectangleF(Ox + r.X * K, Oy + r.Y * K, r.Width * K, r.Height * K);

        // ------------------------------------------------------------ springs, by control and number
        // the value where it is this frame on its way to `to`
        public float Glide(int id, float to, float freq, float damp, float? from = null) => Glide(Who, id, to, freq, damp, from);
        public float Glide(object owner, int id, float to, float freq, float damp, float? from = null)
        {
            var w = Host.Sway(owner, id);
            if (w.Seen == Host.FrameNo) return w.X;
            if (w.Seen == 0 || w.Seen < Host.FrameNo - 1) { w.X = from ?? to; w.V = 0; }   // just came into view
            w.Seen = Host.FrameNo;
            if (w.Step(Dt, to, freq, damp)) Moving = true;
            return w.X;
        }
        // the same for one row of a list, by the row's own key
        public float Glide(string key, int id, float to, float freq, float damp)
        {
            return Glide(Host.Row(Who, key), id, to, freq, damp, null);
        }
        public Sway SwayOf(int id) => Host.Sway(Who, id);
        public bool Over => Host.Under == Who && Who != null && Who.Enabled;
        public bool Held => Host.Down == Who && Who != null && Who.Enabled;

        // ------------------------------------------------------------ pieces
        void Sprite(GlassTex t, RectangleF px, float u0, float u1, float u2, float u3, Color c, float rad, int kind, float soft = 1)
        {
            float a = c.A / 255f * A;
            if (kind == 1) a = A;
            if (a <= .002f || px.Width <= 0 || px.Height <= 0 || !px.IntersectsWith(RectangleF.Inflate(Clip, 24, 24))) return;
            var l = Layers[At];
            var list = l.Sprites;
            var b = l.Batches.Count > 0 ? l.Batches[l.Batches.Count - 1] : null;
            const int most = (GlassGpu.Vecs - GlassGpu.Head) / GlassGpu.SpriteStep;
            if (b == null || b.Count >= most || t != null && b.Tex != null && b.Tex != t) l.Batches.Add(b = new Batch { From = list.Count });
            if (t != null) b.Tex = t;
            b.Count++;
            float k = a / 255f;
            list.Add(px.X); list.Add(px.Y); list.Add(px.Width); list.Add(px.Height);
            list.Add(u0); list.Add(u1); list.Add(u2); list.Add(u3);
            list.Add(c.R * k); list.Add(c.G * k); list.Add(c.B * k); list.Add(a);
            list.Add(Clip.Left); list.Add(Clip.Top); list.Add(Clip.Right); list.Add(Clip.Bottom);
            list.Add(rad); list.Add(kind); list.Add(kind == 1 ? a : 1); list.Add(soft);
            list.Add(Soft.Top); list.Add(Soft.TopL); list.Add(Soft.Foot); list.Add(Soft.FootL);
        }

        public void Fill(RectangleF r, float rad, Color c) { if (c.A > 0) Sprite(null, ToPx(r), 0, 0, 0, 0, c, rad * K, 0); }
        public void Ring(RectangleF r, float rad, Color c, float w = 1) { if (c.A > 0) Sprite(null, ToPx(r), 0, 0, 0, 0, c, rad * K, 3, Math.Max(1, w * K)); }
        // part of a circle, clockwise from the top; only its end moves as sweep (0..1) changes
        public void Arc(RectangleF r, float sweep, Color c, float w) { if (c.A > 0 && sweep > 0) Sprite(null, ToPx(r), Math.Min(1, sweep), 0, 0, 0, c, 0, 6, w * K); }
        public void Line(PointF a, PointF b, Color c, float w)
        {
            // straight lines are thin shapes; a slanted one is a drawn picture
            if (Math.Abs(a.X - b.X) < .01f || Math.Abs(a.Y - b.Y) < .01f)
                Fill(new RectangleF(Math.Min(a.X, b.X) - w / 2, Math.Min(a.Y, b.Y) - w / 2, Math.Abs(a.X - b.X) + w, Math.Abs(a.Y - b.Y) + w), w / 2, c);
            else Lines(new[] { a, b }, c, w);
        }
        public void Lines(PointF[] pts, Color c, float w)
        {
            float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
            foreach (var p in pts) { l = Math.Min(l, p.X); t = Math.Min(t, p.Y); r = Math.Max(r, p.X); b = Math.Max(b, p.Y); }
            l -= w; t -= w; r += w; b += w;
            var key = "l" + w; foreach (var p in pts) key += "," + (p.X - l).ToString("0.#") + ";" + (p.Y - t).ToString("0.#");
            Mask(key, new RectangleF(l, t, r - l, b - t), c, g =>
            {
                g.TranslateTransform(-l, -t);
                using (var pen = new Pen(Color.White, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawLines(pen, pts);
            });
        }
        // a soft shadow under a shape
        public void Shadow(RectangleF r, float rad, float drop, float soft, float strength)
        {
            var px = ToPx(r); px.Offset(0, drop * K);
            var big = RectangleF.Inflate(px, soft * 4 * K, soft * 4 * K);
            Sprite(null, big, px.X + px.Width / 2, px.Y + px.Height / 2, px.Width / 2, px.Height / 2, Color.FromArgb((int)(255 * strength), 0, 0, 0), rad * K, 4, soft * K);
        }
        // the slanted light that crosses a shape while it loads
        public void Loading(RectangleF r, float rad, float strength = .09f)
        {
            Fill(r, rad, Kit.Alpha(Theme.Text, strength));
            if (GlassUi.Still) return;
            Slow = true;
            var px = ToPx(r);
            float band = Math.Min(240 * S, Math.Max(60 * S, px.Width * .8f)), run = px.Width + px.Height * .35f + 2 * band;
            float t = (float)((Host.Clock + px.X * .0007 + px.Y * .0011) / 2.1 % 1);
            Sprite(null, px, -band + run * t, band / 2, 0, 0, Kit.Alpha(Theme.Text, .11), rad * K, 5);
        }

        // ------------------------------------------------------------ glass
        // a pane that bends what is under it; on its own layer (Chrome, Top), so the page below is already drawn
        public void Pane(RectangleF r, float rad, float show = 1, float calm = 0)   // calm: how much of its bright edge it gives up
        {
            if (show * A <= .01f) return;
            var p = ToPx(r); var l = Layers[At].Panes;
            if (l.Count / 8 >= 24) { Fill(r, rad, Color.FromArgb(26, 255, 255, 255)); return; }
            l.Add((p.X + p.Width / 2) / S); l.Add((p.Y + p.Height / 2) / S); l.Add(p.Width / 2 / S); l.Add(p.Height / 2 / S);
            l.Add(Math.Min(rad * K / S, Math.Min(p.Width, p.Height) / 2 / S)); l.Add(Math.Min(1, show * A)); l.Add(calm); l.Add(0);
        }
        // a drop: fill 0 = clear glass, 1 = solid in the shade (0 black, 1 white)
        public void Lens(RectangleF r, float rad, float fill, float zoom = 1.03f, float bend = .42f, float shade = 1, float show = 1)
        {
            var p = ToPx(r);
            Drop(p, rad * K, show * A, fill, shade, zoom, bend, 0, Clip);
        }
        internal void Drop(RectangleF p, float rad, float show, float b2, float b3, float zoom, float bend, float light, RectangleF clip, float blue = 0)
        {
            if (show <= .004f || p.Width <= 0 || p.Height <= 0 || clip.Width <= 0) return;
            var l = Layers[At].Drops;
            l.Add((p.X + p.Width / 2) / S); l.Add((p.Y + p.Height / 2) / S); l.Add(p.Width / 2 / S); l.Add(p.Height / 2 / S);
            l.Add(Math.Min(rad, Math.Min(p.Width, p.Height) / 2) / S); l.Add(show); l.Add(b2); l.Add(b3);
            l.Add(zoom); l.Add(bend); l.Add(light); l.Add(blue);   // (the light: red, green, 1, blue)
            l.Add(clip.Left); l.Add(clip.Top); l.Add(clip.Right); l.Add(clip.Bottom);
            l.Add(Soft.Top); l.Add(Soft.TopL); l.Add(Soft.Foot); l.Add(Soft.FootL);
        }
        // somewhere the light goes when the mouse is on it (the last one asked for wins, like the thing on top).
        // It glides only between linked spots: the same control asking with the same link. Anything else springs up in place.
        public void Spot(RectangleF r, float rad, bool on, float strength = 1, object link = null)
        {
            if (!on) return;
            var px = ToPx(r);
            // a spot wholly inside its control is cut by the page, not by the control's own box (that showed as a square edge)
            var clip = Clip;
            if (Who != null)
            {
                var room = Who is ILifts l ? l.Room : Padding.Empty;
                var own = RectangleF.FromLTRB(Ox - room.Left - 1, Oy - room.Top - 1, Ox + Who.Width + room.Right + 1, Oy + Who.Height + room.Bottom + 1);
                if (own.Contains(px)) clip = View;
                else if (px.X >= own.X && px.Right <= own.Right) clip = new RectangleF(View.X, Clip.Y, View.Width, Clip.Height);   // half scrolled away: cut there, whole at the sides
            }
            var at = Who != null ? Host.Form.PointToClient(Who.PointToScreen(Point.Empty)) : Point.Empty;
            Host.Light(px, rad * K, At, strength * A, clip, Who, link, new PointF(at.X, at.Y - Slid));
        }
        // a resting lens magnifies what is under it; on anything wide that shifts the words, so it moves them 1 unit at most
        public static float RestZoom(float widthUnits) => 1 + Math.Min(.03f, 2f / Math.Max(1, widthUnits));

        // ------------------------------------------------------------ pictures and drawn shapes
        public void Mask(string key, RectangleF r, Color c, Action<Graphics> draw)
        {
            int w = Math.Max(1, (int)Math.Ceiling(r.Width * (K > 1.2f ? K : 1))), h = Math.Max(1, (int)Math.Ceiling(r.Height * (K > 1.2f ? K : 1)));
            object id = (key, w, h);
            if (!Atlas.Find(id, out var s))
            {
                using (var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(b)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; if (K > 1.2f) g.ScaleTransform(K, K); draw(g); }
                    s = Atlas.Add(id, b);
                }
                if (!s.Ok) { Host.Again(); return; }
            }
            Place(s, new RectangleF(r.X, r.Y, s.R.Width / (K > 1.2f ? K : 1), s.R.Height / (K > 1.2f ? K : 1)), 0, 2, c);
        }
        void Place(GlassAtlas.Spot s, RectangleF r, float rad, int kind, Color c)
        {
            var px = ToPx(r);
            if (K == 1) { px.X = (float)Math.Round(px.X); px.Y = (float)Math.Round(px.Y); }
            Sprite(s.Tex, px, s.R.X / (float)s.Tex.W, s.R.Y / (float)s.Tex.H, s.R.Width / (float)s.Tex.W, s.R.Height / (float)s.Tex.H, c, rad * K, kind);
        }
        // a picture stretched over r (thumbnails, logos), its corners rounded
        public void Picture(Image i, RectangleF r, float rad = 0, float show = 1) => Picture(i, r, rad, show, RectangleF.Empty);
        public void Picture(Image i, RectangleF r, float rad, float show, RectangleF part)
        {
            if (i == null) return;
            if (!Atlas.Find(i, out var s))
            {
                float k = Math.Min(1, 1000f / Math.Max(i.Width, i.Height));
                using (var b = new Bitmap(Math.Max(1, (int)(i.Width * k)), Math.Max(1, (int)(i.Height * k)), PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.Half; g.DrawImage(i, new Rectangle(0, 0, b.Width, b.Height), new Rectangle(0, 0, i.Width, i.Height), GraphicsUnit.Pixel); }
                    s = Atlas.Add(i, b);
                }
                if (!s.Ok) { Host.Again(); return; }
            }
            var was = A; A *= show;
            if (part.Width > 0)
            {
                float kx = s.R.Width / (float)i.Width, ky = s.R.Height / (float)i.Height;
                s.R = Rectangle.Round(new RectangleF(s.R.X + part.X * kx, s.R.Y + part.Y * ky, part.Width * kx, part.Height * ky));
            }
            Place(s, r, rad, 1, Color.White);
            A = was;
        }

        // white on black drawn elsewhere (a text box's letters), in this colour. key: what it shows, so it is made once
        public void Mask(object key, Func<Bitmap> make, RectangleF r, Color c)
        {
            if (c.A == 0) return;
            if (!Atlas.Find(key, out var s))
            {
                using (var b = make()) { if (b == null) return; using (var mask = Whiten(b)) s = Atlas.Add(key, mask); }
                if (!s.Ok) { Host.Again(); return; }
            }
            Place(s, r, 0, 2, c);
        }

        // ------------------------------------------------------------ words
        static readonly Dictionary<Font, int> fonts = new Dictionary<Font, int>();
        static int FontId(Font f) { if (!fonts.TryGetValue(f, out int id)) fonts[(Font)f.Clone()] = id = fonts.Count + 1; return id; }

        public void Text(string t, Font f, RectangleF r, Color c, TextFormatFlags flags)
        {
            if (string.IsNullOrEmpty(t) || r.Width < 1 || r.Height < 1 || c.A == 0) return;
            f = Ux.For(t, f);
            if (!ToPx(r).IntersectsWith(Clip)) return;
            bool block = (flags & TextFormatFlags.WordBreak) != 0;
            var m = Ink(t, f, block ? (int)r.Width : 0, block ? (int)r.Height : 0, flags, out var s);
            if (!s.Ok) return;
            if (!block && m > r.Width + 1.5f && (flags & (TextFormatFlags.EndEllipsis | TextFormatFlags.WordEllipsis | TextFormatFlags.PathEllipsis)) != 0)
                Ink(t, f, Math.Max(1, (int)r.Width), 0, flags, out s);
            if (!s.Ok) return;
            if (OverForTest != null && !block && m > r.Width + 2 && (flags & (TextFormatFlags.EndEllipsis | TextFormatFlags.WordEllipsis | TextFormatFlags.PathEllipsis)) == 0) OverForTest.Add(t + " " + m.ToString("0") + " in " + r.Width.ToString("0"));
            float w = s.R.Width - 2 * Pad, h = s.R.Height - 2 * Pad, x = r.X, y = r.Y;
            if (block) { Place(s, new RectangleF(x - Pad, y - Pad, s.R.Width, s.R.Height), 0, 2, c); return; }
            if ((flags & TextFormatFlags.HorizontalCenter) != 0) x += (r.Width - w) / 2; else if ((flags & TextFormatFlags.Right) != 0) x += r.Width - w;
            if ((flags & TextFormatFlags.VerticalCenter) != 0) y += (r.Height - h) / 2; else if ((flags & TextFormatFlags.Bottom) != 0) y += r.Height - h;
            Place(s, new RectangleF(x - Pad, y - Pad, s.R.Width, s.R.Height), 0, 2, c);
        }

        // how wide a piece of a line comes out here: these letters aren't stretched to whole pixels the way TextRenderer's are,
        // so a line put together from pieces is measured with this
        public static float Wide(string t, Font f)
        {
            if (string.IsNullOrEmpty(t)) return 0;
            if (!Kit.Movable(t)) return SoftText.Size(t, Ux.For(t, f), Ux.L).Width;
            using (var fmt = (StringFormat)Kit.FormatFor(Ux.L).Clone())
            {
                fmt.Alignment = StringAlignment.Near; fmt.Trimming = StringTrimming.None; fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                return Gauge.MeasureString(t, f, new SizeF(16000, 1000), fmt).Width;
            }
        }

        internal static HashSet<string> OverForTest;   // tests: words wider than the room they were given

        const int Pad = 3;   // letters reach a little past their box
        // the words as a white mask; gives their width
        float Ink(string t, Font f, int w, int h, TextFormatFlags flags, out GlassAtlas.Spot s)
        {
            bool block = h > 0, soft = !Kit.Movable(t), gdi = block || soft || (flags & TextFormatFlags.PreserveGraphicsClipping) != 0;
            object key = (t, FontId(f), w, h, block ? (int)flags : gdi ? 1 : 0);
            if (Atlas.Find(key, out s)) return s.R.Width - 2 * Pad;
            var one = flags & ~(TextFormatFlags.HorizontalCenter | TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.Bottom | TextFormatFlags.PreserveGraphicsClipping);
            Size z;
            if (block) z = new Size(w, h);
            else if (gdi) { z = soft ? SoftText.Size(t, f, one) : GdiSize(t, f, one); if (w > 0) z.Width = Math.Min(z.Width, w); }
            else
                using (var fmt = (StringFormat)Kit.FormatFor(Ux.L).Clone())
                {
                    fmt.Alignment = StringAlignment.Near; fmt.Trimming = StringTrimming.None;
                    var m = Gauge.MeasureString(t, f, new SizeF(16000, 1000), fmt);
                    z = new Size((int)Math.Ceiling(m.Width), (int)Math.Ceiling(m.Height));
                    if (w > 0) z.Width = Math.Min(z.Width, w);
                }
            z.Width = Math.Min(2000, z.Width); z.Height = Math.Min(2000, z.Height);
            if (z.Width < 1 || z.Height < 1) { s = default; return 0; }
            using (var b = new Bitmap(z.Width + 2 * Pad, z.Height + 2 * Pad, PixelFormat.Format32bppRgb))
            {
                if (soft) SoftText.White(b, t, f, new Rectangle(Pad, Pad, z.Width, z.Height), block ? flags : one);
                else using (var g = Graphics.FromImage(b))
                {
                    g.Clear(Color.Black);
                    if (gdi) TextRenderer.DrawText(g, t, f, new Rectangle(Pad, Pad, z.Width, z.Height), Color.White, Color.Black, block ? flags : one);
                    else
                    {
                        g.TextRenderingHint = TextRenderingHint.AntiAlias;
                        g.DrawString(t, f, Brushes.White, new RectangleF(Pad, Pad, w > 0 ? z.Width : z.Width + 40, z.Height + 2), Kit.FormatFor(TextFormatFlags.Left | (w > 0 ? TextFormatFlags.EndEllipsis : 0)));
                    }
                }
                using (var mask = Whiten(b)) s = Atlas.Add(key, mask);
            }
            if (!s.Ok) Host.Again();
            return z.Width;
        }
        // the room a line drawn by Windows needs. Asked without the ellipsis flags: with them a name in letters the font
        // doesn't have (Arabic) is measured already cut, and then drawn cut into that room
        internal static Size GdiSize(string t, Font f, TextFormatFlags flags) =>
            TextRenderer.MeasureText(Gauge, t, f, Size.Empty, flags & ~(TextFormatFlags.EndEllipsis | TextFormatFlags.WordEllipsis | TextFormatFlags.PathEllipsis));
        [ThreadStatic] static Graphics gauge;   // one for each window's thread
        static Graphics Gauge => gauge ?? (gauge = MakeGauge());
        static Graphics MakeGauge() { var g = Graphics.FromImage(new Bitmap(1, 1)); g.TextRenderingHint = TextRenderingHint.AntiAlias; return g; }

        // white on black, turned into white that is as see-through as it was dark
        internal static Bitmap Whiten(Bitmap b)
        {
            var to = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppPArgb);
            var all = new Rectangle(0, 0, b.Width, b.Height);
            var from = b.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            var into = to.LockBits(all, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            var row = new int[b.Width];
            for (int y = 0; y < b.Height; y++)
            {
                Marshal.Copy(from.Scan0 + y * from.Stride, row, 0, row.Length);
                for (int x = 0; x < row.Length; x++) { int v = row[x], m = ((v & 255) + (v >> 8 & 255) + (v >> 16 & 255)) / 3; row[x] = m << 24 | m << 16 | m << 8 | m; }
                Marshal.Copy(row, 0, into.Scan0 + y * into.Stride, row.Length);
            }
            b.UnlockBits(from); to.UnlockBits(into);
            return to;
        }

        // a control that only knows how to paint pixels: painted on black and on white, which tells how see-through each one is
        public static Bitmap Bake(Control c)
        {
            var all = new Rectangle(0, 0, c.Width, c.Height);
            using (var a = new Bitmap(c.Width, c.Height, PixelFormat.Format32bppRgb))
            using (var b = new Bitmap(c.Width, c.Height, PixelFormat.Format32bppRgb))
            {
                baking = true;
                try
                {
                    using (var g = Graphics.FromImage(a)) { g.Clear(Color.Black); painter.Do(c, new PaintEventArgs(g, all)); }
                    using (var g = Graphics.FromImage(b)) { g.Clear(Color.White); painter.Do(c, new PaintEventArgs(g, all)); }
                }
                finally { baking = false; }
                var to = new Bitmap(c.Width, c.Height, PixelFormat.Format32bppPArgb);
                var la = a.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                var lb = b.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                var lt = to.LockBits(all, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                int[] ra = new int[c.Width], rb = new int[c.Width];
                for (int y = 0; y < c.Height; y++)
                {
                    Marshal.Copy(la.Scan0 + y * la.Stride, ra, 0, ra.Length); Marshal.Copy(lb.Scan0 + y * lb.Stride, rb, 0, rb.Length);
                    for (int x = 0; x < ra.Length; x++)
                    {
                        int p = ra[x], q = rb[x];
                        int gap = ((q & 255) - (p & 255) + (q >> 8 & 255) - (p >> 8 & 255) + (q >> 16 & 255) - (p >> 16 & 255)) / 3;
                        ra[x] = Math.Max(0, Math.Min(255, 255 - gap)) << 24 | p & 0xFFFFFF;
                    }
                    Marshal.Copy(ra, 0, lt.Scan0 + y * lt.Stride, ra.Length);
                }
                a.UnlockBits(la); b.UnlockBits(lb); to.UnlockBits(lt);
                return to;
            }
        }
        // the baked picture as one sprite with a texture of its own
        internal void Whole(GlassTex t, RectangleF r, float rad = 0) => Sprite(t, ToPx(r), 0, 0, 1, 1, Color.White, rad * K, 1);

        internal void Begin(float dt, Rectangle all)
        {
            foreach (var l in Layers) l.Clear();
            Dt = dt; Moving = Slow = false; At = 0; Ox = Oy = 0; K = A = 1; Clip = View = all; Who = null;
        }
    }
}
