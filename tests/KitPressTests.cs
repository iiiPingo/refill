using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Refill;

// Pingo, Dec 17: buttons shrank on a press but their text stayed put (TextRenderer ignores the Graphics scale), and the
// click bump grew the capsule past the control's edge, where it was cut flat (the chopped edge on View: Details).
static partial class Test
{
    // the ink's width in a bitmap: how wide the drawn text really is
    static int InkWidth(Bitmap b, Color bg)
    {
        int lo = b.Width, hi = -1;
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
            {
                var c = b.GetPixel(x, y);
                if (Math.Abs(c.R - bg.R) + Math.Abs(c.G - bg.G) + Math.Abs(c.B - bg.B) > 60) { if (x < lo) lo = x; if (x > hi) hi = x; }
            }
        return hi < lo ? 0 : hi - lo + 1;
    }

    static int LabelInk(string text, double k)
    {
        using (var b = new Bitmap(240, 40))
        using (var g = Graphics.FromImage(b))
        using (var f = new Font("Segoe UI", 12f))
        {
            g.Clear(Color.Black);
            var r = new RectangleF(0, 0, 240, 40);
            var state = KitFeel.ScaleAbout(g, r, k);
            Kit.Label(g, text, f, r, Color.White, Ux.C);
            g.Restore(state);
            return InkWidth(b, Color.Black);
        }
    }

    static void KitPressTests()
    {
        int rest = LabelInk("View: Details", 1), pressed = LabelInk("View: Details", 1 - .055);
        Check(rest > 40 && pressed < rest && pressed >= rest * .9, "press: a button's label shrinks with it (5.5%)", rest + " -> " + pressed);
        int bumped = LabelInk("View: Details", 1.024);
        Check(bumped > rest, "press: the click bump grows the label too", rest + " -> " + bumped);
        int arabic = LabelInk("الحلقة", 1), arabicPressed = LabelInk("الحلقة", .9);
        Check(!Kit.Movable("الحلقة") && arabic > 20 && arabicPressed < arabic && arabicPressed >= arabic * .8, "press: Arabic is drawn, and shrinks with its button too");
        Check(Kit.Movable("Sort a folder…") && Kit.Movable("Café − ×"), "press: Latin text with … − × moves");

        // the grown capsule (x 1.024) stays inside the button at every width the app uses
        foreach (int w in new[] { 32, 90, 120, 166, 240, 400 })
        {
            using (var b = new FlatBtn("Open", 1f) { Size = new Size(w, 32) })
            {
                var r = b.ShapeForTest;
                float gw = r.Width * 1.024f, gh = r.Height * 1.024f;
                float left = r.X + (r.Width - gw) / 2, top = r.Y + (r.Height - gh) / 2;
                Check(left >= 0 && top >= 0 && left + gw <= w && top + gh <= 32, "bump room: a " + w + " px button's grown capsule stays inside it",
                    string.Format("{0:0.0},{1:0.0} {2:0.0}x{3:0.0}", left, top, gw, gh));
            }
        }

        // a segmented click fires the kit's bump on the picked item
        using (var f = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000) })
        using (var seg = new Segmented(1f, "One", "Two") { Size = new Size(200, 34) })
        {
            f.Controls.Add(seg); f.Show();
            var pulses = (Tween[])typeof(Segmented).GetField("pulseT", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(seg);
            var at = new Point(150, 17);
            try
            {
                seg.GetType().GetMethod("OnMouseDown", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(seg, new object[] { new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0) });
                seg.GetType().GetMethod("OnMouseUp", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(seg, new object[] { new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0) });
                Check(Anim.Enabled ? pulses[1].Running && !pulses[0].Running : !pulses[1].Running, "segmented: a click bumps the picked item (kit .03 over 460 ms), none with motion off", "motion " + (Anim.Enabled ? "on" : "off"));
            }
            finally { f.Close(); }
        }
    }
}
