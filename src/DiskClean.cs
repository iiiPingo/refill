using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Refill
{
    // ---------------------------------------------------------------- the useless stuff: caches, temp files, crash reports and
    // old installers. A look lists exactly what would go; only that list goes, to the Recycle Bin, and anything changed in the
    // last day or open in a program is left where it is. Refill never empties the Recycle Bin and never uninstalls.

    class CleanFile { public string Path; public long Size; }

    class CleanKind
    {
        public string Key, Title, Why;
        public List<CleanFile> Files = new List<CleanFile>();
        public List<string> Blocked = new List<string>();   // programs to close first; their caches aren't listed
        public long Size => Files.Sum(f => f.Size);
    }

    class CleanSpec
    {
        public string Key, Title, Why;
        public List<(string folder, string process, string app)> Places = new List<(string, string, string)>();
    }

    static class DiskClean
    {
        public static readonly TimeSpan MinAge = TimeSpan.FromHours(24);

        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

        public static List<CleanSpec> Specs()
        {
            string local = F(Environment.SpecialFolder.LocalApplicationData), roaming = F(Environment.SpecialFolder.ApplicationData),
                common = F(Environment.SpecialFolder.CommonApplicationData), windows = F(Environment.SpecialFolder.Windows), home = F(Environment.SpecialFolder.UserProfile);
            var list = new List<CleanSpec>();
            CleanSpec New(string key, string title, string why) { var s = new CleanSpec { Key = key, Title = title, Why = why }; list.Add(s); return s; }
            void At(CleanSpec s, string root, string sub, string process = null, string app = null)
            {
                if (!string.IsNullOrEmpty(root)) s.Places.Add((Path.Combine(root, sub.Replace('\\', Path.DirectorySeparatorChar)), process, app));
            }

            var temp = New("temp", "Temporary files", "Files programs left behind. Anything from the last day or in use stays.");
            // a TEMP pointed somewhere odd (a drive, the profile) is never cleaned
            string mine = Path.GetTempPath().TrimEnd('\\', '/');
            if (Path.GetFileName(mine).IndexOf("tmp", StringComparison.OrdinalIgnoreCase) >= 0 || Path.GetFileName(mine).IndexOf("temp", StringComparison.OrdinalIgnoreCase) >= 0) temp.Places.Add((mine, null, null));
            At(temp, windows, "Temp");

            var web = New("browser", "Browser caches", "Saved copies of pages and pictures, downloaded again when needed. Passwords, bookmarks and history stay.");
            foreach (var (dir, process, app) in new[] { (@"Google\Chrome\User Data", "chrome", "Chrome"), (@"Microsoft\Edge\User Data", "msedge", "Edge"), (@"BraveSoftware\Brave-Browser\User Data", "brave", "Brave") })
            {
                string user = string.IsNullOrEmpty(local) ? "" : Path.Combine(local, dir.Replace('\\', Path.DirectorySeparatorChar));
                if (!Directory.Exists(user)) continue;
                foreach (var profile in Folders(user).Where(p => Path.GetFileName(p) == "Default" || Path.GetFileName(p).StartsWith("Profile ", StringComparison.Ordinal)))
                    foreach (var cache in new[] { "Cache", "Code Cache", "GPUCache" }) At(web, profile, cache, process, app);
            }
            if (!string.IsNullOrEmpty(local))
            {
                foreach (var profile in Folders(Path.Combine(local, "Mozilla", "Firefox", "Profiles"))) At(web, profile, "cache2", "firefox", "Firefox");
                At(web, local, @"Opera Software\Opera Stable\Cache", "opera", "Opera");
            }

            var shader = New("shader", "Shader caches", "The graphics driver builds these again. A game may stutter for a moment the first time.");
            foreach (var sub in new[] { @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"AMD\DxCache", @"AMD\DxcCache", @"AMD\GLCache", "D3DSCache" }) At(shader, local, sub);
            At(shader, home, @"AppData\LocalLow\Intel\ShaderCache");

            var crash = New("crash", "Crash reports", "Reports about crashes that already happened. Nothing uses them.");
            At(crash, local, "CrashDumps");
            foreach (var root in new[] { local, common })
                foreach (var sub in new[] { @"Microsoft\Windows\WER\ReportArchive", @"Microsoft\Windows\WER\ReportQueue" }) At(crash, root, sub);

            var apps = New("apps", "App caches", "Copies some apps keep to start faster. They fetch them again when needed.");
            foreach (var cache in new[] { "Cache", "Code Cache", "GPUCache" }) At(apps, roaming, @"discord\" + cache, "Discord", "Discord");
            foreach (var cache in new[] { "Cache", "CachedData", "GPUCache" }) At(apps, roaming, @"Code\" + cache, "Code", "VS Code");
            At(apps, local, "npm-cache", "node", "Node");
            At(apps, local, @"pip\cache");
            At(apps, local, @"Yarn\Cache", "node", "Node");
            return list;
        }

        static IEnumerable<string> Folders(string dir)
        {
            try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : new string[0]; }
            catch (Exception) { return new string[0]; }
        }

        public static bool Running(string process)
        {
            try
            {
                var found = Process.GetProcessesByName(process);
                foreach (var p in found) p.Dispose();
                return found.Length > 0;
            }
            catch (Exception) { return false; }
        }

        static DateTime Newest(FileSystemInfo f) => f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc;

        // never touched: his Never list, linked folders (look only) and folders Refill keeps out of
        public static bool Kept(Settings st, string path)
        {
            if (st.Linked.Any(l => Paths.Under(path, l.Path))) return true;
            string name = Path.GetFileName(path);
            return st.NeverTouch.Any(n => n.IndexOf('\\') >= 0 ? Paths.Under(path, n) : Classifier.Wildcard(n).IsMatch(name));
        }

        public static List<CleanKind> Look(Settings st, DateTime nowUtc, CancellationToken ct = default(CancellationToken), List<CleanSpec> specs = null, Func<string, bool> running = null)
        {
            running = running ?? Running;
            var list = new List<CleanKind>();
            foreach (var spec in specs ?? Specs())
            {
                var kind = new CleanKind { Key = spec.Key, Title = spec.Title, Why = spec.Why };
                foreach (var (folder, process, app) in spec.Places)
                {
                    if (!Directory.Exists(folder)) continue;
                    if (process != null && running(process)) { if (!kind.Blocked.Contains(app)) kind.Blocked.Add(app); continue; }
                    Walk(st, new DirectoryInfo(folder), nowUtc, kind.Files, ct);
                }
                kind.Files.Sort((a, b) => b.Size.CompareTo(a.Size));
                list.Add(kind);
            }
            return list;
        }

        static void Walk(Settings st, DirectoryInfo root, DateTime nowUtc, List<CleanFile> into, CancellationToken ct)
        {
            var stack = new Stack<DirectoryInfo>();
            if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return;
            stack.Push(root);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                FileSystemInfo[] entries;
                try { entries = stack.Pop().GetFileSystemInfos(); }
                catch (Exception) { continue; }   // can't be opened: left alone
                foreach (var e in entries)
                {
                    try
                    {
                        if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;   // never through a junction or link
                        if (e is DirectoryInfo d) { stack.Push(d); continue; }
                        var f = (FileInfo)e;
                        if (nowUtc - Newest(f) < MinAge || Kept(st, f.FullName)) continue;
                        into.Add(new CleanFile { Path = f.FullName, Size = f.Length });
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
                }
            }
        }

        // old installers, found by Clean up's own rules
        public static CleanKind Installers(Settings st, List<string> protectedDirs, DateTime nowUtc, IEnumerable<string> roots = null)
        {
            var kind = new CleanKind { Key = "installers", Title = "Old installers", Why = "Setup files older than 30 days. The programs they installed stay." };
            foreach (var s in Cleanup.Scan(st, roots ?? Cleanup.Roots(st), protectedDirs, nowUtc, 30, true))
                if (!s.IsDir && !Kept(st, s.Path)) kind.Files.Add(new CleanFile { Path = s.Path, Size = s.Size });
            return kind;
        }

        // ------------------------------------------------------------ to the Recycle Bin
        public class Done { public int Gone, InUse, NoRoom; public long Freed; }

        // in use by some program right now? Asking to write as well catches a running program or a loaded dll, which
        // would otherwise open for reading and could be moved while it runs
        static bool InUse(FileInfo f)
        {
            try { using (new FileStream(f.FullName, FileMode.Open, f.IsReadOnly ? FileAccess.Read : FileAccess.ReadWrite, FileShare.None)) return false; }
            catch (Exception) { return true; }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileOp
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom, pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref FileOp op);

        // one call for many files (thousands one by one would take minutes)
        static void RecycleBatch(List<string> paths)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            var op = new FileOp { wFunc = 3, pFrom = string.Join("\0", paths) + "\0\0", fFlags = 0x4 | 0x10 | 0x40 | 0x400 | 0x4000 };   // silent, undo, never delete for good
            SHFileOperationW(ref op);
        }

        public static Done Recycle(Settings st, IEnumerable<CleanFile> files, DateTime nowUtc, Action<List<string>> send = null, CancellationToken ct = default(CancellationToken))
        {
            var done = new Done();
            var room = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var batch = new List<CleanFile>();
            void Flush()
            {
                if (batch.Count == 0) return;
                var paths = batch.Select(b => b.Path).ToList();
                if (send != null) send(paths);
                else
                {
                    RecycleBatch(paths);
                    // one that stopped the batch: the rest go one at a time
                    foreach (var p in paths.Where(File.Exists)) Native.Recycle(p);
                }
                foreach (var b in batch)
                    if (!File.Exists(b.Path)) { done.Gone++; done.Freed += b.Size; } else done.InUse++;
                batch.Clear();
            }
            foreach (var f in files)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var info = new FileInfo(f.Path);
                    // checked again at the last moment: gone, changed since the look, a link, or his to keep
                    if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || nowUtc - Newest(info) < MinAge || Kept(st, f.Path)) continue;
                    if (InUse(info)) { done.InUse++; continue; }
                    // filling the bin past its size makes Windows delete for good, the newest or what was there before:
                    // only what still fits beside what is in it goes
                    string drive = Path.GetPathRoot(info.FullName);
                    if (!room.TryGetValue(drive, out long left))
                    {
                        left = Native.RecycleBinRoom(info.FullName);
                        if (left != long.MaxValue) left = Math.Max(0, left - BinBytes(drive));
                        room[drive] = left;
                    }
                    bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
                    if (windows && (info.FullName.Length >= 260 || !Native.CanRecycle(info.FullName)) || info.Length > left) { done.NoRoom++; continue; }
                    room[drive] = left - info.Length;
                    batch.Add(new CleanFile { Path = info.FullName, Size = info.Length });
                    if (batch.Count >= 100) Flush();
                }
                catch (Exception hid) { Log.Hidden(hid); done.InUse++; }
            }
            Flush();
            return done;
        }

        // ------------------------------------------------------------ the Recycle Bin itself: looked at, never emptied
        [StructLayout(LayoutKind.Sequential)]
        struct BinInfo { public int cbSize; public long i64Size, i64NumItems; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BinInfo32 { public int cbSize; public long i64Size, i64NumItems; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")] static extern int QueryBin64(string root, ref BinInfo info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHQueryRecycleBinW")] static extern int QueryBin32(string root, ref BinInfo32 info);

        public static long BinBytes(string root)
        {
            try
            {
                if (Environment.OSVersion.Platform != PlatformID.Win32NT) return 0;
                if (IntPtr.Size == 8) { var a = new BinInfo { cbSize = Marshal.SizeOf(typeof(BinInfo)) }; return QueryBin64(root, ref a) == 0 ? a.i64Size : 0; }
                var b = new BinInfo32 { cbSize = Marshal.SizeOf(typeof(BinInfo32)) };
                return QueryBin32(root, ref b) == 0 ? b.i64Size : 0;
            }
            catch (Exception hid) { Log.Hidden(hid); return 0; }
        }
    }

    // ---------------------------------------------------------------- the weekly tidy: off until he turns it on; it only names
    // what could go, and nothing leaves until he presses Recycle on the list
    static class Tidy
    {
        public const long WorthTelling = 300L << 20;
        static string StateFile => Path.Combine(Paths.DataDir, "tidy.txt");
        static string AskFile => Path.Combine(Paths.DataDir, "tidy-show.txt");

        public static bool Due(DateTime nowUtc)
        {
            try
            {
                if (!File.Exists(StateFile)) return true;
                return !long.TryParse(File.ReadAllText(StateFile).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long t) || nowUtc - new DateTime(t, DateTimeKind.Utc) >= TimeSpan.FromDays(7);
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        public static void Looked(DateTime nowUtc)
        {
            try { DataFile.Write(StateFile, nowUtc.Ticks.ToString(CultureInfo.InvariantCulture)); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // the popup's two lines, or null when there isn't enough to bother him with
        public static (string title, string sub)? Words(IEnumerable<CleanKind> kinds)
        {
            var some = kinds.Where(k => k.Size > 0).OrderByDescending(k => k.Size).ToList();
            long total = some.Sum(k => k.Size);
            if (total < WorthTelling) return null;
            return ("Weekly tidy: " + Cleanup.Size(total) + " could go", string.Join(", ", some.Take(3).Select(k => k.Title.ToLowerInvariant() + " " + Cleanup.Size(k.Size))));
        }

        // the watcher asks the window to open on the Clean list
        public static void AskShow() { try { DataFile.Write(AskFile, "1"); } catch (Exception hid) { Log.Hidden(hid); } }
        public static bool TakeShow()
        {
            try { if (!File.Exists(AskFile)) return false; File.Delete(AskFile); return true; }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }
    }
}
