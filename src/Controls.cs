using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // Where a background task's follow-up (ContinueWith) runs: always on the UI thread that asked, through its own message queue.
    // TaskScheduler.FromCurrentSynchronizationContext() is not safe for that. WinForms puts back a plain SynchronizationContext
    // whenever its outermost message loop ends (a DoEvents or a ShowDialog with no Application.Run round it), and from then on
    // "the current context" means the thread pool. The follow-up then ran on a pool thread and built windows there: the
    // Windows test run (Dec 17) crashed closing the main window ("Dispose() cannot be called while doing CreateHandle()",
    // a pool thread was stuck half way through making a control) and then hung (that thread's windows never answered).
    static class UiTasks
    {
        // the start of a thread with windows. The scale comes first: work that comes back to the thread arrives through a hidden
        // window made here, and what it builds takes that window's scale. Made too early, a page built again after a file job
        // was the wrong size on a screen with another scale, on top of the old one
        public static void Begin()
        {
            if (Environment.OSVersion.Platform == PlatformID.Win32NT) Native.PerMonitorThread();
            System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        }

        [ThreadStatic] static System.Threading.Tasks.TaskScheduler here;
        // read it on the UI thread (where the old FromCurrentSynchronizationContext() calls were)
        public static System.Threading.Tasks.TaskScheduler Here
        {
            get
            {
                if (here != null) return here;
                var old = System.Threading.SynchronizationContext.Current;
                try
                {
                    // a context bound to this thread's own message window, whatever Current says right now
                    System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                    return here = System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext();
                }
                finally { System.Threading.SynchronizationContext.SetSynchronizationContext(old); }
            }
        }
    }

    // Small dark controls for the main window (copied from Minibar).
    static class Ux
    {
        // Settings > Smooth scrolling and animations. Off: the wheel jumps and nothing slides. Either way nothing runs while idle.
        public static bool Smooth = true;
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string idList);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        // native scroll bars in the dark style
        public static void Dark(Control c) => c.HandleCreated += (o, e) => { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch (Exception hid) { Log.Hidden(hid); } };
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, string> cues = new System.Runtime.CompilerServices.ConditionalWeakTable<Control, string>();
        public static string CueOf(Control b) => cues.TryGetValue(b, out var t) ? t : null;
        public static void Cue(TextBox b, string text) { cues.Remove(b); if (text != null) cues.Add(b, text); try { if (b.IsHandleCreated) SendMessage(b.Handle, 0x1501, (IntPtr)1, text); } catch (Exception hid) { Log.Hidden(hid); } }
        // what people expect in a text box that a plain one gets wrong: Ctrl+A selects everything, Ctrl+Backspace and Ctrl+Delete
        // remove a whole word (a single-line box would type a little square instead)
        public static void Shortcuts(TextBox b)
        {
            b.KeyDown += (o, e) =>
            {
                if (!e.Control || e.Alt) return;
                if (e.KeyCode == Keys.A) { b.SelectAll(); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Back && !b.ReadOnly) { DeleteWord(b, false); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Delete && !b.ReadOnly) { DeleteWord(b, true); e.SuppressKeyPress = true; }
            };
            b.KeyPress += (o, e) => { if (e.KeyChar == '\x7f') e.Handled = true; };
        }

        // the word before the caret (or after it), with the spaces next to it; a selection is simply removed
        public static void DeleteWord(TextBox b, bool forward)
        {
            // Paste keeps Ctrl+Z working (setting SelectedText clears the box's undo)
            if (b.SelectionLength > 0) { b.Paste(""); return; }
            var (start, end) = WordSpan(b.Text, b.SelectionStart, forward);
            if (end <= start) return;
            b.Select(start, end - start);
            b.Paste("");
        }

        public static (int start, int end) WordSpan(string t, int caret, bool forward)
        {
            t = t ?? ""; caret = Math.Max(0, Math.Min(t.Length, caret));
            bool Word(char c) => char.IsLetterOrDigit(c) || c == '_';
            if (!forward)
            {
                int i = caret;
                while (i > 0 && char.IsWhiteSpace(t[i - 1])) i--;
                if (i > 0 && Word(t[i - 1])) while (i > 0 && Word(t[i - 1])) i--;
                else if (i > 0) while (i > 0 && !Word(t[i - 1]) && !char.IsWhiteSpace(t[i - 1])) i--;
                return (i, caret);
            }
            int j = caret;
            if (j < t.Length && Word(t[j])) while (j < t.Length && Word(t[j])) j++;
            else if (j < t.Length && !char.IsWhiteSpace(t[j])) while (j < t.Length && !Word(t[j]) && !char.IsWhiteSpace(t[j])) j++;
            while (j < t.Length && char.IsWhiteSpace(t[j])) j++;
            return (caret, j);
        }

        // every word Refill draws goes through here, so the glass can take it
        // How wide one line comes out, whichever way it is drawn: on glass the letters keep their own widths, off it Windows fits
        // them to whole pixels, and in the serif the two differ by enough to run names into each other or cut a letter off.
        // Everything laid out by its words is measured with this.
        // Refill's own font has no Arabic or Hebrew, and the face Windows puts in its place looks wrong beside it: a line with
        // such letters is drawn in Segoe UI, at the same size
        [ThreadStatic] static Dictionary<(float, FontStyle, GraphicsUnit), Font> rtl;
        public static bool Rtl(string t)
        {
            if (t != null) foreach (char c in t) if (c >= '\u0590' && (c <= '\u08FF' || c >= '\uFB1D' && c <= '\uFDFF' || c >= '\uFE70' && c <= '\uFEFC')) return true;
            return false;
        }
        public static Font For(string t, Font f)
        {
            if (f == null || f.Name == "Segoe UI" || !Rtl(t)) return f;
            if (rtl == null) rtl = new Dictionary<(float, FontStyle, GraphicsUnit), Font>();
            var style = f.Style | (f.Name.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) >= 0 ? FontStyle.Bold : 0);
            var key = (f.Size, style, f.Unit);
            return rtl.TryGetValue(key, out var had) ? had : rtl[key] = new Font("Segoe UI", f.Size, style, f.Unit);
        }

        [ThreadStatic] static Dictionary<(string, string, float, FontStyle, TextFormatFlags, bool), int> wide;
        public static int Wide(string t, Font f, TextFormatFlags flags = C)
        {
            if (string.IsNullOrEmpty(t)) return 0;
            f = For(t, f);
            bool glass = GlassUi.On && Kit.Movable(t);
            var key = (t, f.Name, f.Size, f.Style, flags, glass);
            if (wide == null || wide.Count > 3000) wide = new Dictionary<(string, string, float, FontStyle, TextFormatFlags, bool), int>();
            if (wide.TryGetValue(key, out int w)) return w;
            // measured whole: asked with an ellipsis flag, Windows cuts a name the font has no letters for (Arabic) while measuring it
            w = TextRenderer.MeasureText(t, f, Size.Empty, flags & ~(TextFormatFlags.EndEllipsis | TextFormatFlags.WordEllipsis | TextFormatFlags.PathEllipsis)).Width;
            if (glass) w = Math.Max(w, (int)Math.Ceiling(GlassPen.Wide(t, f)));
            else if (!Kit.Movable(t)) w = Math.Max(w, SoftText.Size(t, f, flags).Width);
            return wide[key] = w;
        }

        public static void Text(Graphics g, string t, Font f, Rectangle r, Color c, TextFormatFlags flags)
        {
            f = For(t, f);
            if (Kit.Rec(g, p => p.Text(t, f, r, c, flags))) return;
            if (Kit.Movable(t)) TextRenderer.DrawText(g, t, f, r, c, flags); else SoftText.Draw(g, t, f, r, c, flags);
        }

        public const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        public const TextFormatFlags R = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public const TextFormatFlags C = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
    }

    // The stray outline on buttons and switches (Dec 12). Refill draws its own focus ring on the control that has the
    // keyboard focus. Windows and WinForms move that focus on their own: a TopMost form (the popups, the Quick window)
    // gives it to its first control the moment it is shown (Form.SetVisibleCore), a window that becomes active gives it
    // back to the control that had it (or to the first one), a click on a switch takes it, and hiding a page hands it to
    // the next control. So a ring showed up "for no reason" on the popup's Show button, the big Refill is on switch,
    // and so on. Windows' own rule is that focus rectangles stay hidden until the keyboard is used; this does the same:
    // the ring shows only after Tab or an arrow key, and goes away again with the next mouse press.
    static class FocusRing
    {
        public static bool Keyboard { get; private set; }
        public static bool Show(Control c) => Keyboard && c != null && c.Focused;
        public static void SetForTest(bool keyboard) => Keyboard = keyboard;
        static bool installed;

        // once per process, before the first window shows (the window and the watcher both call it)
        public static void Install()
        {
            if (installed) return;
            installed = true;
            Application.AddMessageFilter(new Filter());
        }

        // a key or a press, as the message loop sees it (also used by the tests). Alt+Tab and Windows+arrow are not
        // "using the keyboard in Refill": they switch or snap windows. (Windows' own cue flag does count Alt, which is
        // why ShowFocusCues alone, as tried in Tonic, still showed rings after an Alt+Tab.)
        public static void Saw(int msg, Keys key, bool altOrWin = false)
        {
            const int WM_KEYDOWN = 0x0100;
            if (msg == WM_KEYDOWN)
            {
                if (altOrWin) return;
                if (key == Keys.Tab || key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down) Set(true);
            }
            else if (msg == 0x0201 || msg == 0x0204 || msg == 0x0207 || msg == 0x020B     // left, right, middle, side button down
                  || msg == 0x00A1 || msg == 0x00A4 || msg == 0x00A7 || msg == 0x00AB)    // the same on a title bar or edge
                Set(false);
        }

        static void Set(bool keyboard)
        {
            if (Keyboard == keyboard) return;
            Keyboard = keyboard;
            try { Control.FromHandle(GetFocus())?.Invalidate(); } catch (Exception hid) { Log.Hidden(hid); }   // the control holding the focus redraws with or without its ring
        }

        [DllImport("user32.dll")] static extern IntPtr GetFocus();
        [DllImport("user32.dll")] static extern short GetKeyState(int key);
        static bool AltOrWin() { try { return GetKeyState(0x12) < 0 || GetKeyState(0x5B) < 0 || GetKeyState(0x5C) < 0; } catch { return false; } }

        sealed class Filter : IMessageFilter
        {
            public bool PreFilterMessage(ref Message m)
            {
                try { if (m.Msg == 0x0100) Saw(m.Msg, (Keys)((long)m.WParam & 0xFFFF), AltOrWin()); else Saw(m.Msg, Keys.None); } catch (Exception hid) { Log.Hidden(hid); }
                return false;   // only looks, never eats a message
            }
        }
    }

    abstract class MbControl : Control
    {
        // the focus ring is drawn only when it should be (see FocusRing)
        protected bool Ring => FocusRing.Show(this);
        // false: never takes the focus (buttons on a popup that must not steal it)
        public bool TakesFocus { get => GetStyle(ControlStyles.Selectable); set { SetStyle(ControlStyles.Selectable, value); TabStop = value; } }
        protected float s;
        protected MbControl(float scale)
        {
            s = scale;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected int S(float v) => (int)Math.Round(v * s);
    }

    partial class DarkBox : Panel
    {
        public readonly TextBox Box;
        readonly float s;
        readonly Tween focusT;   // the accent ring fades in when the box gets the caret
        public DarkBox(float scale)
        {
            s = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;

            Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = Theme.Body(10f) };
            focusT = Tween.For(this);
            Box.GotFocus += (o, e) => focusT.To(1, Kit.Focus);
            Box.LostFocus += (o, e) => focusT.To(0, Kit.Focus);
            Ux.Shortcuts(Box);
            var own = Box.Font;
            Box.TextChanged += (o, e) =>
            {
                var f = Ux.For(Box.Text, own);
                if (Box.Font != f) { Box.Font = f; PerformLayout(); }
            };
            Controls.Add(Box);
        }
        int S(float v) => (int)Math.Round(v * s);
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(e.Graphics, this);
            double f = focusT.Value;
            var r = new RectangleF(S(1), S(1), Width - 1 - S(2), Height - 1 - S(2));
            // focused: a soft accent light round the box, then the accent edge
            if (f > 0.01) Theme.Halo(e.Graphics, r, S(8), Theme.Accent, S(2.5f), (int)(110 * f));
            Theme.Fill(e.Graphics, r, Theme.Field, S(8));
            Theme.Stroke(e.Graphics, r, Theme.MixA(Theme.Border, Theme.Accent, f), S(8), Math.Max(1, s) * (float)(1 + 0.5 * f));
        }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Box.Focus(); }
        // the text box keeps its own full height, centred (docking squeezed it and cut off g, y and p)
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Box == null) return;
            // the line as Windows makes it (taller than Font.Height says) stands in the middle, and with it the letters and the caret
            Box.AutoSize = false;
            int line = EditLine.LineHeight(Box.Font), top = Math.Max(S(2), (int)Math.Round((Height - line) / 2.0));
            Box.SetBounds(S(16), top, Math.Max(10, Width - S(32)), Math.Max(line, Math.Min(line + S(3), Height - top - S(2))));
        }
    }

    // DrinkUIKit's press and click feedback, shared by the buttons and switches: hover fades in at 140 ms and out at 240,
    // a press springs in (900, 55) and back (560, 22) held at least 90 ms so a quick click still shows, and a click blooms a
    // soft accent glow for 460 ms
    sealed class KitFeel
    {
        readonly Control c;
        public readonly Tween Hover, Pulse;
        public readonly Spring Press;
        double downAt = -1;
        Timer hold;
        public KitFeel(Control c, Action redraw = null)
        {
            this.c = c;
            // the glow follows these three, and it reaches past the control, so the page round it repaints too
            if (redraw == null) redraw = () => Theme.GlowChanged(c);
            Hover = new Tween(0, redraw); Pulse = new Tween(0, redraw); Press = new Spring(0, redraw);
        }
        public void Enter() => Hover.Hover(true);
        public void Leave() { Hover.Hover(false); Up(); }
        public void Down() { downAt = Anim.Now; Press.To(1, 900, 55); }
        public void Up()
        {
            if (downAt < 0) return;
            double held = Anim.Now - downAt;
            downAt = -1;
            if (held >= 90 || !Anim.Enabled || Anim.NowForTest != null) { Press.To(0, 560, 22); return; }
            if (hold == null) { hold = new Timer(); hold.Tick += (o, e) => { hold.Stop(); Press.To(0, 560, 22); }; }
            hold.Interval = Math.Max(1, (int)(90 - held)); hold.Start();
        }
        // the ripple: linear progress over 460 ms (the kit's Pulse is not shortened by Snappy)
        public void Fire() { Pulse.Snap(0); Pulse.To(1, Kit.RipplePulse / Kit.Scale, x => x); }
        public double RippleNow => Pulse.Running ? Kit.Ripple(Pulse.Value) : 0;
        public double BumpNow => Pulse.Running ? Kit.Bump(Pulse.Value) : 0;
        public void Dispose() { hold?.Dispose(); }

        // the kit's ripple drawn over a shape
        // the kit's ripple: a wash over the shape (here) and a ring of light round it (RippleGlow, painted under the control
        // by the page so it isn't cut at the control's edge)
        public void DrawRipple(Graphics g, RectangleF r, float rad, float scale)
        {
            double k = RippleNow;
            if (k <= 0) return;
            Kit.Fill(g, r, rad, Kit.Alpha(Theme.Accent, .1 * k));
        }
        public void RippleGlow(Graphics g, RectangleF r, float rad, float scale)
        {
            double k = RippleNow;
            if (k > 0) Kit.Halo(g, r, rad, Theme.AccentText, .5 * k, scale);
        }

        // scales what's drawn next about the middle of r (call Restore after)
        public static GraphicsState ScaleAbout(Graphics g, RectangleF r, double k)
        {
            var state = g.Save();
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            g.TranslateTransform(cx, cy); g.ScaleTransform((float)k, (float)k); g.TranslateTransform(-cx, -cy);
            return state;
        }
    }

    // DrinkUIKit's toggle: a 44 x 24 capsule, Track when off and the accent when on (fading 200 ms), a soft accent glow on
    // hover, and an 18 px knob that springs across (520, 30) and stretches 4 px while pressed
    partial class Toggle : MbControl, IGlow
    {
        bool on;
        public event Action Changed;
        public string Hint;
        // 2.2.0: the (i) after the name: what the switch does, in one plain line (shown as a tip after half a second)
        public string Info;
        // in a PageKit row: only the switch (its row carries the name)
        public bool Bare;
        readonly Tween infoT;
        bool infoOver;
        readonly KitFeel feel;
        readonly Tween onT;     // the colour: Track to accent
        readonly Spring knob;   // where the knob is
        public Toggle(string text, float scale) : base(scale)
        {
            Text = text;
            Font = Theme.Word(10f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            Height = S(28);
            feel = new KitFeel(this); onT = Tween.For(this); knob = Spring.For(this); infoT = Tween.For(this);
        }
        const float PillW = 44, PillH = 24, TextAt = 56;
        RectangleF Track => new RectangleF(S(1), Hint != null && !Bare ? S(2) : (Height - S(PillH)) / 2, S(PillW), S(PillH));
        // the kit's hover glow round the capsule: four soft rings, 1.5 px apart, at 30% of the accent
        public Rectangle GlowArea => Rectangle.Round(RectangleF.Inflate(Track, S(8), S(8)));
        public void PaintGlow(Graphics g)
        {
            double h = Enabled ? feel.Hover.Value : 0;
            if (h <= .01) return;
            var r = Track;
            Kit.Halo(g, r, r.Height / 2, Enabled ? Theme.Accent : Theme.Dim, h * .3, s);
        }
        // a change from the code lands at once; a click or a key slides
        public bool On { get => on; set { if (on != value) { on = value; knob.Snap(on ? 1 : 0); onT.Snap(on ? 1 : 0); Invalidate(); } } }
        public double KnobForTest => knob.Value;
        public void FlipForTest() => Flip();
        void Flip() { on = !on; knob.To(on ? 1 : 0, 520, 30); onT.To(on ? 1 : 0, Kit.Toggle); Invalidate(); Changed?.Invoke(); }
        // where the name is drawn (a 50 px row is 75 px at 150%, so it is not at the very top of the row)
        public Rectangle NameRect => new Rectangle(S(TextAt), (int)Track.Y, Width - S(TextAt), S(24));
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); feel.Enter(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); feel.Leave(); SetInfoOver(false); }
        // where the (i) sits: just after the name (or at the right edge when the name is long)
        public Rectangle InfoRect
        {
            get
            {
                if (string.IsNullOrEmpty(Info) || Bare) return Rectangle.Empty;
                int tw = Ux.Wide(Text ?? "", Font);
                int d = S(18), x = Math.Min(S(TextAt) + tw + S(8), Math.Max(S(TextAt), Width - d - S(4)));
                float top = Hint != null ? S(2) : (Height - S(PillH)) / 2;
                return new Rectangle(x, (int)(top + (S(PillH) - d) / 2f), d, d);
            }
        }
        void SetInfoOver(bool over)
        {
            if (over == infoOver) return;
            infoOver = over;
            infoT.Hover(over);
            if (over) InfoTip.Hover(this, InfoRect, Info, s); else InfoTip.Leave(this);
        }
        public void ClickForTest() => OnClick(EventArgs.Empty);
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetInfoOver(!Bare && !string.IsNullOrEmpty(Info) && InfoRect.Contains(e.Location)); Drag(e); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) SetInfoOver(false); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left && Enabled && !infoOver) feel.Down(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); feel.Up(); Dragged(); dragX = -1; }

        // the height the name plus the whole wrapped hint needs at a width (a narrow or zoomed window wraps the hint)
        public int NeededHeight(int width)
        {
            if (Hint == null) return S(28);
            using (var f = Theme.Body(8.75f))
            {
                int h = TextRenderer.MeasureText(Hint, f, new Size(Math.Max(1, width - S(TextAt)), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                return S(26) + h + S(6);
            }
        }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); if (!Enabled) return; if (Dragged()) return; if (infoOver) { InfoTip.ShowNow(); return; } Flip(); }   // a click on the (i) shows its tip, it never flips the switch
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { Flip(); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) { feel.Dispose(); InfoTip.Leave(this); } base.Dispose(disposing); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var r = Track;
            float rad = r.Height / 2;
            double h = Enabled ? feel.Hover.Value : 0, onV = Ease.Clamp01(onT.Value), at = knob.Value;
            double press = Math.Max(0, Math.Min(1, feel.Press.Value));
            Color accent = Enabled ? Theme.Accent : Theme.Dim;
            Kit.Fill(g, r, rad, Kit.Mix(Kit.Mix(Theme.Track, accent, .35 * h), accent, onV));
            if (Ring) Kit.Stroke(g, RectangleF.Inflate(r, -S(1), -S(1)), rad - S(1), Theme.Text, Math.Max(1, s));
            float stretch = (float)(S(4) * press);
            var knobC = Kit.Mix(Color.White, Kit.Rgb(0x161616), onV);
            var disc = new RectangleF((float)(r.X + S(3) + at * (S(20) - stretch)), r.Y + S(3), S(18) + stretch, S(18));
            Kit.Fill(g, disc, disc.Height / 2, knobC);
            if (Bare) return;
            var tr = NameRect;
            Ux.Text(g, Text, Font, tr, Enabled ? ForeColor : Theme.Dim, Ux.L);
            if (!string.IsNullOrEmpty(Info)) InfoMark.Draw(g, InfoRect, infoT.Value, s);
            if (Hint != null)
                using (var f = Theme.Body(8.75f))
                    Ux.Text(g, Hint, f, new Rectangle(S(TextAt), tr.Bottom, Width - S(TextAt), Height - tr.Bottom), Theme.Dim,
                        TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    // DrinkUIKit's button (Capsule shape, Flat look): Primary is the kit's accent button, a ForeColor of Theme.Red makes the
    // danger button, the rest are normal. It shrinks 5.5% while pressed, bumps 2.4% as the click's glow blooms, and the fill
    // and edge take the accent on hover.
    partial class FlatBtn : MbControl, IGlow
    {
        public bool Primary;
        public bool Bare;   // words alone, no fill or outline
        public bool Chip;   // one of a row of filters: Primary marks the one that is on, and on glass it wears the drop a Segmented does
        public string Glyph;   // an icon: alone it makes a round button, before words it stands at their left
        public bool Paired;    // the icon and the words stand in the middle together, however wide the button is
        float PairLeft(RectangleF r) => r.X + Math.Max(S(6), (r.Width - S(24) - Ux.Wide(Text, Font)) / 2f);
        // as wide as a round icon button of this height needs to be, with its words if it has any
        public int GlyphWidth => Text.Length == 0 ? Height + S(2) : Ux.Wide(Text, Font) + S(46);
        void DrawGlyph(Graphics g, RectangleF r, Color c) => Icons.Draw(g, Glyph, Text.Length == 0 ? r : new RectangleF(Paired ? PairLeft(r) - S(2) : r.X + S(9), r.Y, S(20), r.Height), c, S(17));
        public bool Drop;   // a list opens under it: a small arrow after its words, or alone in the middle
        // while files are dragged: 1 it can take them, 2 it can't, 3 they are over it
        int offer;
        public int Offer { get => offer; set { if (offer == value) return; offer = value; Invalidate(); } }
        // room left round the capsule so the kit's glow (halo and ripple ring) shows instead of being cut at the edge
        public int GlowRoom;
        readonly KitFeel feel;
        readonly Font own;
        public FlatBtn(string text, float scale, bool primary = false) : base(scale)
        {
            Text = text;
            Primary = primary;
            Font = own = primary ? Theme.UiSemi(10f) : Theme.Word(10f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            Size = new Size(S(120), S(32));
            feel = new KitFeel(this);
        }
        public double HoverForTest => feel.Hover.Value;
        public double PressForTest => feel.Press.Value;
        public void PerformClickForTest() { if (Enabled) OnClick(EventArgs.Empty); }
        // the click bump grows the capsule 2.4%: leave that much room inside the box, or the grown capsule is cut flat at the
        // control's edge (the chopped edge Pingo saw on View: Details, Dec 17)
        // how far the capsule stands inside its box: a button that must line up with a card or a switch moves out by this much
        public int Inset => GlowRoom + BumpRoom(Width - 2 * GlowRoom);
        public static int BumpRoom(int w) => (int)Math.Ceiling(.012 * w) + 1;
        RectangleF Shape { get { int gx = GlowRoom + BumpRoom(Width - 2 * GlowRoom), gy = GlowRoom + 1; return new RectangleF(gx + 0.5f, gy + 0.5f, Width - 2 * gx - 1.5f, Height - 2 * gy - 1.5f); } }
        public RectangleF ShapeForTest => Shape;
        public bool CutForTest => Text.Length > 1 && Ux.Wide(Text, Font) > WordsIn(Shape).Width + 1;
        double Grow => 1 - .055 * feel.Press.Value + .024 * feel.BumpNow;
        // the kit's glows: the primary's hover halo (45% of the accent) and the click's ring of light, round the capsule
        // and scaled with it, painted under the button by whatever is behind it so they spill past its edge
        public Rectangle GlowArea => Rectangle.Inflate(new Rectangle(0, 0, Width, Height), S(9), S(9));
        public void PaintGlow(Graphics g)
        {
            if (!Enabled) return;
            double h = feel.Hover.Value;
            bool halo = Primary && h > .01, ring = feel.RippleNow > 0;
            if (!halo && !ring) return;
            var r = Shape;
            float rad = r.Height / 2;
            var state = KitFeel.ScaleAbout(g, r, Grow);
            if (halo) Kit.Halo(g, r, rad, Theme.Accent, h * .45, s);
            feel.RippleGlow(g, r, rad, s);
            g.Restore(state);
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); feel.Enter(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); feel.Leave(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; feel.Down(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); feel.Up(); }
        protected override void OnClick(EventArgs e) { if (Enabled) feel.Fire(); base.OnClick(e); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) OnClick(EventArgs.Empty); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if (!Enabled) { feel.Hover.Snap(0); feel.Press.Snap(0); } Invalidate(); }
        // the font made for this button goes with it (a Control doesn't dispose its Font); one put on it later is the caller's
        protected override void Dispose(bool disposing) { if (disposing) feel.Dispose(); base.Dispose(disposing); if (disposing) own.Dispose(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            double h = feel.Hover.Value, press = feel.Press.Value;
            var r = Shape;
            float rad = r.Height / 2;   // Capsule
            var state = KitFeel.ScaleAbout(g, r, Grow);
            bool danger = !Primary && ForeColor.ToArgb() == Theme.Red.ToArgb();
            Color fill, edge, fg;
            var accent = Theme.Accent;
            if (!Enabled) { fill = Color.Transparent; edge = Theme.Border; fg = Theme.Sub; }
            else if (Primary) { fill = Kit.Mix(accent, Color.White, .14 * h); edge = Color.Transparent; fg = Kit.Ink(accent); }
            else if (danger) { fg = Theme.Red; fill = Kit.Mix(Theme.Inner, Theme.Red, .18 * h); edge = Kit.Mix(Theme.Border, Theme.Red, .6 * h); }
            else { fill = Kit.Mix(Theme.Inner, accent, .14 * h); edge = Kit.Mix(Theme.Border, accent, .65 * h); fg = Theme.Text; }
            if (Enabled) fill = Kit.Mix(fill, Color.Black, .1 * Math.Max(0, press));
            if (Bare && Enabled) { fill = edge = Color.Transparent; fg = Kit.Mix(Theme.Sub, Theme.Text, h); }
            if (offer == 1) edge = accent;
            else if (offer == 2) { fill = Color.Transparent; edge = Theme.Border; fg = Kit.Alpha(Theme.Sub, .5); }
            else if (offer == 3) { fill = accent; edge = Color.Transparent; fg = Kit.Ink(accent); }
            Kit.Fill(g, r, rad, fill);
            Kit.Stroke(g, r, rad, edge);
            if (Ring && Enabled) Kit.Stroke(g, RectangleF.Inflate(r, -S(2), -S(2)), rad - S(2), Primary ? Kit.Alpha(fg, .6) : Theme.Sub, Math.Max(1, s));
            // a lone + or - is drawn, not typed (the kit's Symbol: 13 px bars, 2 px, round ends), so it sits in the exact middle
            if (Text == "+" || Text == "\u2212" || Text == "-") Symbol(g, r, Text == "+", fg);
            else if (Text == "\u2026") for (int i = -1; i < 2; i++) Kit.Dot(g, fg, r.X + r.Width / 2 + i * S(6) - 1.6f * s, r.Y + r.Height / 2 - 1.6f * s, 3.2f * s, 3.2f * s);   // three dots on the middle line
            else if (Text == "\u00D7" && Icons.Has("\uE711")) Icons.Draw(g, "\uE711", r, fg, Math.Max(S(12), Math.Min(Width, Height) * 0.36f));
            else Kit.Label(g, Text, Font, WordsIn(r), fg, Ux.C | TextFormatFlags.EndEllipsis);
            if (Glyph != null) DrawGlyph(g, r, fg);
            if (Drop) Icons.Draw(g, "\uE70D", ArrowIn(r), fg, S(14));
            feel.DrawRipple(g, r, rad, s);
            g.Restore(state);
        }

        RectangleF WordsIn(RectangleF r) => Paired && Glyph != null && Text.Length > 0 ? new RectangleF(PairLeft(r) + S(22), r.Y, Ux.Wide(Text, Font) + S(4), r.Height) : Glyph != null ? new RectangleF(r.X + S(30), r.Y, Math.Max(1, r.Width - S(Drop ? 54 : 38)), r.Height) : Drop && Text.Length > 0 ? new RectangleF(r.X + S(8), r.Y, r.Width - S(28), r.Height) : new RectangleF(r.X + S(6), r.Y, r.Width - S(12), r.Height);
        RectangleF ArrowIn(RectangleF r) => Text.Length > 0 ? new RectangleF(r.Right - S(24), r.Y, S(16), r.Height) : r;

        void Symbol(Graphics g, RectangleF r, bool plus, Color c)
        {
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, arm = S(6.5f);
            using (var pen = new Pen(c, Math.Max(1.5f, 2 * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, cx - arm, cy, cx + arm, cy);
                if (plus) g.DrawLine(pen, cx, cy - arm, cx, cy + arm);
            }
        }
    }

    // DrinkUIKit's segmented picker: a 34 high capsule (Card, Border outline) with a pill (Inner tinted with the accent, an
    // accent outline at 40%) that glides 260 ms to the pick. Each part is as wide as its words plus 26; a hovered part takes
    // the accent at 15% and a pressed one shrinks 8%.
    partial class Segmented : MbControl
    {
        public readonly string[] Items;
        int index, hover = -1, down = -1;
        public event Action<int> Picked;
        readonly Tween[] hoverT;
        readonly Spring[] pressT;
        readonly Tween[] pulseT;
        readonly Tween slide;   // where the pill is, in parts (fractions glide between their places)
        public Segmented(float scale, params string[] items) : base(scale)
        {
            Items = items;
            Font = Theme.Word(9.9f);   // the kit's 12 px
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            int w = S(8);
            foreach (var it in items) w += Ux.Wide(it, Font) + S(26);
            Size = new Size(Math.Max(w, S(96) * items.Length / 2), S(36));
            slide = Tween.For(this);
            hoverT = new Tween[items.Length]; pressT = new Spring[items.Length]; pulseT = new Tween[items.Length];
            for (int i = 0; i < items.Length; i++) { hoverT[i] = Tween.For(this); pressT[i] = Spring.For(this); pulseT[i] = Tween.For(this); }
        }
        public double SlideForTest => slide.Value;
        // the least width its words fit in (a squeezed window: the parts give up their padding before a word is cut)
        public int SqueezedWidth { get { int w = S(8); foreach (var it in Items) w += Ux.Wide(it, Font) + S(14); return w; } }
        public int SnugWidth { get { int w = S(8); foreach (var it in Items) w += Ux.Wide(it, Font) + S(26); return w; } }
        public int Index { get => index; set { value = Math.Max(0, Math.Min(Items.Length - 1, value)); if (index != value) { index = value; slide.Snap(value); Invalidate(); } } }

        // each part's width: its words plus 26, scaled to the control's width
        float[] Widths()
        {
            var w = new float[Items.Length];
            float total = 0;
            for (int i = 0; i < Items.Length; i++) { w[i] = Ux.Wide(Items[i], Font) + S(26); total += w[i]; }
            float room = Math.Max(1, Width - S(8)), f = total > 0 ? room / total : 1;
            for (int i = 0; i < w.Length; i++) w[i] *= f;
            return w;
        }
        RectangleF Part(int i, float[] w = null)
        {
            w = w ?? Widths();
            float x = S(4);
            for (int k = 0; k < i; k++) x += w[k];
            return new RectangleF(x, (Height - S(26)) / 2f, w[i], S(26));
        }
        Rectangle Cell(int i) => Rectangle.Round(Part(i));
        int Hit(Point p) { var w = Widths(); for (int i = 0; i < Items.Length; i++) if (Part(i, w).Contains(p)) return i; return -1; }
        public void Pick(int i)
        {
            if (i < 0 || i >= Items.Length || i == index) return;
            index = i; slide.To(i, Kit.Slide); Invalidate();
            Picked?.Invoke(i);
        }
        void SetHover(int h)
        {
            if (h == hover) return;
            if (hover >= 0) hoverT[hover].Hover(false);
            hover = h;
            if (h >= 0) hoverT[h].Hover(true);
            Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(Hit(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(-1); if (down >= 0) { pressT[down].To(0, 560, 22); down = -1; } }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; down = Hit(e.Location); if (down >= 0) pressT[down].To(1, 900, 55); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e); Focus();
            if (down >= 0) { pressT[down].To(0, 560, 22); down = -1; }
            if (e.Button == MouseButtons.Left)
            {
                int hit = Hit(e.Location);
                // the kit's click bump on the picked item: 3% over the 460 ms pulse
                if (hit >= 0 && Anim.Enabled) { pulseT[hit].Snap(0); pulseT[hit].To(1, Kit.RipplePulse / Kit.Scale, x => x); }
                Pick(hit);
            }
        }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) { Pick(index - 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { Pick(index + 1); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var all = new RectangleF(0.5f, (Height - S(34)) / 2f + 0.5f, Width - 1.5f, S(34) - 1);
            float rad = all.Height / 2, inner = S(13);
            Kit.Fill(g, all, rad, Theme.P.GCard);
            Kit.Stroke(g, all, rad, Ring ? Theme.Sub : Theme.Border, Math.Max(1, s));
            var w = Widths();
            // the pill sits between its two nearest parts while it glides
            double v = Math.Max(0, Math.Min(Items.Length - 1, slide.Value));
            int lo = (int)Math.Floor(v), hi = Math.Min(Items.Length - 1, lo + 1);
            double f = v - lo;
            RectangleF a = Part(lo, w), b = Part(hi, w);
            var pill = new RectangleF((float)Ease.Lerp(a.X, b.X, f), a.Y, (float)Ease.Lerp(a.Width, b.Width, f), a.Height);
            Kit.Fill(g, pill, inner, Kit.Mix(Theme.Inner, Theme.Accent, .24));
            Kit.Stroke(g, pill, inner, Kit.Alpha(Theme.Accent, .4), Math.Max(1, s));
            for (int i = 0; i < Items.Length; i++)
            {
                var r = Part(i, w);
                double h = hoverT[i].Value, press = Math.Max(0, pressT[i].Value);
                var state = KitFeel.ScaleAbout(g, r, 1 - .08 * press + .03 * (pulseT[i].Running ? Kit.Bump(pulseT[i].Value) : 0));
                if (i != index && h > 0) Kit.Fill(g, r, inner, Kit.Alpha(Theme.Accent, .15 * h));
                Kit.Label(g, Items[i], Font, r, Kit.Mix(i == index ? Theme.Text : Theme.Sub, Theme.Text, h), Ux.C);
                g.Restore(state);
            }
        }
    }

}

namespace Refill
{
    // A repeating tick for a glide, on the one clock that follows the screen's refresh (a plain timer where there is none).
    sealed class Ticker : IAnimated, IDisposable
    {
        readonly Timer timer = new Timer();
        bool on; double last;
        public event EventHandler Tick;
        public int Interval { set => timer.Interval = value; }
        public float Dt { get; private set; } = .01f;
        public Ticker() { timer.Tick += (o, e) => { Dt = .01f; Tick?.Invoke(this, e); }; }
        public bool Enabled => on || timer.Enabled;
        public void Start()
        {
            if (Enabled) return;
            if (Anim.OnScreenClock) { on = true; last = Anim.Now; Anim.Start(this); } else timer.Start();
        }
        public void Stop() { on = false; timer.Stop(); }
        bool IAnimated.Step(double now)
        {
            if (!on) return true;
            Dt = (float)Math.Max(.001, (now - last) / 1000); last = now;
            try { Tick?.Invoke(this, EventArgs.Empty); } catch (Exception ex) { Log.Crash(ex); on = false; }
            return !on;
        }
        void IAnimated.Finish() => on = false;
        public void Dispose() { Stop(); timer.Dispose(); }
    }

    // Smooth scrolling for the owner-drawn lists: the wheel moves a target, the view eases toward it at ~60 fps.
    // Uses the real wheel delta, so touchpads scroll by the pixel instead of a whole step.
    sealed class SmoothScroller : IDisposable
    {
        readonly Control owner;
        readonly Ticker timer = new Ticker { Interval = 10 };
        readonly Func<int> max;
        float pos, target, speed;
        // one scroll for both looks: a spring without overshoot (15 a second); true once it has arrived
        public static bool Glide(ref float at, ref float speed, float to, float dt)
        {
            for (float left = Math.Min(dt, .034f); left > 0; left -= .004f)
            {
                float h = Math.Min(left, .004f);
                speed += (225 * (to - at) - 30 * speed) * h; at += speed * h;
            }
            if (Math.Abs(to - at) > .4f || Math.Abs(speed) > 12) return false;
            at = to; speed = 0;
            return true;
        }

        public SmoothScroller(Control c, Func<int> maxScroll)
        {
            owner = c;
            max = maxScroll;
            timer.Tick += (o, e) => Step();
            show = new Tween(1, () => { if (!owner.IsDisposed) owner.Invalidate(); });
            rest.Tick += (o, e) => { rest.Stop(); if (!barHover && !drag) show.To(0.4, 450); };
        }
        readonly Tween show;
        readonly Timer rest = new Timer { Interval = 1200 };
        public double ShowForTest => show.Value;
        void Wake() { show.To(1, 120); rest.Stop(); if (Anim.Enabled) rest.Start(); }

        public int Value => (int)Math.Round(pos);

        public float Going => target;   // where the glide ends

        float Clamp(float v) => Math.Max(0, Math.Min(Math.Max(0, max()), v));

        // true = it goes somewhere (false at the end)
        public bool Wheel(int delta, float pixelsPerNotch)
        {
            float had = target;
            if (Math.Abs(delta) < 120 || !Ux.Smooth)
            {
                // touchpad: tiny steps that already arrive smoothly, so follow them 1:1 (a glide only lags)
                timer.Stop();
                target = pos = Clamp(pos - delta * pixelsPerNotch / 120f);
                owner.Invalidate();
                owner.Update();
                return target != had;
            }
            target = Clamp(target - delta * pixelsPerNotch / 120f);   // the next notch pushes the same glide on, it doesn't start a new one
            if (!timer.Enabled) speed = 0;
            timer.Start(); Wake();
            return target != had;
        }

        // ---- scroll bar: drawn by the owner via DrawBar, dragged or clicked through the Mouse* calls
        public Func<float, int> S = v => (int)Math.Round(v);
        public Func<int> Top = () => 0;   // room taken by controls floating over the top: the bar runs below them, never behind
        public Func<int> Foot = () => 0;  // the same at the bottom (a line of text under the rows)
        bool drag, barHover;
        int grab;
        public bool Dragging => drag;
        int ContentH => Math.Max(0, max()) + owner.Height;
        bool HasBar => max() > 0;
        int Track => Math.Max(1, owner.Height - Top() - Foot());
        Rectangle Zone => new Rectangle(owner.Width - S(12), Top(), S(12), Track);

        Rectangle Thumb()
        {
            int h = Track, th = Math.Max(S(30), (int)((long)h * owner.Height / Math.Max(1, ContentH)));
            int ty = Top() + (int)((long)(h - th) * Value / Math.Max(1, max()));
            return new Rectangle(owner.Width - S(12), ty, S(12), th);
        }

        public void DrawBar(Graphics g)
        {
            if (!HasBar) return;
            var t = Thumb();
            if (Bar(g, new RectangleF(owner.Width - S(3), t.Y + S(2), 0, t.Height - S(4)), drag || barHover, show.Value, S(1))) return;
            bool big = drag || barHover;   // a little wider under the mouse, like Windows 11
            int w = big ? S(6) : S(3);
            double a = Anim.Enabled ? Ease.Clamp01(show.Value) : 1;   // faint while nothing scrolls
            Theme.Fill(g, new Rectangle(owner.Width - S(2) - w, t.Y, w, t.Height), Ease.Mix(owner.BackColor, big ? Theme.Sub : Theme.Border, a), w / 2f);
        }

        // the glass look's thumb: white at 59%, a little wider under the mouse
        public static bool Bar(Graphics g, RectangleF at, bool big, double show, float unit)
        {
            var p = GlassPen.Of(g);
            if (p == null) return false;
            float w = unit * (3 + 3 * p.Glide(900, big ? 1 : 0, 26, 1));
            p.Fill(new RectangleF(at.X - w, at.Y, w, at.Height), w / 2, Kit.Alpha(Color.White, .59 * Ease.Clamp01(show)));
            return true;
        }

        void DragTo(int y)
        {
            var t = Thumb();
            float f = Math.Max(0, Math.Min(1, (y - Top() - grab) / (float)Math.Max(1, Track - t.Height)));
            timer.Stop();
            target = pos = Clamp(f * max());
            owner.Invalidate();
            owner.Update();
        }

        // true = the scroll bar took the event
        public bool MouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !HasBar || !Zone.Contains(e.Location)) return false;
            var t = Thumb();
            grab = t.Contains(e.Location) ? e.Y - t.Y : t.Height / 2;   // a click on the track centres the thumb there
            drag = true;
            owner.Capture = true;
            DragTo(e.Y);
            return true;
        }

        public bool MouseMove(MouseEventArgs e)
        {
            if (drag) { DragTo(e.Y); return true; }
            bool on = HasBar && Zone.Contains(e.Location);
            if (on != barHover) { barHover = on; Wake(); owner.Invalidate(); }
            return on;
        }

        public bool MouseUp(MouseEventArgs e)
        {
            if (!drag) return false;
            drag = false;
            owner.Capture = false;
            barHover = HasBar && Zone.Contains(e.Location);
            owner.Invalidate();
            return true;
        }

        public void Leave() { if (barHover && !drag) { barHover = false; owner.Invalidate(); } }
        public void CaptureLost() { if (drag && !owner.Capture) { drag = false; owner.Invalidate(); } }

        // keep inside the content after a resize or a list change
        public void Fit()
        {
            float t = Clamp(target), p = Clamp(pos);
            if (t != target || p != pos) { target = t; pos = p; owner.Invalidate(); }
        }

        public void JumpTo(int v) { target = pos = Clamp(v); timer.Stop(); owner.Invalidate(); }
        public void GlideTo(int v)
        {
            if (!Ux.Smooth || !Anim.Enabled) { JumpTo(v); return; }
            target = Clamp(v); if (!timer.Enabled) speed = 0;
            timer.Start(); Wake();
        }

        void Step()
        {
            Wake();
            int was = Value;
            if (Glide(ref pos, ref speed, target, timer.Dt)) timer.Stop();
            if (Value == was) return;
            owner.Invalidate();
            if (!GlassUi.On) owner.Update();
        }

        public void Dispose() { timer.Dispose(); rest.Dispose(); }
    }

    // A slim overlay scroll bar for a scrolling page (Folders, Settings). The page keeps its own Windows scroll bar, so the
    // keyboard, Tab into view and everything else still scroll it, but that bar sits just past the page's edge, under this
    // control, so it never shows. This draws a thin rounded thumb pinned to the window's edge, drags it, and glides the wheel.
    sealed class OverlayScroll : Control
    {
        readonly ScrollableControl page;
        readonly float s;
        readonly Hook hook;
        readonly Ticker timer = new Ticker { Interval = 10 };
        Rectangle content;
        int lastValue = -1, grab;
        bool lastVisible, drag, hover, placing;
        int retries;
        float target, pos, speed;
        int S(float v) => (int)Math.Round(v * s);
        // the thumb is full strength while it moves or is under the mouse, then fades to a faint line after a moment
        const double Rested = 0.4;
        readonly Tween show;
        readonly Timer rest = new Timer { Interval = 1200 };
        public double ShowForTest => show.Value;
        void Wake() { show.To(1, 120); rest.Stop(); if (Anim.Enabled) rest.Start(); }

        public OverlayScroll(ScrollableControl page, float scale)
        {
            this.page = page; s = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            Visible = false;
            timer.Tick += (o, e) => Step();
            show = Tween.For(this, 1);
            rest.Tick += (o, e) => { rest.Stop(); if (!hover && !drag) show.To(Rested, 450); };
            hook = new Hook(this);
            if (page.IsHandleCreated) hook.AssignHandle(page.Handle);
            page.HandleCreated += (o, e) => { hook.ReleaseHandle(); hook.AssignHandle(page.Handle); };
            page.HandleDestroyed += (o, e) => hook.ReleaseHandle();
            page.VisibleChanged += (o, e) => Sync();
            page.Layout += (o, e) => { if (!placing) BeginInvokeSafe(Sync); };
            page.Paint += (o, e) => Check();   // a scroll from the code (Tab into view, a test) repaints the page
        }

        static int NativeW => SystemInformation.VerticalScrollBarWidth;
        int Max => Math.Max(0, page.DisplayRectangle.Height - page.ClientSize.Height);
        int Value => -page.AutoScrollPosition.Y;
        public bool CanWheel => Max > 0;
        public int MaxForTest => Max;
        public int ValueForTest => Value;
        public int ShownForTest => lastValue;
        public static int FailNextForTest;   // tests: the next N shows of a bar fail the way a missing window handle does
        public static int SyncsForTest, StopForTest = int.MaxValue;   // tests: how often the bars were placed, and where a page that never settles is stopped

        void BeginInvokeSafe(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); else a(); } catch (Exception hid) { Log.Hidden(hid); } }

        // the page's spot in the window; the page is made wider by the hidden bar while it has one
        public void Place(Rectangle c)
        {
            content = c;
            Sync();
        }

        public void Sync()
        {
            if (IsDisposed || content.Width <= 0 || ++SyncsForTest > StopForTest) return;
            bool vis = page.Visible && page.VerticalScroll.Visible;
            placing = true;
            try
            {
                // at most: the new size, then the width its bar needs there. Whatever a page does with its new size, this ends
                for (int pass = 0; pass < 3; pass++)
                {
                    vis = page.Visible && page.VerticalScroll.Visible;
                    if (vis) Bar(true);    // over the native bar's place before the page reaches there
                    if (!Room()) break;
                }
                vis = page.Visible && page.VerticalScroll.Visible;
                Bar(vis);
            }
            finally { placing = false; }
            if (vis != lastVisible || Value != lastValue) { if (Value != lastValue && vis) Wake(); lastVisible = vis; lastValue = Value; Invalidate(); }
        }

        // a page that fills the height it is given: told the new height before the page is laid out in it, so it never
        // stands there too tall for a moment (which brought the scroll bar in and out at every step of a resize)
        public Action<int> Fit;

        // the page's size and what fits itself to it, laid out once. True when it changed
        bool Room()
        {
            var want = new Rectangle(content.X, content.Y, content.Width + (page.VerticalScroll.Visible ? NativeW : 0), content.Height);
            var was = page.Bounds;
            page.SuspendLayout();
            try
            {
                try { Fit?.Invoke(content.Height); } catch (Exception ex) { Log.Crash(ex); }
                if (page.Bounds != want) page.Bounds = want;
                // a resize made too deep inside other resizes (the window going from narrow to wide) leaves Windows and
                // WinForms disagreeing about the size, and the same bounds again change nothing: nudge it by a pixel first
                if (page.Bounds != want) { page.Bounds = new Rectangle(want.X, want.Y, Math.Max(1, want.Width - 1), want.Height); page.Bounds = want; }
            }
            finally { page.ResumeLayout(true); }
            return page.Bounds != was;
        }

        void Bar(bool vis)
        {
                var parent = page.Parent;
                int edge = parent != null ? parent.ClientSize.Width : content.Right + NativeW;
                int x = Math.Min(content.Right, edge - NativeW);
                var mine = new Rectangle(x, content.Y, edge - x, content.Height);
                if (Parent != parent && parent != null) { parent.Controls.Add(this); }
                if (Bounds != mine) Bounds = mine;
                if (Visible != vis)
                {
                    // creating the bar's window can fail while its parent is being torn down or built again (a window handle that
                    // is not there yet): never throw out of a message; try again a moment later
                    try { if (FailNextForTest > 0) { FailNextForTest--; throw new System.ComponentModel.Win32Exception(1407, "Error creating window handle."); } Visible = vis; retries = 0; }
                    catch (System.ComponentModel.Win32Exception) { if (retries++ < 5) BeginInvokeSafe(Sync); }
                    catch (InvalidOperationException) { if (retries++ < 5) BeginInvokeSafe(Sync); }
                }
                if (vis && parent != null)
                {
                    // just above its own page, and under anything that covers the page (the image viewer)
                    int pi = parent.Controls.GetChildIndex(page), mi = parent.Controls.GetChildIndex(this);
                    if (mi > pi) parent.Controls.SetChildIndex(this, pi);
                }
        }

        // (not from inside Sync: placing the page raises the message that brings us here, which went round until the stack ran out)
        void Check() { if (!placing && (Value != lastValue || page.VerticalScroll.Visible != lastVisible)) Sync(); }

        Rectangle Thumb()
        {
            int h = Height, all = Math.Max(1, page.DisplayRectangle.Height);
            int th = Math.Max(S(32), (int)((long)h * page.ClientSize.Height / all));
            int ty = (int)((long)(h - th) * Value / Math.Max(1, Max));
            return new Rectangle(Width - S(12), ty, S(12), th);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            if (Max <= 0) return;
            var t = Thumb();
            if (SmoothScroller.Bar(g, new RectangleF(Width - S(3), t.Y + S(2), 0, t.Height - S(4)), drag || hover, show.Value, S(1))) return;
            bool big = drag || hover;
            int w = big ? S(6) : S(3);
            Color c = big ? Theme.Sub : Theme.Track;
            double a = Anim.Enabled ? Ease.Clamp01(show.Value) : 1;
            Theme.Fill(g, new Rectangle(Width - S(3) - w, t.Y + S(2), w, t.Height - S(4)), Color.FromArgb((int)Math.Round(Math.Max((int)c.A, 140) * a), c), w / 2f);
        }

        void ScrollTo(int y)
        {
            y = Math.Max(0, Math.Min(Max, y));
            // Windows copies what stays in view and only the strip that comes in is painted. What still waited to be painted
            // would be copied half-done (the smeared, repeated text of 2.0.3), so that is painted first
            if (!GlassUi.On && y != Value) PaintNow();
            int was = Value;
            page.AutoScrollPosition = new Point(-page.AutoScrollPosition.X, y);
            if (Value != was && !GlassUi.On) PaintNow();
            lastValue = Value;
            Wake();
            Invalidate(); if (!GlassUi.On) Update();
        }

        // everything on the page that waits to be painted, the rows too (Update leaves out the controls inside)
        void PaintNow() { if (page.IsHandleCreated) { if (Anim.OnScreenClock) RedrawWindow(page.Handle, IntPtr.Zero, IntPtr.Zero, 0x0180); else { page.Invalidate(true); page.Update(); } } }   // RDW_UPDATENOW | RDW_ALLCHILDREN
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr rgn, uint flags);

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || Max <= 0) return;
            var t = Thumb();
            grab = t.Contains(e.Location) ? e.Y - t.Y : t.Height / 2;
            drag = true; Capture = true; timer.Stop();
            DragTo(e.Y);
        }
        void DragTo(int y)
        {
            var t = Thumb();
            float f = Math.Max(0, Math.Min(1, (y - grab) / (float)Math.Max(1, Height - t.Height)));
            ScrollTo((int)Math.Round(f * Max));
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag) { DragTo(e.Y); return; }
            if (!hover) { hover = true; Wake(); Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (drag) { drag = false; Capture = false; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover && !drag) { hover = false; Wake(); Invalidate(); } }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Wheel(e.Delta); }

        // there, the way a wheel notch gets there
        public void GlideTo(int y)
        {
            target = Math.Max(0, Math.Min(Max, y));
            if (!Ux.Smooth) { timer.Stop(); ScrollTo((int)Math.Round(target)); return; }
            if (!timer.Enabled) { pos = Value; speed = 0; }
            timer.Start();
        }

        // one notch moves about three lines; a mouse glides there, a touchpad (small steps) follows exactly
        public void Wheel(int delta)
        {
            if (Max <= 0) return;
            float px = S(64) * delta / 120f;
            if (!Ux.Smooth || Math.Abs(delta) < 120) { target = Math.Max(0, Math.Min(Max, (timer.Enabled ? target : Value) - px)); timer.Stop(); ScrollTo((int)Math.Round(target)); return; }
            target = Math.Max(0, Math.Min(Max, (timer.Enabled ? target : Value) - px));
            if (!timer.Enabled) { pos = Value; speed = 0; }
            timer.Start();
        }

        void Step()
        {
            if (SmoothScroller.Glide(ref pos, ref speed, target, timer.Dt)) timer.Stop();
            ScrollTo((int)Math.Round(pos));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); rest.Dispose(); try { hook.ReleaseHandle(); } catch (Exception hid) { Log.Hidden(hid); } }
            base.Dispose(disposing);
        }

        // watches the page: takes its wheel, and repaints the thumb whenever anything else scrolled it
        sealed class Hook : NativeWindow
        {
            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct Edges { public int Left, Top, Right, Bottom; }
            readonly OverlayScroll o;
            public Hook(OverlayScroll owner) { o = owner; }
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x020A && o.Max > 0 && (Control.ModifierKeys & Keys.Control) == 0)   // WM_MOUSEWHEEL (Ctrl + wheel is zoom)
                {
                    o.Wheel((short)((long)m.WParam >> 16 & 0xFFFF));
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (m.Msg == 0x0083 && m.LParam != IntPtr.Zero && o.content.Width > 0)   // WM_NCCALCSIZE
                {
                    // the page's own area is always the spot it was given. The native bar comes and goes in the middle of a
                    // layout, before Sync can move it out of sight: it must neither show there nor change the width again
                    var r = (Edges)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(Edges));
                    base.WndProc(ref m);
                    r.Right = Math.Min(r.Right, r.Left + o.content.Width);
                    System.Runtime.InteropServices.Marshal.StructureToPtr(r, m.LParam, false);
                    return;
                }
                base.WndProc(ref m);
                if (m.Msg == 0x0115 && !o.IsDisposed && !GlassUi.On) o.page.Invalidate(true);   // WM_VSCROLL (keyboard, Tab into view): same clean repaint
                if (!o.IsDisposed) o.Check();
            }
        }
    }
}
