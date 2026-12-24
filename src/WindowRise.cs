using System;
using System.Windows.Forms;

namespace Refill
{
    // Small windows of their own (search, the Shelf) come up a few pixels while they fade in, and fade out quicker.
    // The window is there and takes the keys from the first moment: only how it looks is still on its way.
    static class WindowRise
    {
        // before the window is shown, so it never flashes up solid first
        public static void Ready(Form f) { if (Anim.Enabled) f.Opacity = 0; }

        public static void In(Form f, float scale, float units = 8, double ms = 140)
        {
            if (f.IsDisposed || f.Opacity >= 1) return;
            if (!Anim.Enabled) { f.Opacity = 1; return; }
            int home = f.Top, last = home;
            Tween t = null;
            t = new Tween(0, () =>
            {
                if (f.IsDisposed) return;
                // moved by hand meanwhile: it stays where he put it
                if (f.Top == last) f.Top = last = home + (int)Math.Round((1 - t.Value) * units * scale);
                f.Opacity = Math.Max(.01, Math.Min(1, t.Value));
            });
            f.Top = last = home + (int)Math.Round(units * scale);
            t.To(1, ms / Kit.Scale, Ease.OutCubic);
        }

        public static void Out(Form f, Action then, double ms = 80)
        {
            if (!Anim.Enabled || !f.Visible) { then(); return; }
            double from = f.Opacity;
            Tween t = null;
            t = new Tween(0, () => { if (!f.IsDisposed) f.Opacity = Math.Max(.01, from * (1 - t.Value)); });
            t.Done += then;
            t.To(1, ms / Kit.Scale, x => x);
        }
    }
}
