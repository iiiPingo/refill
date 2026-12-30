using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // The math behind every slide, fade and press. Plain functions, so the tests can check them.
    static class Ease
    {
        public static double Clamp01(double t) => t <= 0 ? 0 : t >= 1 ? 1 : t;
        // fast start, soft stop (the side menu, the nav pill, page changes)
        public static double OutCubic(double t) { t = Clamp01(t); double u = 1 - t; return 1 - u * u * u; }
        public static double InOutCubic(double t) { t = Clamp01(t); return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2; }
        // a small spring: goes a little past the end, then settles (a released button, a toggle's knob)
        public static double OutBack(double t) { t = Clamp01(t); const double c1 = 1.2, c3 = c1 + 1; double u = t - 1; return 1 + c3 * u * u * u + c1 * u * u; }
        public static double Lerp(double a, double b, double t) => a + (b - a) * t;
        public static double Progress(double elapsedMs, double durationMs) => durationMs <= 0 ? 1 : Clamp01(elapsedMs / durationMs);
        public static Color Mix(Color a, Color b, double t)
        {
            t = Clamp01(t);
            int M(int x, int y) => (int)Math.Round(x + (y - x) * t);
            return Color.FromArgb(M(a.A, b.A), M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
        }
        // a progress bar that catches up with the real value instead of jumping: half the gap is closed every halfLife ms.
        // It never moves backwards past the real value and snaps when it's close.
        public static double Follow(double shown, double target, double elapsedMs, double halfLifeMs = 90)
        {
            if (double.IsNaN(shown) || target < shown || halfLifeMs <= 0) return target;   // a restart or a reset: no slide backwards
            double v = target - (target - shown) * Math.Pow(0.5, Math.Max(0, elapsedMs) / halfLifeMs);
            return Math.Abs(target - v) < 0.002 ? target : v;
        }
        // momentum after a fling: the speed left after some time with friction (pixels per ms)
        public static double Coast(double velocity, double elapsedMs, double halfLifeMs = 110) => velocity * Math.Pow(0.5, Math.Max(0, elapsedMs) / halfLifeMs);
    }

    // One clock for every animation in the app. It runs only while something is moving and stops at once when the last one
    // ends, so an idle window uses no CPU. While it runs it asks Windows for 1 ms timer steps (and gives them back after),
    // which lets frames come every 10 ms or so: about 100 a second, the most a WinForms timer can do.
    static class Anim
    {
        // tests and offscreen renders: no animations, every value lands at once
        public static bool Off;
        public static bool Enabled => !Off && Ux.Smooth && SystemAllows;

        // Windows' own "Animation effects" switch (Settings > Accessibility > Visual effects)
        static bool? sys;
        static long sysAt;
        public static bool? SystemForTest;   // tests: pretend Windows' animation effects are on or off
        public static bool SystemAllows
        {
            get
            {
                if (SystemForTest != null) return SystemForTest.Value;
                long now = Environment.TickCount;
                if (sys == null || now - sysAt > 5000 || now < sysAt)
                {
                    sysAt = now;
                    try { bool on = true; sys = !SystemParametersInfo(0x1042, 0, ref on, 0) || on; }   // SPI_GETCLIENTAREAANIMATION
                    catch { sys = true; }
                }
                return sys.Value;
            }
        }
        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(int action, int param, ref bool value, int winIni);
        [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);

        static readonly List<IAnimated> live = new List<IAnimated>();
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static Timer timer;
        static bool fine, noWinmm;
        public static double? NowForTest;
        public static double Wall => clock.Elapsed.TotalMilliseconds;
        public static double Now => NowForTest ?? Wall;
        public static int Running => live.Count;
        public static bool TimerOn => timer != null && timer.Enabled;

        public static readonly bool OnScreenClock = Environment.OSVersion.Platform == PlatformID.Win32NT;   // the Linux test runner has a plain timer
        internal static void Start(IAnimated t)
        {
            if (!live.Contains(t)) live.Add(t);
            if (NowForTest != null) return;   // tests step the clock by hand
            if (OnScreenClock) { Pacer.Kick(); return; }   // everything moves once per screen refresh, on glass and in the flat look
            if (timer == null) { timer = new Timer { Interval = 8 }; timer.Tick += (o, e) => Tick(); }
            if (!timer.Enabled) { Fine(true); timer.Start(); }
        }

        internal static void Stop(IAnimated t)
        {
            live.Remove(t);
            if (live.Count == 0) Idle();
        }

        static void Idle()
        {
            if (timer != null && timer.Enabled) timer.Stop();
            Fine(false);
        }

        static void Fine(bool on)
        {
            if (on == fine || noWinmm) return;
            try { if (on) timeBeginPeriod(1); else timeEndPeriod(1); fine = on; }
            catch { noWinmm = true; fine = false; }   // Mono: no winmm, the plain timer still works
        }

        public static void Tick()
        {
            double now = Now;
            foreach (var t in live.ToArray())
            {
                bool over;
                // one that trips is dropped; it says nothing about the graphics card, and the others go on
                try { over = t.Step(now); } catch (Exception ex) { Log.Crash(ex); over = true; }
                if (over) live.Remove(t);
            }
            if (live.Count == 0) Idle();
        }

        // tests: move the clock on and run one frame
        public static void AdvanceForTest(double ms)
        {   // in 8 ms frames, like the real clock, so springs run their whole course
            double end = (NowForTest ?? 0) + ms;
            while ((NowForTest ?? 0) < end) { NowForTest = Math.Min(end, (NowForTest ?? 0) + 8); Tick(); }
        }
        public static void ResetForTest() { foreach (var t in live.ToArray()) t.Finish(); live.Clear(); Idle(); NowForTest = null; }
    }

    interface IAnimated
    {
        bool Step(double now);   // one frame; true = finished
        void Finish();           // jump to the end (tests)
    }

    // Something that runs on screen until told to stop (a countdown ring): one step per screen refresh, calm steps with
    // animations off, and nothing at all while it is stopped.
    sealed class Frames : IAnimated, IDisposable
    {
        readonly Func<bool> step;   // false: it is over
        Timer calm;
        public bool Running { get; private set; }
        public Frames(Func<bool> step) { this.step = step; }
        public void Start()
        {
            if (Running) return;
            Running = true;
            if (Anim.Enabled) { Anim.Start(this); return; }
            if (calm == null) { calm = new Timer { Interval = 250 }; calm.Tick += (o, e) => One(); }
            calm.Start();
        }
        public void Stop() { if (!Running) return; Running = false; calm?.Stop(); Anim.Stop(this); }
        void One()
        {
            if (!Running) return;
            bool more;
            try { more = step(); } catch (Exception ex) { Log.Crash(ex); more = false; }
            if (!more) Stop();
        }
        bool IAnimated.Step(double now) { One(); return !Running; }
        void IAnimated.Finish() => Stop();
        public void Dispose() { Stop(); calm?.Dispose(); calm = null; }
    }

    // A number that glides to a new value: a hover fade (0 to 1), a pill's place, a knob's spot.
    // Read Value while painting; redraw is called on each frame. Durations are DrinkUIKit's, run on its Snappy motion:
    // x .65 on the bezier (.2, 0, 0, 1). Hover fades use Hover(), the kit's 140 ms in and 240 ms out on Smooth.
    sealed class Tween : IAnimated
    {
        readonly Action redraw;
        double from, to, start, ms, seen;
        // the most one frame may move on by: a page that takes long to paint delays its own way in, it doesn't skip it
        const double LongFrame = 34;
        Func<double, double> ease = Kit.Snappy;
        public double Value { get; private set; }
        public double Target => to;
        public bool Running { get; private set; }
        public event Action Done;

        public Tween(double value, Action redraw) { Value = from = to = value; this.redraw = redraw; }

        // a tween that repaints a control (and quietly does nothing once the control is gone)
        public static Tween For(Control c, double value = 0) => new Tween(value, () => { if (!c.IsDisposed && c.IsHandleCreated) c.Invalidate(); });

        public void To(double target, double durationMs = 150, Func<double, double> easing = null)
        {
            if (target == to && (Running || Value == target)) return;
            if (!Anim.Enabled || durationMs <= 0) { Snap(target); return; }
            from = Value; to = target; start = Anim.Now; seen = start; ms = durationMs * Kit.Scale; ease = easing ?? Kit.Snappy;
            Running = true;
            Anim.Start(this);
        }

        // the kit's hover fade: 140 ms in, 240 ms out, never overshooting
        public void Hover(bool on) => To(on ? 1 : 0, on ? Kit.HoverIn : Kit.HoverOut, Kit.Smooth);

        void IAnimated.Finish() => Snap(to);

        public void Snap(double value)
        {
            bool changed = Value != value || Running;
            Value = from = to = value;
            if (Running) { Running = false; Anim.Stop(this); }
            if (changed) { try { redraw?.Invoke(); } catch (Exception ex) { Log.Crash(ex); } }
        }

        // one frame; true = finished
        public bool Step(double now)
        {
            if (now - seen > LongFrame) start += now - seen - LongFrame;
            seen = now;
            double t = Ease.Progress(now - start, ms);
            bool end = t >= 1;
            Value = end ? to : Ease.Lerp(from, to, ease(t));
            if (end) Running = false;
            try { redraw?.Invoke(); }
            catch (Exception ex) { Log.Crash(ex); Running = false; Value = to; return true; }
            if (end) { try { Done?.Invoke(); } catch (Exception ex) { Log.Crash(ex); } }
            return end;
        }
    }
}

