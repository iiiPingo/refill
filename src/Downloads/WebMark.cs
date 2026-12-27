using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // The "downloaded from the internet" mark (path:Zone.Identifier) that makes Windows warn before a program runs.
    // Unzipping and torrents don't carry it over by themselves, so Refill puts it on those files itself.
    static class WebMark
    {
        const string Stream = "Zone.Identifier";

        public static byte[] Read(string path)
        {
            try { return Native.ReadStream(Long(path), Stream); }
            catch { return null; }
        }

        // puts the mark on one file, keeping its date (and its read-only or hidden setting). False when it couldn't
        public static bool Put(string path, byte[] mark)
        {
            try
            {
                string p = Long(path);
                var attrs = File.GetAttributes(p);
                var written = File.GetLastWriteTimeUtc(p);
                bool locked = (attrs & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0;
                if (locked) File.SetAttributes(p, FileAttributes.Normal);
                try { return Native.WriteStream(p, Stream, mark); }
                finally
                {
                    try { File.SetLastWriteTimeUtc(p, written); } catch (Exception hid) { Log.Hidden(hid); }
                    if (locked) try { File.SetAttributes(p, attrs); } catch (Exception hid) { Log.Hidden(hid); }
                }
            }
            catch { return false; }
        }

        // every file under a folder; returns how many couldn't be marked. Links aren't followed: what they point at isn't ours.
        // Several at once: an antivirus looks at each one as it is marked, and one by one that took longer than unpacking them
        public static int PutAll(string folder, byte[] mark)
        {
            int missed = 0;
            Parallel.ForEach(Files(folder), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Math.Min(8, Environment.ProcessorCount)) },
                f => { if (!Put(f, mark)) Interlocked.Increment(ref missed); });
            return missed;
        }

        static IEnumerable<string> Files(string folder)
        {
            var todo = new Stack<DirectoryInfo>();
            todo.Push(new DirectoryInfo(folder));
            while (todo.Count > 0)
                foreach (var e in todo.Pop().GetFileSystemInfos())
                {
                    if (FileOps.IsLink(e)) continue;
                    if (e is DirectoryInfo sub) todo.Push(sub);
                    else yield return e.FullName;
                }
        }

        // Windows paths past 260 characters (and names ending in a dot or space) need the \\?\ form
        internal static string Long(string path)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || path.StartsWith(@"\\?\")) return path;
            if (path.StartsWith(@"\\")) return @"\\?\UNC\" + path.Substring(2);
            return path.Length > 2 && path[1] == ':' ? @"\\?\" + path : path;
        }

        // ---- torrents: aria2 writes their files itself, so they're marked as they appear (seeding can keep one
        // "downloading" for an hour after its files are complete)
        static readonly HashSet<string> done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // one aria2 status: marks the torrent's own files (never the rest of a folder that happens to share its name)
        public static void Torrent(Dictionary<string, object> status, byte[] mark)
        {
            try
            {
                if (MiniJson.Obj(status, "bittorrent") == null) return;
                string state = MiniJson.Str(status, "status") ?? "", gid = MiniJson.Str(status, "gid") ?? "", dir = MiniJson.Str(status, "dir") ?? "";
                if (state != "active" && state != "paused" && state != "complete" || dir.Length == 0) return;
                string root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                foreach (var f in MiniJson.Arr(status, "files")?.OfType<Dictionary<string, object>>() ?? Enumerable.Empty<Dictionary<string, object>>())
                {
                    // nothing written yet: a file already there under that name is someone else's
                    string raw = MiniJson.Str(f, "path") ?? "";
                    if (raw.Length == 0 || raw.StartsWith("[METADATA]") || !long.TryParse(MiniJson.Str(f, "completedLength") ?? "", out long got) || got <= 0) continue;
                    string path = Path.GetFullPath(raw.Replace('/', Path.DirectorySeparatorChar));
                    if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    // once per file while it downloads; when it's complete every file is looked at again
                    string key = gid + "|" + path;
                    lock (done) if (state != "complete" && done.Contains(key)) continue;
                    if (!File.Exists(path)) continue;
                    if (Read(path) != null || Put(path, mark)) lock (done) done.Add(key);
                }
            }
            catch (Exception ex) { Log.Write("torrent download mark: " + ex.Message); }
        }
    }
}
