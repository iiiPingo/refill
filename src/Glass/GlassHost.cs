using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // Liquid glass, app wide: the settings, the one graphics device and the windows that wear it.
    static class GlassUi
    {
        public static bool Allow;                 // set by Program: tests and tools keep the plain painting
        public static bool Want = true;           // Settings > Appearance > Liquid glass
        public static float Clarity = .62f;       // 0 milky .. 1 clear
        public static bool Reduce, KeepAccent, ClearLens, AccentLight, Calm;
        static bool failed;
        public static bool ForTest;               // draw even on the software device
        public static bool On => Allow && Want && !failed;
        public static bool Wanted => Allow && Want && !failed;   // picks the palette, before the theme is known
        public static bool Failed => failed;
        public static string Why = "";           // what went wrong
        public static int Losses => losses.Count;
        public static void ResetForTest() { foreach (var h in Hosts.ToArray()) h.Close(); Drop(); failed = false; losses.Clear(); Why = ""; }
        public static bool Still => !Anim.Enabled;   // Windows' or Refill's own animations are off: everything lands at once
        public static bool Mono => On && !KeepAccent;
        public static float Clear => Reduce ? Math.Min(.12f, Clarity) : Clarity;
        // the wash on buttons, pickers and boxes follows the clarity too: as designed at 62, nearly gone at 100, milkier below
        public static float Haze => Clear >= .62f ? 1 - .88f * (Clear - .62f) / .38f : 1 + .7f * (.62f - Clear) / .62f;
        public static float Pill(float a) => a * Haze;
        // and as the wash goes, a thin bright edge keeps the shape
        public static double PillEdge => Math.Max(0, .17 * (1 - Haze));

        // the soft light's colour (each part 0..1) and how strong it is: white, or the picked accent at its brightest, so even a
        // very dark one shows; a bright colour gets a little less
        internal static (float X, float Y, float Z) LightColor(out float strength)
        {
            strength = 1;
            if (!AccentLight) return (1, 1, 1);
            var c = Theme.Picked; float top = Math.Max(c.R, Math.Max(c.G, c.B));
            if (top < 1) return (1, 1, 1);
            float x = c.R / top, y = c.G / top, z = c.B / top;
            strength = 2.1f - 1.25f * (x * .299f + y * .587f + z * .114f);
            return (x, y, z);
        }

        public static GlassGpu Gpu { get; private set; }
        public static GlassAtlas Atlas { get; private set; }
        public static readonly List<GlassHost> Hosts = new List<GlassHost>();
        static readonly List<DateTime> losses = new List<DateTime>();

        // The device and its shaders take from a tenth of a second to nearly two, so they are made off the window's thread.
        // Until they are there every window shows its plain look.
        static Task<GlassGpu> making;
        public static void Begin()
        {
            if (Gpu != null || making != null || failed) return;
            var t = making = Task.Run(() => new GlassGpu());
            t.ContinueWith(_ => { if (making == t) Take(); }, UiTasks.Here);
        }
        // is it there? Never waits: a no sets it going, and every window is woken once it is
        public static bool Ready()
        {
            if (Gpu != null) return true;
            if (!On) return false;
            Begin();
            return making != null && making.IsCompleted && Take();
        }
        // waits for it (at most ms; -1 = until it is there)
        public static bool Start(int ms = -1)
        {
            if (Gpu != null) return true;
            Begin();
            if (making == null) return false;
            try { if (!making.Wait(ms)) return false; } catch (AggregateException) { }   // Take says what went wrong
            return Take();
        }
        static bool Take()
        {
            var t = making; making = null;
            if (t == null) return Gpu != null;
            try
            {
                var g = t.GetAwaiter().GetResult();
                // no real graphics card (a remote desktop, a virtual machine): the plain look is lighter there
                if (g.Software && !ForTest) { g.Dispose(); throw new InvalidOperationException("no graphics card for the glass"); }
                Gpu = g; Atlas = new GlassAtlas(g);
            }
            catch (Exception ex) { Fail(ex); return false; }
            WakeAll();
            Rest();
            return true;
        }

        public static void Fail(Exception ex)
        {
            Log.Crash(ex);
            failed = true; Why = ex.ToString();
            foreach (var h in Hosts.ToArray()) h.Close();
            Drop();
            try { Fell?.Invoke(); } catch (Exception e) { Log.Crash(e); }
        }
        public static Action Fell;   // the glass is off for good this run: the watcher puts the flat colours back
        // the last window with glass closed (the watcher's download window): the graphics memory goes back, but only after a
        // while, so the next window has its glass at once
        const int KeepMs = 2 * 60 * 1000;
        static System.Windows.Forms.Timer keep;
        public static void Rest()
        {
            if (Hosts.Count > 0 || Gpu == null) return;
            if (!On) { Drop(); return; }
            if (keep == null) { keep = new System.Windows.Forms.Timer { Interval = KeepMs }; keep.Tick += (o, e) => { keep.Stop(); if (Hosts.Count == 0) Drop(); }; }
            keep.Stop(); keep.Start();
        }
        static void Drop() { try { Atlas?.Dispose(); Gpu?.Dispose(); } catch (Exception ex) { Log.Crash(ex); } Atlas = null; Gpu = null; }

        // more than two in ten minutes: something is really wrong. One now and then (sleep, a new driver, another card) isn't
        internal static bool TooMany(List<DateTime> times, DateTime now)
        {
            times.RemoveAll(t => now - t > TimeSpan.FromMinutes(10));
            times.Add(now);
            return times.Count > 2;
        }

        // the graphics driver restarted or the card changed: start again
        public static void Lost(Exception ex)
        {
            Why = ex.ToString();
            if (TooMany(losses, DateTime.UtcNow)) { Fail(ex); return; }
            Log.Crash(ex);
            // a menu or a sheet is nothing but its glass: it goes on in its plain look. The rest are plain until the new device is there
            foreach (var h in Hosts.ToArray()) if (h.Floats) h.Close(); else h.Release();
            Drop();
            foreach (var h in Hosts.ToArray()) { if (!h.Form.IsDisposed) h.Form.Invalidate(true); h.Wake(); }
        }

        // gives a window its glass (nothing when glass is off). over: the window it floats on, whose picture it bends
        public static GlassHost Wear(Form f, Form over = null)
        {
            if (!On || f == null) return null;
            foreach (var h in Hosts) if (h.Form == f) return h;
            keep?.Stop();
            Begin();
            var n = new GlassHost(f, over);
            Hosts.Add(n);
            return n;
        }
        public static GlassHost Of(Control c)
        {
            if (Hosts.Count == 0 || c == null) return null;
            var f = c as Form ?? c.FindForm();
            foreach (var h in Hosts) if (h.Form == f && h.Alive) return h;
            return null;
        }
        public static void WakeAll() { foreach (var h in Hosts.ToArray()) h.Wake(); }
        public static void Afresh() { foreach (var h in Hosts.ToArray()) h.Afresh(); }
    }

    // The first window of a process takes 100 to 300 ms longer than the next ones: everything that paints is run for the first
    // time. So one is shown past the edge of every screen, never active and on no taskbar, and goes again.
    sealed class Rehearsal : Form, IScaled
    {
        readonly System.Windows.Forms.Timer end = new System.Windows.Forms.Timer { Interval = 600 };
        readonly float s;
        public float GlassScale => s;
        public Rehearsal(float scale)
        {
            s = scale;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            var all = SystemInformation.VirtualScreen;
            int S(float v) => (int)Math.Round(v * s);
            Bounds = new Rectangle(all.Right + S(400), all.Bottom + S(400), S(420), S(220));
            var box = new DarkBox(s) { Bounds = new Rectangle(S(14), S(14), S(380), S(40)) };
            box.Box.Text = "abc";
            var list = new FindList(s) { Bounds = new Rectangle(S(10), S(62), S(400), S(90)), Footer = "abc" };
            list.Set(new System.Collections.Generic.List<FindRow> { new FindRow { Header = "New" }, new FindRow { Title = "abc.txt", Sub = "abc" } });
            Controls.Add(box); Controls.Add(list);
            Controls.Add(new FlatBtn("Go", s, true) { Location = new Point(S(14), S(170)), Width = S(90) });
            Controls.Add(new FlatBtn("No", s) { Location = new Point(S(114), S(170)), Width = S(90) });
            end.Tick += (o, e) => Close();
            Shown += (o, e) => end.Start();
        }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000080; return p; } }   // never active, not in Alt+Tab
        protected override void OnLoad(EventArgs e) { base.OnLoad(e); GlassUi.Wear(this); }
        protected override void Dispose(bool disposing) { if (disposing) end.Dispose(); base.Dispose(disposing); }
    }

    // One step per screen refresh, and only while something moves: a thread waits for Windows to put up a frame, then asks
    // the window's own thread for the next one. At rest it sleeps on an event and nothing runs.
    static class Pacer
    {
        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        const int Step = 0x8000 + 77;
        static readonly AutoResetEvent go = new AutoResetEvent(false);
        static Door door;
        static Thread thread;
        static bool running;
        static volatile bool slow;
        static double last;
        public static bool Running => running;
        // measuring: how long each step took to work out and how far apart they came (ms)
        public static List<double> Work, Gap;

        sealed class Door : NativeWindow
        {
            public Door() { CreateHandle(new CreateParams { Parent = (IntPtr)(-3) }); }
            protected override void WndProc(ref Message m) { if (m.Msg == Step) Go(); else base.WndProc(ref m); }
        }

        // until the screen's next refresh. DwmFlush also waits for the picture just sent to be shown, which skips every second
        // refresh on a fast screen, so Windows 11's own clock comes first.
        [DllImport("dcomp.dll")] static extern int DCompositionWaitForCompositorClock(uint count, IntPtr handles, uint ms);
        static bool noClock;
        public static void WaitFrame(Stopwatch w)
        {
            if (!noClock)
            {
                try { if (DCompositionWaitForCompositorClock(0, IntPtr.Zero, 100) != 0) Thread.Sleep(6); return; }   // the screen is off: a plain pace
                catch (EntryPointNotFoundException) { noClock = true; }   // Windows 10
            }
            w.Restart();
            int hr = DwmFlush();
            if (hr < 0 || w.Elapsed.TotalMilliseconds < .3) Thread.Sleep(6);   // the screen is off or Windows isn't drawing
        }

        public static void Kick()
        {
            if (running) return;
            if (door == null) door = new Door();
            if (thread == null)
            {
                IntPtr to = door.Handle;
                thread = new Thread(() =>
                {
                    var w = new Stopwatch();
                    while (true)
                    {
                        go.WaitOne();
                        if (slow) Thread.Sleep(24);
                        WaitFrame(w);
                        PostMessage(to, Step, IntPtr.Zero, IntPtr.Zero);
                    }
                }) { IsBackground = true, Name = "Glass pace", Priority = ThreadPriority.AboveNormal };
                thread.Start();
            }
            running = true; last = 0; slow = false;
            go.Set();
        }

        static void Go()
        {
            double now = Anim.Wall;
            float dt = last == 0 ? 1 / 120f : (float)Math.Min(.034, Math.Max(.0005, (now - last) / 1000));
            if (last != 0) Gap?.Add(now - last);
            last = now;
            bool more = false, fast = false;
            try
            {
                if (Anim.Running > 0) { Anim.Tick(); more = fast = Anim.Running > 0; }
                foreach (var h in GlassUi.Hosts.ToArray())
                {
                    int m = h.Frame(dt);
                    if (m > 0) more = true;
                    if (m > 1) fast = true;
                }
            }
            catch (Exception ex) { GlassUi.Lost(ex); more = fast = true; }
            Work?.Add(Anim.Wall - now);
            slow = more && !fast;
            running = more;
            if (more) go.Set();
        }
    }

    // The glass of one window: a picture the graphics card draws over it, with the controls' own look on it. It is composed
    // on the window itself (above its controls), so Windows moves, rounds and clips the two as one; only a window that
    // floats in its own shape (a menu, a sheet) wears a second click-through window. The real controls stay below and keep
    // the layout, the mouse and the keyboard.
    sealed unsafe class GlassHost
    {
        public readonly Form Form;
        readonly Form over;
        public readonly GlassPen Pen;
        public long FrameNo = 1;
        public double Clock => Anim.Wall / 1000;
        public Control Under, Down;          // the control the mouse is on, and the one it pressed
        public bool Alive { get; private set; } = true;
        public int Stamp;                    // goes up each time the picture changes (a window floating on this one looks)
        int overStamp;
        // a window that floats (a menu, a sheet) is only as big as this shape, and see-through round it
        public bool Floats;
        public RectangleF Shape; public float ShapeR, ShapeShow = 1;
        // dims the page while a sheet is open over it
        float dim;
        bool dirty = true;
        int again;

        readonly Action unhook;
        public GlassHost(Form f, Form over)
        {
            Form = f; this.over = over; Pen = new GlassPen(this);
            EventHandler visible = (o, e) => { plain = false; PlainNow(); Wake(); }, move = (o, e) => Follow(), begin = (o, e) => sizing = true, end = (o, e) => { sizing = false; Wake(); },
                resize = (o, e) => { Follow(); if (sizing) Wake(); else if (glass != null && Alive) Now(); }, gone = (o, e) => { if (Alive) Release(); },
                front = (o, e) => Wake(), back = (o, e) => { Down = null; Wake(); }, disposed = (o, e) => Close();
            f.VisibleChanged += visible;
            f.Move += move;
            // while an edge is dragged the glass is drawn at the screen's pace (and less often if a picture is slow to
            // make), never inside every step of the drag; a single jump (maximize, snap) is drawn at once
            f.ResizeBegin += begin; f.ResizeEnd += end; f.Resize += resize;
            f.HandleDestroyed += gone; f.Activated += front; f.Deactivate += back; f.Disposed += disposed;
            unhook = () =>
            {
                f.VisibleChanged -= visible; f.Move -= move; f.ResizeBegin -= begin; f.ResizeEnd -= end; f.Resize -= resize;
                f.HandleDestroyed -= gone; f.Activated -= front; f.Deactivate -= back; f.Disposed -= disposed;
            };
            Hook(f);
            if (f.IsHandleCreated && !Native.IsWindowVisible(f.Handle)) { cloaked = true; Cloak(f, true); }
            PlainNow();
            Wake();
        }

        // Until its first picture is up, a window paints itself plainly, and at once: Windows shows a new window before anyone
        // has painted it, and the pacer's messages come before WM_PAINT, so without this it opens as a hole.
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr r, IntPtr rgn, uint how);
        // Windows would still put the empty window up for a frame or two before that paint, so it is kept off the screen until then.
        static void Cloak(Form f, bool on) { try { int v = on ? 1 : 0; Native.DwmSetWindowAttribute(f.Handle, 13, ref v, 4); } catch (Exception ex) { Log.Hidden(ex); } }
        // the same for a window without glass
        public static void ShowPainted(Form f)
        {
            if (!f.IsHandleCreated || Native.IsWindowVisible(f.Handle)) return;
            Cloak(f, true);
            try { int still = 1; Native.DwmSetWindowAttribute(f.Handle, 3, ref still, 4); } catch (Exception ex) { Log.Hidden(ex); }   // no slow fade of Windows' own
            f.Shown += (o, e) => { try { RedrawWindow(f.Handle, IntPtr.Zero, IntPtr.Zero, 0x100 | 0x80); } catch (Exception ex) { Log.Crash(ex); } finally { Cloak(f, false); } };
        }
        bool plain, cloaked;
        public bool Covers => glass != null && seen;
        bool seen;
        void PlainNow()
        {
            if (Covers || inFrame || !Alive || Form.IsDisposed || !Form.IsHandleCreated || !Native.IsWindowVisible(Form.Handle)) return;   // (Visible says yes a little before it is on the screen)
            // the graphics card is ready: the window comes up with its glass on, with no flat picture first
            if (cloaked && GlassUi.Ready()) Now();
            if (!Alive) return;
            if (Covers) { plain = true; if (cloaked) { cloaked = false; Cloak(Form, false); } return; }
            try { plain = RedrawWindow(Form.Handle, IntPtr.Zero, IntPtr.Zero, 0x100 | 0x80); } catch (Exception ex) { Log.Crash(ex); }   // now, with everything on it
            finally { if (cloaked) { cloaked = false; Cloak(Form, false); } }
        }

        public void Wake() { if (!Alive) return; dirty = true; Pacer.Kick(); }
        // back from sleep: what was on the screen may be gone although nothing changed, so the picture is sent again
        public void Afresh() { drawn = 0; Wake(); }
        public void Again() { if (again++ < 3) dirty = true; }   // the atlas filled up: one more frame draws what is missing

        bool sizing;
        double drawnAt, cost;
        public int Draws { get; private set; }                 // pictures worked out so far (tests)
        public bool OnOwnWindow => glass != null && !glass.Apart;
        public IntPtr SecondWindowForTest => glass != null && glass.Apart ? glass.Handle : IntPtr.Zero;

        // ------------------------------------------------------------ what lies under the glass: the theme's page colour
        [StructLayout(LayoutKind.Sequential)] struct Paint32 { public IntPtr Dc; public int Erase, L, T, R, B, Restore, Update; public fixed byte Reserved[32]; }
        [StructLayout(LayoutKind.Sequential)] struct Box32 { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern IntPtr BeginPaint(IntPtr h, out Paint32 p);
        [DllImport("user32.dll")] static extern bool EndPaint(IntPtr h, ref Paint32 p);
        [DllImport("user32.dll")] static extern int FillRect(IntPtr dc, ref Box32 r, IntPtr brush);
        [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(int color);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        static IntPtr baseBrush;
        static int baseColor = -1;
        // the graphics card draws over this, so it shows only where the glass has not caught up yet (a window being made
        // bigger): the page's colour there, never white
        static void Base(IntPtr hwnd)
        {
            var dc = BeginPaint(hwnd, out var ps);
            if (dc == IntPtr.Zero) return;
            int want = Theme.ColorRef(Theme.Bg);
            if (want != baseColor) { if (baseBrush != IntPtr.Zero) DeleteObject(baseBrush); baseBrush = CreateSolidBrush(want); baseColor = want; }
            var r = new Box32 { L = ps.L, T = ps.T, R = ps.R, B = ps.B };
            FillRect(dc, ref r, baseBrush);
            EndPaint(hwnd, ref ps);
        }

        // ------------------------------------------------------------ the controls' messages
        sealed class Eye : NativeWindow
        {
            readonly GlassHost h; readonly Control c; readonly bool native;
            public Eye(GlassHost h, Control c)
            {
                this.h = h; this.c = c;
                native = c is TextBoxBase || c is VideoSurface;
                if (c.IsHandleCreated) AssignHandle(c.Handle);
                c.HandleCreated += Made; c.HandleDestroyed += Gone;
                c.VisibleChanged += Wake; c.LocationChanged += Wake; c.SizeChanged += Wake; c.TextChanged += Wake; c.EnabledChanged += Wake; c.ForeColorChanged += Wake;
                c.Invalidated += Old; c.ControlAdded += Wake; c.ControlRemoved += Wake;
            }
            void Made(object o, EventArgs e) { ReleaseHandle(); AssignHandle(c.Handle); h.Wake(); }
            void Gone(object o, EventArgs e) => ReleaseHandle();
            void Wake(object o, EventArgs e) => h.Wake();
            void Old(object o, EventArgs e) => h.Changed(c);
            // the glass was turned off: the control is as it was before, and nothing of the glass is kept alive by it
            public void Off()
            {
                c.HandleCreated -= Made; c.HandleDestroyed -= Gone;
                c.VisibleChanged -= Wake; c.LocationChanged -= Wake; c.SizeChanged -= Wake; c.TextChanged -= Wake; c.EnabledChanged -= Wake; c.ForeColorChanged -= Wake;
                c.Invalidated -= Old; c.ControlAdded -= Wake; c.ControlRemoved -= Wake;
                ReleaseHandle();
            }
            protected override void WndProc(ref Message m)
            {
                if (h.Alive && h.Covers)
                    switch (m.Msg)
                    {
                        case 0x000F:   // WM_PAINT: the glass shows the control, only the page's colour goes under it
                            h.Changed(c);
                            if (!native && m.WParam == IntPtr.Zero) { Base(m.HWnd); m.Result = IntPtr.Zero; return; }
                            break;
                        case 0x0014: if (!native) { m.Result = (IntPtr)1; return; } break;   // WM_ERASEBKGND
                        case 0x0200: if (h.Under != c) { h.Under = c; h.Tip(c, Hints.For(c)); } h.Wake(); break;
                        case 0x02A3: if (h.Under == c) { h.Under = null; h.Tip(c, null); } h.Wake(); break;
                        case 0x0201: case 0x0203: h.Down = c; h.Wake(); break;
                        case 0x0202: case 0x0215: h.Down = null; h.Wake(); break;
                        case 0x0100: case 0x0102: case 0x0007: case 0x0008: case 0x00B1: h.Wake(); break;
                    }
                base.WndProc(ref m);
                if (m.Msg == 0x0047 && !h.plain && c == h.Form) h.PlainNow();   // WM_WINDOWPOSCHANGED: it has just been put on the screen
            }
        }

        readonly ConditionalWeakTable<Control, Eye> eyes = new ConditionalWeakTable<Control, Eye>();
        void Hook(Control c) { if (!eyes.TryGetValue(c, out _)) eyes.Add(c, new Eye(this, c)); }
        void Unhook(Control c)
        {
            if (eyes.TryGetValue(c, out var eye)) { eye.Off(); eyes.Remove(c); }
            foreach (Control k in c.Controls) Unhook(k);
        }

        void Changed(Control c)
        {
            if (inFrame) return;
            if (baked.TryGetValue(c, out var b)) b.Old = true;
            Wake();
        }

        // ------------------------------------------------------------ springs and the light
        readonly ConditionalWeakTable<object, Dictionary<int, Sway>> sways = new ConditionalWeakTable<object, Dictionary<int, Sway>>();
        public Sway Sway(object owner, int id)
        {
            var d = sways.GetValue(owner ?? this, _ => new Dictionary<int, Sway>());
            if (!d.TryGetValue(id, out var s)) d[id] = s = new Sway();
            return s;
        }

        // one object per row key, so a row keeps its springs when the list is made again
        readonly Dictionary<(Control, string), object> rowKeys = new Dictionary<(Control, string), object>();
        public object Row(Control c, string key)
        {
            if (rowKeys.Count > 4000) rowKeys.Clear();
            if (!rowKeys.TryGetValue((c, key), out var o)) rowKeys[(c, key)] = o = new object();
            return o;
        }

        // tests: with the mouse on c (its own messages have been sent), does anything get the light?
        public bool LightsForTest(Control c) { Under = c; Now(); return lit; }
        RectangleF litAt, litClip; float litR, litWant; int litLayer; bool lit;
        public RectangleF LitForTest;   // what the light rests on, in pixels (empty: nothing)
        Control litWho, wasWho; object litLink, wasLink; PointF litOn, wasOn; GlassPen.Ends litEnds;
        public void Light(RectangleF px, float r, int layer, float strength, RectangleF clip, Control who = null, object link = null, PointF rests = default) { lit = true; litOn = rests; litEnds = Pen.Soft; litAt = px; litR = r; litLayer = layer; litWant = strength; litClip = clip; litWho = who; litLink = link; }

        // may the light travel from where it was to where it is wanted? Only between parts said to belong together: the same
        // control asking with the same link (a picker's parts, a menu's rows, the side menu). Closeness never counts, so a
        // separate button gets a light of its own that springs up on the button itself.
        public static bool Linked(Control a, object aLink, Control b, object bLink) => a == b && Equals(aLink, bLink);

        // the soft light (or the clear lens) under the mouse: glides between linked parts, stretched by its own speed
        void DrawLight()
        {
            var p = Pen;
            float S = p.S, dt = p.Dt;
            var show = Sway(this, 1); var x = Sway(this, 2); var y = Sway(this, 3); var w = Sway(this, 4); var h = Sway(this, 5); var r = Sway(this, 6);
            bool on = lit && !(Form.ActiveForm == null && Under == null);
            bool apart = on && !Linked(wasWho, wasLink, litWho, litLink);
            if (on) { wasWho = litWho; wasLink = litLink; }
            if (on && !apart) { x.X += litOn.X - wasOn.X; y.X += litOn.Y - wasOn.Y; }   // the page scrolled: the light goes with what it rests on, it never chases it
            if (on) wasOn = litOn;
            if (apart) { show.X = 0; show.V = 0; }   // so it starts again below: nothing is carried over from the last button
            if (on && show.X < .02f)
            {
                // it starts a little smaller, where it is needed
                x.X = litAt.X + litAt.Width / 2; y.X = litAt.Y + litAt.Height / 2; w.X = litAt.Width - 14 * S; h.X = litAt.Height - 8 * S; r.X = litR;
                x.V = y.V = w.V = h.V = r.V = 0;
            }
            if (show.Step(dt, on ? litWant : 0, on ? 26 : 18, 1)) p.Moving = true;
            if (show.X <= .004f) { LitForTest = RectangleF.Empty; return; }
            bool m = false;
            if (on)
            {
                m |= x.Step(dt, litAt.X + litAt.Width / 2, 24, .74f); m |= y.Step(dt, litAt.Y + litAt.Height / 2, 24, .74f);
                m |= w.Step(dt, litAt.Width, 22, .55f); m |= h.Step(dt, litAt.Height, 22, .55f); m |= r.Step(dt, litR, 22, 1);
            }
            var press = Sway(this, 7);
            m |= press.Step(dt, Down != null ? 1 : 0, 30, .45f);
            if (m) p.Moving = true;
            float sx = Math.Min(26 * S, Math.Abs(x.V) * .022f), sy = Math.Min(16 * S, Math.Abs(y.V) * .022f);
            float W = Math.Max(4, (w.X + sx) * (1 - .045f * press.X)), H = Math.Max(4, (h.X + sy) * (1 - .11f * press.X));
            var box = new RectangleF(x.X - W / 2, y.X - H / 2, W, H);
            p.At = litLayer;
            var clip = RectangleF.Inflate(litClip, 1, 1);
            LitForTest = on ? litAt : RectangleF.Empty;
            p.Soft = litEnds;   // it fades with the row it rests on
            if (GlassUi.ClearLens)
            {
                // the full lens is for buttons. On a row, a tile or a card only the rim bends: text and icons stay sharp and still
                bool small = litAt.Height <= 48 * S && litAt.Width <= 240 * S;
                p.Drop(RectangleF.Inflate(box, 2 * S, 2 * S), r.X + 2 * S, show.X, .025f, 1, small ? GlassPen.RestZoom(litAt.Width / S) : 1, small ? .42f : .12f, 0, clip);
            }
            else
            {
                var at = Mouse; var c = GlassUi.LightColor(out float k);
                p.Drop(box, r.X, show.X * k, at.X / S, at.Y / S, c.X, c.Y, 1, clip, c.Z);
            }
            p.Soft = default;
        }
        public Func<Point> MouseForTest;
        public Point Mouse { get { if (MouseForTest != null) return MouseForTest(); try { return Form.PointToClient(Control.MousePosition); } catch (ObjectDisposedException) { return new Point(-999, -999); } } }

        // ------------------------------------------------------------ hints: a glass capsule near what they are about
        string tip; Control tipFor; Rectangle tipAt; double tipFrom; bool tipOver;
        System.Windows.Forms.Timer tipWait;
        // over: above what it is about when there is room (a menu: never on the row underneath)
        public void Tip(Control c, string text, Rectangle? about = null, bool now = false, bool over = false)
        {
            if (string.IsNullOrEmpty(text)) { if (tipFor == c) { tipFor = null; tipWait?.Stop(); Wake(); } return; }
            if (tipFor == c && tip == text && tipAt == (about ?? Rectangle.Empty)) return;
            tipOver = over;
            tipFor = c; tip = text; tipAt = about ?? Rectangle.Empty;
            // always after a short rest, also when moving from one thing to the next, so it never trails the mouse over a list
            tipShown = null;
            tipFrom = Clock + (now ? 0 : .42);
            if (now) { Wake(); return; }
            if (tipWait == null) { tipWait = new System.Windows.Forms.Timer { Interval = 430 }; tipWait.Tick += (o, e) => { tipWait.Stop(); Wake(); }; }
            tipWait.Stop(); tipWait.Start();
        }
        string tipShown; RectangleF tipBox;
        void DrawTip(Rectangle all)
        {
            var p = Pen; float S = p.S;
            bool on = tipFor != null && !tipFor.IsDisposed && tipFor.Visible && Clock >= tipFrom && Down == null;
            var show = Sway(this, 10);
            if (tipShown == null) { show.X = 0; show.V = 0; }
            if (show.Step(p.Dt, on ? 1 : 0, on ? 22 : 26, 1)) p.Moving = true;
            var f = GlassFont.Body(9f);
            if (on && (tipShown != tip || show.X < .02f))
            {
                tipShown = tip;
                var z = TextRenderer.MeasureText(tip, f, new Size((int)(320 * S), 4000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                var o = Form.PointToClient(tipFor.PointToScreen(Point.Empty));
                var at = tipAt.IsEmpty ? new Rectangle(Mouse, new Size(1, (int)(18 * S))) : new Rectangle(o.X + tipAt.X, o.Y + tipAt.Y, tipAt.Width, tipAt.Height);
                float w = z.Width + 28 * S, h = z.Height + 14 * S, edge = 8 * S;
                // inside the window, and inside its list or page: never over the scroll bar at the right
                float far = all.Width - edge;
                if (tipFor.Width > w + 28 * S) far = Math.Min(far, o.X + tipFor.Width - 14 * S);
                float x = Math.Max(edge, Math.Min(far - w, tipAt.IsEmpty ? at.X : at.X + at.Width / 2f - w / 2));
                float y = at.Bottom + 8 * S;
                float roof = Floats ? Shape.Y + 4 * S : edge;
                if (Floats) { x = Math.Max(Shape.X + 6 * S, Math.Min(Shape.Right - 6 * S - w, x)); }
                // a menu's hint stands over the menu's name, a hair into the icons' own margin when it has to, never on the row below
                if (tipOver && at.Y - h + 7 * S >= roof) y = Math.Max(roof, at.Y - h - 3 * S);
                else if (y + h > all.Height - edge) y = Math.Max(edge, at.Y - h - 8 * S);
                tipBox = new RectangleF((float)Math.Round(x), (float)Math.Round(y), w, h);
            }
            if (show.X <= .01f || tipShown == null) return;
            p.At = GlassPen.Video;
            float k = Math.Min(1, show.X);
            using (p.Part(tipBox, .94f + .06f * show.X, 0, -4 * S * (1 - k)))
            {
                float rad = Math.Min(tipBox.Height / 2, 17.6f * S);
                p.Pane(tipBox, rad, k);
                var was = p.A; p.A = k;
                // nearly solid, so the words under it never show through the hint's own
                p.Fill(tipBox, rad, Color.FromArgb(242, Kit.Mix(Theme.Bg, Color.White, .10)));
                p.Ring(tipBox, rad, Kit.Alpha(Color.White, .16));
                p.Text(tipShown, f, new RectangleF(tipBox.X + 14 * S, tipBox.Y + 7 * S, tipBox.Width - 28 * S + 2, tipBox.Height - 14 * S + 2), Theme.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                p.A = was;
            }
        }

        // ------------------------------------------------------------ a page that has just been opened rises into place
        public void Rise(Control page) { if (page == null) return; var s = Sway(page, -1); s.X = 0; s.V = 0; s.Seen = FrameNo; rising = page; Wake(); }
        Control rising;

        // ------------------------------------------------------------ one frame: 0 = at rest, 1 = only a slow loading light, 2 = moving
        bool inFrame;
        public int Frame(float dt)
        {
            if (!Alive) return 0;
            if (Form.IsDisposed || !Form.IsHandleCreated || !Form.Visible || Form.WindowState == FormWindowState.Minimized) { ShowGlass(false); return 0; }
            var under = over != null ? GlassUi.Of(over) : null;
            if (!dirty && !Pen.Moving && !Pen.Slow && (under == null || under.Stamp == overStamp)) return 0;
            if (!plain) PlainNow();
            if (!GlassUi.Ready()) return 0;   // woken again when it is
            // a slow picture during a drag of an edge: leave at least as long again for the window itself
            if (sizing && Anim.Wall - drawnAt < cost) return 1;
            dirty = false; again = 0;
            double from = Anim.Wall;
            using (Screens.As(Form.Handle)) Draw(dt, under);
            drawnAt = Anim.Wall; cost = drawnAt - from;
            return dirty || Pen.Moving ? 2 : Pen.Slow ? 1 : 0;
        }
        void Now() { try { dirty = true; if (Form.Visible && Form.WindowState != FormWindowState.Minimized && GlassUi.Ready()) using (Screens.As(Form.Handle)) Draw(1 / 240f, over != null ? GlassUi.Of(over) : null); } catch (Exception ex) { GlassUi.Lost(ex); } }

        void Draw(float dt, GlassHost under)
        {
            var size = Form.ClientSize;
            if (size.Width < 2 || size.Height < 2 || inFrame) return;
            inFrame = true;
            try
            {
                GlassUi.Atlas.Tidy();
                Ready(size);
                FrameNo++; Draws++;
                var all = new Rectangle(Point.Empty, size);
                Pen.S = GlassFont.Scale(Form);
                Pen.Begin(dt, all);
                hole = Rectangle.Empty; lit = false;
                Show(Form, Point.Empty, all);
                Dim(all);
                DrawTip(all);
                DrawLight();
                long sum = Sum(size, under);
                if (sum != drawn || overStamp != (under?.Stamp ?? 0)) { overStamp = under?.Stamp ?? 0; Paint(size, under); drawn = sum; Stamp++; }
                ShowGlass(true);
            }
            finally { inFrame = false; }
        }

        // two frames with the same numbers are the same picture: nothing is sent to the graphics card for the second
        long drawn;
        long Sum(Size z, GlassHost under)
        {
            unchecked
            {
                long h = z.Width * 397L ^ z.Height ^ hole.GetHashCode() * 31L ^ (long)(GlassUi.Clear * 1000) << 20 ^ (GlassUi.Reduce ? 7 : 0) ^ GlassUi.Atlas.Epoch * 1009L;
                if (Floats) h = h * 31 + Shape.GetHashCode() + (long)(ShapeShow * 4096) + (long)(ShapeR * 64);
                foreach (var l in Pen.Layers)
                {
                    foreach (var list in new[] { l.Panes, l.Sprites, l.Drops })
                    {
                        h = h * 1099511628211L + list.Count;
                        for (int i = 0; i < list.Count; i++) { float f = list[i]; h = h * 1099511628211L ^ *(int*)&f; }
                    }
                    foreach (var b in l.Batches) h = h * 31 + (b.Tex == null ? 0 : RuntimeHelpers.GetHashCode(b.Tex)) + b.Count;
                }
                return h + bakes;
            }
        }

        void Dim(Rectangle all)
        {
            bool open = false;
            foreach (var h in GlassUi.Hosts) if (h.over == Form && h.Floats && h.Sheet && h.Alive && h.Form.Visible) open = true;
            var s = Sway(this, 11);
            if (s.Step(Pen.Dt, open ? 1 : 0, 16, 1)) Pen.Moving = true;
            dim = s.X;
            if (dim > .004f) { Pen.At = GlassPen.Top; Pen.Ox = Pen.Oy = 0; Pen.Fill(all, 0, Kit.Alpha(Color.Black, .58 * dim)); }
        }
        public bool Sheet;
        public Action Lost;     // the glass is gone while the window is open: show the window itself again

        // ------------------------------------------------------------ walking the window's controls, from the back to the front
        // room for a part that grows under the mouse: past its control's own edge, never past the page it scrolls in
        static RectangleF Lifted(Rectangle cut, Rectangle r, Padding room, RectangleF page) => RectangleF.Union(cut, RectangleF.Intersect(RectangleF.FromLTRB(r.X - room.Left, r.Y - room.Top, r.Right + room.Right, r.Bottom + room.Bottom), page));
        void Show(Control c, Point at, Rectangle clip)
        {
            var p = Pen;
            var r = new Rectangle(at, c.Size);
            if (c is Form) r.Size = c.ClientSize;
            var cut = Rectangle.Intersect(clip, r);
            if (cut.Width <= 0 || cut.Height <= 0) return;
            int layer = p.At; float ox = p.Ox, oy = p.Oy, a = p.A; var cl = p.Clip; var view = p.View; var soft = p.Soft;
            if (c is Form || c is ScrollableControl sc && sc.AutoScroll) p.View = cut;
            p.Ox = r.X; p.Oy = r.Y; p.K = 1; p.Clip = c is ILifts l ? Lifted(cut, r, l.Room, p.View) : cut; p.Who = c;
            float dy = 0;
            if (c == rising)
            {
                float t = p.Glide(c, -1, 1, 11, .82f, 1);
                if (t >= 1 && !p.Moving) rising = null;
                p.A = a * Math.Max(0, Math.Min(1, t)); dy = (float)Math.Round((1 - t) * 34 * p.S);
                p.Oy += dy; r.Y += (int)dy;
            }
            try
            {
                if (!(c is IScrolls)) p.FadeKids(c, cut);   // what a page scrolls fades out at its ends, its cards too
                Piece(c, p);
                p.K = 1;
                if (c is IScrolls) p.FadeKids(c, cut);
                int kids = c is Form || c is IGlassOver ? p.At : layer;   // a floating window's controls lie on its pane
                for (int i = Lowest(c); i >= 0; i--)
                {
                    var k = c.Controls[i];
                    Hook(k);
                    if (!k.Visible || k is TextBoxBase && c is DarkBox) continue;
                    p.At = kids;
                    Show(k, new Point(r.X + k.Left, r.Y + k.Top), cut);
                }
            }
            finally { p.At = layer; p.Ox = ox; p.Oy = oy; p.A = a; p.Clip = cl; p.View = view; p.Soft = soft; }
        }

        sealed class Baked { public GlassTex T; public bool Old = true; public long Seen; }
        readonly Dictionary<Control, Baked> baked = new Dictionary<Control, Baked>();
        int bakes;
        public void Fresh() { bakes++; }   // a big picture of its own changed: the same numbers, but not the same frame

        void Piece(Control c, GlassPen p)
        {
            try
            {
                if (c is IGlassy g) { g.Compose(p); return; }
                if (c is VideoSurface) { hole = Rectangle.Intersect(Rectangle.Round(p.ToPx(new RectangleF(0, 0, c.Width, c.Height))), Rectangle.Round(p.Clip)); return; }
                if (c is TextBoxBase t) { Words(p, t, new RectangleF(0, 0, c.Width, c.Height), 0, 0); return; }
                Ground(c, p);
                if (c is Label l) { LabelText(p, l); return; }
                if (c is IPictured)
                {
                    if (!baked.TryGetValue(c, out var b)) { baked[c] = b = new Baked(); c.Disposed += (o, e) => { b.T?.Dispose(); b.T = null; baked.Remove(c); }; }
                    if (b.T != null && (b.T.W != c.Width || b.T.H != c.Height)) { b.T.Dispose(); b.T = null; }
                    if (b.T == null) { b.T = GlassUi.Gpu.Make(c.Width, c.Height, false); b.Old = true; }
                    if (b.Old) { using (var m = GlassPen.Bake(c)) GlassUi.Gpu.Upload(b.T, Point.Empty, m); b.Old = false; bakes++; }
                    p.Whole(b.T, new RectangleF(0, 0, c.Width, c.Height));
                    if (c is ILit l0 && Under == c) { var r = l0.LitPart(out float rad); if (r.Width > 0) p.Spot(r, rad, true, 1, r.Location); }
                    return;
                }
                p.Record(c);
            }
            // once for each kind of control and error: this comes round with every frame, and would fill the log
            catch (Exception ex) when (!(ex is InvalidOperationException) || GlassUi.Gpu == null || !GlassUi.Gpu.Lost) { if (told.Add(c.GetType().Name + " " + ex.GetType().Name)) Log.Crash(ex); }
        }
        static readonly HashSet<string> told = new HashSet<string>();

        // what lies under a control: a see-through wash for a surface, its own colour for the rest, and the cards it holds
        static void Ground(Control c, GlassPen p)
        {
            var bc = c.BackColor;
            var all = new RectangleF(0, 0, c.Width, c.Height);
            if (Theme.IsSurface(bc))
            {
                bool own = bc.ToArgb() != Theme.Bg.ToArgb() && !Theme.OnCard(c);
                if (own && !(c.Parent != null && c.Parent.BackColor.ToArgb() == bc.ToArgb())) p.Fill(all, 0, Theme.Glass(bc));
            }
            else if (bc.A > 0 && !(c is Label && bc.ToArgb() == Theme.Field.ToArgb())) p.Fill(all, 0, bc);
            if (c.HasChildren) p.Record(g => Theme.PaintUnderlay(g, c, new Rectangle(0, 0, c.Width, Math.Max(c.Height, c.DisplayRectangle.Bottom))));
        }

        static void LabelText(GlassPen p, Label l)
        {
            var f = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;
            switch (l.TextAlign)
            {
                case ContentAlignment.TopCenter: case ContentAlignment.MiddleCenter: case ContentAlignment.BottomCenter: f |= TextFormatFlags.HorizontalCenter; break;
                case ContentAlignment.TopRight: case ContentAlignment.MiddleRight: case ContentAlignment.BottomRight: f |= TextFormatFlags.Right; break;
            }
            switch (l.TextAlign)
            {
                case ContentAlignment.MiddleLeft: case ContentAlignment.MiddleCenter: case ContentAlignment.MiddleRight: f |= TextFormatFlags.VerticalCenter; break;
                case ContentAlignment.BottomLeft: case ContentAlignment.BottomCenter: case ContentAlignment.BottomRight: f |= TextFormatFlags.Bottom; break;
            }
            if (l.AutoEllipsis) f |= TextFormatFlags.EndEllipsis;
            if (!l.UseMnemonic) f |= TextFormatFlags.NoPrefix;
            if (l is SLabel flush && flush.Flush) f |= TextFormatFlags.NoPadding;
            if (l.Image != null) p.Picture(l.Image, new RectangleF((l.Width - l.Image.Width) / 2f, (l.Height - l.Image.Height) / 2f, l.Image.Width, l.Image.Height));
            var r = new RectangleF(l.Padding.Left, l.Padding.Top, l.Width - l.Padding.Horizontal, l.Height - l.Padding.Vertical);
            p.Text(l.Text, l.Font, r, l.Enabled ? l.ForeColor : Theme.Dim, f);
        }

        // ------------------------------------------------------------ a text box: its words, the marked part and the caret
        [DllImport("user32.dll")] static extern bool GetCaretPos(out Point p);
        [DllImport("user32.dll")] static extern int GetCaretBlinkTime();
        System.Windows.Forms.Timer blink; bool caretOn = true; string caretWas;
        // at: where the text box sits in the control being drawn
        public void Words(GlassPen p, TextBoxBase t, RectangleF at, float dx, float dy)
        {
            Hook(t);
            using (p.Cut(at))
            {
                string s = t.Text; float S = p.S;
                if (t is TextBox one && one.UseSystemPasswordChar) s = new string('\u25CF', s.Length);
                bool focus = t.Focused;
                int line = EditLine.LineHeight(t.Font);
                if (t.Multiline) p.Text(s, t.Font, at, t.ForeColor, TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                else if (s.Length == 0)
                {
                    var cue = Ux.CueOf(t);
                    if (cue != null) p.Text(cue, t.Font, new RectangleF(at.X + 1, at.Y, at.Width, line), Theme.Dim, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                }
                else
                {
                    // letters, marked part and caret from the one measure Windows has
                    var all = EditLine.Of(t, s);
                    int from = all.From(t), y = t.GetPositionFromCharIndex(0).Y;
                    if (t.SelectionLength > 0)
                        foreach (var (l, r) in all.Marked(t.SelectionStart, t.SelectionLength))
                            p.Fill(new RectangleF(at.X + from + l, at.Y + y, r - l, line), 4 * S, Kit.Alpha(Theme.Accent, focus ? .36 : .18));
                    int w = Math.Max(1, Math.Min(2000, (int)Math.Ceiling(at.Width))), h = Math.Max(1, line + 2);
                    p.Mask((s, all, from, w), () => all.Letters(from, w, h), new RectangleF(at.X, at.Y + y, w, h), t.Enabled ? t.ForeColor : Theme.Dim);
                }
                if (focus && !t.ReadOnly && GetCaretPos(out var c))
                {
                    string now = c.X + "/" + c.Y + "/" + s.Length;
                    if (now != caretWas) { caretWas = now; caretOn = true; blink?.Stop(); }
                    if (blink == null)
                    {
                        int ms = 530; try { ms = GetCaretBlinkTime(); } catch (EntryPointNotFoundException) { }
                        blink = new System.Windows.Forms.Timer { Interval = ms > 0 ? ms : int.MaxValue };
                        blink.Tick += (x, e) => { if (Form.ActiveControl == null || !(FocusedBox()?.Focused ?? false)) { blink.Stop(); caretOn = true; caretWas = null; return; } caretOn = !caretOn; Wake(); };
                    }
                    if (!blink.Enabled) blink.Start();
                    if (caretOn) p.Fill(new RectangleF(at.X + c.X, at.Y + c.Y + 1, Math.Max(1, (float)Math.Round(1.4f * S)), line - 2), 1, Theme.Text);
                }
            }
        }
        TextBoxBase FocusedBox() { Control c = Form.ActiveControl; while (c is ContainerControl k && k.ActiveControl != null) c = k.ActiveControl; return c as TextBoxBase ?? (c as DarkBox)?.Box; }

        // the first child to draw, from the back: all of them, or from the one that covers the window
        internal static int Lowest(Control c)
        {
            if (c is Form) for (int i = 0; i < c.Controls.Count; i++) if (c.Controls[i] is ICovers over && c.Controls[i].Visible && over.Covers) return i;
            return c.Controls.Count - 1;
        }

        // ------------------------------------------------------------ a video keeps its own window: a hole in the picture shows it
        Rectangle hole;

        // ------------------------------------------------------------ the graphics card's part
        GlassTex stage, copy, half1, half2;
        Overlay glass;
        void Ready(Size z)
        {
            if (glass != null && glass.Apart != Floats) { glass.Dispose(); glass = null; FreeTex(); }
            if (glass == null) { glass = new Overlay(Form, Floats); FreeTex(); }
            if (stage != null && stage.W >= z.Width && stage.H >= z.Height && stage.W < z.Width * 2 + 512 && stage.H < z.Height * 2 + 512) return;
            FreeTex();
            int w = (z.Width + 255) / 256 * 256, h = (z.Height + 255) / 256 * 256;   // room to grow, so a resize rarely makes new ones
            var g = GlassUi.Gpu;
            stage = g.Make(w, h, true); copy = g.Make(w, h, true); half1 = g.Make(w / 2, h / 2, true); half2 = g.Make(w / 2, h / 2, true);
            glass.Size(w, h);
            drawn = 0; putSize = Size.Empty;
        }

        void Paint(Size z, GlassHost under)
        {
            var g = GlassUi.Gpu; var c = g.C; var p = Pen;
            var all = new Rectangle(Point.Empty, z);
            float S = p.S;
            // how light the page is: a pane keeps that much of it, so on the dark grey page it stands a touch lighter, never as a dark hole
            float page = Theme.Bg.R / 255f, lift = Sheet ? page * .15f : page * .3f;
            var flat = page > 0 ? (X: page + lift, Y: page + lift, Z: page * 1.12f + lift) : Sheet ? (X: .055f, Y: .055f, Z: .063f) : (X: .086f, Y: .086f, Z: .094f);
            void Head(int n) { c[0] = stage.W; c[1] = stage.H; c[2] = S; c[3] = n; c[4] = flat.X; c[5] = flat.Y; c[6] = flat.Z; c[7] = 0; c[8] = 14; c[9] = GlassUi.Clear; c[10] = GlassUi.Reduce ? .6f : p.Host.Sheet ? .62f : 0; c[11] = page; }

            // what is under everything: the page's own black, or the window this one floats on
            Head(0);
            var bg = Theme.Bg;
            c[16] = bg.R / 255f; c[17] = bg.G / 255f; c[18] = bg.B / 255f; c[19] = 1;
            g.Run(GlassGpu.Full.Fill, stage, all, false, 7);
            if (under?.stage != null)
            {
                var at = under.Form.PointToClient(Form.PointToScreen(Point.Empty));
                var uz = under.Form.ClientSize;
                c[20] = c[16]; c[21] = c[17]; c[22] = c[18]; c[23] = 1;
                c[16] = at.X; c[17] = at.Y; c[18] = under.stage.W; c[19] = under.stage.H;
                c[24] = uz.Width / (float)under.stage.W; c[25] = uz.Height / (float)under.stage.H;
                g.Run(GlassGpu.Full.Picture, stage, all, false, 7, under.stage);
            }

            for (int at = 0; at < p.Layers.Length; at++)
            {
                // nothing of the page behind a player lies over its picture; only the player's own bar and a hint do
                if (at == GlassPen.Video && hole.Width > 0) { Head(0); c[16] = c[17] = c[18] = c[19] = 0; g.Run(GlassGpu.Full.Fill, stage, hole, false, 7); }
                var l = p.Layers[at];
                if (!l.Any) continue;
                if (l.Panes.Count > 0) Panes(l, all, Head);
                foreach (var b in l.Batches)
                {
                    Head(b.Count);
                    l.Sprites.CopyTo(b.From, c, GlassGpu.Head * 4, b.Count * GlassGpu.SpriteStep * 4);
                    g.Many(false, stage, b.Count, b.Tex, null);
                }
                const int step = GlassGpu.DropStep * 4;
                int drops = l.Drops.Count / step;
                if (drops > 0)
                {
                    // only the parts the lenses look at are copied
                    float x0 = 1e9f, y0 = 1e9f, x1 = 0, y1 = 0;
                    for (int i = 0; i < l.Drops.Count; i += step) { x0 = Math.Min(x0, l.Drops[i] - l.Drops[i + 2]); y0 = Math.Min(y0, l.Drops[i + 1] - l.Drops[i + 3]); x1 = Math.Max(x1, l.Drops[i] + l.Drops[i + 2]); y1 = Math.Max(y1, l.Drops[i + 1] + l.Drops[i + 3]); }
                    var seen = Rectangle.Intersect(all, Rectangle.FromLTRB((int)(x0 * S) - 24, (int)(y0 * S) - 24, (int)(x1 * S) + 24, (int)(y1 * S) + 24));
                    g.Copy(stage.Res, seen, copy.Res, seen.X, seen.Y);
                    const int most = (GlassGpu.Vecs - GlassGpu.Head) / GlassGpu.DropStep;
                    drops = Math.Min(drops, most);
                    Head(drops);
                    l.Drops.CopyTo(0, c, GlassGpu.Head * 4, drops * step);
                    g.Many(true, stage, drops, copy, null);
                }
            }

            var last = stage;
            if (Floats)
            {
                Head(0);
                c[16] = Shape.X / S; c[17] = Shape.Y / S; c[18] = Shape.Width / S; c[19] = Shape.Height / S; c[20] = ShapeR / S; c[21] = ShapeShow; c[22] = Sheet ? 0 : 1;
                g.Run(GlassGpu.Full.Put, copy, all, false, 7, stage);
                last = copy;
            }
            var put = all;
            if (!glass.Apart && putSize != z)
            {
                // the picture is kept with room to grow, and the window clips it: what lies outside today's size is cleared,
                // so a window made bigger never shows an old picture there
                Head(0); c[16] = c[17] = c[18] = c[19] = 0;
                if (stage.W > z.Width) g.Run(GlassGpu.Full.Fill, stage, new Rectangle(z.Width, 0, stage.W - z.Width, stage.H), false, 7);
                if (stage.H > z.Height) g.Run(GlassGpu.Full.Fill, stage, new Rectangle(0, z.Height, z.Width, stage.H - z.Height), false, 7);
                put = new Rectangle(0, 0, stage.W, stage.H);
            }
            putSize = z;
            glass.Put(last, put);
            seen = true;
        }
        Size putSize;

        void Panes(GlassPen.Layer l, Rectangle all, Action<int> head)
        {
            var g = GlassUi.Gpu; var c = g.C; float S = Pen.S;
            float x0 = 1e9f, y0 = 1e9f, x1 = 0, y1 = 0; int n = l.Panes.Count / 8;
            for (int i = 0; i < l.Panes.Count; i += 8) { x0 = Math.Min(x0, l.Panes[i] - l.Panes[i + 2]); y0 = Math.Min(y0, l.Panes[i + 1] - l.Panes[i + 3]); x1 = Math.Max(x1, l.Panes[i] + l.Panes[i + 2]); y1 = Math.Max(y1, l.Panes[i + 1] + l.Panes[i + 3]); }
            var area = Rectangle.Intersect(all, Rectangle.FromLTRB((int)((x0 - 42) * S), (int)((y0 - 42) * S), (int)((x1 + 42) * S) + 1, (int)((y1 + 48) * S) + 1));
            if (area.Width < 1 || area.Height < 1) return;
            // the half size blur, only round the panes
            float sigma = .36f + 7.8f * (1 - GlassUi.Clear) + (GlassUi.Reduce ? 16 : 0) + (Sheet ? 6 : 0);
            var ha = Rectangle.Intersect(new Rectangle(0, 0, half1.W, half1.H), new Rectangle(area.X / 2 - 32, area.Y / 2 - 32, area.Width / 2 + 66, area.Height / 2 + 66));
            ha = Rectangle.Intersect(ha, new Rectangle(0, 0, (all.Width + 1) / 2, (all.Height + 1) / 2));
            float step = sigma * S / 3;
            head(0); c[12] = step / stage.W; c[13] = 0; c[14] = half1.W; c[15] = half1.H;
            g.Run(GlassGpu.Full.Blur, half1, ha, false, 7, stage);
            c[12] = 0; c[13] = step / stage.H;
            g.Run(GlassGpu.Full.Blur, half2, ha, false, 7, half1);
            head(n);
            l.Panes.CopyTo(0, c, GlassGpu.Head * 4, l.Panes.Count);
            g.Run(GlassGpu.Full.Glass, stage, area, true, GlassGpu.Head + n * GlassGpu.PaneStep, null, half2);
        }

        void Follow() { if (Alive && glass != null) using (Screens.As(Form.Handle)) glass.Follow(); }
        void ShowGlass(bool on) { glass?.Show(on); }

        // measuring and tests: what the glass shows right now
        public Bitmap Shot() => stage == null ? null : GlassUi.Gpu.Read(stage, new Rectangle(Point.Empty, Form.ClientSize));

        void FreeTex() { stage?.Dispose(); copy?.Dispose(); half1?.Dispose(); half2?.Dispose(); stage = copy = half1 = half2 = null; }
        public void Release()
        {
            foreach (var b in baked.Values) { b.T?.Dispose(); b.T = null; }
            FreeTex(); glass?.Dispose(); glass = null; drawn = 0; dirty = true; seen = plain = false;
        }
        public void Close()
        {
            if (!Alive) return;
            Alive = false;
            if (cloaked) { cloaked = false; if (!Form.IsDisposed && !Form.Disposing && Form.IsHandleCreated) Cloak(Form, false); }
            Release(); blink?.Dispose(); tipWait?.Dispose();
            GlassUi.Hosts.Remove(this);
            unhook();
            if (!Form.IsDisposed && !Form.Disposing) Unhook(Form);
            if (!inFrame) GlassUi.Rest();
            if (over != null) GlassUi.Of(over)?.Wake();
            if (!Form.IsDisposed && !Form.Disposing) { Lost?.Invoke(); Form.Invalidate(true); }   // the plain painting takes over
        }

        // ------------------------------------------------------------ where the picture is composed: on the window, or a second one
        sealed class Overlay : NativeWindow, IDisposable
        {
            [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, int flags);
            [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);
            readonly Form f;
            IntPtr dcomp, target, visual, surface;
            bool shown, first;
            Rectangle at;
            public readonly bool Apart;   // a second click-through window (menus and sheets); otherwise the window itself

            public Overlay(Form f, bool apart)
            {
                this.f = f; Apart = apart;
                if (apart)
                {
                    // no picture of its own in memory, never takes a click or the focus, owned by the window so it stays right above it
                    int ex = 0x200000 | 0x20 | 0x80 | 0x08000000 | 0x80000 | (f.TopMost ? 8 : 0);
                    CreateHandle(new CreateParams { Caption = "", Style = unchecked((int)0x80000000), ExStyle = ex, Parent = f.Handle, Width = 1, Height = 1 });
                }
                try
                {
                    var id = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
                    Ptr.Ok(Ptr.DCompositionCreateDevice(GlassUi.Gpu.Dxgi, ref id, out dcomp), "composition");
                    IntPtr p;
                    // topmost: the picture lies over the window's own controls; a composed picture takes no clicks
                    Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)Ptr.At(dcomp, 6))(dcomp, apart ? Handle : f.Handle, 1, &p), "composition target"); target = p;
                    Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Ptr.At(dcomp, 7))(dcomp, &p), "composition visual"); visual = p;
                    Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Ptr.At(target, 3))(target, visual), "composition root");
                }
                catch { Dispose(); throw; }
            }
            protected override void WndProc(ref Message m) { if (m.Msg == 0x84) { m.Result = (IntPtr)(-1); return; } base.WndProc(ref m); }

            // a composition surface, not a swap chain: screen recorders that hook swap chains can crash on a see-through one
            public new void Size(int w, int h)
            {
                IntPtr p;
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int, int, IntPtr*, int>)Ptr.At(dcomp, 8))(dcomp, (uint)w, (uint)h, 87, 1, &p), "composition surface");
                Ptr.Free(ref surface); surface = p; first = true;
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Ptr.At(visual, 15))(visual, surface), "composition content");
            }

            [StructLayout(LayoutKind.Sequential)] struct R4 { public int L, T, R, B; }
            [StructLayout(LayoutKind.Sequential)] struct P2 { public int X, Y; }
            public void Put(GlassTex t, Rectangle r)
            {
                if (first) r = new Rectangle(0, 0, t.W, t.H);   // a new surface wants its first picture whole
                var u = new R4 { L = r.X, T = r.Y, R = r.Right, B = r.Bottom };
                var id = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); IntPtr to; P2 o;
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, R4*, Guid*, IntPtr*, P2*, int>)Ptr.At(surface, 3))(surface, &u, &id, &to, &o), "composition draw");
                GlassUi.Gpu.Copy(t.Res, r, to, o.X, o.Y);
                Marshal.Release(to);
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, int>)Ptr.At(surface, 4))(surface), "composition end");
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, int>)Ptr.At(dcomp, 3))(dcomp), "composition commit");
                first = false;
            }

            public void Follow()
            {
                if (!Apart || Handle == IntPtr.Zero || !f.IsHandleCreated || f.WindowState == FormWindowState.Minimized) return;
                var r = new Rectangle(f.PointToScreen(Point.Empty), f.ClientSize);
                if (r == at) return;
                at = r;
                SetWindowPos(Handle, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, 0x10 | 0x4 | 0x8);
            }
            public void Show(bool on)
            {
                if (!Apart) return;   // it goes where the window goes, and is hidden when the window is
                if (on) Follow();
                if (on == shown) return;
                shown = on;
                ShowWindow(Handle, on ? 8 : 0);   // shown without taking the focus
            }
            public void Dispose()
            {
                if (!Apart && target != IntPtr.Zero && dcomp != IntPtr.Zero)
                {
                    // take the picture off the window before letting go (a lost device just refuses, which is as good)
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Ptr.At(target, 3))(target, IntPtr.Zero);
                    ((delegate* unmanaged[Stdcall]<IntPtr, int>)Ptr.At(dcomp, 3))(dcomp);
                }
                Ptr.Free(ref surface); Ptr.Free(ref visual); Ptr.Free(ref target); Ptr.Free(ref dcomp);
                if (Handle != IntPtr.Zero) DestroyHandle();
            }
        }
    }

    // fonts the glass asks for every frame, made once per size and zoom
    static class GlassFont
    {
        static readonly Dictionary<(float, float, int), Font> made = new Dictionary<(float, float, int), Font>();
        static Font Get(float size, int kind)
        {
            var k = (size, Theme.Zoom, kind);
            if (!made.TryGetValue(k, out var f)) made[k] = f = kind == 0 ? Theme.Body(size) : kind == 1 ? Theme.UiSemi(size) : Theme.SymbolFont(size);
            return f;
        }
        public static Font Body(float size) => Get(size, 0);
        public static float Scale(Form f)
        {
            if (f is IScaled s) return s.GlassScale;
            int dpi = 96; try { dpi = f.DeviceDpi; } catch (Exception ex) { Log.Hidden(ex); }
            return dpi / 96f * Theme.Zoom;
        }
    }
    // a window that knows its own scale (screen DPI times zoom)
    interface IScaled { float GlassScale { get; } }
}
