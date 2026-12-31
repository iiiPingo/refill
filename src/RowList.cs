using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // ---------------------------------------------------------------- one list control for every page (Downloads, History,
    // Home's recent moves, Clean up, Left alone, Rules): group headers, rows with an optional checkbox and hover buttons,
    // previews, Explorer-style selection (click, Ctrl+click, Shift+click, Ctrl+A, arrows) and four views (Details, List, Tiles, Large icons).
    class RowItem
    {
        public string Folder;   // the row is this folder: it wears the drawn one, with its newest files in it
        public string Glyph = Glyphs.Folder, Title = "", Sub = "", Right = "";
        public bool Header, Checkable, Check = true, Dim;
        public object Tag;
        List<(string act, string glyph, string tip)> buttons;
        public Func<List<(string act, string glyph, string tip)>> MakeButtons;   // made the first time they're needed (the row is hovered): they may look at the disk
        public List<(string act, string glyph, string tip)> Buttons
        {
            get => buttons ?? (buttons = MakeButtons?.Invoke() ?? new List<(string act, string glyph, string tip)>());
            set => buttons = value;
        }
        public string DragPath;   // drag the row out as a file (copy)
        public float Progress = -1;    // 0..1 draws a thin bar under the text (downloads); -1 = none
        public bool ProgressQuiet;     // paused or waiting: the bar is grey
        public bool Compact;           // one short line (finished downloads): name, then the detail beside it
        public bool Roomy;             // a taller row, so a bar under the words doesn't touch them
        public string Thumb;           // a file to preview in the icon square (a picture, a PDF's page, a video frame, a program's icon)
        public Color Tint = Color.Empty;   // the icon tile in this type's colour (downloads in progress)
        public Color SubColor = Color.Empty;   // the second line in another colour (a move that failed: red)
        public string Key;             // stays the same across refreshes (a download's id, a move's id): selection and bars follow it
    }

    enum RowView { Details, List, Tiles, Icons }

    class RowList : MbControl, IKeepsPlace
    {
        public event Action<RowItem, string> Act;
        public event Action Checked;
        public event Action<RowItem, Point> Menu;   // right-click (or the menu key) on a row; the selection is set first
        public event Action SelectionChanged;
        public event Action<RowItem> LookKey;       // Space looks at the row instead of ticking it, where a list shows files
        public Func<RowItem, string> LookPath;      // the file a row stands for, where that isn't what it drags
        public string PathOf(RowItem r) => LookPath != null ? LookPath(r) : r.DragPath;
        // quick look was on this file last: its row is the one picked, and in sight
        public void LookedAt(string path)
        {
            int i = rows.FindIndex(r => !r.Header && string.Equals(PathOf(r), path, StringComparison.OrdinalIgnoreCase));
            if (i < 0) return;
            if (rows[i].Checkable) focusKey = KeyOf(rows[i]); else if (!IsSelected(rows[i])) ClickSelect(i, Keys.None);
            ShowRow(i); Invalidate();
        }
        public event Action DeleteKey;              // Delete pressed with rows selected (the page decides what that means)
        public event Action<List<string>, bool> FileKeys;   // Ctrl+C / Ctrl+X on rows that stand for files (true = cut)
        public string Empty = "Nothing here.";
        // what a search looks for: marked wherever a row's words have it
        string[] find;
        public string[] Find { get => find; set { if (string.Join(" ", find ?? new string[0]) == string.Join(" ", value ?? new string[0])) return; find = value; Invalidate(); } }
        public bool Scrolls = true;                 // false: the page around it scrolls (Home's recent moves)
        public Action<RowItem> Clicked;             // one plain click on a row, beside its buttons
        string clickedKey;
        List<RowItem> rows = new List<RowItem>();
        readonly SmoothScroller sc;
        readonly Font fName, fSub, fSmallName, fIcon, fBtn, fHead, fCheck, fTile, fBig;
        int hover = -1; string hoverBtn;
        Point downAt; RowItem downRow; bool downWasSelected, dragged;
        string downBtnKey, downBtn;   // the row button the press began on: only a release on that same button presses it
        readonly ToolTip tip = new ToolTip();
        // the row under the mouse lightens in, the one it left fades back; bars glide to each new value instead of jumping
        readonly Tween hoverT, leaveT, pump;
        int left = -1;
        readonly Dictionary<string, double> shown = new Dictionary<string, double>();
        double lastFrame = double.NaN;
        public double ShownForTest(string key) => shown.TryGetValue(key, out var v) ? v : double.NaN;

        // selection, by key so it survives the refreshes (Downloads refreshes twice a second)
        readonly HashSet<string> sel = new HashSet<string>();
        string anchor, focusKey;

        RowView view = RowView.Details;
        public RowView View
        {
            get => view;
            set { if (view == value) return; view = value; laidW = -1; sc.Fit(); sc.JumpTo(0); Invalidate(); }
        }

        public RowList(float scale) : base(scale)
        {
            fName = Theme.UiSemi(10f); fSub = Theme.Body(8.75f); fSmallName = Theme.Word(8.75f); fIcon = Theme.SymbolFont(12f); fBtn = Theme.SymbolFont(10.5f); fHead = Theme.UiSemi(10.5f); fCheck = Theme.SymbolFont(8.5f);
            fTile = Theme.SymbolFont(18f); fBig = Theme.SymbolFont(26f);
            sc = new SmoothScroller(this, () => !Scrolls ? 0 : Total() - Height + (PickShown && Total() > Height ? S(PickBar.Room) : 0)) { S = v => S(v), Top = () => TopRoom };
            hoverT = Tween.For(this, 1); leaveT = Tween.For(this); pump = Tween.For(this);
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }

        public static string ViewName(RowView v) => v == RowView.Details ? "Details" : v == RowView.List ? "List" : v == RowView.Tiles ? "Tiles" : "Large icons";
        public static RowView ParseView(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant()) { case "list": return RowView.List; case "tiles": return RowView.Tiles; case "icons": return RowView.Icons; default: return RowView.Details; }
        }
        public static string ViewGlyph(RowView v) => v == RowView.Details ? "\uE8FD" : v == RowView.List ? "\uE700" : v == RowView.Tiles ? "\uECA5" : "\uE922";
        public static string ViewKey(RowView v) => v.ToString().ToLowerInvariant();

        // a preview finished on the background thread
        void Repaint() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate); } catch (Exception hid) { Log.Hidden(hid); } }

        public IReadOnlyList<RowItem> Rows => rows;
        public void SetRows(IEnumerable<RowItem> list)
        {
            rows = list.ToList();
            checky = rows.Any(r => !r.Header && r.Checkable);
            var keep = new HashSet<string>(rows.Where(r => r.Key != null).Select(r => r.Key));
            foreach (var k in shown.Keys.Where(k => !keep.Contains(k)).ToList()) shown.Remove(k);
            var keys = new HashSet<string>(rows.Where(r => !r.Header).Select(KeyOf));
            int before = sel.Count;
            sel.RemoveWhere(k => !keys.Contains(k));
            if (anchor != null && !keys.Contains(anchor)) anchor = null;
            if (focusKey != null && !keys.Contains(focusKey)) focusKey = null;
            if (left >= rows.Count) left = -1;
            if (hover >= rows.Count) hover = -1;
            laidW = -1;
            sc.Fit(); Invalidate();
            if (sel.Count != before) SelectionChanged?.Invoke();
        }
        public int Down { get => sc.Value; set { if (Scrolls) { LayoutRows(); sc.JumpTo(value); } } }
        public List<string> PickedKeys
        {
            get => sel.ToList();
            set
            {
                if (sel.SetEquals(value)) return;
                // the keys there are, gathered once: looking each one up row by row froze a list of thousands
                var have = new HashSet<string>(rows.Where(r => !r.Header).Select(KeyOf));
                sel.Clear(); foreach (var k in value) if (k != null && have.Contains(k)) sel.Add(k);
                anchor = focusKey = sel.FirstOrDefault(); Invalidate(); SelectionChanged?.Invoke();
            }
        }
        public int Count => rows.Count(r => !r.Header);

        static string KeyOf(RowItem r) => r.Key ?? (r.DragPath ?? r.Glyph + "\u0001" + r.Title);

        // ------------------------------------------------------------ selection
        public IReadOnlyList<RowItem> Selected => rows.Where(r => !r.Header && sel.Contains(KeyOf(r))).ToList();
        public bool IsSelected(RowItem r) => r != null && !r.Header && sel.Contains(KeyOf(r));
        bool checky;
        bool Checky => checky;
        List<int> Items() { var l = new List<int>(); for (int i = 0; i < rows.Count; i++) if (!rows[i].Header) l.Add(i); return l; }

        public void SelectAll()
        {
            if (Checky) { foreach (var r in rows.Where(r => !r.Header && r.Checkable)) r.Check = true; Invalidate(); Checked?.Invoke(); return; }
            sel.Clear(); foreach (var i in Items()) sel.Add(KeyOf(rows[i]));
            Invalidate(); SelectionChanged?.Invoke();
        }
        public bool PicksByClick => Clicked != null;

        // the bar at the foot while rows are picked (not on a list of ticks, or one where a click is the pick)
        bool pickHot, pickDown;
        PickBar pickBar;
        bool PickShown => Scrolls && sel.Count > 0 && Clicked == null && !Checky;
        Rectangle PickBounds(out Rectangle button)
        {
            button = Rectangle.Empty;
            if (!PickShown) return Rectangle.Empty;
            PickBar.Layout(PickBar.InSight(this), sel.Count, fSub, s, out var bar, out button);
            return bar;
        }
        public Rectangle PickButtonForTest { get { PickBounds(out var b); return b; } }
        public void ClearSelection() { if (sel.Count == 0) return; sel.Clear(); Invalidate(); SelectionChanged?.Invoke(); }
        public void Select(RowItem r, bool add = false)
        {
            if (!add) sel.Clear();
            if (r != null && !r.Header) { sel.Add(KeyOf(r)); anchor = focusKey = KeyOf(r); }
            Invalidate(); SelectionChanged?.Invoke();
        }

        int IndexOfKey(string k) { if (k == null) return -1; for (int i = 0; i < rows.Count; i++) if (!rows[i].Header && KeyOf(rows[i]) == k) return i; return -1; }

        // a click with the keys Explorer uses: plain picks one, Ctrl adds or takes away, Shift picks the run from the last one clicked
        void ClickSelect(int i, Keys mods)
        {
            var r = rows[i]; string k = KeyOf(r);
            bool ctrl = (mods & Keys.Control) != 0, shift = (mods & Keys.Shift) != 0;
            if (shift && IndexOfKey(anchor) >= 0)
            {
                if (!ctrl) sel.Clear();
                int a = IndexOfKey(anchor), lo = Math.Min(a, i), hi = Math.Max(a, i);
                for (int x = lo; x <= hi; x++) if (!rows[x].Header) sel.Add(KeyOf(rows[x]));
            }
            else if (ctrl) { if (!sel.Remove(k)) sel.Add(k); anchor = k; }
            else { sel.Clear(); sel.Add(k); anchor = k; }
            focusKey = k;
            Invalidate();
            SelectionChanged?.Invoke();
        }
        public void ClickForTest(RowItem r, Keys mods) { int i = rows.IndexOf(r); if (i >= 0) ClickSelect(i, mods); }
        public void KeyForTest(Keys k) => OnKeyDown(new KeyEventArgs(k));
        // a left press at one point and its release at another, as the mouse does
        public void PressForTest(Point down, Point up)
        {
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, down.X, down.Y, 0));
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, up.X, up.Y, 0));
        }
        public void PressDownForTest(Point down) => OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, down.X, down.Y, 0));
        public void ReleaseOnlyForTest(Point up) => OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, up.X, up.Y, 0));
        public Rectangle BtnRectForTest(RowItem r, string act)
        {
            LayoutRows();
            int i = rows.IndexOf(r);
            if (i < 0) return Rectangle.Empty;
            for (int k = 0; k < r.Buttons.Count; k++) if (r.Buttons[k].act == act) return Btn(Row(i), k, r.Buttons.Count);
            return Rectangle.Empty;
        }

        // ------------------------------------------------------------ layout: a rectangle per row, in content coordinates
        readonly List<Rectangle> rects = new List<Rectangle>();
        int laidW = -1, total, cols = 1;
        bool Grid => view == RowView.Tiles || view == RowView.Icons;
        int Gap => S(6);
        // room above the first row, for controls that float over the list's top edge
        int topRoom;
        public int TopRoom { get => topRoom; set { if (topRoom == value) return; topRoom = value; laidW = -1; Invalidate(); } }

        int H(RowItem r) => r.Header ? S(40) : r.Compact || view == RowView.List ? S(44) : r.Roomy ? S(66) : S(58);
        public int RowHeight(RowItem r) => H(r);

        void LayoutRows()
        {
            int w = Math.Max(S(60), Width - S(14));
            if (laidW == w && rects.Count == rows.Count) return;
            laidW = w; rects.Clear();
            int y = TopRoom;
            if (!Grid)
            {
                foreach (var r in rows) { int h = H(r); rects.Add(new Rectangle(0, y, w, h - (r.Header ? 0 : Gap))); y += h; }
                total = y; cols = 1; return;
            }
            int cw0 = view == RowView.Tiles ? S(290) : S(128), ch = view == RowView.Tiles ? S(78) : S(150);
            cols = Math.Max(1, (w + Gap) / (cw0 + Gap));
            int cw = (w - (cols - 1) * Gap) / cols;
            int col = 0;
            foreach (var r in rows)
            {
                if (r.Header)
                {
                    if (col > 0) { y += ch + Gap; col = 0; }
                    rects.Add(new Rectangle(0, y, w, S(40))); y += S(40);
                    continue;
                }
                rects.Add(new Rectangle(col * (cw + Gap), y, cw, ch));
                if (++col == cols) { col = 0; y += ch + Gap; }
            }
            if (col > 0) y += ch + Gap;
            total = y;
        }
        int Total() { LayoutRows(); return total; }
        public IReadOnlyList<RowItem> RowsForTest => rows;
        public Rectangle RectForTest(int i) { LayoutRows(); return rects[i]; }
        public int ColumnsForTest { get { LayoutRows(); return cols; } }
        Rectangle Row(int i) { LayoutRows(); var r = rects[i]; r.Y -= Scrolls ? sc.Value : 0; return r; }

        Rectangle Box(Rectangle r, bool header)
        {
            if (header) return new Rectangle(r.X + S(2), r.Y + (r.Height - S(20)) / 2, S(20), S(20));
            if (Grid) return new Rectangle(r.X + S(8), r.Y + S(8), S(20), S(20));
            return new Rectangle(r.X + S(14), r.Y + (r.Height - S(20)) / 2, S(20), S(20));
        }
        // the row's buttons sit edge to edge in one slim pill: button k of n, counted from the right
        Rectangle Btn(Rectangle row, int k, int n)
        {
            int pad = S(3), edge = view == RowView.Icons ? S(4) : S(8);
            int bw = Math.Min(S(30), (row.Width - 2 * edge - 2 * pad) / Math.Max(1, n)), bh = Math.Min(S(28), row.Height - S(10));
            int y = view == RowView.Icons ? row.Y + S(6) : view == RowView.Tiles ? row.Bottom - S(6) - pad - bh : row.Y + (row.Height - bh) / 2;
            return new Rectangle(row.Right - edge - pad - (k + 1) * bw, y, bw, bh);
        }
        Rectangle Pill(Rectangle row, int n) => Rectangle.Inflate(Rectangle.Union(Btn(row, 0, n), Btn(row, n - 1, n)), S(3), S(3));

        // a header's checkbox mirrors the rows under it
        IEnumerable<RowItem> Under(int header) { for (int k = header + 1; k < rows.Count && !rows[k].Header; k++) yield return rows[k]; }

        void DrawBox(Graphics g, Rectangle b, bool on, bool partial)
        {
            if (on || partial) Theme.AccentFill(g, b, S(5));
            else { Theme.Fill(g, b, Theme.Card, S(5)); Theme.Stroke(g, b, Theme.Sub, S(5), Math.Max(1, s)); }
            if (on) Icons.Glyph(g, Glyphs.Check, fCheck, b, Theme.Ink);
            else if (partial) Theme.Fill(g, new Rectangle(b.X + S(5), b.Y + b.Height / 2 - S(1), b.Width - S(10), S(2)), Theme.Ink, S(1));
        }

        // the icon square: the file's preview, or its type's glyph on a tile
        // a zip, 7z or rar wears the archive icon Explorer shows (by its name: nothing is read off the disk to paint)
        static bool ArchiveRow(RowItem it) => !it.Dim && !it.Header && it.Glyph != Glyphs.Folder && Unpack.IsArchive(it.DragPath ?? it.Title);
        public static bool ArchiveRowForTest(RowItem it) => ArchiveRow(it);
        void DrawIcon(Graphics g, RowItem it, Rectangle ic, Font glyph, float radius)
        {
            if (it.Folder != null)
            {
                var room = RectangleF.Inflate(ic, S(3), S(3));
                FolderArt.Draw(g, room, FolderPeek.Get(it.Folder, Repaint), FolderArt.Lift(g, this, it.Folder, hover >= 0 && hover < rows.Count && ReferenceEquals(rows[hover], it)), Repaint, it.Dim);
                return;
            }
            if (ArchiveRow(it)) { Theme.DrawIcon(g, ArchiveIcon.Get(ic.Width), ic, 1); return; }   // recorded for the glass; DrawImage is not
            var thumb = it.Thumb != null ? RowThumbs.Get(it.Thumb, ic.Width, Repaint) : null;
            if (thumb == null && it.Thumb != null && RowThumbs.Coming(it.Thumb, ic.Width) && GlassPen.Of(g) != null) { Kit.Rec(g, q => q.Loading(ic, radius)); return; }
            if (thumb != null) { RowThumbs.Draw(g, thumb, ic, radius); return; }
            bool tint = it.Tint != Color.Empty && !it.Dim;
            if (it.Dim) Theme.Fill(g, ic, Theme.CardSoft, radius);
            else
            {
                // a tile of the type's colour, lit from the top like the rest of the glass
                var c = tint ? it.Tint : Theme.Accent;
                Kit.Grad(g, ic, radius, Color.FromArgb(Theme.IsLight ? 52 : 74, c), Color.FromArgb(Theme.IsLight ? 26 : 34, c), false);
                // no outline: a gold ring round every row's icon read as every row being selected (Dec 17)
            }
            Icons.Glyph(g, it.Glyph, glyph, ic, it.Dim ? Theme.Dim : tint ? it.Tint : Theme.AccentText);
        }

        void DrawBar(Graphics g, RowItem it, Rectangle bar, double dt)
        {
            Theme.Fill(g, bar, Theme.Track, bar.Height / 2);
            int w = (int)(bar.Width * BarValue(it, dt));
            if (w <= 0) return;
            var fill = new Rectangle(bar.X, bar.Y, Math.Max(bar.Height, w), bar.Height);
            if (it.ProgressQuiet) Theme.Fill(g, fill, Theme.Dim, bar.Height / 2);
            else
            {
                if (!Theme.IsLight) Theme.Halo(g, fill, bar.Height / 2f, Theme.Accent, S(2), 70);
                if (GlassPen.Of(g) != null) Kit.Fill(g, fill, bar.Height / 2f, Theme.Accent);
                else Kit.Grad(g, fill, bar.Height / 2f, Theme.Mix(Theme.Accent, Theme.Partner, 0.35f), Theme.Mix(Theme.Accent, Color.White, 0.18f), true);
            }
        }

        // the bar's drawn value: eases toward the real one (time-based), lands at once with animations off or going backwards
        float BarValue(RowItem it, double dt)
        {
            double target = Math.Min(1f, it.Progress);
            if (it.Key == null || !Anim.Enabled) { if (it.Key != null) shown[it.Key] = target; return (float)target; }
            double v = shown.TryGetValue(it.Key, out var was) ? Ease.Follow(was, target, dt) : target;
            shown[it.Key] = v;
            if (v != target && !pump.Running) { pump.Snap(0); pump.To(1, 150); }   // keep frames coming until it lands
            return (float)v;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            if (rows.Count == 0) { Ux.Text(g, Empty, fSub, new Rectangle(0, TopRoom, Width, S(40)), Theme.Dim, Ux.L); return; }
            double now = Anim.Now, dt = double.IsNaN(lastFrame) ? 0 : Math.Min(250, now - lastFrame);
            lastFrame = now;
            LayoutRows();
            var pen = GlassPen.Of(g);
            float rad = pen != null ? S(15) : S(10);
            var ends = default(GlassPen.Ends); int first = -1;
            bool focused = Ring;   // the row frame shows only after the keyboard was used (FocusRing)
            using (Scrolls ? ListEnds.Fade(g, this, new Rectangle(0, 0, Width, Height), sc.Value, Total() - Height - sc.Value, s) : null)
            for (int i = 0; i < rows.Count; i++)
            {
                var it = rows[i];
                var r = Row(i);
                if (r.Bottom < 0) continue;
                if (pen != null) { if (first < 0) { first = i; ends = pen.Soft; } pen.Soft = ends; }
                if (pen != null && r.Bottom < -S(8)) continue;
                if (r.Top > Height) { if (Grid) continue; break; }
                if (it.Header)
                {
                    int x = r.X;
                    if (it.Checkable)
                    {
                        int all = 0, n = 0;
                        foreach (var u in Under(i)) if (u.Checkable) { all++; if (u.Check) n++; }
                        DrawBox(g, Box(r, true), n > 0 && n == all, n > 0 && n < all);
                        x += S(32);
                    }
                    Ux.Text(g, it.Title, fHead, new Rectangle(x, r.Y, r.Width - x - S(160), r.Height), Theme.Text, Ux.L);
                    Ux.Text(g, it.Right, fSub, new Rectangle(r.Right - S(220), r.Y, S(210), r.Height), Theme.Sub, Ux.R);
                    continue;
                }
                double lift = i == hover ? hoverT.Value : i == left ? leaveT.Value : 0;
                bool picked = sel.Contains(KeyOf(it));
                var bg = Theme.MixA(Theme.P.GCard, Theme.P.GCardHover, lift);
                // on the glass the light rests on the row under the mouse (a tile also gets a shadow). Nothing in it moves:
                // the words stay sharp and the buttons are drawn exactly where a click lands
                if (pen != null)
                {
                    float up = pen.Glide(KeyOf(it), 1, i == hover ? 1 : 0, 16, .55f);
                    pen.Soft = ends.Near(focused && KeyOf(it) == focusKey ? 1 : up);
                    if (up > .01f && Grid) pen.Shadow(r, rad, S(6) * up, S(8), .3f * up);
                }
                Kit.Hover(g, r, rad, i == hover && hoverBtn == null && Does(it), KeyOf(it));
                Theme.Tile(g, r, bg, rad, s);
                if (picked)
                {
                    if (pen != null) Kit.Fill(g, r, rad, Kit.Alpha(Theme.Accent, .16));
                    else Kit.Grad(g, r, S(10), Color.FromArgb(Theme.IsLight ? 46 : 58, Theme.Accent), Color.FromArgb(Theme.IsLight ? 16 : 20, Theme.Accent), true);
                    // the kit's chosen item (Card nav): a tinted fill with the Edge outline, not a gold frame
                    if (pen == null) Kit.Stroke(g, new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), S(10), Theme.KitEdge, Math.Max(1, s));
                }
                // the keyboard's row only, and only after the keyboard was used (the kit's focus ring: Sub, 1 px, just inside)
                if (focused && KeyOf(it) == focusKey) Kit.Stroke(g, new RectangleF(r.X + S(1.5f), r.Y + S(1.5f), r.Width - S(3), r.Height - S(3)), S(9), Theme.Sub, Math.Max(1, s));
                var buttons = i == hover ? it.Buttons : new List<(string act, string glyph, string tip)>();

                if (view == RowView.Icons) PaintIcon(g, it, r, buttons, dt);
                else if (view == RowView.Tiles) PaintTile(g, it, r, buttons, dt);
                else PaintRow(g, it, r, buttons, dt);

                if (buttons.Count > 0) DrawButtons(g, pen, it, r, buttons);
            }
            (pickBar ?? (pickBar = new PickBar(this))).Draw(g, PickBar.InSight(this), sel.Count, PickShown, fSub, s, pickHot, pickDown && pickHot && (MouseButtons & MouseButtons.Left) != 0);
            if (Scrolls) sc.DrawBar(g);
        }

        // a greyed line that only tells something ("Nothing to compare with yet") stays calm
        public RowItem HoverForTest => hover >= 0 && hover < rows.Count ? rows[hover] : null;
        static bool Does(RowItem it) => !it.Dim || it.Checkable || it.DragPath != null || it.Buttons.Count > 0;

        // the hovered row's pill, fading in: how far along it is
        float PillShow(GlassPen pen, RowItem it) => pen != null ? Math.Max(0, Math.Min(1, pen.Glide(pen.Host.Row(this, "pill " + KeyOf(it)), 0, 1, 32, 1, 0))) : (float)Ease.Clamp01(hoverT.Value);

        // one glass capsule, bare icons in it; the lens glides between these buttons only
        void DrawButtons(Graphics g, GlassPen pen, RowItem it, Rectangle r, List<(string act, string glyph, string tip)> buttons)
        {
            int n = buttons.Count;
            float show = PillShow(pen, it);
            var pill = Pill(r, n);
            Kit.Fill(g, pill, pill.Height / 2f, Kit.Alpha(Theme.Bg, .55 * show));
            Kit.Fill(g, pill, pill.Height / 2f, Kit.Alpha(Color.White, .09 * show));
            Kit.Stroke(g, pill, pill.Height / 2f, pen != null ? Kit.Alpha(Color.White, .14 * show) : Kit.Alpha(Theme.KitEdge, show), Math.Max(1, s));
            for (int k = 0; k < n; k++)
            {
                var br = Btn(r, k, n);
                bool on = hoverBtn == buttons[k].act;
                pen?.Spot(br, br.Height / 2f, on, .75f, "pill " + KeyOf(it));
                if (on && pen == null) Kit.Fill(g, br, br.Height / 2f, Theme.BtnHover);
                Icons.Glyph(g, buttons[k].glyph, fBtn, br, Kit.Alpha(on ? Theme.Text : k == n - 1 ? Theme.AccentText : Theme.Sub, show));
            }
        }

        // the time or size at the end of a row slides left to stay in view beside the pill
        int DateRight(Graphics g, RowItem it, Rectangle r, int n) => n == 0 ? r.Right - S(12) : (int)Math.Round(Ease.Lerp(r.Right - S(12), Pill(r, n).X - S(10), PillShow(GlassPen.Of(g), it)));

        void PaintRow(Graphics g, RowItem it, Rectangle r, List<(string act, string glyph, string tip)> buttons, double dt)
        {
            bool compact = it.Compact || view == RowView.List;
            int tx = r.X + S(12);
            if (it.Checkable) { DrawBox(g, Box(r, false), it.Check, false); tx = r.X + S(46); }
            int isz = compact ? S(26) : S(32);
            var ic = new Rectangle(tx, r.Y + (r.Height - isz) / 2, isz, isz);
            DrawIcon(g, it, ic, compact ? fBtn : fIcon, compact ? S(6) : S(8));
            // the words only give up room when the pill and the date would otherwise sit on them
            int textR = r.Right - S(110), dateW = 0;
            if (buttons.Count > 0)
            {
                dateW = string.IsNullOrEmpty(it.Right) ? 0 : Math.Min(S(110), Ux.Wide(it.Right, fSub) + S(4));
                textR = Math.Min(textR, Pill(r, buttons.Count).X - S(10) - dateW - (dateW > 0 ? S(8) : 0));
            }
            tx = ic.Right + S(12);
            Color subC = it.SubColor != Color.Empty ? it.SubColor : Theme.Sub;
            if (compact)
            {
                // name first, the detail after it in grey, both on the one line
                int room = Math.Max(0, textR - tx);
                int nameW = Math.Min(Ux.Wide(it.Title, fName) + S(2), it.Sub.Length > 0 ? room * 2 / 3 : room);
                Marker.Line(g, it.Title, fName, new Rectangle(tx, r.Y, nameW, r.Height), it.Dim ? Theme.Sub : Theme.Text, Ux.L, find, s);
                if (it.Sub.Length > 0 && room - nameW > S(40))
                    Marker.Line(g, it.Sub, fSub, new Rectangle(tx + nameW + S(10), r.Y, room - nameW - S(10), r.Height), subC, Ux.L, find, s);
            }
            else
            {
                Marker.Line(g, it.Title, fName, new Rectangle(tx, r.Y + S(8), textR - tx, S(22)), it.Dim ? Theme.Sub : Theme.Text, Ux.L, find, s);
                Marker.Line(g, it.Sub, fSub, new Rectangle(tx, r.Y + S(29), textR - tx, S(18)), subC, Ux.L, find, s);
            }
            if (it.Progress >= 0)
                DrawBar(g, it, new Rectangle(tx, r.Bottom - S(7), Math.Max(S(20), (buttons.Count == 0 ? r.Right - S(14) : textR) - tx), Math.Max(2, S(3))), dt);
            int dr = DateRight(g, it, r, buttons.Count);
            Ux.Text(g, it.Right, fSub, new Rectangle(dr - S(98), r.Y, S(98), r.Height), Theme.Dim, Ux.R);
        }

        // Tiles: a bigger preview on the left, the name, the detail and the time under it
        void PaintTile(Graphics g, RowItem it, Rectangle r, List<(string act, string glyph, string tip)> buttons, double dt)
        {
            int isz = S(56);
            var ic = new Rectangle(r.X + S(10), r.Y + (r.Height - isz) / 2, isz, isz);
            DrawIcon(g, it, ic, fTile, S(10));
            if (it.Checkable) DrawBox(g, new Rectangle(ic.X - S(2), ic.Y - S(2), S(20), S(20)), it.Check, false);
            int tx = ic.Right + S(12), tw = r.Right - S(10) - tx;
            Color subC = it.SubColor != Color.Empty ? it.SubColor : Theme.Sub;
            Marker.Line(g, it.Title, fName, new Rectangle(tx, r.Y + S(9), tw, S(22)), it.Dim ? Theme.Sub : Theme.Text, Ux.L, find, s);
            Marker.Line(g, it.Sub, fSub, new Rectangle(tx, r.Y + S(30), tw, S(18)), subC, Ux.L, find, s);
            int lineR = buttons.Count > 0 ? Pill(r, buttons.Count).X - S(6) : r.Right - S(10);
            if (it.Progress >= 0) DrawBar(g, it, new Rectangle(tx, r.Bottom - S(16), Math.Max(S(20), lineR - tx), Math.Max(2, S(3))), dt);
            else Ux.Text(g, it.Right, fSub, new Rectangle(tx, r.Y + S(48), Math.Max(0, lineR - tx), S(18)), Theme.Dim, Ux.L);
        }

        // Large icons: the preview on top, the name under it (two lines), like Explorer's
        void PaintIcon(Graphics g, RowItem it, Rectangle r, List<(string act, string glyph, string tip)> buttons, double dt)
        {
            int isz = Math.Min(S(92), r.Width - S(20));
            var ic = new Rectangle(r.X + (r.Width - isz) / 2, r.Y + S(10), isz, isz);
            DrawIcon(g, it, ic, fBig, S(10));
            if (it.Checkable) DrawBox(g, Box(r, false), it.Check, false);
            int ty = ic.Bottom + S(6);
            if (it.Progress >= 0) { DrawBar(g, it, new Rectangle(ic.X, ic.Bottom - S(8), ic.Width, Math.Max(2, S(4))), dt); }
            var named = new Rectangle(r.X + S(6), ty, r.Width - S(12), r.Bottom - ty - S(4));
            if (Marker.Spans(it.Title, find).Count > 0) Marker.Two(g, it.Title, fSmallName, named, it.Dim ? Theme.Sub : Theme.Text, find, s);
            else Ux.Text(g, it.Title, fSmallName, named, it.Dim ? Theme.Sub : Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
        }

        // ------------------------------------------------------------ mouse
        int HitRow(Point p)
        {
            LayoutRows();
            if (rects.Count == 0) return -1;
            int cy = p.Y + (Scrolls ? sc.Value : 0);
            int lo = 0, hi = rects.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (rects[mid].Bottom <= cy) lo = mid + 1;
                else hi = mid;
            }
            for (int i = lo; i < rects.Count && rects[i].Y <= cy; i++)
                if (rects[i].Contains(p.X, cy)) return i;
            return -1;
        }
        public int HitRowForTest(Point p) => HitRow(p);
        string HitBtn(int i, Point p)
        {
            if (i < 0 || rows[i].Header) return null;
            for (int k = 0; k < rows[i].Buttons.Count; k++) if (Btn(Row(i), k, rows[i].Buttons.Count).Contains(p)) return rows[i].Buttons[k].act;
            return null;
        }
        bool HitBox(int i, Point p)
        {
            if (i < 0 || !rows[i].Checkable) return false;
            var r = Row(i);
            if (rows[i].Header) return Box(r, true).Contains(p);
            if (Grid) { var b = Box(r, false); b.Inflate(S(6), S(6)); return b.Contains(p); }
            return new Rectangle(r.X, r.Y, S(44), r.Height).Contains(p);
        }

        // the files a drag carries: every selected row that has one, or just the row under the mouse
        string[] DragFiles(RowItem from)
        {
            var list = IsSelected(from) ? Selected.Where(r => r.DragPath != null).Select(r => r.DragPath) : new[] { from.DragPath };
            return list.Where(f => f != null && Paths.Exists(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) return;
            if (PickShown && downRow == null && PickBounds(out var pickBtn).Contains(e.Location))
            {
                bool hot = pickBtn.Contains(e.Location);
                Cursor = hot ? Cursors.Hand : Cursors.Default;
                if (hot != pickHot || hover >= 0) { pickHot = hot; hover = -1; hoverBtn = null; Hints.Set(tip, this, ""); Invalidate(); }
                return;
            }
            if (pickHot) { pickHot = false; Invalidate(); }
            if (e.Button == MouseButtons.Left && downRow?.DragPath != null &&
                (Math.Abs(e.X - downAt.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - downAt.Y) > SystemInformation.DragSize.Height))
            {
                var from = downRow; downRow = null; dragged = true;
                var files = DragFiles(from);
                if (files.Length > 0) try { DoDragDrop(new DataObject(DataFormats.FileDrop, files), DragDropEffects.Copy); } catch (Exception ex) { Log.Crash(ex); }
                return;
            }
            int h = HitRow(e.Location); string hb = HitBtn(h, e.Location);
            if (h >= 0 && rows[h].Header) h = -1;
            if (h != hover || hb != hoverBtn)
            {
                if (h != hover) RowHover(h);
                hoverBtn = hb;
                Cursor = hb != null || HitBox(h, e.Location) ? Cursors.Hand : Cursors.Default;
                var b = h >= 0 ? rows[h].Buttons.FirstOrDefault(x => x.act == hb) : default;
                // a button's hint sits by the button; a row's by the row's right end, clear of its name
                Rectangle? about = null;
                if (h >= 0) about = hb != null ? Btn(Row(h), rows[h].Buttons.FindIndex(x => x.act == hb), rows[h].Buttons.Count) : new Rectangle(Row(h).Right - S(60), Row(h).Y, S(50), Row(h).Height);
                Hints.Set(tip, this, hb != null ? b.tip : h >= 0 && rows[h].DragPath != null ? (sel.Count > 1 && IsSelected(rows[h]) ? "Drag the " + sel.Count + " selected files into a folder or a chat" : "Drag it into a folder or a chat, or use Copy") : "", about);
                Invalidate();
            }
        }
        void RowHover(int h)
        {
            if (hover >= 0) { left = hover; leaveT.Snap(hoverT.Value); leaveT.Hover(false); }
            hover = h;
            if (h >= 0) { hoverT.Snap(0); hoverT.Hover(true); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); if (hover != -1) RowHover(-1); hoverBtn = null; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (sc.MouseDown(e)) return;
            if (CanFocus && !Focused) Focus();
            pickDown = PickShown && PickBounds(out _).Contains(e.Location);
            if (pickDown) Invalidate();
            if (pickDown) { downRow = null; downBtn = downBtnKey = null; return; }
            int h = HitRow(e.Location);
            dragged = false;
            downRow = h >= 0 && !rows[h].Header && HitBtn(h, e.Location) == null ? rows[h] : null;
            downBtn = e.Button == MouseButtons.Left ? HitBtn(h, e.Location) : null;
            downBtnKey = downBtn != null ? KeyOf(rows[h]) : null;
            downAt = e.Location;
            downWasSelected = downRow != null && IsSelected(downRow);
            // selection happens on press, as in Explorer; a press on a row that's already picked waits for the release
            // (it may be the start of dragging the whole selection)
            if (e.Button == MouseButtons.Left && downRow != null && !downRow.Checkable && !(downWasSelected && ModifierKeys == Keys.None)) ClickSelect(h, ModifierKeys);
            else if (e.Button == MouseButtons.Left && h < 0 && ModifierKeys == Keys.None) ClearSelection();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            var was = downRow; downRow = null;
            string wasBtn = downBtn, wasBtnKey = downBtnKey; downBtn = downBtnKey = null;
            if (sc.MouseUp(e)) return;
            if (pickDown)
            {
                pickDown = false; Invalidate();
                if (e.Button == MouseButtons.Left && PickShown) { PickBounds(out var button); if (button.Contains(e.Location)) { pickHot = false; ClearSelection(); } }
                return;
            }
            if (e.Button == MouseButtons.Right && Menu != null)
            {
                int hr = HitRow(e.Location);
                if (hr >= 0 && !rows[hr].Header)
                {
                    if (!rows[hr].Checkable && !IsSelected(rows[hr])) ClickSelect(hr, Keys.None);   // right-click on another row picks it, as Explorer does
                    focusKey = KeyOf(rows[hr]);
                    Menu(rows[hr], e.Location);
                }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            int h = HitRow(e.Location);
            if (h < 0) return;
            string b = HitBtn(h, e.Location);
            // a button acts only when it was pressed and released on the same row: the list refreshes under the mouse (a new
            // download joins the top), and a release that lands on another row's Show in folder must not open Explorer
            if (b != null) { if (b == wasBtn && KeyOf(rows[h]) == wasBtnKey) { if (b == "open") OpenRow(rows[h]); else Act?.Invoke(rows[h], b); } return; }
            if (Clicked != null && !rows[h].Checkable && was == rows[h] && !dragged && ModifierKeys == Keys.None) { clickedKey = KeyOf(rows[h]); ClickSelect(h, Keys.None); Clicked(rows[h]); return; }
            if (!rows[h].Checkable && was == rows[h] && downWasSelected && !dragged && ModifierKeys == Keys.None) { ClickSelect(h, Keys.None); return; }
            if (rows[h].Checkable && (HitBox(h, e.Location) || (!rows[h].Header && was == rows[h])))
            {
                if (rows[h].Header) { var under = Under(h).Where(u => u.Checkable).ToList(); bool all = under.All(u => u.Check); foreach (var u in under) u.Check = !all; }
                else CheckClick(h, ModifierKeys);
                Invalidate();
                Checked?.Invoke();
            }
        }
        // checkbox lists: a click ticks one; Shift+click ticks (or unticks) the whole run from the last one clicked
        void CheckClick(int h, Keys mods)
        {
            bool to = !rows[h].Check;
            int a = IndexOfKey(anchor);
            if ((mods & Keys.Shift) != 0 && a >= 0)
            {
                int lo = Math.Min(a, h), hi = Math.Max(a, h);
                for (int x = lo; x <= hi; x++) if (!rows[x].Header && rows[x].Checkable) rows[x].Check = to;
            }
            else rows[h].Check = to;
            anchor = focusKey = KeyOf(rows[h]);
        }
        public void CheckClickForTest(RowItem r, Keys mods) { int i = rows.IndexOf(r); if (i >= 0) { CheckClick(i, mods); Checked?.Invoke(); } }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int h = HitRow(e.Location);
            if (PickShown && PickBounds(out _).Contains(e.Location)) return;
            // the first click may have moved the page: only the row that got it is opened
            if (h >= 0 && !rows[h].Header && HitBtn(h, e.Location) == null && !rows[h].Checkable && (Clicked == null || KeyOf(rows[h]) == clickedKey)) OpenRow(rows[h]);
        }

        void OpenRow(RowItem r) => Act?.Invoke(r, "open");
        public void DoubleClickForTest(RowItem r)
        {
            LayoutRows(); int i = rows.IndexOf(r); if (i < 0) return;
            var row = Row(i); var at = new MouseEventArgs(MouseButtons.Left, 2, row.X + row.Width / 2, row.Y + row.Height / 2, 0);
            OnMouseDown(at); OnMouseDoubleClick(at); OnMouseUp(at);
        }

        // ------------------------------------------------------------ keys: arrows move, Shift stretches, Ctrl+A, Esc, Enter, Delete, the menu key
        protected override bool IsInputKey(Keys k)
        {
            switch (k & Keys.KeyCode) { case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right: case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown: return true; }
            return base.IsInputKey(k);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            var items = Items();
            if (items.Count == 0) return;
            if (e.Control && e.KeyCode == Keys.A) { SelectAll(); e.Handled = e.SuppressKeyPress = true; return; }
            if (e.Control && !e.Alt && (e.KeyCode == Keys.C || e.KeyCode == Keys.X) && FileKeys != null)
            {
                var chosen = Selected.ToList();
                int f = IndexOfKey(focusKey);
                if (chosen.Count == 0 && f >= 0 && rows[f].Checkable) chosen.Add(rows[f]);   // tick lists pick no rows: the one the keys are on
                var files = chosen.Where(r => r.DragPath != null && Paths.Exists(r.DragPath)).Select(r => r.DragPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (files.Count > 0) FileKeys(files, e.KeyCode == Keys.X);
                e.Handled = e.SuppressKeyPress = true; return;
            }
            if (e.KeyCode == Keys.Escape && sel.Count > 0) { ClearSelection(); e.Handled = true; return; }
            int at = items.IndexOf(IndexOfKey(focusKey));
            if (e.KeyCode == Keys.Enter && at >= 0 && !rows[items[at]].Checkable) { OpenRow(rows[items[at]]); e.Handled = e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Space && at >= 0 && LookKey != null && !rows[items[at]].Header && (LookPath != null || rows[items[at]].DragPath != null)) { LookKey(rows[items[at]]); e.Handled = e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Space && at >= 0 && rows[items[at]].Checkable) { CheckClick(items[at], e.Modifiers); Invalidate(); Checked?.Invoke(); e.Handled = e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Delete && sel.Count > 0) { DeleteKey?.Invoke(); e.Handled = true; return; }
            if ((e.KeyCode == Keys.Apps || e.Shift && e.KeyCode == Keys.F10) && at >= 0 && Menu != null)
            {
                var r = Row(items[at]); Menu(rows[items[at]], new Point(r.X + S(40), r.Y + r.Height / 2)); e.Handled = true; return;
            }
            int step = 0, per = Grid ? cols : 1;
            switch (e.KeyCode)
            {
                case Keys.Down: step = per; break;
                case Keys.Up: step = -per; break;
                case Keys.Right: step = Grid ? 1 : 0; break;
                case Keys.Left: step = Grid ? -1 : 0; break;
                case Keys.PageDown: step = Math.Max(1, Height / S(58)) * per; break;
                case Keys.PageUp: step = -Math.Max(1, Height / S(58)) * per; break;
                case Keys.Home: step = -items.Count; break;
                case Keys.End: step = items.Count; break;
                default: return;
            }
            if (step == 0) return;
            int to = at < 0 ? (step > 0 ? 0 : items.Count - 1) : Math.Max(0, Math.Min(items.Count - 1, at + step));
            int idx = items[to];
            if (rows[idx].Checkable) { anchor = e.Shift ? anchor : KeyOf(rows[idx]); focusKey = KeyOf(rows[idx]); }
            else if (e.Shift) ClickSelect(idx, Keys.Shift | (e.Control ? Keys.Control : Keys.None));
            else if (e.Control) { focusKey = KeyOf(rows[idx]); }
            else ClickSelect(idx, Keys.None);
            if (e.Shift && rows[idx].Checkable) focusKey = KeyOf(rows[idx]);
            ShowRow(idx);
            Invalidate();
            e.Handled = true;
        }

        // scrolls just enough to show a row
        void ShowRow(int i)
        {
            if (!Scrolls) return;
            LayoutRows();
            var r = rects[i];
            if (r.Top - TopRoom < sc.Value) sc.JumpTo(r.Top - TopRoom - S(4));
            else if (r.Bottom > sc.Value + Height) sc.JumpTo(r.Bottom - Height + S(8));
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        // A list inside a scrolling page takes the wheel for itself. The page gets it only when the list has nothing left that
        // way and it stopped a moment ago, so the flick that reached the end doesn't jump on into the page. Only a notch that
        // moved the list counts: a wheel that keeps turning at the end must not hold the page back for as long as it turns
        long wheeled = long.MinValue / 2;
        public const int HandOverMs = 250;
        internal Func<long> Clock = () => System.Diagnostics.Stopwatch.GetTimestamp() / (System.Diagnostics.Stopwatch.Frequency / 1000);   // tests
        public bool CanWheel => Scrolls && Total() > Height;
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int max = Scrolls ? Math.Max(0, Total() - Height) : 0;
            if (max == 0) return;
            long now = Clock();
            bool atEnd = e.Delta > 0 ? sc.Going <= 0 : sc.Going >= max;
            if (atEnd && now - wheeled >= HandOverMs) return;   // the page's now
            if (!atEnd) { if (sc.Wheel(e.Delta, S(58) * 1.5f)) wheeled = now; }
            if (e is HandledMouseEventArgs h) h.Handled = true;
        }
        // the wheel turned somewhere that has nothing to scroll of its own
        public void WheelFrom(int delta) => OnMouseWheel(new HandledMouseEventArgs(MouseButtons.None, 0, 1, 1, delta));
        public bool WheelForTest(int delta) { var e = new HandledMouseEventArgs(MouseButtons.None, 0, 1, 1, delta); OnMouseWheel(e); return e.Handled; }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); laidW = -1; sc.Fit(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { sc.Dispose(); tip.Dispose(); foreach (var f in new[] { fName, fSmallName, fSub, fIcon, fBtn, fHead, fCheck, fTile, fBig }) f?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------- the View button every list page has (Explorer's View menu)
    static class ListViews
    {
        public static readonly RowView[] All = { RowView.Details, RowView.List, RowView.Tiles, RowView.Icons };

        // views are kept per page in settings.ini: views=downloads:tiles|history:list
        public static RowView Get(Settings st, string page)
        {
            foreach (var part in (st.Views ?? "").Split('|'))
            {
                int c = part.IndexOf(':');
                if (c > 0 && string.Equals(part.Substring(0, c), page, StringComparison.OrdinalIgnoreCase)) return RowList.ParseView(part.Substring(c + 1));
            }
            return First(page);
        }
        // the Gallery starts as cards, the other pages as Details
        static RowView First(string page) => page == "gallery" ? RowView.Icons : RowView.Details;

        // before 3.3 each Gallery pill kept its own view; the one written last is the one he changed last
        public static string Tidy(string views)
        {
            var parts = (views ?? "").Split('|').ToList();
            bool Old(string p) => p.StartsWith("gallery ", StringComparison.OrdinalIgnoreCase);
            if (!parts.Any(Old)) return views;
            var last = parts.LastOrDefault(p => Old(p) && p.Contains(":"));
            var rest = string.Join("|", parts.Where(p => p.Length > 0 && !Old(p)));
            if (last == null || parts.Any(p => p.StartsWith("gallery:", StringComparison.OrdinalIgnoreCase))) return rest;
            return Set(rest, "gallery", RowList.ParseView(last.Substring(last.IndexOf(':') + 1)));
        }
        public static string Set(string views, string page, RowView v)
        {
            var parts = (views ?? "").Split('|').Where(p => p.Contains(":") && !p.StartsWith(page + ":", StringComparison.OrdinalIgnoreCase)).ToList();
            if (v != First(page)) parts.Add(page + ":" + RowList.ViewKey(v));
            return string.Join("|", parts);
        }

        // the menu: the four views, the one in use marked
        public static void Pick(RowList list, float s, Action<RowView> picked)
        {
            var m = Menus.Make(s);
            m.Head("View", s);
            foreach (var v in All)
            {
                var vv = v;
                m.Item(RowList.ViewName(v), () => { list.View = vv; picked(vv); }, s, list.View == v).ImageKey = RowList.ViewGlyph(v);
            }
            m.Sep(s);
            m.Item("Select all (Ctrl+A)", list.SelectAll, s);
            m.Pop();
        }
    }
}
