using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // The picture shown for a replay: the last preview made of it, else the map's own background (from his osu! Songs
    // folder or danser's copy; a map that isn't on the disk gets its cover from osu!, asked for by the map's hash).
    // Kept beside the replay list, so it is there the next time without looking again.
    static class OsuArt
    {
        public static string Dir => Path.Combine(OsuKept.Dir, "art");

        static string Hash(string md5) => md5 != null && Regex.IsMatch(md5, "^[0-9a-fA-F]{32}$") ? md5.ToLowerInvariant() : null;
        public static string ShotFile(OsuReplay r) => Hash(r?.ReplayMd5) is string h ? Path.Combine(Dir, h + "-shot.png") : null;
        public static string MapFile(OsuReplay r) => Hash(r?.BeatmapMd5) is string h ? Path.Combine(Dir, h + ".jpg") : null;

        // what there is to show right now (no looking around)
        public static string Have(OsuReplay r)
        {
            string shot = ShotFile(r), map = MapFile(r);
            return shot != null && File.Exists(shot) ? shot : map != null && File.Exists(map) ? map : null;
        }

        public static void KeepShot(OsuReplay r, string png)
        {
            try
            {
                string to = ShotFile(r);
                if (to == null || !File.Exists(png)) return;
                Directory.CreateDirectory(Dir);
                File.Copy(png, to, true);
            }
            catch (Exception ex) { Log.Hidden(ex); }
        }

        static readonly HashSet<string> none = new HashSet<string>();   // looked and found nothing: not again this run

        internal static string Plain(string t) => new string((t ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        // "Artist - Title (Mapper) [Diff]" → "Artist - Title", what a Songs folder is named after
        public static string SongName(string mapName) => Regex.Replace(mapName ?? "", @"(\s*\([^()]*\))?\s*\[[^\[\]]*\]\s*$", "").Trim();

        public static string FindInSongs(string beatmapMd5, string mapName, IEnumerable<string> songDirs)
        {
            string md5 = Hash(beatmapMd5), key = Plain(SongName(mapName));
            if (md5 == null || key.Length < 4) return null;
            foreach (var songs in songDirs.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)))
                try
                {
                    foreach (var folder in Directory.EnumerateDirectories(songs).Where(d => Plain(Path.GetFileName(d)).Contains(key)))
                        foreach (var osu in Directory.EnumerateFiles(folder, "*.osu"))
                        {
                            using (var m = MD5.Create())
                                if (!BitConverter.ToString(m.ComputeHash(File.ReadAllBytes(osu))).Replace("-", "").Equals(md5, StringComparison.OrdinalIgnoreCase)) continue;
                            string bg = BsMap.ParseFile(osu).Background;
                            if (string.IsNullOrEmpty(bg)) return null;
                            string full = Path.GetFullPath(Path.Combine(folder, bg));
                            return Paths.Under(full, folder) && File.Exists(full) ? full : null;
                        }
                }
                catch (Exception ex) { Log.Hidden(ex); }
            return null;
        }

        // a copy no bigger than the page needs
        static bool Shrink(string from, string to)
        {
            if (new FileInfo(from).Length > 20L << 20) return false;
            using (var ms = new MemoryStream(File.ReadAllBytes(from)))
            using (var img = Image.FromStream(ms))
            {
                float k = Math.Min(1f, 960f / Math.Max(1, img.Width));
                using (var b = new Bitmap(Math.Max(1, (int)(img.Width * k)), Math.Max(1, (int)(img.Height * k)), PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(img, 0, 0, b.Width, b.Height); }
                    b.Save(to, ImageFormat.Jpeg);
                }
            }
            return true;
        }

        public static async Task<string> FindAsync(OsuReplay r, string mapName, IEnumerable<string> songDirs, CancellationToken ct, bool online, HttpMessageHandler handler = null)
        {
            string have = Have(r), to = MapFile(r);
            if (have != null || to == null) return have;
            lock (none) if (none.Contains(to)) return null;
            try
            {
                Directory.CreateDirectory(Dir);
                string local = FindInSongs(r.BeatmapMd5, mapName, songDirs);
                if (local != null && Shrink(local, to)) return to;
                if (!online) return null;
                long set = await OsuEngine.LookupBeatmapSetIdAsync(r.BeatmapMd5, ct, handler).ConfigureAwait(false);
                if (set > 0)
                    using (var http = OsuEngine.CreateHttpClient(handler, 20))
                    {
                        string part = to + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part";   // the window and the watcher can both be after it
                        try
                        {
                            if (await OsuGet.DownloadToFileAsync(http, "https://assets.ppy.sh/beatmaps/" + set + "/covers/cover@2x.jpg", part, null, ct).ConfigureAwait(false) && Shrink(part, to)) return to;
                        }
                        finally { try { File.Delete(part); } catch (Exception hid) { Log.Hidden(hid); } }
                    }
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception ex) { Log.Hidden(ex); }
            lock (none) none.Add(to);
            return null;
        }
    }
}
