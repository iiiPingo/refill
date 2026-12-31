using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // The slim bar under another program's file window: the cup, the newest files by name, and a star that swaps them for starred folders.
    // It never takes the keyboard: not when it shows, not when it is pressed. So no glass (dressing a window can hand it the keyboard)
    // and no menu (a right-click changes what the bar itself says). The wheel goes to older files.
    sealed class PickerBar : Form, IScaled
    {
        public const int Tall = 48;
        readonly float s;
        public float GlassScale => s;
        int S(float v) => (int)Math.Round(v * s);
        readonly bool open;                // an Open window: files too
        readonly string exe;
        public readonly List<string> Files, Folders;
        readonly Font fName, fSay, fGlyph;
        bool stars, asking;
        int over = -1, down = -1;          // a pill, or Star
        const int Star = 1000;
        int first, turned;                 // the pill on the left, and how far the wheel has gone towards the next
        public Func<string, DateTime?> When = p => null;
        BarTip tip; Timer tipSoon;
        public event Action<string, bool> Pick;   // path, is a file
        public event Action NotHere;

        struct Pill { public string Path, Name; public Rectangle R; }
        List<Pill> pills = new List<Pill>();

        PickerBar(bool open, string exe, List<string> files, List<string> folders, float scale)
        {
            this.open = open; this.exe = exe; Files = files; Folders = folders; s = scale;
            stars = !open || files.Count == 0 && folders.Count > 0;
            Text = "Refill file bar";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable | ControlStyles.StandardDoubleClick, false);
            fName = Theme.UiSemi(9f); fSay = Theme.Body(9f); fGlyph = Theme.SymbolFont(11f);
        }

        // made in that screen's own pixels and at its own scale
        public static PickerBar On(Screens.Info on, bool open, string exe, List<string> files, List<string> folders)
        {
            using (Screens.Real())
            {
                float was = Theme.Zoom;
                try { Theme.Zoom = on.Dpi / (float)Screens.SystemDpi; var b = new PickerBar(open, exe, files, folders, on.Dpi / 96f); var made = b.Handle; return b; }
                finally { Theme.Zoom = was; }
            }
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x00000080; return cp; } }   // NOACTIVATE, TOOLWINDOW
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }   // WM_MOUSEACTIVATE: MA_NOACTIVATE, and the press still counts
            base.WndProc(ref m);
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); int edge = Theme.EdgeRef(Theme.Bg); Native.DwmSetWindowAttribute(Handle, 34, ref edge, 4); }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // there, and in front of what is in front (that file window), without being on top of everything
        public void PutAt(Rectangle r, IntPtr window)
        {
            using (Screens.Real())
            {
                SetWindowPos(Handle, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, 0x4 | 0x10 | 0x200);   // NOZORDER, NOACTIVATE, NOOWNERZORDER
                if (Bounds != r) HideTip();
                if (Visible && !Behind(window)) return;
                if (!Visible) { Arrange(); shown = DateTime.UtcNow; Show(); }
                SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200);
                if ((GetWindowLong(window, -20) & 8) == 0) SetWindowPos(Handle, (IntPtr)(-2), 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x200);   // that window isn't topmost: neither is this
            }
        }

        // that window was raised again and the bar wasn't: a maximized program between them would hide it
        internal bool Behind(IntPtr window)
        {
            for (var h = window; h != IntPtr.Zero; h = GetWindow(h, 2)) if (h == Handle) return true;   // 2: the next one down
            return false;
        }

        // a press right after it appeared was aimed at what was there before, and the file window may not be ready yet
        DateTime shown;
        bool Armed => DateTime.UtcNow - shown > TimeSpan.FromMilliseconds(500);
        public void ArmForTest(bool ready = true) => shown = ready ? DateTime.MinValue : DateTime.UtcNow.AddMinutes(1);
        public bool StarsOn { get => stars; set { stars = value; asking = false; first = turned = 0; Arrange(); } }
        public IEnumerable<string> ShownForTest => pills.Select(p => p.Path);
        public Rectangle PillForTest(int i) => pills[i].R;
        public bool AskingForTest => asking;
        public Rectangle StarRect => new Rectangle(ClientSize.Width - S(9) - S(30), (ClientSize.Height - S(30)) / 2, S(30), S(30));
        string Says => asking || pills.Count > 0 ? null : stars ? "Star a folder and it shows here" : "No new files that fit here";

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Arrange(); }
        void Arrange()
        {
            if (fName == null) return;
            HideTip();
            var made = new List<Pill>();
            int x = S(44), right = StarRect.X - S(8), h = S(30), y = (ClientSize.Height - h) / 2;
            if (asking)
            {
                foreach (var name in new[] { "Not in this app", "Keep it" })
                {
                    int w = Ux.Wide(name, fName) + S(26);
                    made.Add(new Pill { Name = name, R = new Rectangle(x, y, w, h) }); x += w + S(6);
                }
            }
            else
            {
                var all = stars ? Folders : Files;
                var names = all.Select(p => PickerRules.Short(NameOf(p))).ToList();
                var wide = names.Select(n => S(35) + Ux.Wide(n, fName) + S(14)).ToList();
                int last = all.Count, room = right - x + S(6);   // the wheel stops when the oldest is in sight
                while (last > 0 && (room -= wide[last - 1] + S(6)) >= 0) last--;
                first = Math.Max(0, Math.Min(first, Math.Min(last, all.Count - 1)));
                for (int i = first; i < all.Count; i++)
                {
                    string path = all[i], name = names[i]; int w = wide[i];
                    if (x + w > right) break;
                    made.Add(new Pill { Path = path, Name = name, R = new Rectangle(x, y, w, h) }); x += w + S(6);
                }
            }
            pills = made; over = down = -1;
            Invalidate();
        }

        static string NameOf(string path) { string name = Path.GetFileName(path.TrimEnd('\\')); return name.Length == 0 ? path : name; }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (e is HandledMouseEventArgs h) h.Handled = true;
            if (asking) return;
            if (Math.Sign(e.Delta) != Math.Sign(turned)) turned = 0;
            turned += e.Delta;
            int by = -turned / 120;
            if (by == 0) return;
            turned %= 120;
            first = Math.Max(0, first + by);
            Arrange();
            Over(Hit(e.Location));
        }

        // ------------------------------------------------------------ what it is, in full: the name, its folder and when it came
        internal string TipText(int i)
        {
            if (i < 0 || i >= pills.Count || pills[i].Path == null) return null;
            string path = pills[i].Path, dir = Path.GetDirectoryName(path.TrimEnd('\\')) ?? "";
            string said = NameOf(path) + (dir.Length > 0 ? "\n" + dir : "");
            if (stars) return said;
            var when = When(path);
            if (when == null) try { var f = new FileInfo(path); when = f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc; } catch (Exception hid) { Log.Hidden(hid); }
            return when is DateTime w && w.Year > 1980 ? said + "\n" + w.ToLocalTime().ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture) : said;
        }
        internal BarTip TipForTest => tip;
        internal void ShowTipForTest() => ShowTip();
        void HideTip() { tipSoon?.Stop(); var t = tip; tip = null; t?.Dispose(); }
        void ShowTip()
        {
            tipSoon?.Stop();
            string text = TipText(over);
            if (text == null || !Visible || IsDisposed) return;
            HideTip();
            using (Screens.Real())
            {
                var pill = RectangleToScreen(pills[over].R);
                var work = Screens.Usable(Screen.FromHandle(Handle).WorkingArea);
                tip = new BarTip(text, s, z => new Point(Math.Max(work.Left, Math.Min(pill.Left, work.Right - z.Width)), Bottom + S(6) + z.Height <= work.Bottom ? Bottom + S(6) : Top - S(6) - z.Height));
                tip.Show();
            }
        }
        void Over(int i)
        {
            if (i == over) return;
            over = i; Cursor = i < 0 ? Cursors.Default : Cursors.Hand; Invalidate();
            HideTip();
            if (i < 0 || i >= pills.Count || pills[i].Path == null) return;
            if (tipSoon == null) { tipSoon = new Timer { Interval = 450 }; tipSoon.Tick += (o, e) => { try { ShowTip(); } catch (Exception ex) { Log.Crash(ex); } }; }
            tipSoon.Start();
        }

        int Hit(Point p)
        {
            for (int i = 0; i < pills.Count; i++) if (pills[i].R.Contains(p)) return i;
            return open && StarRect.Contains(p) ? Star : -1;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Over(Hit(e.Location));
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Over(-1); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) HideTip(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); HideTip(); down = e.Button == MouseButtons.Left ? Hit(e.Location) : -1; }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right) { asking = !asking; Arrange(); return; }
            int i = Hit(e.Location), was = down; down = -1;
            if (e.Button != MouseButtons.Left || i < 0 || i != was || !Armed) return;
            if (i == Star) StarsOn = asking ? stars : !stars;
            else if (asking) { if (i == 0) NotHere?.Invoke(); else { asking = false; Arrange(); } }
            else Pick?.Invoke(pills[i].Path, !stars);
        }

        void Repaint() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate); } catch (Exception hid) { Log.Hidden(hid); } }

        protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(BackColor);
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var line = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            Theme.DrawGlyphLogo(g, new RectangleF(S(14), (ClientSize.Height - S(20)) / 2f, S(20), S(20)), Theme.LogoInk);
            if (Says != null) Kit.Label(g, Says, fSay, new RectangleF(S(46), 0, StarRect.X - S(52), ClientSize.Height), Theme.Sub, line | TextFormatFlags.EndEllipsis);
            for (int i = 0; i < pills.Count; i++)
            {
                var p = pills[i]; bool hot = i == over; var ink = hot ? Theme.Ink : Theme.Text;
                Kit.Fill(g, p.R, p.R.Height / 2f, hot ? Theme.Accent : Kit.Alpha(Theme.Text, .10));
                if (p.Path == null) { Kit.Label(g, p.Name, fName, p.R, ink, line | TextFormatFlags.HorizontalCenter); continue; }
                var pic = new Rectangle(p.R.X + S(6), p.R.Y + (p.R.Height - S(22)) / 2, S(22), S(22));
                var kind = stars ? Kind.Folders : Classifier.ByExtension(p.Path) ?? Kind.Other;
                var thumb = !stars ? RowThumbs.Get(p.Path, pic.Width, Repaint) : null;   // pictures, videos, pages, a program's own icon
                if (thumb != null) RowThumbs.Draw(g, thumb, pic, S(5));
                else if (stars) FolderArt.Draw(g, RectangleF.Inflate(pic, S(1), S(1)), FolderPeek.Get(p.Path, Repaint), FolderArt.Lift(g, this, p.Path, hot), Repaint);
                else Icons.Glyph(g, Glyphs.Of(kind), fGlyph, pic, hot ? Theme.Ink : Theme.Sub);
                Kit.Label(g, p.Name, fName, new RectangleF(p.R.X + S(35), p.R.Y, p.R.Width - S(35), p.R.Height), ink, line);
            }
            if (open)   // the same as Hit: a star that can't be clicked isn't drawn
            {
                var r = StarRect;
                Kit.Fill(g, r, r.Width / 2f, Kit.Alpha(Theme.Text, over == Star ? .20 : .10));
                if (stars) Kit.Stroke(g, RectangleF.Inflate(r, -.5f, -.5f), r.Width / 2f, Theme.Sub, Math.Max(1, s));
                Icons.Glyph(g, stars ? "\uE735" : "\uE734", fGlyph, r, Theme.Text);
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) { HideTip(); tipSoon?.Dispose(); fName.Dispose(); fSay.Dispose(); fGlyph.Dispose(); } base.Dispose(disposing); }

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint what);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int what);
    }

    // The bar's tip. Plain, like the bar: nothing that could hand it the keyboard
    sealed class BarTip : Form
    {
        readonly string text; readonly float s;
        const TextFormatFlags Lines = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top;
        int S(float v) => (int)Math.Round(v * s);
        public BarTip(string text, float scale, Func<Size, Point> place)
        {
            this.text = text; s = scale;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Raised;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            var size = InfoTip.Measure(text, s);
            Bounds = new Rectangle(place(size), size);
        }
        public string TextForTest => text;
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x8 | 0x08000000; return cp; } }   // a tool window, on top, never active
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = (IntPtr)4; return; }   // MA_NOACTIVATEANDEAT
            base.WndProc(ref m);
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int round = 3; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); int edge = Theme.EdgeRef(Theme.Raised); Native.DwmSetWindowAttribute(Handle, 34, ref edge, 4); }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try
            {
                e.Graphics.Clear(Theme.Raised);
                Ux.Text(e.Graphics, text, MainWindow.TipFont(s), new Rectangle(S(10), S(7), ClientSize.Width - S(20) + 2, ClientSize.Height - S(12)), Theme.Text, Lines);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
    }
}
