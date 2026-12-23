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
        public const string Gallery = "", Clean = "", Left = "\uE718", Rules = "", Stats = "", Never = "", Edit = "", Check = "";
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
            SetRows(moves.Select(ToRow));
        }
        public new int Count => moves.Count;
        public List<MoveRecord> SelectedMoves => Selected.Select(r => r.Tag).OfType<MoveRecord>().ToList();

        RowItem ToRow(MoveRecord m)
        {
            bool dim = m.State != MoveState.Done;
            // a preview of the file where it is now (sorted, or back where it was after an Undo)
            string here = m.State == MoveState.Done ? m.To : m.State == MoveState.Undone ? (m.RestoredTo ?? m.From) : null;
            return new RowItem
            {
                Key = m.Id, Tag = m, Title = m.Name, Sub = Where(m, FolderName), Right = Glyphs.When(m.When), Dim = dim,
                Glyph = Glyphs.Of(m.Kind), MakeButtons = () => Buttons(m),
                Thumb = !dim && here != null && m.Kind != Kind.Folders ? here : null,
                DragPath = dim && m.State != MoveState.Undone ? null : here,   // checked when it's dragged
                SubColor = m.State == MoveState.Failed ? Theme.Red : Color.Empty,
            };
        }

        // the buttons a row offers, right to left
        public static List<(string act, string glyph, string tip)> Buttons(MoveRecord m)
        {
            var b = new List<(string act, string glyph, string tip)>();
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
                default: return "to " + Path.GetFileName(Path.GetDirectoryName(m.To)) + "  ·  " + m.Reason;
            }
        }
    }

    // ---------------------------------------------------------------- folder cards on Home
    class FolderCards : MbControl
    {
        public class Card { public Kind Kind; public string Name, Path; public int Count = -1; public bool On; }
        public event Action<Card> Open;
        List<Card> cards = new List<Card>();
        int hover = -1; bool hoverOpen;
        readonly Font fName, fSub, fIcon;

        public FolderCards(float scale) : base(scale)
        {
            fName = Theme.UiSemi(10f); fSub = Theme.Ui(8.75f); fIcon = Theme.SymbolFont(13f);
        }

        public void SetCards(IEnumerable<Card> list) { cards = list.ToList(); Invalidate(); }
        int Cols => Math.Max(1, (Width + S(10)) / S(160));
        public int NeededHeight(int width) { if (cards.Count == 0) return S(30); int cols = Math.Max(1, (width + S(10)) / S(160)); return ((cards.Count + cols - 1) / cols) * S(94) - S(10); }

        Rectangle Cell(int i)
        {
            int cols = Cols, w = (Width - (cols - 1) * S(10)) / cols;
            return new Rectangle((i % cols) * (w + S(10)), (i / cols) * S(94), w, S(84));
        }
        Rectangle OpenBtn(Rectangle c) => new Rectangle(c.Right - S(62), c.Bottom - S(36), S(52), S(26));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            if (cards.Count == 0) Ux.Text(g, "Your folders show up here once Refill sorts the first file into them.", fSub, new Rectangle(0, 0, Width, S(30)), Theme.Dim, Ux.L);
            for (int i = 0; i < cards.Count; i++)
            {
                var c = cards[i]; var r = Cell(i);
                var pen = GlassPen.Of(g);
                GraphicsState lifted = null;
                if (pen != null)
                {
                    float up = pen.Glide(100 + i, i == hover && c.On ? 1 : 0, 16, .55f);
                    if (up > .01f) pen.Shadow(r, S(15), S(6) * up, S(8), .3f * up);
                    lifted = KitFeel.ScaleAbout(g, r, 1 + .02 * up);
                    g.TranslateTransform(0, -S(2) * up);
                    var lit = hoverOpen ? OpenBtn(r) : r; lit.Offset(0, -(int)Math.Round(S(2) * up));
                    pen.Spot(lit, hoverOpen ? S(13) : S(15), i == hover && c.On, 1, hoverOpen ? (object)("open " + i) : null);
                }
                Theme.Tile(g, r, i == hover && c.On ? Theme.CardHover : Theme.Card, pen != null ? S(15) : S(12), s);
                Color main = c.On ? Theme.Text : Theme.Dim;
                // the folder's type colour as a small lit tile behind its glyph
                var it = new Rectangle(r.X + S(12), r.Y + S(10), S(28), S(28));
                var tc = c.On ? Theme.KindTint(c.Kind) : Theme.Dim;
                Kit.Grad(g, it, S(8), Color.FromArgb(Theme.IsLight ? 52 : 74, tc), Color.FromArgb(Theme.IsLight ? 24 : 30, tc), false);
                Icons.Glyph(g, Glyphs.Of(c.Kind), fIcon, it, c.On ? tc : Theme.Dim);
                Ux.Text(g, c.Name, fName, new Rectangle(r.X + S(48), r.Y + S(11), r.Width - S(56), S(26)), main, Ux.L);
                string unit = c.Kind == Kind.Folders ? "folder" : "file";
                string sub = !c.On ? "Off" : c.Count < 0 ? "Not made yet" : c.Count == 1 ? "1 " + unit : c.Count + " " + unit + "s";
                Ux.Text(g, sub, fSub, new Rectangle(r.X + S(14), r.Bottom - S(36), r.Width - (c.Count >= 0 ? S(80) : S(24)), S(26)), Theme.Sub, Ux.L);
                if (c.Count >= 0)
                {
                    var b = OpenBtn(r);
                    Theme.Fill(g, b, i == hover && hoverOpen ? Theme.BtnHover : Theme.Chip, pen != null ? S(13) : S(7));
                    Theme.Lit(g, b, S(7), s);
                    Ux.Text(g, "Open", fSub, b, Theme.Text, Ux.C);
                }
                if (lifted != null) g.Restore(lifted);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = -1; bool o = false;
            for (int i = 0; i < cards.Count; i++) if (Cell(i).Contains(e.Location)) { h = i; o = cards[i].Count >= 0 && OpenBtn(Cell(i)).Contains(e.Location); }
            if (h != hover || o != hoverOpen) { hover = h; hoverOpen = o; Cursor = h >= 0 && cards[h].Count >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            for (int i = 0; i < cards.Count; i++) if (Cell(i).Contains(e.Location) && cards[i].Count >= 0) Open?.Invoke(cards[i]);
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
            fTitle = Theme.UiTitle(13f); fSub = Theme.Ui(9.5f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            Height = S(64);
        }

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
            Ux.Text(g, Title, fTitle, new Rectangle(p.Right + S(18), S(10), Width - p.Right - S(30), S(26)), Theme.Text, Ux.L);
            Ux.Text(g, Sub, fSub, new Rectangle(p.Right + S(18), S(34), Width - p.Right - S(30), S(20)), Theme.Sub, Ux.L);
        }

        void Flip() { On = !On; Changed?.Invoke(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Flip(); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { Flip(); e.Handled = true; } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }
}
