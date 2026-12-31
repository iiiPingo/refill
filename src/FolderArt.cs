using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The one folder Refill draws, in every list and grid: a soft shape in his accent (white and glass when the accent is off)
    // with up to three of its newest files sticking out. They slide up a little under the mouse; an empty one is closed.
    // Pictures, videos and PDFs show themselves, everything else is a small drawn page.
    static class FolderArt
    {
        // everything is measured in the folder's width, up from its foot
        const float Front = .464f, Back = .724f, Notch = .065f, Rest = .786f, Rise = .112f, Paper = .43f, Side = .40f, Long = .60f;
        public const float High = Rest + Rise + .01f;   // room it needs: its papers at their highest

        // how far the papers are out: a spring on the glass, a short fade without it
        public static double Lift(Graphics g, Control c, string key, bool hot)
        {
            var pen = GlassPen.Of(g);
            return pen != null ? pen.Glide("folder " + key, 1, hot ? 1 : 0, 15, .62f) : HoverFade.At(c, "folder " + key, hot);
        }

        // the folder as big as fits in area. redraw: called (on any thread) when a file's picture is ready
        public static void Draw(Graphics g, RectangleF area, IList<string> files, double lift, Action redraw, bool dim = false)
        {
            float w = (float)Math.Floor(Math.Min(area.Width, area.Height / High));
            if (w < 8) return;
            float x = (float)Math.Round(area.X + (area.Width - w) / 2), foot = (float)Math.Round(area.Bottom - (area.Height - High * w) / 2);
            Color accent = dim ? Theme.Mix(Theme.Card, Theme.Dim, .55f) : GlassUi.Mono ? Color.White : Theme.Accent;
            int px = (int)w, n = files == null ? 0 : Math.Min(3, files.Count);
            void Put(Bitmap b, float cx, float top) => Kit.Image(g, b, new RectangleF(cx - b.Width / 2f, top, b.Width, b.Height));

            var back = Piece("back", px, accent, dim, BackPiece);
            Put(back, x + w / 2, foot - back.Height);
            lift = Math.Max(-.15, Math.Min(1.15, lift));
            for (int k = n - 1; k >= 0; k--)   // the newest lies on top, in the middle
            {
                float cx = .5f, turn = 0, top = Rest, wide = Paper;
                if (n == 2) { turn = k == 0 ? 5 : -6; cx = k == 0 ? .64f : .37f; top = Rest - .02f; }
                else if (k > 0) { turn = k == 1 ? -8 : 8; cx = k == 1 ? .29f : .71f; top = Rest - .045f; wide = Side; }
                var page = Page(files[k], Math.Max(3, (int)Math.Round(w * wide)), Math.Max(4, (int)Math.Round(w * Long)), turn, redraw, dim, out float over);
                Put(page, x + w * cx, foot - w * (top + Rise * (float)lift) - over);
            }
            var front = Piece("front", px, accent, dim, FrontPiece);
            Put(front, x + w / 2, foot - front.Height);
        }

        // one drawn page, for a file that has no preview (one kept online, or damaged)
        public static void Sheet(Graphics g, RectangleF area, string file)
        {
            int h = (int)Math.Min(area.Height, area.Width / .74f), w = (int)(h * .74f);
            if (w < 6) return;
            var b = Kept("paper " + KindOf(file) + w, () =>
            {
                var p = new Bitmap(w + 2, h + 2, PixelFormat.Format32bppPArgb);
                using (var q = Graphics.FromImage(p)) using (var edge = Theme.Round(new RectangleF(0, 0, w, h), Math.Max(1, w * .09f))) { Fine(q); q.TranslateTransform(1, 1); Drawn(q, edge, KindOf(file), w, h); }
                return p;
            });
            Kit.Image(g, b, new RectangleF((float)Math.Round(area.X + (area.Width - b.Width) / 2), (float)Math.Round(area.Y + (area.Height - b.Height) / 2), b.Width, b.Height));
        }

        // a section's pile in the Gallery: its three newest, fanned out, the newest on top in the middle
        public static void Pile(Graphics g, RectangleF area, IList<string> files, Action redraw)
        {
            int n = files == null ? 0 : Math.Min(3, files.Count); float high = area.Height;
            if (n == 0 || high < 16) return;
            var pics = new Bitmap[n];
            for (int k = 0; k < n; k++) pics[k] = CanShow(files[k]) ? RowThumbs.Get(files[k], high <= 104 ? -128 : -256, redraw) : null;
            string key = "pile " + (int)high + (Theme.IsLight ? "l" : "") + string.Join("|", Enumerable.Range(0, n).Select(k => pics[k] == null ? KindOf(files[k]) : files[k] + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(pics[k])));
            var all = Kept(key, () =>
            {
                int bw = (int)(high * 1.9f), bh = (int)high;
                var b = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
                using (var q = Graphics.FromImage(b))
                {
                    Fine(q);
                    for (int k = n - 1; k >= 0; k--)
                    {
                        bool side = k > 0; float shape = pics[k] == null ? .76f : Math.Max(.78f, Math.Min(1.65f, pics[k].Width / (float)pics[k].Height));
                        float h = high * .84f, w = h * shape; if (w > high * 1.18f) { w = high * 1.18f; h = w / shape; }
                        if (side) { w *= .92f; h *= .92f; }
                        float turn = side ? k == 1 ? -8 : 8 : 0, cx = bw / 2f + (n == 2 ? high * .2f : 0) + (side ? (k == 1 ? -1 : 1) * Math.Max(high * .2f, high * .86f - w * .55f) : 0);
                        // drawn flat with a clear edge first, so it stays smooth when turned
                        using (var flat = new Bitmap((int)w + 4, (int)h + 4, PixelFormat.Format32bppPArgb))
                        {
                            using (var f = Graphics.FromImage(flat)) using (var edge = Theme.Round(new RectangleF(0, 0, (int)w, (int)h), high * .1f))
                            {
                                Fine(f); f.TranslateTransform(2, 2);
                                if (pics[k] == null) Drawn(f, edge, KindOf(files[k]), (int)w, (int)h);
                                else
                                {
                                    float z = Math.Max(w / pics[k].Width, h / pics[k].Height);
                                    using (var t = new TextureBrush(pics[k], WrapMode.TileFlipXY)) { t.TranslateTransform((w - pics[k].Width * z) / 2, (h - pics[k].Height * z) / 2); t.ScaleTransform(z, z); f.FillPath(t, edge); }
                                }
                                if (side) using (var dark = new SolidBrush(Color.FromArgb(Theme.IsLight ? 20 : 60, 0, 0, 0))) f.FillPath(dark, edge);
                                using (var line = new Pen(Color.FromArgb(Theme.IsLight ? 60 : 190, 14, 14, 16), Math.Max(1, high * .018f))) f.DrawPath(line, edge);
                                if (!side && GalleryItem.IsVideo(files[k]) && pics[k] != null)
                                {
                                    float d = h * .42f, x = (w - d) / 2, y = (h - d) / 2;
                                    using (var br = new SolidBrush(Color.FromArgb(130, 16, 16, 18))) f.FillEllipse(br, x, y, d, d);
                                    using (var line = new Pen(Color.FromArgb(170, 255, 255, 255), Math.Max(1, high * .015f))) f.DrawEllipse(line, x, y, d, d);
                                    f.FillPolygon(Brushes.White, new[] { new PointF(x + d * .40f, y + d * .31f), new PointF(x + d * .40f, y + d * .69f), new PointF(x + d * .70f, y + d * .5f) });
                                }
                            }
                            var was = q.Save();
                            q.TranslateTransform(cx, bh / 2f + (side ? high * .02f : 0)); q.RotateTransform(turn);
                            q.DrawImage(flat, -flat.Width / 2f, -flat.Height / 2f, flat.Width, flat.Height);
                            q.Restore(was);
                        }
                    }
                }
                return b;
            });
            Kit.Image(g, all, new RectangleF((float)Math.Round(area.X + (area.Width - all.Width) / 2), (float)Math.Round(area.Y), all.Width, all.Height));
        }

        // ------------------------------------------------------------ the pieces, each drawn once per size and colour
        const int Keep = 500;
        static readonly Dictionary<string, (Bitmap b, long at)> pieces = new Dictionary<string, (Bitmap, long)>();
        static long clock;
        internal static Bitmap Kept(string key, Func<Bitmap> make)
        {
            if (pieces.TryGetValue(key, out var p)) { pieces[key] = (p.b, ++clock); return p.b; }
            if (pieces.Count >= Keep) foreach (var old in pieces.OrderBy(z => z.Value.at).Take(Keep / 4).Select(z => z.Key).ToList()) pieces.Remove(old);   // not disposed: a window may be showing it
            var b = make(); pieces[key] = (b, ++clock);
            return b;
        }
        public static int KeptForTest => pieces.Count;

        static Bitmap Piece(string name, int w, Color c, bool dim, Action<Graphics, int, int, Color> draw) =>
            Kept(name + w + "|" + c.ToArgb() + (GlassUi.Mono ? "m" : "") + (Theme.IsLight ? "l" : "") + (dim ? "d" : ""), () =>
            {
                int h = Math.Max(2, (int)Math.Round(w * (name == "back" ? Back : Front)));
                var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(b)) { Fine(g); draw(g, w, h, c); }
                return b;
            });
        internal static void Fine(Graphics g) { g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.InterpolationMode = InterpolationMode.HighQualityBicubic; }

        static void BackPiece(Graphics g, int w, int h, Color c)
        {
            bool glass = GlassUi.Mono;
            float r = Math.Max(1.5f, w * .07f), step = w * Notch, tab = w * .36f;
            Color top = glass ? Theme.Mix(Theme.Bg, Color.White, .50f) : Theme.Mix(c, Color.Black, .30f), low = glass ? Theme.Mix(Theme.Bg, Color.White, .34f) : Theme.Mix(c, Color.Black, .42f);
            using (var p = new GraphicsPath())
            {
                p.AddArc(0, 0, 2 * r, 2 * r, 180, 90);
                p.AddLine(r, 0, tab - r * .4f, 0);
                p.AddBezier(tab, 0, tab + step * .8f, 0, tab + step * .5f, step, tab + step * 1.5f, step);   // the tab runs down to the edge in a soft curve
                p.AddArc(w - 2 * r, step, 2 * r, 2 * r, 270, 90);
                p.AddArc(w - 2 * r, h - 2 * r, 2 * r, 2 * r, 0, 90);
                p.AddArc(0, h - 2 * r, 2 * r, 2 * r, 90, 90);
                p.CloseFigure();
                using (var br = new LinearGradientBrush(new RectangleF(0, -1, w, h + 2), top, low, 90f)) g.FillPath(br, p);
            }
        }

        static void FrontPiece(Graphics g, int w, int h, Color c)
        {
            bool glass = GlassUi.Mono;
            float r = Math.Max(1.5f, w * .07f);
            Color top = glass ? Theme.Mix(Theme.Bg, Color.White, .90f) : Theme.Mix(c, Color.White, .10f), low = glass ? Theme.Mix(Theme.Bg, Color.White, .68f) : Theme.Mix(c, Color.Black, .10f);
            using (var p = Theme.Round(new RectangleF(0, 0, w, h), r))
            using (var br = new LinearGradientBrush(new RectangleF(0, -1, w, h + 2), top, low, 90f))
            {
                g.FillPath(br, p);
                // light along its upper edge
                float line = Math.Max(1, w * .012f);
                g.SetClip(p);
                using (var pen = new Pen(Color.FromArgb(glass ? 255 : 110, Color.White), line)) g.DrawPath(pen, Lip(w, h, r, line / 2));
                g.ResetClip();
            }
        }
        static GraphicsPath Lip(int w, int h, float r, float d)
        {
            var p = new GraphicsPath();
            p.AddArc(d, d, 2 * r, 2 * r, 200, 70);
            p.AddArc(w - 2 * r - d, d, 2 * r, 2 * r, 270, 70);
            return p;
        }

        // ------------------------------------------------------------ a file sticking out
        // over: how much of the turned picture lies above the page's own upper edge at its middle
        static Bitmap Page(string file, int w, int h, float turn, Action redraw, bool dim, out float over)
        {
            string kind = KindOf(file);
            Bitmap pic = CanShow(file) && w >= 9 ? RowThumbs.Get(file, -Sized(w), redraw) : null;
            double a = Math.Abs(turn) * Math.PI / 180;
            int bw = (int)Math.Ceiling(w * Math.Cos(a) + h * Math.Sin(a)) + 4, bh = (int)Math.Ceiling(h * Math.Cos(a) + w * Math.Sin(a)) + 4;
            over = (bh - h) / 2f;
            string key = (pic == null ? "drawn " + kind : "pic " + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(pic) + " " + file) + "|" + w + "|" + h + "|" + turn + (dim ? "d" : "");
            return Kept(key, () =>
            {
                var b = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
                using (var flat = new Bitmap(w + 2, h + 2, PixelFormat.Format32bppPArgb))   // a clear edge round it, so it stays smooth when turned
                {
                    using (var g = Graphics.FromImage(flat))
                    {
                        Fine(g); g.TranslateTransform(1, 1);
                        using (var p = Theme.Round(new RectangleF(0, 0, w, h), Math.Max(1, w * .09f)))
                        {
                            if (pic != null)
                            {
                                // as wide as the page and from its top, where a PDF has its title; a wide picture fills what can be seen of it
                                float seen = w * .92f, k = Math.Max(w / (float)pic.Width, seen / pic.Height), pw = pic.Width * k, ph = pic.Height * k;
                                using (var t = new TextureBrush(pic, WrapMode.TileFlipXY))
                                {
                                    t.TranslateTransform((w - pw) / 2, 0); t.ScaleTransform(k, k);
                                    g.FillPath(t, p);
                                }
                            }
                            else Drawn(g, p, kind, w, h);
                            using (var pen = new Pen(Color.FromArgb(70, 0, 0, 0), 1)) g.DrawPath(pen, p);
                            if (dim) using (var br = new SolidBrush(Color.FromArgb(120, Theme.Card))) g.FillPath(br, p);
                        }
                    }
                    using (var g = Graphics.FromImage(b))
                    {
                        Fine(g);
                        g.TranslateTransform(bw / 2f, bh / 2f); g.RotateTransform(turn);
                        g.DrawImage(flat, -flat.Width / 2f, -flat.Height / 2f, flat.Width, flat.Height);
                    }
                }
                return b;
            });
        }
        static int Sized(int w) => w <= 40 ? 64 : w <= 90 ? 128 : 220;   // a few sizes, so zooming doesn't make every picture again
        static bool CanShow(string f) => GalleryItem.IsPicture(f) || GalleryItem.IsVideo(f) || f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

        static readonly HashSet<string> code = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".java", ".py", ".cs", ".js", ".ts", ".c", ".cpp", ".h", ".html", ".css", ".json", ".xml", ".ipynb", ".sql", ".sh", ".ps1", ".bat", ".go", ".rs", ".php", ".kt", ".class", ".jar", ".lua", ".yml", ".yaml" };
        static readonly HashSet<string> slides = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".ppt", ".pptx", ".pps", ".ppsx", ".key", ".odp" };
        static readonly HashSet<string> sheets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".xls", ".xlsx", ".csv", ".ods", ".tsv" };
        static string KindOf(string file)
        {
            string x = Path.GetExtension(file) ?? "";
            if (GalleryItem.IsPicture(file)) return "picture";
            if (GalleryItem.IsVideo(file)) return "video";
            if (Classifier.AudioExt.Contains(x)) return "song";
            if (code.Contains(x)) return "code";
            if (slides.Contains(x)) return "slide";
            if (sheets.Contains(x)) return "sheet";
            if (Unpack.IsArchive(file)) return "zip";
            return x.Equals(".exe", StringComparison.OrdinalIgnoreCase) || x.Equals(".msi", StringComparison.OrdinalIgnoreCase) ? "app" : "words";
        }

        static void Drawn(Graphics g, GraphicsPath p, string kind, int w, int h)
        {
            void Back(Color a, Color b) { using (var br = new LinearGradientBrush(new RectangleF(0, -1, w, w * .95f), a, b, 90f) { WrapMode = WrapMode.TileFlipXY }) g.FillPath(br, p); }
            void Bar(double x, double y, double wide, double high, Color c)
            {
                var r = new RectangleF((float)(x * w), (float)(y * w), (float)(wide * w), Math.Max(1, (float)(high * w)));
                using (var br = new SolidBrush(c)) using (var q = Theme.Round(r, r.Height / 2)) g.FillPath(br, q);
            }
            void Disc(double cx, double cy, double rad, Color c) { using (var br = new SolidBrush(c)) g.FillEllipse(br, (float)((cx - rad) * w), (float)((cy - rad) * w), (float)(2 * rad * w), (float)(2 * rad * w)); }
            void Shape(Color c, params double[] xy) { using (var br = new SolidBrush(c)) g.FillPolygon(br, Enumerable.Range(0, xy.Length / 2).Select(i => new PointF((float)(xy[2 * i] * w), (float)(xy[2 * i + 1] * w))).ToArray()); }
            Color C(int v) => Kit.Rgb(v);
            switch (kind)
            {
                case "picture":
                    Back(C(0xF0B07A), C(0xB5706A)); Disc(.68, .30, .14, C(0xFFF0CC));
                    g.SetClip(p); Shape(C(0x37284F), -.1, .95, .30, .48, .52, .74, .68, .60, 1.1, 1.0, 1.1, 1.7, -.1, 1.7); g.ResetClip(); break;
                case "video":
                    Back(C(0x2A3350), C(0x171B2C)); Disc(.5, .42, .24, Color.FromArgb(60, 255, 255, 255)); Shape(Color.White, .43, .30, .43, .54, .63, .42); break;
                case "song":
                    Back(C(0x6B58C4), C(0x46379A)); Bar(.42, .20, .07, .46, Color.White); Bar(.42, .20, .28, .10, Color.White); Disc(.38, .64, .11, Color.White); break;
                case "code":
                    Back(C(0x1F2A3A), C(0x161D29));
                    Bar(.14, .16, .34, .06, C(0xE8806A)); Bar(.24, .32, .24, .06, C(0x8FC7F5)); Bar(.54, .32, .30, .06, C(0x86C98B));
                    Bar(.24, .48, .44, .06, C(0x8FC7F5)); Bar(.14, .64, .28, .06, C(0xE8806A)); break;
                case "slide":
                    Back(C(0x2B4C8C), C(0x223B70)); Bar(.14, .18, .58, .10, Color.White); Bar(.14, .40, .26, .05, C(0x9DB9EC)); Bar(.14, .54, .20, .05, C(0x9DB9EC)); Disc(.66, .60, .18, C(0x7DA2F0)); break;
                case "sheet":
                    Back(C(0xF4F7F3), C(0xE6EDE5)); Bar(.12, .14, .76, .13, C(0x3F9B62));
                    for (int row = 0; row < 3; row++) for (int col = 0; col < 3; col++) Bar(.12 + col * .27, .38 + row * .16, .20, .06, C(0xA9BBAA)); break;
                case "zip":
                    Back(C(0xD9AC4C), C(0xB78A2C));
                    for (int k = 0; k < 5; k++) Bar(k % 2 == 0 ? .38 : .52, .08 + k * .12, .12, .07, C(0x5C4310)); Bar(.40, .70, .22, .20, C(0x5C4310)); break;
                case "app":
                    Back(C(0x3F92DE), C(0x2A6CB4)); Bar(.46, .18, .09, .34, Color.White); Shape(Color.White, .32, .44, .69, .44, .505, .64); Bar(.28, .72, .45, .08, Color.White); break;
                default:
                    Back(C(0xF6F2EC), C(0xE9E4DC)); Bar(.14, .15, .50, .10, C(0x55504A));
                    foreach (var (y, wide) in new[] { (.36, .72), (.50, .56), (.64, .72), (.78, .40) }) Bar(.14, y, wide, .05, C(0xB9B2A8)); break;
            }
        }
    }

    // What sticks out of a folder that no listing has looked in (a starred one, a card, a row): read in the background, kept
    // for a while and looked at again when it is painted after that. Names only: no file is opened.
    static class FolderPeek
    {
        sealed class Seen { public List<string> Files; public DateTime At; public bool Busy; }
        static readonly ConcurrentDictionary<string, Seen> seen = new ConcurrentDictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);
        static readonly SemaphoreSlim two = new SemaphoreSlim(2);
        static readonly TimeSpan Fresh = TimeSpan.FromSeconds(20);
        public static bool InlineForTest;

        public static List<string> Get(string dir, Action ready)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            if (seen.Count > 600) seen.Clear();
            var s = seen.GetOrAdd(dir, _ => new Seen());
            lock (s)
            {
                if (s.Busy || DateTime.UtcNow - s.At < Fresh) return s.Files;
                s.Busy = true;
            }
            if (InlineForTest) { Look(dir, s, null); return s.Files; }
            Task.Run(() => { two.Wait(); try { Look(dir, s, ready); } finally { two.Release(); } });
            return s.Files;
        }

        static void Look(string dir, Seen s, Action ready)
        {
            List<string> now = null;
            try { var d = new DirectoryInfo(dir); if (d.Exists) now = FolderListing.Newest(d, CancellationToken.None); } catch (Exception hid) { Log.Hidden(hid); }
            bool other;
            lock (s) { other = !(s.Files ?? new List<string>()).SequenceEqual(now ?? new List<string>()); s.Files = now; s.At = DateTime.UtcNow; s.Busy = false; }
            if (other) try { ready?.Invoke(); } catch (Exception hid) { Log.Hidden(hid); }
        }
        public static void Forget() => seen.Clear();
    }
}
