using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Refill
{
    // Pause, cancel and progress for a big copy or a move to another drive. The window calls Pause / Resume / Cancel; the
    // thread doing the work waits or stops between pieces. A stopped copy leaves no half file, and the original is only
    // removed after the whole copy has been checked.
    sealed class OpControl
    {
        readonly ManualResetEventSlim go = new ManualResetEventSlim(true);
        volatile bool cancelled;
        long done, finished;
        public long Total;
        public string Current = "";
        public long Done => Interlocked.Read(ref done);
        public bool Paused => !go.IsSet;
        public bool Cancelled => cancelled;
        public Action<long> AfterPiece;   // tests: a full disk, or a cancel half way through a file
        public bool Portable;             // tests: copy in pieces the same way everywhere

        public void Pause() => go.Reset();
        public void Resume() => go.Set();
        public void Cancel() { cancelled = true; go.Set(); }

        public void Check()
        {
            go.Wait();
            if (cancelled) throw new OperationCanceledException("Cancelled.");
        }

        delegate uint Progress(long total, long copied, long streamSize, long streamCopied, uint stream, uint why, IntPtr from, IntPtr to, IntPtr data);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CopyFileEx(string from, string to, Progress progress, IntPtr data, ref int cancel, uint flags);

        // Windows' own copy (keeps the download mark, other streams and times, like File.Copy), with a callback between pieces
        public void CopyFile(string src, string dst)
        {
            Check();
            Current = Path.GetFileName(src);
            long length = new FileInfo(src).Length;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT && !Portable)
            {
                Exception stop = null;
                Progress p = (total, copied, ss, sc, n, why, f, t, d) =>
                {
                    try
                    {
                        Interlocked.Exchange(ref done, finished + copied);
                        AfterPiece?.Invoke(copied);
                        Check();
                        return 0;                 // PROGRESS_CONTINUE
                    }
                    catch (Exception ex) { stop = ex; return 1; }   // PROGRESS_CANCEL: Windows removes the half copy
                };
                int cancel = 0;
                bool ok = CopyFileEx(src, dst, p, IntPtr.Zero, ref cancel, 1 /* COPY_FILE_FAIL_IF_EXISTS */);
                int error = ok ? 0 : Marshal.GetLastWin32Error();
                GC.KeepAlive(p);
                if (stop != null) throw stop;
                if (!ok) throw new IOException(new Win32Exception(error).Message);
            }
            else
            {
                var buffer = new byte[1 << 20];
                using (var from = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var to = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    long copied = 0;
                    for (int n; (n = from.Read(buffer, 0, buffer.Length)) > 0;)
                    {
                        to.Write(buffer, 0, n);
                        copied += n;
                        Interlocked.Exchange(ref done, finished + copied);
                        AfterPiece?.Invoke(copied);
                        Check();
                    }
                    to.Flush(true);
                }
                File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(src));
            }
            finished += length;
            Interlocked.Exchange(ref done, finished);
        }

        // the check after a copy, which can also wait or stop
        public byte[] Hash(string path)
        {
            var buffer = new byte[1 << 20];
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                for (int n; (n = fs.Read(buffer, 0, buffer.Length)) > 0;) { Check(); sha.TransformBlock(buffer, 0, n, null, 0); }
                sha.TransformFinalBlock(buffer, 0, 0);
                return sha.Hash;
            }
        }
    }

    sealed class OpResult
    {
        public string Batch = "";
        public List<string> Paths = new List<string>();    // where each thing that worked is now
        public List<string> Errors = new List<string>();   // one plain sentence for each that didn't
        public bool Ok => Errors.Count == 0;
        public bool KeptBoth;   // Replace: the original couldn't go, so the edit lies beside it
    }

    // The file actions he asks for himself (move, copy, rename, recycle): each one is written in the history before the file
    // is touched, so Undo works after a restart, nothing is ever overwritten, and nothing is deleted for good.
    sealed class FileOps
    {
        public const string BatchPrefix = "f-";
        readonly Engine engine;
        public Func<string, bool> Recycler = p => OnSta(() => Native.Recycle(p));   // tests stand in for the Recycle Bin
        public Func<string, long, bool> Restorer = (p, size) => OnSta(() => Native.Unrecycle(p, size));
        public Func<string, long> FreeBytes = Native.FreeBytes;
        History Hist => engine.Hist;
        Settings St => engine.St;

        public FileOps(Engine engine) { this.engine = engine; }

        // the Shell's Recycle Bin calls want a single-threaded apartment, and file jobs run on pool threads
        internal static bool OnSta(Func<bool> call)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return call();
            bool ok = false;
            var t = new Thread(() => { try { ok = call(); } catch (Exception ex) { Log.Crash(ex); } }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            return ok;
        }

        public static string NewBatch() => BatchPrefix + History.NewId();
        OpResult Result(string batch)
        {
            lock (Redos) Redos.Clear();   // something new was done: what was undone before it can't be redone
            return new OpResult { Batch = string.IsNullOrEmpty(batch) ? NewBatch() : batch };
        }

        // ------------------------------------------------------------ what may be changed
        static bool No(string reason, out string why) { why = reason; return false; }

        // a folder is reached through a junction or a symlink somewhere under `root`
        public static bool ThroughLink(string path, string root)
        {
            string stop = Refill.Paths.Full(root);
            for (string p = Refill.Paths.Full(path); p != null && p.Length > stop.Length; p = Path.GetDirectoryName(p))
                if (Directory.Exists(WebMark.Long(p)) && IsLink(p)) return true;
            return false;
        }

        // a junction or a symlink: a folder that is really somewhere else. OneDrive's folders carry the same attribute but
        // are real folders, so the kind of reparse point is what counts.
        public static bool IsLink(string dir)
        {
            try
            {
                dir = WebMark.Long(dir);
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0) return false;
                if (Environment.OSVersion.Platform != PlatformID.Win32NT) return true;
                var find = FindFirstFile(dir.TrimEnd('\\'), out FindData data);
                if (find == new IntPtr(-1)) return true;
                FindClose(find);
                return (data.ReparseTag & 0x20000000) != 0;   // "name surrogate": it stands for another place
            }
            catch { return true; }   // can't tell: treat it as one and leave it alone
        }

        // asked of a file or folder already listed: only what has a reparse point at all is looked at twice (OneDrive's own files have one)
        public static bool IsLink(FileSystemInfo f) => (f.Attributes & FileAttributes.ReparsePoint) != 0 && IsLink(f.FullName);

        // only its name is on this PC (OneDrive): there is nothing to read here, and nothing for the Recycle Bin to keep
        public static bool OnlineOnly(FileAttributes a) => Environment.OSVersion.Platform == PlatformID.Win32NT && ((int)a & 0x441000) != 0;
        // the same for a file, or a folder with such a file anywhere inside
        public static bool OnlineOnly(string path)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return false;
            try
            {
                if (File.Exists(path)) return OnlineOnly(File.GetAttributes(path));
                if (!Directory.Exists(path)) return false;
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }
            bool found = false;   // a folder that can't be read doesn't hide what is in the others
            Walk(path, f => !(found = f is FileInfo && OnlineOnly(f.Attributes)));
            return found;
        }
        public static string OnlineWhy(string path) => Directory.Exists(path)
            ? "Some files in it are only online, not on this PC, so Undo couldn't bring them back. Delete it in OneDrive."
            : "It's only online, not on this PC, so Undo couldn't bring it back. Delete it in OneDrive.";

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        struct FindData
        {
            public uint Attributes;
            public long Created, Accessed, Written;
            public uint SizeHigh, SizeLow, ReparseTag, Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr FindFirstFile(string name, out FindData data);
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr find);

        // the deepest linked folder that holds the path (or is it)
        public LinkedFolder LinkedOwner(string path) =>
            St.Linked.Where(f => Refill.Paths.Under(path, f.Path)).OrderByDescending(f => Refill.Paths.Full(f.Path).Length).FirstOrDefault();

        // a linked folder he only shows here: Refill itself does nothing in it (sorting, organising, tidying up).
        // What he does himself (cut, rename, move, a drop on a pill) works there, with Undo.
        public bool RefillLeaves(string path, out string why)
        {
            why = null;
            var f = LinkedOwner(path);
            if (f == null || St.OrganiseIds.Contains(f.Id)) return false;
            why = "Refill won't sort in " + f.Label + ". Turn on \"Let Refill organise this\" in Folders.";
            return true;
        }

        // may Refill rename it, move it away or recycle it?
        public bool MayChange(string path, out string why) => MayChange(path, false, out why);

        // byHand: he is being asked, with the full path, whether to delete it. Never-touch and protected files may then go to
        // the Recycle Bin; a folder that only holds such things, and every other rule, still say no
        public bool MayChange(string path, bool byHand, out string why)
        {
            why = null;
            if (string.IsNullOrEmpty(path) || !Refill.Paths.Exists(path)) return No("It isn't there anymore.", out why);
            bool dir = Directory.Exists(path);
            string name = Path.GetFileName(path.TrimEnd('\\', '/'));
            foreach (var p in engine.Protected)
                if (!byHand && Refill.Paths.Under(path, p) || dir && Refill.Paths.Under(p, path)) return No("Refill never touches that folder.", out why);
            foreach (var n in St.NeverTouch)
                if (n.IndexOf('\\') >= 0 ? !byHand && Refill.Paths.Under(path, n) || dir && Refill.Paths.Under(n, path) && !(byHand && Refill.Paths.Same(n, path))
                                         : !byHand && Classifier.Wildcard(n).IsMatch(name)) return No(name + " is on your never-touch list.", out why);
            if (St.Linked.Any(f => dir && Refill.Paths.Under(f.Path, path))) return No("That is a linked folder, or has one inside.", out why);
            if (dir && Refill.Paths.Under(Refill.Paths.DataDir, path)) return No("Refill keeps its own files there.", out why);
            if (dir && Uses(path)) return No("Refill sorts into or watches that folder, so it stays where it is.", out why);
            var owner = LinkedOwner(path);
            // a folder inside a folder he only shows here isn't deleted from here (a file is, once he was asked with its full path)
            if (byHand && dir && RefillLeaves(path, out _)) return No("Folders in " + owner.Label + " aren't deleted from here. Use Explorer.", out why);
            if (owner != null && ThroughLink(path, owner.Path)) return No("It's behind a shortcut folder (a junction), so Refill leaves it.", out why);
            return true;
        }

        bool Uses(string dir)
        {
            if (!string.IsNullOrEmpty(St.FilesRoot) && (Refill.Paths.Under(St.FilesRoot, dir) || St.AllTypeDirs().Any(d => Refill.Paths.Under(d, dir)))) return true;
            return St.WatchedFolders().Any(w => Refill.Paths.Under(w, dir));
        }

        // may Refill put something into this folder?
        public bool MayPutInto(string folder, out string why)
        {
            why = null;
            if (string.IsNullOrWhiteSpace(folder)) return No("Pick a folder first.", out why);
            foreach (var p in engine.Protected) if (Refill.Paths.Under(folder, p)) return No("Refill never touches that folder.", out why);
            foreach (var n in St.NeverTouch) if (n.IndexOf('\\') >= 0 && Refill.Paths.Under(folder, n)) return No("That folder is on your never-touch list.", out why);
            var owner = LinkedOwner(folder);
            if (owner != null && ThroughLink(folder, owner.Path)) return No("That is a shortcut folder (a junction), so Refill leaves it.", out why);
            return true;
        }

        // ------------------------------------------------------------ the actions
        static string NameOf(string path) => Path.GetFileName((path ?? "").TrimEnd('\\', '/'));

        static Kind KindOf(string path) => Directory.Exists(path) ? Kind.Folders : Classifier.ByExtension(path) ?? Kind.Other;

        string Why(string path, Exception ex)
        {
            string who = FileUsers.Who(path);
            if (who != null) return NameOf(path) + " is open in " + who + ". Close it and try again.";
            return NameOf(path) + ": " + ex.Message;
        }

        public OpResult Move(IEnumerable<string> paths, string folder, OpControl control = null, string batch = null, Kind? kind = null)   // kind: the pill it was dropped on
        {
            var r = Result(batch);
            if (!MayPutInto(folder, out string no)) { r.Errors.Add(no); return r; }
            var list = paths.ToList();
            long need = list.Where(p => !Mover.SameVolume(p, folder)).Sum(SizeOf), free = need > 0 ? FreeBytes(folder) : -1;   // the same drive only gives them another name
            if (free >= 0 && need > free - (50L << 20)) { r.Errors.Add("Not enough disk space: it needs " + Fmt.Bytes(need + (50L << 20)) + ", with 50 MB kept free, and " + Fmt.Bytes(free) + " is free."); return r; }
            if (control != null) control.Total = need;
            foreach (var path in list)
            {
                if (control != null && control.Cancelled) break;
                if (!MayChange(path, out no)) { r.Errors.Add(NameOf(path) + ": " + no); continue; }
                bool dir = Directory.Exists(path);
                if (Refill.Paths.Same(Path.GetDirectoryName(path.TrimEnd('\\')), folder)) continue;   // already there
                if (dir && Refill.Paths.Under(folder, path)) { r.Errors.Add("A folder can't move into itself."); continue; }
                if (dir && Holds(St, path) is string kept) { r.Errors.Add(NameOf(path) + " stayed: " + kept + " in it is on your never-touch list."); continue; }
                try
                {
                    Directory.CreateDirectory(folder);
                    if (dir && !Mover.SameVolume(path, folder)) MoveTreeAcross(path, folder, r, control);
                    else
                    {
                        var rec = MoveOne(path, folder, NameOf(path), "you moved it here", r.Batch, control, out Exception error, kind);
                        if (error == null) r.Paths.Add(rec.To); else if (!(error is OperationCanceledException)) r.Errors.Add(Why(path, error));
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { r.Errors.Add(Why(path, ex)); }
            }
            if (control != null && control.Cancelled) r.Errors.Add("Cancelled. What had already moved can be undone.");
            Groups.Taught(r.Paths, folder);   // into a group's folder: it learns from them
            return r;
        }

        // put into a watched folder by hand: the sorter leaves it there
        internal void StaysPut(string path)
        {
            if (St.WatchedFolders().Any(w => Refill.Paths.Under(path, w))) DlKeep.Add(path);
        }

        // the first thing in a folder that is on the never-touch list by its name, or null
        internal static string Holds(Settings st, string folder)
        {
            var names = st.NeverTouch.Where(n => n.IndexOf('\\') < 0).Select(Classifier.Wildcard).ToList();
            return names.Count == 0 ? null : Tree(folder).Select(Path.GetFileName).FirstOrDefault(f => names.Any(n => n.IsMatch(f)));
        }

        // one journalled move into a folder, keeping both on a name clash
        internal MoveRecord MoveOne(string path, string folder, string name, string reason, string batch, OpControl control, out Exception error, Kind? kind = null)
        {
            error = null;
            bool dir = Directory.Exists(path);
            string dst = Mover.FreeName(folder, name, dir);
            var rec = Hist.Plan(batch, kind ?? KindOf(path), Refill.Paths.Full(path), dst, dir ? 0 : new FileInfo(path).Length, reason, Zone.Site(path));
            try
            {
                StaysPut(dst);
                Mover.MoveExact(path, dst, control);
                Hist.Done(rec.Id);
                if (!dir) { DlKeep.Rekey(path, dst); DlSortTo.Rekey(path, dst); }
            }
            catch (Exception ex) { error = ex; Hist.Failed(rec.Id, ex.Message); }
            return Hist.Get(rec.Id);
        }

        // a folder to another drive: file by file, each one checked and journalled, so a stop half way can be undone
        void MoveTreeAcross(string folder, string into, OpResult r, OpControl control)
        {
            string top = Mover.FreeName(into, NameOf(folder), true);
            var todo = new Stack<(string from, string to)>();
            var emptied = new List<string>();
            todo.Push((folder, top));
            int left = 0, links = 0;
            r.Paths.Add(top);   // from the first file on there is something to undo, even if he cancels
            while (todo.Count > 0)
            {
                var (from, to) = todo.Pop();
                if (!Directory.Exists(to)) { Directory.CreateDirectory(to); DirLog.Made(r.Batch, to); }
                foreach (var file in Directory.GetFiles(from))
                {
                    control?.Check();
                    if (IsLink(file)) { links++; continue; }   // it stands for a file somewhere else: a copy of that isn't what he moved
                    MoveOne(file, to, Path.GetFileName(file), "you moved its folder", r.Batch, control, out Exception error);
                    if (error is OperationCanceledException) throw error;
                    if (error != null) r.Errors.Add(Why(file, error));
                }
                foreach (var sub in Directory.GetDirectories(from))
                    if (IsLink(sub)) left++; else todo.Push((sub, Path.Combine(to, Path.GetFileName(sub))));
                emptied.Add(from);
            }
            foreach (var d in emptied.AsEnumerable().Reverse()) DirLog.RemoveIfEmpty(r.Batch, d);
            if (!Directory.Exists(folder)) { DirLog.Went(r.Batch, folder, top); Stars.Moved(folder, top); Groups.Moved(folder, top); }   // the folder itself went along, with its star and its group
            if (left > 0) r.Errors.Add(left + (left == 1 ? " shortcut folder stayed" : " shortcut folders stayed") + " where it was.");
            if (links > 0) r.Errors.Add(links + (links == 1 ? " linked file stayed where it was." : " linked files stayed where they were."));
        }

        static long SizeOf(string path)
        {
            try
            {
                if (File.Exists(path)) return new FileInfo(path).Length;
                return Tree(path).Sum(f => new FileInfo(f).Length);
            }
            catch { return 0; }
        }

        // everything in a folder, links listed but never followed. False when some part of it couldn't be read: then what
        // was seen is not the whole of it. `each` returning false ends the walk early.
        public static bool Walk(string folder, Func<FileSystemInfo, bool> each)
        {
            var todo = new Stack<string>();
            todo.Push(folder);
            bool all = true;
            while (todo.Count > 0)
            {
                string d = todo.Pop();
                try
                {
                    foreach (var f in new DirectoryInfo(d).EnumerateFileSystemInfos())
                    {
                        if (f is DirectoryInfo && !IsLink(f)) todo.Push(f.FullName);
                        if (!each(f)) return all;
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); all = false; }
            }
            return all;
        }

        // the size of everything in a folder, or -1 when it can't all be read
        public static long WholeSize(string folder)
        {
            long n = 0;
            return Walk(folder, f => { if (f is FileInfo file) n += file.Length; return true; }) ? n : -1;
        }

        // what is in a folder, as one short mark: any file added, changed, renamed or taken out gives another one.
        // "" when it can't all be read. Windows' own thumbs.db and desktop.ini don't count.
        public static string Inside(string folder)
        {
            var lines = new List<string>();
            int root = folder.TrimEnd('\\', '/').Length + 1;
            try
            {
                bool all = Walk(folder, f =>
                {
                    if ((f.Attributes & FileAttributes.System) != 0 && (f.Attributes & FileAttributes.Hidden) != 0
                        && (f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || f.Name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase))) return true;
                    lines.Add(f.FullName.Substring(root) + (f is FileInfo file ? "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks : "|"));
                    return true;
                });
                if (!all) return "";
            }
            catch (Exception hid) { Log.Hidden(hid); return ""; }
            lines.Sort(StringComparer.Ordinal);
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", lines)))).Replace("-", "");
        }

        // every file in a folder; junctions and symlinks are never followed
        public static IEnumerable<string> Tree(string folder)
        {
            var todo = new Stack<string>();
            todo.Push(folder);
            while (todo.Count > 0)
            {
                string d = todo.Pop();
                string[] files, subs;
                try { files = Directory.GetFiles(d); subs = Directory.GetDirectories(d); }
                catch (Exception hid) { Log.Hidden(hid); continue; }
                foreach (var f in files) yield return f;
                foreach (var sub in subs) if (!IsLink(sub)) todo.Push(sub);
            }
        }

        public OpResult Copy(IEnumerable<string> paths, string folder, OpControl control = null, string batch = null)
        {
            var r = Result(batch);
            if (!MayPutInto(folder, out string no)) { r.Errors.Add(no); return r; }
            var list = paths.ToList();
            long need = list.Sum(SizeOf), free = FreeBytes(folder);
            if (free >= 0 && need > free - (50L << 20)) { r.Errors.Add("Not enough disk space: it needs " + Fmt.Bytes(need + (50L << 20)) + ", with 50 MB kept free, and " + Fmt.Bytes(free) + " is free."); return r; }
            if (control != null) control.Total = need;
            foreach (var path in list)
            {
                if (control != null && control.Cancelled) break;
                if (!Refill.Paths.Exists(path)) { r.Errors.Add(NameOf(path) + " isn't there anymore."); continue; }
                bool dir = Directory.Exists(path);
                if (dir && Refill.Paths.Under(folder, path)) { r.Errors.Add("A folder can't be copied into itself."); continue; }
                try
                {
                    Directory.CreateDirectory(folder);
                    string dst = Mover.FreeName(folder, NameOf(path), dir);
                    using (var claim = Claim.Try(dst))
                    {
                        if (claim == null) { r.Errors.Add("Another copy is writing " + NameOf(dst) + "."); continue; }
                        var rec = Hist.PlanOp(r.Batch, "copy", Refill.Paths.Full(path), dst, SizeOf(path));
                        try
                        {
                            StaysPut(dst);
                            if (dir) CopyTree(path, dst, control); else Mover.CopyVerified(path, dst, control);
                            Hist.Done(rec.Id);
                            r.Paths.Add(dst);
                        }
                        catch (Exception ex) { Hist.Failed(rec.Id, ex.Message); throw; }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { r.Errors.Add(Why(path, ex)); }
            }
            if (control != null && control.Cancelled) r.Errors.Add("Cancelled. Nothing half copied was left behind.");
            return r;
        }

        // a folder is copied under a ".refill-partial" name and gets its real name only when every file arrived
        static void CopyTree(string src, string dst, OpControl control)
        {
            string tmp = dst + Mover.PartialSuffix;
            if (Refill.Paths.Exists(tmp)) throw new IOException("Already exists: " + tmp);
            try
            {
                var todo = new Stack<(string from, string to)>();
                todo.Push((src, tmp));
                while (todo.Count > 0)
                {
                    var (from, to) = todo.Pop();
                    Directory.CreateDirectory(to);
                    foreach (var f in Directory.GetFiles(from)) Mover.CopyVerified(f, Path.Combine(to, Path.GetFileName(f)), control);
                    foreach (var sub in Directory.GetDirectories(from)) if (!IsLink(sub)) todo.Push((sub, Path.Combine(to, Path.GetFileName(sub))));
                }
                Directory.Move(tmp, dst);
            }
            catch { RemovePartial(tmp); throw; }
        }

        // only ever Refill's own half-made copy
        static void RemovePartial(string path)
        {
            if (!path.EndsWith(Mover.PartialSuffix, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); }
                else if (Directory.Exists(path) && !IsLink(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    Walk(path, f => { if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly; return true; });
                    Directory.Delete(path, true);
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        public OpResult Rename(string path, string newName, string batch = null)
        {
            var r = Result(batch);
            if (!MayChange(path, out string no)) { r.Errors.Add(no); return r; }
            var rec = engine.Rename(path, newName, out string error, null, r.Batch);
            if (rec != null) r.Paths.Add(rec.To);
            else
            {
                string who = FileUsers.Who(path);
                r.Errors.Add(who != null ? NameOf(path) + " is open in " + who + ". Close it and try again." : error);
            }
            return r;
        }

        // to the Recycle Bin, never further
        public OpResult Recycle(IEnumerable<string> paths, string batch = null, bool byHand = false)
        {
            var r = Result(batch);
            var room = new BinRoom();
            foreach (var path in paths.ToList())
            {
                if (!byHand && RefillLeaves(path, out string no) || !MayChange(path, byHand, out no)) { r.Errors.Add(NameOf(path) + ": " + no); continue; }
                if (OnlineOnly(path)) { r.Errors.Add(NameOf(path) + " stayed. " + OnlineWhy(path)); continue; }
                if (!room.Fits(path)) { r.Errors.Add(NameOf(path) + " stayed: the Recycle Bin has no room left for it, so Windows would delete something for good. Empty the bin first."); continue; }
                var rec = Hist.PlanOp(r.Batch, "bin", Refill.Paths.Full(path), "", Directory.Exists(path) ? 0 : new FileInfo(path).Length);
                if (Recycler(path) && !Refill.Paths.Exists(path)) { Hist.Done(rec.Id); r.Paths.Add(path); continue; }
                string why = Native.LastRecycleWhy, who = FileUsers.Who(path);
                Hist.Failed(rec.Id, why ?? "Windows wouldn't recycle it");
                r.Errors.Add(who != null ? NameOf(path) + " is open in " + who + ". Close it and try again." : why ?? NameOf(path) + " is open or in use.");
            }
            return r;
        }

        // files you just wrote yourself (a pasted picture or text): Undo sends them to the Recycle Bin
        public OpResult Created(IEnumerable<string> newFiles, string batch = null)
        {
            var r = Result(batch);
            foreach (var path in newFiles.Where(Refill.Paths.Exists).ToList())
            {
                var rec = Hist.PlanOp(r.Batch, "new", "", Refill.Paths.Full(path), File.Exists(path) ? new FileInfo(path).Length : 0);
                Hist.Done(rec.Id);
                r.Paths.Add(path);
            }
            return r;
        }

        // what an archive job made: the same, named after the job in Undo (the batch says which)
        const string PackedBatch = BatchPrefix + "zip-", UnpackedBatch = BatchPrefix + "unz-";
        // he made it here by hand: in a watched folder the sorter leaves it where he put it
        public OpResult Archived(string made, bool compressed)
        {
            StaysPut(made);
            return Created(new[] { made }, (compressed ? PackedBatch : UnpackedBatch) + Guid.NewGuid().ToString("N").Substring(0, 12));
        }

        // ------------------------------------------------------------ undo
        bool CanStillUndo(MoveRecord m) => m.State == MoveState.Done && (m.Op == "bin" ? string.IsNullOrEmpty(m.Error) || m.Error != NotInBin && !Refill.Paths.Exists(m.From) : Refill.Paths.Exists(m.To));
        const string NotInBin = "not in the Recycle Bin";   // an undo that failed for any other reason can be tried again

        // the newest action of the last day that can still be taken back
        public string LastBatch() =>
            Hist.Everything.Reverse().FirstOrDefault(m => (m.Batch ?? "").StartsWith(BatchPrefix) && DateTime.UtcNow - m.When < TimeSpan.FromDays(1) && CanStillUndo(m))?.Batch;

        public string Describe(string batch, MoveState state = MoveState.Done)
        {
            var done = Hist.Everything.Where(m => m.Batch == batch && m.State == state).ToList();
            if (done.Count == 0) return "Nothing";
            var first = done[0];
            string verb = first.Op == "copy" ? "Copy " : first.Op == "bin" ? "Delete " : first.Batch.StartsWith(PackedBatch) ? "Compress " : first.Batch.StartsWith(UnpackedBatch) ? "Extract " : first.Op == "new" ? "Paste " : first.Reason == "you renamed it" ? "Rename " : "Move ";
            return verb + (done.Count == 1 ? NameOf(first.Op == "bin" ? first.From : first.To) : done.Count + " files");
        }

        public OpResult Undo(string batch)
        {
            var r = new OpResult { Batch = batch ?? "" };
            if (string.IsNullOrEmpty(batch)) { r.Errors.Add("There's nothing to undo."); return r; }
            var room = new BinRoom();
            foreach (var m in Hist.Everything.Where(x => x.Batch == batch && x.State == MoveState.Done).Reverse().ToList())
            {
                if (m.Op.Length == 0)
                {
                    string error = engine.Undo(m.Id);
                    if (error == null) r.Paths.Add(Hist.Get(m.Id)?.RestoredTo ?? m.From);
                    else r.Errors.Add(NameOf(m.To) + ": " + error);
                }
                else UndoOp(m, r, room);
            }
            DirLog.Restore(batch);
            var again = r.Paths.Count > 0 || r.Errors.Count == 0 ? (batch, Describe(batch, MoveState.Undone), Marks(batch)) : default;
            lock (Redos) { Redos.RemoveAll(x => x.batch == batch); if (again.batch != null) Redos.Add(again); }   // the video editor's save uses this from a thread of its own
            return r;
        }

        // ------------------------------------------------------------ redo: what was just taken back, done once more
        // Kept while the window is open, newest last. A new action of his own ends it, as it does everywhere else.
        readonly List<(string batch, string what, Dictionary<string, (long size, DateTime written)> was)> Redos = new List<(string, string, Dictionary<string, (long, DateTime)>)>();
        public string LastUndone { get { lock (Redos) return Redos.Count == 0 ? null : Redos[Redos.Count - 1].what; } }

        // how each file looked right after the undo: one that has changed since is left alone
        Dictionary<string, (long, DateTime)> Marks(string batch)
        {
            var d = new Dictionary<string, (long, DateTime)>();
            foreach (var m in Undone(batch)) if (m.Op != "new") d[m.Id] = Mark(m.Op == "copy" ? m.From : m.RestoredTo ?? m.From);
            return d;
        }
        static (long, DateTime) Mark(string path)
        {
            try { return File.Exists(path) ? (new FileInfo(path).Length, File.GetLastWriteTimeUtc(path)) : Directory.Exists(path) ? (-1, default(DateTime)) : (-2, default(DateTime)); }
            catch (Exception hid) { Log.Hidden(hid); return (-3, default(DateTime)); }
        }
        List<MoveRecord> Undone(string batch) => Hist.Everything.Where(x => x.Batch == batch && x.State == MoveState.Undone).ToList();

        public OpResult Redo(OpControl control = null)
        {
            var r = new OpResult { Batch = NewBatch() };
            string batch; Dictionary<string, (long size, DateTime written)> was; List<(string, string, Dictionary<string, (long, DateTime)>)> keep;
            lock (Redos)
            {
                if (Redos.Count == 0) { r.Errors.Add("There's nothing to redo."); return r; }
                (batch, _, was) = Redos[Redos.Count - 1];
                Redos.RemoveAt(Redos.Count - 1);
                keep = Redos.ToList();
            }
            foreach (var mark in new[] { PackedBatch, UnpackedBatch }) if (batch.StartsWith(mark)) r.Batch = mark + r.Batch.Substring(BatchPrefix.Length);
            foreach (var m in Undone(batch))
            {
                string at = m.Op == "copy" ? m.From : m.RestoredTo ?? m.From, no;
                try
                {
                    if (m.Op == "new")
                    {
                        if (Refill.Paths.Exists(m.To)) { r.Errors.Add("Something new is called " + NameOf(m.To) + "."); continue; }
                        if (!(Restorer(m.To, m.Size > 0 ? m.Size : -1) | Refill.Paths.Exists(m.To))) { r.Errors.Add(NameOf(m.To) + " isn't in the Recycle Bin anymore."); continue; }
                        Created(new[] { m.To }, r.Batch); r.Paths.Add(m.To);
                        continue;
                    }
                    if (!Refill.Paths.Exists(at)) { r.Errors.Add(NameOf(at) + " isn't there anymore."); continue; }
                    // (-2: it wasn't there right after the undo, so it is a step's temporary name that this redo has just made)
                    if (was.TryGetValue(m.Id, out var then) && then.size != -2 && !then.Equals(Mark(at))) { r.Errors.Add(NameOf(at) + " has changed since, so it was left alone."); continue; }
                    if (m.Op == "copy" || m.Op == "bin")
                    {
                        var one = m.Op == "copy" ? Copy(new[] { at }, Path.GetDirectoryName(m.To), control, r.Batch) : Recycle(new[] { at }, r.Batch, true);
                        r.Paths.AddRange(one.Paths); r.Errors.AddRange(one.Errors);
                        continue;
                    }
                    string folder = Path.GetDirectoryName(m.To);
                    if (!MayChange(at, out no) || !Refill.Paths.Same(folder, Path.GetDirectoryName(at)) && !MayPutInto(folder, out no)) { r.Errors.Add(NameOf(at) + ": " + no); continue; }
                    // a rename that only changed capitals: a free name would see the file itself and give it a number
                    if (at != m.To && Refill.Paths.Same(at, m.To))
                    {
                        var renamed = engine.Rename(at, NameOf(m.To), out string why, null, r.Batch);
                        if (renamed != null) r.Paths.Add(renamed.To); else r.Errors.Add(NameOf(at) + ": " + why);
                        continue;
                    }
                    if (!Directory.Exists(folder)) { Directory.CreateDirectory(folder); DirLog.Made(r.Batch, folder); }
                    var rec = MoveOne(at, folder, NameOf(m.To), m.Reason, r.Batch, control, out Exception error);
                    if (error == null) r.Paths.Add(rec.To); else r.Errors.Add(Why(at, error));
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { r.Errors.Add(Why(at, ex)); }
            }
            foreach (var d in DirLog.Emptied(batch).OrderByDescending(x => x.Length)) DirLog.RemoveIfEmpty(r.Batch, d);
            foreach (var (from, to) in DirLog.Trips(batch)) if (!Directory.Exists(from) && Directory.Exists(to)) { DirLog.Went(r.Batch, from, to); Stars.Moved(from, to); Groups.Moved(from, to); }
            lock (Redos) { Redos.Clear(); Redos.AddRange(keep); }   // the steps before it can still be redone
            return r;
        }

        void UndoOp(MoveRecord m, OpResult r, BinRoom room)
        {
            if (m.Op == "bin")
            {
                Hist.PlanUndo(m.Id, m.From);
                if (Refill.Paths.Exists(m.From)) { Hist.UndoFailed(m.Id, "something new has its name"); r.Errors.Add("Something new is called " + NameOf(m.From) + ". The old one is still in the Recycle Bin."); return; }
                if (Restorer(m.From, m.Size > 0 ? m.Size : -1) | Refill.Paths.Exists(m.From))
                {
                    StaysPut(m.From);   // back where it was
                    Hist.Undone(m.Id, m.From); r.Paths.Add(m.From); return;
                }
                Hist.UndoFailed(m.Id, NotInBin);
                r.Errors.Add(NameOf(m.From) + " isn't in the Recycle Bin anymore.");
                return;
            }
            // a copy or a new file: it goes to the Recycle Bin, so even this can be taken back by hand
            Hist.PlanUndo(m.Id, m.From);
            if (!Refill.Paths.Exists(m.To)) { Hist.Undone(m.Id, m.From); return; }
            if (!Engine.StillTheSame(m, true))
            {
                Hist.UndoFailed(m.Id, "changed since");
                r.Errors.Add(NameOf(m.To) + " has changed since, so it was left alone.");
                return;
            }
            // the same two guards as Delete: nothing may end up gone for good
            if (OnlineOnly(m.To)) { Hist.UndoFailed(m.Id, "only online"); r.Errors.Add(NameOf(m.To) + " stayed. " + OnlineWhy(m.To)); return; }
            if (!room.Fits(m.To)) { Hist.UndoFailed(m.Id, "no room in the bin"); r.Errors.Add(NameOf(m.To) + " stayed: the Recycle Bin has no room left for it, so Windows would delete something for good. Empty the bin first."); return; }
            // Replace: the original waits in the bin under this very name, and Windows can't tell the two apart when their
            // sizes match. The edit goes in under another name, so only the original can come back.
            string bin = m.To;
            if (Hist.Everything.Any(x => x.Batch == m.Batch && x.Op == "bin" && Refill.Paths.Same(x.From, m.To)) && File.Exists(m.To))
                try
                {
                    string aside = Converter.Unique(Path.Combine(Path.GetDirectoryName(m.To), Path.GetFileNameWithoutExtension(m.To) + " (edited)"), Path.GetExtension(m.To));
                    File.Move(m.To, aside);
                    bin = aside;
                }
                catch (Exception ex)
                {
                    Log.Hidden(ex);
                    Hist.UndoFailed(m.Id, "in use");
                    r.Errors.Add(NameOf(m.To) + " is open or in use.");
                    return;
                }
            if (Recycler(bin) && !Refill.Paths.Exists(bin)) { Hist.Undone(m.Id, m.From); return; }
            if (bin != m.To) try { File.Move(bin, m.To); } catch (Exception ex) { Log.Crash(ex); }
            Hist.UndoFailed(m.Id, "couldn't recycle the copy");
            r.Errors.Add(Native.LastRecycleWhy ?? NameOf(m.To) + " is open or in use.");
        }

        // after a crash (History.Recover): look at the disk and settle what was under way
        internal static bool Recover(History hist, MoveRecord m)
        {
            using (var claim = Claim.Try(m.Op == "copy" ? m.To : m.From))
            {
                if (claim == null) return false;   // a running Refill is still at it
                try
                {
                    if (m.State == MoveState.Undoing)
                    {
                        bool gone = m.Op == "bin" ? Refill.Paths.Exists(m.From) : !Refill.Paths.Exists(m.To);
                        if (gone) hist.Undone(m.Id, m.From); else hist.UndoFailed(m.Id, "stopped during undo");
                    }
                    else if (m.Op == "copy")
                    {
                        RemovePartial(m.To + Mover.PartialSuffix);
                        if (Refill.Paths.Exists(m.To)) hist.Done(m.Id, false); else hist.Failed(m.Id, "stopped during the copy");
                    }
                    else if (m.Op == "bin") { if (Refill.Paths.Exists(m.From)) hist.Failed(m.Id, "stopped before it was recycled"); else hist.Done(m.Id); }
                    else if (Refill.Paths.Exists(m.To)) hist.Done(m.Id);
                    else hist.Failed(m.Id, "file is gone");
                }
                catch (Exception ex) { Log.Crash(ex); }
                return true;
            }
        }
    }

    // folders a batch made or emptied, so its Undo can put the folders back the way they were too
    static class DirLog
    {
        static string LogFile => Path.Combine(Paths.DataDir, "folders.log");
        static readonly object gate = new object();

        static void Add(string batch, string what, string dir) => Line(batch, what, Paths.Full(dir));
        static void Line(string batch, string what, string rest)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Paths.DataDir);
                    var fi = new FileInfo(LogFile);
                    if (fi.Exists && fi.Length > 512 * 1024) File.WriteAllLines(LogFile, File.ReadAllLines(LogFile).Reverse().Take(1000).Reverse().ToArray());
                    File.AppendAllText(LogFile, batch + "\t" + what + "\t" + rest + "\r\n", new UTF8Encoding(false));
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        public static void Made(string batch, string dir) => Add(batch, "made", dir);
        // a whole folder that went to another drive, file by file ("|" can't be in a path)
        public static void Went(string batch, string from, string to) => Line(batch, "went", Paths.Full(from) + "|" + Paths.Full(to));
        public static List<(string from, string to)> Trips(string batch)
        {
            try { lock (gate) return (File.Exists(LogFile) ? File.ReadAllLines(LogFile) : new string[0]).Select(l => l.Split('\t')).Where(p => p.Length == 3 && p[0] == batch && p[1] == "went").Select(p => p[2].Split('|')).Where(p => p.Length == 2).Select(p => (p[0], p[1])).ToList(); }
            catch (Exception hid) { Log.Hidden(hid); return new List<(string, string)>(); }
        }

        // removes a folder only when nothing at all is inside it (a plain delete of an empty folder can't take a file with it)
        public static void RemoveIfEmpty(string batch, string dir)
        {
            try
            {
                if (!Directory.Exists(dir) || FileOps.IsLink(dir) || Directory.EnumerateFileSystemEntries(dir).Any()) return;
                Directory.Delete(dir, false);
                Add(batch, "gone", dir); Groups.Emptied(dir);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        public static List<string> Emptied(string batch)
        {
            try
            {
                lock (gate) return (File.Exists(LogFile) ? File.ReadAllLines(LogFile) : new string[0]).Select(l => l.Split('\t')).Where(p => p.Length == 3 && p[0] == batch && p[1] == "gone").Select(p => p[2]).Distinct().ToList();
            }
            catch (Exception hid) { Log.Hidden(hid); return new List<string>(); }
        }

        public static void Restore(string batch)
        {
            try
            {
                string[] lines;
                lock (gate) lines = File.Exists(LogFile) ? File.ReadAllLines(LogFile) : new string[0];
                var mine = lines.Select(l => l.Split('\t')).Where(p => p.Length == 3 && p[0] == batch).ToList();
                foreach (var p in mine.Where(p => p[1] == "gone")) Directory.CreateDirectory(p[2]);
                foreach (var p in mine.Where(p => p[1] == "made").OrderByDescending(p => p[2].Length))
                    if (Directory.Exists(p[2]) && !Directory.EnumerateFileSystemEntries(p[2]).Any()) { Directory.Delete(p[2], false); Groups.Emptied(p[2]); }
                foreach (var (from, to) in Trips(batch)) if (Directory.Exists(from) && !Directory.Exists(to)) { Stars.Moved(to, from); Groups.Moved(to, from); }
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
    }
}
