using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Refill
{
    // "Free the archive while it unpacks", for when there isn't room for both. Off until he turns it on, and asked every time.
    // The archive keeps its length and its list of files; the bytes of each file that is out become a hole, which gives the
    // room back. A file's bytes go only after the file is written, flushed, in its final place, read back from the disk with
    // the right checksum, and noted in a log that is flushed too. So at every moment each file is whole in the folder, whole
    // in the archive, or both, and Extract on the same archive carries on after a stop, a crash or a power cut.
    // Only ordinary zips, whole or cut into .zip.001, .zip.002...: there every file stands alone.
    static class Shrink
    {
        public const string Suffix = " (not finished)", PartPrefix = "~refill-free-";
        internal static Action<string> Step;     // tests: called at every point where the power could go
        const long Hole = 64 << 10;              // Windows gives room back in pieces of this size
        const long BigOne = 1 << 20, BatchBytes = 16 << 20;
        const int BatchFiles = 256;

        static void At(string point) => Step?.Invoke(point);

        // ------------------------------------------------------------ may it, and does it fit
        sealed class Job : IDisposable
        {
            public string Archive, Dir;
            public List<string> Files;
            public HeldParts Held;
            public FastZip Zip;
            public string Key;
            public ShrinkLog Log;                // an earlier try that didn't finish, or null
            public bool NoHoles;                 // carried on after he moved the archive to a drive that can't free pieces
            public HashSet<int> Gone = new HashSet<int>();   // files whose part of the archive is empty already
            public string Root;                  // no notes, but the folder was found: files that are empty in the archive are whole in it
            public void Dispose() { Held?.Dispose(); Zip = null; }
        }

        static bool RightName(string first, out List<string> parts)
        {
            parts = null;
            var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(first ?? ""), @"^(.*\.zip)(?:\.(0*1))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            parts = ArchiveSet.Parts(first).Select(Paths.Full).ToList();
            if (!m.Groups[2].Success) return parts.Count == 1;   // .z01 + .zip: 7-Zip's work
            // all of these are deleted at the end, so only the very names that follow the first one, .001 .002 .003, and none
            // that is empty: x.zip.00 or x.zip.01 beside them is something else
            var there = new HashSet<string>(parts.Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            parts = new List<string> { Paths.Full(first) };
            string dir = Path.GetDirectoryName(parts[0]), n;
            for (int i = 2; there.Contains(n = m.Groups[1].Value + "." + i.ToString().PadLeft(m.Groups[2].Length, '0')); i++)
                if (new FileInfo(WebMark.Long(Path.Combine(dir, n))).Length > 0) parts.Add(Path.Combine(dir, n));
            return true;
        }

        // OneDrive copies what changes in its folders, so the half-empty archive could take the place of the whole one online
        static bool InOneDrive(string path)
        {
            string real = Disk.Real(path);
            return DeleteFiles.OneDriveDirs().Any(d => Paths.Under(path, d) || Paths.Under(real, Disk.Real(d)));
        }

        // change: held so nobody else can change, move or delete it. why: said in the window
        static Job Open(string archive, string dir, bool change, out string why)
        {
            why = null;
            var j = new Job { Archive = Paths.Full(ArchiveSet.First(archive)) };
            j.Dir = dir != null ? Paths.Full(dir) : Path.GetDirectoryName(j.Archive);
            bool ok = false;
            try
            {
                if (Environment.OSVersion.Platform != PlatformID.Win32NT || !RightName(j.Archive, out j.Files)) { why = "only ordinary ZIP archives can be freed while they unpack"; return null; }
                string gone = ArchiveSet.Missing(j.Archive);
                if (gone != null) { why = gone + " is missing"; return null; }
                if (change && InOneDrive(j.Archive)) { why = Path.GetFileName(j.Archive) + " is in OneDrive, which would copy the half-empty archive. Move it out of OneDrive first"; return null; }
                j.Held = HeldParts.Open(j.Files, change, out why);
                if (j.Held == null) return null;
                j.Zip = FastZip.Read(j.Held.Reader, j.Archive);
                if (j.Zip == null || j.Zip.Entries.All(e => e.Folder) || !Tight(j.Zip)) { why = "only ordinary ZIP archives can be freed while they unpack"; return null; }
                j.Key = KeyOf(j.Held, j.Zip.ListAt);
                var logs = ShrinkLog.All().Where(l => l.Key == j.Key).ToList();
                if (logs.Count > 0 || j.Held.Sparse) FindGone(j);
                j.Log = Matching(logs, j);
                if (j.Log == null && j.Gone.Count > 0) j.Root = FindRoot(j);
                string into = j.Log?.Where ?? j.Root;
                if (into != null) j.Dir = Path.GetDirectoryName(into);
                else if (change && InOneDrive(j.Dir)) { why = "\"" + Path.GetFileName(j.Dir) + "\" is in OneDrive. Pick a folder outside it"; return null; }
                ok = true;
                return j;
            }
            finally { if (!ok) j.Dispose(); }
        }

        // (4: the mark that some zips start with)
        // nothing sizeable in it that its list doesn't account for: that would be lost with the archive
        static bool Tight(FastZip z)
        {
            long first = z.Entries.Min(e => e.At);
            return first <= 4 && z.Entries.All(e => e.Limit - e.At - e.Packed - 30 - Encoding.UTF8.GetByteCount(e.Name) <= 2 * Hole);
        }

        // the list of files and what follows it: it is never freed, so it names this archive wherever it is moved
        static string KeyOf(HeldParts held, long listAt)
        {
            using (var sha = SHA256.Create())
            using (var s = held.Reader())
            {
                var size = BitConverter.GetBytes(held.Length);
                sha.TransformBlock(size, 0, 8, null, 0);
                s.Position = listAt;
                var b = new byte[1 << 16];
                for (int n; (n = s.Read(b, 0, b.Length)) > 0;) sha.TransformBlock(b, 0, n, null, 0);
                sha.TransformFinalBlock(b, 0, 0);
                return string.Concat(sha.Hash.Select(x => x.ToString("x2")));
            }
        }

        static void FindGone(Job j)
        {
            using (var s = j.Held.Reader())
                for (int i = 0; i < j.Zip.Entries.Count; i++) if (!j.Zip.Entries[i].Folder && Emptied(s, j.Zip.Entries[i])) j.Gone.Add(i);
        }

        // the notes about this very archive, not about a whole copy of it: the same file, or one with holes where files were.
        // With several half-empty copies, the notes that fit its holes best
        static ShrinkLog Matching(List<ShrinkLog> logs, Job j) =>
            logs.FirstOrDefault(l => l.Ids[0] == j.Held.Ids[0])
            ?? logs.Where(l => l.Done.Keys.Any(j.Gone.Contains)).OrderBy(l => l.Done.Keys.Count(i => !j.Gone.Contains(i)) + j.Gone.Count(i => !l.Done.ContainsKey(i))).FirstOrDefault();

        // the notes are lost: the folder counts only when a file that is empty in the archive is whole in it
        static string FindRoot(Job j)
        {
            string name = NameOf(j.Zip, j.Archive, out string prefix) + Suffix;
            if (!Directory.Exists(j.Dir)) return null;
            foreach (var d in Directory.GetDirectories(j.Dir))
            {
                string n = Path.GetFileName(d);
                if (!n.StartsWith(name, StringComparison.OrdinalIgnoreCase) || n.Length > name.Length && n[name.Length] != ' ' || FileOps.IsLink(d)) continue;
                foreach (int i in j.Gone)
                {
                    var e = j.Zip.Entries[i]; string file = Path.Combine(d, Rel(e, prefix));
                    if (e.Size > 0 && !FileOps.ThroughLink(Path.GetDirectoryName(file), d) && Whole(file, e, null)) return d;
                }
            }
            return null;
        }

        // the archive's own single top folder is the folder itself, not a folder in a folder
        static string NameOf(FastZip zip, string archive, out string prefix)
        {
            string top = zip.Entries[0].Name.Split('/')[0];
            prefix = zip.Entries.All(e => e.Name.StartsWith(top + "/", StringComparison.Ordinal) || e.Folder && e.Name == top) ? top + "/" : "";
            return prefix.Length > 0 ? top : Unpack.BaseName(archive);
        }
        static string Rel(FastArchive.Entry e, string prefix) => e.Name.Length <= prefix.Length ? "" : e.Name.Substring(prefix.Length).Replace('/', '\\');

        // it is there, and it is what the zip says it is: by its checksum, read from the disk
        static bool Whole(string file, FastArchive.Entry e, Func<bool> stop)
        {
            try
            {
                var f = new FileInfo(WebMark.Long(file));
                return f.Exists && f.Length == e.Size && !FileOps.IsLink(f) && !FileOps.OnlineOnly(f.Attributes) && Disk.Crc(file, e.Size, stop) == e.Crc;
            }
            catch (IOException hid) { Log.Hidden(hid); return false; }
            catch (UnauthorizedAccessException hid) { Log.Hidden(hid); return false; }
        }

        internal static bool Emptied(Stream s, FastArchive.Entry e)
        {
            var b = new byte[30];
            s.Position = e.At;
            int got = 0; for (int n; got < 30 && (n = s.Read(b, got, 30 - got)) > 0;) got += n;   // in a split archive one read ends where the part does
            return got == 30 && b.All(x => x == 0);
        }

        // an archive that isn't as it was, and what is known about it
        public sealed class Half
        {
            public string Folder;   // where the files are that are out; null: Refill has no notes and can't find it
            public int Empty;       // how many files have nothing left in the archive
            public string Busy;     // it can't be looked at now, and why
        }

        // An unpack of this archive that stopped halfway, or null
        public static Half Look(string archive, string into = null)
        {
            try
            {
                string first = Paths.Full(ArchiveSet.First(archive));
                if (Environment.OSVersion.Platform != PlatformID.Win32NT || !RightName(first, out var files) || !File.Exists(first)) return null;
                using (var h = HeldParts.Open(files, false, out string why))
                {
                    if (h == null) return why == null || !why.EndsWith(HeldParts.InUse, StringComparison.Ordinal) ? null
                        : new Half { Busy = ShrinkLog.All().Any(l => l.Parts.Any(f => Paths.Same(f, first)) && l.Live) ? "it's being unpacked right now" : why };
                    if (!h.Sparse && !ShrinkLog.Any) return null;
                }
                using (var j = Open(archive, into, false, out _))
                {
                    if (j == null || j.Log == null && j.Gone.Count == 0) return null;
                    return new Half { Folder = j.Log == null ? j.Root : j.Log.Keep ? null : j.Log.Where, Empty = j.Gone.Count };
                }
            }
            catch (Exception hid) { Log.Hidden(hid); return null; }
        }
        public static string Unfinished(string archive) => Look(archive)?.Folder;

        // what every other way of opening it says
        public static string HalfOut(string archive)
        {
            var h = Look(archive);
            return h == null ? null : h.Busy ?? (h.Folder != null ? "part of it is already out, in \"" + Path.GetFileName(h.Folder) + "\". Extract it to carry on"
                : EmptyWords(h.Empty) + ". Extract it to get the rest");
        }
        public static string EmptyWords(int n) => (n == 1 ? "1 file in it is" : n + " files in it are") + " empty (an unpack that stopped, or an unfinished download)";

        // Can it be done for this archive, here, now? Null when it can; needs: the most room it takes at any moment
        public static string WhyNot(string archive, string dir, out long needs)
        {
            needs = 0;
            try
            {
                using (var j = Open(archive, dir, true, out string why)) return why ?? Fits(j, j.Zip.Entries.Where(e => !e.Folder), out needs);
            }
            catch (Exception ex) { return ex.Message; }
        }

        // first: files that are out already and are freed before the rest is taken out
        static string Fits(Job j, IEnumerable<FastArchive.Entry> left, out long needs, IEnumerable<FastArchive.Entry> first = null)
        {
            needs = 0;
            bool old = j.Log != null || j.Gone.Count > 0;
            string no = Native.VolumeOf(j.Archive) != Native.VolumeOf(j.Dir) ? "the archive is on another drive" : j.Held.CantFree();
            if (no != null && !old) return no;
            // sparse already (some download programs make them so) or squeezed by Windows: freeing it gives back less than it looks
            if (!old && j.Held.OnDisk + (1 << 20) < j.Held.Length) return "Windows keeps the archive compressed, so freeing it gains too little";
            needs = no != null || j.NoHoles ? left.Sum(Room) : Needs(left, j.Held, j.Gone.Select(i => j.Zip.Entries[i]), first);
            long free = Unpack.FreeBytes(j.Dir);
            if (free < 0) return "Refill can't tell how much room is left";
            return needs <= free - Unpack.KeepFree ? null : "not enough disk space" + (j.NoHoles ? " (it needs " : ", even when the archive is freed on the way (that needs ") + Fmt.Bytes(needs + Unpack.KeepFree) + ", " + Fmt.Bytes(free) + " is free)";
        }

        // the big ones first, the biggest at the start while there is most room; then the small ones as they lie, so their
        // bytes are freed in whole pieces
        static List<List<FastArchive.Entry>> Batches(IEnumerable<FastArchive.Entry> left)
        {
            var all = left.ToList(); var res = new List<List<FastArchive.Entry>>();
            foreach (var e in all.Where(Alone).OrderByDescending(e => e.Packed).ThenBy(e => e.At)) res.Add(new List<FastArchive.Entry> { e });
            List<FastArchive.Entry> now = null; long bytes = 0;
            foreach (var e in all.Where(e => !Alone(e)).OrderBy(e => e.At))
            {
                if (now == null || now.Count >= BatchFiles || bytes + e.Size > BatchBytes) { res.Add(now = new List<FastArchive.Entry>()); bytes = 0; }
                now.Add(e); bytes += e.Size;
            }
            return res;
        }
        static bool Alone(FastArchive.Entry e) => e.Packed >= BigOne || e.Size >= BatchBytes / 2;

        static long Room(FastArchive.Entry e) => (e.Size + 4095) / 4096 * 4096 + 2048;   // its own clusters, and its line in the drive's table

        internal static long Needs(IEnumerable<FastArchive.Entry> left, HeldParts held, IEnumerable<FastArchive.Entry> gone, IEnumerable<FastArchive.Entry> first)
        {
            long used = 0, most = 0; var holes = new Holes(held);
            var empty = new HashSet<FastArchive.Entry>(gone);
            foreach (var e in empty) holes.Add(e.At, e.Limit);
            if (first != null) foreach (var e in first.Where(e => !empty.Contains(e))) used -= holes.Add(e.At, e.Limit);
            foreach (var b in Batches(left))
            {
                used += b.Sum(Room);
                most = Math.Max(most, used);
                foreach (var e in b) used -= holes.Add(e.At, e.Limit);
            }
            return most;
        }

        // which bytes are free, in one line over all the parts; counts only whole pieces, as Windows does
        sealed class Holes
        {
            readonly HeldParts held;
            readonly SortedDictionary<long, long> all = new SortedDictionary<long, long>();   // from -> to
            readonly Dictionary<long, long> ends = new Dictionary<long, long>();              // to -> from
            public Holes(HeldParts held) { this.held = held; }

            // the room it gives back, with the holes that touch it
            public long Add(long from, long to)
            {
                long before = 0, a = from, b = to;
                if (ends.TryGetValue(from, out long left)) { before += held.Whole(left, from, Hole); a = left; ends.Remove(from); all.Remove(left); }
                if (all.TryGetValue(to, out long right)) { before += held.Whole(to, right, Hole); b = right; ends.Remove(right); all.Remove(to); }
                all[a] = b; ends[b] = a;
                Last = (a, b);
                return held.Whole(a, b, Hole) - before;
            }
            public (long from, long to) Last;
        }

        // ------------------------------------------------------------ the work
        // Held from the first look to the last: the caller has asked him. Error says what is where when it stops halfway
        public static UnpackResult Run(string archive, string dir, ArchiveProgress p)
        {
            var r = new UnpackResult();
            Job j = null;
            try
            {
                j = Open(archive, dir, true, out string why);
                if (j == null) { r.Error = why; return r; }
                new Worker(j, p ?? new ArchiveProgress(), r).Go();
            }
            catch (Exception ex) { Log.Write("freeing unpack: " + ex); r.Folder = null; r.Error = r.Error ?? Said(ex); }
            finally { j?.Dispose(); }
            return r;
        }

        static string Said(Exception ex)
        {
            int code = ex is System.ComponentModel.Win32Exception w ? w.NativeErrorCode : ex.HResult & 0xFFFF;
            return code == 112 || code == 39 ? "not enough disk space" : ex.Message.TrimEnd('.');
        }

        sealed class Stop : Exception { public Stop(string why) : base(why) { } }

        sealed class Worker
        {
            readonly Job j; readonly ArchiveProgress p; readonly UnpackResult r; readonly FastZip zip;
            readonly List<string> placed = new List<string>();               // files this run put there
            readonly List<(int i, string rel)> pending = new List<(int i, string rel)>();   // out and checked, not noted yet
            readonly byte[] buffer = new byte[1 << 18];
            readonly Holes holes;
            readonly Dictionary<FastArchive.Entry, int> number = new Dictionary<FastArchive.Entry, int>();
            ShrinkLog log; string root, prefix = ""; byte[] mark; bool freed; long at; int lost; string lostName;
            bool keep;                                                       // nothing shows that Refill emptied it: the rest is taken out, the archive stays
            readonly List<int> bad = new List<int>();                        // damaged in the archive, so they stay there
            HashSet<string> taken;
            bool all;                                                        // everything that could come out is out
            bool made;                                                       // the folder is this run's own

            public Worker(Job j, ArchiveProgress p, UnpackResult r) { this.j = j; this.p = p; this.r = r; zip = j.Zip; holes = new Holes(j.Held); for (int i = 0; i < zip.Entries.Count; i++) number[zip.Entries[i]] = i; }

            string PartFile => Path.Combine(root, PartPrefix + log.Id);
            string Full(string rel) => Path.Combine(root, rel);
            string Rel(FastArchive.Entry e) => Shrink.Rel(e, prefix);
            IEnumerable<FastArchive.Entry> Of(IEnumerable<int> some) => some.Select(i => zip.Entries[i]);

            bool Halt() => p.Cancelled || Unpack.Full(j.Dir);
            void Going() { if (p.Cancelled) throw new Stop(null); if (Unpack.Full(j.Dir)) throw new Stop("not enough disk space"); }
            void Bytes(int n) => p.At(at += n);

            public void Go()
            {
                mark = WebMark.Read(j.Archive);
                string name = NameOf(zip, j.Archive, out prefix);
                log = j.Log;
                bool lostNotes = log == null && j.Gone.Count > 0;
                keep = log != null ? log.Keep : lostNotes && j.Root == null;
                j.NoHoles = keep || j.Held.CantFree() != null;
                freed = !keep && (log != null && log.Done.Count > 0 || j.Gone.Count > 0);
                var files = Enumerable.Range(0, zip.Entries.Count).Where(i => !zip.Entries[i].Folder).ToList();
                var left = new List<int>(); var good = new List<(int i, string rel)>();
                try
                {
                    if (lostNotes)
                    {
                        if (keep && files.All(j.Gone.Contains)) throw new Stop("every file in it is already empty, so there is nothing to take out");
                        log = ShrinkLog.Begin(j.Key, j.Root ?? Unpack.Unique(j.Dir, name + Suffix), name, j.Held.Paths, j.Held.Ids, keep);
                    }
                    if (log != null)
                    {
                        root = log.Where;
                        if (Directory.Exists(root)) Straight();
                        p.Start(files.Sum(i => zip.Entries[i].Size) * 2);
                        if (File.Exists(WebMark.Long(PartFile))) DeleteOwn(PartFile);
                        foreach (int i in files) Again(i, good, left);
                    }
                    else { left = files; p.Start(files.Sum(i => zip.Entries[i].Size) * 2); }

                    if (left.Count > 0)
                    {
                        // once something is freed, what is out already goes first (below) and only then is the room looked at:
                        // on a nearly full disk that is the room it takes
                        string no = freed && good.Count > 0 ? null : Fits(j, Of(left), out _, Of(good.Select(x => x.i)));
                        if (no != null) throw new Stop(no);
                        // all of it, before the first byte goes
                        p.Current = "Checking the archive first";
                        var set = new HashSet<FastArchive.Entry>(Of(left));
                        if (!zip.Test(() => p.Cancelled, p, set.Contains, at))
                        {
                            if (p.Cancelled) throw new Stop(null);
                            if (!freed && !keep) throw new Stop("it's damaged, so Refill left it as it is");
                            using (var s = j.Held.Reader())   // one bad file doesn't keep the others in
                                foreach (int i in left)
                                {
                                    if (p.Cancelled) throw new Stop(null);
                                    if (!zip.Check(s, zip.Entries[i], buffer)) bad.Add(i);
                                }
                            left = left.Except(bad).ToList();
                        }
                        at += set.Sum(e => e.Size);
                    }

                    if (log == null)
                    {
                        root = Unpack.Unique(j.Dir, name + Suffix);
                        log = ShrinkLog.Begin(j.Key, root, name, j.Held.Paths, j.Held.Ids, false);
                        At("log begun");
                    }
                    else log.Reopen(j.Held.Paths, j.Held.Ids);

                    if (good.Count > 0)   // noted before, or found out and whole: their bytes go (again)
                    {
                        pending.AddRange(good.Where(x => !log.Done.ContainsKey(x.i)));
                        foreach (var x in good.Where(x => log.Done.ContainsKey(x.i))) { if (p.Cancelled) throw new Stop(null); Free(zip.Entries[x.i]); }
                        Commit();
                        foreach (var x in good) j.Gone.Add(x.i);   // freed just now, so their room is in what the drive says it has
                        string no = left.Count == 0 ? null : Fits(j, Of(left), out _);
                        if (no != null) throw new Stop(no);
                    }
                    MakeFolders();
                    DlKeep.Add(root); foreach (var f in j.Files) DlKeep.Add(f);   // the sorter leaves both where they are
                    At("folder made");

                    using (var from = j.Held.Reader())
                        foreach (var b in Batches(Of(left)))
                        {
                            foreach (var e in b) One(from, e, number[e]);
                            Commit();
                        }
                    all = true;
                    if (bad.Count > 0 && !keep) throw new Stop((bad.Count == 1 ? "\"" + Path.GetFileName(zip.Entries[bad[0]].Name) + "\" is" : bad.Count + " files (\"" + Path.GetFileName(zip.Entries[bad[0]].Name) + "\" is one) are") + " damaged in the archive");
                    Finish(name);
                }
                catch (Exception ex) { Halted(ex, files.Count); }
                finally { log?.Dispose(); }
            }

            // no way in through a link someone put there meanwhile
            void Straight()
            {
                foreach (var d in Folders().Select(Full).Concat(new[] { root }))
                    if (Directory.Exists(WebMark.Long(d)) && FileOps.IsLink(d)) throw new Stop("\"" + Path.GetFileName(d) + "\" in its folder is now a link to another place");
            }

            // the same for one folder, right before something is put in it
            void Straight(string dir)
            {
                if (Directory.Exists(root) && FileOps.IsLink(root) || FileOps.ThroughLink(dir, root)) throw new Stop("\"" + Path.GetFileName(dir) + "\" in its folder is now a link to another place");
            }

            IEnumerable<string> Folders()
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in zip.Entries)
                {
                    string d = e.Folder ? Rel(e) : Path.GetDirectoryName(Rel(e));
                    for (; !string.IsNullOrEmpty(d) && set.Add(d); d = Path.GetDirectoryName(d)) { }
                }
                return set.OrderBy(d => d.Length).ToList();
            }

            void MakeFolders()
            {
                made = !freed;
                if (!Directory.Exists(root)) Unpack.MakeTemp(root);
                foreach (var d in Folders()) Directory.CreateDirectory(WebMark.Long(Full(d)));
                Straight();
            }

            // one file of an earlier try: whole in its place, still in the archive, or gone from both (he moved or changed it).
            // The notes only say where to look: what counts is the checksum on the disk, and whether the archive still has it
            void Again(int i, List<(int i, string rel)> good, List<int> left)
            {
                if (p.Cancelled) throw new Stop(null);
                var e = zip.Entries[i];
                bool noted = log.Done.TryGetValue(i, out string rel);
                if (!noted) rel = Rel(e);
                p.Current = e.Name;
                if (Whole(Full(rel), e, () => p.Cancelled) || !noted && (rel = Renamed(i, rel)) != null)
                {
                    string file = Full(rel);
                    if (mark != null && WebMark.Read(file) == null && !WebMark.Put(file, mark)) Log.Write("couldn't mark " + e.Name + " as downloaded");
                    p.At(at += e.Size);
                    good.Add((i, rel));
                    return;
                }
                if (p.Cancelled) throw new Stop(null);   // not looked at to the end
                if (!j.Gone.Contains(i)) { left.Add(i); return; }
                lost++; lostName = lostName ?? e.Name;
                Log.Write("already out, and moved or changed since: " + e.Name);
            }

            // it came out as "name (2)" because something of his had its name, and the note about that is lost. Never one that
            // belongs to another file of the archive
            string Renamed(int i, string rel)
            {
                var e = zip.Entries[i]; string dir = Path.GetDirectoryName(Full(rel));
                if (!j.Gone.Contains(i) && !File.Exists(WebMark.Long(Full(rel))) || !Directory.Exists(WebMark.Long(dir))) return null;
                if (taken == null) taken = new HashSet<string>(zip.Entries.Select(Rel).Concat(log.Done.Values), StringComparer.OrdinalIgnoreCase);
                string stem = Path.GetFileNameWithoutExtension(rel) + " (", end = ")" + Path.GetExtension(rel);
                foreach (var f in Directory.EnumerateFiles(WebMark.Long(dir)))
                {
                    string n = Path.GetFileName(f), at = Path.Combine(Path.GetDirectoryName(rel), n);
                    if (n.Length <= stem.Length + end.Length || !n.StartsWith(stem, StringComparison.OrdinalIgnoreCase) || !n.EndsWith(end, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!n.Substring(stem.Length, n.Length - stem.Length - end.Length).All(char.IsDigit) || taken.Contains(at) || !Whole(Full(at), e, () => p.Cancelled)) continue;
                    taken.Add(at);
                    return at;
                }
                return null;
            }

            void One(Stream from, FastArchive.Entry e, int i)
            {
                Going();
                long free = Unpack.FreeBytes(j.Dir);
                if (free >= 0 && free < Room(e) + Unpack.KeepFree / 2) throw new Stop("not enough disk space");
                p.Current = e.Name;
                string part = WebMark.Long(PartFile);
                At("before " + e.Name);
                Straight(root);
                if (!zip.TakeOut(from, e, part, mark, buffer, Halt, Bytes)) { Going(); throw new Stop("\"" + Path.GetFileName(e.Name) + "\" didn't come out right"); }
                At("flushed " + e.Name);
                string to = Full(Rel(e));
                Straight(Path.GetDirectoryName(to));
                for (int tries = 0; !Native.MoveFileEx(part, WebMark.Long(to), Native.MOVEFILE_WRITE_THROUGH); tries++)   // never over anything
                {
                    int err = Marshal.GetLastWin32Error();
                    if (File.Exists(WebMark.Long(to)) || Directory.Exists(WebMark.Long(to))) to = Mover.FreeName(Path.GetDirectoryName(to), Path.GetFileName(to));
                    else if (tries >= 26) throw new System.ComponentModel.Win32Exception(err);
                    else System.Threading.Thread.Sleep(Math.Min(250, 10 << Math.Min(tries, 5)));   // an antivirus still looking at it
                }
                placed.Add(to);
                At("placed " + e.Name);
                uint crc;
                try { crc = Disk.Crc(to, e.Size, () => p.Cancelled); } catch (IOException) when (p.Cancelled) { throw new Stop(null); }
                if (crc != e.Crc) throw new Stop("\"" + Path.GetFileName(e.Name) + "\" didn't read back right from the disk");
                At("checked " + e.Name);
                pending.Add((i, to.Substring(root.Length + 1)));
            }

            // notes what is out, then frees it. In this order, always
            void Commit()
            {
                if (pending.Count == 0) return;
                if (p.Cancelled) throw new Stop(null);   // nothing is freed after Cancel
                foreach (var x in pending)
                {
                    var f = new FileInfo(WebMark.Long(Full(x.rel)));
                    if (!f.Exists || f.Length != zip.Entries[x.i].Size) throw new Stop("\"" + f.Name + "\" was taken away right after it came out (by an antivirus?)");
                }
                log.Note(pending);
                At("noted");
                freed = !keep;
                foreach (var x in pending) Free(zip.Entries[x.i]);
                pending.Clear();
                At("freed");
            }

            void Free(FastArchive.Entry e)
            {
                if (j.NoHoles) return;
                holes.Add(e.At, e.Limit);
                var (from, to) = holes.Last;   // out to the edges of its pieces, where the neighbours are free as well
                j.Held.Free(Math.Max(from, e.At - Hole), Math.Min(to, e.Limit + Hole));
                At("hole");
            }

            void Finish(string name)
            {
                foreach (var e in zip.Entries.Where(x => x.Folder && x.When != null).OrderByDescending(x => x.Name.Length))
                    try { Directory.SetLastWriteTimeUtc(WebMark.Long(Full(Rel(e))), e.When.Value); } catch (Exception hid) { Log.Hidden(hid); }
                string said = null;
                if (!log.Removing || Paths.Same(root, log.Root))
                {
                    string final = Unpack.Unique(Path.GetDirectoryName(root), log.Name);
                    log.Last(final);
                    At("before the rename");
                    DlKeep.Add(final);
                    try { Unpack.Patiently(() => Directory.Move(root, final), () => !Directory.Exists(final)); root = final; }
                    catch (Exception ex) { Log.Write("the finished folder keeps its name: " + ex.Message); said = "Its folder keeps \"" + Suffix.Trim() + "\" in its name, because something in it is open."; }
                    At("renamed");
                }
                r.Folder = root;
                p.At(p.Total);
                if (keep)
                {
                    log.Remove();
                    int n = lost + bad.Count;
                    r.Note = (n == 1 ? "\"" + Path.GetFileName(lostName ?? zip.Entries[bad[0]].Name) + "\" is" : n + " files are") + " not in it: nothing whole was left of " + (n == 1 ? "it" : "them") + " in the archive. The archive stays as it was.";
                    return;
                }
                if (!j.Held.Delete(() => At("part deleted"))) said = "The emptied archive couldn't be deleted. It has nothing in it any more.";
                else { log.Remove(); At("log gone"); }
                if (lost > 0) said = (lost == 1 ? "\"" + Path.GetFileName(lostName) + "\" was" : lost + " files were") + " already out and moved or changed since, so Refill left " + (lost == 1 ? "it" : "them") + " alone.";
                r.Note = said;
            }

            void Halted(Exception ex, int count)
            {
                string why = ex is Stop ? ex.Message : Said(ex);
                bool cancelled = p.Cancelled;
                if (!(ex is Stop)) Log.Write("freeing unpack stopped: " + ex);
                if (root != null && log != null) try { if (File.Exists(WebMark.Long(PartFile))) DeleteOwn(PartFile); } catch (Exception hid) { Log.Hidden(hid); }
                r.Folder = null;
                // checked but not noted yet: worth keeping
                pending.RemoveAll(x => { var f = new FileInfo(WebMark.Long(Full(x.rel))); return !f.Exists || f.Length != zip.Entries[x.i].Size; });
                if (freed && pending.Count > 0) try { log.Note(pending); pending.Clear(); } catch (Exception hid) { Log.Hidden(hid); }
                if (!freed)
                {
                    if (log != null) TakeBack();
                    r.Cancelled = cancelled; r.Error = cancelled ? "cancelled" : why;
                    return;
                }
                r.Halfway = true; r.Cancelled = false;
                string so = log.Done.Count + " of " + count + " files are out, in \"" + Path.GetFileName(root) + "\". " + (all && bad.Count > 0 ? "The archive stays, with nothing else left in it." : "The rest is still in the archive: extract it again to carry on.");
                r.Error = (cancelled || string.IsNullOrEmpty(why) ? "" : char.ToUpperInvariant(why[0]) + why.Substring(1) + ". ") + so;
            }

            // nothing was freed: only what this run made goes again, and the archive is as it was
            void TakeBack()
            {
                foreach (var f in placed) try { DeleteOwn(f); } catch (Exception hid) { Log.Hidden(hid); }
                if (made)
                    foreach (var d in Folders().Reverse().Select(Full).Concat(new[] { root }))
                        try { Directory.Delete(WebMark.Long(d)); } catch (Exception hid) { Log.Hidden(hid); }   // only when it's empty
                if (!Directory.Exists(root)) log.Remove();
            }

            static void DeleteOwn(string file)
            {
                string f = WebMark.Long(file);
                if ((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, FileAttributes.Normal);
                File.Delete(f);
            }
        }

        // At a start: an unpack that was all done but for deleting the emptied archive. The same files only, by Windows' own number
        public static void Sweep()
        {
            try
            {
                foreach (var l in ShrinkLog.All().Where(l => l.Removing))
                {
                    bool all = true;
                    for (int i = l.Parts.Count - 1; i >= 0 && !l.Keep; i--)
                    {
                        if (!File.Exists(WebMark.Long(l.Parts[i]))) continue;
                        using (var one = HeldParts.Open(new[] { l.Parts[i] }, true, out _))
                        {
                            if (one == null) { all = false; continue; }   // open somewhere: the next start
                            if (one.Ids[0] == l.Ids[i] && !one.Delete(null)) all = false;
                        }
                    }
                    if (!all) continue;
                    if (Directory.Exists(l.Root) && !Paths.Exists(l.Final)) try { DlKeep.Add(l.Final); Directory.Move(l.Root, l.Final); } catch (Exception hid) { Log.Hidden(hid); }
                    l.Remove();
                }
            }
            catch (Exception ex) { Log.Write("emptied archives: " + ex.Message); }
        }
    }

    // What a freeing unpack has done, one line at a time, each flushed to the disk and with its own checksum: a line cut
    // short by a power cut, and anything after it, doesn't count
    sealed class ShrinkLog : IDisposable
    {
        static string Folder => Path.Combine(Paths.DataDir, "unpack-free");
        static readonly UTF8Encoding Plain = new UTF8Encoding(false);

        string file; long good; FileStream open;
        public string Id, Key, Root, Name, Final;
        public readonly List<string> Parts = new List<string>(), Ids = new List<string>();
        public readonly Dictionary<int, string> Done = new Dictionary<int, string>();   // which file of the zip -> where it is, in Root
        public bool Keep;                                                               // the archive isn't Refill's to empty or delete
        public bool Removing => Final != null;                                          // everything is out; only the archive is left to delete
        public string Where => Final == null || Directory.Exists(Root) ? Root : Final;

        // an unpack is writing in it at this moment
        public bool Live { get { try { using (new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) return false; } catch (IOException) { return true; } } }

        public static bool Any { get { try { return Directory.Exists(Folder) && Directory.EnumerateFiles(Folder, "*.log").Any(); } catch (Exception hid) { Refill.Log.Hidden(hid); return false; } } }

        public static List<ShrinkLog> All()
        {
            var res = new List<ShrinkLog>();
            if (!Any) return res;
            foreach (var f in Directory.GetFiles(Folder, "*.log"))
                try { var l = Load(f); if (l != null) res.Add(l); } catch (Exception hid) { Refill.Log.Hidden(hid); }
            return res;
        }

        static uint Sum(string s) { var b = Plain.GetBytes(s); return FastArchive.Crc.Add(0, b, b.Length); }

        static ShrinkLog Load(string f)
        {
            byte[] raw;
            using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { raw = new byte[s.Length]; int n = 0, k; while (n < raw.Length && (k = s.Read(raw, n, raw.Length - n)) > 0) n += k; }
            var l = new ShrinkLog { file = f, Id = Path.GetFileNameWithoutExtension(f) };
            int from = 0;
            for (int to; (to = Array.IndexOf(raw, (byte)'\n', from)) >= 0; from = to + 1)
            {
                string line = Plain.GetString(raw, from, to - from);
                if (line.Length < 10 || line[8] != ' ' || !uint.TryParse(line.Substring(0, 8), System.Globalization.NumberStyles.HexNumber, null, out uint sum) || Sum(line.Substring(9)) != sum) break;
                var v = line.Substring(9).Split('\t');
                if (v[0] == "key") l.Key = v[1];
                else if (v[0] == "root") { l.Root = v[1]; l.Name = v[2]; }
                else if (v[0] == "part") { l.Parts.Add(v[1]); l.Ids.Add(v[2]); }
                else if (v[0] == "parts") { l.Parts.Clear(); l.Ids.Clear(); for (int i = 1; i + 1 < v.Length; i += 2) { l.Parts.Add(v[i]); l.Ids.Add(v[i + 1]); } }   // moved since
                else if (v[0] == "keep") l.Keep = true;
                else if (v[0] == "done") l.Done[int.Parse(v[1])] = v[2];
                else if (v[0] == "final") l.Final = v[1];
                l.good = to + 1;
            }
            return l.Key != null && l.Root != null && l.Parts.Count > 0 ? l : null;
        }

        public static ShrinkLog Begin(string key, string root, string name, IList<string> parts, IList<string> ids, bool keep)
        {
            Directory.CreateDirectory(Folder);
            var l = new ShrinkLog { Id = Guid.NewGuid().ToString("N").Substring(0, 8), Key = key, Root = root, Name = name, Keep = keep };
            l.file = Path.Combine(Folder, l.Id + ".log");
            l.open = new FileStream(l.file, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            l.Parts.AddRange(parts); l.Ids.AddRange(ids);
            l.Write(new[] { "root\t" + root + "\t" + name }.Concat(parts.Select((f, i) => "part\t" + f + "\t" + ids[i])).Concat(keep ? new[] { "keep" } : new string[0]).Concat(new[] { "key\t" + key }));
            return l;
        }

        // to write on: what a power cut left unreadable at its end goes first. paths, ids: where the archive is now
        public void Reopen(IList<string> paths, IList<string> ids)
        {
            if (open != null) return;   // just begun
            open = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.Read);
            open.SetLength(good);
            open.Position = good;
            if (paths.SequenceEqual(Parts) && ids.SequenceEqual(Ids)) return;
            Write(new[] { "parts\t" + string.Join("\t", paths.Select((x, i) => x + "\t" + ids[i])) });
            Parts.Clear(); Parts.AddRange(paths); Ids.Clear(); Ids.AddRange(ids);
        }

        void Write(IEnumerable<string> lines)
        {
            var b = Plain.GetBytes(string.Concat(lines.Select(x => Sum(x).ToString("x8") + " " + x + "\n")));
            open.Write(b, 0, b.Length);
            open.Flush(true);
        }

        public void Note(List<(int i, string rel)> files)
        {
            Write(files.Select(x => "done\t" + x.i + "\t" + x.rel));
            foreach (var x in files) Done[x.i] = x.rel;
        }

        public void Last(string final) { Write(new[] { "final\t" + final }); Final = final; }

        public void Remove()
        {
            Dispose();
            try { File.Delete(file); } catch (Exception hid) { Refill.Log.Hidden(hid); }
        }

        public void Dispose() { open?.Dispose(); open = null; }
    }

    // The files of one archive, read as one long file. Held (change: true) nobody else can write, move or delete them, and
    // pieces can be freed; otherwise only looked at
    sealed class HeldParts : IDisposable
    {
        readonly List<SafeFileHandle> handles = new List<SafeFileHandle>();
        readonly List<long> starts = new List<long>();
        readonly List<bool> sparse = new List<bool>();
        public readonly List<string> Paths = new List<string>(), Ids = new List<string>();
        public long Length { get; private set; }
        public bool Sparse { get; private set; }          // one of them has holes, or may have
        public const string InUse = " is open in another program";
        internal static uint Share = 0;                   // nobody reads it meanwhile: they'd get zeros. Tests look on

        public static HeldParts Open(IList<string> files, bool change, out string why)
        {
            why = null;
            var h = new HeldParts(); bool ok = false;
            try
            {
                foreach (var f in files)
                {
                    string name = Path.GetFileName(f);
                    SafeFileHandle x = null; int err = 0;
                    for (int i = 0; i < (change ? 20 : 3); i++)   // an antivirus or the search index lets go in a moment
                    {
                        x = Native.CreateFile(WebMark.Long(f), change ? Native.GENERIC_READ | Native.GENERIC_WRITE | DELETE : Native.GENERIC_READ, change ? Share : 7u, IntPtr.Zero, Native.OPEN_EXISTING, change ? 0x00200000u : 0, IntPtr.Zero);
                        if (!x.IsInvalid) break;
                        err = Marshal.GetLastWin32Error(); x.Dispose();
                        if (err != 32 && err != 33) break;
                        System.Threading.Thread.Sleep(100);
                    }
                    if (x.IsInvalid) { why = err == 32 || err == 33 ? name + InUse : err == 5 ? name + " is read-only, or Windows doesn't let Refill change it" : err == 2 || err == 3 ? name + " isn't there any more" : new System.ComponentModel.Win32Exception(err).Message; return null; }
                    h.handles.Add(x);
                    if (!GetFileInformationByHandle(x, out var i1)) { why = new System.ComponentModel.Win32Exception().Message; return null; }
                    h.Sparse |= (i1.Attributes & (uint)FileAttributes.SparseFile) != 0;
                    if (change)
                    {
                        if ((i1.Attributes & (uint)FileAttributes.ReparsePoint) != 0 || FileOps.OnlineOnly((FileAttributes)i1.Attributes)) { why = name + " is a link, or kept in OneDrive"; return null; }
                        if ((i1.Attributes & (uint)FileAttributes.ReadOnly) != 0) { why = name + " is read-only"; return null; }
                        if (i1.Links > 1) { why = name + " has a second name somewhere (a torrent program's copy?), and that would be emptied too"; return null; }
                    }
                    h.Paths.Add(f); h.Ids.Add(i1.Volume.ToString("x8") + "-" + ((long)i1.IndexHigh << 32 | i1.IndexLow).ToString("x16"));
                    h.starts.Add(h.Length); h.sparse.Add(false);
                    h.Length += (long)i1.SizeHigh << 32 | i1.SizeLow;
                }
                ok = true;
                return h;
            }
            finally { if (!ok) h.Dispose(); }
        }

        long End(int i) => i + 1 < starts.Count ? starts[i + 1] : Length;

        // why holes can't be made in it, or null
        public string CantFree()
        {
            const string no = "that only works on this PC's own NTFS drives";
            string root = Path.GetPathRoot(Paths[0]);
            if (root.StartsWith(@"\\") || new DriveInfo(root).DriveType == DriveType.Network) return no;
            return handles.All(h => GetVolumeInformationByHandle(h, null, 0, IntPtr.Zero, IntPtr.Zero, out uint can, null, 0) && (can & 0x40) != 0) ? null : no;
        }

        public long OnDisk => Paths.Sum(f =>
        {
            uint low = GetCompressedFileSize(WebMark.Long(f), out uint high);
            return low == uint.MaxValue && Marshal.GetLastWin32Error() != 0 ? 0 : (long)high << 32 | low;
        });

        // how much of from..to is whole pieces, counted in each file by itself
        public long Whole(long from, long to, long piece)
        {
            long sum = 0;
            for (int i = 0; i < starts.Count; i++)
            {
                long a = Math.Max(from, starts[i]) - starts[i], b = Math.Min(to, End(i)) - starts[i];
                if (b > a) sum += Math.Max(0, b / piece * piece - (a + piece - 1) / piece * piece);
            }
            return sum;
        }

        public void Free(long from, long to)
        {
            for (int i = 0; i < starts.Count; i++)
            {
                long a = Math.Max(from, starts[i]) - starts[i], b = Math.Min(to, End(i)) - starts[i];
                if (b <= a) continue;
                if (!sparse[i])
                {
                    if (!DeviceIoControl(handles[i], 0x900C4, null, 0, IntPtr.Zero, 0, out _, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();   // FSCTL_SET_SPARSE
                    sparse[i] = true;
                }
                if (!DeviceIoControl(handles[i], 0x980C8, new[] { a, b }, 16, IntPtr.Zero, 0, out _, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();   // FSCTL_SET_ZERO_DATA
            }
        }

        // the very files that are held, the last part first: with the first one there, the set can still be opened
        public bool Delete(Action each)
        {
            bool all = true;
            for (int i = handles.Count - 1; i >= 0; i--)
            {
                int yes = 1;
                if (!SetFileInformationByHandle(handles[i], 4, ref yes, 1)) { all = false; break; }   // FileDispositionInfo
                handles[i].Dispose();
                each?.Invoke();
            }
            return all;
        }

        public Stream Reader() => new Joined(this);
        public void Dispose() { foreach (var h in handles) h.Dispose(); }

        // reads at its own place, so several can read at once
        sealed class Joined : Stream
        {
            readonly HeldParts h; long at;
            public Joined(HeldParts h) { this.h = h; }
            public override int Read(byte[] b, int o, int n)
            {
                if (n <= 0 || at >= h.Length) return 0;
                int i = h.starts.BinarySearch(at); if (i < 0) i = ~i - 1;
                while (h.End(i) == h.starts[i]) i++;   // an empty part
                int got = Disk.Read(h.handles[i], b, o, (int)Math.Min(n, h.End(i) - at), at - h.starts[i]);
                at += got;
                return got;
            }
            public override long Position { get => at; set => at = value; }
            public override long Length => h.Length;
            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Seek(long o, SeekOrigin w) => at = w == SeekOrigin.Begin ? o : w == SeekOrigin.Current ? at + o : h.Length + o;
            public override void Flush() { }
            public override void SetLength(long v) => throw new NotSupportedException();
            public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
        }

        const uint DELETE = 0x10000;
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct Info { public uint Attributes; public long Created, Accessed, Written; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandle(SafeFileHandle h, out Info info);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFileInformationByHandle(SafeFileHandle h, int what, ref int data, int size);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetVolumeInformationByHandleW")]
        static extern bool GetVolumeInformationByHandle(SafeFileHandle h, StringBuilder name, int size, IntPtr serial, IntPtr longest, out uint can, StringBuilder system, int systemSize);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, long[] ask, int askSize, IntPtr answer, int answerSize, out int got, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetCompressedFileSizeW")] static extern uint GetCompressedFileSize(string file, out uint high);
    }

    static class Disk
    {
        public static unsafe int Read(SafeFileHandle h, byte[] b, int o, int n, long at)
        {
            fixed (byte* p = b) return Read(h, p + o, n, at);
        }

        static unsafe int Read(SafeFileHandle h, byte* p, int n, long at)
        {
            var where = new System.Threading.NativeOverlapped { OffsetLow = (int)at, OffsetHigh = (int)(at >> 32) };
            if (ReadFile(h, p, n, out int got, ref where)) return got;
            int err = Marshal.GetLastWin32Error();
            if (err == 38) return 0;   // the end
            throw new IOException(new System.ComponentModel.Win32Exception(err).Message, unchecked((int)0x80070000) | err);
        }

        // where a path really leads, past links; what isn't there yet is looked at from the nearest folder that is
        public static string Real(string path)
        {
            string rest = "";
            for (string p = Paths.Full(path); p != null; rest = Path.Combine(Path.GetFileName(p), rest), p = Path.GetDirectoryName(p))
                using (var h = Native.CreateFile(WebMark.Long(p), 0, 7, IntPtr.Zero, Native.OPEN_EXISTING, 0x02000000, IntPtr.Zero))
                {
                    if (h.IsInvalid) continue;
                    var b = new StringBuilder(32768);
                    uint n = GetFinalPathNameByHandle(h, b, (uint)b.Capacity, 0);
                    if (n == 0 || n >= b.Capacity) break;
                    string s = b.ToString();
                    s = s.StartsWith(@"\\?\UNC\") ? @"\\" + s.Substring(8) : s.StartsWith(@"\\?\") ? s.Substring(4) : s;
                    return rest.Length == 0 ? s : Path.Combine(s, rest);
                }
            return path;
        }
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW")] static extern uint GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, uint size, uint flags);

        // the checksum of a file as it is on the disk itself: past Windows' memory, which still has what was meant to be written
        public static unsafe uint Crc(string file, long size, Func<bool> stop)
        {
            const int Piece = 1 << 20;
            using (var h = Open(file))
            {
                var room = VirtualAlloc(IntPtr.Zero, (IntPtr)Piece, 0x3000, 4);   // it wants memory that starts on a page
                if (room == IntPtr.Zero) throw new OutOfMemoryException();
                try
                {
                    var b = new byte[Piece]; uint crc = 0; long at = 0;
                    while (at < size)
                    {
                        if (stop != null && stop()) throw new IOException("stopped");
                        int n = Read(h, (byte*)room, Piece, at);
                        if (n == 0) break;
                        Marshal.Copy(room, b, 0, n);
                        crc = FastArchive.Crc.Add(crc, b, n);
                        at += n;
                        if (n < Piece) break;
                    }
                    if (at != size) throw new IOException(Path.GetFileName(file) + " is shorter than it should be");
                    return crc;
                }
                finally { VirtualFree(room, IntPtr.Zero, 0x8000); }
            }
        }

        static SafeFileHandle Open(string file)
        {
            for (int i = 0; ; i++)
            {
                var h = Native.CreateFile(WebMark.Long(file), Native.GENERIC_READ, 7, IntPtr.Zero, Native.OPEN_EXISTING, 0x20000000 | 0x08000000, IntPtr.Zero);   // no buffering, in order
                if (!h.IsInvalid) return h;
                int err = Marshal.GetLastWin32Error(); h.Dispose();
                if (err != 32 || i >= 20) throw new IOException(new System.ComponentModel.Win32Exception(err).Message, unchecked((int)0x80070000) | err);
                System.Threading.Thread.Sleep(100);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern unsafe bool ReadFile(SafeFileHandle h, byte* to, int n, out int got, ref System.Threading.NativeOverlapped at);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualAlloc(IntPtr at, IntPtr size, uint how, uint protect);
        [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr at, IntPtr size, uint how);
    }
}