namespace Refill
{
    // DrinkUIKit's spring (Animator.Spring): a value pulled toward its target with a stiffness and a damping, worked out in
    // 4 ms steps. Snappy motion makes it stiffer (x2.2) and better damped (x1.8). Used for presses and the toggle's knob.
    sealed class Spring : IAnimated
    {
        readonly Action redraw;
        double to, speed, last;
        double stiffness, damping;
        public double Value { get; private set; }
        public double Target => to;
        public bool Running { get; private set; }

        public Spring(double value, Action redraw) { Value = to = value; this.redraw = redraw; }
        public static Spring For(Control c, double value = 0) => new Spring(value, () => { if (!c.IsDisposed && c.IsHandleCreated) c.Invalidate(); });

        public void To(double target, double stiffness, double damping)
        {
            this.stiffness = stiffness * 2.2; this.damping = damping * 1.8;   // Snappy
            to = target;
            if (!Anim.Enabled) { Snap(target); return; }
            if (Running) return;
            if (Value == target && speed == 0) return;
            last = Anim.Now; Running = true;
            Anim.Start(this);
        }

        public void Snap(double value)
        {
            bool changed = Value != value || Running;
            Value = to = value; speed = 0;
            if (Running) { Running = false; Anim.Stop(this); }
            if (changed) { try { redraw?.Invoke(); } catch (Exception ex) { Log.Crash(ex); } }
        }

