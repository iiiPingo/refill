using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Refill;

// The bug hunt: one check for each fix that can run away from Windows. Everything stays in the temp folder.
static partial class Test
{
    static void HuntTests()
    {
        string box = Path.Combine(root, "hunt");
        Directory.CreateDirectory(box);

        // ---- torrents: the top folder comes from aria2's real file path, so odd names never break the list
        string where = Path.Combine(box, "dl");
        string first = Path.Combine(where, "Show S01", "ep1.mkv");
        Check(Paths.Same(Downloads.TopPath(where, "Show S01", first), Path.Combine(where, "Show S01")), "torrent: the folder is read from the first file");
        Check(Paths.Same(Downloads.TopPath(where, "Show | \"cut\"", first), Path.Combine(where, "Show S01")), "torrent: a name with | or \" still finds its folder");
        Check(Downloads.TopPath(where, "Bad|Name", "") == "", "torrent: a bad name with no file yet gives no path");
        Check(Paths.Same(Downloads.TopPath(where, "one.iso", Path.Combine(where, "one.iso")), Path.Combine(where, "one.iso")), "torrent: a single file torrent points at the file");

        // ---- aria2 lost track: only the right file counts as finished
        string got = Path.Combine(box, "got.bin");
        File.WriteAllBytes(got, new byte[100]);
        var lost = new DlItem { Path = got, Size = 100, Added = DateTime.UtcNow.AddMinutes(-1) };
        Check(Downloads.LooksFinished(lost), "lost track: the right size, written after it was added, counts");
        Check(!Downloads.LooksFinished(new DlItem { Path = got, Size = 99, Added = lost.Added }), "lost track: another size is not this download");
        Check(!Downloads.LooksFinished(new DlItem { Path = got, Size = 100, Added = DateTime.UtcNow.AddHours(1) }), "lost track: an older file with that name is not this download");
        File.WriteAllText(got + ".aria2", "x");
        Check(!Downloads.LooksFinished(lost), "lost track: a file with its .aria2 beside it is still downloading");
        File.Delete(got + ".aria2");

        // ---- headers and names
        Check(Downloads.OneLine("a\r\nX-Evil: 1") == "aX-Evil: 1", "headers: line breaks are taken out of Referer, Cookie and User-Agent");
        string longName = new string('n', 200) + ".mp4";
        string cut = Downloads.CleanName(longName);
        Check(cut.Length <= 150 && cut.EndsWith(".mp4"), "names: a long name is shortened and keeps its ending", cut.Length.ToString());
        Check(Downloads.SameSite("https://www.example.com/a", "https://img.example.com/b"), "gallery: the page's cookies go to its own site");
        Check(!Downloads.SameSite("https://example.com/a", "https://cdn.other.net/b"), "gallery: the page's cookies never go to another host");

        // ---- the bridge
        Check(LocalApi.LocalHost("127.0.0.1:17345") && LocalApi.LocalHost("localhost") && LocalApi.LocalHost("[::1]:17345"), "bridge: this PC's own names are let in");
        Check(!LocalApi.LocalHost("127.0.0.1.evil.com") && !LocalApi.LocalHost("localhost.evil.com:17345") && !LocalApi.LocalHost(""), "bridge: a name that only starts like this PC is turned away");
        string deep = new string('[', 5000) + new string(']', 5000);
        Check(MiniJson.Parse(deep) == null, "bridge: very deep JSON is turned away, no crash");
        Check(MiniJson.Parse("[[[1]]]") is List<object>, "bridge: normal JSON still reads after a deep one");

        // ---- files written whole, under a lock
        string df = Path.Combine(box, "data.txt");
        DataFile.Write(df, "one");
        DataFile.Write(df, "two");
        Check(File.ReadAllText(df) == "two" && Directory.GetFiles(box, "data.txt*").Length == 1, "saving: the file is replaced whole, no temp left behind");
        DataFile.Change(df, "Local\\Refill.Test.v1", t => null);
        Check(File.ReadAllText(df) == "two", "saving: no change, nothing written");
        DataFile.Change(df, "Local\\Refill.Test.v1", t => t + "+3");
        Check(File.ReadAllText(df) == "two+3", "saving: a change reads the newest text first");

        // ---- rename keeps his choices
        string a = Path.Combine(box, "Clip.mp4"), b = Path.Combine(box, "Holiday clip.mp4");
        DlKeep.Add(a);
        DlKeep.Rekey(a, b);
        Check(DlKeep.Has(b) && !DlKeep.Has(a), "rename: Keep here follows the new name");
        DlSortTo.Set(a, Kind.Videos);
        DlSortTo.Rekey(a, b);
        Check(DlSortTo.For(b) != null && DlSortTo.For(a) == null, "rename: Sort to follows the new name");

        // ---- the sorter waits for browsers that write beside the file
        string ff = Path.Combine(box, "movie.mkv");
        File.WriteAllText(ff, "");
        File.WriteAllText(ff + ".part", "half");
        Check(Engine.HasPartialSibling(ff), "sorter: Firefox's empty placeholder waits while its .part is there");
        File.Delete(ff + ".part");
        Check(!Engine.HasPartialSibling(ff), "sorter: and goes ahead once it's gone");

        // ---- a rename that only changes capitals
        string lower = Path.Combine(box, "report.pdf"), upper = Path.Combine(box, "Report.pdf");
        File.WriteAllText(lower, "r");
        Engine.CaseRename(lower, upper, false);
        Check(File.Exists(upper) && !File.Exists(lower + ".refill-rename"), "capitals: the rename goes through a temp name and lands");

        string hd = Path.Combine(box, "hist");
        var h = new History(Path.Combine(hd, "history.log"));
        string cFrom = Path.Combine(box, "notes.txt"), cTo = Path.Combine(box, "Notes.txt");
        File.WriteAllText(cFrom + ".refill-rename", "n");
        var rec = h.Plan("", Kind.Documents, cFrom, cTo, 1, "rename", null);
        var h2 = new History(Path.Combine(hd, "history.log"));
        h2.Recover();
        Check(File.Exists(cFrom) && !File.Exists(cFrom + ".refill-rename") && h2.Get(rec.Id).State == MoveState.Failed, "crash: a rename stopped half way puts the file back, nothing deleted");

        // ---- temporary downloads: only the file it downloaded
        string tmpFile = Path.Combine(box, "temp.zip");
        File.WriteAllBytes(tmpFile, new byte[10]);
        var st = new Settings();
        var old = new List<DlItem> { new DlItem { State = "done", Temp = true, Path = tmpFile, Size = 999, Finished = DateTime.UtcNow.AddDays(-30) } };
        Check(Cleanup.TempDownloads(st, old, x => x.Path, DateTime.UtcNow).Count == 0, "temporary: another file that took the name later is never offered");
        old[0].Size = 10;
        Check(Cleanup.TempDownloads(st, old, x => x.Path, DateTime.UtcNow).Count == 1, "temporary: the real one still is");

        // ---- previews: a picture that couldn't be read once (still being written, locked) gets another try
        string pic = Path.Combine(box, "busy.png");
        File.WriteAllText(pic, "not a picture yet");
        var stamp = DateTime.UtcNow.AddMinutes(-5);
        File.SetLastWriteTimeUtc(pic, stamp);
        RowThumbs.ClearForTest(); RowThumbs.InlineForTest = true;
        try
        {
            Check(RowThumbs.Get(pic, 32, null) == null, "previews: an unreadable picture shows its type tile");
            using (var real = new System.Drawing.Bitmap(8, 8)) real.Save(pic, System.Drawing.Imaging.ImageFormat.Png);
            File.SetLastWriteTimeUtc(pic, stamp);   // the same file time, as when a lock was the only problem
            Check(RowThumbs.Get(pic, 32, null) == null, "previews: not asked again on every paint");
            RowThumbs.RetryNowForTest();
            var again = RowThumbs.Get(pic, 32, null);
            Check(again != null && again.Width == 32, "previews: the picture shows once it can be read");
        }
        finally { RowThumbs.InlineForTest = false; RowThumbs.ClearForTest(); }

        // ---- opt-in stays off
        Check(new Settings().DlMinFreeMB == 0, "low disk pause: off until switched on");

        // ---- the Quick Download window remembers where it was dragged, and never opens cut off
        var size = new System.Drawing.Size(460, 396);
        var one = new List<System.Drawing.Rectangle> { new System.Drawing.Rectangle(0, 0, 1920, 1040) };
        var two = new List<System.Drawing.Rectangle> { new System.Drawing.Rectangle(0, 0, 1920, 1040), new System.Drawing.Rectangle(1920, 0, 1280, 984) };
        System.Drawing.Point? At(int x, int y, List<System.Drawing.Rectangle> areas) => QuickDl.Placement(new System.Drawing.Rectangle(new System.Drawing.Point(x, y), size), areas);
        Check(At(300, 200, one) == new System.Drawing.Point(300, 200), "quick window spot: fully on screen, it stays put");
        Check(At(1700, 900, one) == new System.Drawing.Point(1920 - 460, 1040 - 396), "quick window spot: cut off at the corner, it moves fully on", At(1700, 900, one).ToString());
        Check(At(-200, -50, one) == new System.Drawing.Point(0, 0), "quick window spot: off the top left, it moves on");
        Check(At(2400, 300, one) == new System.Drawing.Point(1920 - 460, 300), "quick window spot: its screen unplugged, it comes back to the nearest one", At(2400, 300, one).ToString());
        Check(At(2400, 300, two) == new System.Drawing.Point(2400, 300), "quick window spot: on the second screen, it stays there");
        Check(At(1700, 100, two) == new System.Drawing.Point(1700, 100), "quick window spot: across two screens, all showing, it stays put");
        Check(At(1700, 600, two) == new System.Drawing.Point(1920, 984 - 396), "quick window spot: partly in the gap under a shorter screen, it moves onto the screen it's most on", At(1700, 600, two).ToString());
        var left = new List<System.Drawing.Rectangle> { new System.Drawing.Rectangle(-1920, 0, 1920, 1040), new System.Drawing.Rectangle(0, 0, 1920, 1040) };
        Check(At(-1000, 400, left) == new System.Drawing.Point(-1000, 400), "quick window spot: a screen left of the main one (negative x) works");
        Check(At(100, 100, new List<System.Drawing.Rectangle> { new System.Drawing.Rectangle(0, 0, 400, 300) }) == null, "quick window spot: too big for the screen, the usual place is used");
        Check(At(100, 100, new List<System.Drawing.Rectangle>()) == null && QuickDl.Placement(new System.Drawing.Rectangle(0, 0, 10, 10), null) == null, "quick window spot: no screen, the usual place is used");
        Check(QuickDl.ParsePos("-1200,340") == new System.Drawing.Point(-1200, 340) && QuickDl.ParsePos("") == null && QuickDl.ParsePos("1,2,3") == null && QuickDl.ParsePos("x,5") == null && QuickDl.ParsePos("999999,1") == null, "quick window spot: only a real x,y is read");
        Check(QuickDl.FormatPos(new System.Drawing.Point(-5, 7)) == "-5,7", "quick window spot: written as x,y");
        string qf = Path.Combine(box, "quickpos.ini");
        Check(new Settings().DlQuickPos == "", "quick window spot: none until it's dragged");
        new Settings { DlQuickPos = "-1200,340" }.Save(qf);
        Check(Settings.Load(qf).DlQuickPos == "-1200,340", "quick window spot: saved and read back", Settings.Load(qf).DlQuickPos);
        new Settings { DlQuickPos = "junk" }.Save(qf);
        Check(Settings.Load(qf).DlQuickPos == "", "quick window spot: a broken value is dropped");
        File.WriteAllText(qf, "dlquickpos= 15 , 20\n");
        Check(Settings.Load(qf).DlQuickPos == "15,20", "quick window spot: a hand-edited value is tidied", Settings.Load(qf).DlQuickPos);
    }
}
