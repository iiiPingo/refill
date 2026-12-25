using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    enum UpSize { Twice, Four, Fit4K }
    enum UpStyle { Auto, Photo, Drawing }

    // Makes a picture bigger with the Real-ESRGAN engine pack. The engine only knows "four times as big", and gives wrong
    // colours when asked for less, so it always does four times and Refill scales that down to what was asked for.
    // A big picture goes through in pieces that overlap, so neither the graphics card nor the memory has to hold all of it.
    static class Upscale
    {
        public const string PackId = "upscale";
        public const long MostPixels = 100L * 1000 * 1000;
        public const int Piece = 1200, Lap = 16;       // a piece's side and how far it reaches into the next one, in the picture's own pixels
        public const string TooBig = "That would be over 100 megapixels, too big for Refill.";
        static readonly CancellationTokenSource quit = new CancellationTokenSource();
        public static bool Busy => one.CurrentCount == 0;
        public static void StopAll() => quit.Cancel();   // Refill is closing
        static readonly SemaphoreSlim one = new SemaphoreSlim(1);   // one picture on the graphics card at a time

        public static EnginePack Pack => EnginePacks.Get(PackId);
        public static bool Ready => ExeForTest != null || EnginePacks.Ready(Pack);
        public static string ExeForTest;
        static string Exe => ExeForTest ?? EnginePacks.Find(Eng.Upscaler);

        public static string Name(UpSize z) => z == UpSize.Twice ? "2x" : z == UpSize.Four ? "4x" : "4K";
        public static string Label(UpSize z) => z == UpSize.Fit4K ? "Fit 4K" : Name(z);

        // ------------------------------------------------------------ how big it gets
        // Null: it can be done. Otherwise the reason, for the greyed row
        public static string WhyNot(Size from, UpSize z)
        {
            if (from.Width < 1 || from.Height < 1) return "Refill couldn't read that picture.";
            if (z == UpSize.Fit4K)
            {
                double f = Factor(from, z);
                if (f <= 1.0001) return "It is already 4K or bigger.";
                if (f > 16) return "It is too small to fill a 4K screen.";
            }
            var to = Target(from, z);
            return (long)to.Width * to.Height > MostPixels ? TooBig : null;
        }

        static double Factor(Size from, UpSize z)
        {
            if (z == UpSize.Twice) return 2;
            if (z == UpSize.Four) return 4;
            bool tall = from.Height > from.Width;
            return Math.Max((tall ? 2160.0 : 3840.0) / from.Width, (tall ? 3840.0 : 2160.0) / from.Height);   // the smallest that covers the screen
        }

        public static Size Target(Size from, UpSize z)
        {
            double f = Factor(from, z);
            return new Size(Math.Max(1, (int)Math.Round(from.Width * f)), Math.Max(1, (int)Math.Round(from.Height * f)));
        }

        // ------------------------------------------------------------ photo or drawing
        // A drawing is flat areas with hard edges between them and little in between; a photo has soft changes everywhere.
        // In doubt it is a photo, whose model also does drawings well.
        public static bool LooksDrawn(Bitmap b) { var (flat, soft, hard) = Steps(b); return flat >= .7 && hard >= soft * .2 && hard > .004; }
        static (double flat, double soft, double hard) Steps(Bitmap b)
        {
            Bitmap small = b.Width > 1200 || b.Height > 1200 ? ImageIo.Fit(b, 900) : b;
            try
            {
                var px = Pixels(small, new Rectangle(0, 0, small.Width, small.Height), out int w, out int h);
                long flat = 0, soft = 0, hard = 0;
                for (int y = 1; y < h; y++)
                    for (int x = 1; x < w; x++)
                    {
                        int c = px[y * w + x];
                        if ((c >> 24 & 255) < 128) continue;
                        int d = Math.Max(Apart(c, px[y * w + x - 1]), Apart(c, px[(y - 1) * w + x]));
                        if (d <= 8) flat++; else if (d <= 48) soft++; else hard++;
                    }
                double all = Math.Max(1, flat + soft + hard);
                return (flat / all, soft / all, hard / all);
            }
            finally { if (small != b) small.Dispose(); }
        }
        static int Apart(int a, int b) => (b >> 24 & 255) < 128 ? 255 : Math.Max(Math.Abs((a & 255) - (b & 255)), Math.Max(Math.Abs((a >> 8 & 255) - (b >> 8 & 255)), Math.Abs((a >> 16 & 255) - (b >> 16 & 255))));

        // ------------------------------------------------------------ the graphics card
        static int card = -1;
        // the strong one of two. The engine lists them when it is asked for one that isn't there
        public static int PickCard(string said)
        {
            int best = 0, bestScore = -1;
            foreach (Match m in Regex.Matches(said ?? "", @"^\[(\d+) ([^\]]+)\]", RegexOptions.Multiline))
            {
                int id = int.Parse(m.Groups[1].Value); string n = m.Groups[2].Value.ToLowerInvariant();
                int score = n.Contains("nvidia") || n.Contains("geforce") ? 5 : Regex.IsMatch(n, @"radeon.*\b(rx|pro)\b") ? 5 : Regex.IsMatch(n, @"\barc\b.*\b[ab]\d{3}") ? 4
                    : n.Contains("radeon") ? 2 : n.Contains("intel") || n.Contains("iris") ? 1 : n.Contains("llvmpipe") || n.Contains("swiftshader") || n.Contains("basic") ? 0 : 2;
                if (score > bestScore) { bestScore = score; best = id; }
            }
            return best;
        }
        static int Card(string dir, CancellationToken ct)
        {
            if (card >= 0) return card;
            string dot = Path.Combine(dir, "dot.png");
            using (var b = new Bitmap(8, 8, PixelFormat.Format24bppRgb)) b.Save(dot, ImageFormat.Png);
            var r = Proc.Run(Exe, "-i " + Q(dot) + " -o " + Q(Path.Combine(dir, "dot2.png")) + " -g 99", ct, null, 60000);
            if (!Regex.IsMatch(r.Err ?? "", @"^\[\d+ ", RegexOptions.Multiline)) return 0;
            return card = PickCard(r.Err);
        }
        static string Q(string s) => EnginePacks.Q(s);

        // ------------------------------------------------------------ the work
        // The bigger picture, upright, 32 bits. progress: 0 to 1. `from` stays the caller's
        public static Bitmap Run(Bitmap from, UpSize z, UpStyle style, Action<double> progress, CancellationToken ct)
        {
            string why = WhyNot(from.Size, z);
            if (why != null) throw new ConvertError(why);
            string dir = Path.Combine(Path.GetTempPath(), "Refill-up-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            using (var both = CancellationTokenSource.CreateLinkedTokenSource(ct, quit.Token)) return Run(from, z, style, progress, dir, both.Token);
        }
        static Bitmap Run(Bitmap from, UpSize z, UpStyle style, Action<double> progress, string dir, CancellationToken ct)
        {
            one.Wait(ct);
            try
            {
                Directory.CreateDirectory(dir);
                bool drawn = style == UpStyle.Drawing || style == UpStyle.Auto && LooksDrawn(from);
                var to = Target(from.Size, z);
                bool twice = to.Width > from.Width * 4 + 2 || to.Height > from.Height * 4 + 2;
                bool clear = SeeThrough(from);
                // how much work each part is, in pixels that go through the engine
                var mid = twice ? new Size((to.Width + 3) / 4, (to.Height + 3) / 4) : from.Size;
                double first = (double)from.Width * from.Height, second = twice ? (double)mid.Width * mid.Height : 0, all = (first + second) * (clear ? 2 : 1), done = 0;
                Action<double, double> tell = (at, size) => progress?.Invoke(Math.Min(1, (done + at * size) / all));

                Bitmap Through(Bitmap src, bool art)
                {
                    Bitmap a = null;
                    try
                    {
                        a = Pass(src, twice ? mid : to, art, dir, f => tell(f, first), ct); done += first;
                        if (!twice) return a;
                        var b = Pass(a, to, art, dir, f => tell(f, second), ct); done += second;
                        a.Dispose(); return b;
                    }
                    catch { a?.Dispose(); throw; }
                }

                if (!clear) return Through(from, drawn);
                // the colours and the see-through part go separately: together the engine leaves jagged, dark edges
                Bitmap colour = null, mask = null;
                try
                {
                    using (var solid = Solid(from)) colour = Through(solid, drawn);
                    using (var grey = Mask(from)) mask = Through(grey, true);
                    Join(colour, mask);
                    var made = colour; colour = null; return made;
                }
                finally { colour?.Dispose(); mask?.Dispose(); }
            }
            finally
            {
                one.Release();
                for (int i = 0; i < 10 && Directory.Exists(dir); i++)   // the stopped engine may hold its file a moment longer
                    try { Directory.Delete(dir, true); } catch (Exception hid) { Log.Hidden(hid); Thread.Sleep(150); }
            }
        }

        // once through the engine, at most four times as big
        static Bitmap Pass(Bitmap src, Size to, bool drawn, string dir, Action<double> progress, CancellationToken ct)
        {
            var made = new Bitmap(to.Width, to.Height, PixelFormat.Format32bppArgb);
            try
            {
                made.SetResolution(96, 96);
                var xs = Cuts(src.Width); var ys = Cuts(src.Height);
                double all = (double)src.Width * src.Height, done = 0;
                for (int j = 0; j + 1 < ys.Count; j++)
                    for (int i = 0; i + 1 < xs.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var core = Rectangle.FromLTRB(xs[i], ys[j], xs[i + 1], ys[j + 1]);
                        var with = Rectangle.Intersect(Rectangle.Inflate(core, Lap, Lap), new Rectangle(0, 0, src.Width, src.Height));
                        double size = (double)core.Width * core.Height;
                        using (var big = Engine(src, with, drawn, dir, f => progress(Math.Min(1, (done + f * size) / all)), ct))
                        {
                            var there = Rectangle.FromLTRB((int)Math.Round((double)core.X * to.Width / src.Width), (int)Math.Round((double)core.Y * to.Height / src.Height),
                                (int)Math.Round((double)core.Right * to.Width / src.Width), (int)Math.Round((double)core.Bottom * to.Height / src.Height));
                            Shrink(big, with.X * 4, with.Y * 4, src.Width * 4.0 / to.Width, src.Height * 4.0 / to.Height, made, there, ct);
                        }
                        done += size; progress(done / all);
                    }
                return made;
            }
            catch { made.Dispose(); throw; }
        }

        static List<int> Cuts(int n)
        {
            int parts = Math.Max(1, (n + Piece - 1) / Piece);
            return Enumerable.Range(0, parts + 1).Select(i => (int)((long)n * i / parts)).ToList();
        }

        const string OldCard = "This PC's graphics card can't run the upscaler. Updating the graphics driver may help.";
        const string NoRoom = "The graphics card ran out of memory. Close a game or video app, then try again.";
        const string NoPicture = "The graphics card didn't give a good picture. Updating the graphics driver may help.";

        // one piece, four times as big. A bad picture or an error gets one more go with small tiles
        static Bitmap Engine(Bitmap src, Rectangle part, bool drawn, string dir, Action<double> progress, CancellationToken ct)
        {
            string a = Path.Combine(dir, "in.png"), b = Path.Combine(dir, "out.png");
            Bitmap piece = src.Clone(part, PixelFormat.Format24bppRgb);
            try
            {
                // the engine wants a little room; a tiny picture is fine as it is, a one pixel line is not
                piece.Save(a, ImageFormat.Png);
                int gpu = Card(dir, ct);
                string why = null;
                for (int go = 0; go < 2; go++)
                {
                    ct.ThrowIfCancellationRequested();
                    File.Delete(b);
                    Proc.Result r;
                    try
                    {
                        r = Proc.Run(Exe, "-i " + Q(a) + " -o " + Q(b) + " -s 4 -g " + gpu + " -n " + (drawn ? "realesrgan-x4plus-anime" : "realesrgan-x4plus") + (go == 1 ? " -t 64 -j 1:1:1" : ""), ct,
                            line =>
                            {
                                var m = Regex.Match(line, @"^\s*(\d+(?:[.,]\d+)?)%");
                                if (m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) progress(v / 100);
                            }, 3 * 3600000);
                    }
                    catch (ConvertError ex) { Log.Write("upscale: " + ex.Message); why = ex.Message; continue; }
                    ct.ThrowIfCancellationRequested();
                    if (File.Exists(b))
                        try
                        {
                            var big = ImageIo.Load(b);
                            if (big.Width == part.Width * 4 && big.Height == part.Height * 4 && SameColours(piece, big)) return big;
                            big.Dispose(); why = NoPicture;
                        }
                        catch (OutOfMemoryException) { throw; }
                        catch (Exception ex) { Log.Hidden(ex); why = NoPicture; }
                    else why = Reason(r);
                    Log.Write("upscale: exit " + r.Exit + ", " + why + " " + Last(r.Err));
                    card = -1;
                }
                throw new ConvertError(why);
            }
            finally { piece.Dispose(); }
        }

        public static string Reason(Proc.Result r)
        {
            string e = (r.Err ?? "").ToLowerInvariant();
            if (e.Contains("vkallocatememory") || e.Contains("vkcreatebuffer") || e.Contains("out of memory") || e.Contains("out_of_device_memory")) return NoRoom;
            if (e.Contains("vkqueuesubmit") || e.Contains("vkwaitforfences")) return NoPicture;
            return OldCard;
        }
        static string Last(string err) { var l = (err ?? "").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0 && !x.EndsWith("%")).ToList(); return l.Count == 0 ? "" : l[l.Count - 1]; }

        // some graphics cards give a black or scrambled picture and say all went well: from far away the two have to look the same
        public static bool SameColours(Bitmap a, Bitmap b)
        {
            const int N = 12;
            var x = Far(a, N); var y = Far(b, N);
            double off = 0, worst = 0;
            for (int i = 0; i < x.Length; i++) { double d = Math.Abs(x[i] - y[i]); off += d; worst = Math.Max(worst, d); }
            return off / x.Length < 14 && worst < 120;
        }
        static double[] Far(Bitmap b, int n)
        {
            var px = Pixels(b, new Rectangle(0, 0, b.Width, b.Height), out int w, out int h);
            var sum = new double[n * n * 3]; var many = new int[n * n];
            int sx = Math.Max(1, w / 400), sy = Math.Max(1, h / 400);
            for (int y = 0; y < h; y += sy) for (int x = 0; x < w; x += sx)
                {
                    int c = px[y * w + x], at = (int)((long)y * n / h) * n + (int)((long)x * n / w); many[at]++;
                    sum[at * 3] += c >> 16 & 255; sum[at * 3 + 1] += c >> 8 & 255; sum[at * 3 + 2] += c & 255;
                }
            for (int i = 0; i < sum.Length; i++) sum[i] /= Math.Max(1, many[i / 3]);
            return sum;
        }

        // ------------------------------------------------------------ pixels
        static int[] Pixels(Bitmap b, Rectangle r, out int w, out int h)
        {
            w = r.Width; h = r.Height;
            var px = new int[w * h];
            lock (b)
            {
                var d = b.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { for (int y = 0; y < h; y++) Marshal.Copy(d.Scan0 + y * d.Stride, px, y * w, w); }
                finally { b.UnlockBits(d); }
            }
            return px;
        }
        static Bitmap Make(int[] px, int w, int h)
        {
            var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            b.SetResolution(96, 96);
            var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { for (int y = 0; y < h; y++) Marshal.Copy(px, y * w, d.Scan0 + y * d.Stride, w); }
            finally { b.UnlockBits(d); }
            return b;
        }

        public static bool SeeThrough(Bitmap b)
        {
            if (!Image.IsAlphaPixelFormat(b.PixelFormat)) return false;
            var px = Pixels(b, new Rectangle(0, 0, b.Width, b.Height), out _, out _);
            return px.Any(c => (c >> 24 & 255) < 250);
        }
        static Bitmap Mask(Bitmap b)
        {
            var px = Pixels(b, new Rectangle(0, 0, b.Width, b.Height), out int w, out int h);
            for (int i = 0; i < px.Length; i++) { int a = px[i] >> 24 & 255; px[i] = unchecked((int)0xFF000000) | a << 16 | a << 8 | a; }
            return Make(px, w, h);
        }

        // no see-through part: the colours at the edge carry on outwards, so nothing dark or odd bleeds back in
        static Bitmap Solid(Bitmap b)
        {
            var px = Pixels(b, new Rectangle(0, 0, b.Width, b.Height), out int w, out int h);
            var set = new bool[px.Length]; var edge = new List<int>();
            long sr = 0, sg = 0, sb = 0, n = 0;
            for (int i = 0; i < px.Length; i++)
                if ((px[i] >> 24 & 255) >= 128) { set[i] = true; sr += px[i] >> 16 & 255; sg += px[i] >> 8 & 255; sb += px[i] & 255; n++; }
            if (n == 0)   // only faint pixels: their own colours will do
                for (int i = 0; i < px.Length; i++) if ((px[i] >> 24 & 255) > 0) { set[i] = true; sr += px[i] >> 16 & 255; sg += px[i] >> 8 & 255; sb += px[i] & 255; n++; }
            int mean = n == 0 ? 0 : (int)(sr / n) << 16 | (int)(sg / n) << 8 | (int)(sb / n);
            IEnumerable<int> Round(int i)
            {
                int x = i % w, y = i / w;
                for (int v = Math.Max(0, y - 1); v <= Math.Min(h - 1, y + 1); v++) for (int u = Math.Max(0, x - 1); u <= Math.Min(w - 1, x + 1); u++) if (u != x || v != y) yield return v * w + u;
            }
            var seen = (bool[])set.Clone();
            for (int i = 0; i < px.Length; i++) if (set[i]) foreach (int k in Round(i)) if (!seen[k]) { seen[k] = true; edge.Add(k); }
            for (int ring = 0; ring < 24 && edge.Count > 0; ring++)
            {
                var got = new int[edge.Count];
                for (int q = 0; q < edge.Count; q++)
                {
                    int r = 0, g = 0, l = 0, m = 0;
                    foreach (int k in Round(edge[q])) if (set[k]) { r += px[k] >> 16 & 255; g += px[k] >> 8 & 255; l += px[k] & 255; m++; }
                    got[q] = m == 0 ? mean : r / m << 16 | g / m << 8 | l / m;
                }
                for (int q = 0; q < edge.Count; q++) { px[edge[q]] = got[q]; set[edge[q]] = true; }
                var next = new List<int>();
                foreach (int i in edge) foreach (int k in Round(i)) if (!seen[k]) { seen[k] = true; next.Add(k); }
                edge = next;
            }
            for (int i = 0; i < px.Length; i++) px[i] = unchecked((int)0xFF000000) | (set[i] ? px[i] : mean) & 0xFFFFFF;
            return Make(px, w, h);
        }

        static unsafe void Join(Bitmap colour, Bitmap mask)
        {
            var all = new Rectangle(0, 0, colour.Width, colour.Height);
            var c = colour.LockBits(all, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            var m = mask.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < all.Height; y++)
                {
                    byte* p = (byte*)c.Scan0 + (long)y * c.Stride, q = (byte*)m.Scan0 + (long)y * m.Stride;
                    for (int x = 0; x < all.Width; x++, p += 4, q += 4) p[3] = q[1] < 6 ? (byte)0 : q[1] > 249 ? (byte)255 : q[1];   // fully clear and fully solid stay exactly that
                }
            }
            finally { colour.UnlockBits(c); mask.UnlockBits(m); }
        }

        // `there` of the finished picture out of the engine's piece, which starts at (ox, oy) of the picture four times as big.
        // fx, fy: how many of its pixels make one. Catmull-Rom, widened by that, so it stays sharp without shimmer
        static unsafe void Shrink(Bitmap big, int ox, int oy, double fx, double fy, Bitmap made, Rectangle there, CancellationToken ct)
        {
            if (there.Width < 1 || there.Height < 1) return;
            var cols = Weights(there.X, there.Width, fx, ox, big.Width); var rows = Weights(there.Y, there.Height, fy, oy, big.Height);
            var s = big.LockBits(new Rectangle(0, 0, big.Width, big.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var d = made.LockBits(there, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                long from = (long)s.Scan0, to = (long)d.Scan0; int w = there.Width;
                Parallel.For(0, there.Height, new ParallelOptions { CancellationToken = ct }, () => new float[w * 3], (y, loop, line) =>
                {
                    Array.Clear(line, 0, line.Length);
                    var row = rows[y];
                    for (int v = 0; v < row.w.Length; v++)
                    {
                        byte* p = (byte*)from + (long)(row.at + v) * s.Stride; float k = row.w[v];
                        if (k == 0) continue;
                        for (int x = 0; x < w; x++)
                        {
                            var col = cols[x]; float r = 0, g = 0, b = 0; byte* q = p + (long)col.at * 4;
                            for (int u = 0; u < col.w.Length; u++, q += 4) { float c = col.w[u]; b += c * q[0]; g += c * q[1]; r += c * q[2]; }
                            line[x * 3] += k * b; line[x * 3 + 1] += k * g; line[x * 3 + 2] += k * r;
                        }
                    }
                    byte* t = (byte*)to + (long)y * d.Stride;
                    for (int x = 0; x < w; x++, t += 4) { t[0] = Byte(line[x * 3]); t[1] = Byte(line[x * 3 + 1]); t[2] = Byte(line[x * 3 + 2]); t[3] = 255; }
                    return line;
                }, line => { });
            }
            finally { big.UnlockBits(s); made.UnlockBits(d); }
        }
        static byte Byte(float v) => v <= 0 ? (byte)0 : v >= 254.5f ? (byte)255 : (byte)(v + .5f);

        static (int at, float[] w)[] Weights(int first, int count, double f, int origin, int size)
        {
            var all = new (int, float[])[count]; double wide = Math.Max(1, f);
            for (int i = 0; i < count; i++)
            {
                double mid = (first + i + .5) * f - .5 - origin;
                int a = Math.Max(0, Math.Min(size - 1, (int)Math.Ceiling(mid - 2 * wide))), z = Math.Max(a, Math.Min(size - 1, (int)Math.Floor(mid + 2 * wide)));
                var w = new float[z - a + 1]; double sum = 0;
                for (int k = a; k <= z; k++) { double v = Cubic(Math.Abs(k - mid) / wide); w[k - a] = (float)v; sum += v; }
                if (Math.Abs(sum) < 1e-6) { w[0] = 1; sum = 1; }
                for (int k = 0; k < w.Length; k++) w[k] /= (float)sum;
                all[i] = (a, w);
            }
            return all;
        }
        static double Cubic(double x) => x < 1 ? (1.5 * x - 2.5) * x * x + 1 : x < 2 ? ((-.5 * x + 2.5) * x - 4) * x + 2 : 0;

        // ------------------------------------------------------------ a file
        // the copy is written under a hidden name first, so a stop never leaves half a picture. Returns the copy
        public static string File_(string path, UpSize z, UpStyle style, Action<double> progress, CancellationToken ct)
        {
            string dir = Path.GetDirectoryName(path), ext = Formats.Ext(path);
            ext = ext == "jpg" || ext == "jpeg" || ext == "jfif" ? "." + ext : ext == "heic" || ext == "heif" ? ".jpg" : ".png";
            string temp = Path.Combine(dir, ".refill-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var from = ImageIo.Load(path))
                using (var big = Run(from, z, style, f => progress?.Invoke(f * .97), ct))
                {
                    ct.ThrowIfCancellationRequested();
                    if (ext == ".png") big.Save(temp, ImageFormat.Png); else using (var white = ImageIo.OnWhite(big)) ImageIo.SaveJpeg(white, temp, 95);
                }
                ct.ThrowIfCancellationRequested();
                string made = Converter.Unique(Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + " (" + Name(z) + ")"), ext);
                File.Move(temp, made);
                return made;
            }
            finally { try { File.Delete(temp); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        // what went wrong, in one sentence
        public static string Explain(Exception e)
        {
            while (e is AggregateException && e.InnerException != null) e = e.InnerException;
            if (e is ConvertError) return e.Message.StartsWith("Couldn't start") ? "The upscaler couldn't start. An antivirus may be blocking it." : e.Message;
            if (e is OutOfMemoryException) return "There isn't enough memory for a picture this big. Close some apps, or pick a smaller size.";
            if (e is UnauthorizedAccessException) return "Refill isn't allowed to save in that folder.";
            if (e is FileNotFoundException || e is DirectoryNotFoundException) return "The picture isn't there any more.";
            if (e is IOException io && ((io.HResult & 0xFFFF) == 112 || (io.HResult & 0xFFFF) == 39)) return "The disk is full. Free some space, then try again.";
            return "Refill couldn't upscale that picture.";
        }

        public static void ForgetCardForTest() => card = -1;
    }
}
