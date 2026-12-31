using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading;

namespace Refill
{
    // Small square previews for the Downloads and History rows: pictures (even ones with no file ending), a PDF's first
    // page or a video frame from Windows' own thumbnails, a program's icon. One background thread makes them (an STA
    // thread, which the shell wants); the rows ask, draw their type tile meanwhile, and repaint when it's ready.
    static class RowThumbs
    {
        // a failed preview (the file still locked by a browser, a scanner or the sorter) is tried again a few times, not given up on for good
        sealed class Entry { public Bitmap Bmp; public long Stamp; public int Tries; public DateTime RetryAt; }
        const int MaxTries = 4;
        static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(15);
        static readonly ConcurrentDictionary<string, Entry> cache = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        static readonly ConcurrentDictionary<string, List<Action>> waiting = new ConcurrentDictionary<string, List<Action>>(StringComparer.OrdinalIgnoreCase);
        static readonly BlockingCollection<(string key, string path, int px, bool art)> queue = new BlockingCollection<(string, string, int, bool)>();
        // PDFs have a lane of their own: drawing one can take seconds, and pictures don't wait for that. The last asked is made first: that is what is on screen
        static readonly BlockingCollection<(string key, string path, int px, bool art)> pdfs = new BlockingCollection<(string, string, int, bool)>(new ConcurrentStack<(string, string, int, bool)>());
        static Thread worker;
        static long stamp;
        const int Keep = 600;
        static readonly bool Mono = Type.GetType("Mono.Runtime") != null;
        // tests: make previews right away on the calling thread
        public static bool InlineForTest;

        // the file's time is read at most every few seconds per path: rows repaint many times a second while they animate
        static readonly ConcurrentDictionary<string, (long ticks, bool there, DateTime at)> stats = new ConcurrentDictionary<string, (long, bool, DateTime)>(StringComparer.OrdinalIgnoreCase);
        static bool Stat(string path, out long ticks)
        {
            var now = DateTime.UtcNow;
            if (stats.TryGetValue(path, out var s) && now - s.at < TimeSpan.FromSeconds(3)) { ticks = s.ticks; return s.there; }
            bool there = false; ticks = 0;
            try { there = File.Exists(path); if (there) ticks = File.GetLastWriteTimeUtc(path).Ticks; } catch (Exception hid) { Log.Hidden(hid); }
            if (stats.Count > 2000) stats.Clear();
            stats[path] = (ticks, there, now);
            return there;
        }

        static string Key(string path, long ticks, int px, bool art = false) => path + "|" + ticks + "|" + px + (art ? "a" : "");

        // any preview of it made so far
        public static Bitmap Have(string path)
        {
            foreach (var e in cache) if (e.Value.Bmp != null && e.Key.StartsWith(path + "|", StringComparison.OrdinalIgnoreCase) && !e.Key.EndsWith("a")) return e.Value.Bmp;
            return null;
        }

        // px below 0: the whole picture that size, not a square cut from its middle. The preview if it's ready, else null (and it gets made; ready runs on the thread pool when it is).
        // art: what FileArt draws a file with, so text comes as its first lines and an archive as a picture from inside it
        public static Bitmap Get(string path, int px, Action ready, bool art = false)
        {
            if (string.IsNullOrEmpty(path) || px == 0 || !Stat(path, out long ticks)) return null;
            string key = Key(path, ticks, px, art);
            if (cache.TryGetValue(key, out var e))
            {
                e.Stamp = Interlocked.Increment(ref stamp);
                if (e.Bmp != null || e.Tries >= MaxTries || DateTime.UtcNow < e.RetryAt || waiting.ContainsKey(key)) return e.Bmp;
            }
            if (InlineForTest) { Make(key, path, px, art); return cache.TryGetValue(key, out e) ? e.Bmp : null; }
            bool first = false;
            lock (waiting)   // with the lane's own take below: nobody is added to a list that was just read
            {
                var list = waiting.GetOrAdd(key, k => { first = true; return new List<Action>(); });
                if (ready != null) list.Add(ready);
            }
            if (first)
            {
                Start();
                (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? pdfs : queue).Add((key, path, px, art));
            }
            return null;
        }

        // being made right now (the glass look shows a moving light there)
        public static bool Coming(string path, int px) => Stat(path, out long ticks) && waiting.ContainsKey(Key(path, ticks, px));

        static void Start()
        {
            if (worker != null) return;
            lock (queue)
            {
                if (worker != null) return;
                foreach (var lane in new[] { pdfs, queue })
                {
                    var mine = lane;
                    var t = new Thread(() => Loop(mine)) { IsBackground = true, Name = "Refill row previews", Priority = ThreadPriority.BelowNormal };
                    t.SetApartmentState(ApartmentState.STA);
                    t.Start(); worker = t;
                }
            }
        }

        static void Loop(BlockingCollection<(string key, string path, int px, bool art)> lane)
        {
            foreach (var job in lane.GetConsumingEnumerable())
            {
                try { Make(job.key, job.path, job.px, job.art); } catch (Exception ex) { Log.Crash(ex); }
                Action[] todo = null;
                lock (waiting) if (waiting.TryRemove(job.key, out var calls)) todo = calls.ToArray();
                if (todo != null)
                {
                    foreach (var a in todo) try { a(); } catch (Exception hid) { Log.Hidden(hid); }
                    // no preview yet: the rows ask again once the wait is over, so a file that was busy gets its picture without a click
                    if (cache.TryGetValue(job.key, out var e) && e.Bmp == null && e.Tries < MaxTries)
                        System.Threading.Tasks.Task.Delay(RetryAfter + TimeSpan.FromSeconds(1)).ContinueWith(_ => { foreach (var x in todo) try { x(); } catch (Exception hid) { Log.Hidden(hid); } });
                }
            }
        }

