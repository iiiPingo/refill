using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Refill
{
    // Starred files and folders: stars.txt in the data folder, one full path a line, the newest star first. Never written
    // into the file itself. A star follows what Refill moves or renames (History calls Moved), and is never dropped by
    // itself: a missing file may only be on a drive that is unplugged. The window and the watcher both write it.
    static class Stars
    {
        public static string File_ => Path.Combine(Paths.DataDir, "stars.txt");
        static List<string> seen = new List<string>(); static string seenOf; static DateTime looked;

        // the list as it is on disk now. Throws when it is there and can't be read: an empty answer must never be saved over it
        static List<string> Read()
        {
            if (!File.Exists(File_)) return new List<string>();
            return File.ReadAllLines(File_, Encoding.UTF8).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        public static List<string> All()
        {
            try { return Read(); } catch (Exception ex) { Log.Write("stars: " + ex.Message); return new List<string>(); }
        }

        // for painting: looked at again at most twice a second (the watcher may have moved one)
        public static IReadOnlyList<string> Now
        {
            get
            {
                if (seenOf != File_ || DateTime.UtcNow - looked > TimeSpan.FromMilliseconds(500)) { seen = All(); seenOf = File_; looked = DateTime.UtcNow; }
                return seen;
            }
        }
        public static bool Is(string path) { var now = Now; for (int i = 0; i < now.Count; i++) if (string.Equals(now[i], path, StringComparison.OrdinalIgnoreCase)) return true; return false; }

        static void Change(Func<List<string>, bool> edit)
        {
            try
            {
                DataFile.Locked("Local\\Refill.Stars.v1", 10000, () =>
                {
                    var list = Read();
                    if (!edit(list)) return false;
                    Directory.CreateDirectory(Paths.DataDir);
                    DataFile.Write(File_, string.Concat(list.Select(p => p + "\r\n")));
                    return true;
                });
            }
            catch (Exception ex) { Log.Write("stars: " + ex.Message); }
            seenOf = null;
        }

        public static void Set(IEnumerable<string> paths, bool on)
        {
            var these = paths.Where(p => !string.IsNullOrEmpty(p)).Select(p => p.Length > 3 ? p.TrimEnd('\\') : p).ToList();
            if (these.Count == 0) return;
            var set = new HashSet<string>(these, StringComparer.OrdinalIgnoreCase);
            Change(list =>
            {
                if (!on) return list.RemoveAll(set.Contains) > 0;
                var fresh = these.Where(p => !list.Contains(p, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                list.InsertRange(0, fresh);
                return fresh.Count > 0;
            });
        }

        // a file or folder went from one place to another: its star goes along, and so do the stars inside a folder
        public static void Moved(string from, string to)
        {
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || string.Equals(from, to, StringComparison.Ordinal) || !File.Exists(File_)) return;
            from = from.TrimEnd('\\'); to = to.TrimEnd('\\');
            Change(list =>
            {
                bool changed = false;
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (string.Equals(p, from, StringComparison.OrdinalIgnoreCase)) list[i] = to;
                    else if (p.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase)) list[i] = to + p.Substring(from.Length);
                    else continue;
                    changed = true;
                }
                if (changed) { var once = list.Distinct(StringComparer.OrdinalIgnoreCase).ToList(); list.Clear(); list.AddRange(once); }
                return changed;
            });
        }

        // "Star" in a right-click menu; "Unstar" when every one picked already has one
        public static ToolStripMenuItem StarItem(this ToolStrip m, IList<string> paths, float s, Action after = null)
        {
            var now = new HashSet<string>(All(), StringComparer.OrdinalIgnoreCase);
            var these = paths.ToList();
            bool all = these.Count > 0 && these.All(now.Contains);
            return m.Item(all ? "Unstar" : "Star", () => { Set(these, !all); after?.Invoke(); Changed?.Invoke(); }, s);
        }
        public static event Action Changed;
    }
}
