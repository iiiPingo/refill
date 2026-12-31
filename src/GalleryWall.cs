using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // None: one grid or list, as folders and Starred have it. Section: one kind of file, by day. Overview: new, the piles, everything by day
    enum GalleryFlow { None, Section, Overview }
    enum CardShape { Card, Row, Pic, Small, Pile }

    partial class GalleryItem
    {
        public string Pile;            // a section's pile on the Overview: the key of the pill it opens
        public string Title = "", Note = "";   // a pile's name and what is in it
        public bool Twice => Section == "Recent" || Section == GalleryView.NewHead;   // the same file is in the list further down too (under New only the first one is drawn)
        public bool Flat => Doc || Audio || Gone;    // no picture of its own: a small card
        public GalleryItem Again(string section) { var c = (GalleryItem)MemberwiseClone(); c.Section = section; return c; }
    }

    // The wall: pictures and videos in their own shape in rows that fill the width, by day, other files in small cards under them.
    // The Overview has what is new and a pile for each section above it. In Tiles, List and Details only the days follow that view.
    partial class GalleryView
    {
        public const string NewHead = "New", PilesHead = "Your sections";
        GalleryFlow flow;
        public GalleryFlow Flow => flow;
        public string NewNote = "";
        bool Wall => flow != GalleryFlow.None && Cards && !Choosing;
        List<GalleryItem> given = new List<GalleryItem>();   // as they came, newest first
        CardShape[] styles = new CardShape[0];
        string[] groups = new string[0];
        int laidHeight, marksW;
        readonly List<(string text, int y, int to)> marks = new List<(string, int, int)>();
        int markHot = -1; bool markDown;
        volatile int wallHigh;             // the tallest a row gets: previews are made for it
        volatile HashSet<string> inSight;  // the wall: what is on screen. What was scrolled past isn't loaded any more
        internal CardShape ShapeForTest(int i) { EnsureLaid(); return styles[i]; }
        internal IReadOnlyList<(string text, string note, int y, int h)> HeadsForTest { get { EnsureLaid(); return heads; } }
        internal IReadOnlyList<(string text, int y, int to)> MarksForTest { get { EnsureLaid(); return marks; } }

        public void SetItems(IEnumerable<GalleryItem> list, GalleryFlow how) { flow = how; SetItems(list); }

        // the group a file's day is in
        internal static string Day(DateTime utc, DateTime now)
        {
            var d = utc.ToLocalTime().Date; int ago = (now.Date - d).Days;
            if (ago <= 0) return "Today";
            if (ago == 1) return "Yesterday";
            if (ago <= 7) return "Last week";
            if (d.Year == now.Year && d.Month == now.Month) return "Earlier this month";
            return FolderListing.Month(utc, now);
        }

        // the groups, and in the wall each day's pictures before its other files
        void Arrange()
        {
            items = given;
            if (flow == GalleryFlow.None || Choosing) { groups = new string[0]; return; }
            var now = DateTime.Now;
            bool heads = Wall || flow == GalleryFlow.Overview || byMonth;
            string Of(GalleryItem x) => x.Section.Length > 0 ? x.Section : !heads ? "" : byMonth ? FolderListing.Month(x.When, now) : Day(x.When, now);
            var of = given.Select(x => (x, g: Of(x))).ToList();
            if (Wall)
            {
                var order = new Dictionary<string, int>();
                foreach (var (_, g) in of) if (!order.ContainsKey(g)) order[g] = order.Count;
                of = of.OrderBy(z => order[z.g]).ThenBy(z => z.x.Pile == null && z.x.Flat ? 1 : 0).ToList();
            }
            items = of.Select(z => z.x).ToList(); groups = of.Select(z => z.g).ToArray();
            if (Wall) foreach (var p in small.Keys.ToList()) if (small.TryRemove(p, out _)) { if (thumbs.TryRemove(p, out var b)) b.Dispose(); lock (asked) asked.Remove(p); }   // made for a smaller card: too coarse for a row
        }
        readonly ConcurrentDictionary<string, byte> small = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);   // previews made for a card, not for a row of the wall
        internal int SmallForTest => small.Count;

        // ------------------------------------------------------------ layout
        int FlowHead(int y) => y == 0 ? S(38) : S(51);
        void LayFlow()
        {
            laidHeight = Height; marksW = 0; marks.Clear();
            wallHigh = (int)(S(tileSize * PicHigh) * Stretch) + 1;
            int right = Width - S(14);
            Flow_(right);
            // the dates beside the scroll bar need room of their own, only where there is something to scroll
            if (Wall && flow == GalleryFlow.Section && contentH > Height && heads.Count > 1 && right > S(420)) { marksW = S(62); Flow_(right - marksW); LayMarks(); }
        }

        void Flow_(int right)
        {
            heads.Clear(); mores.Clear(); Array.Clear(boxes, 0, boxes.Length);
            var above = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // what the New row has: not shown a second time in its day
            int y = 0, n = items.Count; bool roomy = right >= S(1040);   // in a smaller window the cards may be a little narrower, so as many fit beside each other
            for (int i = 0; i < n;)
            {
                int j = i; while (j < n && groups[j] == groups[i]) j++;
                string g = groups[i], sec = items[i].Section;
                var its = Enumerable.Range(i, j - i).Where(k => !above.Contains(items[k].Path)).ToArray();
                if (its.Length == 0) { i = j; continue; }
                if (g.Length > 0)
                {
                    string note = sec == NewHead ? NewNote : sec == PilesHead ? "click a pile to open it" : Count_(its.Length);
                    int h = FlowHead(y); heads.Add((g, note, y, h)); y += h;
                }
                if (items[i].Pile != null) {
                    // smaller than usual, there are no more places than the usual size has or than there are piles: the row stays full
                    float z = Grown(.85f, 1.5f); int usual = (right + S(10)) / (S(roomy ? 200 : 172) + S(10)), least = S((roomy ? 200 : 172) * z), places = Math.Max(1, Math.Max(its.Length, usual));
                    y = LayGrid(its, right, y, Math.Max(least, (right - (places - 1) * S(10)) / places), S(150) + S(93 * z) - S(93), S(10), CardShape.Pile, false);
                }
                else if (Wall || sec == NewHead)
                {
                    int[] pics = its.Where(k => !items[k].Flat).ToArray(), flat = its.Where(k => items[k].Flat).ToArray();
                    if (pics.Length > 0) y = LayPics(pics, right, y, sec == NewHead);
                    if (flat.Length > 0 && !(sec == NewHead && pics.Length > 0)) 
                    {
                        int least = S((roomy ? 222 : 205) * Grown(.85f, 1.5f)), gap = S(7), most = 3 * Math.Max(1, (right + gap) / (least + gap)); bool few = flow == GalleryFlow.Overview && sec.Length == 0 && flat.Length > most, all = few && opened.Contains(g);
                        y = LayGrid(few && !all ? flat.Take(most).ToArray() : flat, right, y + (pics.Length > 0 ? gap : 0), least, S(60 * Grown(.9f, 1.35f)), gap, CardShape.Small, sec == NewHead);
                        if (few) { mores.Add((all ? "Show less" : "Show all " + flat.Length, "files from " + (char.IsDigit(g[g.Length - 1]) || DateTimeFormatInfo.InvariantInfo.MonthNames.Contains(g) ? g : g.ToLowerInvariant()), new Rectangle(0, y + S(13), S(128), S(25)), g)); y += S(38); }
                    }
                }
                else
                {
                    int gap = S(6); var row = RowSize(right, gap);
                    y = LayGrid(its, right, y, row.Width, row.Height, gap, CardShape.Row, false);
                }
                if (sec == NewHead) foreach (int k in its) if (!boxes[k].IsEmpty) above.Add(items[k].Path);
                i = j;
            }
            contentH = y + S(6);
        }
        // a day with many files shows three rows of them on the Overview, and a button for the rest
        readonly List<(string text, string note, Rectangle at, string group)> mores = new List<(string, string, Rectangle, string)>();
        readonly HashSet<string> opened = new HashSet<string>();
        int moreHot = -1, moreDown = -1;
        internal IReadOnlyList<(string text, string note, Rectangle at, string group)> MoresForTest { get { EnsureLaid(); return mores; } }
        int MoreAt(Point p) { EnsureLaid(); p.Y += sc.Value; return Wall ? mores.FindIndex(m => m.at.Contains(p)) : -1; }
        void ShowMore(int k)
        {
            string g = mores[k].group; int y = mores[k].at.Y;
            if (!opened.Remove(g)) opened.Add(g);
            else { Relayout(); EnsureLaid(); int now = mores.FindIndex(m => m.group == g); if (now >= 0) sc.JumpTo(Math.Max(0, sc.Value - y + mores[now].at.Y)); }   // the button stays under the mouse
            moreHot = -1; Relayout(); sc.Fit(); Invalidate();
        }
        void PaintMores(Graphics g)
        {
            for (int k = 0; k < mores.Count; k++)
            {
                var (text, note, r, _) = mores[k]; r.Y -= sc.Value;
                if (r.Bottom < 0 || r.Y > Height) continue;
                bool hot = k == moreHot;
                Kit.Fill(g, r, r.Height / 2f, hot ? Theme.CardHover : Theme.Card);
                Kit.Stroke(g, new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), r.Height / 2f, Color.FromArgb(hot ? 110 : 60, Theme.IsLight ? Color.Black : Color.White), Math.Max(1, s));
                Ux.Text(g, text, NameSmall, r, Theme.Text, Ux.C);
                Ux.Text(g, note, fSub, new Rectangle(r.Right + S(13), r.Y, Math.Max(0, Width - r.Right - S(30)), r.Height), Theme.Sub, Ux.L);
            }
        }
        static string Count_(int n) => n == 1 ? "1 file" : n + " files";

        // places of one size, as many across as fit, the row's ends even
        int LayGrid(int[] its, int right, int y, int least, int high, int gap, CardShape look, bool oneRow)
        {
            int n = Math.Max(1, (right + gap) / (Math.Max(1, least) + gap));
            float w = (right - (n - 1) * gap) / (float)n;
            for (int at = 0; at < its.Length; at++)
            {
                int k = its[at], col = at % n, row = at / n;
                styles[k] = look;
                if (oneRow && row > 0) continue;
                int x = (int)Math.Round(col * (w + gap));
                boxes[k] = new Rectangle(x, y + row * (high + gap), (int)Math.Round(col * (w + gap) + w) - x, high);
            }
            int rows = oneRow ? 1 : (its.Length + n - 1) / n;
            return y + rows * (high + gap) - gap;
        }

        // rows of pictures, each picture in its own shape, every full row as wide as the page
        const float Stretch = 1.35f, PicHigh = .9f;   // a row is this much of the tile size high, and at most Stretch times that
        int LayPics(int[] its, int right, int y, bool oneRow)
        {
            int to = its.Length, gap = S(8), first = 0, before = -1, beforeY = y; float beforeSum = 0; float target = S(tileSize * PicHigh), sum = 0;
            void Row(int a, int b, float shapes, bool full)
            {
                before = a; beforeY = y; beforeSum = shapes;
                float high = Math.Min(target * Stretch, (right - (b - a - 1) * gap) / shapes);
                if (!full && high >= target * Stretch) high = target;   // a few at the end of a day keep the usual size
                int h = Math.Max(S(24), (int)Math.Round(high)); float x = 0;
                for (int k = a; k < b; k++)
                {
                    float w = Shape(items[its[k]]) * high; int l = (int)Math.Round(x), r = (int)Math.Round(x + w);
                    if (r > right || k == b - 1 && Math.Abs(right - r) < 4) r = right;
                    boxes[its[k]] = new Rectangle(l, y, Math.Max(1, r - l), h); x += w + gap;
                }
                y += h + gap;
            }
            foreach (int k in its) styles[k] = CardShape.Pic;
            for (int k = 0; k < to; k++)
            {
                float shape = Shape(items[its[k]]); sum += shape;
                if (sum * target + (k - first) * gap < right) continue;
                // the row is full: with this one it is a little lower, without it a little higher. The nearer one wins
                float with = (right - (k - first) * gap) / sum, without = k == first ? float.MaxValue : (right - (k - first - 1) * gap) / (sum - shape);
                if (without / target < Math.Min(target / with, Stretch)) { Row(first, k, sum - shape, true); first = k; sum = shape; }
                else { Row(first, k + 1, sum, true); first = k + 1; sum = 0; }
                if (oneRow) return y - gap;
            }
            // one picture alone at the end: into the row above when that stays high enough, or that row gives it company
            if (first == to - 1 && before >= 0)
            {
                float last = Shape(items[its[first - 1]]), all = (right - (first - before) * gap) / (beforeSum + sum), less = first - before < 3 ? float.MaxValue : (right - (first - before - 2) * gap) / (beforeSum - last);
                if (all >= target * .8f) { y = beforeY; Row(before, to, beforeSum + sum, true); return y - gap; }
                if (less <= target * Stretch) { y = beforeY; Row(before, first - 1, beforeSum - last, true); first--; sum += last; }
            }
            if (first < to) Row(first, to, sum, false);
            return y - gap;
        }

        // ------------------------------------------------------------ shapes, known before the pictures are loaded so nothing jumps
        static float Shape(GalleryItem it)
        {
            float s = ShapeBook.Get(it, out var known) ? known : it.Video ? 16 / 9f : Path.GetExtension(it.Path).Equals(".svg", StringComparison.OrdinalIgnoreCase) ? 1 : 4 / 3f;
            return Math.Max(.78f, Math.Min(2.6f, s));   // a very tall or long one is cut to fit, so its buttons keep their room
        }

        int measuring;
        // the first screenful at once, the rest behind the page; then the rows are laid once more, and what is on screen stays where it is
        void Measure()
        {
            if (!Wall) return;
            var todo = items.Where(x => x.Pile == null && !x.Flat && !x.Video && !ShapeBook.Get(x, out _)).ToList();
            if (todo.Count == 0) return;
            var clock = Stopwatch.StartNew(); int done = 0;
            while (done < todo.Count && clock.ElapsedMilliseconds < 60) ShapeBook.Read(todo[done++]);
            int mine = ++measuring;
            if (done == todo.Count) { ShapeBook.Save(); return; }
            Task.Run(() =>
            {
                for (int i = done; i < todo.Count && !closed && mine == measuring; i++) ShapeBook.Read(todo[i]);
                ShapeBook.Save();
                try { if (IsHandleCreated && !closed) BeginInvoke((Action)(() => { if (!IsDisposed && mine == measuring) LayAgain(); })); } catch (Exception hid) { Log.Hidden(hid); }
            });
        }
        void LayAgain()
        {
            EnsureLaid();
            int at = -1, off = 0;
            for (int i = 0; i < boxes.Length; i++) if (!boxes[i].IsEmpty && boxes[i].Bottom > sc.Value) { at = i; off = boxes[i].Y - sc.Value; break; }
            bool top = sc.Value == 0;
            Relayout(); EnsureLaid(); sc.Fit();
            if (!top && at >= 0 && !boxes[at].IsEmpty) sc.JumpTo(Math.Max(0, boxes[at].Y - off));
            Invalidate();
        }

        // ------------------------------------------------------------ the dates beside the scroll bar
        void LayMarks()
        {
            int last = 0, track = Height - S(12);
            for (int k = 1; k < heads.Count; k++)
            {
                int first = Array.IndexOf(groups, heads[k].text), y = S(6) + (int)((long)track * heads[k].y / Math.Max(1, contentH));
                if (first < 0 || y - last < S(20) || y > Height - S(12)) continue;
                var d = items[first].When.ToLocalTime(); var now = DateTime.Now;
                bool day = !byMonth && (now.Date - d.Date).Days <= 7;
                marks.Add((d.ToString(day ? "MMM d" : d.Year == now.Year || (now - d).TotalDays < 300 ? "MMM" : "MMM yyyy", CultureInfo.InvariantCulture), y, heads[k].y)); last = y;
            }
        }
        int MarkAt(Point p) => marksW == 0 || p.X < Width - S(14) - marksW + S(6) || p.X > Width - S(12) ? -1 : marks.FindIndex(m => Math.Abs(p.Y - m.y) < S(10));
        void PaintDates(Graphics g)
        {
            for (int k = 0; k < marks.Count; k++)
            {
                var m = marks[k]; bool hot = k == markHot;
                Ux.Text(g, m.text, fSub, new Rectangle(Width - S(16) - marksW, m.y - S(9), marksW, S(18)), hot ? Theme.Text : Theme.Dim, Ux.R);
                Kit.Fill(g, new RectangleF(Width - S(6), m.y - S(5), S(3), S(10)), S(3) / 2f, hot ? Theme.Text : Kit.Alpha(Theme.Dim, .8));
            }
        }

        // ------------------------------------------------------------ painting
        // a picture that fills its place; where the two shapes differ a little, its middle
        void Cover(Graphics g, Bitmap b, Rectangle r, float rad)
        {
            float k = Math.Min(b.Width / (float)r.Width, b.Height / (float)r.Height);
            var part = new RectangleF((b.Width - r.Width * k) / 2, (b.Height - r.Height * k) / 2, r.Width * k, r.Height * k);
            if (GlassPen.Of(g) != null) { Kit.Image(g, b, r, part, rad); return; }
            using (var t = new TextureBrush(b, WrapMode.TileFlipXY)) using (var p = Theme.Round(r, rad))
            {
                t.TranslateTransform(r.X - part.X / k, r.Y - part.Y / k); t.ScaleTransform(1 / k, 1 / k);
                g.FillPath(t, p);
            }
        }

        // a faint line around a place, so a dark picture still has an edge on black
        void Edge(Graphics g, Rectangle r, float rad) => Kit.Stroke(g, new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), rad, Theme.IsLight ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(20, 255, 255, 255), 1);

        void PaintPic(Graphics g, GalleryItem it, Rectangle r, bool hot, int i)
        {
            string path = it.Path; var pen = GlassPen.Of(g); float rad = S(12); bool paper = false;
            if (thumbs.TryGetValue(path, out var bmp)) Cover(g, bmp, r, rad);
            else
            {
                if (Ask(path)) queue.Add(path);
                if (paper = !Asked(path) || cloud.ContainsKey(path)) FolderArt.Sheet(g, new RectangleF(r.X, r.Y + r.Height * .16f, r.Width, r.Height * .68f), path);
                else if (pen != null) pen.Loading(r, rad, .06f);
            }
            if (it.Video && !paper)   // a drawn page has its own play sign
            {
                int d = Math.Min(S(72), Math.Min(r.Height * 52 / 100, r.Width * 3 / 5));
                var ring = new Rectangle(r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
                Kit.Dot(g, Color.FromArgb(hot ? 170 : 120, 16, 16, 18), ring);
                Kit.Stroke(g, ring, d / 2f, Color.FromArgb(hot ? 230 : 150, 255, 255, 255), Math.Max(1, 1.5f * s));
                Icons.Draw(g, "\uE768", new Rectangle(ring.X + S(1), ring.Y, d, d), Color.White, d * 2 / 5);
            }
            if (!hot) { Edge(g, r, rad); return; }
            Kit.Stroke(g, new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), rad - 1, Color.FromArgb((int)(190 * fade), 255, 255, 255), Math.Max(1, 1.5f * s));
            // where it went, else its name
            string say = it.Status.Length > 0 ? it.Status : Path.GetFileName(path);
            int w = Math.Min(r.Width - S(16), Ux.Wide(say, NameSmall, Ux.L) + S(50));
            var pill = new Rectangle(r.X + (r.Width - w) / 2, r.Bottom - S(34), w, S(26));
            Kit.Fill(g, pill, S(13), Color.FromArgb((int)(205 * fade), 18, 18, 20));
            Ux.Text(g, say, NameSmall, new Rectangle(pill.X + S(8), pill.Y, pill.Width - S(16), pill.Height), Color.FromArgb((int)(255 * fade), Color.White), Ux.L | TextFormatFlags.HorizontalCenter);
        }

        // a file without a picture: what it looks like, its name, and where it went or how big it is
        void PaintSmall(Graphics g, GalleryItem it, Rectangle r, bool hot, int i)
        {
            bool on = picked.Contains(it.Path);
            Kit.Hover(g, r, S(12), hot && !hoverBin && !hoverHide, "small" + i);
            if (on) Kit.Fill(g, r, S(12), Kit.Alpha(Theme.Accent, .16)); else if (!hot) Edge(g, r, S(12)); else Kit.Stroke(g, new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), S(12), Color.FromArgb((int)(120 * fade), Theme.IsLight ? Color.Black : Color.White), Math.Max(1, s));
            if (keyboard && Same(it.Path, atPath)) Kit.Stroke(g, new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), S(11), Theme.Accent, Math.Max(2, 2 * s));
            float z = r.Height / (float)S(60); int iw = S(42 * z), ih = S(46 * z), down = (r.Height - S(60)) / 2;
            FileArt.Draw(g, new RectangleF(r.X + S(8), r.Y + (r.Height - ih) / 2, iw, ih), it.Path, Repaint, S(8.5f * z), it.Gone);
            int end = r.Right - S(10);
            if (on || hot || picked.Count > 0)
            {
                var t = TickRect(r, i);
                Kit.Dot(g, on ? Theme.Accent : Color.FromArgb(150, 20, 20, 20), t); Kit.Stroke(g, t, 999, Color.FromArgb(180, 255, 255, 255), Math.Max(1, s));
                if (on) Icons.Glyph(g, Glyphs.Check, fBadge, t, Theme.Ink);
                end = t.X - S(8);
            }
            if (hot)
            {
                int a = (int)(255 * fade);
                if (!it.Gone) { var b = Bin(r, i); Chip(g, b, hoverBin, "bin" + i); Icons.Glyph(g, Glyphs.Recycle, fBin, b, Color.FromArgb(a, hoverBin ? Theme.Red : Theme.OnPicture)); }
                if (it.Key.Length > 0) { var h = HideRect(r, it, i); Chip(g, h, hoverHide, "hide" + i); Icons.Glyph(g, Glyphs.Hide, fBin, h, Color.FromArgb(a, hoverHide ? Color.White : Theme.OnPicture)); }
            }
            else
            {
                if (Stars.Is(it.Path)) { Icons.Draw(g, "\uE735", new Rectangle(end - S(14), r.Y + (r.Height - S(14)) / 2, S(14), S(14)), Theme.Sub, S(13)); end -= S(20); }
                if (Tags != null && Tags.TryGetValue(it.Path, out var tag)) { Kit.Dot(g, TagColour(tag), new Rectangle(end - S(10), r.Y + (r.Height - S(10)) / 2, S(10), S(10))); end -= S(16); }
            }
            string name = Path.GetFileNameWithoutExtension(it.Path); if (name.Length == 0) name = Path.GetFileName(it.Path);
            string about = it.Status.Length > 0 ? it.Status : it.From.Length > 0 ? "From " + it.From : it.Size > 0 ? Fmt.Bytes(it.Size) : "";
            int x = r.X + S(57) + iw - S(42), w = Math.Max(0, end - x);
            Ux.Text(g, name, NameFont, new Rectangle(x, r.Y + S(12) + down, w, S(20)), it.Gone ? Theme.Dim : Theme.Text, Ux.L);
            Ux.Text(g, about, fSub, new Rectangle(x, r.Y + S(31) + down, w, S(17)), Theme.Sub, Ux.L);
            if (cut.Contains(it.Path)) Theme.Fill(g, r, Color.FromArgb(140, Theme.Card), S(12));
        }
        Font nameSmall; Font NameSmall { get { if (nameSmall == null) { nameSmall = Theme.UiSemi(9f); Disposed += (o, e) => nameSmall.Dispose(); } return nameSmall; } }
        Font fPileName; Font PileFont { get { if (fPileName == null) { fPileName = Theme.UiSemi(11f); Disposed += (o, e) => fPileName.Dispose(); } return fPileName; } }

        void PaintPile(Graphics g, GalleryItem it, Rectangle r, bool hot, int i)
        {
            int d = r.Height - S(150);   // what the slider added to the picture part
            if (it.Linked) FolderArt.Draw(g, new RectangleF(r.X + S(12), r.Y + S(11), r.Width - S(24), S(80) + d), it.Peek, FolderArt.Lift(g, this, it.Path, hot), Repaint, it.Count < 0);
            else FolderArt.Pile(g, new RectangleF(r.X + S(6), r.Y + S(5), r.Width - S(12), S(93) + d), it.Peek, Repaint);
            var flags = Ux.L | TextFormatFlags.HorizontalCenter;
            Ux.Text(g, it.Title, PileFont, new Rectangle(r.X + S(8), r.Y + S(103) + d, r.Width - S(16), S(22)), Theme.Text, flags);
            Ux.Text(g, it.Note, fSub, new Rectangle(r.X + S(8), r.Y + S(125) + d, r.Width - S(16), S(17)), Theme.Sub, flags);
            bool on = keyboard && Same(it.Path, atPath);
            if (hot || on) Kit.Stroke(g, new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), S(18), on ? Theme.Accent : Color.FromArgb((int)(110 * fade), Theme.IsLight ? Color.Black : Color.White), Math.Max(1, (on ? 2 : 1) * s));
            else Edge(g, r, S(18));
        }
        readonly ConcurrentDictionary<string, byte> cloud = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);   // kept online, with no preview on this PC
    }

    // The shape (width over height) of every picture and video the wall has shown, kept in a small file, so its rows are right
    // before anything is loaded. A picture is asked its size from its first bytes; a video's comes with its preview.
    static class ShapeBook
    {
        const int Most = 8000;
        static readonly object gate = new object();
        static Dictionary<string, float> book; static bool changed;
        static readonly Queue<string> order = new Queue<string>();
        public static string FileForTest;
        static string File_ => FileForTest ?? Path.Combine(Paths.DataDir, "shapes.txt");
        static string Key(GalleryItem it) => it.Size + "|" + it.Path.ToLowerInvariant();

        static void Load()
        {
            if (book != null) return;
            book = new Dictionary<string, float>();
            try
            {
                if (File.Exists(File_)) foreach (var l in File.ReadAllLines(File_, Encoding.UTF8))
                { int at = l.IndexOf('|'); if (at > 0 && float.TryParse(l.Substring(0, at), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && !float.IsInfinity(v)) Put(l.Substring(at + 1), v); }
            }
            catch (Exception ex) { Log.Write("shapes: " + ex.Message); }
            changed = false;
        }
        static void Put(string key, float v)
        {
            if (!book.ContainsKey(key)) order.Enqueue(key);
            book[key] = v; changed = true;
            while (order.Count > Most) book.Remove(order.Dequeue());
        }
        public static bool Get(GalleryItem it, out float shape) { lock (gate) { Load(); return book.TryGetValue(Key(it), out shape); } }
        public static void Learn(GalleryItem it, float shape) { lock (gate) { Load(); if (!book.TryGetValue(Key(it), out var was) || Math.Abs(was - shape) > .03f) Put(Key(it), shape); } }

        // from the picture's own first bytes. One that is kept online isn't touched, that would download it
        public static void Read(GalleryItem it)
        {
            try
            {
                if (((int)File.GetAttributes(it.Path) & 0x441000) != 0) return;
                var z = ImageProbe.Size(it.Path);
                if (z.Width > 0 && z.Height > 0) Learn(it, z.Width / (float)z.Height);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        public static void Save()
        {
            string text;
            lock (gate)
            {
                if (book == null || !changed) return;
                changed = false;
                var sb = new StringBuilder(); foreach (var k in order) if (book.TryGetValue(k, out var v)) sb.Append(v.ToString("0.####", CultureInfo.InvariantCulture)).Append('|').AppendLine(k);
                text = sb.ToString();
            }
            try { Directory.CreateDirectory(Path.GetDirectoryName(File_)); File.WriteAllText(File_, text, new UTF8Encoding(false)); } catch (Exception ex) { Log.Write("shapes: " + ex.Message); }
        }
        public static void ForgetForTest() { lock (gate) { book = null; order.Clear(); } }
    }
}
