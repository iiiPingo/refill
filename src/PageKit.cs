using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The one way a page lays out its rows (round 2, the look of Blend's Settings): grouped cards with a bold title, each row
    // a name with a short comment under it and its control alone at the right edge, rows of one card equally high, one left
    // and one right edge for the whole page, never wider than about 1000 px.
    //
    //     var k = new PageKit(panel, scale, top);
    //     k.Section("Theme");                               // starts a card (null: a card without a title)
    //     k.Row("Motion", "How lively everything moves", control);      // control(s) right-aligned
    //     k.Row("Skin", null, button1, button2);
    //     k.Wide(control);                                  // full-width content inside the card (a list, a preview)
    //     k.Button("Render", act, primary: true);           // makes a button in the standard size (then give it to Row or Wide)
    //     k.Done();                                         // sizes the cards; relays out by itself on resize
    //
    // One kit per panel. A change of text size builds the pages again, so the kit needs nothing for it.
    sealed class PageKit : IDisposable
    {
        public const int MaxColumn = 1000;
        readonly Panel panel;
        readonly float s;
        readonly int top, left;
        readonly List<Card> cards = new List<Card>();
        readonly Dictionary<Control, int> natural = new Dictionary<Control, int>();   // the width each control asked for
        readonly HashSet<Control> hidden = new HashSet<Control>();
        readonly Font fTitle, fName, fNote;
        readonly Control foot;
        readonly EventHandler onDisposed, onResize, onVisible;
        bool done, laying, disposed;
        int S(float v) => (int)Math.Round(v * s);

        sealed class Card
        {
            public PageText Title; public bool Lit;
            public FlatBtn Aside; public bool ByTitle;   // a button on the title's line: right after its words, or at the card's right edge
            public readonly List<PageRow> Rows = new List<PageRow>();
            public Rectangle Bounds;   // unscrolled
        }

        // where the column starts and how wide it is, and where the cards end (all as if not scrolled), for content a page
        // puts under or beside the cards itself
        public int Left => left;
        public int Width { get; private set; }
        public int Bottom { get; private set; }
        public event Action LaidOut;

        // Setup's cards: a line between two rows, less air, and a card's title above it
        public bool Lines, TitlesAbove; public float Pad = 14, Gap = 16;
        public void Bright() => cards[cards.Count - 1].Lit = true;   // the card to look at first

        public PageRow Last => cards[cards.Count - 1].Rows.LastOrDefault();
        public IEnumerable<PageRow> Rows => cards.SelectMany(c => c.Rows);
        public IReadOnlyList<Rectangle> CardsForTest => cards.Where(c => !c.Bounds.IsEmpty).Select(c => c.Bounds).ToList();

        public PageKit(Panel panel, float scale, int top, int left = 0, float note = 9f)
        {
            this.panel = panel; s = scale; this.top = top; this.left = left;
            fTitle = Theme.UiSemi(12.5f);   // a step above the row names, which are in the same face
            fName = Theme.Word(10.5f);
            fNote = Theme.Body(note);
            foot = new SPanel { Bounds = new Rectangle(0, top, 1, 1), BackColor = Theme.Bg, Enabled = false, TabStop = false };
            onDisposed = (o, e) => Dispose();
            onResize = (o, e) => Layout();
            onVisible = (o, e) => { if (panel.Visible) Layout(); };
            panel.Disposed += onDisposed;
        }

        public PageText Section(string title)
        {
            var c = new Card();
            if (!string.IsNullOrEmpty(title))
            {
                c.Title = new PageText(s, title, null, fTitle, fNote) { BackColor = TitlesAbove ? Theme.Bg : Theme.Card };
                panel.Controls.Add(c.Title);
            }
            cards.Add(c);
            return c.Title;
        }

        // a button on the last card's title line; the line is as high whether it shows or not
        public void Aside(FlatBtn b, bool byTitle)
        {
            if (cards.Count == 0 || cards[cards.Count - 1].Title == null) return;
            var c = cards[cards.Count - 1];
            b.Size = new Size(b.Width, S(30));
            c.Aside = b; c.ByTitle = byTitle;
            Add(b);
            if (done) Layout();
        }

        public PageRow Row(string name, string note, params Control[] controls)
        {
            if (cards.Count == 0) Section(null);
            var row = new PageRow(this) { Text = new PageText(s, name, note, fName, fNote) { BackColor = Theme.Card }, Controls = controls };
            panel.Controls.Add(row.Text);
            foreach (var c in controls)
            {
                if (c is Toggle t) { t.Bare = true; if (string.IsNullOrEmpty(t.Text)) t.Text = name; t.Info = null; t.Size = new Size(S(46), S(28)); }
                Add(c);
            }
            // buttons side by side share one width, the widest
            var buttons = controls.OfType<FlatBtn>().ToArray();
            if (buttons.Length > 1) { int w = buttons.Max(b => natural[b]); foreach (var b in buttons) natural[b] = w; }
            cards[cards.Count - 1].Rows.Add(row);
            if (done) Layout();
            return row;
        }

        public PageRow Wide(Control control)
        {
            if (cards.Count == 0) Section(null);
            var row = new PageRow(this) { Controls = new[] { control }, IsWide = true };
            Add(control);
            cards[cards.Count - 1].Rows.Add(row);
            if (done) Layout();
            return row;
        }

        public FlatBtn Button(string text, Action act, bool primary = false)
        {
            var b = new FlatBtn(text, s, primary);
            b.Size = new Size(Math.Max(S(120), Ux.Wide(text ?? "", b.Font) + S(36)), S(34));
            if (act != null) b.Click += (o, e) => { try { act(); } catch (Exception ex) { Log.Crash(ex); } };
            return b;
        }

        // a switch for a row (the row's name says what it does)
        public Toggle Switch(bool on, Action<bool> set)
        {
            var t = new Toggle("", s) { Bare = true };
            t.On = on;
            if (set != null) t.Changed += () => { try { set(t.On); } catch (Exception ex) { Log.Crash(ex); } };
            return t;
        }

        // hides or shows one control of a row (the others close up)
        public void SetShown(Control c, bool shown)
        {
            if (shown ? !hidden.Remove(c) : !hidden.Add(c)) return;
            c.Visible = shown;
            Layout();
        }

        // several rows shown or hidden at once: laid out once, at the end
        public void Together(Action act) { if (laying) { act(); return; } laying = true; try { act(); } finally { laying = false; } Layout(); }

        void Add(Control c)
        {
            natural[c] = c.Width;
            c.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            OnCard(c);
            panel.Controls.Add(c);
            c.SizeChanged += (o, e) => { if (!laying) { natural[c] = c.Width; Layout(); } };
        }

        static void OnCard(Control c)
        {
            if (c.BackColor.ToArgb() == Theme.Bg.ToArgb()) c.BackColor = Theme.Card;
            foreach (Control k in c.Controls) OnCard(k);
        }

        public void Done()
        {
            if (done) return;
            done = true;
            panel.Controls.Add(foot);
            Theme.Underlay(panel, Paint);
            panel.Resize += onResize;
            panel.ClientSizeChanged += onResize;
            panel.VisibleChanged += onVisible;
            Layout();
        }

        void Paint(Graphics g, Rectangle clip)
        {
            var sm = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var at = panel.AutoScroll ? panel.AutoScrollPosition : Point.Empty;
            foreach (var c in cards)
            {
                if (c.Bounds.IsEmpty) continue;
                var r = c.Bounds; r.Offset(at.X, at.Y);
                if (r.Bottom < clip.Top || r.Top > clip.Bottom) continue;
                Theme.Tile(g, r, Theme.Card, S(16), s);
                Kit.Stroke(g, new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), S(16), c.Lit ? Kit.Mix(Theme.Border, Theme.Sub, .45) : Theme.Border, Math.Max(1, s));
                bool below = false;
                foreach (var row in c.Rows.Where(x => x.Visible))
                {
                    if (Lines && below && !row.Joined) Kit.Fill(g, new RectangleF(r.X + S(20), row.Box.Y + at.Y, r.Width - 2 * S(20), Math.Max(1, s)), 0, Kit.Alpha(Theme.Border, .75));
                    below = true;
                    if (row.Glyph != null && row.Visible) SetupArt.Tile(g, new RectangleF(row.Box.X - row.In, row.Text.Top + (row.Text.Height - S(34)) / 2, S(34), S(34)), row.Glyph, s, row.Text.Enabled ? Theme.Text : Theme.Dim);
                }
            }
            g.SmoothingMode = sm;
        }

        // the column's controls take their places; safe to call at any time
        public void Layout()
        {
            if (!done || laying || disposed || panel.IsDisposed || panel.Width < S(200)) return;
            laying = true;
            try
            {
                // the scroll bar may come or go with the new height, which changes the room: go round until it holds still
                for (int n = 0; n < 3; n++)
                {
                    int room = MainWindow.PageRoom(panel);
                    panel.SuspendLayout();
                    try { Pass(room); } finally { panel.ResumeLayout(true); }
                    if (MainWindow.PageRoom(panel) == room) break;
                }
            }
            finally { laying = false; }
            panel.Invalidate(true);
            LaidOut?.Invoke();
        }

        void Pass(int room)
        {
            var at = panel.AutoScroll ? panel.AutoScrollPosition : Point.Empty;
            int colW = Math.Max(S(200), Math.Min(room - left - S(2), S(MaxColumn)));
            Width = colW;
            int padX = S(20), padY = S(Pad), gap = S(Gap), x = left + padX + at.X, inner = colW - 2 * padX;
            int y = top;
            foreach (var card in cards)
            {
                var rows = card.Rows.Where(r => r.Visible).ToList();
                if (card.Title != null) card.Title.Visible = rows.Count > 0;
                if (rows.Count == 0) { card.Bounds = Rectangle.Empty; continue; }
                if (TitlesAbove && card.Title != null) { int th = card.Title.HeightFor(inner); card.Title.SetBounds(left + S(4) + at.X, y + at.Y, inner, th); y += th + S(9); }
                int start = y;
                y += padY;
                if (card.Title != null && !TitlesAbove)
                {
                    var a = card.Aside; bool shows = a != null && !hidden.Contains(a);
                    int tw = !shows ? inner : card.ByTitle ? Math.Min(card.Title.NaturalWidth, inner - a.Width - S(12)) : inner - a.Width - S(12);
                    int th = card.Title.HeightFor(tw);
                    card.Title.SetBounds(x, y + at.Y, tw, th);
                    if (shows) { a.SetBounds(card.ByTitle ? x + tw + S(12) - a.Inset : x + inner - a.Width + a.Inset, y + at.Y + (th - a.Height) / 2, a.Width, a.Height); a.BringToFront(); }
                    y += th + (a != null ? S(8) : 0) + S(rows[0].IsWide && (rows[0].Controls[0] is TypeGrid || rows[0].Controls[0] is RowList || rows[0].Controls[0] is GroupGrid || rows[0].Controls[0] is AskCard) ? 10 : 4);   // tiles have no air of their own above them
                }
                // equal row heights: the tallest of the card's rows sets them all. A row whose buttons had to go under its
                // words is on its own, or every plain switch beside it would stand in an empty box as tall
                int rowH = S(58);
                foreach (var r in rows) if (!r.IsWide && !Stacks(r, inner - r.In, out _, out _, out _)) rowH = Math.Max(rowH, Needed(r, inner - r.In));
                foreach (var r in rows)
                {
                    if (r.IsWide)
                    {
                        var c = r.Controls[0];
                        int above = Lines && !r.Joined && !(c is SetupLines) ? S(10) : 0;
                        int wider = c is SetupLines lines ? lines.Side : 0;   // its words stay in line with the card's, its glass has room round them
                        c.SetBounds(x - wider, y + above + at.Y, inner + 2 * wider, c.Height);
                        r.Box = new Rectangle(x, y, inner, c.Height + above);
                        y += c.Height + above + (c is SetupLines ? 0 : S(Lines ? 12 : 8));
                        continue;
                    }
                    int own = Lines ? Math.Max(S(58), Needed(r, inner - r.In)) : Stacks(r, inner - r.In, out _, out _, out _) ? Needed(r, inner - r.In) : rowH;   // with lines between them each may have its own height
                    Place(r, x + r.In, y, at.Y, inner - r.In, own);
                    y += own;
                }
                y += padY;
                card.Bounds = new Rectangle(left, start, colW, y - start);
                y += gap;
            }
            Bottom = y;
            foot.SetBounds(at.X, y + S(24) + at.Y, 1, 1);
        }

        List<Control> Shown(PageRow r) => r.Controls.Where(c => !hidden.Contains(c)).ToList();

        static int Squeezed(Control c) => c is Segmented g ? g.SqueezedWidth : c is MultiPick m ? m.SqueezedWidth : -1;

        // the controls' widths for this room: pickers give up their padding before anything drops to a second line
        int[] Widths(List<Control> cs, int inner)
        {
            var w = cs.Select(c => Math.Min(natural[c], inner)).ToArray();
            int gaps = S(8) * Math.Max(0, cs.Count - 1), spare = inner - S(200) - S(16) - gaps - w.Sum();
            for (int i = 0; i < cs.Count && spare < 0; i++)
            {
                int min = Squeezed(cs[i]);
                if (min < 0 || min >= w[i]) continue;
                int give = Math.Min(w[i] - min, -spare);
                w[i] -= give; spare += give;
            }
            return w;
        }

        bool Stacks(PageRow r, int inner, out int textW, out int[] w, out List<Control> cs)
        {
            cs = Shown(r);
            w = Widths(cs, inner);
            int cw = w.Sum() + S(8) * Math.Max(0, cs.Count - 1);
            textW = cs.Count == 0 ? inner : inner - cw - S(16);
            // a row with an icon lets its words wrap sooner: icon, words and picker stay on one line
            if (cs.Count == 0 || textW >= Math.Min(S(r.Glyph != null ? 140 : 200), r.Text.NaturalWidth)) return false;
            textW = inner;
            return true;
        }

        int Needed(PageRow r, int inner)
        {
            bool stacked = Stacks(r, inner, out int textW, out _, out var cs);
            int th = r.Text.HeightFor(textW), ch = cs.Count == 0 ? 0 : cs.Max(c => c.Height);
            return (stacked ? th + ch + S(6) : Math.Max(th, ch)) + S(14);
        }

        void Place(PageRow r, int x, int y, int scroll, int inner, int rowH)
        {
            bool stacked = Stacks(r, inner, out int textW, out int[] w, out var cs);
            r.Box = new Rectangle(x, y, inner, rowH);
            int th = r.Text.HeightFor(textW), ch = cs.Count == 0 ? 0 : cs.Max(c => c.Height);
            int textY = stacked ? y + (rowH - th - ch - S(6)) / 2 : y + (rowH - th) / 2;
            r.Text.SetBounds(x, textY + scroll, textW, th);
            // right to left from the shared right edge, wrapping onto the next line if even alone they do not fit
            // a button's capsule stands inside its box; moved out by that much its edge is in line with the switches and pickers
            int right = x + inner + (cs.Count > 0 && cs[cs.Count - 1] is FlatBtn last ? last.Inset : 0), cy = stacked ? textY + th + S(6) : y + (rowH - ch) / 2;
            for (int i = cs.Count - 1; i >= 0; i--)
            {
                right -= w[i];
                cs[i].SetBounds(Math.Max(x, right), cy + (ch - cs[i].Height) / 2 + scroll, w[i], cs[i].Height);
                right -= S(8);
            }
        }

        internal void RowChanged(PageRow r)
        {
            if (r.Text != null) r.Text.Visible = r.Visible;
            foreach (var c in r.Controls) c.Visible = r.Visible && !hidden.Contains(c);
            Layout();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            panel.Disposed -= onDisposed;
            if (done)
            {
                panel.Resize -= onResize;
                panel.ClientSizeChanged -= onResize;
                panel.VisibleChanged -= onVisible;
            }
            cards.Clear();
            natural.Clear();
            hidden.Clear();
            fTitle.Dispose(); fName.Dispose(); fNote.Dispose();
        }
    }

    sealed class PageRow
    {
        readonly PageKit kit;
        internal PageRow(PageKit kit) { this.kit = kit; }
        public PageText Text;          // the name and comment; null for a wide row
        public Control[] Controls;
        public bool IsWide;
        public int In;                 // set in from the left: it belongs to the row above it
        public string Glyph;           // an icon in a small square, in the room In leaves
        public bool Joined;            // no line above it: it goes with the row before
        internal Rectangle Box;        // where the row stands, unscrolled
        bool visible = true;
        public bool Visible { get => visible; set { if (visible != value) { visible = value; kit.RowChanged(this); } } }
        public string Name { get => Text?.Text ?? ""; set { if (Text != null && Text.Text != value) { Text.Text = value; kit.Layout(); } } }
        public string Note { get => Text?.Note ?? ""; set { if (Text != null && Text.Note != value) { Text.Note = value; Text.Invalidate(); kit.Layout(); } } }
    }

    // a row's name with its comment right under it (or a card's title); ForeColor is the name's colour
    sealed class PageText : MbControl
    {
        public string Note;
        public int MaxLines;           // the name never takes more than this many lines, the rest is cut with "…"
        public bool OneLine;           // the comment never wraps: a long folder path is shortened instead
        // words a search looks for: a marker stands behind each, wherever the name and the comment have it. MarkName: behind the
        // whole name instead (the row was found by words it doesn't show)
        string[] marks; bool markName;
        public bool Marked => marks != null || markName;
        public void Mark(string[] words, bool wholeName)
        {
            if (words != null && words.Length == 0) words = null;
            if (marks == null && words == null && markName == wholeName) return;
            marks = words; markName = wholeName;
            Invalidate();
        }
        readonly Font name, note;
        const TextFormatFlags Wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public PageText(float scale, string text, string note, Font nameFont, Font noteFont) : base(scale)
        {
            Text = text ?? ""; Note = note; name = nameFont; this.note = noteFont;
            TakesFocus = false;
        }
        public int NaturalWidth => Math.Max(Text.Length == 0 ? 0 : Ux.Wide(Text, name),
            string.IsNullOrEmpty(Note) ? 0 : Ux.Wide(Note, note)) + S(2);
        int NameHeight(int w)
        {
            if (Text.Length == 0) return 0;
            int h = TextRenderer.MeasureText(Text, name, new Size(Math.Max(1, w), int.MaxValue), Wrap).Height;
            return MaxLines > 0 ? Math.Min(h, LineH(name) * MaxLines) : h;
        }
        int NoteHeight(int w) => string.IsNullOrEmpty(Note) ? 0 : TextRenderer.MeasureText(OneLine ? "Ag" : Note, note, new Size(Math.Max(1, w), int.MaxValue), Wrap).Height;
        public int HeightFor(int w) => NameHeight(w) + (string.IsNullOrEmpty(Note) ? 0 : S(3) + NoteHeight(w));
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics;
            Theme.Back(g, this);
            int nh = NameHeight(Width);
            void Say(Color? ink, TextFormatFlags more)
            {
                Ux.Text(g, Text, name, new Rectangle(0, 0, Width, nh), ink ?? (Enabled ? ForeColor : Theme.Dim), (MaxLines > 0 ? Wrap | TextFormatFlags.EndEllipsis | TextFormatFlags.TextBoxControl : Wrap) | more);
                if (!string.IsNullOrEmpty(Note)) Ux.Text(g, Note, note, new Rectangle(0, nh + S(3), Width, Math.Max(0, Height - nh - S(3))), ink ?? Theme.Sub, (OneLine ? Ux.L : Wrap) | more);
            }
            Say(null, 0);
            if (Marked) foreach (var m in MarksForTest()) Marker.Over(g, m, S(4), (ink, more) => Say(ink, more));
        }

        // the lines as Windows breaks them, so a marker stands behind the letters it is for
        List<string> Lines(string t, Font f)
        {
            var res = new List<string>();
            foreach (var part in (t ?? "").Replace("\r", "").Split('\n'))
            {
                string line = "";
                foreach (var w in part.Split(' '))
                {
                    string more = line.Length == 0 ? w : line + " " + w;
                    if (line.Length > 0 && Long(more, f) > Width) { res.Add(line); line = w; } else line = more;
                }
                res.Add(line);
            }
            return res;
        }
        int LineH(Font f) => TextRenderer.MeasureText("Ag", f, new Size(int.MaxValue, int.MaxValue), Wrap).Height;
        // wrapped words are always drawn by Windows' own hand, on the glass too: measured the same way
        static int Long(string t, Font f) => t.Length == 0 ? 0 : (GlassUi.On ? GlassPen.GdiSize(t, f, Whole) : TextRenderer.MeasureText(t, f, Size.Empty, Whole)).Width;
        const TextFormatFlags Whole = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        // where the markers stand
        public List<RectangleF> MarksForTest()
        {
            var res = new List<RectangleF>();
            if (markName) { int y = 0, h = LineH(name); foreach (var line in Lines(Text, name)) { Add(res, 0, Long(line, name), y, h); y += h; } return res; }
            if (marks == null) return res;
            In(res, Text, name, 0);
            if (!string.IsNullOrEmpty(Note)) In(res, Note, note, NameHeight(Width) + S(3));
            return res;
        }
        void Add(List<RectangleF> to, int from, int until, int y, int h)
        {
            float x = Math.Max(0, from), end = Math.Min(Width, until);
            if (end > x) to.Add(new RectangleF(x, y, end - x, h));
        }
        void In(List<RectangleF> to, string t, Font f, int y)
        {
            int h = LineH(f);
            foreach (var line in OneLine && f == note ? new List<string> { t } : Lines(t, f))
            {
                var hit = new bool[line.Length];
                foreach (var w in marks) for (int i = line.IndexOf(w, StringComparison.OrdinalIgnoreCase); i >= 0; i = line.IndexOf(w, i + 1, StringComparison.OrdinalIgnoreCase)) for (int k = i; k < i + w.Length; k++) hit[k] = true;
                // words typed one after the other and found side by side share one marker
                for (int i = 1; i < line.Length - 1; i++) if (line[i] == ' ' && hit[i - 1] && hit[i + 1]) hit[i] = true;
                for (int i = 0; i < line.Length; i++)
                {
                    if (!hit[i]) continue;
                    int j = i; while (j < line.Length && hit[j]) j++;
                    Add(to, Long(line.Substring(0, i), f), Long(line.Substring(0, j), f), y, h);
                    i = j;
                }
                y += h;
            }
        }
    }
}
