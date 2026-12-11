using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;

namespace Refill
{
    // Small square previews for the Downloads and History rows: pictures (even ones with no file ending), a PDF's first
    // page or a video frame from Windows' own thumbnails, a program's icon. One background thread makes them (an STA
    // thread, which the shell wants); the rows ask, draw their type tile meanwhile, and repaint when it's ready.
    static class RowThumbs
    {
        sealed class Entry { public Bitmap Bmp; public long Stamp; }
        static readonly ConcurrentDictionary<string, Entry> cache = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        static readonly ConcurrentDictionary<string, List<Action>> waiting = new ConcurrentDictionary<string, List<Action>>(StringComparer.OrdinalIgnoreCase);
        static readonly BlockingCollection<(string key, string path, int px)> queue = new BlockingCollection<(string, string, int)>();
        static Thread worker;
        static long stamp;
        const int Keep = 300;
        static readonly bool Mono = Type.GetType("Mono.Runtime") != null;
        // tests: make previews right away on the calling thread
        public static bool InlineForTest;

        static string Key(string path, int px)
        {
            long t = 0;
            try { t = File.GetLastWriteTimeUtc(path).Ticks; } catch { }
            return path + "|" + t + "|" + px;
        }

        // the preview if it's ready, else null (and it gets made; ready runs on the thread pool when it is)
        public static Bitmap Get(string path, int px, Action ready)
        {
            if (string.IsNullOrEmpty(path) || px <= 0 || !File.Exists(path)) return null;
            string key = Key(path, px);
            if (cache.TryGetValue(key, out var e)) { e.Stamp = Interlocked.Increment(ref stamp); return e.Bmp; }
            if (InlineForTest) { Make(key, path, px); return cache.TryGetValue(key, out e) ? e.Bmp : null; }
            bool first = false;
            var list = waiting.GetOrAdd(key, k => { first = true; return new List<Action>(); });
            lock (list) if (ready != null) list.Add(ready);
            if (first)
            {
                Start();
                queue.Add((key, path, px));
            }
            return null;
        }

        static void Start()
        {
            if (worker != null) return;
            lock (queue)
            {
                if (worker != null) return;
                worker = new Thread(Loop) { IsBackground = true, Name = "Refill row previews", Priority = ThreadPriority.BelowNormal };
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
            }
        }

        static void Loop()
        {
            foreach (var job in queue.GetConsumingEnumerable())
            {
                try { Make(job.key, job.path, job.px); } catch (Exception ex) { Log.Crash(ex); }
                if (waiting.TryRemove(job.key, out var calls))
                {
                    Action[] todo; lock (calls) todo = calls.ToArray();
                    foreach (var a in todo) try { a(); } catch { }
                }
            }
        }

        static void Make(string key, string path, int px)
        {
            Bitmap src = null;
            try { src = Load(path, px * 2); } catch { }
            Bitmap sq = null;
            if (src != null) { try { sq = Square(src, px); } finally { src.Dispose(); } }
            cache[key] = new Entry { Bmp = sq, Stamp = Interlocked.Increment(ref stamp) };   // null is kept too: no preview, don't ask again
            Trim();
        }

        // what kind of preview a file gets: "picture", "shell" (PDF, video, document), "icon" (a program) or null
        public static string KindOf(string path)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (Classifier.ImageExt.Contains(ext) || ext == ".ico") return "picture";
            if (ext == ".exe" || ext == ".msi") return "icon";
            if (ext.Length <= 1 || Classifier.ByExtension(path) == null && ext.Length > 6)
            {
                string real = Sniff.FromFile(path);   // no ending: look at the bytes
                if (real != null && (Classifier.ImageExt.Contains(real) || real == ".ico")) return "picture";
                if (real == ".exe") return "icon";
                if (real == ".pdf" || real != null && Classifier.VideoExt.Contains(real)) return "shell";
                return null;
            }
            if (Classifier.VideoExt.Contains(ext) || ext == ".pdf" || Classifier.AudioExt.Contains(ext) || Classifier.DocumentExt.Contains(ext) || ext == ".svg") return "shell";
            return null;
        }

        static Bitmap Load(string path, int max)
        {
            switch (KindOf(path))
            {
                case "picture":
                    if (Mono) using (var fs = File.OpenRead(path)) using (var img = Image.FromStream(fs)) return new Bitmap(img);
                    return ImageProbe.Thumb(path, max) ?? VideoProbe.Thumb(path, max);
                case "shell":
                    return Mono ? null : VideoProbe.Thumb(path, max);
                case "icon":
                    if (Mono) return null;
                    using (var ic = Icon.ExtractAssociatedIcon(path)) return ic?.ToBitmap();
                default:
                    return null;
            }
        }

        // centre-cropped to a square, scaled to px
        public static Bitmap Square(Image src, int px)
        {
            int side = Math.Min(src.Width, src.Height);
            var crop = new Rectangle((src.Width - side) / 2, (src.Height - side) / 2, side, side);
            var b = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                g.DrawImage(src, new Rectangle(0, 0, px, px), crop, GraphicsUnit.Pixel);
            }
            return b;
        }

        // the oldest previews go once there are too many (bitmaps are GDI memory)
        static void Trim()
        {
            if (cache.Count <= Keep) return;
            var all = new List<KeyValuePair<string, Entry>>(cache);
            all.Sort((a, b) => a.Value.Stamp.CompareTo(b.Value.Stamp));
            for (int i = 0; i < all.Count - Keep * 3 / 4; i++)
                cache.TryRemove(all[i].Key, out _);   // not disposed here: a row may be painting it; the garbage collector frees it
        }

        // a preview drawn with rounded corners
        public static void Draw(Graphics g, Bitmap b, Rectangle r, float radius)
        {
            using (var path = Theme.Round(r, radius))
            {
                var st = g.Save();
                try
                {
                    g.SetClip(path, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(b, r);
                }
                finally { g.Restore(st); }
            }
        }

        public static void ClearForTest() { foreach (var e in cache.Values) e.Bmp?.Dispose(); cache.Clear(); }
    }
}
