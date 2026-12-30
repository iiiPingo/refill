using System;
using System.Drawing;
using System.Windows.Forms;

namespace Refill
{
    // While something is picked in the Gallery or a file list: a glass capsule at its foot says how many, with a button that
    // lets them go. Drawn by the list itself, so it never lies over another control. It rises and sinks on a spring; one per list.
    sealed class PickBar
    {
        public const int Room = 60;   // scrolling gives the last row this much, so it can come out from under the bar

        public static string Text(int count) => count + " selected";

        readonly Control owner;
        public PickBar(Control list) { owner = list; }
        int last;          // the count it showed, so it still says it while it goes
        Tween show;        // the flat look's way in and out

        // the bar and its button, centred at the foot of what is in sight. The button sits the same way in from three sides
        public static void Layout(Rectangle area, int count, Font font, float s, out Rectangle bar, out Rectangle button)
        {
            int S(float v) => (int)Math.Round(v * s);
            int h = S(44), pad = S(6), tall = h - 2 * pad, btn = Ux.Wide("Unselect", font) + S(32);
            int w = S(20) + Ux.Wide(Text(count), font) + S(18) + btn + pad;
            w = Math.Min(w, Math.Max(btn + 2 * pad, area.Width - S(8)));   // narrow: the words give way, never the button
            bar = new Rectangle(area.X + Math.Max(0, (area.Width - w) / 2), area.Bottom - h - S(12), w, h);
            button = new Rectangle(bar.Right - pad - btn, bar.Y + pad, btn, tall);
        }

        // called on every paint, also with nothing picked: that is what lets it leave
        public void Draw(Graphics g, Rectangle area, int count, bool shown, Font font, float s, bool hot, bool down)
        {
            if (shown) last = count;
            if (last == 0 || area.Width <= 0 || area.Height <= 0) return;
            Layout(area, last, font, s, out var bar, out var button);
            var words = Text(last);
            if (Kit.Rec(g, p =>
            {
                float v = p.Glide(-60, shown ? 1 : 0, shown ? 20 : 26, shown ? .7f : 1, 0);
                if (v <= .004f) { if (!shown) last = 0; return; }
                float k = Math.Max(0, Math.Min(1, v)), wide = p.Glide(-61, bar.Width, 24, .8f);
                float over = p.Glide(-62, hot && shown ? 1 : 0, 19, .6f), press = p.Glide(-63, down && shown ? 1 : 0, 30, .4f);
                var b = new RectangleF(bar.X + (bar.Width - wide) / 2f, bar.Y, wide, bar.Height);
                var btn = new RectangleF(b.Right - (bar.Right - button.Right) - button.Width, button.Y, button.Width, button.Height);
                var soft = p.Soft; var layer = p.At; p.Soft = default;   // it floats over the list, so it never fades with it
                using (p.Part(b, .88f + .12f * v, 0, (1 - v) * s * 26, k))
                {
                    p.At = GlassPen.Page; p.Shadow(b, b.Height / 2, s * 7, s * 9, .34f);
                    p.At = GlassPen.Chrome;
                    p.Pane(b, b.Height / 2);
                    // enough of the page's own shade that the words read over a bright picture, clear enough to see it bend
                    p.Fill(b, b.Height / 2, Kit.Alpha(Theme.Bg, .42));
                    if (GlassUi.PillEdge > 0) p.Ring(b, b.Height / 2, Kit.Alpha(Color.White, GlassUi.PillEdge));
                    p.Text(words, font, new RectangleF(b.X, b.Y, btn.X - b.X + s * 2, b.Height), Theme.Text, Ux.C);
                    using (p.Part(btn, 1 + .03f * over - .08f * press))
                    {
                        p.Fill(btn, btn.Height / 2, Kit.Alpha(Color.White, GlassUi.Pill(.12f) + .05 * over));
                        p.Text("Unselect", font, btn, Theme.Text, Ux.C);
                        p.Spot(btn, btn.Height / 2, hot && shown, 1, "pick");
                    }
                }
                p.At = layer; p.Soft = soft;
            })) return;
            if (show == null) show = Tween.For(owner);
            show.To(shown ? 1 : 0, shown ? 220 : 140);
            float a = (float)Ease.Clamp01(show.Value);
            if (a <= .004f) { if (!shown) last = 0; return; }
            var state = g.Save();
            g.TranslateTransform(0, (int)Math.Round((1 - a) * s * 14));
            Color C(Color c) => Color.FromArgb((int)(c.A * a), c);
            Kit.Fill(g, bar, bar.Height / 2f, C(Theme.Raised));
            Kit.Stroke(g, bar, bar.Height / 2f, C(Theme.KitEdge), Math.Max(1, s));
            Kit.Label(g, words, font, new RectangleF(bar.X, bar.Y, button.X - bar.X + s * 2, bar.Height), Ease.Mix(Theme.Raised, Theme.Text, a), Ux.C);
            Kit.Fill(g, button, button.Height / 2f, C(hot ? Theme.BtnHover : Kit.Alpha(Color.White, .09)));
            Kit.Label(g, "Unselect", font, button, Ease.Mix(Theme.Raised, Theme.Text, a), Ux.C);
            g.Restore(state);
        }

        // the part of a control that is in sight inside what it lies on (a list that doesn't scroll itself can run past the page)
        public static Rectangle InSight(Control c)
        {
            var r = c.ClientRectangle;
            var at = Point.Empty;
            for (var x = c; x.Parent != null; x = x.Parent)
            {
                at.Offset(x.Left, x.Top);
                r.Intersect(new Rectangle(-at.X, -at.Y, x.Parent.ClientSize.Width, x.Parent.ClientSize.Height));
            }
            return r;
        }
    }
}
