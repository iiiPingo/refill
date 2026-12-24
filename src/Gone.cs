using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Refill
{
    // Which files on the lists are really gone. Gone = missing while the place it was in is there to look at: a drive that is
    // unplugged, a network folder that doesn't answer or a files folder that moved says nothing about the files in it, and an
    // online-only OneDrive file is there. The disk is asked on another thread; the lists read what was found last.
    static class Gone
    {
        static readonly ConcurrentDictionary<string, bool> known = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        static readonly object gate = new object();
        static bool running; static Action again;

        public static bool Is(string path) => !string.IsNullOrEmpty(path) && known.TryGetValue(path, out bool g) && g;
        public static bool IsThere(string path) => !string.IsNullOrEmpty(path) && known.TryGetValue(path, out bool g) && !g;

        // the folders he keeps files in: a file under one is only gone while that folder is there
        public static Func<IEnumerable<string>> Roots = () => new string[0];

        // asks the disk about these; changed is called (on another thread) when something is different from last time
        public static Task Look(ICollection<string> paths, Action changed)
        {
            var roots = Known();
            lock (gate)
            {
                if (running) { again = () => Look(paths, changed); return Task.CompletedTask; }   // the newest question is asked next
                running = true;
            }
            return Task.Run(() =>
            {
                bool news = false;
                try
                {
                    var there = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in paths)
                    {
                        if (string.IsNullOrEmpty(p)) continue;
                        bool? g = Ask(p, roots, there);
                        if (g == null) { news |= known.TryRemove(p, out _); continue; }
                        if (known.TryGetValue(p, out bool was) && was == g) continue;
                        known[p] = g.Value; news = true;
                    }
                }
                catch (Exception ex) { Log.Crash(ex); }
                finally
                {
                    Action next;
                    lock (gate) { running = false; next = again; again = null; }
                    if (news) try { changed(); } catch (Exception hid) { Log.Hidden(hid); }
                    next?.Invoke();
                }
            });
        }

        // one file, now (off the window's thread)
        public static bool Missing(string path)
        {
            try { return Ask(path, Known(), new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)) == true; }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        static List<string> Known()
        {
            try { return Roots().Where(r => !string.IsNullOrWhiteSpace(r)).OrderByDescending(r => r.Length).ToList(); }
            catch (Exception hid) { Log.Hidden(hid); return new List<string>(); }
        }

        // true = gone, false = there, null = can't tell
        static bool? Ask(string path, List<string> roots, Dictionary<string, bool> there)
        {
            bool Up(string dir)
            {
                if (!there.TryGetValue(dir, out bool yes)) there[dir] = yes = Directory.Exists(dir);
                return yes;
            }
            string drive = Path.GetPathRoot(Paths.Full(path));
            if (string.IsNullOrEmpty(drive) || !Up(drive)) return null;
            try { File.GetAttributes(path); return false; }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception) { return null; }   // no right to look, a name too long
            string root = roots.FirstOrDefault(r => Paths.Under(path, r) && !Paths.Same(path, r)) ?? Top(path, drive);
            return Up(root) ? true : (bool?)null;
        }

        // the first folder on the drive: another stick with the same letter doesn't have it
        static string Top(string path, string drive)
        {
            string at = Path.GetDirectoryName(Paths.Full(path)) ?? drive;
            while (at.Length > drive.Length)
            {
                string up = Path.GetDirectoryName(at);
                if (string.IsNullOrEmpty(up) || up.TrimEnd('\\', '/').Length <= drive.TrimEnd('\\', '/').Length) return at;
                at = up;
            }
            return drive;
        }
    }
}
