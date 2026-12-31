using System;
using System.Drawing;
using System.Windows.Forms;

namespace Refill
{
    // a small dark yes/no box (no white native MessageBox); same as Minibar's
    class DarkConfirm : DarkDialog
    {
        // as tall as its words: the buttons stand just under them
        public DarkConfirm(string title, string text, string yes, float s, string no = "Cancel") : base(title, s, 58 + High(text, s) + 22 + 32 + 22)
        {
            int high = High(text, s);
            Controls.Add(new SLabel { Text = text, Font = Theme.Body(10f), ForeColor = Theme.Sub, Location = new Point(S(24), S(58)), Size = new Size(S(412), S(high)), BackColor = Theme.Bg, UseMnemonic = false });
            Buttons(yes, no, S(58 + high + 22));
        }

        // the height its words need, in units; a very long list of files is cut
        static int High(string text, float s)
        {
            using (var f = Theme.Body(10f))
            {
                int px = TextRenderer.MeasureText(string.IsNullOrEmpty(text) ? " " : text, f, new Size((int)Math.Round(406 * s), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Height;
                return Math.Min(400, (int)Math.Ceiling(px / s) + 6);
            }
        }
    }

    // a small dark box with one text field (name patterns, folder names)
    class DarkInput : DarkDialog
    {
        readonly DarkBox box;
        public string Value => box.Box.Text.Trim();

        public DarkInput(string title, string text, string value, string yes, float s) : base(title, s, 220)
        {
            var l = new SLabel { Text = text, Font = Theme.Body(9.5f), ForeColor = Theme.Sub, Location = new Point(S(24), S(56)), Size = new Size(S(412), S(44)), BackColor = Theme.Bg, UseMnemonic = false };
            box = new DarkBox(s) { Location = new Point(S(24), S(108)), Size = new Size(S(412), S(36)) };
            box.Box.Text = value ?? "";
            Controls.Add(l);
            Controls.Add(box);
            Buttons(yes, "Cancel", S(166));
            Shown += (o, e) => { box.Box.Focus(); box.Box.SelectAll(); };
            box.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter && Value.Length > 0) { e.SuppressKeyPress = true; DialogResult = DialogResult.OK; Close(); } };
        }
    }

    // Rename: the name without its ending is selected (like Explorer), and a bad name is explained as you type
    class RenameBox : DarkDialog
    {
        readonly DarkBox box;
        readonly Label why;
        readonly Func<string, string> check;
        public string Value => box.Box.Text.Trim();
        public string ErrorForTest => why.Text;

