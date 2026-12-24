using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // The ends of a list that scrolls: its rows fade out where more of them is hidden. On the glass the rows themselves get
    // fainter (GlassPen.Fade); on the flat look what lies behind the list is laid back over them, from solid to nothing.
    //   using (ListEnds.Fade(g, this, view, above, below, s)) { ... draw the rows ... }   and then the scroll bar
    static class ListEnds
    {
        public static IDisposable Fade(Graphics g, Control c, Rectangle view, float above, float below, float s)
        {
            var pen = GlassPen.Of(g);
            if (pen != null) return pen.Fade(view, above, below);
            return new Flat { G = g, C = c, View = view, Above = above, Below = below, Most = Math.Min(GlassPen.FadeUnits * s, view.Height / 3f) };
        }

        sealed class Flat : IDisposable
        {
            public Graphics G; public Control C; public Rectangle View; public float Above, Below, Most;
            public void Dispose()
            {
                if (GlassPen.Baking) return;
                try
                {
                    int t = (int)Math.Min(Most, Above), b = (int)Math.Min(Most, Below);
                    if (t > 1) Strip(new Rectangle(View.X, View.Y, View.Width, t), true);
                    if (b > 1) Strip(new Rectangle(View.X, View.Bottom - b, View.Width, b), false);
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }

            void Strip(Rectangle r, bool top)
            {
                if (r.Width < 1 || r.Height < 1) return;
                using (var under = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(under))
                    {
                        g.TranslateTransform(-r.X, -r.Y);
                        if (!Theme.Backdrop(g, C, r)) g.Clear(C.BackColor);
                    }
                    Thin(under, top);
                    G.DrawImageUnscaled(under, r.X, r.Y);
                }
            }
        }

        // solid at the list's edge, nothing at the other
        static void Thin(Bitmap b, bool top)
        {
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try
            {
                var row = new int[b.Width];
                for (int y = 0; y < b.Height; y++)
                {
                    float f = (y + .5f) / b.Height; if (top) f = 1 - f;
                    int a = (int)(255 * f * f * (3 - 2 * f));
                    Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, row.Length);
                    for (int x = 0; x < row.Length; x++) { int v = row[x]; row[x] = a << 24 | (v >> 16 & 255) * a / 255 << 16 | (v >> 8 & 255) * a / 255 << 8 | (v & 255) * a / 255; }
                    Marshal.Copy(row, 0, d.Scan0 + y * d.Stride, row.Length);
                }
            }
            finally { b.UnlockBits(d); }
        }

        // the same on a plain colour (a menu's panel)
        public static void Over(Graphics g, RectangleF r, Color c, float above, float below, float s)
        {
            float most = Math.Min(GlassPen.FadeUnits * s, r.Height / 3), t = Math.Min(most, above), b = Math.Min(most, below);
            var none = Color.FromArgb(0, c);
            if (t > 1) using (var br = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, t + 2), c, none, 90f)) g.FillRectangle(br, r.X, r.Y, r.Width, t);
            if (b > 1) using (var br = new LinearGradientBrush(new RectangleF(r.X, r.Bottom - b - 1, r.Width, b + 2), none, c, 90f)) g.FillRectangle(br, r.X, r.Bottom - b, r.Width, b);
        }
    }
}
