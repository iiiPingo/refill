using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // What a popup says and offers. Moves can be merged: many files arriving together make one popup.
    class PopupItem
    {
        public string Title = "", Sub = "";
        public List<(string label, bool primary, Func<string> act)> Buttons = new List<(string, bool, Func<string>)>();   // act returns the "done" text, or null to just close
        public List<MoveRecord> Moves;      // set for "Moved X to Y" popups (these merge)
    }

    // The small dark box at the bottom right. Never takes focus (WS_EX_NOACTIVATE + ShowWithoutActivation),
    // waits while a game or presentation is fullscreen, hides by itself after a few seconds unless the mouse is on it.
    class PopupHost : IDisposable
    {
        readonly Queue<PopupItem> queue = new Queue<PopupItem>();
        readonly Timer timer = new Timer { Interval = 500 };
        Popup current;
        public Func<IEnumerable<MoveRecord>, PopupItem> Remake;   // rebuilds a merged moves popup
        public Action OpenWindow;

        public PopupHost() { timer.Tick += (o, e) => { try { Tick(); } catch (Exception ex) { Log.Crash(ex); } }; timer.Start(); }

        public void Add(PopupItem item)
        {
            if (item.Moves != null && current != null && !current.IsDisposed && current.Item.Moves != null && !current.Closing && Remake != null)
            {
                current.SetItem(Remake(current.Item.Moves.Concat(item.Moves)));
                return;
            }
            var waiting = queue.FirstOrDefault(q => q.Moves != null);
            if (item.Moves != null && waiting != null && Remake != null)
            {
                var merged = Remake(waiting.Moves.Concat(item.Moves));
                waiting.Moves = merged.Moves; waiting.Title = merged.Title; waiting.Sub = merged.Sub; waiting.Buttons = merged.Buttons;
                return;
            }
            queue.Enqueue(item);
        }

        void Tick()
        {
            if (current != null && current.IsDisposed) current = null;
            if (current != null) { current.Tick(); return; }
            if (queue.Count == 0 || Fullscreen()) return;
            current = new Popup(queue.Dequeue(), this);
            current.ShowQuietly();
        }

        public void Opened() => OpenWindow?.Invoke();

        // a game, video or presentation fills the screen (or the screen is locked): hold the popups
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        public static bool Fullscreen()
        {
            try
            {
                if (SHQueryUserNotificationState(out int s) != 0) return false;
                return s == 1 || s == 2 || s == 3 || s == 4 || s == 7;   // not present, busy, D3D fullscreen, presentation, fullscreen app
            }
            catch { return false; }
        }

        public void Dispose() { timer.Dispose(); current?.Dispose(); }
    }

    class Popup : Form
    {
        public PopupItem Item { get; private set; }
        public bool Closing { get; private set; }
        readonly PopupHost host;
        readonly float s;
        readonly Font fTitle, fSub, fX;
        readonly List<FlatBtn> buttons = new List<FlatBtn>();
        DateTime shownAt, hideAt;
        bool fading;
        int S(float v) => (int)Math.Round(v * s);

        public Popup(PopupItem item, PopupHost host)
        {
            this.host = host;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.Card;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            fTitle = Theme.UiSemi(10f); fSub = Theme.Ui(8.75f); fX = new Font(Theme.IconFont, 8f);
            ClientSize = new Size(S(480), S(82));
            Cursor = Cursors.Hand;
            SetItem(item);
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008;   // NOACTIVATE, TOOLWINDOW (no taskbar / Alt+Tab), TOPMOST
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = Theme.IsLight ? 0 : 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);   // rounded corners (Windows 11)
                int border = Theme.Border.R | (Theme.Border.G << 8) | (Theme.Border.B << 16); Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);
            }
            catch { }
        }

        public void SetItem(PopupItem item)
        {
            Item = item;
            foreach (var b in buttons) { Controls.Remove(b); b.Dispose(); }
            buttons.Clear();
            int x = ClientSize.Width - S(14);
            for (int i = item.Buttons.Count - 1; i >= 0; i--)
            {
                var (label, primary, act) = item.Buttons[i];
                var b = new FlatBtn(label, s, primary) { Height = S(30), BackColor = Theme.Card };
                b.Width = Math.Max(S(64), TextRenderer.MeasureText(label, b.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(24));
                x -= b.Width;
                b.Location = new Point(x, (ClientSize.Height - b.Height) / 2 + S(4));
                x -= S(8);
                b.Click += (o, e) => Press(act);
                b.Cursor = Cursors.Hand;
                Controls.Add(b);
                buttons.Add(b);
            }
            hideAt = DateTime.UtcNow.AddSeconds(8);
            Invalidate();
        }

        void Press(Func<string> act)
        {
            string done = null;
            try { done = act?.Invoke(); } catch (Exception ex) { Log.Crash(ex); done = "Something went wrong"; }
            if (done == null) { FadeOut(); return; }
            Item = new PopupItem { Title = done, Sub = Item.Sub };
            foreach (var b in buttons) { Controls.Remove(b); b.Dispose(); }
            buttons.Clear();
            hideAt = DateTime.UtcNow.AddSeconds(2.5);
            Invalidate();
        }

        int TextRight => buttons.Count > 0 ? buttons.Min(b => b.Left) - S(10) : ClientSize.Width - S(30);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Card);
            Theme.DrawLogo(g, new RectangleF(S(14), (ClientSize.Height - S(34)) / 2f, S(34), S(34)));
            int tx = S(60);
            TextRenderer.DrawText(g, Item.Title, fTitle, new Rectangle(tx, S(18), TextRight - tx, S(24)), Theme.Text, Ux.L);
            TextRenderer.DrawText(g, Item.Sub, fSub, new Rectangle(tx, S(42), TextRight - tx, S(20)), Theme.Sub, Ux.L);
            TextRenderer.DrawText(g, "", fX, new Rectangle(ClientSize.Width - S(24), S(4), S(20), S(18)), Theme.Dim, Ux.C);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (new Rectangle(ClientSize.Width - S(28), 0, S(28), S(24)).Contains(e.Location)) { FadeOut(); return; }
            host.Opened();     // a click on the text opens Refill's window
            FadeOut();
        }

        public void ShowQuietly()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - S(14), wa.Bottom - Height - S(14));
            Opacity = 0;
            Show();
            shownAt = DateTime.UtcNow;
            hideAt = shownAt.AddSeconds(8);
            var t = new Timer { Interval = 15 };
            t.Tick += (o, e) => { Opacity = Math.Min(1, Opacity + 0.12); if (Opacity >= 1) { t.Stop(); t.Dispose(); } };
            t.Start();
        }

        // called twice a second by the host
        public void Tick()
        {
            if (Closing) return;
            if (Bounds.Contains(Cursor.Position)) { hideAt = DateTime.UtcNow.AddSeconds(3); return; }   // reading it: stay
            if (DateTime.UtcNow > hideAt) FadeOut();
        }

        void FadeOut()
        {
            if (fading) return;
            fading = Closing = true;
            var t = new Timer { Interval = 15 };
            t.Tick += (o, e) => { Opacity = Math.Max(0, Opacity - 0.1); if (Opacity <= 0) { t.Stop(); t.Dispose(); Close(); Dispose(); } };
            t.Start();
        }
    }
}
