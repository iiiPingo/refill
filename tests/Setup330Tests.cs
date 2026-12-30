using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Refill;

// 3.3.0, underneath Setup: nothing happens before Finish, Finish does it all once, and running it again changes only what was touched.
// Made-up folders; the real Downloads and the registry are never looked at.
static partial class Test
{
    static void Setup330()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        string was = Paths.DataDir;
        try { SetupFresh(); SetupAgain(); SetupTrouble(); SetupBefore(); SetupWindow(); }
        finally { Paths.DataDir = was; }
    }

    sealed class DoorLog { public readonly List<string> Did = new List<string>(); public Setup.Doors Doors; }
    static DoorLog FakeDoors()
    {
        var l = new DoorLog();
        l.Doors = new Setup.Doors
        {
            Startup = on => l.Did.Add("startup " + on), Explorer = on => l.Did.Add("explorer " + on),
            Claude = on => { l.Did.Add("claude " + on); return "Open Claude once and sign in, then try again."; },
            Archives = (on, d) => { l.Did.Add("archives " + on); d.AskWindows = true; return null; },
            Torrents = (on, d) => { l.Did.Add("torrents " + on); d.AskWindows = true; return null; },
            OpenWindowsPage = () => l.Did.Add("page"), Watch = () => l.Did.Add("watch"),
        };
        return l;
    }

    // a data folder with no files folder yet, watching only a made-up folder
    static string SetupHome(string name, out string dl)
    {
        string dir = Path.Combine(root, "setup330-" + name); dl = Path.Combine(dir, "Dl"); Directory.CreateDirectory(dl);
        Paths.FilesForTest = Path.Combine(dir, "Refill");   // (stays set: no later test may fall back to the real one)
        Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        var st = new Settings { WatchDownloads = false }; st.Watch.Add(dl); st.Save();
        return dir;
    }

    static void SetupFresh()
    {
        string bare = Path.Combine(root, "setup330-bare", "data"); Paths.DataDir = bare;
        var none = new SetupChoices(Path.Combine(root, "setup330-bare", "Refill"));
        none.St.Theme = "oled";
        Check(!Directory.Exists(Path.GetDirectoryName(bare)), "closed halfway: no folder and no file is left behind");
        // the watcher saves its pairing code while Setup is open
        Settings.Change(x => { x.DlToken = "made-up"; return true; });
        none.St.WatchDownloads = false;
        Check(Setup.Finish(none, new Snapshot(), out _, FakeDoors().Doors) == null && Settings.Load().DlToken == "made-up" && Settings.Load().Theme == "oled", "what another Refill saved meanwhile is kept");

        string dir = SetupHome("fresh", out string dl), files = Path.Combine(dir, "Refill");
        string early = Put(dl, "early.png", "x"), ini = File.ReadAllText(Paths.SettingsFile);
        var c = new SetupChoices(files); var log = FakeDoors();
        Check(Setup.Waiting(Settings.Load()) && c.St.FilesRoot == files, "a fresh install waits, with the usual folder suggested");
        c.St.WaitMinutes = 10; c.St.Cv.On = c.St.Cv.Explorer = true; c.Archives = true; c.Torrents = true; c.Claude = true;
        string late = Put(dl, "came during setup.png", "y");
        Check(!Directory.Exists(files) && File.ReadAllText(Paths.SettingsFile) == ini && !File.Exists(Paths.SnapshotFile), "nothing changes before Finish");
        var snap = new Snapshot();
        string err = Setup.Finish(c, snap, out var notes, log.Doors);
        var got = Settings.Load();
        Check(err == null && Directory.Exists(files) && !Setup.Waiting(got) && got.WaitMinutes == 10 && got.Cv.On && got.Cv.Explorer, "Finish makes the folder and saves the choices", err ?? "");
        Check(got.NewsSeen == Application.ProductVersion, "Finish: nothing is new to a new user");
        var read = new Snapshot();
        Check(read.IsOld(new FileInfo(early)) && read.IsOld(new FileInfo(late)), "Finish: what is in Downloads stays, also what came in during Setup");
        Check(!read.IsOld(new FileInfo(Put(dl, "after.png", "z"))), "Finish: what comes after it is new");
        string did = string.Join(", ", log.Did);
        Check(did == "startup True, explorer True, archives True, torrents True, claude True, page, watch", "Finish: Windows' things once, its page opened once, the watcher last", did);
        Check(notes.Count == 1 && notes[0].StartsWith("Claude: "), "Finish: an extra that didn't work is told, the rest is in place", string.Join("|", notes));

        // settings.ini thrown away, the old list of files still there: the files since then stay too
        dir = SetupHome("stale", out dl);
        new Snapshot().Take(dl); string since = Put(dl, "since.png", "x");
        Setup.Finish(new SetupChoices(Path.Combine(dir, "Refill")), new Snapshot(), out _, FakeDoors().Doors);
        Check(new Snapshot().IsOld(new FileInfo(since)), "an older install's list is taken again");
    }

    static void SetupAgain()
    {
        string dir = SetupHome("again", out string dl);
        var mine = Settings.Load(); mine.FilesRoot = Path.Combine(dir, "Mine"); mine.StartWithWindows = false; mine.NewsSeen = "3.1.0"; mine.Accent = "#5AA9FF"; mine.Rules.Add(new Rule { Pattern = "*_a*", Kind = Kind.Images }); mine.Save();
        new Snapshot().Take(dl); string fresh = Put(dl, "new.png", "x");
        string ini = File.ReadAllText(Paths.SettingsFile); var log = FakeDoors();
        Check(!Setup.Waiting(Settings.Load()), "someone with a files folder never waits for Setup");
        Setup.Finish(new SetupChoices(Path.Combine(dir, "Other")), new Snapshot(), out _, log.Doors);
        Check(File.ReadAllText(Paths.SettingsFile) == ini, "run again with nothing touched: settings.ini is the same");
        Check(string.Join(",", log.Did) == "watch" && !Directory.Exists(Path.Combine(dir, "Other")), "and nothing in Windows is touched", string.Join(",", log.Did));
        Check(!new Snapshot().IsOld(new FileInfo(fresh)), "and a download waiting to be sorted still is");

        var c = new SetupChoices(); c.St.StartWithWindows = true; log = FakeDoors();
        Settings.Change(x => { x.Accent = "#FF0000"; return true; });
        Setup.Finish(c, new Snapshot(), out _, log.Doors);
        var got = Settings.Load();
        Check(got.StartWithWindows && got.Accent == "#FF0000" && got.Rules.Count == 1 && got.NewsSeen == "3.1.0", "run again: only the change is saved, over what the file says now");
        Check(string.Join(",", log.Did) == "startup True,watch", "run again: only the switches he touched", string.Join(",", log.Did));
    }

    static void SetupTrouble()
    {
        string dir = SetupHome("trouble", out _), file = Put(dir, "a file", "x"), ini = File.ReadAllText(Paths.SettingsFile);
        var log = FakeDoors();
        string err = Setup.Finish(new SetupChoices(Path.Combine(file, "Refill")), new Snapshot(), out _, log.Doors);
        Check(!string.IsNullOrEmpty(err) && log.Did.Count == 0 && File.ReadAllText(Paths.SettingsFile) == ini && Setup.Waiting(Settings.Load()), "a folder that can't be made: said, and nothing else is done", err ?? "no error");

        // a backup from another PC: Start with Windows as it says, not as this PC has it now
        var st = new Settings { FilesRoot = dir }; st.Cv.On = st.Cv.Explorer = true; log = FakeDoors();
        Setup.AfterRestore(st, log.Doors);
        Check(log.Did.Contains("startup True") && (Paths.Trial || log.Did.Contains("explorer True")), "a restored backup puts its Windows entries back", string.Join(",", log.Did));
        log = FakeDoors(); Setup.AfterRestore(new Settings(), log.Doors);
        Check(log.Did.Count == 0, "a backup made before Setup still waits for it");
    }

    static void SetupBefore()
    {
        string dir = SetupHome("before", out string dl);
        var st = Settings.Load();
        Check(!Setup.TellOnce(st, true) && Setup.TellOnce(st, false) && !Setup.TellOnce(st, false), "the watcher says once that Refill is ready to set up, and not while its window is open");
        Check(!Setup.TellOnce(new Settings { FilesRoot = dir }, false), "and never to someone who is set up");
        st.DlFolder = dl;
        Check(Paths.Under(st.GalleryDir, dl), "pictures downloaded before Setup go into the download folder", st.GalleryDir);
        st.FilesRoot = dir;
        Check(Paths.Under(st.GalleryDir, Path.Combine(dir, "Images")), "after it into Images", st.GalleryDir);
        st.FilesRoot = "";
        string f = Put(dl, "photo.png", "x"); File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddHours(-2));
        var e = new Engine(st, new History(Path.Combine(dir, "h.log")), new Snapshot());
        e.SortPass(new List<(string, string)> { (f, "x") }, () => true);
        Check(File.Exists(f) && Directory.GetFileSystemEntries(dl).Length == 1, "nothing is sorted before Setup");
    }

    // the window itself: "Convert with Refill" before Setup waits, then opens
    static void SetupWindow()
    {
        string dir = SetupHome("window", out string dl), pic = Path.Combine(dir, "convert me.png"), files = Path.Combine(dir, "Refill");
        using (var b = new Bitmap(20, 20)) b.Save(pic, System.Drawing.Imaging.ImageFormat.Png);
        OsuAway(dir);
        ConvertInbox.Add(new[] { pic });
        var st = Settings.Load(); var snap = new Snapshot();
        using (var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), snap) { forTest = true, Text = "TEST", ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) })
        {
            w.Show(); w.ClientSize = new Size(1100, 720); Pump(200);
            Check(w.ConvertJobsForTest.Count == 0 && File.ReadAllText(ConvertInbox.File).Contains("convert me") && !Settings.Load().Cv.On, "a file sent to the converter waits for Setup");
            w.SetupStepForTest(SetupRun.Ready); w.SetupForTest.C.St.FilesRoot = files; SetupPress(w, "Finish"); Pump(200);
            Check(st.FilesRoot == files && Settings.Load().FilesRoot == files && Directory.Exists(files), "the window goes on with the saved settings");
            Check(w.ConvertJobsForTest.Any(j => j.Src == pic) && Settings.Load().Cv.On, "and the file is in the converter's list", w.ConvertJobsForTest.Count + " " + Settings.Load().Cv.On + " " + st.Cv.On + " " + File.Exists(ConvertInbox.File));
            w.Close();
        }
        Check(Settings.Load().FilesRoot == files, "closing the window keeps them");
    }
}
