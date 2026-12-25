using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // "From Gallery": the Gallery's own cards, pictures only, over the editor. A click adds one; Ctrl+click chooses several.
    sealed class LookEditPick : Control, IGlassy
    {
        readonly float s; readonly ILookHost host;
        readonly DarkBox find; readonly GalleryView cards; readonly FlatBtn add, cancel, more; readonly SLabel title;
        readonly List<FlatBtn> pills = new List<FlatBtn>(); readonly List<(string key, string label)> keys;
        List<GalleryItem> all = new List<GalleryItem>(); List<FlatBtn> behind = new List<FlatBtn>();
        static string pill = "all";       // the one looked at last
        public event Action<List<string>> Chosen; public event Action Closed;
        public GalleryView CardsForTest => cards; public TextBox FindForTest => find.Box;
        int S(float v) => (int)Math.Round(v * s);

        public LookEditPick(float scale, ILookHost host, Color back)
        {
            s = scale; this.host = host; BackColor = back;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleName = "Add from Gallery";
            title = new SLabel { Text = "Add from Gallery", Font = Theme.UiTitle(13f), ForeColor = Theme.Text, BackColor = back, AutoSize = true, UseMnemonic = false };
            find = new DarkBox(s) { BackColor = back, Height = S(36), AccessibleName = "Search pictures" };
            Ux.Cue(find.Box, "Search by name");
            find.Box.TextChanged += (o, e) => Show(true);
            cards = new GalleryView(s) { BackColor = back, Choosing = true, TileSize = 116 };
            cards.Open += p => Chosen?.Invoke(new List<string> { p });
            add = new FlatBtn("Add", s, true) { BackColor = back }; add.Click += (o, e) => Add();
            cancel = new FlatBtn("Cancel", s) { BackColor = back, Width = S(96) }; cancel.Click += (o, e) => Closed?.Invoke();
            cards.MouseUp += (o, e) => Count(); cards.KeyUp += (o, e) => Count();
            keys = host.PicturePills().ToList();
            if (!keys.Any(k => k.key == pill)) pill = keys.Count > 0 ? keys[0].key : "all";
            foreach (var (key, label) in keys)
            {
                string mine = key;
                var b = new FlatBtn(label, s, false) { Chip = true, BackColor = back, Tag = key, Height = S(32), TakesFocus = false };
                using (var f = Theme.UiSemi(10f)) b.Width = Math.Max(S(50), Ux.Wide(label, f) + S(24));
                b.Click += (o, e) => Go(mine);
                pills.Add(b); Controls.Add(b);
            }
            more = new FlatBtn("", s) { Chip = true, Drop = true, BackColor = back, Width = S(40), Height = S(32), TakesFocus = false, AccessibleName = "More pills", Visible = false };
            more.Click += (o, e) => { var m = Menus.Make(s); foreach (var b in behind) { string key = (string)b.Tag; m.Item(b.Text, () => Go(key), s, key == pill); } m.PopAt(more.PointToScreen(new Point(0, more.Height + S(2)))); };
            Controls.AddRange(new Control[] { title, find, more, cards, add, cancel });
        }

        public void Open() { Go(pill); Lay(); find.Box.Focus(); }

        void Go(string key)
        {
            pill = key;
            foreach (var b in pills) { b.Primary = (string)b.Tag == key; b.Invalidate(); }
            all = host.Pictures(key);
            cards.ClearPicked(); Show(true); Lay();
        }

        void Show(bool top)
        {
            string q = find.Box.Text.Trim();
            var got = q.Length == 0 ? all : all.Where(i => Path.GetFileName(i.Path).IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            cards.Empty = q.Length > 0 ? "No picture here has that in its name." : "No pictures here yet.";
            cards.SetItems(got); if (top) cards.ToTop();
            Count();
        }

        // the button says what a press does
        void Count()
        {
            int n = cards.Picked.Count;
            add.Enabled = n > 0;
            string t = n > 1 ? "Add " + n + " pictures" : "Add";
            if (add.Text != t || add.Width < S(80)) { add.Text = t; add.Width = Math.Max(S(80), Ux.Wide(t, add.Font, TextFormatFlags.Default) + S(36)); Lay(); }
            add.Invalidate();
        }
        void Add() { var got = cards.Picked.Select(i => i.Path).ToList(); if (got.Count > 0) Chosen?.Invoke(got); }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (cancel != null) Lay(); }
        void Lay()
        {
            if (Width < S(100)) return;
            int l = S(10), r = Width - S(10);
            title.Location = new Point(l, S(8));
            int fw = Math.Min(S(260), Math.Max(S(120), r - title.Right - S(20)));
            find.SetBounds(r - fw, S(2), fw, S(36));
            int x = l, y = S(50); behind = new List<FlatBtn>();
            int need = pills.Sum(b => b.Width + S(6));
            foreach (var b in pills)
            {
                bool fits = behind.Count == 0 && (need <= r - l || x + b.Width <= r - S(46));
                b.Visible = fits; if (!fits) { behind.Add(b); continue; }
                b.Location = new Point(x, y); x += b.Width + S(6);
            }
            more.Visible = behind.Count > 0; more.Location = new Point(x, y);
            int foot = Height - add.Height - S(2);
            add.Location = new Point(r - add.Width, foot); cancel.Location = new Point(add.Left - S(8) - cancel.Width, foot);
            cards.SetBounds(l, S(94), r - l, Math.Max(S(40), foot - S(10) - S(94)));
        }

        // Esc goes back to the picture, Enter adds; typing and the arrows are for what has the focus
        public bool HandleKey(Keys key)
        {
            var code = key & Keys.KeyCode; bool ctrl = (key & Keys.Control) != 0;
            if (code == Keys.Escape) { Closed?.Invoke(); return true; }
            if (code == Keys.Enter && !add.Focused && !cancel.Focused)
            {
                if (cards.Picked.Count > 0) Add();
                else if (cards.Focused && cards.Chosen().Count > 0) Chosen?.Invoke(cards.Chosen().Select(i => i.Path).ToList());
                return true;
            }
            if (code == Keys.Down && find.Box.Focused) { cards.Focus(); return true; }
            if (ctrl) return code != Keys.A && code != Keys.C && code != Keys.V && code != Keys.X && code != Keys.Z && code != Keys.Left && code != Keys.Right && code != Keys.Back && code != Keys.ControlKey;
            return code == Keys.F1 || code == Keys.F2;
        }

        void IGlassy.Compose(GlassPen p) { }   // it lies on quick look's own pane
        protected override void OnPaint(PaintEventArgs e) => e.Graphics.Clear(BackColor);
    }

    sealed partial class LookEdit
    {
        LookEditPick picker;
        public LookEditPick PickerForTest => picker;
        void OpenPicker()
        {
            if (picker != null || st.Doc == null) return;
            picker = new LookEditPick(s, req.Host, BackColor) { Bounds = ClientRectangle };
            picker.Closed += ClosePicker;
            picker.Chosen += files => { ClosePicker(); AddFiles(files); };
            hover = null; Say();
            Controls.Add(picker); picker.BringToFront(); picker.Open(); Invalidate();
        }
        // may be called from one of its own clicks
        void ClosePicker()
        {
            var p = picker; if (p == null) return;
            picker = null; p.Visible = false;
            if (IsHandleCreated) BeginInvoke((Action)(() => { Controls.Remove(p); p.Dispose(); })); else { Controls.Remove(p); p.Dispose(); }
            Focus(); Redo(true);
        }
    }
}
