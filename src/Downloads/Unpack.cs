using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // The hidden folders an unpack works in, written down while they exist: after a crash or a power cut the next start takes
    // the half-unpacked one away. A folder another Refill process still works in is claimed, so it is left alone.
    static class UnpackLeft
    {
        static string ListFile => Path.Combine(Paths.DataDir, "unpacking.txt");

        static void Change(Func<List<string>, List<string>> f)
        {
            try
            {
                DataFile.Change(ListFile, "Local\\Refill.Unpacking.v1", now =>
                    string.Join("\n", f(now.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList())) + "\n");
            }
            catch (Exception ex) { Log.Write("unpacking list: " + ex.Message); }
        }

        public static IDisposable Begin(string tmp)
        {
            var claim = Claim.Try(tmp);
            Change(l => { l.Add(tmp); return l; });
            return claim;
        }

        public static void End(string tmp, IDisposable claim)
        {
            if (!Directory.Exists(tmp)) Change(l => l.Where(x => x != tmp).ToList());
            claim?.Dispose();
        }

        public static void Sweep()
        {
            if (!File.Exists(ListFile)) return;
            Change(l => l.Where(tmp =>
            {
                if (!Path.GetFileName(tmp).StartsWith(Unpack.TempPrefix, StringComparison.Ordinal)) return false;   // only ever Refill's own
                using (var claim = Claim.Try(tmp))
                {
                    if (claim == null) return true;   // still at work
                    Unpack.RemoveTemp(tmp);
                    return Directory.Exists(tmp);
                }
            }).ToList());
        }
    }

    sealed class UnpackAsk
    {
        public bool ByItself, NoPrograms;     // see Unpack.Run
        public string Password;               // null = none was given
        public string Into;                   // the folder its new folder goes in; null = beside the archive
        public ArchiveProgress Progress;
        public int TimeoutMinutes = 24 * 60;
    }

    sealed class UnpackResult
    {
        public string Folder, Error;          // one of them. Folder: the new folder, or the one file the archive held
        public bool NeedsPassword;            // locked: ask for one (or for another, when one was given) and try again
        public bool NeedsPack;                // ...and Refill's Archives pack has to be installed for it
        public bool Cancelled;
        public bool NoRoom;                   // it wouldn't fit beside its own archive (see Shrink)
        public bool Halfway;                  // Shrink stopped: some files are out, the rest is still in the archive
        public string Note;                   // it worked, and this is worth knowing
    }

    // Unpacks a finished zip / 7z / rar next to itself. Uses 7-Zip when it's installed (it reads everything), else the
    // tar.exe that comes with Windows 10 / 11 (zip, 7z and most rar). The archive itself stays; the files go in a new folder
    // named after it (or the archive's own single top folder). An archive of one file gives just that file, beside it.
    // Nothing is unpacked outside that.
    static class Unpack
    {
        public const string TempPrefix = "~refill-unpack-";

        static readonly Regex LaterPart = new Regex(@"\.(part0*([2-9]\d*|1\d+)\.rar|r\d\d|(7z|zip)\.0*([2-9]\d*|1\d+)|z\d\d)$", RegexOptions.IgnoreCase);
        static readonly Regex FirstPart = new Regex(@"(\.part0*1\.rar|\.(7z|zip)\.0*1)$", RegexOptions.IgnoreCase);

        // the file a download should be unpacked from (later parts of a split archive are opened through their first part)
        public static bool IsArchive(string path)
        {
            string n = Path.GetFileName(path ?? "");
            if (n.Length == 0 || LaterPart.IsMatch(n)) return false;
            if (FirstPart.IsMatch(n)) return true;
            string e = Path.GetExtension(n).ToLowerInvariant();
            return e == ".zip" || e == ".7z" || e == ".rar";
        }

        // "Show S01.part1.rar" -> "Show S01"
        public static string BaseName(string path)
        {
            string n = Path.GetFileName(path ?? "");
            n = FirstPart.IsMatch(n) ? FirstPart.Replace(n, "") : Path.GetFileNameWithoutExtension(n);
            n = Downloads.CleanName(n);
            return n.Length > 0 ? n : "Unpacked";
        }

        // the program that unpacks: REFILL_UNPACK (tests), an installed 7-Zip, Refill's own pack, then Windows' own tar.exe
        public static string Tool()
        {
            string env = Environment.GetEnvironmentVariable("REFILL_UNPACK");
            if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
            foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string z = Path.Combine(root, "7-Zip", "7z.exe");
                if (File.Exists(z)) return z;
            }
            // 7-Zip put somewhere else: its installer writes where in the registry (both views)
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
                try
                {
                    using (var hk = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, view))
                    using (var k = hk.OpenSubKey(@"SOFTWARE\7-Zip"))
                    {
                        string dir = k?.GetValue("Path64") as string ?? k?.GetValue("Path") as string;
                        if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "7z.exe"))) return Path.Combine(dir, "7z.exe");
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            string pack = EnginePacks.Installed(EnginePacks.Get("archives"));   // Refill's own Archives pack
            if (pack != null) return pack;
            string win = Environment.GetEnvironmentVariable("SystemRoot");
            if (!string.IsNullOrEmpty(win) && File.Exists(Path.Combine(win, "System32", "tar.exe"))) return Path.Combine(win, "System32", "tar.exe");
            foreach (var p in new[] { "/usr/bin/7z", "/usr/bin/bsdtar" }) if (File.Exists(p)) return p;
            return null;
        }

        // the program that reads tarballs whole (Windows' tar.exe, or bsdtar); null when there is none
        public static string TarTool()
        {
            string win = Environment.GetEnvironmentVariable("SystemRoot");
            if (!string.IsNullOrEmpty(win) && File.Exists(Path.Combine(win, "System32", "tar.exe"))) return Path.Combine(win, "System32", "tar.exe");
            return File.Exists("/usr/bin/bsdtar") ? "/usr/bin/bsdtar" : null;
        }

        // Windows' tar.exe can only say names its code page has: Arabic, Japanese and the like are skipped and it fails.
        // A zip with such a name is read by .NET instead. 7z and rar need 7-Zip for them.
        const string Unreadable = "some names in it can't be read by Windows' unpacker. Installing 7-Zip fixes that";

        static bool NetZip(string tool, string archive)
        {
            if (IsSevenZip(tool) || !archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                using (var z = new ZipArchive(File.OpenRead(archive), ZipArchiveMode.Read))
                    return z.Entries.Any(e => Encoding.Default.GetString(Encoding.Default.GetBytes(e.FullName)) != e.FullName);
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }   // damaged: tar gives the reason
        }

        static List<(string name, long size)> NetList(string archive)
        {
            using (var z = new ZipArchive(File.OpenRead(archive), ZipArchiveMode.Read))
                return z.Entries.Select(e => (name: e.FullName.Replace('\\', '/'), size: e.Length)).Where(x => !x.name.EndsWith("/")).ToList();
        }

        // everything (or the one named) into dir; returns false with the reason. Nothing is written outside dir
        static bool NetExtract(string archive, string dir, string only, Func<bool> stop, out string error, ArchiveProgress progress = null)
        {
            error = null;
            string root = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            long before = 0;
            try
            {
                using (var z = new ZipArchive(File.OpenRead(archive), ZipArchiveMode.Read))
                    foreach (var e in z.Entries)
                    {
                        string name = e.FullName.Replace('\\', '/');
                        if (only != null && name != only) continue;
                        string to = Path.GetFullPath(Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar)));
                        if (name.IndexOf(':') >= 0 || !to.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { error = "a name inside it isn't safe"; return false; }
                        if (name.EndsWith("/")) { Directory.CreateDirectory(to); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(to));
                        // "A.png" and "a.png" are one name to Windows: the second one gets a number
                        if (File.Exists(to)) to = Mover.FreeName(Path.GetDirectoryName(to), Path.GetFileName(to));
                        if (progress != null) progress.Current = name;
                        long wrote = 0, says = e.Length;
                        // a locked file kept as it is reads as something else, 12 bytes longer than it says
                        bool locked = e.CompressedLength == says + 12;
                        using (var from = e.Open())
                        using (var into = new FileStream(to, FileMode.CreateNew, FileAccess.Write))
                        {
                            var buffer = new byte[1 << 20];
                            for (int n; (n = from.Read(buffer, 0, buffer.Length)) > 0;)
                            {
                                if (stop != null && stop()) { error = "not enough disk space"; return false; }
                                wrote += n;
                                // never more than it said: a small zip could fill the drive that way
                                if (wrote > says) { error = locked ? "it needs a password" : "a file in it is bigger than it says"; return false; }
                                into.Write(buffer, 0, n);
                                progress?.At(before + wrote);
                            }
                        }
                        if (wrote != says) { error = "it looks broken"; return false; }
                        before += wrote;
                        File.SetLastWriteTime(to, e.LastWriteTime.DateTime);
                    }
                return true;
            }
            catch (InvalidDataException) { error = "it looks broken or needs a password"; return false; }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static bool IsSevenZip(string tool) => tool != null && Path.GetFileNameWithoutExtension(tool).StartsWith("7z", StringComparison.OrdinalIgnoreCase);

        internal static string Q(string s) => "\"" + s.Replace("\"", "") + "\"";

        // room left free on the drive; and, for an archive unpacked by itself, how big "far bigger than the archive" is
        public static long KeepFree = 200L << 20, AutoBig = 100L << 20;
        public const int AutoRatio = 100, AutoFiles = 50000;   // and how many files and folders it may hold
        public static Func<string, long> FreeBytes = Native.FreeBytes;
        // the drive is nearly full: whatever is unpacking stops (sizes in an archive can lie)
        public static bool Full(string dir) { long f = FreeBytes(dir); return f >= 0 && f < KeepFree / 2; }

        // Links in an archive are never kept: one can point at any file or folder on the PC, and whatever opens, copies or
        // zips it later would follow it there. Takes them away without following them. False when one wouldn't go
        public static bool DropLinks(string folder, out int dropped)
        {
            dropped = 0;
            try
            {
                var todo = new Stack<DirectoryInfo>();
                todo.Push(new DirectoryInfo(folder));
                while (todo.Count > 0)
                    foreach (var e in todo.Pop().GetFileSystemInfos())
                    {
                        if (FileOps.IsLink(e))
                        {
                            if ((e.Attributes & FileAttributes.ReadOnly) != 0) e.Attributes &= ~FileAttributes.ReadOnly;
                            if ((e.Attributes & FileAttributes.Directory) != 0) Directory.Delete(e.FullName); else File.Delete(e.FullName);
                            dropped++;
                        }
                        else if (e is DirectoryInfo sub) todo.Push(sub);
                    }
                return true;
            }
            catch (Exception ex) { Log.Write("links in an archive: " + ex.Message); return false; }
        }

        // the first program in an unpacked folder, or null
        static string ProgramIn(string folder)
        {
            string found = null;
            FileOps.Walk(folder, f => { if (found == null && f is FileInfo && ClaudeGuard.IsProgram(f.Name)) found = f.Name; return found == null; });
            return found;
        }

        static string HasProgram(string name) => "it has a program in it (" + name + ") and Claude asked for it. Use Unpack here if you trust it";

        // unpacks it; returns the new folder (or single file), or null with the reason in plain words.
        // byItself: nobody clicked Unpack for this one, so an archive that swells enormously is left for them to decide.
        // noPrograms: Claude asked for it, so one with a program in it is left for them too
        public static string Run(string archive, out string error, int timeoutMinutes = 60, bool byItself = false, bool noPrograms = false)
        {
            var r = Run(archive, new UnpackAsk { TimeoutMinutes = timeoutMinutes, ByItself = byItself, NoPrograms = noPrograms });
            error = r.Error;
            return r.Folder;
        }

        // the same with a password, another place to put it, and progress. Any part of a split archive will do
        public static UnpackResult Run(string archive, UnpackAsk ask)
        {
            var r = new UnpackResult();
            r.Folder = Out(archive, ask, r, out string error);
            r.Error = r.Folder == null ? error ?? "it didn't work" : null;
            return r;
        }

        static string Out(string archive, UnpackAsk ask, UnpackResult r, out string error)
        {
            error = null;
            var p = ask.Progress ?? new ArchiveProgress();
            string password = string.IsNullOrEmpty(ask.Password) ? null : ask.Password;
            archive = ArchiveSet.First(archive);
            if (!File.Exists(archive)) { error = "the file isn't there any more"; return null; }
            string tool = Tool();
            if (tool == null) { error = "nothing on this PC can unpack it (install 7-Zip)"; return null; }
            if (password != null && !IsSevenZip(tool)) { error = "it is locked, and opening it needs Refill's Archives pack"; r.NeedsPack = r.NeedsPassword = true; return null; }
            string gone = ArchiveSet.Missing(archive);
            if (gone != null) { error = gone + " is missing"; return null; }
            if ((error = Shrink.HalfOut(archive)) != null) return null;
            string dir = ask.Into != null ? Paths.Full(ask.Into) : Path.GetDirectoryName(Paths.Full(archive));
            var sizes = IsSevenZip(tool) || ask.Progress == null ? null : new Dictionary<string, long>();   // tar says names, not how far it is
            var fast = password != null ? null : FastArchive.Read(tool, Paths.Full(archive));   // null: not an ordinary one
            error = WhyNot(tool, Paths.Full(archive), dir, ask.ByItself, ask.NoPrograms, password, p, sizes, out long total, fast);
            if (p.Cancelled) { r.Cancelled = true; error = "cancelled"; }
            r.NoRoom = error != null && error.StartsWith(NoRoomWords, StringComparison.Ordinal);
            if (error != null) return null;
            if (fast != null && IsSevenZip(tool) && fast.BigFiles()) fast = null;   // 7-Zip itself is quicker for those
            var mark = WebMark.Read(Paths.Full(archive));
            bool filled = false;
            Func<bool> stop = () => p.Cancelled || (filled = Full(dir));
            int timeoutMinutes = ask.TimeoutMinutes;
            p.Start(total);
            string tmp = Path.Combine(dir, TempPrefix + Guid.NewGuid().ToString("N").Substring(0, 8));
            var mine = UnpackLeft.Begin(tmp);
            try
            {
                MakeTemp(tmp);
                string output;
                int code;
                bool quick = fast != null && fast.Extract(tmp, mark, stop, p);
                if (fast != null && !quick)
                {
                    if (p.Cancelled) { r.Cancelled = true; error = "cancelled"; return null; }
                    if (filled) { error = "not enough disk space"; return null; }
                    // something in it wasn't right: again from the start with the usual unpacker, which also says what
                    RemoveTemp(tmp);
                    if (Directory.Exists(tmp)) { error = "it looks broken"; return null; }
                    MakeTemp(tmp);
                    p.Start(total);
                }
                if (quick) { code = 0; output = ""; }
                else if (NetZip(tool, Paths.Full(archive)))
                {
                    if (!NetExtract(Paths.Full(archive), tmp, null, stop, out error, p)) { if (p.Cancelled) { r.Cancelled = true; error = "cancelled"; } return null; }
                    code = 0; output = "";
                }
                else if (IsSevenZip(tool))
                    // -snl-: no links
                    code = Exec(tool, "x -y -bb0 -bsp1 -sccUTF-8 -snl-" + Pass(password) + " -o" + Q(tmp) + " -- " + Q(archive), timeoutMinutes, out output, stop, null, password, p);
                else
                {
                    long done = 0;
                    Action<string> each = sizes == null ? (Action<string>)null : line =>
                    {
                        if (!line.StartsWith("x ") || !sizes.TryGetValue(line.Substring(2), out long size)) return;
                        p.Current = line.Substring(2); p.At(done += size);
                    };
                    string v = sizes == null ? "-x -f " : "-x -v -f ";
                    code = Exec(tool, v + Q(archive) + " -C " + Q(tmp) + " --passphrase refill-no-password", timeoutMinutes, out output, stop, each);
                    if (code != 0 && Regex.IsMatch(output, "passphrase", RegexOptions.IgnoreCase) && Regex.IsMatch(output, "not supported|unrecognized|unknown|usage", RegexOptions.IgnoreCase))
                        code = Exec(tool, v + Q(archive) + " -C " + Q(tmp), timeoutMinutes, out output, stop, each);
                }
                if (p.Cancelled) { r.Cancelled = true; error = "cancelled"; return null; }
                if (code != 0)
                {
                    Explain(r, filled ? -3 : code, output, password);
                    error = r.Error;
                    return null;
                }
                p.At(total);
                int links = 0;
                if (!quick && !DropLinks(tmp, out links)) { error = "it has links in it that couldn't be taken out"; return null; }
                if (links > 0) Log.Write(links + " link(s) in " + Path.GetFileName(archive) + " left out");
                string program = ask.NoPrograms ? ProgramIn(tmp) : null;   // the list said there was none
                if (program != null) { error = HasProgram(program); return null; }
                var entries = Directory.GetFileSystemEntries(tmp);
                if (entries.Length == 0) { error = "it was empty"; return null; }
                // an archive from the internet: every file out of it gets the same mark, so Windows still warns before running one
                if (mark != null && !quick)
                {
                    int missed = WebMark.PutAll(tmp, mark);
                    if (missed > 0) Log.Write("couldn't mark " + missed + " unpacked file(s) from " + Path.GetFileName(archive) + " as downloaded");
                }
                string target;
                if (entries.Length == 1 && Directory.Exists(entries[0]))
                {
                    // the archive holds one folder: use that folder rather than a folder inside a folder
                    target = Unique(dir, Path.GetFileName(entries[0]));
                    MoveIn(entries[0], target);
                }
                else if (entries.Length == 1 && File.Exists(entries[0]))
                {
                    // one file and nothing else: no folder for it, and never over a file that is there
                    target = Mover.FreeName(dir, Path.GetFileName(entries[0]));
                    Patiently(() => File.Move(entries[0], target), () => !File.Exists(target) && !Directory.Exists(target));
                }
                else
                {
                    target = Unique(dir, BaseName(archive));
                    MoveIn(tmp, target);
                }
                return target;
            }
            catch (Exception ex) { error = ex.Message; return null; }
            finally
            {
                RemoveTemp(tmp);
                UnpackLeft.End(tmp, mine);
            }
        }

        // The folder it is made in can carry the read-only mark (a customised Videos folder), and the new one can come out with
        // it: it would end up on the unpacked folder, and Windows won't delete an empty folder that has it
        internal static void MakeTemp(string tmp) { Directory.CreateDirectory(tmp); Unmark(tmp); }
        static void Unmark(string dir)
        {
            var a = File.GetAttributes(dir);
            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(dir, a & ~FileAttributes.ReadOnly);
        }

        // only ever Refill's own working folder. An archive can carry read-only files, which Windows won't delete as they are
        internal static void RemoveTemp(string tmp)
        {
            if (!Path.GetFileName(tmp).StartsWith(TempPrefix, StringComparison.Ordinal)) return;
            for (int i = 0; ; i++)
                try
                {
                    if (!Directory.Exists(tmp)) return;
                    Unmark(tmp);
                    FileOps.Walk(tmp, f => { if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly; return true; });
                    Directory.Delete(tmp, true);
                    return;
                }
                catch (Exception hid)
                {
                    if (i >= 20) { Log.Hidden(hid); return; }   // still listed: the next start takes it
                    System.Threading.Thread.Sleep(Math.Min(250, 20 * (i + 1)));
                }
        }

        // what went wrong, in plain words
        internal static void Explain(UnpackResult r, int code, string output, string password)
        {
            output = output.Replace("Enter password (will not be echoed):", "");
            r.NeedsPassword = code > 0 && Regex.IsMatch(output, "password|passphrase|encrypted", RegexOptions.IgnoreCase);
            r.Error = code == -2 ? "it took too long"
                : code == -3 ? "not enough disk space"
                : r.NeedsPassword ? password == null ? "it needs a password" : "that password isn't right"
                : output.Contains("unreadable filename") ? Unreadable
                : Regex.IsMatch(output, "space|ENOSPC", RegexOptions.IgnoreCase) ? "not enough disk space"
                : Regex.IsMatch(output, @"volume|part\d|missing|unexpected end|truncated", RegexOptions.IgnoreCase) ? "a part is missing or it isn't complete"
                : "it looks broken or the format isn't supported";
        }

        // 7-Zip's password switch. A real one is typed into 7-Zip (Exec), so no other program can read it off the command
        // line; without one a made-up one makes a locked archive fail right away instead of asking
        internal static string Pass(string password) => string.IsNullOrEmpty(password) ? " -prefill-no-password" : "";

        internal static string Tail(string output) => string.Join(" ", output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Reverse().Take(4).Reverse());

        static void MoveIn(string from, string to) => Patiently(() => Directory.Move(from, to), () => !Directory.Exists(to));

        // an antivirus looks at new files for a moment and holds them: worth a few more tries before throwing it all away
        internal static void Patiently(Action move, Func<bool> free)
        {
            for (int i = 0; ; i++)
            {
                try { move(); return; }
                catch (Exception ex) when (i < 26 && free() && (ex is IOException || ex is UnauthorizedAccessException)) { System.Threading.Thread.Sleep(Math.Min(250, 10 << Math.Min(i, 5))); }
            }
        }

        // why this archive shouldn't be unpacked (it wouldn't fit), or null. A list that can't be read says nothing:
        // unpacking then gives its own reason, and the free space watch still holds
        static string WhyNot(string tool, string archive, string dir, bool byItself, bool noPrograms, string password, ArchiveProgress p, Dictionary<string, long> sizes, out long bytes, FastArchive fast = null)
        {
            const string trust = ". Use Unpack here if you trust it";
            long total = 0; int count = 0; string program = null;
            bytes = 0;
            int code = List(tool, archive, (name, size) =>
            {
                if (size > 0) total = size > long.MaxValue - total ? long.MaxValue : total + size;
                if (sizes != null) sizes[name] = Math.Max(0, size);
                if (noPrograms && program == null && ClaudeGuard.IsProgram(name)) program = name.Substring(name.LastIndexOf('/') + 1);
            }, () => count++, () => byItself && count > AutoFiles || program != null || p.Cancelled, password, fast);
            bytes = code == 0 ? total : 0;
            if (program != null) return HasProgram(program);
            if (byItself && count > AutoFiles) return "it holds over " + AutoFiles.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " files" + trust;
            if (byItself && code == -2) return "looking inside it took too long" + trust;
            if (code != 0) return noPrograms ? "Refill couldn't look inside it for programs, and Claude asked for it" + trust : null;
            string no = NoRoom(total, dir);
            if (no != null) return no;
            return byItself && Swells(total, PackedBytes(archive)) ? SwellsText(total) + trust : null;
        }

        const string NoRoomWords = "not enough disk space (it needs ";
        static string NoRoom(long total, string dir)
        {
            long free = FreeBytes(dir);
            return free >= 0 && total > free - KeepFree ? NoRoomWords + Fmt.Bytes(total) + ", " + Fmt.Bytes(free) + " is free)" : null;
        }

        static bool Swells(long total, long packed) => total > AutoBig && total / AutoRatio > Math.Max(1, packed);
        static string SwellsText(long total) => "it swells to " + Fmt.Bytes(total) + ", over " + AutoRatio + " times its size";

        // the same for an archive that is being converted: why not, or null. packed: the size it came in, all wrappings on
        public static string WhyNotConvert(string tool, string archive, string dir, long packed)
        {
            string half = Shrink.HalfOut(archive);
            if (half != null) return half;
            long total = 0;
            if (List(tool, archive, (name, size) => { if (size > 0) total = size > long.MaxValue - total ? long.MaxValue : total + size; }) != 0) return null;
            return NoRoom(total, dir) ?? (Swells(total, packed) ? SwellsText(total) : null);
        }

        // the archive's size on disk, all its parts together
        static long PackedBytes(string archive)
        {
            try { return ArchiveSet.Parts(archive).Sum(f => new FileInfo(f).Length); }
            catch (Exception hid) { Log.Hidden(hid); return 0; }
        }

        // a line of "tar -tvf": ...  size  date  time-or-year  name
        static readonly Regex TarLine = new Regex(@"^([-dlhbcps])\S*\s.*?\s(\d+)\s+(?:[A-Z][a-z]{2}\s+\d{1,2}|\d{1,2}\s+[A-Z][a-z]{2})\s+(?:\d{1,2}:\d{2}|\d{4})\s(.*)$");

        // every file in an archive with its unpacked size, however long the list. False when it can't be read
        public static bool ListFiles(string tool, string archive, Action<string, long> file) => List(tool, archive, file) == 0;

        // the same, with the unpacker's own exit code (-1 it didn't run, -2 took too long, -3 stopped by stop).
        // entry: once for everything in it, folders and links too
        internal static int List(string tool, string archive, Action<string, long> file, Action entry = null, Func<bool> stop = null, string password = null, FastArchive fast = null, Action<string> said = null)
        {
            if (fast != null)
            {
                foreach (var x in fast.Entries) { entry?.Invoke(); if (!x.Folder) file(x.Name, x.Size); }
                return 0;
            }
            bool seven = IsSevenZip(tool);
            string name = null; long size = -1; bool folder = false;
            void Flush() { if (name != null && !folder) file(name.Replace('\\', '/'), size); name = null; size = -1; folder = false; }
            void Line(string line)
            {
                if (!seven)
                {
                    entry?.Invoke();
                    var m = TarLine.Match(line);
                    if (m.Success && m.Groups[1].Value == "-" && long.TryParse(m.Groups[2].Value, out long n)) file(m.Groups[3].Value, n);
                }
                else if (line.StartsWith("Path = ")) { Flush(); name = line.Substring(7); entry?.Invoke(); }
                else if (line.StartsWith("Size = ")) { if (!long.TryParse(line.Substring(7), out size)) size = -1; }
                else if (line.StartsWith("Folder = +") || line.StartsWith("Attributes = D")) folder = true;
            }
            try
            {
                if (NetZip(tool, archive)) { foreach (var x in NetList(archive)) { entry?.Invoke(); file(x.name, x.size); } return 0; }
                int code = Exec(tool, seven ? "l -ba -slt -sccUTF-8" + Pass(password) + " -- " + Q(archive) : "-tvf " + Q(archive), 2, out string output, stop, Line, seven ? password : null);
                Flush();
                said?.Invoke(Regex.Replace(output, "(?m)^Path = .*$", ""));   // the names in it aren't the unpacker's words
                return code;
            }
            catch (Exception hid) { Log.Hidden(hid); return -1; }
        }

        // the unpacker stopped at a password
        internal static bool Locked(string output) => output != null && Regex.IsMatch(output, "password|passphrase|encrypted", RegexOptions.IgnoreCase);

        // takes one file out of an archive into a folder; returns the new file, or null with the reason in plain words
        public static string ExtractOne(string archive, string entry, string folder, out string error, string password = null)
        {
            error = null;
            if (!File.Exists(archive)) { error = "The archive isn't there anymore."; return null; }
            string tool = Tool();
            if (tool == null) { error = "Nothing on this PC can unpack it. Installing 7-Zip fixes that."; return null; }
            string name = (entry ?? "").Replace('\\', '/');
            var parts = name.Split('/');
            if (name.Length == 0 || name.EndsWith("/") || name.StartsWith("/") || name.IndexOfAny(new[] { ':', '"' }) >= 0 || parts.Any(x => x == ".."))
            { error = "That file's name inside the archive isn't safe to take out."; return null; }
            string half = Shrink.HalfOut(archive);
            if (half != null) { error = char.ToUpperInvariant(half[0]) + half.Substring(1) + "."; return null; }
            long size = -1;
            string said = null;
            if (List(tool, archive, (n, s) => { if (n == name) size = s; }, password: password, said: o => said = o) != 0)
            {
                error = Locked(said) ? password == null ? "It's locked with a password." : "That password isn't right." : "Refill couldn't read the archive. Installing 7-Zip may fix that.";
                return null;
            }
            long free = FreeBytes(folder);
            if (size > 0 && free >= 0 && size > free - KeepFree) { error = "Not enough disk space (it needs " + Fmt.Bytes(size) + ", " + Fmt.Bytes(free) + " is free)."; return null; }
            string tmp = Path.Combine(folder, TempPrefix + Guid.NewGuid().ToString("N").Substring(0, 8));
            var mine = UnpackLeft.Begin(tmp);
            try
            {
                MakeTemp(tmp);
                bool seven = IsSevenZip(tool);
                // exactly this one: 7-Zip with wildcards off, tar with the characters it reads as patterns escaped
                string args = seven ? "x -y -bd -bb0 -spd -snl- -sccUTF-8" + Pass(password) + " -o" + Q(tmp) + " -- " + Q(archive) + " " + Q(name)
                                    : "-x -f " + Q(archive) + " -C " + Q(tmp) + " -- " + Q(Regex.Replace(name, @"([\*\?\[\]])", "\\$1"));
                Func<bool> full = () => Full(folder);
                string output = "", why = null;
                int code = NetZip(tool, archive) ? NetExtract(archive, tmp, name, full, out why) ? 0 : 1 : Exec(tool, args, 30, out output, full, null, IsSevenZip(tool) ? password : null);
                string got = Path.Combine(tmp, name.Replace('/', Path.DirectorySeparatorChar));
                if (!DropLinks(tmp, out int links) || links > 0) { error = "That one is only a link to another place, so there's no file to take out."; return null; }
                if (code != 0 || !File.Exists(got))
                {
                    string clean = output.Replace("Enter password (will not be echoed):", "");
                    error = why != null ? char.ToUpperInvariant(why[0]) + why.Substring(1) + "." : clean.Contains("unreadable filename") ? "Some names in it can't be read by Windows' unpacker. Installing 7-Zip fixes that."
                        : code == -3 ? "Not enough disk space." : Regex.IsMatch(clean, "password|passphrase|encrypted", RegexOptions.IgnoreCase) ? "It's locked with a password." : "Refill couldn't take that file out. Extract here unpacks the whole archive.";
                    return null;
                }
                var mark = WebMark.Read(Paths.Full(archive));
                if (mark != null) WebMark.PutAll(tmp, mark);
                string target = Mover.FreeName(folder, Path.GetFileName(got));
                File.Move(got, target);
                return target;
            }
            catch (Exception ex) { error = ex.Message; return null; }
            finally
            {
                RemoveTemp(tmp);
                UnpackLeft.End(tmp, mine);
            }
        }

        // "Name", "Name (2)", "Name (3)"... never an existing file or folder
        public static string Unique(string dir, string name)
        {
            string p = Path.Combine(dir, name);
            for (int i = 2; File.Exists(p) || Directory.Exists(p); i++) p = Path.Combine(dir, name + " (" + i + ")");
            return p;
        }

        // "What's inside" (power-up): the files in an archive without unpacking it. Size is -1 when the tool doesn't say.
        public static List<(string name, long size)> Peek(string archive, out string error)
        {
            error = null;
            var list = new List<(string, long)>();
            string tool = Tool();
            if (tool == null) { error = "Windows' unpacker (tar.exe) isn't there, and 7-Zip isn't installed."; return list; }
            if (!File.Exists(archive)) { error = "The archive isn't there any more."; return list; }
            if ((error = Shrink.HalfOut(archive)) != null) return list;
            if (NetZip(tool, archive))
                try { return NetList(archive); }
                catch (Exception hid) { Log.Hidden(hid); error = "Couldn't read it. It may be damaged or need a password."; return list; }
            bool seven = IsSevenZip(tool);
            // a made-up password: an archive with locked names fails right away instead of waiting for one
            int code = Exec(tool, seven ? "l -ba -slt -sccUTF-8 -prefill-no-password -- " + Q(archive) : "-tf " + Q(archive), 2, out string output);
            if (code != 0)
            {
                error = code == -2 ? "Listing it took too long."
                    : Regex.IsMatch(output, "password|passphrase|encrypted", RegexOptions.IgnoreCase) ? "It's locked with a password, so Refill can't see inside."
                    : output.Contains("unreadable filename") ? "Windows' own unpacker can't read some names in it. Installing 7-Zip lets Refill look inside."
                    : !seven && Path.GetExtension(archive).Equals(".rar", StringComparison.OrdinalIgnoreCase) ? "Windows' own unpacker can't read this kind of RAR. Installing 7-Zip lets Refill look inside."
                    : "Couldn't read it. It may be damaged or need a password.";
                return list;
            }
            if (seven)
            {
                string name = null; long size = -1; bool folder = false;
                void Flush() { if (name != null && !folder) list.Add((name.Replace('\\', '/'), size)); name = null; size = -1; folder = false; }
                foreach (var raw in output.Split('\n'))
                {
                    string line = raw.TrimEnd('\r');
                    if (line.StartsWith("Path = ")) { Flush(); name = line.Substring(7); }
                    else if (line.StartsWith("Size = ")) long.TryParse(line.Substring(7), out size);
                    else if (line.StartsWith("Folder = +") || line.StartsWith("Attributes = D")) folder = true;
                }
                Flush();
            }
            else
                foreach (var raw in output.Split('\n'))
                {
                    string line = raw.TrimEnd('\r');
                    if (line.Length == 0 || line.EndsWith("/") || line.StartsWith("tar:") || line.StartsWith("bsdtar:")) continue;
                    list.Add((line, -1));
                }
            return list;
        }

        // a few lines for a message box: the first files, how many more, the total
        public static string PeekText(List<(string name, long size)> files, int show = 12)
        {
            if (files.Count == 0) return "It's empty.";
            var sb = new StringBuilder();
            foreach (var f in files.Take(show)) sb.AppendLine(f.name + (f.size >= 0 ? "  (" + Fmt.Bytes(f.size) + ")" : ""));
            if (files.Count > show) sb.AppendLine("and " + (files.Count - show) + " more");
            long total = files.Where(x => x.size > 0).Sum(x => x.size);
            sb.Append(files.Count + (files.Count == 1 ? " file" : " files") + (total > 0 ? ", " + Fmt.Bytes(total) + " unpacked" : "") + ".");
            return sb.ToString();
        }

        // " 42% 17 - name", between carriage returns
        static readonly Regex PercentLine = new Regex(@"^\s*(\d{1,3})%(?:.*? [-+=TUR.] (.*?))?\s*$");
        static bool Percent(string line, ArchiveProgress progress)
        {
            if (progress == null) return false;
            if (line.Trim().Length == 0) return true;   // it wipes its own line with spaces
            var m = PercentLine.Match(line);
            if (!m.Success) return false;
            if (m.Groups[2].Length > 0) progress.Current = m.Groups[2].Value;
            progress.AtPercent(int.Parse(m.Groups[1].Value));
            return true;
        }

        // runs it hidden with nothing to type into; -2 = timed out, -3 = stopped by stop() (both killed).
        // each: every line as it comes (the kept output is cut short, a long list isn't)
        // password: typed into it. progress: the percentages 7-Zip prints (-bsp1) go there and not into the output
        internal static int Exec(string exe, string args, int timeoutMinutes, out string output, Func<bool> stop = null, Action<string> each = null, string password = null, ArchiveProgress progress = null)
        {
            var sb = new StringBuilder();
            void OnOut(string line) { if (line != null && !Percent(line, progress)) lock (sb) { each?.Invoke(line); if (sb.Length < 20000) sb.AppendLine(line); } }
            void OnErr(string line) { if (line != null) lock (sb) { if (line.StartsWith("x ")) each?.Invoke(line); else if (sb.Length < 20000) sb.AppendLine(line); } }
            bool utf8Out = args.Contains(" -sccUTF-8") && IsSevenZip(exe);
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                int code = PipeRun.Exec(exe, args, timeoutMinutes, utf8Out ? new UTF8Encoding(false) : null, password != null ? password + "\n" : null, stop, OnOut, OnErr);
                lock (sb) output = sb.ToString();
                return code;
            }
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true, WindowStyle = ProcessWindowStyle.Hidden,
            };
            if (utf8Out) psi.StandardOutputEncoding = Encoding.UTF8;   // asked for with -sccUTF-8
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (o, e) => OnOut(e.Data);
                p.ErrorDataReceived += (o, e) => OnErr(e.Data);
                p.Start();
                if (password != null)
                    try
                    {
                        var typed = Encoding.UTF8.GetBytes(password + "\n");
                        p.StandardInput.BaseStream.Write(typed, 0, typed.Length); p.StandardInput.BaseStream.Flush();
                    }
                    catch (Exception hid) { Log.Hidden(hid); }   // it ended without asking
                try { p.StandardInput.Close(); } catch (Exception hid) { Log.Hidden(hid); }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                var end = DateTime.UtcNow.AddMinutes(timeoutMinutes);
                while (!p.WaitForExit(250))
                {
                    int why = DateTime.UtcNow > end ? -2 : stop != null && stop() ? -3 : 0;
                    if (why == 0) continue;
                    try { p.Kill(); p.WaitForExit(5000); } catch (Exception hid) { Log.Hidden(hid); }   // gone before its half-unpacked files are deleted
                    lock (sb) output = sb.ToString();
                    return why;
                }
                p.WaitForExit();
                lock (sb) output = sb.ToString();
                return p.ExitCode;
            }
        }
    }
}
