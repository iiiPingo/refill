using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // Settings > General, last row: "Remove Refill". It asks, runs the ticked steps (RemoveRefill), says where Refill is,
    // and closes it. Nothing of the user's is touched.
    partial class MainWindow
    {
        internal RemoveRefill.Doors RemoveDoorsForTest;   // a test window never reaches Windows without these
        internal Func<RemoveBox, DialogResult> RemoveAskForTest;
        internal Func<RemovedBox, DialogResult> RemoveToldForTest;
        internal Action RemoveExitForTest;

        void RemoveRow()
        {
            Also(R("Remove Refill", "Takes what Refill added to Windows back out. Your files stay.",
                kit.Button("Remove Refill", RemovePressed)), "uninstall delete");
        }

        internal void RemovePressed()
        {
            if (forTest && RemoveDoorsForTest == null) return;
            if (!forTest && Installer.IsInstalled(Application.ExecutablePath))   // the installer put it here: the same as in Windows' Apps list
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, "--uninstall") { UseShellExecute = false })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
                return;
            }
            var doors = RemoveDoorsForTest ?? new RemoveRefill.Doors();
            List<string> picked;
            using (var ask = new RemoveBox(RemoveRefill.Look(doors), s))
            {
                if ((RemoveAskForTest != null ? RemoveAskForTest(ask) : ask.ShowDialog(this)) != DialogResult.OK) return;
                picked = ask.Picked;
            }
            var done = RemoveRefill.Run(doors, picked);
            RemoveRefill.TurnOff(st, picked);
            Save();
            using (var told = new RemovedBox(done.Failed, doors.Exe, s))
            {
                told.OpenFolder = f => { if (!forTest && Directory.Exists(f)) OpenPath(f); };
                if (RemoveToldForTest != null) RemoveToldForTest(told); else told.ShowDialog(this);
            }
            if (RemoveExitForTest != null) { RemoveExitForTest(); return; }
            if (forTest) return;
            // as "Refill.exe --exit" does: the watcher and this window close
            Mcp.AskToExit();
            Native.PostMessage(Native.HWND_BROADCAST, Native.WM_EXIT, IntPtr.Zero, IntPtr.Zero);
        }
    }

    // a tick box with its words
    sealed class TickRow : MbControl
    {
        bool on = true;
        public event Action<bool> Flipped;
        public bool On { get => on; set { if (on != value) { on = value; Invalidate(); Flipped?.Invoke(on); } } }
        public TickRow(string text, float scale) : base(scale)
        {
            Text = text; Font = Theme.Word(10f); Cursor = Cursors.Hand; Height = S(30);
            SetStyle(ControlStyles.Selectable | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); On = !On; }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) { On = !On; e.Handled = true; } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var box = new Rectangle(S(1), (Height - S(20)) / 2, S(20), S(20));
            if (on) { Kit.Fill(g, box, S(6), Theme.Accent); Icons.Draw(g, Glyphs.Check, new Rectangle(box.X + S(3), box.Y + S(3), S(14), S(14)), Theme.Ink, S(13)); }
            else Kit.Stroke(g, box, S(6), Theme.Sub, Math.Max(1.5f, 1.5f * s));
            if (Focused && ShowFocusCues) Kit.Stroke(g, Rectangle.Inflate(box, S(2), S(2)), S(8), Theme.Accent, Math.Max(1, s));
            Ux.Text(g, Text, Font, new Rectangle(S(32), 0, Width - S(32), Height), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    // the question: what goes, ticked, and what stays
    sealed class RemoveBox : DarkDialog
    {
        readonly List<(string group, TickRow row)> rows = new List<(string, TickRow)>();
        public List<string> Picked => rows.Where(r => r.row.On).Select(r => r.group).ToList();
        public IEnumerable<TickRow> RowsForTest => rows.Select(r => r.row);
        public readonly string SaysForTest;

        public RemoveBox(List<RemoveRefill.Step> steps, float s) : base("Remove Refill", s, Tall(steps, s))
        {
            int y = 58;
            var groups = steps.Where(x => x.On).Select(x => x.Group).Distinct().ToList();
            if (groups.Count > 0) { Words("Take out of Windows:", y, 20, Theme.Sub); y += 28; }
            else { Words("Refill has added nothing to Windows. Remove closes it.", y, 40, Theme.Sub); y += 48; }
            foreach (var group in groups)
            {
                var row = new TickRow(group, s) { Location = new Point(S(24), S(y)), Size = new Size(S(412), S(30)), BackColor = Theme.Bg };
                rows.Add((group, row));
                Controls.Add(row);
                y += 34;
            }
            y += 8;
            Words(Stays, y, High(Stays, s), Theme.Text); y += High(Stays, s) + 10;
            string left = Left(steps);
            if (left.Length > 0) { Words(left, y, High(left, s), Theme.Sub); y += High(left, s) + 10; }
            SaysForTest = Stays + "\n" + left;
            Buttons("Remove", "Cancel", S(y + 8));
        }

        const string Stays = "All your files and folders stay where they are. Refill.exe, your settings and history stay too.";
        static string Left(List<RemoveRefill.Step> steps) =>
            string.Join("\n", steps.Where(x => x.Other != null).Select(x => "Left as it is, not this Refill's: " + x.Name + " (" + x.Other + ")"));
        void Words(string text, int y, int high, Color c) =>
            Controls.Add(new SLabel { Text = text, Font = Theme.Body(10f), ForeColor = c, Location = new Point(S(24), S(y)), Size = new Size(S(412), S(high)), BackColor = Theme.Bg, UseMnemonic = false });

        static int High(string text, float s)
        {
            using (var f = Theme.Body(10f))
                return (int)Math.Ceiling(TextRenderer.MeasureText(text, f, new Size((int)Math.Round(406 * s), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height / s) + 4;
        }
        static int Tall(List<RemoveRefill.Step> steps, float s)
        {
            int groups = steps.Where(x => x.On).Select(x => x.Group).Distinct().Count();
            string left = Left(steps);
            return 58 + (groups > 0 ? 28 + groups * 34 : 48) + 8 + High(Stays, s) + 10 + (left.Length > 0 ? High(left, s) + 10 : 0) + 8 + 32 + 22;
        }
    }

    // the last message: where Refill is, so it can be deleted by hand; the two folders can be opened
    sealed class RemovedBox : DarkDialog
    {
        public Action<string> OpenFolder;
        public readonly string SaysForTest;

        public RemovedBox(List<string> failed, string exe, float s) : base("Refill is out of Windows", s, Tall(failed, exe, s))
        {
            SaysForTest = Says(failed, exe);
            if (failed.Count > 0) Text = "Some of it didn't come out";
            foreach (var title in Controls.OfType<SLabel>().Where(l => l.AutoSize)) title.Text = Text;
            int high = High(SaysForTest, s);
            Controls.Add(new SLabel { Text = SaysForTest, Font = Theme.Body(10f), ForeColor = Theme.Sub, Location = new Point(S(24), S(58)), Size = new Size(S(412), S(high)), BackColor = Theme.Bg, UseMnemonic = false });
            int y = 58 + high + 12;
            FlatBtn Folder(string text, int x, string dir)
            {
                var b = new FlatBtn(text, s) { Location = new Point(S(x), S(y)), Size = new Size(S(200), S(32)) };
                b.Click += (o, e) => OpenFolder?.Invoke(dir);
                Controls.Add(b);
                return b;
            }
            Folder("Open Refill's folder", 24, Path.GetDirectoryName(exe));
            Folder("Open data folder", 236, Paths.DataDir);
            var close = new FlatBtn("Close Refill", s, true) { Location = new Point(S(296), S(y + 46)), Size = new Size(S(140), S(32)) };
            close.Click += (o, e) => { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(close);
            AcceptButton = null;
        }

        static string Says(List<string> failed, string exe) =>
            (failed.Count > 0 ? string.Join("\n", failed) + "\n\n" : "") +
            "Refill closes now. Your files, folders and settings stay.\n\nRefill itself is here, to delete whenever you like:\n" + exe;
        static int High(string text, float s)
        {
            using (var f = Theme.Body(10f))
                return Math.Min(400, (int)Math.Ceiling(TextRenderer.MeasureText(text, f, new Size((int)Math.Round(406 * s), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height / s) + 6);
        }
        static int Tall(List<string> failed, string exe, float s) => 58 + High(Says(failed, exe), s) + 12 + 46 + 32 + 22;
    }
}