        void IAnimated.Finish() => Snap(to);

        public bool Step(double now)
        {
            double dt = Math.Min(48, Math.Max(0, now - last)) / 1000.0;
            last = now;
            for (double left = dt; left > 0; left -= .004)
            {
                double step = Math.Min(left, .004);
                speed += ((to - Value) * stiffness - speed * damping) * step;
                Value += speed * step;
            }
            bool end = Math.Abs(Value - to) < .003 && Math.Abs(speed) < .05;
            if (end) { Value = to; speed = 0; Running = false; }
            try { redraw?.Invoke(); }
            catch (Exception ex) { Log.Crash(ex); Running = false; Value = to; return true; }
            return end;
        }
    }
}

namespace Refill
{
    // A page change: the new page fades in and rises a few pixels (DrinkUIKit's page enter). WinForms can't fade real controls, so a
    // picture of the new page covers it for the time the fade takes, then goes away and leaves the live page.
    // The flat look's hover fade for controls that draw many things and keep only which one the mouse is on: asked for while
    // painting, it starts and stops its own fade. On glass the light under the mouse does the moving.
    static class HoverFade
    {
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, Dictionary<object, Tween>> all = new System.Runtime.CompilerServices.ConditionalWeakTable<Control, Dictionary<object, Tween>>();

        public static double At(Control c, object key, bool on)
        {
            if (GlassUi.On || !Anim.Enabled) return on ? 1 : 0;
            var mine = all.GetValue(c, _ => new Dictionary<object, Tween>());
            if (!mine.TryGetValue(key, out var t))
            {
                if (!on) return 0;
                mine[key] = t = Tween.For(c);
            }
            if (t.Target > .5 != on) t.Hover(on);
            else if (!on && !t.Running) mine.Remove(key);
            return Ease.Clamp01(t.Value);
        }

