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
        public Action OnClick;              // a click on the popup itself (not a button): null = open Refill's window
        public string Key;                   // popups with the same key replace each other instead of stacking
        public int Seconds;                 // how long it stays; 0 = the usual 8. Undo popups take the Settings choice (1 to 5) and show a countdown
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
        // windows a popup must never sit on (the Quick Download window). Popups are topmost and show at the same corner, so a
        // popup over that window put its Show button right where its Download button is, and the next click opened Explorer.
        public Func<IEnumerable<Rectangle>> Avoid;

        public PopupHost() { timer.Tick += (o, e) => { try { Tick(); } catch (Exception ex) { Log.Crash(ex); } }; timer.Start(); }

        public void Add(PopupItem item)
        {
            if (item.Moves != null && current != null && !current.IsDisposed && current.Item.Moves != null && !current.Leaving && Remake != null)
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
            if (item.Key != null)
            {
                if (current != null && !current.IsDisposed && !current.Leaving && current.Item.Key == item.Key) { current.SetItem(item); return; }
                var same = queue.FirstOrDefault(q => q.Key == item.Key);
                if (same != null) { same.Title = item.Title; same.Sub = item.Sub; same.Buttons = item.Buttons; return; }
            }
            queue.Enqueue(item);
        }

        void Tick()
        {
            if (current != null && current.IsDisposed) current = null;
            if (current != null && !current.Visible && !current.Leaving)
            {
                // waiting for room (a Quick Download window took its place)
                if (!Fullscreen()) current.ShowClear(AvoidNow());
                return;
            }
            if (current != null) { Dodge(); if (current != null && !current.IsDisposed) current.Tick(); return; }
            if (queue.Count == 0 || Fullscreen()) return;
            current = new Popup(queue.Dequeue(), this);
            current.ShowClear(AvoidNow());
        }

        // a Quick Download window just showed or moved: the popup showing gets out of its way at once, before a click lands
        public void Dodge()
        {
            if (current == null || current.IsDisposed || !current.Visible || current.Leaving) return;
            current.Dodge(AvoidNow());
        }

        List<Rectangle> AvoidNow()
        {
            try { return (Avoid?.Invoke() ?? Enumerable.Empty<Rectangle>()).Where(r => r.Width > 0 && r.Height > 0).ToList(); }
            catch (Exception ex) { Log.Crash(ex); return new List<Rectangle>(); }
        }

        // where a popup goes: the bottom right corner of the screen, or the nearest spot that covers none of the windows it must
        // keep clear of (just above one, or just left of one). Null when there is no such spot on the screen.
        public static Point? Place(Size size, Rectangle work, IList<Rectangle> avoid, int margin, int gap)
        {
            var corner = new Point(work.Right - size.Width - margin, work.Bottom - size.Height - margin);
            var tries = new List<Point> { corner };
            foreach (var a in avoid ?? new List<Rectangle>())
            {
                tries.Add(new Point(corner.X, a.Top - gap - size.Height));
                tries.Add(new Point(a.Left - gap - size.Width, corner.Y));
                tries.Add(new Point(a.Right - size.Width, a.Top - gap - size.Height));
            }
            foreach (var p in tries.OrderBy(t => Math.Abs(t.X - corner.X) + Math.Abs(t.Y - corner.Y)))
            {
                var r = new Rectangle(p, size);
                if (!work.Contains(r)) continue;
                if (avoid != null && avoid.Any(a => { var x = a; x.Inflate(gap / 2, gap / 2); return x.IntersectsWith(r); })) continue;
                return p;
            }
            return null;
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
        public bool Leaving { get; private set; }
        readonly PopupHost host;
        readonly float s;
        readonly Font fTitle, fSub, fX, fSecs;
        readonly List<FlatBtn> buttons = new List<FlatBtn>();
        DateTime shownAt, hideAt;
        bool fading;
        readonly Timer countdown = new Timer();   // runs only while an Undo popup shows its ring
        double Life => Item.Seconds > 0 ? Item.Seconds : 8;
        bool Counting => Item.Moves != null && Item.Seconds > 0 && Item.Buttons.Count > 0;
        // 1 = all the time is left, 0 = it closes now
        public double LeftForTest => Remaining();
        double Remaining() { double l = (hideAt - DateTime.UtcNow).TotalSeconds / Life; return l < 0 ? 0 : l > 1 ? 1 : l; }
        int S(float v) => (int)Math.Round(v * s);
        // a click right after the popup appeared (or moved) was aimed at what was there before: it does nothing
        public const int ArmMs = 700;
        DateTime armedAt;
        public bool Armed => DateTime.UtcNow >= armedAt;
        void Arm() => armedAt = DateTime.UtcNow.AddMilliseconds(ArmMs);
        public void ArmNowForTest() => armedAt = DateTime.MinValue;
        public void PressForTest(int i) { if (i >= 0 && i < buttons.Count && Armed) Press(Item.Buttons[i].act); }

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
            fTitle = Theme.UiSemi(10f); fSub = Theme.Body(8.75f); fX = new Font(Theme.IconFont, 8f); fSecs = Theme.Body(7.5f);
            ClientSize = new Size(S(480), S(82));
            Cursor = Cursors.Hand;
            countdown.Tick += (o, e) =>
            {
                if (Leaving || IsDisposed) { countdown.Stop(); return; }
                if (Bounds.Contains(Cursor.Position)) hideAt = DateTime.UtcNow.AddSeconds(Life);   // reading it: the clock waits
                else if (DateTime.UtcNow > hideAt) { FadeOut(); return; }
                Invalidate(RingBox); Invalidate(BarBox);
            };
            Arm();
            SetItem(item);
        }
        public bool StackedForTest => stacked;
        bool stacked;   // a long title would be cut by the buttons: the buttons drop to a row of their own under the text
        int TopH => stacked ? S(82) : ClientSize.Height;
        Rectangle RingBox => new Rectangle(S(10), (TopH - S(42)) / 2, S(42), S(42));
        Rectangle BarBox => new Rectangle(0, ClientSize.Height - S(4), ClientSize.Width, S(4));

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
                int dark = 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);   // rounded corners (Windows 11)
                int border = Theme.EdgeRef(Theme.Card); Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);   // blended: Windows ignores see-through
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        public void SetItem(PopupItem item)
        {
            Item = item;
            foreach (var b in buttons) { Controls.Remove(b); b.Dispose(); }
            buttons.Clear();
            // does the title fit beside the buttons? If not, they go on a row under the text
            int need = 0;
            using (var fb = Theme.UiSemi(9f))
                foreach (var bt in item.Buttons) need += Math.Max(S(64), Ux.Wide(bt.label, fb) + S(24)) + S(8);
            int titleW = Math.Max(Ux.Wide(item.Title ?? "", fTitle), 0);
            stacked = item.Buttons.Count > 0 && titleW > ClientSize.Width - S(14) - need - S(10) - S(60) - S(8);
            ClientSize = new Size(ClientSize.Width, stacked ? S(124) : S(82));
            int x = ClientSize.Width - S(14);
            for (int i = item.Buttons.Count - 1; i >= 0; i--)
            {
                var (label, primary, act) = item.Buttons[i];
                var b = new FlatBtn(label, s, primary) { Height = S(30), BackColor = Theme.Card, TakesFocus = false };   // a TopMost form focuses its first control when shown: none here
                b.Width = Math.Max(S(64), Ux.Wide(label, b.Font) + S(24));
                x -= b.Width;
                b.Location = new Point(x, stacked ? S(76) : (ClientSize.Height - b.Height) / 2 + S(4));
                x -= S(8);
                b.Click += (o, e) => { if (Armed) Press(act); };
                b.Cursor = Cursors.Hand;
                Controls.Add(b);
                buttons.Add(b);
            }
            hideAt = DateTime.UtcNow.AddSeconds(Life);
            countdown.Interval = Ux.Smooth ? 33 : 250;
            if (Counting && IsHandleCreated && Visible) countdown.Start(); else countdown.Stop();   // hidden (waiting for room): its clock starts when it shows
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
            countdown.Stop();
            hideAt = DateTime.UtcNow.AddSeconds(2.5);
            Invalidate();
        }

        int TextRight => buttons.Count > 0 && !stacked ? buttons.Min(b => b.Left) - S(10) : ClientSize.Width - S(30);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            Theme.DrawLogo(g, new RectangleF(S(14), (TopH - S(34)) / 2f, S(34), S(34)));
            if (Counting)
            {
                // the time left, as a ring round the logo and a thin line along the bottom (it waits while the mouse is on it)
                double left = Remaining();
                var ring = RingBox; ring.Inflate(-S(2), -S(2));
                float thick = Math.Max(2f, 2.5f * s);
                Kit.Stroke(g, RectangleF.Inflate(ring, thick / 2 - .5f, thick / 2 - .5f), ring.Width / 2f + thick / 2, Theme.Border, thick);
                if (GlassPen.Of(g) != null)
                {
                    int n = Math.Max(1, (int)(48 * left));
                    if (left > .002) Kit.Lines(g, Theme.Accent, thick, Enumerable.Range(0, n + 1).Select(i => { double a = -Math.PI / 2 + 2 * Math.PI * left * i / n; return new PointF(ring.X + ring.Width / 2f + (float)Math.Cos(a) * ring.Width / 2f, ring.Y + ring.Height / 2f + (float)Math.Sin(a) * ring.Height / 2f); }).ToArray());
                }
                else
                using (var arc = new Pen(Theme.Accent, Math.Max(2f, 2.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    if (left > 0.002) g.DrawArc(arc, ring, -90, (float)(360 * left));
                Kit.Box(g, Theme.Accent, new RectangleF(0, ClientSize.Height - S(3), (float)(ClientSize.Width * left), S(3)));
                int secs = (int)Math.Ceiling(left * Life);
                // the seconds sit on a small plate of their own, or the ring runs through the figure
                var plate = new Rectangle(ring.Right - S(14), ring.Bottom - S(15), S(20), S(17));
                Kit.Fill(g, plate, plate.Height / 2f, Palette.Over(Theme.Bg, Theme.Glass(Theme.Card)));
                Ux.Text(g, secs + "s", fSecs, plate, Theme.Sub, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
            int tx = S(60);
            Ux.Text(g, Item.Title, fTitle, new Rectangle(tx, S(18), TextRight - tx, S(24)), Theme.Text, Ux.L);
            Ux.Text(g, Item.Sub, fSub, new Rectangle(tx, S(42), TextRight - tx, S(20)), Theme.Sub, Ux.L);
            Icons.Glyph(g, "", fX, new Rectangle(ClientSize.Width - S(24), S(4), S(20), S(18)), Theme.Dim);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (new Rectangle(ClientSize.Width - S(28), 0, S(28), S(24)).Contains(e.Location)) { FadeOut(); return; }
            if (!Armed) return;
            if (Item.OnClick != null) { try { Item.OnClick(); } catch (Exception ex) { Log.Crash(ex); } }
            else host.Opened();     // a click on the text opens Refill's window
            FadeOut();
        }

        public void ShowQuietly() => ShowClear(null);

        // shown at the corner, or where it covers no Quick Download window; false (not shown yet) when there's no room
        public bool ShowClear(IList<Rectangle> avoid)
        {
            var at = PopupHost.Place(Size, Screen.PrimaryScreen.WorkingArea, avoid, S(14), S(12));
            if (at == null) return false;
            Location = at.Value;
            ShowAt();
            return true;
        }

        // it covers a Quick Download window now: moves off it, or hides until there is room
        public void Dodge(IList<Rectangle> avoid)
        {
            if (avoid == null || !avoid.Any(a => a.IntersectsWith(Bounds))) return;
            var at = PopupHost.Place(Size, Screen.PrimaryScreen.WorkingArea, avoid, S(14), S(12));
            Arm();
            if (at != null) { Location = at.Value; return; }
            countdown.Stop();
            Hide();
        }

        void ShowAt()
        {
            Arm();
            // on the glass it is simply there: a window that fades is one the glass can't be laid on
            worn = GlassUi.On;
            Opacity = worn ? 1 : 0;
            Show();
            if (worn) GlassUi.Wear(this);
            shownAt = DateTime.UtcNow;
            hideAt = shownAt.AddSeconds(Life);
            if (Counting) countdown.Start();
            StopFades();
            var t = fadeIn = new Timer { Interval = 15 };
            t.Tick += (o, e) =>
            {
                if (IsDisposed || Disposing || t != fadeIn) { t.Stop(); return; }
                Opacity = Math.Min(1, Opacity + 0.12);
                if (Opacity >= 1) { t.Stop(); t.Dispose(); fadeIn = null; }
            };
            t.Start();
        }

        // 2.0.2: the fade timers belong to the popup and stop with it. Before, a popup closed or disposed mid-fade
        // left its timer running, and the next tick touched a disposed window (ObjectDisposedException: 'Popup').
        Timer fadeIn, fadeOut; bool worn;
        void StopFades()
        {
            var a = fadeIn; fadeIn = null; if (a != null) { a.Stop(); a.Dispose(); }
            var b = fadeOut; fadeOut = null; if (b != null) { b.Stop(); b.Dispose(); }
        }
        public bool FadingForTest => fadeIn != null || fadeOut != null;
        public void FadeOutForTest() => FadeOut();

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopFades();
            countdown.Stop();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { StopFades(); countdown.Stop(); countdown.Dispose(); }
            base.Dispose(disposing);
        }

        // called twice a second by the host
        public void Tick()
        {
            if (Leaving) return;
            if (Counting) return;   // its own clock runs it
            if (Bounds.Contains(Cursor.Position)) { hideAt = DateTime.UtcNow.AddSeconds(3); return; }   // reading it: stay
            if (DateTime.UtcNow > hideAt) FadeOut();
        }

        void FadeOut()
        {
            if (fading) return;
            fading = Leaving = true;
            countdown.Stop();
            if (IsDisposed || Disposing) return;
            StopFades();
            var t = fadeOut = new Timer { Interval = 15 };
            t.Tick += (o, e) =>
            {
                if (IsDisposed || Disposing || t != fadeOut) { t.Stop(); return; }
                if (worn) { StopFades(); Close(); Dispose(); return; }
                Opacity = Math.Max(0, Opacity - 0.1);
                if (Opacity <= 0) { StopFades(); Close(); Dispose(); }
            };
            t.Start();
        }
    }
}
