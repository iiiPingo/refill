using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // "Uni > CSCI 232 > Labs" above the folder view: each part is a click back, and a place to drop on. A path too long for
    // the page keeps its first and last parts; what is between them waits behind the dots.
    sealed class GalleryCrumbs : MbControl
    {
        public event Action<string> Go;
        struct Part { public string Text, Path; public Rectangle At; public List<(string text, string path)> Inside; }
        readonly List<Part> parts = new List<Part>();
        readonly Font font;
        string root, label, dir;
        int hover = -1;
        const string Dots = "\u2026";

        public GalleryCrumbs(float scale) : base(scale) { font = Theme.UiSemi(10f); Visible = false; }

        public void Show(string rootPath, string rootLabel, string at)
        {
            root = rootPath; label = rootLabel; dir = at;
            Visible = root != null;
            Invalidate();
        }

        int Side => S(6);    // round a name, inside its hover glass
        int Gap => S(16);    // the arrow between two parts

        public string[] FoldersForTest;
        List<(string text, string path)> Between()
        {
            var all = new List<(string text, string path)>();
            if (FoldersForTest != null) all.AddRange(FoldersForTest.Select(n => (n, n)));
            else
            {
                string here = Paths.Full(dir), top = Paths.Full(root);
                while (here != null && !Paths.Same(here, top) && Paths.Under(here, top)) { all.Insert(0, (Path.GetFileName(here), here)); here = Path.GetDirectoryName(here); }
            }
            all.Insert(0, (label, root));
            return all;
        }

        void Build()
        {
            parts.Clear();
            if (root == null || dir == null) return;
            var all = Between();
            int Room(string t) => Ux.Wide(t, font, Ux.L) + 2 * Side;
            int Need(IEnumerable<string> names) => names.Sum(Room) + Gap * (names.Count() - 1);
            // too long: the middle folds, the folder he is in and the ones nearest it stay longest
            int fold = 0;
            List<string> Names() => all.Take(1).Select(a => a.text).Concat(fold > 0 ? new[] { Dots } : new string[0]).Concat(all.Skip(1 + fold).Select(a => a.text)).ToList();
            while (fold < all.Count - 2 && Need(Names()) > Width) fold++;
            bool noRoot = all.Count > 1 && Need(Names()) > Width;   // still too long: the first one goes behind the dots too
            int first = noRoot ? all.Count - 1 : 1 + fold;
            int x = 0;
            void Add(string text, string path, List<(string, string)> inside)
            {
                int w = Math.Max(S(24), Math.Min(Room(text), Width - x));
                parts.Add(new Part { Text = text, Path = path, At = new Rectangle(x, 0, w, Height), Inside = inside });
                x += w + Gap;
            }
            if (!noRoot) Add(all[0].text, all[0].path, null);
            var hidden = noRoot ? all.Take(first).ToList() : all.Skip(1).Take(fold).ToList();
            if (hidden.Count > 0) Add(Dots, hidden[hidden.Count - 1].path, hidden);
            foreach (var a in all.Skip(first)) Add(a.text, a.path, null);
        }

        // the words stand in the middle of their hover glass, so there is the same room on both sides whichever way they are drawn
        // (measured and drawn width differ by a few pixels), and the arrows in the middle between two names
        Rectangle Words(Part p) => new Rectangle(p.At.X + Side, p.At.Y, p.At.Width - 2 * Side, p.At.Height);
        public List<(string text, Rectangle at)> PartsForTest { get { Build(); return parts.Select(p => (p.Text, p.At)).ToList(); } }
        public Font FontForTest => font;
        public string At(Point p) { Build(); foreach (var part in parts) if (part.At.Contains(p)) return part.Path; return null; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Back(g, this);
            Build();
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                bool last = i == parts.Count - 1, over = i == hover && !last;
                Kit.Hover(g, new RectangleF(p.At.X, p.At.Y + S(4), p.At.Width, p.At.Height - S(8)), S(10), over, i, .8f);
                Ux.Text(g, p.Text, font, Words(p), over || last ? Theme.Text : Theme.Sub, Ux.L | TextFormatFlags.HorizontalCenter);
                if (last) continue;
                Icons.Draw(g, "\uE76C", new RectangleF(p.At.Right, 0, Gap, Height), Theme.Dim, S(12));
            }
        }

        int Hit(Point p) { for (int i = 0; i < parts.Count; i++) if (parts[i].At.Contains(p)) return i; return -1; }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = Hit(e.Location); if (h != hover) { hover = h; Cursor = h >= 0 && h < parts.Count - 1 ? Cursors.Hand : Cursors.Default; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int h = Hit(e.Location);
            if (h < 0) return;
            if (parts[h].Inside == null) { Go?.Invoke(parts[h].Path); return; }
            FoldedMenu(parts[h].Inside).PopAt(PointToScreen(new Point(parts[h].At.X, Height)));
        }
        ToolStripDropDown FoldedMenu(List<(string text, string path)> inside)
        {
            var m = Menus.Make(s);
            foreach (var (text, path) in inside) m.Item(text, () => Go?.Invoke(path), s);
            return m;
        }
        protected override void Dispose(bool disposing) { if (disposing) font.Dispose(); base.Dispose(disposing); }
    }
}
