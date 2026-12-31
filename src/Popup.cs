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
        public int Seconds;                 // how long it stays; 0 = what Settings > Popups says for its kind, or 4
        public string Kind;                  // move | done | failed | link | window: its place and time in Settings > Popups (null: the place of "move")
        public List<DlItem> Downloads;       // the downloads it is about: one that stays until closed takes later ones in
        public bool Under;                   // its buttons stand in a row under the words, from the left
        public int Plain = -1;               // that button is words alone
        public Func<bool> StillTrue;         // false: what it says is over (tried again from the window), so one that stays goes
    }

    // where a popup opens and for how long
    sealed class PopStay
    {
        public static readonly string[] Kinds = { "move", "done", "failed", "link", "window" };
        public const int Most = 15;
        public string Spot = "bottom-right";
        public int Seconds;                  // 0 = until closed
        public static int Clamp(int n) => Math.Max(0, Math.Min(Most, n));
        public static Dictionary<string, PopStay> Fresh() => new Dictionary<string, PopStay>
        { ["move"] = new PopStay { Seconds = 4 }, ["done"] = new PopStay { Seconds = 4 }, ["failed"] = new PopStay(), ["link"] = new PopStay { Seconds = 4 }, ["window"] = new PopStay() };
        // before 3.3 these were 5, 8 and 8, and every settings file has them written down: one still on the old number moves
        // to 4, any other number was picked by someone
        public static void ToFour(Dictionary<string, PopStay> all)
        {
            foreach (var (kind, old) in new[] { ("move", 5), ("done", 8), ("link", 8) }) if (all[kind].Seconds == old) all[kind].Seconds = 4;
        }
        // a broken line leaves what was there
        public static void Read(Dictionary<string, PopStay> all, string line)
        {
            var p = line.Split('|');
            if (p.Length != 3 || !all.TryGetValue(p[0], out var it) || !QuickDl.Corners.Contains(p[1]) || !int.TryParse(p[2], out int n)) return;
            it.Spot = p[1]; it.Seconds = Clamp(n);
        }
    }

    // The small dark box in a corner of the screen. Never takes focus (WS_EX_NOACTIVATE + ShowWithoutActivation),
    // waits while a game or presentation is fullscreen, hides by itself after a few seconds unless the mouse is on it.
    class PopupHost : IDisposable
    {
        readonly Queue<PopupItem> queue = new Queue<PopupItem>();
        readonly Timer timer = new Timer { Interval = 500 };
        readonly List<Popup> open = new List<Popup>();
        // the one that comes and goes; those that stay until closed are beside it and hold nothing up
        Popup current => open.LastOrDefault(p => !p.IsDisposed && !p.Stays);
        public Func<string, PopStay> StayOf;                       // Settings > Popups
        public Func<string> ScreenOf;                              // Settings > Popups > Screen ("" or null: Auto)
        public Func<List<DlItem>, PopupItem> RemakeDownloads;       // one popup for several downloads
        public bool Always;                                        // "Try it" in Settings: also over a full screen
        public IReadOnlyList<Popup> OpenForTest => open;
        public Func<IEnumerable<MoveRecord>, PopupItem> Remake;   // rebuilds a merged moves popup
        public Action OpenWindow;
        // windows a popup must never sit on (the Quick Download window). Popups are topmost and show at the same corner, so a
        // popup over that window put its Show button right where its Download button is, and the next click opened Explorer.
        public Func<IEnumerable<Rectangle>> Avoid;

        // the timer runs only while there is a popup up or waiting
        public PopupHost() { timer.Tick += (o, e) => { try { Tick(); } catch (Exception ex) { Log.Crash(ex); } }; }
        public bool TickingForTest => timer.Enabled;

        public void Add(PopupItem item)
        {
            var on = open.Where(p => !p.IsDisposed && !p.Leaving).ToList();
            if (item.Moves != null && Remake != null && on.FirstOrDefault(p => p.Item.Moves != null) is Popup moves) { moves.SetItem(Remake(moves.Item.Moves.Concat(item.Moves))); return; }
            // a popup that stays takes in what comes after it, instead of a pile of them
            var stays = item.Kind == null ? null : on.FirstOrDefault(p => p.Stays && p.Item.Kind == item.Kind);
            if (stays != null && item.Moves == null)
            {
                if (item.Downloads != null && stays.Item.Downloads != null && RemakeDownloads != null)
                    item = RemakeDownloads(stays.Item.Downloads.Where(a => item.Downloads.All(b => b.Id != a.Id)).Concat(item.Downloads).ToList());
                stays.SetItem(item); Dodge(); return;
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
                if (on.FirstOrDefault(p => p.Item.Key == item.Key) is Popup had) { had.SetItem(item); return; }
                var same = queue.FirstOrDefault(q => q.Key == item.Key);
                if (same != null) { same.Title = item.Title; same.Sub = item.Sub; same.Buttons = item.Buttons; return; }
            }
            queue.Enqueue(item);
            timer.Start();
        }

        int beat;
        void Tick()
        {
            open.RemoveAll(p => p.IsDisposed);
            if (open.Count == 0 && queue.Count == 0) { timer.Stop(); return; }
            bool full = !Always && Fullscreen(); beat++;
            foreach (var p in open.ToList())
            {
                if (p.Leaving) continue;
                if (p.Stays && beat % 4 == 0 && p.Item.StillTrue != null && !p.Item.StillTrue()) { if (p.Visible) p.FadeOut(); else p.Dispose(); continue; }
                if (!p.Visible) { if (!full) p.ShowClear(AvoidNow(p)); continue; }   // waiting for room (a Quick Download window took its place), or for a game to end
                if (full) { p.Hide(); continue; }   // no popup lies over a game that started meanwhile; back when it ends
                p.Dodge(AvoidNow(p));
                if (!p.IsDisposed) p.Tick();
            }
            if (queue.Count == 0 || full || current != null) return;
            Up(queue.Dequeue());
        }

        void Up(PopupItem item)
        {
            var p = new Popup(item, this);
            open.Add(p);
            p.ShowClear(AvoidNow(p));
        }

        // Settings: this one now, in place of the last one tried
        public void Try(PopupItem item)
        {
            queue.Clear();
            foreach (var p in open.ToList()) if (!p.IsDisposed) { p.Hide(); p.Dispose(); }
            open.Clear();
            Up(item);
            timer.Start();   // it clears the popup away once it is gone
        }
        // the place or time was changed while it is up: it goes there, and its clock starts again
        public void Restay()
        {
            foreach (var p in open.ToList()) if (!p.IsDisposed && !p.Leaving && p.Visible) p.SetItem(p.Item);
        }

        // a Quick Download window just showed or moved: the popups showing get out of its way at once, before a click lands
        public void Dodge()
        {
            foreach (var p in open.ToList()) if (!p.IsDisposed && p.Visible && !p.Leaving) p.Dodge(AvoidNow(p));
        }

        // it has another size now, or another spot
        public void Settle(Popup p) => p.Settle(AvoidNow(p));

        // the windows it must keep clear of, and the popups that were there before it
        List<Rectangle> AvoidNow(Popup me) => AvoidNow().Concat(open.TakeWhile(p => p != me).Where(p => !p.IsDisposed && p.Visible).Select(p => p.Bounds)).ToList();

        List<Rectangle> AvoidNow()
        {
            try { return (Avoid?.Invoke() ?? Enumerable.Empty<Rectangle>()).Where(r => r.Width > 0 && r.Height > 0).ToList(); }
            catch (Exception ex) { Log.Crash(ex); return new List<Rectangle>(); }
        }

        // where a popup goes: its spot on the screen (the bottom right corner at first), or the nearest spot that covers none of the windows it must
        // keep clear of (just above one, or just left of one). Null when there is no such spot on the screen.
        public static Point? Place(Size size, Rectangle work, IList<Rectangle> avoid, int margin, int gap, string spot = "bottom-right")
        {
            var corner = QuickDl.CornerSpot(work, size, spot, margin, 0);
            bool top = spot.StartsWith("top");
            var tries = new List<Point> { corner };
            foreach (var a in avoid ?? new List<Rectangle>())
            {
                int beyond = top ? a.Bottom + gap : a.Top - gap - size.Height;
                tries.Add(new Point(corner.X, beyond));
                tries.Add(new Point(a.Left - gap - size.Width, corner.Y));
                tries.Add(new Point(a.Right + gap, corner.Y));
                tries.Add(new Point(a.Right - size.Width, beyond));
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

        public void Dispose() { timer.Dispose(); foreach (var p in open.ToList()) p.Dispose(); open.Clear(); }
    }

    class Popup : Form
    {
        public PopupItem Item { get; private set; }
        public bool Leaving { get; private set; }
        readonly PopupHost host;
        float s;
        float zoom = 1;                 // fonts are drawn at the system's scale: what this screen's differs from it by
        Screens.Info screen;            // the one it opened on; it stays there
        public Screens.Info ScreenForTest => screen;
        Font fTitle, fSub, fX;
        readonly List<FlatBtn> buttons = new List<FlatBtn>();
        bool fading;
        // the clock: endsAt while it runs; while he is on it, what was left is held. fracFrom/secsFrom: what the ring is drawn from
        DateTime endsAt;
        double secsFrom = 4, fracFrom = 1, heldSecs = -1, heldFrac;
        public const double LeastAfterHover = 2;
        readonly Frames countdown;                 // the ring, once per screen refresh; runs only while it moves
        readonly Timer watch = new Timer { Interval = 100 };   // only while the clock is held: has he left it?
        double life = 4;            // seconds; PositiveInfinity = until closed
        bool counting;
        public bool Stays => double.IsInfinity(life);
        PopStay Stay => host?.StayOf?.Invoke(Item.Kind ?? "move");
        void SetLife()
        {
            var stay = Item.Kind == null || Item.Seconds > 0 ? null : Stay;
            life = Item.Seconds > 0 ? Item.Seconds : stay == null ? 4 : stay.Seconds == 0 ? double.PositiveInfinity : stay.Seconds;
            counting = !Stays && (stay != null || Item.Moves != null && Item.Seconds > 0 && Item.Buttons.Count > 0);
        }
        double Life => life;
        bool Counting => counting;
        // the whole time again, the ring full
        void Full() => Run(Stays ? 0 : life, 1);
        void Run(double secs, double frac) { heldSecs = -1; watch.Stop(); secsFrom = Math.Max(.001, secs); fracFrom = frac; if (!Stays) endsAt = DateTime.UtcNow.AddSeconds(secs); }
        double SecondsLeft => heldSecs >= 0 ? heldSecs : Math.Max(0, (endsAt - DateTime.UtcNow).TotalSeconds);
        bool Over => !Stays && heldSecs < 0 && DateTime.UtcNow >= endsAt;
        // 1 = all the time is left, 0 = it closes now
        public double LeftForTest => Remaining();
        double Remaining() { if (Stays) return 1; if (heldSecs >= 0) return heldFrac; double l = fracFrom * SecondsLeft / secsFrom; return l < 0 ? 0 : l > 1 ? 1 : l; }
        // the mouse is on it, the keys are in it, or a menu is open over it: the clock stands still
        bool Held => Visible && (Bounds.Contains(Pointer) || ContainsFocus && Native.Foreground() == Handle || KitMenu.Current is KitMenu m && !m.IsDisposed && m.Visible && m.Bounds.IntersectsWith(Bounds));
        internal static Point? PointerForTest;
        static Point Pointer => PointerForTest ?? Screens.Mouse;
        void Pause()
        {
            if (Stays || heldSecs >= 0) return;
            heldFrac = Remaining(); heldSecs = SecondsLeft;
            countdown.Stop(); if (Counting) watch.Start();
            Invalidate(RingBox);
        }
        // on from where it stood, with at least two seconds still to go
        void Resume()
        {
            if (heldSecs < 0) return;
            Run(Math.Max(LeastAfterHover, heldSecs), heldFrac);
            if (Counting && Visible && !Leaving) countdown.Start();
        }
        public bool HeldForTest => heldSecs >= 0;
        public double SecondsLeftForTest => SecondsLeft;
        public bool CountingForTest => countdown.Running;
        bool Step()
        {
            if (Leaving || IsDisposed || !Visible) return false;
            if (Held) { Pause(); return false; }
            if (Over) { FadeOut(); return false; }
            Invalidate(RingBox);
            return true;
        }
        int S(float v) => (int)Math.Round(v * s);
        // a click right after the popup appeared (or moved) was aimed at what was there before: it does nothing
        public const int ArmMs = 700;
        DateTime armedAt;
        public bool Armed => DateTime.UtcNow >= armedAt;
        void Arm() => armedAt = DateTime.UtcNow.AddMilliseconds(ArmMs);
        public void ArmNowForTest() => armedAt = DateTime.MinValue;
        public void PressForTest(int i) { if (i >= 0 && i < buttons.Count && Armed) Press(Item.Buttons[i].act); }

        // a popup has one size whoever shows it: the window's text size (Theme.Zoom) would only grow its words, not the room for them
        void Plain(Action make) { float z = Theme.Zoom; Theme.Zoom = zoom; try { using (Screens.Real()) make(); } finally { Theme.Zoom = z; } }
        public Popup(PopupItem item, PopupHost host)
        {
            this.host = host;
            screen = Screens.Pick(host?.ScreenOf?.Invoke());
            zoom = screen.Dpi / (float)Screens.SystemDpi;
            countdown = new Frames(Step);
            watch.Tick += (o, e) => { try { if (!Held) Resume(); } catch (Exception ex) { Log.Crash(ex); } };
            Plain(() => Make(item));
        }
        void Make(PopupItem item)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            // on top through CreateParams (WS_EX_TOPMOST): setting TopMost here activated it and took the keyboard
            BackColor = Theme.Card;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            s = screen.Dpi / 96f;
            var made = Handle;   // made here, so it is a window of that screen's scale
            fTitle = Theme.UiSemi(10f); fSub = Theme.Body(8.75f); fX = new Font(Theme.IconFont, 8f);
            ClientSize = new Size(S(480), S(82));
            Cursor = Cursors.Hand;
            Arm();
            SetItem(item);
        }
        public bool StackedForTest => stacked;
        public bool CutForTest => TextRenderer.MeasureText(Item.Sub, fSub, new Size(TextRight - S(60), 0), Wrap).Height > subH + 1 || Ux.Wide(Item.Title ?? "", fTitle) > TextRight - S(60) + 1;
        bool stacked;   // a long title would be cut by the buttons: the buttons drop to a row of their own under the text
        int topH, subH;
        const TextFormatFlags Wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
        int TopH => stacked ? topH : ClientSize.Height;
        Rectangle RingBox => new Rectangle(S(10), (TopH - S(42)) / 2, S(42), S(42));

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

        public void SetItem(PopupItem item) => Plain(() => Fill(item));
        void Fill(PopupItem item)
        {
            Item = item; SetLife();
            foreach (var b in buttons) { Controls.Remove(b); b.Dispose(); }
            buttons.Clear();
            // does the title fit beside the buttons? If not, they go on a row under the text
            int need = 0;
            using (var fb = Theme.UiSemi(9f))
                foreach (var bt in item.Buttons) need += Math.Max(S(64), Ux.Wide(bt.label, fb) + S(24)) + S(8);
            int titleW = Math.Max(Ux.Wide(item.Title ?? "", fTitle), 0);
            stacked = item.Buttons.Count > 0 && (item.Under || titleW > ClientSize.Width - S(14) - need - S(10) - S(60) - S(8));
            // the line under the title is never cut: it takes as many lines as it needs (4 at most)
            int subW = ClientSize.Width - S(60) - (stacked || need == 0 ? S(30) : S(14) + need + S(10)) - S(4);
            int one = TextRenderer.MeasureText("Ag", fSub).Height;
            subH = string.IsNullOrEmpty(item.Sub) ? S(20) : Math.Max(S(20), Math.Min(4 * one, TextRenderer.MeasureText(item.Sub, fSub, new Size(Math.Max(S(80), subW), 0), Wrap).Height + S(2)));
            topH = S(62) + subH;
            ClientSize = new Size(ClientSize.Width, stacked ? topH + S(42) : topH);
            int x = ClientSize.Width - S(14);
            for (int i = item.Buttons.Count - 1; i >= 0; i--)
            {
                var (label, primary, act) = item.Buttons[i];
                var b = new FlatBtn(label, s, primary) { Height = S(30), BackColor = Theme.Card, TakesFocus = false };   // a TopMost form focuses its first control when shown: none here
                b.Width = Math.Max(S(64), Ux.Wide(label, b.Font) + S(24));
                x -= b.Width;
                b.Location = new Point(x, stacked ? topH - S(6) : (ClientSize.Height - b.Height) / 2 + S(4));
                x -= S(8);
                b.Click += (o, e) => { if (Armed) Press(act); };
                b.Cursor = Cursors.Hand;
                b.Bare = i == item.Plain;
                Controls.Add(b);
                buttons.Add(b);
            }
            if (item.Under) { int left = S(18); foreach (var b in Enumerable.Reverse(buttons)) { b.Left = left; left += b.Width + S(8); } }
            Full();   // new words: the whole time again
            countdown.Stop();
            if (Counting && IsHandleCreated && Visible) countdown.Start();   // hidden (waiting for room): its clock starts when it shows
            if (Visible) host?.Settle(this);   // taller or somewhere else: it stays whole on the screen
            Invalidate();
        }

        void Press(Func<string> act)
        {
            string done = null;
            try { done = act?.Invoke(); } catch (Exception ex) { Log.Crash(ex); done = "Something went wrong"; }
            if (done == null) { FadeOut(); return; }
            Item = new PopupItem { Title = done, Sub = Item.Sub }; life = 2.5; counting = false;
            foreach (var b in buttons) { Controls.Remove(b); b.Dispose(); }
            buttons.Clear();
            countdown.Stop();
            Run(2.5, 1);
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
                // the time left, as a ring round the logo: it stands still while the mouse is on it
                var ring = RingBox; ring.Inflate(-S(2), -S(2));
                Kit.Ring(g, ring, Math.Max(2f, 2.5f * s), Remaining(), Theme.Border);
            }
            int tx = S(60);
            Ux.Text(g, Item.Title, fTitle, new Rectangle(tx, S(18), TextRight - tx, S(24)), Theme.Text, Ux.L);
            Ux.Text(g, Item.Sub, fSub, new Rectangle(tx, S(42), TextRight - tx, subH), Theme.Sub, subH <= S(20) ? Ux.L : Wrap);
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
            var at = PlaceOn(avoid);
            if (at == null) return false;
            using (Screens.Real()) { Location = at.Value; ShowAt(); }
            return true;
        }
        Point? PlaceOn(IList<Rectangle> avoid)
        {
            screen = Screens.Now(screen, host?.ScreenOf?.Invoke());
            return PopupHost.Place(Size, Screens.Usable(screen.Work), avoid, S(14), S(12), Stay?.Spot ?? "bottom-right");
        }

        // it covers a Quick Download window now: moves off it, or hides until there is room
        public void Dodge(IList<Rectangle> avoid)
        {
            if (avoid == null || !avoid.Any(a => a.IntersectsWith(Bounds))) return;
            var at = PlaceOn(avoid);
            Arm();
            if (at != null) { using (Screens.Real()) Location = at.Value; return; }
            countdown.Stop();
            Hide();
        }

        public void Settle(IList<Rectangle> avoid)
        {
            var at = PlaceOn(avoid);
            if (at == null || at.Value == Location) return;
            Arm(); using (Screens.Real()) Location = at.Value;
        }

        void ShowAt()
        {
            Arm();
            // on the glass it is simply there: a window that fades is one the glass can't be laid on
            worn = GlassUi.On;
            Opacity = worn ? 1 : 0;
            IntPtr had = Native.Foreground();
            Show();
            if (worn) GlassUi.Wear(this);
            // dressing it can hand it the keyboard when this program had it (Try it); it goes straight back
            if (had != IntPtr.Zero && had != Handle && Native.Foreground() == Handle) Native.SetForegroundWindow(had);
            Full();
            if (Counting) { countdown.Stop(); countdown.Start(); }
            StopFades();
            if (worn) return;   // already there in full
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

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (!Leaving) Pause(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) { countdown?.Stop(); watch.Stop(); } }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopFades();
            countdown.Stop(); watch.Stop();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { StopFades(); countdown?.Dispose(); watch.Dispose(); }
            base.Dispose(disposing);
            if (disposing) { fTitle?.Dispose(); fSub?.Dispose(); fX?.Dispose(); }
        }

        // called twice a second by the host
        public void Tick()
        {
            if (Leaving) return;
            if (Counting || Stays) return;   // its own clock runs it, or there is none
            if (Held) Pause();               // reading it: the clock waits
            else if (heldSecs >= 0) Resume();
            else if (Over) FadeOut();
        }

        public void FadeOut()
        {
            if (fading) return;
            fading = Leaving = true;
            countdown.Stop(); watch.Stop();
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
