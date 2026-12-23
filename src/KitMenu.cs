using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // DrinkUIKit's floating menu (Popups.cs DrawMenu) as a real window, so it can reach past Refill's edges.
    // Menus are still built as a ToolStripDropDown (Item, Head, Sep), and Pop hands them here. The window is layered with
    // per-pixel alpha, so the rounded panel and its soft shadow sit on whatever is behind, and it opens the kit's way:
    // fades in over 170 ms (Snappy pace), rises 6 px and grows from .96 out of the point that was clicked; one highlight
    // glides between rows, a press nudges the row's text, and closing fades it back out. With animations off it just
    // appears and goes.
    sealed partial class KitMenu : Form
    {
        sealed class Row
        {
            public string Text, Tip;
            public bool Head, Line, Enabled, Accent, Red;
            public ToolStripItem Item;
            public float Y, H;
            public bool Pickable => !Head && !Line && Enabled;
        }

        public static KitMenu Current;

        // the menu built from this drop-down is on screen right now (a later one, or a click that closed it, makes this false)
        public static bool IsOpen(ToolStripDropDown m) => Current != null && !Current.IsDisposed && !Current.closing && ReferenceEquals(Current.src, m);
        public static bool Layered => Environment.OSVersion.Platform == PlatformID.Win32NT;

        readonly ToolStripDropDown src;
        readonly List<Row> rows = new List<Row>();
        readonly float s;
        readonly Font fRow, fHead;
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
        KitMenu(ToolStripDropDown m, bool keep = false)
        {
            src = m; this.keep = keep;
            s = (m.Renderer as RoundRenderer)?.Scale ?? 1f;
            // the kit draws menu rows and the title bold (13 and 12.5 px)
            using (var semi = Theme.UiSemi(9.5f))
            {
                fRow = new Font(semi.FontFamily, 13 * s, semi.Style, GraphicsUnit.Pixel);
                fHead = new Font(semi.FontFamily, 12.5f * s, semi.Style, GraphicsUnit.Pixel);
            }
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
            KeyPreview = true;
            if (!keep && GlassUi.On) glassOver = Form.ActiveForm;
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
                return p;
            }
        }
        protected override bool ShowWithoutActivation => false;

        // the rows, measured the kit's way: 7 in, a title row of 36 (then a hairline), rows of 36, separators of 13
        void Build()
        {
            float y = 7, w = S(200) / s;
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                for (int i = 0; i < src.Items.Count; i++)
                {
                    var it = src.Items[i];
                    var r = new Row { Item = it, Text = it.Text, Tip = it.ToolTipText, Enabled = it.Enabled };
                    if (it is ToolStripSeparator) { r.Line = true; r.H = 13; }
                    else if (it is ToolStripLabel) { r.Head = true; r.H = i == 0 ? 36 : 32; }
                    else
                    {
                        r.H = 36;
                        r.Accent = it.ForeColor == Theme.Accent;
                        r.Red = it.ForeColor == Theme.Red;
                    }
                    if (!r.Line) w = Math.Max(w, g.MeasureString(r.Text ?? "", r.Head ? fHead : fRow).Width / s + (r.Head ? 36 : 58));
                    r.Y = y; y += r.H;
                    rows.Add(r);
                }
            }
            // a separator never starts or ends a menu, and two never meet
            for (int i = rows.Count - 1; i >= 0; i--)
                if (rows[i].Line && (i == 0 || i == rows.Count - 1 || rows[i - 1].Line)) rows.RemoveAt(i);
            y = 7;
            foreach (var r in rows) { r.Y = y; y += r.H; }
            w = Math.Min(w, 440);
            panel = new RectangleF(0, 0, (float)Math.Round(w * s), (float)Math.Round((y + 7) * s));
            foreach (var r in rows) { r.Y *= s; r.H *= s; }
        }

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
            x = Math.Max(wa.Left + edge, Math.Min(x, wa.Right - w - edge));
            up = aboveLeft || at.Y + h > wa.Bottom - edge;
            float y = up ? Math.Max(wa.Top + edge, (aboveLeft ? at.Y : flipY) - h) : at.Y;
            // the window is the panel plus a margin for the shadow and the grow
            Bounds = new Rectangle((int)x - M, (int)y - M, (int)w + 2 * M, (int)h + 2 * M);
            panel = new RectangleF(M, M, w, h);
            grow = new PointF(Math.Max(panel.X, Math.Min(at.X - Left, panel.Right)), up ? panel.Bottom : panel.Y);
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
            if (shown > 0) Kit.Fill(g, new RectangleF(r.X + S(6), (float)(oy + hyT.Value + S(1)), r.Width - S(12), S(34)), S(9), Kit.Alpha(Theme.MenuHi, shown));

            using (var pen = new Pen(Theme.KitEdge, Math.Max(1, s)))
            using (var fmt = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    float y = oy + row.Y;
                    if (row.Line) { g.DrawLine(pen, r.X + S(14), y + S(6), r.Right - S(14), y + S(6)); continue; }
                    if (row.Head)
                    {
                        float ty = i == 0 ? y + S(4) : y + S(6);
                        using (var b = new SolidBrush(Theme.Sub)) g.DrawString(row.Text, fHead, b, new RectangleF(r.X + S(18), ty, r.Width - S(36), S(20)), fmt);
                        if (i == 0 && rows.Count > 1 && !rows[1].Line) g.DrawLine(pen, r.X + S(14), y + row.H - S(3), r.Right - S(14), y + row.H - S(3));
                        continue;
                    }
                    float nudge = i == pressed ? (float)(pressT.Value * 2 * s) : 0;
                    Color c = !row.Enabled ? Theme.Dim : row.Red ? Theme.Red : row.Accent ? Theme.AccentText : Theme.Text;
                    using (var b = new SolidBrush(c)) g.DrawString(row.Text, fRow, b, new RectangleF(r.X + S(18) + nudge, y, r.Width - S(46), row.H), fmt);
                    if (row.Accent)
                        using (var p = new Pen(Theme.AccentText, 1.8f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            g.DrawLines(p, new[] { new PointF(r.Right - S(30), y + S(18)), new PointF(r.Right - S(26), y + S(22)), new PointF(r.Right - S(18), y + S(14)) });
                }
            }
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
            for (int i = 0; i < rows.Count; i++) if (y >= rows[i].Y && y < rows[i].Y + rows[i].H) return rows[i].Pickable ? i : -1;
            return -1;
        }

        void Hot(int i)
        {
            if (i == hot) return;
            hot = i;
            if (i >= 0)
            {
                if (onT.Value < .05) hyT.Snap(rows[i].Y);   // appears where it is, then glides
                lastHy = rows[i].Y;
                hyT.To(lastHy, 170);
                onT.To(1, 150);
                Hints.Set(tip, this, rows[i].Tip);
            }
            else { onT.To(0, 150); Hints.Set(tip, this, null); }
            Render();
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (!closing) Hot(RowAt(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (!closing && down < 0) Hot(-1); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (closing) return;
            if (!panel.Contains(e.Location)) { Dismiss(); return; }
            down = RowAt(e.Location);
            if (down >= 0) { pressed = down; pressT.To(1, 900, 55); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int was = down; down = -1;
            pressT.To(0, 560, 22);
            if (closing || was < 0) return;
            if (RowAt(e.Location) == was) Choose(was);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (maxScroll <= 0) return;
            scroll = Math.Max(0, Math.Min(maxScroll, scroll - Math.Sign(e.Delta) * S(36)));
            Hot(RowAt(PointToClient(Cursor.Position)));
            Render();
        }
        protected override bool ProcessDialogKey(Keys k)
        {
            if (closing) return true;
            switch (k & Keys.KeyCode)
            {
                case Keys.Escape: Dismiss(); return true;
                case Keys.Down: Step(1); return true;
                case Keys.Up: Step(-1); return true;
                case Keys.Home: hot = -1; Step(1); return true;
                case Keys.End: hot = rows.Count; Step(-1); return true;
                case Keys.Enter: case Keys.Space: if (hot >= 0) Choose(hot); return true;
            }
            return base.ProcessDialogKey(k);
        }
        void Step(int d)
        {
            int i = hot;
            for (int n = 0; n < rows.Count; n++)
            {
                i += d;
                if (i < 0) i = rows.Count - 1; else if (i >= rows.Count) i = 0;
                if (rows[i].Pickable) { KeepInView(i); Hot(i); return; }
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

        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Dismiss(); }

        // a pick: the menu fades away and the item's own click runs (as the kit: menuOpen = false, then Run)
        bool picked;
        void Choose(int i)
        {
            var item = rows[i].Item;
            picked = true;
            Dismiss();
            try { BeginInvoke((Action)(() => { try { item.PerformClick(); } catch (Exception ex) { Log.Crash(ex); } finally { FreeSource(); } })); }
            catch { item.PerformClick(); FreeSource(); }
        }

        void Dismiss()
        {
            if (closing) return;
            closing = true;
            if (Current == this) Current = null;
            Hints.Set(tip, this, null);
            openT.To(0, glass != null ? 260 : Kit.MenuFade);
            if (!openT.Running) Finish();
        }

        bool finished;
        void Finish()
        {
            if (finished) return;
            finished = true;
            try { Hide(); } catch (Exception hid) { Log.Hidden(hid); }
            try { BeginInvoke((Action)(() => { try { Dispose(); } catch (Exception hid) { Log.Hidden(hid); } })); } catch (Exception hid) { Log.Hidden(hid); }
        }

        void CloseNow() { closing = true; if (Current == this) Current = null; openT.Snap(0); Finish(); FreeSource(); }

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
                fRow.Dispose(); fHead.Dispose(); tip.Dispose();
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
}
