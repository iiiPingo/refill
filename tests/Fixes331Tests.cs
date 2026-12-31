using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Refill;

// 3.3.1: the small fixes. Made-up files only.
static partial class Test
{
    static void Gallery331()
    {
        string dir = Path.Combine(root, "g331"), was = Paths.DataDir; Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        Put(Path.Combine(st.FilesRoot, "Documents"), "made up.txt");
        using (var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, Text = "TEST", ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) })
        {
            w.Show(); w.ClientSize = new Size(1180, 780); w.ShowPageForTest(3); Pump(400);
            var g = AllControls(w).OfType<GalleryView>().First(x => x.Visible);

            // the piles and the file cards follow the slider, within a smallest and a biggest size
            Rectangle Of(CardShape look) { for (int i = 0; i < g.Count; i++) if (g.ShapeForTest(i) == look && g.CellRectForTest(i).Width > 0) return g.CellRectForTest(i); return Rectangle.Empty; }
            int usual = g.TileSize; var pile = Of(CardShape.Pile);
            g.TileSize = 224; var big = Of(CardShape.Pile); g.TileSize = 96; var small = Of(CardShape.Pile); g.TileSize = usual;
            Check(!pile.IsEmpty && big.Height > pile.Height && small.Height < pile.Height && Of(CardShape.Pile) == pile, "gallery size: piles follow the slider and come back as they were", small + " " + pile + " " + big);

            // Ctrl + wheel over the cards sizes them; anywhere else, and Ctrl + plus, the text size
            int zoom = st.Zoom, tile = g.TileSize;
            w.CtrlWheelForTest(g, 120);
            Check(g.TileSize > tile && st.Zoom == zoom, "ctrl wheel: over the Gallery it sizes the cards, not the text", g.TileSize + " " + st.Zoom);
            tile = g.TileSize; for (int i = 0; i < 12; i++) w.CtrlWheelForTest(g, 10);
            Check(g.TileSize == tile + 16, "ctrl wheel: a touchpad's small steps add up to one notch", tile + " -> " + g.TileSize);
            for (int i = 0; i < 100; i++) w.CtrlWheelForTest(g, 120);
            Check(g.TileSize == GalleryPrefs.MaxTile, "ctrl wheel: fast scrolling stops at the biggest size");
            w.KeepSizeForTest();
            Check(GalleryPrefs.Load().Tile == GalleryPrefs.MaxTile, "ctrl wheel: the size is saved");
            w.CtrlWheelForTest(null, 120);
            Check(st.Zoom > zoom && GalleryPrefs.Load().Tile == GalleryPrefs.MaxTile, "ctrl wheel: elsewhere the text size, and the card size stays", st.Zoom.ToString());
            w.KeyZoomForTest(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.D0);
            Check(st.Zoom == 100, "ctrl 0: the text size on the Gallery too", st.Zoom.ToString());
        }
        Paths.DataDir = was;
    }

    static void Unpack331()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Skipped("one file", "needs Windows"); return; }
        string r = Path.Combine(root, "one331"), to = Path.Combine(r, "in"); Directory.CreateDirectory(to);
        string zip = Zip(to, "packed.zip", ("report.txt", "made up"));
        var a = Unpack.Run(zip, new UnpackAsk());
        Check(a.Folder == Path.Combine(to, "report.txt") && File.ReadAllText(a.Folder) == "made up" && NoLeftovers(to), "one file: it comes out beside the archive, no folder", a.Folder + " " + a.Error);
        File.WriteAllText(a.Folder, "his own");
        var b = Unpack.Run(zip, new UnpackAsk());
        Check(b.Folder == Path.Combine(to, "report (2).txt") && File.ReadAllText(a.Folder) == "his own", "one file: never over a file that is there", b.Folder + " " + b.Error);
        var c = Unpack.Run(Zip(to, "two.zip", ("x.txt", "1"), ("y.txt", "2")), new UnpackAsk());
        var d = Unpack.Run(Zip(to, "folded.zip", ("inside/x.txt", "1")), new UnpackAsk());
        Check(Directory.Exists(c.Folder) && Directory.Exists(d.Folder) && Path.GetFileName(d.Folder) == "inside", "one file: more files, or one folder, stay as before", c.Folder + " " + d.Folder);

        string seven = SevenZipCopy(Path.Combine(r, "7z"));
        if (seven == null) { Skipped("one file: 7z", "no 7-Zip on this PC"); return; }
        string old = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        Environment.SetEnvironmentVariable("REFILL_UNPACK", seven);
        try
        {
            string src = Put(Path.Combine(r, "src"), "letter.txt", "made up");
            foreach (var (name, pw, hide) in new[] { ("plain", (string)null, false), ("locked", "secret", false), ("hidden", "secret", true) })
            {
                var made = Archives.Compress(new PackAsk { Paths = { src }, Folder = Path.Combine(r, name), Type = "7z", Password = pw, HideNames = hide });
                var u = Unpack.Run(made.File, new UnpackAsk { Password = pw });
                Check(u.Folder != null && File.Exists(u.Folder) && Path.GetFileName(u.Folder) == "letter.txt", "one file: 7z, " + name, u.Error ?? u.Folder);
            }
        }
        finally { Environment.SetEnvironmentVariable("REFILL_UNPACK", old); }
    }

    static void CloseWindow331()
    {
        string dir = Path.Combine(root, "close331"), was = Paths.DataDir; Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        var st = new Settings(); st.Save();
        ArchiveWindow Done(ArchiveWindow.Job job)
        {
            var w = new ArchiveWindow(new[] { job }, 1f) { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000) };
            w.Show(); for (int i = 0; i < 500 && (w.Running || w.SaidForTest.Length == 0 || w.SaidForTest == "Starting..."); i++) Pump(20);
            return w;
        }
        ArchiveWindow.Job Fake(string error = null, bool stays = false) => new ArchiveWindow.Job { Title = "Extracting", File = "made up.zip", Stays = stays, Run = (at, pw) => new ArchiveWindow.Outcome { Error = error, Done = "Extracted." } };
        using (var w = Done(Fake()))
        {
            Check(w.ClosesInForTest > 0, "close when done: a finished one counts down");
            w.CountForTest(10000, true);
            Check(w.Visible && w.ClosesInForTest > 0, "close when done: the time stops while the mouse is on it");
            w.CountForTest(10000, false);
            Check(!w.Visible, "close when done: then it closes");
        }
        using (var w = Done(Fake("It looks broken."))) Check(w.ClosesInForTest == 0, "close when done: never after an error");
        using (var w = Done(Fake(stays: true))) Check(w.ClosesInForTest == 0, "close when done: never after a check");
        st.ArchiveClose = false; st.Save();
        Check(!Settings.Load().ArchiveClose, "close when done: the switch is saved");
        using (var w = Done(Fake())) Check(w.ClosesInForTest == 0, "close when done: off means it stays");
        Paths.DataDir = was;
    }

    static void Groups331()
    {
        var b = new GroupBox("groups331", false);
        try
        {
            string ex = Path.Combine(b.Dir, "examples");
            var files = new[] { "Comparative_AI_Report_Final", "Comparative_AI_Summary", "Comparative_AI_Draft", "Comparative_AI_Notes", "Generative_Art_Activities", "Generative_Art_Plan", "Comparative_AI_Outline", "Generative_Art_Review" }
                .Select(n => Put(ex, n + ".txt", "these images and pictures were made by models")).ToList();
            files.Add(Put(ex, "Shopping list.txt", "images of milk and bread"));
            var p = b.E.Propose(files, CancellationToken.None);
            string signs = string.Join(", ", p.Group.Signs.Select(x => x.Kind + ":" + x.Text));
            Check(!p.Group.Signs.Any(x => x.Text == "images" || x.Text == "pictures"), "new group: a type's name is no sign", signs);
            Check(p.Group.Name == "Comparative AI", "new group: the word in the names, with its capitals", p.Group.Name + " | " + signs);
            Check(b.E.Catches(p.Group, files) >= 5, "new group: says how many of the picked files it catches", b.E.Catches(p.Group, files).ToString());
            Check(b.E.GroupFolderProblem(b.St.TargetDir(Kind.Images)) != null && b.E.GroupFolderFor(new Group { Name = "Images" }) == "", "new group: a type's folder is refused and never suggested");
            var none = b.E.Propose(new[] { Put(ex, "Image 1.txt", "a"), Put(ex, "Image 22.txt", "b") }, CancellationToken.None);
            Check(none.Group.Name == "", "new group: no good guess means an empty name", none.Group.Name);
        }
        finally { b.Away(); }
    }

    static void Setup331()
    {
        string dir = SetupHome("s331", out _);
        using (var w = SetupOpen(dir, FakeDoors()))
        {
            w.SetupStepForTest(1); Pump(150);
            var types = AllControls(w.SetupBodyForTest).OfType<Pills>().First();
            int On() => Enumerable.Range(0, types.Items.Length).Count(i => types[i]);
            var main = SetupSwitch(w, 0); int shown = On();
            main.FlipForTest(); Pump(80);
            Check(On() == shown && shown > 1, "setup: with sorting off the types still show as they are", On() + " of " + shown);
            types.Flip(0); Pump(80);
            Check(On() == shown - 1, "setup: changing one type leaves the others", On().ToString());
        }
        using (var setup = new SetupLines(1f)) Check(setup.Height == 51 * setup.Items.Count + 12 && setup.Side == 12, "setup: the lines' glass has room round them", setup.Height + " " + setup.Side);
        var st = new Settings();
        Check(EnginePacks.OcrEnglish.Needs == "ocr" && EnginePacks.Pinned(EnginePacks.OcrEnglish), "ocr: English is pinned like the other languages");
    }
}
