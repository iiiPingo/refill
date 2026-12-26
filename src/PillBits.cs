using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // the pills behind the arrow, opened under it while something is dragged over it
    sealed class PillShelf : MbControl, IGlassy
    {
        List<(string key, string text)> rows = new List<(string, string)>();
        Func<string, bool> takes = k => true; string hot;
        public PillShelf(float scale) : base(scale) { Visible = false; TakesFocus = false; Font = Theme.Word(10f); }
        int RowH => S(34);
        public Size Fit(List<(string, string)> list)
        {
            rows = list; hot = null;
            return new Size(Math.Max(S(150), rows.Max(r => Ux.Wide(r.text, Font)) + S(48)), rows.Count * RowH + S(12));
        }
        public void Offer(Func<string, bool> can, string over)
        {
            takes = can;
            if (hot != over) hot = over;
            Invalidate();
        }
        RectangleF Row(int i) => new RectangleF(S(6), S(6) + i * RowH, Width - S(12), RowH);
        public string KeyAt(Point p) => rows.Where((r, i) => Row(i).Contains(p)).Select(r => r.key).FirstOrDefault();
        public IReadOnlyList<string> KeysForTest => rows.Select(r => r.key).ToList();
        public Point MiddleForTest(string key) { var r = Row(rows.FindIndex(x => x.key == key)); return Point.Round(new PointF(r.X + r.Width / 2, r.Y + r.Height / 2)); }

        RectangleF Panel => new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
        Color Ink(string key) => !takes(key) ? Kit.Alpha(Theme.Sub, .5) : key == hot ? Kit.Ink(Theme.Accent) : Theme.Text;
        void IGlassy.Compose(GlassPen p)
        {
            p.At = GlassPen.Top;   // over the pictures, and solid: its names are read while they are under it
            p.Fill(Panel, S(14), Color.FromArgb(255, Theme.Card));
            p.Ring(Panel, S(14), Theme.KitEdge);
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].key == hot && takes(hot)) p.Fill(Row(i), RowH / 2f, Theme.Accent);
                p.Text(rows[i].text, Font, Row(i), Ink(rows[i].key), Ux.C | TextFormatFlags.EndEllipsis);
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try
            {
                var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.Back(g, this);
                Kit.Fill(g, Panel, S(14), Theme.Card);
                Kit.Stroke(g, Panel, S(14), Theme.KitEdge, Math.Max(1, s));
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i].key == hot && takes(hot)) Kit.Fill(g, Row(i), RowH / 2f, Theme.Accent);
                    Kit.Label(g, rows[i].text, Font, Row(i), Ink(rows[i].key), Ux.C | TextFormatFlags.EndEllipsis);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
    }

    // what a drop on a pill did: the words, Undo, and Always where a rule would say the same
    sealed class MoveNote : MbControl
    {
        const int Stays = 9000;
        readonly Timer hide = new Timer { Interval = Stays };
        readonly FlatBtn undo, always;
        string text = "";
        public bool On;
        public string TextForTest => text;
        public bool UndoForTest => undoDo != null;
        public bool AlwaysForTest => alwaysDo != null;
        public void PressForTest(string which) { (which == "undo" ? undoDo : alwaysDo)?.Invoke(); }
        Action undoDo, alwaysDo;

        public MoveNote(float scale) : base(scale)
        {
            Visible = false; TakesFocus = false; Font = Theme.Body(10.5f);
            undo = new FlatBtn("Undo", scale) { Size = new Size(S(70), S(32)) };
            always = new FlatBtn("Always", scale) { Size = new Size(S(78), S(32)) };
            undo.Click += (o, e) => undoDo?.Invoke();
            always.Click += (o, e) => alwaysDo?.Invoke();
            Controls.Add(undo); Controls.Add(always);
            // it waits while the pointer is on it
            hide.Tick += (o, e) => { if (IsHandleCreated && ClientRectangle.Contains(PointToClient(MousePosition))) return; Away(); };
        }

        public void Say(string t, Action onUndo, Action onAlways)
        {
            text = t; undoDo = onUndo; alwaysDo = onAlways;
            int buttons = (onUndo != null ? undo.Width + S(4) : 0) + (onAlways != null ? always.Width + S(4) : 0);
            int room = Parent != null ? Parent.ClientSize.Width - S(40) : S(700);
            int w = Math.Min(room, Ux.Wide(t, Font) + S(40) + buttons);
            Size = new Size(Math.Max(S(200), w), S(48));
            if (Parent != null) Location = new Point((Parent.ClientSize.Width - Width) / 2, Parent.ClientSize.Height - Height - S(20));
            int x = Width - S(8);
            always.Visible = onAlways != null; if (onAlways != null) { x -= always.Width; always.Location = new Point(x, (Height - always.Height) / 2); x -= S(4); }
            undo.Visible = onUndo != null; if (onUndo != null) { x -= undo.Width; undo.Location = new Point(x, (Height - undo.Height) / 2); }
            On = true; Visible = true; BringToFront();
            hide.Stop(); hide.Start();
            Invalidate();
        }

        public void Away() { hide.Stop(); On = false; Visible = false; }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try
            {
                var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
                Theme.Back(g, this);
                var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
                Kit.Fill(g, r, r.Height / 2, Theme.Raised);
                Kit.Stroke(g, r, r.Height / 2, Theme.KitEdge, Math.Max(1, s));
                int right = undo.Visible ? undo.Left : always.Visible ? always.Left : Width - S(12);
                Kit.Label(g, text, Font, new RectangleF(S(20), 0, Math.Max(1, right - S(26)), Height), Theme.Text, Ux.L | TextFormatFlags.EndEllipsis);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
        protected override void Dispose(bool disposing) { if (disposing) hide.Dispose(); base.Dispose(disposing); }
    }
}
