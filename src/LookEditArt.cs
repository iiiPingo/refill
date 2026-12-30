using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;

namespace Refill
{
    // The one drawing of an edited picture. The screen asks for it at the size it shows, a saved copy at full size: only k differs.
    static class LookEditArt
    {
        // d as it looks from `at` (a point of the picture) with k screen pixels to one of its own. Things from..to only, so the
        // screen can keep what lies under the one being dragged. scaled: an added picture's shown part at about that size
        public static void Paint(Bitmap on, EditDoc d, PointF at, float k, Bitmap turned, Func<EditThing, Size, Bitmap> scaled, int from, int to)
        {
            using (var g = Graphics.FromImage(on))
            {
                if (from == 0) Base(g, on.Size, d, at, k, turned);
                for (int i = from; i < to; i++)
                {
                    var t = d.Things[i];
                    using (var m = new Matrix(k, 0, 0, k, -at.X * k, -at.Y * k))
                    {
                        m.Translate(t.X, t.Y); m.Rotate(t.A);
                        if (t.Kind == EditKind.Blur) { g.Flush(); Blur(g, on, t, at, k, m); continue; }
                        g.Transform = m;
                        g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.Half; g.CompositingMode = CompositingMode.SourceOver;
                        if (t.Kind == EditKind.Picture) Picture(g, t, k, scaled); else Drawn(g, t);
                        g.ResetTransform();
                    }
                }
            }
        }

        static void Base(Graphics g, Size on, EditDoc d, PointF at, float k, Bitmap turned)
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            bool same = k == 1 && turned.Width == d.W && turned.Height == d.H && at.X == (int)at.X && at.Y == (int)at.Y;
            g.InterpolationMode = same ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            using (var wrap = new ImageAttributes())
            {
                wrap.SetWrapMode(WrapMode.TileFlipXY);
                var to = new[] { new PointF(-at.X * k, -at.Y * k), new PointF((d.W - at.X) * k, -at.Y * k), new PointF(-at.X * k, (d.H - at.Y) * k) };
                g.DrawImage(turned, to, new RectangleF(0, 0, turned.Width, turned.Height), GraphicsUnit.Pixel, wrap);
            }
        }

        // ------------------------------------------------------------ added pictures
        static void Picture(Graphics g, EditThing t, float k, Func<EditThing, Size, Bitmap> scaled)
        {
            var b = scaled(t, new Size(Math.Max(1, (int)Math.Round(t.W * k)), Math.Max(1, (int)Math.Round(t.H * k))));
            if (b == null) return;
            var box = new RectangleF(-t.W / 2, -t.H / 2, t.W, t.H);
            using (var look = new ImageAttributes())
            {
                look.SetWrapMode(WrapMode.TileFlipXY);
                if (t.Opacity < 1) look.SetColorMatrix(new ColorMatrix { Matrix33 = t.Opacity });
                using (var brush = new TextureBrush(b, new RectangleF(0, 0, b.Width, b.Height), look))
                using (var shape = Shape(box, t.Corner))
                {
                    brush.TranslateTransform(box.X, box.Y);
                    brush.ScaleTransform(t.W / b.Width, t.H / b.Height);
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.FillPath(brush, shape);
                }
            }
        }

        // the part of a picture that shows, at the size it is wanted
        public static Bitmap Cut(Bitmap from, EditThing t, Size want, bool quick = false)
        {
            // Cut is as drawn, after the mirror
            var c = t.Flip ? new RectangleF(1 - t.Cut.Right, t.Cut.Y, t.Cut.Width, t.Cut.Height) : t.Cut;
            var part = new RectangleF(c.X * from.Width, c.Y * from.Height, c.Width * from.Width, c.Height * from.Height);
            int w = Math.Max(1, want.Width), h = Math.Max(1, want.Height);
            var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            using (var wrap = new ImageAttributes())
            {
                wrap.SetWrapMode(WrapMode.TileFlipXY);
                bool same = Math.Abs(part.Width - w) < .01f && Math.Abs(part.Height - h) < .01f && Math.Abs(part.X - Math.Round(part.X)) < .01f && Math.Abs(part.Y - Math.Round(part.Y)) < .01f;
                g.CompositingMode = CompositingMode.SourceCopy; g.PixelOffsetMode = PixelOffsetMode.Half;
                g.InterpolationMode = same ? InterpolationMode.NearestNeighbor : quick ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
                g.DrawImage(from, new[] { new PointF(0, 0), new PointF(w, 0), new PointF(0, h) }, part, GraphicsUnit.Pixel, wrap);
            }
            if (t.Flip) b.RotateFlip(RotateFlipType.RotateNoneFlipX);
            return b;
        }

