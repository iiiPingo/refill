using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Refill
{
    // ---------------------------------------------------------------- where a drive's space goes: one read-only walk, no admin,
    // size on disk, junctions and links never followed, what can't be opened counted as "Couldn't read" so the parts add up.

    enum DiskCat { Windows, Apps, Games, Yours, Temp, Other }

    struct DiskEntry { public string Name; public bool Dir, Link; public long Size; public DateTime Written, Created; }   // Size = on disk, times UTC

    class DiskNode
    {
        public string Name = "";
        public long Size;
        public int Files;
        public DiskNode Parent;
        public List<DiskNode> Kids = new List<DiskNode>();   // only the folders big enough to keep
        public long Rest => Math.Max(0, Size - Kids.Sum(k => k.Size));   // files right here and folders too small to name
        public string FullPath => Parent == null ? Name : System.IO.Path.Combine(Parent.FullPath, Name);
        public DiskNode Kid(string name) => Kids.FirstOrDefault(k => string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    class DiskFile { public string Path; public long Size; public DateTime When; }

    class DiskResult
    {
        public string Root = "";
        public DateTime When;                 // UTC
        public long Total, Free;
        public long[] Cats = new long[6];     // by DiskCat, as measured
        public DiskNode Tree = new DiskNode();
        public List<DiskFile> Big = new List<DiskFile>(), Old = new List<DiskFile>();
        public List<string> Denied = new List<string>();
        public Dictionary<string, long> Folders = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);   // the folders asked for (apps and their data)

        public long Used => Math.Max(0, Total - Free);

        // the parts of the used space, adding up to it exactly: what was measured, then the rest as "couldn't read".
        // Windows links many of its own files twice, so a walk can count more than is used: that extra comes off Windows.
        public (long[] cats, long unread) Parts()
        {
            var c = (long[])Cats.Clone();
            long over = c.Sum() - Used;
            foreach (var k in new[] { DiskCat.Windows, DiskCat.Other, DiskCat.Apps, DiskCat.Yours, DiskCat.Games, DiskCat.Temp })
            {
                if (over <= 0) break;
                long take = Math.Min(over, c[(int)k]);
                c[(int)k] -= take; over -= take;
            }
            return (c, Math.Max(0, Used - c.Sum()));
        }

        public static string CatName(DiskCat c) =>
            c == DiskCat.Windows ? "Windows" : c == DiskCat.Apps ? "Apps" : c == DiskCat.Games ? "Games" :
            c == DiskCat.Yours ? "Your files" : c == DiskCat.Temp ? "Temp, caches and Recycle Bin" : "Other";
    }

    // ---------------------------------------------------------------- reading one folder
    static class DiskList
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FindData
        {
            public uint Attributes;
            public uint CreatedLow, CreatedHigh, ReadLow, ReadHigh, WrittenLow, WrittenHigh;
            public uint SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr FindFirstFileExW(string name, int level, out FindData data, int search, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool FindNextFileW(IntPtr h, out FindData data);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetCompressedFileSizeW(string name, out uint high);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool GetDiskFreeSpaceW(string root, out uint sectors, out uint bytes, out uint free, out uint total);

        static readonly bool Windows = Environment.OSVersion.Platform == PlatformID.Win32NT;

        public static int ClusterSize(string root)
        {
            try { if (Windows && GetDiskFreeSpaceW(root, out uint s, out uint b, out _, out _) && s * b > 0) return (int)(s * b); }
            catch (Exception hid) { Log.Hidden(hid); }
            return 4096;
        }

        // a tiny file lives inside the drive's own table and takes no space of its own
        static long OnDisk(long length, int cluster) => length < 680 ? 0 : (length + cluster - 1) / cluster * cluster;

        static string Long(string p) => p.StartsWith(@"\\", StringComparison.Ordinal) ? p : @"\\?\" + p;

        static DateTime Time(uint low, uint high)
        {
            long t = ((long)high << 32) | low;
            try { return t > 0 ? DateTime.FromFileTimeUtc(t) : DateTime.MinValue; } catch { return DateTime.MinValue; }
        }

        // everything in one folder; throws when the folder can't be opened
        public static List<DiskEntry> Read(string dir, int cluster)
        {
            var list = new List<DiskEntry>();
            if (!Windows)
            {
                foreach (var f in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    bool link = (f.Attributes & FileAttributes.ReparsePoint) != 0;
                    var file = f as FileInfo;
                    list.Add(new DiskEntry { Name = f.Name, Dir = file == null, Link = link, Size = file == null || link ? 0 : OnDisk(file.Length, cluster), Written = f.LastWriteTimeUtc, Created = f.CreationTimeUtc });
                }
                return list;
            }
            string prefix = dir.EndsWith("\\") ? dir : dir + "\\";
            // FindExInfoBasic (no short names), large fetch
            var h = FindFirstFileExW(Long(prefix + "*"), 1, out var d, 0, IntPtr.Zero, 2);
            if (h == new IntPtr(-1))
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 2 || err == 18) return list;   // nothing in it
                throw new UnauthorizedAccessException("can't open (" + err + ")");
            }
            try
            {
                do
                {
                    if (d.Name == "." || d.Name == "..") continue;
                    bool isDir = (d.Attributes & 0x10) != 0;
                    // a junction or a symbolic link (a "name surrogate") points somewhere else: never followed, never counted.
                    // OneDrive folders are reparse points too, but they are real folders.
                    bool link = (d.Attributes & 0x400) != 0 && (d.Reserved0 & 0x20000000) != 0;
                    long size = 0;
                    if (!isDir && !link)
                    {
                        long length = ((long)d.SizeHigh << 32) | d.SizeLow;
                        size = OnDisk(length, cluster);
                        // compressed, sparse or online-only (OneDrive): ask what it really takes
                        if ((d.Attributes & (0x800 | 0x200 | 0x1000 | 0x40000 | 0x400000)) != 0)
                        {
                            uint low = GetCompressedFileSizeW(Long(prefix + d.Name), out uint high);
                            if (low != 0xFFFFFFFF || Marshal.GetLastWin32Error() == 0) size = OnDisk(((long)high << 32) | low, cluster);
                        }
                    }
                    list.Add(new DiskEntry { Name = d.Name, Dir = isDir, Link = link, Size = size, Written = Time(d.WrittenLow, d.WrittenHigh), Created = Time(d.CreatedLow, d.CreatedHigh) });
                }
                while (FindNextFileW(h, out d));
            }
            finally { FindClose(h); }
            return list;
        }
    }

    // ---------------------------------------------------------------- the walk
    class DiskScanner
    {
        // a folder's category, by full path; everything under it takes it until a deeper rule says otherwise
        public Dictionary<string, DiskCat> Rules = new Dictionary<string, DiskCat>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public DiskCat RootCat = DiskCat.Other;
        public long KeepFolder = 32L << 20, KeepBig = 20L << 20, KeepOld = 100L << 20;
        public int KeepFiles = 200;
        public int FilesSeen;                 // for the progress line, read from the UI thread
        public long BytesSeen;

        class Frame { public DiskNode Node; public string Path; public DiskCat Cat; public bool Done; public long Own; public int OwnFiles; }

        static string Key(string p) => p.Length > 3 ? p.TrimEnd('\\', '/') : p;

        public DiskResult Run(string root, DateTime nowUtc, CancellationToken ct)
        {
            var res = new DiskResult { Root = root, When = nowUtc, Tree = new DiskNode { Name = root } };
            int cluster = DiskList.ClusterSize(root);
            var big = new SortedSet<(long size, string path, long when)>();
            var old = new SortedSet<(long size, string path, long when)>();
            var yearAgo = nowUtc.AddDays(-365);
            var stack = new Stack<Frame>();
            stack.Push(new Frame { Node = res.Tree, Path = root, Cat = Rules.TryGetValue(Key(root), out var rc) ? rc : RootCat });
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var f = stack.Pop();
                var node = f.Node;
                if (f.Done)
                {
                    node.Size = f.Own + node.Kids.Sum(k => k.Size);
                    node.Files = f.OwnFiles + node.Kids.Sum(k => k.Files);
                    if (Wanted.Contains(Key(f.Path))) res.Folders[Key(f.Path)] = node.Size;
                    // small folders are dropped by name, their bytes stay in the parent
                    node.Kids.RemoveAll(k => k.Size < KeepFolder);
                    node.Kids.Sort((a, b) => b.Size.CompareTo(a.Size));
                    continue;
                }
                List<DiskEntry> entries;
                try { entries = DiskList.Read(f.Path, cluster); }
                catch (Exception) { if (res.Denied.Count < 200) res.Denied.Add(f.Path); entries = new List<DiskEntry>(); }
                f.Done = true;
                stack.Push(f);
                long dropped = 0;
                foreach (var e in entries)
                {
                    if (e.Link) continue;
                    string path = System.IO.Path.Combine(f.Path, e.Name);
                    if (e.Dir)
                    {
                        var kid = new DiskNode { Name = e.Name, Parent = node };
                        node.Kids.Add(kid);
                        stack.Push(new Frame { Node = kid, Path = path, Cat = Rules.TryGetValue(Key(path), out var c) ? c : f.Cat });
                        continue;
                    }
                    var cat = Rules.TryGetValue(path, out var fc) ? fc : f.Cat;
                    f.Own += e.Size; f.OwnFiles++;
                    res.Cats[(int)cat] += e.Size;
                    dropped += e.Size;
                    Interlocked.Increment(ref FilesSeen);
                    if (e.Size >= KeepBig && cat != DiskCat.Windows)
                        Keep(big, (e.Size, path, e.Written.Ticks));
                    var newest = e.Written > e.Created ? e.Written : e.Created;   // a download keeps the server's old date: when it arrived counts too
                    if (e.Size >= KeepOld && (cat == DiskCat.Yours || cat == DiskCat.Other) && newest < yearAgo)
                        Keep(old, (e.Size, path, newest.Ticks));
                }
                Interlocked.Add(ref BytesSeen, dropped);
            }
            res.Big = big.Reverse().Select(x => new DiskFile { Path = x.path, Size = x.size, When = new DateTime(x.when, DateTimeKind.Utc) }).ToList();
            res.Old = old.Reverse().Select(x => new DiskFile { Path = x.path, Size = x.size, When = new DateTime(x.when, DateTimeKind.Utc) }).ToList();
            return res;
        }

        void Keep(SortedSet<(long size, string path, long when)> set, (long, string, long) item)
        {
            set.Add(item);
            if (set.Count > KeepFiles) set.Remove(set.Min);
        }
    }

    // ---------------------------------------------------------------- what grew between two looks, by name
    class DiskGrowth { public string Path; public long Grew, Now; }

    static class Growth
    {
        public static List<DiskGrowth> Since(DiskNode before, DiskNode now, long least = 100L << 20, int most = 15)
        {
            var found = new List<DiskGrowth>();
            foreach (var k in now.Kids) Walk(before.Kid(k.Name), k, least, found);
            return found.OrderByDescending(g => g.Grew).Take(most).ToList();
        }

        // name the deepest folder that explains the growth: "Videos\Captures grew 4 GB", not "Users grew 4 GB"
        static void Walk(DiskNode was, DiskNode now, long least, List<DiskGrowth> found)
        {
            long grew = now.Size - (was?.Size ?? 0);
            if (grew < least) return;
            var kids = now.Kids.Select(k => (k, old: was?.Kid(k.Name))).Where(x => x.k.Size - (x.old?.Size ?? 0) >= least).ToList();
            // a brand new folder is named as a whole
            if (was != null && kids.Sum(x => x.k.Size - (x.old?.Size ?? 0)) >= grew * 0.7)
                foreach (var x in kids) Walk(x.old, x.k, least, found);
            else found.Add(new DiskGrowth { Path = now.FullPath, Grew = grew, Now = now.Size });
        }
    }

    // ---------------------------------------------------------------- the saved looks: %APPDATA%\Refill\drives
    static class DiskStore
    {
        public static string Dir => System.IO.Path.Combine(Paths.DataDir, "drives");
        static string Id(string root) => new string(root.Where(char.IsLetterOrDigit).ToArray()) is string s && s.Length > 0 ? s : "root";
        public static string File(string root) => System.IO.Path.Combine(Dir, Id(root) + ".scan");
        const int KeepSnapshots = 10;

        public static void Save(DiskResult r)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                DataFile.Write(File(r.Root), Text(r, false));
                // one smaller copy a day, folders only, for "what grew"
                string day = System.IO.Path.Combine(Dir, Id(r.Root) + "." + r.When.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".snap");
                DataFile.Write(day, Text(r, true));
                foreach (var old in Snapshots(r.Root).Skip(KeepSnapshots)) System.IO.File.Delete(old);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        static List<string> Snapshots(string root) =>
            Directory.Exists(Dir) ? Directory.GetFiles(Dir, Id(root) + ".*.snap").OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).ToList() : new List<string>();

        public static DiskResult Load(string root) => Read(File(root));

        // the look to compare with: the oldest within the last five weeks before this one, else the newest before it
        public static DiskResult Older(DiskResult now)
        {
            var older = Snapshots(now.Root).Select(Read).Where(r => r != null && r.When < now.When.AddHours(-12)).OrderBy(r => r.When).ToList();
            return older.FirstOrDefault(r => r.When >= now.When.AddDays(-35)) ?? older.LastOrDefault();
        }

        static string Text(DiskResult r, bool treeOnly)
        {
            var sb = new StringBuilder();
            var inv = CultureInfo.InvariantCulture;
            void Line(params object[] parts) => sb.Append(string.Join("\t", parts.Select(p => Convert.ToString(p, inv).Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ')))).Append('\n');
            Line("v", 1);
            Line("root", r.Root);
            Line("when", r.When.Ticks);
            Line("space", r.Total, r.Free);
            var stack = new Stack<(DiskNode n, int depth)>();
            stack.Push((r.Tree, 0));
            while (stack.Count > 0)
            {
                var (n, depth) = stack.Pop();
                Line("d", depth, n.Size, n.Files, n.Name);
                for (int i = n.Kids.Count - 1; i >= 0; i--) stack.Push((n.Kids[i], depth + 1));
            }
            if (treeOnly) return sb.ToString();
            for (int i = 0; i < r.Cats.Length; i++) Line("cat", i, r.Cats[i]);
            foreach (var f in r.Big) Line("big", f.Size, f.When.Ticks, f.Path);
            foreach (var f in r.Old) Line("old", f.Size, f.When.Ticks, f.Path);
            foreach (var p in r.Denied) Line("no", p);
            foreach (var kv in r.Folders) Line("dir", kv.Value, kv.Key);
            return sb.ToString();
        }

        static DiskResult Read(string file)
        {
            try
            {
                if (!System.IO.File.Exists(file)) return null;
                var r = new DiskResult();
                var at = new List<DiskNode>();
                long L(string s) => long.Parse(s, CultureInfo.InvariantCulture);
                foreach (var line in System.IO.File.ReadLines(file, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    switch (p[0])
                    {
                        case "v": if (p[1] != "1") return null; break;
                        case "root": r.Root = p[1]; break;
                        case "when": r.When = new DateTime(L(p[1]), DateTimeKind.Utc); break;
                        case "space": r.Total = L(p[1]); r.Free = L(p[2]); break;
                        case "d":
                            {
                                int depth = (int)L(p[1]);
                                var n = new DiskNode { Size = L(p[2]), Files = (int)L(p[3]), Name = p[4] };
                                if (depth == 0) r.Tree = n;
                                else { n.Parent = at[depth - 1]; n.Parent.Kids.Add(n); }
                                if (at.Count > depth) at[depth] = n; else at.Add(n);
                                break;
                            }
                        case "cat": { int i = (int)L(p[1]); if (i >= 0 && i < r.Cats.Length) r.Cats[i] = L(p[2]); break; }
                        case "big": r.Big.Add(new DiskFile { Size = L(p[1]), When = new DateTime(L(p[2]), DateTimeKind.Utc), Path = p[3] }); break;
                        case "old": r.Old.Add(new DiskFile { Size = L(p[1]), When = new DateTime(L(p[2]), DateTimeKind.Utc), Path = p[3] }); break;
                        case "no": r.Denied.Add(p[1]); break;
                        case "dir": r.Folders[p[2]] = L(p[1]); break;
                    }
                }
                return r.Root.Length > 0 ? r : null;
            }
            catch (Exception ex) { Log.Write("drive scan file: " + ex.Message); return null; }
        }
    }
}
