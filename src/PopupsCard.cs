using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // Setup's popups: a small screen with the six spots, and beside it how long they stay and a real one to try
    sealed class PopupsCard : SPanel
    {
        public static readonly string[] Names = { "After a move", "Download finished", "Download failed", "Copied link", "New download window" };
        public static string SpotName(string spot) => new[] { "Top left", "Top middle", "Top right", "Bottom left", "Bottom middle", "Bottom right" }[Math.Max(0, Array.IndexOf(QuickDl.Corners, spot))];
        public static string StayName(int seconds) => seconds == 0 ? "until closed" : seconds == 1 ? "1 second" : seconds + " seconds";

        readonly float s;
        public readonly SpotScreen Screen; public readonly Slider Slide; public readonly FlatBtn Try;
        readonly SLabel head, note, time; readonly Font fHead, fNote;
        int S(float v) => (int)Math.Round(v * s);
        public PopupsCard(float scale, FlatBtn tryIt)
        {
            s = scale; BackColor = Theme.Bg; Try = tryIt; fHead = Theme.Word(10.5f); fNote = Theme.Body(8.5f);
            Screen = new SpotScreen(s);
            Slide = new Slider(s, 0) { Stops = PopStay.Most + 1, AccessibleName = "How long they stay" };
            SLabel L(Font f, Color c) => new SLabel { Font = f, ForeColor = c, BackColor = Theme.Bg, AutoSize = false, UseMnemonic = false, Flush = true, TextAlign = ContentAlignment.MiddleLeft };
            head = L(fHead, Theme.Text); note = L(fNote, Theme.Sub); time = L(fHead, Theme.Text);
            Controls.AddRange(new Control[] { head, note, time, Screen, Slide, Try });
            Size = new Size(S(606), S(142));
        }
        public string TimeForTest => time.Text;
        // what the right side is about; seconds: -1 for the download window, which has no time
        public void Say(string title, string words, int seconds)
        {
            head.Text = title; note.Text = words; Slide.Visible = time.Visible = seconds >= 0; Time(seconds); Arrange();
        }
        public void Time(int seconds) { string t = StayName(Math.Max(0, seconds)); time.Text = char.ToUpperInvariant(t[0]) + t.Substring(1); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
        void Arrange()
        {
            if (Try == null || gone || Width < S(300)) return;
            int w = Math.Min(S(255), Width * 42 / 100), h = Screen.HeightFor(w), x = w + S(25), room = Width - x, line = fHead.Height + S(2);
            int nh = TextRenderer.MeasureText(note.Text, fNote, new Size(room, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + S(2);
            int need = line + nh + S(6) + S(30) + S(6) + Try.Height, all = Math.Max(h, need), y = (all - need) / 2;
            Screen.SetBounds(0, (all - h) / 2, w, h);
            head.SetBounds(x, y, room, line); y += line;
            note.SetBounds(x, y, room, nh); y += nh + S(6);
            Slide.SetBounds(x - S(16), y, room + 2 * S(16), S(30)); y += S(30) + S(6);
            Try.Location = new Point(Width - Try.Width + Try.Inset, y);
            time.SetBounds(x, y, Try.Left - x, Try.Height);
            if (Height != all) Height = all;
        }
        bool gone;
        protected override void Dispose(bool disposing) { gone = true; base.Dispose(disposing); if (disposing) { fHead.Dispose(); fNote.Dispose(); } }
    }

    // the small screen: press a spot, or move it with the arrow keys
    sealed class SpotScreen : MbControl
    {
        string spot = "bottom-right"; bool window; int over = -1;
        public event Action<string> Picked;
        public SpotScreen(float scale) : base(scale)
        {
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true); TabStop = true;
            AccessibleName = "Where it opens"; AccessibleRole = AccessibleRole.Graphic;
        }
        public int HeightFor(int w) => (int)(w * .56f);
        public void Set(string at, bool isWindow) { spot = at; window = isWindow; AccessibleDescription = PopupsCard.SpotName(at); Invalidate(); }
        RectangleF Face => new RectangleF(1, 1, Width - 2, Height - 2);
        public RectangleF Slot(int i, bool tall = false)
        {
            var f = Face; float w = f.Width * .175f, h = f.Height * (tall ? .3f : .14f), m = f.Width * .05f;
            float x = i % 3 == 0 ? f.X + m : i % 3 == 1 ? f.X + (f.Width - w) / 2 : f.Right - m - w;
            return new RectangleF(x, i < 3 ? f.Y + m : f.Bottom - m - f.Height * .07f - h, w, h);
        }
        // each spot is a sixth of the screen, so it is easy to hit
        int At(Point p) { var f = Face; return !f.Contains(p) ? -1 : Math.Min(2, (int)((p.X - f.X) * 3 / f.Width)) + (p.Y > f.Y + f.Height / 2 ? 3 : 0); }
        public void Pick(int i) { if (i < 0 || i > 5 || QuickDl.Corners[i] == spot) return; Set(QuickDl.Corners[i], window); Picked?.Invoke(spot); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int i = At(e.Location); if (i != over) { over = i; Cursor = i < 0 ? Cursors.Default : Cursors.Hand; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (over >= 0) { over = -1; Invalidate(); } }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (e.Button == MouseButtons.Left) Pick(At(e.Location)); }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int i = Math.Max(0, Array.IndexOf(QuickDl.Corners, spot)), x = i % 3, y = i / 3;
            if (e.KeyCode == Keys.Left) x--; else if (e.KeyCode == Keys.Right) x++; else if (e.KeyCode == Keys.Up) y--; else if (e.KeyCode == Keys.Down) y++; else return;
            e.Handled = true;
            Pick(Math.Max(0, Math.Min(2, x)) + 3 * Math.Max(0, Math.Min(1, y)));
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < S(60) || Height < S(40)) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var f = Face; float one = Math.Max(1, s);
            Kit.Fill(g, f, S(12), Kit.Alpha(Color.White, .04));
            Kit.Stroke(g, f, S(12), Ring ? Theme.Sub : Theme.Border, Ring ? 2 * one : one);
            int at = Array.IndexOf(QuickDl.Corners, spot);
            for (int i = 0; i < 6; i++)
            {
                var r = Slot(i);
                if (i == at) continue;
                if (i == over) Kit.Fill(g, r, S(5), Kit.Alpha(Color.White, .12));
                Dashed(g, r, S(5), i == over ? Theme.Text : Theme.Dim, one);
            }
            Kit.Fill(g, Slot(at, window), S(5), Theme.Accent);
        }
        // a rounded outline in dashes, drawn piece by piece (the glass has no dashed line of its own)
        void Dashed(Graphics g, RectangleF r, float rad, Color c, float w) => Dashed(g, r, rad, c, w, S(4), S(3));
        internal static void Dashed(Graphics g, RectangleF r, float rad, Color c, float w, float on, float off)
        {
            using (var p = new GraphicsPath())
            {
                float d = 2 * rad;
                p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure();
                p.Flatten(null, .2f);
                var pts = p.PathPoints; float left = on; bool ink = true; var run = new List<PointF> { pts[0] };
                for (int i = 0; i < pts.Length; i++)
                {
                    PointF a = pts[i], b = pts[(i + 1) % pts.Length]; float len = (float)Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)), t = 0;
                    if (len < .01f) continue;
                    while (len - t > left)
                    {
                        t += left; var m = new PointF(a.X + (b.X - a.X) * t / len, a.Y + (b.Y - a.Y) * t / len);
                        if (ink) { run.Add(m); Kit.Lines(g, c, w, run.ToArray()); }
                        run.Clear(); run.Add(m); ink = !ink; left = ink ? on : off;
                    }
                    left -= len - t; if (ink) run.Add(b);
                }
                if (ink && run.Count > 1) Kit.Lines(g, c, w, run.ToArray());
            }
        }
    }

    // the popups, each with its switch: the chosen one is what the screen and the slider are about
    sealed class PopupKinds : MbControl
    {
        readonly Font fName, fSub; int index, over = -1;
        public readonly Toggle[] Switches;
        public Func<int, string> Says = i => "";
        public event Action<int> Picked; public event Action<int, bool> Switched;
        public PopupKinds(float scale, bool[] on) : base(scale)
        {
            fName = Theme.Word(10f); fSub = Theme.Body(8.75f);
            SetStyle(ControlStyles.Selectable, true); TabStop = true;
            AccessibleName = "Popups"; AccessibleRole = AccessibleRole.List;
            Switches = on.Select((v, i) =>
            {
                var t = new Toggle("", s) { Bare = true, Text = PopupsCard.Names[i], On = v, Size = new Size(S(46), S(28)) };
                t.Changed += () => { Pick(i); Switched?.Invoke(i, t.On); Invalidate(); };
                Controls.Add(t);
                return t;
            }).ToArray();
        }
        int RowH => S(52);
        public int Need => RowH * Switches.Length;
        public int Index { get => index; set { index = value; Invalidate(); } }
        public void Pick(int i) { i = Math.Max(0, Math.Min(Switches.Length - 1, i)); if (i == index) return; index = i; Invalidate(); Picked?.Invoke(i); }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Switches == null) return;
            for (int i = 0; i < Switches.Length; i++) Switches[i].Location = new Point(Width - S(10) - Switches[i].Width, i * RowH + (RowH - S(2) - Switches[i].Height) / 2);
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int i = Math.Min(Switches.Length - 1, e.Y / RowH); if (i != over) { over = i; Cursor = Cursors.Hand; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = -1; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (e.Button == MouseButtons.Left) Pick(e.Y / RowH); }
        protected override bool IsInputKey(Keys k) => k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Up) Pick(index - 1); else if (e.KeyCode == Keys.Down) Pick(index + 1);
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) Switches[index].FlipForTest(); else return;
            e.Handled = true;
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < S(60)) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            for (int i = 0; i < Switches.Length; i++)
            {
                var r = new RectangleF(0, i * RowH, Width, RowH - S(2));
                if (i == index) Kit.Fill(g, r, S(12), Kit.Alpha(Color.White, .09));
                if (i == index && Ring) Kit.Stroke(g, RectangleF.Inflate(r, -1, -1), S(12), Theme.Sub, Math.Max(1, s));
                Kit.Hover(g, r, S(12), i == over && i != index, i);
                int w = Switches[i].Left - S(22);
                Ux.Text(g, PopupsCard.Names[i], fName, new Rectangle(S(12), i * RowH + S(6), w, S(20)), Switches[i].On ? Theme.Text : Theme.Dim, Ux.L);
                Ux.Text(g, Switches[i].On ? Says(i) : "Off", fSub, new Rectangle(S(12), i * RowH + S(26), w, S(18)), Theme.Dim, Ux.L);
            }
        }
        protected override void Dispose(bool disposing) { if (disposing) { fName.Dispose(); fSub.Dispose(); } base.Dispose(disposing); }
    }

    sealed partial class MainWindow
    {
        PopupHost tryHost; QuickWindow tryWin; bool tryEnds;
        FlatBtn popScreen; PageRow popScreenRow;
        PopupsCard popCard; PopupKinds popKinds; Segmented popSame;
        // everything here is about Setup's own copy of the settings: nothing is kept before Finish or Save
        string PopKind => PopStay.Kinds[SameSpot ? 0 : run.Popup];
        bool SameSpot => run.Same ?? (Draft.PopSame || !HasRoot);   // a new user starts with one place for all

        bool PopOn(int i) => i == 0 ? Draft.Popups : i == 1 ? Draft.DlNotify : i == 2 ? Draft.DlFailed : i == 3 ? Draft.ClipCatch : Draft.DlQuick;
        void PopSet(int i, bool on)
        {
            if (i == 0) Draft.Popups = on; else if (i == 1) Draft.DlNotify = on; else if (i == 2) Draft.DlFailed = on;
            else if (i == 3) Draft.ClipCatch = on; else Draft.DlQuick = on;
        }

        void PopupsScreen()
        {
            kit.Section(null);
            popCard = new PopupsCard(s, SetBtn("Try it", TryPopup));
            kit.Wide(popCard);
            popCard.Screen.Picked += spot => { Draft.Pop[PopKind].Spot = spot; PopChanged(); };
            popCard.Slide.Moved += v =>
            {
                int n = (int)Math.Round(v * PopStay.Most) + 1; var it = Draft.Pop[PopKind];
                it.Seconds = n > PopStay.Most ? 0 : n; popCard.Time(it.Seconds);
                PopChanged();
            };

            kit.Section(null);
            var three = new[]
            {
                SetRow("\uF721", "After a move", "Shows where the file went, with Undo.", kit.Switch(Draft.Popups, v => PopSet(0, v))),
                SetRow("\uE896", "When a download finishes", "With a button to open it.", kit.Switch(Draft.DlNotify, v => PopSet(1, v))),
                SetRow("\uF729", "When a download fails", "", kit.Switch(Draft.DlFailed, v => PopSet(2, v))),
            };
            popKinds = new PopupKinds(s, Enumerable.Range(0, 5).Select(PopOn).ToArray()) { Index = run.Popup };
            popKinds.Says = i => { var it = Draft.Pop[PopStay.Kinds[i]]; return PopupsCard.SpotName(it.Spot) + (i == 4 ? "" : ", " + PopupsCard.StayName(it.Seconds)); };
            popKinds.Size = new Size(S(600), popKinds.Need);
            popKinds.Picked += i => { run.Popup = i; PopShow(); };
            popKinds.Switched += PopSet;
            var list = kit.Wide(popKinds);

            kit.Section(null);
            void Fails() => three[2].Note = Draft.Pop["failed"].Seconds == 0 ? "Stays until you close it, with Retry." : "Says why, with Retry.";
            popCard.Slide.Set += v => Fails();
            void Which() => kit.Together(() =>
            {
                foreach (var r in three) { r.Visible = SameSpot; ((Toggle)r.Controls[0]).On = PopOn(Array.IndexOf(three, r)); }
                for (int i = 0; i < 5; i++) popKinds.Switches[i].On = PopOn(i);
                list.Visible = !SameSpot; PopShow(); Fails();
            });
            popSame = Pick(s, SameSpot ? 0 : 1, i => { run.Same = i == 0; Draft.PopSame = i == 0; if (i == 0) PopAll(Draft.Pop["move"]); Which(); }, "Same for all", "Each its own");
            SetRow("\uECA5", "Where they go", "One spot for all, or one for each kind.", popSame);
            if (!run.Again) { Which(); return; }   // these two wait in Manage > Setup, a new user has enough to look at
            SetRow("\uE8FD", "Several downloads at once", "One popup each, or one for all.", Pick(s, Draft.DlNotifyAs == "each" ? 0 : 1, i => { Draft.DlNotifyAs = i == 0 ? "each" : "summary"; if (Draft.DlNotify) Draft.DlNotifyMode = Draft.DlNotifyAs; }, "Each file", "One summary"));
            popScreen = new FlatBtn("Auto", s) { Drop = true, Size = new Size(S(190), S(34)), AccessibleName = "Screen" };
            popScreen.Click += (o, e) => ScreenMenu().PopAt(popScreen.PointToScreen(new Point(0, popScreen.Height + S(4))));
            popScreenRow = SetRow("\uE922", "Screen", "", popScreen);
            ScreenShow();
            Which();
        }

        static string ScreenName(Screens.Info x) => "Screen " + x.Number;
        internal ToolStripDropDown ScreenMenu()
        {
            var m = Menus.Make(s);
            var all = Screens.All();
            bool here = all.Any(x => x.Name == Draft.PopScreen);
            m.Item("Auto", () => SetScreen(""), s, !here);
            foreach (var one in all.OrderBy(x => x.Number))
            {
                string name = one.Name;
                m.Item(ScreenName(one) + "  (" + one.Bounds.Width + " × " + one.Bounds.Height + (one.Primary ? ", main" : "") + ")", () => SetScreen(name), s, name == Draft.PopScreen);
            }
            return m;
        }
        public void SetScreen(string name)
        {
            Draft.PopScreen = name; ScreenShow();
            EndTry();   // a window being tried goes; the next try opens on the new screen
        }
        void ScreenShow()
        {
            var all = Screens.All();
            var mine = all.FirstOrDefault(x => x.Name == Draft.PopScreen);
            popScreen.Text = mine == null ? "Auto" : ScreenName(mine);
            popScreen.Invalidate();
            popScreenRow.Note = mine == null && Draft.PopScreen.Length > 0 && int.TryParse(new string(Draft.PopScreen.Where(char.IsDigit).ToArray()), out int n)
                ? "Screen " + n + " isn't plugged in, so they open as on Auto."
                : "Where popups and the download window open. Auto: the screen you're working on.";
            popScreenRow.Visible = all.Count > 1;   // nothing to choose with one monitor
        }
        public FlatBtn PopScreenForTest => popScreen;

        void PopAll(PopStay from) { foreach (var k in PopStay.Kinds) { Draft.Pop[k].Spot = from.Spot; if (k != "window") Draft.Pop[k].Seconds = from.Seconds; } }
        // the chosen one's spot or time was changed: the others follow when they are to be the same, and a popup being tried goes along
        void PopChanged()
        {
            if (SameSpot) { Draft.PopSame = true; PopAll(Draft.Pop["move"]); }
            popKinds.Invalidate();
            tryHost?.Restay();
            if (tryWin != null && !tryWin.IsDisposed) tryWin.MoveToSpot(Draft.Pop["window"].Spot);
        }
        // the screen and the slider show the chosen one
        void PopShow()
        {
            var it = Draft.Pop[PopKind]; bool window = PopKind == "window";
            popCard.Screen.Set(it.Spot, window);
            popCard.Slide.Value = ((it.Seconds == 0 ? PopStay.Most + 1 : it.Seconds) - 1) / (float)PopStay.Most;
            popCard.Say(SameSpot ? "How long they stay" : PopupsCard.Names[run.Popup], window ? "It stays until you're done with it." : SameSpot ? "Slide all the way to keep them open." : "Slide all the way to keep it open.", window ? -1 : it.Seconds);
            popKinds.Invalidate();
        }

        // the real thing, in its spot, about a file that isn't there
        public void TryPopup()
        {
            EndTry();
            if (!tryEnds) { tryEnds = true; FormClosed += (o, e) => { EndTry(); tryHost?.Dispose(); tryHost = null; }; }
            string kind = PopKind;
            if (kind == "window")
            {
                tryWin = QuickWindow.Open(Draft, new DlRequest { Url = "https://example.com/Holiday%20photo.jpg" });
                tryWin.Sample = true;
                tryWin.FormClosed += (o, e) => { var w = tryWin; tryWin = null; w?.Dispose(); };
                tryWin.ShowNearCorner(0);
                return;
            }
            if (tryHost == null) tryHost = new PopupHost { Always = true, StayOf = k => run != null && Draft.Pop.TryGetValue(k, out var stay) ? stay : null, ScreenOf = () => LookOf.PopScreen, OpenWindow = () => { } };
            tryHost.Try(SamplePopup(kind));
        }
        void EndTry() { var w = tryWin; tryWin = null; if (w != null && !w.IsDisposed) w.Close(); w?.Dispose(); }
        public PopupHost TryHostForTest => tryHost;
        public QuickWindow TryWindowForTest => tryWin;
        public PopupsCard PopCardForTest => popCard;
        public Slider PopSlideForTest => popCard.Slide;
        public PopupKinds PopKindsForTest => popKinds;
        public Segmented PopSameForTest => popSame;

        internal static PopupItem SamplePopup(string kind)
        {
            Func<string> just = () => "Just a test, nothing was changed";
            var it = new PopupItem { Kind = kind, OnClick = () => { } };
            void B(string label, bool main) => it.Buttons.Add((label, main, just));
            switch (kind)
            {
                case "move": it.Title = "Moved Holiday photo.jpg to Images"; it.Sub = "It's a picture."; B("Undo", true); break;
                case "done": it.Title = "Downloaded Holiday photo.jpg"; it.Sub = "2.4 MB"; B("Open", true); B("Show", false); break;
                case "failed": it.Title = "Couldn't download Holiday photo.jpg"; it.Sub = "Couldn't reach example.com. Check your connection, then Retry."; B("Retry", true); break;
                default: it.Title = "Download with Refill?"; it.Sub = "Holiday photo.jpg"; B("Download", true); break;
            }
            return it;
        }
    }
}
