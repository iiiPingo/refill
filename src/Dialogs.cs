using System;
using System.Drawing;
using System.Windows.Forms;

namespace Refill
{
    // a small dark yes/no box (no white native MessageBox); same as Minibar's
    class DarkConfirm : DarkDialog
    {
        public DarkConfirm(string title, string text, string yes, float s, string no = "Cancel") : base(title, s, 200)
        {
            var l = new Label { Text = text, Font = Theme.Ui(10f), ForeColor = Theme.Sub, Location = new Point(S(24), S(58)), Size = new Size(S(412), S(80)), BackColor = Theme.Bg, UseMnemonic = false };
            Controls.Add(l);
            Buttons(yes, no, S(148));
        }
    }

    // a small dark box with one text field (name patterns, folder names)
    class DarkInput : DarkDialog
    {
        readonly DarkBox box;
        public string Value => box.Box.Text.Trim();

        public DarkInput(string title, string text, string value, string yes, float s) : base(title, s, 220)
        {
            var l = new Label { Text = text, Font = Theme.Ui(9.5f), ForeColor = Theme.Sub, Location = new Point(S(24), S(56)), Size = new Size(S(412), S(44)), BackColor = Theme.Bg, UseMnemonic = false };
            box = new DarkBox(s) { Location = new Point(S(24), S(108)), Size = new Size(S(412), S(36)) };
            box.Box.Text = value ?? "";
            Controls.Add(l);
            Controls.Add(box);
            Buttons(yes, "Cancel", S(166));
            Shown += (o, e) => { box.Box.Focus(); box.Box.SelectAll(); };
            box.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter && Value.Length > 0) { e.SuppressKeyPress = true; DialogResult = DialogResult.OK; Close(); } };
        }
    }

    class DarkDialog : Form
    {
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
            ClientSize = new Size(S(460), S(height));
            Controls.Add(new Label { Text = title, Font = Theme.UiTitle(13f), ForeColor = Theme.Text, Location = new Point(S(24), S(20)), AutoSize = true, BackColor = Theme.Bg, UseMnemonic = false });
            KeyPreview = true;
            KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };
        }

        protected void Buttons(string yes, string no, int y)
        {
            var ok = new FlatBtn(yes, s, true) { Location = new Point(S(460 - 24 - 130), y), Width = S(130) };
            ok.Click += (o, e) => { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(ok);
            if (no != null)
            {
                var cancel = new FlatBtn(no, s) { Location = new Point(S(460 - 24 - 130 - 10 - 110), y), Width = S(110) };
                cancel.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
                Controls.Add(cancel);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int dark = 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4); int cap = Theme.Bg.R | (Theme.Bg.G << 8) | (Theme.Bg.B << 16); Native.DwmSetWindowAttribute(Handle, 35, ref cap, 4); } catch { }
        }

        // a one-button dark message (instead of MessageBox)
        public static void Tell(IWin32Window owner, string title, string text, float s)
        {
            using (var d = new DarkConfirm(title, text, "OK", s, null)) d.ShowDialog(owner);
        }
    }
}
