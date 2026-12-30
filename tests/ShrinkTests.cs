using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using Refill;

// Freeing an archive while it unpacks. Made-up files in the temp folder only, and broken on purpose in every way there is.
// The one rule behind all of it (ShrinkSafe): at every moment every file is whole in the folder or whole in the archive.
static partial class Test
{
    // apart, so they can run side by side
    static void ShrinkSets()
    {
        for (int i = 0; i < 4; i++) { int k = i; Run("freeing unpack: whole " + (k + 1), () => ShrinkTry(() => ShrinkWhole(k))); }
        Run("freeing unpack: refused", () => ShrinkTry(ShrinkElsewhere, ShrinkRefused));
        Run("freeing unpack: stopped", () => ShrinkTry(ShrinkStops));
        Run("freeing unpack: carried on", () => ShrinkTry(ShrinkResume, ShrinkMeddled));
        for (int i = 0; i < 4; i++) { int k = i; Run("freeing unpack: power cut " + (k + 1), () => ShrinkTry(() => ShrinkKilled(k))); }
        Run("freeing unpack: power cut again and again", () => ShrinkTry(ShrinkKilledAgain));
        for (int i = 0; i < 4; i++) { int k = i; Run("freeing unpack: any moment " + (k + 1), () => ShrinkTry(() => ShrinkKilledAny(k))); }
        Run("freeing unpack: window", () => ShrinkTry(ShrinkWindow));
    }

