using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // 2.0.2: the accent row from Echoa. The family colours as juicy discs that grow under the mouse and dip when pressed,
    // with a ring that fades in round the chosen one; the last circle is a custom colour ("+" until one is picked) that opens
    // Refill's own dark colour picker (never the white Windows one).
    class SwatchRow : MbControl, IPictured, ILit
    {
        RectangleF ILit.LitPart(out float rad) { rad = 0; if (hover < 0) return RectangleF.Empty; var c = RectangleF.Inflate(Cell(hover), -S(1), -S(1)); rad = c.Width / 2; return c; }
        public Color Value = Theme.DefaultAccent;
        public event Action<Color> Picked;
        int hover = -1, down = -1;
        Tween[] hovT, selT, pressT;
        public int Count => Theme.Presets.Length + 1;
        public SwatchRow(float scale) : base(scale)
        {
            Height = S(36);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            hovT = new Tween[Count]; selT = new Tween[Count]; pressT = new Tween[Count];
            for (int i = 0; i < Count; i++) { hovT[i] = Tween.For(this); selT[i] = Tween.For(this); pressT[i] = Tween.For(this); }
            AccessibleName = "Accent colour";
        }
        int CellW => Math.Max(1, Math.Min(S(36), Width / Count));
        public Rectangle Cell(int i) => new Rectangle(i * CellW, (Height - CellW) / 2, CellW, CellW);
        public int PreferredWidth => S(36) * Count;
        int CustomIndex => Theme.Presets.Length;
        bool IsPreset => Array.Exists(Theme.Presets, p => p.ToArgb() == Value.ToArgb());
        int Selected => IsPreset ? Array.FindIndex(Theme.Presets, p => p.ToArgb() == Value.ToArgb()) : CustomIndex;
        bool snapped;
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            if (!snapped) { snapped = true; selT[Selected].Snap(1); }
            float k = CellW / (float)S(36);
            for (int i = 0; i < Count; i++)
            {
                var c = Cell(i);
                bool custom = i == CustomIndex;
                bool sel = i == Selected;
                if (sel && selT[i].Target != 1) selT[i].To(1, 200);
                else if (!sel && selT[i].Target != 0) selT[i].To(0, 160);
                Color col = custom ? (IsPreset ? Theme.CardHi : Value) : Theme.Presets[i];
                float hv = (float)hovT[i].Value, sv = (float)selT[i].Value, pv = (float)pressT[i].Value;
                var center = new PointF(c.X + c.Width / 2f, c.Y + c.Height / 2f + pv * 0.7f * s);
                float ring = Math.Max(sv, hv * 0.75f);
                if (ring > 0.02f)
                {
                    float outer = (13.6f + 1.8f * ring - 0.5f * pv) * s * k;
                    Color rc = Theme.Mix(Theme.Mix(Theme.Card, Theme.Text, 0.35f), Theme.Text, sv);
                    using (var pen = new Pen(Color.FromArgb((int)Math.Round(255 * Math.Min(1, ring)), rc), Math.Max(1.5f, 1.8f * s * k)))
                        g.DrawEllipse(pen, center.X - outer + 0.9f * s * k, center.Y - outer + 0.9f * s * k, 2 * outer - 1.8f * s * k, 2 * outer - 1.8f * s * k);
                }
                float r = (10.8f + 1.2f * hv - 0.8f * pv) * s * k;
                var dr = new RectangleF(center.X - r, center.Y - r, 2 * r, 2 * r);
                if (custom && IsPreset)
                {
                    Theme.Tile(g, dr, Theme.Mix(Theme.CardHi, Theme.CardHover, hv), r, s);
                    // a drawn plus, so it sits in the exact middle of its circle at every size
                    Icons.Draw(g, "\uE710", dr, i == hover ? Theme.Text : Theme.Sub, r * 1.25f, 0.085f, 1.2f);
                }
                else
                {
                    if (hv > 0.05f) Theme.Halo(g, dr, r, col, S(2.5f) * k, (int)(60 * hv));
                    Theme.AccentFill(g, dr, r, hv, 255, col);
                }
            }
            if (Ring)
            {
                var c = Cell(hover >= 0 ? hover : Selected);
                Theme.Stroke(g, RectangleF.Inflate(c, -S(1), -S(1)), Theme.Text, c.Width / 2f, Math.Max(1, s));
            }
        }
        int Hit(Point p) { for (int i = 0; i < Count; i++) if (Cell(i).Contains(p)) return i; return -1; }
        void Hover(int h)
        {
            if (h == hover) return;
            if (hover >= 0) hovT[hover].Hover(false);
            hover = h;
            if (h >= 0) hovT[h].Hover(true);
            Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Hover(Hit(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Hover(-1); if (down >= 0) pressT[down].To(0, 160); down = -1; }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            down = Hit(e.Location);
            if (down >= 0) pressT[down].To(1, 70);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (down >= 0) pressT[down].To(0, 260, Ease.OutBack);
            down = -1;
            if (e.Button != MouseButtons.Left) return;
            Choose(Hit(e.Location));
        }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int at = hover >= 0 ? hover : Selected;
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                int n = Math.Max(0, Math.Min(Count - 1, at + (e.KeyCode == Keys.Left ? -1 : 1)));
                if (n < CustomIndex) Choose(n); else Hover(n);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { Choose(at); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        // for tests: what a custom pick does, without the dialog
        public Func<Color, Color?> AskCustom;
        public void Choose(int h)
        {
            if (h < 0 || h >= Count) return;
            if (h < CustomIndex) { Value = Theme.Presets[h]; Invalidate(); Picked?.Invoke(Value); return; }
            Color? got;
            if (AskCustom != null) got = AskCustom(Value);
            else using (var dlg = new ColourDialog(Value, s)) got = dlg.ShowDialog(FindForm()) == DialogResult.OK ? dlg.Value : (Color?)null;
            if (got == null) { Invalidate(); return; }
            Value = Color.FromArgb(255, got.Value);
            Invalidate();
            Picked?.Invoke(Value);
        }
        public void HoverForTest(int i) { Hover(i); if (i >= 0) hovT[i].Snap(1); }
    }

    // Refill's own dark colour picker (from Fizz): a saturation / brightness square, a hue bar, the old and new colour side by
    // side (click the old half to go back), a hex box and the family colours. Enter or OK keeps it, Esc or Cancel doesn't.
    class ColourDialog : DarkDialog
    {
        readonly Color initial;
        readonly ColourPad pad;
        readonly DarkBox hex;
        readonly SwatchStrip strip;
        readonly Preview preview;
        bool settingHex;
        public Color Value => pad.Value;

        public ColourDialog(Color start, float scale) : base("Pick a colour", scale, 412)
        {
            initial = Color.FromArgb(255, start);
            pad = new ColourPad(scale) { Location = new Point(S(24), S(60)), Size = new Size(S(412), S(200)) };
            pad.Value = initial;
            preview = new Preview(scale) { Location = new Point(S(24), S(274)), Size = new Size(S(96), S(36)), Old = initial };
            hex = new DarkBox(scale) { Location = new Point(S(132), S(274)), Size = new Size(S(140), S(36)) };
            hex.Box.MaxLength = 7;
            strip = new SwatchStrip(scale) { Location = new Point(S(24), S(322)), Size = new Size(S(412), S(30)) };
            Controls.Add(pad); Controls.Add(preview); Controls.Add(hex); Controls.Add(strip);
            Buttons("OK", "Cancel", S(364));
            pad.Changed += () => { ShowHex(); preview.New = pad.Value; strip.Now = pad.Value; };
            preview.Back += () => pad.Value = initial;
            strip.Picked += c => pad.Value = c;
            hex.Box.TextChanged += (o, e) => { if (!settingHex && Theme.TryHex(Hexed(hex.Box.Text), out var c)) { pad.SetQuiet(c); preview.New = c; strip.Now = c; } };
            hex.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DialogResult = DialogResult.OK; Close(); } };
            ShowHex();
            preview.New = initial; strip.Now = initial;
        }
        static string Hexed(string t) { t = (t ?? "").Trim(); return t.StartsWith("#") ? t : "#" + t; }
        void ShowHex()
        {
            settingHex = true;
            try { hex.Box.Text = Theme.Hex(pad.Value); hex.Box.SelectionStart = hex.Box.Text.Length; }
            finally { settingHex = false; }
        }
        public void TypeHexForTest(string t) => hex.Box.Text = t;
        public void PickSwatchForTest(int i) => strip.Choose(i);
        public void DragForTest(PointF svFraction, float hueFraction) => pad.SetFractions(svFraction, hueFraction);

        // old | new, side by side
        class Preview : MbControl, IPictured, ILit
        {
            RectangleF ILit.LitPart(out float rad) { rad = S(8); return new RectangleF(0, 0, Width, Height); }
            public Color Old;
            Color now;
            public Color New { get => now; set { now = value; Invalidate(); } }
            public event Action Back;
            public Preview(float scale) : base(scale) { Cursor = Cursors.Hand; }
            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && e.X < Width / 2) Back?.Invoke(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.Back(g, this);
                var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
                using (var path = Theme.Round(r, S(8)))
                {
                    var keep = g.Save();
                    g.SetClip(path);
                    using (var b = new SolidBrush(Old)) g.FillRectangle(b, 0, 0, Width / 2f, Height);
                    using (var b = new SolidBrush(now)) g.FillRectangle(b, Width / 2f, 0, Width / 2f, Height);
                    g.Restore(keep);
                }
                Theme.Lit(g, r, S(8), s);
            }
        }

        // the family colours, smaller, inside the dialog
        class SwatchStrip : MbControl, IPictured, ILit
        {
            RectangleF ILit.LitPart(out float rad) { rad = 0; if (hover < 0) return RectangleF.Empty; var d = RectangleF.Inflate(Disc(hover), S(3), S(3)); rad = d.Width / 2; return d; }
            Color now;
            public Color Now { get => now; set { now = value; Invalidate(); } }
            public event Action<Color> Picked;
            int hover = -1;
            public SwatchStrip(float scale) : base(scale) { Cursor = Cursors.Hand; }
            float CellW => Width / (float)Theme.Presets.Length;
            RectangleF Disc(int i)
            {
                float d = Math.Min(CellW - S(6), Height - S(6));
                return new RectangleF(i * CellW + (CellW - d) / 2f, (Height - d) / 2f, d, d);
            }
            int Hit(Point p) { int i = (int)(p.X / CellW); return i >= 0 && i < Theme.Presets.Length ? i : -1; }
            public void Choose(int i) { if (i < 0 || i >= Theme.Presets.Length) return; Picked?.Invoke(Theme.Presets[i]); }
            protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = Hit(e.Location); if (h != hover) { hover = h; Invalidate(); } }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
            protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left) Choose(Hit(e.Location)); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.Back(g, this);
                for (int i = 0; i < Theme.Presets.Length; i++)
                {
                    var d = Disc(i);
                    var c = Theme.Presets[i];
                    if (c.ToArgb() == now.ToArgb() || i == hover)
                        using (var pen = new Pen(c.ToArgb() == now.ToArgb() ? Theme.Text : Theme.Sub, Math.Max(1.5f, S(1.6f))))
                            g.DrawEllipse(pen, d.X - S(2.5f), d.Y - S(2.5f), d.Width + S(5), d.Height + S(5));
                    Theme.AccentFill(g, d, d.Width / 2, i == hover ? 1 : 0, 255, c);
                }
            }
        }
    }

    // the saturation / brightness square and the hue bar beside it
    class ColourPad : MbControl, IPictured
    {
        float hue, sat, val;
        Bitmap svCache, hueCache;
        float svHue = -1;
        Size svSize, hueSize;
        int drag;   // 1 the square, 2 the hue bar
        public event Action Changed;
        public ColourPad(float scale) : base(scale) { Cursor = Cursors.Hand; }
        public Color Value { get => FromHsv(hue, sat, val); set { ToHsv(value, out hue, out sat, out val); Invalidate(); Changed?.Invoke(); } }
        public void SetQuiet(Color c) { ToHsv(c, out hue, out sat, out val); Invalidate(); }
        public void SetFractions(PointF sv, float h) { sat = Clamp01(sv.X); val = 1 - Clamp01(sv.Y); hue = Clamp01(h) * 359.999f; Invalidate(); Changed?.Invoke(); }
        Rectangle SvRect => new Rectangle(0, 0, Width - S(46), Height);
        Rectangle HueRect => new Rectangle(Width - S(30), 0, S(30), Height);
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (SvRect.Contains(e.Location)) { drag = 1; PickSv(e.Location); Capture = true; }
            else if (HueRect.Contains(e.Location)) { drag = 2; PickHue(e.Y); Capture = true; }
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag == 1) PickSv(e.Location); else if (drag == 2) PickHue(e.Y); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = 0; Capture = false; }
        void PickSv(Point p)
        {
            var r = SvRect;
            sat = Clamp01((p.X - r.X) / (float)Math.Max(1, r.Width - 1));
            val = 1f - Clamp01((p.Y - r.Y) / (float)Math.Max(1, r.Height - 1));
            Invalidate(); Changed?.Invoke();
        }
        void PickHue(int y)
        {
            var r = HueRect;
            hue = Clamp01((y - r.Y) / (float)Math.Max(1, r.Height - 1)) * 359.999f;
            Invalidate(); Changed?.Invoke();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Back(g, this);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var sv = SvRect; var hr = HueRect;
            EnsureSv(sv.Size); EnsureHue(hr.Size);
            Clipped(g, sv, S(8), svCache);
            Clipped(g, hr, S(6), hueCache);
            float cx = sv.X + sat * (sv.Width - 1), cy = sv.Y + (1 - val) * (sv.Height - 1), rr = S(7);
            using (var p1 = new Pen(Color.FromArgb(160, 0, 0, 0), S(3))) g.DrawEllipse(p1, cx - rr, cy - rr, rr * 2, rr * 2);
            using (var p2 = new Pen(Color.White, Math.Max(1.5f, S(1.6f)))) g.DrawEllipse(p2, cx - rr, cy - rr, rr * 2, rr * 2);
            float hy = hr.Y + hue / 360f * (hr.Height - 1);
            var knob = new RectangleF(hr.X - S(3), hy - S(3), hr.Width + S(6), S(6));
            Theme.Fill(g, knob, Color.White, S(3));
            Theme.Stroke(g, knob, Color.FromArgb(140, 0, 0, 0), S(3));
        }
        void Clipped(Graphics g, Rectangle r, float rad, Bitmap b)
        {
            using (var path = Theme.Round(r, rad))
            {
                var keep = g.Save();
                g.SetClip(path);
                g.DrawImageUnscaled(b, r.Location);
                g.Restore(keep);
            }
            Theme.Lit(g, r, rad, s);
        }
        void EnsureSv(Size size)
        {
            if (svCache != null && svHue == hue && svSize == size) return;
            svCache?.Dispose();
            int w = Math.Max(1, size.Width), h = Math.Max(1, size.Height);
            svCache = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = svCache.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new int[w];
                for (int y = 0; y < h; y++)
                {
                    float v = 1f - y / (float)Math.Max(1, h - 1);
                    for (int x = 0; x < w; x++) row[x] = FromHsv(hue, x / (float)Math.Max(1, w - 1), v).ToArgb();
                    Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, w);
                }
            }
            finally { svCache.UnlockBits(data); }
            svHue = hue; svSize = size;
        }
        void EnsureHue(Size size)
        {
            if (hueCache != null && hueSize == size) return;
            hueCache?.Dispose();
            int w = Math.Max(1, size.Width), h = Math.Max(1, size.Height);
            hueCache = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(hueCache))
                for (int y = 0; y < h; y++)
                    using (var p = new Pen(FromHsv(y / (float)Math.Max(1, h - 1) * 359.999f, 1, 1))) g.DrawLine(p, 0, y, w, y);
            hueSize = size;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { svCache?.Dispose(); svCache = null; hueCache?.Dispose(); hueCache = null; }
            base.Dispose(disposing);
        }

        static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
        public static void ToHsv(Color c, out float h, out float s, out float v)
        {
            float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
            float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            v = max;
            s = max <= 0 ? 0 : d / max;
            if (d <= 0) { h = 0; return; }
            if (max == r) h = 60f * (((g - b) / d) % 6f);
            else if (max == g) h = 60f * ((b - r) / d + 2f);
            else h = 60f * ((r - g) / d + 4f);
            if (h < 0) h += 360f;
            if (h >= 360f) h -= 360f;
        }
        public static Color FromHsv(float h, float s, float v)
        {
            h = ((h % 360f) + 360f) % 360f;
            s = Clamp01(s); v = Clamp01(v);
            float c = v * s, x = c * (1 - Math.Abs((h / 60f) % 2f - 1)), m = v - c;
            float r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            int B(float f) { int i = (int)Math.Round(f * 255f); return i < 0 ? 0 : i > 255 ? 255 : i; }
            return Color.FromArgb(255, B(r + m), B(g + m), B(b + m));
        }
    }
}
