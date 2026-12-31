using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace Refill
{
    // Where someone is in Setup. It lives outside the controls: a new theme or text size builds every page again, Setup too.
    sealed class SetupRun
    {
        public static readonly string[] Keys = { "sorting", "downloads", "popups", "more", "look" };
        public const string Extension = "extension";
        public const int Welcome = 0, Look = 5, Ready = 6;
        public static string Name(string key) => key == Extension ? "Browser extension" : new[] { "Sorting", "Downloads", "Popups", "More features", "Look" }[Array.IndexOf(Keys, key)];
        public static string Glyph(string key) => key == Extension ? "\uF722" : new[] { "\uE8B7", "\uE896", "\uF721", "\uE8AB", "\uE790" }[Array.IndexOf(Keys, key)];

        public SetupChoices C;
        public int Step;                     // 0 Welcome, 1 to 5 the screens, 6 Ready
        public string One;                   // one screen opened from Manage: Save and Cancel, no steps
        public bool Again, Quick, FromReady; // Again: run again by someone who is set up
        public readonly HashSet<string> Skipped = new HashSet<string>(), Passed = new HashSet<string>();
        public float Scroll;                 // how far down the screen was, unscaled, for when it is built again
        public int Popup;                    // the popup the small screen is about
        public bool? Same;                   // one place for all popups; null: as the settings say
        public bool Debrid;                  // the key box is open
        public string Page => One ?? (Step >= 1 && Step <= Keys.Length ? Keys[Step - 1] : null);

        // what the screen started with, for Skip
        Settings was; bool? claude, archives, torrents, latest, picker;
        public void Enter() { was = Copy(C.St); claude = C.Claude; archives = C.Archives; torrents = C.Torrents; latest = C.Latest; picker = C.Picker; Scroll = 0; Popup = 0; Same = null; Debrid = false; }
        public void Undo() { if (was == null) return; C.St.TakeFrom(Copy(was)); C.Claude = claude; C.Archives = archives; C.Torrents = torrents; C.Latest = latest; C.Picker = picker; }

        // a copy of its own, also of what the screens change inside it
        static Settings Copy(Settings from)
        {
            var to = new Settings(); to.TakeFrom(from);
            to.Types = from.Types.ToDictionary(k => k.Key, k => new TypeSetting { Folder = k.Value.Folder, On = k.Value.On });
            to.Pop = from.Pop.ToDictionary(k => k.Key, k => new PopStay { Spot = k.Value.Spot, Seconds = k.Value.Seconds });
            to.Cv = (ConvertOptions)typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(from.Cv, null);
            return to;
        }

        public static bool SameLook(Settings a, Settings b) => a.Theme == b.Theme && a.Accent == b.Accent && a.Zoom == b.Zoom && a.Glass == b.Glass
            && a.GlassAccent == b.GlassAccent && a.GlassLight == b.GlassLight && a.GlassCalm == b.GlassCalm;
    }

    // the drawn parts of Setup
    sealed class SetupArt : MbControl
    {
        readonly string what;
        public int Step;                                   // dots
        public string File = "", Glyph = "", To = "", Into = "", Pill = ""; public bool Off;   // flow
        public SetupArt(float scale, string what) : base(scale) { this.what = what; TakesFocus = false; }

        // an icon in a small rounded square
        public static void Tile(Graphics g, RectangleF r, string glyph, float s, Color ink)
        {
            Kit.Fill(g, r, 10 * s, Theme.Inner); Kit.Stroke(g, r, 10 * s, Theme.Border, Math.Max(1, s));
            Icons.Draw(g, glyph, r, ink, (float)Math.Round(18 * s));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 4 || Height < 4) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; Theme.Back(g, this);
            float one = Math.Max(1, s);
            using (Font name = Theme.Word(10.5f), note = Theme.Body(9f), small = Theme.UiSemi(9f))
                switch (what)
                {
                    case "logo": Theme.DrawGlyphLogo(g, new RectangleF(0, 0, Width, Height), Color.White); break;
                    case "dots":
                        {
                            const int n = 6;
                            float d = S(7), gap = S(9), wide = S(20), x = (Width - ((n - 1) * d + wide + (n - 1) * gap)) / 2;
                            for (int i = 0; i < n; i++)
                            {
                                float w = i == Step ? wide : d;
                                Kit.Fill(g, new RectangleF(x, (Height - d) / 2, w, d), d / 2, i == Step ? Theme.Accent : Theme.Track);
                                x += w + gap;
                            }
                            break;
                        }
                    case "flow":
                        {
                            // a file in Downloads, and the folder it goes to
                            float bw = S(205), bh = S(63), y = (Height - bh) / 2f, cy = Height / 2f;
                            var a = new RectangleF(1, y, bw, bh); var b = new RectangleF(Width - bw - 1, y, bw, bh);
                            Box(g, a, Glyph, File, "In Downloads", name, note, one);
                            Box(g, b, Glyphs.Folder, To, Into, name, note, one);
                            float x1 = a.Right + S(12), x2 = b.X - S(12), tw = Ux.Wide(Pill, note) + S(22);
                            var pill = new RectangleF((x1 + x2 - tw) / 2, cy - S(14), tw, S(28));
                            var line = Off ? Theme.Border : Theme.Track;
                            for (float x = x1; x < x2 - S(10); x += S(10)) if (x + S(6) < pill.X - S(4) || x > pill.Right + S(4)) Kit.Fill(g, new RectangleF(x, cy - .75f * one, S(6), 1.5f * one), one, line);
                            Kit.Lines(g, Off ? Theme.Track : Theme.Sub, 1.6f * one, new[] { new PointF(x2 - S(4), cy - S(4)), new PointF(x2, cy), new PointF(x2 - S(4), cy + S(4)) });
                            Kit.Stroke(g, pill, S(14), Theme.Border, one); Kit.Label(g, Pill, note, pill, Theme.Sub, Ux.C);
                            break;
                        }
                    case "steps":
                        {
                            var t = new[]
                            {
                                new[] { "Get it", "Refill opens its folder. Go to chrome://extensions." },
                                new[] { "Developer mode", "Turn on the switch in the corner." },
                                new[] { "Load unpacked", "Pick the folder Refill opened." },
                            };
                            float gap = S(10), w = (Width - 2 * gap) / 3;
                            for (int i = 0; i < 3; i++)
                            {
                                var r = new RectangleF(i * (w + gap) + .5f, .5f, w - 1, Height - 1);
                                Kit.Fill(g, r, S(12), Theme.Inner); Kit.Stroke(g, r, S(12), Theme.Border, one);
                                var dot = new RectangleF(r.X + S(12), r.Y + S(11), S(22), S(22));
                                Kit.Fill(g, dot, S(11), Theme.Accent); Kit.Label(g, (i + 1).ToString(), small, dot, Theme.Ink, Ux.C);
                                Kit.Label(g, t[i][0], small, new RectangleF(dot.Right + S(8), dot.Y, r.Right - dot.Right - S(14), dot.Height), Theme.Text, Ux.L);
                                Kit.Label(g, t[i][1], note, new RectangleF(r.X + S(12), dot.Bottom + S(7), r.Width - S(22), r.Bottom - dot.Bottom - S(10)), Theme.Sub,
                                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                            }
                            break;
                        }
                }
        }
        void Box(Graphics g, RectangleF r, string glyph, string t, string sub, Font name, Font note, float one)
        {
            Theme.Tile(g, Rectangle.Round(r), Theme.Card, S(16), s); Kit.Stroke(g, r, S(16), Theme.Border, one);
            Tile(g, new RectangleF(r.X + S(14), r.Y + (r.Height - S(34)) / 2, S(34), S(34)), glyph, s, Off ? Theme.Dim : Theme.Text);
            Kit.Label(g, t, name, new RectangleF(r.X + S(59), r.Y + S(10), r.Width - S(67), S(22)), Off ? Theme.Dim : Theme.Text, Ux.L);
            Kit.Label(g, sub, note, new RectangleF(r.X + S(59), r.Y + S(32), r.Width - S(67), S(20)), Theme.Dim, Ux.L);
        }
    }

    // how much a feature downloads, small, before its switch
    sealed class SizeTag : MbControl
    {
        readonly Font f;
        public SizeTag(float scale, int mb, bool from = false) : base(scale)
        {
            f = Theme.Body(8.75f); Text = (from ? "from " : "") + mb + " MB"; TakesFocus = false; AccessibleName = "Downloads " + Text;
            Size = new Size(Ux.Wide(Text, f) + S(18), S(24));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; Theme.Back(g, this);
            var r = new RectangleF(.5f, .5f, Width - 1, Height - 1);
            Kit.Fill(g, r, S(9), Theme.Inner); Kit.Label(g, Text, f, r, Theme.Sub, Ux.C);
        }
        protected override void Dispose(bool disposing) { if (disposing) f.Dispose(); base.Dispose(disposing); }
    }

    // the five screens as lines, each with what is picked there; a press opens it
    sealed class SetupLines : MbControl
    {
        public sealed class Line { public string Key, Name, Glyph, Says = ""; public bool Done; }
        // the lines that show: those left to do stand in their own card
        public void Set(IEnumerable<string> keys) { Items.Clear(); foreach (var k in keys) Items.Add(new Line { Key = k, Name = SetupRun.Name(k), Glyph = SetupRun.Glyph(k) }); index = 0; Height = Tall; Invalidate(); }
        // the rows' glass, fill and focus ring reach past their words: this much more control at the sides, and above and below
        internal int Side => S(12);
        int Top_ => S(6); int Tall => RowH * Items.Count + 2 * Top_;
        public readonly List<Line> Items = SetupRun.Keys.Select(k => new Line { Key = k, Name = SetupRun.Name(k), Glyph = SetupRun.Glyph(k) }).ToList();
        public event Action<string> Picked;
        readonly Font fName, fSub; int index, over = -1;
        public SetupLines(float scale, float row = 51) : base(scale)
        {
            this.row = row;
            fName = Theme.Word(10.5f); fSub = Theme.Body(9f); Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true); TabStop = true;
            AccessibleName = "Your setup"; AccessibleRole = AccessibleRole.List;
            Size = new Size(S(600), Tall);
        }
        int RowH => S(row); readonly float row;
        public void PressForTest(string key) => Picked?.Invoke(key);
        int At(int y) => (y -= Top_) < 0 || y >= RowH * Items.Count ? -1 : y / RowH;
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int i = At(e.Y); if (i != over) { over = i; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = -1; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (At(e.Y) >= 0) { index = At(e.Y); Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location) && At(e.Y) == index) Picked?.Invoke(Items[index].Key); }
        protected override bool IsInputKey(Keys k) => k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Up) index = Math.Max(0, index - 1); else if (e.KeyCode == Keys.Down) index = Math.Min(Items.Count - 1, index + 1);
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { e.Handled = true; Picked?.Invoke(Items[index].Key); return; }
            else return;
            e.Handled = true; Invalidate();
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < S(120)) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; Theme.Back(g, this);
            for (int i = 0; i < Items.Count; i++)
            {
                var it = Items[i]; var r = new RectangleF(0, Top_ + i * RowH, Width, RowH);
                if (i > 0) Kit.Fill(g, new RectangleF(Side, r.Y, Width - 2 * Side, Math.Max(1, s)), 0, Kit.Alpha(Theme.Border, .75));
                if (i == over && !GlassUi.On) Kit.Fill(g, RectangleF.Inflate(r, 0, -S(1)), S(12), Kit.Alpha(Color.White, .05));
                Kit.Hover(g, RectangleF.Inflate(r, 0, -S(1)), S(12), i == over, i);
                if (i == index && Ring) Kit.Stroke(g, RectangleF.Inflate(r, -1, -S(2)), S(12), Theme.Sub, Math.Max(1, s));
                float t = S(34), cy = r.Y + r.Height / 2;
                SetupArt.Tile(g, new RectangleF(Side, cy - t / 2, t, t), it.Glyph, s, Theme.Text);
                float x = Side + S(48), right = Width - Side - S(3); int dw = Ux.Wide("Done", fSub);
                Kit.Lines(g, Theme.Sub, 1.6f * s, new[] { new PointF(right - S(4), cy - S(4)), new PointF(right, cy), new PointF(right - S(4), cy + S(4)) });
                if (it.Done)
                {
                    Kit.Label(g, "Done", fSub, new RectangleF(right - S(22) - dw, r.Y, dw + S(2), r.Height), Theme.Sub, Ux.L);
                    Icons.Draw(g, Glyphs.Check, new RectangleF(right - S(40) - dw, cy - S(8), S(16), S(16)), Theme.Sub, S(13));
                }
                float w = right - (it.Done ? S(50) + dw : S(20)) - x;
                Kit.Label(g, it.Name, fName, new RectangleF(x, cy - S(21), w, S(21)), Theme.Text, Ux.L);
                Kit.Label(g, it.Says, fSub, new RectangleF(x, cy + S(1), w, S(19)), Theme.Sub, Ux.L);
            }
        }
        protected override void Dispose(bool disposing) { if (disposing) { fName.Dispose(); fSub.Dispose(); } base.Dispose(disposing); }
    }

    // words that can be pressed, for what nobody has to do
    sealed class QuietBtn : MbControl
    {
        bool over;
        public QuietBtn(float scale, string text) : base(scale)
        {
            Text = text; Font = Theme.Word(10f); Cursor = Cursors.Hand; SetStyle(ControlStyles.Selectable, true); TabStop = true; AccessibleRole = AccessibleRole.PushButton;
            Size = new Size(Ux.Wide(text, Font) + S(24), S(38));
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); over = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); } }
        public void PressForTest() => OnClick(EventArgs.Empty);
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; Theme.Back(g, this);
            var r = new RectangleF(0, 0, Width, Height);
            if (Ring) Kit.Stroke(g, RectangleF.Inflate(r, -1, -1), Height / 2f, Theme.Sub, Math.Max(1, s));
            Kit.Label(g, Text, Font, r, over ? Theme.Text : Theme.Sub, Ux.C);
        }
        protected override void Dispose(bool disposing) { var f = Font; base.Dispose(disposing); if (disposing) f.Dispose(); }
    }

    // a row of pills, each on (outlined) or off
    sealed class Pills : MbControl
    {
        public readonly string[] Items; readonly bool[] on; int over = -1, at;
        public event Action<int> Toggled;
        public Pills(float scale, params string[] items) : base(scale)
        {
            Items = items; on = new bool[items.Length]; Font = Theme.Word(9.4f); Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true); TabStop = true; AccessibleRole = AccessibleRole.List; Size = new Size(S(600), S(32));
        }
        public bool this[int i] { get => on[i]; set { on[i] = value; Invalidate(); } }
        public void Flip(int i) { on[i] = !on[i]; Invalidate(); Toggled?.Invoke(i); }
        List<RectangleF> Spots()
        {
            var w = Items.Select(t => (float)Ux.Wide(t, Font)).ToArray();
            float gap = S(8), pad = Math.Max(S(5), Math.Min(S(13), (Width - 2 - w.Sum() - gap * (w.Length - 1)) / (2 * w.Length))), x = 1;
            var res = new List<RectangleF>();
            foreach (var each in w) { res.Add(new RectangleF(x, 1, each + 2 * pad, Height - 2)); x += each + 2 * pad + gap; }
            return res;
        }
        int Hit(Point p) => Spots().FindIndex(r => r.Contains(p));
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int i = Hit(e.Location); if (i != over) { over = i; Cursor = i < 0 ? Cursors.Default : Cursors.Hand; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = -1; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); int i = Hit(e.Location); if (e.Button == MouseButtons.Left && i >= 0) { at = i; Flip(i); } }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) at = Math.Max(0, at - 1); else if (e.KeyCode == Keys.Right) at = Math.Min(Items.Length - 1, at + 1);
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) Flip(at); else return;
            e.Handled = true; Invalidate();
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; Theme.Back(g, this);
            var spots = Spots(); float one = Math.Max(1, s);
            AccessibleDescription = string.Join(", ", Items.Where((t, i) => on[i])) + " on";
            for (int i = 0; i < Items.Length; i++)
            {
                var r = spots[i];
                Kit.Fill(g, r, r.Height / 2, Theme.Inner);
                Kit.Hover(g, r, r.Height / 2, i == over, i);
                if (on[i] || Ring && i == at) Kit.Stroke(g, RectangleF.Inflate(r, -one / 2, -one / 2), r.Height / 2, Ring && i == at ? Theme.Text : Theme.Sub, Ring && i == at ? 2 * one : one);
                Kit.Label(g, Items[i], Font, r, on[i] ? Theme.Text : i == over ? Theme.Sub : Theme.Dim, Ux.C);
            }
        }
        protected override void Dispose(bool disposing) { var f = Font; base.Dispose(disposing); if (disposing) f.Dispose(); }
    }
}
