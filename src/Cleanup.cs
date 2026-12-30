using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // ---------------------------------------------------------------- "Clean up": things worth sending to the Recycle Bin
    class Suggestion
    {
        public string Path, Category, Why, Kept;   // Kept: the copy that stays (a duplicate) or the folder it was unpacked into
        public bool IsDir;
        public long Size;
        public DateTime Modified;   // UTC
        public bool Checked;   // unticked: he picks what goes (his choice)
    }

    static class Cleanup
    {
        public const string Added = "Added by you";   // from the drive page (CleanList)
        public const string Temporary = "Temporary downloads";
        public const string Installers = "Old installers", Exports = "Old exports", Unpacked = "Zips already unpacked",
            Duplicates = "Duplicates", Lossless = "LosslessCut projects", Leftovers = "Leftovers";
        public static readonly string[] Order = { Added, Temporary, Installers, Exports, Unpacked, Duplicates, Lossless, Leftovers };

        // where to look: Downloads (and its Installers folder), the watched folders, every type folder. Top level only.
        public static List<string> Roots(Settings st)
        {
            var list = new List<string> { Paths.Downloads, System.IO.Path.Combine(Paths.Downloads, "Installers") };
            list.AddRange(st.WatchedFolders());
            if (!string.IsNullOrWhiteSpace(st.FilesRoot)) list.AddRange(st.AllTypeDirs());
            return list.Where(Directory.Exists).Select(Paths.Full).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // downloads he marked Temporary, once they're older than his Settings' days (where they are now: sorted or renamed)
        public static List<Suggestion> TempDownloads(Settings st, IEnumerable<DlItem> items, Func<DlItem, string> whereNow, DateTime nowUtc)
        {
            var found = new List<Suggestion>();
            var age = TimeSpan.FromDays(Math.Max(1, st.DlTempDays));
            foreach (var it in items.Where(x => x.Temp && x.State == "done" && x.Path.Length > 0))
            {
                var when = it.Finished == DateTime.MinValue ? it.Added : it.Finished;
                if (nowUtc - when < age) continue;
                string p = whereNow(it);
                try
                {
                    // the same size it downloaded at, so another file that took its name later is never offered
                    if (File.Exists(p) && it.Size > 0 && new FileInfo(p).Length != it.Size) continue;
                    if (File.Exists(p)) found.Add(new Suggestion { Path = p, Category = Temporary, Why = "marked temporary, downloaded " + (int)(nowUtc - when).TotalDays + " days ago", Size = new FileInfo(p).Length, Modified = when });
                    else if (Directory.Exists(p)) found.Add(new Suggestion { Path = p, IsDir = true, Category = Temporary, Why = "marked temporary, downloaded " + (int)(nowUtc - when).TotalDays + " days ago", Modified = when });
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            return found;
        }

        public static List<Suggestion> Scan(Settings st, IEnumerable<string> roots, List<string> protectedDirs, DateTime nowUtc, int days = 30, bool installersOnly = false)
        {
            var found = new List<Suggestion>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rootList = roots.ToList();
            var typeDirs = string.IsNullOrWhiteSpace(st.FilesRoot) ? new List<string>() : st.AllTypeDirs().Select(Paths.Full).ToList();
            var age = TimeSpan.FromDays(days);

            bool Skip(FileSystemInfo f)
            {
                if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) return true;
                if (f is FileInfo && FileOps.OnlineOnly(f.Attributes)) return true;   // reading it would download it, and it couldn't go to the Recycle Bin
                if (protectedDirs.Any(p => Paths.Under(f.FullName, p))) return true;
                foreach (var n in st.NeverTouch)
                    if (n.IndexOf('\\') >= 0 ? Paths.Under(f.FullName, n) : Classifier.Wildcard(n).IsMatch(f.Name)) return true;
                return false;
            }
            void Add(FileSystemInfo f, string cat, string why, long size, string kept = null)
            {
                if (!seen.Add(Paths.Full(f.FullName))) return;
                found.Add(new Suggestion { Path = f.FullName, IsDir = f is DirectoryInfo, Category = cat, Why = why, Size = size, Kept = kept, Modified = f.LastWriteTimeUtc });
            }

            var files = new List<FileInfo>();
            var dirs = new List<DirectoryInfo>();
            foreach (var r in rootList)
            {
                try
                {
                    var di = new DirectoryInfo(r);
                    files.AddRange(di.EnumerateFiles().Where(f => !Skip(f)));
                    dirs.AddRange(di.EnumerateDirectories().Where(d => !Skip(d) && !typeDirs.Any(t => Paths.Same(t, d.FullName))));
                }
                catch (Exception ex) { Log.Crash(ex); }
            }

            // old installers
            foreach (var f in files)
            {
                if (nowUtc - f.LastWriteTimeUtc <= age) continue;
                string e = f.Extension;
                bool inst = Classifier.InstallerExt.Contains(e) || (e.Equals(".exe", StringComparison.OrdinalIgnoreCase) && ExeProbe.IsInstaller(f.FullName) && !ExeProbe.IsFamily(f.FullName));
                if (inst) Add(f, Installers, "installer, " + Ago(nowUtc - f.LastWriteTimeUtc) + " old", f.Length);
            }
            if (installersOnly) return found.OrderByDescending(s => s.Size).ToList();   // the drive page and the weekly tidy: no hashing

            // old exports (his patterns, e.g. animelist_*.xml*): files and folders
            foreach (var pat in st.CleanupPatterns)
            {
                var rx = Classifier.Wildcard(pat);
                foreach (var f in files.Where(x => rx.IsMatch(x.Name) && nowUtc - x.LastWriteTimeUtc > age)) Add(f, Exports, "named like " + pat + ", " + Ago(nowUtc - f.LastWriteTimeUtc) + " old", f.Length);
                foreach (var d in dirs.Where(x => rx.IsMatch(x.Name) && nowUtc - x.LastWriteTimeUtc > age)) Add(d, Exports, "folder named like " + pat + ", " + Ago(nowUtc - d.LastWriteTimeUtc) + " old", DirSize(d));
            }

            // archives with their unpacked folder right next to them, holding everything that's in them
            foreach (var f in files.Where(x => Classifier.ArchiveExt.Contains(x.Extension)))
            {
                string stem = System.IO.Path.GetFileNameWithoutExtension(f.Name);
                if (stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) stem = stem.Substring(0, stem.Length - 4);
                string bare = System.Text.RegularExpressions.Regex.Replace(stem, @" \(\d+\)$", "");
                var places = new List<string> { f.DirectoryName };
                if (!string.IsNullOrWhiteSpace(st.FilesRoot)) places.Add(st.TargetDir(Kind.Folders));
                foreach (var name in new[] { stem, bare }.Distinct())
                foreach (var place in places)
                {
                    var d = new DirectoryInfo(System.IO.Path.Combine(place, name));
                    if (d.Exists && d.EnumerateFileSystemInfos().Any() && Holds(d, f)) { Add(f, Unpacked, "already unpacked into the " + d.Name + " folder", f.Length, d.FullName); break; }
                }
            }

            // duplicates: same size, then same SHA-256; keep the copy in a sorted folder, else the oldest
            foreach (var group in files.Where(f => f.Length > 0 && !Classifier.IsPartial(f.Name) && !seen.Contains(Paths.Full(f.FullName))).GroupBy(f => f.Length).Where(g => g.Count() > 1))
            {
                var byHash = new Dictionary<string, List<FileInfo>>();
                foreach (var f in group)
                {
                    try { string h = Convert.ToBase64String(Mover.Hash(f.FullName)); if (!byHash.TryGetValue(h, out var l)) byHash[h] = l = new List<FileInfo>(); l.Add(f); }
                    catch (Exception hid) { Log.Hidden(hid); }
                }
                foreach (var same in byHash.Values.Where(l => l.Count > 1))
                {
                    var keep = same.OrderByDescending(f => typeDirs.Any(t => Paths.Same(t, f.DirectoryName))).ThenBy(f => CopyName.IsMatch(System.IO.Path.GetFileNameWithoutExtension(f.Name))).ThenBy(f => f.CreationTimeUtc).ThenBy(f => f.Name.Length).First();
                    foreach (var f in same.Where(f => f != keep))
                        Add(f, Duplicates, "same as " + keep.Name + " in " + keep.Directory.Name, f.Length, keep.FullName);
                }
            }

            // LosslessCut project files (.llc): small, left behind after cutting a clip (his ask)
            foreach (var f in files.Where(x => x.Extension.Equals(".llc", StringComparison.OrdinalIgnoreCase)))
                Add(f, Lossless, "LosslessCut project, " + Ago(nowUtc - f.LastWriteTimeUtc) + " old", f.Length);

            // leftovers: dead partial downloads (a day old) and empty folders
            var mine = DlStore.Load().Where(x => x.Unfinished && x.Path.Length > 0).Select(x => Paths.Full(x.Path)).ToList();   // paused downloads keep their parts
            bool Ours(string p) => mine.Any(m => Paths.Same(m, p) || Paths.Same(m + ".aria2", p) || Paths.Under(p, m));
            foreach (var f in files.Where(x => Classifier.IsPartial(x.Name) && nowUtc - x.LastWriteTimeUtc > TimeSpan.FromDays(1) && !Ours(Paths.Full(x.FullName))))
                Add(f, Leftovers, "unfinished download, " + Ago(nowUtc - f.LastWriteTimeUtc) + " old", f.Length);
            foreach (var d in dirs)
            {
                // a link counts as something, and what can't be read isn't empty
                bool any = false;
                try { if (FileOps.Walk(d.FullName, f => !(any = f is FileInfo || FileOps.IsLink(f))) && !any) Add(d, Leftovers, "empty folder", 0); }
                catch (Exception hid) { Log.Hidden(hid); }
            }

            return found.OrderBy(s => Array.IndexOf(Order, s.Category)).ThenByDescending(s => s.Size).ToList();
        }

        // looked at once more just before it goes: null when the reason still holds, else why it stays
        public static string Changed(Suggestion sg)
        {
            if (sg.IsDir) return sg.Category == Leftovers && Directory.Exists(sg.Path) && FileOps.Tree(sg.Path).Any() ? "something is in it now" : null;
            if (File.Exists(sg.Path) && new FileInfo(sg.Path).Length != sg.Size) return "it changed since the look";
            if (sg.Category == Added && File.Exists(sg.Path) && File.GetLastWriteTimeUtc(sg.Path) != sg.Modified) return "it changed since you listed it";
            if (sg.Kept == null) return null;
            if (!Paths.Exists(sg.Kept)) return sg.Category == Duplicates ? "its other copy is gone" : "its unpacked folder is gone";
            return sg.Category == Duplicates && !Mover.SameContent(sg.Kept, sg.Path) ? "its other copy is different now" : null;
        }

        // every file in the archive is in the folder with the same size (a folder that only shares the name doesn't count).
        // The folder may be the archive's own top folder, or hold it. An archive that can't be read is never suggested.
        static bool Holds(DirectoryInfo folder, FileInfo archive)
        {
            try
            {
                var files = Contents(archive);
                if (files == null || files.Count == 0) return false;
                bool All(int skip) => files.All(e =>
                {
                    var parts = e.name.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Where(x => x != ".").ToArray();
                    if (parts.Length <= skip || parts.Contains("..") || parts.Any(x => x.IndexOf(':') >= 0)) return false;
                    var f = new FileInfo(System.IO.Path.Combine(new[] { folder.FullName }.Concat(parts.Skip(skip)).ToArray()));
                    return f.Exists && (e.size < 0 || f.Length == e.size);
                });
                if (All(0)) return true;
                string top = files[0].name.Split('/')[0] + "/";
                return files.All(e => e.name.StartsWith(top, StringComparison.Ordinal)) && All(1);
            }
            catch { return false; }
        }

        // the files in an archive and their sizes; null when they can't be listed
        static List<(string name, long size)> Contents(FileInfo archive)
        {
            var files = new List<(string name, long size)>();
            if (archive.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using (var zip = new ZipArchive(archive.OpenRead(), ZipArchiveMode.Read))
                    foreach (var e in zip.Entries)
                    {
                        string n = e.FullName.Replace('\\', '/');
                        if (!n.EndsWith("/")) files.Add((n, e.Length));
                    }
                return files;
            }
            bool tarball = Regex.IsMatch(archive.Name, @"\.(tar(\.\w+)?|tgz|tbz2)$", RegexOptions.IgnoreCase);
            string tool = tarball ? Unpack.TarTool() : Unpack.Tool();   // 7-Zip only sees the .tar inside a .tar.gz
            return tool != null && Unpack.ListFiles(tool, archive.FullName, (n, size) => files.Add((n, size))) ? files : null;
        }

        // "x - Copy", "x (2)", "Copy of x": the copy, not the original
        static readonly System.Text.RegularExpressions.Regex CopyName = new System.Text.RegularExpressions.Regex(@"( - Copy( \(\d+\))?$| \(\d+\)$|^Copy of )", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static long DirSize(DirectoryInfo d)
        {
            return Math.Max(0, FileOps.WholeSize(d.FullName));
        }

        public static string Ago(TimeSpan t) =>
            t.TotalDays >= 365 ? (int)(t.TotalDays / 365) + (t.TotalDays >= 730 ? " years" : " year") :
            t.TotalDays >= 60 ? (int)(t.TotalDays / 30) + " months" :
            t.TotalDays >= 1 ? (int)t.TotalDays + ((int)t.TotalDays == 1 ? " day" : " days") : t.TotalHours >= 1 ? (int)t.TotalHours + ((int)t.TotalHours == 1 ? " hour" : " hours") : "less than an hour";

        public static string Size(long b) =>
            b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB" :
            b >= 1L << 20 ? (b / (double)(1L << 20)).ToString("0", CultureInfo.InvariantCulture) + " MB" :
            b >= 1024 ? (b / 1024) + " KB" : b > 0 ? "under 1 KB" : "empty";
    }

    // ---------------------------------------------------------------- files he listed on Clean up himself (the drive page)
    // cleanlist.txt in the data folder: size \t last written \t path, in the order he added them. Nothing is moved or deleted.
    static class CleanList
    {
        static string File_ => System.IO.Path.Combine(Paths.DataDir, "cleanlist.txt");
        const string Lock = "Local\\Refill.CleanList.v1";

        // why this file can't be listed, or null. It reads the disk: off the window's thread
        public static string Refusal(FileOps ops, string path, DiskApp owner)
        {
            if (owner != null) return "It's part of " + owner.Name + ", which can stop working without it. Uninstall that instead.";
            if (!File.Exists(path)) return "It isn't there anymore.";
            return DeleteFiles.Refusal(ops, path) ?? (!ops.RefillLeaves(path, out string why) && ops.MayChange(path, out why) ? null : why);
        }

        static List<Suggestion> Read(string text)
        {
            var list = new List<Suggestion>();
            foreach (var line in text.Split('\n'))
            {
                var p = line.TrimEnd('\r').Split('\t');
                if (p.Length < 3 || p[2].Length == 0 || !long.TryParse(p[0], out long size) || !long.TryParse(p[1], out long ticks) || ticks < 0 || ticks > DateTime.MaxValue.Ticks) continue;
                if (list.Any(x => Paths.Same(x.Path, p[2]))) continue;
                list.Add(new Suggestion { Path = p[2], Size = size, Modified = new DateTime(ticks, DateTimeKind.Utc), Category = Cleanup.Added, Why = "you listed it", Checked = true });
            }
            return list;
        }
        static string Text(IEnumerable<Suggestion> list) => string.Concat(list.Select(x => x.Size + "\t" + x.Modified.Ticks + "\t" + x.Path + "\n"));

        // how many are new on the list
        public static int Add(IEnumerable<string> paths)
        {
            int n = 0;
            DataFile.Change(File_, Lock, now =>
            {
                n = 0;
                var list = Read(now);
                foreach (var p in paths)
                {
                    var f = new FileInfo(p);
                    if (!f.Exists) continue;
                    if (list.RemoveAll(x => Paths.Same(x.Path, p)) == 0) n++;   // listed before: it takes the file as it is now
                    list.Add(new Suggestion { Path = f.FullName, Size = f.Length, Modified = f.LastWriteTimeUtc });
                }
                return Text(list);
            });
            return n;
        }

        public static void Remove(IEnumerable<string> paths) => DataFile.Change(File_, Lock, now => Text(Read(now).Where(x => !paths.Any(p => Paths.Same(p, x.Path)))));

        // the ones still there and the same. Gone or changed ones leave the list; one on an unplugged drive waits for it
        public static List<Suggestion> Load()
        {
            var show = new List<Suggestion>();
            try
            {
                if (!File.Exists(File_)) return show;
                DataFile.Change(File_, Lock, now =>
                {
                    show.Clear();
                    var keep = new List<Suggestion>();
                    foreach (var x in Read(now))
                    {
                        var f = new FileInfo(x.Path);
                        if (f.Exists) { if (f.Length == x.Size && f.LastWriteTimeUtc == x.Modified) { keep.Add(x); show.Add(x); } }
                        else if (!Gone.Missing(x.Path)) keep.Add(x);
                    }
                    return Text(keep);
                });
            }
            catch (Exception ex) { Log.Write("clean up list: " + ex.Message); }
            return show;
        }
    }

    // ---------------------------------------------------------------- files the watcher saw and left alone (for the "Left alone" page)
    // left.txt in the data folder: ticks \t size \t path \t why, newest first, at most 300. Written by the watcher, read by the window.
    class LeftEntry { public DateTime When; public long Size; public string Path, Why; }

    static class LeftStore
    {
        public static string File => System.IO.Path.Combine(Paths.DataDir, "left.txt");
        static readonly string[] Boring = { "hidden or system file", "not there", "already sorted" };

        public static bool Worth(string why) => !Boring.Contains(why);

        public static List<LeftEntry> Load(string file = null)
        {
            var list = new List<LeftEntry>();
            try
            {
                file = file ?? File;
                if (!System.IO.File.Exists(file)) return list;
                foreach (var line in System.IO.File.ReadAllLines(file, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p.Length < 4 || !long.TryParse(p[0], out long t) || !long.TryParse(p[1], out long size)) continue;
                    list.Add(new LeftEntry { When = new DateTime(t, DateTimeKind.Utc), Size = size, Path = p[2], Why = p[3] });
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
            return list;
        }

        public static void Save(IEnumerable<LeftEntry> entries, string file = null)
        {
            try
            {
                file = file ?? File;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
                var lines = entries.OrderByDescending(e => e.When).Take(300)
                    .Select(e => e.When.Ticks + "\t" + e.Size + "\t" + e.Path + "\t" + (e.Why ?? "").Replace('\t', ' ').Replace('\n', ' '));
                string tmp = file + ".tmp";
                System.IO.File.WriteAllLines(tmp, lines, new UTF8Encoding(false));
                if (System.IO.File.Exists(file)) System.IO.File.Replace(tmp, file, null); else System.IO.File.Move(tmp, file);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // the watcher's view: add or update one, drop the ones that are gone
        public static void Record(string path, long size, string why, DateTime when) => Change(() =>
        {
            var list = Load().Where(e => !Paths.Same(e.Path, path) && Paths.Exists(e.Path)).ToList();
            list.Add(new LeftEntry { When = when, Size = size, Path = path, Why = why });
            Save(list);
        });

        public static void Forget(string path) => Change(() => Save(Load().Where(e => !Paths.Same(e.Path, path))));

        // the watcher adds, the window takes off: one at a time
        static void Change(Action f)
        {
            try { DataFile.Locked("Local\\Refill.Left.v1", 10000, () => { f(); return 0; }); }
            catch (Exception ex) { Log.Write("left alone list: " + ex.Message); }
        }
    }
}
