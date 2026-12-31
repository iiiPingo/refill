using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Refill
{
    // ---------------------------------------------------------------- Gallery: thumbnails of the sorted images and videos
    partial class GalleryItem
    {
        public string Path;
        public Kind Kind;
        public bool Video, Audio, Pour;   // Video = plays in the quick player (videos and audio); Audio = a song (no picture); Pour = from Pour's download folder (browse only, never sorted)
        public bool Linked;       // from a linked folder (Settings > Gallery & Player): Refill never sorts it; he can cut, rename and move it, and delete what he says yes to
        public bool Doc, Dl;   // Doc = any other file (drawn as a type tile, or the shell's own preview); Dl = from the Downloads page (browse only)
        public long Size;
        public string From = "";   // the torrent / gallery / unpacked folder it came in, if any
        public string Key = "";    // Downloads chip only: what Hide remembers ("dl:" + a download's id, or a landed file's key)
        public string Status = ""; // Downloads chip only: "Moved to Music", "Deleted", or "" where it landed
        public bool Gone;          // the file is gone: the card stays (greyed, "Deleted") until he hides it
        public DateTime When;
        public static bool IsPicture(string path) { string x = System.IO.Path.GetExtension(path) ?? ""; return Classifier.ImageExt.Contains(x) || Classifier.LogoExt.Contains(x); }
        // files a click would run: the Gallery shows them in their folder instead
        public static bool IsProgram(string path) => new[] { ".exe", ".msi", ".msix", ".appx", ".bat", ".cmd", ".com", ".scr", ".ps1", ".vbs", ".js", ".jar", ".lnk", ".reg" }.Contains((System.IO.Path.GetExtension(path) ?? "").ToLowerInvariant()) || ClaudeGuard.IsProgram(System.IO.Path.GetFileName(path));
        public static bool IsVideo(string path) => Classifier.VideoExt.Contains(System.IO.Path.GetExtension(path) ?? "");
        public static bool IsAudio(string path) => Classifier.AudioExt.Contains(System.IO.Path.GetExtension(path) ?? "");
        public static bool IsPlayable(string path) => IsVideo(path) || IsAudio(path);
    }

    partial class GalleryView : MbControl
    {
        public event Action<string> Open, Recycle;
        public event Action<GalleryItem> Menu;   // right-click on a tile
        public event Action<GalleryItem> Hide;   // the eye button on a Downloads card: the card goes, the file stays
        List<GalleryItem> items = new List<GalleryItem>();
        readonly ConcurrentDictionary<string, Bitmap> thumbs = new ConcurrentDictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // a preview that failed (the file was still being written or moved) is asked for again a few times, not given up on for good
        readonly ConcurrentDictionary<string, int> failed = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool Asked(string p) => !failed.TryGetValue(p, out int tries) || tries < 2;   // on its way
        // Windows often has no preview at the first ask and makes one meanwhile (a PDF, a file from OneDrive): asked again soon,
        // then less often. The card is drawn again only when there is something new to show
        static readonly double[] Waits = { 0, .8, 2, 5, 15, 40 };
        bool Ask(string p) { lock (asked) return asked.Add(p); }
        void AskLater(string p, double seconds) => System.Threading.Tasks.Task.Delay((int)(seconds * 1000)).ContinueWith(_ =>
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { if (!IsDisposed && !thumbs.ContainsKey(p) && items.Any(x => Same(x.Path, p) || x.Peek != null && x.Peek.Contains(p))) queue.Add(p); })); }
            catch (Exception hid) { Log.Hidden(hid); }
        });
        volatile bool closed;
        public int KeptForTest => thumbs.Count;
        readonly BlockingCollection<string> queue = new BlockingCollection<string>();
        readonly ConcurrentDictionary<string, float> shapes = new ConcurrentDictionary<string, float>(StringComparer.OrdinalIgnoreCase);   // width over height of each preview seen
        readonly System.Windows.Forms.Timer reshape = new System.Windows.Forms.Timer { Interval = 80 };   // runs once, after previews with new shapes
        readonly SmoothScroller sc;
        readonly Font fSub, fIcon;
        readonly ToolTip tip = new ToolTip();
        int hover = -1; Point downAt; int downIdx = -1; bool hoverBin, hoverHide, hoverEdit, downHide, downEdit;
        public event Action<string> Edit;     // the small pencil on a picture
        float fade; readonly System.Windows.Forms.Timer fadeT = new System.Windows.Forms.Timer { Interval = 15 };   // the bin button fades in on hover
        readonly Font fBin, fBadge, fDoc, fPill;
        public string Empty = "No images sorted yet.";
        public bool Choosing;      // the picture editor's picker: a click takes a card, nothing here deletes or drags

        public GalleryView(float scale) : base(scale)
        {
            fSub = Theme.Body(8.5f); fIcon = Theme.SymbolFont(20f); fBin = Theme.SymbolFont(10f); fBadge = Theme.SymbolFont(9f); fDoc = Theme.SymbolFont(18f); fPill = Theme.UiSemi(7.5f);
            sc = new SmoothScroller(this, () => ContentHeight - Height + (PickShown && ContentHeight > Height ? S(PickBar.Room) : 0)) { S = v => S(v) };
            SetStyle(ControlStyles.Selectable, true); TabStop = true;
            fadeT.Tick += (o, e) => { fade = Math.Min(1f, fade + 0.12f); if (fade >= 1f) fadeT.Stop(); if (hover >= 0) Invalidate(CellRect(hover)); };
            reshape.Tick += (o, e) => { reshape.Stop(); Relayout(); sc.Fit(); Invalidate(); };
            var t = new Thread(Loader) { IsBackground = true, Name = "Refill thumbnails", Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);   // the shell's video thumbnails want an STA thread (WIC is fine with it too)
            t.Start();
        }

        int Cell => S(TileSize);

        public void SetItems(IEnumerable<GalleryItem> list)
        {
            given = list.ToList(); Arrange(); hover = Math.Min(hover, items.Count - 1);
            downIdx = -1;   // the list changed under a press: a drag must not pick a tile by its old place
            // previews of files no longer shown go once there are many (a big library would keep every one otherwise)
            if (thumbs.Count > 400)
            {
                var shown = new HashSet<string>(items.Select(x => x.Path).Concat(items.Where(x => x.Peek != null).SelectMany(x => x.Peek)), StringComparer.OrdinalIgnoreCase);
                foreach (var k in thumbs.Keys.Where(k => !shown.Contains(k)).ToList())
                    if (thumbs.TryRemove(k, out var b)) { b.Dispose(); lock (asked) asked.Remove(k); }
            }
            if (hover < 0 || items.Count == 0) Hints.Set(tip, this, "");   // what the hint was about has gone
            KeepPicks(); Measure(); Relayout();
            sc.Fit(); SettleNow(); WantNow(); Invalidate();
        }
        public int Count => items.Count;

        void Loader()
        {
            foreach (var p in queue.GetConsumingEnumerable())
            {
                if (closed) return;
                var sight = inSight;
                if (sight != null && !sight.Contains(p)) { lock (asked) asked.Remove(p); continue; }   // scrolled past: asked for again when it is seen
                if (thumbs.ContainsKey(p)) continue;   // already has its preview: a second one would replace it without freeing it
                try
                {
                    int max = S(Math.Max(116, loadedFor - 12)) + S(4);
                    var wide = sight == null ? items.Take(24).FirstOrDefault(x => x.Section == NewHead && Same(x.Path, p)) : items.FirstOrDefault(x => Same(x.Path, p));   // the wall, and the Overview's New row in every view: as big as its row
                    if (wide != null) max = Math.Max(max, (int)(wallHigh * Math.Max(1, Shape(wide))));
                    bool online = OnlineOnly(p);
                    // pictures through WIC; videos, songs (cover art) and other files (a PDF's first page...) through the shell, real previews only
                    // the same source as every list's previews, so a file looks the same on every page
                    var b = online ? VideoProbe.Thumb(p, max, true)
                        : Mono && GalleryItem.IsPicture(p) ? GdiThumb(p, max)   // the Linux test render: WIC and the shell aren't there
                        : RowThumbs.KindOf(p) != null ? RowThumbs.LoadAny(p, max)
                        : Mono ? null : GalleryItem.IsPicture(p) ? ImageProbe.Thumb(p, max) : VideoProbe.Thumb(p, max);   // a type the lists show as a tile (a design file, a 3D model): Windows may still have a preview
                    bool reshaped = false;
                    if (b != null)
                    {
                        float shape = b.Height > 0 ? b.Width / (float)b.Height : 1;
                        reshaped = !shapes.TryGetValue(p, out var was) || Math.Abs(was - shape) > .01f;
                        shapes[p] = shape; cloud.TryRemove(p, out _);
                        if (wide != null) { ShapeBook.Learn(wide, shape); reshaped = false; }   // for the next time: nothing on screen moves for it
                        if (wide == null) small[p] = 0; else small.TryRemove(p, out _);
                        thumbs[p] = b; failed.TryRemove(p, out _);
                        if (closed) { if (thumbs.TryRemove(p, out var late)) late.Dispose(); return; }   // the Gallery went while this one was read
                    }
                    else
                    {
                        int tries = failed.AddOrUpdate(p, 1, (k, n) => n + 1);
                        if (tries < Waits.Length) AskLater(p, Waits[tries]);
                        if (online) cloud[p] = 0;
                        if (tries != 2 && !online) continue;   // nothing to show yet; the second time its light gives way to its icon
                    }
                    if (IsHandleCreated) BeginInvoke((Action)(() => Arrived(reshaped)));
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        // a preview came in. A new shape moves the tiles, which is work over the whole list: once for all that came in
        // the last moment, not once each
        void Arrived(bool reshaped)
        {
            if (IsDisposed) return;
            if (natural && reshaped && !reshape.Enabled) reshape.Start();
            TrimThumbs();
            Invalidate();
        }

        // Only previews near what is on screen are kept once there are very many: a folder of thousands, scrolled through,
        // would otherwise hold them all. Tile shapes are kept apart, so nothing moves when one goes
        internal const int KeepThumbs = 400;
        int KeepNow => Wall ? 220 : KeepThumbs;   // the wall's are bigger
        void TrimThumbs()
        {
            if (thumbs.Count <= KeepNow + 40 || items.Count == 0) return;
            EnsureLaid();
            var near = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count; i++)
            {
                var r = CellRect(i);
                if (r.Width <= 0 || r.Bottom < -Height || r.Top > Height * 2) continue;
                near.Add(items[i].Path);
                if (items[i].Peek != null) foreach (var p in items[i].Peek) near.Add(p);
            }
            foreach (var k in thumbs.Keys.Where(k => !near.Contains(k)).Take(thumbs.Count - KeepNow).ToList())
                if (thumbs.TryRemove(k, out var b)) { b.Dispose(); lock (asked) asked.Remove(k); }
        }
        public int ThumbsForTest => thumbs.Count;

        // kept in the cloud (OneDrive): only a preview Windows already has. Opening the file would download it.
        static bool OnlineOnly(string p)
        {
            if (Mono) return false;
            try { return ((int)File.GetAttributes(p) & 0x441000) != 0; }   // OFFLINE, RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        static readonly bool Mono = Type.GetType("Mono.Runtime") != null;
        static Bitmap GdiThumb(string p, int max)
        {
            try
            {
                using (var fs = File.OpenRead(p)) using (var img = Image.FromStream(fs))
                {
                    double k = Math.Min(1.0, (double)max / Math.Max(img.Width, img.Height));
                    return new Bitmap(img, Math.Max(1, (int)(img.Width * k)), Math.Max(1, (int)(img.Height * k)));
                }
            }
            catch { return null; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            Theme.Back(g, this);
            if (items.Count == 0) { Ux.Text(g, Empty, fSub, new Rectangle(0, 0, Width, S(40)), Theme.Dim, Ux.L); return; }
            EnsureLaid();
            using (ListEnds.Fade(g, this, new Rectangle(0, 0, Width, Height), sc.Value, ContentHeight - Height - sc.Value, s))
            {
            var ends = GlassPen.Of(g)?.Soft ?? default(GlassPen.Ends);
            HashSet<string> sight = Wall ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
            if (sight != null) for (int i = 0; i < items.Count; i++) if (!boxes[i].IsEmpty && boxes[i].Bottom - sc.Value > -S(20) && boxes[i].Y - sc.Value < Height + S(240)) sight.Add(items[i].Path);
            inSight = sight;
            for (int i = 0; i < items.Count; i++)
            {
                var r = CellRect(i);
                if (r.Width <= 0 || r.Bottom < -S(20)) continue;
                var look = styles[i]; var it = items[i];
                if (r.Top > Height + S(20))
                {
                    if (look == CardShape.Pic && r.Top < Height + S(240) && !thumbs.ContainsKey(it.Path) && Ask(it.Path)) queue.Add(it.Path);   // the next rows are ready before they are seen
                    continue;
                }
                string path = it.Path;
                // on the glass a card grows a little, lifts and gets a soft shadow under the mouse, and the light rests on it
                var pen = GlassPen.Of(g);
                if (look == CardShape.Row) { Theme.Tile(g, r, i == hover ? Theme.CardHover : Theme.Card, S(10), s); PaintRow(g, it, r, i == hover, i); continue; }
                if (look == CardShape.Small) { Theme.Tile(g, r, i == hover ? Theme.CardHover : Theme.Card, S(12), s); PaintSmall(g, it, r, i == hover, i); continue; }
                float grow = Grow(i), rise = Rise_(i), round = look == CardShape.Pic ? S(12) : look == CardShape.Pile ? S(18) : S(15);
                GraphicsState lifted = null;
                if (pen != null)
                {
                    float up = pen.Glide(2000 + i, i == hover ? 1 : 0, 16, .55f), press = pen.Glide(1000000 + i, i == hover && pen.Held ? 1 : 0, 30, .4f);
                    pen.Soft = ends.Near(up);
                    if (up > .01f) pen.Shadow(r, round, S(7) * up, S(9), .32f * up);
                    if (i == hover) { liftAt = i; liftUp = up; }
                    lifted = KitFeel.ScaleAbout(g, r, 1 + grow * up - (look == CardShape.Card ? .08 : .04) * press);
                    g.TranslateTransform(0, -rise * up);
                    pen.Spot(new RectangleF(r.X, r.Y - rise * up, r.Width, r.Height), round, i == hover && !hoverBin && !hoverHide && !hoverEdit, 1, i);   // each card its own
                }
                Theme.Tile(g, r, i == hover ? Theme.CardHover : Theme.Card, pen != null ? round : S(12), s);
                if (look == CardShape.Pile) { PaintPile(g, it, r, i == hover, i); if (lifted != null) g.Restore(lifted); continue; }
                if (look == CardShape.Pic) PaintPic(g, it, r, i == hover, i);
                else if (it.Folder) PaintFolder(g, it, r, i == hover);
                else if (it.Gone) DocTile(g, it, r, i == hover);   // nothing left to preview
                else if (Unpack.IsArchive(path)) DocTile(g, it, r, i == hover);
                else if (it.Doc)
                {
                    if (thumbs.TryGetValue(path, out var prev)) { DrawThumb(g, prev, r); if (i != hover) TypePill(g, path, new Point(r.X + S(10), r.Bottom - S(30)), false); }   // the bar with its name takes that place
                    else
                    {
                        DocTile(g, it, r, i == hover);
                        if (Ask(path)) queue.Add(path);
                        if (pen != null && Asked(path) && Classifier.DocumentExt.Contains(Path.GetExtension(path) ?? "")) pen.Loading(r, S(15), .05f);
                    }
                }
                else if (thumbs.TryGetValue(path, out var bmp))
                {
                    DrawThumb(g, bmp, r);
                }
                else
                {
                    if (pen != null && !it.Audio && Asked(path)) pen.Loading(r, S(15), .06f);
                    else if (!it.Video || it.Audio) Icons.Glyph(g, Glyphs.Of(it.Audio ? Kind.Audio : it.Kind), fIcon, r, Theme.Dim);
                    if (!Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase) && Ask(path)) queue.Add(path);
                }
                if (it.Video && look != CardShape.Pic && !(it.Audio && (i == hover || picked.Contains(it.Path))))   // a song's badge leaves its corner to the tick
                {
                    // a small play badge in the middle, so clips stand apart from photos
                    int d = S(30);
                    // songs: in the corner, so the note (or cover) stays visible
                    var badge = it.Audio ? new Rectangle(r.X + S(8), r.Y + S(8), d, d) : new Rectangle(r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
                    Kit.Dot(g, Color.FromArgb(i == hover ? 210 : 150, 20, 20, 20), badge);
                    Kit.Stroke(g, badge, 999, Color.FromArgb(90, 255, 255, 255), Math.Max(1, s));
                    Icons.Glyph(g, "", fBadge, new Rectangle(badge.X + S(1), badge.Y, badge.Width, badge.Height), i == hover ? Theme.Accent : Color.White);
                }
                if (i == hover && !it.Folder)
                {
                    // its name, and under it where it went. A card without a picture has its words at the foot already (DocTile)
                    bool said = it.Status.Length > 0;
                    if (look != CardShape.Pic && !it.Gone && !Unpack.IsArchive(path) && (!it.Doc || thumbs.ContainsKey(path)))
                    {
                        var bar = new Rectangle(r.X, r.Bottom - S(said ? 40 : 24), r.Width, S(said ? 40 : 24));
                        Kit.Box(g, Color.FromArgb(200, 30, 30, 30), bar);
                        Ux.Text(g, Path.GetFileName(path), fSub, new Rectangle(bar.X + S(6), bar.Y + S(said ? 3 : 0), bar.Width - S(12), S(said ? 18 : 24)), Theme.OnPicture, Ux.L);
                        if (said) Ux.Text(g, it.Status, fSub, new Rectangle(bar.X + S(6), bar.Y + S(20), bar.Width - S(12), S(17)), Theme.Sub, Ux.L);
                    }
                    int a = (int)(255 * fade);
                    if (!it.Gone && !Choosing)
                    {
                        // the Recycle Bin button, fading in
                        var bin = Bin(r, i);
                        Chip(g, bin, hoverBin, "bin" + i);
                        Icons.Glyph(g, Glyphs.Recycle, fBin, bin, Color.FromArgb(a, hoverBin ? Theme.Red : Theme.OnPicture));   // red only with the mouse on it
                    }
                    if (it.Key.Length > 0)
                    {
                        // Hide: only the card goes
                        var hb = HideRect(r, it, i);
                        Chip(g, hb, hoverHide, "hide" + i);
                        Icons.Glyph(g, Glyphs.Hide, fBin, hb, Color.FromArgb(a, hoverHide ? Color.White : Theme.OnPicture));
                    }
                }
                PaintPencil(g, it, r, i, i == hover);
                PaintMarks(g, it, r, i == hover, pen != null ? (int)round : S(12), i);
                if (lifted != null) g.Restore(lifted);
            }
            if (GlassPen.Of(g) is GlassPen heads) heads.Soft = ends;
            PaintHeads(g);
            }
            if (marksW > 0) PaintDates(g);
            (pickBar ?? (pickBar = new PickBar(this))).Draw(g, PickBar.InSight(this), picked.Count, PickShown, fSub, s, pickHot, pickDown && pickHot && (MouseButtons & MouseButtons.Left) != 0);
            sc.DrawBar(g);
        }

        // a small round button lying on a picture: dark glass with a thin light rim, a little lighter with the mouse on it
        void Chip(Graphics g, Rectangle r, bool on, string link)
        {
            Kit.Dot(g, Color.FromArgb((int)(225 * fade), on ? 52 : 26, on ? 52 : 26, on ? 54 : 28), r);
            Kit.Stroke(g, new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1, r.Height - 1), r.Height / 2f, Color.FromArgb((int)((on ? 110 : 60) * fade), 255, 255, 255), Math.Max(1, s));
            Kit.Hover(g, r, r.Height / 2f, on, link);
        }

        void DrawThumb(Graphics g, Bitmap bmp, Rectangle r)
        {
            var inner = Rectangle.Inflate(r, -S(6), -S(6));
            float k = Math.Min(inner.Width / (float)bmp.Width, inner.Height / (float)bmp.Height);
            float w = bmp.Width * k, h = bmp.Height * k;
            if (GlassPen.Of(g) != null) { Kit.Image(g, bmp, new RectangleF(inner.X + (inner.Width - w) / 2, inner.Y + (inner.Height - h) / 2, w, h), S(8)); return; }
            g.DrawImage(bmp, inner.X + (inner.Width - w) / 2, inner.Y + (inner.Height - h) / 2, w, h);
        }

        // a file's colour, by what it is: archives amber, programs blue, PDFs red, sheets green and so on
        internal static Color TypeColour(string path)
        {
            string x = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            switch (x)
            {
                case ".pdf": return Color.FromArgb(232, 84, 76);
                case ".doc": case ".docx": case ".rtf": case ".odt": return Color.FromArgb(76, 140, 240);
                case ".xls": case ".xlsx": case ".csv": case ".ods": return Color.FromArgb(62, 186, 110);
                case ".ppt": case ".pptx": case ".odp": case ".key": return Color.FromArgb(240, 126, 60);
                case ".txt": case ".md": case ".log": case ".nfo": return Color.FromArgb(150, 160, 175);
                case ".torrent": return Color.FromArgb(64, 196, 170);
                case ".iso": case ".img": case ".vhd": case ".vhdx": return Color.FromArgb(150, 120, 230);
                case ".json": case ".xml": case ".html": case ".htm": case ".css": case ".py": case ".cs": case ".cpp": case ".c": case ".ts": case ".sh": return Color.FromArgb(120, 200, 90);
                case ".ttf": case ".otf": case ".woff": case ".woff2": return Color.FromArgb(220, 110, 170);
            }
            if (GalleryItem.IsProgram(path)) return Color.FromArgb(70, 160, 245);
            switch (Classifier.ByExtension(path))
            {
                case Kind.Archives: return Color.FromArgb(232, 170, 60);
                case Kind.Installers: return Color.FromArgb(70, 160, 245);
                case Kind.Documents: return Color.FromArgb(76, 140, 240);
                default: return Color.FromArgb(140, 146, 158);
            }
        }

        static string TypeGlyph(string path)
        {
            var k = Classifier.ByExtension(path);
            if (GalleryItem.IsProgram(path)) return Glyphs.Of(Kind.Installers);
            return k == Kind.Archives || k == Kind.Installers || k == Kind.Documents ? Glyphs.Of(k.Value) : Glyphs.Of(Kind.Other);
        }

        static string TypeText(string path)
        {
            string x = (Path.GetExtension(path) ?? "").TrimStart('.').ToUpperInvariant();
            if (x.Length == 0) return "FILE";
            return x.Length > 7 ? x.Substring(0, 6) + "…" : x;
        }

        // the extension in a small coloured pill: ZIP, PDF, EXE
        Rectangle TypePill(Graphics g, string path, Point at, bool centre)
        {
            string t = TypeText(path);
            int tw = Ux.Wide(t, fPill);
            var pill = new Rectangle(centre ? at.X - (tw + S(14)) / 2 : at.X, at.Y, tw + S(14), S(20));
            Theme.Fill(g, pill, TypeColour(path), S(10));
            Ux.Text(g, t, fPill, pill, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return pill;
        }

        // a file with no picture: a page with a folded corner in its type's colour, its icon, the extension and the name
        void DocTile(Graphics g, GalleryItem it, Rectangle r, bool hot)
        {
            if (Unpack.IsArchive(it.Path))
            {
                int side = S(70);
                Theme.DrawIcon(g, ArchiveIcon.Get(side), new Rectangle(r.X + (r.Width - side) / 2, r.Y + S(14), side, side), 1);
                Foot(g, it, r, hot, Path.GetFileName(it.Path));
                return;
            }
            Color c = TypeColour(it.Path), back = hot ? Theme.CardHover : Theme.Card;
            int pw = S(54), ph = S(66), fold = S(15);
            var page = new Rectangle(r.X + (r.Width - pw) / 2, r.Y + S(12), pw, ph);
            using (var gp = new GraphicsPath())
            {
                int rad = S(6);
                gp.AddLine(page.X + rad, page.Y, page.Right - fold, page.Y);
                gp.AddLine(page.Right - fold, page.Y, page.Right, page.Y + fold);
                gp.AddLine(page.Right, page.Y + fold, page.Right, page.Bottom - rad);
                gp.AddArc(page.Right - 2 * rad, page.Bottom - 2 * rad, 2 * rad, 2 * rad, 0, 90);
                gp.AddArc(page.X, page.Bottom - 2 * rad, 2 * rad, 2 * rad, 90, 90);
                gp.AddArc(page.X, page.Y, 2 * rad, 2 * rad, 180, 90);
                gp.CloseFigure();
                Kit.Shape(g, "page" + pw, gp, Theme.Mix(back, c, Theme.IsLight ? 0.14f : 0.22f));
                using (var pen = new Pen(Theme.Mix(back, c, 0.55f), Math.Max(1f, s))) Kit.Shape(g, "page edge" + pw, gp, pen.Color, pen);
            }
            using (var gp = new GraphicsPath())
            {
                gp.AddPolygon(new[] { new Point(page.Right - fold, page.Y), new Point(page.Right - fold, page.Y + fold), new Point(page.Right, page.Y + fold) });
                Kit.Shape(g, "page fold" + pw, gp, Theme.Mix(back, c, 0.6f));
            }
            Icons.Glyph(g, TypeGlyph(it.Path), fDoc, new Rectangle(page.X, page.Y + S(4), page.Width, page.Height - S(14)), Theme.Mix(c, Theme.IsLight ? Color.Black : Color.White, 0.12f));
            TypePill(g, it.Path, new Point(r.X + r.Width / 2, page.Bottom - S(12)), true);
            string name = Path.GetFileNameWithoutExtension(it.Path);
            Foot(g, it, r, hot, name.Length > 0 ? name : Path.GetFileName(it.Path));
        }

        // one line under a file without a picture: its name; with the mouse on it, where it went if it moved
        void Foot(Graphics g, GalleryItem it, Rectangle r, bool hot, string name) =>
            Ux.Text(g, hot && it.Status.Length > 0 ? it.Status : name, fSub, new Rectangle(r.X + S(8), r.Bottom - S(26), r.Width - S(16), S(20)), it.Gone ? Theme.Dim : hot ? Theme.Text : Theme.Sub, Ux.L | TextFormatFlags.HorizontalCenter);

        // the card under the mouse is drawn lifted and a little bigger: its buttons are asked where they are drawn.
        // The dip of a press is left out, so a click means what was aimed at.
        int liftAt = -1; float liftUp;
        Point At(int i, Point p)
        {
            if (i < 0 || i != liftAt || i != hover || i >= styles.Length || styles[i] == CardShape.Row || styles[i] == CardShape.Small) return p;
            var c = CellRect(i);
            float k = 1 + Grow(i) * liftUp, cx = c.X + c.Width / 2, cy = c.Y + c.Height / 2;
            return Point.Round(new PointF(cx + (p.X - cx) / k, cy + (p.Y - cy) / k + Rise_(i) * liftUp));
        }
        float Grow(int i) => styles[i] == CardShape.Card ? .04f : .015f;
        float Rise_(int i) => styles[i] == CardShape.Card ? S(5) : S(2);
        public Point LiftedForTest(int i, Point flat)
        {
            var c = CellRect(i);
            float k = 1 + Grow(i) * (i == liftAt ? liftUp : 0), dy = i == liftAt ? Rise_(i) * liftUp : 0, cx = c.X + c.Width / 2, cy = c.Y + c.Height / 2;
            return Point.Round(new PointF(cx + k * (flat.X - cx), cy + k * (flat.Y - dy - cy)));
        }
        public void MoveForTest(Point p) => OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, p.X, p.Y, 0));
        public void PressForTest(Point down, Point up)
        {
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, down.X, down.Y, 0));
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, up.X, up.Y, 0));
        }
        public void KeyForTest(Keys k) => OnKeyDown(new KeyEventArgs(k));

        // the lifted card keeps the mouse where it overhangs its place
        int Hit(Point p)
        {
            if (hover >= 0 && hover == liftAt && hover < items.Count && CellRect(hover).Contains(At(hover, p))) return hover;
            for (int i = 0; i < items.Count; i++) if (CellRect(i).Contains(p)) return i; return -1;
        }

        // only the small buttons get a hint, and it stays on its own tile: a sentence about the tile lay across its neighbours
        // (the page's own line says what a click does)
        void TileHint(int h)
        {
            if (h < 0 || items[h].Folder) { Hints.Set(tip, this, ""); return; }
            var cell = CellRect(h); var it = items[h];
            string say = hoverEdit ? "Edit" : hoverHide ? "Hide this card" : it.Gone ? (it.Status == "Missing" ? "Missing" : "Deleted") : hoverBin ? "Recycle Bin" : "";
            var at = hoverEdit ? EditRect(cell, it, h) : hoverHide ? HideRect(cell, it, h) : hoverBin ? Bin(cell, h) : new Rectangle(cell.X, cell.Y + S(4), cell.Width, S(4));
            Hints.Set(tip, this, say, at, (styles[h] == CardShape.Row || styles[h] == CardShape.Small) && (hoverEdit || hoverHide || hoverBin));   // buttons at the foot: above them
        }
        public string TileHintForTest => Hints.For(this) ?? "";

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) return;
            if (PickShown && downIdx == -1 && PickBounds(out var pickBtn).Contains(e.Location))
            {
                bool hot = pickBtn.Contains(e.Location);
                Cursor = hot ? Cursors.Hand : Cursors.Default;
                if (hot != pickHot || hover >= 0) { pickHot = hot; hover = -1; hoverBin = hoverHide = hoverEdit = false; TileHint(-1); Invalidate(); }
                return;
            }
            if (pickHot) { pickHot = false; Invalidate(); }
            int mark = downIdx == -1 ? MarkAt(e.Location) : -1;
            if (mark != markHot) { markHot = mark; Cursor = mark >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            if (mark >= 0) { if (hover >= 0) { hover = -1; hoverBin = hoverHide = hoverEdit = false; TileHint(-1); } return; }
            if (e.Button == MouseButtons.Left && downIdx >= 0 && !downHide &&
                (Math.Abs(e.X - downAt.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - downAt.Y) > SystemInformation.DragSize.Height))
            {
                if (downIdx >= items.Count) { downIdx = -1; return; }
                string f = items[downIdx].Path; downIdx = -1;
                var one = items.FirstOrDefault(x => x.Path == f);
                if (one != null && Paths.Exists(f) && !Choosing) DragPicked(one);
                return;
            }
            int h = Hit(e.Location);
            bool hb = h >= 0 && !Choosing && !items[h].Gone && !items[h].Folder && Bin(CellRect(h), h).Contains(At(h, e.Location));
            bool hh = h >= 0 && items[h].Key.Length > 0 && HideRect(CellRect(h), items[h], h).Contains(At(h, e.Location));
            bool he = h >= 0 && EditRect(CellRect(h), items[h], h).Contains(At(h, e.Location));
            bool moved = h != hover;
            if (moved)
            {
                hover = h; fade = 0; if (h >= 0) fadeT.Start(); else fadeT.Stop();
                Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            if (hb != hoverBin || hh != hoverHide || he != hoverEdit || moved) { hoverBin = hb; hoverHide = hh; hoverEdit = he; TileHint(h); Invalidate(); }
        }
        Rectangle Bin(Rectangle cell, int i) => styles[i] == CardShape.Pic && cell.Width < S(76) ? new Rectangle(cell.Right - S(3) - S(26), cell.Y + S(8), S(26), S(26)) : styles[i] == CardShape.Small ? new Rectangle(cell.Right - S(8) - S(26), cell.Y + (cell.Height - S(26)) / 2, S(26), S(26)) : styles[i] == CardShape.Row ? new Rectangle(cell.Right - S(8) - S(26), view == RowView.Tiles ? cell.Bottom - S(8) - S(26) : cell.Y + (cell.Height - S(26)) / 2, S(26), S(26)) : new Rectangle(cell.Right - S(8) - S(26), cell.Y + S(8), S(26), S(26));   // as far from the top as from the side
        // left of the bin; where the bin would be on a card whose file is gone
        Rectangle HideRect(Rectangle cell, GalleryItem it, int i)
        {
            var b = Bin(cell, i);
            if (it.Gone) return b;
            if (styles[i] == CardShape.Pic && cell.Width < S(112)) b.Y += S(30);   // a narrow picture: under the bin, clear of the tick
            else b.X -= S(6) + S(26);
            return b;
        }
        // left of the bin (and Hide), on pictures the editor can open; none where it would touch the tick
        Rectangle EditRect(Rectangle cell, GalleryItem it, int i)
        {
            if (Edit == null || Choosing || it.Folder || it.Gone || it.Video || it.Doc || !QuickLookView.MayEdit(it.Path)) return Rectangle.Empty;
            var r = it.Key.Length > 0 ? HideRect(cell, it, i) : Bin(cell, i);
            r.X -= S(6) + S(26);
            var t = TickRect(cell, i);
            return r.X < t.Right + S(4) && r.Y < t.Bottom ? Rectangle.Empty : r;
        }
        public Rectangle EditRectForTest(int i) => EditRect(CellRect(i), items[i], i);
        void PaintPencil(Graphics g, GalleryItem it, Rectangle cell, int i, bool hot)
        {
            if (!hot && !(keyboard && Focused && Same(it.Path, atPath))) return;
            var r = EditRect(cell, it, i);
            if (r.IsEmpty) return;
            float was = fade; if (!hot) fade = 1;
            bool on = hot && hoverEdit;
            Chip(g, r, on, "edit" + i);
            Icons.Glyph(g, Glyphs.Edit, fBin, r, Color.FromArgb((int)(255 * fade), on ? Color.White : Theme.OnPicture));
            fade = was;
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); hover = -1; markHot = -1; hoverBin = hoverHide = hoverEdit = false; fadeT.Stop(); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (sc.MouseDown(e)) return;
            Focus(); settlePicked = null;
            pickDown = PickShown && PickBounds(out _).Contains(e.Location);
            if (pickDown) Invalidate();
            if (pickDown) { downIdx = -1; return; }
            int mark = MarkAt(e.Location); markDown = mark >= 0;
            if (markDown) { downIdx = -1; if (e.Button == MouseButtons.Left) sc.GlideTo(marks[mark].to); return; }
            downIdx = Hit(e.Location); downHide = false;
            if (downIdx >= 0 && items[downIdx].Key.Length > 0 && HideRect(CellRect(downIdx), items[downIdx], downIdx).Contains(At(downIdx, e.Location))) downHide = true;
            else if (downIdx >= 0 && !Choosing && !items[downIdx].Gone && !items[downIdx].Folder && Bin(CellRect(downIdx), downIdx).Contains(At(downIdx, e.Location))) downIdx = -2 - downIdx;
            downEdit = downIdx >= 0 && !downHide && EditRect(CellRect(downIdx), items[downIdx], downIdx).Contains(At(downIdx, e.Location));   // a press that moves still drags the file
            downAt = e.Location;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int was = downIdx; downIdx = -1;
            if (sc.MouseUp(e)) return;
            if (pickDown)
            {
                pickDown = false; Invalidate();
                if (e.Button == MouseButtons.Left && PickShown) { PickBounds(out var button); if (button.Contains(e.Location)) { pickHot = false; ClearPicked(); } }
                return;
            }
            if (markDown) { markDown = false; return; }
            int h = Hit(e.Location);
            if (h < 0) { if (e.Button == MouseButtons.Left && ModifierKeys == Keys.None) ClearPicked(); else if (e.Button == MouseButtons.Right) Menu?.Invoke(null); return; }
            if (e.Button == MouseButtons.Right) { RightOn(h); Menu?.Invoke(items[h]); return; }
            if (e.Button != MouseButtons.Left) return;
            if (was == h && downHide && items[h].Key.Length > 0 && HideRect(CellRect(h), items[h], h).Contains(At(h, e.Location))) { downHide = false; Hide?.Invoke(items[h]); return; }
            if (was == -2 - h && Bin(CellRect(h), h).Contains(At(h, e.Location))) { Recycle?.Invoke(items[h].Path); return; }
            if (was == h && downEdit && ModifierKeys == Keys.None) { downEdit = false; if (EditRect(CellRect(h), items[h], h).Contains(At(h, e.Location))) Edit?.Invoke(items[h].Path); return; }
            if (h == was && !items[h].Gone && !PickClick(h, At(h, e.Location))) Open?.Invoke(items[h].Path);
        }
        public void WheelFrom(int delta) => OnMouseWheel(new HandledMouseEventArgs(MouseButtons.None, 0, 1, 1, delta));
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); settlePicked = null; sc.Wheel(e.Delta, Wall ? S(150) : Cards ? Cell * 1.2f : S(150)); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); sc.Fit(); Invalidate(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { closed = true; queue.CompleteAdding(); sc.Dispose(); tip.Dispose(); fadeT.Dispose(); reshape.Dispose(); fBadge.Dispose(); fDoc.Dispose(); fPill.Dispose(); fSub.Dispose(); fIcon.Dispose(); fBin.Dispose(); foreach (var p in thumbs.Keys.ToList()) if (thumbs.TryRemove(p, out var b)) b.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------- Stats: the numbers the page shows
    class StatsData
    {
        public int Week, Month, Total, Undone;
        public bool Failed;   // the count broke: say so instead of "Counting…" for ever
        public List<DriveLine> Drives = new List<DriveLine>();   // the drive tiles under the folders (click for the drive's page)
        public List<(string label, long value, string text)> Space = new List<(string, long, string)>();
        public List<(string label, long value, string text)> Weeks = new List<(string, long, string)>();
        public List<(string label, long value, string text)> Sites = new List<(string, long, string)>();
        public List<(string label, long value, string text)> Types = new List<(string, long, string)>();
        public List<(string label, long value, string text)> Downloaded = new List<(string, long, string)>();   // from the Downloads page; empty when it's off or unused
    }
}
