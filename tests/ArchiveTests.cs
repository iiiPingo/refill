using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using Refill;

// 3.1.1: archives that lie, swell or carry links, unpacked and converted. Made-up archives in temp folders only
static partial class Test
{
    // a copy of a 7-Zip on this PC (Refill's own pack or an installed one); null when there is none
    static string SevenZipCopy(string dir)
    {
        var from = new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Refill", "engines", "archives"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip") }.FirstOrDefault(d => File.Exists(Path.Combine(d, "7z.exe")));
        if (from == null) return null;
        Directory.CreateDirectory(dir);
        foreach (var f in new[] { "7z.exe", "7z.dll" }) if (File.Exists(Path.Combine(from, f))) File.Copy(Path.Combine(from, f), Path.Combine(dir, f), true);
        return Path.Combine(dir, "7z.exe");
    }

    // a zip as Linux makes it: a target starting with "->" makes the entry a link
    static string LinkZip(string dir, string name, params (string name, string text)[] files)
    {
        Directory.CreateDirectory(dir);
        string p = Path.Combine(dir, name);
        using (var z = new ZipArchive(File.Create(p), ZipArchiveMode.Create))
            foreach (var f in files)
            {
                bool link = f.text.StartsWith("->");
                var e = z.CreateEntry(f.name, CompressionLevel.NoCompression);
                e.ExternalAttributes = unchecked((int)((link ? 0xA1FFu : 0x81A4u) << 16));
                using (var w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(link ? f.text.Substring(2) : f.text);
            }
        var b = File.ReadAllBytes(p);
        for (int i = 0; i + 46 < b.Length; i++) if (b[i] == 'P' && b[i + 1] == 'K' && b[i + 2] == 1 && b[i + 3] == 2) b[i + 5] = 3;   // made on Unix
        File.WriteAllBytes(p, b);
        return p;
    }

    static string ZeroZip(string dir, string name, string entry, int megabytes, bool lie = false)
    {
        Directory.CreateDirectory(dir);
        string p = Path.Combine(dir, name);
        using (var z = new ZipArchive(File.Create(p), ZipArchiveMode.Create))
        using (var s = z.CreateEntry(entry).Open())
            for (int i = 0; i < megabytes; i++) s.Write(new byte[1 << 20], 0, 1 << 20);
        if (!lie) return p;
        var b = File.ReadAllBytes(p);   // the list says 10 bytes
        for (int i = b.Length - 46; i >= 0; i--)
            if (b[i] == 'P' && b[i + 1] == 'K' && b[i + 2] == 1 && b[i + 3] == 2) { BitConverter.GetBytes(10).CopyTo(b, i + 24); break; }
        File.WriteAllBytes(p, b);
        return p;
    }

    static List<string> LinksIn(string dir) => Directory.Exists(dir)
        ? Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).Where(f => (File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0).ToList() : new List<string>();

    static void ArchiveSafetyTests()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Skipped("archives: links and bombs", "needs Windows"); return; }
        string r = Path.Combine(root, "archives"), seven = SevenZipCopy(Path.Combine(r, "7z"));
        if (seven == null) Skipped("archives with 7-Zip", "no 7-Zip on this PC");
        string old = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        var free = Unpack.FreeBytes; var oldEngines = EnginePacks.Override;
        string outside = Path.Combine(r, "outside"); Put(outside, "secret.txt", "SECRET");
        string abs = outside.Replace('\\', '/');
        try
        {
            foreach (var (tool, quick) in new[] { (Unpack.TarTool(), false), (Unpack.TarTool(), true), (seven, false), (seven, true) }.Where(x => x.Item1 != null))
            {
                Environment.SetEnvironmentVariable("REFILL_UNPACK", tool);
                FastArchive.On = quick;
                string t = Path.GetFileName(tool) + (quick ? " with Refill's own" : ""), dir = Path.Combine(r, "u-" + t);

                string zip = LinkZip(dir, "links.zip", ("ok.txt", "ok"), ("a.txt", "->" + abs + "/secret.txt"), ("rel.txt", "->../../outside/secret.txt"), ("d", "->" + abs), ("s/in.txt", "in"), ("same.txt", "->ok.txt"));
                string got = Unpack.Run(zip, out string e1);
                Check(got != null && LinksIn(got).Count == 0 && File.ReadAllText(Path.Combine(got, "ok.txt")) == "ok" && File.Exists(Path.Combine(got, "s", "in.txt")), t + ": links in an archive are left out, its files are kept", e1 + " " + string.Join(", ", LinksIn(got ?? dir)));
                Check(File.ReadAllText(Path.Combine(outside, "secret.txt")) == "SECRET", t + ": what a link pointed at is untouched");
                string one = Unpack.ExtractOne(zip, "a.txt", dir, out string e2);
                Check(one == null && !string.IsNullOrEmpty(e2) && LinksIn(dir).Count == 0, t + ": a link can't be taken out on its own", one);

                string thru = LinkZip(dir, "through.zip", ("d", "->" + abs), ("d/planted.txt", "no"));
                Unpack.Run(thru, out _);
                Check(!File.Exists(Path.Combine(outside, "planted.txt")), t + ": nothing is written through a link");

                string bomb = ZeroZip(dir, "bomb.zip", "zeros.bin", 150);
                got = Unpack.Run(bomb, out string e3, byItself: true);
                Check(got == null && e3.Contains("Use Unpack here"), t + ": 150 MB out of a tiny zip isn't unpacked by itself", got ?? e3);

                string many = Path.Combine(dir, "many.zip");
                using (var z = new ZipArchive(File.Create(many), ZipArchiveMode.Create)) for (int i = 0; i < 50100; i++) z.CreateEntry("f/" + i + (i % 2 == 0 ? "/" : ""));
                got = Unpack.Run(many, out string e4, byItself: true);
                Check(got == null && e4.Contains("Use Unpack here"), t + ": a zip of 50,100 files and folders isn't unpacked by itself", got ?? e4);
            }

            FastArchive.On = true;
            // .NET reads a zip whose names tar can't say: it must stop at the size the zip gave
            Environment.SetEnvironmentVariable("REFILL_UNPACK", Unpack.TarTool());
            string lie = ZeroZip(Path.Combine(r, "lie"), "lie.zip", "\u0645\u0644\u0641.bin", 60, true);
            int asked = 0;
            Unpack.FreeBytes = d => { asked++; return free(d); };
            string l = Unpack.Run(lie, out string e5);
            Unpack.FreeBytes = free;
            Check(l == null && asked < 6 && !e5.Contains("password"), "a file bigger than the zip says is stopped at once", "looked " + asked + " times, " + e5);

            // what Claude asked for: a program inside keeps it packed until he clicks Unpack here himself
            string cd = Path.Combine(r, "claude");
            string Unzipped(string path, bool click)
            {
                string id = DlItem.NewId();
                DlStore.Update<bool>(q => { q.Add(new DlItem { Id = id, Url = "https://a.test/x.zip", Name = Path.GetFileName(path), Path = path, State = "done", Unzip = "wait", NoPrograms = true, NoSort = true }); return (true, true); });
                if (click) Downloads.UnpackLater(id);
                Downloads.UnpackOne();
                string said = DlStore.Load().First(x => x.Id == id).Unzip;
                DlStore.Update<bool>(q => { q.RemoveAll(x => x.Id == id); return (true, true); });
                return said;
            }
            string evil = Zip(cd, "evil.zip", ("readme.txt", "hi"), ("sub/payload.exe", "MZ"));
            string said1 = Unzipped(evil, false);
            Check(said1 != "done" && said1.Contains("payload.exe") && Directory.GetFileSystemEntries(cd).Length == 1, "Claude: a zip with a program in it isn't unpacked by itself", said1);
            Check(Unzipped(evil, true) == "done" && File.Exists(Path.Combine(cd, "evil", "sub", "payload.exe")), "Claude: his own click still unpacks it");
            string pics = Zip(cd, "pics.zip", ("a.png", "x"), ("b.png", "y"));
            Check(Unzipped(pics, false) == "done", "Claude: an ordinary zip still unpacks by itself");
            string broken = Put(cd, "broken.zip", "PK not a zip");
            Check(Unzipped(broken, false) != "done", "Claude: one that can't be read stays packed");

            if (seven == null) return;
            // converting an archive
            EnginePacks.Override = e => e == Eng.SevenZip ? seven : null;
            string c = Path.Combine(r, "convert");
            Func<string, string, string> to = (src, kind) => { try { return Converter.Run(new ConvertJob { Src = src, Target = kind }, new ConvertOptions(), null, CancellationToken.None); } catch (ConvertError ex) { return "! " + ex.Message; } };
            var mark = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
            string plain = Zip(c, "plain.zip", ("a.txt", "a"), ("sub/b.txt", "b"));
            string made = to(plain, "7z");
            Check(File.Exists(made) && WebMark.Read(made) == null, "convert: an unmarked zip gives an unmarked 7z", made);
            Native.WriteStream(plain, "Zone.Identifier", mark);
            made = to(plain, "7z");
            Check(File.Exists(made) && WebMark.Read(made)?.SequenceEqual(mark) == true, "convert: the from-the-internet mark goes along", made);
            made = to(LinkZip(c, "links.zip", ("ok.txt", "ok"), ("a.txt", "->" + abs + "/secret.txt"), ("loop", "->.")), "tar");
            Check(File.Exists(made) && File.ReadAllText(made).Contains("ok.txt") && !File.ReadAllText(made).Contains("SECRET") && !File.ReadAllText(made).Contains("loop"), "convert: links are left out", made);
            made = to(ZeroZip(c, "bomb.zip", "zeros.bin", 150), "7z");
            Check(made.StartsWith("! ") && made.Contains("times its size") && !File.Exists(Path.Combine(c, "bomb.7z")), "convert: an archive that swells enormously is refused", made);
            string fits = Zip(c, "fits.zip", ("a.txt", "a"));
            Unpack.FreeBytes = _ => 1000;
            made = to(fits, "7z");
            Unpack.FreeBytes = free;
            Check(made.StartsWith("! ") && made.Contains("disk space") && !File.Exists(Path.Combine(c, "fits.7z")), "convert: a full drive is refused before anything is written", made);
        }
        finally
        {
            Environment.SetEnvironmentVariable("REFILL_UNPACK", old);
            Unpack.FreeBytes = free; EnginePacks.Override = oldEngines; FastArchive.On = true;
        }
    }

    static bool SameTree(string a, string b)
    {
        Func<string, List<string>> l = d => Directory.GetFiles(d, "*", SearchOption.AllDirectories).Select(f => f.Substring(d.Length)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var la = l(a);
        return la.SequenceEqual(l(b)) && la.All(f => File.ReadAllBytes(a + f).SequenceEqual(File.ReadAllBytes(b + f)));
    }

    static bool NoLeftovers(string dir) => !Directory.GetFileSystemEntries(dir).Any(x => Path.GetFileName(x).StartsWith(Unpack.TempPrefix));

    // the numbers and the names: nothing here needs an unpacker
    static void ArchivePartsTests()
    {
        double now = 0;
        var p = new ArchiveProgress { Seconds = () => now };
        Check(p.Percent == -1 && p.Left == null, "progress: nothing is known at first");
        p.Start(1000);
        now = 1; p.At(100); now = 2; p.At(200);
        Check(p.Percent == 20 && Math.Abs(p.Speed - 100) < 1 && Math.Abs(p.Left.Value.TotalSeconds - 8) < 0.1, "progress: speed and time left", p.Speed + " " + p.Left);
        p.At(50); Check(p.Done == 200, "progress: never goes backwards");
        now = 20; Check(p.Speed < 15, "progress: a stall slows it down", p.Speed.ToString());
        p.At(5000); Check(p.Percent == 100 && p.Left.Value.TotalSeconds == 0, "progress: never past the end");

        string dir = Path.Combine(root, "parts");
        foreach (var set in new[] { new[] { "a.part1.rar", "a.part2.rar", "a.part3.rar" }, new[] { "b.part01.rar", "b.part02.rar", "b.part03.rar" }, new[] { "c.7z.001", "c.7z.002", "c.7z.003" },
            new[] { "d.zip.001", "d.zip.002", "d.zip.003" }, new[] { "e.rar", "e.r00", "e.r01" }, new[] { "f.zip", "f.z01", "f.z02" } })
        {
            var files = set.Select(n => Put(dir, n)).ToList();
            Check(files.All(f => ArchiveSet.First(f) == files[0]) && ArchiveSet.Parts(files[1]).SequenceEqual(files) && ArchiveSet.Missing(files[0]) == null, "parts: " + set[0] + " and its parts are one set", string.Join(", ", ArchiveSet.Parts(files[1])));
            Check(ArchiveSet.Later(files[0]).Take(2).SequenceEqual(files.Skip(1)), "parts: " + set[0] + ": the names that follow");
            File.Delete(files[1]);
            Check(ArchiveSet.Missing(files[0]) == (set[0] == "f.zip" ? "part 1" : "part 2"), "parts: " + set[1] + " is missed", ArchiveSet.Missing(files[0]));
        }
        Put(dir, "c.zip"); Put(dir, "g.7z");
        Check(ArchiveSet.Parts(Path.Combine(dir, "c.zip")).Count == 1 && ArchiveSet.Parts(Path.Combine(dir, "g.7z")).Count == 1, "parts: other archives of the same name aren't in the set");

        DlItem It(string n, string state) => new DlItem { Id = n, Path = Path.Combine(dir, n), State = state, Unzip = n.Contains("001") ? "wait" : "" };
        var one = It("w.7z.001", "done");
        Check(Downloads.PartsComing(new List<DlItem> { one, It("w.7z.002", "active") }, one), "parts: unpacking waits for the parts still coming");
        Check(!Downloads.PartsComing(new List<DlItem> { one, It("w.7z.002", "done"), It("other.7z.002", "active") }, one), "parts: ...and for nothing else");
        Check(!Downloads.PartsComing(new List<DlItem> { one, It("w.7z.002", "error") }, one), "parts: ...and not for one that failed");
    }

    static void ArchiveEngineTests()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Skipped("archives: making them", "needs Windows"); return; }
        string r = Path.Combine(root, "engine"), seven = SevenZipCopy(Path.Combine(r, "7z"));
        if (seven == null) { Skipped("archives: making them", "no 7-Zip on this PC"); return; }
        string old = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        try
        {
            // Refill's own pack is found
            Environment.SetEnvironmentVariable("REFILL_UNPACK", null);
            string before = Unpack.Tool(), pack = EnginePacks.Dir(EnginePacks.Get("archives"));
            if (Unpack.IsSevenZip(before)) Skipped("archives: Refill's own pack", "7-Zip is installed");
            else
            {
                SevenZipCopy(pack); File.WriteAllText(Path.Combine(pack, "path.txt"), "7z.exe");
                Check(Paths.Same(Unpack.Tool(), Path.Combine(pack, "7z.exe")), "archives: Refill's own pack is used", Unpack.Tool());
                Directory.Delete(pack, true);
            }
            Environment.SetEnvironmentVariable("REFILL_UNPACK", Unpack.TarTool());
            Check(Archives.Compress(new PackAsk { Paths = { r } }).Error == Archives.NeedsPack, "compress: without 7-Zip it says what is missing");
            Environment.SetEnvironmentVariable("REFILL_UNPACK", seven);

            string src = Path.Combine(r, "My [files] 100%"), outside = Path.Combine(r, "outside"), to = Path.Combine(r, "to"); Directory.CreateDirectory(to);
            Put(src, "a.txt", new string('a', 50000)); Put(Path.Combine(src, "sub"), "\u0645\u0644\u0641 \u30CE.txt", "x"); Put(Path.Combine(src, "sub"), "@list.txt", "y"); Put(outside, "secret.txt", "SECRET");
            string copy = Path.Combine(r, "copy");
            Put(copy, "a.txt", new string('a', 50000)); Put(Path.Combine(copy, "sub"), "\u0645\u0644\u0641 \u30CE.txt", "x"); Put(Path.Combine(copy, "sub"), "@list.txt", "y");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + Path.Combine(src, "sub", "jump") + "\" \"" + outside + "\"") { UseShellExecute = false, CreateNoWindow = true }).WaitForExit();
            foreach (var type in new[] { "zip", "7z" })
                foreach (PackLevel level in Enum.GetValues(typeof(PackLevel)))
                {
                    var c = Archives.Compress(new PackAsk { Paths = { src }, Folder = to, Type = type, Level = level });
                    var u = c.File == null ? new UnpackResult() : Unpack.Run(c.File, new UnpackAsk { Into = Path.Combine(r, "back-" + type + level) });
                    Check(u.Folder != null && Path.GetFileName(u.Folder) == Path.GetFileName(src) && SameTree(copy, u.Folder) && c.LinksLeftOut == 1, "compress: " + type + " " + level + ", there and back, a junction in it left out", c.Error + " " + u.Error + " " + c.LinksLeftOut);
                }
            Check(File.Exists(Path.Combine(to, "My [files] 100%.zip")) && File.Exists(Path.Combine(to, "My [files] 100% (2).zip")) && NoLeftovers(to), "compress: a taken name gets a number, nothing is left over", string.Join(", ", Directory.GetFileSystemEntries(to)));
            Check(File.Exists(Path.Combine(outside, "secret.txt")) && Directory.Exists(Path.Combine(src, "sub", "jump")), "compress: the originals stay as they were");
            var inside = Archives.Compress(new PackAsk { Paths = { src }, Folder = src, Name = "me" });
            Check(inside.File != null && Unpack.Peek(inside.File, out _).Count == 3, "compress: into the folder itself", inside.Error);
            File.Delete(inside.File);
            var two = Archives.Compress(new PackAsk { Paths = { Path.Combine(src, "a.txt"), Path.Combine(src, "sub") }, Folder = to });
            Check(two.File != null && Unpack.Peek(two.File, out _).Select(x => x.name).Contains("a.txt"), "compress: several things at once", two.Error);
            Check(Archives.Compress(new PackAsk { Paths = { Path.Combine(src, "a.txt"), Path.Combine(copy, "a.txt") }, Folder = to }).Error?.Contains("a.txt") == true, "compress: two files with one name are refused");
            int had = Directory.GetFiles(to).Length;
            using (new FileStream(Path.Combine(copy, "a.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var c = Archives.Compress(new PackAsk { Paths = { copy }, Folder = to });
                Check(c.File == null && c.Error.Contains("a.txt") && Directory.GetFiles(to).Length == had && NoLeftovers(to), "compress: a file that can't be read means no archive, and it says which", c.Error);
            }

            // passwords
            foreach (var (type, pw, hide) in new[] { ("7z", "caf\u00e9 \"q\" \u0633\u0631", true), ("7z", "plain", false), ("zip", "a b\"c$%", false) })
            {
                string t = type + (hide ? " with hidden names" : "");
                var c = Archives.Compress(new PackAsk { Paths = { copy }, Folder = to, Name = "locked " + type + hide, Type = type, Password = pw, HideNames = hide });
                Check(c.File != null, "password: " + t + " is made", c.Error);
                if (c.File == null) continue;
                var none = Unpack.Run(c.File, new UnpackAsk()); var bad = Unpack.Run(c.File, new UnpackAsk { Password = "wrong" }); var good = Unpack.Run(c.File, new UnpackAsk { Password = pw });
                Check(none.Folder == null && none.NeedsPassword && none.Error == "it needs a password", "password: " + t + " says it needs one", none.Error);
                Check(bad.Folder == null && bad.NeedsPassword && bad.Error == "that password isn't right", "password: " + t + " says a wrong one is wrong", bad.Error);
                Check(good.Folder != null && SameTree(copy, good.Folder), "password: " + t + " opens with the right one", good.Error);
                Unpack.Peek(c.File, out string peek);
                Check(hide == (peek != null), "password: " + t + (hide ? ": names are hidden" : ": names can be seen"), peek);
                Check(Archives.Test(c.File, pw).Error == null && Archives.Test(c.File, "no").NeedsPassword, "password: " + t + " can be tested");
                Check(Unpack.Run(c.File, out string auto, byItself: true) == null && auto == "it needs a password", "password: " + t + ": unpacking by itself fails at once", auto);
            }
            // 7-Zip itself, given the password its own way, agrees about the letters
            string arabic = Archives.Compress(new PackAsk { Paths = { copy }, Folder = to, Name = "arabic", Type = "7z", Password = "\u0633\u0631 \u00e9" }).File;
            Check(Unpack.Exec(seven, "t \"-p\u0633\u0631 \u00e9\" -- \"" + arabic + "\"", 1, out _) == 0, "password: 7-Zip opens it with the same letters");
            Check(Archives.Compress(new PackAsk { Paths = { copy }, Folder = to, Password = "\u0633\u0631" }).Error?.Contains("Use 7z") == true, "password: a ZIP can't have an Arabic one, and it says so");
            Environment.SetEnvironmentVariable("REFILL_UNPACK", Unpack.TarTool());
            var noPack = Unpack.Run(arabic, new UnpackAsk { Password = "x" });
            Check(noPack.NeedsPack && noPack.NeedsPassword, "password: without 7-Zip it says the pack is needed", noPack.Error);
            Environment.SetEnvironmentVariable("REFILL_UNPACK", seven);

            // testing, and split archives
            string big = Path.Combine(r, "big"); Directory.CreateDirectory(big);
            var noise = new byte[40 << 20]; new Random(7).NextBytes(noise); File.WriteAllBytes(Path.Combine(big, "noise.bin"), noise);
            var whole = Archives.Compress(new PackAsk { Paths = { big }, Folder = to, Name = "whole", Level = PackLevel.Fast });
            Check(Archives.Test(whole.File).Error == null, "test: a good archive is fine");
            string hurt = Path.Combine(to, "hurt.zip"); var bytes = File.ReadAllBytes(whole.File); bytes[bytes.Length / 2] ^= 255; File.WriteAllBytes(hurt, bytes);
            var th = Archives.Test(hurt);
            Check(th.Error != null && !th.NeedsPassword, "test: a damaged one isn't", th.Error);
            string split = Path.Combine(r, "split"); Directory.CreateDirectory(split);
            Unpack.Exec(seven, "a -t7z -mx=1 -v15m \"" + Path.Combine(split, "s.7z") + "\" \"" + big + "\"", 5, out _);
            var parts = Directory.GetFiles(split).OrderBy(x => x).ToList();
            var us = Unpack.Run(parts[1], new UnpackAsk());
            Check(parts.Count == 3 && us.Folder != null && new FileInfo(Path.Combine(us.Folder, "noise.bin")).Length == noise.Length, "split: any part unpacks the whole set", us.Error);
            File.Move(parts[1], parts[1] + ".away");
            Check(Unpack.Run(parts[0], new UnpackAsk()).Error == "part 2 is missing", "split: a missing part is named");

            // progress and cancel
            foreach (var tool in new[] { seven, Unpack.TarTool() })
            {
                Environment.SetEnvironmentVariable("REFILL_UNPACK", tool);
                FastArchive.On = false;
                var p = new ArchiveProgress();
                var u = Unpack.Run(whole.File, new UnpackAsk { Progress = p });
                Check(u.Folder != null && p.Percent == 100 && p.Total == noise.Length, "progress: " + Path.GetFileName(tool) + " ends at 100", p.Percent + " " + p.Total);
            }
            Environment.SetEnvironmentVariable("REFILL_UNPACK", seven);
            FastArchive.On = true;
            var seen = new HashSet<int>(); var pc = new ArchiveProgress(); bool named = false;
            var work = System.Threading.Tasks.Task.Run(() => Archives.Compress(new PackAsk { Paths = { big }, Folder = to, Name = "slow", Type = "7z", Level = PackLevel.Smallest, Progress = pc }));
            while (!work.IsCompleted) { seen.Add(pc.Percent); named |= pc.Current.Contains("noise.bin"); Thread.Sleep(20); }
            Check(work.Result.File != null && seen.Count(x => x > 0 && x < 100) >= 2 && named, "progress: compressing moves along and says which file", string.Join(",", seen));
            had = Directory.GetFileSystemEntries(to).Length;
            var stop = new ArchiveProgress();
            work = System.Threading.Tasks.Task.Run(() => Archives.Compress(new PackAsk { Paths = { big }, Folder = to, Name = "stopped", Type = "7z", Level = PackLevel.Smallest, Progress = stop }));
            var until = DateTime.UtcNow.AddSeconds(20);
            while (stop.Percent <= 0 && !work.IsCompleted && DateTime.UtcNow < until) Thread.Sleep(10);
            stop.Cancel();
            Check(work.Result.Cancelled && work.Result.File == null && Directory.GetFileSystemEntries(to).Length == had, "cancel: compressing stops and leaves nothing", work.Result.Error);
            stop = new ArchiveProgress(); stop.Cancel();
            var cu = Unpack.Run(whole.File, new UnpackAsk { Progress = stop, Into = Path.Combine(r, "cancelled") });
            Check(cu.Cancelled && cu.Folder == null && (!Directory.Exists(Path.Combine(r, "cancelled")) || Directory.GetFileSystemEntries(Path.Combine(r, "cancelled")).Length == 0), "cancel: unpacking stops and leaves nothing", cu.Error);
        }
        finally
        {
            Environment.SetEnvironmentVariable("REFILL_UNPACK", old);
            FastArchive.On = true;
            string jump = Path.Combine(r, "My [files] 100%", "sub", "jump");
            if (Directory.Exists(jump)) Directory.Delete(jump);   // only the junction: the clean up at the end can't
        }
    }

    // Refill's own quick way: the same result as 7-Zip, and nothing odd ever goes through it
    static void FastArchiveTests()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Skipped("archives: the quick way", "needs Windows"); return; }
        string r = Path.Combine(root, "fast"), seven = SevenZipCopy(Path.Combine(r, "7z")), dir = Path.Combine(r, "in"); Directory.CreateDirectory(dir);
        string old = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        var abc = Encoding.ASCII.GetBytes("123456789");
        Check(FastArchive.Crc.Add(0, abc, 9) == 0xCBF43926 && FastArchive.Crc.Add(FastArchive.Crc.Add(0, abc, 4), abc.Skip(4).ToArray(), 5) == 0xCBF43926, "quick: checksums are right");
        try
        {
            Environment.SetEnvironmentVariable("REFILL_UNPACK", seven ?? Unpack.TarTool());
            FastArchive Zipped(string p) => FastZip.Read(p);

            // never through the quick way
            Check(Zipped(Zip(dir, "ok.zip", ("a.txt", "a"), ("b/c.txt", "c"))) != null, "quick: an ordinary zip");
            foreach (var bad in new[] { "../up.txt", "a/../../up.txt", "/root.txt", "C:/x.txt", "a\\b.txt", "a:stream", "CON", "x/nul.txt", "COM1.log", "dot.", "space ", "a//b", "./a", "q?.txt" })
                Check(Zipped(Zip(dir, "n" + Math.Abs(bad.GetHashCode()) + ".zip", ("ok.txt", "x"), (bad, "x"))) == null, "quick: not with a file called " + bad);
            Check(Zipped(Zip(dir, "twice.zip", ("a.txt", "1"), ("A.TXT", "2"))) == null, "quick: not with one name twice");
            Check(Zipped(Zip(dir, "both.zip", ("a", "1"), ("a/b.txt", "2"))) == null && Zipped(Zip(dir, "both2.zip", ("a", "1"), ("a/b/", ""))) == null, "quick: not with a file that is a folder too");
            Check(Zipped(LinkZip(dir, "link.zip", ("ok.txt", "x"), ("l", "->ok.txt"))) == null, "quick: not with a link");
            // two entries on the same bytes (how the worst zip bombs are made)
            string over = Zip(dir, "over.zip", ("a.txt", "same"), ("b.txt", "same"));
            var b = File.ReadAllBytes(over);
            var lists = Enumerable.Range(0, b.Length - 46).Where(i => b[i] == 'P' && b[i + 1] == 'K' && b[i + 2] == 1 && b[i + 3] == 2).ToList();
            Array.Copy(b, lists[0] + 42, b, lists[1] + 42, 4); File.WriteAllBytes(over, b);
            Check(Zipped(over) == null, "quick: not with two files sharing bytes");
            string longer = Path.Combine(dir, "longer.zip"); File.WriteAllBytes(longer, new byte[] { 1, 2, 3 }.Concat(File.ReadAllBytes(Path.Combine(dir, "ok.zip"))).ToArray());
            Check(Zipped(longer) == null, "quick: not with something in front of it");
            string many = Path.Combine(dir, "many.zip");
            using (var z = new ZipArchive(File.Create(many), ZipArchiveMode.Create)) for (int i = 0; i < 66000; i++) z.CreateEntry("f/" + i);
            Check(Zipped(many)?.Entries.Count == 66000, "quick: a zip with over 65,535 files is read whole");

            if (seven == null) { Skipped("quick: against 7-Zip", "no 7-Zip on this PC"); return; }
            string src = Path.Combine(r, "Tree"); var noise = new byte[12 << 20]; new Random(5).NextBytes(noise);
            Directory.CreateDirectory(Path.Combine(src, "empty")); Put(Path.Combine(src, "deep", "er"), "\u0645\u0644\u0641.txt", "x"); Put(src, "zero.txt", "");
            File.WriteAllBytes(Path.Combine(src, "big.bin"), noise); File.WriteAllBytes(Path.Combine(src, "mid.bin"), noise.Take(3 << 20).ToArray());
            for (int i = 0; i < 300; i++) File.WriteAllBytes(Path.Combine(src, "deep", i + ".bin"), noise.Skip(i * 1000).Take(i * 37).ToArray());
            var when = new DateTime(2020, 7, 5, 10, 20, 30, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(Path.Combine(src, "big.bin"), when); File.SetLastWriteTimeUtc(Path.Combine(src, "deep", "7.bin"), when); Directory.SetLastWriteTimeUtc(Path.Combine(src, "empty"), when);
            File.SetAttributes(Path.Combine(src, "deep", "9.bin"), FileAttributes.ReadOnly);
            var mark = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
            foreach (var type in new[] { "zip", "7z" })
            {
                string a = Archives.Compress(new PackAsk { Paths = { src }, Folder = dir, Type = type, Level = PackLevel.Fast }).File;
                Native.WriteStream(a, "Zone.Identifier", mark);
                Check(FastArchive.Read(seven, a) != null, "quick: takes a " + type);
                FastArchive.On = false; string slow = Unpack.Run(a, new UnpackAsk { Into = Path.Combine(r, "slow-" + type) }).Folder;
                FastArchive.On = true; var p = new ArchiveProgress(); var res = Unpack.Run(a, new UnpackAsk { Into = Path.Combine(r, "quick-" + type), Progress = p }); string quick = res.Folder;
                Check(quick != null && SameTree(src, quick) && SameTree(slow, quick) && p.Percent == 100, "quick: a " + type + " comes out the same", res.Error);
                if (quick == null) continue;
                var all = Directory.GetFileSystemEntries(slow, "*", SearchOption.AllDirectories).Select(f => f.Substring(slow.Length)).ToList();
                var off = all.Where(f => Math.Abs((File.GetLastWriteTimeUtc(slow + f) - File.GetLastWriteTimeUtc(quick + f)).TotalSeconds) > 2 || File.GetAttributes(slow + f) != File.GetAttributes(quick + f)).ToList();
                Check(off.Count == 0 && Directory.Exists(Path.Combine(quick, "empty")), "quick: a " + type + ": dates, read-only and empty folders too", string.Join(", ", off.Take(5)));
                Check(Directory.GetFiles(quick, "*", SearchOption.AllDirectories).All(f => WebMark.Read(f)?.SequenceEqual(mark) == true), "quick: a " + type + ": every file has the from-the-internet mark");

                // one wrong byte in the data
                var hurt = File.ReadAllBytes(a); hurt[hurt.Length / 3] ^= 255;
                string h = Path.Combine(dir, "hurt." + type); File.WriteAllBytes(h, hurt);
                string into = Path.Combine(r, "hurt-" + type); Directory.CreateDirectory(into);
                var bad = Unpack.Run(h, new UnpackAsk { Into = into });
                Check(bad.Folder == null && !string.IsNullOrEmpty(bad.Error) && Directory.GetFileSystemEntries(into).Length == 0, "quick: a damaged " + type + " is refused and leaves nothing", bad.Error);

                // testing it: the whole one is fine, the damaged one isn't
                var said = new ArchiveProgress(); var whole = Archives.Test(a, null, said); var broken = Archives.Test(h);
                Check(whole.Error == null && said.Percent == 100 && !string.IsNullOrEmpty(broken.Error), "quick: testing a " + type + ": fine when whole, refused when damaged", whole.Error + " / " + broken.Error);
                if (type == "zip")
                {
                    var named = File.ReadAllBytes(a); named[FastZip.Read(a).Entries.First(x => !x.Folder).At + 30] ^= 1;   // the first file's name beside its data no longer matches the list
                    string n = Path.Combine(dir, "named.zip"); File.WriteAllBytes(n, named);
                    var z = FastZip.Read(n);
                    Check(z != null && !z.Test(null, new ArchiveProgress()), "quick: a zip whose two names disagree doesn't pass the check");
                    var cut = new ArchiveProgress(); cut.Cancel();
                    Check(Archives.Test(a, null, cut).Cancelled, "quick: testing can be cancelled");
                }

                // cancelled and filled up on the way
                int asked = 0; var stop = new ArchiveProgress();
                var fast = FastArchive.Read(seven, a); string half = Path.Combine(r, "half-" + type); Directory.CreateDirectory(half);
                Check(!fast.Extract(half, mark, () => Interlocked.Increment(ref asked) > 0, stop) && Directory.GetFiles(half, "*", SearchOption.AllDirectories).Length == 0, "quick: a " + type + " stops when told to");
                var free = Unpack.FreeBytes; int looks = 0;
                Unpack.FreeBytes = d => Interlocked.Increment(ref looks) == 1 ? free(d) : 1000;
                var fullUp = Unpack.Run(a, new UnpackAsk { Into = into });
                Unpack.FreeBytes = free;
                Check(fullUp.Folder == null && fullUp.Error == "not enough disk space" && Directory.GetFileSystemEntries(into).Length == 0, "quick: a " + type + " stops when the drive fills up", fullUp.Error);
            }
            // a big file is left to 7-Zip itself (quicker), many files stay here
            long bigOne = FastArchive.BigOne; FastArchive.BigOne = 1 << 20;
            try
            {
                string lone = Path.Combine(r, "Lone"); Directory.CreateDirectory(lone); File.WriteAllBytes(Path.Combine(lone, "big.bin"), noise);
                foreach (var type in new[] { "zip", "7z" })
                {
                    string a = Archives.Compress(new PackAsk { Paths = { lone }, Folder = dir, Type = type, Level = PackLevel.Fast }).File;
                    Native.WriteStream(a, "Zone.Identifier", mark);
                    Check(FastArchive.Read(seven, a).BigFiles() && !FastArchive.Read(seven, Path.Combine(dir, "Tree." + type)).BigFiles(), "quick: a big " + type + " goes to 7-Zip, many files don't");
                    var res = Unpack.Run(a, new UnpackAsk { Into = Path.Combine(r, "lone-" + type) });
                    Check(res.Folder != null && SameTree(lone, res.Folder) && WebMark.Read(Path.Combine(res.Folder, "big.bin"))?.SequenceEqual(mark) == true, "quick: that big " + type + " comes out whole, mark and all", res.Error);
                }
            }
            finally { FastArchive.BigOne = bigOne; }
            foreach (var f in Directory.GetFiles(r, "9.bin", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        }
        finally { Environment.SetEnvironmentVariable("REFILL_UNPACK", old); FastArchive.On = true; }
    }
}
