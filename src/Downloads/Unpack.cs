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

    // Unpacks a finished zip / 7z / rar next to itself. Uses 7-Zip when it's installed (it reads everything), else the
    // tar.exe that comes with Windows 10 / 11 (zip, 7z and most rar). The archive itself stays; the files go in a new folder
    // named after it (or the archive's own single top folder). Nothing is unpacked outside that folder.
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

        // the program that unpacks: REFILL_UNPACK (tests), 7-Zip, then Windows' own tar.exe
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
        static bool NetExtract(string archive, string dir, string only, Func<bool> stop, out string error)
        {
            error = null;
            string root = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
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
                        long wrote = 0;
                        using (var from = e.Open())
                        using (var into = new FileStream(to, FileMode.CreateNew, FileAccess.Write))
                        {
                            var buffer = new byte[1 << 20];
                            for (int n; (n = from.Read(buffer, 0, buffer.Length)) > 0;)
                            {
                                if (stop != null && stop()) { error = "not enough disk space"; return false; }
                                into.Write(buffer, 0, n);
                                wrote += n;
                            }
                        }
                        // a locked file kept as it is reads as something else, longer than it says
                        if (wrote != e.Length) { error = "it needs a password"; return false; }
                        File.SetLastWriteTime(to, e.LastWriteTime.DateTime);
                    }
                return true;
            }
            catch (InvalidDataException) { error = "it looks broken or needs a password"; return false; }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        static bool IsSevenZip(string tool) => Path.GetFileNameWithoutExtension(tool).StartsWith("7z", StringComparison.OrdinalIgnoreCase);

        static string Q(string s) => "\"" + s.Replace("\"", "") + "\"";

        // room left free on the drive; and, for an archive unpacked by itself, how big "far bigger than the archive" is
        public static long KeepFree = 200L << 20, AutoBig = 4L << 30;
        public const int AutoRatio = 100;
        public static Func<string, long> FreeBytes = Native.FreeBytes;

        // unpacks it; returns the new folder, or null with the reason in plain words.
        // byItself: nobody clicked Unpack for this one, so an archive that swells enormously is left for them to decide
        public static string Run(string archive, out string error, int timeoutMinutes = 60, bool byItself = false)
        {
            error = null;
            if (!File.Exists(archive)) { error = "the file isn't there any more"; return null; }
            string tool = Tool();
            if (tool == null) { error = "nothing on this PC can unpack it (install 7-Zip)"; return null; }
            string dir = Path.GetDirectoryName(Paths.Full(archive));
            error = TooBig(tool, Paths.Full(archive), dir, byItself);
            if (error != null) return null;
            var mark = WebMark.Read(Paths.Full(archive));
            // sizes in an archive can lie, so the free space is watched while it unpacks too
            Func<bool> full = () => { long f = FreeBytes(dir); return f >= 0 && f < KeepFree / 2; };
            string tmp = Path.Combine(dir, TempPrefix + Guid.NewGuid().ToString("N").Substring(0, 8));
            var mine = UnpackLeft.Begin(tmp);
            try
            {
                Directory.CreateDirectory(tmp);
                string output;
                int code;
                if (NetZip(tool, Paths.Full(archive)))
                {
                    if (!NetExtract(Paths.Full(archive), tmp, null, full, out error)) return null;
                    code = 0; output = "";
                }
                else if (IsSevenZip(tool))
                    // -p with a made-up password: a locked archive fails right away instead of asking
                    code = Exec(tool, "x -y -bd -bb0 -prefill-no-password -o" + Q(tmp) + " " + Q(archive), timeoutMinutes, out output, full);
                else
                {
                    code = Exec(tool, "-x -f " + Q(archive) + " -C " + Q(tmp) + " --passphrase refill-no-password", timeoutMinutes, out output, full);
                    if (code != 0 && Regex.IsMatch(output, "passphrase", RegexOptions.IgnoreCase) && Regex.IsMatch(output, "not supported|unrecognized|unknown|usage", RegexOptions.IgnoreCase))
                        code = Exec(tool, "-x -f " + Q(archive) + " -C " + Q(tmp), timeoutMinutes, out output, full);
                }
                if (code != 0)
                {
                    error = code == -2 ? "it took too long"
                        : code == -3 ? "not enough disk space"
                        : Regex.IsMatch(output, "password|passphrase|encrypted", RegexOptions.IgnoreCase) ? "it needs a password"
                        : output.Contains("unreadable filename") ? Unreadable
                        : Regex.IsMatch(output, "space|ENOSPC", RegexOptions.IgnoreCase) ? "not enough disk space"
                        : Regex.IsMatch(output, @"volume|part\d|missing|unexpected end|truncated", RegexOptions.IgnoreCase) ? "a part is missing or it isn't complete"
                        : "it looks broken or the format isn't supported";
                    return null;
                }
                var entries = Directory.GetFileSystemEntries(tmp);
                if (entries.Length == 0) { error = "it was empty"; return null; }
                // an archive from the internet: every file out of it gets the same mark, so Windows still warns before running one
                if (mark != null)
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

        // only ever Refill's own working folder. An archive can carry read-only files, which Windows won't delete as they are
        internal static void RemoveTemp(string tmp)
        {
            if (!Path.GetFileName(tmp).StartsWith(TempPrefix, StringComparison.Ordinal)) return;
            try
            {
                if (!Directory.Exists(tmp)) return;
                FileOps.Walk(tmp, f => { if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly; return true; });
                Directory.Delete(tmp, true);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // an antivirus looks at new files for a moment and holds them: worth a few more tries before throwing it all away
        static void MoveIn(string from, string to)
        {
            for (int i = 0; ; i++)
            {
                try { Directory.Move(from, to); return; }
                catch (Exception ex) when (i < 20 && !Directory.Exists(to) && (ex is IOException || ex is UnauthorizedAccessException)) { System.Threading.Thread.Sleep(250); }
            }
        }

        // why this archive shouldn't be unpacked (it wouldn't fit), or null. A list that can't be read says nothing:
        // unpacking then gives its own reason, and the free space watch still holds
        static string TooBig(string tool, string archive, string dir, bool byItself)
        {
            long total = 0;
            if (!ListFiles(tool, archive, (name, size) => { if (size > 0) total = size > long.MaxValue - total ? long.MaxValue : total + size; })) return null;
            long free = FreeBytes(dir);
            if (free >= 0 && total > free - KeepFree) return "not enough disk space (it needs " + Fmt.Bytes(total) + ", " + Fmt.Bytes(free) + " is free)";
            if (byItself && total > AutoBig && total / AutoRatio > Math.Max(1, PackedBytes(archive)))
                return "it swells to " + Fmt.Bytes(total) + ", over " + AutoRatio + " times its size. Use Unpack here if you trust it";
            return null;
        }

        // the archive's size on disk, all its parts together
        static long PackedBytes(string archive)
        {
            long bytes = 0;
            try
            {
                string name = Path.GetFileName(archive);
                string stem = FirstPart.IsMatch(name) ? FirstPart.Replace(name, "") : Path.GetFileNameWithoutExtension(name);
                foreach (var f in new DirectoryInfo(Path.GetDirectoryName(archive)).GetFiles())
                    if (f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || f.Name.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase) && LaterPart.IsMatch(f.Name))
                        bytes += f.Length;
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return bytes;
        }

        // a line of "tar -tvf": ...  size  date  time-or-year  name
        static readonly Regex TarLine = new Regex(@"^([-dlhbcps])\S*\s.*?\s(\d+)\s+(?:[A-Z][a-z]{2}\s+\d{1,2}|\d{1,2}\s+[A-Z][a-z]{2})\s+(?:\d{1,2}:\d{2}|\d{4})\s(.*)$");

        // every file in an archive with its unpacked size, however long the list. False when it can't be read
        public static bool ListFiles(string tool, string archive, Action<string, long> file)
        {
            bool seven = IsSevenZip(tool);
            string name = null; long size = -1; bool folder = false;
            void Flush() { if (name != null && !folder) file(name.Replace('\\', '/'), size); name = null; size = -1; folder = false; }
            void Line(string line)
            {
                if (!seven)
                {
                    var m = TarLine.Match(line);
                    if (m.Success && m.Groups[1].Value == "-" && long.TryParse(m.Groups[2].Value, out long n)) file(m.Groups[3].Value, n);
                }
                else if (line.StartsWith("Path = ")) { Flush(); name = line.Substring(7); }
                else if (line.StartsWith("Size = ")) { if (!long.TryParse(line.Substring(7), out size)) size = -1; }
                else if (line.StartsWith("Folder = +") || line.StartsWith("Attributes = D")) folder = true;
            }
            try
            {
                if (NetZip(tool, archive)) { foreach (var x in NetList(archive)) file(x.name, x.size); return true; }
                int code = Exec(tool, seven ? "l -ba -slt -sccUTF-8 -prefill-no-password -- " + Q(archive) : "-tvf " + Q(archive), 2, out _, null, Line);
                Flush();
                return code == 0;
            }
            catch { return false; }
        }

        // takes one file out of an archive into a folder; returns the new file, or null with the reason in plain words
        public static string ExtractOne(string archive, string entry, string folder, out string error)
        {
            error = null;
            if (!File.Exists(archive)) { error = "The archive isn't there anymore."; return null; }
            string tool = Tool();
            if (tool == null) { error = "Nothing on this PC can unpack it. Installing 7-Zip fixes that."; return null; }
            string name = (entry ?? "").Replace('\\', '/');
            var parts = name.Split('/');
            if (name.Length == 0 || name.EndsWith("/") || name.StartsWith("/") || name.IndexOfAny(new[] { ':', '"' }) >= 0 || parts.Any(x => x == ".."))
            { error = "That file's name inside the archive isn't safe to take out."; return null; }
            long size = -1;
            if (!ListFiles(tool, archive, (n, s) => { if (n == name) size = s; })) { error = "Refill couldn't read the archive. Installing 7-Zip may fix that."; return null; }
            long free = FreeBytes(folder);
            if (size > 0 && free >= 0 && size > free - KeepFree) { error = "Not enough disk space (it needs " + Fmt.Bytes(size) + ", " + Fmt.Bytes(free) + " is free)."; return null; }
            string tmp = Path.Combine(folder, TempPrefix + Guid.NewGuid().ToString("N").Substring(0, 8));
            var mine = UnpackLeft.Begin(tmp);
            try
            {
                Directory.CreateDirectory(tmp);
                bool seven = IsSevenZip(tool);
                // exactly this one: 7-Zip with wildcards off, tar with the characters it reads as patterns escaped
                string args = seven ? "x -y -bd -bb0 -spd -prefill-no-password -o" + Q(tmp) + " -- " + Q(archive) + " " + Q(name)
                                    : "-x -f " + Q(archive) + " -C " + Q(tmp) + " -- " + Q(Regex.Replace(name, @"([\*\?\[\]])", "\\$1"));
                Func<bool> full = () => { long f = FreeBytes(folder); return f >= 0 && f < KeepFree / 2; };
                string output = "", why = null;
                int code = NetZip(tool, archive) ? NetExtract(archive, tmp, name, full, out why) ? 0 : 1 : Exec(tool, args, 30, out output, full);
                string got = Path.Combine(tmp, name.Replace('/', Path.DirectorySeparatorChar));
                if (code != 0 || !File.Exists(got))
                {
                    error = why != null ? char.ToUpperInvariant(why[0]) + why.Substring(1) + "." : output.Contains("unreadable filename") ? "Some names in it can't be read by Windows' unpacker. Installing 7-Zip fixes that."
                        : code == -3 ? "Not enough disk space." : Regex.IsMatch(output, "password|passphrase|encrypted", RegexOptions.IgnoreCase) ? "It's locked with a password." : "Refill couldn't take that file out. Extract here unpacks the whole archive.";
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
            if (NetZip(tool, archive))
                try { return NetList(archive); }
                catch (Exception hid) { Log.Hidden(hid); error = "Couldn't read it. It may be damaged or need a password."; return list; }
            bool seven = IsSevenZip(tool);
            // a made-up password: an archive with locked names fails right away instead of waiting for one
            int code = Exec(tool, seven ? "l -ba -slt -prefill-no-password -- " + Q(archive) : "-tf " + Q(archive), 2, out string output);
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

        // runs it hidden with nothing to type into; -2 = timed out, -3 = stopped by stop() (both killed).
        // each: every line as it comes (the kept output is cut short, a long list isn't)
        static int Exec(string exe, string args, int timeoutMinutes, out string output, Func<bool> stop = null, Action<string> each = null)
        {
            var sb = new StringBuilder();
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true, WindowStyle = ProcessWindowStyle.Hidden,
            };
            if (each != null && IsSevenZip(exe)) psi.StandardOutputEncoding = Encoding.UTF8;   // asked for with -sccUTF-8
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (o, e) => { if (e.Data != null) lock (sb) { each?.Invoke(e.Data); if (sb.Length < 20000) sb.AppendLine(e.Data); } };
                p.ErrorDataReceived += (o, e) => { if (e.Data != null) lock (sb) if (sb.Length < 20000) sb.AppendLine(e.Data); };
                p.Start();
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
