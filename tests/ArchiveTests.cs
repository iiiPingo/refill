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
            foreach (var tool in new[] { Unpack.TarTool(), seven }.Where(x => x != null))
            {
                Environment.SetEnvironmentVariable("REFILL_UNPACK", tool);
                string t = Path.GetFileName(tool), dir = Path.Combine(r, "u-" + t);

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
            Unpack.FreeBytes = free; EnginePacks.Override = oldEngines;
        }
    }
}
