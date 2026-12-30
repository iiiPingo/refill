using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // Refill-Setup's one window: Install, or Options first. Black, and nothing else to answer: Refill's own Setup asks the rest.
    sealed class InstallWindow : Form
    {
        readonly float s; readonly IDictionary<string, byte[]> files; readonly string version; readonly Installer.Doors doors;
        readonly Installer.Choice pick;
        readonly List<Font> fonts = new List<Font>();
        PathBox path; string trouble; bool working; TaskScheduler ui;
        internal Action<string> OpenForTest;      // instead of starting the Refill it put in
        internal Func<string, string> PickForTest;
        internal Installer.Done DoneForTest;
        internal Installer.Choice ChoiceForTest => pick;
        internal string Screen { get; private set; }
        int S(float v) => (int)Math.Round(v * s);

        public InstallWindow(IDictionary<string, byte[]> files, string version, Installer.Doors doors, float scale)
        {
            s = scale; this.files = files; this.version = version; this.doors = doors; pick = Installer.Start(doors);
            Text = "Install Refill"; Icon = Theme.AppIcon; BackColor = Color.Black; FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(S(500), S(400)); DoubleBuffered = true;
            ui = UiTasks.Here;
            Main();
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int dark = 1, black = 0; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4); Native.DwmSetWindowAttribute(Handle, 35, ref black, 4); } catch (Exception hid) { Log.Hidden(hid); }
        }
        protected override void OnFormClosing(FormClosingEventArgs e) { if (working) e.Cancel = true; base.OnFormClosing(e); }   // a few seconds, and never half in
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) foreach (var f in fonts) f.Dispose(); }

        Font F(Font f) { fonts.Add(f); return f; }
        void Clear(string screen) { Screen = screen; foreach (Control c in Controls.Cast<Control>().ToList()) { Controls.Remove(c); c.Dispose(); } foreach (var f in fonts) f.Dispose(); fonts.Clear(); path = null; }
        SLabel Words(string text, Font font, Color c, Rectangle at, ContentAlignment align = ContentAlignment.MiddleCenter)
        {
            var l = new SLabel { Text = text, Font = F(font), ForeColor = c, Bounds = at, TextAlign = align, BackColor = Color.Black, UseMnemonic = false };
            Controls.Add(l); return l;
        }
        void Logo(int x, int y, int size)
        {
            var p = new Mark { Bounds = new Rectangle(x, y, size, size), BackColor = Color.Black }; Controls.Add(p);
        }
        sealed class Mark : Control
        {
            public Mark() => SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(BackColor); e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; Theme.DrawGlyphLogo(e.Graphics, new RectangleF(0, 0, Width, Height), Color.White); }
        }
        FlatBtn Press(string text, bool primary, int width, Action act)
        {
            var b = new FlatBtn(text, s, primary) { Size = new Size(width, S(primary && Screen == "main" ? 42 : 34)), BackColor = Color.Black };
            b.Click += (o, e) => act(); Controls.Add(b); return b;
        }

        void Main()
        {
            Clear("main"); int w = ClientSize.Width;
            Logo((w - S(76)) / 2, S(66), S(76));
            Words("Refill", Theme.UiTitle(20f), Color.White, new Rectangle(0, S(152), w, S(48)));
            var under = Words(trouble ?? "Sorts your downloads by itself.", Theme.Body(10f), trouble != null ? Theme.Red : Theme.Sub, new Rectangle(S(40), S(202), w - S(80), S(trouble != null ? 44 : 24)));
            var go = Press("Install", true, S(142), Go); go.Location = new Point((w - go.Width) / 2, under.Bottom + S(14));
            var more = new QuietBtn(s, "Options") { BackColor = Color.Black }; more.Location = new Point((w - more.Width) / 2, go.Bottom + S(8)); more.Click += (o, e) => Options(); Controls.Add(more);
            ActiveControl = go; AcceptButton = null;
        }

        void Options()
        {
            Clear("options"); trouble = null; int w = ClientSize.Width, x = S(28), wide = w - 2 * x;
            Logo(x, S(26), S(34));
            Words("Options", Theme.UiTitle(15f), Color.White, new Rectangle(x + S(46), S(24), wide - S(46), S(38)), ContentAlignment.MiddleLeft);
            Words("Where Refill goes", Theme.Body(10f), Theme.Sub, new Rectangle(x, S(78), wide, S(24)), ContentAlignment.MiddleLeft);
            var change = Press("Change", false, S(84), Change); change.Location = new Point(w - x - change.Width, S(108) + (S(40) - change.Height) / 2);
            path = new PathBox { Text = pick.Dir, Font = F(Theme.Body(10f)), Bounds = new Rectangle(x, S(108), change.Left - S(8) - x, S(40)), BackColor = Color.Black }; Controls.Add(path);
            int y = S(162);
            void Tick(string text, bool on, Action<bool> set)
            {
                var t = new TickRow(text, s) { On = on, Bounds = new Rectangle(x, y, wide, S(30)), BackColor = Color.Black };
                t.Flipped += set; Controls.Add(t); y += S(34);
            }
            Tick("Shortcut on the desktop", pick.Desktop, v => pick.Desktop = v);
            Tick("Shortcut in the Start menu", pick.StartMenu, v => pick.StartMenu = v);
            Tick("Start with Windows", pick.Startup, v => pick.Startup = v);
            Words("Links and archives are asked in Setup, not here.", Theme.Body(10f), Theme.Sub, new Rectangle(x, y + S(6), wide, S(24)), ContentAlignment.MiddleLeft);
            var back = Press("Back", false, S(72), Main); back.Location = new Point(x, ClientSize.Height - S(26) - back.Height);
            var go = Press("Install", true, S(84), Go); go.Location = new Point(w - x - go.Width, back.Top);
        }
        sealed class PathBox : Control
        {
            public PathBox() => SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics; g.Clear(BackColor); g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var r = new RectangleF(.5f, .5f, Width - 1, Height - 1); Kit.Fill(g, r, Height * .3f, Theme.Inner); Kit.Stroke(g, r, Height * .3f, Theme.Track, 1);
                int pad = Height * 14 / 40;
                TextRenderer.DrawText(g, Text, Font, new Rectangle(pad, 0, Width - 2 * pad, Height), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.PathEllipsis);
            }
        }

        void Change()
        {
            string got = PickForTest != null ? PickForTest(pick.Dir) : FolderPicker.Pick(this, "Where Refill goes", Directory.Exists(pick.Dir) ? pick.Dir : Path.GetDirectoryName(pick.Dir));
            if (string.IsNullOrEmpty(got)) return;
            pick.Dir = Installer.PlaceFor(got); path.Text = pick.Dir; path.Invalidate();
        }

        internal void ScreenForTest(string which)
        {
            if (which == "options") Options();
            else if (which == "old") Old(@"C:\Users\Sam\Downloads\Refill\Refill.exe");
            else if (which == "error") { trouble = "Refill is still open and working. Let it finish, or close it, and try again."; Main(); }
            else Main();
        }

        internal void Go()
        {
            if (working) return;
            working = true; Clear("working"); int w = ClientSize.Width;
            Logo((w - S(76)) / 2, S(96), S(76));
            var say = Words("Installing", Theme.Body(10f), Theme.Sub, new Rectangle(0, S(196), w, S(28)));
            Task.Run(() => Installer.Install(pick, files, version, doors, t => BeginInvoke((Action)(() => { if (!say.IsDisposed) say.Text = t; })))).ContinueWith(t =>
            {
                working = false; var done = t.IsFaulted ? new Installer.Done { Error = "Something went wrong: " + t.Exception.GetBaseException().Message } : t.Result; DoneForTest = done;
                if (IsDisposed) return;
                if (done.Error != null) { trouble = done.Error; Main(); return; }
                try { if (OpenForTest != null) OpenForTest(done.Exe); else Process.Start(new ProcessStartInfo(done.Exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(done.Exe) })?.Dispose(); }
                catch (Exception ex) { Log.Crash(ex); }
                if (done.Old.Count == 0) { Close(); return; }
                Old(done.Old[0]);
            }, ui);
        }

        // he had an unzipped Refill: said where it is, and left for him to delete
        void Old(string exe)
        {
            Clear("old"); int w = ClientSize.Width; string dir = Path.GetDirectoryName(exe);
            Logo((w - S(56)) / 2, S(52), S(56));
            Words("Refill is installed", Theme.UiTitle(15f), Color.White, new Rectangle(0, S(122), w, S(34)));
            Words("Your settings and history came along. The Refill you used before is still here, and you can delete it:", Theme.Body(10f), Theme.Sub, new Rectangle(S(50), S(162), w - S(100), S(48)));
            Words(dir, Theme.Body(10f), Theme.Text, new Rectangle(S(40), S(214), w - S(80), S(44)));
            var open = Press("Open that folder", false, S(150), () => { try { Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); } });
            var ok = Press("Done", true, S(100), Close); int all = open.Width + S(10) + ok.Width;
            open.Location = new Point((w - all) / 2, S(290)); ok.Location = new Point(open.Right + S(10), S(290));
        }
    }
}
