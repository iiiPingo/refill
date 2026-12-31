using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // icons only the picture editor uses; their drawings are in Icons.cs
    static class EditGlyphs
    {
        public const string Crop = "\uF701", Rotate = "\uF702", Flip = "\uF703", Pen = "\uF704", Arrow = "\uF705", Box = "\uF706", Text = "\uF707", Blur = "\uF708",
            Add = "\uF709", Opacity = "\uF70A", Corners = "\uF70B", Forward = "\uF70C", Back = "\uF70D", Twin = "\uF70E", Undo = "\uE7A7", Upscale = "\uF710", Redo = "\uF70F", Copy = "\uE8C8", Save = "\uE896";
    }

    // The picture editor inside quick look. This file: what is on screen and what the mouse and keys do. The picture itself is
    // LookEditDoc.cs, its drawing LookEditArt.cs, saving and adding LookEditSave.cs, the Gallery's cards LookEditPick.cs.
    sealed partial class LookEdit : Control, IGlassy
    {
        readonly float s;
        readonly LookEditState st;
        readonly QuickLookRequest req;
        public event Action Left, Told;                    // done with editing; there is something to say
        public LookEditState State => st;
        readonly Font fWord, fBold, fSmall;
        readonly LookTex tex = new LookTex();
        readonly ToolTip tip = new ToolTip();
        int S(float v) => (int)Math.Round(v * s);

        // the last colour and width of each tool, kept while Refill runs
        static readonly Dictionary<EditKind, Color> inks = new Dictionary<EditKind, Color>();
        static readonly Dictionary<EditKind, float> widths = new Dictionary<EditKind, float>();
        static readonly Color[] Inks = new[] { Color.White, Color.FromArgb(17, 17, 17) }.Concat(GalleryPrefs.Colours.Select(GalleryView.TagColour)).ToArray();
        static Color InkOf(EditKind k) => inks.TryGetValue(k, out var c) ? c : Inks[2];
        static float WidthOf(EditKind k) => widths.TryGetValue(k, out var w) ? w : .4f;

        public LookEdit(float scale, QuickLookRequest request)
        {
            s = scale; req = request; st = request.Edit;
            st.View = this;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Card; AccessibleName = "Picture editor";
            fWord = Theme.Word(10f); fBold = Theme.UiSemi(10f); fSmall = Theme.Body(9f);
            MakeTyping();
            AllowDrop = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                EndTyping();
                if (st.View == this) st.View = null;
                peekWait?.Dispose();
                tex.Dispose(); tip.Dispose(); blink.Dispose(); quiet.Dispose(); fWord.Dispose(); fBold.Dispose(); fSmall.Dispose();
                view?.Dispose(); art?.Dispose(); under?.Dispose(); turned?.Dispose();
                foreach (var c in cuts.Values) c.bmp.Dispose();
                view = art = under = turned = null; cuts.Clear();
            }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------ where things are
        readonly Dictionary<string, RectangleF> hits = new Dictionary<string, RectangleF>();
        RectangleF bar, opts, sel;       // the three bars; empty when not there
        Rectangle canvas;                // where the picture may be drawn
        string hover, held;
        static readonly string[] Tools = { "crop", "rotate", "flip", "upscale", "|", "pen", "arrow", "box", "text", "blur", "add", "|", "undo", "redo", "|", "copy", "replace", "save" };
        static readonly string[] Ratios = { "Free", "1:1", "16:9", "9:16", "4:3" };

        // the kind whose colour and width show: the tool in use, or what is selected
        EditKind? InUse => st.Tool == "pen" ? EditKind.Pen : st.Tool == "arrow" ? EditKind.Arrow : st.Tool == "box" ? EditKind.Box : st.Tool == "text" ? EditKind.Text
            : st.One != null && st.One.Inked && !Cropping ? st.One.Kind : (EditKind?)null;

        static int Wide(string t, Font f) => Ux.Wide(t, f);

        void Arrange()
        {
            hits.Clear(); bar = opts = sel = RectangleF.Empty;
            if (Width < 2 || Height < 2) return;
            float b = S(36), gap = S(3), part = S(15), h = S(48), pad = S(6);
            float upW = Wide(UpWord, fWord) + S(28), copyW = Wide("Copy", fWord) + S(28), saveW = Wide("Save copy", fBold) + S(32), repW = Wide("Replace", fWord) + S(28);
            float Need() => Tools.Sum(t => t == "|" ? part : t == "copy" ? copyW + gap : t == "save" ? saveW : t == "replace" ? repW + gap : t == "upscale" ? upW + gap : b + gap) + 2 * pad;
            if (Need() > Width) upW = b;
            if (Need() > Width) { b = S(33); gap = S(1); part = S(9); }
            if (upW < b + S(6)) upW = b;
            if (Need() > Width) { copyW = b; }
            float w = Math.Min(Need(), Width), x = (Width - w) / 2, y = Height - h;
            bar = new RectangleF(x, y, w, h);
            x += pad;
            foreach (var t in Tools)
            {
                if (t == "|") { x += part; continue; }
                float tw = t == "upscale" ? upW : t == "copy" ? copyW : t == "save" ? saveW : t == "replace" ? repW : b;
                hits[t] = new RectangleF(x, y + (h - S(36)) / 2 + (S(36) - Math.Min(b, S(36))) / 2, tw, t == "save" || t == "replace" || t == "copy" && copyW > b || t == "upscale" && upW > b ? S(36) - (S(36) - b) : b);
                x += tw + gap;
            }

            float oh = S(42); y = bar.Y - S(8) - oh;
            canvas = new Rectangle(0, 0, Width, Math.Max(1, (int)y - S(6)));
            if (st.Doc == null) return;
            if (Cropping)
            {
                float done = Wide("Done", fBold) + S(30);
                var ws = Ratios.Select(r => (float)Wide(r, fWord) + S(24)).ToArray();
                float all = ws.Sum() + (ws.Length - 1) * S(2) + S(12) + done + 2 * S(5);
                x = (Width - all) / 2; opts = new RectangleF(x, y, all, oh); x += S(5);
                for (int i = 0; i < Ratios.Length; i++) { hits["ratio" + i] = new RectangleF(x, y + S(5), ws[i], S(32)); x += ws[i] + S(2); }
                hits["done"] = new RectangleF(x + S(10), y + S(5), done, S(32));
            }
            else if (InUse is EditKind k)
            {
                float d = S(28), slide = S(132);
                string word = k == EditKind.Text ? "Size" : "Thickness";
                float ww = Wide(word, fSmall) + S(4);
                float all = S(8) + Inks.Length * d + S(14) + ww + S(24) + slide + S(24);
                x = (Width - all) / 2; opts = new RectangleF(x, y, all, oh); x += S(8);
                for (int i = 0; i < Inks.Length; i++) { hits["ink" + i] = new RectangleF(x, y + (oh - d) / 2, d, d); x += d; }
                x += S(14); hits["word"] = new RectangleF(x, y, ww, oh); x += ww + S(24);
                hits["width"] = new RectangleF(x, y + S(8), slide, oh - S(16));
            }
            ArrangeSel();
            ArrangeUp();
        }
        string UpWord => st.Doc?.Up != null ? "Undo upscale" : "Upscale";

        // the small bar goes above what is selected, or below where there is no room
        void ArrangeSel()
        {
            foreach (var n in Sels) hits.Remove(n);
            sel = RectangleF.Empty;
            var t = st.One;
            if (t == null || Cropping || typing != null || doing != Doing.None && doing != Doing.Press) return;
            var names = Sels.Where(n => n == "round" ? t.Roundable : n != "cut" || t.Kind == EditKind.Picture).ToList();
            float b = S(32), h = S(42), w = names.Count * (b + S(2)) - S(2) + 2 * S(5);
            var r = Seen(t.Around());
            float turnRoom = Turnable(t) ? S(34) : 0;
            float y = r.Y - S(16) - turnRoom - h;
            if (y < S(2)) y = r.Bottom + S(16) + (turnRoom > 0 && TurnBelow(t) ? turnRoom : 0);
            if (y + h > canvas.Bottom) y = Math.Max(S(2), canvas.Bottom - h - S(6));
            float x = Math.Max(S(2), Math.Min(Width - w - S(2), r.X + (r.Width - w) / 2));
            sel = new RectangleF((float)Math.Round(x), (float)Math.Round(y), w, h);
            x = sel.X + S(5);
            foreach (var n in names) { hits[n] = new RectangleF(x, sel.Y + (h - b) / 2, b, b); x += b + S(2); }
        }
        static readonly string[] Sels = { "opacity", "round", "cut", "forward", "back", "twin", "delete" };

        protected override void OnResize(EventArgs e) { base.OnResize(e); Redo(true); picker?.SetBounds(0, 0, Width, Height); }

        // ------------------------------------------------------------ the picture on screen
        Bitmap view, art, under, turned;         // all of the canvas; the picture on it; what lies under the thing being dragged; the base turned
        (int turn, bool mirror) turnedAs; EditPic turnedOf;
        bool dirty = true, chrome = true;
        int underOf = -1;
        readonly Dictionary<int, (string key, Bitmap bmp)> cuts = new Dictionary<int, (string, Bitmap)>();
        float k = 1; PointF at; RectangleF placed;   // screen pixels to one of the picture's; the picture's point at placed' corner

        // anything changed: draw the picture again (all), or only what lies over it
        void Redo(bool all)
        {
            dirty |= all; chrome = true;
            Arrange();
            Invalidate();
        }

        // the cropped picture; all of it while it is being cropped
        RectangleF Shown => cropOn && cropping == null ? new RectangleF(0, 0, st.Doc.W, st.Doc.H) : st.Doc.Crop;

        void Place()
        {
            var r = Shown;
            float room = S(12), cw = Math.Max(1, canvas.Width - 2 * room), ch = Math.Max(1, canvas.Height - 2 * room);
            k = Math.Min(cw / r.Width, ch / r.Height);
            k = Math.Min(k, Math.Max(1, Math.Min(3, 300 * s / Math.Max(r.Width, r.Height))));   // as quick look shows it: small ones up to three times
            // no closer than four times, and no larger a copy than about 24 million dots
            mostZoom = (float)Math.Max(1, Math.Min(4, Math.Sqrt(24e6 / Math.Max(1, r.Width * k * r.Height * k))));
            ez = Math.Min(ez, mostZoom); k *= ez;
            int w = Math.Max(1, (int)Math.Round(r.Width * k)), h = Math.Max(1, (int)Math.Round(r.Height * k));
            // zoomed in, never further than the picture's own edge
            float ox = Math.Max(0, (w - cw) / 2), oy = Math.Max(0, (h - ch) / 2);
            off = new PointF(Math.Max(-ox, Math.Min(ox, off.X)), Math.Max(-oy, Math.Min(oy, off.Y)));
            placed = new RectangleF(canvas.X + (canvas.Width - w) / 2 + (int)off.X, canvas.Y + (canvas.Height - h) / 2 + (int)off.Y, w, h);
            at = r.Location;
        }

        // Ctrl + wheel and Ctrl + plus / minus / 0: the picture on screen only, about the mouse or the middle
        float ez = 1, mostZoom = 4; PointF off;
        public float ZoomForTest => ez;
        public void ZoomWheel(int delta, Point p) => ZoomTo(ez * (float)Math.Pow(1.25, delta / 120.0), p);
        void ZoomKeys(int steps) => ZoomTo(steps == 0 ? 1 : ez * (float)Math.Pow(1.25, steps), new PointF(canvas.X + canvas.Width / 2f, canvas.Y + canvas.Height / 2f));
        void ZoomTo(float z, PointF p)
        {
            if (st.Doc == null || doing != Doing.None || picker != null || canvas.Width < 2) return;
            Place();
            z = Math.Max(1, Math.Min(mostZoom, z));
            if (z == ez) return;
            float f = z / ez, mx = placed.X + placed.Width / 2, my = placed.Y + placed.Height / 2;
            off = z == 1 ? PointF.Empty : new PointF(p.X + (mx - p.X) * f - (canvas.X + canvas.Width / 2f), p.Y + (my - p.Y) * f - (canvas.Y + canvas.Height / 2f));
            ez = z; Redo(true);
        }

        public PointF Seen(PointF p) => new PointF(placed.X + (p.X - at.X) * k, placed.Y + (p.Y - at.Y) * k);
        RectangleF Seen(RectangleF r) { var p = Seen(r.Location); return new RectangleF(p.X, p.Y, r.Width * k, r.Height * k); }
        PointF Real(PointF p) => new PointF(at.X + (p.X - placed.X) / k, at.Y + (p.Y - placed.Y) / k);

        Bitmap Scaled(EditThing t, Size want)
        {
            bool quick = doing != Doing.None;
            // no larger than the copy it is made from
            float most = Math.Max(1, Math.Max(want.Width / Math.Max(1, t.Pic.Small.Width * t.Cut.Width), want.Height / Math.Max(1, t.Pic.Small.Height * t.Cut.Height)));
            want = new Size(Math.Max(1, (int)(want.Width / most)), Math.Max(1, (int)(want.Height / most)));
            string key = want + "|" + t.Cut + "|" + t.Flip + "|" + quick;
            if (cuts.TryGetValue(t.Id, out var had)) { if (had.key == key || quick && had.key == want + "|" + t.Cut + "|" + t.Flip + "|" + false) return had.bmp; had.bmp.Dispose(); }
            var b = LookEditArt.Cut(t.Pic.Small, t, want, quick);
            cuts[t.Id] = (key, b);
            return b;
        }

        static void Sized(ref Bitmap b, Size z)
        {
            if (b != null && b.Size == z) return;
            b?.Dispose();
            b = new Bitmap(Math.Max(1, z.Width), Math.Max(1, z.Height), PixelFormat.Format32bppPArgb);
        }

        public Bitmap ViewForTest() { Compose(); return view; }

        void Compose()
        {
            if (st.Doc == null || canvas.Width < 2 || canvas.Height < 2 || !dirty && !chrome) return;
            var d = st.Doc;
            Place();
            if (peeking) { Original(); chrome = false; viewNo++; return; }
            if (dirty || art == null)
            {
                if (turned == null || turnedOf != d.Pic || turnedAs != (d.Turn, d.Mirror))
                {
                    turned?.Dispose(); turned = new Bitmap(st.Base.Small); turnedAs = (d.Turn, d.Mirror); turnedOf = d.Pic;
                    if (d.Base != RotateFlipType.RotateNoneFlipNone) turned.RotateFlip(d.Base);
                    underOf = -1;
                }
                var size = Size.Round(placed.Size);
                if (art == null || art.Size != size) underOf = -1;
                Sized(ref art, size);
                // while one thing is dragged, what is under it is drawn once
                int on = doing == Doing.None || doing == Doing.Press ? -1 : d.Things.FindIndex(t => t.Id == st.Picked);
                if (on >= 0)
                {
                    if (underOf != on)
                    {
                        Sized(ref under, size);
                        LookEditArt.Paint(under, d, at, k, turned, Scaled, 0, on);
                        underOf = on;
                    }
                    using (var g = Graphics.FromImage(art)) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImageUnscaled(under, 0, 0); }
                    LookEditArt.Paint(art, d, at, k, turned, Scaled, on, d.Things.Count);
                }
                else { underOf = -1; LookEditArt.Paint(art, d, at, k, turned, Scaled, 0, d.Things.Count); }
                dirty = false;
            }
            Sized(ref view, canvas.Size);
            using (var g = Graphics.FromImage(view))
            {
                g.Clear(Color.Transparent);
                g.DrawImage(art, new Rectangle(Point.Round(placed.Location), art.Size), 0, 0, art.Width, art.Height, GraphicsUnit.Pixel);
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.Half;
                Over(g);
            }
            chrome = false; viewNo++;
        }
        int viewNo, sentNo = -1;

        // ------------------------------------------------------------ hold the button on the picture: the picture as it was opened
        // Only to look: nothing is changed, undone or saved by it. Not while a tool, the crop or typing is under way
        const int PeekAfter = 120;
        bool peeking; System.Windows.Forms.Timer peekWait; Point peekAt; RectangleF first;
        void PeekSoon(Point p)
        {
            if (st.Tool != null || typing != null || Cropping || !st.CanUndo || st.First == null || !placed.Contains(p)) return;
            peekAt = p;
            if (peekWait == null)
            {
                peekWait = new System.Windows.Forms.Timer { Interval = PeekAfter };
                peekWait.Tick += (o, e) =>
                {
                    peekWait.Stop();
                    if (IsDisposed || st.Doc == null || st.Tool != null || typing != null || Cropping) return;
                    peeking = true; doing = Doing.None;   // held to look, not to drag
                    Redo(false);
                };
            }
            peekWait.Stop(); peekWait.Start();
        }
        void PeekOff()
        {
            peekWait?.Stop();
            if (!peeking) return;
            peeking = false; Redo(false);
        }
        // in the frame the edit stands in; a crop or a quarter turn changes the shape, and then it is fitted the same way
        void Original()
        {
            var z = st.First.Size;
            first = placed;
            if (Math.Abs(z.Width / (float)z.Height - placed.Width / Math.Max(1, placed.Height)) > .01f * z.Width / z.Height)
            {
                float room = S(12), f = Math.Min((canvas.Width - 2 * room) / z.Width, (canvas.Height - 2 * room) / z.Height);
                f = Math.Min(f, Math.Max(1, Math.Min(3, 300 * s / Math.Max(z.Width, z.Height))));
                float w = z.Width * f, h = z.Height * f;
                first = new RectangleF(canvas.X + (canvas.Width - w) / 2, canvas.Y + (canvas.Height - h) / 2, w, h);
            }
            Sized(ref view, canvas.Size);
            using (var g = Graphics.FromImage(view))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(st.First.Small, Rectangle.Round(first));
            }
        }
        RectangleF OriginalTag => LookPicture.TagOn(new RectangleF(first.X - canvas.X, first.Y - canvas.Y, first.Width, first.Height), fSmall, s, new PointF(canvas.X, canvas.Y));
        public bool PeekingForTest => peeking;
        public RectangleF PlacedForTest => placed;
        public RectangleF CanvasForTest => canvas;

        // ------------------------------------------------------------ what lies over the picture: outline, handles, guides, crop
        void Over(Graphics g)
        {
            if (Cropping) { OverCrop(g); return; }
            foreach (var (a, b) in guides) Stroke(g, 1, q => q.AddLine(Seen(a), Seen(b)));
            var t = typing ?? st.One;
            if (t == null || doing == Doing.Draw && t.Kind == EditKind.Pen) return;
            if (typing != null) OverTyping(g, t);
            if (t.Kind != EditKind.Arrow)
                Stroke(g, 1.5f, q => q.AddPolygon(new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }.Select(c => Seen(t.Out(new PointF(c.Item1 * (t.W / 2 + Air(t)), c.Item2 * (t.H / 2 + Air(t)))))).ToArray()));
            if (typing != null) return;
            if (doing == Doing.Move) return;
            foreach (var h in Handles(t)) Handle(g, h.X, h.Y, HandleAt(t, h), t.A);
            if (Turnable(t))
            {
                var p = TurnAt(t); var from = Seen(t.Out(new PointF(0, (TurnBelow(t) ? 1 : -1) * (t.H / 2 + Air(t)))));
                Stroke(g, 1.5f, q => q.AddLine(from, p));
                Knob(g, p, S(6));
            }
        }

        // a light line with a dark one under it, seen on any picture
        void Stroke(Graphics g, float w, Action<GraphicsPath> add)
        {
            using (var p = new GraphicsPath())
            {
                add(p);
                using (var dark = new Pen(Color.FromArgb(120, 0, 0, 0), w * s + 2 * Math.Max(1, s))) g.DrawPath(dark, p);
                using (var light = new Pen(Color.FromArgb(240, 255, 255, 255), w * s)) g.DrawPath(light, p);
            }
        }
        void Knob(Graphics g, PointF p, float r)
        {
            using (var b = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillEllipse(b, p.X - r - s, p.Y - r - s, 2 * (r + s), 2 * (r + s));
            g.FillEllipse(Brushes.White, p.X - r, p.Y - r, 2 * r, 2 * r);
        }
        // corners are dots, sides short bars lying along their edge
        void Handle(Graphics g, int hx, int hy, PointF p, float turn)
        {
            if (hx != 0 && hy != 0 || cropping == null && st.One?.Kind == EditKind.Arrow) { Knob(g, p, S(5.5f)); return; }
            var was = g.Save();
            g.TranslateTransform(p.X, p.Y); g.RotateTransform(turn + (hx != 0 ? 90 : 0));
            float w = S(18), h = S(6), o = Math.Max(1, s);
            Kit.Fill(g, new RectangleF(-w / 2 - o, -h / 2 - o, w + 2 * o, h + 2 * o), h / 2 + o, Color.FromArgb(120, 0, 0, 0));
            Kit.Fill(g, new RectangleF(-w / 2, -h / 2, w, h), h / 2, Color.White);
            g.Restore(was);
        }

        IEnumerable<Point> Handles(EditThing t)
        {
            if (t.Kind == EditKind.Arrow) return new[] { new Point(-1, 0), new Point(1, 0) };
            var all = new List<Point> { new Point(-1, -1), new Point(1, -1), new Point(1, 1), new Point(-1, 1) };
            // the side ones only where there is room between the corners
            if (t.H * k > S(44)) { all.Add(new Point(-1, 0)); all.Add(new Point(1, 0)); }
            else if (t.Kind == EditKind.Text) { all.Add(new Point(-1, 0)); all.Add(new Point(1, 0)); }
            if (t.W * k > S(44) && t.Kind != EditKind.Text) { all.Add(new Point(0, -1)); all.Add(new Point(0, 1)); }
            return all;
        }
        PointF HandleAt(EditThing t, Point h) => Seen(t.Out(new PointF(h.X * (t.W / 2 + Air(t)), h.Y * (t.H / 2 + Air(t)))));
        float Air(EditThing t) => t.Kind == EditKind.Text ? S(7) / k : 0;   // the frame keeps clear of the letters
        static bool Turnable(EditThing t) => t.Kind != EditKind.Arrow;   // an arrow turns by its ends
        PointF TurnFrom(EditThing t, bool below)
        {
            var p = t.Out(new PointF(0, (below ? 1 : -1) * (t.H / 2 + Air(t) + S(26) / k)));
            return Seen(p);
        }
        bool TurnBelow(EditThing t) => !Inside(TurnFrom(t, false)) && Inside(TurnFrom(t, true));
        bool Inside(PointF p) => p.X > S(8) && p.Y > S(8) && p.X < canvas.Right - S(8) && p.Y < canvas.Bottom - S(8);
        PointF TurnAt(EditThing t) => TurnFrom(t, TurnBelow(t));

        // ------------------------------------------------------------ how it looks
        void IGlassy.Compose(GlassPen p)
        {
            if (picker != null) return;
            if (st.Doc == null) { float w = Math.Min(Width, canvas.Height * 1.5f); p.Loading(new RectangleF((Width - w) / 2, 0, w, canvas.Height), S(12), .05f); }
            else
            {
                Compose();
                if (view != null) { if (sentNo != viewNo) { tex.Anew(); sentNo = viewNo; } p.Whole(tex.Take(p, view), new RectangleF(canvas.X, canvas.Y, view.Width, view.Height)); }
                if (peeking) LookPicture.Tag(p, OriginalTag, fSmall);
            }
            p.At = GlassPen.Video;   // the bars float over the picture
            Tray(p, 1, bar); Tray(p, 2, opts); Tray(p, 3, sel); Tray(p, 4, upb);
            p.Record(Bars);
        }
        void Tray(GlassPen p, int id, RectangleF r)
        {
            float show = p.Glide(id, r.IsEmpty ? 0 : 1, 30, 1, id == 1 ? 1 : 0);
            if (r.IsEmpty) return;
            var was = p.A; p.A *= Math.Max(0, Math.Min(1, show));
            p.Shadow(r, r.Height / 2, S(4), S(7), .35f);
            p.Fill(r, r.Height / 2, Color.FromArgb(238, 22, 22, 24));
            p.Ring(r, r.Height / 2, Kit.Alpha(Color.White, .14));
            p.A = was;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (picker != null) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (st.Doc != null) { Compose(); if (view != null) g.DrawImage(view, new Rectangle(canvas.Location, view.Size), 0, 0, view.Width, view.Height, GraphicsUnit.Pixel); }
            foreach (var r in new[] { bar, opts, sel, upb })
                if (!r.IsEmpty) { Kit.Fill(g, r, r.Height / 2, Theme.Raised); Kit.Stroke(g, r, r.Height / 2, Theme.KitEdge, Math.Max(1, s)); }
            Bars(g);
            if (peeking) LookPicture.Tag(g, OriginalTag, fSmall);
        }

        static int KeyId(string key) => 5000 + Math.Abs(key.GetHashCode() % 100000);

        void Bars(Graphics g)
        {
            PaintUp(g);
            foreach (var h in hits.ToList())
            {
                string n = h.Key; var r = h.Value; bool over = hover == n && (held == null || held == n), down = held == n;
                if (n.StartsWith("ink")) { InkDot(g, int.Parse(n.Substring(3)), r, over); continue; }
                if (n.StartsWith("ratio")) { int i = int.Parse(n.Substring(5)); Pill(g, r, Ratios[i], n, over, down, false, i == ratio, true); continue; }
                if (n == "upstop") { Pill(g, r, Upping ? "Cancel" : "Close", n, over, down, false, false, true); continue; }
                if (n == "upagain") { Pill(g, r, "Try again", n, over, down, true, false, true); continue; }
                if (n == "done") { Pill(g, r, "Done", n, over, down, true, false, true); continue; }
                if (n == "word") { Ux.Text(g, InUse == EditKind.Text ? "Size" : "Thickness", fSmall, Rectangle.Round(r), Theme.Sub, Ux.L); continue; }
                if (n == "width")
                {
                    float v = WidthNow();
                    var b = new RectangleF(r.X, r.Y + r.Height / 2 - S(2.5f), r.Width, S(5));
                    if (!Kit.Rec(g, q => Slider.Glass(q, b, v, down, 60, s))) Slider.Flat(g, b, v, s);
                    continue;
                }
                bool ready = st.Doc != null, on = n == "crop" ? cropOn && cropping == null : n == "cut" ? cropping != null : st.Tool == n;
                bool can = ready && (n == "undo" ? st.CanUndo || cropOn : n == "redo" ? st.CanRedo && !cropOn : n == "forward" ? Below(1) : n == "back" ? Below(-1) : (n != "save" && n != "copy" && n != "replace") || !st.Busy);
                can &= !Locked(n);
                if (n == "upscale" && r.Width > r.Height + 1) { Pill(g, r, UpWord, n, over, down, false, st.Doc?.Up != null, can); continue; }
                on |= n == "upscale" && st.Doc?.Up != null;
                if (n == "save") { Pill(g, r, "Save copy", n, over, down, true, false, can); continue; }
                if (n == "replace") { Pill(g, r, "Replace", n, over, down, false, false, can); continue; }
                if (n == "copy" && r.Width > r.Height + 1) { Pill(g, r, "Copy", n, over, down, false, false, can); continue; }
                RoundButton.Draw(g, r, GlyphOf(n), s, KeyId(n), over, down, on, can, true, 18);
            }
        }

        bool Below(int dir) { int i = st.Doc.Things.FindIndex(t => t.Id == st.Picked); return i >= 0 && i + dir >= 0 && i + dir < st.Doc.Things.Count; }

        static string GlyphOf(string n)
        {
            switch (n)
            {
                case "crop": case "cut": return EditGlyphs.Crop;
                case "rotate": return EditGlyphs.Rotate;
                case "flip": return EditGlyphs.Flip;
                case "upscale": return EditGlyphs.Upscale;
                case "pen": return EditGlyphs.Pen;
                case "arrow": return EditGlyphs.Arrow;
                case "box": return EditGlyphs.Box;
                case "text": return EditGlyphs.Text;
                case "blur": return EditGlyphs.Blur;
                case "add": return EditGlyphs.Add;
                case "undo": return EditGlyphs.Undo;
                case "redo": return EditGlyphs.Redo;
                case "copy": return EditGlyphs.Copy;
                case "opacity": return EditGlyphs.Opacity;
                case "round": return EditGlyphs.Corners;
                case "forward": return EditGlyphs.Forward;
                case "back": return EditGlyphs.Back;
                case "twin": return EditGlyphs.Twin;
                default: return Glyphs.Recycle;
            }
        }

        string NameOf(string n)
        {
            switch (n)
            {
                case "crop": case "cut": return "Crop";
                case "rotate": return "Rotate";
                case "flip": return "Flip";
                case "upscale": return st.Doc?.Up != null ? hits["upscale"].Width > hits["upscale"].Height + 1 ? "Back to the picture's own size" : "Undo upscale" : "Make the picture bigger and sharper";
                case "pen": return "Pen";
                case "arrow": return "Arrow";
                case "box": return "Box";
                case "text": return "Text";
                case "blur": return "Blur";
                case "add": return "Add picture";
                case "undo": return "Undo";
                case "redo": return "Redo";
                case "copy": return hits["copy"].Width > hits["copy"].Height + 1 ? "Copy the finished picture" : "Copy";
                case "save": return "Save a new picture, the original stays as it is";
                case "replace": return "Save over the original, which goes to the Recycle Bin";
                case "opacity": return "Opacity";
                case "round": return "Round corners";
                case "forward": return "Forward";
                case "back": return "Back";
                case "twin": return "Duplicate";
                case "delete": return "Delete";
                default: return null;
            }
        }

        // a button with a word. main: the filled one; on: the choice that is made
        void Pill(Graphics g, RectangleF r, string text, string key, bool over, bool down, bool main, bool on, bool can)
        {
            over &= can; down &= can;
            var f = main ? fBold : fWord;
            var ink = main && can ? Kit.Ink(Theme.Accent) : can ? Theme.Text : Kit.Alpha(Theme.Dim, .6);
            float rad = r.Height / 2;
            if (Kit.Rec(g, p =>
            {
                string id = "pill" + key;
                float o = p.Glide(id, 1, over ? 1 : 0, 19, .6f), h = p.Glide(id, 2, down ? 1 : 0, 30, .4f), full = p.Glide(id, 3, on ? 1 : 0, 24, 1);
                using (p.Part(r, 1 + .02f * o - .06f * h))
                {
                    p.Fill(r, rad, main ? (can ? Theme.Accent : Kit.Alpha(Color.White, .10)) : Kit.Alpha(Color.White, .08 * o + .16 * full));
                    p.Text(text, f, r, ink, Ux.L | TextFormatFlags.HorizontalCenter);
                    p.Spot(r, rad, over, main ? .6f : 1, id);
                }
            })) return;
            if (main) Kit.Fill(g, r, rad, !can ? Theme.CardSoft : over ? Theme.AccentHover : Theme.Accent);
            else if (on || over) Kit.Fill(g, r, rad, on ? Kit.Mix(Theme.Inner, Theme.Accent, .3) : Theme.Inner);
            Ux.Text(g, text, f, Rectangle.Round(r), ink, Ux.L | TextFormatFlags.HorizontalCenter);
        }

        void InkDot(Graphics g, int i, RectangleF r, bool over)
        {
            var now = st.One != null && st.One.Inked && st.One.Kind == InUse ? st.One.Ink : InkOf(InUse ?? EditKind.Pen);
            bool on = now.ToArgb() == Inks[i].ToArgb();
            float d = S(over && !on ? 19 : 17);
            var c = new RectangleF(r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
            Kit.Dot(g, Inks[i], c);
            Kit.Stroke(g, c, d / 2, Color.FromArgb(60, 255, 255, 255), Math.Max(1, s));   // black is seen on the dark bar
            if (on) { float w = S(24); Kit.Stroke(g, new RectangleF(r.X + (r.Width - w) / 2, r.Y + (r.Height - w) / 2, w, w), w / 2, Theme.Text, 1.75f * s); }
        }

        // ------------------------------------------------------------ widths: the slider's 0 to 1 against the picture's size
        float Side => (st.Doc.W + st.Doc.H) / 2f;
        float ThickOf(EditKind kind, float v) => Math.Max(1, Side * (kind == EditKind.Text ? .014f + .2f * v * v : .0012f + .03f * v * v));
        float SlideOf(EditKind kind, float thick) => (float)Math.Sqrt(Math.Max(0, kind == EditKind.Text ? (thick / Side - .014f) / .2f : (thick / Side - .0012f) / .03f));
        float WidthNow()
        {
            if (!(InUse is EditKind u)) return 0;
            var t = st.One;
            return Math.Max(0, Math.Min(1, t != null && t.Kind == u ? SlideOf(u, t.Thick) : WidthOf(u)));
        }
        void WidthTo(float x)
        {
            if (!(InUse is EditKind u)) return;
            var r = hits["width"];
            float v = Math.Max(0, Math.Min(1, (x - r.X) / Math.Max(1, r.Width)));
            widths[u] = v;
            if (st.One is EditThing t && t.Kind == u)
            {
                if (!marked) { st.Mark(); marked = true; t = st.One; }
                float was = t.Thick; t.Thick = ThickOf(u, v);
                if (u == EditKind.Text) { if (t.Wrapped) t.W *= t.Thick / was; LookEditArt.Words.Fit(t); }
                Redo(true);
            }
            else Redo(false);
        }
        bool marked;

        void PickInk(int i)
        {
            if (!(InUse is EditKind u)) return;
            inks[u] = Inks[i];
            if (st.One is EditThing t && t.Kind == u && t.Ink != Inks[i]) { if (typing == null) st.Mark(); st.One.Ink = Inks[i]; Redo(true); } else Redo(false);
        }

        // ------------------------------------------------------------ mouse
        enum Doing { None, Press, Move, Size, Turn, End, Draw, CropSize, CropMove, Words }
        Doing doing; Point grip; PointF downAt; EditThing before; readonly List<PointF> trace = new List<PointF>();
        readonly List<(PointF, PointF)> guides = new List<(PointF, PointF)>();
        bool drawTool => st.Tool == "pen" || st.Tool == "arrow" || st.Tool == "box" || st.Tool == "blur";

        string HitOf(Point p) => hits.Where(h => h.Key != "word" && (h.Key == "width" ? RectangleF.Inflate(h.Value, S(15), S(4)) : h.Value).Contains(p)).Select(h => h.Key).LastOrDefault();
        bool OnBar(Point p) => bar.Contains(p) || opts.Contains(p) || sel.Contains(p) || upb.Contains(p);
        static float Far(PointF a, PointF b) => (float)Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        // the thing under the mouse, the top one first
        EditThing ThingAt(PointF real)
        {
            for (int i = st.Doc.Things.Count - 1; i >= 0; i--) if (On(st.Doc.Things[i], real)) return st.Doc.Things[i];
            return null;
        }
        bool On(EditThing t, PointF real)
        {
            var q = t.In(real); float near = S(6) / k + Air(t);
            if (Math.Abs(q.X) > t.W / 2 + near || Math.Abs(q.Y) > Math.Max(t.H / 2, t.Kind == EditKind.Arrow ? LookEditArt.Wing(t.Thick) : 0) + near) return false;
            if (t.Kind != EditKind.Pen && t.Kind != EditKind.Box && t.Kind != EditKind.Arrow || t.Id == st.Picked && t.Kind != EditKind.Arrow) return true;
            using (var p = LookEditArt.Outline(t)) using (var pen = new Pen(Color.Black, t.Thick + 2 * near)) return p.IsOutlineVisible(q, pen);   // a box is held by its line
        }

        bool GripAt(EditThing t, Point p, out Point h, out bool turn)
        {
            h = Point.Empty; turn = false;
            if (Turnable(t) && Far(TurnAt(t), p) <= S(12)) { turn = true; return true; }
            float best = S(12); bool found = false;
            foreach (var one in Handles(t)) { float far = Far(HandleAt(t, one), p); if (far <= best) { best = far; h = one; found = true; } }
            return found;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (picker != null) return;
            if (typing == null) Focus();
            if (e.Button != MouseButtons.Left || doing != Doing.None) return;
            string hit = HitOf(e.Location);
            if (hit != null)
            {
                held = hit; hover = hit; Say();
                if (hit == "width") { marked = false; WidthTo(e.X); }
                Invalidate(); return;
            }
            if (OnBar(e.Location) || st.Doc == null) return;
            Compose();
            downAt = e.Location; var real = Real(e.Location);
            if (Cropping) { CropDown(e.Location); return; }
            if (typing != null)
            {
                if (On(typing, real)) { WordsDown(real, false); return; }
                EndTyping();
                if (st.Tool == "text") { st.Tool = null; Redo(true); return; }   // the first click away only finishes the words
            }
            if (e.Clicks > 1 && ThingAt(real) is EditThing words && words.Kind == EditKind.Text) { st.Picked = words.Id; Type(words, false); WordsDown(real, true); return; }
            var t = st.One;
            if (t != null && GripAt(t, e.Location, out grip, out bool turn))
            {
                before = t.Copy(); marked = false; turnBelow = TurnBelow(t);
                doing = turn ? Doing.Turn : t.Kind == EditKind.Arrow ? Doing.End : Doing.Size;
                Redo(false); return;
            }
            if (st.Tool == "text")
            {
                if (ThingAt(real) is EditThing had && had.Kind == EditKind.Text) { st.Picked = had.Id; Type(had, false); WordsDown(real, false); }
                else NewWords(real);
                return;
            }
            if (drawTool && (t == null || !On(t, real) || st.Tool == "pen")) { StartDraw(real); return; }
            var on = t != null && On(t, real) ? t : ThingAt(real);
            st.Picked = on?.Id ?? -1;
            if (on != null) { before = on.Copy(); marked = false; doing = Doing.Press; }
            if (e.Clicks == 1) PeekSoon(e.Location);
            Redo(false);
        }

        void StartDraw(PointF real)
        {
            st.Picked = -1;
            trace.Clear(); trace.Add(real);
            before = null; marked = false; doing = Doing.Draw;
            if (st.Tool == "pen") Draw(real);   // a click is a dot
            Redo(false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (picker != null) return;
            if (peeking) return;
            if (peekWait != null && peekWait.Enabled && (Math.Abs(e.X - peekAt.X) >= 4 || Math.Abs(e.Y - peekAt.Y) >= 4)) peekWait.Stop();
            if (held != null)
            {
                if (held == "width") WidthTo(e.X);
                else { string now = HitOf(e.Location); if (now != hover) { hover = now == held ? held : null; Invalidate(); } }
                return;
            }
            if (doing == Doing.None)
            {
                string h = HitOf(e.Location);
                if (h != hover) { hover = h; Say(); Invalidate(); }
                Cursor = h != null ? (st.Doc != null ? Cursors.Hand : Cursors.Default) : OnBar(e.Location) || st.Doc == null ? Cursors.Default : CursorAt(e.Location);
                return;
            }
            var real = Real(e.Location); bool shift = (ModifierKeys & Keys.Shift) != 0;
            if (doing == Doing.Press)
            {
                if (Math.Abs(e.X - downAt.X) < 4 && Math.Abs(e.Y - downAt.Y) < 4) return;
                doing = Doing.Move;
            }
            switch (doing)
            {
                case Doing.CropSize: case Doing.CropMove: CropMove(e.Location); return;
                case Doing.Words: WordsMove(real); return;
                case Doing.Draw: if (Far(e.Location, downAt) >= 3 || trace.Count > 1 || marked) Draw(real); return;
            }
            var t = st.One; if (t == null) { doing = Doing.None; return; }
            if (!marked) { st.Mark(); marked = true; t = st.One; }
            if (doing == Doing.Move) MoveTo(t, real);
            else if (doing == Doing.Size) SizeTo(t, real, shift);
            else if (doing == Doing.End) EndTo(t, real, shift);
            else if (doing == Doing.Turn)
            {
                float a = (float)(Math.Atan2(real.Y - before.Y, real.X - before.X) * 180 / Math.PI) + (turnBelow ? -90 : 90);
                a = EditThing.Norm(a);
                if (shift) a = (float)Math.Round(a / 15) * 15;
                else foreach (var straight in new[] { 0, 90, 180, -90, -180 }) if (Math.Abs(a - straight) < 2.5f) a = straight;
                t.A = EditThing.Norm(a);
            }
            Redo(true);
        }
        bool turnBelow;

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            PeekOff();
            if (held != null)
            {
                string was = held; held = null;
                if (was == "width") marked = false;
                else if (HitOf(e.Location) == was) { try { Press(was); } catch (Exception ex) { Log.Crash(ex); } }
                Invalidate(); return;
            }
            Drop();
        }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) { PeekOff(); if (doing != Doing.None) Drop(); } }

        // let go of whatever is being dragged
        void Drop()
        {
            var was = doing; if (was == Doing.None) return;
            doing = Doing.None; guides.Clear();
            var t = st.One;
            if (was == Doing.Draw)
            {
                if (st.Tool == "pen") st.Picked = -1;   // the next stroke starts anywhere
                else if (t != null && Math.Max(t.W, t.H) * k < S(6)) { st.Unmark(); st.Picked = -1; }
            }
            if (t != null && marked && (was == Doing.Move || was == Doing.Size || was == Doing.Turn || was == Doing.Draw)) t.Settle();
            if (was == Doing.Draw && !marked) { var on = ThingAt(trace[0]); st.Picked = on?.Id ?? -1; }   // only a click: it selects
            trace.Clear(); underOf = -1;
            Redo(true);
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (held == null && hover != null) { hover = null; Say(); Invalidate(); } }

        Cursor CursorAt(Point p)
        {
            Compose();
            if (Cropping) return CropCursor(p);
            var real = Real(p);
            if (typing != null && On(typing, real)) return Cursors.IBeam;
            var t = st.One;
            if (t != null && typing == null && GripAt(t, p, out var h, out bool turn)) return turn ? Cursors.Hand : t.Kind == EditKind.Arrow ? Cursors.Cross : Slanted(h, t.A);
            if (st.Tool == "text") return Cursors.IBeam;
            if (st.Tool == "pen") return Cursors.Cross;
            if (t != null && On(t, real)) return Cursors.SizeAll;
            if (drawTool) return Cursors.Cross;
            return ThingAt(real) != null ? Cursors.SizeAll : Cursors.Default;
        }
        static Cursor Slanted(Point h, float turn)
        {
            double a = Math.Atan2(h.Y, h.X) * 180 / Math.PI + turn;
            int i = ((int)Math.Round(a / 45) % 4 + 4) % 4;
            return i == 0 ? Cursors.SizeWE : i == 1 ? Cursors.SizeNWSE : i == 2 ? Cursors.SizeNS : Cursors.SizeNESW;
        }

        // the app's own hint over the button the mouse is on
        void Say()
        {
            var at = RectangleF.Empty;
            string n = held == null && hover != null && hits.TryGetValue(hover, out at) ? NameOf(hover) : null;   // the button may have gone from under the mouse
            var r = n == null ? (Rectangle?)null : Rectangle.Round(at);
            var glass = GlassUi.Of(this);
            if (glass != null) glass.Tip(this, n, r, false, true); else Hints.Set(tip, this, n ?? "", r);
        }

        // ------------------------------------------------------------ dragging
        // lines up with the picture's middle and edges when it comes near them
        void MoveTo(EditThing t, PointF real)
        {
            var from = Real(downAt);
            t.X = before.X + real.X - from.X; t.Y = before.Y + real.Y - from.Y;
            guides.Clear();
            if ((ModifierKeys & Keys.Control) != 0) return;
            var c = st.Doc.Crop; var r = t.Around(); float near = S(6) / k;
            float Snap(float lo, float mid, float hi, float a, float m, float b, out float line)
            {
                float best = near, by = 0; line = float.NaN;
                foreach (var (mine, its) in new[] { (mid, m), (lo, a), (hi, b), (lo, b), (hi, a) })
                    if (Math.Abs(its - mine) < best) { best = Math.Abs(its - mine); by = its - mine; line = its; }
                return by;
            }
            t.X += Snap(r.Left, t.X, r.Right, c.Left, c.X + c.Width / 2, c.Right, out float gx);
            t.Y += Snap(r.Top, t.Y, r.Bottom, c.Top, c.Y + c.Height / 2, c.Bottom, out float gy);
            if (!float.IsNaN(gx)) guides.Add((new PointF(gx, c.Top), new PointF(gx, c.Bottom)));
            if (!float.IsNaN(gy)) guides.Add((new PointF(c.Left, gy), new PointF(c.Right, gy)));
        }

        // the corner or side across from the one held stays where it is
        void SizeTo(EditThing t, PointF real, bool free)
        {
            var b = before; var q = b.In(real); var from = b.In(Real(downAt));
            float hx = grip.X, hy = grip.Y, least = Math.Max(2, S(10) / k);
            float w = b.W + (q.X - from.X) * hx, h = b.H + (q.Y - from.Y) * hy;
            w = Math.Max(least, w); h = Math.Max(least, h);
            if (hx != 0 && hy != 0 && (!free || b.Kind == EditKind.Text))
            {
                // the pull along the box's own diagonal
                float d = (w * b.W + h * b.H) / (b.W * b.W + b.H * b.H);
                d = Math.Max(d, Math.Max(least / b.W, least / b.H) * .5f);
                w = b.W * d; h = b.H * d;
                if (b.Kind == EditKind.Text) t.Thick = b.Thick * d;
            }
            if (hx == 0) w = b.W; if (hy == 0) h = b.H;
            if (b.Kind == EditKind.Text && hy == 0)
            {
                t.Wrapped = true; t.W = w = Math.Max(w, b.Thick * 1.2f);
                h = LookEditArt.Words.Of(t).Tall * t.Thick / LookEditArt.Words.Em;
                t.W = w; t.H = h;
                // the top edge stays too: words grow downwards
                var mid = b.Out(new PointF(hx * (w - b.W) / 2, (h - b.H) / 2));
                t.X = mid.X; t.Y = mid.Y; return;
            }
            t.W = w; t.H = h;
            var m = b.Out(new PointF(hx * (w - b.W) / 2, hy * (h - b.H) / 2));
            t.X = m.X; t.Y = m.Y;
        }

        void EndTo(EditThing t, PointF real, bool shift)
        {
            var still = before.Out(new PointF(-grip.X * before.W / 2, 0));
            Line(t, grip.X > 0 ? still : real, grip.X > 0 ? real : still, shift, grip.X > 0);
        }
        static void Line(EditThing t, PointF a, PointF b, bool straight, bool endMoves)
        {
            float w = Far(a, b); double turn = Math.Atan2(b.Y - a.Y, b.X - a.X);
            if (straight)
            {
                turn = Math.Round(turn / (Math.PI / 12)) * Math.PI / 12;
                if (endMoves) b = new PointF(a.X + (float)(w * Math.Cos(turn)), a.Y + (float)(w * Math.Sin(turn)));
                else a = new PointF(b.X - (float)(w * Math.Cos(turn)), b.Y - (float)(w * Math.Sin(turn)));
            }
            t.W = Math.Max(1, w); t.H = Math.Max(1, t.Thick * 2); t.A = EditThing.Norm((float)(turn * 180 / Math.PI));
            t.X = (a.X + b.X) / 2; t.Y = (a.Y + b.Y) / 2;
        }

        void Draw(PointF real)
        {
            var kind = st.Tool == "pen" ? EditKind.Pen : st.Tool == "arrow" ? EditKind.Arrow : st.Tool == "box" ? EditKind.Box : EditKind.Blur;
            bool shift = (ModifierKeys & Keys.Shift) != 0;
            EditThing t;
            if (!marked)
            {
                st.Mark(); marked = true;
                t = new EditThing { Id = st.NewId(), Kind = kind, Ink = InkOf(kind), Thick = ThickOf(kind, WidthOf(kind)), Seed = Guid.NewGuid().GetHashCode() };
                st.Doc.Things.Add(t); st.Picked = t.Id;
            }
            else t = st.One;
            if (t == null) return;
            var a = trace[0];
            if (kind == EditKind.Pen)
            {
                if (trace.Count == 1 || Far(trace[trace.Count - 1], real) * k >= 2.5f) if (trace.Count > 1 || Far(a, real) > 0) trace.Add(real);
                float l = trace.Min(p => p.X), r = trace.Max(p => p.X), top = trace.Min(p => p.Y), bot = trace.Max(p => p.Y);
                t.W = Math.Max(t.Thick, r - l); t.H = Math.Max(t.Thick, bot - top); t.X = (l + r) / 2; t.Y = (top + bot) / 2;
                t.Pts = trace.Select(p => new PointF((p.X - t.X) / t.W, (p.Y - t.Y) / t.H)).ToArray();
            }
            else if (kind == EditKind.Arrow) Line(t, a, real, shift, true);
            else
            {
                float w = real.X - a.X, h = real.Y - a.Y;
                if (shift) { float d = Math.Max(Math.Abs(w), Math.Abs(h)); w = w < 0 ? -d : d; h = h < 0 ? -d : d; }
                t.W = Math.Max(1, Math.Abs(w)); t.H = Math.Max(1, Math.Abs(h)); t.X = a.X + w / 2; t.Y = a.Y + h / 2;
            }
            Redo(true);
        }

        // ------------------------------------------------------------ buttons
        public void Press(string n)
        {
            if (st.Doc == null || Locked(n)) return;
            EndTyping();
            if (n == "upstop") { StopUpscale(); return; }
            if (n == "upagain") { StartUpscale(st.Work.Size, st.Work.Style); return; }
            if (n.StartsWith("ink")) { PickInk(int.Parse(n.Substring(3))); return; }
            if (n.StartsWith("ratio")) { SetRatio(int.Parse(n.Substring(5))); return; }
            if (n == "done") { EndCrop(true); return; }
            bool cropWas = cropOn && cropping == null;
            if (Cropping && n == "undo") { EndCrop(false); return; }   // back to how it was before Crop
            if (Cropping) EndCrop(true);
            var t = st.One;
            switch (n)
            {
                case "crop": if (!cropWas) StartCrop(null); return;
                case "rotate": st.Mark(); st.Doc.Rotate(); break;
                case "flip": st.Mark(); st.Doc.Flip(); break;
                case "upscale": UpscaleButton(); break;
                case "pen": case "arrow": case "box": case "text": case "blur":
                    st.Tool = st.Tool == n ? null : n;
                    if (st.Tool != null && t != null && t.Kind.ToString().ToLowerInvariant() != n) st.Picked = -1;
                    break;
                case "add": st.Tool = null; AddMenu(); break;
                case "undo": st.Undo(); break;
                case "redo": st.Redo(); break;
                case "copy": CopyResult(); break;
                case "save": SaveCopy(null); break;
                case "replace": SaveCopy(null, true); break;
                case "opacity": SlideMenu(n, "Opacity", t.Opacity, (x, v) => x.Opacity = Math.Max(.05f, v)); break;
                case "round": SlideMenu(n, "Round corners", t.Round, (x, v) => x.Round = v); break;
                case "cut": StartCrop(t); return;
                case "forward": Shift(1); break;
                case "back": Shift(-1); break;
                case "twin": Twin(); break;
                case "delete": Delete(); break;
            }
            Say(); Redo(true);
        }

        void SlideMenu(string n, string title, float value, Action<EditThing, float> set)
        {
            bool once = false;
            var m = Menus.Make(s);
            m.Slide(title, value, s, v =>
            {
                if (st.Gone || st.One == null) return;
                if (!once) { st.Mark(); once = true; }
                set(st.One, v);
                st.View?.Redo(true);
            }, v => once = false);
            var r = hits[n];
            m.PopAt(PointToScreen(new Point((int)r.X, (int)sel.Bottom + S(6))));
        }

        void Shift(int dir)
        {
            if (!Below(dir)) return;
            st.Mark();
            var all = st.Doc.Things; int i = all.FindIndex(x => x.Id == st.Picked); var t = all[i];
            all.RemoveAt(i); all.Insert(i + dir, t);
        }
        void Twin()
        {
            if (st.One == null) return;
            st.Mark();
            var t = st.One.Copy(); t.Id = st.NewId(); t.Seed = Guid.NewGuid().GetHashCode();
            float by = Math.Max(1, (float)Math.Round(S(18) / k)); t.X += by; t.Y += by;
            st.Doc.Things.Insert(st.Doc.Things.FindIndex(x => x.Id == st.Picked) + 1, t); st.Picked = t.Id;
        }
        void Delete()
        {
            if (st.One == null) return;
            st.Mark(); st.Doc.Things.RemoveAll(x => x.Id == st.Picked); st.Picked = -1;
        }

        // ------------------------------------------------------------ keys. False: it is for the box being typed in, or the picker
        int nudged;
        public bool HandleKey(Keys key, bool again)
        {
            if (picker != null) return picker.HandleKey(key);
            var code = key & Keys.KeyCode; bool ctrl = (key & Keys.Control) != 0, shift = (key & Keys.Shift) != 0;
            int zoom = MainWindow.ZoomKey(key);
            if (zoom != 0) { ZoomKeys(zoom == 2 ? 0 : zoom); return true; }
            if (typing != null)
            {
                if (code == Keys.Escape) { EndTyping(); st.Tool = null; Redo(true); return true; }
                if (ctrl && code == Keys.S) { SaveCopy(null); return true; }
                bool edits = code == Keys.A || code == Keys.C || code == Keys.V || code == Keys.X || code == Keys.Z || code == Keys.Left || code == Keys.Right || code == Keys.Home || code == Keys.End || code == Keys.Back || code == Keys.Delete;
                return code == Keys.Tab || ctrl && !edits;
            }
            if (st.Doc == null || doing != Doing.None) { if (code == Keys.Escape && doing == Doing.None && !again) Leave(); return true; }
            if (code == Keys.Escape) { if (!again) StepOut(); return true; }
            if (ctrl)
            {
                if (code == Keys.Z) Press(shift ? "redo" : "undo");
                else if (code == Keys.Y) Press("redo");
                else if (code == Keys.S && !again) Press("save");
                else if (code == Keys.C && !again) Press("copy");
                else if (code == Keys.D) Press("twin");
                else if (code == Keys.V && !again) { if (Cropping) EndCrop(true); Paste(); }
                return true;
            }
            if (Cropping) { if (code == Keys.Enter) EndCrop(true); return true; }
            var t = st.One; if (t == null) return true;
            if (code == Keys.Delete || code == Keys.Back) Press("delete");
            else if ((code == Keys.F2 || code == Keys.Enter) && t.Kind == EditKind.Text) Type(t, false);
            else if (code == Keys.Left || code == Keys.Right || code == Keys.Up || code == Keys.Down)
            {
                // a run of nudges is one step for Undo
                if (Environment.TickCount - nudged > 900 || !st.CanUndo) { st.Mark(); t = st.One; } else st.Touch();
                nudged = Environment.TickCount;
                int by = shift ? 10 : 1;
                if (code == Keys.Left) t.X -= by; else if (code == Keys.Right) t.X += by; else if (code == Keys.Up) t.Y -= by; else t.Y += by;
                Redo(true);
            }
            return true;
        }

        // Esc and the mouse's back button: the crop, then the selection, then the tool, then out of the editor
        public void StepOut()
        {
            if (picker != null) { ClosePicker(); return; }
            if (typing != null) { EndTyping(); Redo(true); return; }
            if (Cropping) { EndCrop(false); return; }
            if (st.Picked >= 0 && st.One != null) { st.Picked = -1; Redo(true); return; }
            if (st.Tool != null) { st.Tool = null; Redo(false); return; }
            if (st.Work != null) { StopUpscale(); return; }
            Leave();
        }

        // ------------------------------------------------------------ crop: the whole picture, or an added one in its own frame
        bool cropOn; EditThing cropping; int ratio;
        RectangleF part, partWas;      // what stays, in the frame's own pixels from its corner
        EditThing frame;               // the frame: all of what is cropped, wherever it lies and however it is turned
        bool Cropping => cropOn;

        void StartCrop(EditThing t)
        {
            st.Tool = null; cropOn = true; ratio = 0; cropping = t;
            if (t == null)
            {
                st.Picked = -1;
                frame = new EditThing { X = st.Doc.W / 2f, Y = st.Doc.H / 2f, W = st.Doc.W, H = st.Doc.H };
                part = st.Doc.Crop;
            }
            else
            {
                float w = t.W / t.Cut.Width, h = t.H / t.Cut.Height;
                part = new RectangleF(t.Cut.X * w, t.Cut.Y * h, t.W, t.H);
                var mid = t.Out(new PointF(w / 2 - part.X - part.Width / 2, h / 2 - part.Y - part.Height / 2));
                frame = new EditThing { X = mid.X, Y = mid.Y, W = w, H = h, A = t.A };
            }
            Say(); Redo(true);
        }

        void EndCrop(bool keep)
        {
            if (!cropOn) return;
            cropOn = false; var t = cropping; cropping = null;
            if (keep && t == null)
            {
                var c = RectangleF.Intersect(new RectangleF((float)Math.Round(part.X), (float)Math.Round(part.Y), Math.Max(1, (float)Math.Round(part.Width)), Math.Max(1, (float)Math.Round(part.Height))), new RectangleF(0, 0, st.Doc.W, st.Doc.H));
                if (c != st.Doc.Crop && c.Width >= 1 && c.Height >= 1) { st.Mark(); st.Doc.Crop = c; }
            }
            else if (keep && st.One is EditThing one && one.Id == t.Id)
            {
                var cut = new RectangleF(part.X / frame.W, part.Y / frame.H, part.Width / frame.W, part.Height / frame.H);
                if (Math.Abs(cut.X - one.Cut.X) + Math.Abs(cut.Y - one.Cut.Y) + Math.Abs(cut.Width - one.Cut.Width) + Math.Abs(cut.Height - one.Cut.Height) > .0005f)
                {
                    st.Mark(); one = st.One;
                    var mid = frame.Out(new PointF(part.X + part.Width / 2 - frame.W / 2, part.Y + part.Height / 2 - frame.H / 2));
                    one.Cut = cut; one.X = mid.X; one.Y = mid.Y; one.W = part.Width; one.H = part.Height;
                }
            }
            Redo(true); Told?.Invoke();
        }

        float RatioOf => ratio == 1 ? 1 : ratio == 2 ? 16f / 9 : ratio == 3 ? 9f / 16 : ratio == 4 ? 4f / 3 : 0;
        void SetRatio(int i)
        {
            ratio = i;
            if (RatioOf > 0)
            {
                // the largest of that shape, about the same middle
                float w = Math.Min(frame.W, frame.H * RatioOf), h = w / RatioOf;
                float x = part.X + part.Width / 2 - w / 2, y = part.Y + part.Height / 2 - h / 2;
                part = new RectangleF(Math.Max(0, Math.Min(frame.W - w, x)), Math.Max(0, Math.Min(frame.H - h, y)), w, h);
            }
            Redo(false);
        }

        PointF PartAt(float fx, float fy) => Seen(frame.Out(new PointF(part.X + part.Width * fx - frame.W / 2, part.Y + part.Height * fy - frame.H / 2)));
        static readonly Point[] Eight = { new Point(-1, -1), new Point(1, -1), new Point(1, 1), new Point(-1, 1), new Point(0, -1), new Point(1, 0), new Point(0, 1), new Point(-1, 0) };
        Point? CropGrip(Point p)
        {
            float best = S(16); Point? to = null;
            foreach (var h in Eight) { float far = Far(PartAt((h.X + 1) / 2f, (h.Y + 1) / 2f), p); if (far < best) { best = far; to = h; } }
            if (to != null) return to;
            // anywhere along an edge
            var q = frame.In(Real(p)); q.X += frame.W / 2; q.Y += frame.H / 2; float near = S(8) / k;
            bool inX = q.X > part.X && q.X < part.Right, inY = q.Y > part.Y && q.Y < part.Bottom;
            if (inY && Math.Abs(q.X - part.X) < near) return new Point(-1, 0);
            if (inY && Math.Abs(q.X - part.Right) < near) return new Point(1, 0);
            if (inX && Math.Abs(q.Y - part.Y) < near) return new Point(0, -1);
            if (inX && Math.Abs(q.Y - part.Bottom) < near) return new Point(0, 1);
            return null;
        }
        bool InPart(Point p) { var q = frame.In(Real(p)); return part.Contains(q.X + frame.W / 2, q.Y + frame.H / 2); }
        void CropDown(Point p)
        {
            partWas = part;
            if (CropGrip(p) is Point h) { grip = h; doing = Doing.CropSize; }
            else if (InPart(p)) doing = Doing.CropMove;
        }
        Cursor CropCursor(Point p) => CropGrip(p) is Point h ? Slanted(h, frame.A) : InPart(p) ? Cursors.SizeAll : Cursors.Default;

        void CropMove(Point p)
        {
            var a = frame.In(Real(downAt)); var b = frame.In(Real(p)); float dx = b.X - a.X, dy = b.Y - a.Y; var r = partWas;
            if (doing == Doing.CropMove) part = new RectangleF(Math.Max(0, Math.Min(frame.W - r.Width, r.X + dx)), Math.Max(0, Math.Min(frame.H - r.Height, r.Y + dy)), r.Width, r.Height);
            else
            {
                float l = r.Left, t = r.Top, rt = r.Right, bt = r.Bottom, least = Math.Min(Math.Min(frame.W, frame.H), Math.Max(1, S(24) / k));
                if (grip.X < 0) l = Math.Max(0, Math.Min(rt - least, l + dx)); if (grip.X > 0) rt = Math.Min(frame.W, Math.Max(l + least, rt + dx));
                if (grip.Y < 0) t = Math.Max(0, Math.Min(bt - least, t + dy)); if (grip.Y > 0) bt = Math.Min(frame.H, Math.Max(t + least, bt + dy));
                float q = RatioOf;
                if (q > 0)
                {
                    // keeps its shape, as large as the edges allow, from the corner or side across
                    float w = rt - l, h = bt - t;
                    if (grip.X == 0) w = h * q; else if (grip.Y == 0) h = w / q; else if (w / h > q) h = w / q; else w = h * q;
                    float midX = r.X + r.Width / 2, midY = r.Y + r.Height / 2;
                    float roomW = grip.X < 0 ? r.Right : grip.X > 0 ? frame.W - r.X : 2 * Math.Min(midX, frame.W - midX), roomH = grip.Y < 0 ? r.Bottom : grip.Y > 0 ? frame.H - r.Y : 2 * Math.Min(midY, frame.H - midY);
                    float fit = Math.Min(1, Math.Min(roomW / w, roomH / h)); w *= fit; h *= fit;
                    l = grip.X < 0 ? r.Right - w : grip.X > 0 ? r.X : midX - w / 2; t = grip.Y < 0 ? r.Bottom - h : grip.Y > 0 ? r.Y : midY - h / 2;
                    rt = l + w; bt = t + h;
                }
                part = RectangleF.FromLTRB(l, t, rt, bt);
            }
            Redo(false);
        }

        void OverCrop(Graphics g)
        {
            var all = new[] { new PointF(-.5f, -.5f), new PointF(.5f, -.5f), new PointF(.5f, .5f), new PointF(-.5f, .5f) }.Select(c => Seen(frame.Out(new PointF(c.X * frame.W, c.Y * frame.H)))).ToArray();
            var keep = new[] { PartAt(0, 0), PartAt(1, 0), PartAt(1, 1), PartAt(0, 1) };
            if (cropping != null)
            {
                // all of the added picture, lying where it lies
                using (var shade = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillRectangle(shade, placed);
                var t = cropping.Copy(); t.Id = -1; t.Cut = new RectangleF(0, 0, 1, 1); t.X = frame.X; t.Y = frame.Y; t.W = frame.W; t.H = frame.H;
                using (var b = LookEditArt.Cut(t.Pic.Small, t, new Size(Math.Min(t.Pic.Small.Width, Math.Max(1, (int)(t.W * k))), Math.Min(t.Pic.Small.Height, Math.Max(1, (int)(t.H * k)))), true))
                { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(b, new[] { all[0], all[1], all[3] }); }
            }
            using (var dim = new GraphicsPath(FillMode.Alternate))
            using (var b = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) { dim.AddPolygon(all); dim.AddPolygon(keep); g.FillPath(b, dim); }
            if (doing == Doing.CropSize || doing == Doing.CropMove)
                using (var third = new Pen(Color.FromArgb(110, 255, 255, 255), Math.Max(1, s)))
                    for (int i = 1; i < 3; i++) { g.DrawLine(third, PartAt(i / 3f, 0), PartAt(i / 3f, 1)); g.DrawLine(third, PartAt(0, i / 3f), PartAt(1, i / 3f)); }
            Stroke(g, 1.5f, q => q.AddPolygon(keep));
            foreach (var h in Eight) Handle(g, h.X, h.Y, PartAt((h.X + 1) / 2f, (h.Y + 1) / 2f), frame.A);
        }

        // ------------------------------------------------------------ words. An unseen text box takes the typing, so Arabic, accents
        // and Windows' own editing keys work; the picture shows them where they will be
        TextBox box; EditThing typing; bool fresh, filling; int caretWas = -1, anchor; readonly Timer blink = new Timer { Interval = 530 }; bool caretOn = true;

        void MakeTyping()
        {
            box = new TextBox { Multiline = true, BorderStyle = BorderStyle.None, Location = new Point(-4000, 0), Size = new Size(600, 200), TabStop = false, WordWrap = false, AcceptsReturn = true, AccessibleName = "Text on the picture" };
            Controls.Add(box);
            box.TextChanged += (o, e) => Typed();
            box.KeyUp += (o, e) => CaretMoved(); box.KeyDown += (o, e) => { if (IsHandleCreated) BeginInvoke((Action)CaretMoved); };
            blink.Tick += (o, e) => { caretOn = !caretOn; Redo(false); };
        }

        // the text box counts a new line as two
        static int ToBox(string text, int at) => at + text.Take(at).Count(c => c == '\n');
        static int FromBox(string boxed, int at) => at - boxed.Take(Math.Min(at, boxed.Length)).Count(c => c == '\r');

        void NewWords(PointF real)
        {
            st.Mark();
            var t = new EditThing { Id = st.NewId(), Kind = EditKind.Text, Ink = InkOf(EditKind.Text), Thick = ThickOf(EditKind.Text, WidthOf(EditKind.Text)) };
            var w = LookEditArt.Words.Of(t); float f = t.Thick / LookEditArt.Words.Em;
            t.W = w.Wide * f; t.H = w.Tall * f;
            t.X = real.X - LookEditArt.Words.Side * f + t.W / 2; t.Y = real.Y;   // the caret is where he clicked
            st.Doc.Things.Add(t); st.Picked = t.Id;
            Type(t, true);
        }

        void Type(EditThing t, bool isNew)
        {
            if (!isNew) { st.Mark(); t = st.Doc.Find(t.Id); }
            typing = t; fresh = isNew; textWas = t.Text;
            filling = true; box.Text = t.Text.Replace("\n", "\r\n"); box.SelectAll(); if (isNew) box.Select(0, 0); filling = false;
            box.Focus(); caretOn = true; blink.Start();
            Redo(true);
        }
        string textWas;

        void Typed()
        {
            if (filling || typing == null) return;
            typing.Text = box.Text.Replace("\r\n", "\n").Replace('\r', '\n');
            LookEditArt.Words.Fit(typing);
            caretOn = true; blink.Stop(); blink.Start();
            Redo(true);
        }
        void CaretMoved()
        {
            if (typing == null || IsDisposed) return;
            int now = box.SelectionStart * 10007 + box.SelectionLength; if (now == caretWas) return;
            caretWas = now; caretOn = true; Redo(false);
        }

        public void EndTyping()
        {
            var t = typing; if (t == null) return;
            typing = null; blink.Stop();
            if (t.Text.Trim().Length == 0) { if (fresh) st.Unmark(); else st.Doc.Things.RemoveAll(x => x.Id == t.Id); st.Picked = -1; }
            else if (!fresh && t.Text == textWas) { int id = st.Picked; st.Unmark(); st.Picked = id; }
            if (IsDisposed || Disposing) return;
            if (IsHandleCreated) Focus();
            dirty = true;
        }

        PointF InWords(EditThing t, PointF real) { var q = t.In(real); float f = LookEditArt.Words.Em / t.Thick; return new PointF((q.X + t.W / 2) * f, (q.Y + t.H / 2) * f); }
        void WordsDown(PointF real, bool all)
        {
            if (all) { box.SelectAll(); return; }
            anchor = LookEditArt.Words.Of(typing).At(InWords(typing, real));
            box.Select(ToBox(typing.Text, anchor), 0); box.Focus();
            doing = Doing.Words; caretOn = true; Redo(false);
        }
        void WordsMove(PointF real)
        {
            int to = LookEditArt.Words.Of(typing).At(InWords(typing, real)), a = ToBox(typing.Text, Math.Min(anchor, to)), b = ToBox(typing.Text, Math.Max(anchor, to));
            box.Select(a, b - a); Redo(false);
        }

        void OverTyping(Graphics g, EditThing t)
        {
            var w = LookEditArt.Words.Of(t); float f = t.Thick / LookEditArt.Words.Em * k;
            int a = FromBox(box.Text, box.SelectionStart), b = FromBox(box.Text, box.SelectionStart + box.SelectionLength);
            var was = g.Save(); var mid = Seen(new PointF(t.X, t.Y));
            g.TranslateTransform(mid.X, mid.Y); g.RotateTransform(t.A); g.TranslateTransform(-t.W * k / 2, -t.H * k / 2); g.ScaleTransform(f, f);
            using (var br = new SolidBrush(Color.FromArgb(90, 120, 170, 255))) foreach (var r in w.Marked(a, b)) g.FillRectangle(br, r);
            if (a == b && caretOn)
            {
                var c = w.Caret(Math.Min(a, t.Text.Length)); float wide = Math.Max(2.5f, 2 * s / f);
                using (var dark = new SolidBrush(Color.FromArgb(140, 0, 0, 0))) g.FillRectangle(dark, c.X - wide, c.Y + 6, 2 * wide, c.Height - 12);
                g.FillRectangle(Brushes.White, c.X - wide / 2, c.Y + 8, wide, c.Height - 16);
            }
            g.Restore(was);
        }

        // ------------------------------------------------------------ for tests
        public IReadOnlyDictionary<string, RectangleF> HitsForTest { get { Arrange(); return hits; } }
        public PointF RealForTest(PointF p) { Compose(); return Real(p); }
        public PointF TurnForTest => TurnAt(st.One);
        public PointF HandleForTest(int x, int y) => HandleAt(st.One, new Point(x, y));
        public TextBox BoxForTest => box;
        public bool CroppingForTest => cropOn;
    }
}
