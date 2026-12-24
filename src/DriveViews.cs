using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // ---------------------------------------------------------------- the space map: a folder's parts as blocks sized by what
    // they take. A click goes into a folder, the path at the top goes back, a right-click opens it in Explorer.
    class SpaceMap : MbControl
    {
        public event Action<string> OpenFolder;
        DiskNode top, node;
        readonly List<(RectangleF r, DiskNode n, long size, string name)> blocks = new List<(RectangleF, DiskNode, long, string)>();
        int hover = -1;
        bool upHover;
        readonly Font fName, fSub;

        public SpaceMap(float scale) : base(scale)
        {
            fName = Theme.UiSemi(9.5f); fSub = Theme.Body(8.5f);
        }

        public void SetTree(DiskNode tree)
        {
            // keep the place he was looking at across a new scan
            var path = new List<string>();
            for (var n = node; n != null && n.Parent != null; n = n.Parent) path.Insert(0, n.Name);
            top = node = tree;
            foreach (var p in path) { var kid = node?.Kid(p); if (kid == null) break; node = kid; }
            hover = -1; Invalidate();
        }
        public DiskNode NodeForTest => node;
        public DiskNode Tree => top;
        public Action<Action> Trip = step => step();   // the window's trail: Back and Forward follow the folders opened here
        // the folders opened, one inside the other
        public List<string> Path
        {
            get { var path = new List<string>(); for (var n = node; n != null && n.Parent != null; n = n.Parent) path.Insert(0, n.Name); return path; }
            set { node = top; foreach (var p in value) { var kid = node?.Kid(p); if (kid == null) break; node = kid; } hover = -1; Invalidate(); }
        }
        void Enter(DiskNode n) => Trip(() => { node = n; hover = -1; Invalidate(); });
        public void GoForTest(string kid) { var k = node?.Kid(kid); if (k != null) Enter(k); }

        Rectangle UpRect => new Rectangle(0, 0, S(56), S(26));

        // squarified rows: keeps the blocks near square, so small ones stay readable
        public static List<RectangleF> Squares(IList<long> sizes, RectangleF area)
        {
            var result = new List<RectangleF>();
            double total = sizes.Sum(x => (double)x);
            if (total <= 0 || area.Width <= 0 || area.Height <= 0) { result.AddRange(sizes.Select(_ => RectangleF.Empty)); return result; }
            double scale = area.Width * (double)area.Height / total;
            var free = area;
            int i = 0;
            while (i < sizes.Count)
            {
                float side = Math.Max(1, Math.Min(free.Width, free.Height));
                int n = 1;
                double Worst(int count)
                {
                    double sum = 0, max = 0, min = double.MaxValue;
                    for (int k = i; k < i + count; k++) { double a = Math.Max(1e-6, sizes[k] * scale); sum += a; max = Math.Max(max, a); min = Math.Min(min, a); }
                    return Math.Max(side * side * max / (sum * sum), sum * sum / (side * side * min));
                }
                while (i + n < sizes.Count && Worst(n + 1) <= Worst(n)) n++;
                double row = 0; for (int k = i; k < i + n; k++) row += sizes[k] * scale;
                bool wide = free.Width >= free.Height;   // a column on the left when wide, else a row on top
                float thick = (float)Math.Min(wide ? free.Width : free.Height, row / side), at = 0;
                for (int k = i; k < i + n; k++)
                {
                    float len = row > 0 ? (float)(side * (sizes[k] * scale) / row) : 0;
                    result.Add(wide ? new RectangleF(free.X, free.Y + at, thick, len) : new RectangleF(free.X + at, free.Y, len, thick));
                    at += len;
                }
                free = wide ? new RectangleF(free.X + thick, free.Y, Math.Max(0, free.Width - thick), free.Height) : new RectangleF(free.X, free.Y + thick, free.Width, Math.Max(0, free.Height - thick));
                i += n;
            }
            return result;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            blocks.Clear();
            if (ClientSize.Width <= 0 || ClientSize.Height <= S(40)) return;
            if (node == null) { Ux.Text(g, "Nothing to show yet.", fSub, new Rectangle(0, 0, Width, S(30)), Theme.Dim, Ux.L); return; }
            int tx = 0;
            if (node.Parent != null)
            {
                Theme.Tile(g, UpRect, HoverFade.Mix(this, "up", upHover, Theme.Card, Theme.CardHover), S(13), s);
                Kit.Hover(g, UpRect, S(13), upHover, "up");
                Ux.Text(g, "Up", fName, UpRect, Theme.Text, Ux.C);
                tx = UpRect.Right + S(10);
            }
            Ux.Text(g, node.FullPath + " · " + Cleanup.Size(node.Size), fSub, new Rectangle(tx, 0, Math.Max(0, Width - tx), S(26)), Theme.Sub, Ux.L);

            var parts = node.Kids.Take(40).Select(k => (n: k, size: k.Size, name: k.Name)).ToList();
            long rest = node.Size - parts.Sum(p => p.size);
            if (rest > 0) parts.Add((null, rest, "Files here and smaller folders"));
            parts = parts.OrderByDescending(p => p.size).ToList();
            var area = new RectangleF(0, S(34), Width - 1, Height - S(34) - 1);
            var rects = Squares(parts.Select(p => p.size).ToList(), area);
            for (int i = 0; i < parts.Count; i++)
            {
                var r = RectangleF.Inflate(rects[i], -S(2), -S(2));
                blocks.Add((r, parts[i].n, parts[i].size, parts[i].name));
                if (r.Width < 2 || r.Height < 2) continue;
                Color back = parts[i].n == null ? Theme.CardSoft : Kit.Mix(Theme.Card, Theme.Accent, .10 + .06 * (i % 4));
                back = Kit.Mix(back, Theme.Accent, .14 * HoverFade.At(this, i, i == hover));
                Theme.Tile(g, r, back, Math.Min(S(8), Math.Min(r.Width, r.Height) / 3), s);
                Kit.Hover(g, r, Math.Min(S(8), Math.Min(r.Width, r.Height) / 3), i == hover && parts[i].n != null, i);
                if (r.Width < S(48) || r.Height < S(22)) continue;
                var line = new Rectangle((int)r.X + S(8), (int)r.Y + S(5), (int)r.Width - S(12), S(18));
                Ux.Text(g, parts[i].name, fName, line, Theme.Text, Ux.L);
                if (r.Height >= S(42)) Ux.Text(g, Cleanup.Size(parts[i].size), fSub, new Rectangle(line.X, line.Bottom, line.Width, S(16)), Theme.Sub, Ux.L);
            }
        }

        int Hit(Point p) => blocks.FindIndex(b => b.r.Contains(p));

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = Hit(e.Location);
            bool up = node?.Parent != null && UpRect.Contains(e.Location);
            if (h == hover && up == upHover) return;
            hover = h; upHover = up;
            Cursor = up || h >= 0 && blocks[h].n != null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; upHover = false; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (node == null) return;
            int h = Hit(e.Location);
            if (e.Button == MouseButtons.Right) { OpenFolder?.Invoke(h >= 0 && blocks[h].n != null ? blocks[h].n.FullPath : node.FullPath); return; }
            if (e.Button != MouseButtons.Left) return;
            if (node.Parent != null && UpRect.Contains(e.Location)) { Enter(node.Parent); return; }
            if (h < 0 || blocks[h].n == null) return;
            // a folder with nothing big enough inside opens in Explorer
            if (blocks[h].n.Kids.Count == 0) { OpenFolder?.Invoke(blocks[h].n.FullPath); return; }
            Enter(blocks[h].n);
        }
        protected override void Dispose(bool disposing) { if (disposing) { fName.Dispose(); fSub.Dispose(); } base.Dispose(disposing); }
    }
}
