using System;
using System.Drawing;
using System.Windows.Forms;

namespace Refill
{
    // While something is picked in the Gallery or a file list: a small bar at its foot says how many, with a button that lets
    // them go. Drawn by the list itself, so it never lies over another control.
    static class PickBar
    {
        public const int Room = 60;   // scrolling gives the last row this much, so it can come out from under the bar

        public static string Text(int count) => count + " selected";

        // the bar and its button, centred at the foot of what is in sight
        public static void Layout(Rectangle area, int count, Font font, float s, out Rectangle bar, out Rectangle button)
        {
            int S(float v) => (int)Math.Round(v * s);
            int words = Ux.Wide(Text(count), font), btn = Ux.Wide("Unselect", font) + S(26);
            int w = S(18) + words + S(14) + btn + S(5), h = S(40);
            bar = new Rectangle(area.X + Math.Max(0, (area.Width - w) / 2), area.Bottom - h - S(12), w, h);
            button = new Rectangle(bar.Right - btn - S(5), bar.Y + S(5), btn, h - S(10));
        }

        public static void Draw(Graphics g, Rectangle area, int count, Font font, float s, bool hot)
        {
            Layout(area, count, font, s, out var bar, out var button);
            Kit.Fill(g, bar, bar.Height / 2f, Theme.Raised);
            Kit.Stroke(g, bar, bar.Height / 2f, Kit.Mix(Theme.KitEdge, Theme.Accent, .55), Math.Max(1, s));
            Kit.Label(g, Text(count), font, new RectangleF(bar.X, bar.Y, button.X - bar.X, bar.Height), Theme.Text, Ux.C);
            Kit.Fill(g, button, button.Height / 2f, hot ? Theme.BtnHover : Kit.Alpha(Color.White, .09));
            Kit.Label(g, "Unselect", font, button, Theme.Text, Ux.C);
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
