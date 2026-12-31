using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // DrinkUIKit's floating menu (Popups.cs DrawMenu) as a real window, so it can reach past Refill's edges.
    // Menus are still built as a ToolStripDropDown (Item, Head, Sep), and Pop hands them here. The window is layered with
    // per-pixel alpha, so the rounded panel and its soft shadow sit on whatever is behind, and it opens the kit's way:
    // fades in over 170 ms (Snappy pace), rises 6 px and grows from .96 out of the point that was clicked; one highlight
    // glides between rows, a press nudges the row's text, and closing fades it back out. With animations off it just
    // appears and goes. Rows are compact; a file menu has its five icons on top (FileMenu.cs), and a row with rows of its
    // own opens them in a second panel beside it, which never takes the focus from the first.
    sealed partial class KitMenu : Form
    {
        sealed class Row
        {
            public string Text, Tip, Note, Glyph;   // a small picture before its name (ToolStripItem.ImageKey)
            public int Gutter;                       // room for one, in every row of a menu that has any
            public bool Head, Line, Enabled, Accent, Red, Sub;
            public ToolStripItem Item;
            public IconStrip Icons;
            public SliderStrip Slide;
            public bool Bare => Icons != null || Slide != null;   // no highlight runs under it
            public float Y, H;
            public bool Pickable => Icons != null ? Icons.Acts.Any(a => a.On) : !Head && !Line && Enabled;
        }

        public static KitMenu Current;

        // the menu built from this drop-down is on screen right now (a later one, or a click that closed it, makes this false)
        public static bool IsOpen(ToolStripDropDown m) => Current != null && !Current.IsDisposed && !Current.closing && ReferenceEquals(Current.src, m);
        // takes it off the screen when it is still up
        public static void Shut(ToolStripDropDown m) { if (IsOpen(m)) Current.Dismiss(); }
        // the mouse is on the menu itself (not on the shadow round it)
        public static bool Under(ToolStripDropDown m, Point screen) => IsOpen(m) && Current.RectangleToScreen(Rectangle.Round(Current.panel)).Contains(screen);
        // a slider on show moves along with what changed its value elsewhere
        public void Follow(SliderStrip it, float v) { if (!closing && rows.Any(r => r.Slide == it)) { it.Value = (float)Ease.Clamp01(v); Render(); } }
        public static bool Layered => Environment.OSVersion.Platform == PlatformID.Win32NT;

        readonly ToolStripDropDown src;
        readonly List<Row> rows = new List<Row>();
        readonly float s;
        readonly Font fRow, fHead, fNote;
        readonly Tween openT, onT, hyT;
        readonly Spring pressT;
        readonly ToolTip tip = new ToolTip { InitialDelay = 500, ReshowDelay = 100 };
        RectangleF panel;     // in window coordinates
        PointF grow;          // where it grows from, in window coordinates
        bool up, closing;
        int hot = -1, down = -1, pressed = -1;
        float scroll, maxScroll, lastHy;
        int M => S(12);       // room round the panel for the shadow and the grow
        int S(float v) => (int)Math.Round(v * s);

        readonly bool keep;   // tests: leave the menu as it was
        // a side menu: the panel beside one row of `owner`. It never takes the focus, and the keys reach it through the owner
        readonly KitMenu owner;
        KitMenu child;
        int childRow = -1, subWant = -1, hotIcon = -1;
        bool childKeys;                 // the arrow keys are inside the side menu
        Timer subTimer;
        KitMenu Root => owner == null ? this : owner.Root;

        const int PadY = 6, RowH = 28, IconH = 36, SlideH = 40, HeadFirst = 28, HeadH = 24, LineH = 9;

        KitMenu(ToolStripDropDown m, bool keep = false, KitMenu owner = null)
        {
            src = m; this.keep = keep || owner != null; this.owner = owner;   // a side menu's rows belong to the menu under it
            s = owner?.s ?? (m.Renderer as RoundRenderer)?.Scale ?? 1f;
            // the kit draws menu rows and the title bold (13 and 12.5 px)
            // the first menu in the title face, a side menu and every grey word in the plain one
            using (var semi = Theme.UiSemi(9.5f))
            using (var plain = Theme.Body(9.5f))
            {
                var face = owner == null ? semi : plain;
                float size = owner == null ? 13 : 12.25f;
                fRow = new Font(face.FontFamily, size * s, face.Style, GraphicsUnit.Pixel);
                fHead = new Font(face.FontFamily, (size - 1) * s, face.Style, GraphicsUnit.Pixel);
                fNote = new Font(plain.FontFamily, 11.5f * s, plain.Style, GraphicsUnit.Pixel);
            }
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            // a side menu is on top through its window style alone: setting TopMost brings the new window to the front, which took
            // the focus from the menu under it, and that closed both the moment the side menu opened
            TopMost = owner == null || !Layered;
            KeyPreview = true;
            if (!keep && GlassUi.On) glassOver = Form.ActiveForm;
            if (owner != null) glassOver = owner.glassOver;
            Action draw = () => { if (!IsDisposed) Render(); };
            openT = new Tween(0, () => { if (closing && openT != null && openT.Value <= 0.001) Finish(); else draw(); });
            onT = new Tween(0, draw); hyT = new Tween(0, draw); pressT = new Spring(0, draw);
            Build();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                if (Layered) p.ExStyle |= 0x80000 | 0x80 | 0x8;   // WS_EX_LAYERED | TOOLWINDOW | TOPMOST
                if (Layered && owner != null) p.ExStyle |= 0x08000000;   // WS_EX_NOACTIVATE
                return p;
            }
        }
        protected override bool ShowWithoutActivation => owner != null;
        protected override void WndProc(ref Message m)
        {
            if (owner != null && m.Msg == 0x21) { m.Result = (IntPtr)3; return; }   // a click on a side menu: MA_NOACTIVATE
            base.WndProc(ref m);
        }

        // the rows: compact (28), a title of 28, the icon row of 36, separators of 9
        void Build()
        {
            float y = PadY, w = 176;
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                for (int i = 0; i < src.Items.Count; i++)
                {
                    var it = src.Items[i];
                    var r = new Row { Item = it, Text = it.Text, Tip = it.ToolTipText, Enabled = it.Enabled };
                    if (it is IconStrip strip) { r.Icons = strip; r.H = IconH; w = Math.Max(w, strip.Acts.Count * 34 + 12); }
                    else if (it is SliderStrip slide) { r.Slide = slide; r.H = SlideH; w = Math.Max(w, 232); }
                    else if (it is ToolStripSeparator) { r.Line = true; r.H = LineH; }
                    else if (it is ToolStripLabel) { r.Head = true; r.H = i == 0 ? HeadFirst : HeadH; }
                    else
                    {
                        r.H = Math.Max(RowH, (float)Math.Ceiling(fRow.GetHeight(g) / s) + 10);
                        r.Glyph = string.IsNullOrEmpty(it.ImageKey) ? null : it.ImageKey;
                        r.Accent = it.ForeColor == Theme.Accent;
                        r.Red = it.ForeColor == Theme.Red;
                        r.Sub = it is ToolStripMenuItem mi && mi.HasDropDownItems;
                        // "Quick look  (Space)": the remark stands grey at the right edge
                        int cut = (r.Text ?? "").LastIndexOf("  (", StringComparison.Ordinal);
                        if (cut > 0 && r.Text.EndsWith(")") && !r.Sub && !r.Accent) { r.Note = r.Text.Substring(cut).Trim(' ', '(', ')'); r.Text = r.Text.Substring(0, cut).TrimEnd(); }
                    }
                    if (!r.Line && !r.Bare) w = Math.Max(w, g.MeasureString(r.Text ?? "", r.Head ? fHead : fRow).Width / s + NoteW(g, r) + (r.Head ? 30 : r.Sub || r.Accent ? 52 : 34));
                    rows.Add(r);
                }
            }
            if (rows.Any(r => r.Glyph != null)) { foreach (var r in rows) if (!r.Head && !r.Line && !r.Bare) r.Gutter = 26; w += 26; }
            // a separator never starts or ends a menu, and two never meet
            for (int i = rows.Count - 1; i >= 0; i--)
                if (rows[i].Line && (i == 0 || i == rows.Count - 1 || rows[i - 1].Line)) rows.RemoveAt(i);
            y = PadY;
            foreach (var r in rows) { r.Y = y; y += r.H; }
            // a long file name is cut with "…" rather than making the whole menu wide
            float words = rows.Where(r => !r.Head && !r.Line && !r.Bare).Select(r => Ux.Wide(r.Text, fRow, TextFormatFlags.Default) / s + (r.Note == null ? 0 : TextRenderer.MeasureText(r.Note, fNote).Width / s + 18) + 52).DefaultIfEmpty(0).Max();
            w = Math.Min(w, Math.Max(280, Math.Min(440, words)));
            panel = new RectangleF(0, 0, (float)Math.Round(w * s), (float)Math.Round((y + PadY) * s));
            foreach (var r in rows) { r.Y *= s; r.H *= s; }
        }

        float NoteW(Graphics g, Row r) => r.Note == null ? 0 : g.MeasureString(r.Note, fNote).Width / s + 18;

        // the cell of one icon, inside the panel
        RectangleF IconBox(Row r, int i, float top)
        {
            float w = (panel.Width - S(12)) / r.Icons.Acts.Count;
            return new RectangleF(panel.X + S(6) + i * w, top + S(2), w, r.H - S(4));
        }

        void PaintIcons(Graphics g, Row row, float y, bool lit)
        {
            for (int i = 0; i < row.Icons.Acts.Count; i++)
            {
                var a = row.Icons.Acts[i];
                var box = IconBox(row, i, y);
                if (lit && i == hotIcon) Kit.Fill(g, RectangleF.Inflate(box, -S(1), 0), S(8), a.Red && a.On ? Kit.Alpha(Theme.Red, .22) : Theme.MenuHi);
                Refill.Icons.Draw(g, a.Glyph, box, !a.On ? Kit.Alpha(Theme.Dim, .55) : a.Red ? Theme.Red : Theme.Text, 17 * s);
            }
        }

        // a slider's track, inside the panel: its words stand where every row's do, its knob ends at the ticks' edge
        RectangleF Track(Row r, float top) => RectangleF.FromLTRB(panel.X + S(14) + (float)Math.Ceiling(GlassPen.Wide(r.Text, fRow)) + S(28), top + r.H / 2 - S(2.5f), panel.Right - S(28), top + r.H / 2 + S(2.5f));
        void PaintSlide(Graphics g, Row r, float y, StringFormat fmt)
        {
            using (var b = new SolidBrush(Theme.Text)) g.DrawString(r.Text, fRow, b, new RectangleF(panel.X + S(14), y, S(120), r.H), fmt);
            Slider.Flat(g, Track(r, y), r.Slide.Value, s);
        }
        int sliding = -1;
        void SlideTo(int i, float v)
        {
            v = (float)Ease.Clamp01(v);
            var it = rows[i].Slide;
            if (v == it.Value) return;
            it.Value = v;
            try { it.Moved?.Invoke(v); } catch (Exception ex) { Log.Crash(ex); }
            Render();
        }
        void SlideAt(int x) { var t = Track(rows[sliding], 0); SlideTo(sliding, (x - t.X) / Math.Max(1, t.Width)); }
        void SlideDone(int i) { try { rows[i].Slide.Set?.Invoke(rows[i].Slide.Value); } catch (Exception ex) { Log.Crash(ex); } }

        PointF[] Chevron(float y, float h) => new[] { new PointF(panel.Right - S(17), y + h / 2 - S(4)), new PointF(panel.Right - S(13), y + h / 2), new PointF(panel.Right - S(17), y + h / 2 + S(4)) };
        PointF[] Tick(float y, float h) => new[] { new PointF(panel.Right - S(25), y + h / 2), new PointF(panel.Right - S(21), y + h / 2 + S(4)), new PointF(panel.Right - S(13), y + h / 2 - S(4)) };

        // ---------------------------------------------------------------- opening
        // at: the corner the menu hangs from. flipY: where it flips to when there's no room below (its bottom sits there).
        // aboveLeft: the tray's menu, whose bottom right corner sits at the point.
        public static void Open(ToolStripDropDown m, Point at, int flipY = int.MinValue, bool aboveLeft = false)
        {
            if (!Layered) { if (aboveLeft) m.Show(at, ToolStripDropDownDirection.AboveLeft); else m.Show(at); return; }
            Current?.CloseNow();
            var k = new KitMenu(m);
            Current = k;
            k.Place(at, flipY == int.MinValue ? at.Y : flipY, aboveLeft);
            if (GlassUi.On) k.Wear();
            k.Show();
            try { Native.SetForegroundWindow(k.Handle); } catch (Exception hid) { Log.Hidden(hid); }   // so a click anywhere else closes it (the tray's too)
            k.Activate();
            k.Render();
            k.openT.To(1, Kit.MenuFade);
            k.glass?.Wake();
        }

        void Place(Point at, int flipY, bool aboveLeft)
        {
            var wa = Screen.FromPoint(at).WorkingArea;
            var home = Home();   // the glass bends the window's own picture, so the menu stays inside it when it fits
            if (home.Width > panel.Width + 2 * S(8) && home.Height > panel.Height + 2 * S(8)) wa = home;
            int edge = S(8);
            float h = panel.Height, w = panel.Width;
            float room = wa.Height - 2 * edge;
            if (h > room) { maxScroll = h - room; h = room; panel.Height = h; }
            float x = aboveLeft ? at.X - w : at.X;
            if (!aboveLeft && x + w > wa.Right - edge) x = at.X - w;   // no room to the right: it opens to the left of the click
            x = Math.Max(wa.Left + edge, Math.Min(x, wa.Right - w - edge));
            up = aboveLeft || at.Y + h > wa.Bottom - edge;
            float y = up ? Math.Max(wa.Top + edge, (aboveLeft ? at.Y : flipY) - h) : at.Y;
            // the window is the panel plus a margin for the shadow and the grow
            Bounds = new Rectangle((int)x - M, (int)y - M, (int)w + 2 * M, (int)h + 2 * M);
            panel = new RectangleF(M, M, w, h);
            grow = new PointF(Math.Max(panel.X, Math.Min(at.X - Left, panel.Right)), up ? panel.Bottom : panel.Y);
        }

        // ---------------------------------------------------------------- side menus
        // beside the parent's panel (screen coordinates), level with the row; to the left when there's no room on the right
        void PlaceBeside(Rectangle parent, int rowTop)
        {
            var wa = Screen.FromRectangle(parent).WorkingArea;
            var home = Home();
            if (home.Width > panel.Width + parent.Width + S(16) && home.Height > panel.Height + S(16)) wa = home;
            int edge = S(8);
            float h = Math.Min(panel.Height, wa.Height - 2 * edge), w = panel.Width;
            if (panel.Height > h) { maxScroll = panel.Height - h; panel.Height = h; }
            float x = parent.Right - S(2);
            bool left = x + w > wa.Right - edge;
            if (left) x = parent.Left - w + S(2);
            x = Math.Max(wa.Left + edge, x);
            float y = Math.Max(wa.Top + edge, Math.Min(rowTop - S(PadY), wa.Bottom - h - edge));
            Bounds = new Rectangle((int)x - M, (int)y - M, (int)w + 2 * M, (int)h + 2 * M);
            panel = new RectangleF(M, M, w, h);
            up = false;
            grow = new PointF(left ? panel.Right : panel.X, Math.Max(panel.Y, Math.Min(rowTop - Top + S(14), panel.Bottom)));
        }

        void OpenSub(int i, bool keys)
        {
            if (i < 0 || i >= rows.Count || !rows[i].Sub || !rows[i].Enabled || closing) return;
            subTimer?.Stop(); subWant = -1;
            if (child == null || childRow != i)
            {
                CloseSub();
                var k = new KitMenu(((ToolStripMenuItem)rows[i].Item).DropDown, false, this);
                child = k; childRow = i;
                k.PlaceBeside(new Rectangle(Left + (int)panel.X, Top + (int)panel.Y, (int)panel.Width, (int)panel.Height), Top + (int)(panel.Y + rows[i].Y - scroll));
                if (GlassUi.On) k.Wear();
                k.Show(this);
                k.Render();
                k.openT.To(1, Kit.MenuFade);
                k.glass?.Wake();
            }
            if (child == null) return;   // another window came to the front while it opened, and that closed the menu
            childKeys = keys;
            if (keys && child.hot < 0) child.Step(1);
            Render();
        }

        void CloseSub()
        {
            var k = child;
            child = null; childRow = -1; childKeys = false;
            if (k != null && !k.IsDisposed) k.Dismiss();
        }

        // the mouse rests on a row: after a moment its side menu opens, or the one that's open goes
        void Rest(int i)
        {
            bool sub = i >= 0 && rows[i].Sub;
            int want = sub ? i : -1;
            if (i < 0 || want == childRow) { subTimer?.Stop(); subWant = -1; return; }
            subWant = want;
            if (subTimer == null)
            {
                subTimer = new Timer();
                subTimer.Tick += (o, e) => { subTimer.Stop(); if (closing) return; if (subWant >= 0) OpenSub(subWant, false); else CloseSub(); };
            }
            subTimer.Stop();
            subTimer.Interval = sub ? 140 : 280;   // long enough to cross a row on the way into the side menu
            subTimer.Start();
        }

        // ---------------------------------------------------------------- drawing
        public static Bitmap RenderForTest(ToolStripDropDown m, double a, int hot, Size? at = null)
        {
            using (var k = new KitMenu(m, true))
            {
                k.panel = new RectangleF(k.M, k.M, k.panel.Width, k.panel.Height);
                k.grow = new PointF(k.panel.X, k.panel.Y);
                k.hot = hot;
                if (hot >= 0) { k.onT.Snap(1); k.hyT.Snap(k.rows[hot].Y); }
                var b = new Bitmap((int)k.panel.Width + 2 * k.M, (int)k.panel.Height + 2 * k.M, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(b)) k.Paint(g, a);
                return b;
            }
        }
        public static Size RowSizeForTest(ToolStripDropDown m, int i) { using (var k = new KitMenu(m, true)) return i < k.rows.Count ? new Size((int)k.panel.Width, (int)k.rows[i].H) : new Size(-k.rows.Count, -m.Items.Count); }
        // the rows whose words don't fit the menu as it is drawn (a file's name at the top may be cut, a row's never)
        public static List<string> CutForTest(ToolStripDropDown m)
        {
            using (var k = new KitMenu(m, true))
                return k.rows.Where(r => !r.Head && !r.Line && !r.Bare && Math.Max(TextRenderer.MeasureText(r.Text ?? "", k.fRow, Size.Empty, Ux.L).Width, GlassPen.Wide(r.Text ?? "", k.fRow)) + (r.Note == null ? 0 : GlassPen.Wide(r.Note, k.fNote) + k.S(8)) > k.panel.Width - k.S(r.Sub || r.Accent ? 40 : 26)).Select(r => r.Text).ToList();
        }
        public static Size SizeForTest(ToolStripDropDown m) { using (var k = new KitMenu(m, true)) return new Size((int)k.panel.Width, (int)k.panel.Height); }
        // what a letter would do: the text of what it picks, "~text" when it only moves to it (several start with that letter)
        public static string LetterForTest(ToolStripDropDown m, char c)
        {
            using (var k = new KitMenu(m, true))
            {
                var hits = k.Starting(c);
                if (hits.Count == 0) return "";
                var (row, icon) = hits[0];
                return (hits.Count > 1 ? "~" : "") + (icon >= 0 ? k.rows[row].Icons.Acts[icon].Name : k.rows[row].Text);
            }
        }

        void Paint(Graphics g, double a)
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            // rises 6 px into place (from below when it opens upward) and grows from .96 out of the clicked point
            g.TranslateTransform(0, (float)((up ? 1 : -1) * (1 - a) * S(6)));
            float k = (float)(.96 + .04 * a);
            g.TranslateTransform(grow.X, grow.Y); g.ScaleTransform(k, k); g.TranslateTransform(-grow.X, -grow.Y);

            var r = panel;
            float rad = S(14);
            Kit.Halo(g, r, rad, Color.Black, .5, s);
            Kit.Fill(g, r, rad, Theme.Raised);
            Kit.Stroke(g, r, rad, Theme.KitEdge, Math.Max(1, s));
            using (var clip = Kit.Round(r, rad)) g.SetClip(clip, CombineMode.Intersect);
            float oy = r.Y - scroll;

            // the highlight first, so it slides under the text
            double shown = onT.Value;
            if (shown > 0 && !(hot >= 0 && rows[hot].Bare)) Kit.Fill(g, new RectangleF(r.X + S(6), (float)(oy + hyT.Value + S(1)), r.Width - S(12), S(RowH - 2)), S(8), Kit.Alpha(Theme.MenuHi, shown));

            using (var pen = new Pen(Theme.KitEdge, Math.Max(1, s)))
            using (var fmt = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    float y = oy + row.Y;
                    if (row.Line) { g.DrawLine(pen, r.X + S(12), y + S(4), r.Right - S(12), y + S(4)); continue; }
                    if (row.Icons != null) { PaintIcons(g, row, y, i == hot); continue; }
                    if (row.Slide != null) { PaintSlide(g, row, y, fmt); continue; }
                    if (row.Head)
                    {
                        float ty = i == 0 ? y + S(1) : y + S(3);
                        using (var b = new SolidBrush(Theme.Sub)) g.DrawString(row.Text, fHead, b, new RectangleF(r.X + S(14), ty, r.Width - S(28), S(20)), fmt);
                        if (i == 0 && rows.Count > 1 && !rows[1].Line) g.DrawLine(pen, r.X + S(12), y + row.H - S(3), r.Right - S(12), y + row.H - S(3));
                        continue;
                    }
                    float nudge = i == pressed ? (float)(pressT.Value * 2 * s) : 0;
                    Color c = !row.Enabled ? Theme.Dim : row.Red ? Theme.Red : row.Accent ? Theme.AccentText : Theme.Text;
                    using (var b = new SolidBrush(c)) g.DrawString(row.Text, fRow, b, new RectangleF(r.X + S(14 + row.Gutter) + nudge, y, r.Width - S((row.Sub || row.Accent ? 40 : 26) + row.Gutter), row.H), fmt);
                    if (row.Glyph != null) Refill.Icons.Draw(g, row.Glyph, new RectangleF(r.X + S(13) + nudge, y, S(18), row.H), c, S(16));
                    if (row.Note != null)
                        using (var b = new SolidBrush(Theme.Sub))
                        using (var far = new StringFormat(fmt) { Alignment = StringAlignment.Far }) g.DrawString(row.Note, fNote, b, new RectangleF(r.X + S(14), y, r.Width - S(28), row.H), far);
                    if (row.Accent || row.Sub)
                        using (var p = new Pen(row.Sub ? Theme.Sub : Theme.AccentText, 1.7f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            g.DrawLines(p, row.Sub ? Chevron(y, row.H) : Tick(y, row.H));
                }
            }
            if (maxScroll > 0) ListEnds.Over(g, RectangleF.Inflate(r, -Math.Max(1, s), -Math.Max(1, s)), Theme.Raised, scroll, maxScroll - scroll, s);
            g.ResetClip();
        }

        void Render()
        {
            if (IsDisposed || !IsHandleCreated || Width <= 0 || Height <= 0) return;
            if (glass != null && glass.Alive) { Ghost(); glass.Wake(); return; }
            try
            {
                using (var b = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(b)) Paint(g, Ease.Clamp01(openT.Value));
                    Push(b, (byte)Math.Round(255 * Ease.Clamp01(openT.Value)));
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ---------------------------------------------------------------- input
        int RowAt(Point p)
        {
            if (!panel.Contains(p)) return -1;
            float y = p.Y - panel.Y + scroll;
            for (int i = 0; i < rows.Count; i++) if (y >= rows[i].Y && y < rows[i].Y + rows[i].H) return rows[i].Pickable || rows[i].Icons != null ? i : -1;
            return -1;
        }
        int IconAt(int row, Point p)
        {
            if (row < 0 || rows[row].Icons == null) return -1;
            for (int i = 0; i < rows[row].Icons.Acts.Count; i++) { var b = IconBox(rows[row], i, 0); if (p.X >= b.Left && p.X < b.Right) return i; }
            return -1;
        }

        void Hot(int i, int icon = -1)
        {
            if (i == hot && icon == hotIcon) return;
            bool sameRow = i == hot;
            hot = i; hotIcon = icon;
            if (i >= 0)
            {
                if (!sameRow)
                {
                    if (onT.Value < .05) hyT.Snap(rows[i].Y);   // appears where it is, then glides
                    lastHy = rows[i].Y;
                    hyT.To(lastHy, 170);
                    onT.To(1, 150);
                }
                var box = icon >= 0 ? IconBox(rows[i], icon, panel.Y - scroll + rows[i].Y) : new RectangleF(panel.X, panel.Y - scroll + rows[i].Y, panel.Width, rows[i].H);
                Hints.Set(tip, this, icon >= 0 ? rows[i].Icons.Acts[icon].Hint : null, Rectangle.Round(box), true);
            }
            else { onT.To(0, 150); Hints.Set(tip, this, null); }
            SideTipFor(i >= 0 && icon < 0 ? i : -1);
            Render();
        }

        // a row's tip stands beside the menu, after the same short rest as other hints: inside it, it lay over the rows
        SideTip side; Timer sideWait;
        void SideTipFor(int row)
        {
            sideWait?.Stop(); side?.Dispose(); side = null;
            if (row < 0 || closing || string.IsNullOrEmpty(rows[row].Tip)) return;
            if (sideWait == null) { sideWait = new Timer(); sideWait.Tick += (o, e) => { sideWait.Stop(); try { ShowSideTip(); } catch (Exception ex) { Log.Crash(ex); } }; }
            sideWait.Interval = Math.Max(1, (int)Kit.TipDelay); sideWait.Start();
        }
        void ShowSideTip()
        {
            if (IsDisposed || closing || hot < 0 || string.IsNullOrEmpty(rows[hot].Tip)) return;
            var row = new RectangleF(panel.X, panel.Y - scroll + rows[hot].Y, panel.Width, rows[hot].H);
            side?.Dispose();
            side = new SideTip(rows[hot].Tip, s, RectangleToScreen(Rectangle.Round(panel)), RectangleToScreen(Rectangle.Round(row)));
            side.Show();
        }
        public Form SideTipForTest => side;
        public void RowTipForTest(int row) { Hot(row); ShowSideTip(); }
        public Rectangle PanelForTest => RectangleToScreen(Rectangle.Round(panel));

        // the mouse at a place on this panel
        void Point_(Point p)
        {
            if (closing) return;
            int i = RowAt(p);
            if (i < 0 && child != null) return;   // off the rows: the side menu's row stays lit
            if (owner != null && panel.Contains(p))   // inside a side menu: the one under it keeps it open and hands it the keys
            {
                owner.subTimer?.Stop(); owner.subWant = -1; owner.childKeys = true;
                if (owner.hot != owner.childRow) owner.Hot(owner.childRow);
            }
            else if (owner == null) childKeys = false;
            Hot(i, IconAt(i, p));
            Rest(i);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sliding >= 0) { SlideAt(e.X); return; }
            if (owner != null && !panel.Contains(e.Location)) { owner.Point_(owner.PointToClient(PointToScreen(e.Location))); return; }
            Point_(e.Location);
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (!closing && down < 0 && child == null) Hot(-1); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (closing) return;
            if (!panel.Contains(e.Location))
            {
                if (owner == null) { var at = PointToScreen(e.Location); Dismiss(); if (e.Button == MouseButtons.Left) (src.Tag as Action<Point>)?.Invoke(at); }   // the shadow may lie over the button that opened it: the menu's Tag is told where
                return;
            }
            down = RowAt(e.Location);
            if (down >= 0 && rows[down].Slide != null) { if (e.Button == MouseButtons.Left) { sliding = down; SlideAt(e.X); Render(); } down = -1; return; }
            if (down >= 0 && rows[down].Icons == null) { pressed = down; pressT.To(1, 900, 55); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (sliding >= 0) { int s0 = sliding; sliding = -1; SlideDone(s0); Render(); return; }
            int was = down; down = -1;
            pressT.To(0, 560, 22);
            if (closing || was < 0 || RowAt(e.Location) != was) return;
            if (rows[was].Icons != null) { int i = IconAt(was, e.Location); if (i >= 0 && rows[was].Icons.Acts[i].On) Run(rows[was].Icons.Acts[i].Run); }
            else if (rows[was].Sub) OpenSub(was, false);
            else Choose(was);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            var at = PointToClient(Cursor.Position);
            if (maxScroll <= 0) return;
            scroll = Math.Max(0, Math.Min(maxScroll, scroll - Math.Sign(e.Delta) * S(RowH)));
            CloseSub();
            Hot(RowAt(at), IconAt(RowAt(at), at));
            Render();
        }
        protected override bool ProcessDialogKey(Keys k)
        {
            if (closing) return true;
            return Key(k) || base.ProcessDialogKey(k);
        }

        bool Key(Keys k)
        {
            if (child != null && childKeys)
            {
                var code = k & Keys.KeyCode;
                if (code == Keys.Escape || code == Keys.Left && !(child.hot >= 0 && child.rows[child.hot].Icons != null)) { CloseSub(); Render(); return true; }
                return child.Key(k);
            }
            var icons = rows.FirstOrDefault(r => r.Icons != null)?.Icons;
            var shortcut = icons?.Acts.FirstOrDefault(a => a.Shortcut == k && k != Keys.Enter);
            if (shortcut != null) { if (shortcut.On) Run(shortcut.Run); return true; }
            bool onIcons = hot >= 0 && rows[hot].Icons != null;
            switch (k & Keys.KeyCode)
            {
                case Keys.Escape: Dismiss(); return true;
                case Keys.Down: Step(1); return true;
                case Keys.Up: Step(-1); return true;
                case Keys.Home: hot = -1; Step(1); return true;
                case Keys.End: hot = rows.Count; Step(-1); return true;
                case Keys.Right:
                    if (hot >= 0 && rows[hot].Slide != null) { SlideTo(hot, rows[hot].Slide.Value + .05f); SlideDone(hot); return true; }
                    if (onIcons) StepIcon(1); else if (hot >= 0 && rows[hot].Sub) OpenSub(hot, true);
                    return true;
                case Keys.Left:
                    if (hot >= 0 && rows[hot].Slide != null) { SlideTo(hot, rows[hot].Slide.Value - .05f); SlideDone(hot); return true; }
                    if (onIcons) StepIcon(-1);
                    return true;
                case Keys.Enter:
                case Keys.Space:
                    if (hot < 0 || rows[hot].Slide != null) return true;
                    if (onIcons) { if (hotIcon >= 0 && rows[hot].Icons.Acts[hotIcon].On) Run(rows[hot].Icons.Acts[hotIcon].Run); }
                    else if (rows[hot].Sub) OpenSub(hot, true);
                    else Choose(hot);
                    return true;
            }
            if ((k & (Keys.Control | Keys.Alt)) == 0 && k >= Keys.A && k <= Keys.Z) { Letter((char)k); return true; }
            return false;
        }

        // everything that starts with a letter (the icons by their own letter), top to bottom
        List<(int row, int icon)> Starting(char c)
        {
            c = char.ToUpperInvariant(c);
            var hits = new List<(int, int)>();
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Icons != null) { for (int n = 0; n < rows[i].Icons.Acts.Count; n++) if (rows[i].Icons.Acts[n].On && rows[i].Icons.Acts[n].Key == c) hits.Add((i, n)); }
                else if (rows[i].Pickable && !rows[i].Bare && !string.IsNullOrEmpty(rows[i].Text) && char.ToUpperInvariant(rows[i].Text.TrimStart()[0]) == c) hits.Add((i, -1));
            }
            return hits;
        }

        // one thing with that letter: picked. Several: the highlight walks through them, as in Explorer
        void Letter(char c)
        {
            var hits = Starting(c);
            if (hits.Count == 0) return;
            if (hits.Count == 1)
            {
                var (row, icon) = hits[0];
                if (icon >= 0) Run(rows[row].Icons.Acts[icon].Run);
                else if (rows[row].Sub) { KeepInView(row); Hot(row); OpenSub(row, true); }
                else Choose(row);
                return;
            }
            int at = hits.FindIndex(h => h.row == hot && h.icon == hotIcon);
            var next = hits[(at + 1) % hits.Count];
            KeepInView(next.row); Hot(next.row, next.icon);
        }

        void Step(int d)
        {
            int i = hot;
            for (int n = 0; n < rows.Count; n++)
            {
                i += d;
                if (i < 0) i = rows.Count - 1; else if (i >= rows.Count) i = 0;
                if (!rows[i].Pickable) continue;
                KeepInView(i);
                Hot(i, rows[i].Icons == null ? -1 : rows[i].Icons.Acts.FindIndex(a => a.On));
                CloseSub();
                return;
            }
        }
        void StepIcon(int d)
        {
            var acts = rows[hot].Icons.Acts;
            int i = hotIcon;
            for (int n = 0; n < acts.Count; n++)
            {
                i = ((i + d) % acts.Count + acts.Count) % acts.Count;
                if (acts[i].On) { Hot(hot, i); return; }
            }
        }
        void KeepInView(int i)
        {
            if (maxScroll <= 0) return;
            var r = rows[i];
            if (r.Y - scroll < 0) scroll = r.Y;
            else if (r.Y + r.H - scroll > panel.Height) scroll = r.Y + r.H - panel.Height;
            scroll = Math.Max(0, Math.Min(maxScroll, scroll));
        }

        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if (owner == null) Dismiss(); }

        // a pick: the menu fades away and the item's own click runs (as the kit: menuOpen = false, then Run)
        bool picked;
        public static readonly object Stays = new object();   // an item's Tag: pressing it changes something in the menu, which stays open
        void Choose(int i)
        {
            var item = rows[i].Item;
            if (ReferenceEquals(item.Tag, Stays))
            {
                item.PerformClick();
                foreach (var r in rows) if (!r.Head && !r.Line && r.Item != null) r.Accent = r.Item.ForeColor == Theme.Accent;
                Render(); return;
            }
            Run(() => item.PerformClick());
        }

        void Run(Action act)
        {
            var root = Root;
            if (root.closing) return;
            root.picked = true;
            // queued before the menu closes: with animations off it closes at once, and the window it was posted to goes
            try { root.BeginInvoke((Action)(() => { try { act(); } catch (Exception ex) { Log.Crash(ex); } finally { root.FreeSource(); } })); }
            catch { act(); root.FreeSource(); }
            root.Dismiss();
        }

        void Dismiss()
        {
            if (closing) return;
            closing = true;
            if (Current == this) Current = null;
            subTimer?.Stop();
            CloseSub();
            Hints.Set(tip, this, null);
            openT.To(0, glass != null ? 260 : Kit.MenuFade);
            if (!openT.Running) Finish();
        }

        bool finished;
        void Finish()
        {
            if (finished) return;
            finished = true;
            try { sideWait?.Dispose(); sideWait = null; side?.Dispose(); side = null; Hide(); } catch (Exception hid) { Log.Hidden(hid); }
            try { BeginInvoke((Action)(() => { try { Dispose(); } catch (Exception hid) { Log.Hidden(hid); } })); } catch (Exception hid) { Log.Hidden(hid); }
        }

        void CloseNow() { closing = true; if (Current == this) Current = null; var k = child; child = null; k?.CloseNow(); openT.Snap(0); Finish(); FreeSource(); }

        bool freed;
        void FreeSource()
        {
            if (freed || keep) return;
            freed = true;
            try { Menus.Free(src); } catch (Exception hid) { Log.Hidden(hid); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                openT.Snap(openT.Value); onT.Snap(onT.Value); hyT.Snap(hyT.Value); pressT.Snap(pressT.Value);
                subTimer?.Dispose(); child?.Dispose();
                fRow.Dispose(); fHead.Dispose(); fNote.Dispose(); tip.Dispose();
                // a menu closed without a pick gives its fonts back here; a pick gives them back after its click ran
                if (!picked) FreeSource();
            }
            base.Dispose(disposing);
        }

        // ---------------------------------------------------------------- the layered window
        [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct SZ { public int W, H; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PT dst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND blend, int flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

        void Push(Bitmap b, byte alpha)
        {
            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hb = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                hb = b.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(mem, hb);
                var size = new SZ { W = b.Width, H = b.Height };
                var from = new PT();
                var to = new PT { X = Left, Y = Top };
                var bl = new BLEND { Op = 0, Flags = 0, Alpha = alpha, Format = 1 };   // AC_SRC_OVER, AC_SRC_ALPHA
                UpdateLayeredWindow(Handle, screen, ref to, ref size, mem, ref from, 0, ref bl, 2);   // ULW_ALPHA
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(mem, old);
                if (hb != IntPtr.Zero) DeleteObject(hb);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }
    }

    // a menu row's tip: its own small card beside the menu, never over its rows. It never takes the focus
    sealed class SideTip : Form, IScaled, IGlassy
    {
        readonly float s;
        readonly string text;
        public float GlassScale => s;
        GlassHost glass;
        int S(float v) => (int)Math.Round(v * s);
        const TextFormatFlags Lines = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top;

        public SideTip(string text, float scale, Rectangle menu, Rectangle row)
            : this(text, scale, z => Beside(z, menu, row, Screen.FromRectangle(menu).WorkingArea, (int)Math.Round(6 * scale))) { }
        public SideTip(string text, float scale, Func<Size, Point> place)
        {
            this.text = text; s = scale;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Raised;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            var size = InfoTip.Measure(text, s);
            Bounds = new Rectangle(place(size), size);
            if (!GlassUi.On || !GlassUi.Ready()) return;
            Opacity = .01;
            glass = GlassUi.Wear(this);
            if (glass == null) { Opacity = 1; return; }
            glass.Floats = glass.Sheet = true;
            glass.Lost = () => { glass = null; if (!IsDisposed) { Opacity = 1; Invalidate(); } };
        }
        // right of the menu, else left of it, level with the row; with room on neither side, above the menu
        public static Point Beside(Size z, Rectangle menu, Rectangle row, Rectangle wa, int gap)
        {
            int y = Math.Max(wa.Top + gap, Math.Min(row.Top + (row.Height - z.Height) / 2, wa.Bottom - gap - z.Height));
            if (menu.Right + gap + z.Width <= wa.Right) return new Point(menu.Right + gap, y);
            if (menu.Left - gap - z.Width >= wa.Left) return new Point(menu.Left - gap - z.Width, y);
            return new Point(Math.Max(wa.Left, Math.Min(menu.Left, wa.Right - z.Width)), menu.Top - gap - z.Height >= wa.Top ? menu.Top - gap - z.Height : menu.Bottom + gap);
        }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x8 | 0x08000000; return cp; } }   // a tool window, on top, never active
        Rectangle Words => new Rectangle(S(10), S(7), ClientSize.Width - S(20) + 2, ClientSize.Height - S(12));
        void IGlassy.Compose(GlassPen p)
        {
            var r = new RectangleF(0, 0, ClientSize.Width, ClientSize.Height);
            float rad = Math.Min(r.Height / 2, S(14));
            if (glass != null) { glass.Shape = r; glass.ShapeR = rad; glass.ShapeShow = 1; }
            p.At = GlassPen.Page; p.Fill(r, rad, Color.FromArgb(255, Kit.Mix(Theme.Bg, Color.White, .10)));
            p.At = GlassPen.Chrome; p.Pane(r, rad);
            p.Text(text, MainWindow.TipFont(s), Words, Theme.Text, Lines);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try
            {
                e.Graphics.Clear(Theme.Raised);
                using (var pen = new Pen(Theme.KitEdge)) e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
                Ux.Text(e.Graphics, text, MainWindow.TipFont(s), Words, Theme.Text, Lines);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
    }
}
