using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Refill;

// 3.2.0: the archive icon and what Windows is told. A pretend registry: nothing real is read or written.
static partial class Test
{
    static void ArchiveShellTests()
    {
        string ico = ArchiveIcon.WriteIco(Path.Combine(root, "shell", "a.ico"));
        foreach (int n in new[] { 16, 32, 48 }) using (var i = new Icon(ico, n, n)) using (var b = i.ToBitmap()) Check(b.Width == n && b.GetPixel(n / 2, n / 4).A > 200 && b.GetPixel(0, 0).A < 40, "archive icon: " + n + " px reads back", b.Width + "");

        var was = DefaultApp.FakeForTest;
        try
        {
            DefaultApp.FakeForTest = new Dictionary<string, string> { [@"Software\Classes\.zip|"] = "CompressedFolder" };
            const string exe = @"C:\Apps\Refill.exe";
            ArchiveShell.Make(exe, out _);
            DefaultApp.Make(exe, out _);
            Check(ArchiveShell.Opens(DefaultApp.Read) == 3 && DefaultApp.Now(exe).torrent, "archive default: both sets on");
            DefaultApp.Undo();
            Check(ArchiveShell.Opens(DefaultApp.Read) == 3 && DefaultApp.Read(DefaultApp.RegApps, "Refill") != null && !DefaultApp.Now(exe).registered, "archive default: undoing torrents leaves archives");
            DefaultApp.Make(exe, out _); ArchiveShell.Undo();
            Check(DefaultApp.Now(exe).torrent && DefaultApp.Now(exe).registered && DefaultApp.Read(@"Software\Classes\.zip", "") == "CompressedFolder", "archive default: undoing archives puts zip back and leaves torrents");
            DefaultApp.Undo();
            Check(!DefaultApp.FakeForTest.Keys.Any(k => k.Contains("Refill")), "archive default: with both undone nothing of Refill's is left", string.Join("; ", DefaultApp.FakeForTest.Keys.Where(k => k.Contains("Refill"))));

            DefaultApp.Apply(ArchiveShell.MenuPlan(true, exe));
            Check(ArchiveShell.MenuOn(DefaultApp.Read), "right-click menu: on");
            DefaultApp.Apply(ArchiveShell.RepointPlan(@"D:\Refill.exe", DefaultApp.Read));
            Check(DefaultApp.Read(@"Software\Classes\*\shell\RefillCompress\command", "").Contains(@"D:\Refill.exe"), "right-click menu: follows a moved exe");
            DefaultApp.Apply(ArchiveShell.MenuPlan(false, exe));
            Check(!DefaultApp.FakeForTest.Keys.Any(k => k.Contains("RefillCompress") || k.Contains("RefillArchive")), "right-click menu: off removes it all");
        }
        finally { DefaultApp.FakeForTest = was; }

        string one = Path.Combine(root, "shell", "one.txt"), two = Path.Combine(root, "shell", "two.txt"); File.WriteAllText(one, "1"); File.WriteAllText(two, "2");
        ArchiveCommands.Take(); ArchiveCommands.Put(one); ArchiveCommands.Put(two); ArchiveCommands.Put(one);
        Check(ArchiveCommands.Take().Count == 2 && ArchiveCommands.Take().Count == 0, "compress from Explorer: several files become one list");
        Check(ArchiveCommands.Wants(new[] { "--extract", "a.zip" }) && !ArchiveCommands.Wants(new[] { "a.zip" }) && !ArchiveCommands.Wants(new[] { "--watch" }), "command line: only the archive verbs");
    }
}
