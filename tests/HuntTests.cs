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
            // the Gallery and every list take their previews from the same place, so a picture with no ending shows everywhere
            string bare = Path.Combine(box, "HZOJvdqWAAENWyX");
            using (var real = new System.Drawing.Bitmap(40, 20)) real.Save(bare, System.Drawing.Imaging.ImageFormat.Png);
            Check(RowThumbs.KindOf(bare) == "picture", "previews: a picture with no ending is seen as a picture by its bytes");
            using (var any = RowThumbs.LoadAny(bare, 120)) Check(any != null && any.Width == 40 && any.Height == 20, "previews: the shared source gives the whole picture (not cropped) for the Gallery");
            Check(RowThumbs.LoadAny(Path.Combine(box, "missing.png"), 120) == null, "previews: a missing file gives no preview, not an error");
            // an Arabic name in the Latin-only font is measured whole, not already cut
            using (var serif = Theme.UiSemi(11.5f))
            {
                string arabic = "\u0635\u0648\u0631\u0629 \u062A\u062C\u0631\u064A\u0628\u064A\u0629.png";
                int whole = System.Windows.Forms.TextRenderer.MeasureText(arabic, serif, System.Drawing.Size.Empty, System.Windows.Forms.TextFormatFlags.SingleLine | System.Windows.Forms.TextFormatFlags.NoPadding).Width;
                int room = GlassPen.GdiSize(arabic, serif, Ux.L).Width;
                Check(room > whole * 3 / 4 && Ux.Wide(arabic, serif, Ux.L) > whole * 3 / 4, "text: an Arabic name keeps its full width", room + " of " + whole);
            }
            // many PCs have nothing that previews a PDF for Windows: the first page is drawn anyway
            using (var page = RowThumbs.LoadAny(MakePdf(Path.Combine(box, "paper.pdf"), 1), 160)) Check(page != null && page.Height > page.Width, "previews: a PDF shows its first page");
        }
        finally { RowThumbs.InlineForTest = false; RowThumbs.ClearForTest(); }

        // ---- opt-in stays off
        Check(new Settings().DlMinFreeMB == 0, "low disk pause: off until switched on");

        // ---- the Quick Download window never opens cut off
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
        // ---- it opens in the corner picked in Settings, on the screen Refill's window was last on
        var wa1 = new System.Drawing.Rectangle(0, 0, 1920, 1040);
        Check(QuickDl.CornerSpot(wa1, size, "bottom-right", 14, 0) == new System.Drawing.Point(1920 - 460 - 14, 1040 - 396 - 14), "quick window corner: bottom right by default");
        Check(QuickDl.CornerSpot(wa1, size, "top-left", 14, 0) == new System.Drawing.Point(14, 14), "quick window corner: top left");
        Check(QuickDl.CornerSpot(wa1, size, "top-right", 14, 24) == new System.Drawing.Point(1920 - 460 - 38, 38), "quick window corner: a second window steps in from the corner");
        Check(QuickDl.CornerSpot(new System.Drawing.Rectangle(-1920, 0, 1920, 1040), size, "bottom-left", 14, 0) == new System.Drawing.Point(-1906, 1040 - 410), "quick window corner: on a screen left of the main one");
        var scr = new List<(System.Drawing.Rectangle, System.Drawing.Rectangle)> { (new System.Drawing.Rectangle(0, 0, 1920, 1080), wa1), (new System.Drawing.Rectangle(1920, 0, 2560, 1440), new System.Drawing.Rectangle(1920, 0, 2560, 1400)) };
        Check(QuickDl.HomeArea("", scr, wa1) == wa1, "quick window screen: the main screen until Refill's window was seen");
        Check(QuickDl.HomeArea("3000,700", scr, wa1) == new System.Drawing.Rectangle(1920, 0, 2560, 1400), "quick window screen: the screen Refill was last on");
        Check(QuickDl.HomeArea("9000,700", scr, wa1) == new System.Drawing.Rectangle(1920, 0, 2560, 1400), "quick window screen: that screen unplugged, the nearest one");
        Check(QuickDl.HomeArea("junk", scr, wa1) == wa1 && QuickDl.HomeArea("5,5", null, wa1) == wa1, "quick window screen: a broken value means the main screen");
        // by the screen's name first: the main window counts real pixels, the watcher scaled ones, so a point can mislead
        var named = new List<(System.Drawing.Rectangle, System.Drawing.Rectangle, string)> { (new System.Drawing.Rectangle(0, 0, 1920, 1080), wa1, @"\\.\DISPLAY1"), (new System.Drawing.Rectangle(1920, 0, 2560, 1440), new System.Drawing.Rectangle(1920, 0, 2560, 1400), @"\\.\DISPLAY2") };
        Check(QuickDl.HomeArea(@"\\.\DISPLAY2", "100,100", named, wa1) == new System.Drawing.Rectangle(1920, 0, 2560, 1400), "quick window screen: the screen's name wins over a point in other pixels");
        Check(QuickDl.HomeArea(@"\\.\DISPLAY9", "3000,700", named, wa1) == new System.Drawing.Rectangle(1920, 0, 2560, 1400), "quick window screen: a name that's gone falls back to the point");
        Check(QuickDl.CleanScreenName(@"\\.\DISPLAY3") == @"\\.\DISPLAY3" && QuickDl.CleanScreenName("DISPLAY3") == "" && QuickDl.CleanScreenName("\\\\.\\A\nB") == "", "quick window screen: only real screen names are kept");
        string qf = Path.Combine(box, "quickcorner.ini");
        Check(new Settings().DlQuickCorner == "bottom-right" && new Settings().MainScreenAt == "", "quick window corner: bottom right, no screen noted, by default");
        new Settings { DlQuickCorner = "top-left", MainScreenAt = "-1200,340", MainScreenName = @"\\.\DISPLAY2" }.Save(qf);
        var back = Settings.Load(qf);
        Check(back.DlQuickCorner == "top-left" && back.MainScreenAt == "-1200,340" && back.MainScreenName == @"\\.\DISPLAY2", "quick window corner and Refill's screen: saved and read back", back.DlQuickCorner + " " + back.MainScreenAt);
        File.WriteAllText(qf, "dlquickcorner=middle\nmainscreen=junk\n");
        back = Settings.Load(qf);
        Check(back.DlQuickCorner == "bottom-right" && back.MainScreenAt == "", "quick window corner: broken values fall back", back.DlQuickCorner + " " + back.MainScreenAt);
        // small print reads in every theme: text and notes reach 4.5:1 (WCAG AA) on the page and on a card. Times, sizes and
        // errors use DrinkUIKit's Dim and Red exactly, which sit between 3.1 and 4.5 on some surfaces (the kit's own values);
        // they must stay at 3:1 or better
        double Need(string what) => what == "times and sizes" || what == "errors" || what == "times" ? 3.0 : 4.5;
        double Lum(System.Drawing.Color c) { double F(int v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); } return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B); }
        double Ratio(System.Drawing.Color a, System.Drawing.Color b) { double x = Lum(a), y = Lum(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
        foreach (var pal in new[] { Palette.Dark, Palette.Oled })
        {
            var low = new List<string>();
            foreach (var fg in new[] { ("text", pal.Text), ("notes", pal.Sub), ("times and sizes", pal.Dim), ("errors", pal.Red) })
                foreach (var bg in new[] { ("page", pal.Bg), ("card", pal.Card) })
                    if (Ratio(fg.Item2, bg.Item2) < Need(fg.Item1)) low.Add(fg.Item1 + " on " + bg.Item1 + " " + Ratio(fg.Item2, bg.Item2).ToString("0.00"));
            Check(low.Count == 0, "contrast: " + pal.Mode + ": small print reaches 4.5 to 1 (Dim and Red: the kit's 3 to 1)", string.Join(", ", low));
        }
        ExplorerHunt();
        SettingsLayoutHunt();
        MonitorHunt();
    }

    // moving between screens with different scales: the window is built once for the new screen, at the size Windows
    // asks for, with nothing cut off, and back again
    static void MonitorHunt()
    {
        Check(MainWindow.MonitorFactor(144, 96f) == 1.5f && MainWindow.MonitorFactor(96, 144f) == 96f / 144f, "screens: the new scale against the text scale");
        Check(MainWindow.MonitorFactor(0, 96f) == 1f && MainWindow.MonitorFactor(120, 0f) == 1f, "screens: Windows can't say: no change");
        Check(MainWindow.MonitorFactor(9999, 96f) == 4f && MainWindow.MonitorFactor(1, 96f) == 0.5f, "screens: a silly value is kept in bounds");
        string r = Path.Combine(Path.GetTempPath(), "refill-hunt-dpi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(r);
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        using (var w = new MainWindow(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true, DownloadsForTest = true })
        {
            w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new System.Drawing.Point(0, 0); w.Show();
            w.ShowPageForTest(9);
            float s0 = w.ScaleForTest; var b0 = w.Bounds;
            foreach (var step in new[] { (144, 1.5f), (120, 1.25f), (96, 1f), (144, 1.5f), (96, 1f) })
            {
                var want = new System.Drawing.Rectangle(b0.X, b0.Y, (int)(b0.Width * step.Item2), (int)(b0.Height * step.Item2));
                w.DpiChangedForTest(step.Item1, want);
                for (int i = 0; i < 5; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                string at = step.Item1 * 100 / 96 + "% screen";
                Check(Math.Abs(w.ScaleForTest - s0 * step.Item2) < 0.01f, "screens: " + at + ": built at the screen's scale", w.ScaleForTest.ToString());
                Check(w.Bounds.Size == want.Size, "screens: " + at + ": the size Windows asked for", w.Bounds + " want " + want);
                var wide = new List<string>();
                foreach (var key in SettingsKeys)
                {
                    w.SelectSectionForTest(key);
                    for (int i = 0; i < 3; i++) System.Windows.Forms.Application.DoEvents();
                    var p = w.SettingsScrollForTest;
                    int room = MainWindow.PageRoom(p);
                    wide.AddRange(p.Controls.Cast<System.Windows.Forms.Control>().Where(c => c.Visible && c.Right > room).Select(c => key + ": " + c.GetType().Name + " " + c.Bounds));
                }
                Check(wide.Count == 0 && w.PageForTest(9).Visible, "screens: " + at + ": Settings still on show, nothing sticks out", string.Join("; ", wide.Take(3)));
            }
            // the Gallery's chips keep their fonts on a plain refresh: a new font each time leaked a GDI handle per chip
            w.GalleryFilterForTest("images");
            var f1 = w.ChipFontsForTest;
            for (int i = 0; i < 5; i++) w.GalleryFilterForTest("images");
            var f2 = w.ChipFontsForTest;
            Check(f1.Length > 0 && f1.Zip(f2, (a, b) => ReferenceEquals(a, b)).All(x => x), "gallery chips: the same fonts after five refreshes");
            w.GalleryFilterForTest("videos");
            var f3 = w.ChipFontsForTest;
            int swapped = f1.Zip(f3, (a, b) => ReferenceEquals(a, b)).Count(x => !x);
            Check(swapped == 2, "gallery chips: picking another chip only swaps the two that changed", swapped.ToString());
            w.SetZoom(125);
            w.DpiChangedForTest(144, null);
            // a screen too small for 125% at this scale steps the zoom down to what fits (GitHub's 1080p runner: 115%)
            float big = w.ScaleForTest;
            var work = System.Windows.Forms.Screen.FromControl(w).WorkingArea;
            bool fits = 562 * s0 * 1.5f * 1.25f + 40 <= work.Height && 780 * s0 * 1.5f * 1.25f + 20 <= work.Width;
            Check(Math.Abs(big - s0 * 1.5f * w.ZoomPercent / 100f) < 0.01f && (fits ? w.ZoomPercent == 125 : w.ZoomPercent >= 100 && w.ZoomPercent <= 125),
                "screens: the zoom picked in Settings stays on top of the screen's scale", big + " at " + w.ZoomPercent + "%");
            w.DpiChangedForTest(144, null);
            Check(Math.Abs(w.ScaleForTest - big) < 0.01f, "screens: the same scale again changes nothing", w.ScaleForTest.ToString());
            // a much denser screen: a zoom that no longer fits steps down, so the window never ends up bigger than the screen
            w.DpiChangedForTest(96, null);
            w.SetZoom(150);
            w.DpiChangedForTest(192, null);
            var wa = System.Windows.Forms.Screen.FromControl(w).WorkingArea;
            Check(w.ZoomPercent < 150 && w.MinimumSize.Width <= wa.Width && w.MinimumSize.Height <= wa.Height, "screens: a zoom too big for the new screen steps down", w.ZoomPercent + "% min " + w.MinimumSize + " on " + wa);
            w.DpiChangedForTest(96, null);
            w.SetZoom(100);
        }
        try { Directory.Delete(r, true); } catch { }
    }

    // Settings: one column of same-width cards, centred, nothing cut off, and never a sideways scroll bar, at every zoom
    static void SettingsLayoutHunt()
    {
        string r = Path.Combine(Path.GetTempPath(), "refill-hunt-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(r);
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        using (var w = new MainWindow(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true, DownloadsForTest = true })
        {
            w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new System.Drawing.Point(0, 0); w.Show();
            foreach (int z in new[] { 100, 80, 90, 110, 125, 150 })
            {
                w.SetZoom(z);
                foreach (var cw in new[] { 0, 600 })
                {
                    if (cw > 0) w.ClientSize = new System.Drawing.Size(w.ClientSize.Width + cw, w.ClientSize.Height);
                    w.ShowPageForTest(9);
                    for (int i = 0; i < 5; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                    foreach (var key in SettingsKeys)
                    {
                        w.SelectSectionForTest(key);
                        for (int i = 0; i < 3; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                        var p = w.SettingsScrollForTest;
                        int room = MainWindow.PageRoom(p);
                        var wide = p.Controls.Cast<System.Windows.Forms.Control>().Where(c => c.Visible && c.Right > room).Select(c => c.GetType().Name + " " + c.Text + " " + c.Bounds).ToList();
                        Check(wide.Count == 0, "settings (" + key + ") at " + z + "%" + (cw > 0 ? ", wide window" : "") + ": nothing sticks out sideways", string.Join("; ", wide.Take(3)) + " client " + p.ClientSize.Width);
                        var cut = p.Controls.OfType<System.Windows.Forms.Label>().Where(l => l.Visible && l.TextAlign == System.Drawing.ContentAlignment.TopLeft && l.Text.Length > 0 && l.Text != "Settings" && l.Width > 0
                            && System.Windows.Forms.TextRenderer.MeasureText(l.Text, l.Font, new System.Drawing.Size(l.Width, int.MaxValue), System.Windows.Forms.TextFormatFlags.WordBreak | System.Windows.Forms.TextFormatFlags.TextBoxControl).Height > l.Height + 1).Select(l => l.Text).ToList();
                        Check(cut.Count == 0, "settings (" + key + ") at " + z + "%" + (cw > 0 ? ", wide window" : "") + ": every sentence fits, none cut off", string.Join(" | ", cut.Take(2)));
                    }
                    var col = w.SettingsColumnForTest; var c0 = w.ContentForTest;
                    Check(Math.Abs((col.Left - c0.Left) - (c0.Right - col.Right)) <= System.Windows.Forms.SystemInformation.VerticalScrollBarWidth + 2 || col.Width >= c0.Width, "settings at " + z + "%" + (cw > 0 ? ", wide window" : "") + ": the column is centred", col + " in " + c0);
                    if (cw > 0) w.ClientSize = new System.Drawing.Size(w.ClientSize.Width - cw, w.ClientSize.Height);
                }
                // every other page at its smallest: buttons, pickers and boxes never run into each other or off the page
                var keep = w.ClientSize;
                w.ClientSize = new System.Drawing.Size(1, 1);
                for (int pg = 0; pg < 9; pg++)
                {
                    w.ShowPageForTest(pg);
                    for (int i = 0; i < 3; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                    var p = w.PageForTest(pg);
                    var bits = p.Controls.Cast<System.Windows.Forms.Control>().Where(c => c.Visible && (c is FlatBtn || c is Segmented || c is DarkBox)).ToList();
                    var hits = new List<string>();
                    for (int a = 0; a < bits.Count; a++)
                        for (int b = a + 1; b < bits.Count; b++)
                            if (bits[a].Bounds.IntersectsWith(bits[b].Bounds)) hits.Add("'" + bits[a].Text + "' " + bits[a].Bounds + " and '" + bits[b].Text + "' " + bits[b].Bounds);
                    hits.AddRange(bits.Where(c => c.Left < 0 || c.Right > p.ClientSize.Width).Select(c => "'" + c.Text + "' off the page " + c.Bounds));
                    Check(hits.Count == 0, "page " + pg + " at " + z + "%, smallest window: nothing runs into anything", string.Join("; ", hits.Take(2)) + " page " + p.ClientSize.Width);
                }
                w.ClientSize = keep;
            }
            w.SetZoom(100);
        }
        try { Directory.Delete(r, true); } catch { }
    }

    // ---- Explorer opened after a browser download: a "Downloaded" or "Moved" popup (always on top, same corner) sat over the
    // Quick Download window, so its Show button took the click meant for the Download button
    static void ExplorerHunt()
    {
        var work = new System.Drawing.Rectangle(0, 0, 1920, 1040);
        var quickWin = new System.Drawing.Rectangle(work.Right - 460 - 14, work.Bottom - 396 - 14, 460, 396);   // ShowNearCorner at 100%
        var downloadBtn = new System.Drawing.Rectangle(quickWin.X + 320, quickWin.Y + 344, 120, 32);
        var popSize = new System.Drawing.Size(480, 82);
        var showBtnAt = new System.Func<System.Drawing.Point, System.Drawing.Rectangle>(p => new System.Drawing.Rectangle(p.X + 480 - 14 - 64, p.Y + 30, 64, 30));
        var corner = PopupHost.Place(popSize, work, new List<System.Drawing.Rectangle>(), 14, 12);
        Check(corner.HasValue && showBtnAt(corner.Value).IntersectsWith(downloadBtn), "explorer: (the cause) at the corner a popup's Show button sits on the Quick window's Download button");
        var moved = PopupHost.Place(popSize, work, new List<System.Drawing.Rectangle> { quickWin }, 14, 12);
        Check(moved.HasValue && !new System.Drawing.Rectangle(moved.Value, popSize).IntersectsWith(quickWin) && moved.Value.Y + popSize.Height <= quickWin.Top,
            "explorer: with a Quick Download window there, the popup goes just above it", moved?.ToString());
        var both = new List<System.Drawing.Rectangle> { quickWin, new System.Drawing.Rectangle(quickWin.X - 30, quickWin.Y - 450, 460, 396) };
        var p2 = PopupHost.Place(popSize, work, both, 14, 12);
        Check(p2.HasValue && both.All(b => !b.IntersectsWith(new System.Drawing.Rectangle(p2.Value, popSize))) && work.Contains(new System.Drawing.Rectangle(p2.Value, popSize)),
            "explorer: two Quick windows stacked: the popup still covers neither and stays on screen", p2?.ToString());
        Check(PopupHost.Place(popSize, new System.Drawing.Rectangle(0, 0, 500, 420), new List<System.Drawing.Rectangle> { new System.Drawing.Rectangle(0, 0, 500, 420) }, 14, 12) == null,
            "explorer: no room at all: the popup waits instead of covering the window");

        var host = new PopupHost();
        bool shown = false;
        var it = new PopupItem { Title = "Downloaded cat.jpg", Sub = "120 KB" };
        it.Buttons.Add(("Open", true, () => null));
        it.Buttons.Add(("Show", false, () => { shown = true; return null; }));
        var pop = new Popup(it, host);
        try
        {
            var screen = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            var q = new System.Drawing.Rectangle(screen.Right - pop.Width - 40, screen.Bottom - pop.Height - 200, pop.Width + 26, pop.Height + 186);
            if (q.Top - pop.Height - 30 > screen.Top)
            {
                bool ok = pop.ShowClear(new List<System.Drawing.Rectangle> { q });
                Check(ok && !pop.Bounds.IntersectsWith(q), "explorer: a popup that arrives while the Quick window is open shows clear of it", pop.Bounds + " vs " + q);
                pop.Hide();
                pop.ShowClear(null);
                pop.ArmNowForTest();
                pop.Dodge(new List<System.Drawing.Rectangle> { pop.Bounds });
                Check(!pop.Armed, "explorer: a popup that just moved ignores the click aimed at what was under it");
            }
            pop.PressForTest(1);
            Check(!shown, "explorer: a click in the first moment after a popup appears doesn't press Show (no Explorer)");
            pop.ArmNowForTest();
            pop.PressForTest(1);
            Check(shown, "explorer: Show in folder still works when he clicks it");
        }
        finally { if (!pop.IsDisposed) pop.Close(); host.Dispose(); }

        // the Downloads page refreshes under the mouse: a press that began on one row's button and ends on another's acts on neither
        var list = new RowList(1f) { Size = new System.Drawing.Size(900, 600) };
        try
        {
            var acted = new List<string>();
            list.Act += (r, a) => acted.Add(r.Key + ":" + a);
            RowItem Row(string k) => new RowItem { Title = k + ".jpg", Key = k, Compact = true, Buttons = new List<(string act, string glyph, string tip)> { ("copy", Glyphs.Folder, "Copy"), ("show", Glyphs.Show, "Show in folder"), ("open", Glyphs.Open, "Open") } };
            var a1 = Row("a"); var b1 = Row("b");
            list.SetRows(new List<RowItem> { a1, b1 });
            var showA = list.BtnRectForTest(a1, "show");
            var mid = new System.Drawing.Point(showA.X + showA.Width / 2, showA.Y + showA.Height / 2);
            list.PressForTest(mid, mid);
            Check(acted.Count == 1 && acted[0] == "a:show", "explorer: Show in folder on a row still works when clicked", string.Join(",", acted));
            acted.Clear();
            list.ReleaseOnlyForTest(mid);
            Check(acted.Count == 0, "explorer: a stray release (the press was in another window) presses no row button", string.Join(",", acted));
            // pressed on the row's text, a new download joins the top, released where Show in folder now is
            var a2 = Row("a"); var b2 = Row("b"); var n2 = Row("new");
            var row0 = list.RectForTest(0);
            var onText = new System.Drawing.Point(row0.X + 60, row0.Y + row0.Height / 2);
            list.SetRows(new List<RowItem> { a1, b1 });
            list.PressForTest(onText, onText);   // a plain click selects, acts on nothing
            Check(acted.Count == 0, "explorer: a click on a row's name opens nothing", string.Join(",", acted));
            var showNow = list.BtnRectForTest(a1, "show");
            var at = new System.Drawing.Point(showNow.X + showNow.Width / 2, showNow.Y + showNow.Height / 2);
            list.PressDownForTest(at);
            list.SetRows(new List<RowItem> { n2, a2, b2 });   // the refresh: the row under the mouse is now another one
            list.ReleaseOnlyForTest(at);
            Check(acted.Count == 0, "explorer: the list moved under the mouse: the release on another row's Show in folder does nothing", string.Join(",", acted));
        }
        finally { list.Dispose(); }
    }
}
