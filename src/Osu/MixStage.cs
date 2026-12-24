using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The play area: the mouse is the mixed skin's cursor over hit circles, a slider and a spinner that loop, drawn the
    // way osu! draws them. It is a VideoSurface so the glass look leaves it a hole to paint itself in.
    sealed class MixStage : VideoSurface
    {
        public const double LoopMs = 8400, ApproachMs = 900, FadeInMs = 400;
        const float Cs = 4;                                             // circle size the area is drawn at
        static readonly float CircleOsu = 2 * (54.4f - 4.48f * Cs);     // diameter in osu! pixels

        MixLook look, before;
        public bool ShowBefore;
        public Action<List<MixFile>, float> Play;       // files and the skin's volume tweak in dB
        public Color Back = Color.FromArgb(17, 17, 20), CornerColour = Color.Black;
        public int Corner;                              // rounded corners, painted in (a clipped window would show through the glass)

        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Timer timer = new Timer { Interval = 15 };
        MixCanvas canvas;
        Bitmap shown;
        static Cursor blank;

        PointF mouse = new PointF(-1000, -1000);
        bool inside, held;
        double pressedAt = -10000, releasedAt = -10000;
        readonly List<Tuple<PointF, double>> trail = new List<Tuple<PointF, double>>();
        double lastDot;

        sealed class Object
        {
            public double At, Length;           // hit time in the loop; a slider or spinner lasts
            public float X, Y;                  // fractions of the area
            public int Number, Combo;
            public bool Slider, Spinner;
            public string Addition;
            // this loop
            public double HitAt = -1;
            public int Judgement;
            public bool Ticked;
        }

        readonly List<Object> objects = new List<Object>
        {
            new Object { At = 1100, X = .14f, Y = .60f, Number = 1, Combo = 0 },
            new Object { At = 1550, X = .27f, Y = .32f, Number = 2, Combo = 0, Addition = "clap" },
            new Object { At = 2000, X = .41f, Y = .58f, Number = 3, Combo = 0, Addition = "whistle" },
            new Object { At = 2700, X = .56f, Y = .36f, Number = 1, Combo = 1, Slider = true, Length = 1800 },
            new Object { At = 5500, X = .50f, Y = .50f, Spinner = true, Length = 2000, Addition = "finish" }
        };
        long loop;
        double lastT;
        int judged;
        static readonly int[] JudgementCycle = { 300, 300, 100, 50, 300, 0 };
        sealed class Mark { public int Value; public PointF At; public double When; public Color Tint; }
        readonly List<Mark> marks = new List<Mark>();
        int combo, score;
        float spin;
        double lastFrame;

        public MixStage()
        {
            SetStyle(ControlStyles.Selectable, false);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);   // a whole frame at once: drawn straight to the window it tears
            timer.Tick += (o, e) =>
            {
                try
                {
                    var form = FindForm();
                    // nothing moves while the page is away, the window is down or Refill is in the background
                    if (!Visible || form == null || form.WindowState == FormWindowState.Minimized || (Form.ActiveForm == null && !inside)) { Stop(); return; }
                    Invalidate();
                }
                catch (Exception ex) { Log.Crash(ex); Stop(); }
            };
            VisibleChanged += (o, e) => { if (!Visible) Stop(); else Invalidate(); };
        }

        public MixLook Look => ShowBefore && before != null ? before : look;

        public void SetLooks(MixLook mixed, MixLook original)
        {
            look = mixed;
            before = original;
            Invalidate();
        }

        void Start()
        {
            if (timer.Enabled || Anim.Off) return;
            FineSteps(true);
            clock.Start();
            timer.Start();
        }

        void Stop()
        {
            if (!timer.Enabled) return;
            timer.Stop();
            clock.Stop();
            trail.Clear();
            FineSteps(false);
        }

        [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);
        bool fine;
        // smooth frames need Windows' 1 ms timer steps; given back as soon as the area stops
        void FineSteps(bool on)
        {
            if (on == fine) return;
            try { if (on) timeBeginPeriod(1); else timeEndPeriod(1); fine = on; }
            catch (Exception ex) { Log.Hidden(ex); }        // Mono: no winmm
        }

        // coming back to Refill starts the area again
        Form watched;
        void Wakened(object o, EventArgs e) => Invalidate();
        void Watch()
        {
            var form = FindForm();
            if (form == watched) return;
            if (watched != null) watched.Activated -= Wakened;
            watched = form;
            if (watched != null) watched.Activated += Wakened;
        }

        public bool Running => timer.Enabled;
        public double Now => clock.Elapsed.TotalMilliseconds;

        // ------------------------------------------------------------ the mouse
        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            inside = true;
            try
            {
                if (blank == null) using (var b = new Bitmap(32, 32)) blank = new Cursor(b.GetHicon());
                Cursor = blank;
            }
            catch (Exception ex) { Log.Hidden(ex); }
            Start();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            inside = false;
            held = false;
            trail.Clear();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            MoveTo(e.Location, Now);
            Start();
            Invalidate();
        }

        public void MoveTo(PointF p, double now)
        {
            inside = true;
            var l = Look;
            if (l != null && l.LongTrail && mouse.X > -999 && trail.Count < 4000)
            {
                // the long trail is unbroken: points all along the way, not only where the mouse reported
                float step = Math.Max(2, (l.CursorTrail?.SdW ?? 16) * UiScale / 5);
                float dx = p.X - mouse.X, dy = p.Y - mouse.Y, len = (float)Math.Sqrt(dx * dx + dy * dy);
                for (float d = step; d < len; d += step) trail.Add(Tuple.Create(new PointF(mouse.X + dx * d / len, mouse.Y + dy * d / len), now));
                trail.Add(Tuple.Create(p, now));
            }
            mouse = p;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right) return;
            MoveTo(e.Location, Now);
            Press(Now);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            held = false;
            releasedAt = Now;
        }

        // a click: the object under the mouse that is ready to be hit sounds and is judged by its timing
        public void Press(double now)
        {
            held = true;
            pressedAt = now;
            var l = Look;
            if (l == null) return;
            double t = now % LoopMs;
            float reach = CircleScreen / 2 * 1.1f;
            var hit = objects.Where(o => !o.Spinner && o.HitAt < 0 && t >= o.At - ApproachMs + 200 && t <= o.At + 200)
                .OrderBy(o => o.At).FirstOrDefault(o => Distance(mouse, Place(o)) <= reach);
            if (hit == null) return;
            double off = Math.Abs(t - hit.At);
            Hit(hit, t, off <= 80 ? 300 : off <= 160 ? 100 : 50);
            Sound(l, hit.Addition);
        }

        void Sound(MixLook l, string addition)
        {
            var files = l.HitSounds(addition);
            if (files.Count > 0) Play?.Invoke(files, l.GainDb);
        }

        static float Distance(PointF a, PointF b) => (float)Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        void Hit(Object o, double t, int judgement)
        {
            o.HitAt = t;
            o.Judgement = judgement;
            combo = judgement == 0 ? 0 : combo + 1;
            score += judgement * Math.Max(1, combo);
            if (!o.Slider) marks.Add(new Mark { Value = judgement, At = Place(o), When = loop * LoopMs + t, Tint = Tint(o) });
        }

        // ------------------------------------------------------------ sizes
        // the game on this screen: what 1 osu! pixel is here, held down so three circles still fit the area's height
        float PlayScale
        {
            get
            {
                float screen = Screen.PrimaryScreen?.Bounds.Height ?? 1080;
                return Math.Max(.5f, Math.Min(screen / 480f, Math.Max(1, canvas?.H ?? Height) * .30f / CircleOsu));
            }
        }
        float CircleScreen => CircleOsu * PlayScale;
        float HitScale => CircleScreen / 128;           // screen pixels per skin pixel of a hit object
        float UiScale => PlayScale * 480f / 768;        // the cursor and the screen's own pieces

        PointF Place(Object o) => new PointF(o.X * (canvas?.W ?? Width), o.Y * (canvas?.H ?? Height));

        // the slider's way: a soft curve from its head to its tail
        PointF SliderAt(float p)
        {
            float w = canvas.W, h = canvas.H;
            var a = new PointF(.56f * w, .36f * h); var b = new PointF(.70f * w, .16f * h);
            var c = new PointF(.80f * w, .84f * h); var d = new PointF(.88f * w, .58f * h);
            float u = 1 - p;
            return new PointF(u * u * u * a.X + 3 * u * u * p * b.X + 3 * u * p * p * c.X + p * p * p * d.X,
                u * u * u * a.Y + 3 * u * u * p * b.Y + 3 * u * p * p * c.Y + p * p * p * d.Y);
        }

        Color Tint(Object o) { var l = Look; return l.Combos[o.Combo % l.Combos.Count]; }

        // ------------------------------------------------------------ painting
        protected override void OnPaint(PaintEventArgs e)
        {
            try
            {
                if (ClientSize.Width <= 4 || ClientSize.Height <= 4) return;
                var g = e.Graphics;
                if (Look == null) { g.Clear(Back); return; }
                if (canvas == null || canvas.W != ClientSize.Width || canvas.H != ClientSize.Height)
                {
                    canvas = new MixCanvas(ClientSize.Width, ClientSize.Height);
                    shown?.Dispose();
                    shown = new Bitmap(canvas.W, canvas.H, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    body = null;
                }
                Watch();
                Start();
                Render(canvas, Now);
                canvas.Round(Corner, CornerColour);
                canvas.CopyTo(shown);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImageUnscaled(shown, 0, 0);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // one frame at a moment of the clock
        public void Render(MixCanvas c, double now)
        {
            canvas = c;
            var l = Look;
            c.Clear(Back);
            if (l == null) return;
            double t = now % LoopMs;
            long round = (long)(now / LoopMs);
            if (round != loop || t < lastT - 1)
            {
                loop = round;
                foreach (var o in objects) { o.HitAt = -1; o.Ticked = false; }
                if (round % 3 == 0) { combo = 0; score = 0; }
            }
            lastT = t;
            double dt = Math.Max(0, Math.Min(100, now - lastFrame));
            lastFrame = now;
            marks.RemoveAll(m => loop * LoopMs + t - m.When > 1100 || loop * LoopMs + t < m.When);

            // what nobody clicked is hit on time by itself, silently, with each judgement in turn
            foreach (var o in objects)
                if (o.HitAt < 0 && t >= o.At + (o.Spinner ? o.Length : 0))
                    Hit(o, o.Spinner ? o.At + o.Length : o.At, o.Spinner || o.Slider ? 300 : JudgementCycle[judged++ % JudgementCycle.Length]);

            DrawFollowPoints(c, l, t);
            // later objects under earlier ones, as osu! stacks them
            for (int i = objects.Count - 1; i >= 0; i--)
            {
                var o = objects[i];
                if (o.Spinner) DrawSpinner(c, l, o, t, dt);
                else if (o.Slider) DrawSlider(c, l, o, t);
                else DrawCircle(c, l, o, t);
            }
            foreach (var m in marks) DrawMark(c, l, m, loop * LoopMs + t - m.When);
            DrawHud(c, l);
            DrawCursor(c, l, now);
        }

        void DrawFollowPoints(MixCanvas c, MixLook l, double t)
        {
            if (l.FollowPoint == null) return;
            for (int i = 0; i + 1 < objects.Count; i++)
            {
                var a = objects[i]; var b = objects[i + 1];
                if (a.Combo != b.Combo || b.Spinner) continue;
                var p = Place(a); var q = Place(b);
                float len = Distance(p, q), angle = (float)Math.Atan2(q.Y - p.Y, q.X - p.X);
                float gap = 32 * PlayScale;
                for (float d = gap * 1.5f; d < len - gap; d += gap)
                {
                    double from = a.At - 500 + (b.At - a.At) * (d / len);
                    double age = t - from;
                    if (age < 0 || age > 800) continue;
                    float alpha = (float)Math.Min(1, Math.Min(age / 150, (800 - age) / 250));
                    var frame = MixLook.Frame(l.FollowPoint, age, l.Fps <= 0 ? 60 : l.Fps, false);
                    c.Draw(frame, p.X + (q.X - p.X) * d / len, p.Y + (q.Y - p.Y) * d / len, HitScale, alpha, angle);
                }
            }
        }

        // how visible an object is, and how far its approach circle still is; false while it isn't on screen
        static bool Showing(Object o, double t, out float alpha)
        {
            double since = t - (o.At - ApproachMs);
            alpha = (float)Math.Max(0, Math.Min(1, since / FadeInMs));
            return since >= 0;
        }

        void DrawFace(MixCanvas c, MixLook l, PointF p, MixSprite circle, MixSprite ring, Color tint, int number, float alpha, float grow, bool overlayFrames, double t)
        {
            float s = HitScale * grow;
            c.Draw(circle, p.X, p.Y, s, alpha, tint: tint);
            var top = overlayFrames && l.Overlays != null ? MixLook.Frame(l.Overlays, t, 2) : ring;
            if (l.OverlayAboveNumber)
            {
                if (number > 0) DrawNumber(c, l.Numbers, null, number, p.X, p.Y, HitScale * .8f, l.CircleOverlap, alpha);
                c.Draw(top, p.X, p.Y, s, alpha);
            }
            else
            {
                c.Draw(top, p.X, p.Y, s, alpha);
                if (number > 0) DrawNumber(c, l.Numbers, null, number, p.X, p.Y, HitScale * .8f, l.CircleOverlap, alpha);
            }
        }

        // digits side by side, centred on x (or ending at it with anchor > 0, starting at it with anchor < 0)
        float DrawNumber(MixCanvas c, MixSprite[] digits, MixSprite suffix, long value, float x, float y, float scale, int overlap, float alpha, int anchor = 0)
        {
            var list = value.ToString().Select(ch => digits[ch - '0']).ToList();
            if (suffix != null) list.Add(suffix);
            float width = list.Where(d => d != null).Sum(d => d.SdW * scale) - overlap * scale * Math.Max(0, list.Count - 1);
            float at = anchor == 0 ? x - width / 2 : anchor > 0 ? x - width : x;
            foreach (var d in list)
            {
                if (d == null) continue;
                c.Draw(d, at + d.SdW * scale / 2, y, scale, alpha);
                at += (d.SdW - overlap) * scale;
            }
            return width;
        }

        void DrawCircle(MixCanvas c, MixLook l, Object o, double t)
        {
            if (!Showing(o, t, out float alpha)) return;
            var p = Place(o);
            var tint = Tint(o);
            if (o.HitAt < 0)
            {
                DrawFace(c, l, p, l.Circle, l.Overlay, tint, o.Number, alpha, 1, true, t);
                float near = 1 + 3 * (float)Math.Max(0, (o.At - t) / ApproachMs);
                c.Draw(l.Approach, p.X, p.Y, HitScale * near, alpha * .9f, tint: tint);
                return;
            }
            double age = t - o.HitAt;
            if (o.Judgement == 0 || age > 240) return;
            float k = (float)(age / 240);
            if (l.Lighting != null) c.Draw(l.Lighting, p.X, p.Y, HitScale * (1 + .4f * k), 1 - k, additive: true, tint: tint);
            // version 2 and later skins drop the number at once and grow only the circle
            DrawFace(c, l, p, l.Circle, l.Overlay, tint, l.Version < 2 ? o.Number : 0, 1 - k, 1 + .4f * k, false, t);
        }

        // ------------------------------------------------------------ the slider
        MixSprite body;
        MixLook bodyLook;
        Color bodyTint;
        RectangleF bodyAt;

        // the track with its border, drawn once per skin and size from each pixel's distance to the path
        MixSprite Body(MixLook l, Color tint)
        {
            if (body != null && bodyLook == l && bodyTint == tint) return body;
            var pts = Enumerable.Range(0, 49).Select(i => SliderAt(i / 48f)).ToArray();
            float r = CircleScreen / 2 * (118f / 128);
            var box = RectangleF.FromLTRB(pts.Min(p => p.X) - r - 2, pts.Min(p => p.Y) - r - 2, pts.Max(p => p.X) + r + 2, pts.Max(p => p.Y) + r + 2);
            var s = new MixSprite((int)Math.Ceiling(box.Width), (int)Math.Ceiling(box.Height));
            var track = l.SliderTrack ?? tint;
            var dist = new float[s.W * s.H];
            for (int i = 0; i < dist.Length; i++) dist[i] = float.MaxValue;
            for (int k = 0; k + 1 < pts.Length; k++)
            {
                float ax = pts[k].X - box.X, ay = pts[k].Y - box.Y, bx = pts[k + 1].X - box.X, by = pts[k + 1].Y - box.Y;
                float dx = bx - ax, dy = by - ay, len = Math.Max(.0001f, dx * dx + dy * dy);
                int x0 = Math.Max(0, (int)(Math.Min(ax, bx) - r - 1)), x1 = Math.Min(s.W - 1, (int)(Math.Max(ax, bx) + r + 1));
                int y0 = Math.Max(0, (int)(Math.Min(ay, by) - r - 1)), y1 = Math.Min(s.H - 1, (int)(Math.Max(ay, by) + r + 1));
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float f = Math.Max(0, Math.Min(1, ((x + .5f - ax) * dx + (y + .5f - ay) * dy) / len));
                        float ex = x + .5f - ax - f * dx, ey = y + .5f - ay - f * dy, d = ex * ex + ey * ey;
                        if (d < dist[y * s.W + x]) dist[y * s.W + x] = d;
                    }
            }
            float border = r * .12f, edge = r * .93f;
            for (int i = 0; i < dist.Length; i++)
            {
                if (dist[i] == float.MaxValue) continue;
                float d = (float)Math.Sqrt(dist[i]);
                float cover = Math.Max(0, Math.Min(1, edge - d + .5f));
                if (cover <= 0) continue;
                Color col; float a;
                if (d >= edge - border) { col = l.SliderBorder; a = cover; }
                else
                {
                    // darker at the border, lighter along the middle
                    float depth = 1 - d / (edge - border);
                    col = Kit.Mix(Kit.Mix(track, Color.Black, .35), Kit.Mix(track, Color.White, .25), depth);
                    a = .72f * cover;
                }
                int ai = (int)(a * 255);
                s.Px[i] = (ai << 24) | (col.R * ai / 255 << 16) | (col.G * ai / 255 << 8) | (col.B * ai / 255);
            }
            body = s; bodyLook = l; bodyTint = tint; bodyAt = box;
            return s;
        }

        void DrawSlider(MixCanvas c, MixLook l, Object o, double t)
        {
            if (!Showing(o, t, out float alpha)) return;
            double end = o.At + o.Length, gone = t - end;
            if (gone > 240) return;
            float fade = gone > 0 ? 1 - (float)(gone / 240) : 1;
            var tint = Tint(o);
            var track = Body(l, tint);
            c.Draw(track, bodyAt.X, bodyAt.Y, 1, alpha * fade, topLeft: true);

            // there and back again
            double run = Math.Max(0, Math.Min(2, (t - o.At) / (o.Length / 2)));
            foreach (var at in new[] { .35f, .68f })
                if (run < 1 ? run < at : run - 1 < 1 - at)
                { var q = SliderAt(at); c.Draw(l.ScorePoint, q.X, q.Y, HitScale, alpha * fade); }

            var head = SliderAt(0); var tail = SliderAt(1);
            float grow = gone > 0 ? 1 + .4f * (float)(gone / 240) : 1;
            DrawFace(c, l, tail, l.EndCircle ?? l.Circle, l.EndOverlay, tint, 0, alpha * fade, grow, false, t);
            if (run < 1 && gone <= 0)
            {
                var back = SliderAt(.96f);
                float pulse = 1 + .12f * (float)Math.Abs(Math.Sin(t / 1000 * Math.PI * 3));
                c.Draw(l.Reverse, tail.X, tail.Y, HitScale * pulse, alpha, (float)Math.Atan2(back.Y - tail.Y, back.X - tail.X));
            }

            if (t < o.At)
            {
                DrawFace(c, l, head, l.StartCircle ?? l.Circle, l.StartOverlay, tint, o.Number, alpha, 1, false, t);
                c.Draw(l.Approach, head.X, head.Y, HitScale * (1 + 3 * (float)((o.At - t) / ApproachMs)), alpha * .9f, tint: tint);
                return;
            }
            double since = t - o.At;
            if (since < 240 && run < 1)
                DrawFace(c, l, head, l.StartCircle ?? l.Circle, l.StartOverlay, tint, 0, 1 - (float)(since / 240), 1 + .4f * (float)(since / 240), false, t);

            if (gone > 0)
            {
                if (!o.Ticked)
                {
                    o.Ticked = true;
                    marks.Add(new Mark { Value = o.Judgement, At = head, When = loop * LoopMs + t, Tint = tint });
                }
                return;
            }
            float p = (float)(run <= 1 ? run : 2 - run);
            var ball = SliderAt(p);
            var ahead = SliderAt(Math.Min(1, p + .02f)); var behind = SliderAt(Math.Max(0, p - .02f));
            float angle = (float)Math.Atan2(ahead.Y - behind.Y, ahead.X - behind.X);
            var colour = l.BallTint ? (l.BallSpec == null && l.BallNd == null && l.Plain.Contains("slider ball") ? l.SliderBall : tint) : Color.White;
            if (l.BallNd != null) c.Draw(l.BallNd, ball.X, ball.Y, HitScale, 1, tint: Color.FromArgb(5, 5, 5));
            // a frame for every few osu! pixels travelled
            float travelled = (float)run * PathLength() / PlayScale;
            var frame = l.Ball[(int)(travelled / 8) % l.Ball.Length];
            c.Draw(frame, ball.X, ball.Y, HitScale, 1, angle, tint: colour, flipX: run > 1 && l.BallFlip);
            if (l.BallSpec != null) c.Draw(l.BallSpec, ball.X, ball.Y, HitScale, 1, additive: true);
            float open = (float)Math.Min(1, since / 150);
            c.Draw(MixLook.Frame(l.FollowCircle, since, l.Fps <= 0 ? l.FollowCircle.Length : l.Fps), ball.X, ball.Y, HitScale * (.5f + .5f * open), open);
        }

        float pathLength; SizeF pathFor;
        float PathLength()
        {
            var size = new SizeF(canvas.W, canvas.H);
            if (size == pathFor) return pathLength;
            pathFor = size;
            pathLength = Enumerable.Range(0, 48).Sum(i => Distance(SliderAt(i / 48f), SliderAt((i + 1) / 48f)));
            body = null;
            return pathLength;
        }

        // ------------------------------------------------------------ the spinner
        void DrawSpinner(MixCanvas c, MixLook l, Object o, double t, double dt)
        {
            double since = t - (o.At - 250), left = o.At + o.Length - t;
            if (since < 0 || left < -200) return;
            float alpha = (float)Math.Max(0, Math.Min(1, Math.Min(since / 250, (left + 200) / 200)));
            float done = (float)Math.Max(0, Math.Min(1, (t - o.At) / o.Length));
            spin += (float)(dt / 1000) * (held ? 14 : 8);
            float x = c.W / 2f, y = c.H / 2f;
            var main = l.OldSpinner ? l.SpinCircle : l.SpinBottom ?? l.SpinTop ?? l.SpinMiddle;
            // as in game, but never taller than the area
            float s = main == null ? UiScale : Math.Min(UiScale, c.H * .92f / Math.Max(1, main.SdH));
            if (l.SpinnerFade)
            {
                c.Fill(0, 0, c.W, c.H / 12, Color.FromArgb((int)(220 * alpha), 0, 0, 0));
                c.Fill(0, c.H - c.H / 12, c.W, c.H / 12, Color.FromArgb((int)(220 * alpha), 0, 0, 0));
            }
            if (l.OldSpinner)
            {
                if (l.SpinBackground != null) c.Draw(l.SpinBackground, x, y, s, alpha, tint: l.SpinnerColour);
                c.Draw(l.SpinCircle, x, y, s, alpha, spin);
                if (l.SpinMetre != null)
                {
                    // the bars fill from the bottom as the spinner is turned
                    float h = l.SpinMetre.SdH * s, keep = (float)Math.Ceiling(done * 10) / 10;
                    c.Draw(l.SpinMetre, x, y, s, alpha, clipTop: y - h / 2 + h * (1 - keep));
                }
            }
            else
            {
                c.Draw(l.SpinGlow, x, y, s, alpha * (.3f + .7f * done), additive: true, tint: Color.FromArgb(3, 151, 255));
                c.Draw(l.SpinBottom, x, y, s, alpha, spin * .25f);
                c.Draw(l.SpinTop, x, y, s, alpha, spin * .5f);
                c.Draw(l.SpinMiddle2, x, y, s, alpha, spin);
                c.Draw(l.SpinMiddle, x, y, s, alpha, spin * .5f, tint: Kit.Mix(Color.White, Color.Red, done));
            }
            if (l.SpinApproach != null) c.Draw(l.SpinApproach, x, y, s * (1.6f - 1.45f * done), alpha);
        }

        // ------------------------------------------------------------ judgements, the screen's pieces, the cursor
        void DrawMark(MixCanvas c, MixLook l, Mark m, double age)
        {
            var frames = m.Value == 300 ? l.Hit300 : m.Value == 100 ? l.Hit100 : m.Value == 50 ? l.Hit50 : l.Hit0;
            float alpha = (float)Math.Min(1, Math.Min(age / 100, (1100 - age) / 350));
            float pop = age < 100 ? .6f + .5f * (float)(age / 100) : age < 180 ? 1.1f - .1f * (float)((age - 100) / 80) : 1;
            float y = m.At.Y, angle = 0;
            if (m.Value == 0) { y += (float)(age / 1100) * 30 * PlayScale; angle = (float)(age / 1100) * .25f; }
            var frame = MixLook.Frame(frames, age, l.Fps <= 0 ? 60 : l.Fps, false);
            c.Draw(frame, m.At.X, y, HitScale * (frames.Length > 1 ? 1 : pop), alpha, angle);
        }

        void DrawHud(MixCanvas c, MixLook l)
        {
            float u = Math.Min(UiScale, c.H / 600f);
            if (l.ScoreBarBg != null) c.Draw(l.ScoreBarBg, 0, 0, u, 1, topLeft: true);
            if (l.ScoreBarFill != null)
            {
                var fill = MixLook.Frame(l.ScoreBarFill, Now, l.Fps);
                c.Draw(fill, 5 * u, (l.Version >= 2 ? 16 : 5) * u, u, 1, topLeft: true, clipRight: 5 * u + fill.SdW * u * .8f);
            }
            DrawNumber(c, l.ScoreDigits, null, score, c.W - 8 * u, 24 * u, u, l.ScoreOverlap, 1, 1);
            DrawNumber(c, l.ComboDigits, l.ComboX, combo, 8 * u, c.H - 34 * u, u, l.ComboOverlap, 1, -1);
        }

        void DrawCursor(MixCanvas c, MixLook l, double now)
        {
            if (!inside)
            {
                // nobody holding the mouse: the cursor drifts round by itself so the trail can be seen
                double a = now / 900;
                var p = new PointF(c.W * (.5f + .36f * (float)Math.Sin(a)), c.H * (.5f + .28f * (float)Math.Sin(a * 2)));
                MoveTo(p, now);
                inside = false;
            }
            float u = UiScale, turn = (float)(now % 10000 / 10000 * Math.PI * 2);
            float life = l.LongTrail ? 420 : 200;
            if (!l.LongTrail && now - lastDot >= 16.6) { lastDot = now; trail.Add(Tuple.Create(mouse, now)); }
            trail.RemoveAll(x => now - x.Item2 > life || now < x.Item2);
            foreach (var x in trail)
                c.Draw(l.CursorTrail, x.Item1.X, x.Item1.Y, u, (float)(1 - (now - x.Item2) / life), l.TrailRotate && l.LongTrail ? turn : 0, additive: true);

            float grow = 1;
            if (l.CursorExpand)
                grow = held ? 1 + .3f * (float)Math.Min(1, (now - pressedAt) / 100) : 1 + .3f * (float)Math.Max(0, 1 - (now - releasedAt) / 100);
            float s = u * l.CursorScale * grow;
            float spinning = l.CursorRotate ? turn : 0;
            bool corner = !l.CursorCentre;
            c.Draw(l.Cursor, mouse.X, mouse.Y, s, 1, corner ? 0 : spinning, topLeft: corner);
            // the middle never turns or grows
            if (l.CursorMiddle != null) c.Draw(l.CursorMiddle, mouse.X, mouse.Y, u * l.CursorScale, topLeft: corner);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (watched != null) watched.Activated -= Wakened;
                Stop(); timer.Dispose(); shown?.Dispose(); shown = null;
            }
            base.Dispose(disposing);
        }
    }
}
