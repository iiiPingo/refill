using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // Words the app's own font has no letters for (Japanese, Arabic, emoji). Only Windows' older text drawing finds another font for
    // them, and at small sizes it takes that font's tiny pixel letters, which have hard steps, and knows nothing of a see-through
    // picture. So they are drawn four times as big, where the real outlines are used, and brought down: smooth on anything.
    static class SoftText
    {
        const int Times = 4;
        [ThreadStatic] static Dictionary<(string, float, FontStyle, GraphicsUnit), Font> bigs;
        static Font Big(Font f)
        {
            if (bigs == null) bigs = new Dictionary<(string, float, FontStyle, GraphicsUnit), Font>();
            var key = (f.Name, f.Size, f.Style, f.Unit);
            return bigs.TryGetValue(key, out var b) ? b : bigs[key] = new Font(f.FontFamily, f.Size * Times, f.Style, f.Unit);
        }
        const TextFormatFlags Cuts = TextFormatFlags.EndEllipsis | TextFormatFlags.WordEllipsis | TextFormatFlags.PathEllipsis;
        const TextFormatFlags Places = TextFormatFlags.HorizontalCenter | TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.Bottom;

        // the room a line needs, asked whole (never already cut)
        public static Size Size(string t, Font f, TextFormatFlags flags)
        {
            var z = TextRenderer.MeasureText(t, Big(f), System.Drawing.Size.Empty, flags & ~Cuts);
            return new Size((z.Width + Times - 1) / Times, (z.Height + Times - 1) / Times);
        }

        // white letters on black, in r of a 32 bit picture nothing else is drawing on
        public static void White(Bitmap b, string t, Font f, Rectangle r, TextFormatFlags flags)
        {
            r.Intersect(new Rectangle(0, 0, b.Width, b.Height));
            if (r.Width < 1 || r.Height < 1) return;
            using (var big = new Bitmap(r.Width * Times, r.Height * Times, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(big))
                {
                    g.Clear(Color.Black);
                    TextRenderer.DrawText(g, t, Big(f), new Rectangle(0, 0, big.Width, big.Height), Color.White, Color.Black, flags & ~TextFormatFlags.PreserveGraphicsClipping);
                }
                var from = big.LockBits(new Rectangle(0, 0, big.Width, big.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                var into = b.LockBits(r, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    int[] row = new int[big.Width], sum = new int[r.Width];
                    for (int y = 0; y < r.Height; y++)
                    {
                        Array.Clear(sum, 0, sum.Length);
                        for (int k = 0; k < Times; k++)
                        {
                            Marshal.Copy(from.Scan0 + (y * Times + k) * from.Stride, row, 0, row.Length);
                            for (int x = 0; x < row.Length; x++) { int v = row[x]; sum[x / Times] += (v & 255) + (v >> 8 & 255) + (v >> 16 & 255); }
                        }
                        for (int x = 0; x < sum.Length; x++) { int m = sum[x] / (3 * Times * Times); sum[x] = m << 16 | m << 8 | m; }
                        Marshal.Copy(sum, 0, into.Scan0 + y * into.Stride, sum.Length);
                    }
                }
                finally { big.UnlockBits(from); b.UnlockBits(into); }
            }
        }

        // without the glass: the same letters, laid on whatever is there. A line is kept, since it is painted again and again
        [ThreadStatic] static Dictionary<(string, string, float, FontStyle, int, int, TextFormatFlags, int), Bitmap> kept;
        public static void Draw(Graphics g, string t, Font f, Rectangle r, Color c, TextFormatFlags flags)
        {
            if (string.IsNullOrEmpty(t) || r.Width < 1 || r.Height < 1 || c.A == 0) return;
            f = Ux.For(t, f);
            bool block = (flags & TextFormatFlags.WordBreak) != 0;
            var z = block ? r.Size : Size(t, f, flags);
            int w = Math.Min(z.Width, (flags & Cuts) != 0 ? r.Width : 4000), h = Math.Min(z.Height, 2000);
            if (w < 1 || h < 1) return;
            if (kept == null || kept.Count > 300) { if (kept != null) foreach (var old in kept.Values) old.Dispose(); kept = new Dictionary<(string, string, float, FontStyle, int, int, TextFormatFlags, int), Bitmap>(); }
            var key = (t, f.Name, f.Size, f.Style, w, h, flags, c.ToArgb());
            if (!kept.TryGetValue(key, out var made))
                using (var b = new Bitmap(w, h, PixelFormat.Format32bppRgb))
                {
                    White(b, t, f, new Rectangle(0, 0, w, h), block ? flags : flags & ~Places);
                    using (var mask = GlassPen.Whiten(b))
                    {
                        made = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                        using (var q = Graphics.FromImage(made)) using (var tint = new ImageAttributes())
                        {
                            tint.SetColorMatrix(new ColorMatrix { Matrix00 = c.R / 255f, Matrix11 = c.G / 255f, Matrix22 = c.B / 255f, Matrix33 = c.A / 255f });
                            q.DrawImage(mask, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel, tint);
                        }
                    }
                    kept[key] = made;
                }
            int x = r.X, y = r.Y;
            if (!block)
            {
                if ((flags & TextFormatFlags.HorizontalCenter) != 0) x += (r.Width - w) / 2; else if ((flags & TextFormatFlags.Right) != 0) x += r.Width - w;
                if ((flags & TextFormatFlags.VerticalCenter) != 0) y += (r.Height - h) / 2; else if ((flags & TextFormatFlags.Bottom) != 0) y += r.Height - h;
            }
            var was = g.Save();
            g.SetClip(r, CombineMode.Intersect);   // never past the room it was given
            g.DrawImage(made, new Rectangle(x, y, w, h));
            g.Restore(was);
        }
    }
}