    static void ShrinkTry(params Action[] all)
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        string was = Paths.DataDir; long keep = Unpack.KeepFree; var bytes = Unpack.FreeBytes;
        Unpack.KeepFree = 1 << 20; HeldParts.Share = Native.FILE_SHARE_READ;   // so ShrinkSafe can look in the middle
        try { foreach (var a in all) a(); }
        finally { Paths.DataDir = was; Unpack.KeepFree = keep; Unpack.FreeBytes = bytes; Shrink.Step = null; HeldParts.Share = 0; }
    }

    sealed class Made
    {
        public string Dir, Zip, Data; public List<string> Parts;
        public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
        public string[] Shas() => Parts.Select(f => File.Exists(f) ? ShrinkSha(f) : "gone").ToArray();
        public string Pre = "";   // the archive's own top folder
    }

    static string ShrinkSha(string f) { using (var h = SHA256.Create()) using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) return BitConverter.ToString(h.ComputeHash(s)); }

    // cut: the size of each part, 0 = one zip. small: how many little files beside the big ones
    static Made ShrinkZip(string name, int cut = 0, string top = "", int small = 40, int bigs = 3, bool stored = false)
    {
        var m = new Made { Dir = Path.Combine(root, "shrink", name), Pre = top };
        m.Data = Path.Combine(m.Dir, "data"); Directory.CreateDirectory(m.Data); Paths.DataDir = m.Data;
        string at = Path.Combine(m.Dir, "in"); Directory.CreateDirectory(at);
        var rnd = new Random(name.Length * 7 + small);
        byte[] Some(int n, bool dense) { var b = new byte[n]; rnd.NextBytes(b); if (!dense) for (int i = 0; i < n; i++) b[i] = (byte)(b[i] & 7); return b; }
        for (int i = 0; i < bigs; i++) m.Files["big/film " + i + ".bin"] = Some(1300000 + i * 700001, i % 2 == 0);
        for (int i = 0; i < small; i++) m.Files["small/" + (i % 3) + "/n" + i + ".txt"] = Some(i * 997, false);
        m.Files["\u0645\u0644\u0641 \u0639\u0631\u0628\u064a.txt"] = Some(5000, false);
        m.Files["empty.txt"] = new byte[0];
        string zip = Path.Combine(at, "pack.zip");
        using (var z = new ZipArchive(File.Create(zip), ZipArchiveMode.Create))
        {
            z.CreateEntry(top + "nothing in it/");
            foreach (var f in m.Files)
            {
                var e = z.CreateEntry(top + f.Key, stored ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
                e.LastWriteTime = new DateTimeOffset(2020, 5, 4, 3, 2, 0, TimeSpan.Zero);
                using (var s = e.Open()) s.Write(f.Value, 0, f.Value.Length);
            }
        }
        m.Zip = zip; m.Parts = new List<string> { zip };
        if (cut > 0)
        {
            var all = File.ReadAllBytes(zip); File.Delete(zip); m.Parts.Clear();
            for (int i = 0; i * (long)cut < all.Length; i++)
            {
                string p = zip + "." + (i + 1).ToString("000"); m.Parts.Add(p);
                using (var s = File.Create(p)) s.Write(all, i * cut, Math.Min(cut, all.Length - i * cut));
            }
            m.Zip = m.Parts[0];
        }
        return m;
    }

    static string Target(Made m) => Path.Combine(m.Dir, "in", m.Pre.Length > 0 ? m.Pre.TrimEnd('/') : "pack");
    static string Halfway(Made m) => Target(m) + " (not finished)";

    // the folder holds exactly these files, whole, and nothing of Refill's own is left anywhere
    static string ShrinkDone(Made m, UnpackResult r, string folder = null, int extra = 0)
    {
        folder = folder ?? Target(m);
        if (r.Error != null) return "error: " + r.Error;
        if (r.Folder != folder) return "in " + r.Folder;
        foreach (var f in m.Files)
        {
            string p = Path.Combine(folder, f.Key.Replace('/', '\\'));
            if (!File.Exists(p)) return "no " + f.Key;
            if (!File.ReadAllBytes(p).SequenceEqual(f.Value)) return "wrong bytes in " + f.Key;
        }
        int n = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length;
        if (n != m.Files.Count + extra) return n + " files";
        if (!Directory.Exists(Path.Combine(folder, "nothing in it"))) return "the empty folder is missing";
        if (m.Parts.Any(File.Exists)) return "the archive is still there";
        if (Directory.Exists(Halfway(m))) return "the working folder is still there";
        if (ShrinkLog.Any) return "the log is still there";
        return null;
    }

    // every file whole in one of the two places; the first that isn't, or null
    static string ShrinkSafe(Made m)
    {
        string folder = Directory.Exists(Halfway(m)) ? Halfway(m) : Target(m);
        FastZip zip = null; HeldParts held = null;
        try
        {
            if (m.Parts.All(File.Exists)) { held = HeldParts.Open(m.Parts, false, out _); if (held != null) zip = FastZip.Read(held.Reader, m.Zip); }
            foreach (var f in m.Files)
            {
                string p = Path.Combine(folder, f.Key.Replace('/', '\\'));
                try { if (File.Exists(p) && File.ReadAllBytes(p).SequenceEqual(f.Value)) continue; } catch (IOException) { }
                var e = zip?.Entries.FirstOrDefault(x => x.Name == m.Pre + f.Key);
                if (e == null) return f.Key + " (no archive)";
                using (var s = held.Reader()) if (!zip.Check(s, e, new byte[1 << 18])) return f.Key;
            }
            return null;
        }
        finally { held?.Dispose(); }
    }

    static long OnDisk(string f)
    {
        uint low = GetCompressedFileSizeW(f, out uint high);
        return low == uint.MaxValue ? 0 : (long)high << 32 | low;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetCompressedFileSizeW(string f, out uint high);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateHardLinkW(string name, string of, IntPtr none);

    // a made-up drive: only this test's own files are on it
    static Func<string, long> Drive(Made m, long size) => _ => size - new DirectoryInfo(Path.Combine(m.Dir, "in")).GetFiles("*", SearchOption.AllDirectories).Sum(f => OnDisk(f.FullName));

    static void ShrinkWhole(int k)
    {
        foreach (var (name, cut, top, stored) in new[] { ("one", 0, "", false), ("one stored", 0, "My things/", true), ("cut", 700001, "", false), ("cut small", 90001, "My things/", true) }.Skip(k).Take(1))
        {
            var m = ShrinkZip(name, cut, top, stored: stored);
            var mark = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n"); WebMark.Put(m.Zip, mark);
            long packed = m.Parts.Sum(f => new FileInfo(f).Length), unpacked = m.Files.Sum(f => (long)f.Value.Length);
            // just as much room as it says it needs, on a drive that counts what is really on it
            Unpack.FreeBytes = _ => long.MaxValue / 2;
            Shrink.WhyNot(m.Zip, null, out long needs);
            long size = packed + needs + Unpack.KeepFree + (64 << 10), least = long.MaxValue;
            var drive = Drive(m, size);
            Unpack.FreeBytes = d => { long f = drive(d); least = Math.Min(least, f); return f; };
            string bad = null; int points = 0;
            Shrink.Step = s => { points++; bad = bad ?? (ShrinkSafe(m) is string x ? x + " at " + s : null); least = Math.Min(least, drive(null)); };
            string no = Shrink.WhyNot(m.Zip, null, out _);
            var p = new ArchiveProgress();
            var r = Shrink.Run(m.Zip, null, p);
            Shrink.Step = null;
            string done = ShrinkDone(m, r);
            Check(no == null && done == null, name + ": everything out and right, the archive gone", no ?? done);
            Check(bad == null && points > 40, name + ": at every moment each file is whole in one of the two places (" + points + " looks)", bad);
            Check(needs < unpacked && least >= Unpack.KeepFree, name + ": it needs less room than the files, and never took more than it said", needs + " of " + unpacked + ", least free " + least);
            string film = Path.Combine(Target(m), "big", "film 1.bin");
            Check(WebMark.Read(film)?.SequenceEqual(mark) == true && File.GetLastWriteTimeUtc(film).Year == 2020 && p.Percent == 100, name + ": the internet mark and the dates come along");
        }
    }

    static void ShrinkElsewhere()
    {
        var over = ShrinkZip("taken name"); Unpack.FreeBytes = _ => long.MaxValue / 2;
        Put(Target(over), "mine.txt", "mine"); Put(Halfway(over), "mine too.txt", "mine");
        var o = Shrink.Run(over.Zip, null, null);
        Check(o.Folder == Target(over) + " (2)" && File.ReadAllText(Path.Combine(Target(over), "mine.txt")) == "mine" && Directory.GetFileSystemEntries(Target(over)).Length == 1 && Directory.GetFileSystemEntries(Halfway(over)).Length == 1, "folders already there under both names are left alone", o.Folder + o.Error);
        var into = ShrinkZip("elsewhere"); string other = Path.Combine(into.Dir, "other"); Directory.CreateDirectory(other);
        o = Shrink.Run(into.Zip, other, null);
        Check(ShrinkDone(into, o, Path.Combine(other, "pack")) == null, "into another folder", o.Error);
    }

    // everything that says no, and that the archive is untouched afterwards
    static void ShrinkRefused()
    {
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        void No(Made m, string what, string words, Action during = null)
        {
            var was = m.Shas(); int n = Directory.GetFileSystemEntries(Path.Combine(m.Dir, "in")).Length;
            string why = Shrink.WhyNot(m.Zip, null, out _);
            var r = Shrink.Run(m.Zip, null, null);
            Check(r.Folder == null && r.Error != null && r.Error.Contains(words) && m.Shas().SequenceEqual(was) && Directory.GetFileSystemEntries(Path.Combine(m.Dir, "in")).Length == n && !ShrinkLog.Any, what + ": refused, nothing touched", why + " / " + r.Error);
        }
        var a = ShrinkZip("damaged");
        var raw = File.ReadAllBytes(a.Zip);
        FastZip.Read(a.Zip).Entries.Last(e => e.Size > 100000).Let(e => { raw[e.At + 200 + e.Packed / 2] ^= 0x55; });
        File.WriteAllBytes(a.Zip, raw);
        No(a, "a damaged file near the end", "damaged");
        a = ShrinkZip("cut short"); using (var f = File.OpenWrite(a.Zip)) f.SetLength(f.Length - 3000);
        No(a, "cut short", "ordinary");
        a = ShrinkZip("no part 2", 700001); File.Delete(a.Parts[1]);
        No(a, "a missing part in the middle", "part 2 is missing");
        a = ShrinkZip("no last part", 700001); File.Delete(a.Parts.Last());
        No(a, "the last part missing", "ordinary");
        a = ShrinkZip("read-only", 700001); File.SetAttributes(a.Parts[1], FileAttributes.ReadOnly);
        No(a, "one part read-only", "read-only"); File.SetAttributes(a.Parts[1], FileAttributes.Normal);
        a = ShrinkZip("open");
        using (new FileStream(a.Zip, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) No(a, "open in another program", "open in another program");
        a = ShrinkZip("two names"); CreateHardLinkW(Path.Combine(a.Dir, "seeding.zip"), a.Zip, IntPtr.Zero);
        No(a, "a second name for the same file", "second name");
        a = ShrinkZip("hidden load"); raw = File.ReadAllBytes(a.Zip); File.WriteAllBytes(a.Zip, new byte[200000].Concat(raw).ToArray());
        No(a, "bytes its list doesn't know", "ordinary");
        a = ShrinkZip("stuffed", stored: true); Unpack.FreeBytes = _ => 3 << 20;
        No(a, "no room even so", "not enough disk space");
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        a = ShrinkZip("no log"); File.WriteAllText(Path.Combine(a.Data, "unpack-free"), "in the way");
        No(a, "the log can't be written", ""); File.Delete(Path.Combine(a.Data, "unpack-free"));

        string seven = SevenZipCopy(Path.Combine(root, "shrink", "7z"));
        if (seven == null) { Skipped("a zip with a password, a 7z", "no 7-Zip on this PC"); return; }
        a = ShrinkZip("locked"); string text = Put(a.Dir, "text.txt", new string('x', 90000));
        File.Delete(a.Zip); Unpack.Exec(seven, "a -tzip -psecret \"" + a.Zip + "\" \"" + text + "\"", 2, out _);
        No(a, "a zip with a password", "ordinary");
        string was7 = Environment.GetEnvironmentVariable("REFILL_UNPACK"); Environment.SetEnvironmentVariable("REFILL_UNPACK", seven);
        try
        {
            string sha = ShrinkSha(a.Zip);
            var wrong = Unpack.Run(a.Zip, new UnpackAsk { Password = "nope" });
            Check(wrong.NeedsPassword && !wrong.NoRoom && ShrinkSha(a.Zip) == sha, "a wrong password: asked again as always, the archive as it was", wrong.Error);
        }
        finally { Environment.SetEnvironmentVariable("REFILL_UNPACK", was7); }
        File.Delete(a.Zip); a.Zip = Path.ChangeExtension(a.Zip, ".7z"); a.Parts[0] = a.Zip; Unpack.Exec(seven, "a -t7z \"" + a.Zip + "\" \"" + text + "\"", 2, out _);
        No(a, "a 7z", "ordinary");
    }

    static T Let<T>(this T x, Action<T> f) { f(x); return x; }

    static void ShrinkStops()
    {
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        var m = ShrinkZip("cancel early"); var was = m.Shas(); var p = new ArchiveProgress();
        Shrink.Step = s => { if (s == "noted") p.Cancel(); };
        var r = Shrink.Run(m.Zip, null, p);
        // the first file was noted, so its bytes go; cancel comes before the second
        Check(r.Halfway && !r.Cancelled && ShrinkSafe(m) == null && r.Error.Contains("1 of " + m.Files.Count) && r.Error.Contains("carry on"), "cancel after the first file: said what is where", r.Error);
        Shrink.Step = null; r = Shrink.Run(m.Zip, null, null);
        Check(ShrinkDone(m, r) == null, "and Extract carries on", ShrinkDone(m, r));

        foreach (var at in new[] { "log begun", "folder made", "before ", "flushed", "placed", "checked" })
        {
            m = ShrinkZip("cancel at " + at.Trim()); was = m.Shas(); p = new ArchiveProgress();
            Shrink.Step = s => { if (s.StartsWith(at)) { p.Cancel(); throw new OperationCanceledException(); } };
            r = Shrink.Run(m.Zip, null, p); Shrink.Step = null;
            Check(r.Cancelled && m.Shas().SequenceEqual(was) && Directory.GetFileSystemEntries(Path.Combine(m.Dir, "in")).Length == 1 && !ShrinkLog.Any, "cancel at \"" + at.Trim() + "\", nothing freed yet: as if it never ran", r.Error);
        }

        // the disk fills up from outside, halfway
        m = ShrinkZip("full", 700001); int n = 0;
        Shrink.Step = s => { if (s == "freed" && ++n == 2) Unpack.FreeBytes = _ => 100; };
        r = Shrink.Run(m.Zip, null, null); Shrink.Step = null;
        Check(r.Halfway && r.Error.StartsWith("Not enough disk space") && ShrinkSafe(m) == null, "the disk fills up: stops, nothing lost", r.Error);
        r = Shrink.Run(m.Zip, null, null);
        Check(r.Halfway && ShrinkSafe(m) == null, "still full: still nothing lost", r.Error);
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        r = Shrink.Run(m.Zip, null, null);
        Check(ShrinkDone(m, r) == null, "room again: carries on to the end", ShrinkDone(m, r));

        // Windows itself says the disk is full, in every step of a file
        foreach (var at in new[] { "before ", "flushed", "placed", "checked", "noted", "hole", "freed", "before the rename", "renamed", "part deleted" })
        {
            m = ShrinkZip("error at " + at.Trim(), 700001); n = 0;
            Shrink.Step = s => { if (s.StartsWith(at) && ++n == (at.Contains("rename") || at.StartsWith("part") ? 1 : 3)) throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)); };
            r = Shrink.Run(m.Zip, null, null); Shrink.Step = null;
            string safe = at.StartsWith("part") ? null : ShrinkSafe(m);
            Check(r.Folder == null && safe == null, "an error at \"" + at.Trim() + "\": nothing lost", safe ?? r.Error);
            if (at.StartsWith("part")) { Shrink.Sweep(); Check(m.Parts.All(f => !File.Exists(f)) && !ShrinkLog.Any && ShrinkSafe(m) == null, "the rest of an emptied set goes at the next start"); continue; }
            r = Shrink.Run(m.Zip, null, null);
            Check(ShrinkDone(m, r) == null, "and it carries on", ShrinkDone(m, r));
        }
    }

    // stops after n files
    static Made ShrinkHalf(string name, int files = 2, int cut = 0)
    {
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        var m = ShrinkZip(name, cut); int n = 0; var p = new ArchiveProgress();
        Shrink.Step = s => { if (s == "freed" && ++n == files) p.Cancel(); };
        var r = Shrink.Run(m.Zip, null, p); Shrink.Step = null;
        if (!r.Halfway) Check(false, name + ": stopped halfway", r.Error ?? r.Folder);
        return m;
    }

    static void ShrinkResume()
    {
        var m = ShrinkHalf("other ways in"); string half = "part of it is already out";
        Check(Shrink.Unfinished(m.Zip) == Halfway(m), "it is known to be half unpacked", Shrink.Unfinished(m.Zip));
        var said = new List<string> { Unpack.Run(m.Zip, new UnpackAsk()).Error, Archives.Test(m.Zip).Error, Unpack.WhyNotConvert(Unpack.Tool(), m.Zip, m.Dir, 1) };
        Unpack.Run(m.Zip, out string auto, byItself: true); said.Add(auto);
        Unpack.ExtractOne(m.Zip, "empty.txt", m.Dir, out string one); said.Add(one.ToLowerInvariant());
        Check(said.All(x => x != null && x.Contains(half)) && ShrinkSafe(m) == null, "every other way in says so", string.Join(" | ", said));
        // renamed, and moved to another folder
        string moved = Path.Combine(m.Dir, "moved"); Directory.CreateDirectory(moved); moved = Path.Combine(moved, "new name.zip");
        File.Move(m.Zip, moved); m.Parts[0] = moved;
        var r = Shrink.Run(moved, null, null);
        Check(ShrinkDone(m, r) == null, "a renamed and moved archive carries on into the same folder", ShrinkDone(m, r));

        // a whole copy of the same archive isn't the half-empty one
        m = ShrinkZip("copy"); string copy = Path.Combine(m.Dir, "copy.zip"); File.Copy(m.Zip, copy); File.Delete(m.Zip);
        Directory.Delete(m.Dir, true);
        m = ShrinkZip("copy"); File.Copy(m.Zip, copy); string sha = ShrinkSha(copy);
        int n = 0; var p = new ArchiveProgress(); Shrink.Step = s => { if (s == "freed" && ++n == 2) p.Cancel(); };
        Shrink.Run(m.Zip, null, p); Shrink.Step = null;
        Check(Shrink.Unfinished(m.Zip) != null && Shrink.Unfinished(copy) == null && ShrinkSha(copy) == sha, "a whole copy of it is its own archive");
        // and the half-empty one copied by Explorer (the holes become zeros) still carries on
        string zeros = Path.Combine(m.Dir, "zeros.zip"); File.Copy(m.Zip, zeros); File.Delete(m.Zip); m.Parts[0] = zeros;
        r = Shrink.Run(zeros, null, null);
        Check(ShrinkDone(m, r) == null && ShrinkSha(copy) == sha, "a copy of the half-empty one carries on", ShrinkDone(m, r));
    }

    // he, or something else, was in the folder meanwhile
    static void ShrinkMeddled()
    {
        var m = ShrinkHalf("meddled"); var log = ShrinkLog.All().Single();
        string gone = Path.Combine(Halfway(m), log.Done.Values.First()), changed = Path.Combine(Halfway(m), log.Done.Values.Last());
        File.Delete(gone); File.WriteAllText(changed, "his own words");
        string mine = Path.Combine(Halfway(m), "small", "1", "n1.txt"); bool ahead = !File.Exists(mine);
        if (ahead) File.WriteAllText(mine, "his too");
        var r = Shrink.Run(m.Zip, null, null);
        string where = Target(m);
        Check(r.Error == null && r.Note != null && r.Note.Contains("2 files") && File.ReadAllText(Path.Combine(where, log.Done.Values.Last())) == "his own words", "files he took or changed are left as he has them, and it says so", r.Error ?? r.Note);
        Check(ahead && File.ReadAllText(Path.Combine(where, "small", "1", "n1.txt")) == "his too" && File.ReadAllBytes(Path.Combine(where, "small", "1", "n1 (2).txt")).SequenceEqual(m.Files["small/1/n1.txt"]), "a file of his in the way is never written over");

        // the whole working folder thrown away: what is left in the archive still comes out
        m = ShrinkHalf("thrown away"); Directory.Delete(Halfway(m), true);
        r = Shrink.Run(m.Zip, null, null);
        Check(r.Error == null && r.Note.Contains("2 files") && Directory.GetFiles(r.Folder, "*", SearchOption.AllDirectories).Length == m.Files.Count - 2, "the working folder thrown away: the rest still comes out", r.Error ?? r.Note);

        // a folder in it swapped for a link to somewhere else
        m = ShrinkHalf("link"); string outside = Path.Combine(m.Dir, "outside"); Directory.CreateDirectory(outside);
        Directory.Delete(Path.Combine(Halfway(m), "small"), true);
        Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + Path.Combine(Halfway(m), "small") + "\" \"" + outside + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }).WaitForExit();
        r = Shrink.Run(m.Zip, null, null);
        Check(r.Folder == null && r.Error.Contains("link") && Directory.GetFileSystemEntries(outside).Length == 0, "a link in its folder: nothing is written through it", r.Error);
        Directory.Delete(Path.Combine(Halfway(m), "small"));

        // the disk gives back something else than was written; an antivirus takes a file right away
        m = ShrinkZip("bad disk"); var was = m.Shas();
        Shrink.Step = s => { if (s.StartsWith("placed")) { string f = Directory.GetFiles(Halfway(m), "film*", SearchOption.AllDirectories)[0]; using (var x = File.OpenWrite(f)) { x.Position = 5000; x.WriteByte(1); x.WriteByte(2); x.WriteByte(3); x.Flush(true); } } };
        r = Shrink.Run(m.Zip, null, null); Shrink.Step = null;
        Check(r.Folder == null && r.Error.Contains("read back") && m.Shas().SequenceEqual(was), "a file that reads back wrong: stopped before anything is freed", r.Error);
        m = ShrinkZip("antivirus"); was = m.Shas();
        Shrink.Step = s => { if (s.StartsWith("checked")) File.Delete(Directory.GetFiles(Halfway(m), "film*", SearchOption.AllDirectories)[0]); };
        r = Shrink.Run(m.Zip, null, null); Shrink.Step = null;
        Check(r.Folder == null && r.Error.Contains("taken away") && m.Shas().SequenceEqual(was), "a file taken away right after: its part of the archive stays", r.Error);

        // damage in what is left, found when carrying on
        m = ShrinkHalf("rot"); var raw = File.ReadAllBytes(m.Zip); var e = FastZip.Read(m.Zip).Entries.Single(x => x.Name == "small/0/n39.txt"); raw[e.At + e.Packed / 2 + 60] ^= 0x55; File.WriteAllBytes(m.Zip, raw);
        r = Shrink.Run(m.Zip, null, null);
        Check(r.Halfway && r.Error.Contains("damaged") && File.Exists(m.Zip), "the rest got damaged meanwhile: said, and nothing more is freed", r.Error);
    }

    // ------------------------------------------------------------ the power goes
    // RefillTests.exe --shrink-child <data> <archive> <n>: runs it and ends itself, with no goodbye, at the nth point (0 = never)
    static int ShrinkChild(string dataDir, string archive, int at)
    {
        Paths.DataDir = dataDir; Unpack.KeepFree = 1 << 20;
        int n = 0;
        Shrink.Step = s => { if (++n == at) { Process.GetCurrentProcess().Kill(); System.Threading.Thread.Sleep(10000); } };
        var r = Shrink.Run(archive, null, null);
        if (r.Error != null) Console.WriteLine(r.Error);
        return r.Error == null ? 0 : 3;
    }

    static Process ShrinkStart(Made m, int at) => Process.Start(new ProcessStartInfo(typeof(Test).Assembly.Location, "--shrink-child \"" + m.Data + "\" \"" + m.Zip + "\" " + at) { UseShellExecute = false, CreateNoWindow = true });

    // what a power cut can do besides: writes that never reached the disk. Only things not noted as safe
    static void LoseWrites(Made m, Random rnd)
    {
        var log = ShrinkLog.All().FirstOrDefault();
        if (log == null || !Directory.Exists(Halfway(m))) return;
        var safe = new HashSet<string>(log.Done.Values.Select(x => Path.Combine(Halfway(m), x)), StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(Halfway(m), Shrink.PartPrefix + "*"))
            using (var s = File.OpenWrite(f)) { s.SetLength(rnd.Next((int)s.Length + 1)); if (s.Length > 10) { s.Position = s.Length / 2; s.WriteByte(0); } }
        foreach (var f in Directory.GetFiles(Halfway(m), "*", SearchOption.AllDirectories).Where(f => !safe.Contains(f) && !Path.GetFileName(f).StartsWith(Shrink.PartPrefix))) File.Delete(f);
        string file = Directory.GetFiles(Path.Combine(m.Data, "unpack-free"))[0];
        using (var s = new FileStream(file, FileMode.Append)) { var junk = new byte[rnd.Next(80)]; rnd.NextBytes(junk); if (rnd.Next(2) == 0) Array.Clear(junk, 0, junk.Length); s.Write(junk, 0, junk.Length); }
    }

    // every fourth point, from the kth
    static void ShrinkKilled(int k)
    {
        Unpack.FreeBytes = Native.FreeBytes;
        var rnd = new Random(5);
        string bad = null; int cuts = 0;
        for (int at = k + 1; at < 400 && bad == null; at += 4)
        {
            var m = ShrinkZip("cut" + at, at / 4 % 2 == 0 ? 700001 : 0, small: 5, bigs: 2);
            using (var c = ShrinkStart(m, at))
            {
                c.WaitForExit();
                if (c.ExitCode == 0) { bad = ShrinkDone(m, new UnpackResult { Folder = Target(m) }); break; }
                if (c.ExitCode == 3) { bad = "at " + at + ": it failed by itself"; break; }
            }
            cuts++;
            string x = ShrinkSafe(m);
            if (x == null) { LoseWrites(m, rnd); x = ShrinkSafe(m); }
            if (x != null) { bad = "at " + at + ": " + x; break; }
            if (!m.Parts.All(File.Exists)) { Shrink.Sweep(); x = ShrinkSafe(m) ?? (m.Parts.Any(File.Exists) || ShrinkLog.Any && !m.Parts.Any(File.Exists) ? "left after the sweep" : null); }
            else { var r = Shrink.Run(m.Zip, null, null); x = ShrinkDone(m, r); }
            if (x != null) bad = "at " + at + ", carried on: " + x;
            Directory.Delete(m.Dir, true);
        }
        Check(bad == null && cuts > 10, "the power goes at each of " + cuts + " points: nothing is ever lost, and it carries on to the end", bad);

    }

    static void ShrinkKilledAgain()
    {
        Unpack.FreeBytes = Native.FreeBytes; var rnd = new Random(6);
        foreach (int each in new[] { 9, 14, 23 })
        {
            var m = ShrinkZip("again" + each, 300007, small: 5, bigs: 4); int runs = 0, code; string x;
            do { using (var c = ShrinkStart(m, each + runs * 3)) { c.WaitForExit(); code = c.ExitCode; } runs++; x = ShrinkSafe(m); if (x == null) LoseWrites(m, rnd); }
            while (code != 0 && x == null && runs < 60 && m.Parts.All(File.Exists));
            if (code != 0) Shrink.Sweep();
            x = x ?? ShrinkDone(m, new UnpackResult { Folder = Target(m) });
            Check(x == null && runs > 1, "the power goes after " + each + " steps, then a little later each time, " + runs + " times over: it still gets there", x);
        }

    }

    // in the middle of a write too
    static void ShrinkKilledAny(int k0)
    {
        Unpack.FreeBytes = Native.FreeBytes; var rnd = new Random(7 + k0);
        string bad = null; int hit = 0;
        for (int i = k0 * 4; i < k0 * 4 + 4 && bad == null; i++)
        {
            var m = ShrinkZip("any" + i, i % 2 == 0 ? 5000011 : 0, small: 300, bigs: 14);
            using (var c = ShrinkStart(m, 0))
            {
                for (int k = 0; k < 400 && !Directory.Exists(Halfway(m)) && !c.HasExited; k++) System.Threading.Thread.Sleep(5);
                System.Threading.Thread.Sleep(rnd.Next(700));
                try { if (!c.HasExited) { c.Kill(); hit++; } } catch (Exception) { }
                c.WaitForExit();
            }
            string x = ShrinkSafe(m);
            if (x == null && m.Parts.All(File.Exists)) { LoseWrites(m, rnd); x = ShrinkSafe(m) ?? ShrinkDone(m, Shrink.Run(m.Zip, null, null)); }
            if (x != null) bad = i + ": " + x;
            Directory.Delete(m.Dir, true);
        }
        Check(bad == null && hit > 0, "ended " + hit + " times at any moment: nothing lost", bad);
    }

    // ------------------------------------------------------------ what he sees
    static void ShrinkWindow()
    {
        Check(!new Settings().ArchiveFree, "off to begin with");
        string ini = Path.Combine(root, "shrink", "s.ini"); new Settings { ArchiveFree = true }.Save(ini);
        Check(Settings.Load(ini).ArchiveFree && File.ReadAllText(ini).Contains("archivefree=1"), "the choice is saved and read back");

        string Go(Made m, bool on, bool yes, out string asked, out string made, Action<ArchiveWindow> during = null)
        {
            new Settings { ArchiveFree = on, FilesRoot = m.Dir }.Save();
            string q = null, got = null;
            using (var w = new ArchiveWindow(new[] { ArchiveWindow.ExtractJob(m.Zip, null) }, 1f))
            {
                w.Question = (t, x) => { q = t + ": " + x; return yes; };
                w.Made += f => got = "undo " + f; w.OnlyCopy += f => got = f;
                w.Show();
                for (int i = 0; i < 1500 && !w.IsDisposed && (w.Running || w.SaidForTest == "Starting..." || w.SaidForTest.Length == 0); i++) { during?.Invoke(w); Pump(20); }
                asked = q; made = got;
                if (!w.IsDisposed && !w.FitsForTest) Check(false, "all of it fits in the window", w.SaidForTest);
                return w.IsDisposed ? "closed" : w.SaidForTest;
            }
        }
        Made Tight(string name) { var x = ShrinkZip(name); long f = x.Files.Sum(b => (long)b.Value.Length) + Unpack.KeepFree - 1; Unpack.FreeBytes = Drive(x, f + OnDisk(x.Zip)); return x; }

        var m1 = Tight("window off"); var was = m1.Shas();
        string said = Go(m1, false, true, out string ask, out string made1);
        Check(ask == null && made1 == null && said.Contains("not enough disk space") && said.Contains("Free a ZIP") && m1.Shas().SequenceEqual(was), "switched off: no question, only a hint where it is", said);
        said = Go(m1, true, false, out ask, out made1);
        Check(ask != null && ask.Contains("deleted for good") && made1 == null && m1.Shas().SequenceEqual(was) && !ShrinkLog.Any, "asked, and No: nothing done", said + " | " + ask);
        said = Go(m1, true, true, out ask, out made1);
        Check(ask != null && made1 == Target(m1) && said.Contains("The archive is gone") && ShrinkDone(m1, new UnpackResult { Folder = made1 }) == null, "asked, and Yes: unpacked, no Undo that would throw the only copy away", said);
        var roomy = ShrinkZip("window roomy"); Unpack.FreeBytes = _ => long.MaxValue / 2;
        said = Go(roomy, true, true, out ask, out made1);
        Check(ask == null && made1 == "undo " + Target(roomy) && File.Exists(roomy.Zip), "with room for both it never asks, and the archive stays", said);

        // closed halfway: it stays up to say what is where; asked again it carries on, also with the switch off
        var m2 = Tight("window closed"); bool shut = false; ArchiveWindow up = null; int n = 0;
        Shrink.Step = s => { if (s == "freed" && ++n == 2) { shut = true; System.Threading.Thread.Sleep(300); } };
        said = Go(m2, true, true, out ask, out made1, w => { up = w; if (shut) { shut = false; w.Close(); } });
        Shrink.Step = null;
        Check(said.Contains("carry on") && made1 == null && ShrinkSafe(m2) == null, "closed halfway: stops, and says what is where", said);
        said = Go(m2, false, true, out ask, out made1);
        Check(ask != null && ask.StartsWith("Carry on") && ShrinkDone(m2, new UnpackResult { Folder = made1 }) == null, "extracted again: asks, and carries on", said + " | " + ask);
    }

    // RefillTests.exe --shrink-big <folder on a drive with room> <GB>: one real size run, past 4 GB. By hand only
    static int ShrinkBig(string dir, int gb)
    {
        dir = Path.Combine(dir, "refill-shrink-big"); Directory.CreateDirectory(dir); Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        string zip = Path.Combine(dir, "big.zip"); var rnd = new Random(1); var b = new byte[1 << 20]; var sums = new Dictionary<string, uint>();
        using (var z = new ZipArchive(File.Create(zip), ZipArchiveMode.Create))
            for (int i = 0; i < gb * 2; i++)
                using (var s = z.CreateEntry("part " + i + ".bin", CompressionLevel.NoCompression).Open())
                { uint crc = 0; for (int k = 0; k < 512; k++) { rnd.NextBytes(b); crc = FastArchive.Crc.Add(crc, b, b.Length); s.Write(b, 0, b.Length); } sums["part " + i + ".bin"] = crc; }
        long before = Native.FreeBytes(dir), least = before;
        Console.WriteLine("zip " + new FileInfo(zip).Length + ", why not: " + (Shrink.WhyNot(zip, null, out long needs) ?? "can") + ", needs " + needs);
        Shrink.Step = s => least = Math.Min(least, Native.FreeBytes(dir));
        var t = Stopwatch.StartNew(); var r = Shrink.Run(zip, null, null);
        bool good = r.Error == null && sums.All(x => Disk.Crc(Path.Combine(r.Folder, x.Key), 512L << 20, null) == x.Value);
        Console.WriteLine((good ? "good" : "BAD " + r.Error) + ", " + t.Elapsed.TotalSeconds.ToString("0.0") + " s, most room taken " + (before - least) + ", archive there: " + File.Exists(zip));
        return good ? 0 : 1;
    }
}
