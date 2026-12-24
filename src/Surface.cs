using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Refill
{
    // The premium look (1.4): every window's page is one deep gradient, lit by the accent in the top right corner and by a
    // partner colour in the bottom left, with a fine grain so the dark tones don't band. Cards, buttons and pills are glass
    // laid over it. The picture is made once per window size and theme and then only copied, so nothing runs while idle.
    static partial class Theme
    {
        // a see-through fill for a surface stand-in (Card, CardHi, Btn and the rest); any other colour is returned as it is
        public static Color Glass(Color c)
        {
            if (c.A != 255) return c;
            int v = c.ToArgb();
            if (v == P.Card.ToArgb()) return P.GCard;
            if (v == P.CardSoft.ToArgb()) return P.GCardSoft;
            if (v == P.CardHi.ToArgb()) return P.GCardHi;
            if (v == P.CardHover.ToArgb()) return P.GCardHover;
            if (v == P.Btn.ToArgb()) return P.GBtn;
            if (v == P.BtnHover.ToArgb()) return P.GBtnHover;
            if (v == P.Chip.ToArgb()) return P.GChip;
            if (v == P.NavHover.ToArgb()) return Palette.Over(P.Nav, Kit.Alpha(Accent, .12));   // the kit's nav hover: accent at 12%
            return c;
        }

        // a surface stand-in: the page itself or one of the keys Glass knows (their fills are the kit's solid colours, so a
        // key can equal its own fill; asking Glass whether it changed the colour is not enough)
        public static bool IsSurface(Color c)
        {
            if (c.A != 255) return false;
            int v = c.ToArgb();
            return v == P.Bg.ToArgb() || v == P.Card.ToArgb() || v == P.CardSoft.ToArgb() || v == P.CardHi.ToArgb() || v == P.CardHover.ToArgb()
                || v == P.Btn.ToArgb() || v == P.BtnHover.ToArgb() || v == P.Chip.ToArgb() || v == P.NavHover.ToArgb();
        }

        // mixes two colours including how see-through they are (for glass that fades between two strengths)
        public static Color MixA(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)Math.Round(a.A + (b.A - a.A) * t), (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t), (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        // the accent's partner for the second glow: the accent turned 50 degrees round the colour wheel, a little softer
        public static Color Partner
        {
            get
            {
                float h = Accent.GetHue(), sat = Accent.GetSaturation(), l = Accent.GetBrightness();
                if (sat < 0.12f) return Color.FromArgb(150, 140, 200);   // silver: a cool lilac
                return FromHsl((h + 310f) % 360f, Math.Min(1f, sat * 0.9f), Math.Max(0.45f, Math.Min(0.62f, l)));
            }
        }

        public static Color FromHsl(float h, float s, float l)
        {
            float c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60f % 2 - 1)), m = l - c / 2;
            float r, g, b;
            if (h < 60) { r = c; g = x; b = 0; } else if (h < 120) { r = x; g = c; b = 0; } else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; } else if (h < 300) { r = x; g = 0; b = c; } else { r = c; g = 0; b = x; }
            return Color.FromArgb(255, (int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
        }

        // ------------------------------------------------------------ the page picture, per size (a few kept, the oldest dropped)
        static readonly List<KeyValuePair<long, Bitmap>> canvases = new List<KeyValuePair<long, Bitmap>>();
        static readonly object canvasLock = new object();
        public static int CanvasBuildsForTest;

        static long CanvasKey(Size z) => ((long)z.Width << 40) ^ ((long)z.Height << 20) ^ ((long)Mode << 60) ^ (uint)Accent.ToArgb();

        // draws the page picture for a window of this size into r, as if the window's (0,0) sat at origin
        static void DrawCanvas(Graphics g, Size window, Rectangle r, Point origin)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            window = new Size(Math.Max(1, window.Width), Math.Max(1, window.Height));
            lock (canvasLock)
            {
                long key = CanvasKey(window);
                Bitmap bmp = null;
                foreach (var kv in canvases) if (kv.Key == key) { bmp = kv.Value; break; }
                if (bmp == null)
                {
                    bmp = BuildCanvas(window);
                    canvases.Add(new KeyValuePair<long, Bitmap>(key, bmp));
                    while (canvases.Count > 6) { canvases[0].Value.Dispose(); canvases.RemoveAt(0); }
                }
                var src = new Rectangle(r.X + origin.X, r.Y + origin.Y, r.Width, r.Height);
                var inside = Rectangle.Intersect(src, new Rectangle(0, 0, bmp.Width, bmp.Height));
                if (inside != src)   // scrolled past the window's own height: the bottom of the gradient carries on
                    using (var b = new SolidBrush(P.CanvasBottom)) g.FillRectangle(b, r);
                if (inside.Width <= 0 || inside.Height <= 0) return;
                // the picture is opaque, so a plain copy is exact; the modes are put back by hand (Save/Restore can miss them)
                var im = g.InterpolationMode; var po = g.PixelOffsetMode;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(bmp, new Rectangle(inside.X - origin.X, inside.Y - origin.Y, inside.Width, inside.Height), inside, GraphicsUnit.Pixel);
                g.InterpolationMode = im; g.PixelOffsetMode = po;
            }
        }

        // DrinkUIKit's page: the theme's solid Bg lit by the accent in the top right corner (Kit CornerLight, strength .25 on
        // OLED and .17 on Dark and Light)
        static Bitmap BuildCanvas(Size z)
        {
            CanvasBuildsForTest++;
            int w = z.Width, h = z.Height;
            CornerLight.Place(w, h, out var cx, out var cy, out var radius);
            var light = new CornerLight();
            light.Build(w, h, cx, cy, radius, P.Bg, Accent, P.LightStrength);
            return light.Image;   // the cache owns the picture from here (CornerLight holds nothing else worth freeing)
        }

        static Bitmap grain;
        static int grainFor = -1;
        // a 96 px tile of faint light and dark specks (the same every time, so a page never shimmers)
        static Bitmap GrainTile()
        {
            if (grain != null && grainFor == P.Grain) return grain;
            grain?.Dispose();
            var rnd = new Random(1407);
            var t = new Bitmap(96, 96, PixelFormat.Format32bppArgb);
            for (int y = 0; y < 96; y++)
                for (int x = 0; x < 96; x++)
                {
                    int v = rnd.Next(-P.Grain, P.Grain + 1);
                    t.SetPixel(x, y, v >= 0 ? Color.FromArgb(v, 255, 255, 255) : Color.FromArgb(-v, 0, 0, 0));
                }
            grainFor = P.Grain;
            return grain = t;
        }

        // ------------------------------------------------------------ painting behind a control
        // where a control's (0,0) falls on its window's page picture, and the window itself. A scrolled panel carries the
        // picture with its content, so scrolling copies pixels that still line up.
        public static Point Origin(Control c, out Control top)
        {
            int x = 0, y = 0;
            Control k = c;
            while (true)
            {
                if (k is ScrollableControl sc && sc.AutoScroll && !(k is Form)) { x -= sc.AutoScrollPosition.X; y -= sc.AutoScrollPosition.Y; }
                if (k is Form || k.Parent == null) break;
                x += k.Left; y += k.Top;
                k = k.Parent;
            }
            top = k;
            return new Point(x, y);
        }

        // paints what lies behind a control: the page's gradient, plus a card's glass when the control sits on a card.
        // false when the control's background is a plain colour (the caller paints that as before).
        public static bool Backdrop(Graphics g, Control c, Rectangle area) => Backdrop(g, c, c.BackColor, area);

        public static bool Backdrop(Graphics g, Control c, Color key, Rectangle area)
        {
            if (GlassPen.Busy) return true;   // the glass has drawn what lies behind already
            if (!IsSurface(key)) return false;
            try
            {
                var o = Origin(c, out var top);
                var size = top is Form f ? f.ClientSize : top.Size;
                DrawCanvas(g, size, area, o);
                // what every container round it draws under its children (Settings' cards, the glows of the controls
                // beside it and its own), shifted so it lines up: the kit's one surface, seen through this control
                bool underCard = false;
                var chain = new List<Control>();
                for (var k = c.Parent; k != null; k = k.Parent) chain.Add(k);
                for (int i = chain.Count - 1; i >= 0; i--)
                {
                    var x = chain[i];
                    var off = OffsetIn(c, x);
                    var state = g.Save();
                    // the glows inside the next container down are its to paint (else they'd be drawn twice, too bright)
                    var next = i > 0 ? chain[i - 1] : c;
                    try { g.TranslateTransform(-off.X, -off.Y); underCard |= PaintUnder(g, x, new Rectangle(area.X + off.X, area.Y + off.Y, area.Width, area.Height), next); }
                    finally { g.Restore(state); }
                }
                bool card = key.ToArgb() == P.Card.ToArgb();
                if (key.ToArgb() != P.Bg.ToArgb() && !(card && underCard))   // a card is solid in the kit
                {
                    // straight edges: smoothed, the fill covered only half of its first row and column (a dark line round the popup's buttons)
                    var smooth = g.SmoothingMode; g.SmoothingMode = SmoothingMode.None;
                    using (var b = new SolidBrush(Glass(key))) g.FillRectangle(b, area);
                    g.SmoothingMode = smooth;
                    if (c is IGlow gl) PaintGlowOf(g, gl);   // a solid fill covered its glow: put it back on top
                }
                PaintUnder(g, c, area);   // and its own: the cards it holds and its children's glows
            }
            catch (Exception ex)
            {
                if (Environment.GetEnvironmentVariable("REFILL_PAINT_DEBUG") == "1") Console.Error.WriteLine("backdrop: " + ex);
                using (var b = new SolidBrush(key)) g.FillRectangle(b, area);
            }
            return true;
        }

        // a window that stays open while the theme changes (a pinned Quick Download window): every colour it took from the old
        // palette (and the old accent) moves to the same role in the new one; owner-drawn parts read Theme as they paint.
        public static void Retheme(Control root, Palette old, Color oldAccent)
        {
            if (root == null || old == null) return;
            var map = new Dictionary<int, Color>();
            void M(Color from, Color to) { if (from.A == 255 && !map.ContainsKey(from.ToArgb())) map[from.ToArgb()] = to; }
            M(old.Bg, P.Bg); M(old.Field, P.Field); M(old.Text, P.Text); M(old.Sub, P.Sub); M(old.Dim, P.Dim); M(old.Red, P.Red);
            M(old.Card, P.Card); M(old.CardSoft, P.CardSoft); M(old.CardHi, P.CardHi); M(old.CardHover, P.CardHover);
            M(old.Nav, P.Nav); M(old.NavHover, P.NavHover); M(old.Btn, P.Btn); M(old.BtnHover, P.BtnHover); M(old.Chip, P.Chip);
            M(old.Border, P.Border); M(old.MenuBack, P.MenuBack); M(old.MenuHi, P.MenuHi); M(old.Track, P.Track);
            M(oldAccent, Accent);
            void Walk(Control c)
            {
                if (map.TryGetValue(c.BackColor.ToArgb(), out var b) && c.BackColor.A == 255) c.BackColor = b;
                if (map.TryGetValue(c.ForeColor.ToArgb(), out var f)) c.ForeColor = f;
                foreach (Control k in c.Controls) Walk(k);
            }
            Walk(root);
            root.Invalidate(true);
        }

        // the whole background of an owner-drawn control: its surface, or its plain colour (with its own glow on it)
        public static void Back(Graphics g, Control c)
        {
            var r = new Rectangle(0, 0, c.Width, c.Height);
            if (GlassPen.Busy || Backdrop(g, c, r)) return;
            g.Clear(c.BackColor);
            if (c is IGlow gl) PaintGlowOf(g, gl);
        }

        // ------------------------------------------------------------ glows that spill past a control's edge
        // DrinkUIKit draws every control on one surface, so a switch's or a button's glow spreads onto whatever is round it.
        // WinForms cuts each control to its own box, which turned the glow into a square (Dec 17). Now a glowing control
        // (IGlow) has its glow painted by whatever lies behind it: the page round it paints the part outside, and the
        // control's own background (Backdrop, which paints everything its containers draw under it) the part inside, from
        // the same drawing, so the two meet without a seam. Containers' own surfaces (Settings' cards) are underlays.
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Action<Graphics, Rectangle>> underlays =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Control, Action<Graphics, Rectangle>>();

        // what a container draws under its children, given the part it needs (in the container's own coordinates)
        public static void Underlay(Control c, Action<Graphics, Rectangle> paint)
        {
            underlays.Remove(c);
            underlays.Add(c, paint);
        }

        // for the glass: a container's own cards, and whether a control sits on one
        public static void PaintUnderlay(Graphics g, Control c, Rectangle area) { if (underlays.TryGetValue(c, out var u)) u(g, area); }
        public static bool OnCard(Control c)
        {
            if (c.BackColor.ToArgb() != P.Card.ToArgb()) return false;
            for (var k = c.Parent; k != null; k = k.Parent) if (underlays.TryGetValue(k, out _)) return true;
            return false;
        }

        static Point OffsetIn(Control c, Control ancestor)
        {
            int x = 0, y = 0;
            for (var k = c; k != null && k != ancestor; k = k.Parent) { x += k.Left; y += k.Top; }
            return new Point(x, y);
        }

        // a container's underlay and its children's glows that reach area; true when it had an underlay (cards)
        // Glows come from every control inside x, not only its own children: a switch in a row panel spills past the row onto
        // the page (Folders' Downloads switch was cut flat at the row's left edge). skip: a container whose insides paint
        // their own glows (the next one down the chain); its own glow is still x's to paint.
        static bool PaintUnder(Graphics g, Control x, Rectangle area, Control skip = null)
        {
            bool had = false;
            if (underlays.TryGetValue(x, out var u)) { had = true; try { u(g, area); } catch (Exception ex) { Log.Crash(ex); } }
            void Glows(Control parent, Point at)
            {
                foreach (Control k in parent.Controls)
                {
                    if (!k.Visible) continue;
                    var to = new Point(at.X + k.Left, at.Y + k.Top);
                    if (k is IGlow gl)
                    {
                        var a = gl.GlowArea;
                        a.Offset(to);
                        if (a.Width > 0 && a.Height > 0 && a.IntersectsWith(area))
                        {
                            var state = g.Save();
                            try { g.TranslateTransform(to.X, to.Y); PaintGlowOf(g, gl); }
                            finally { g.Restore(state); }
                        }
                    }
                    if (k != skip && k.HasChildren && new Rectangle(to.X - 12, to.Y - 12, k.Width + 24, k.Height + 24).IntersectsWith(area)) Glows(k, to);
                }
            }
            Glows(x, Point.Empty);
            return had;
        }

        static void PaintGlowOf(Graphics g, IGlow gl)
        {
            var sm = g.SmoothingMode; var po = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            try { gl.PaintGlow(g); } catch (Exception ex) { Log.Crash(ex); }
            g.SmoothingMode = sm; g.PixelOffsetMode = po;
        }

        // a glow changed: the page repaints the glow's whole reach (and every control in it), not only the control's box
        public static void GlowChanged(Control c)
        {
            if (c.IsDisposed || !c.IsHandleCreated) return;
            var p = c.Parent;
            if (c is IGlow gl && p != null && !p.IsDisposed && p.IsHandleCreated)
            {
                // up to the first container that holds the whole glow (a row panel may be no bigger than its switch)
                var a = Rectangle.Union(gl.GlowArea, new Rectangle(Point.Empty, c.Size));
                a.Offset(c.Location);
                while (!(p is Form) && p.Parent != null && p.Parent.IsHandleCreated && !new Rectangle(Point.Empty, p.ClientSize).Contains(a))
                {
                    a.Offset(p.Location);
                    p = p.Parent;
                }
                p.Invalidate(a, true);
                // and the control itself, by name: Mono's Invalidate(rect, true) doesn't always reach the children, which left
                // a square hole in a switch's hover glow (the page round it lit, the switch's own box not repainted, Dec 17)
                c.Invalidate();
            }
            else c.Invalidate();
        }

        // ------------------------------------------------------------ the juice: accent fills
        // a primary button, an on switch, a progress bar: the accent as a gradient, brighter at the top, with a lit rim
        public static void AccentFill(Graphics g, RectangleF r, float rad, double hover = 0, int alpha = 255, Color? accent = null)
        {
            if (r.Width < 1 || r.Height < 1) return;
            var a = accent ?? Accent;
            if (Kit.Rec(g, q => q.Fill(r, rad, Color.FromArgb(alpha, Mix(a, Color.White, (float)(.14 * hover)))))) return;
            var top = Mix(a, Color.White, (float)(0.20 + 0.10 * hover));
            var bottom = Mix(a, Color.Black, (float)(0.06 - 0.04 * hover));
            using (var p = Round(r, rad))
            using (var b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Color.FromArgb(alpha, top), Color.FromArgb(alpha, bottom), 90f))
                g.FillPath(b, p);
            if (r.Height >= 6 && alpha > 200)
            {
                var e = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
                using (var p = Round(e, rad))
                using (var b = new LinearGradientBrush(new RectangleF(e.X, e.Y - 1, e.Width, e.Height + 2), Color.FromArgb(110, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                using (var pen = new Pen(b, 1f))
                    g.DrawPath(pen, p);
            }
        }

        // a soft light round a shape, drawn behind it (focus rings, the chosen page's bar, hovered primaries)
        public static void Halo(Graphics g, RectangleF r, float rad, Color c, float spread, int alpha)
        {
            if (GlassPen.Busy) return;
            for (int i = 3; i >= 1; i--)
            {
                float d = spread * i / 3f;
                var e = RectangleF.Inflate(r, d, d);
                Fill(g, e, Color.FromArgb(Math.Max(0, Math.Min(255, alpha / (i + 1))), c), rad + d);
            }
        }

        // a sunken well: switch tracks, the segmented picker's groove, progress tracks
        public static void Well(Graphics g, RectangleF r, float rad, float scale)
        {
            Fill(g, r, P.Well, rad);
            if (GlassPen.Busy) return;
            var e = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            using (var p = Round(e, rad))
            using (var b = new LinearGradientBrush(new RectangleF(e.X, e.Y - 1, e.Width, e.Height + 2), Color.FromArgb(70, 0, 0, 0), Color.FromArgb(22, 255, 255, 255), 90f))
            using (var pen = new Pen(b, Math.Max(1, scale)))
                g.DrawPath(pen, p);
        }
    }

    // a control whose glow spills past its edge (see Theme.GlowChanged): GlowArea is how far it reaches, in its own
    // coordinates, and PaintGlow draws it (under the control, in its own coordinates)
    interface IGlow
    {
        Rectangle GlowArea { get; }
        void PaintGlow(Graphics g);
    }

    // a label that sits on the page's gradient or a card's glass (any other background colour paints as a normal label)
    class SLabel : Label
    {
        public SLabel() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true); }
        public bool Flush;   // a page's title and subtitle: the words start exactly at the edge, in line with what is under them
        protected override void OnPaint(PaintEventArgs e)
        {
            if (!Flush) { base.OnPaint(e); return; }
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Enabled ? ForeColor : Theme.Dim, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
        protected override void OnPaintBackground(PaintEventArgs e) { if (!Theme.Backdrop(e.Graphics, this, ClientRectangle)) base.OnPaintBackground(e); }
    }

    // a panel on the page's gradient (pages, rows of controls, the first-run screen)
    class SPanel : Panel
    {
        public SPanel() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }
        protected override void OnPaintBackground(PaintEventArgs e) { if (!Theme.Backdrop(e.Graphics, this, ClientRectangle)) base.OnPaintBackground(e); }
    }
}
