using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Refill;

// What the outside check of 2026-12-31 found in "Free a ZIP while it unpacks" (H-01 and so on are its numbers)
static partial class Test
{
    static void ShrinkAuditSets()
    {
        Run("freeing unpack: outside check, nearly full", () => ShrinkTry(ShrinkTightAgain));
        for (int i = 0; i < 4; i++) { int k = i; Run("freeing unpack: outside check, killed when nearly full " + (k + 1), () => ShrinkTry(() => ShrinkTightKilled(k))); }
        Run("freeing unpack: outside check, lost notes", () => ShrinkTry(ShrinkNoteCut, ShrinkNoteGone, ShrinkOneBad));
        Run("freeing unpack: outside check, not ours", () => ShrinkTry(ShrinkNeighbours, ShrinkOneDrive, ShrinkSwapped, ShrinkFolderRules));
        Run("freeing unpack: outside check, cancel and other programs", () => ShrinkTry(ShrinkCancelFirst, ShrinkReaders, ShrinkMoved));
        Run("freeing unpack: outside check, window", () => ShrinkTry(ShrinkSaid));
    }

    static void Tell(bool ok, string name, string detail = null) => Check(ok, name, detail ?? "nothing said");

    static void Junction(string at, string to) =>
        Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + at + "\" \"" + to + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }).WaitForExit();

    static string LogFile(Made m) => Directory.GetFiles(Path.Combine(m.Data, "unpack-free"), "*.log").Single();
    // the last line loses its end, as in a power cut
    static void CutLog(Made m) { using (var s = File.OpenWrite(LogFile(m))) s.SetLength(s.Length - 6); }

    // a disk with just the room the unpack says it needs
    static void TightDisk(Made m)
    {
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        long packed = m.Parts.Sum(f => new FileInfo(f).Length);
        Shrink.WhyNot(m.Zip, null, out long needs);
        Unpack.FreeBytes = Drive(m, packed + needs + Unpack.KeepFree + (64 << 10));
    }

    static void ShrinkTightAgain()   // H-01
    {
        foreach (int at in new[] { 5, 7 })   // placed, noted
        {
            var m = ShrinkZip("tight" + at, stored: true, small: 5, bigs: 3); TightDisk(m); var drive = Unpack.FreeBytes;
            Unpack.FreeBytes = Native.FreeBytes;
            using (var c = ShrinkStart(m, at)) c.WaitForExit();
            Unpack.FreeBytes = drive;
            var r = Shrink.Run(m.Zip, null, null);
            Tell(ShrinkDone(m, r) == null, "H-01: killed at step " + at + " on a nearly full disk, it carries on", ShrinkDone(m, r));
        }
    }

    static void ShrinkTightKilled(int k)   // every eighth point, from the kth; the whole way, each stop carried on with no more room than at the start
    {
        string bad = null; int cuts = 0;
        for (int at = 1 + 2 * k; at < 400 && bad == null; at += 8)
        {
            var m = ShrinkZip("t" + at, at / 8 % 2 == 0 ? 700001 : 0, stored: true, small: 5, bigs: 3); TightDisk(m); var drive = Unpack.FreeBytes;
            using (var c = ShrinkStart(m, at)) { c.WaitForExit(); if (c.ExitCode == 0) break; }
            cuts++;
            string x = ShrinkSafe(m); long least = long.MaxValue;
            Unpack.FreeBytes = d => { long f = drive(d); least = Math.Min(least, f); return f; };
            if (x == null && m.Parts.All(File.Exists))
            {
                Shrink.Step = s => { x = x ?? (ShrinkSafe(m) is string y ? y + " at " + s : null); least = Math.Min(least, drive(null)); };
                var r = Shrink.Run(m.Zip, null, null); Shrink.Step = null;
                x = x ?? ShrinkDone(m, r) ?? (least < 0 ? "it took more room than there is" : null);
            }
            else if (x == null) { Shrink.Sweep(); x = ShrinkSafe(m); }
            if (x != null) bad = "at " + at + ": " + x;
            Directory.Delete(m.Dir, true);
        }
        Tell(bad == null && cuts > 4, "stopped at each of " + cuts + " points on a nearly full disk: always whole, and always carried on to the end", bad);
    }

    // film 1 goes to "film 1 (2)", because his own file has its name; stopped after two files, and the note about film 1 is cut
    static Made NoteCut(string name)
    {
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        var m = ShrinkZip(name, stored: true); int n = 0; var p = new ArchiveProgress();
        Shrink.Step = s => { if (s == "folder made") File.WriteAllText(Path.Combine(Halfway(m), "big", "film 1.bin"), "his own"); if (s == "freed" && ++n == 2) p.Cancel(); };
        Shrink.Run(m.Zip, null, p); Shrink.Step = null;
        CutLog(m);
        return m;
    }

    static void ShrinkNoteCut()   // H-02
    {
        var m = NoteCut("note cut");
        var r = Shrink.Run(m.Zip, null, null);
        string big = Path.Combine(Target(m), "big");
        Tell(r.Error == null && r.Note == null && File.ReadAllText(Path.Combine(big, "film 1.bin")) == "his own" && File.ReadAllBytes(Path.Combine(big, "film 1 (2).bin")).SequenceEqual(m.Files["big/film 1.bin"])
            && Directory.GetFiles(r.Folder, "*", SearchOption.AllDirectories).Length == m.Files.Count + 1, "H-02: a cut note: the file is found by its checksum, and the rest comes out", r.Error ?? r.Note);

        m = NoteCut("note cut, moved"); string film = Path.Combine(Halfway(m), "big", "film 1 (2).bin"); File.Move(film, Path.Combine(m.Dir, "kept.bin"));
        r = Shrink.Run(m.Zip, null, null);
        Tell(r.Error == null && r.Note != null && r.Note.Contains("film 1.bin") && Directory.GetFiles(r.Folder, "*", SearchOption.AllDirectories).Length == m.Files.Count, "H-02: a cut note and the file moved away: that one is named, the rest comes out", r.Error ?? r.Note);

        // another file of the archive with the same bytes doesn't stand in for the one that is missing
        m = ShrinkZip("twins", stored: true); Directory.Delete(m.Dir, true);
        m = ShrinkZip("twins", stored: true, bigs: 0, small: 0);
        var twin = new byte[1500000]; new Random(3).NextBytes(twin);
        using (var z = new System.IO.Compression.ZipArchive(File.Open(m.Zip, FileMode.Open), System.IO.Compression.ZipArchiveMode.Update))
            foreach (var name in new[] { "a.bin", "a (2).bin", "c.bin" }) { m.Files[name] = twin; using (var s = z.CreateEntry(name, System.IO.Compression.CompressionLevel.NoCompression).Open()) s.Write(twin, 0, twin.Length); }
        int n = 0; var p = new ArchiveProgress(); Shrink.Step = s => { if (s == "freed" && ++n == 2) p.Cancel(); };
        Shrink.Run(m.Zip, null, p); Shrink.Step = null; File.Delete(LogFile(m));
        File.Move(Path.Combine(Halfway(m), "a.bin"), Path.Combine(m.Dir, "a moved.bin"));
        r = Shrink.Run(m.Zip, null, null);
        Tell(r.Error == null && r.Note != null && r.Note.Contains("a.bin"), "H-02: a twin in the archive isn't taken for the missing file", r.Error ?? r.Note);
    }

    static void ShrinkNoteGone()   // H-02
    {
        var m = ShrinkHalf("note gone"); File.Delete(LogFile(m));
        Tell(Shrink.Unfinished(m.Zip) == Halfway(m), "H-02: the note is gone: still known as half unpacked", Shrink.Unfinished(m.Zip));
        var r = Shrink.Run(m.Zip, null, null);
        Tell(ShrinkDone(m, r) == null, "H-02: the note is gone: carries on in the same folder to the end", ShrinkDone(m, r));

        m = ShrinkHalf("note broken", cut: 700001); File.WriteAllText(LogFile(m), "junk");
        r = Shrink.Run(m.Zip, null, null);
        Tell(r.Error == null && Directory.GetFiles(r.Folder, "*", SearchOption.AllDirectories).Length == m.Files.Count && !m.Parts.Any(File.Exists), "H-02: an unreadable note: the same", r.Error);

        // the folder is gone too. Then nothing proves Refill emptied it (a download that isn't finished looks the same), so
        // the rest comes out and the archive stays, not a byte changed
        m = ShrinkHalf("note and folder gone"); File.Delete(LogFile(m)); Directory.Move(Halfway(m), Path.Combine(m.Dir, "elsewhere"));
        var was = m.Shas(); string half = Shrink.HalfOut(m.Zip), run = Unpack.Run(m.Zip, new UnpackAsk()).Error;
        Tell(half != null && run == half, "H-02: note and folder gone: the usual way says what is up", half + " / " + run);
        r = Shrink.Run(m.Zip, null, null);
        Tell(r.Error == null && r.Note != null && r.Note.Contains("2 files") && m.Shas().SequenceEqual(was) && Directory.GetFiles(r.Folder, "*", SearchOption.AllDirectories).Length == m.Files.Count - 2 && !ShrinkLog.Any, "H-02: note and folder gone: the rest comes out, the archive is left as it is", r.Error ?? r.Note);

        // the same, stopped by a crash and carried on
        m = ShrinkHalf("note gone, killed"); File.Delete(LogFile(m)); Directory.Move(Halfway(m), Path.Combine(m.Dir, "elsewhere")); was = m.Shas();
        using (var c = ShrinkStart(m, 12)) c.WaitForExit();
        r = Shrink.Run(m.Zip, null, null);
        Tell(r.Error == null && m.Shas().SequenceEqual(was) && Directory.GetFiles(r.Folder, "*", SearchOption.AllDirectories).Length == m.Files.Count - 2, "H-02: and killed on the way: still nothing freed", r.Error);
    }

    static void ShrinkOneBad()   // H-02
    {
        var m = ShrinkHalf("one bad"); var raw = File.ReadAllBytes(m.Zip); var e = FastZip.Read(m.Zip).Entries.Single(x => x.Name == "small/0/n39.txt"); raw[e.At + e.Packed / 2 + 60] ^= 0x55; File.WriteAllBytes(m.Zip, raw);
        for (int i = 0; i < 2; i++)
        {
            var r = Shrink.Run(m.Zip, null, null);
            Tell(r.Halfway && r.Error.Contains("n39.txt") && File.Exists(m.Zip) && m.Files.Where(f => f.Key != e.Name).All(f => File.ReadAllBytes(Path.Combine(Halfway(m), f.Key.Replace('/', '\\'))).SequenceEqual(f.Value)), "H-02: one damaged file is named and stays in the archive, all the others come out" + (i > 0 ? ", asked twice" : ""), r.Error);
        }
    }

    static void ShrinkNeighbours()   // H-03
    {
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        var m = ShrinkZip("neighbours", 700001); string at = Path.Combine(m.Dir, "in", "pack.zip.");
        var his = new[] { at + "00", at + "01", at + "0002", at + (m.Parts.Count + 1).ToString("000") };
        foreach (var f in his) File.WriteAllBytes(f, new byte[0]);
        var r = Shrink.Run(m.Zip, null, null);
        Tell(ShrinkDone(m, r) == null && his.All(File.Exists), "H-03: empty neighbours with nearly the same name stay", (ShrinkDone(m, r) ?? "") + " gone: " + string.Join(", ", his.Where(f => !File.Exists(f)).Select(Path.GetFileName)));
    }

    static void ShrinkOneDrive()   // H-04
    {
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        var was = DeleteFiles.OneDriveForTest;
        try
        {
            var m = ShrinkZip("cloud"); var sha = m.Shas(); string cloud = Path.Combine(m.Dir, "in"), link = Path.Combine(m.Dir, "link");
            DeleteFiles.OneDriveForTest = () => new[] { cloud };
            string a = Shrink.WhyNot(m.Zip, m.Dir, out _), a2 = Shrink.Run(m.Zip, m.Dir, null).Error;
            Tell(a != null && a.Contains("OneDrive") && a2 == a && m.Shas().SequenceEqual(sha), "H-04: an archive in OneDrive is refused", a);
            string other = Path.Combine(m.Dir, "sky"); Directory.CreateDirectory(other); Junction(link, other);
            DeleteFiles.OneDriveForTest = () => new[] { other };
            string b = Shrink.WhyNot(m.Zip, Path.Combine(other, "deeper"), out _), c = Shrink.WhyNot(m.Zip, link, out _);
            Tell(b != null && b.Contains("OneDrive") && c != null && c.Contains("OneDrive"), "H-04: into OneDrive is refused, also through a link", b + " / " + c);
            Tell(Shrink.WhyNot(m.Zip, null, out _) == null, "H-04: beside it is fine");
            Directory.Delete(link);
        }
        finally { DeleteFiles.OneDriveForTest = was; }
    }

    static void ShrinkSwapped()   // H-07
    {
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        var m = ShrinkZip("swapped", small: 5, bigs: 2); string outside = Path.Combine(m.Dir, "outside"), sub = Path.Combine(Halfway(m), "big"); Directory.CreateDirectory(outside);
        Shrink.Step = s => { if (s == "folder made") { Directory.Delete(sub, true); Junction(sub, outside); } };
        var r = Shrink.Run(m.Zip, null, null); Shrink.Step = null;
        Tell(r.Folder == null && Directory.GetFiles(outside, "*", SearchOption.AllDirectories).Length == 0 && File.Exists(m.Zip) && r.Error.Contains("link"), "H-07: a folder swapped for a link on the way: nothing is written through it", r.Error);
        if (Directory.Exists(sub)) Directory.Delete(sub);
    }

    static void ShrinkFolderRules()   // M-03
    {
        var m = ShrinkZip("rules"); string never = Path.Combine(m.Dir, "never"), link = Path.Combine(m.Dir, "door"); Directory.CreateDirectory(never); Junction(link, never);
        long room = m.Files.Sum(b => (long)b.Value.Length) + Unpack.KeepFree - 1; Unpack.FreeBytes = _ => room;
        var st = new Settings { ArchiveFree = true, FilesRoot = m.Dir }; st.NeverTouch.Add(never); st.Save();
        string Ask(string zip, string into) => ArchiveWindow.ExtractJob(zip, into).Run(new ArchiveProgress(), null).Ask;
        Tell(Ask(m.Zip, null) != null && Ask(m.Zip, never) == null && Ask(m.Zip, link) == null, "M-03: never offered into a never-touch folder, nor through a link to it");
        File.Move(m.Zip, Path.Combine(never, "pack.zip"));
        Tell(Ask(Path.Combine(link, "pack.zip"), m.Dir) == null, "M-03: nor for an archive in one, reached through a link");
        Directory.Delete(link);
    }

    static void ShrinkCancelFirst()   // M-01, L-03
    {
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        foreach (var at in new[] { "placed", "checked" })
        {
            var m = ShrinkZip("cancel first " + at); var was = m.Shas(); var p = new ArchiveProgress();
            Shrink.Step = s => { if (s.StartsWith(at)) p.Cancel(); };
            var r = Shrink.Run(m.Zip, null, p); Shrink.Step = null;
            Tell(r.Cancelled && !r.Halfway && m.Shas().SequenceEqual(was) && Directory.GetFileSystemEntries(Path.Combine(m.Dir, "in")).Length == 1 && !ShrinkLog.Any, "M-01: cancelled when the first file is " + at + ": nothing is freed", r.Error);
        }
        var h = ShrinkZip("gone from batch"); string film = null; bool done = false;
        Shrink.Step = s => { if (s == "checked small/0/n39.txt" && !done) { done = true; film = Path.Combine(Halfway(h), "small", "0", "n39.txt"); File.Delete(film); } };
        var x = Shrink.Run(h.Zip, null, null); Shrink.Step = null;
        Tell(film != null && x.Halfway && !ShrinkLog.All().Single().Done.Values.Any(f => f.EndsWith("n39.txt")) && ShrinkSafe(h) == null, "L-03: a file that was taken away isn't noted as out", x.Error);
        x = Shrink.Run(h.Zip, null, null);
        Tell(ShrinkDone(h, x) == null, "L-03: and it comes out the next time", ShrinkDone(h, x));

        var pre = ShrinkZip("something in front"); var raw = File.ReadAllBytes(pre.Zip); var b = new byte[60000]; new Random(2).NextBytes(b);
        var all = b.Concat(raw).ToArray(); var z = FastZip.Read(pre.Zip); int end = all.Length - 22, list = BitConverter.ToInt32(all, end + 16) + b.Length;
        BitConverter.GetBytes(list).CopyTo(all, end + 16);
        for (int c = list; c < end;) { BitConverter.GetBytes(BitConverter.ToInt32(all, c + 42) + b.Length).CopyTo(all, c + 42); c += 46 + BitConverter.ToUInt16(all, c + 28) + BitConverter.ToUInt16(all, c + 30) + BitConverter.ToUInt16(all, c + 32); }
        File.WriteAllBytes(pre.Zip, all);
        string no = FastZip.Read(pre.Zip) == null ? "test is wrong" : Shrink.WhyNot(pre.Zip, null, out _);
        Tell(no != null && no.Contains("ordinary"), "L-04: bytes in front that its list doesn't know: refused", no);
    }

    static void ShrinkReaders()   // M-02, M-07
    {
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        HeldParts.Share = 0; var mark = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
        var m = ShrinkZip("reader"); WebMark.Put(m.Zip, mark); var was = m.Shas(); UnpackResult r;
        using (new FileStream(m.Zip, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) r = Shrink.Run(m.Zip, null, null);
        Tell(r.Error != null && r.Error.Contains("open in another program") && m.Shas().SequenceEqual(was), "M-02: something is reading it: refused, untouched", r.Error);
        bool got = false; string busy = null, ask = "x";
        Shrink.Step = s =>
        {
            if (s != "freed" || busy != null) return;
            try { using (new FileStream(m.Zip, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) got = true; } catch (IOException) { }
            var o = ArchiveWindow.ExtractJob(m.Zip, null).Run(new ArchiveProgress(), null); busy = o.Error ?? ""; ask = o.Ask;
        };
        r = Shrink.Run(m.Zip, null, null); Shrink.Step = null;
        Tell(!got && ShrinkDone(m, r) == null && WebMark.Read(Path.Combine(Target(m), "empty.txt"))?.SequenceEqual(mark) == true, "M-02: nobody can read it while it is being emptied", ShrinkDone(m, r));
        Tell(ask == null && busy.Contains("being unpacked"), "M-07: extracted again meanwhile: says it's busy", ask ?? busy);
    }

    static void ShrinkMoved()   // M-08, M-09
    {
        var m = ShrinkHalf("moved, then killed"); string moved = Path.Combine(m.Dir, "moved.zip"); File.Move(m.Zip, moved); m.Zip = m.Parts[0] = moved;
        Shrink.Step = s => { if (s == "before the rename") throw new IOException("the end"); };
        Shrink.Run(moved, null, null); Shrink.Step = null;
        bool there = File.Exists(moved); Shrink.Sweep();
        Tell(there && !File.Exists(moved) && !ShrinkLog.Any && ShrinkSafe(m) == null, "M-08: moved, carried on and killed at the end: the emptied archive goes at the next start", there + " " + ShrinkLog.Any);

        // two copies of one archive, each half out; the second is copied by Explorer
        Unpack.FreeBytes = _ => long.MaxValue / 2;
        m = ShrinkZip("two halves"); string dir2 = Path.Combine(m.Dir, "in2"), two = Path.Combine(dir2, "pack.zip"); Directory.CreateDirectory(dir2); File.Copy(m.Zip, two);
        foreach (var (zip, files) in new[] { (m.Zip, 1), (two, 2) }) { int n = 0; var p = new ArchiveProgress(); Shrink.Step = s => { if (s == "freed" && ++n == files) p.Cancel(); }; Shrink.Run(zip, null, p); Shrink.Step = null; }
        string copied = Path.Combine(dir2, "copied.zip"); File.Copy(two, copied); File.Delete(two);
        var r = Shrink.Run(copied, null, null);
        Tell(r.Error == null && r.Note == null && r.Folder == Path.Combine(dir2, "pack") && Directory.GetFiles(r.Folder, "*", SearchOption.AllDirectories).Length == m.Files.Count, "M-09: a copy finds the notes that fit it best", r.Error ?? r.Note ?? r.Folder);
    }

    static int shots;   // REFILL_SHOT=<path>: pictures of it, to look at by hand
    static void ShrinkSaid()   // H-05, H-06
    {
        var m = ShrinkHalf("seen in Explorer");
        new Settings { ArchiveFree = true, FilesRoot = m.Dir }.Save();
        string Look(out ArchiveWindow.Job job, out bool on)
        {
            using (var w = new ArchiveViewWindow(m.Zip, 1f))
            {
                w.Show(); for (int i = 0; i < 500 && (i < 3 || w.BusyForTest); i++) Pump(20);
                string said = w.AboutForTest, shot = Environment.GetEnvironmentVariable("REFILL_SHOT"); if (shot != null) using (var b = new System.Drawing.Bitmap(w.Width, w.Height)) { w.DrawToBitmap(b, new System.Drawing.Rectangle(0, 0, b.Width, b.Height)); b.Save(shot + (++shots) + ".png"); }
                var all = w.Controls.OfType<FlatBtn>().First(b => b.Text == "Carry on" || b.Text == "Extract" || b.Text == "Get the rest"); on = all.Enabled; said += " [" + all.Text + "]";
                w.ExtractForTest(); job = w.Chosen; return said;
            }
        }
        string seen = Look(out var chosen, out bool enabled);
        Tell(seen.Contains("didn't finish") && seen.Contains("[Carry on]") && !seen.Contains("damaged") && enabled, "H-05: a half-done ZIP opened: says what it is and offers Carry on", seen);
        void Plain(string ask, string which) => Tell(ask != null && ask.Contains("can't be brought back") && ask.Contains("no Undo") && ask.Contains("Recycle Bin"), "H-06: " + which + " says it can't be brought back and there is no Undo", ask);
        Plain(chosen.Run(new ArchiveProgress(), null).Ask, "carrying on");
        File.Delete(LogFile(m)); Directory.Move(Halfway(m), Path.Combine(m.Dir, "elsewhere"));
        seen = Look(out chosen, out enabled); string rest = chosen.Run(new ArchiveProgress(), null).Ask;
        Tell(seen.Contains("empty") && seen.Contains("[Get the rest]") && enabled && rest != null && rest.Contains("archive stays"), "H-05: without its notes: says so and offers the rest", seen + " / " + rest);

        m = ShrinkZip("asked"); Unpack.FreeBytes = Drive(m, m.Files.Sum(b => (long)b.Value.Length) + Unpack.KeepFree - 1 + OnDisk(m.Zip));
        new Settings { ArchiveFree = true, FilesRoot = m.Dir }.Save();
        var job1 = ArchiveWindow.ExtractJob(m.Zip, null); var o = job1.Run(new ArchiveProgress(), null);
        Plain(o.Ask, "the first question");
    }
}
