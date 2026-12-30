using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // DrinkUIKit's own drawing and motion pieces, copied from the kit (iiiPingo/DrinkUIKit v0.6.0, Kit.cs and Controls.cs)
    // so Refill looks and moves the same. Kit's pick for the family: OLED, Snappy motion, Capsule buttons, Card menus,
    // 3 layer cards, Flat buttons and sliders. Only the plumbing differs: Refill paints real WinForms controls, so these are
    // plain functions and the motion runs on Refill's one Anim clock.
    static class Kit
    {
        // ---------------------------------------------------------------- motion (Kit.Ease, Animator)
        // Snappy is the family's motion: every duration x .65 on the bezier (.2, 0, 0, 1); a hover fade never overshoots,
        // so it uses Smooth (.22, 1, .36, 1)
        public const double Scale = 0.65;
        public const double HoverIn = 140, HoverOut = 240, Slide = 260, Popup = 180, MenuFade = 170, Toggle = 200, Focus = 220;
        public const double RipplePulse = 460, PageRise = 260, TipDelay = 500, TipFade = 120, Toast = 1600;

        public static double Bezier(double x, double x1, double y1, double x2, double y2)
        {
            if (x >= 1) return 1;
            if (x <= 0) return 0;
            double lo = 0, hi = 1, t = x;
            for (int i = 0; i < 18; i++)
            {
                t = (lo + hi) / 2;
                double u = 1 - t, bx = 3 * u * u * t * x1 + 3 * u * t * t * x2 + t * t * t;
                if (bx < x) lo = t; else hi = t;
            }
            double v = 1 - t;
            return 3 * v * v * t * y1 + 3 * v * t * t * y2 + t * t * t;
        }
        public static double Snappy(double x) => Bezier(x, .2, 0, 0, 1);
        public static double Smooth(double x) => Bezier(x, .22, 1, .36, 1);

        // the kit's tap bump on release: sin(pi * min(1, p * 1.6))
        public static double Bump(double p) => Math.Sin(Math.PI * Math.Min(1, Math.Max(0, p) * 1.6));
        // the click ripple's strength at progress p of its 460 ms: up in the first 15%, then fading on a square
        public static double Ripple(double p) => p < 0 || p >= 1 ? 0 : p < .15 ? p / .15 : Math.Pow((1 - p) / .85, 2);

        // ---------------------------------------------------------------- colour (Draw.Mix, Draw.Ink, AccentText)
        public static Color Rgb(int v) => Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255);
        public static float Luma(Color c) => c.R * .299f + c.G * .587f + c.B * .114f;
        // text on a colour: near black on a light one, white on a dark one
        public static Color Ink(Color c) => Luma(c) > 130 ? Rgb(0x161616) : Color.White;
        public static Color Mix(Color a, Color b, double t)
        {
            float f = (float)Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * f), (int)(a.R + (b.R - a.R) * f), (int)(a.G + (b.G - a.G) * f), (int)(a.B + (b.B - a.B) * f));
        }
        // fainter by a. A colour that is see-through already stays so (the glass look's are), or it would turn solid
        public static Color Alpha(Color c, double a) => Color.FromArgb((int)(c.A * Math.Max(0, Math.Min(1, a))), c.R, c.G, c.B);
        // the accent used as text or a thin glyph: darker on Light; on the dark themes a dim accent is lifted so it reads
        public static Color AccentText(Color accent, bool light)
        {
            if (light) return Mix(accent, Color.Black, .45f);
            float l = Luma(accent);
            return l >= 120 ? accent : Mix(accent, Color.White, (120 - l) / (255 - l));
        }

        // ---------------------------------------------------------------- shapes (Draw.Fill, Draw.Stroke, Draw.Halo)
        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Max(.1f, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, RectangleF r, float rad, Color c)
        {
            if (c.A == 0 || r.Width <= 0 || r.Height <= 0) return;
            if (Rec(g, q => q.Fill(r, rad, c))) return;
            using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        // the drawing helpers hand their shapes to the glass when a control is being drawn there (see GlassPen)
        internal static bool Rec(Graphics g, Action<GlassPen> draw)
        {
            var p = GlassPen.Of(g);
            if (p == null) return false;
            p.Via(g, draw);
            return true;
        }
        public static void Dot(Graphics g, Color c, float x, float y, float w, float h) => Dot(g, c, new RectangleF(x, y, w, h));
        public static void Dot(Graphics g, Color c, RectangleF r)
        {
            if (Rec(g, q => q.Fill(r, r.Height / 2, c))) return;
            using (var b = new SolidBrush(c)) g.FillEllipse(b, r);
        }
        public static void Box(Graphics g, Color c, float x, float y, float w, float h) => Box(g, c, new RectangleF(x, y, w, h));
        public static void Box(Graphics g, Color c, RectangleF r)
        {
            if (Rec(g, q => q.Fill(r, 0, c))) return;
            using (var b = new SolidBrush(c)) g.FillRectangle(b, r);
        }
        public static void Line(Graphics g, Color c, float w, float x0, float y0, float x1, float y1)
        {
            if (Rec(g, q => q.Line(new PointF(x0, y0), new PointF(x1, y1), c, w))) return;
            using (var p = new Pen(c, w)) g.DrawLine(p, x0, y0, x1, y1);
        }
        // a small line drawing with round ends (ticks, chevrons)
        public static void Lines(Graphics g, Color c, float w, PointF[] pts)
        {
            var q = GlassPen.Of(g);
            if (q != null) { using (var m = g.Transform) { pts = (PointF[])pts.Clone(); m.TransformPoints(pts); } q.Lines(pts, c, w); return; }
            using (var p = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawLines(p, pts);
        }
        // The one way anything says "the mouse is on this part": on the glass the light under the mouse (Settings: Soft light or
        // Clear lens) rests on r. It draws nothing itself, so words and icons stay exactly where they are; without the glass
        // each part keeps its own flat highlight. link: parts that belong together, which the light may glide between.
        public static void Hover(Graphics g, RectangleF r, float rad, bool on, object link = null, float strength = 1) { if (on) Rec(g, q => q.Spot(r, rad, true, strength, link)); }
        // part of a picture stretched over r
        public static void Image(Graphics g, Image i, RectangleF r, RectangleF part, float rad)
        {
            if (!Rec(g, q => q.Picture(i, r, rad, 1, part))) g.DrawImage(i, r, part, GraphicsUnit.Pixel);
        }
        // a tile that fades from one colour to another (on the glass: one flat wash, no painted shine)
        public static void Grad(Graphics g, RectangleF r, float rad, Color a, Color b, bool across)
        {
            if (Rec(g, q => q.Fill(r, rad, Mix(a, b, .5)))) return;
            using (var p = Theme.Round(r, rad))
            using (var br = new LinearGradientBrush(across ? new RectangleF(r.X - 1, r.Y, r.Width + 2, r.Height) : new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), a, b, across ? 0f : 90f))
                g.FillPath(br, p);
        }
        // any other shape: filled, or drawn as an outline with the pen given. key names it (the glass keeps its picture)
        public static void Shape(Graphics g, string key, GraphicsPath p, Color c, Pen line = null)
        {
            var q = GlassPen.Of(g);
            if (q == null) { if (line != null) g.DrawPath(line, p); else using (var b = new SolidBrush(c)) g.FillPath(b, p); return; }
            var r = p.GetBounds(); r.Inflate(2, 2); r = Rectangle.Round(r);
            q.Via(g, z => z.Mask(key, r, c, m =>
            {
                m.TranslateTransform(-r.X, -r.Y);
                if (line == null) { m.FillPath(Brushes.White, p); return; }
                using (var w = (Pen)line.Clone()) { w.Color = Color.White; m.DrawPath(w, p); }
            }));
        }
        public static void Image(Graphics g, Image i, RectangleF r, float rad = 0)
        {
            if (!Rec(g, q => q.Picture(i, r, rad))) g.DrawImage(i, r.X, r.Y, r.Width, r.Height);
        }

        public static void Stroke(Graphics g, RectangleF r, float rad, Color c, float w = 1)
        {
            if (c.A == 0 || r.Width <= 0 || r.Height <= 0) return;
            if (Rec(g, q => q.Ring(r, rad, c, w))) return;
            using (var p = Round(r, rad)) using (var pen = new Pen(c, w)) g.DrawPath(pen, p);
        }

        // a countdown ring: the whole circle faint, the time left clockwise from the top in the accent. Popups and Settings
        public static void Ring(Graphics g, RectangleF r, float thick, double left, Color track)
        {
            Stroke(g, RectangleF.Inflate(r, thick / 2 - .5f, thick / 2 - .5f), r.Width / 2f + thick / 2, track, thick);
            if (left <= .001) return;
            var round = RectangleF.Inflate(r, thick / 2, thick / 2);
            if (Rec(g, q => q.Arc(round, (float)Math.Min(1, left), Theme.Accent, thick))) return;
            using (var pen = new Pen(Theme.Accent, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(pen, r, -90, (float)(360 * Math.Min(1, left)));
        }

        // the kit's glow: four soft strokes stepping out 1.5 px each, fading out; s is the scale (DPI x zoom)
        public static void Halo(Graphics g, RectangleF r, float rad, Color c, double strength, float s = 1)
        {
            if (strength <= .01 || GlassPen.Busy) return;   // the glass has its own light
            for (int i = 1; i <= 4; i++)
            {
                float d = i * 1.5f * s;
                Stroke(g, RectangleF.Inflate(r, d, d), rad + d, Alpha(c, strength * (1 - i / 5.0)), 1.8f * s);
            }
        }

        // ---------------------------------------------------------------- text that moves with its control
        // The kit draws every label with GDI+ (Draw.Text), so a press or a click bump scales the words with the shape.
        // TextRenderer is GDI and ignores the Graphics transform: Refill's buttons shrank while their text stayed put, so
        // everything read as static (Pingo, Dec 17). Labels that can move go through here. Text GDI+ can't draw well
        // (Arabic, CJK, emoji: no font fallback) keeps TextRenderer and stays still.
        static readonly System.Collections.Generic.Dictionary<TextFormatFlags, StringFormat> formats =
            new System.Collections.Generic.Dictionary<TextFormatFlags, StringFormat>();

        public static bool Movable(string text)
        {
            if (string.IsNullOrEmpty(text)) return true;
            foreach (char ch in text)
                if (ch > 'ɏ' && !(ch >= ' ' && ch <= '⁯') && ch != '…' && ch != '−' && ch != '×') return false;
            return true;
        }

        public static StringFormat FormatFor(TextFormatFlags f)
        {
            lock (formats)
            {
                if (formats.TryGetValue(f, out var sf)) return sf;
                sf = (StringFormat)StringFormat.GenericTypographic.Clone();
                sf.Alignment = (f & TextFormatFlags.HorizontalCenter) != 0 ? StringAlignment.Center : (f & TextFormatFlags.Right) != 0 ? StringAlignment.Far : StringAlignment.Near;
                sf.LineAlignment = (f & TextFormatFlags.VerticalCenter) != 0 ? StringAlignment.Center : (f & TextFormatFlags.Bottom) != 0 ? StringAlignment.Far : StringAlignment.Near;
                sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                if ((f & TextFormatFlags.WordBreak) == 0) sf.FormatFlags |= StringFormatFlags.NoWrap;   // (glass off draws here: words asked to wrap were cut off)
                sf.Trimming = (f & (TextFormatFlags.EndEllipsis | TextFormatFlags.WordEllipsis | TextFormatFlags.PathEllipsis)) != 0 ? StringTrimming.EllipsisCharacter : StringTrimming.None;
                sf.HotkeyPrefix = System.Drawing.Text.HotkeyPrefix.None;
                formats[f] = sf;
                return sf;
            }
        }

        // a label, scaled with whatever transform g has; flags as for TextRenderer (centre, left, ellipsis, single line)
        public static void Label(Graphics g, string text, Font font, RectangleF r, Color c, TextFormatFlags flags)
        {
            if (string.IsNullOrEmpty(text) || r.Width < 1 || r.Height < 1) return;
            if (Rec(g, q => q.Text(text, font, r, c, flags))) return;
            if (!Movable(text)) { TextRenderer.DrawText(g, text, font, Rectangle.Round(r), c, flags); return; }
            var hint = g.TextRenderingHint;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;   // no grid fit, so a scale glides
            using (var b = new SolidBrush(c)) g.DrawString(text, font, b, r, FormatFor(flags));
            g.TextRenderingHint = hint;
        }
    }

    // The page's light, copied from the kit's CornerLight: one solid colour with the accent glowing in the top right corner
    // (centre at 98% across and 4% above the top, reaching 80% of the window's long side), falling off on a square and
    // dithered on a 4x4 grid so it never bands. Built once per size and colour, then only copied.
    sealed class CornerLight : IDisposable
    {
        static readonly int[] bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
        readonly int[] lut = new int[1024 * 16];
        ushort[] shape;
        string shapeKey, paintKey;
        public Bitmap Image { get; private set; }

        // the kit's numbers for a window of this size (the drift is left at its resting place)
        public static void Place(int w, int h, out float cx, out float cy, out float radius)
        {
            radius = Math.Max(w, h) * .8f; cx = w * .98f; cy = -h * .04f;
        }

        public void Build(int w, int h, float cx, float cy, float radius, Color bg, Color tint, float strength)
        {
            string wanted = w + "x" + h + "/" + cx + "/" + cy + "/" + radius;
            if (wanted != shapeKey)
            {
                Image?.Dispose();
                Image = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                shape = new ushort[w * h];
                float r2 = radius * radius;
                for (int y = 0, i = 0; y < h; y++)
                    for (int x = 0; x < w; x++, i++)
                    {
                        float dx = x - cx, dy = y - cy, d2 = dx * dx + dy * dy;
                        float t = d2 >= r2 ? 0 : 1 - (float)Math.Sqrt(d2) / radius;
                        shape[i] = (ushort)((int)(t * t * 1023 + .5f) * 16 + bayer[(y & 3) * 4 + (x & 3)]);
                    }
                shapeKey = wanted; paintKey = null;
            }
            string colour = bg.ToArgb() + "/" + tint.ToArgb() + "/" + (int)(strength * 500);
            if (colour == paintKey) return;
            paintKey = colour;
            for (int q = 0; q < 1024; q++)
            {
                float a = strength * q / 1023f;
                float r = bg.R + (tint.R - bg.R) * a, g = bg.G + (tint.G - bg.G) * a, b = bg.B + (tint.B - bg.B) * a;
                for (int d = 0; d < 16; d++)
                {
                    float n = (d + .5f) / 16f;
                    lut[q * 16 + d] = 255 << 24 | Math.Min(255, (int)(r + n)) << 16 | Math.Min(255, (int)(g + n)) << 8 | Math.Min(255, (int)(b + n));
                }
            }
            var data = Image.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                // row by row (the stride can be wider than the picture)
                var row = new int[w];
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++) row[x] = lut[shape[y * w + x]];
                    Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, w);
                }
            }
            finally { Image.UnlockBits(data); }
        }

        public void Dispose() => Image?.Dispose();
    }
}
