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
    // and no menu (a right-click changes what the bar itself says).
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
        public bool StarsOn { get => stars; set { stars = value; asking = false; Arrange(); } }
        public IEnumerable<string> ShownForTest => pills.Select(p => p.Path);
        public Rectangle PillForTest(int i) => pills[i].R;
        public bool AskingForTest => asking;
        public Rectangle StarRect => new Rectangle(ClientSize.Width - S(9) - S(30), (ClientSize.Height - S(30)) / 2, S(30), S(30));
        string Says => asking || pills.Count > 0 ? null : stars ? "Star a folder and it shows here" : "No new files that fit here";

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Arrange(); }
        void Arrange()
        {
            if (fName == null) return;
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
                foreach (var path in stars ? Folders : Files)
                {
                    string name = Path.GetFileName(path.TrimEnd('\\')); if (name.Length == 0) name = path;
                    name = PickerRules.Short(name);
                    int w = S(33) + Ux.Wide(name, fName) + S(14);
                    if (x + w > right) continue;   // a shorter one may still fit
                    made.Add(new Pill { Path = path, Name = name, R = new Rectangle(x, y, w, h) }); x += w + S(6);
                }
            pills = made; over = down = -1;
            Invalidate();
        }

        int Hit(Point p)
        {
            for (int i = 0; i < pills.Count; i++) if (pills[i].R.Contains(p)) return i;
            return open && StarRect.Contains(p) ? Star : -1;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = Hit(e.Location);
            if (i == over) return;
            over = i; Cursor = i < 0 ? Cursors.Default : Cursors.Hand; Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (over != -1) { over = -1; Invalidate(); } }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down = e.Button == MouseButtons.Left ? Hit(e.Location) : -1; }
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
                var pic = new Rectangle(p.R.X + S(7), p.R.Y + (p.R.Height - S(20)) / 2, S(20), S(20));
                var kind = stars ? Kind.Folders : Classifier.ByExtension(p.Path) ?? Kind.Other;
                var thumb = !stars && RowThumbs.KindOf(p.Path) == "picture" ? RowThumbs.Get(p.Path, pic.Width, Repaint) : null;
                if (thumb != null) RowThumbs.Draw(g, thumb, pic, S(5));
                else if (stars) FolderArt.Draw(g, RectangleF.Inflate(pic, S(1), S(1)), FolderPeek.Get(p.Path, Repaint), FolderArt.Lift(g, this, p.Path, hot), Repaint);
                else Icons.Glyph(g, Glyphs.Of(kind), fGlyph, pic, hot ? Theme.Ink : Theme.Sub);
                Kit.Label(g, p.Name, fName, new RectangleF(p.R.X + S(33), p.R.Y, p.R.Width - S(33), p.R.Height), ink, line);
            }
            if (open)   // the same as Hit: a star that can't be clicked isn't drawn
            {
                var r = StarRect;
                Kit.Fill(g, r, r.Width / 2f, Kit.Alpha(Theme.Text, over == Star ? .20 : .10));
                if (stars) Kit.Stroke(g, RectangleF.Inflate(r, -.5f, -.5f), r.Width / 2f, Theme.Sub, Math.Max(1, s));
                Icons.Glyph(g, stars ? "\uE735" : "\uE734", fGlyph, r, Theme.Text);
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) { fName.Dispose(); fSay.Dispose(); fGlyph.Dispose(); } base.Dispose(disposing); }

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint what);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int what);
    }
}
