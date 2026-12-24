using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Refill
{
    // A skin picture ready to draw: premultiplied pixels, halved copies for drawing it small without shimmer.
    sealed class MixSprite
    {
        public int W, H;
        public int[] Px;            // premultiplied ARGB
        public float Density = 1;   // 2 for @2x pictures: size in skin pixels = W / Density
        MixSprite half;

        public float SdW => W / Density;
        public float SdH => H / Density;
        // osu! hides an element with a tiny or fully clear picture
        public bool Blank => W <= 1 && H <= 1;

        public MixSprite(int w, int h, float density = 1) { W = w; H = h; Px = new int[w * h]; Density = density; }

        public static MixSprite From(Bitmap b, float density)
        {
            var s = new MixSprite(b.Width, b.Height, density);
            var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { for (int y = 0; y < b.Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, s.Px, y * b.Width, b.Width); }
            finally { b.UnlockBits(data); }
            for (int i = 0; i < s.Px.Length; i++) s.Px[i] = Premultiply(s.Px[i]);
            return s;
        }

        public static MixSprite Load(byte[] bytes, float density)
        {
            using (var ms = new MemoryStream(bytes))
            using (var img = Image.FromStream(ms))
            {
                if ((long)img.Width * img.Height > 4096L * 4096) return null;
                using (var b = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(b)) g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height));
                    return From(b, density);
                }
            }
        }

        static int Premultiply(int c)
        {
            int a = (c >> 24) & 255;
            if (a == 255) return c;
            if (a == 0) return 0;
            int r = ((c >> 16) & 255) * a / 255, g = ((c >> 8) & 255) * a / 255, b = (c & 255) * a / 255;
            return (a << 24) | (r << 16) | (g << 8) | b;
        }

        // the next halving (2x2 average), made once
        public MixSprite Half
        {
            get
            {
                if (half != null) return half;
                var h = new MixSprite(Math.Max(1, (W + 1) / 2), Math.Max(1, (H + 1) / 2), Density / 2);
                for (int y = 0; y < h.H; y++)
                    for (int x = 0; x < h.W; x++)
                    {
                        int x0 = x * 2, x1 = Math.Min(W - 1, x0 + 1), y0 = y * 2, y1 = Math.Min(H - 1, y0 + 1);
                        int a = Px[y0 * W + x0], b = Px[y0 * W + x1], c = Px[y1 * W + x0], d = Px[y1 * W + x1];
                        int Avg(int sh) => (((a >> sh) & 255) + ((b >> sh) & 255) + ((c >> sh) & 255) + ((d >> sh) & 255) + 2) >> 2;
                        h.Px[y * h.W + x] = (Avg(24) << 24) | (Avg(16) << 16) | (Avg(8) << 8) | Avg(0);
                    }
                return half = h;
            }
        }
    }

    // The play area's picture, drawn in memory: alpha, additive and tinted drawing with rotation, which GDI+ lacks
    // (osu! tints with multiply and draws trails and lighting additively).
    sealed class MixCanvas
    {
        public int W, H;
        public int[] Px;
        public MixCanvas(int w, int h) { W = Math.Max(1, w); H = Math.Max(1, h); Px = new int[W * H]; }

        public void Clear(Color c)
        {
            int v = c.ToArgb() | unchecked((int)0xFF000000);
            for (int i = 0; i < Px.Length; i++) Px[i] = v;
        }

        public Color At(int x, int y) => Color.FromArgb(Px[y * W + x]);

        // cx, cy: where the picture's centre (or top left) goes. scale: screen pixels per skin pixel.
        public void Draw(MixSprite s, float cx, float cy, float scale, float alpha = 1, float angle = 0, bool additive = false,
            Color? tint = null, bool topLeft = false, float scaleY = -1, bool flipX = false, float clipRight = float.MaxValue, float clipTop = 0)
        {
            if (s == null || s.Blank || alpha <= .004f || scale <= 0) return;
            if (scaleY < 0) scaleY = scale;
            float px = scale / s.Density, py = scaleY / s.Density;      // screen pixels per picture pixel
            while (px < .55f && py < .55f && s.W > 2 && s.H > 2) { s = s.Half; px = scale / s.Density; py = scaleY / s.Density; }
            float w = s.W * px, h = s.H * py;
            if (topLeft) { cx += w / 2; cy += h / 2; }
            float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
            float bw = (Math.Abs(cos) * w + Math.Abs(sin) * h) / 2, bh = (Math.Abs(sin) * w + Math.Abs(cos) * h) / 2;
            int x0 = Math.Max(0, (int)Math.Floor(cx - bw)), x1 = Math.Min(W, (int)Math.Ceiling(Math.Min(cx + bw, clipRight)));
            int y0 = Math.Max(0, (int)Math.Floor(Math.Max(cy - bh, clipTop))), y1 = Math.Min(H, (int)Math.Ceiling(cy + bh));
            if (x0 >= x1 || y0 >= y1) return;

            // screen to picture, 16.16 fixed point
            float fx = (flipX ? -1 : 1) / px, fy = 1 / py;
            int dux = (int)(cos * fx * 65536), dvx = (int)(-sin * fy * 65536);
            int al = (int)(Math.Min(1, alpha) * 256);
            int tr = 256, tg = 256, tb = 256;
            if (tint is Color t) { tr = t.R + (t.R >> 7); tg = t.G + (t.G >> 7); tb = t.B + (t.B >> 7); }
            var src = s.Px;
            int sw = s.W, sh = s.H;

            for (int y = y0; y < y1; y++)
            {
                float dx = x0 + .5f - cx, dy = y + .5f - cy;
                int u = (int)(((cos * dx + sin * dy) * fx + s.W / 2f - .5f) * 65536);
                int v = (int)(((-sin * dx + cos * dy) * fy + s.H / 2f - .5f) * 65536);
                int row = y * W;
                for (int x = x0; x < x1; x++, u += dux, v += dvx)
                {
                    int iu = u >> 16, iv = v >> 16;
                    if (iu < -1 || iv < -1 || iu >= sw || iv >= sh) continue;
                    int wu = (u >> 8) & 255, wv = (v >> 8) & 255;
                    int a00 = iu >= 0 && iv >= 0 ? src[iv * sw + iu] : 0;
                    int a10 = iu + 1 < sw && iv >= 0 ? src[iv * sw + iu + 1] : 0;
                    int a01 = iu >= 0 && iv + 1 < sh ? src[(iv + 1) * sw + iu] : 0;
                    int a11 = iu + 1 < sw && iv + 1 < sh ? src[(iv + 1) * sw + iu + 1] : 0;
                    if ((a00 | a10 | a01 | a11) == 0) continue;
                    int k00 = (256 - wu) * (256 - wv), k10 = wu * (256 - wv), k01 = (256 - wu) * wv, k11 = wu * wv;
                    int sa = (int)((((uint)a00 >> 24) * (long)k00 + ((uint)a10 >> 24) * (long)k10 + ((uint)a01 >> 24) * (long)k01 + ((uint)a11 >> 24) * (long)k11) >> 16);
                    int sr = (((a00 >> 16) & 255) * k00 + ((a10 >> 16) & 255) * k10 + ((a01 >> 16) & 255) * k01 + ((a11 >> 16) & 255) * k11) >> 16;
                    int sg = (((a00 >> 8) & 255) * k00 + ((a10 >> 8) & 255) * k10 + ((a01 >> 8) & 255) * k01 + ((a11 >> 8) & 255) * k11) >> 16;
                    int sb = ((a00 & 255) * k00 + (a10 & 255) * k10 + (a01 & 255) * k01 + (a11 & 255) * k11) >> 16;
                    sa = (sa * al) >> 8; sr = (((sr * tr) >> 8) * al) >> 8; sg = (((sg * tg) >> 8) * al) >> 8; sb = (((sb * tb) >> 8) * al) >> 8;
                    int d = Px[row + x];
                    int dr = (d >> 16) & 255, dg = (d >> 8) & 255, db = d & 255;
                    if (additive) { dr += sr; dg += sg; db += sb; }
                    else
                    {
                        int keep = 256 - sa - (sa >> 7);
                        dr = sr + ((dr * keep) >> 8); dg = sg + ((dg * keep) >> 8); db = sb + ((db * keep) >> 8);
                    }
                    if (dr > 255) dr = 255;
                    if (dg > 255) dg = 255;
                    if (db > 255) db = 255;
                    Px[row + x] = unchecked((int)0xFF000000) | (dr << 16) | (dg << 8) | db;
                }
            }
        }

        // a solid rectangle with alpha
        public void Fill(int x, int y, int w, int h, Color c)
        {
            int a = c.A + (c.A >> 7), keep = 256 - a;
            for (int j = Math.Max(0, y); j < Math.Min(H, y + h); j++)
                for (int i = Math.Max(0, x); i < Math.Min(W, x + w); i++)
                {
                    int d = Px[j * W + i];
                    Px[j * W + i] = unchecked((int)0xFF000000) | (((c.R * a + ((d >> 16) & 255) * keep) >> 8) << 16)
                        | (((c.G * a + ((d >> 8) & 255) * keep) >> 8) << 8) | ((c.B * a + (d & 255) * keep) >> 8);
                }
        }

        // rounded corners: what is outside the curve takes the page's colour
        public void Round(int radius, Color outside)
        {
            int r = Math.Min(radius, Math.Min(W, H) / 2), v = outside.ToArgb() | unchecked((int)0xFF000000);
            for (int y = 0; y < r; y++)
                for (int x = 0; x < r; x++)
                {
                    float dx = r - x - .5f, dy = r - y - .5f;
                    if (dx * dx + dy * dy <= r * r) continue;
                    Px[y * W + x] = Px[y * W + W - 1 - x] = Px[(H - 1 - y) * W + x] = Px[(H - 1 - y) * W + W - 1 - x] = v;
                }
        }

        // the picture as a bitmap for painting on screen
        public void CopyTo(Bitmap b)
        {
            var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try { for (int y = 0; y < Math.Min(H, b.Height); y++) Marshal.Copy(Px, y * W, data.Scan0 + y * data.Stride, Math.Min(W, b.Width)); }
            finally { b.UnlockBits(data); }
        }
    }
}
