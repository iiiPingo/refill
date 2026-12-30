using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Refill;

// 3.2.2: the suspected findings of the 3.2.1 audit that turned out to be real. Made-up files only.
static partial class Test
{
    static void Rest322()
    {
        string dir = Path.Combine(root, "rest322"), was = Paths.DataDir; Directory.CreateDirectory(dir);
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            Rest322Compress(dir); Rest322Linked(dir); Rest322Small(dir); Rest322Password(dir);
        }
        finally { Paths.DataDir = was; }
    }

    // M-11: a file left on the list by a Refill that was stopped joined the next, unrelated archive
    static void Rest322Compress(string dir)
    {
        string old = Path.Combine(dir, "old.txt"), now = Path.Combine(dir, "new.txt"), late = Path.Combine(dir, "late.txt"); foreach (var f in new[] { old, now, late }) File.WriteAllText(f, "x");
        string inbox = Path.Combine(Paths.DataDir, "compress-inbox.txt");
        File.WriteAllText(inbox, DateTime.UtcNow.AddMinutes(-5).Ticks + "\t" + old + "\r\n" + old + "\r\n");
        ArchiveCommands.Put(now);
        var got = ArchiveCommands.Take();
        Check(got.Count == 1 && got[0] == now, "compress from Explorer: files left over from before stay out", string.Join(" ", got));
        using (var one = new Mutex(false, "Local\\Refill.Test322." + Guid.NewGuid().ToString("N")))
        {
            one.WaitOne(); ArchiveCommands.Put(now); int round = 0;
            var all = ArchiveCommands.Collect(one, () => { }, () => { if (round++ == 0) ArchiveCommands.Put(late); });
            Check(all.Count == 2 && ArchiveCommands.Take().Count == 0, "compress from Explorer: a file handed over at the last moment comes along", string.Join(" ", all));
        }
    }

    // found beside M-13: a folder moved in asked for a new look, and the timer stopped before giving it
    static void Rest322Linked(string dir)
    {
        string home = Path.Combine(dir, "linked"), sub = Path.Combine(home, "moved in"); Directory.CreateDirectory(home);
        var lf = new LinkedFolder { Id = "r322", Path = home, Subfolders = true, Images = true };
        using (var ix = new LinkedIndex(() => new List<LinkedFolder> { lf }, a => a()) { UseWatchers = false, DebounceMs = 50 })
        {
            ix.Refresh(); Thread.Sleep(300);
            Directory.CreateDirectory(sub); string pic = Path.Combine(sub, "a.png"); File.WriteAllText(pic, "x"); File.SetLastWriteTimeUtc(pic, DateTime.UtcNow.AddHours(-1));
            ix.Note(lf.Id, sub);
            for (int i = 0; i < 40 && ix.Cards(lf.Id).Count == 0; i++) Thread.Sleep(100);
            Check(ix.Cards(lf.Id).Count == 1, "linked folder: the files of a folder moved in show by themselves");
        }
    }

    // L-05, M-07
    static void Rest322Small(string dir)
    {
        string zip = Path.Combine(dir, "late.zip"); var when = new DateTime(2040, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        ZipDated(zip, (uint)(when - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds);
        var read = FastZip.Read(zip);
        Check(read != null && read.Entries[0].When == when, "zip: a date after 2038 stays", read?.Entries[0].When?.ToString("u"));

        // "C:name" means the folder the program runs in, not the one looked at
        string cwd = Environment.CurrentDirectory, here = Path.Combine(dir, "cwd"), empty = Path.Combine(dir, "empty"), odd = Path.Combine(dir, "odd.zip");
        Directory.CreateDirectory(here); Directory.CreateDirectory(empty); File.WriteAllText(Path.Combine(here, "a.txt"), "x");
        using (var z = ZipFile.Open(odd, ZipArchiveMode.Create)) using (var w = new StreamWriter(z.CreateEntry(Path.GetPathRoot(here).Substring(0, 2) + "a.txt").Open())) w.Write("x");
        try
        {
            Environment.CurrentDirectory = here;
            var holds = typeof(Cleanup).GetMethod("Holds", BindingFlags.Static | BindingFlags.NonPublic);
            Check(!(bool)holds.Invoke(null, new object[] { new DirectoryInfo(empty), new FileInfo(odd) }), "clean up: an archive isn't called unpacked for files that are somewhere else");
        }
        finally { Environment.CurrentDirectory = cwd; }

        var fake = DefaultApp.FakeForTest;
        try
        {
            foreach (bool torrents in new[] { false, true })
            {
                DefaultApp.FakeForTest = new Dictionary<string, string>();
                if (torrents) DefaultApp.Make(@"C:\Apps\Refill.exe", out _); else ArchiveShell.Make(@"C:\Apps\Refill.exe", out _);
                DefaultApp.Apply(DefaultApp.RepointPlan(@"D:\Refill.exe", DefaultApp.Read)); DefaultApp.Apply(ArchiveShell.RepointPlan(@"D:\Refill.exe", DefaultApp.Read));
                string icon = DefaultApp.Read(DefaultApp.CapKey, "ApplicationIcon");
                Check(icon == "\"D:\\Refill.exe\",0", "moved exe: Refill keeps its icon in Default apps, " + (torrents ? "torrents" : "archives"), icon);
            }
            DefaultApp.FakeForTest = new Dictionary<string, string>();
            Check(DefaultApp.RepointPlan(@"D:\Refill.exe", DefaultApp.Read).Count + ArchiveShell.RepointPlan(@"D:\Refill.exe", DefaultApp.Read).Count == 0, "moved exe: nothing is registered that wasn't");
        }
        finally { DefaultApp.FakeForTest = fake; }

        // 150% screen, Windows' own scale 100%, text size Bigger
        var a = ArchiveCommands.ScaleFor(144, 96, 115, new Size(2560, 1400));
        Check(Math.Abs(a.s - 1.725f) < .001f && Math.Abs(a.zoom - 1.725f) < .001f, "archive windows: the screen's scale and his text size", a.ToString());
        var b = ArchiveCommands.ScaleFor(96, 144, 100, new Size(1920, 1040));
        Check(Math.Abs(b.s - 1f) < .001f && Math.Abs(b.zoom * 1.5f - 1f) < .001f, "archive windows: a 100% screen beside a 150% one", b.ToString());
        var c = ArchiveCommands.ScaleFor(144, 144, 200, new Size(1920, 1040));
        Check(560 * c.s <= 1920 && 560 * c.s <= 1040 && c.s >= 1.5f, "archive windows: never bigger than the screen", c.ToString());
    }

    // one stored file with a date in seconds since 1970 (Info-ZIP's extra field)
    static void ZipDated(string path, uint seconds)
    {
        var name = Encoding.ASCII.GetBytes("a.txt"); var extra = new byte[] { 0x55, 0x54, 5, 0, 1 }.Concat(BitConverter.GetBytes(seconds)).ToArray(); uint crc = 0x8cdc1683u;
        using (var m = new MemoryStream()) using (var w = new BinaryWriter(m))
        {
            w.Write(0x04034b50u); w.Write((ushort)20); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0x5021); w.Write(crc); w.Write(1u); w.Write(1u); w.Write((ushort)5); w.Write((ushort)9); w.Write(name); w.Write(extra); w.Write((byte)'x');
            uint at = (uint)m.Position;
            w.Write(0x02014b50u); w.Write((ushort)20); w.Write((ushort)20); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0x5021); w.Write(crc); w.Write(1u); w.Write(1u); w.Write((ushort)5); w.Write((ushort)9); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0); w.Write(0u); w.Write(0u); w.Write(name); w.Write(extra);
            uint size = (uint)m.Position - at;
            w.Write(0x06054b50u); w.Write(0u); w.Write((ushort)1); w.Write((ushort)1); w.Write(size); w.Write(at); w.Write((ushort)0);
            w.Flush(); File.WriteAllBytes(path, m.ToArray());
        }
    }

    // L-03
    static void Rest322Password(string dir)
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
        string seven = SevenZipCopy(Path.Combine(dir, "7z"));
        if (seven == null) { Skipped("a locked 7z's reason", "no 7-Zip on this PC"); return; }
        string was = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        Environment.SetEnvironmentVariable("REFILL_UNPACK", seven);
        try
        {
            string src = Path.Combine(dir, "in.txt"); File.WriteAllText(src, "hello");
            var made = Archives.Compress(new PackAsk { Paths = { src }, Folder = dir, Name = "hidden", Type = "7z", Password = "secret", HideNames = true });
            Check(made.File != null, "locked 7z: made", made.Error); if (made.File == null) return;
            string outDir = Path.Combine(dir, "out"); Directory.CreateDirectory(outDir);
            foreach (var typed in new[] { null, "wrong" })
                Check(Unpack.ExtractOne(made.File, "in.txt", outDir, out string why, typed) == null && why.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0, "locked 7z: says it's the password (" + (typed ?? "none") + ")", why);
            Check(Unpack.ExtractOne(made.File, "in.txt", outDir, out string ok, "secret") != null, "locked 7z: the right one takes the file out", ok);
        }
        finally { Environment.SetEnvironmentVariable("REFILL_UNPACK", was); }
    }
}
