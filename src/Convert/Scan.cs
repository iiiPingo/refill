using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Refill
{
    enum ScanMode { Colour, Grey, BlackWhite }

    // Photo of a page -> a flat, clean page. Pure C#, no engine:
    // find the page (the biggest bright shape), straighten it with a perspective warp, then even out the lighting.
    static class Scan
    {
        // ---------------------------------------------------------------- pixels in and out
        static byte[] Pixels(Bitmap b, out int stride)
        {
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { stride = d.Stride; var px = new byte[d.Stride * b.Height]; Marshal.Copy(d.Scan0, px, 0, px.Length); return px; }
            finally { b.UnlockBits(d); }
        }

        static Bitmap FromPixels(byte[] px, int w, int h)
        {
            var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { for (int y = 0; y < h; y++) Marshal.Copy(px, y * w * 4, d.Scan0 + y * d.Stride, w * 4); }
            finally { b.UnlockBits(d); }
            return b;
        }

        static float[] Grey(Bitmap b, out int w, out int h)
        {
            w = b.Width; h = b.Height;
            var px = Pixels(b, out int stride);
            var g = new float[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * stride + x * 4;
                    g[y * w + x] = 0.114f * px[i] + 0.587f * px[i + 1] + 0.299f * px[i + 2];
                }
            return g;
        }

        // box blur, run three times (close to a Gaussian), radius r
        static float[] Blur(float[] src, int w, int h, int r)
        {
            var a = (float[])src.Clone();
            var tmp = new float[a.Length];
            for (int pass = 0; pass < 3; pass++)
            {
                for (int y = 0; y < h; y++)
                {
                    float sum = 0; int n = 0;
                    for (int x = -r; x <= r; x++) if (x >= 0 && x < w) { sum += a[y * w + x]; n++; }
                    for (int x = 0; x < w; x++)
                    {
                        tmp[y * w + x] = sum / n;
                        int o = x - r, i = x + r + 1;
                        if (o >= 0) { sum -= a[y * w + o]; n--; }
                        if (i < w) { sum += a[y * w + i]; n++; }
                    }
                }
                for (int x = 0; x < w; x++)
                {
                    float sum = 0; int n = 0;
                    for (int y = -r; y <= r; y++) if (y >= 0 && y < h) { sum += tmp[y * w + x]; n++; }
                    for (int y = 0; y < h; y++)
                    {
                        a[y * w + x] = sum / n;
                        int o = y - r, i = y + r + 1;
                        if (o >= 0) { sum -= tmp[o * w + x]; n--; }
                        if (i < h) { sum += tmp[i * w + x]; n++; }
                    }
                }
            }
            return a;
        }

        // ---------------------------------------------------------------- 1. find the page
        // corners in the photo's pixels: top-left, top-right, bottom-right, bottom-left. Falls back to the whole photo
        // (a little inset) when no clear page stands out; he can drag the corners either way.
        public static PointF[] FindCorners(Bitmap photo)
        {
            int W = photo.Width, H = photo.Height;
            double k = 400.0 / Math.Max(W, H);
            if (k > 1) k = 1;
            int w = Math.Max(8, (int)(W * k)), h = Math.Max(8, (int)(H * k));
            float[] g;
            using (var small = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (var gr = Graphics.FromImage(small)) { gr.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; gr.DrawImage(photo, 0, 0, w, h); }
                g = Grey(small, out w, out h);
            }
            g = Blur(g, w, h, 2);
            float t = Otsu(g);
            var mask = new bool[w * h];
            for (int i = 0; i < g.Length; i++) mask[i] = g[i] > t;
            var best = Largest(mask, w, h, out int size);
            var fallback = Inset(W, H);
            if (best == null || size < w * h * 0.12 || size > w * h * 0.985) return fallback;

            // corners: the extreme points along the two diagonals
            float sMin = float.MaxValue, sMax = float.MinValue, dMin = float.MaxValue, dMax = float.MinValue;
            Point tl = Point.Empty, br = Point.Empty, tr = Point.Empty, bl = Point.Empty;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (!best[y * w + x]) continue;
                    float s = x + y, d = x - y;
                    if (s < sMin) { sMin = s; tl = new Point(x, y); }
                    if (s > sMax) { sMax = s; br = new Point(x, y); }
                    if (d > dMax) { dMax = d; tr = new Point(x, y); }
                    if (d < dMin) { dMin = d; bl = new Point(x, y); }
                }
            var pts = new[] { tl, tr, br, bl };
            var res = new PointF[4];
            for (int i = 0; i < 4; i++) res[i] = new PointF((float)((pts[i].X + 0.5) / k), (float)((pts[i].Y + 0.5) / k));
            // a sliver or a triangle isn't a page
            if (Area(res) < W * H * 0.1) return fallback;
            return res;
        }

        static PointF[] Inset(int W, int H)
        {
            float ix = W * 0.04f, iy = H * 0.04f;
            return new[] { new PointF(ix, iy), new PointF(W - ix, iy), new PointF(W - ix, H - iy), new PointF(ix, H - iy) };
        }

        public static double Area(PointF[] q)
        {
            double a = 0;
            for (int i = 0; i < q.Length; i++) { var p = q[i]; var n = q[(i + 1) % q.Length]; a += p.X * n.Y - n.X * p.Y; }
            return Math.Abs(a) / 2;
        }

        static float Otsu(float[] g)
        {
            var hist = new int[256];
            foreach (var v in g) hist[Math.Max(0, Math.Min(255, (int)v))]++;
            long total = g.Length; double sum = 0;
            for (int i = 0; i < 256; i++) sum += i * (double)hist[i];
            double sumB = 0, best = -1; long wB = 0; int thr = 128;
            for (int i = 0; i < 256; i++)
            {
                wB += hist[i]; if (wB == 0) continue;
                long wF = total - wB; if (wF == 0) break;
                sumB += i * (double)hist[i];
                double mB = sumB / wB, mF = (sum - sumB) / wF;
                double between = (double)wB * wF * (mB - mF) * (mB - mF);
                if (between > best) { best = between; thr = i; }
            }
            return thr;
        }

        // the biggest 4-connected bright region
        static bool[] Largest(bool[] mask, int w, int h, out int bestSize)
        {
            var label = new int[w * h];
            var stack = new int[w * h];
            int next = 0, bestLabel = 0; bestSize = 0;
            for (int start = 0; start < mask.Length; start++)
            {
                if (!mask[start] || label[start] != 0) continue;
                next++;
                int sp = 0, size = 0;
                stack[sp++] = start; label[start] = next;
                while (sp > 0)
                {
                    int i = stack[--sp]; size++;
                    int x = i % w, y = i / w;
                    if (x > 0 && mask[i - 1] && label[i - 1] == 0) { label[i - 1] = next; stack[sp++] = i - 1; }
                    if (x < w - 1 && mask[i + 1] && label[i + 1] == 0) { label[i + 1] = next; stack[sp++] = i + 1; }
                    if (y > 0 && mask[i - w] && label[i - w] == 0) { label[i - w] = next; stack[sp++] = i - w; }
                    if (y < h - 1 && mask[i + w] && label[i + w] == 0) { label[i + w] = next; stack[sp++] = i + w; }
                }
                if (size > bestSize) { bestSize = size; bestLabel = next; }
            }
            if (bestLabel == 0) return null;
            var res = new bool[mask.Length];
            for (int i = 0; i < res.Length; i++) res[i] = label[i] == bestLabel;
            return res;
        }

        // ---------------------------------------------------------------- 2. straighten
        // the page as a flat rectangle; its size comes from the corner distances (no larger than maxSide)
        public static Bitmap Warp(Bitmap photo, PointF[] q, int maxSide = 3000)
        {
            double top = Dist(q[0], q[1]), bottom = Dist(q[3], q[2]), left = Dist(q[0], q[3]), right = Dist(q[1], q[2]);
            int w = (int)Math.Max(top, bottom), h = (int)Math.Max(left, right);
            double k = Math.Min(1.0, (double)maxSide / Math.Max(w, h));
            w = Math.Max(16, (int)(w * k)); h = Math.Max(16, (int)(h * k));
            // homography from the output rectangle to the photo's quad
            var m = Homography(new[] { new PointF(0, 0), new PointF(w - 1, 0), new PointF(w - 1, h - 1), new PointF(0, h - 1) }, q);
            int W = photo.Width, H = photo.Height;
            var src = Pixels(photo, out int sStride);
            var dst = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    double d = m[6] * x + m[7] * y + 1;
                    double sx = (m[0] * x + m[1] * y + m[2]) / d, sy = (m[3] * x + m[4] * y + m[5]) / d;
                    int o = (y * w + x) * 4;
                    if (sx < 0 || sy < 0 || sx > W - 1 || sy > H - 1) { dst[o] = dst[o + 1] = dst[o + 2] = 255; dst[o + 3] = 255; continue; }
                    int x0 = (int)sx, y0 = (int)sy, x1 = Math.Min(W - 1, x0 + 1), y1 = Math.Min(H - 1, y0 + 1);
                    double fx = sx - x0, fy = sy - y0;
                    for (int c = 0; c < 3; c++)
                    {
                        double a = src[y0 * sStride + x0 * 4 + c] * (1 - fx) + src[y0 * sStride + x1 * 4 + c] * fx;
                        double b = src[y1 * sStride + x0 * 4 + c] * (1 - fx) + src[y1 * sStride + x1 * 4 + c] * fx;
                        dst[o + c] = (byte)(a * (1 - fy) + b * fy + 0.5);
                    }
                    dst[o + 3] = 255;
                }
            return FromPixels(dst, w, h);
        }

        static double Dist(PointF a, PointF b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        // the 3x3 matrix (as 8 numbers, h33 = 1) that maps each from[i] onto to[i]
        public static double[] Homography(PointF[] from, PointF[] to)
        {
            var A = new double[8, 9];
            for (int i = 0; i < 4; i++)
            {
                double x = from[i].X, y = from[i].Y, u = to[i].X, v = to[i].Y;
                int r = i * 2;
                A[r, 0] = x; A[r, 1] = y; A[r, 2] = 1; A[r, 6] = -u * x; A[r, 7] = -u * y; A[r, 8] = u;
                A[r + 1, 3] = x; A[r + 1, 4] = y; A[r + 1, 5] = 1; A[r + 1, 6] = -v * x; A[r + 1, 7] = -v * y; A[r + 1, 8] = v;
            }
            for (int c = 0; c < 8; c++)   // Gauss-Jordan with partial pivoting
            {
                int piv = c;
                for (int r = c + 1; r < 8; r++) if (Math.Abs(A[r, c]) > Math.Abs(A[piv, c])) piv = r;
                for (int k = 0; k < 9; k++) { var t = A[c, k]; A[c, k] = A[piv, k]; A[piv, k] = t; }
                double p = A[c, c];
                if (Math.Abs(p) < 1e-12) throw new ConvertError("Those corners don't make a page shape.");
                for (int k = 0; k < 9; k++) A[c, k] /= p;
                for (int r = 0; r < 8; r++)
                {
                    if (r == c) continue;
                    double f = A[r, c];
                    if (f != 0) for (int k = 0; k < 9; k++) A[r, k] -= f * A[c, k];
                }
            }
            var m = new double[8];
            for (int i = 0; i < 8; i++) m[i] = A[i, 8];
            return m;
        }

        // ---------------------------------------------------------------- 3. clean up
        // shadows and uneven light go (each pixel divided by its blurred surroundings, so paper turns white), then the mode
        public static Bitmap Clean(Bitmap page, ScanMode mode)
        {
            int w = page.Width, h = page.Height;
            var px = Pixels(page, out int stride);
            var g = new float[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int i = y * stride + x * 4; g[y * w + x] = 0.114f * px[i] + 0.587f * px[i + 1] + 0.299f * px[i + 2]; }
            // background from a small copy (fast), blown up again by sampling
            int sw = Math.Max(4, w / 8), sh = Math.Max(4, h / 8);
            var small = new float[sw * sh];
            for (int y = 0; y < sh; y++) for (int x = 0; x < sw; x++) small[y * sw + x] = MaxAround(g, w, h, x * w / sw, y * h / sh, Math.Max(2, w / sw));
            small = Blur(small, sw, sh, Math.Max(2, Math.Min(sw, sh) / 16));
            var outPx = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float bg = Math.Max(40, Sample(small, sw, sh, (x + 0.5f) * sw / w - 0.5f, (y + 0.5f) * sh / h - 0.5f));
                    float k = 255f / bg;
                    int i = y * stride + x * 4, o = (y * w + x) * 4;
                    if (mode == ScanMode.Colour)
                        for (int c = 0; c < 3; c++) outPx[o + c] = Clamp(px[i + c] * k);
                    else
                    {
                        float v = g[y * w + x] * k;
                        if (mode == ScanMode.Grey) v = (v - 30) * 255f / 215f;   // a touch more contrast
                        else v = v < 170 ? 0 : 255;
                        outPx[o] = outPx[o + 1] = outPx[o + 2] = Clamp(v);
                    }
                    outPx[o + 3] = 255;
                }
            return FromPixels(outPx, w, h);
        }

        static float MaxAround(float[] g, int w, int h, int cx, int cy, int r)
        {
            // the brighter end of the neighbourhood is the paper (text is dark); 90th percentile by a cheap max of a grid
            float best = 0;
            int step = Math.Max(1, r / 4);
            for (int y = Math.Max(0, cy - r); y < Math.Min(h, cy + r); y += step)
                for (int x = Math.Max(0, cx - r); x < Math.Min(w, cx + r); x += step)
                    if (g[y * w + x] > best) best = g[y * w + x];
            return best;
        }

        static float Sample(float[] a, int w, int h, float x, float y)
        {
            x = Math.Max(0, Math.Min(w - 1, x)); y = Math.Max(0, Math.Min(h - 1, y));
            int x0 = (int)x, y0 = (int)y, x1 = Math.Min(w - 1, x0 + 1), y1 = Math.Min(h - 1, y0 + 1);
            float fx = x - x0, fy = y - y0;
            return (a[y0 * w + x0] * (1 - fx) + a[y0 * w + x1] * fx) * (1 - fy) + (a[y1 * w + x0] * (1 - fx) + a[y1 * w + x1] * fx) * fy;
        }

        static byte Clamp(float v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v + 0.5f);
    }
}
