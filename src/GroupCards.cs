using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // "2 files need you": one question at a time, answered in place. The best guesses are buttons; None leaves the file be
    sealed class AskCard : MbControl
    {
        public readonly List<AskItem> Items;
        readonly Font fName, fSub, fCount;
        readonly int tall;
        readonly List<FlatBtn> buttons = new List<FlatBtn>();
        readonly Func<string, Group> find;
        readonly ToolTip tip = new ToolTip();
        public Action<AskItem, Group> Answer;        // null: none of them
        public Action<AskItem, Control> Others;      // the groups that weren't guessed
        public Action<AskItem> Show;
        public Action<bool> OpenChanged;
        public Func<AskItem, bool> MoreGroups;   // whether "Other" would have anything to offer
        public int At; public bool Open { get; private set; }

        public AskCard(float scale, List<AskItem> items, Func<string, Group> find, bool open, Func<AskItem, bool> moreGroups) : base(scale)
        {
            Items = items; this.find = find; Open = open; MoreGroups = moreGroups; BackColor = Theme.Card; TakesFocus = false;
            fName = Theme.UiSemi(10.5f); fSub = Theme.Body(9f); fCount = Theme.Body(9f);
            tall = Math.Max(S(64), fName.Height + fSub.Height + S(26));
            AccessibleRole = AccessibleRole.Grouping;
            Fill();
        }
        public IReadOnlyList<FlatBtn> ButtonsForTest => buttons;
        AskItem Now => Items[Math.Min(At, Items.Count - 1)];

        void Fill()
        {
            foreach (var b in buttons) { Controls.Remove(b); b.Dispose(); }
            buttons.Clear();
            FlatBtn Add(string text, bool primary, Action act)
            {
                var b = new FlatBtn(text, s, primary) { BackColor = Theme.Card };
                b.Size = new Size(Math.Min(S(220), Math.Max(S(84), Ux.Wide(text, b.Font) + S(34))), S(34));
                b.Click += (o, e) => { try { act(); } catch (Exception ex) { Log.Crash(ex); } };
                buttons.Add(b); Controls.Add(b);
                return b;
            }
            if (!Open) Add("Look", true, () => SetOpen(true));
            else
            {
                var it = Now;
                foreach (var g in it.Guesses.Select(find).Where(g => g != null).Take(3)) { var to = g; Add(g.Name, buttons.Count == 0, () => Answer?.Invoke(it, to)); }
                if (MoreGroups(it)) { FlatBtn other = null; other = Add("Other", false, () => Others?.Invoke(it, other)); other.Drop = true; other.Width += S(14); }
                Add("None", false, () => Answer?.Invoke(it, null));
            }
            AccessibleName = Title + ". " + Sub;
            Place(Width);
            Invalidate();
        }
        public void SetOpen(bool open)
        {
            SPanel.Still(Parent, () =>
            {
                bool had = ContainsFocus;
                Open = open; OpenChanged?.Invoke(open); Fill(); Height = HeightFor(Width); (Parent as ScrollableControl)?.PerformLayout();
                if (had && buttons.Count > 0) buttons[0].Focus();   // the button that was pressed is gone: its place goes to the first new one
            });
        }
        public string Title => Open ? "Where does " + Path.GetFileName(Now.Path) + " go?" : Items.Count == 1 ? "1 file needs you" : Items.Count + " files need you";
        public string Sub => Open ? "It is in " + Path.GetFileName(Path.GetDirectoryName(Now.Path)) + " for now. Your answer teaches the group." : Items.Count == 1 ? "Where does it go?" : "Where do they go?";

        // the buttons stand under the words, in as many lines as they need
        int Place(int width)
        {
            if (!Open)
            {
                foreach (var b in buttons) b.Location = new Point(Math.Max(0, width - S(14) - b.Width), (tall - b.Height) / 2);
                return tall;
            }
            int x = S(56), y = tall - S(4);
            foreach (var b in buttons)
            {
                if (x > S(56) && x + b.Width > width - S(14)) { x = S(56); y += b.Height + S(8); }
                b.Location = new Point(x - b.Inset, y); x += b.Width + S(8) - 2 * b.Inset;
            }
            return y + S(34) + S(14);
        }
        int HeightFor(int width) => Place(width) + S(1);
        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if (tall > 0 && width > 0 && !Disposing && !IsDisposed) { height = HeightFor(width); specified |= BoundsSpecified.Height; }
            base.SetBoundsCore(x, y, width, height, specified);
        }
        Rectangle Words => new Rectangle(S(56), 0, Math.Max(0, Width - S(56) - (Open ? S(70) : S(120))), tall);

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            float one = Math.Max(1, s);
            var r = new RectangleF(one / 2, one / 2, Width - one, Height - one);
            Kit.Fill(g, r, S(12), Theme.CardSoft);
            Kit.Stroke(g, r, S(12), Theme.Sub, one);   // brighter than the cards under it: this one waits for him
            SetupArt.Tile(g, new RectangleF(S(12), (tall - S(32)) / 2f, S(32), S(32)), Glyphs.Rules, s * .9f, Theme.AccentText);
            var w = Words; int block = fName.Height + S(2) + fSub.Height, y = (tall - block) / 2;
            Ux.Text(g, Title, fName, new Rectangle(w.X, y, w.Width, fName.Height), Theme.Text, Ux.L);
            Ux.Text(g, Sub, fSub, new Rectangle(w.X, y + fName.Height + S(2), w.Width, fSub.Height), Theme.Sub, Ux.L);
            if (Open) Ux.Text(g, (At + 1) + " of " + Items.Count, fCount, new Rectangle(Width - S(70), y, S(56), fName.Height), Theme.Sub, Ux.R);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool on = Open && Words.Contains(e.Location);
            Cursor = on ? Cursors.Hand : Cursors.Default;
            Hints.Set(tip, this, on ? "Show the file in its folder" : "", on ? Words : (Rectangle?)null);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && Open && Words.Contains(e.Location)) try { Show?.Invoke(Now); } catch (Exception ex) { Log.Crash(ex); }
        }
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) { fName.Dispose(); fSub.Dispose(); fCount.Dispose(); tip.Dispose(); } }
    }

    // the groups, and last a dashed card that makes a new one from the files dropped on it
    sealed class GroupGrid : MbControl
    {
        public readonly List<Group> Items;
        public readonly Dictionary<string, int> Counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public Action<Group> Change, More; public Action Make;
        readonly Font fName, fSub, fTag;
        readonly int tall, nameH, subH, tagH, linesH;
        readonly ToolTip tip = new ToolTip();
        int hover = -1, at, drop = -1;
        public GroupGrid(float scale, List<Group> items) : base(scale)
        {
            Items = items; BackColor = Theme.Card;
            SetStyle(ControlStyles.Selectable, true);
            fName = Theme.UiSemi(10.5f); fSub = Theme.Body(9f); fTag = Theme.Body(8.5f);
            nameH = fName.Height; subH = fSub.Height; tagH = fTag.Height + S(6);
            linesH = 2 * subH + S(12);   // the glass sets its lines wider apart than the font says
            tall = S(12) + Math.Max(S(32), nameH) + S(8) + linesH + S(6) + tagH + S(12);
            AccessibleName = "Groups";
        }
        int Columns(int width) => Math.Max(1, Math.Min(4, (width + S(10)) / S(220)));
        int HeightFor(int width) => (Items.Count + Columns(width)) / Columns(width) * (tall + S(10)) - S(10) + S(2);
        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if (tall > 0 && width > 0) { height = HeightFor(width); specified |= BoundsSpecified.Height; }
            base.SetBoundsCore(x, y, width, height, specified);
        }
        // the card after the last group is the dashed one
        public Rectangle CardRect(int i)
        {
            int cols = Columns(Width), w = (Width - (cols - 1) * S(10)) / cols;
            return new Rectangle(i % cols * (w + S(10)), i / cols * (tall + S(10)), w, tall);
        }
        public int Hit(Point p) { for (int i = 0; i <= Items.Count; i++) if (CardRect(i).Contains(p)) return i; return -1; }
        public int DropOn { get => drop; set { if (drop == value) return; drop = value; Invalidate(); } }

        public static string GlyphOf(Group g) => g.IsClass ? "\uE7BE" : g.Signs.Any(x => x.Counts && (x.Kind == SignKind.Word || x.Kind == SignKind.Name) && System.Text.RegularExpressions.Regex.IsMatch(x.Text, @"\b(invoice|receipt|order|payment)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) ? "\uE7BF" : Glyphs.Folder;
        public static List<string> Tags(Group g) => g.Signs.Where(x => x.Counts).OrderBy(x => x.Kind).ThenByDescending(x => x.Hits).Select(x => x.Label).Distinct().Take(4).ToList();

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            float one = Math.Max(1, s);
            var wrap = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            for (int i = 0; i <= Items.Count; i++)
            {
                var r = CardRect(i);
                if (i == Items.Count)
                {
                    var edge = RectangleF.Inflate(r, -one, -one);
                    if (i == drop || i == hover) Kit.Fill(g, r, S(12), Kit.Alpha(Theme.Text, i == drop ? .10 : .04));
                    Kit.Hover(g, r, S(12), i == hover, i);
                    SpotScreen.Dashed(g, edge, S(12), i == drop || Ring && i == at ? Theme.Text : Theme.Dim, one, S(5), S(4));
                    int block = nameH + S(3) + subH, ty = r.Y + (r.Height - block) / 2;
                    Ux.Text(g, "Drop a few files here", fName, new Rectangle(r.X + S(8), ty, r.Width - S(16), nameH), Theme.Text, Ux.C);
                    Ux.Text(g, "to make a group", fSub, new Rectangle(r.X + S(8), ty + nameH + S(3), r.Width - S(16), subH), Theme.Sub, Ux.C);
                    continue;
                }
                var it = Items[i];
                Theme.Tile(g, r, HoverFade.Mix(this, i, i == hover, Theme.CardSoft, Theme.CardHover), S(12), s);
                Kit.Hover(g, r, S(12), i == hover, i);
                if (Ring && i == at || i == drop) Kit.Stroke(g, new RectangleF(r.X + 1.5f, r.Y + 1.5f, r.Width - 3, r.Height - 3), S(11), i == drop ? Theme.Text : Theme.Sub, one);
                int x = r.X + S(12), y = r.Y + S(12), top = Math.Max(S(32), nameH);
                FolderArt.Draw(g, new RectangleF(x - S(2), y + (top - S(36)) / 2f, S(38), S(36)), FolderPeek.Get(it.Folder, Repaint), FolderArt.Lift(g, this, it.Id, i == hover), Repaint);
                string count = Counts.TryGetValue(it.Folder, out int n) ? n.ToString() : "\u2026";
                int cw = Ux.Wide(count, fSub) + S(4);
                Ux.Text(g, count, fSub, new Rectangle(r.Right - S(12) - cw, y, cw, top), Theme.Sub, Ux.R);
                Ux.Text(g, it.Name, fName, new Rectangle(x + S(42), y, Math.Max(0, r.Width - S(24) - S(42) - cw - S(8)), top), Theme.Text, Ux.L);
                y += top + S(8);
                Ux.Text(g, it.Sentence(), fSub, new Rectangle(x, y, r.Width - S(24), linesH), Theme.Sub, wrap);
                y += linesH + S(6);
                foreach (var tag in Tags(it))
                {
                    int room = r.Right - S(12) - x, w = Ux.Wide(tag, fTag) + S(18);
                    if (w > room) { if (x > r.X + S(12)) continue; w = room; }
                    var pill = new RectangleF(x, y, w, tagH);
                    Kit.Fill(g, pill, tagH / 2f, Kit.Alpha(Theme.Text, .08));
                    Ux.Text(g, tag, fTag, new Rectangle(x + S(9), y, w - S(18) + S(2), tagH), Theme.Text, Ux.L);
                    x += w + S(6);
                }
            }
        }

        void Repaint() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate); } catch (Exception hid) { Log.Hidden(hid); } }

        void Press(int i, bool right)
        {
            if (i < 0) return;
            try { if (i == Items.Count) Make?.Invoke(); else if (right) More?.Invoke(Items[i]); else Change?.Invoke(Items[i]); }
            catch (Exception ex) { Log.Crash(ex); }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = Hit(e.Location);
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            if (h == hover) return;
            hover = h;
            Hints.Set(tip, this, h < 0 ? "" : h == Items.Count ? "Or click to pick the files" : "Click to change it, right-click for more", h < 0 ? (Rectangle?)null : CardRect(h));
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover != -1) { hover = -1; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int h = Hit(e.Location);
            if (h < 0) return;
            at = h; Press(h, e.Button == MouseButtons.Right);
        }
        protected override bool IsInputKey(Keys k) => k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || k == Keys.Enter || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int cols = Columns(Width), to = at;
            switch (e.KeyCode)
            {
                case Keys.Left: to--; break;
                case Keys.Right: to++; break;
                case Keys.Up: to -= cols; break;
                case Keys.Down: to += cols; break;
                case Keys.Space: case Keys.Enter: e.Handled = true; Press(at, false); return;
                case Keys.Apps: e.Handled = true; Press(at, true); return;
                default: return;
            }
            e.Handled = true; at = Math.Max(0, Math.Min(Items.Count, to));
            Invalidate();
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) { fName.Dispose(); fSub.Dispose(); fTag.Dispose(); tip.Dispose(); } }
    }

    // the signs as chips, each with a cross; what doesn't fit is behind the last one
    sealed class SignChips : MbControl
    {
        public readonly List<Sign> Signs = new List<Sign>();
        public string Empty = "";
        public int Most;   // it may grow to this; Fit makes it as high as its lines
        public void Fit() { Lay(); if (spots.Count > 0) Height = spots.Max(z => z.r.Bottom) + (Signs.Count == 0 && Empty.Length > 0 ? S(6) + f.Height : 0); }
        public Action<Sign> Remove; public Action Add;
        readonly Font f, fx;
        readonly ToolTip tip = new ToolTip();
        readonly List<(Rectangle r, Sign sign, string text)> spots = new List<(Rectangle, Sign, string)>();
        int hover = -1, at;
        public SignChips(float scale) : base(scale) { f = Theme.Body(9.5f); fx = Theme.SymbolFont(8f); SetStyle(ControlStyles.Selectable, true); }
        public void Lay()
        {
            spots.Clear();
            int x = 0, y = 0, h = S(28), room = Math.Max(Height, Most);
            bool Put(Sign sign, string text, bool last)
            {
                int w = Math.Min(Width, Ux.Wide(text, f) + (sign != null ? S(38) : S(26)));
                if (x > 0 && x + w > Width) { x = 0; y += h + S(6); }
                // the last line keeps room for "Add"
                if (!last && (y + h > room || y + 2 * h + S(6) > room && x + w > Width - S(150))) return false;
                spots.Add((new Rectangle(x, y, w, h), sign, text)); x += w + S(6);
                return true;
            }
            int shown = 0;
            foreach (var sign in Signs) { if (!Put(sign, sign.Label, false)) break; shown++; }
            if (shown < Signs.Count) Put(null, (Signs.Count - shown) + " more", true);
            Put(null, "+ Add", true);
            hover = -1; at = Math.Min(at, spots.Count - 1);
            AccessibleName = "Signs: " + string.Join(", ", Signs.Select(z => z.Label));
            Invalidate();
        }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (f != null) Lay(); }
        int Hit(Point p) => spots.FindIndex(z => z.r.Contains(p));
        void Press(int i)
        {
            if (i < 0 || i >= spots.Count) return;
            var z = spots[i];
            if (z.sign != null) { Remove?.Invoke(z.sign); return; }
            if (i == spots.Count - 1) { Add?.Invoke(); return; }
            var m = Menus.Make(s);
            m.Head("Remove a sign", s);
            foreach (var hidden in Signs.Skip(spots.Count(q => q.sign != null)).Take(20)) { var one = hidden; m.Item(one.Label, () => Remove?.Invoke(one), s); }
            m.Show(this, new Point(z.r.X, z.r.Bottom));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; Theme.Back(g, this);
            for (int i = 0; i < spots.Count; i++)
            {
                var (r, sign, text) = spots[i]; bool act = sign == null, weak = sign != null && !sign.Counts;
                if (!act) Kit.Fill(g, r, r.Height / 2f, Kit.Alpha(Theme.Text, i == hover ? .14 : .08));
                else Kit.Stroke(g, RectangleF.Inflate(r, -.5f, -.5f), r.Height / 2f, i == hover ? Theme.Sub : Theme.Border, Math.Max(1, s));
                if (Ring && i == at) Kit.Stroke(g, RectangleF.Inflate(r, -1, -1), r.Height / 2f, Theme.Sub, Math.Max(1, s));
                Ux.Text(g, text, f, new Rectangle(r.X + S(12), r.Y, r.Width - (act ? S(22) : S(34)), r.Height), weak ? Theme.Dim : Theme.Text, Ux.L);
                if (!act) Icons.Glyph(g, Glyphs.Remove, fx, new Rectangle(r.Right - S(24), r.Y, S(16), r.Height), i == hover ? Theme.Text : Theme.Dim);
            }
            if (Signs.Count == 0 && Empty.Length > 0 && spots.Count > 0) Ux.Text(g, Empty, f, new Rectangle(0, spots[0].r.Bottom + S(6), Width, f.Height), Theme.Sub, Ux.L);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = Hit(e.Location); Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            if (h == hover) return;
            hover = h; Invalidate();
            Hints.Set(tip, this, h < 0 ? "" : spots[h].sign == null ? "" : spots[h].sign.Counts ? "Click to forget this sign" : "Seen too little, or it misled. Click to forget it", h < 0 ? (Rectangle?)null : spots[h].r);
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left) Press(Hit(e.Location)); }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right) { at = Math.Max(0, Math.Min(spots.Count - 1, at + (e.KeyCode == Keys.Left ? -1 : 1))); e.Handled = true; Invalidate(); }
            else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Delete) { e.Handled = true; Press(at); }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) { f.Dispose(); fx.Dispose(); tip.Dispose(); } }
    }

    // makes a group from examples, or changes one: its name, folder and signs, and what it would have caught.
    // As tall as what it says: every line that can be long wraps, and the window follows (Lay)
    sealed class GroupDialog : DarkDialog
    {
        readonly Engine engine; readonly bool making;
        readonly Func<CancellationToken, Engine.Proposal> look;
        readonly CancellationTokenSource closed = new CancellationTokenSource();
        CancellationTokenSource scan;
        public Group Group { get; private set; } = new Group();
        public List<string> Files = new List<string>();
        public List<PlanStep> Caught = new List<PlanStep>(), Chosen = new List<PlanStep>();
        readonly DarkBox name; readonly SLabel learned, nameHead, folderHead, folder, refused, signsHead, moveHead, caught, error; readonly SignChips chips; readonly FlatBtn change, fix, see, save, cancel; readonly Toggle bring;
        bool ready, folderPicked, settingName, looking; string problem, fixTo;
        public bool Bring => bring != null && bring.On;
        public Func<string> SignForTest;
        string learnedSays = "";   // without the line about how many of the picked files the signs would catch

        public GroupDialog(Engine engine, Group g, Func<CancellationToken, Engine.Proposal> look, float s) : base(g == null ? "New group" : "Change " + (g.Name.Length > 30 ? "group" : g.Name), s, 400)
        {
            this.engine = engine; this.look = look; making = g == null;
            SLabel Words(string text, bool head, int w = 412) { var l = new SLabel { Text = text, Font = head ? Theme.UiSemi(10f) : Theme.Body(9.5f), ForeColor = head ? Theme.Text : Theme.Sub, BackColor = Theme.Bg, Location = new Point(S(24), S(52)), Size = new Size(S(w), S(22)), AutoEllipsis = true, UseMnemonic = false }; Controls.Add(l); return l; }
            learned = Words("", false);
            nameHead = Words("Name", true);
            name = new DarkBox(s) { Location = new Point(S(24), S(106)), Size = new Size(S(412), S(36)) };
            name.Box.MaxLength = 80; name.Box.AccessibleName = "Name";
            Ux.Cue(name.Box, "Receipts, CSCI 211");
            name.Box.TextChanged += (o, e) => { if (!settingName) Named(); };
            Controls.Add(name);
            folderHead = Words("Folder", true, 292);
            folder = Words("", false, 292);
            change = new FlatBtn("Change\u2026", s) { Width = S(110) };
            change.Click += (o, e) => PickOne();
            Controls.Add(change);
            refused = Words("", false); refused.AutoEllipsis = false; refused.ForeColor = Theme.Red;
            fix = new FlatBtn("Pick another\u2026", s) { Visible = false };
            fix.Click += (o, e) => { if (fixTo != null) { Group.Folder = fixTo; folderPicked = false; error.Text = ""; ShowFolder(); } else PickOne(); };
            Controls.Add(fix);
            signsHead = Words("Signs its files have", true);
            chips = new SignChips(s) { Most = S(96), Size = new Size(S(412), S(96)) };
            chips.Remove = x => { Group.Signs.Remove(x); if (!Group.Forgotten.Any(y => y.Is(x.Kind, x.Text))) Group.Forgotten.Add(new Sign { Kind = x.Kind, Text = x.Text }); SignsChanged(); };
            chips.Add = AddSign;
            Controls.Add(chips);
            moveHead = Words("Move there when you save", true);
            if (making) { bring = new Toggle("The files you picked", s) { Size = new Size(S(412), S(28)) }; Controls.Add(bring); }
            caught = Words("", false, 292);
            see = new FlatBtn("See them", s) { Width = S(110), Visible = false };
            see.Click += (o, e) => See();
            Controls.Add(see);
            error = Words("", false); error.AutoEllipsis = false; error.ForeColor = Theme.Red;
            (save, cancel) = Buttons("Save", "Cancel", S(340));
            EnterIn(name, () => { DialogResult = DialogResult.OK; Close(); });
            if (g != null) Take(new Engine.Proposal { Group = g });
            else { learned.Text = "Looking at the files\u2026"; chips.Lay(); Lay(); }
            FormClosing += (o, e) =>
            {
                if (DialogResult != DialogResult.OK) return;
                if (problem != null) { e.Cancel = true; DialogResult = DialogResult.None; return; }   // said beside the folder already
                string bad = !ready ? "Still looking at the files. One moment." : null;
                if (bad == null) { Group.Name = name.Box.Text; bad = engine.SaveGroup(Group); }
                if (bad == null) return;
                error.Text = bad; Lay(); e.Cancel = true; DialogResult = DialogResult.None;
            };
            FormClosed += (o, e) => { closed.Cancel(); scan?.Cancel(); };
        }

        void PickOne()
        {
            string start = Group.Folder.Length > 0 && Directory.Exists(Group.Folder) ? Group.Folder : engine.St.FilesRoot;
            if (FolderPicker.Pick(this, "A folder for this group", start) is string f) PickFolder(f);
        }

        // everything under one another, each as high as its words; what has nothing to say takes no room
        void Lay()
        {
            int y = S(52), wide = S(412), left = S(24);
            void Put(Control c, int h, int after) { c.SetBounds(left, y, c.Width, h); y += h + after; }
            bool Wraps(SLabel l, int after)
            {
                l.Visible = l.Text.Length > 0;
                if (!l.Visible) return false;
                l.Width = wide;
                Put(l, TextRenderer.MeasureText(l.Text, l.Font, new Size(wide * 24 / 25, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + S(2), after);
                return true;
            }
            learned.Visible = learned.Text.Length > 0;
            if (learned.Visible) Put(learned, S(22), S(8)); else y += S(4);
            Put(nameHead, S(22), S(2)); Put(name, S(36), S(14));
            change.Location = new Point(S(436) - change.Width + change.Inset, y + S(8));
            Put(folderHead, S(22), S(2)); Put(folder, S(22), S(12));
            fix.Visible = Wraps(refused, S(6));
            if (fix.Visible) { fix.Width = Math.Min(wide, Ux.Wide(fix.Text, fix.Font) + S(34)); fix.Location = new Point(left - fix.Inset, y); y += fix.Height + S(14); }
            Put(signsHead, S(22), S(4)); chips.Fit(); Put(chips, chips.Height, S(16));
            // nothing moves while the folder can't be used
            bool files = bring != null && Files.Count > 0 && problem == null, more = caught.Text.Length > 0 && problem == null;
            moveHead.Visible = files || more && see.Visible;
            if (moveHead.Visible) Put(moveHead, S(22), S(4));
            if (bring != null) { bring.Visible = files; if (files) Put(bring, S(28), S(8)); }
            caught.Visible = more; if (!more) see.Visible = false;
            if (more) { see.Location = new Point(S(436) - see.Width + see.Inset, y); y += S(5); Put(caught, S(22), S(11)); }
            Wraps(error, S(6));
            y += S(8);
            save.Top = cancel.Top = y;
            save.Enabled = problem == null;
            int h = y + save.Height + S(20);
            if (ClientSize.Height != h) { ClientSize = new Size(ClientSize.Width, h); if (Visible) KeepOnScreen(); }
        }
        void KeepOnScreen()
        {
            var room = Screen.FromControl(this).WorkingArea;
            if (Bottom > room.Bottom) Top = Math.Max(room.Top, room.Bottom - Height);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (look == null || ready) return;
            Engine.Proposal p = null;
            Task.Run(() => { try { p = look(closed.Token); } catch (Exception ex) { Log.Crash(ex); } }).ContinueWith(_ => { if (!IsDisposed && !closed.IsCancellationRequested) Take(p ?? new Engine.Proposal()); }, UiTasks.Here);
        }

        public void Take(Engine.Proposal p)
        {
            string typed = name.Box.Text.Trim();
            Group = p.Group; Files = p.Files; ready = true;
            folderPicked = !making;
            if (typed.Length > 0 && making) { Group.Name = typed; Group.Folder = engine.GroupFolderFor(Group); }
            settingName = true; name.Box.Text = Group.Name; settingName = false;
            int n = Group.Examples;
            learned.Text = n == 0 ? "" : (making ? "What " : "Learned from ") + (n == 1 ? "1 file" : n + " files") + (making ? n == 1 ? " says about itself" : " have in common" : "");
            learnedSays = learned.Text;
            if (bring != null) bring.Text = Files.Count == 1 ? "The file you picked" : "The " + Files.Count + " files you picked";
            chips.Empty = making && n > 0 ? "They share nothing Refill can use. Add a sign yourself." : "";
            chips.Signs.Clear(); chips.Signs.AddRange(Group.Signs); SignsChanged();
        }
        void Named()
        {
            error.Text = "";
            if (!ready) return;
            Group.Name = name.Box.Text.Trim();
            if (!folderPicked) Group.Folder = engine.GroupFolderFor(Group);
            ShowFolder();
        }
        // the folder he picks is shown, also one that is refused: why stands under it, with a way out
        public void PickFolder(string f) { error.Text = ""; Group.Folder = f; folderPicked = true; ShowFolder(); }
        void ShowFolder()
        {
            folder.Text = Group.Folder.Length == 0 ? "Give it a name, or pick one" : FitPath(MainWindow.Short(Group.Folder), folder.Font, folder.Width);
            problem = Group.Folder.Length == 0 ? null : engine.GroupFolderProblem(Group.Folder);
            refused.Text = problem ?? "";
            fixTo = null;
            if (problem != null)
            {
                string usual = engine.GroupFolderFor(Group);
                if (usual.Length > 0 && !Paths.Same(usual, Group.Folder) && engine.GroupFolderProblem(usual) == null) fixTo = usual;
                fix.Text = fixTo != null ? "Use " + Path.GetFileName(Path.GetDirectoryName(fixTo)) + "\\" + Path.GetFileName(fixTo) : "Pick another\u2026";
            }
            SayCaught();
        }
        // a long path loses its middle, so the folder the files land in is always readable
        internal static string FitPath(string path, Font f, int wide)
        {
            if (Ux.Wide(path, f, Ux.L) <= wide) return path;
            var parts = path.Split('\\');
            for (int skip = 1; skip < parts.Length - 1; skip++)
            {
                string s = parts[0] + "\\\u2026\\" + string.Join("\\", parts.Skip(1 + skip));
                if (Ux.Wide(s, f, Ux.L) <= wide) return s;
            }
            return "\u2026\\" + parts[parts.Length - 1];
        }
        internal const string SignWords = "A class (CSCI 211), words its files say, a website, an ending (.pdf), or a name with # for a number (Quiz #).";
        void AddSign()
        {
            string t = SignForTest?.Invoke();
            if (t == null)
                using (var d = new DarkInput("Add a sign", SignWords, "", "Add", s))
                    if (d.ShowDialog(this) == DialogResult.OK) t = d.Value;
            if (t == null) return;
            var sign = Sign.From(t);
            if (sign == null) { error.Text = "That is too short to be a sign."; Lay(); return; }
            Group.Forgotten.RemoveAll(x => x.Is(sign.Kind, sign.Text));
            if (Group.Find(sign.Kind, sign.Text) is Sign had) { had.Pending = false; had.Weak = 0; } else Group.Signs.Add(sign);
            SignsChanged();
        }
        void SignsChanged()
        {
            error.Text = "";
            chips.Signs.Clear(); chips.Signs.AddRange(Group.Signs);
            Chosen.Clear(); Caught.Clear();
            scan?.Cancel();
            learned.Text = learnedSays;
            looking = Group.Signs.Any(x => x.Kind != SignKind.Type);
            ShowFolder();
            if (!looking) return;
            var cts = scan = new CancellationTokenSource();
            var copy = new Group { Id = Group.Id, Name = Group.Name, Folder = Group.Folder, Examples = Group.Examples, Photos = Group.Photos, Signs = Group.Signs.Select(x => new Sign { Kind = x.Kind, Text = x.Text, Hits = x.Hits, Weak = x.Weak, Pending = x.Pending }).ToList() };
            var not = Files.ToList(); List<PlanStep> found = null; int mine = -1; bool count = making && not.Count > 0;
            Task.Run(() => { try { if (count) mine = engine.Catches(copy, not); found = engine.WouldCatch(copy, not, cts.Token); } catch (Exception ex) { Log.Crash(ex); } }).ContinueWith(_ =>
            {
                if (IsDisposed || cts.IsCancellationRequested) return;
                if (mine >= 0) learned.Text = (learnedSays.Length > 0 ? learnedSays + ". " : "") + "Would catch " + mine + " of your " + not.Count;
                looking = false; Caught = found ?? new List<PlanStep>(); SayCaught();
            }, UiTasks.Here);
        }
        // the files he picked have their switch; this line is about others he already has
        void SayCaught()
        {
            int n = Caught.Count; string other = making && Files.Count > 0 ? "other " : "";
            string many = n + " " + other + (n == 1 ? "file" : "files");
            caught.Text = looking ? "Looking for " + other + "files that fit\u2026" : !Group.Signs.Any(x => x.Kind != SignKind.Type) ? ""
                : n == 0 ? "No " + other + "files you have fit" : Chosen.Count == 0 ? many + (n == 1 ? " fits, it stays" : " fit, they stay") : Chosen.Count == n ? many + (n == 1 ? " that fits" : " that fit") : Chosen.Count + " of " + many + " that fit";
            see.Visible = n > 0 && !looking;
            Lay();
        }
        void See()
        {
            using (var d = new PlanDialog(Caught.Count == 1 ? "1 file fits too" : Caught.Count + " files fit too", "They stay where they are unless you move them", Caught, "Move these", s))
                Choose(d.ShowDialog(this) == DialogResult.OK ? d.Picked : new List<PlanStep>());
        }
        public void Choose(List<PlanStep> steps) { Chosen = steps; SayCaught(); }
        public bool ReadyForTest => ready && !caught.Text.EndsWith("\u2026");
        public string SaidForTest => learned.Text + "|" + folder.Text + "|" + caught.Text + "|" + error.Text;
        public DarkBox NameForTest => name; public SignChips ChipsForTest => chips; public Toggle BringForTest => bring;
    }
}
