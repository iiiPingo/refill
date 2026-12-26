using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // Settings > General > Popups: a small screen with the six spots, and the list of popups beside it (under it when narrow)
    sealed class PopupsCard : SPanel
    {
        public static readonly string[] Names = { "After a move", "Download finished", "Download failed", "Copied link", "New download window" };
        public static string SpotName(string spot) => new[] { "Top left", "Top middle", "Top right", "Bottom left", "Bottom middle", "Bottom right" }[Math.Max(0, Array.IndexOf(QuickDl.Corners, spot))];
        public static string StayName(int seconds) => seconds == 0 ? "until closed" : seconds == 1 ? "1 second" : seconds + " seconds";

        readonly float s;
        public readonly SpotScreen Screen;
        public readonly PopupKinds Kinds;
        int S(float v) => (int)Math.Round(v * s);
        public PopupsCard(float scale, SpotScreen screen, PopupKinds kinds)
        {
            s = scale; Screen = screen; Kinds = kinds; BackColor = Theme.Bg;
            Controls.Add(screen); Controls.Add(kinds);
            Size = new Size(S(700), S(260));
        }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Screen == null) return;
            bool beside = Width >= S(470);
            int w = beside ? Math.Min(S(320), Width * 2 / 5) : Math.Min(S(320), Width), h = Screen.HeightFor(w), list = Kinds.Need;
            int all = beside ? Math.Max(h, list) : h + S(12) + list;
            Screen.SetBounds(beside ? 0 : (Width - w) / 2, beside ? (all - h) / 2 : 0, w, h);
            Kinds.SetBounds(beside ? w + S(20) : 0, beside ? (all - list) / 2 : h + S(12), beside ? Width - w - S(20) : Width, list);
            if (Height != all) Height = all;
        }
    }

    // the small screen: press a spot, or move it with the arrow keys
    sealed class SpotScreen : MbControl
    {
        string spot = "bottom-right"; bool window, counts = true; double left = 1; int over = -1;
        readonly Font fNote;
        public event Action<string> Picked;
        public SpotScreen(float scale) : base(scale)
        {
            fNote = Theme.Body(8.75f); Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true); TabStop = true;
            AccessibleName = "Where it opens"; AccessibleRole = AccessibleRole.Graphic;
        }
        const string Note = "They wait during full-screen games.";
        int NoteH(int w) => TextRenderer.MeasureText(Note, fNote, new Size(w, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + S(2);
        public int HeightFor(int w) => (int)(w * .6f) + S(8) + NoteH(w);
        public void Set(string at, bool isWindow) { spot = at; window = isWindow; AccessibleDescription = PopupsCard.SpotName(at); Invalidate(); }
        public double Left01 { set { if (left != value) { left = value; Invalidate(); } } }
        public bool Counts { set { if (counts != value) { counts = value; Invalidate(); } } }   // false: it stays until closed, so no ring
        RectangleF Face => new RectangleF(1, 1, Width - 2, (int)(Width * .6f) - 2);
        public RectangleF Slot(int i, bool tall = false)
        {
            var f = Face; float w = f.Width * .27f, h = f.Height * (tall ? .36f : .17f), m = f.Width * .045f;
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
            float bar = f.Width * .22f;   // the taskbar
            Kit.Fill(g, new RectangleF(f.X + (f.Width - bar) / 2, f.Bottom - f.Height * .055f, bar, Math.Max(2, f.Height * .022f)), S(1), Theme.Track);
            int at = Array.IndexOf(QuickDl.Corners, spot);
            for (int i = 0; i < 6; i++)
            {
                var r = Slot(i);
                if (i == at) continue;
                if (i == over) Kit.Fill(g, r, S(5), Kit.Alpha(Color.White, .12));
                Kit.Stroke(g, r, S(5), i == over ? Theme.Sub : Theme.Track, one);
            }
            var me = Slot(at, window);
            Kit.Fill(g, me, S(5), Theme.Accent);
            var ink = Kit.Alpha(Theme.Ink, .75); float line = Math.Max(2, S(3)), pad = S(6), d = S(10);
            bool ring = !window && counts;
            float top = window ? me.Y + pad : me.Y + (me.Height - d) / 2, dx = me.X + pad + (ring ? S(3) : 0), words = dx + d + S(5) + (ring ? S(3) : 0);
            Kit.Dot(g, ink, dx, top, d, d);
            // the popup's countdown ring, round its little logo
            if (ring)
            {
                var round = new RectangleF(dx - S(4), top - S(4), d + S(8), d + S(8));
                float thick = Math.Max(1.5f, 2 * s);
                Kit.Stroke(g, RectangleF.Inflate(round, thick / 2, thick / 2), round.Width / 2 + thick / 2, Kit.Alpha(Theme.Ink, .2), thick);
                if (left > .001 && !Kit.Rec(g, q => q.Arc(RectangleF.Inflate(round, thick / 2, thick / 2), (float)Math.Min(1, left), Theme.Ink, thick)))
                    using (var pen = new Pen(Theme.Ink, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(pen, round, -90, (float)(360 * Math.Min(1, left)));
            }
            Kit.Fill(g, new RectangleF(words, top, me.Width * .42f, line), line / 2, ink);
            Kit.Fill(g, new RectangleF(words, top + d - line, me.Width * .28f, line), line / 2, Kit.Alpha(Theme.Ink, .45));
            if (window)
            {
                float bw = (me.Width - 2 * pad - S(4)) / 2, bh = Math.Max(S(8), me.Height * .2f);
                for (int i = 0; i < 2; i++) Kit.Fill(g, new RectangleF(me.X + pad + i * (bw + S(4)), me.Bottom - pad - bh, bw, bh), S(3), Kit.Alpha(Theme.Ink, .3));
            }
            Ux.Text(g, Note, fNote, new Rectangle(0, (int)(Width * .6f) + S(8), Width, NoteH(Width)), Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
        protected override void Dispose(bool disposing) { if (disposing) fNote.Dispose(); base.Dispose(disposing); }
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
            else if (e.KeyCode == Keys.Space) Switches[index].FlipForTest(); else return;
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

    // the seconds in a ring that empties once after a change, so the time can be felt
    sealed class StayRing : MbControl
    {
        int secs; double left = 1; DateTime from;
        readonly Font fNum; readonly Frames tick;
        public event Action<double> Ran;
        public StayRing(float scale, int seconds) : base(scale)
        {
            secs = seconds; TakesFocus = false; fNum = Theme.UiSemi(10f); Size = new Size(S(116), S(40));
            tick = new Frames(() =>
            {
                if (IsDisposed || !Visible) { Show(1); return false; }
                double l = 1 - (DateTime.UtcNow - from).TotalSeconds / Math.Max(1, secs);
                Show(l <= 0 ? 1 : l);
                return l > 0;
            });
        }
        void Show(double l) { left = l; if (!IsDisposed) Invalidate(); Ran?.Invoke(l); }
        public int Seconds { get => secs; set { secs = value; tick.Stop(); Show(1); } }
        public bool RunningForTest => tick.Running;
        public void Run() { tick.Stop(); Show(1); if (secs == 0) return; from = DateTime.UtcNow; tick.Start(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible && tick != null && tick.Running) { tick.Stop(); Show(1); } }
        public static string Words(int secs) => secs == 0 ? "Until closed" : secs + " s";
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            float t = Math.Max(2, 2.5f * s), d = S(24); var c = new PointF(Width - d / 2 - S(4), Height / 2f);
            Kit.Ring(g, new RectangleF(c.X - d / 2, c.Y - d / 2, d, d), t, secs > 0 ? left : 0, Theme.Track);
            Ux.Text(g, secs > 0 && left < 1 ? Math.Ceiling(left * secs) + " s" : Words(secs), fNum, new Rectangle(0, 0, Width - S(38), Height), Theme.Text, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
        protected override void Dispose(bool disposing) { if (disposing) { tick.Dispose(); fNum.Dispose(); } base.Dispose(disposing); }
    }

    sealed partial class MainWindow
    {
        PopupHost tryHost; QuickWindow tryWin; bool tryEnds;
        FlatBtn popScreen; PageRow popScreenRow;
        PopupsCard popCard; StayRing popRing; Slider popSlide; PageRow popStay; Segmented popGroup; FlatBtn popTry;
        string PopKind => PopStay.Kinds[popCard.Kinds.Index];

        bool PopOn(int i) => i == 0 ? st.Popups : i == 1 ? st.DlNotify : i == 2 ? st.DlFailed : i == 3 ? st.ClipCatch : st.DlQuick;
        void PopSet(int i, bool on)
        {
            if (i == 0) st.Popups = on; else if (i == 1) st.DlNotify = on; else if (i == 2) st.DlFailed = on;
            else if (i == 3) st.ClipCatch = on; else st.DlQuick = on;
            Save();
            // the same switch on its own page
            if (i == 3 && secPanels.ContainsKey("browser")) RebuildSection("browser");
            if (i == 4 && secPanels.ContainsKey("downloads")) RebuildSection("downloads");
            popGroup.Enabled = st.DlNotify || st.DlFailed;
        }

        // the same switch on its own page was used
        void PopSync(int i, bool on) { if (popCard != null && !popCard.IsDisposed) { popCard.Kinds.Switches[i].On = on; popCard.Kinds.Invalidate(); } }

        // General > Popups
        void PopupRows()
        {
            kit.Section("Popups");
            var kinds = new PopupKinds(s, Enumerable.Range(0, 5).Select(PopOn).ToArray());
            var screen = new SpotScreen(s);
            kinds.Says = i => { var it = st.Pop[PopStay.Kinds[i]]; return PopupsCard.SpotName(it.Spot) + (i == 4 ? "" : ", " + PopupsCard.StayName(it.Seconds)); };
            popCard = new PopupsCard(s, screen, kinds);
            kit.Wide(popCard);
            Reg("Popups: after a move, download finished, download failed, copied link, new download window", "Where each one opens, how long it stays, and which ones you want.", popCard);
            entries[entries.Count - 1].Hidden = "notify notification corner spot undo popup position place";

            popScreen = new FlatBtn("Auto", s) { Drop = true, Size = new Size(S(190), S(34)), AccessibleName = "Screen" };
            popScreen.Click += (o, e) => ScreenMenu().PopAt(popScreen.PointToScreen(new Point(0, popScreen.Height + S(4))));
            popScreenRow = Also(R("Screen", "", popScreen), "monitor display popup download window");
            popCard.VisibleChanged += (o, e) => { if (popCard.Visible) ScreenShow(); };   // a monitor plugged in since
            ScreenShow();

            popRing = new StayRing(s, st.Pop["move"].Seconds);
            popSlide = new Slider(s, 0) { Size = new Size(S(190), S(32)), Stops = PopStay.Most + 1, AccessibleName = "How long it stays" };
            popTry = kit.Button("Try it", TryPopup, true);
            popStay = Also(R("How long it stays", "Slide to the end to keep it until you close it.", popRing, popSlide, popTry), "undo popup seconds time notify");
            var same = Sw("Same spot and time for all", "The download window only takes the spot.", st.PopSame, v => { st.PopSame = v; if (v) PopAll(st.Pop[PopKind]); Save(); PopShow(); });
            popGroup = Pick(s, st.DlNotifyAs == "each" ? 0 : 1, i => { st.DlNotifyAs = i == 0 ? "each" : "summary"; if (st.DlNotify) st.DlNotifyMode = st.DlNotifyAs; Save(); }, "Each file", "One summary");
            popGroup.Enabled = st.DlNotify || st.DlFailed;
            Also(R("Several downloads at once", "One popup each, or one for all.", popGroup), "notify batch");

            kinds.Picked += i => PopShow();
            kinds.Switched += PopSet;
            screen.Picked += spot => { st.Pop[PopKind].Spot = spot; PopChanged(); Save(); };
            popSlide.Moved += v => { int n = (int)Math.Round(v * PopStay.Most) + 1; st.Pop[PopKind].Seconds = n > PopStay.Most ? 0 : n; popRing.Seconds = st.Pop[PopKind].Seconds; popCard.Screen.Counts = st.Pop[PopKind].Seconds > 0; PopChanged(); };
            popSlide.Set += v => { Save(); popRing.Run(); };
            popRing.Ran += l => screen.Left01 = l;
            PopShow();
        }

        static string ScreenName(Screens.Info x) => "Screen " + x.Number;
        internal ToolStripDropDown ScreenMenu()
        {
            var m = Menus.Make(s);
            var all = Screens.All();
            bool here = all.Any(x => x.Name == st.PopScreen);
            m.Item("Auto", () => SetScreen(""), s, !here);
            foreach (var one in all.OrderBy(x => x.Number))
            {
                string name = one.Name;
                m.Item(ScreenName(one) + "  (" + one.Bounds.Width + " × " + one.Bounds.Height + (one.Primary ? ", main" : "") + ")", () => SetScreen(name), s, name == st.PopScreen);
            }
            return m;
        }
        public void SetScreen(string name)
        {
            st.PopScreen = name; Save(); ScreenShow();
            EndTry();   // a window being tried goes; the next try opens on the new screen
        }
        void ScreenShow()
        {
            var all = Screens.All();
            var mine = all.FirstOrDefault(x => x.Name == st.PopScreen);
            popScreen.Text = mine == null ? "Auto" : ScreenName(mine);
            popScreen.Invalidate();
            popScreenRow.Note = mine == null && st.PopScreen.Length > 0 && int.TryParse(new string(st.PopScreen.Where(char.IsDigit).ToArray()), out int n)
                ? "Screen " + n + " isn't plugged in, so they open as on Auto."
                : "Where popups and the download window open. Auto: the screen you're working on.";
            popScreenRow.Visible = all.Count > 1;   // nothing to choose with one monitor
        }
        public FlatBtn PopScreenForTest => popScreen;

        void PopAll(PopStay from)
        {
            bool window = PopKind == "window";
            foreach (var k in PopStay.Kinds) { st.Pop[k].Spot = from.Spot; if (k != "window") st.Pop[k].Seconds = window ? st.Pop["move"].Seconds : from.Seconds; }
        }
        // the chosen one's spot or time was changed: the others follow when they are to be the same, and a popup being tried goes along
        void PopChanged()
        {
            var now = st.Pop[PopKind];
            if (st.PopSame) { if (PopKind == "window") foreach (var k in PopStay.Kinds) st.Pop[k].Spot = now.Spot; else PopAll(now); }
            popCard.Kinds.Invalidate();
            tryHost?.Restay();
            if (tryWin != null && !tryWin.IsDisposed) tryWin.MoveToSpot(st.Pop["window"].Spot);
        }
        // the screen and the slider show the chosen one
        void PopShow()
        {
            var it = st.Pop[PopKind]; bool window = PopKind == "window";
            popCard.Screen.Set(it.Spot, window);
            popCard.Screen.Counts = it.Seconds > 0;
            popRing.Seconds = it.Seconds;
            popSlide.Value = ((it.Seconds == 0 ? PopStay.Most + 1 : it.Seconds) - 1) / (float)PopStay.Most;
            var k = kits[secPanels["general"]];
            k.Together(() => { k.SetShown(popRing, !window); k.SetShown(popSlide, !window); });
            popStay.Note = window ? "It stays until you're done with it." : "Slide to the end to keep it until you close it.";
            popCard.Kinds.Invalidate();
        }

        // the real thing, in its spot, about a file that isn't there
        public void TryPopup()
        {
            EndTry();
            if (!tryEnds) { tryEnds = true; FormClosed += (o, e) => { EndTry(); tryHost?.Dispose(); tryHost = null; }; }
            string kind = PopKind;
            if (kind == "window")
            {
                tryWin = QuickWindow.Open(st, new DlRequest { Url = "https://example.com/Holiday%20photo.jpg" });
                tryWin.Sample = true;
                tryWin.FormClosed += (o, e) => { var w = tryWin; tryWin = null; w?.Dispose(); };
                tryWin.ShowNearCorner(0);
                return;
            }
            if (tryHost == null) tryHost = new PopupHost { Always = true, StayOf = k => st.Pop.TryGetValue(k, out var stay) ? stay : null, ScreenOf = () => st.PopScreen, OpenWindow = () => { } };
            tryHost.Try(SamplePopup(kind));
            popRing.Run();
        }
        void EndTry() { var w = tryWin; tryWin = null; if (w != null && !w.IsDisposed) w.Close(); w?.Dispose(); }
        public PopupHost TryHostForTest => tryHost;
        public QuickWindow TryWindowForTest => tryWin;
        public PopupsCard PopCardForTest => popCard;
        public Slider PopSlideForTest => popSlide;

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