        static void Make(string key, string path, int px, bool art)
        {
            Bitmap src = null;
            try { src = art && !Online(path) && !Mono ? FileArt.Source(path, -px * 2) : Load(path, px < 0 ? -px : px * 2); } catch (Exception hid) { Log.Hidden(hid); }
            Bitmap sq = null;
            if (src != null) { try { sq = px < 0 ? Whole(src, -px) : Square(src, px); } finally { src.Dispose(); } }
            // null is kept too, so it isn't asked for on every paint; it's tried again later a few times (the file may have been busy)
            int tries = sq == null && cache.TryGetValue(key, out var old) ? old.Tries + 1 : 1;
            cache[key] = new Entry { Bmp = sq, Stamp = Interlocked.Increment(ref stamp), Tries = sq == null ? tries : 0, RetryAt = DateTime.UtcNow + RetryAfter };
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
                if (Online(path)) return null;
                string real = Sniff.FromFile(path);   // no ending: look at the bytes
                if (real != null && (Classifier.ImageExt.Contains(real) || real == ".ico")) return "picture";
                if (real == ".exe") return "icon";
                if (real == ".pdf" || real != null && Classifier.VideoExt.Contains(real)) return "shell";
                return null;
            }
            if (Classifier.VideoExt.Contains(ext) || ext == ".pdf" || Classifier.AudioExt.Contains(ext) || Classifier.DocumentExt.Contains(ext) || ext == ".svg") return "shell";
            return null;
        }

        // the one preview source for every list and grid (Downloads, History, Clean up, Left alone, the Gallery):
        // a picture (also one whose ending is missing), a PDF's first page, a video frame or cover art, a program's icon.
        // Not cropped; null when Windows has no real preview for it
        internal static Bitmap LoadAny(string path, int max) { try { return Load(path, max); } catch { return null; } }

        internal static Bitmap Real(string path, int max) => KindOf(path) != null ? Load(path, max) : VideoProbe.Thumb(path, max);   // a type no list knows (a design file, a 3D model): Windows may still have a preview

        // kept in the cloud: reading it would download it, so only what Windows already has a picture of is shown
        static bool Online(string path) { try { return FileOps.OnlineOnly(File.GetAttributes(path)); } catch { return false; } }

        static Bitmap Load(string path, int max)
        {
            if (Online(path)) return KindOf(path) == null ? null : VideoProbe.Thumb(path, max, true);
            switch (KindOf(path))
            {
                case "picture":
                    if (Mono) using (var fs = File.OpenRead(path)) using (var img = Image.FromStream(fs)) return new Bitmap(img);
                    return ImageProbe.Thumb(path, max) ?? VideoProbe.Thumb(path, max);
                case "shell":
                    return Mono ? null : VideoProbe.Thumb(path, max) ?? PdfCover(path, max);
                case "icon":
                    if (Mono) return null;
                    using (var ic = Icon.ExtractAssociatedIcon(path)) return ic?.ToBitmap();
                default:
                    return null;
            }
        }

        // Many PCs have nothing that previews a PDF for Windows, so its first page is drawn by Windows' own PDF reader,
        // in a process of its own, as quick look does it. One that can't be drawn (a password, damage) isn't tried again.
        static readonly ConcurrentDictionary<string, byte> noCover = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        static Bitmap PdfCover(string path, int max)
        {
            var info = new FileInfo(path);
            if (!info.Exists || ((int)info.Attributes & 0x441000) != 0) return null;   // kept in the cloud: reading it would download it
            if (!info.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && Sniff.FromFile(path) != ".pdf") return null;
            string key = info.FullName + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length;
            if (noCover.ContainsKey(key)) return null;
            string dir = Path.Combine(Path.GetTempPath(), "Refill-pages-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(dir);
                string script = Path.Combine(dir, "pages.ps1"), page = Path.Combine(dir, "p0.png");
                File.WriteAllText(script, LookPages.Script, new UTF8Encoding(false));
                var r = Proc.Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + EnginePacks.Q(script)
                    + " -src " + EnginePacks.Q(info.FullName) + " -dir " + EnginePacks.Q(dir) + " -max 1 -width " + Math.Max(64, max), CancellationToken.None, null, 20000);
                if (!File.Exists(page)) { noCover[key] = 0; Log.Write("pdf preview: " + r.Err); return null; }
                using (var fs = File.OpenRead(page)) using (var img = Image.FromStream(fs)) return new Bitmap(img);
            }
            catch (Exception hid) { noCover[key] = 0; Log.Hidden(hid); return null; }
            finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        // all of it, its longest side at most px
        static Bitmap Whole(Image src, int px)
        {
            double k = Math.Min(1, px / (double)Math.Max(src.Width, src.Height));
            var b = new Bitmap(Math.Max(1, (int)Math.Round(src.Width * k)), Math.Max(1, (int)Math.Round(src.Height * k)), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(src, new Rectangle(0, 0, b.Width, b.Height), new Rectangle(0, 0, src.Width, src.Height), GraphicsUnit.Pixel); }
            return b;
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
            if (Kit.Rec(g, q => q.Picture(b, r, radius))) return;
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

        public static void ClearForTest() { foreach (var e in cache.Values) e.Bmp?.Dispose(); cache.Clear(); stats.Clear(); }
        public static void RetryNowForTest() { foreach (var e in cache.Values) e.RetryAt = DateTime.MinValue; stats.Clear(); }
    }
}
