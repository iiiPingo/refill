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
        public bool Linked;       // from a linked folder (Settings > Gallery & Player): browse only, Refill never moves, renames or deletes it
        public bool Doc, Dl;   // Doc = any other file (drawn as a type tile, or the shell's own preview); Dl = from the Downloads page (browse only)
        public long Size;
        public string From = "";   // the torrent / gallery / unpacked folder it came in, if any
        public string Key = "";    // Downloads chip only: what Hide remembers ("dl:" + a download's id, or a landed file's key)
        public string Status = ""; // Downloads chip only: "Moved to Music", "Deleted", or "" where it landed
        public bool Gone;          // the file is gone: the card stays (greyed, "Deleted") until he hides it
        public DateTime When;
        public static bool IsPicture(string path) { string x = System.IO.Path.GetExtension(path) ?? ""; return Classifier.ImageExt.Contains(x) || Classifier.LogoExt.Contains(x); }
        // files a click would run: the Gallery shows them in their folder instead
        public static bool IsProgram(string path) => new[] { ".exe", ".msi", ".msix", ".appx", ".bat", ".cmd", ".com", ".scr", ".ps1", ".vbs", ".js", ".jar", ".lnk", ".reg" }.Contains((System.IO.Path.GetExtension(path) ?? "").ToLowerInvariant());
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
        readonly ConcurrentDictionary<string, (int tries, DateTime at)> failed = new ConcurrentDictionary<string, (int, DateTime)>(StringComparer.OrdinalIgnoreCase);
        bool Asked(string p) => !failed.TryGetValue(p, out var f) || f.at == DateTime.MaxValue;   // on its way
        bool Ask(string p)
        {
            if (failed.TryGetValue(p, out var f))
            {
                if (f.tries >= 3 || DateTime.UtcNow < f.at) return false;
                failed[p] = (f.tries, DateTime.MaxValue);   // queued again once: every repaint until the loader gets to it would queue it again (and load it again)
                asked.Remove(p);
            }
            return asked.Add(p);
        }
        readonly BlockingCollection<string> queue = new BlockingCollection<string>();
        readonly SmoothScroller sc;
        readonly Font fSub, fIcon;
        readonly ToolTip tip = new ToolTip();
        int hover = -1; Point downAt; int downIdx = -1; bool hoverBin, hoverHide, downHide;
        float fade; readonly System.Windows.Forms.Timer fadeT = new System.Windows.Forms.Timer { Interval = 15 };   // the bin button fades in on hover
        readonly Font fBin, fBadge, fDoc, fPill;
        public string Empty = "No images sorted yet.";

        public GalleryView(float scale) : base(scale)
        {
            fSub = Theme.Ui(8.5f); fIcon = Theme.SymbolFont(20f); fBin = Theme.SymbolFont(10f); fBadge = Theme.SymbolFont(9f); fDoc = Theme.SymbolFont(18f); fPill = Theme.UiSemi(7.5f);
            sc = new SmoothScroller(this, () => ContentHeight - Height) { S = v => S(v) };
            SetStyle(ControlStyles.Selectable, true); TabStop = true;
            fadeT.Tick += (o, e) => { fade = Math.Min(1f, fade + 0.12f); if (fade >= 1f) fadeT.Stop(); if (hover >= 0) Invalidate(CellRect(hover)); };
            var t = new Thread(Loader) { IsBackground = true, Name = "Refill thumbnails", Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);   // the shell's video thumbnails want an STA thread (WIC is fine with it too)
            t.Start();
        }

        int Cell => S(TileSize);

        public void SetItems(IEnumerable<GalleryItem> list)
        {
            items = list.ToList(); hover = Math.Min(hover, items.Count - 1);
            downIdx = -1;   // the list changed under a press: a drag must not pick a tile by its old place
            // previews of files no longer shown go once there are many (a big library would keep every one otherwise)
            if (thumbs.Count > 400)
            {
                var shown = new HashSet<string>(items.Select(x => x.Path).Concat(items.Where(x => x.Peek != null).SelectMany(x => x.Peek)), StringComparer.OrdinalIgnoreCase);
                foreach (var k in thumbs.Keys.Where(k => !shown.Contains(k)).ToList())
                    if (thumbs.TryRemove(k, out var b)) { b.Dispose(); lock (asked) asked.Remove(k); }
            }
            KeepPicks(); Relayout();
            sc.Fit(); Invalidate();
        }
        public int Count => items.Count;

        void Loader()
        {
            foreach (var p in queue.GetConsumingEnumerable())
            {
                if (thumbs.ContainsKey(p)) continue;   // already has its preview: a second one would replace it without freeing it
                try
                {
                    int max = S(Math.Max(116, loadedFor - 12)) + S(4);
                    // pictures through WIC; videos, songs (cover art) and other files (a PDF's first page...) through the shell, real previews only
                    // the same source as every list's previews, so a file looks the same on every page
                    var b = Mono && GalleryItem.IsPicture(p) ? GdiThumb(p, max)   // the Linux test render: WIC and the shell aren't there
                        : RowThumbs.KindOf(p) != null ? RowThumbs.LoadAny(p, max)
                        : Mono ? null : GalleryItem.IsPicture(p) ? ImageProbe.Thumb(p, max) : VideoProbe.Thumb(p, max);   // a type the lists show as a tile (a design file, a 3D model): Windows may still have a preview
                    if (b != null) { thumbs[p] = b; failed.TryRemove(p, out _); }
                    else
                    {
                        int tries = failed.TryGetValue(p, out var f) ? f.tries + 1 : 1;
                        failed[p] = (tries, DateTime.UtcNow.AddSeconds(15));
                        if (tries < 3) System.Threading.Tasks.Task.Delay(16000).ContinueWith(_ => { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Invalidate); } catch (Exception hid) { Log.Hidden(hid); } });
                    }
                    if (IsHandleCreated) BeginInvoke((Action)(() => { if (natural) Relayout(); Invalidate(); }));
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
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
            for (int i = 0; i < items.Count; i++)
            {
                var r = CellRect(i);
                if (r.Width <= 0 || r.Bottom < -S(20) || r.Top > Height + S(20)) continue;
                var it = items[i];
                string path = it.Path;
                // on the glass a card grows a little, lifts and gets a soft shadow under the mouse, and the light rests on it
                var pen = GlassPen.Of(g);
                GraphicsState lifted = null;
                if (pen != null)
                {
                    float up = pen.Glide(2000 + i, i == hover ? 1 : 0, 16, .55f), press = pen.Glide(1000000 + i, i == hover && pen.Held ? 1 : 0, 30, .4f);
                    if (up > .01f) pen.Shadow(r, S(15), S(7) * up, S(9), .32f * up);
                    lifted = KitFeel.ScaleAbout(g, r, 1 + .04 * up - .08 * press);
                    g.TranslateTransform(0, -S(5) * up);
                    pen.Spot(new RectangleF(r.X, r.Y - S(5) * up, r.Width, r.Height), S(15), i == hover && !hoverBin && !hoverHide);
                }
                Theme.Tile(g, r, i == hover ? Theme.CardHover : Theme.Card, pen != null ? S(15) : S(12), s);
                if (it.Folder) PaintFolder(g, it, r, i == hover);
                else if (it.Gone) DocTile(g, it, r, false);   // nothing left to preview
                else if (it.Doc)
                {
                    if (thumbs.TryGetValue(path, out var prev)) { DrawThumb(g, prev, r); TypePill(g, path, new Point(r.X + S(10), r.Bottom - S(30)), false); }
                    else
                    {
                        DocTile(g, it, r, i == hover);
                        if (Ask(path)) queue.Add(path);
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
                if (it.Video)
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
                    var bar = new Rectangle(r.X, r.Bottom - S(24), r.Width, S(24));
                    Kit.Box(g, Color.FromArgb(200, 30, 30, 30), bar);
                    Ux.Text(g, it.Status.Length > 0 ? it.Status : Path.GetFileName(path), fSub, Rectangle.Inflate(bar, -S(6), 0), Theme.OnPicture, Ux.L);
                    int a = (int)(255 * fade);
                    if (!it.Gone && !it.Linked)   // a linked folder's file has no bin: Refill only looks at those files
                    {
                        // the Recycle Bin button, fading in
                        var bin = Bin(r);
                        Color back = hoverBin ? Color.FromArgb(a, 196, 64, 64) : Color.FromArgb((int)(220 * fade), 30, 30, 30);
                        Kit.Dot(g, back, bin);
                        Icons.Glyph(g, Glyphs.Recycle, fBin, bin, Color.FromArgb(a, hoverBin ? Color.White : Theme.OnPicture));
                    }
                    if (it.Key.Length > 0)
                    {
                        // Hide: only the card goes
                        var hb = HideRect(r, it);
                        Color back = hoverHide ? Color.FromArgb(a, Theme.Accent) : Color.FromArgb((int)(220 * fade), 30, 30, 30);
                        Kit.Dot(g, back, hb);
                        Icons.Glyph(g, Glyphs.Hide, fBin, hb, Color.FromArgb(a, hoverHide ? Color.White : Theme.OnPicture));
                    }
                }
                else if (it.Status.Length > 0)
                {
                    // "Moved to Music" / "Deleted" stays on the card, small, at the bottom
                    var bar = new Rectangle(r.X, r.Bottom - S(20), r.Width, S(20));
                    Kit.Box(g, Color.FromArgb(it.Gone ? 220 : 170, 30, 30, 30), bar);
                    Ux.Text(g, it.Status, fPill, Rectangle.Inflate(bar, -S(6), 0), it.Gone ? Theme.Dim : Theme.OnPicture, Ux.L);
                }
                PaintMarks(g, it, r, i == hover, pen != null ? S(15) : S(12));
                if (lifted != null) g.Restore(lifted);
            }
            PaintHeads(g);
            sc.DrawBar(g);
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
            int tw = TextRenderer.MeasureText(t, fPill, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            var pill = new Rectangle(centre ? at.X - (tw + S(14)) / 2 : at.X, at.Y, tw + S(14), S(20));
            Theme.Fill(g, pill, TypeColour(path), S(10));
            Ux.Text(g, t, fPill, pill, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return pill;
        }

        // a file with no picture: a page with a folded corner in its type's colour, its icon, the extension and the name
        void DocTile(Graphics g, GalleryItem it, Rectangle r, bool hot)
        {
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
            if (!hot)   // the hover bar shows the name anyway
            {
                string name = Path.GetFileNameWithoutExtension(it.Path);
                Ux.Text(g, name.Length > 0 ? name : Path.GetFileName(it.Path), fSub, new Rectangle(r.X + S(8), r.Bottom - S(26), r.Width - S(16), S(20)), Theme.Sub, Ux.L | TextFormatFlags.HorizontalCenter);
            }
        }

        int Hit(Point p) { for (int i = 0; i < items.Count; i++) if (CellRect(i).Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) return;
            if (e.Button == MouseButtons.Left && downIdx >= 0 && !downHide &&
                (Math.Abs(e.X - downAt.X) > SystemInformation.DragSize.Width || Math.Abs(e.Y - downAt.Y) > SystemInformation.DragSize.Height))
            {
                if (downIdx >= items.Count) { downIdx = -1; return; }
                string f = items[downIdx].Path; downIdx = -1;
                var one = items.FirstOrDefault(x => x.Path == f);
                if (one != null && Paths.Exists(f)) DragPicked(one);
                return;
            }
            int h = Hit(e.Location);
            bool hb = h >= 0 && !items[h].Gone && !items[h].Linked && Bin(CellRect(h)).Contains(e.Location);
            bool hh = h >= 0 && items[h].Key.Length > 0 && HideRect(CellRect(h), items[h]).Contains(e.Location);
            bool moved = h != hover;
            if (moved)
            {
                hover = h; fade = 0; if (h >= 0) fadeT.Start(); else fadeT.Stop();
                Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            if (hb != hoverBin || hh != hoverHide || moved) { hoverBin = hb; hoverHide = hh; Hints.Set(tip, this, h < 0 || items[h].Folder ? "" : hh ? "Hide this card (the file stays where it is)" : items[h].Gone ? "Deleted. Hide its card, or right-click" : hb ? "Send to the Recycle Bin" : (items[h].Video ? "Click to play" : items[h].Doc && GalleryItem.IsProgram(items[h].Path) ? "Click to show it in its folder" : "Click to open") + ", right-click for more, drag into Discord or a folder", h < 0 ? (Rectangle?)null : CellRect(h)); Invalidate(); }
        }
        Rectangle Bin(Rectangle cell) => new Rectangle(cell.Right - S(34), cell.Y + S(6), S(28), S(28));
        // left of the bin; where the bin would be on a card whose file is gone
        Rectangle HideRect(Rectangle cell, GalleryItem it) => it.Gone ? Bin(cell) : new Rectangle(cell.Right - S(66), cell.Y + S(6), S(28), S(28));
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); hover = -1; hoverBin = hoverHide = false; fadeT.Stop(); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (sc.MouseDown(e)) return;
            Focus();
            downIdx = Hit(e.Location); downHide = false;
            if (downIdx >= 0 && items[downIdx].Key.Length > 0 && HideRect(CellRect(downIdx), items[downIdx]).Contains(e.Location)) downHide = true;
            else if (downIdx >= 0 && !items[downIdx].Gone && !items[downIdx].Linked && Bin(CellRect(downIdx)).Contains(e.Location)) downIdx = -2 - downIdx;
            downAt = e.Location;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int was = downIdx; downIdx = -1;
            if (sc.MouseUp(e)) return;
            int h = Hit(e.Location);
            if (h < 0) { if (e.Button == MouseButtons.Left && ModifierKeys == Keys.None) ClearPicked(); else if (e.Button == MouseButtons.Right) Menu?.Invoke(null); return; }
            if (e.Button == MouseButtons.Right) { RightOn(h); Menu?.Invoke(items[h]); return; }
            if (e.Button != MouseButtons.Left) return;
            if (was == h && downHide && items[h].Key.Length > 0 && HideRect(CellRect(h), items[h]).Contains(e.Location)) { downHide = false; Hide?.Invoke(items[h]); return; }
            if (was == -2 - h && Bin(CellRect(h)).Contains(e.Location)) { Recycle?.Invoke(items[h].Path); return; }
            if (h == was && !items[h].Gone && !PickClick(h, e.Location)) Open?.Invoke(items[h].Path);
        }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); sc.Wheel(e.Delta, Cell * 1.2f); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); sc.CaptureLost(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); sc.Fit(); Invalidate(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { queue.CompleteAdding(); sc.Dispose(); tip.Dispose(); fadeT.Dispose(); fBadge.Dispose(); fDoc.Dispose(); fPill.Dispose(); fSub.Dispose(); fIcon.Dispose(); fBin.Dispose(); foreach (var b in thumbs.Values) b.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------- Stats: numbers and simple bars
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

    class StatsView : MbControl, IPictured
    {
        StatsData d;
        public event Action<string> DriveClicked;
        bool more;                                // the rest of the folders and the charts
        Rectangle moreRect;
        readonly List<(Rectangle r, string root)> driveRects = new List<(Rectangle, string)>();
        int hot = -2;                             // -1 = More, else a drive
        public bool MoreForTest { get => more; set { more = value; Invalidate(); } }
        public const int TopFolders = 4;
        readonly SmoothScroller sc;
        readonly Font fBig, fSub, fH2, fBody;
        int contentH;

        public StatsView(float scale) : base(scale)
        {
            fBig = Theme.UiTitle(20f); fSub = Theme.Ui(8.75f); fH2 = Theme.UiSemi(10.5f); fBody = Theme.Ui(9.5f);
            sc = new SmoothScroller(this, () => contentH - Height) { S = v => S(v) };
        }

        public void SetData(StatsData data) { d = data; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            if (d == null || d.Failed) { Ux.Text(g, d == null ? "Counting…" : "Couldn't count your files. Open this page again to retry.", fSub, new Rectangle(0, 0, Width, S(30)), Theme.Dim, Ux.L); return; }
            int w = Width - S(14), y = -sc.Value;

            // three numbers
            var nums = new[] { (d.Week.ToString(), "sorted this week"), (d.Month.ToString(), "this month"), (d.Total.ToString(), "all time" + (d.Undone > 0 ? " (" + d.Undone + " undone)" : "")) };
            int cw = (w - 2 * S(10)) / 3;
            for (int i = 0; i < 3; i++)
            {
                var r = new Rectangle(i * (cw + S(10)), y, cw, S(78));
                Theme.Tile(g, r, Theme.Card, S(14), s);
                Ux.Text(g, nums[i].Item1, fBig, new Rectangle(r.X + S(16), r.Y + S(8), r.Width - S(20), S(38)), Theme.AccentText, Ux.L);
                Ux.Text(g, nums[i].Item2, fSub, new Rectangle(r.X + S(16), r.Y + S(46), r.Width - S(20), S(20)), Theme.Sub, Ux.L);
            }
            y += S(98);
            y = Bars(g, "Space in each folder", d.Space.Take(TopFolders).ToList(), y, w, "Nothing sorted yet.");
            driveRects.Clear();
            y = Drives(g, y - S(6), w);
            moreRect = new Rectangle(0, y, S(120), S(32));
            Theme.Tile(g, moreRect, hot == -1 ? Theme.CardHover : Theme.Card, S(16), s);
            Ux.Text(g, more ? "Less" : "More", fBody, moreRect, Theme.Text, Ux.C);
            y += S(52);
            if (more)
            {
                if (d.Space.Count > TopFolders) y = Bars(g, "Other folders", d.Space.Skip(TopFolders).ToList(), y, w, "");
                y = Bars(g, "Sorted per week (last 8 weeks)", d.Weeks, y, w, "Nothing sorted yet.");
                if (d.Downloaded.Count > 0) y = Bars(g, "Downloaded with Refill", d.Downloaded, y, w, "");
                y = Bars(g, "What you download most", d.Types, y, w, "Nothing sorted yet.");
                y = Bars(g, "Top websites", d.Sites, y, w, "No website info yet (it comes from the download mark).");
            }
            contentH = y + sc.Value;
            sc.DrawBar(g);
        }

        // each drive: used, free and total, and what the used part is spent on (from its last look)
        int Drives(Graphics g, int y, int w)
        {
            if (d.Drives.Count == 0) return y;
            Ux.Text(g, "Your drives", fH2, new Rectangle(0, y, w, S(26)), Theme.Text, Ux.L);
            y += S(32);
            for (int i = 0; i < d.Drives.Count; i++)
            {
                var line = d.Drives[i];
                var r = new Rectangle(0, y, w, S(line.Second.Length > 0 ? 108 : 90));
                Theme.Tile(g, r, hot == i ? Theme.CardHover : Theme.Card, S(14), s);
                int x = r.X + S(16), tw = r.Width - S(32);
                Ux.Text(g, line.Name, fH2, new Rectangle(x, r.Y + S(8), tw, S(22)), Theme.Text, Ux.L);
                Ux.Text(g, line.Space, fSub, new Rectangle(x, r.Y + S(8), tw, S(22)), Theme.Sub, Ux.R);
                var track = new Rectangle(x, r.Y + S(38), tw, S(10));
                Theme.Well(g, track, S(5), s);
                if (line.Used > 0) Theme.AccentFill(g, new Rectangle(track.X, track.Y, Math.Max(S(10), (int)(tw * Math.Min(1, line.Used))), track.Height), S(5));
                Ux.Text(g, line.First, fSub, new Rectangle(x, r.Y + S(56), tw, S(18)), Theme.Sub, Ux.L);
                if (line.Second.Length > 0) Ux.Text(g, line.Second, fSub, new Rectangle(x, r.Y + S(74), tw, S(18)), Theme.Sub, Ux.L);
                Ux.Text(g, line.Looked, fSub, new Rectangle(x, r.Bottom - S(22), tw, S(18)), Theme.Dim, Ux.R);
                driveRects.Add((r, line.Root));
                y = r.Bottom + S(10);
            }
            return y + S(8);
        }

        public void ClickDriveForTest(string root) => DriveClicked?.Invoke(root);

        int Bars(Graphics g, string title, List<(string label, long value, string text)> rows, int y, int w, string empty)
        {
            Ux.Text(g, title, fH2, new Rectangle(0, y, w, S(26)), Theme.Text, Ux.L);
            y += S(32);
            if (rows.Count == 0) { Ux.Text(g, empty, fSub, new Rectangle(0, y, w, S(22)), Theme.Dim, Ux.L); return y + S(40); }
            long max = Math.Max(1, rows.Max(r => r.value));
            int labelW = S(150), textW = S(90), barW = w - labelW - textW - S(16);
            foreach (var (label, value, text) in rows)
            {
                Ux.Text(g, label, fBody, new Rectangle(0, y, labelW, S(24)), Theme.Sub, Ux.L);
                var track = new Rectangle(labelW, y + S(7), barW, S(10));
                Theme.Well(g, track, S(5), s);
                int bw = (int)(barW * (double)value / max);
                if (value > 0) Theme.AccentFill(g, new Rectangle(track.X, track.Y, Math.Max(S(10), bw), track.Height), S(5));
                Ux.Text(g, text, fBody, new Rectangle(labelW + barW + S(12), y, textW, S(24)), Theme.Text, Ux.R);
                y += S(30);
            }
            return y + S(18);
        }

        int Over(Point p)
        {
            if (d == null) return -2;
            if (moreRect.Contains(p)) return -1;
            int i = driveRects.FindIndex(x => x.r.Contains(p));
            return i >= 0 ? i : -2;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (sc.MouseMove(e)) return;
            int h = Over(e.Location);
            if (h == hot) return;
            hot = h; Cursor = h == -2 ? Cursors.Default : Cursors.Hand; Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); sc.MouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (sc.MouseUp(e) || e.Button != MouseButtons.Left) return;
            int h = Over(e.Location);
            if (h == -1) { more = !more; sc.Fit(); Invalidate(); }
            else if (h >= 0 && h < driveRects.Count) DriveClicked?.Invoke(driveRects[h].root);
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); sc.Leave(); if (hot != -2) { hot = -2; Invalidate(); } }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); sc.Wheel(e.Delta, S(90)); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); sc.Fit(); }
        protected override void Dispose(bool disposing) { if (disposing) sc.Dispose(); base.Dispose(disposing); }
    }
}