        public static Color Mix(Control c, object key, bool on, Color rest, Color hot)
        {
            double a = At(c, key, on);
            rest = Theme.Glass(rest); hot = Theme.Glass(hot);   // as they are really filled: see-through on the page's light
            return a <= 0 ? rest : a >= 1 ? hot : Color.FromArgb((int)Math.Round(rest.A + (hot.A - rest.A) * a), Ease.Mix(rest, hot, a));
        }
    }

    sealed class PageFade : Control
    {
        readonly Bitmap shot;
        readonly Tween t;
        Control under;   // the live page it covers, painted again in full when the fade goes
        readonly int slide;
        static PageFade current;
        public static bool Showing => current != null && !current.IsDisposed;

        PageFade(Bitmap shot, int slide)
        {
            this.shot = shot; this.slide = slide;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Theme.Bg;
            t = Tween.For(this);
            t.Done += Finish;
        }

        public static void Over(Control host, Control page, float scale)
        {
            current?.Finish();
            var glass = GlassUi.Of(host);
            if (glass != null) { glass.Rise(page); return; }
            if (!Anim.Enabled || page.Width <= 0 || page.Height <= 0) return;
            Bitmap bmp = null;
            try
            {
                bmp = new Bitmap(page.Width, page.Height);
                page.DrawToBitmap(bmp, new Rectangle(0, 0, page.Width, page.Height));
                var f = new PageFade(bmp, (int)Math.Round(10 * scale)) { Bounds = page.Bounds, under = page };
                host.Controls.Add(f);
                f.BringToFront();
                current = f;
                f.t.To(1, Kit.PageRise);   // the kit's page enter: rises 10 px over 260 ms
            }
            catch (Exception ex) { bmp?.Dispose(); Log.Crash(ex); }
        }

        void Finish()
        {
            if (current == this) current = null;
            if (IsDisposed) return;
            var host = Parent;
            try { host?.Controls.Remove(this); } catch (Exception hid) { Log.Hidden(hid); }
            Dispose();
            // the page under it paints now, rows and all (not only the strip Windows thinks it uncovered)
            try { if (under != null && !under.IsDisposed) under.Invalidate(true); host?.Invalidate(true); } catch (Exception hid) { Log.Hidden(hid); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            // a fade never outstays its welcome: if its clock was stopped (a theme change, a rebuild), it goes now
            if (!t.Running && t.Value >= 1) { BeginInvokeFinish(); return; }
            var g = e.Graphics;
            Theme.Back(g, this);
            double a = Ease.Clamp01(t.Value);
            int y = (int)Math.Round((1 - a) * slide);
            if (Environment.OSVersion.Platform == PlatformID.Win32NT && Blend(g, y, (byte)Math.Round(255 * a))) return;
            using (var ia = new System.Drawing.Imaging.ImageAttributes())
            {
                var m = new System.Drawing.Imaging.ColorMatrix { Matrix33 = (float)a };
                ia.SetColorMatrix(m);
                g.DrawImage(shot, new Rectangle(0, y, shot.Width, shot.Height), 0, 0, shot.Width, shot.Height, GraphicsUnit.Pixel, ia);
            }
        }

        // Windows' own blend: a whole page many times quicker than GDI+ with a colour matrix, so a big window gets its frames
        IntPtr picture;
        bool Blend(Graphics g, int y, byte alpha)
        {
            if (picture == IntPtr.Zero) picture = shot.GetHbitmap();
            IntPtr to = g.GetHdc(), from = CreateCompatibleDC(to);
            try
            {
                IntPtr had = SelectObject(from, picture);
                bool ok = AlphaBlend(to, 0, y, shot.Width, shot.Height, from, 0, 0, shot.Width, shot.Height, alpha << 16);
                SelectObject(from, had);
                return ok;
            }
            finally { DeleteDC(from); g.ReleaseHdc(to); }
        }
        [DllImport("msimg32.dll")] static extern bool AlphaBlend(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int fw, int fh, int how);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr what);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr what);

        void BeginInvokeFinish() { try { if (IsHandleCreated) BeginInvoke((Action)Finish); else Finish(); } catch (Exception hid) { Log.Hidden(hid); } }

        // clicks go to the page underneath as soon as the fade is done; one that lands during it ends the fade early
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Finish(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { t.Snap(1); shot.Dispose(); }
            if (picture != IntPtr.Zero) { DeleteObject(picture); picture = IntPtr.Zero; }
            base.Dispose(disposing);
        }
    }
}
