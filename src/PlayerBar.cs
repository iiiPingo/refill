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
    // a file action shown as an icon on the player's bar
    sealed class PlayerAction
    {
        public string Name, Glyph;
        public Action Run;
    }

    // Inside quick look the player wears Blend's look: the picture fills the window and one dark rounded bar floats over
    // its bottom. The bar is a layered child window (per-pixel alpha), so its corners are smooth over the video. With glass on
    // the bar is drawn with the rest of the window, after the hole the video shows through, and the layered window only
    // catches the mouse.
    partial class VideoPlayer
    {
        public readonly List<PlayerAction> Actions = new List<PlayerAction>();
        FloatBar bar;
        Point lastMouse = new Point(-1, -1);
        DateTime stirred = DateTime.UtcNow;
        string flash; DateTime flashUntil;
        const double IdleSeconds = 2.5;

        public Rectangle BarForTest => bar == null || !bar.Visible ? Rectangle.Empty : bar.Bounds;
        public IEnumerable<string> BarButtonsForTest { get { bar?.Arrange(); return bar == null ? new string[0] : bar.Keys.ToArray(); } }
        public void IdleForTest() { stirred = DateTime.UtcNow.AddSeconds(-IdleSeconds - 1); bar?.Sync(); }

        // a short word where the time is, after Copy and the like
        public void Flash(string text)
        {
            flash = text; flashUntil = DateTime.UtcNow.AddSeconds(2);
            Stir();
        }

        void MakeBar()
        {
            if (!Bare || bar != null) return;
            bar = new FloatBar(this);
            Controls.Add(bar);
            bar.BringToFront();
            surface.MouseMove += (o, e) =>
            {
                if (e.Location == lastMouse) return;   // Windows sends a move when something is shown under a still mouse
                lastMouse = e.Location;
                Stir();
            };
            PlaceBar();
        }

        void Stir() { stirred = DateTime.UtcNow; bar?.Sync(); }

        void PlaceBar()
        {
            if (bar == null) return;
            int side = S(14), h = bar.Tall;
            bar.SetBounds(side, Math.Max(0, Height - side - h), Math.Max(1, Width - 2 * side), h);
            bar.Sync();
        }

        sealed class FloatBar : Control, IGlassy
        {
            readonly VideoPlayer p;
            readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
            string hover, held, drawn;
            bool ghost;
            DateTime hoverAt;

            public FloatBar(VideoPlayer player)
            {
                p = player;
                SetStyle(ControlStyles.Selectable, false);
                SetStyle(ControlStyles.UserPaint | ControlStyles.Opaque, true);
                Cursor = Cursors.Default;
                Visible = true;
            }

            protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80000; return cp; } }   // WS_EX_LAYERED
            protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); drawn = null; Sync(); }

            int S(float v) => p.S(v);
            int HintH => S(34);                 // clear room above the bar for the hint over a button (clicks pass through it)
            public int Tall => HintH + S(86);
            Rectangle Body => new Rectangle(0, HintH, Width, Math.Max(1, Height - HintH));
            public IEnumerable<string> Keys => hits.Keys;

            // where everything sits; what doesn't fit goes into the "more" menu, then the volume slider and the time give way
            public void Arrange()
            {
                hits.Clear();
                var b = Body;
                int size = S(36), gap = S(2), pad = S(12), y = b.Y + S(40);
                bool glass = GlassUi.Of(this) != null;   // its lines have a knob, which needs room past their ends
                int inset = glass ? S(30) : S(18);
                hits["seek"] = new Rectangle(b.X + inset, b.Y + S(10), Math.Max(S(20), b.Width - 2 * inset), S(22));
                int x = pad;
                hits["play"] = new Rectangle(x, y, size, size); x += size + gap;
                hits["mute"] = new Rectangle(x, y, size, size); x += size + gap;
                int right = b.Width - pad - size;
                hits["full"] = new Rectangle(right, y, size, size);
                int timeW = S(112), volW = glass ? S(120) : S(96), n = p.Actions.Count;
                int room = right - x;
                bool volume = room >= volW + timeW + n * (size + gap) + S(12);
                if (volume) { hits["vol"] = new Rectangle(x + S(2), y, volW, size); x += volW + S(6); }
                if (right - x >= timeW + Math.Min(n, 1) * (size + gap)) { hits["time"] = new Rectangle(x + S(6), y, timeW, size); x += timeW + S(6); }
                int fit = Math.Max(0, (right - x - gap) / (size + gap));
                bool more = n > fit;
                int shown = more ? Math.Max(0, fit - 1) : n;
                int ax = right - gap - size;
                if (more) { hits["more"] = new Rectangle(ax, y, size, size); ax -= size + gap; }
                for (int i = shown - 1; i >= 0; i--) { hits["act" + i] = new Rectangle(ax, y, size, size); ax -= size + gap; }
            }

            bool Keep => !p.Playing || p.drag != Drag.None || p.AudioOnlyNow || hover != null
                || (DateTime.UtcNow - p.stirred).TotalSeconds < IdleSeconds || DateTime.UtcNow < p.flashUntil;

            // show or hide, and repaint only when something on the bar changed
            public void Sync()
            {
                if (IsDisposed) return;
                bool show = p.error == null && Keep;
                var glass = GlassUi.Of(this);
                if (show != Visible) { Visible = show; drawn = null; if (show && glass != null) { var up = glass.Sway(this, Shown); up.X = 0; up.V = 0; } }
                if (!show || !IsHandleCreated || Width <= 1 || Height <= 1) return;
                long at = p.seekPreview >= 0 ? p.seekPreview : p.position;
                long step = p.duration > 0 ? (long)((double)at / p.duration * Width) : 0;
                string sign = string.Join("|", Width, Height, step, at / 10_000_000, p.duration, p.Playing, p.ready, muted, volume, hover, held, glass != null || HintDue, glass != null,
                    DateTime.UtcNow < p.flashUntil ? p.flash : "", p.Actions.Count, Theme.Accent.ToArgb(), FindForm()?.WindowState);
                if (sign == drawn) return;
                drawn = sign;
                try
                {
                    if (glass != null) { Arrange(); Ghost(); Say(); Invalidate(); return; }
                    ghost = false;
                    using (var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
                    {
                        using (var g = Graphics.FromImage(bmp)) Draw(g);
                        Push(bmp);
                    }
                }
                catch (Exception ex) { Log.Crash(ex); }
            }

            // one step from invisible where the bar is, so the mouse lands on it; the glass draws the bar itself
            Size ghosted;
            void Ghost()
            {
                if (ghost && ghosted == Size) return;
                using (var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp)) using (var b = new SolidBrush(Color.FromArgb(1, 0, 0, 0))) { g.Clear(Color.Transparent); g.FillRectangle(b, Body); }
                    Push(bmp);
                }
                ghost = true; ghosted = Size;
            }

            const int Shown = 1, SeekAt = 10, VolumeAt = 20;
            void IGlassy.Compose(GlassPen q)
            {
                if (hits.Count == 0) Arrange();
                q.At = GlassPen.Video;
                q.A *= Math.Max(0, Math.Min(1, q.Glide(Shown, 1, 22, 1)));
                float rad = S(28);   // the round buttons' own curve, carried out to the edge
                q.Fill(Body, rad, Color.FromArgb(232, 18, 18, 20));
                q.Ring(Body, rad, Kit.Alpha(Color.White, .14));

                var sr = hits["seek"];
                long at = p.seekPreview >= 0 ? p.seekPreview : p.position;
                Slider.Glass(q, sr, p.duration > 0 ? Math.Max(0, Math.Min(1, at / (float)p.duration)) : 0, p.drag == Drag.Seek, SeekAt, p.s);
                bool silent = muted || volume <= 0.001f;
                if (hits.TryGetValue("vol", out var vr)) Slider.Glass(q, new RectangleF(vr.X + VolPad, vr.Y, vr.Width - 2 * VolPad, vr.Height), silent ? 0 : volume, p.drag == Drag.Volume, VolumeAt, p.s);
                q.Record(g =>
                {
                    foreach (var h in hits)
                    {
                        string glyph = GlyphOf(h.Key, silent);
                        if (glyph != null) RoundButton.Draw(g, h.Value, glyph, p.s, 700 + Math.Abs(h.Key.GetHashCode() % 100000), hover == h.Key, held == h.Key, false, true, true, h.Key == "play" ? 20 : 17);
                    }
                });
                if (hits.TryGetValue("time", out var tr))
                {
                    bool said = DateTime.UtcNow < p.flashUntil;
                    string t = said ? p.flash : !p.ready ? "Opening…" : Time(at) + " / " + (p.duration > 0 ? Time(p.duration) : "-:--");
                    q.Text(t, p.fTime, said ? new Rectangle(tr.X, tr.Y, Math.Max(tr.Width, S(170)), tr.Height) : tr, Theme.Text, Ux.L);
                }
            }

            string GlyphOf(string key, bool silent)
            {
                if (key == "play") return p.Playing ? "\uE769" : "\uE768";
                if (key == "mute") return silent ? "\uE74F" : "\uE767";
                if (key == "more") return "\uE712";
                if (key == "full") return FindForm()?.WindowState == FormWindowState.Maximized ? "\uE73F" : "\uE740";
                return key.StartsWith("act") ? p.Actions[int.Parse(key.Substring(3))].Glyph : null;
            }

            // the app's own hint, over the bar so it never covers the seek line
            void Say()
            {
                var glass = GlassUi.Of(this);
                if (glass == null) return;
                var at = Rectangle.Empty;
                string name = hover == null || hover == "seek" || hover == "vol" || !hits.TryGetValue(hover, out at) ? null : Name(hover);
                glass.Tip(this, name, name == null ? (Rectangle?)null : new Rectangle(at.X, Body.Y, at.Width, at.Bottom - Body.Y), false, true);
            }

            bool HintDue => hover != null && hover != "seek" && hover != "vol" && (DateTime.UtcNow - hoverAt).TotalMilliseconds >= 350;

            string Name(string key)
            {
                if (key == "play") return p.Playing ? "Pause" : "Play";
                if (key == "mute") return muted ? "Unmute" : "Mute";
                if (key == "full") return FindForm()?.WindowState == FormWindowState.Maximized ? "Restore" : "Full window";
                if (key == "more") return "More";
                if (key.StartsWith("act")) return p.Actions[int.Parse(key.Substring(3))].Name;
                return null;
            }

            static void Round(Graphics g, RectangleF r, float rad, Color c)
            {
                if (r.Width < 1 || r.Height < 1) return;
                using (var path = Kit.Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, path);
            }

            void Glyph(Graphics g, string glyph, Rectangle r, Color c)
            {
                if (Icons.Has(glyph)) { Icons.Draw(g, glyph, r, c, S(18)); return; }
                using (var b = new SolidBrush(c)) using (var f = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(glyph, p.fIconBig, b, new RectangleF(r.X, r.Y + S(1), r.Width, r.Height), f);
            }

            void Draw(Graphics g)
            {
                Arrange();
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var body = new RectangleF(Body.X + .5f, Body.Y + .5f, Body.Width - 1, Body.Height - 1);
                Round(g, body, S(16), Color.FromArgb(232, 24, 25, 29));
                using (var path = Kit.Round(body, S(16))) using (var pen = new Pen(Color.FromArgb(34, 255, 255, 255), 1)) g.DrawPath(pen, path);

                Color ink = Color.FromArgb(240, 255, 255, 255), dim = Color.FromArgb(190, 255, 255, 255), track = Color.FromArgb(48, 255, 255, 255);
                // the hover light sits on the button itself
                if (hover != null && hover != "seek" && hover != "vol" && hits.TryGetValue(hover, out var lit)) Round(g, lit, S(10), Color.FromArgb(30, 255, 255, 255));

                var sr = hits["seek"];
                float th = S(5), cy = sr.Y + sr.Height / 2f;
                long at = p.seekPreview >= 0 ? p.seekPreview : p.position;
                float frac = p.duration > 0 ? Math.Max(0, Math.Min(1, at / (float)p.duration)) : 0;
                Round(g, new RectangleF(sr.X, cy - th / 2, sr.Width, th), th / 2, track);
                if (frac > 0) Round(g, new RectangleF(sr.X, cy - th / 2, Math.Max(th, sr.Width * frac), th), th / 2, Theme.Accent);
                if (hover == "seek" || p.drag == Drag.Seek)
                {
                    float d = S(13);
                    using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, sr.X + sr.Width * frac - d / 2, cy - d / 2, d, d);
                }

                Glyph(g, p.Playing ? "\uE769" : "\uE768", hits["play"], ink);
                bool silent = muted || volume <= 0.001f;
                Glyph(g, silent ? "\uE74F" : "\uE767", hits["mute"], dim);
                if (hits.TryGetValue("vol", out var vr))
                {
                    float vy = vr.Y + vr.Height / 2f, vx = vr.X + S(6), vw = vr.Width - S(12), vf = silent ? 0 : volume, vh = S(4);
                    Round(g, new RectangleF(vx, vy - vh / 2, vw, vh), vh / 2, track);
                    if (vf > 0) Round(g, new RectangleF(vx, vy - vh / 2, Math.Max(vh, vw * vf), vh), vh / 2, Theme.Accent);
                    if (hover == "vol" || p.drag == Drag.Volume) { float d = S(11); using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, vx + vw * vf - d / 2, vy - d / 2, d, d); }
                }
                if (hits.TryGetValue("time", out var tr))
                {
                    bool said = DateTime.UtcNow < p.flashUntil;
                    string t = said ? p.flash : !p.ready ? "Loading…" : Time(at) + " / " + (p.duration > 0 ? Time(p.duration) : "-:--");
                    // a flashed word may run on over the icons' side if it has to
                    var box = said ? new Rectangle(tr.X, tr.Y, Math.Max(tr.Width, S(170)), tr.Height) : tr;
                    using (var b = new SolidBrush(ink)) using (var f = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                        g.DrawString(t, p.fTime, b, box, f);
                }
                for (int i = 0; i < p.Actions.Count; i++) if (hits.TryGetValue("act" + i, out var ar)) Glyph(g, p.Actions[i].Glyph, ar, dim);
                if (hits.TryGetValue("more", out var mr)) Glyph(g, "\uE712", mr, dim);
                var full = hits["full"];
                Glyph(g, FindForm()?.WindowState == FormWindowState.Maximized ? "\uE73F" : "\uE740", full, dim);

                if (HintDue && hits.TryGetValue(hover, out var hr))
                {
                    string name = Name(hover);
                    int w = (int)Math.Ceiling(g.MeasureString(name, p.fTime).Width) + S(18), h = S(28);
                    var hint = new Rectangle(Math.Max(0, Math.Min(Width - w, hr.X + hr.Width / 2 - w / 2)), Body.Y - h - S(4), w, h);
                    Round(g, hint, S(8), Color.FromArgb(244, 24, 25, 29));
                    using (var b = new SolidBrush(ink)) using (var f = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                        g.DrawString(name, p.fTime, b, hint, f);
                }
            }

            string Hit(Point at)
            {
                foreach (var h in hits) if (h.Key != "time" && h.Value.Contains(at)) return h.Key;
                return null;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                p.stirred = DateTime.UtcNow;
                if (p.drag == Drag.Seek) { p.seekPreview = p.SeekAt(e.X, hits["seek"]); Sync(); return; }
                if (p.drag == Drag.Volume && hits.TryGetValue("vol", out var v)) { p.SetVolume(VolAt(e.X, v, p)); return; }
                string h = Hit(e.Location);
                if (h != hover) { hover = h; hoverAt = DateTime.UtcNow; Cursor = h != null ? Cursors.Hand : Cursors.Default; if (held != h) held = null; Say(); }
                Sync();
            }

            int VolPad => GlassUi.Of(this) != null ? S(18) : S(6);
            float VolAt(int x, Rectangle r, VideoPlayer p) => (float)Math.Max(0, Math.Min(1, (x - r.X - VolPad) / (double)Math.Max(1, r.Width - 2 * VolPad)));

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                string h = held = Hit(e.Location);
                if (h == "seek" && p.duration > 0) { p.drag = Drag.Seek; p.seekPreview = p.SeekAt(e.X, hits["seek"]); }
                else if (h == "vol") { p.drag = Drag.Volume; p.SetVolume(VolAt(e.X, hits["vol"], p)); }
                Sync();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                held = null;
                if (p.drag == Drag.Seek) { p.drag = Drag.None; if (p.seekPreview >= 0) p.SeekTo(p.seekPreview); p.seekPreview = -1; Sync(); return; }
                if (p.drag == Drag.Volume) { p.drag = Drag.None; Sync(); return; }
                if (e.Button != MouseButtons.Left) return;
                string h = Hit(e.Location);
                if (h == null) { Sync(); return; }
                if (h == "play") p.Toggle();
                else if (h == "mute") { muted = !muted; p.ApplyVolume(); }
                else if (h == "full") { var f = FindForm(); if (f != null) f.WindowState = f.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; }
                else if (h == "more")
                {
                    var m = Menus.Make(p.s);
                    foreach (var a in p.Actions.Where((a, i) => !hits.ContainsKey("act" + i))) { var act = a; m.Item(act.Name, () => act.Run(), p.s); }
                    m.Pop();
                }
                else if (h.StartsWith("act")) p.Actions[int.Parse(h.Substring(3))].Run();   // may close this window
            }

            protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); p.SetVolume(volume + (e.Delta > 0 ? 0.05f : -0.05f)); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = held = null; Say(); p.stirred = DateTime.UtcNow; Sync(); }
            protected override void OnPaint(PaintEventArgs e) { }   // a layered window shows what Push gave it
            protected override void OnPaintBackground(PaintEventArgs e) { }

            [StructLayout(LayoutKind.Sequential)] struct SZ { public int W, H; }
            [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
            [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
            // no destination point: the window stays where WinForms put it
            [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr dst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND blend, int flags);
            [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
            [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

            void Push(Bitmap b)
            {
                IntPtr mem = CreateCompatibleDC(IntPtr.Zero), hb = IntPtr.Zero, old = IntPtr.Zero;
                try
                {
                    hb = b.GetHbitmap(Color.FromArgb(0));
                    old = SelectObject(mem, hb);
                    var size = new SZ { W = b.Width, H = b.Height };
                    var from = new PT();
                    var bl = new BLEND { Op = 0, Flags = 0, Alpha = 255, Format = 1 };   // AC_SRC_OVER, AC_SRC_ALPHA
                    UpdateLayeredWindow(Handle, IntPtr.Zero, IntPtr.Zero, ref size, mem, ref from, 0, ref bl, 2);   // ULW_ALPHA
                }
                finally
                {
                    if (old != IntPtr.Zero) SelectObject(mem, old);
                    if (hb != IntPtr.Zero) DeleteObject(hb);
                    DeleteDC(mem);
                }
            }
        }
    }
}
