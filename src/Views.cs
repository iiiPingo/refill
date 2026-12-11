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
            Show = "", Search = "", Remove = "", Add = "", Pause = "", Play = "", Move = "", Copy = "\uE8C8", Info = "\uE946", Recycle = "\uE74D";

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
    class MoveList : MbControl
    {
        public event Action<MoveRecord, string> Act;    // "undo", "open", "show"
        public Func<Kind, string> FolderName = k => Kinds.DefaultFolder(k);
        public string Empty = "Nothing sorted yet.";
        public bool Scrolls = true;
        List<MoveRecord> rows = new List<MoveRecord>();
        readonly SmoothScroller sc;
        readonly Font fName, fSub, fIcon, fBtn;
        int hover = -1; string hoverBtn;
        Point downAt; MoveRecord downRow;

        public MoveList(float scale) : base(scale)
        {
            fName = Theme.UiSemi(10f); fSub = Theme.Ui(8.75f); fIcon = Theme.SymbolFont(12f); fBtn = Theme.SymbolFont(10.5f);
            sc = new SmoothScroller(this, () => Scrolls ? rows.Count * RowH - Height : 0) { S = v => S(v) };
        }

        int RowH => S(58);
        public void SetRows(IEnumerable<MoveRecord> list) { rows = list.ToList(); sc.Fit(); Invalidate(); }
        public int Count => rows.Count;
        void Repaint() { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate); } catch { } }

        Rectangle Row(int i) => new Rectangle(0, i * RowH - sc.Value, Width - S(14), RowH - S(6));

        // the buttons a row offers, right to left
        List<(string act, string glyph, string tip)> Buttons(MoveRecord m)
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
                b.Add(("undo", Glyphs.Undo, "Undo"));
            }
            else if (m.State == MoveState.Undone && Paths.Exists(m.RestoredTo ?? ""))
            {
                b.Add(("show", Glyphs.Show, "Show in folder"));
                b.Add(("open", Glyphs.Open, "Open"));
            }
            return b;
        }

        Rectangle Btn(Rectangle row, int k) => new Rectangle(row.Right - S(10) - (k + 1) * S(34) - k * S(4), row.Y + (row.Height - S(32)) / 2, S(34), S(32));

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

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            if (rows.Count == 0)
            {
                TextRenderer.DrawText(g, Empty, fSub, new Rectangle(0, 0, Width, S(40)), Theme.Dim, Ux.L);
                return;
            }
            int first = Math.Max(0, sc.Value / RowH), last = Math.Min(rows.Count - 1, (sc.Value + Height) / RowH);
            for (int i = first; i <= last; i++)
            {
                var m = rows[i];
                var r = Row(i);
                bool dim = m.State != MoveState.Done;
                Theme.Tile(g, r, i == hover ? Theme.CardHover : Theme.Card, S(8), s);
                var ic = new Rectangle(r.X + S(12), r.Y + (r.Height - S(32)) / 2, S(32), S(32));
                // a preview of the file where it is now (sorted, or back where it was after an Undo)
                string here = m.State == MoveState.Done ? m.To : m.State == MoveState.Undone ? (m.RestoredTo ?? m.From) : null;
                var thumb = !dim && here != null && m.Kind != Kind.Folders ? RowThumbs.Get(here, S(32), Repaint) : null;
                if (thumb != null) RowThumbs.Draw(g, thumb, ic, S(8));
                else
                {
                    Theme.Fill(g, ic, dim ? Theme.CardSoft : Theme.AccentSoft, S(8));
                    Icons.Glyph(g, Glyphs.Of(m.Kind), fIcon, ic, dim ? Theme.Dim : Theme.AccentText);
                }
                var buttons = i == hover ? Buttons(m) : new List<(string act, string glyph, string tip)>();
                int textR = buttons.Count > 0 ? Btn(r, buttons.Count - 1).X - S(8) : r.Right - S(90);
                int tx = ic.Right + S(12);
                TextRenderer.DrawText(g, m.Name, fName, new Rectangle(tx, r.Y + S(8), textR - tx, S(22)), dim ? Theme.Sub : Theme.Text, Ux.L);
                TextRenderer.DrawText(g, Where(m, FolderName), fSub, new Rectangle(tx, r.Y + S(29), textR - tx, S(18)), m.State == MoveState.Failed ? Theme.Red : Theme.Sub, Ux.L);
                if (buttons.Count == 0)
                    TextRenderer.DrawText(g, Glyphs.When(m.When), fSub, new Rectangle(r.Right - S(100), r.Y, S(88), r.Height), Theme.Dim, Ux.R);
                for (int k = 0; k < buttons.Count; k++)
                {
                    var br = Btn(r, k);
                    bool hb = hoverBtn == buttons[k].act;
                    Theme.Fill(g, br, hb ? Theme.BtnHover : Theme.Btn, S(6));
                    Icons.Glyph(g, buttons[k].glyph, fBtn, br, buttons[k].act == "undo" ? Theme.AccentText : Theme.Text);
                }
            }
            if (Scrolls) sc.DrawBar(g);
        }

        int HitRow(Point p) { for (int i = 0; i < rows.Count; i++) if (Row(i).Contains(p)) return i; return -1; }

        string HitBtn(int row, Point p)
        {
            if (row < 0) return null;
            var b = Buttons(rows[row]);
            for (int k = 0; k < b.Count; k++) if (Btn(Row(row), k).Contains(p)) return b[k].act;
            return null;
        }

        readonly ToolTip tip = new ToolTip();
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) return;
            if (e.Button == MouseButtons.Left && downRow != null &&
                (Math.Abs(e.X - downAt.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - downAt.Y) > SystemInformation.DragSize.Height))
            {
                // drag the file out (into Discord, a chat, Explorer). Copy only, so Explorer never moves it away.
                string f = downRow.State == MoveState.Undone ? downRow.RestoredTo : downRow.To;
                downRow = null;
                if (Paths.Exists(f)) try { DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { f }), DragDropEffects.Copy); } catch (Exception ex) { Log.Crash(ex); }
                return;
            }
            int h = HitRow(e.Location);
            string hb = HitBtn(h, e.Location);
            if (h != hover || hb != hoverBtn)
            {
                hover = h; hoverBtn = hb;
                Cursor = hb != null ? Cursors.Hand : Cursors.Default;
                var b = h >= 0 ? Buttons(rows[h]).FirstOrDefault(x => x.act == hb) : default;
                tip.SetToolTip(this, hb != null ? b.tip : (h >= 0 ? "Drag to copy the file into a chat or folder" : ""));
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); hover = -1; hoverBtn = null; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (sc.MouseDown(e)) return;
            int h = HitRow(e.Location);
            downRow = h >= 0 && HitBtn(h, e.Location) == null ? rows[h] : null;
            downAt = e.Location;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            downRow = null;
            if (sc.MouseUp(e) || e.Button != MouseButtons.Left) return;
            int h = HitRow(e.Location);
            string b = HitBtn(h, e.Location);
            if (b != null) Act?.Invoke(rows[h], b);
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int h = HitRow(e.Location);
            if (h >= 0 && HitBtn(h, e.Location) == null) Act?.Invoke(rows[h], "open");
        }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); if (Scrolls) sc.Wheel(e.Delta, RowH * 1.5f); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); sc.Fit(); }
        protected override void Dispose(bool disposing) { if (disposing) { sc.Dispose(); tip.Dispose(); } base.Dispose(disposing); }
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
            g.Clear(BackColor);
            if (cards.Count == 0) TextRenderer.DrawText(g, "Your folders show up here once Refill sorts the first file into them.", fSub, new Rectangle(0, 0, Width, S(30)), Theme.Dim, Ux.L);
            for (int i = 0; i < cards.Count; i++)
            {
                var c = cards[i]; var r = Cell(i);
                Theme.Tile(g, r, i == hover && c.On ? Theme.CardHover : Theme.Card, S(8), s);
                Color main = c.On ? Theme.Text : Theme.Dim;
                Icons.Glyph(g, Glyphs.Of(c.Kind), fIcon, new Rectangle(r.X + S(12), r.Y + S(10), S(24), S(26)), c.On ? Theme.AccentText : Theme.Dim);
                TextRenderer.DrawText(g, c.Name, fName, new Rectangle(r.X + S(42), r.Y + S(10), r.Width - S(50), S(26)), main, Ux.L);
                string unit = c.Kind == Kind.Folders ? "folder" : "file";
                string sub = !c.On ? "Off" : c.Count < 0 ? "Not made yet" : c.Count == 1 ? "1 " + unit : c.Count + " " + unit + "s";
                TextRenderer.DrawText(g, sub, fSub, new Rectangle(r.X + S(14), r.Bottom - S(36), r.Width - (c.Count >= 0 ? S(80) : S(24)), S(26)), Theme.Sub, Ux.L);
                if (c.Count >= 0)
                {
                    var b = OpenBtn(r);
                    Theme.Fill(g, b, i == hover && hoverOpen ? Theme.BtnHover : Theme.Chip, S(6));
                    TextRenderer.DrawText(g, "Open", fSub, b, Theme.Text, Ux.C);
                }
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
    class BigSwitch : MbControl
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
            g.Clear(BackColor);
            Theme.Tile(g, new Rectangle(0, 0, Width - 1, Height - 1), Theme.Card, S(10), s);
            var p = Pill;
            if (on) Theme.Fill(g, p, Theme.Accent, p.Height / 2f);
            else Theme.Stroke(g, p, Focused ? Theme.Text : Theme.Sub, p.Height / 2f, Math.Max(1.5f, s * 1.5f));
            float d = on ? S(24) : S(20);
            float kx = on ? p.Right - S(5) - d : p.X + S(7);
            using (var b = new SolidBrush(on ? Theme.Ink : Theme.Sub)) g.FillEllipse(b, kx, p.Y + (p.Height - d) / 2, d, d);
            TextRenderer.DrawText(g, Title, fTitle, new Rectangle(p.Right + S(18), S(10), Width - p.Right - S(30), S(26)), Theme.Text, Ux.L);
            TextRenderer.DrawText(g, Sub, fSub, new Rectangle(p.Right + S(18), S(34), Width - p.Right - S(30), S(20)), Theme.Sub, Ux.L);
        }

        void Flip() { On = !On; Changed?.Invoke(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Flip(); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { Flip(); e.Handled = true; } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }
}
