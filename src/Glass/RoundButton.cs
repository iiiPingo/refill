using System;
using System.Drawing;

namespace Refill
{
    // A round icon button that isn't a control of its own (a window's close and pin, the arrows in the title bar): the same
    // wash, light and press as every other button. on: it is switched on, and stands out filled like the main button does.
    static class RoundButton
    {
        public static void Draw(Graphics g, RectangleF r, string glyph, float s, int id, bool over, bool held, bool on = false, bool enabled = true, bool quiet = false, float size = 15, Color? hot = null)
        {
            over &= enabled; held &= enabled;
            int px = (int)Math.Round(size * s);
            float rad = r.Height / 2;
            var ink = on ? Kit.Ink(Theme.Accent) : enabled ? Theme.Text : Kit.Alpha(Theme.Dim, .5);
            if (Kit.Rec(g, p =>
            {
                string key = "round" + id;
                float o = p.Glide(key, 1, over ? 1 : 0, 19, .6f), h = p.Glide(key, 2, held ? 1 : 0, 30, .4f), full = p.Glide(key, 3, on ? 1 : 0, 24, 1);
                using (p.Part(r, 1 + .02f * o - .08f * h))
                {
                    p.Fill(r, rad, Kit.Mix(hot is Color h0 ? Kit.Alpha(h0, .42 * o) : Kit.Alpha(Color.White, quiet ? .08 * o : .10 + .03 * o), Theme.Accent, full));
                    p.Record(q => Icons.Draw(q, glyph, r, ink, px, .08f, 1.3f));
                    p.Spot(r, rad, over, on ? .6f : 1, key);
                }
            })) return;
            if (on) Kit.Fill(g, r, rad, over ? Theme.AccentHover : Theme.Accent);
            else if (over || !quiet) { Kit.Fill(g, r, rad, Kit.Mix(over ? Kit.Mix(Theme.Inner, hot ?? Theme.Accent, hot == null ? .14 : .42) : Theme.Inner, Color.Black, held ? .1 : 0)); if (over) Kit.Stroke(g, r, rad, Theme.Border); }
            Icons.Draw(g, glyph, r, ink, px, .08f, 1.3f);
        }
    }
}
