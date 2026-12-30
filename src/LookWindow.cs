using System;
using System.Collections.Generic;
using System.Drawing;

using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // Quick look for the Shelf and quick search: the same view as in the main window, in a small window of its own,
    // because those two are too small to hold it.
    sealed class LookWindow : Form, IScaled
    {
        readonly float s;
        public float GlassScale => s;
        int S(float v) => (int)Math.Round(v * s);
        readonly QuickLookView view;
        public QuickLookView ViewForTest => view;
        public static LookWindow Current { get; private set; }

        // act: rename, move, delete and open, as the window it was opened from does them. back: closed, on this file
        public static LookWindow Open(Form over, List<string> files, int index, float s, Action<string, string> act, Action<string> back)
        {
            Current?.Close();
            var w = new LookWindow(over, files, index, s, act, back);
            Current = w;
            w.Show(over); w.Activate();
            return w;
        }

        LookWindow(Form over, List<string> files, int index, float scale, Action<string, string> act, Action<string> back)
        {
            s = scale;
            Text = "Quick look"; Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; KeyPreview = true; MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual; BackColor = Theme.Bg;
            var wa = Screen.FromControl(over).WorkingArea;
            Size = new Size(Math.Min(S(960), wa.Width * 85 / 100), Math.Min(S(680), wa.Height * 85 / 100));
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
            WindowRise.Ready(this);

            var req = new QuickLookRequest { Index = index, MayChange = FindActions.MayChange };
            req.Files.AddRange(files);
            view = new QuickLookView(req, new ConvertOptions(), s, (verb, arg, path) => { if (over.IsHandleCreated && !over.IsDisposed) over.BeginInvoke((Action)(() => { try { act(verb, path); } catch (Exception ex) { Log.Crash(ex); } })); })
            { Alone = true, Dock = DockStyle.Fill, BackColor = Theme.Bg };
            view.Closed += () => { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Close); };
            Controls.Add(view);
            FormClosed += (o, e) =>
            {
                if (Current == this) Current = null;
                string at = view.Current;
                if (!over.IsDisposed) { over.Activate(); back(at); }
            };
        }

        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ClassStyle |= 0x00020000; return cp; } }   // CS_DROPSHADOW
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
                int edge = Theme.EdgeRef(Theme.Bg); Native.DwmSetWindowAttribute(Handle, 34, ref edge, 4);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        protected override void OnLoad(EventArgs e) { base.OnLoad(e); GlassUi.Wear(this); view.Open(); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); WindowRise.In(this, s, 10, 180); }
        protected override void OnPaintBackground(PaintEventArgs e) => Theme.Back(e.Graphics, this);

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if ((k & Keys.Alt) != 0) return base.ProcessCmdKey(ref msg, k);
            try { if (view.HandleKey(k, ((long)msg.LParam & 0x40000000) != 0)) return true; } catch (Exception ex) { Log.Crash(ex); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }

        // its head moves it (the view lets those presses through)
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { long l = m.LParam.ToInt64(); var p = PointToClient(new Point(unchecked((short)(l & 0xffff)), unchecked((short)(l >> 16 & 0xffff)))); m.Result = (IntPtr)(p.Y < S(56) ? 2 : 1); return; }
            base.WndProc(ref m);
        }
    }
}
