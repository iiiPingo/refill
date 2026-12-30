using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Refill
{
    // An archive Refill writes out itself, many files at once: FastZip reads a zip, FastSeven lets 7-Zip read the rest.
    // Only ordinary archives; for anything else Read gives null and the usual unpacker does it.
    abstract class FastArchive
    {
        public static bool On = true;      // tests: off, so 7-Zip and tar do every archive

        public readonly List<Entry> Entries = new List<Entry>();

        // everything into dir (new and empty), each file with the mark. False when one thing wasn't right: nothing in dir can
        // be trusted then. stop is asked a few times a second, from any thread
        public abstract bool Extract(string dir, byte[] mark, Func<bool> stop, ArchiveProgress progress);

        public static FastArchive Read(string tool, string archive) => !On ? null : (FastArchive)FastZip.Read(archive) ?? FastSeven.Read(tool, archive);

        // Writing many files at once pays off with many small files. A big file is quicker in 7-Zip's own hands (measured,
        // 300 MB: zip 2.6 s against 3.6 s here, 7z 0.8 s against 1.1 s)
        public bool BigFiles()
        {
            long total = 0, largest = 0; int files = 0;
            foreach (var e in Entries) if (!e.Folder) { files++; total += e.Size; largest = Math.Max(largest, e.Size); }
            if (files == 0 || files > Few) return false;
            // a zip's files unpack side by side, so there it takes one file that is most of the archive
            return this is FastZip ? largest > BigOne && largest > total / 2 : total / files > BigOne;
        }

        public const int Few = 64;
        public static long BigOne = 32 << 20;   // tests make it small

        public sealed class Entry
        {
            public string Name;            // with /, a folder without one at its end
            public bool Folder;
            public long Size, Packed, At, Limit;   // At: its local header; Limit: next entry's At (or central dir)
            public uint Crc;
            public bool Deflated;
            public DateTime? When;         // UTC
            public FileAttributes Attributes;
        }

        // measured on 20 threads: 8 is as quick as 16 or 24, past that Windows and the antivirus are what it waits for
        protected const int Workers = 8;
        static readonly HashSet<string> Devices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "COM\u00b9", "COM\u00b2", "COM\u00b3", "LPT\u00b9", "LPT\u00b2", "LPT\u00b3",
        };

        protected static bool PlainName(string name)
        {
            if (name.Length == 0 || name.Length > 2000) return false;
            foreach (var part in name.Split('/'))
            {
                if (part.Length == 0 || part.Length > 255 || part.EndsWith(".") || part.EndsWith(" ")) return false;   // "", ".", ".." too
                foreach (char c in part) if (c < ' ' || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|') return false;
                int dot = part.IndexOf('.');
                if (Devices.Contains((dot < 0 ? part : part.Substring(0, dot)).TrimEnd(' '))) return false;
            }
            return true;
        }

        // no name twice (a and A are one to Windows), and no file that is also a folder
        protected bool NamesAddUp()
        {
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in Entries)
            {
                if (e.Folder) { if (!folders.Add(e.Name)) return false; } else if (!files.Add(e.Name)) return false;
            }
            foreach (var e in Entries)
                for (int i = e.Name.LastIndexOf('/'); i > 0; i = e.Name.LastIndexOf('/', i - 1)) if (!folders.Add(e.Name.Substring(0, i))) break;
            if (files.Overlaps(folders)) return false;
            foreach (var e in Entries.Where(x => x.Folder))   // the ones named by the zip itself: their parents too
                for (int i = e.Name.LastIndexOf('/'); i > 0; i = e.Name.LastIndexOf('/', i - 1)) if (files.Contains(e.Name.Substring(0, i))) return false;
            return true;
        }

        // makes every folder; gives back the function from an entry's name to its path
        protected Func<string, string> MakeFolders(string dir)
        {
            string root = WebMark.Long(Path.GetFullPath(dir).TrimEnd('\\')) + "\\";
            string To(string name) => root + name.Replace('/', '\\');
            var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in Entries)
            {
                int cut = e.Name.LastIndexOf('/');
                string d = e.Folder ? e.Name : cut > 0 ? e.Name.Substring(0, cut) : "";
                if (d.Length > 0 && made.Add(d)) Directory.CreateDirectory(To(d));
            }
            return To;
        }

        protected void DateFolders(Func<string, string> to)
        {
            foreach (var e in Entries.Where(x => x.Folder && x.When != null).OrderByDescending(x => x.Name.Length))
                try { Directory.SetLastWriteTimeUtc(to(e.Name), e.When.Value); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // one new file: fill puts the bytes in, then the mark, the date and the attributes
        protected static bool Write(Entry e, string to, byte[] mark, Func<FileStream, bool> fill, bool flush = false)
        {
            using (var into = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096))
            {
                if (e.Size > 1 << 20) into.SetLength(e.Size);   // in one piece on the drive; the room for it was checked
                if (!fill(into)) return false;
                into.Flush();
                if (mark != null && !Native.WriteStream(to, "Zone.Identifier", mark, flush)) return false;   // while it is still open: the antivirus looks once
                if (e.When != null) { long t = e.When.Value.ToFileTimeUtc(); if (t > 0) SetFileTime(into.SafeFileHandle, IntPtr.Zero, IntPtr.Zero, ref t); }
                if (flush) into.Flush(true);   // on the disk itself, not only in Windows' memory
            }
            if (e.Attributes != 0) File.SetAttributes(to, e.Attributes);
            return true;
        }

        internal static class Crc
        {
            static readonly uint[] T = Table();
            static uint[] Table()
            {
                var t = new uint[16 * 256];
                for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1; t[i] = c; }
                for (int i = 256; i < t.Length; i++) t[i] = t[i - 256] >> 8 ^ t[t[i - 256] & 255];
                return t;
            }

            public static unsafe uint Add(uint crc, byte[] data, int n)
            {
                crc = ~crc;
                fixed (byte* d = data) fixed (uint* t = T)
                {
                    byte* p = d;
                    for (; n >= 16; n -= 16, p += 16)
                    {
                        uint a = *(uint*)p ^ crc, b = *(uint*)(p + 4), c = *(uint*)(p + 8), e = *(uint*)(p + 12);
                        crc = t[15 * 256 + (a & 255)] ^ t[14 * 256 + (a >> 8 & 255)] ^ t[13 * 256 + (a >> 16 & 255)] ^ t[12 * 256 + (a >> 24)]
                            ^ t[11 * 256 + (b & 255)] ^ t[10 * 256 + (b >> 8 & 255)] ^ t[9 * 256 + (b >> 16 & 255)] ^ t[8 * 256 + (b >> 24)]
                            ^ t[7 * 256 + (c & 255)] ^ t[6 * 256 + (c >> 8 & 255)] ^ t[5 * 256 + (c >> 16 & 255)] ^ t[4 * 256 + (c >> 24)]
                            ^ t[3 * 256 + (e & 255)] ^ t[2 * 256 + (e >> 8 & 255)] ^ t[256 + (e >> 16 & 255)] ^ t[e >> 24];
                    }
                    for (; n > 0; n--) crc = crc >> 8 ^ t[(crc ^ *p++) & 255];
                }
                return ~crc;
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileTime(SafeFileHandle file, IntPtr created, IntPtr read, ref long written);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint how, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, int[] ask, int askSize, byte[] answer, int answerSize, out int got, IntPtr overlapped);

        // a hard disk with a moving head, or a drive that won't say (a network place, some USB sticks)
        protected static bool Spins(string path)
        {
            try
            {
                string drive = Path.GetPathRoot(Path.GetFullPath(path));
                if (drive.Length < 2 || drive[1] != ':') return true;
                using (var h = CreateFile(@"\\.\" + drive.Substring(0, 2), 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                {
                    var answer = new byte[12];   // STORAGE_PROPERTY_QUERY: StorageDeviceSeekPenaltyProperty
                    if (h.IsInvalid || !DeviceIoControl(h, 0x2D1400, new[] { 7, 0, 0 }, 12, answer, 12, out int got, IntPtr.Zero) || got < 9) return true;
                    return answer[8] != 0;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); return true; }
        }
    }

    // 7z, rar and the zips FastZip leaves: 7-Zip unpacks them into a pipe, one file after another, and Refill cuts the
    // stream at the sizes from the list and writes the files on several threads. The checksum of every file has to match.
    sealed class FastSeven : FastArchive
    {
        const int Small = 1 << 20, Waiting = 64;
        string tool, path;

        public new static FastSeven Read(string tool, string archive)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || !Unpack.IsSevenZip(tool)) return null;
            try
            {
                var a = new FastSeven { tool = tool, path = archive };
                return a.Load() ? a : null;
            }
            catch (Exception hid) { Log.Hidden(hid); return null; }
        }

        bool Load()
        {
            Dictionary<string, string> now = null; bool good = true;
            void Line(string line)
            {
                int cut = line.IndexOf(" = ", StringComparison.Ordinal);
                string key = cut > 0 ? line.Substring(0, cut) : line.EndsWith(" =") ? line.Substring(0, line.Length - 2) : null;
                if (key == null) return;
                if (key == "Path") { Take(); now = new Dictionary<string, string>(); }
                if (now != null) { if (now.ContainsKey(key)) good = false; else now[key] = cut > 0 ? line.Substring(cut + 3) : ""; }
            }
            void Take()
            {
                if (now == null || !good) return;
                var e = One(now);
                if (e == null || Entries.Count >= 200000) good = false; else Entries.Add(e);
            }
            // -slmu: dates in UTC. An older 7-Zip without it fails here, and the usual way does the work
            int code = Unpack.Exec(tool, "l -ba -slt -sccUTF-8 -slmu -prefill-no-password -- " + Unpack.Q(path), 2, out _, () => !good, Line);
            Take();
            return code == 0 && good && Entries.Count > 0 && NamesAddUp();
        }

        static readonly Regex Unix = new Regex(@"(?:^|\s)([-dlcbps])[-rwxsStT]{9}$");

        static Entry One(Dictionary<string, string> v)
        {
            string V(string k) => v.TryGetValue(k, out string x) ? x : "";
            string attributes = V("Attributes");
            var unix = Unix.Match(attributes);
            // links, locked files, second streams, files the archive only says to delete
            if (V("Symbolic Link") != "" || V("Hard Link") != "" || V("Copy Link") != "" || V("Link") != "" || V("Encrypted") == "+" || V("Alternate Stream") == "+" || V("Anti") == "+"
                || unix.Success && unix.Groups[1].Value != "-" && unix.Groups[1].Value != "d") return null;
            string dos = attributes.Split(' ')[0];
            if (dos.IndexOf('L') >= 0 || dos.IndexOf('l') >= 0 && !unix.Success) return null;   // reparse point
            var e = new Entry { Name = V("Path").Replace('\\', '/'), Folder = V("Folder") == "+" || dos.StartsWith("D") || unix.Groups[1].Value == "d" };
            if (!PlainName(e.Name)) return null;
            if (!e.Folder)
            {
                if (!long.TryParse(V("Size"), NumberStyles.None, CultureInfo.InvariantCulture, out e.Size)) return null;
                if (e.Size > 0 && !uint.TryParse(V("CRC"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out e.Crc)) return null;   // nothing to check it with
                if (!dos.StartsWith("-") && !(unix.Success && dos == unix.Value.Trim()))
                    e.Attributes = (dos.Contains("R") ? FileAttributes.ReadOnly : 0) | (dos.Contains("H") ? FileAttributes.Hidden : 0) | (dos.Contains("S") ? FileAttributes.System : 0);
            }
            string when = V("Modified").TrimEnd('Z');
            if (when.Length >= 19)
            {
                if (when.Length > 27) when = when.Substring(0, 27);
                if (!DateTime.TryParse(when, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)) return null;
                e.When = t;
            }
            return e;
        }

        public override bool Extract(string dir, byte[] mark, Func<bool> stop, ArchiveProgress progress)
        {
            if (stop != null && stop()) return false;
            var to = MakeFolders(dir);
            bool bad = false; long done = 0;
            void Fail(Exception ex) { Log.Write("fast unpack: " + ex.Message); Volatile.Write(ref bad, true); }
            using (var p = new PipeRun(tool, "x -so -bd -prefill-no-password -- " + Unpack.Q(path)))
            using (var small = new BlockingCollection<(Entry e, byte[] b)>(Waiting))
            {
                using (var watch = new Timer(_ =>
                {
                    try { if (Volatile.Read(ref bad) || stop != null && stop()) { Volatile.Write(ref bad, true); p.Kill(); } }
                    catch (Exception hid) { Log.Hidden(hid); }
                }, null, 200, 200))
                {
                    var writers = new List<Task>();
                    Task Go(Action a) => Task.Factory.StartNew(() => { try { a(); } catch (Exception ex) { Fail(ex); } }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    int count = Spins(dir) ? 1 : Math.Max(2, Math.Min(Workers, Environment.ProcessorCount));
                    for (int i = 0; i < count; i++)
                        writers.Add(Go(() =>
                        {
                            foreach (var x in small.GetConsumingEnumerable())
                            {
                                if (Volatile.Read(ref bad)) continue;   // emptied to the end, so the reader never waits for ever
                                try
                                {
                                    if (Crc.Add(0, x.b, x.b.Length) != x.e.Crc || !Write(x.e, to(x.e.Name), mark, f => { f.Write(x.b, 0, x.b.Length); return true; })) Volatile.Write(ref bad, true);
                                }
                                catch (Exception ex) { Fail(ex); }
                            }
                        }));
                    var bigs = new List<Task>();
                    try
                    {
                        var from = p.Output;
                        bool Fill(byte[] b, int n) { for (int k = 0, r; k < n; k += r) if ((r = from.Read(b, k, n - k)) == 0) return false; return true; }
                        foreach (var e in Entries)
                        {
                            if (e.Folder) continue;
                            if (Volatile.Read(ref bad)) break;
                            progress.Current = e.Name;
                            if (e.Size <= Small)
                            {
                                var b = new byte[e.Size];
                                if (!Fill(b, b.Length)) { Volatile.Write(ref bad, true); break; }
                                small.Add((e, b));
                                progress.At(done += b.Length);
                                continue;
                            }
                            var full = new BlockingCollection<byte[]>(4); var spare = new ConcurrentBag<byte[]>(); var ended = false;
                            var big = Go(() =>
                            {
                                try
                                {
                                    bool ok = Write(e, to(e.Name), mark, f =>
                                    {
                                        uint crc = 0; long left = e.Size;
                                        foreach (var b in full.GetConsumingEnumerable())
                                        {
                                            int n = (int)Math.Min(left, b.Length);
                                            crc = Crc.Add(crc, b, n); f.Write(b, 0, n); left -= n;
                                            spare.Add(b);
                                        }
                                        return left == 0 && crc == e.Crc;
                                    });
                                    if (!ok) Volatile.Write(ref bad, true);
                                }
                                finally { Volatile.Write(ref ended, true); }
                            });
                            bigs.Add(big);
                            for (long left = e.Size; left > 0 && !Volatile.Read(ref bad);)
                            {
                                if (!spare.TryTake(out var b)) b = new byte[Small];
                                int n = (int)Math.Min(left, Small);
                                if (!Fill(b, n)) { Volatile.Write(ref bad, true); break; }
                                while (!full.TryAdd(b, 100)) if (Volatile.Read(ref ended) || Volatile.Read(ref bad)) { Volatile.Write(ref bad, true); break; }
                                left -= n;
                                progress.At(done += n);
                            }
                            full.CompleteAdding();
                            if (count == 1 || bigs.Count(t => !t.IsCompleted) >= 3) big.Wait();
                        }
                        if (!bad && from.ReadByte() >= 0) bad = true;   // more than the list said
                    }
                    catch (Exception ex) { Fail(ex); }
                    small.CompleteAdding();
                    Task.WaitAll(writers.Concat(bigs).ToArray());
                    if (bad) p.Kill();
                    int code = p.Wait(10000);
                    if (code == -1) p.Kill();
                    if (bad || code != 0) return false;
                }
            }
            DateFolders(to);
            return true;
        }
    }
}
