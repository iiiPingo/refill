using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // 2.2.0: the small (i) beside a setting. Rest the mouse on it for half a second (the kit's tip delay) and a small raised
    // card says in one plain line what the setting does. One tip at a time, shared by every (i).
    static class InfoTip
    {
        static ToolTip tip;
        static Timer delay;
        static Control owner;
        static string text = "";
        static Rectangle area;
        static float scale = 1;
        static bool shown;

        public static string ShowingText => shown ? text : null;   // tests
        public static string WaitingText => !shown && owner != null ? text : null;
        public static Point LastAt;                                 // where it was put (screen coordinates), for tests

        public static void Hover(Control c, Rectangle areaInC, string t, float k)
        {
            if (string.IsNullOrEmpty(t) || c == null) return;
            if (owner == c && text == t && (shown || (delay != null && delay.Enabled))) return;
            Hide();
            owner = c; text = t; area = areaInC; scale = k <= 0 ? 1 : k;
            Ensure();
            delay.Interval = Math.Max(1, (int)Kit.TipDelay);
            delay.Start();
        }

        public static void Leave(Control c) { if (owner == c) Hide(); }

        public static void Hide()
        {
            delay?.Stop();
            if (shown && owner != null && !owner.IsDisposed) { try { var glass = GlassUi.Of(owner); if (glass != null) glass.Tip(owner, null); else tip.Hide(owner); } catch (Exception hid) { Log.Hidden(hid); } }
            shown = false; owner = null;
        }

        // tests: show it at once instead of waiting
        public static void ShowNow() { if (owner != null) Show(); }

        static void Ensure()
        {
            if (tip != null) return;
            tip = new ToolTip { OwnerDraw = true, UseAnimation = false, UseFading = false, ShowAlways = true };
            tip.Popup += (o, e) => { var z = Measure(tip.GetToolTip(e.AssociatedControl) ?? text, scale); e.ToolTipSize = z; };
            tip.Draw += (o, e) =>
            {
                var g = e.Graphics;
                g.Clear(Theme.Raised);
                using (var pen = new Pen(Theme.KitEdge)) g.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
                int px = (int)(10 * scale), py = (int)(7 * scale);
                Ux.Text(g, e.ToolTipText, MainWindow.TipFont(scale), new Rectangle(px, py, e.Bounds.Width - 2 * px, e.Bounds.Height - 2 * py), Theme.Sub, Flags);
            };
            delay = new Timer();
            delay.Tick += (o, e) => { delay.Stop(); Show(); };
        }

        const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top;
        public static Size Measure(string t, float k)
        {
            var z = TextRenderer.MeasureText(t ?? "", MainWindow.TipFont(k), new Size((int)(300 * k), int.MaxValue), Flags);
            return new Size(z.Width + (int)(20 * k) + 2, z.Height + (int)(14 * k));
        }

        static void Show()
        {
            var c = owner;
            if (c == null || c.IsDisposed || !c.IsHandleCreated || !c.Visible) return;
            try
            {
                var size = Measure(text, scale);
                var at = c.PointToScreen(new Point(area.Left, area.Bottom + (int)(6 * scale)));
                var wa = Screen.FromControl(c).WorkingArea;
                if (at.X + size.Width > wa.Right - 6) at.X = Math.Max(wa.Left + 6, wa.Right - 6 - size.Width);
                if (at.Y + size.Height > wa.Bottom - 6) at.Y = c.PointToScreen(new Point(0, area.Top)).Y - size.Height - (int)(6 * scale);   // no room under it: above it
                LastAt = at;
                var glass = GlassUi.Of(c);
                if (glass != null) glass.Tip(c, text, area, true); else tip.Show(text, c, c.PointToClient(at), 30000);
                shown = true;
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
    }

    // the (i) itself, drawn (never typed) and shared by the switch rows, which draw it themselves, and the label rows
    static class InfoMark
    {
        public static void Draw(Graphics g, RectangleF r, double hover, float s)
        {
            var c = Kit.Mix(Theme.Dim, Theme.AccentText, hover);
            if (hover > 0) Kit.Fill(g, r, r.Width / 2, Kit.Alpha(Theme.Accent, .14 * hover));
            Kit.Stroke(g, RectangleF.Inflate(r, -.5f * s, -.5f * s), r.Width / 2, c, Math.Max(1.2f, 1.25f * s));
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            Kit.Dot(g, c, cx - .85f * s, cy - 3.9f * s, 1.7f * s, 1.7f * s);
            Kit.Lines(g, c, Math.Max(1.4f, 1.6f * s), new[] { new PointF(cx, cy - 1.3f * s), new PointF(cx, cy + 3.5f * s) });
        }
    }

    // an (i) beside a label (rows that are not switches)
    sealed class InfoDot : MbControl
    {
        public string Info;
        readonly Tween hover;
        public InfoDot(float scale, string info) : base(scale)
        {
            Info = info;
            Size = new Size(S(18), S(18));
            Cursor = Cursors.Help;
            TakesFocus = false;
            hover = Tween.For(this);
        }
        public double HoverForTest => hover.Value;
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover.Hover(true); InfoTip.Hover(this, new Rectangle(0, 0, Width, Height), Info, TipScale()); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.Hover(false); InfoTip.Leave(this); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); InfoTip.Hover(this, new Rectangle(0, 0, Width, Height), Info, TipScale()); InfoTip.ShowNow(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) InfoTip.Leave(this); }
        float TipScale() => s;
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            InfoMark.Draw(g, new RectangleF(S(1), S(1), Width - S(2), Height - S(2)), hover.Value, s);
            Kit.Hover(g, new RectangleF(S(1), S(1), Width - S(2), Height - S(2)), Height / 2f - S(1), hover.Target > .5);
        }
        protected override void Dispose(bool disposing) { if (disposing) InfoTip.Leave(this); base.Dispose(disposing); }
    }

    // several of a few kinds can be on at once (Videos, Images, Audio, All files): the kit's capsule with a pill on each one
    // that is on, a gap between two of them so they never run together
    sealed partial class MultiPick : MbControl
    {
        public readonly string[] Items;
        const int Gap = 4;
        readonly bool[] on;
        readonly Tween[] onT, hoverT;
        int hover = -1, at;   // at: the part the keyboard is on
        public event Action<int> Toggled;
        public MultiPick(float scale, params string[] items) : base(scale)
        {
            Items = items; on = new bool[items.Length];
            Font = Theme.Word(9.9f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            int w = S(8) + S(Gap) * (Items.Length - 1);
            foreach (var it in items) w += Ux.Wide(it, Font) + S(26);
            Size = new Size(w, S(36));
            onT = items.Select(_ => Tween.For(this)).ToArray(); hoverT = items.Select(_ => Tween.For(this)).ToArray();
        }
        public bool this[int i] { get => on[i]; set { if (on[i] != value) { on[i] = value; onT[i].Snap(value ? 1 : 0); Invalidate(); } } }
        public int Count => Items.Length;
        public int SqueezedWidth { get { int w = S(8) + S(Gap) * (Items.Length - 1); foreach (var it in Items) w += Ux.Wide(it, Font) + S(14); return w; } }
        public void Flip(int i) { on[i] = !on[i]; onT[i].To(on[i] ? 1 : 0, Kit.Slide); Invalidate(); Toggled?.Invoke(i); }
        float[] Widths()
        {
            var w = new float[Items.Length]; float total = 0;
            for (int i = 0; i < Items.Length; i++) { w[i] = Ux.Wide(Items[i], Font) + S(26); total += w[i]; }
            float f = total > 0 ? Math.Max(1, Width - S(8) - S(Gap) * (Items.Length - 1)) / total : 1;
            for (int i = 0; i < w.Length; i++) w[i] *= f;
            return w;
        }
        RectangleF Part(int i, float[] w) { float x = S(4); for (int k = 0; k < i; k++) x += w[k] + S(Gap); return new RectangleF(x, (Height - S(26)) / 2f, w[i], S(26)); }
        public Rectangle PartForTest(int i) => Rectangle.Round(Part(i, Widths()));
        int Hit(Point p) { var w = Widths(); for (int i = 0; i < Items.Length; i++) if (Part(i, w).Contains(p)) return i; return -1; }
        void SetHover(int h) { if (h == hover) return; if (hover >= 0) hoverT[hover].Hover(false); hover = h; if (h >= 0) hoverT[h].Hover(true); Invalidate(); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(Hit(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(-1); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Focus(); if (e.Button != MouseButtons.Left) return; int h = Hit(e.Location); if (h >= 0) { at = h; Flip(h); } }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right) { at = Math.Max(0, Math.Min(Items.Length - 1, at + (e.KeyCode == Keys.Left ? -1 : 1))); Invalidate(); e.Handled = true; }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { Flip(at); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var all = new RectangleF(0.5f, (Height - S(34)) / 2f + 0.5f, Width - 1.5f, S(34) - 1);
            float rad = all.Height / 2, inner = S(13);
            Kit.Fill(g, all, rad, Theme.P.GCard);
            Kit.Stroke(g, all, rad, Theme.Border, Math.Max(1, s));
            var w = Widths();
            for (int i = 0; i < Items.Length; i++)
            {
                var r = Part(i, w);
                double o = Ease.Clamp01(onT[i].Value), h = hoverT[i].Value;
                if (o > 0)
                {
                    Kit.Fill(g, r, inner, Kit.Alpha(Kit.Mix(Theme.Inner, Theme.Accent, .24), o));
                    Kit.Stroke(g, r, inner, Kit.Alpha(Theme.Accent, .4 * o), Math.Max(1, s));
                }
                else if (h > 0) Kit.Fill(g, r, inner, Kit.Alpha(Theme.Accent, .15 * h));
                if (Ring && i == at) Kit.Stroke(g, r, inner, Theme.Sub, Math.Max(1, s));
                Kit.Label(g, Items[i], Font, r, Kit.Mix(Kit.Mix(Theme.Sub, Theme.Text, h), Theme.Text, o), Ux.C);
            }
        }
    }

    // ---------------------------------------------------------------- the list of Settings sections (the second column)
    sealed class SectionItem { public string Key, Title, Glyph; public int Hits = -1; }

    sealed partial class SectionList : MbControl
    {
        public readonly List<SectionItem> Items = new List<SectionItem>();
        int index, hover = -1;
        readonly Tween slide;
        readonly Dictionary<int, KitFeel> feel = new Dictionary<int, KitFeel>();
        readonly Font fText, fIcon, fBadge;
        public event Action<int> Picked;
        public SectionList(float scale) : base(scale)
        {
            fText = Theme.Word(10.5f); fIcon = Theme.SymbolFont(11f); fBadge = Theme.UiSemi(8.25f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            slide = Tween.For(this);
        }
        public int RowH => S(40);
        public int ContentHeight => Items.Count * RowH;
        public int Index { get => index; set { value = Math.Max(0, Math.Min(Math.Max(0, Items.Count - 1), value)); if (index != value) { index = value; slide.To(value, Kit.Slide); Invalidate(); } } }
        public void Snap(int i) { index = Math.Max(0, Math.Min(Math.Max(0, Items.Count - 1), i)); slide.Snap(index); }
        public double SlideForTest => slide.Value;
        public Rectangle ItemRect(int i) => new Rectangle(0, i * RowH, Width, RowH - S(2));
        KitFeel Feel(int i)
        {
            if (!feel.TryGetValue(i, out var f)) feel[i] = f = new KitFeel(this, () => { if (!IsDisposed && IsHandleCreated) Invalidate(); });
            return f;
        }
        int Hit(Point p) { for (int i = 0; i < Items.Count; i++) if (ItemRect(i).Contains(p)) return i; return -1; }
        public void Choose(int i)
        {
            if (i < 0 || i >= Items.Count) return;
            bool was = i == index;
            Index = i;
            if (!was) Picked?.Invoke(i);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = Hit(e.Location);
            if (h == hover) return;
            if (hover >= 0) Feel(hover).Leave();
            hover = h;
            if (h >= 0) Feel(h).Enter();
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover >= 0) Feel(hover).Leave(); hover = -1; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { int h = Hit(e.Location); if (h >= 0) Feel(h).Down(); } }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            foreach (var f in feel.Values) f.Up();
            if (e.Button != MouseButtons.Left) return;
            int h = Hit(e.Location);
            if (h >= 0) { Feel(h).Fire(); Choose(h); }
        }
        protected override bool IsInputKey(Keys k) => k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Down) { Choose(index + 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { Choose(index - 1); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            if (Items.Count == 0) return;
            // the chosen section: the same pill as the side menu's, gliding between rows
            double v = Math.Max(0, Math.Min(Items.Count - 1, slide.Value));
            var pill = new RectangleF(0.5f, (float)(v * RowH) + .5f, Width - 1.5f, RowH - S(2) - 1);
            Kit.Fill(g, pill, S(10), Theme.Inner);
            Kit.Stroke(g, pill, S(10), Ring ? Theme.Sub : Theme.KitEdge, Math.Max(1, s));
            for (int i = 0; i < Items.Count; i++)
            {
                var r = ItemRect(i);
                var it = Items[i];
                var f = Feel(i);
                double h = Anim.Enabled ? f.Hover.Value : (i == hover ? 1 : 0);
                var gs = KitFeel.ScaleAbout(g, r, 1 - .045 * f.Press.Value + .02 * f.BumpNow);
                bool on = i == index;
                if (!on && h > 0) Kit.Fill(g, r, S(10), Kit.Alpha(Theme.Accent, .12 * h));
                Color nc = on ? Theme.Text : Kit.Mix(Theme.Sub, Theme.Text, h);
                Color ic = on ? Theme.AccentText : nc;
                int box = S(16);
                var ib = new Rectangle(r.X + S(10), r.Y + (r.Height - box) / 2, box, box);
                if (Icons.Has(it.Glyph)) Icons.Draw(g, it.Glyph, ib, ic, box, 0.1f, 1.6f * s);
                else Icons.Glyph(g, it.Glyph, fIcon, ib, ic);
                int right = r.Right - S(8);
                if (it.Hits >= 0)
                {
                    string n = it.Hits.ToString();
                    int bw = Math.Max(S(20), Ux.Wide(n, fBadge) + S(12));
                    var br = new Rectangle(right - bw, r.Y + (r.Height - S(18)) / 2, bw, S(18));
                    Kit.Fill(g, br, S(9), it.Hits > 0 ? Kit.Alpha(Theme.Accent, .2) : Theme.Inner);
                    Kit.Label(g, n, fBadge, br, it.Hits > 0 ? Theme.AccentText : Theme.Dim, Ux.C);
                    right = br.X - S(6);
                }
                Kit.Label(g, it.Title, fText, new RectangleF(r.X + S(36), r.Y, Math.Max(0, right - r.X - S(36)), r.Height), it.Hits == 0 ? Theme.Dim : nc,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                g.Restore(gs);
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { foreach (var f in feel.Values) f.Dispose(); fText.Dispose(); fIcon.Dispose(); fBadge.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // a narrow window: the section list folds into one capsule that opens it as a menu
    sealed class SectionDrop : MbControl
    {
        public string Title = "", Glyph = "";
        public Action OpenMenu;
        readonly KitFeel feel;
        readonly Font fText, fIcon;
        public SectionDrop(float scale) : base(scale)
        {
            fText = Theme.Word(10.5f); fIcon = Theme.SymbolFont(11f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            Height = S(36);
            feel = new KitFeel(this);
        }
        public double HoverForTest => feel.Hover.Value;
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); feel.Enter(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); feel.Leave(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) feel.Down(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); feel.Up(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); feel.Fire(); Focus(); OpenMenu?.Invoke(); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Down) { OpenMenu?.Invoke(); e.Handled = true; } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            double h = feel.Hover.Value;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            GlassPen.Of(g)?.Spot(r, r.Height / 2, h > .5);
            Kit.Fill(g, r, r.Height / 2, Kit.Mix(Theme.Inner, Theme.Accent, .14 * h));
            Kit.Stroke(g, r, r.Height / 2, Ring ? Theme.Sub : Kit.Mix(Theme.Border, Theme.Accent, .65 * h), Math.Max(1, s));
            int box = S(16);
            var ib = new Rectangle(S(14), (Height - box) / 2, box, box);
            if (Icons.Has(Glyph)) Icons.Draw(g, Glyph, ib, Theme.AccentText, box, 0.1f, 1.6f * s);
            else Icons.Glyph(g, Glyph, fIcon, ib, Theme.AccentText);
            Kit.Label(g, Title, fText, new RectangleF(S(40), 0, Math.Max(0, Width - S(40) - S(40)), Height), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            // the down arrow, drawn
            float cx = Width - S(22), cy = Height / 2f, a = S(4);
            Kit.Lines(g, Theme.Sub, Math.Max(1.5f, 1.7f * s), new[] { new PointF(cx - a, cy - a / 2), new PointF(cx, cy + a / 2), new PointF(cx + a, cy - a / 2) });
        }
        protected override void Dispose(bool disposing) { if (disposing) { feel.Dispose(); fText.Dispose(); fIcon.Dispose(); } base.Dispose(disposing); }
    }

    // ---------------------------------------------------------------- the health card at the top of General
    sealed class HealthData
    {
        public string EngineValue = "Checking", EngineNote = ""; public bool EngineOk;
        public string ExtValue = "Checking", ExtNote = ""; public bool ExtOk;
        public long Free = -1, Total; public string DiskNote = "";
    }

    sealed class HealthCard : MbControl
    {
        public HealthData Data = new HealthData();
        readonly Font fTitle, fValue, fNote;
        public HealthCard(float scale) : base(scale)
        {
            fTitle = Theme.Body(8.75f); fValue = Theme.UiSemi(11f); fNote = Theme.Body(8.75f);
            Height = S(112);
            TakesFocus = false;
        }
        public void Set(HealthData d) { Data = d; Invalidate(); }
        public static string Gb(long b) => b >= 100L * 1024 * 1024 * 1024 ? (b / (1024.0 * 1024 * 1024)).ToString("0") + " GB" : (b / (1024.0 * 1024 * 1024)).ToString("0.#") + " GB";
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            int col = Width / 3;
            var d = Data;
            Tile(g, 0, col, "Download engine", d.EngineValue, d.EngineNote, d.EngineOk ? Theme.Green : Theme.Dim, true);
            Tile(g, col, col, "Browser extension", d.ExtValue, d.ExtNote, d.ExtOk ? Theme.Green : Theme.Dim, true);
            string v = d.Free < 0 ? "Unknown" : Gb(d.Free) + " free";
            Tile(g, col * 2, Width - col * 2, "Free disk space", v, d.DiskNote, Theme.Text, false);
            if (d.Free >= 0 && d.Total > 0)
            {
                var bar = new RectangleF(col * 2 + S(16), Height - S(17), Width - col * 2 - S(32), S(5));
                Kit.Fill(g, bar, bar.Height / 2, Theme.Track);
                double used = 1 - (double)d.Free / d.Total;
                bool low = d.Free < 5L * 1024 * 1024 * 1024 || (double)d.Free / d.Total < .08;
                Kit.Fill(g, new RectangleF(bar.X, bar.Y, (float)Math.Max(bar.Height, bar.Width * used), bar.Height), bar.Height / 2, low ? Theme.Red : Theme.Accent);
            }
            for (int i = 1; i < 3; i++) Kit.Line(g, Theme.Border, 1, col * i, S(14), col * i, Height - S(14));
        }
        void Tile(Graphics g, int x, int w, string title, string value, string note, Color dot, bool withDot)
        {
            int pad = S(16), left = x == 0 ? 0 : pad;   // the first tile starts where the card's title does
            var fl = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            Kit.Label(g, title, fTitle, new RectangleF(x + left, S(10), w - left - pad, S(20)), Theme.Dim, fl);
            int tx = x + left;
            if (withDot)
            {
                var dr = new RectangleF(tx, S(37), S(9), S(9));
                if (dot.ToArgb() == Theme.Green.ToArgb()) Kit.Halo(g, dr, S(5), dot, .5, s);
                Kit.Fill(g, dr, S(5), dot);
                tx += S(17);
            }
            Kit.Label(g, value, fValue, new RectangleF(tx, S(30), Math.Max(0, x + w - pad - tx), S(24)), Theme.Text, fl);
            // the note may take a second line: with bigger text one line ran into the next column
            if (!string.IsNullOrEmpty(note)) Kit.Label(g, note, fNote, new RectangleF(x + left, S(56), w - left - pad, S(36)), Theme.Dim, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
        protected override void Dispose(bool disposing) { if (disposing) { fTitle.Dispose(); fValue.Dispose(); fNote.Dispose(); } base.Dispose(disposing); }
    }
}
