using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Refill
{
    // one card on the Gallery's Downloads chip for a file that landed in Downloads from any app (Settings > Downloads >
    // "Downloads history in the Gallery", off by default). Also used to remember a hidden card of a Refill download ("dl:" + id).
    class LandedFile
    {
        public string Key = "";      // the file's NTFS id ("volume-index", stays the same through moves and renames on that drive), else "p:" + path
        public string Path = "";     // where it was last seen
        public string Landed = "";   // where it first landed (in Downloads)
        public string Name = "";
        public long Size;
        public DateTime When;        // when it landed (UTC)
        public bool Hidden;          // Hide on its card: the card goes, the file stays
        public bool Gone;            // not found anywhere any more (deleted, or moved to another drive)

        public string Pack()
        {
            var o = new Dictionary<string, object> { ["key"] = Key, ["path"] = Path, ["landed"] = Landed, ["name"] = Name, ["size"] = Size, ["when"] = When == DateTime.MinValue ? "" : When.ToString("o", CultureInfo.InvariantCulture) };
            if (Hidden) o["hidden"] = true;
            if (Gone) o["gone"] = true;
            return JsonOut.Write(o);
        }

        public static LandedFile Unpack(string line)
        {
            if (!(MiniJson.Parse(line) is Dictionary<string, object> o)) return null;
            string S(string k) => MiniJson.Str(o, k) ?? "";
            var f = new LandedFile { Key = S("key"), Path = S("path"), Landed = S("landed"), Name = S("name"), Size = (long)MiniJson.Num(o, "size"), Hidden = MiniJson.Bool(o, "hidden"), Gone = MiniJson.Bool(o, "gone") };
            f.When = DateTime.TryParse(S("when"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : DateTime.MinValue;
            return f.Key.Length == 0 ? null : f;
        }
    }

    static class DlHistory
    {
        public static string FilePath => System.IO.Path.Combine(Paths.DataDir, "landed.jsonl");
        public const int Keep = 2000;   // newest cards kept (hidden ones too, so they stay hidden)

        // the watcher writes, the window hides and follows: one at a time across both processes
        static T Locked<T>(Func<T> f)
        {
            try { return DataFile.Locked("Local\\Refill.Landed.v1", 10000, f); }
            catch (IOException ex) { Log.Write("downloads history: " + ex.Message); return default(T); }   // busy: no change, rather than one saved over another
        }

        public static List<LandedFile> Load(string file = null)
        {
            file = file ?? FilePath;
            var list = new List<LandedFile>();
            try
            {
                if (!File.Exists(file)) return list;
                foreach (var l in File.ReadAllLines(file, Encoding.UTF8)) { var f = l.Trim().Length > 0 ? LandedFile.Unpack(l) : null; if (f != null) list.Add(f); }
            }
            catch (Exception ex) { Log.Crash(ex); }
            return list;
        }

        public static void Save(List<LandedFile> list, string file = null)
        {
            file = file ?? FilePath;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
                var keep = list.OrderByDescending(x => x.When).Take(Keep).OrderBy(x => x.When).Select(x => x.Pack());
                string tmp = file + ".tmp";
                File.WriteAllLines(tmp, keep, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public static T Update<T>(Func<List<LandedFile>, (bool changed, T result)> f, string file = null) =>
            Locked(() => { var l = Load(file); var (changed, r) = f(l); if (changed) Save(l, file); return r; });

        // a file that should get no card: hidden or system files, unfinished downloads, browser and aria2 leftovers
        public static bool Skip(string path)
        {
            try
            {
                string name = System.IO.Path.GetFileName(path) ?? "";
                if (name.Length == 0 || Classifier.IsPartial(name) || name.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase)) return true;
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.StartsWith("~$")) return true;
                var fi = new FileInfo(path);
                return !fi.Exists || (fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
            }
            catch { return true; }
        }

        // a file that has landed: a new card, unless it already has one (the same file, or the same path)
        public static bool Note(string path, DateTime now, string file = null)
        {
            if (Skip(path)) return false;
            string full = Paths.Full(path);
            string key = KeyOf(full);
            long size = 0; try { size = new FileInfo(full).Length; } catch (Exception hid) { Log.Hidden(hid); }
            return Update(l =>
            {
                if (l.Any(x => x.Key == key || key.StartsWith("p:") && !x.Gone && Paths.Same(x.Path, full))) return (false, false);   // by id when the drive has ids
                l.Add(new LandedFile { Key = key, Path = full, Landed = full, Name = System.IO.Path.GetFileName(full), Size = size, When = now });
                return (true, true);
            }, file);
        }

        public static string KeyOf(string path) => FileId(path) ?? "p:" + Paths.Full(path).ToLowerInvariant();

        // where the file is now, and whether it is gone. whereNow follows Refill's own moves (its history), for drives
        // without file ids. Updates f.Path / f.Gone; returns true when either changed.
        public static bool Follow(LandedFile f, Func<string, DateTime, string> whereNow)
        {
            // a row an older Refill saved with the Recycle Bin's path goes back to where the file landed
            bool healed = InBin(f.Path);
            if (healed)
                f.Path = !string.IsNullOrEmpty(f.Landed) && !InBin(f.Landed) ? f.Landed
                    : System.IO.Path.Combine((string.IsNullOrEmpty(f.Landed) ? null : System.IO.Path.GetDirectoryName(f.Landed)) ?? "", f.Name ?? "");
            string now = Find(f, whereNow);
            // an unplugged drive says nothing about the file; another file under its name does, and so does finding it in the Recycle Bin
            bool gone = now == null && (InBin(f.Path) || !f.Key.StartsWith("p:") && InBin(PathOfId(f.Key, f.Path)) || File.Exists(f.Path) || Refill.Gone.Missing(f.Path));
            if (now == null && !gone) now = f.Path;
            bool changed = healed || gone != f.Gone || (!gone && !string.Equals(now, f.Path, StringComparison.Ordinal));
            f.Gone = gone;
            if (!gone) f.Path = now;
            return changed;
        }

        static string Find(LandedFile f, Func<string, DateTime, string> whereNow)
        {
            bool byId = !f.Key.StartsWith("p:");
            if (!InBin(f.Path) && File.Exists(f.Path) && (!byId || FileId(f.Path) == null || FileId(f.Path) == f.Key)) return f.Path;
            if (byId) { string p = PathOfId(f.Key, f.Path); if (p != null && !InBin(p) && File.Exists(p)) return p; }
            try { string p = whereNow?.Invoke(f.Path, f.When.AddMinutes(-1)); if (!string.IsNullOrEmpty(p) && !InBin(p) && File.Exists(p)) return p; } catch (Exception hid) { Log.Hidden(hid); }
            return null;
        }

        // a file id follows a file into the Recycle Bin; in there it counts as deleted
        internal static bool InBin(string p) => p != null && p.IndexOf("\\$Recycle.Bin\\", StringComparison.OrdinalIgnoreCase) >= 0;

        // the line under a card: "Moved to Music", "Deleted", or "" while it is still where it landed
        public static string Status(LandedFile f)
        {
            if (f.Gone) return "Deleted";
            string from = System.IO.Path.GetDirectoryName(f.Landed) ?? "", at = System.IO.Path.GetDirectoryName(f.Path) ?? "";
            if (Paths.Same(from, at)) return "";
            string folder = System.IO.Path.GetFileName(at.TrimEnd('\\', '/'));
            return "Moved to " + (folder.Length > 0 ? folder : at);
        }

        // Hide: the card goes, the file is never touched. A Refill download's card is remembered as "dl:" + its id.
        public static void Hide(string key, string name, string path, string file = null) => Update(l =>
        {
            var f = l.FirstOrDefault(x => x.Key == key);
            if (f == null) l.Add(f = new LandedFile { Key = key, Name = name ?? "", Path = path ?? "", Landed = path ?? "", When = DateTime.UtcNow });
            if (f.Hidden) return (false, 0);
            f.Hidden = true;
            return (true, 0);
        }, file);

        public static int Unhide(Func<LandedFile, bool> which, string file = null) => Update(l =>
        {
            int n = 0;
            foreach (var f in l.Where(x => x.Hidden && which(x))) { f.Hidden = false; n++; }
            // a Refill download's hide note is only a note: drop it once shown again
            l.RemoveAll(x => !x.Hidden && x.Key.StartsWith("dl:"));
            return (n > 0, n);
        }, file);

        public static List<LandedFile> HiddenCards(string file = null) => Load(file).Where(x => x.Hidden).OrderByDescending(x => x.When).ToList();

        // ------------------------------------------------------------ NTFS file ids
        const uint FILE_READ_ATTRIBUTES = 0x80, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

        // 52 bytes, no padding: each FILETIME is two DWORDs (a long here would be 8-aligned and shift every later field)
        [StructLayout(LayoutKind.Sequential)]
        internal struct BY_HANDLE_FILE_INFORMATION
        {
            public uint Attributes;
            public uint CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, WrittenLow, WrittenHigh;
            public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

        [StructLayout(LayoutKind.Sequential)] struct FILE_ID_DESCRIPTOR { public uint Size; public int Type; public long FileId; public long Pad; }
        [DllImport("kernel32.dll", SetLastError = true)] static extern SafeFileHandle OpenFileById(SafeFileHandle volume, ref FILE_ID_DESCRIPTOR id, uint access, uint share, IntPtr sec, uint flags);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern uint GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, uint len, uint flags);

        static bool OnWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        // "<volume serial>-<file index>" in hex, or null (not Windows, a drive without ids, or can't open it)
        public static string FileId(string path)
        {
            if (!OnWindows) return null;
            try
            {
                using (var h = Native.CreateFile(path, FILE_READ_ATTRIBUTES, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE, IntPtr.Zero, Native.OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    if (h.IsInvalid || !GetFileInformationByHandle(h, out var i)) return null;
                    ulong index = ((ulong)i.IndexHigh << 32) | i.IndexLow;
                    if (index == 0) return null;
                    return i.VolumeSerial.ToString("x8") + "-" + index.ToString("x16");
                }
            }
            catch { return null; }
        }

        // the path of a file id today, looked up on the drive it landed on (a move to another drive gives it a new id)
        public static string PathOfId(string key, string hint)
        {
            if (!OnWindows) return null;
            try
            {
                int dash = key.IndexOf('-');
                if (dash <= 0 || !ulong.TryParse(key.Substring(dash + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong index)) return null;
                string root = Native.VolumeOf(hint);
                if (string.IsNullOrEmpty(root)) return null;
                using (var vol = Native.CreateFile(root, FILE_READ_ATTRIBUTES, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE, IntPtr.Zero, Native.OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    if (vol.IsInvalid) return null;
                    var d = new FILE_ID_DESCRIPTOR { Size = (uint)Marshal.SizeOf(typeof(FILE_ID_DESCRIPTOR)), Type = 0, FileId = (long)index };
                    using (var h = OpenFileById(vol, ref d, FILE_READ_ATTRIBUTES, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE, IntPtr.Zero, FILE_FLAG_BACKUP_SEMANTICS))
                    {
                        if (h.IsInvalid) return null;
                        var sb = new StringBuilder(1024);
                        uint n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, 0);
                        if (n == 0 || n >= sb.Capacity) return null;
                        string p = sb.ToString();
                        if (p.StartsWith(@"\\?\UNC\")) p = @"\\" + p.Substring(8);
                        else if (p.StartsWith(@"\\?\")) p = p.Substring(4);
                        return FileId(p) == key ? p : null;   // the id now names another file: not ours
                    }
                }
            }
            catch { return null; }
        }
    }
}
