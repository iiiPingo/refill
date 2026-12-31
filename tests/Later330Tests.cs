using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Refill;

// The big check of 3.3.0: long names and carrying on in a freeing unpack, the bar behind a big window, and ending in the middle of work
static partial class Test
{
    // a stream that gives a few bytes at a time, as the edge between two parts does
    sealed class Drip : MemoryStream { public Drip(byte[] b) : base(b) { } public override int Read(byte[] b, int o, int n) => base.Read(b, o, Math.Min(n, 7)); }

    static void LongUnpackTests() => ShrinkTry(() =>
    {
        string dir = Path.Combine(root, "long"); Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        // stock Windows can't see past 260 letters; a PC with long paths on, and a program that says it knows them, can
        string deepDir = Path.Combine(dir, new string('e', 200)), seen = Path.Combine(deepDir, new string('f', 60)); Directory.CreateDirectory(WebMark.Long(deepDir)); File.WriteAllText(WebMark.Long(seen), "x");
        if (File.Exists(seen)) Skipped("long names", "this build sees them anyway; build with -p:ApplicationManifest=short.manifest");
        string deep = string.Join("/", Enumerable.Repeat(new string('a', 60), 4)), zip = Path.Combine(dir, "deep.zip"); var rnd = new Random(1);
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) { var b = new byte[1500000]; foreach (var n in new[] { "top.bin", deep + "/x.bin" }) { rnd.NextBytes(b); using (var s = z.CreateEntry(n).Open()) s.Write(b, 0, b.Length); } }
        var r = Shrink.Run(zip, null, new ArchiveProgress());
        Check(r.Error == null && !File.Exists(zip) && File.Exists(WebMark.Long(Path.Combine(r.Folder, deep.Replace('/', '\\'), "x.bin"))), "long names: a folder deeper than 260 letters comes out", r.Error);
        Check(Mover.FreeName(deepDir, new string('f', 60)) == seen + " (2)", "long names: a taken one isn't given back as free");
    }, () =>
    {
        var e = new FastArchive.Entry { At = 0 };
        Check(Shrink.Emptied(new Drip(new byte[64]), e) && !Shrink.Emptied(new Drip(Enumerable.Repeat((byte)1, 64).ToArray()), e) && !Shrink.Emptied(new Drip(new byte[20]), e), "freeing unpack: an emptied file is known at the edge of a split part too");

        // stopped between the note and the freeing: carrying on frees those first, and only counts that room once
        var m = ShrinkZip("counted once", bigs: 4, small: 0, stored: true); Unpack.FreeBytes = _ => long.MaxValue / 2; int n = 0;
        Shrink.Step = s => { if (s == "noted" && ++n == 2) throw new IOException("stop here"); };
        Shrink.Run(m.Zip, null, null); long freed = 0; int out1 = 0;
        Shrink.Step = s => { if (s == "hole") freed++; if (s.StartsWith("placed")) out1++; };
        Unpack.FreeBytes = _ => freed == 0 ? long.MaxValue / 2 : 1400000;   // the room as the drive says it after the freeing: too little for the next one
        var r = Shrink.Run(m.Zip, null, null); Shrink.Step = null;
        Check(r.Error != null && r.Error.ToLowerInvariant().Contains("not enough disk space") && r.Error.Contains("that needs") && out1 == 0 && ShrinkSafe(m) == null, "freeing unpack: too little room is said before it goes on, not halfway", out1 + " more came out: " + r.Error);
        Unpack.FreeBytes = _ => long.MaxValue / 2; r = Shrink.Run(m.Zip, null, null); Check(ShrinkDone(m, r) == null, "freeing unpack: and with room it carries on", ShrinkDone(m, r));
    });

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string n, IntPtr a, IntPtr b, int f, uint access, IntPtr c);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr d);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);

    static void BarOrderTests()
    {
        // on a desktop of its own, so nothing on his screen moves
        Exception broke = null; bool there = false, first = false, hidden = false, again = false, still = false;
        var t = new Thread(() =>
        {
            try
            {
                var desk = CreateDesktop("RefillTest", IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero); there = desk != IntPtr.Zero && SetThreadDesktop(desk); if (!there) return;
                using (var big = new Form { Bounds = new Rectangle(0, 0, 1200, 800), Text = "TEST big", StartPosition = FormStartPosition.Manual })
                using (var dlg = new Form { Bounds = new Rectangle(100, 100, 500, 300), Text = "TEST file window", StartPosition = FormStartPosition.Manual })
                {
                    big.Show(); dlg.Show(big); Application.DoEvents(); var at = new Rectangle(100, 410, 500, 48);
                    using (var bar = PickerBar.On(Screens.All().First(), true, "x", new List<string>(), new List<string> { root }))
                    {
                        bar.PutAt(at, dlg.Handle); Application.DoEvents(); first = !bar.Behind(dlg.Handle);
                        BringWindowToTop(dlg.Handle); Application.DoEvents(); hidden = bar.Behind(dlg.Handle);
                        bar.PutAt(at, dlg.Handle); Application.DoEvents(); again = !bar.Behind(dlg.Handle);
                        bar.PutAt(at, dlg.Handle); still = !bar.Behind(dlg.Handle) && bar.Visible && !bar.TopMost;
                    }
                }
            }
            catch (Exception ex) { broke = ex; }
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(30000);
        if (!there && broke == null) { Skipped("picker bar: window order", "no desktop of its own here"); return; }
        Check(broke == null && first && hidden && again && still, "picker bar: raised again when its file window was, so a maximized program doesn't hide it", first + " " + hidden + " " + again + " " + still + " " + broke);
    }

    static void MidWorkTests()
    {
        string dir = Path.Combine(root, "midwork"), was = Paths.DataDir; Directory.CreateDirectory(dir);
        // a hidden program goes with the group, as it does when Windows ends Refill
        using (var p = Process.Start(new ProcessStartInfo(EnginePacks.SystemTool("ping.exe"), "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }))
        {
            var kids = new Kids(); bool tied = kids.Add(p.Handle), alive = !p.WaitForExit(300); kids.Dispose(); bool gone = p.WaitForExit(5000); if (!gone) p.Kill();
            Check(tied && alive && gone, "ending: a program that works for Refill ends with it", tied + " " + alive + " " + gone);
        }
        string pdf = Path.Combine(dir, "a.pdf"), saw = null;
        PdfTools.Whole(pdf, part => { File.WriteAllText(part, "whole"); saw = Names(dir); }); Check(saw == "a.pdf" + Mover.PartialSuffix && File.ReadAllText(pdf) == "whole" && Names(dir) == "a.pdf", "ending: a PDF has its name only once it is whole", saw + " " + Names(dir));
        try { PdfTools.Whole(Path.Combine(dir, "b.pdf"), part => { File.WriteAllText(part, "ha"); throw new IOException("x"); }); } catch (IOException) { } Check(Names(dir) == "a.pdf", "ending: one that failed leaves nothing", Names(dir));
        string pic = Path.Combine(dir, "p.png"); using (var b = new Bitmap(40, 30)) b.Save(pic); string made = PdfTools.Run("images", new[] { pic }, null, CancellationToken.None);
        Check(File.ReadAllText(made).StartsWith("%PDF") && File.ReadAllText(made).TrimEnd().EndsWith("%%EOF") && !Directory.GetFiles(dir, "*" + Mover.PartialSuffix).Any(), "ending: pictures into one PDF still works", made);
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            // two halves of Refill save the search settings at the same moment
            int lost = 0;
            for (int i = 0; i < 12; i++) { File.Delete(FindSettings.File_); Task.WaitAll(Task.Run(() => FindSettings.Change(f => f.Latest = true)), Task.Run(() => FindSettings.Change(f => f.PickerOff.Add("notes")))); var f2 = FindSettings.Load(); if (!f2.Latest || !f2.PickerOff.Contains("notes")) lost++; }
            Check(lost == 0, "settings: two saves of find.ini at once both count", lost + " of 12 lost");
            var mine = FindSettings.Load(); var old = mine.Copy(); FindSettings.Change(f => f.Content = true); mine.Photos = false; FindSettings.Change(f => f.Take(mine, old)); var now = FindSettings.Load();
            Check(now.Content && !now.Photos && now.Latest && now.PickerOff.Contains("notes"), "settings: a page that is open only saves what was changed on it");

            string ini = Paths.SettingsFile; new Settings { FilesRoot = @"C:\Made up" }.Save(); File.Copy(ini, ini + ".bak", true); File.WriteAllText(ini, "\0\0\0"); File.SetAttributes(ini, FileAttributes.ReadOnly);
            string got = Settings.Load().FilesRoot, got2 = Settings.Load().FilesRoot; Check(got == @"C:\Made up" && got2 == got, "settings: damaged and read-only, the last good copy counts", got);
            File.SetAttributes(ini, FileAttributes.Normal); got = Settings.Load().FilesRoot; Check(got == @"C:\Made up" && File.ReadAllText(ini).Contains("Made up") && File.Exists(ini + ".damaged"), "settings: and it is put right once it can be written", got);
        }
        finally { foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Paths.DataDir = was; }
    }

    static void ClaudeLinkGuardTests()
    {
        string was = Paths.DataDir; Paths.DataDir = Path.Combine(root, "guard", "data"); Directory.CreateDirectory(Paths.DataDir);
        // two made-up sites on this PC: 127.0.0.1 plays the web, 127.0.0.2 the home network
        using (var web = new TinySite("127.0.0.1")) using (var home = new TinySite("127.0.0.2"))
            try
            {
                ClaudeGuard.PublicForTest = u => u.Host == "127.0.0.1"; var st = new Settings();
                web.Moves["/a.zip"] = home.Root + "/admin"; web.Moves["/ok.zip"] = web.Root + "/real.zip"; web.Moves["/pics/1.jpg"] = home.Root + "/cam.jpg"; web.Moves["/page"] = home.Root + "/page"; web.Moves["/t.torrent"] = home.Root + "/t";
                Check(Mcp.IsWebPage(st, new DlRequest { Url = web.Root + "/a.zip" }) == null && Mcp.IsWebPage(st, new DlRequest { Url = web.Root + "/t.torrent" }) == null, "Claude: a link that leads home is refused");
                Check(Mcp.IsWebPage(st, new DlRequest { Url = web.Root + "/ok.zip" }) == false && Mcp.IsWebPage(st, new DlRequest { Url = web.Root + "/b.zip" }) == false, "Claude: a file on the web still goes through, moved or not");
                var seen = new Dictionary<string, bool>();
                Check(!ClaudeGuard.PictureAllowed(web.Root + "/pics/1.jpg", seen) && !ClaudeGuard.PictureAllowed(home.Root + "/x.jpg", seen) && !ClaudeGuard.PictureAllowed("file:///C:/x.jpg", seen) && ClaudeGuard.PictureAllowed(web.Root + "/more/1.jpg", seen), "Claude: pictures too");
                Check(GalleryGrab.Find(web.Root + "/page", true).error != null && home.Seen.Count == 0, "Claude: nothing on the home network was even asked", string.Join(" ", home.Seen.Select(x => x.path)));
                GalleryGrab.Find(web.Root + "/page"); Check(home.Seen.Count == 1, "his own pages go where they lead, as before");
            }
            finally { ClaudeGuard.PublicForTest = null; Paths.DataDir = was; }
    }
}