        public RenameBox(string current, string suggest, Func<string, string> check, float s) : base("Rename", s, 236)
        {
            this.check = check;
            var l = new SLabel { Text = suggest != null && suggest != current ? "It has no ending, so Windows can't tell what it is. Refill thinks it's " + System.IO.Path.GetExtension(suggest) + "." : "Type a new name. The ending stays as it is if you leave it off.", Font = Theme.Body(9.5f), ForeColor = Theme.Sub, Location = new Point(S(24), S(56)), Size = new Size(S(412), S(44)), BackColor = Theme.Bg, UseMnemonic = false };
            box = new DarkBox(s) { Location = new Point(S(24), S(104)), Size = new Size(S(412), S(36)) };
            box.Box.Text = suggest ?? current ?? "";
            why = new SLabel { Text = "", Font = Theme.Body(9f), ForeColor = Theme.Red, Location = new Point(S(24), S(146)), Size = new Size(S(412), S(22)), BackColor = Theme.Bg, UseMnemonic = false };
            Controls.Add(l); Controls.Add(box); Controls.Add(why);
            Buttons("Rename", "Cancel", S(178));
            Shown += (o, e) =>
            {
                box.Box.Focus();
                string t = box.Box.Text, ext = System.IO.Path.GetExtension(t);
                box.Box.Select(0, ext.Length > 0 && ext.Length < t.Length ? t.Length - ext.Length : t.Length);
            };
            box.Box.TextChanged += (o, e) => Check();
            box.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Accept(); } };
            FormClosing += (o, e) => { if (DialogResult == DialogResult.OK && Check() != null) e.Cancel = true; };
            Check();
        }

        string Check()
        {
            string err = check?.Invoke(Value);
            why.Text = err ?? "";
            return err;
        }

        public void Accept() { if (Check() == null) { DialogResult = DialogResult.OK; Close(); } }
        public void TypeForTest(string t) => box.Box.Text = t;
    }

    class DarkDialog : Form, IGlassy, IScaled
    {
        // Tests: a dialog that opens as a modal window closes itself at once (Cancel) and its title is noted here,
        // so a test that reaches a dialog by mistake reports it instead of waiting forever for a click.
        public static bool NeverWaitForTest;
        public static readonly System.Collections.Generic.List<string> OpenedForTest = new System.Collections.Generic.List<string>();

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (NeverWaitForTest && Modal)
            {
                lock (OpenedForTest) OpenedForTest.Add(Text);
                BeginInvoke((Action)(() => { DialogResult = DialogResult.Cancel; Close(); }));
            }
        }

        protected readonly float s;
        protected int S(float v) => (int)Math.Round(v * s);

        protected DarkDialog(string title, float scale, int height)
        {
            s = scale;
            Text = title;
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            ClientSize = new Size(S(460), S(height));
            Controls.Add(new SLabel { Text = title, Font = Theme.UiTitle(13f), ForeColor = Theme.Text, Location = new Point(S(24), S(20)), AutoSize = true, BackColor = Theme.Bg, UseMnemonic = false });
            // on the glass: a sheet of glass over the window it belongs to, which dims behind it
            // with no graphics device yet (the watcher's first window in a while) it is the same sheet, painted plainly
            if (GlassUi.On && !Plain) { FormBorderStyle = FormBorderStyle.None; floats = !Anchored && GlassUi.Ready(); if (floats) Opacity = .01; }
            KeyPreview = true;
            KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };
        }

        // a dialog that keeps its own plain window (one with a text box of many lines)
        protected virtual bool Plain => false;
        // on the glass, but a window of its own instead of a sheet floating over its owner (one that plays a video)
        protected virtual bool Anchored => false;
        public float GlassScale => s;
        GlassHost glass;
        readonly bool floats;
        Timer proof;
        const int ProofMs = 250;
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (FormBorderStyle != FormBorderStyle.None) { GlassHost.ShowPainted(this); return; }
            if (Anchored) { Solid(); glass = GlassUi.Wear(this); if (glass == null) GlassHost.ShowPainted(this); return; }
            if (floats) glass = GlassUi.Wear(this, Owner);
            if (glass == null) { Solid(); GlassHost.ShowPainted(this); return; }
            glass.Floats = glass.Sheet = true;
            glass.Lost = Solid;
            // the window itself is all but see-through: no picture on the glass by now, and it shows itself instead
            proof = new Timer { Interval = ProofMs };
            proof.Tick += (o, a) => { proof.Stop(); if (glass != null && glass.Alive && !glass.Covers) glass.Close(); };
            proof.Start();
        }
        void Solid()
        {
            if (IsDisposed) return;
            Opacity = 1;
            try
            {
                int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);   // rounded corners (Windows 11)
                int edge = Theme.EdgeRef(Theme.Bg); Native.DwmSetWindowAttribute(Handle, 34, ref edge, 4);
            }
            catch (Exception hid) { Log.Hidden(hid); }
            Invalidate(true);
        }
        protected override void Dispose(bool disposing) { if (disposing) proof?.Dispose(); base.Dispose(disposing); }
        void IGlassy.Compose(GlassPen p)
        {
            var all = new RectangleF(0, 0, ClientSize.Width, ClientSize.Height);
            float t = p.Glide(1, 1, 38, .85f, .3f), k = Math.Min(1, t);
            var r = RectangleF.Inflate(all, -all.Width * .04f * (1 - k), -all.Height * .04f * (1 - k));
            glass.Shape = r; glass.ShapeR = S(22); glass.ShapeShow = 1;   // it grows into place, solid from its first picture: a fade let the page behind show through
            p.At = GlassPen.Chrome;
            p.Pane(r, S(22));
        }
        // the sheet has no title bar: it moves by any part that isn't a control
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || FormBorderStyle != FormBorderStyle.None) return;
            Capture = false;
            var m = Message.Create(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);   // WM_NCLBUTTONDOWN on the caption
            WndProc(ref m);
        }

        // Enter in a box does what the bright button does
        protected static void EnterIn(DarkBox box, Action accept) => box.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; accept(); } };

        protected (FlatBtn yes, FlatBtn no) Buttons(string yes, string no, int y)
        {
            var ok = new FlatBtn(yes, s, true);
            // a long answer ("Upload and copy link") makes its button wider rather than ending in "..."
            ok.Width = Math.Max(S(130), Ux.Wide(yes, ok.Font, TextFormatFlags.Default) + S(32));
            ok.Location = new Point(S(460 - 24) - ok.Width, y);
            ok.Click += (o, e) => { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(ok);
            FlatBtn cancel = null;
            if (no != null)
            {
                cancel = new FlatBtn(no, s) { Location = new Point(ok.Left - S(10) - S(110), y), Width = S(110) };
                cancel.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
                Controls.Add(cancel);
            }
            return (ok, cancel);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyTitleBar(Handle);
        }

        // the dialog sits on the same gradient as the main window
        protected override void OnPaintBackground(PaintEventArgs e) => Theme.Back(e.Graphics, this);

        // a one-button dark message (instead of MessageBox)
        // with no window under it (after an uninstall, or when Refill can't start) it goes in the middle of the screen, not the corner
        internal static DarkConfirm Said(IWin32Window owner, string title, string text, float s)
            => new DarkConfirm(title, text, "OK", s, null) { StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent };
        public static void Tell(IWin32Window owner, string title, string text, float s)
        {
            using (var d = Said(owner ?? Form.ActiveForm, title, text, s)) d.ShowDialog(owner);
        }
    }
}
