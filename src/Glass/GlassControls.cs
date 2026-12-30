using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace Refill
{
    // Hints: a glass capsule in the window on the glass look, Windows' own tip otherwise.
    static class Hints
    {
        static readonly ConditionalWeakTable<Control, string> texts = new ConditionalWeakTable<Control, string>();
        public static string For(Control c) => c != null && texts.TryGetValue(c, out var t) ? t : null;
        // about: the part of c the hint belongs to (the glass look puts the hint beside it instead of at the mouse)
        public static void Set(ToolTip tip, Control c, string text, Rectangle? about = null, bool over = false)
        {
            texts.Remove(c);
            if (!string.IsNullOrEmpty(text)) texts.Add(c, text);
            var glass = GlassUi.Of(c);
            if (glass == null) { tip.SetToolTip(c, text); return; }
            tip.SetToolTip(c, "");
            if (glass.Under == c || string.IsNullOrEmpty(text)) glass.Tip(c, text, about, false, over);
        }
    }

    partial class FlatBtn : IGlassy
    {
        public bool Floating;   // over something that scrolls: a pane of glass instead of a wash
        void IGlassy.Compose(GlassPen p)
        {
            var r = Shape;
            float rad = r.Height / 2;
            float over = p.Glide(1, p.Over ? 1 : 0, 19, .6f), press = p.Glide(2, p.Held ? 1 : 0, 30, .4f), alive = p.Glide(3, Enabled ? 1 : 0, 26, 1);
            bool danger = !Primary && ForeColor.ToArgb() == Theme.Red.ToArgb();
            using (p.Part(r, 1 + .02f * over - .08f * press))
            {
                if (Floating && !Primary) { p.At = GlassPen.Chrome; p.Pane(r, rad); }
                bool pickedChip = Chip && Primary;   // one of a row of filters: the drop Segmented puts on its picked part
                Color fill = pickedChip ? Kit.Alpha(Color.White, GlassUi.Pill(.10f)) : Primary ? Theme.Accent : danger ? Kit.Alpha(Theme.Red, .12 + .06 * over) : Kit.Alpha(Color.White, GlassUi.Pill(Floating ? .04f : .10f) + .03 * over);
                Color fg = pickedChip ? Theme.Text : Primary ? Kit.Ink(Theme.Accent) : danger ? Theme.Red : Theme.Text;
                // off: a quiet outline with grey words that still read, never the on look faded (grey on grey)
                fill = Kit.Mix(Kit.Alpha(Color.White, .05), fill, alive); fg = Kit.Mix(Theme.Sub, fg, alive);
                if (Offer == 2) { fill = Kit.Alpha(Color.White, .02); fg = Kit.Alpha(Theme.Sub, .5); pickedChip = false; }
                else if (Offer == 3) { fill = Theme.Accent; fg = Kit.Ink(Theme.Accent); pickedChip = false; }
                if (Bare && Enabled) { fill = Color.Transparent; fg = Kit.Mix(Theme.Sub, Theme.Text, over); }
                if (alive < 1) p.Ring(r, rad, Kit.Alpha(Color.White, .16 * (1 - alive)));
                p.Fill(r, rad, fill);
                if (Offer == 1) p.Ring(r, rad, Theme.Accent, Math.Max(1.5f, 1.5f * s));
                if (pickedChip) p.Lens(r, rad, GlassUi.Pill(.15f), 1, .35f);
                else if (!Primary && !Bare && Offer == 0 && GlassUi.PillEdge > 0) p.Ring(r, rad, Kit.Alpha(danger ? Theme.Red : Color.White, GlassUi.PillEdge * alive));
                if (Ring && Enabled) p.Ring(RectangleF.Inflate(r, -S(2), -S(2)), rad - S(2), Primary && !pickedChip ? Kit.Alpha(fg, .6) : Theme.Sub, Math.Max(1, s));
                if (Text == "+" || Text == "\u2212" || Text == "-")
                {
                    float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, arm = S(6.5f), w = Math.Max(1.5f, 2 * s);
                    p.Line(new PointF(cx - arm, cy), new PointF(cx + arm, cy), fg, w);
                    if (Text == "+") p.Line(new PointF(cx, cy - arm), new PointF(cx, cy + arm), fg, w);
                }
                else if (Text == "\u2026") for (int i = -1; i < 2; i++) p.Fill(new RectangleF(r.X + r.Width / 2 + i * S(6) - 1.6f * s, r.Y + r.Height / 2 - 1.6f * s, 3.2f * s, 3.2f * s), 1.6f * s, fg);
                else if (Text == "\u00D7" && Icons.Has("\uE711")) p.Record(g => { using (var m = new System.Drawing.Drawing2D.Matrix()) Icons.Draw(g, "\uE711", r, fg, Math.Max(S(12), Math.Min(Width, Height) * 0.36f)); });
                else p.Text(Text, Font, WordsIn(r), fg, Ux.C | TextFormatFlags.EndEllipsis);
                if (Glyph != null) p.Record(g => DrawGlyph(g, r, fg));
                if (Drop) p.Record(g => Icons.Draw(g, "\uE70D", ArrowIn(r), fg, S(14)));
                p.Spot(r, rad, p.Over, Primary && !pickedChip ? .6f : 1);
            }
        }
    }

    // several of a few kinds at once: the same capsule as Segmented, with its resting drop on every part that is on
    sealed partial class MultiPick : IGlassy
    {
        void IGlassy.Compose(GlassPen p)
        {
            var all = new RectangleF(0, (Height - S(34)) / 2f, Width, S(34));
            p.Fill(all, all.Height / 2, Kit.Alpha(Color.White, GlassUi.Pill(.09f)));
            if (GlassUi.PillEdge > 0) p.Ring(all, all.Height / 2, Kit.Alpha(Color.White, GlassUi.PillEdge));
            var w = Widths();
            for (int i = 0; i < Items.Length; i++)
            {
                var r = Part(i, w);
                float o = p.Glide(10 + i, on[i] ? 1 : 0, 26, .7f), over = p.Glide(30 + i, i == hover ? 1 : 0, 26, 1), k = Math.Max(0, Math.Min(1, o));
                p.Text(Items[i], Font, r, Kit.Alpha(Theme.Text, .68 + .32 * Math.Max(k, over)), Ux.C);
                if (k > .01f) p.Lens(r, r.Height / 2, GlassUi.Pill(.15f), 1, .35f, 1, k);
                if (Ring && i == at) p.Ring(r, r.Height / 2, Theme.Sub, Math.Max(1, s));
            }
            // the light springs up on the part under the mouse and never runs over from another one
            if (hover >= 0) p.Spot(Part(hover, w), S(13), p.Over, .75f, "part " + hover);
        }
    }

    // a knob that shows as a drop of glass while it is held or moving, and as a solid pill at rest
    static class Knob
    {
        // at: 0..1 along the track. id: three spring numbers from here on belong to it
        public static void Draw(GlassPen p, int id, RectangleF track, float at, bool held, bool dark, float inset)
        {
            float S = p.S, d = track.Height - 2 * inset;
            float hold = p.Glide(id, held ? 1 : 0, 26, .6f), pos = p.Glide(id + 1, at, held ? 50 : 22, held ? 1 : .62f);
            float shade = p.Glide(id + 2, dark ? .086f : .98f, 26, 1), v = Math.Abs(p.SwayOf(id + 1).V) * (track.Width - track.Height);
            float w = d + 14 * S * hold + Math.Min(12 * S, v * .02f), h = d + 9 * S * hold;
            float cx = track.X + inset + d / 2 + pos * (track.Width - 2 * inset - d), cy = track.Y + track.Height / 2;
            float clear = Math.Max(0, Math.Min(1, hold));
            p.Lens(new RectangleF(cx - w / 2, cy - h / 2, w, h), h / 2, 1 - .94f * clear, 1 + .1f * clear, .3f + .7f * clear, shade);
        }
    }

    partial class Toggle : IGlassy
    {
        // the knob can be dragged across; letting go picks the nearer side
        int dragX = -1, dragFrom; float dragAt;
        void Drag(MouseEventArgs e)
        {
            if (GlassUi.Of(this) == null || e.Button != MouseButtons.Left || !Enabled || infoOver) { if (e.Button == MouseButtons.None) { dragX = -1; dragFrom = 0; } return; }
            if (dragFrom == 0) { dragFrom = e.X + 100000; return; }
            if (dragX < 0 && Math.Abs(e.X + 100000 - dragFrom) < S(5)) return;
            dragX = e.X;
            var t = Track;
            dragAt = (float)Ease.Clamp01((e.X - t.X - t.Height / 2) / Math.Max(1, t.Width - t.Height));
            Invalidate();
        }
        bool Dragged()
        {
            dragFrom = 0;
            if (dragX < 0) return false;
            bool want = dragAt > .5f;
            dragX = -1;
            if (want != on) Flip(); else Invalidate();
            return true;
        }
        void IGlassy.Compose(GlassPen p)
        {
            var r = Track;
            float u = p.Glide(1, on ? 1 : 0, 20, 1), alive = p.Glide(2, Enabled ? 1 : 0, 26, 1);
            var was = p.A; p.A *= .45f + .55f * alive;
            p.Fill(r, r.Height / 2, Kit.Mix(Kit.Alpha(Color.White, .17), Theme.Accent, u));
            if (Ring) p.Ring(RectangleF.Inflate(r, S(2), S(2)), r.Height / 2 + S(2), Theme.Sub, Math.Max(1, s));
            bool side = dragX >= 0 ? dragAt > .5f : on;
            Knob.Draw(p, 3, r, dragX >= 0 ? dragAt : on ? 1 : 0, p.Held && !infoOver, side && Kit.Luma(Theme.Accent) > 130, S(3));
            if (!Bare)
            {
                var tr = NameRect;
                p.Text(Text, Font, tr, Enabled ? ForeColor : Theme.Dim, Ux.L);
                if (!string.IsNullOrEmpty(Info)) p.Record(g => InfoMark.Draw(g, InfoRect, infoT.Value, s));
                if (Hint != null) p.Text(Hint, GlassFont.Body(8.75f), new Rectangle(S(TextAt), tr.Bottom, Width - S(TextAt), Height - tr.Bottom), Theme.Dim, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
            p.Spot(r, r.Height / 2, p.Over && !infoOver && !p.Held);
            p.A = was;
        }
    }

    partial class BigSwitch : IGlassy
    {
        void IGlassy.Compose(GlassPen p)
        {
            var card = new RectangleF(0, 0, Width, Height); var r = (RectangleF)Pill;
            float u = p.Glide(1, on ? 1 : 0, 20, 1);
            p.Fill(card, S(18), Kit.Alpha(Color.White, .085 + .02 * p.Glide(2, p.Over ? 1 : 0, 19, 1)));
            p.Fill(r, r.Height / 2, Kit.Mix(Kit.Alpha(Color.White, .17), Theme.Accent, u));
            if (Ring) p.Ring(RectangleF.Inflate(r, S(3), S(3)), r.Height / 2 + S(3), Theme.Sub, Math.Max(1, s));
            Knob.Draw(p, 3, r, on ? 1 : 0, p.Held, on && Kit.Luma(Theme.Accent) > 130, S(4));
            p.Text(Title, fTitle, TitleRect, Theme.Text, Ux.L);
            p.Text(Sub, fSub, SubRect, Theme.Sub, Ux.L);
            p.Spot(card, S(18), p.Over && !p.Held);
        }
    }

    partial class Segmented : IGlassy
    {
        public bool Floating;
        void IGlassy.Compose(GlassPen p)
        {
            var all = new RectangleF(0, (Height - S(34)) / 2f, Width, S(34));
            if (Floating) { p.At = GlassPen.Chrome; p.Pane(all, all.Height / 2); p.Fill(all, all.Height / 2, Kit.Alpha(Color.White, GlassUi.Pill(.03f))); }
            else p.Fill(all, all.Height / 2, Kit.Alpha(Color.White, GlassUi.Pill(.09f)));
            if (!Floating && GlassUi.PillEdge > 0) p.Ring(all, all.Height / 2, Kit.Alpha(Color.White, GlassUi.PillEdge));
            if (Ring) p.Ring(all, all.Height / 2, Theme.Sub, Math.Max(1, s));
            var w = Widths();
            // held, the drop follows the mouse; let go, it lands on the part under it
            bool held = p.Held && down >= 0;
            var to = Part(index, w);
            if (held)
            {
                var m = PointToClient(MousePosition);
                int at = Hit(new Point(Math.Max(S(5), Math.Min(Width - S(5), m.X)), Height / 2));
                if (at >= 0) { var q = Part(at, w); to = new RectangleF(Math.Max(S(4), Math.Min(Width - S(4) - q.Width, m.X - q.Width / 2)), q.Y, q.Width, q.Height); }
            }
            float x = p.Glide(1, to.X + to.Width / 2, 19, .66f), pw = p.Glide(2, to.Width, 19, .66f), hold = p.Glide(3, held ? 1 : 0, 26, .7f);
            float v = Math.Abs(p.SwayOf(1).V), stretch = Math.Min(30 * p.S, v * .022f);
            float free = Math.Max(0, Math.Min(1, Math.Max(hold, v / (260 * p.S))));   // moving or held: clear glass; at rest: a quiet light pill
            float W = pw + stretch + 4 * p.S * free, H = to.Height + 4 * p.S * free;
            var drop = new RectangleF(x - W / 2, to.Y + to.Height / 2 - H / 2, W, H);
            for (int i = 0; i < Items.Length; i++)
            {
                var r = Part(i, w);
                float near = Math.Max(0, 1 - Math.Abs(r.X + r.Width / 2 - x) / Math.Max(1, r.Width * .8f)), over = p.Glide(20 + i, i == hover ? 1 : 0, 26, 1);
                p.Text(Items[i], Font, r, Kit.Alpha(Theme.Text, Math.Min(1, .68 + .32 * Math.Max(near, over))), Ux.C);
            }
            p.Lens(drop, H / 2, Math.Max(.03f, GlassUi.Pill(.15f)) * (1 - free) + .03f * free, 1 + .1f * free, .35f + .65f * free);
            if (hover >= 0 && hover != index && !held) p.Spot(Part(hover, w), S(13), p.Over, .75f);
        }
    }

    sealed partial class SectionList : IGlassy
    {
        void IGlassy.Compose(GlassPen p)
        {
            if (Items.Count == 0) return;
            const TextFormatFlags fl = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            float at = p.Glide(1, index, 18, .66f), v = Math.Abs(p.SwayOf(1).V) * RowH;
            for (int i = 0; i < Items.Count; i++)
            {
                var r = ItemRect(i); var it = Items[i]; bool on = i == index;
                float over = p.Glide(100 + i, i == hover ? 1 : 0, 26, 1), press = p.Glide(200 + i, i == hover && p.Held ? 1 : 0, 30, .4f);
                using (p.Part(r, 1 - .05f * press))
                {
                    var nc = on ? Theme.Text : Kit.Mix(Theme.Sub, Theme.Text, over);
                    int box = S(16);
                    var ib = new Rectangle(r.X + S(10), r.Y + (r.Height - box) / 2, box, box);
                    p.Record(g => { if (Icons.Has(it.Glyph)) Icons.Draw(g, it.Glyph, ib, nc, box, 0.1f, 1.6f * s); else Icons.Glyph(g, it.Glyph, fIcon, ib, nc); });
                    float right = r.Right - S(8);
                    if (it.Hits >= 0)
                    {
                        string n = it.Hits.ToString();
                        int bw = Math.Max(S(20), Ux.Wide(n, fBadge) + S(12));
                        var br = new RectangleF(right - bw, r.Y + (r.Height - S(18)) / 2, bw, S(18));
                        p.Fill(br, S(9), Kit.Alpha(Color.White, it.Hits > 0 ? .2 : .08));
                        p.Text(n, fBadge, br, it.Hits > 0 ? Theme.Text : Theme.Dim, Ux.C);
                        right = br.X - S(6);
                    }
                    p.Text(it.Title, fText, new RectangleF(r.X + S(36) + S(2) * over, r.Y, Math.Max(0, right - r.X - S(36)), r.Height), it.Hits == 0 ? Theme.Dim : nc, fl);
                }
            }
            float grow = Math.Min(16 * p.S, v * .022f);
            p.Lens(new RectangleF(0, at * RowH - grow / 2, Width, RowH - S(2) + grow), S(13), GlassUi.Pill(.10f), GlassPen.RestZoom(Width / p.S), .5f);
            if (Ring) p.Ring(new RectangleF(1, at * RowH + 1, Width - 2, RowH - S(2) - 2), S(12), Theme.Sub, Math.Max(1, s));
            if (hover >= 0 && hover < Items.Count && hover != index) p.Spot(ItemRect(hover), S(13), p.Over);
        }
    }

    partial class DarkBox : IGlassy
    {
        public bool Floating;
        void IGlassy.Compose(GlassPen p)
        {
            var r = new RectangleF(0, S(1), Width, Height - S(2));
            float rad = Math.Min(r.Height / 2, S(18)), f = p.Glide(1, Box.Focused ? 1 : 0, 26, 1);
            bool over = p.Over || p.Host.Under == Box;
            if (Floating) { p.At = GlassPen.Chrome; p.Pane(r, rad); }
            p.Fill(r, rad, Kit.Alpha(Color.White, GlassUi.Pill(Floating ? .03f : .10f) + .03 * f));
            if (!Floating && GlassUi.PillEdge > 0) p.Ring(r, rad, Kit.Alpha(Color.White, GlassUi.PillEdge * (1 - f)));
            if (f > .01f) p.Ring(r, rad, Kit.Alpha(Theme.Accent, .45 * f), Math.Max(1, s));
            p.Host.Words(p, Box, new RectangleF(Box.Left, Box.Top, Box.Width, Box.Height), 0, 0);
            p.Spot(r, rad, over && !Box.Focused, .8f);
        }
    }

    // a slider: a thin track and a small solid knob that becomes a drop of glass while it is held
    sealed class Slider : MbControl, IGlassy
    {
        float v; bool drag;
        public event Action<float> Moved, Set;   // while it moves; once it is let go
        public Slider(float scale, float value) : base(scale)
        {
            v = value; Size = new Size(S(240), S(32)); Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            AccessibleRole = AccessibleRole.Slider;
        }
        public float Value { get => v; set { value = (float)Ease.Clamp01(value); if (value == v) return; v = value; Invalidate(); } }
        public int Stops;   // it holds at this many places only (0: anywhere)
        float Snap(float n) => Stops < 2 ? n : (float)Math.Round(n * (Stops - 1)) / (Stops - 1);
        RectangleF Bar => new RectangleF(S(16), Height / 2f - S(2.5f), Width - S(32), S(5));
        void To(int x) { var b = Bar; float n = Snap((float)Ease.Clamp01((x - b.X) / Math.Max(1, b.Width))); if (n != v) { v = n; Moved?.Invoke(v); } Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (e.Button == MouseButtons.Left) { drag = true; To(e.X); } }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag) To(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (drag) { drag = false; Invalidate(); Set?.Invoke(v); } }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            float by = Stops < 2 ? .05f : 1f / (Stops - 1), step = e.KeyCode == Keys.Left ? -by : e.KeyCode == Keys.Right ? by : 0;
            if (step == 0) return;
            Value = v + step; Moved?.Invoke(v); Set?.Invoke(v); e.Handled = true;
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            Flat(g, Bar, v, s);
            if (Ring) Kit.Stroke(g, new RectangleF(1, 1, Width - 3, Height - 3), S(10), Theme.Sub, Math.Max(1, s));
        }
        void IGlassy.Compose(GlassPen p)
        {
            if (Ring) p.Ring(new RectangleF(1, 1, Width - 2, Height - 2), S(14), Theme.Sub, Math.Max(1, s));
            Glass(p, Bar, v, drag, 1, s);
        }

        // the same track and knob wherever a slider is drawn: here, and in a menu
        public static void Flat(Graphics g, RectangleF b, float v, float s)
        {
            float x = b.X + b.Width * v, d = (int)Math.Round(16 * s);
            Kit.Fill(g, b, b.Height / 2, Theme.Track);
            Kit.Fill(g, new RectangleF(b.X, b.Y, Math.Max(b.Height, b.Width * v), b.Height), b.Height / 2, Theme.Accent);
            Kit.Dot(g, Theme.Text, x - d / 2, b.Y + b.Height / 2 - d / 2, d, d);
        }
        // id: two numbers of the control's own for its springs
        public static void Glass(GlassPen p, RectangleF b, float v, bool drag, int id, float s)
        {
            int S(float q) => (int)Math.Round(q * s);
            float hold = p.Glide(id, drag ? 1 : 0, 26, .6f), at = p.Glide(id + 1, v, drag ? 50 : 20, drag ? 1 : .7f), clear = Math.Max(0, Math.Min(1, hold));
            float th = S(5) + S(3) * clear, cy = b.Y + b.Height / 2, x = b.X + b.Width * at;
            p.Fill(new RectangleF(b.X, cy - th / 2, b.Width, th), th / 2, Kit.Alpha(Color.White, .20));
            p.Fill(new RectangleF(b.X, cy - th / 2, Math.Max(th, b.Width * at), th), th / 2, Theme.Accent);
            float w = S(29) + S(14) * hold, h = S(18) + S(11) * hold;
            p.Lens(new RectangleF(x - w / 2, cy - h / 2, w, h), h / 2, 1 - .94f * clear, 1 + .1f * clear, .3f + .7f * clear, .98f);
        }
    }

    sealed partial class KitMenu : IGlassy, IScaled
    {
        Form glassOver; GlassHost glass;
        public float GlassScale => s;
        Rectangle Home() => GlassUi.On && glassOver != null && !glassOver.IsDisposed && GlassUi.Of(glassOver) != null ? glassOver.RectangleToScreen(glassOver.ClientRectangle) : Rectangle.Empty;
        void Wear()
        {
            if (!GlassUi.Ready()) return;   // the graphics card isn't there yet: this one opens plain
            glass = GlassUi.Wear(this, glassOver);
            if (glass == null) return;
            glass.Floats = true; glass.ShapeShow = 0;
            glass.Lost = () => { if (!IsDisposed) Render(); };
        }
        // the window itself only has to catch the mouse: one step from invisible
        bool ghost;
        void Ghost()
        {
            if (ghost) return;
            using (var b = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(b)) g.Clear(Color.FromArgb(1, 0, 0, 0));
                Push(b, 255);
            }
            ghost = true;
        }

        // nothing at milky (the blur does the work there), most of the way to solid at clear
        internal static float MenuShade(float clarity) => .82f * Math.Max(0, Math.Min(1, clarity));

        // the icons at the top are one group: the same wash and light as a row's, gliding from icon to icon under them. One that
        // can't be used here stays quiet
        void LightIcons(GlassPen p, Row row, float y, bool hot)
        {
            var acts = row.Icons.Acts;
            bool on = hot && hotIcon >= 0 && hotIcon < acts.Count && acts[hotIcon].On;
            if (on) lastIcon = hotIcon;
            if (lastIcon < 0 || lastIcon >= acts.Count) return;
            var box = IconBox(row, lastIcon, y); box.Inflate(-S(2), -S(1));
            float lit = p.Glide(4, on ? 1 : 0, 26, 1), x = p.Glide(5, box.X, 24, .74f, box.X);
            if (lit < .05f && on) p.SwayOf(5).X = x = box.X;
            if (lit <= .01f) return;
            float red = p.Glide(6, acts[lastIcon].Red ? 1 : 0, 24, 1, acts[lastIcon].Red ? 1 : 0);
            var h = new RectangleF(x, box.Y, box.Width, box.Height);
            p.Fill(h, S(10.7f), Kit.Alpha(Kit.Mix(Color.White, Theme.Red, red), (.10 + .10 * red) * lit));
            p.Spot(new RectangleF(box.X, box.Y, box.Width, box.Height), S(10.7f), on, .9f, "icons");
        }
        int lastIcon = -1;

        void IGlassy.Compose(GlassPen p)
        {
            // it grows out of a 26 px drop where it was opened, and drains back into it
            float t = p.Glide(1, closing ? 0 : 1, closing ? 26 : 19, closing ? 1 : .68f, 0), show = Math.Max(0, Math.Min(1, t * 3)), d = S(26);
            var from = new RectangleF(Math.Max(panel.X, Math.Min(panel.Right - d, grow.X - d / 2)), up ? panel.Bottom - d : panel.Y, d, d);
            float L(float a, float b) => a + (b - a) * t;
            var r = RectangleF.FromLTRB(L(from.Left, panel.Left), L(from.Top, panel.Top), L(from.Right, panel.Right), L(from.Bottom, panel.Bottom));
            float rad = L(d / 2, S(17.6f));
            glass.Shape = r; glass.ShapeR = rad; glass.ShapeShow = show;
            // the clearer the glass, the more of its own shade the menu keeps under its words: over a picture they got lost
            float solid = MenuShade(GlassUi.Clarity);
            if (solid > .004f) { p.At = GlassPen.Page; p.Fill(r, rad, Color.FromArgb((int)(255 * solid * show), Theme.Bg)); }
            p.At = GlassPen.Chrome;
            p.Pane(r, rad);
            float words = Math.Max(0, Math.Min(1, t * 1.8f - .7f));
            if (words <= .01f) return;
            using (p.Cut(r))
            using (p.Part(panel, 1, 0, 0, words))
            using (p.Fade(panel, scroll, maxScroll - scroll))
            {
                float oy = panel.Y - scroll; var ends = p.Soft;
                float lit = p.Glide(2, hot >= 0 ? 1 : 0, 26, 1), hy = p.Glide(3, hot >= 0 ? rows[hot].Y : lastHy, 24, .74f, hot >= 0 ? rows[hot].Y : lastHy);
                if (lit < .05f && hot >= 0) p.SwayOf(3).X = hy = rows[hot].Y;
                if (lit > .01f && !(hot >= 0 && rows[hot].Bare))
                {
                    var h = new RectangleF(panel.X + S(6), oy + hy + S(1), panel.Width - S(12), S(RowH - 2));
                    p.Fill(h, S(10.7f), Kit.Alpha(Color.White, .10 * lit));
                    p.Soft = ends.Near(lit);
                    p.Spot(h, S(10.7f), hot >= 0, .8f);
                    p.Soft = ends;
                }
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    float y = oy + row.Y + (1 - Math.Min(1, t)) * S(3.5f) * (i + 1) * (up ? -1 : 1);
                    if (row.Line) { p.Fill(new RectangleF(panel.X + S(12), y + S(4), panel.Width - S(24), 1), 0, Theme.KitEdge); continue; }
                    if (row.Icons != null) { LightIcons(p, row, y, i == hot); var strip = row; float top = y; p.Record(g => PaintIcons(g, strip, top, false)); continue; }
                    if (row.Slide != null)
                    {
                        p.Text(row.Text, fRow, new RectangleF(panel.X + S(14), y, S(120), row.H), Theme.Text, Ux.L);
                        Slider.Glass(p, Track(row, y), row.Slide.Value, sliding == i, 1000 + 2 * i, s);
                        continue;
                    }
                    if (row.Head)
                    {
                        p.Text(row.Text, fHead, new RectangleF(panel.X + S(14), i == 0 ? y + S(1) : y + S(3), panel.Width - S(28), S(20)), Theme.Sub, Ux.L);
                        if (i == 0 && rows.Count > 1 && !rows[1].Line) p.Fill(new RectangleF(panel.X + S(12), y + row.H - S(3), panel.Width - S(24), 1), 0, Theme.KitEdge);
                        continue;
                    }
                    float over = p.Glide(100 + i, i == hot ? 1 : 0, 24, .74f), press = p.Glide(300 + i, i == down ? 1 : 0, 30, .4f);
                    p.Soft = ends.Near(over);
                    var c = !row.Enabled ? Theme.Dim : row.Red ? Theme.Red : Theme.Text;
                    var tr = new RectangleF(panel.X + S(14 + row.Gutter) + S(2) * over, y, panel.Width - S((row.Sub || row.Accent ? 40 : 26) + row.Gutter), row.H);
                    if (row.Glyph != null) { var gb = new RectangleF(panel.X + S(13), y, S(18), row.H); string gl = row.Glyph; p.Record(g => Refill.Icons.Draw(g, gl, gb, c, S(16))); }
                    using (p.Part(tr, 1 - .04f * press)) p.Text(row.Text, fRow, tr, c, Ux.L);
                    if (row.Note != null) p.Text(row.Note, fNote, new RectangleF(panel.X + S(14), y, panel.Width - S(28), row.H), Theme.Sub, Ux.R);
                    if (row.Sub) p.Lines(Chevron(y, row.H), Theme.Sub, 1.7f * s);
                    else if (row.Accent) p.Lines(Tick(y, row.H), Theme.AccentText, 1.7f * s);
                    p.Soft = ends;
                }
            }
        }
    }

    // the side menu: one pane of glass, with a lens that glides to the page in view
    partial class MainWindow : IGlassy, IScaled
    {
        public float GlassScale => s;
        void IGlassy.Compose(GlassPen p)
        {
            float h = ClientSize.Height, open = (float)NavOpen;
            int layer = p.At;
            p.At = GlassPen.Chrome;
            float lit = p.A;
            p.A = lit * (.55f + .45f * p.Glide(3, asleep ? 0 : 1, 20, 1));
            p.Record(DrawCap);
            p.A = lit;
            // the menu goes while quick look or the player fills the window, and comes back after
            float there = p.Glide(4, Covered ? 0 : 1, 20, 1);
            if (there < .02f) { p.At = layer; return; }
            p.A = lit * there;
            p.Pane(NavBox, S(NavRound), there, .8f);
            p.Ring(NavBox, S(NavRound), Theme.Border, Math.Max(1, s));
            var fb = FoldBox;
            float lh = p.Glide(1, hoverNav == FoldIndex ? 1 : 0, 26, 1), lp = p.Glide(2, hoverNav == FoldIndex && Held(p) ? 1 : 0, 30, .4f);
            var row = new RectangleF(NavPad, LogoY, NavW - 2 * NavPad, S(36));
            using (p.Part(fb, 1 + .02f * lh - .08f * lp))
                p.Record(g => Theme.DrawGlyphLogo(g, new RectangleF(fb.X + (fb.Width - S(28)) / 2f, fb.Y + (fb.Height - S(28)) / 2f, S(28), S(28)), Theme.LogoInk));
            p.Spot(row, S(13), hoverNav == FoldIndex, 1, "fold");
            var was = p.A;
            if (open > .08f)
            {
                p.A = was * Math.Min(1, open * 1.4f);
                using (p.Cut(new RectangleF(0, 0, NavW - S(10), h))) p.Text("Refill", fLogoText, new RectangleF(fb.Right + S(6), fb.Y, S(200), fb.Height), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                p.A = was;
            }
            if (SetUp)
            {
                foreach (int i in NavRows())
                {
                    var r = NavItem(i);
                    bool here = NavOn(i), inside = InManage(i);
                    var drawer = inside ? p.Cut(ManageDrawer) : null;
                    if (inside) p.A = was * (float)ManageT;
                    float mine = p.A;
                    float over = p.Glide(100 + i, i == hoverNav ? 1 : 0, 26, 1), press = p.Glide(200 + i, i == hoverNav && Held(p) ? 1 : 0, 30, .4f);
                    using (p.Part(r, 1 - .05f * press))
                    {
                        var c = here ? Theme.Text : Kit.Mix(Kit.Rgb(0xD4D4D8), Theme.Text, over);
                        int box = S(16); string glyph = NavGlyph(i);
                        var ib = new Rectangle((int)Math.Round(r.X + (r.Width - box) / 2.0 * (1 - open) + S(10) * open), r.Y + (r.Height - box) / 2, box, box);
                        var ink = here ? Theme.AccentText : c;   // the chosen page's icon wears the accent (white on mono)
                        p.Record(g => { if (Icons.Has(glyph)) Icons.Draw(g, glyph, ib, ink, box, 0.1f, 1.6f * s); else Icons.Glyph(g, glyph, fNavIcon, ib, ink); });
                        if (open > .08f)
                        {
                            p.A = mine * Math.Min(1, open * 1.4f);
                            if (i == ManageRow) p.Lines(ManageChevron(r), c, 1.6f * s);
                            using (p.Cut(new RectangleF(0, 0, NavW - S(10), h))) p.Text(NavName(i), fNav, new RectangleF(r.X + S(36) + S(2) * over, r.Y, S(200), r.Height), c, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                            p.A = mine;
                        }
                        p.Record(g => DrawSetupCount(g, i, r, open));
                    }
                    if (!here) p.Spot(r, S(13), i == hoverNav);
                    drawer?.Dispose();
                    p.A = was;
                }
                p.Record(DrawStars);   // the starred list, under the pages
                p.Record(DrawUpdate);
                var r0 = NavItem(page);
                // (a glide of its own after each opening or closing: the highlight then moves as one with its row)
                int key = 100000 + manageTurns;
                float at = p.Glide(key, NavSlot(page), 18, .66f), grow = (float)Math.Min(16 * p.S, Math.Abs(p.SwayOf(key).V) * NavPitch * .022f);
                var lens = NavLens(at + NavDrift);
                if (!GlassUi.Mono) p.Fill(lens, S(13), Kit.Alpha(Theme.Accent, .16));
                p.Lens(new RectangleF(lens.X, lens.Y - grow / 2, lens.Width, lens.Height + grow), S(13), GlassUi.Pill(.10f), GlassPen.RestZoom(r0.Width / p.S), .5f);
            }
            if (VersionFits) p.Text("v" + Application.ProductVersion, fVer, new RectangleF(0, h - S(32), NavW, S(18)), Kit.Rgb(0xB2B2BA), Ux.C);
            p.A = lit;
            p.At = layer;
        }
        bool Held(GlassPen p) => p.Host.Down == this;

        // glass turned on or off in Settings: the colours, the font and every page are made again
        public void GlassSwitched() => Behind(SwitchGlass);
        void SwitchGlass()
        {
            LookOf.ToGlass();   // here and not before: the picture over the change must show the old colours
            var old = Theme.P;
            Theme.SetMode(Theme.ParseMode(LookOf.Theme));
            RethemeQuick(old, Theme.Accent);
            Theme.FreshIcons();
            BackColor = Theme.Bg;
            if (IsHandleCreated) Theme.ApplyTitleBar(Handle);
            Rebuild(Theme.Zoom, false);
            SyncGlass();
        }
        // the window has its glass when it should, and not when it shouldn't (the flat look)
        public void SyncGlass()
        {
            if (!GlassUi.On) { foreach (var h in GlassUi.Hosts.ToArray()) h.Close(); return; }
            var mine = GlassUi.Wear(this);
            mine.Lost = () => { if (GlassUi.Failed && IsHandleCreated) BeginInvoke((Action)(() => { try { GlassSwitched(); } catch (Exception ex) { Log.Crash(ex); } })); };
        }
    }
}
