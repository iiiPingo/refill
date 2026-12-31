using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Refill
{
    // The folder view of a linked folder: one folder at a time (so no cap can hide an old file), every file type, and a
    // Recent row from everything under the linked folder. Read only; links and junctions are never followed.
    static class FolderListing
    {
        public const int RecentShown = 12, RecentScanCap = 60000;

        static bool Skip(FileSystemInfo f) => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        static bool SkipFile(FileInfo f) => Skip(f) || Classifier.IsPartial(f.Name) || f.Name.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(Mover.PartialSuffix, StringComparison.OrdinalIgnoreCase);

        static DateTime When(FileSystemInfo f) => f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc;

        public static GalleryItem Card(FileInfo fi)
        {
            string x = fi.Extension;
            bool video = Classifier.VideoExt.Contains(x), audio = Classifier.AudioExt.Contains(x), pic = Classifier.ImageExt.Contains(x) || Classifier.LogoExt.Contains(x);
            return new GalleryItem
            {
                Path = fi.FullName, Kind = audio ? Kind.Audio : video ? Kind.Videos : pic ? Kind.Images : Classifier.ByExtension(fi.FullName) ?? Kind.Other,
                Video = video || audio, Audio = audio, Doc = !video && !audio && !pic, Linked = true, Size = fi.Length, When = When(fi),
            };
        }

        // folders first (by name), then files (newest first)
        public static List<GalleryItem> Folder(string dir, CancellationToken ct)
        {
            var folders = new List<GalleryItem>();
            var files = new List<GalleryItem>();
            var d = new DirectoryInfo(dir);
            foreach (var sub in d.EnumerateDirectories())
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (Skip(sub) || FileOps.IsLink(sub)) continue;
                    folders.Add(Tile(sub, ct));
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            foreach (var f in d.EnumerateFiles())
            {
                ct.ThrowIfCancellationRequested();
                try { if (!SkipFile(f)) files.Add(Card(f)); } catch (Exception hid) { Log.Hidden(hid); }
            }
            folders.Sort((a, b) => NaturalCompare(System.IO.Path.GetFileName(a.Path), System.IO.Path.GetFileName(b.Path)));
            files.Sort((a, b) => b.When.CompareTo(a.When));
            folders.AddRange(files);
            return folders;
        }

        // up to three of the newest files in a folder, for the folder Refill draws. One with only folders in it shows theirs
        public static List<string> Newest(DirectoryInfo dir, CancellationToken ct, bool deeper = true)
        {
            var files = new List<FileInfo>(); var subs = new List<DirectoryInfo>(); int n = 0;
            foreach (var e in dir.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (++n > PeekMost) break;
                if (e is FileInfo f) { if (!SkipFile(f)) files.Add(f); }
                else if (subs.Count < 8 && !Skip(e) && !FileOps.IsLink(e)) subs.Add((DirectoryInfo)e);
            }
            return Newest(files, subs, ct, deeper);
        }
        const int PeekMost = 4000;
        static List<string> Newest(List<FileInfo> files, List<DirectoryInfo> subs, CancellationToken ct, bool deeper)
        {
            if (files.Count == 0 && deeper)
                foreach (var s in subs)
                    try { files.AddRange(Newest(s, ct, false).Select(x => new FileInfo(x))); } catch (OperationCanceledException) { throw; } catch (Exception hid) { Log.Hidden(hid); }
            return files.OrderByDescending(When).Take(3).Select(f => f.FullName).ToList();
        }

        // a folder's tile: how much is in it, and up to three of its newest files
        static GalleryItem Tile(DirectoryInfo dir, CancellationToken ct)
        {
            var it = new GalleryItem { Path = dir.FullName, Kind = Kind.Folders, Folder = true, Linked = true, When = When(dir), Peek = new List<string>() };
            try
            {
                var shown = new List<FileInfo>(); var subs = new List<DirectoryInfo>();
                int n = 0;
                foreach (var e in dir.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (e is FileInfo f) { if (SkipFile(f)) continue; shown.Add(f); }
                    else if (Skip(e)) continue;
                    else if (subs.Count < 8 && !FileOps.IsLink(e)) subs.Add((DirectoryInfo)e);
                    n++;
                }
                it.Count = n;
                it.Peek = Newest(shown, subs, ct, true);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Write("gallery: can't look in " + dir.FullName + ": " + ex.Message); it.Count = -1; }
            return it;
        }

        // the newest files anywhere under root
        public static List<GalleryItem> Recent(string root, int take, CancellationToken ct)
        {
            var best = new List<FileInfo>();
            var todo = new Stack<DirectoryInfo>();
            todo.Push(new DirectoryInfo(root));
            int seen = 0;
            while (todo.Count > 0 && seen < RecentScanCap)
            {
                ct.ThrowIfCancellationRequested();
                var d = todo.Pop();
                try
                {
                    foreach (var f in d.EnumerateFiles())
                    {
                        seen++;
                        if (SkipFile(f)) continue;
                        best.Add(f);
                        if (best.Count >= take * 8) best = best.OrderByDescending(When).Take(take).ToList();
                    }
                    foreach (var sub in d.EnumerateDirectories())
                        if (!Skip(sub) && !FileOps.IsLink(sub)) todo.Push(sub);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log.Write("gallery recent: " + d.FullName + ": " + ex.Message); }
            }
            return best.OrderByDescending(When).Take(take).Select(Card).ToList();
        }

        // "file2" before "file10", ignoring capitals
        public static int NaturalCompare(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    string x = a.Substring(si, i - si).TrimStart('0'), y = b.Substring(sj, j - sj).TrimStart('0');
                    int c = x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
                    if (c != 0) return c;
                    continue;
                }
                int d = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (d != 0) return d;
                i++; j++;
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }

        public static string Month(DateTime utc, DateTime nowLocal)
        {
            var w = utc.ToLocalTime();
            if (w.Year == nowLocal.Year && w.Month == nowLocal.Month) return "This month";
            return w.ToString(w.Year == nowLocal.Year ? "MMMM" : "MMMM yyyy", CultureInfo.InvariantCulture);
        }
    }

    // How the Gallery is shown (tile size, months, natural shapes, Folders or Everything) and the colour tags,
    // in its own small file beside the settings. Tags go by path and follow renames and moves made in Refill.
    sealed class GalleryPrefs
    {
        public int Tile = 128;
        public bool ByMonth, Natural, Everything;
        public DateTime Looked;   // when the Overview was last looked at (UTC): what came after it is New
        public readonly Dictionary<string, string> Tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public static readonly string[] Colours = { "red", "orange", "green", "blue", "purple" };
        public const int MinTile = 96, MaxTile = 224;
        readonly string file;

        GalleryPrefs(string file) { this.file = file; }
        public static string DefaultFile => System.IO.Path.Combine(Paths.DataDir, "gallery.ini");

        public static GalleryPrefs Load(string file = null)
        {
            var p = new GalleryPrefs(file ?? DefaultFile);
            try
            {
                if (File.Exists(p.file))
                    foreach (var line in File.ReadAllLines(p.file, Encoding.UTF8))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq), v = line.Substring(eq + 1);
                        if (k == "tile" && int.TryParse(v, out int t)) p.Tile = Math.Max(MinTile, Math.Min(MaxTile, t));
                        else if (k == "months") p.ByMonth = v == "1";
                        else if (k == "shapes") p.Natural = v == "1";
                        else if (k == "everything") p.Everything = v == "1";
                        else if (k == "looked" && long.TryParse(v, out long at) && at > 0 && at < DateTime.MaxValue.Ticks) p.Looked = new DateTime(at, DateTimeKind.Utc);
                        else if (k == "tag") { int bar = v.IndexOf('|'); if (bar > 0) p.Tags[v.Substring(bar + 1)] = v.Substring(0, bar); }
                    }
            }
            catch (Exception ex) { Log.Write("gallery options: " + ex.Message); }
            return p;
        }

        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("tile=" + Tile);
            sb.AppendLine("months=" + (ByMonth ? 1 : 0));
            sb.AppendLine("shapes=" + (Natural ? 1 : 0));
            sb.AppendLine("everything=" + (Everything ? 1 : 0));
            if (Looked.Ticks > 0) sb.AppendLine("looked=" + Looked.Ticks);
            foreach (var t in Tags) sb.AppendLine("tag=" + t.Value + "|" + t.Key);
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
                string tmp = file + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
            }
            catch (Exception ex) { Log.Write("gallery options: " + ex.Message); }
        }

        public void Tag(IEnumerable<string> paths, string colour)
        {
            foreach (var p in paths) if (colour == null) Tags.Remove(p); else Tags[p] = colour;
            Save();
        }

        // a file or folder moved or was renamed: its tags (and those under a folder) follow
        public void Followed(string from, string to)
        {
            string under = from.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
            var move = Tags.Keys.Where(k => string.Equals(k, from, StringComparison.OrdinalIgnoreCase) || k.StartsWith(under, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var k in move) { var v = Tags[k]; Tags.Remove(k); Tags[to + k.Substring(from.TrimEnd('\\', '/').Length)] = v; }
            if (move.Count > 0) Save();
        }
    }
}
