using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Refill
{
    // What a search looks for, marked on the letters it found: a solid box in the accent, the letters on it in the ink that
    // reads there. The words are drawn as they always are and then again inside each box, so nothing moves
    static class Marker
    {
        public static void Over(Graphics g, RectangleF box, float radius, Action<Color, TextFormatFlags> again)
        {
            if (box.Width < 1 || box.Height < 1) return;
            Kit.Fill(g, box, radius, Theme.Accent);
            var ink = Kit.Ink(Theme.Accent);
            if (!Kit.Rec(g, p => { var was = p.Clip; p.Clip = RectangleF.Intersect(was, p.ToPx(box)); again(ink, 0); p.Clip = was; }))
            {
                var kept = g.Save();
                g.SetClip(box, CombineMode.Intersect);
                again(ink, TextFormatFlags.PreserveGraphicsClipping);
                g.Restore(kept);
            }
        }

        // the stretches of a line that hold any of the words
        public static List<(int from, int to)> Spans(string t, string[] words)
        {
            var res = new List<(int, int)>();
            if (string.IsNullOrEmpty(t) || words == null) return res;
            foreach (char c in t) if (c >= '\u0590' && c <= '\u08FF') return res;   // right to left: the places can't be counted from the left
            var hit = new bool[t.Length];
            foreach (var w in words)
                if (!string.IsNullOrEmpty(w))
                    for (int i = t.IndexOf(w, StringComparison.OrdinalIgnoreCase); i >= 0; i = t.IndexOf(w, i + 1, StringComparison.OrdinalIgnoreCase))
                        for (int k = i; k < i + w.Length; k++) hit[k] = true;
            // words typed one after the other and found side by side share one marker
            for (int i = 1; i < t.Length - 1; i++) if (t[i] == ' ' && hit[i - 1] && hit[i + 1]) hit[i] = true;
            for (int i = 0; i < t.Length; i++)
            {
                if (!hit[i]) continue;
                int j = i;
                while (j < t.Length && hit[j]) j++;
                res.Add((i, j));
                i = j;
            }
            return res;
        }

        const TextFormatFlags One = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        // how far into a line its first letters reach (Windows adds a margin to each measure: the difference leaves it out)
        static float Reach(Graphics g, string t, Font f) => t.Length == 0 ? 0 : GlassPen.Of(g) != null ? GlassPen.Wide(t, f) : Ux.Wide(t + t, f, One) - Ux.Wide(t, f, One);

        // a name on up to two centred lines (Large icons): broken at a space where there is one, then marked line by line
        public static void Two(Graphics g, string t, Font f, Rectangle r, Color c, string[] words, float s)
        {
            const TextFormatFlags centred = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | One | TextFormatFlags.EndEllipsis;
            int high = Math.Max(TextRenderer.MeasureText("Ag", f, Size.Empty, One).Height, TextRenderer.MeasureText(t, f, Size.Empty, One).Height);
            int fit = t.Length;
            while (fit > 1 && Reach(g, t.Substring(0, fit), f) > r.Width)
            {
                fit--;
                if (fit > 0 && char.IsLowSurrogate(t[fit])) fit--;
            }
            if (fit < t.Length) { int space = t.LastIndexOf(' ', fit); if (space > 0) fit = space; }
            Line(g, t.Substring(0, fit), f, new Rectangle(r.X, r.Y, r.Width, high), c, centred, words, s);
            if (fit < t.Length) Line(g, t.Substring(fit).TrimStart(), f, new Rectangle(r.X, r.Y + high, r.Width, high), c, centred, words, s);
        }

        // one line of words drawn as Ux.Text would, with what was searched for marked
        public static void Line(Graphics g, string t, Font f, Rectangle r, Color c, TextFormatFlags flags, string[] words, float s)
        {
            Ux.Text(g, t, f, r, c, flags);
            if (words == null || r.Width < 4) return;
            var spans = Spans(t, words);
            if (spans.Count == 0) return;
            int high = TextRenderer.MeasureText("Ag", f, Size.Empty, One).Height;
            float y = (flags & TextFormatFlags.VerticalCenter) != 0 ? r.Y + (r.Height - high) / 2f : r.Y;
            float whole = Reach(g, t, f), room = whole > r.Width ? r.Width - Reach(g, "\u2026", f) : r.Width;
            float x = (flags & TextFormatFlags.HorizontalCenter) != 0 && whole < r.Width ? r.X + (r.Width - whole) / 2f : r.X;
            foreach (var (from, to) in spans)
            {
                float a = Reach(g, t.Substring(0, from), f), b = Math.Min(room, Reach(g, t.Substring(0, to), f));
                if (b > a) Over(g, new RectangleF(x + a, y, b - a, high), 4 * s, (ink, more) => Ux.Text(g, t, f, r, ink, flags | more));
            }
        }
    }
}