        static GraphicsPath Shape(RectangleF r, float rad)
        {
            if (rad > .01f) return Kit.Round(r, rad);
            var p = new GraphicsPath(); p.AddRectangle(r); return p;
        }

        // ------------------------------------------------------------ lines, boxes, words
        static void Drawn(Graphics g, EditThing t)
        {
            var ink = Color.FromArgb((int)Math.Round(255 * t.Opacity), t.Ink);
            if (t.Kind == EditKind.Text)
            {
                using (var p = Words.Of(t).Letters()) using (var b = new SolidBrush(ink))
                {
                    var was = g.Transform;
                    g.TranslateTransform(-t.W / 2, -t.H / 2); g.ScaleTransform(t.Thick / Words.Em, t.Thick / Words.Em);
                    g.FillPath(b, p);
                    g.Transform = was; was.Dispose();
                }
                return;
            }
            // one path, one stroke: a line that crosses itself is no darker there
            using (var pen = new Pen(ink, t.Thick) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var p = Outline(t)) g.DrawPath(pen, p);
        }

        public static GraphicsPath Outline(EditThing t)
        {
            var p = new GraphicsPath();
            if (t.Kind == EditKind.Arrow)
            {
                float tip = t.W / 2, wing = Math.Min(t.W * .55f, Wing(t.Thick));
                p.AddLine(-t.W / 2, 0, tip, 0);
                p.StartFigure();
                p.AddLines(new[] { new PointF(tip - wing, -wing * .8f), new PointF(tip, 0), new PointF(tip - wing, wing * .8f) });
            }
            else if (t.Kind == EditKind.Box)
            {
                float w = Math.Max(1, t.W - t.Thick), h = Math.Max(1, t.H - t.Thick);
                var r = new RectangleF(-w / 2, -h / 2, w, h);
                p.Dispose();
                return Shape(r, Math.Max(0, Math.Min(Math.Min(w, h) / 2, t.Corner - t.Thick / 2)));
            }
            else if (t.Kind == EditKind.Pen)
            {
                var at = t.Pts.Select(q => new PointF(q.X * t.W, q.Y * t.H)).ToArray();
                if (at.Length == 1) p.AddLine(at[0].X, at[0].Y, at[0].X + .01f, at[0].Y);
                else if (at.Length == 2) p.AddLine(at[0], at[1]);
                else p.AddCurve(at, .5f);
            }
            return p;
        }
        public static float Wing(float thick) => thick * 3.4f;

