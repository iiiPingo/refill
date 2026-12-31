using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Refill
{
    // What a file without a picture of its own looks like, in every card and row of the Gallery: a PDF or document as its first page in
    // that page's own shape, text as its first lines, a program as its own icon, an archive as a box with a zipper (and a picture from
    // inside sticking out), anything else as a drawn sheet of paper. A small tag on it says the type. The previews come from RowThumbs,
    // which makes them on its own threads; until one is there the paper is shown.
    static class FileArt
    {
        // as big as fits in area. least: how high the tag is at least (0: none). redraw is called on any thread when the real preview is ready
        public static void Draw(Graphics g, RectangleF area, string path, Action redraw, float least, bool dim = false)
        {
            int w = (int)area.Width, h = (int)area.Height;
            if (w < 8 || h < 8) return;
            string look = Look(path);
            var src = dim ? null : RowThumbs.Get(path, -h, redraw, true);
            string tag = least > 0 ? Tag(path) : "";
            string key = "art " + look + w + "x" + h + "|" + tag + "|" + least + (dim ? "d" : "") + (Theme.IsLight ? "l" : "") + "|" + TypeColour(path).ToArgb() + "|" + (src == null ? "" : RuntimeHelpers.GetHashCode(src) + path);
            var b = FolderArt.Kept(key, () =>
            {
                var made = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var q = Graphics.FromImage(made)) { FolderArt.Fine(q); Compose(q, look, src, w, h, tag, Math.Max(least, h * .17f), TypeColour(path)); }
                return dim ? Faded(made) : made;
            });
            Kit.Image(g, b, new RectangleF((float)Math.Round(area.X), (float)Math.Round(area.Y), w, h));
        }

        static Bitmap Faded(Bitmap b)
        {
            using (b)
            {
                var c = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(c)) using (var a = new ImageAttributes()) { a.SetColorMatrix(new ColorMatrix { Matrix33 = .45f }); g.DrawImage(b, new Rectangle(0, 0, b.Width, b.Height), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, a); }
                return c;
            }
        }

        // ------------------------------------------------------------ what it is
        static readonly HashSet<string> words = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".log", ".nfo", ".ini", ".cfg", ".srt", ".csv", ".tsv", ".json", ".xml", ".html", ".htm", ".css", ".js", ".ts", ".py", ".cs", ".c", ".cpp", ".h", ".java", ".sql", ".sh", ".ps1", ".bat", ".go", ".rs", ".php", ".kt", ".lua", ".yml", ".yaml", ".toml" };
        static string Ext(string path) { try { return (Path.GetExtension(path) ?? "").ToLowerInvariant(); } catch { return ""; } }
        static bool Office(string x) => x == ".docx" || x == ".xlsx" || x == ".pptx" || x == ".docm" || x == ".xlsm" || x == ".pptm";
        static string Look(string path)
        {
            string x = Ext(path);
            return x == ".exe" || x == ".msi" ? "app" : Unpack.IsArchive(path) ? "zip" : words.Contains(x) ? "text" : "page";
        }
        internal static string Tag(string path)
        {
            string x = Ext(path).TrimStart('.').ToUpperInvariant();
            return x.Length > 8 ? x.Substring(0, 7) + "…" : x;
        }
        static Color TypeColour(string path)
        {
            string x = Ext(path);
            if (x == ".exe" || x == ".msi") return Kit.Rgb(0x3683CE);
            if (Unpack.IsArchive(path)) return Kit.Rgb(0x8F7118);
            if (x == ".pdf") return Kit.Rgb(0xCB3F3A);
            if (Classifier.AudioExt.Contains(x)) return Kit.Rgb(0x7058D6);
            return Theme.Mix(GalleryView.TypeColour(path), Color.Black, x == ".md" || x == ".txt" || x == ".log" || x == ".nfo" ? .28f : .18f);
        }

        // ------------------------------------------------------------ its real preview, on RowThumbs' threads. Never called for one kept online only
        internal static Bitmap Source(string path, int max)
        {
            string x = Ext(path);
            if (x == ".exe") return Icon_(path, max);
            if (x == ".msi") return MsiIcon.Get(path, max);
            if (Unpack.IsArchive(path)) return x == ".zip" ? ZipPeek.Picture(path) : null;
            if (words.Contains(x)) return Lines(path, max);
            return RowThumbs.Real(path, max) ?? (Office(x) ? ZipPeek.Entry(path, "docProps/thumbnail.jpeg") : null);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[] ids, uint n, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        internal static Bitmap Icon_(string path, int px)
        {
            px = Math.Max(16, Math.Min(256, px));
            var h = new IntPtr[1];
            uint n = PrivateExtractIcons(path, 0, px, px, h, new uint[1], 1, 0);
            if (n == 0 || n == uint.MaxValue || h[0] == IntPtr.Zero) return null;
            try { using (var i = Icon.FromHandle(h[0])) return i.ToBitmap(); } finally { DestroyIcon(h[0]); }
        }

        // the first lines of a text file on a dark sheet, headings in orange
        static Bitmap Lines(string path, int max)
        {
            string text = Start(path);
            if (string.IsNullOrWhiteSpace(text)) return null;
            int h = Math.Max(120, max * 2), w = (int)(h * .75f); float u = w / 176f;
            var b = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(b)) using (var plain = new Font(AppFonts.Medium ?? SystemFonts.MessageBoxFont.FontFamily, 16 * u, GraphicsUnit.Pixel))
            {
                g.Clear(Kit.Rgb(0x1B212C));
                float y = 16 * u; bool md = Ext(path) == ".md";
                foreach (var raw in text.Split('\n'))
                {
                    if (y > h) break;
                    string l = raw.TrimEnd().Replace("\t", "  ");
                    if (l.Trim().Length == 0) { if (y > 20 * u) y += 8 * u; continue; }
                    if (l.Length > 60) l = l.Substring(0, 60);
                    bool head = md && l.TrimStart().StartsWith("#"), rtl = Ux.Rtl(l);
                    var r = new Rectangle((int)(16 * u), (int)y, w - (int)(24 * u), (int)(25 * u));
                    TextRenderer.DrawText(g, l, Ux.For(l, plain), r, head ? Kit.Rgb(0xF59A6E) : Kit.Rgb(0xD3D8E0), Kit.Rgb(0x1B212C),
                        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | (rtl ? TextFormatFlags.Right | TextFormatFlags.RightToLeft : 0));
                    y += 24.5f * u;
                }
            }
            return b;
        }

        internal static string Start(string path)
        {
            var bytes = new byte[4096]; int n = 0;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                for (int got; n < bytes.Length && (got = f.Read(bytes, n, bytes.Length - n)) > 0;) n += got;
            if (n >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, (n - 2) & ~1);
            if (n >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, (n - 2) & ~1);
            if (Array.IndexOf(bytes, (byte)0, 0, n) >= 0) return null;   // not text, whatever its name says
            int from = n >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            string s = Encoding.UTF8.GetString(bytes, from, n - from);
            int bad = s.IndexOf('\uFFFD');
            return bad >= 0 && bad < s.Length - 2 ? Encoding.Default.GetString(bytes, from, n - from) : s.TrimEnd('\uFFFD');
        }

        // ------------------------------------------------------------ drawing
        static void Compose(Graphics g, string look, Bitmap src, int w, int h, string tag, float tagH, Color c)
        {
            float cx = w / 2f;
            if (tag.Length == 0) tagH = 0;
            if (look == "zip") { Zip(g, src, w, h); Pill(g, tag, cx, h - tagH - h * .02f, w, tagH, c, true); return; }
            if (src == null) { Paper(g, w, h, c); Pill(g, tag, cx, h - tagH - h * .03f, w, tagH, c, true); return; }
            if (look == "app")
            {
                float side = Math.Min(w, tagH > 0 ? h - tagH * .72f : h), up = Math.Max(0, (h - side - tagH * .72f) / 2);
                g.DrawImage(src, new RectangleF(cx - side / 2, up, side, side), new RectangleF(0, 0, src.Width, src.Height), GraphicsUnit.Pixel);
                Pill(g, tag, cx, up + side - tagH * .28f - .5f, w, tagH, c, true); return;
            }
            float shape = Math.Max(.45f, Math.Min(2.2f, src.Width / (float)src.Height));
            float ph = h - 1, pw = ph * shape; bool wide = shape > 1.02f;
            if (wide) { pw = Math.Min(w - 1, w * .9f); ph = pw / shape; if (ph > h - tagH * 1.2f) { ph = h - tagH * 1.2f; pw = ph * shape; } }
            else if (pw > w - 1) { pw = w - 1; ph = pw / shape; }
            float top = wide ? Math.Max(0, (h - ph - tagH * 1.2f) / 2) : (h - ph) / 2;
            using (var edge = Theme.Round(new RectangleF(cx - pw / 2, top, pw, ph), Math.Max(1.5f, Math.Min(pw, ph) * .065f)))
            {
                float k = Math.Max(pw / src.Width, ph / src.Height);
                using (var t = new TextureBrush(src, WrapMode.TileFlipXY)) { t.TranslateTransform(cx - src.Width * k / 2, top); t.ScaleTransform(k, k); g.FillPath(t, edge); }
                using (var line = new Pen(look == "text" ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(70, 128, 128, 128), Math.Max(1, h * .012f))) g.DrawPath(line, edge);
            }
            if (wide) Pill(g, tag, cx, top + ph + tagH * .2f, w, tagH, c, false); else Pill(g, tag, cx, top + ph - tagH - h * .03f, w, tagH, c, true);
        }

        // the type on its colour. What is under it is kept off by a dark line; a long one gets smaller letters, never wider than the room
        static void Pill(Graphics g, string t, float cx, float y, float room, float high, Color c, bool rim)
        {
            if (t.Length == 0 || high < 4) return;
            float line = rim ? Math.Max(1, high * .11f) : 0;
            using (var p = new GraphicsPath(FillMode.Winding))   // letters whose strokes cross stay whole
            {
                p.AddString(t, AppFonts.Bold ?? AppFonts.Medium ?? FontFamily.GenericSansSerif, (int)(AppFonts.Bold == null ? FontStyle.Regular : AppFonts.Bold.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold), high * .78f, PointF.Empty, StringFormat.GenericTypographic);
                var b = p.GetBounds();
                if (b.Width < 1) return;
                float pad = high * .42f, k = Math.Min(1, (room - 2 * line - 2 * pad * .7f) / b.Width);
                if (k < 1) pad *= .7f;
                float w = b.Width * k + 2 * pad;
                var r = new RectangleF(cx - w / 2, y, w, high);
                if (rim) using (var around = Theme.Round(RectangleF.Inflate(r, line, line), high * .36f + line)) using (var br = new SolidBrush(Color.FromArgb(20, 20, 22))) g.FillPath(br, around);
                using (var body = Theme.Round(r, high * .36f)) using (var br = new SolidBrush(c)) g.FillPath(br, body);
                using (var m = new Matrix()) { m.Translate(cx, y + high / 2); m.Scale(k, k); m.Translate(-b.X - b.Width / 2, -b.Y - b.Height / 2); p.Transform(m); }
                g.FillPath(Brushes.White, p);
            }
        }

        // no preview: a sheet with a folded corner, a line in the type's colour and some grey ones
        static void Paper(Graphics g, int w, int h, Color c)
        {
            float ph = h - 1, pw = ph * .762f; if (pw > w - 1) { pw = w - 1; ph = pw / .762f; }
            float x = (w - pw) / 2, y = (h - ph) / 2, f = pw * .28f, r = pw * .09f;
            using (var p = new GraphicsPath())
            {
                p.AddArc(x, y, 2 * r, 2 * r, 180, 90); p.AddLine(x + pw - f, y, x + pw, y + f);
                p.AddArc(x + pw - 2 * r, y + ph - 2 * r, 2 * r, 2 * r, 0, 90); p.AddArc(x, y + ph - 2 * r, 2 * r, 2 * r, 90, 90); p.CloseFigure();
                using (var br = new SolidBrush(Kit.Rgb(0xF2EEEA))) g.FillPath(br, p);
                if (Theme.IsLight) using (var line = new Pen(Color.FromArgb(60, 0, 0, 0), 1)) g.DrawPath(line, p);
            }
            using (var p = new GraphicsPath())
            {
                float s = f * .3f;
                p.AddLine(x + pw - f, y, x + pw, y + f); p.AddLine(x + pw, y + f, x + pw - f + s, y + f); p.AddArc(x + pw - f, y + f - 2 * s, 2 * s, 2 * s, 90, 90); p.CloseFigure();
                using (var br = new SolidBrush(Kit.Rgb(0xC9C2BA))) g.FillPath(br, p);
            }
            void Bar(float at, float wide, float high, Color k) { var q = new RectangleF(x + pw * .125f, y + ph * at, pw * wide, Math.Max(1, ph * high)); using (var p = Theme.Round(q, q.Height / 2.2f)) using (var br = new SolidBrush(k)) g.FillPath(br, p); }
            Bar(.145f, .44f, .06f, c);
            var grey = Kit.Rgb(0xB0A8A0);
            Bar(.29f, .75f, .032f, grey); Bar(.375f, .62f, .032f, grey); Bar(.46f, .75f, .032f, grey); Bar(.55f, .47f, .032f, grey);
        }

        static void Zip(Graphics g, Bitmap src, int w, int h)
        {
            float bw = Math.Min(w - 1, h * .82f), x = (w - bw) / 2, top = src == null ? h * .02f : h * .27f, bh = h - top - 1, r = bw * .12f;
            if (src != null)
            {
                float pw = bw * .8f, ph = h * .62f;
                using (var flat = new Bitmap((int)pw + 4, (int)ph + 4, PixelFormat.Format32bppPArgb))
                {
                    using (var f = Graphics.FromImage(flat)) using (var edge = Theme.Round(new RectangleF(2, 2, pw, ph), pw * .08f))
                    {
                        FolderArt.Fine(f);
                        float k = Math.Max(pw / src.Width, ph / src.Height);
                        using (var t = new TextureBrush(src, WrapMode.TileFlipXY)) { t.TranslateTransform(2 + (pw - src.Width * k) / 2, 2); t.ScaleTransform(k, k); f.FillPath(t, edge); }
                    }
                    var was = g.Save();
                    g.TranslateTransform(w / 2f, h * .035f + ph / 2); g.RotateTransform(-5);
                    g.DrawImage(flat, -flat.Width / 2f, -flat.Height / 2f, flat.Width, flat.Height);
                    g.Restore(was);
                }
            }
            using (var p = Theme.Round(new RectangleF(x, top, bw, bh), r))
            {
                using (var br = new SolidBrush(Kit.Rgb(0xDBAE40))) g.FillPath(br, p);
                g.SetClip(p, CombineMode.Intersect);
                using (var br = new SolidBrush(Kit.Rgb(0xC6982F))) using (var lid = Theme.Round(new RectangleF(x, top - r, bw, r + h * .12f), r)) g.FillPath(br, lid);
                g.ResetClip();
            }
            // the zipper: teeth left and right in turn, then its pull
            using (var ink = new SolidBrush(Kit.Rgb(0x453512)))
            {
                float tw = bw * .105f, th = h * .042f, step = h * .063f, pull = h * .165f; int n = src == null ? 6 : 4;
                float y = top + h * .035f;
                for (int k = 0; k < n; k++, y += step) using (var t = Theme.Round(new RectangleF(k % 2 == 0 ? w / 2f : w / 2f - tw, y, tw, th), th * .25f)) g.FillPath(ink, t);
                using (var t = Theme.Round(new RectangleF(w / 2f - pull / 2, y + h * .01f, pull, pull), pull * .24f)) g.FillPath(ink, t);
                using (var hole = new SolidBrush(Kit.Rgb(0xDBAE40))) using (var t = Theme.Round(new RectangleF(w / 2f - pull * .17f, y + h * .01f + pull * .36f, pull * .34f, pull * .4f), pull * .08f)) g.FillPath(hole, t);
            }
        }
    }

    // One file out of a zip without unpacking it: its list is at its end, and only the bytes of the one file are read.
    // Anything odd (too big, a password, a list that doesn't add up) gives nothing. Nothing is written to the disk
    static class ZipPeek
    {
        const int MostList = 2 << 20, MostFile = 12 << 20, MostEntries = 4000;
        sealed class Item { public string Name; public long At; public int Packed, Size, Way; }

        public static Bitmap Picture(string path) => Read(path, all => all.Where(i => Shows(i.Name) && i.Size > 1500).OrderByDescending(i => i.Size <= 4 << 20).ThenByDescending(i => i.Size).FirstOrDefault());
        public static Bitmap Entry(string path, string name) => Read(path, all => all.FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));

        static bool Shows(string n)
        {
            if (n.StartsWith("__MACOSX", StringComparison.OrdinalIgnoreCase) || n.Substring(n.LastIndexOf('/') + 1).StartsWith(".")) return false;
            return new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif" }.Any(x => n.EndsWith(x, StringComparison.OrdinalIgnoreCase));
        }

        static Bitmap Read(string path, Func<List<Item>, Item> pick)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var it = pick(List(f));
                if (it == null) return null;
                var head = Bytes(f, it.At, 30);
                if (head == null || BitConverter.ToUInt32(head, 0) != 0x04034b50) return null;
                var packed = Bytes(f, it.At + 30 + BitConverter.ToUInt16(head, 26) + BitConverter.ToUInt16(head, 28), it.Packed);
                if (packed == null) return null;
                var full = packed;
                if (it.Way == 8)
                {
                    full = new byte[it.Size]; int n = 0;
                    using (var z = new System.IO.Compression.DeflateStream(new MemoryStream(packed), System.IO.Compression.CompressionMode.Decompress))
                        for (int got; n < full.Length && (got = z.Read(full, n, full.Length - n)) > 0;) n += got;
                    if (n < full.Length) return null;
                }
                using (var m = new MemoryStream(full)) using (var img = Image.FromStream(m, false, false))
                {
                    if ((long)img.Width * img.Height > 40000000 || img.Width < 8 || img.Height < 8) return null;   // a small file can hold a huge picture
                    double k = Math.Min(1, 512.0 / Math.Max(img.Width, img.Height));
                    var b = new Bitmap(Math.Max(1, (int)(img.Width * k)), Math.Max(1, (int)(img.Height * k)), PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(img, new Rectangle(0, 0, b.Width, b.Height)); }
                    return b;
                }
            }
        }

        static byte[] Bytes(FileStream f, long at, int n)
        {
            if (at < 0 || n < 0 || at + n > f.Length) return null;
            var b = new byte[n]; f.Position = at; int have = 0;
            for (int got; have < n && (got = f.Read(b, have, n - have)) > 0;) have += got;
            return have == n ? b : null;
        }

        static List<Item> List(FileStream f)
        {
            var found = new List<Item>();
            int tail = (int)Math.Min(f.Length, 66000);
            var end = Bytes(f, f.Length - tail, tail);
            int e = tail - 22; while (e >= 0 && BitConverter.ToUInt32(end, e) != 0x06054b50) e--;
            if (e < 0) return found;
            long size = BitConverter.ToUInt32(end, e + 12), at = BitConverter.ToUInt32(end, e + 16);
            if (size > MostList) return found;
            var b = Bytes(f, at, (int)size);
            if (b == null) return found;
            for (int p = 0, n = 0; p + 46 <= b.Length && n < MostEntries && BitConverter.ToUInt32(b, p) == 0x02014b50; n++)
            {
                int flags = BitConverter.ToUInt16(b, p + 8), way = BitConverter.ToUInt16(b, p + 10), name = BitConverter.ToUInt16(b, p + 28);
                long packed = BitConverter.ToUInt32(b, p + 20), full = BitConverter.ToUInt32(b, p + 24), start = BitConverter.ToUInt32(b, p + 42);
                if (p + 46 + name > b.Length) break;
                if ((flags & 1) == 0 && (way == 0 && packed == full || way == 8) && packed > 0 && packed <= MostFile && full <= MostFile)
                    found.Add(new Item { Name = Encoding.UTF8.GetString(b, p + 46, name), At = start, Packed = (int)packed, Size = (int)full, Way = way });
                p += 46 + name + BitConverter.ToUInt16(b, p + 30) + BitConverter.ToUInt16(b, p + 32);
            }
            return found;
        }
    }

    // The icon an installer package brings for Windows' list of apps. The package is only read, nothing in it runs
    static class MsiIcon
    {
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiOpenDatabase(string path, IntPtr how, out uint db);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiDatabaseOpenView(uint db, string sql, out uint view);
        [DllImport("msi.dll")] static extern uint MsiViewExecute(uint view, uint rec);
        [DllImport("msi.dll")] static extern uint MsiViewFetch(uint view, out uint rec);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiRecordGetString(uint rec, uint field, StringBuilder s, ref uint n);
        [DllImport("msi.dll")] static extern uint MsiRecordReadStream(uint rec, uint field, byte[] data, ref uint n);
        [DllImport("msi.dll")] static extern uint MsiCloseHandle(uint h);

        public static Bitmap Get(string path, int px)
        {
            uint db = 0; string temp = null;
            try
            {
                if (MsiOpenDatabase(path, IntPtr.Zero, out db) != 0) { db = 0; return null; }
                string want = Text(db, "SELECT `Value` FROM `Property` WHERE `Property` = 'ARPPRODUCTICON'");
                byte[] data = want == null || want.IndexOf('\'') >= 0 ? null : Data(db, "SELECT `Data` FROM `Icon` WHERE `Name` = '" + want + "'");
                data = data ?? Data(db, "SELECT `Data` FROM `Icon`");
                if (data == null || data.Length < 40) return null;
                // an .ico, or a program with the icon in it: Windows reads both from a file
                temp = Path.Combine(Path.GetTempPath(), "Refill-icon-" + Guid.NewGuid().ToString("N").Substring(0, 8) + (data[0] == 'M' ? ".dll" : ".ico"));
                File.WriteAllBytes(temp, data);
                return FileArt.Icon_(temp, px);
            }
            finally
            {
                if (db != 0) MsiCloseHandle(db);
                try { if (temp != null) File.Delete(temp); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        static T First<T>(uint db, string sql, Func<uint, T> read) where T : class
        {
            if (MsiDatabaseOpenView(db, sql, out uint view) != 0) return null;
            try
            {
                if (MsiViewExecute(view, 0) != 0 || MsiViewFetch(view, out uint rec) != 0) return null;
                try { return read(rec); } finally { MsiCloseHandle(rec); }
            }
            finally { MsiCloseHandle(view); }
        }
        static string Text(uint db, string sql) => First(db, sql, rec => { uint n = 255; var s = new StringBuilder(256); return MsiRecordGetString(rec, 1, s, ref n) == 0 ? s.ToString() : null; });
        static byte[] Data(uint db, string sql) => First(db, sql, rec =>
        {
            using (var all = new MemoryStream())
            {
                var part = new byte[65536];
                while (all.Length < 8 << 20)
                {
                    uint n = (uint)part.Length;
                    if (MsiRecordReadStream(rec, 1, part, ref n) != 0) return null;
                    if (n == 0) return all.ToArray();
                    all.Write(part, 0, (int)n);
                }
                return null;
            }
        });
    }
}
