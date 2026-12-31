using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    static class Glyphs
    {
        public const string Manage = "\uE90F", Gallery = "", Clean = "", Left = "\uE718", Rules = "", Stats = "", Never = "", Edit = "", Check = "";
        public const string Home = "", History = "", Folder = "", Settings = "", Undo = "", Open = "",
            Show = "", Search = "", Remove = "", Add = "", Pause = "", Play = "", Move = "", Copy = "\uE8C8", Info = "\uE946", Recycle = "\uE74D", Hide = "\uED1A", Convert = "\uE8AB";

        public static string Of(Kind k)
        {
            switch (k)
            {
                case Kind.Images: return "";      // Photo
                case Kind.Logos: return "";       // Color
                case Kind.PFPs: return "";        // Contact
                case Kind.Videos: return "";      // Video
                case Kind.Audio: return "";       // Audio
                case Kind.Installers: return "";  // Download
                case Kind.Documents: return "\uE8A5";   // Document
                case Kind.Custom: return "\uE8B7";      // Folder (his own types)
                case Kind.Folders: return "\uE838";     // FolderOpen (whole folders)
                case Kind.Other: return "\uE7C3";       // Page (a type Refill doesn't know)
                default: return "";               // Package
            }
        }

        public static string When(DateTime utc)
        {
            var t = utc.ToLocalTime();
            var today = DateTime.Now.Date;
            if (t.Date == today) return t.ToString("HH:mm");
            if (t.Date == today.AddDays(-1)) return "yesterday " + t.ToString("HH:mm");
            return t.ToString("d MMM, HH:mm");
        }
    }

    // ---------------------------------------------------------------- a list of moves (History page, recent moves on Home)
    class MoveList : RowList
    {
        public new event Action<MoveRecord, string> Act;    // "undo", "open", "show", "move"
        public Func<Kind, string> FolderName = k => Kinds.DefaultFolder(k);
        List<MoveRecord> moves = new List<MoveRecord>();

        public MoveList(float scale) : base(scale)
        {
            Empty = "Nothing sorted yet.";
            base.Act += (row, act) => { if (row.Tag is MoveRecord m) Act?.Invoke(m, act); };
        }

        public void SetRows(IEnumerable<MoveRecord> list)
        {
            moves = list.ToList();
            if (!ByDay) { SetRows(moves.Select(ToRow)); return; }
            var rows = new List<RowItem>(); string day = null;
            foreach (var m in moves)
            {
                string d = Day(m.When);
                if (d != day) { day = d; rows.Add(new RowItem { Header = true, Title = d, Key = "day " + d }); }
                rows.Add(ToRow(m));
            }
            SetRows(rows);
        }
        public bool ShowGone;   // History: a file that is gone stays on the list, grey, and can be taken off it (Home leaves it out)
        public static bool IsGone(MoveRecord m) => !m.MovedOn && Gone.Is(m.Now);
        public bool ByDay;   // under Today, Yesterday and Earlier, with a plain line for each (Home)
        static string Day(DateTime utc) { int n = (DateTime.Now.Date - utc.ToLocalTime().Date).Days; return n <= 0 ? "Today" : n == 1 ? "Yesterday" : "Earlier"; }
        // "To Images, yesterday"
        string Plain(MoveRecord m)
        {
            string day = Day(m.When);
            return m.State != MoveState.Done ? Where(m, FolderName) : "To " + Path.GetFileName(Path.GetDirectoryName(m.To)) + ", " + (day == "Earlier" ? m.When.ToLocalTime().ToString("d MMM") : day.ToLowerInvariant());
        }
        public new int Count => moves.Count;
        public List<MoveRecord> SelectedMoves => Selected.Select(r => r.Tag).OfType<MoveRecord>().ToList();

        RowItem ToRow(MoveRecord m)
        {
            bool dim = m.State != MoveState.Done;
            // a preview of the file where it is now (sorted, or back where it was after an Undo)
            string here = m.Now;
            if (ShowGone && IsGone(m))
                return new RowItem
                {
                    Key = m.Id, Tag = m, Title = m.Name, Sub = "Deleted \u00B7 was in " + Path.GetFileName(Path.GetDirectoryName(here)), Right = Glyphs.When(m.When), Dim = true, Glyph = Glyphs.Of(m.Kind),
                    MakeButtons = () => new List<(string act, string glyph, string tip)> { ("remove", Glyphs.Remove, "Remove from this list") },
                };
            return new RowItem
            {
                Key = m.Id, Tag = m, Title = m.Name, Sub = ByDay ? Plain(m) : Where(m, FolderName), Right = ByDay ? m.When.ToLocalTime().ToString("HH:mm") : Glyphs.When(m.When), Dim = dim,
                Glyph = Glyphs.Of(m.Kind), MakeButtons = () => Buttons(m),
                Folder = m.Kind == Kind.Folders && !dim ? here : null,
                Thumb = !dim && here != null && m.Kind != Kind.Folders ? here : null,
                DragPath = dim && m.State != MoveState.Undone ? null : here,   // checked when it's dragged
                SubColor = m.State == MoveState.Failed ? Theme.Red : Color.Empty,
            };
        }

        // the buttons a row offers, right to left
        public static List<(string act, string glyph, string tip)> Buttons(MoveRecord m)
        {
            // the X comes first: at the far right, away from Undo
            var b = new List<(string act, string glyph, string tip)> { ("remove", Glyphs.Remove, "Remove from this list") };
            if (m.State == MoveState.Done && Directory.Exists(m.To))
            {
                b.Add(("show", Glyphs.Show, "Show in folder"));
                b.Add(("open", Glyphs.Open, "Open"));
                b.Add(("undo", Glyphs.Undo, "Undo"));
            }
            else if (m.State == MoveState.Done && File.Exists(m.To))
            {
                b.Add(("show", Glyphs.Show, "Show in folder"));
                b.Add(("open", Glyphs.Open, "Open"));
                b.Add(("move", Glyphs.Move, "Move to…"));
                b.Add(("rename", Glyphs.Edit, "Rename"));
                b.Add(("undo", Glyphs.Undo, "Undo"));
            }
            else if (m.State == MoveState.Undone && Paths.Exists(m.RestoredTo ?? ""))
            {
                b.Add(("show", Glyphs.Show, "Show in folder"));
                b.Add(("open", Glyphs.Open, "Open"));
            }
            return b;
        }

        public static string Where(MoveRecord m, Func<Kind, string> folderName)
        {
            switch (m.State)
            {
                case MoveState.Undone: return "Undone, back in " + Path.GetFileName(Path.GetDirectoryName(m.RestoredTo ?? m.From));
                case MoveState.Failed: return "Not moved: " + (m.Error ?? "");
                case MoveState.Planned:
                case MoveState.Undoing: return "Moving…";
                default: return "To " + Path.GetFileName(Path.GetDirectoryName(m.To)) + " · " + m.Reason;
            }
        }
    }

    // ---------------------------------------------------------------- folder cards on Home
    class FolderCards : MbControl, ILifts
    {
        Padding ILifts.Room => new Padding(S(8));
        public class Card { public Kind Kind; public string Name, Path; public int Count = -1; public bool On; }
        public event Action<Card> Open;
        List<Card> cards = new List<Card>();
        int hover = -1;
        readonly Font fName, fSub, fIcon;

        public FolderCards(float scale) : base(scale)
        {
            fName = Theme.UiSemi(11.5f); fSub = Theme.Body(9.5f); fIcon = Theme.SymbolFont(15f);
        }
        protected override void Dispose(bool disposing) { if (disposing) { fName.Dispose(); fSub.Dispose(); fIcon.Dispose(); } base.Dispose(disposing); }

        public void SetCards(IEnumerable<Card> list) { cards = list.ToList(); hover = Math.Min(hover, cards.Count - 1); Invalidate(); }
        static string Says(Card c)
        {
            string unit = c.Kind == Kind.Folders ? "folder" : "file";
            return (c.Count == 1 ? "1 " + unit : c.Count.ToString("N0") + " " + unit + "s") + (c.On ? "" : " · off");
        }

        // every tile is as wide as the longest name or count needs, so no name is ever cut: a narrow window has fewer to a row
        int Gap => S(10);
        public bool Tight;   // a short window: lower tiles leave room for the moves under them
        int High => S(Tight ? 52 : 66);
        int WordsX => S(62);
        int Need => cards.Count == 0 ? S(150) : Math.Max(S(150), WordsX + S(16) + cards.Max(c => Math.Max(Ux.Wide(c.Name, fName), Ux.Wide(Says(c), fSub))));
        // as few rows as fit, and those as even as can be: nine tiles are 5 and 4, not 7 and 2
        int ColsAt(int width)
        {
            int n = Math.Max(1, cards.Count), most = Math.Max(1, Math.Min(n, (width + Gap) / (Need + Gap))), rows = (n + most - 1) / most;
            return (n + rows - 1) / rows;
        }
        public int NeededHeight(int width) { if (cards.Count == 0) return S(30); int cols = ColsAt(width); return ((cards.Count + cols - 1) / cols) * (High + Gap) - Gap; }

        Rectangle Cell(int i)
        {
            int cols = ColsAt(Width), w = (Width - (cols - 1) * Gap) / cols;
            return new Rectangle((i % cols) * (w + Gap), (i / cols) * (High + Gap), w, High);
        }
        public string CutForTest()
        {
            var cut = Enumerable.Range(0, cards.Count).Where(i => Math.Max(Ux.Wide(cards[i].Name, fName), Ux.Wide(Says(cards[i]), fSub)) > Cell(i).Width - WordsX - S(8) || Cell(i).Right > Width || Cell(i).Bottom > Height);
            return string.Join(", ", cut.Select(i => cards[i].Name));
        }
        public IEnumerable<string> NamesForTest => cards.Select(c => c.Name);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            if (cards.Count == 0) Ux.Text(g, "Your folders show up here once Refill sorts the first file into them.", fSub, new Rectangle(0, 0, Width, S(30)), Theme.Dim, Ux.L);
            for (int i = 0; i < cards.Count; i++)
            {
                var c = cards[i]; var r = Cell(i);
                bool hot = i == hover;
                var pen = GlassPen.Of(g);
                GraphicsState lifted = null;
                if (pen != null)
                {
                    float up = pen.Glide(100 + i, hot ? 1 : 0, 16, .55f), press = pen.Glide(200 + i, hot && pen.Held ? 1 : 0, 30, .4f);
                    if (up > .01f) pen.Shadow(r, S(15), S(6) * up, S(8), .3f * up);
                    lifted = KitFeel.ScaleAbout(g, r, 1 + .02 * up - .05 * press);
                    g.TranslateTransform(0, -S(2) * up);
                    pen.Spot(new RectangleF(r.X, r.Y - S(2) * up, r.Width, r.Height), S(15), hot, 1, i);
                }
                Theme.Tile(g, r, hot ? Theme.CardHover : Theme.Card, pen != null ? S(15) : S(12), s);
                // the type's picture on a small lit tile in its colour (white on the black and white glass)
                var it = new Rectangle(r.X + S(14), r.Y + (r.Height - S(36)) / 2, S(36), S(36));
                var tc = c.On ? Theme.KindTint(c.Kind) : Theme.Dim;
                if (!string.IsNullOrEmpty(c.Path)) FolderArt.Draw(g, RectangleF.Inflate(it, S(3), S(4)), FolderPeek.Get(c.Path, Again), FolderArt.Lift(g, this, c.Path, hot), Again, !c.On);
                else
                {
                Kit.Grad(g, it, S(10), Color.FromArgb(Theme.IsLight || GlassUi.Mono ? 40 : 74, tc), Color.FromArgb(Theme.IsLight || GlassUi.Mono ? 22 : 30, tc), false);
                Icons.Glyph(g, Glyphs.Of(c.Kind), fIcon, it, tc);
                }
                int x = r.X + WordsX, w = r.Right - S(8) - x, y = r.Y + (r.Height - S(44)) / 2;
                Ux.Text(g, c.Name, fName, new Rectangle(x, y, w, S(25)), c.On ? Theme.Text : Theme.Sub, Ux.L);
                Ux.Text(g, Says(c), fSub, new Rectangle(x, y + S(24), w, S(20)), Theme.Sub, Ux.L);
                if (lifted != null) g.Restore(lifted);
            }
        }

        void Again() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate); } catch (Exception hid) { Log.Hidden(hid); } }
        int Hit(Point at) { for (int i = 0; i < cards.Count; i++) if (Cell(i).Contains(at)) return i; return -1; }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = Hit(e.Location);
            if (h != hover) { hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int h = Hit(e.Location);
            if (h >= 0 && e.Button == MouseButtons.Left) Open?.Invoke(cards[h]);
        }
    }

    // ---------------------------------------------------------------- the big on/off switch on Home
    partial class BigSwitch : MbControl
    {
        bool on;
        public string Title = "", Sub = "";
        public event Action Changed;
        readonly Font fTitle, fSub;

        public BigSwitch(float scale) : base(scale)
        {
            fTitle = Theme.UiTitle(13f); fSub = Theme.Body(9.5f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            Height = S(64);
        }

        public bool Paused;
        int wordsEnd;
        // where the words stop, for the buttons at the right end
        public int WordsEnd { get => wordsEnd > 0 ? wordsEnd : Width - S(12); set { if (wordsEnd == value) return; wordsEnd = value; Invalidate(); } }
        Rectangle TitleRect => new Rectangle(Pill.Right + S(18), S(10), Math.Max(1, WordsEnd - Pill.Right - S(18)), S(26));
        Rectangle SubRect => new Rectangle(Pill.Right + S(18), S(34), Math.Max(1, WordsEnd - Pill.Right - S(18)), S(20));
        public bool On { get => on; set { if (on != value) { on = value; Invalidate(); } } }
        Rectangle Pill => new Rectangle(S(16), (Height - S(34)) / 2, S(64), S(34));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var card = new Rectangle(0, 0, Width - 1, Height - 1);
            Theme.Fill(g, card, Theme.Card, S(14));
            if (on)   // on: the card glows with the accent from the switch's side
                Kit.Grad(g, card, S(14), Color.FromArgb(Theme.IsLight ? 70 : 64, Theme.Accent), Color.FromArgb(0, Theme.Accent), true);
            Theme.Lit(g, card, S(14), s);
            var p = Pill;
            if (on)
            {
                if (!Theme.IsLight) Theme.Halo(g, p, p.Height / 2f, Theme.Accent, S(4), 120);
                Theme.AccentFill(g, p, p.Height / 2f);
            }
            else
            {
                Theme.Well(g, p, p.Height / 2f, s);
                Theme.Stroke(g, p, Ring ? Theme.Text : Theme.Sub, p.Height / 2f, Math.Max(1.5f, s * 1.5f));
            }
            float d = on ? S(26) : S(20);
            float kx = on ? p.Right - S(4) - d : p.X + S(7);
            var kr = new RectangleF(kx, p.Y + (p.Height - d) / 2, d, d);
            Kit.Dot(g, on ? Color.White : Theme.Sub, kr);
            if (on) Kit.Stroke(g, kr, 999, Color.FromArgb(50, 0, 0, 0), Math.Max(1, s));
            if (Ring && on) Theme.Stroke(g, RectangleF.Inflate(p, S(3), S(3)), Theme.Text, p.Height / 2f + S(3), Math.Max(1, s));
            Ux.Text(g, Title, fTitle, TitleRect, Theme.Text, Ux.L);
            Ux.Text(g, Sub, fSub, SubRect, Theme.Sub, Ux.L);
        }

        void Flip() { On = !On; Changed?.Invoke(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Flip(); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { Flip(); e.Handled = true; } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }
}