        // ------------------------------------------------------------ blur
        // What is under it becomes three soft patches across its short side: a line of words is less than two patches tall, so
        // there is nothing left to read. Each patch is also nudged a little by chance, so it can't be worked out backwards.
        static void Blur(Graphics g, Bitmap on, EditThing t, PointF at, float k, Matrix place)
        {
            var box = t.Around();
            float cell = Math.Max(2, Math.Min(t.W, t.H) / 3);
            int nx = Math.Max(1, Math.Min(400, (int)Math.Ceiling(box.Width / cell))), ny = Math.Max(1, Math.Min(400, (int)Math.Ceiling(box.Height / cell)));
            float cx = box.Width / nx, cy = box.Height / ny;
            var got = Patches(on, new RectangleF((box.X - at.X) * k, (box.Y - at.Y) * k, box.Width * k, box.Height * k), nx, ny);
            if (got == null) return;
            var chance = new Random(t.Seed);
            using (var small = new Bitmap(nx + 2, ny + 2, PixelFormat.Format32bppArgb))   // one patch more all round, for the edges to fade into
            {
                var nudged = new Color[nx, ny];
                for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++)
                    {
                        int by = chance.Next(-7, 8);
                        int Step(int v) => Math.Max(0, Math.Min(255, (v + by + 4) / 8 * 8));
                        var c = got[x, y];
                        nudged[x, y] = Color.FromArgb(c.A, Step(c.R), Step(c.G), Step(c.B));
                    }
                for (int y = 0; y < ny + 2; y++) for (int x = 0; x < nx + 2; x++)
                        small.SetPixel(x, y, nudged[Math.Max(0, Math.Min(nx - 1, x - 1)), Math.Max(0, Math.Min(ny - 1, y - 1))]);
                using (var brush = new TextureBrush(small, WrapMode.TileFlipXY))
                using (var shape = Shape(new RectangleF(-t.W / 2, -t.H / 2, t.W, t.H), t.Corner))
                {
                    shape.Transform(place);
                    brush.TranslateTransform((box.X - at.X) * k, (box.Y - at.Y) * k);
                    brush.ScaleTransform(cx * k, cy * k);
                    brush.TranslateTransform(-1, -1);
                    g.ResetTransform();
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.CompositingMode = CompositingMode.SourceOver;
                    g.FillPath(brush, shape);
                }
            }
        }

        // the average colour of each patch, from the pixels already drawn; a patch outside the picture takes its neighbour's
        static Color[,] Patches(Bitmap on, RectangleF box, int nx, int ny)
        {
            var part = Rectangle.Intersect(Rectangle.FromLTRB((int)Math.Floor(box.Left), (int)Math.Floor(box.Top), (int)Math.Ceiling(box.Right), (int)Math.Ceiling(box.Bottom)), new Rectangle(Point.Empty, on.Size));
            if (part.Width < 1 || part.Height < 1) return null;
            var sum = new long[nx, ny, 5];
            var data = on.LockBits(part, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var row = new byte[part.Width * 4];
                var col = new int[part.Width];
                for (int x = 0; x < part.Width; x++) col[x] = Math.Max(0, Math.Min(nx - 1, (int)((part.X + x + .5f - box.X) / box.Width * nx)));
                for (int y = 0; y < part.Height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    int r = Math.Max(0, Math.Min(ny - 1, (int)((part.Y + y + .5f - box.Y) / box.Height * ny)));
                    for (int x = 0, i = 0; x < col.Length; x++, i += 4)
                    {
                        int c = col[x];
                        sum[c, r, 0] += row[i]; sum[c, r, 1] += row[i + 1]; sum[c, r, 2] += row[i + 2]; sum[c, r, 3] += row[i + 3]; sum[c, r, 4]++;
                    }
                }
            }
            finally { on.UnlockBits(data); }
            var to = new Color[nx, ny]; var known = new bool[nx, ny];
            for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++)
                {
                    long n = sum[x, y, 4], a = sum[x, y, 3];
                    if (n == 0) continue;
                    known[x, y] = true;
                    int Of(int i) => a == 0 ? 0 : (int)Math.Min(255, sum[x, y, i] * 255 / a);
                    to[x, y] = Color.FromArgb((int)(a / n), Of(2), Of(1), Of(0));
                }
            for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++)
                    if (!known[x, y])
                    {
                        // the nearest patch that is on the picture
                        int bx = -1, by = -1, best = int.MaxValue;
                        for (int v = 0; v < ny; v++) for (int u = 0; u < nx; u++)
                                if (known[u, v] && (u - x) * (u - x) + (v - y) * (v - y) is int far && far < best) { best = far; bx = u; by = v; }
                        if (bx >= 0) to[x, y] = to[bx, by];
                    }
            return to;
        }

        // ------------------------------------------------------------ the finished picture
        // off the window's thread, from the files themselves
        public static Bitmap Full(EditDoc d, EditPic b)
        {
            var opened = new Dictionary<EditPic, Bitmap>();
            Bitmap last = null;
            var turned = b.Open();
            Bitmap made = null;
            try
            {
                if (d.Base != RotateFlipType.RotateNoneFlipNone) turned.RotateFlip(d.Base);
                var size = d.Out;
                made = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                made.SetResolution(96, 96);
                Paint(made, d, new PointF((float)Math.Round(d.Crop.X), (float)Math.Round(d.Crop.Y)), 1, turned, (t, want) =>
                {
                    if (!opened.TryGetValue(t.Pic, out var full)) opened[t.Pic] = full = t.Pic.Open();
                    last?.Dispose();
                    return last = Cut(full, t, want);
                }, 0, d.Things.Count);
                return made;
            }
            catch { made?.Dispose(); throw; }
            finally { turned.Dispose(); last?.Dispose(); foreach (var o in opened.Values) o.Dispose(); }
        }

        // ------------------------------------------------------------ words
        // Set once, in letters 100 tall, and scaled from there: a line breaks at the same word on screen and in the saved copy
        public sealed class Words
        {
            public const float Em = 100, Side = 12, Air = 6;
            public struct Line { public int From, Len; public float Width; }
            public readonly List<Line> Lines = new List<Line>();
            public readonly string Text; public readonly bool Rtl; public readonly float Wide, Tall, LineH;
            readonly FontFamily face; readonly FontStyle style;

            static readonly Graphics rule = Rule();
            static Graphics Rule() { var g = Graphics.FromImage(new Bitmap(1, 1)); g.PageUnit = GraphicsUnit.Pixel; g.TextRenderingHint = TextRenderingHint.AntiAlias; return g; }
            static readonly Dictionary<(string, float), Words> made = new Dictionary<(string, float), Words>();

            public static Words Of(EditThing t) => Of(t.Text, t.Wrapped ? t.W / t.Thick * Em : 0);
            public static Words Of(string text, float wrap)
            {
                wrap = (float)Math.Round(wrap, 1);
                lock (made)
                {
                    if (made.TryGetValue((text, wrap), out var w)) return w;
                    if (made.Count > 300) made.Clear();
                    return made[(text, wrap)] = new Words(text, wrap);
                }
            }

            // Lexend has no Arabic, Hebrew and so on: Windows' own face does
            static bool Plain(string s) => s.All(c => c < 0x250 || c >= 0x2000 && c < 0x2070);
            static bool Right(string s) { foreach (char c in s) { if (c >= 0x590 && c < 0x900 || c >= 0xFB1D && c < 0xFEFF) return true; if (char.IsLetter(c)) return false; } return false; }

            Words(string text, float wrap)
            {
                Text = text; Rtl = Right(text);
                face = Plain(text) && AppFonts.Bold != null ? AppFonts.Bold : new FontFamily("Segoe UI");
                style = face.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
                using (var f = new Font(face, Em, style, GraphicsUnit.Pixel))
                using (var fmt = Format())
                {
                    float Width(int from, int len) => len <= 0 ? 0 : rule.MeasureString(text.Substring(from, len), f, PointF.Empty, fmt).Width;
                    float room = wrap > 0 ? Math.Max(Em * .4f, wrap - 2 * Side) : float.MaxValue;
                    int start = 0;
                    while (true)
                    {
                        int end = text.IndexOf('\n', start); if (end < 0) end = text.Length;
                        int at = start;
                        do
                        {
                            int len = end - at;
                            float wide = Width(at, len);
                            if (wide > room && len > 1)
                            {
                                // the most that fits, then back to the last space
                                int lo = 1, hi = len;
                                while (lo < hi) { int mid = (lo + hi + 1) / 2; if (Width(at, mid) <= room) lo = mid; else hi = mid - 1; }
                                int space = text.LastIndexOf(' ', at + lo - 1 + (at + lo < end && text[at + lo] == ' ' ? 1 : 0), lo);
                                len = space > at ? space - at + 1 : lo;
                                if (at + len < end && char.IsLowSurrogate(text[at + len]) && len > 1) len--;
                                wide = Width(at, len);
                            }
                            Lines.Add(new Line { From = at, Len = len, Width = wide });
                            at += len;
                        } while (at < end);
                        if (end >= text.Length) break;
                        start = end + 1;
                    }
                }
                LineH = Em * 1.22f;
                Wide = wrap > 0 ? wrap : Math.Max(Em * .1f, Lines.Max(l => l.Width)) + 2 * Side;
                Tall = Lines.Count * LineH + 2 * Air;
            }

            StringFormat Format()
            {
                var f = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.None };
                f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
                return f;
            }

            float Left(Line l) => Rtl ? Wide - Side - l.Width : Side;

            public GraphicsPath Letters()
            {
                var p = new GraphicsPath(FillMode.Winding);
                using (var fmt = Format())
                    for (int i = 0; i < Lines.Count; i++)
                    {
                        var l = Lines[i];
                        if (l.Len == 0) continue;
                        if (Rtl) { fmt.FormatFlags |= StringFormatFlags.DirectionRightToLeft; p.AddString(Text.Substring(l.From, l.Len), face, (int)style, Em, new PointF(Wide - Side, Air + i * LineH), fmt); }
                        else p.AddString(Text.Substring(l.From, l.Len), face, (int)style, Em, new PointF(Side, Air + i * LineH), fmt);
                    }
                return p;
            }

            float Upto(Line l, int n)
            {
                if (n <= 0) return 0;
                using (var f = new Font(face, Em, style, GraphicsUnit.Pixel)) using (var fmt = Format())
                lock (made)   // one ruler for every thread: a save measures on its own
                    return rule.MeasureString(Text.Substring(l.From, Math.Min(n, l.Len)), f, PointF.Empty, fmt).Width;
            }
            int LineOf(int at) { int i = Lines.FindLastIndex(l => l.From <= at); return Math.Max(0, i); }

            // where the caret stands before letter `at`
            public RectangleF Caret(int at)
            {
                int i = LineOf(at); var l = Lines[i];
                float x = Upto(l, at - l.From);
                return new RectangleF(Rtl ? Wide - Side - x : Left(l) + x, Air + i * LineH, 0, LineH);
            }
            public IEnumerable<RectangleF> Marked(int from, int to)
            {
                for (int i = 0; i < Lines.Count; i++)
                {
                    var l = Lines[i];
                    int a = Math.Max(from, l.From), b = Math.Min(to, l.From + l.Len);
                    if (a >= b) continue;
                    float x0 = Upto(l, a - l.From), x1 = Upto(l, b - l.From);
                    yield return new RectangleF(Rtl ? Wide - Side - x1 : Side + x0, Air + i * LineH, x1 - x0, LineH);
                }
            }
            public int At(PointF p)
            {
                int i = Math.Max(0, Math.Min(Lines.Count - 1, (int)((p.Y - Air) / LineH)));
                var l = Lines[i];
                float x = Rtl ? Wide - Side - p.X : p.X - Side, last = 0;
                for (int n = 1; n <= l.Len; n++)
                {
                    float w = Upto(l, n);
                    if (x < (last + w) / 2) return l.From + n - 1;
                    last = w;
                }
                bool more = i + 1 < Lines.Count && Lines[i + 1].From == l.From + l.Len;   // a line broken by its width: its end is the next one's start
                return l.From + l.Len - (more && l.Len > 0 ? 1 : 0);
            }

            // the box fits its words again, its upper corner staying where it was
            public static void Fit(EditThing t)
            {
                var w = Of(t);
                float k = t.Thick / Em, nw = t.Wrapped ? t.W : w.Wide * k, nh = w.Tall * k;
                var corner = t.Out(new PointF(-t.W / 2, -t.H / 2));
                t.W = nw; t.H = nh;
                var now = t.Out(new PointF(-nw / 2, -nh / 2));
                t.X += corner.X - now.X; t.Y += corner.Y - now.Y;
            }
        }
    }
}
