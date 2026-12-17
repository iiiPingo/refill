using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// The big update (after 2.0.3): the Settings page switch, the unzip switch in the small download window,
// the clipboard catcher, and the downloads history in the Gallery.
static partial class Test
{
    static void BigSettingsTests()
    {
        string dir = Path.Combine(root, "big-settings");
        Directory.CreateDirectory(dir);
        var wst = new Settings { FilesRoot = Path.Combine(root, "Files"), WatchDownloads = false };
        var w = new MainWindow(wst, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
        try
        {
            if (!w.Visible) w.Show();
            const int folders = 2, settings = 9;
            Dictionary<Control, int> firstVisit = null;
            for (int round = 0; round < 2; round++)   // a second visit too
            {
                w.ShowPageForTest(folders);
                Application.DoEvents();
                if (round == 1) { w.ScrollFoldersForTest(); Application.DoEvents(); }
                w.ShowPageForTest(settings);
                Application.DoEvents();
                var shown = w.ShownPagesForTest.ToList();
                var pg = w.PageForTest(settings);
                Check(shown.Count == 1 && shown[0] == pg, "big settings: Folders then Settings leaves only Settings on screen" + (round == 1 ? " (second visit, Folders scrolled)" : ""),
                    string.Join(", ", shown.Select(c => c.GetType().Name + " " + (c.Controls.Count > 0 ? c.Controls[0].Text : ""))));
                Check(!w.PageForTest(folders).Visible, "big settings: the Folders page is hidden" + (round == 1 ? " (second visit)" : ""));
                var sec = w.SettingsScrollForTest;   // 2.2.0: the section that shows (General first)
                var rows = sec.Controls.Cast<Control>().Where(c => c.Visible && c.Width > 1 && c.Height > 1).ToList();
                var flat = sec.Controls.Cast<Control>().Where(c => c.Visible && !(c is Label) && (c.Width <= 0 || c.Height <= 0)).Select(c => c.GetType().Name).ToList();
                Check(rows.Count > 20 && flat.Count == 0, "big settings: every Settings row has a real size" + (round == 1 ? " (second visit)" : ""), rows.Count + " rows; flat: " + string.Join(", ", flat.Take(4)));
                // each row sits where it sat on the first visit (on the page, whatever the scroll), so no card is left empty
                var at = rows.ToDictionary(c => c, c => c.Top - sec.AutoScrollPosition.Y);
                if (round == 0) firstVisit = at;
                var moved = round == 0 ? new List<string>() : at.Where(kv => !firstVisit.TryGetValue(kv.Key, out var y) || y != kv.Value).Select(kv => kv.Key.GetType().Name + " " + kv.Key.Text).ToList();
                Check(moved.Count == 0 && at.Values.Min() >= 0, "big settings: every row is in its own place" + (round == 1 ? " (second visit, page left scrolled)" : ""), string.Join("; ", moved.Take(4)));
                // the first card's rows start below the title, at the top of the page (nothing scrolled away by the switch)
                var first = rows.Where(c => c is Toggle).OrderBy(c => c.Top).FirstOrDefault();
                int y0 = first == null ? -1 : first.Top - sec.AutoScrollPosition.Y;   // where it sits on the page, scrolled or not
                Check(first != null && y0 > 0 && y0 < sec.ClientSize.Height, "big settings: the first switch is in its place on the first card" + (round == 1 ? " (second visit)" : ""), first?.Text + " at " + y0);
                sec.AutoScrollPosition = new Point(0, 600);   // leave it scrolled for the second visit
                Application.DoEvents();
            }
        }
        finally { w.Close(); w.Dispose(); }
    }

    static void BigUnzipTests()
    {
        // settings: Ask every time is the default; an old settings.ini keeps its on/off
        string f = Path.Combine(root, "big-unzip.ini");
        Check(new Settings().DlUnzipMode == "ask", "unzip: Ask every time is the default");
        File.WriteAllText(f, "dlunzip=1\n"); Check(Settings.Load(f).DlUnzipMode == "always", "unzip: an old settings.ini with unpacking on keeps it on (Always)");
        File.WriteAllText(f, "dlunzip=0\n"); Check(Settings.Load(f).DlUnzipMode == "ask", "unzip: an old settings.ini with unpacking off now asks");
        foreach (var m in new[] { "ask", "always", "never" })
        {
            var s0 = new Settings { DlUnzipMode = m }; s0.Save(f);
            Check(Settings.Load(f).DlUnzipMode == m, "unzip: " + m + " is kept through a save and load");
        }
        File.WriteAllText(f, "dlunzipmode=never\ndlunzip=1\n"); Check(Settings.Load(f).DlUnzipMode == "never", "unzip: the new line wins over the old one");

        // which finished downloads get unpacked
        var st = new Settings();
        foreach (var (mode, pick, want) in new[] { ("ask", "", false), ("ask", "yes", true), ("ask", "no", false), ("always", "", true), ("always", "no", false), ("never", "", false), ("never", "yes", true) })
        {
            st.DlUnzipMode = mode;
            Check(Downloads.WantsUnzip(st, new DlItem { UnzipPick = pick }) == want, "unzip: Settings " + mode + ", window said \"" + pick + "\": " + (want ? "unpacks" : "leaves it"));
        }
        var it = new DlItem { Id = "x1", UnzipPick = "yes" };
        Check(DlItem.Unpack(it.Pack())?.UnzipPick == "yes", "unzip: the window's answer is saved with the download");

        // the small window: the switch shows for an archive with no default, and hides when Settings has one
        string r = Path.Combine(root, "big-unzip"); Directory.CreateDirectory(r);
        var qs = new Settings { DlFolder = r, FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false, DlUnzipMode = "ask" };
        var w = new QuickWindow(qs, new DlRequest { Url = "https://files.example.com/pack.zip" }, 1f);
        try
        {
            int h0 = w.ClientSize.Height;
            Check(w.UnzipShownForTest && !w.UnzipForTest.On, "unzip window: a zip with Ask every time shows Unzip when done, off");
            w.UnzipForTest.On = true;
            DlRequest got = null; w.Chosen += x => got = x;
            w.PressForTest("go");
            Check(got != null && got.UnzipPick == "yes", "unzip window: switched on, the download is unpacked when done", got?.UnzipPick);
            Check(QuickDl.AsksUnzip(qs, new DlRequest { Url = "https://x.example/a.pdf" }, "a.pdf") == false, "unzip window: a PDF gets no switch");
            Check(QuickDl.AsksUnzip(qs, new DlRequest { Url = "https://x.example/a.7z" }, "") && QuickDl.AsksUnzip(qs, new DlRequest { Url = "https://x.example/a" }, "a.rar"), "unzip window: 7z and rar (also a typed name) get it");
            Check(!QuickDl.AsksUnzip(qs, new DlRequest { Url = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=a.zip" }, "a.zip"), "unzip window: a torrent doesn't");
        }
        finally { w.Close(); w.Dispose(); }
        var w2 = new QuickWindow(qs, new DlRequest { Url = "https://files.example.com/pack.zip" }, 1f);
        try
        {
            DlRequest got = null; w2.Chosen += x => got = x;
            w2.PressForTest("go");
            Check(got != null && got.UnzipPick == "no", "unzip window: left off, the window's answer is no", got?.UnzipPick);
        }
        finally { w2.Close(); w2.Dispose(); }
        foreach (var mode in new[] { "always", "never" })
        {
            var ds = new Settings { DlFolder = r, FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false, DlUnzipMode = mode };
            var w3 = new QuickWindow(ds, new DlRequest { Url = "https://files.example.com/pack.zip" }, 1f);
            try
            {
                Check(!w3.UnzipShownForTest, "unzip window: Settings says " + mode + ", so no switch");
                DlRequest got = null; w3.Chosen += x => got = x;
                w3.PressForTest("go");
                Check(got != null && got.UnzipPick == "" && Downloads.WantsUnzip(ds, new DlItem { UnzipPick = got.UnzipPick }) == (mode == "always"), "unzip window: and the " + mode + " default is applied");
            }
            finally { w3.Close(); w3.Dispose(); }
        }
        var w4 = new QuickWindow(qs, new DlRequest { Url = "https://files.example.com/notes.pdf" }, 1f);
        try
        {
            int small = w4.ClientSize.Height;
            Check(!w4.UnzipShownForTest, "unzip window: no switch for a PDF");
            w4.Enqueue(new DlRequest { Url = "https://files.example.com/more.zip" });
            w4.PressForTest("go");   // the PDF goes, the zip shows next
            Check(w4.UnzipShownForTest && w4.ClientSize.Height > small, "unzip window: the next one, a zip, brings the switch and a taller window", w4.ClientSize.Height + " vs " + small);
        }
        finally { w4.Close(); w4.Dispose(); }
    }

    static void GalleryPlayerTests()
    {
        // the switch: on by default, kept through a save, an old settings.ini gets it on
        string r = Path.Combine(root, "gallery-player"), f = Path.Combine(r, "s.ini");
        Directory.CreateDirectory(r);
        Check(new Settings().ExtPlayer, "default player: on by default");
        new Settings { ExtPlayer = false }.Save(f);
        Check(!Settings.Load(f).ExtPlayer, "default player: off is kept through a save and load");
        File.WriteAllText(f, "theme=dark\n"); Check(Settings.Load(f).ExtPlayer, "default player: an old settings.ini gets it on");

        // a click: videos and songs go to the Windows default player when on, Refill's quick player when off; others as before
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        var w = new MainWindow(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "snap.txt"))) { forTest = true };
        try
        {
            string clip = Path.Combine(r, "clip.mp4"), song = Path.Combine(r, "song.flac"), pic = Path.Combine(r, "photo.png");
            w.GalleryOpenForTest(clip); Check(w.GalleryRouteForTest == "default", "default player: a video opens in the default player", w.GalleryRouteForTest);
            w.GalleryOpenForTest(song); Check(w.GalleryRouteForTest == "default", "default player: a song opens in the default player", w.GalleryRouteForTest);
            w.GalleryOpenForTest(pic); Check(w.GalleryRouteForTest == "open", "default player: a picture still opens in its app", w.GalleryRouteForTest);
            st.ExtPlayer = false;
            w.GalleryOpenForTest(clip); Check(w.GalleryRouteForTest == "player", "default player: off, a video plays in Refill", w.GalleryRouteForTest);
            w.GalleryOpenForTest(song); Check(w.GalleryRouteForTest == "player", "default player: off, a song plays in Refill", w.GalleryRouteForTest);
            Check(DefaultPlayerControls(w).OfType<Toggle>().Any(t => t.Text == "Open media in default player"), "default player: the switch is on the Settings page");
        }
        finally { w.Close(); w.Dispose(); }
    }

    static IEnumerable<System.Windows.Forms.Control> DefaultPlayerControls(System.Windows.Forms.Control c)
    {
        foreach (System.Windows.Forms.Control k in c.Controls) { yield return k; foreach (var d in DefaultPlayerControls(k)) yield return d; }
    }

    static void BigClipTests()
    {
        // the switch: off by default, kept through a save
        string f = Path.Combine(root, "big-clip.ini");
        Check(!new Settings().ClipCatch, "clipboard: Catch copied links is off by default");
        new Settings { ClipCatch = true }.Save(f);
        Check(Settings.Load(f).ClipCatch, "clipboard: the switch is kept through a save and load");
        File.WriteAllText(f, "theme=dark\n"); Check(!Settings.Load(f).ClipCatch, "clipboard: an old settings.ini leaves it off");

        // what a copy is
        Check(ClipCatch.Classify("https://example.com/files/setup.exe").kind == ClipKind.File, "clipboard: a link to a file is a download");
        Check(ClipCatch.Classify("  \"https://cdn.example.com/a/big.zip?token=1\"  ").link == "https://cdn.example.com/a/big.zip?token=1", "clipboard: quotes and spaces around it are trimmed");
        Check(ClipCatch.Classify("magnet:?xt=urn:btih:abc").kind == ClipKind.File, "clipboard: a magnet is a download");
        Check(ClipCatch.Classify("https://www.youtube.com/watch?v=abc").kind == ClipKind.Video, "clipboard: a YouTube page goes to Pour");
        Check(ClipCatch.Classify("https://youtu.be/abc").kind == ClipKind.Video && ClipCatch.Classify("https://m.tiktok.com/@a/video/1").kind == ClipKind.Video, "clipboard: short and mobile video links go to Pour");
        Check(ClipCatch.Classify("https://notyoutube.com/x.zip").kind == ClipKind.File, "clipboard: a look-alike site name isn't a video site");
        Check(ClipCatch.Classify("https://example.com/blog/post").kind == ClipKind.None && ClipCatch.Classify("https://example.com/index.html").kind == ClipKind.None, "clipboard: an ordinary page offers nothing");
        Check(ClipCatch.Classify("look at https://example.com/a.zip").kind == ClipKind.None, "clipboard: a link inside a sentence offers nothing");
        Check(ClipCatch.Classify("C:\\Users\\a\\b.zip").kind == ClipKind.None && ClipCatch.Classify("").kind == ClipKind.None && ClipCatch.Classify(null).kind == ClipKind.None, "clipboard: paths, empty and nothing offer nothing");

        // Refill's own copies, and the same link twice
        Check(ClipCatch.IsOwnEcho(@"C:\Apps\Refill\Refill.exe", @"c:\apps\refill\REFILL.exe") || Environment.OSVersion.Platform != PlatformID.Win32NT, "clipboard: Refill's own Copy link is ignored");
        Check(ClipCatch.IsOwnEcho("/x/Refill.exe", "/x/Refill.exe"), "clipboard: the same exe is an echo");
        Check(!ClipCatch.IsOwnEcho("/x/chrome.exe", "/x/Refill.exe") && !ClipCatch.IsOwnEcho("", "/x/Refill.exe"), "clipboard: another app (or no owner) is not an echo");
        var seen = new ClipCatch.Seen(); var t0 = DateTime.UtcNow;
        Check(seen.Fresh("a", t0) && !seen.Fresh("a", t0.AddMinutes(1)) && seen.Fresh("b", t0.AddMinutes(1)), "clipboard: the same link copied again isn't offered twice");
        Check(seen.Fresh("a", t0.AddMinutes(11)), "clipboard: offered again after 10 minutes");

        // the popup
        DlRequest got = null; string poured = null;
        var file = ClipCatch.Offer(ClipKind.File, "https://example.com/files/setup.exe", false, false, r => got = r, l => { poured = l; return true; });
        Check(file != null && file.Title == "Download with Refill?" && file.Sub == "setup.exe", "clipboard: a file link asks Download with Refill? with its name", file?.Title + " / " + file?.Sub);
        Check(file != null && file.Buttons.Count == 1 && file.Buttons[0].label == "Download" && file.Buttons[0].primary, "clipboard: one Download button while the converter isn't there");
        file?.Buttons[0].act();
        Check(got != null && got.Url == "https://example.com/files/setup.exe" && got.Source == "Copied link" && got.ConvertTo == "", "clipboard: Download starts it as a copied link");
        Check(ClipCatch.Offer(ClipKind.Video, "https://youtu.be/abc", true, true, r => got = r, l => true) == null, "clipboard: Pour watching the clipboard itself: Refill stays quiet");
        Check(ClipCatch.Offer(ClipKind.Video, "https://youtu.be/abc", false, false, r => got = r, l => true) == null, "clipboard: no Pour on this PC: nothing to offer for a video page");
        var vid = ClipCatch.Offer(ClipKind.Video, "https://www.youtube.com/watch?v=abc", false, true, r => got = r, l => { poured = l; return true; });
        Check(vid != null && vid.Buttons.Count == 1 && vid.Buttons[0].label == "Open in Pour" && vid.Sub.StartsWith("youtube.com"), "clipboard: a video link offers Open in Pour", vid?.Sub);
        Check(vid != null && vid.Buttons[0].act() == null && poured == "https://www.youtube.com/watch?v=abc", "clipboard: Open in Pour hands Pour the link");
        var failed = ClipCatch.Offer(ClipKind.Video, "https://youtu.be/x", false, true, r => { }, l => false);
        Check(failed != null && failed.Buttons[0].act() == "Couldn't start Pour", "clipboard: says so when Pour didn't start");
        Check(ClipCatch.Offer(ClipKind.None, "x", false, true, r => { }, l => true) == null, "clipboard: nothing for nothing");

        // Pour's own Watch clipboard
        string pini = Path.Combine(root, "pour-settings.ini");
        File.WriteAllText(pini, "folder=x\nclipboard=0\n"); Check(!PourLink.WatchesClipboard(pini), "clipboard: Pour with Watch clipboard off");
        File.WriteAllText(pini, "clipboard=1\n"); Check(PourLink.WatchesClipboard(pini), "clipboard: Pour with Watch clipboard on");
        Check(PourLink.WatchesClipboard(Path.Combine(root, "no-such-pour.ini")), "clipboard: Pour never set up counts as watching (its default)");
        Check(PourLink.Find(Path.Combine(root, "nowhere", "Refill", "Refill.exe")) == null || Environment.OSVersion.Platform == PlatformID.Win32NT, "clipboard: no Pour found where there is none");

        // "Download and convert to...": the stub the converter fills in
        var oldFormats = ConvertHook.Formats; var oldRun = ConvertHook.Run; var oldLabel = ConvertHook.Label;
        try
        {
            ConvertHook.Label = (t, n) => t;
            Check(ConvertHook.For("a.docx").Count == 0, "convert hook: nothing offered until the converter fills it in");
            ConvertHook.Formats = name => name.EndsWith(".docx") ? new[] { "PDF" } : new string[0];
            var conv = ClipCatch.Offer(ClipKind.File, "https://example.com/a.docx", false, false, r => got = r, l => true);
            Check(conv != null && conv.Buttons.Count == 2 && conv.Buttons[1].label == "Download as PDF" && !conv.Buttons[1].primary, "convert hook: Download as PDF shows once the converter offers it");
            conv?.Buttons[1].act();
            Check(got != null && got.ConvertTo == "PDF", "convert hook: it asks for a PDF");
            ConvertHook.Formats = name => throw new InvalidOperationException("boom");
            Check(ConvertHook.For("a.docx").Count == 0, "convert hook: a converter that fails offers nothing (and Refill carries on)");
            DlItem ran = null; ConvertHook.Run = it => ran = it;
            ConvertHook.Finished(new DlItem { Id = "x", ConvertTo = "" }); Check(ran == null, "convert hook: a plain download isn't converted");
            ConvertHook.Finished(new DlItem { Id = "y", ConvertTo = "PDF" }); Check(ran != null && ran.Id == "y", "convert hook: a finished one with ConvertTo goes to the converter");
            var packed = DlItem.Unpack(new DlItem { Id = "z", Url = "https://e.com/a.docx", ConvertTo = "PDF" }.Pack());
            Check(packed != null && packed.ConvertTo == "PDF", "convert hook: ConvertTo is kept in downloads.jsonl");
        }
        finally { ConvertHook.Formats = oldFormats; ConvertHook.Label = oldLabel; ConvertHook.Run = oldRun; }

        // Open with Refill: web links and .url shortcuts too
        Check(OpenWith.IsLink("https://example.com/a.zip") && OpenWith.IsLink("\"http://example.com/b\""), "open with: a web link on the command line");
        Check(!OpenWith.IsLink("--watch") && !OpenWith.IsLink("C:\\nope.txt") && !OpenWith.IsLink("javascript:alert(1)"), "open with: switches, other files and odd schemes are not links");
        string url = Path.Combine(root, "big-link.url");
        File.WriteAllText(url, "[InternetShortcut]\r\nURL=https://example.com/files/movie.mkv\r\n");
        Check(OpenWith.IsLink(url) && OpenWith.Resolve(url) == "https://example.com/files/movie.mkv", "open with: a .url shortcut gives the link inside it");
        string badUrl = Path.Combine(root, "big-bad.url");
        File.WriteAllText(badUrl, "[InternetShortcut]\r\nURL=file:///C:/Windows/notepad.exe\r\n");
        Check(!OpenWith.IsLink(badUrl), "open with: a .url pointing at a local file is not taken");
        Check(OpenWith.Request("https://example.com/a.zip").Source == "Opened with Refill" && OpenWith.Request("magnet:?xt=1").Source == "Magnet link", "open with: where it came from shows on the download");

        // dragging a link onto Refill
        string dir = Path.Combine(root, "big-drag"); Directory.CreateDirectory(dir);
        var wst = new Settings { FilesRoot = Path.Combine(root, "Files"), WatchDownloads = false };
        var w = new MainWindow(wst, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
        try
        {
            w.ShowPageForTest(2);   // Folders, not Downloads
            var text = new DataObject(DataFormats.UnicodeText, "https://example.com/files/a.zip");
            Check(w.DragEnterForTest(text) == DragDropEffects.Copy, "drag: a link dragged onto any page is taken as a download");
            Check(w.DragEnterForTest(new DataObject(DataFormats.UnicodeText, "just some words")) == DragDropEffects.None, "drag: plain words are not");
            var drop = new DataObject(DataFormats.FileDrop, new[] { url });
            var links = w.DroppedLinksForTest(drop);
            Check(links.Count == 1 && links[0] == "https://example.com/files/movie.mkv", "drag: a .url dropped (a link out of the address bar) gives its link", string.Join(",", links));
        }
        finally { w.Close(); w.Dispose(); }
    }
}

static partial class Test
{
    static void BigHistoryTests()
    {
        string r = Path.Combine(root, "big-history"); Directory.CreateDirectory(r);
        string dl = Path.Combine(r, "Downloads"), music = Path.Combine(r, "Music"); Directory.CreateDirectory(dl); Directory.CreateDirectory(music);
        string store = Path.Combine(r, "landed.jsonl");

        // the switch: off by default, kept in settings.ini
        Check(!new Settings().DlHistory, "history: Downloads history is off by default");
        string ini = Path.Combine(r, "settings.ini");
        new Settings { DlHistory = true }.Save(ini);
        Check(Settings.Load(ini).DlHistory, "history: the switch is kept in settings.ini");

        // the file id: GetFileInformationByHandle's struct is 52 bytes with no padding (FILETIMEs as two DWORDs each)
        var bt = typeof(DlHistory.BY_HANDLE_FILE_INFORMATION);
        Check(System.Runtime.InteropServices.Marshal.SizeOf(bt) == 52, "history: the file info struct is 52 bytes", System.Runtime.InteropServices.Marshal.SizeOf(bt).ToString());
        Func<string, int> off = n => (int)System.Runtime.InteropServices.Marshal.OffsetOf(bt, n);
        Check(off("VolumeSerial") == 28 && off("SizeHigh") == 32 && off("Links") == 40 && off("IndexHigh") == 44 && off("IndexLow") == 48,
            "history: volume serial and file index sit where Windows writes them", off("VolumeSerial") + "," + off("IndexHigh") + "," + off("IndexLow"));

        // noting files: one card per file, leftovers skipped
        string song = Path.Combine(dl, "song.mp3"), doc = Path.Combine(dl, "notes.pdf");
        File.WriteAllText(song, "s"); File.WriteAllText(doc, "d");
        File.WriteAllText(Path.Combine(dl, "big.iso.crdownload"), "p"); File.WriteAllText(Path.Combine(dl, "x.zip.aria2"), "a"); File.WriteAllText(Path.Combine(dl, "desktop.ini"), "i");
        var now = DateTime.UtcNow;
        Check(DlHistory.Note(song, now, store) && DlHistory.Note(doc, now.AddSeconds(1), store), "history: a file that landed gets a card");
        Check(!DlHistory.Note(song, now, store), "history: the same file twice gets one card");
        foreach (var n in new[] { "big.iso.crdownload", "x.zip.aria2", "desktop.ini", "missing.txt" })
            Check(!DlHistory.Note(Path.Combine(dl, n), now, store), "history: no card for " + n);
        var l = DlHistory.Load(store);
        Check(l.Count == 2 && l.All(x => x.Landed == x.Path && !x.Hidden && !x.Gone), "history: two cards, where they landed", l.Count.ToString());
        var back = LandedFile.Unpack(l[0].Pack());
        Check(back != null && back.Key == l[0].Key && back.Path == l[0].Path && back.Size == l[0].Size && back.When == l[0].When, "history: a card is saved and read back whole");

        // following: where it is now, the line under the card
        var f = l.First(x => x.Name == "song.mp3");
        Check(DlHistory.Status(f) == "", "history: still in Downloads, no line under the card");
        string moved = Path.Combine(music, "song.mp3");
        File.Move(song, moved);
        Check(DlHistory.Follow(f, (p, since) => Paths.Same(p, song) ? moved : null) && Paths.Same(f.Path, moved) && !f.Gone, "history: a moved file is followed (Refill's own moves)", f.Path);
        Check(DlHistory.Status(f) == "Moved to Music", "history: the card says where it went", DlHistory.Status(f));
        Check(!DlHistory.Follow(f, null), "history: nothing changed, nothing to save");
        File.Delete(moved);
        Check(DlHistory.Follow(f, null) && f.Gone && DlHistory.Status(f) == "Deleted", "history: a deleted file keeps a Deleted card");

        // the Gallery's Downloads chip shows them, Hide removes only the card, Settings shows them again
        string pic = Path.Combine(dl, "cat.png"); File.WriteAllText(pic, "p");
        string mine = Path.Combine(dl, "refill.zip"); File.WriteAllText(mine, "z");
        DlHistory.Note(pic, now.AddSeconds(2), store);
        var st = new Settings { DlFolder = dl, FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false, DlHistory = true };
        var list = new List<DlItem> { new DlItem { Id = "r1", State = "done", Path = mine, Finished = DateTime.Now } };
        var w = new MainWindow(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true, GalleryDownloadsForTest = list, LandedFileForTest = store };
        try
        {
            var items = w.GalleryItems("downloads", null);
            string names = string.Join(",", items.Select(i => Path.GetFileName(i.Path)));
            Check(items.Any(i => i.Path == pic && i.Key.Length > 0) && items.Any(i => i.Path == doc) && items.Any(i => i.Path == mine && i.Key == "dl:r1"), "history: Downloads in the Gallery shows other apps' files beside Refill's own", names);
            var gone = items.FirstOrDefault(i => Path.GetFileName(i.Path) == "song.mp3");
            Check(gone != null && gone.Gone && gone.Status == "Deleted", "history: the deleted file shows as Deleted", gone?.Status);
            st.DlHistory = false;
            Check(!w.GalleryItems("downloads", null).Any(i => i.Path == pic), "history: switched off, only Refill's own downloads show");
            st.DlHistory = true;

            w.HideCardForTest(items.First(i => i.Path == pic));
            w.HideCardForTest(items.First(i => i.Path == mine));
            var after = w.GalleryItems("downloads", null);
            Check(!after.Any(i => i.Path == pic) && !after.Any(i => i.Path == mine) && File.Exists(pic) && File.Exists(mine), "history: Hide removes the card, the file stays", string.Join(",", after.Select(i => Path.GetFileName(i.Path))));
            Check(w.HiddenCardsTextForTest == "2 hidden cards", "history: Settings counts the hidden cards", w.HiddenCardsTextForTest);
            var hb = w.HiddenCardsBoundsForTest;
            int textW = TextRenderer.MeasureText("1000 hidden cards", w.Font).Width;
            Check(!hb[0].IntersectsWith(hb[1]) && hb[0].Left >= hb[1].Right && hb[0].Width >= textW, "history: the hidden count and Show them again never overlap", hb[0] + " / " + hb[1]);
            Check(DlHistory.HiddenCards(store).Count == 2, "history: hidden cards are remembered");
            w.ShowHiddenAgainForTest();
            var again = w.GalleryItems("downloads", null);
            Check(again.Any(i => i.Path == pic) && again.Any(i => i.Path == mine), "history: Show them again brings the cards back");
            Check(w.HiddenCardsTextForTest == "No hidden cards" && !DlHistory.Load(store).Any(x => x.Key.StartsWith("dl:")), "history: nothing hidden left", w.HiddenCardsTextForTest);
        }
        finally { w.Close(); w.Dispose(); }
    }

    // the arrow inside the picked Save to button in the small window: recent folders
    static void BigSaveSpotsTests()
    {
        string r = Path.Combine(root, "big-spots"); Directory.CreateDirectory(r);
        string dl = Path.Combine(r, "Downloads"); Directory.CreateDirectory(dl);
        var dirs = Enumerable.Range(0, 10).Select(i => Path.Combine(r, "f" + i)).ToList();
        foreach (var d in dirs) Directory.CreateDirectory(d);
        string rec = "";
        foreach (var d in dirs) rec = QuickDl.Remember(rec, d, dl);
        Directory.Delete(dirs[8]);
        var st = new Settings { DlFolder = dl, FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false, DlRecent = rec };
        var spots = QuickDl.SaveSpots(st);
        Check(spots.Count == 1 + QuickDl.MaxRecent - 1 && Paths.Same(spots[0], dl) && Paths.Same(spots[1], dirs[9]) && !spots.Any(x => Paths.Same(x, dirs[8])),
            "save spots: Downloads, then the recent folders newest first, gone ones skipped", string.Join(" ; ", spots.Select(Path.GetFileName)));
        Check(QuickDl.MaxRecent == 8, "save spots: up to eight recent folders are kept");

        // picking one only sets Save to; Download then saves there and moves it to the front of the list
        Settings.Load().Save();   // the sandbox's settings.ini, which SaveRecent reads
        var w = new QuickWindow(st, new DlRequest { Url = "https://files.example.com/a.pdf" }, 1f);
        try
        {
            Check(w.SaveSpotsForTest.Count == spots.Count, "save spots: the window lists them");
            DlRequest got = null; w.Chosen += x => got = x;
            w.PickSpotForTest(dirs[3]);
            Check(got == null, "save spots: picking a folder doesn't start the download");
            Check(Paths.Same(w.FolderForTest, dirs[3]), "save spots: picking a folder sets Save to", w.FolderForTest);
            w.PressForTest("go");
            Check(got != null && Paths.Same(got.Dir, dirs[3]), "save spots: Download then saves there", got?.Dir);
            Check(QuickDl.Recent(Settings.Load()).Count > 0 && Paths.Same(QuickDl.Recent(Settings.Load())[0], dirs[3]), "save spots: and it becomes the most recent", Settings.Load().DlRecent);
        }
        finally { w.Close(); w.Dispose(); }
        var w2 = new QuickWindow(st, new DlRequest { Url = "https://files.example.com/b.pdf" }, 1f);
        try
        {
            DlRequest got = null; w2.Chosen += x => got = x;
            w2.PickSpotForTest(dirs[3]);
            w2.PickSpotForTest(dl);
            Check(got == null && Paths.Same(w2.FolderForTest, dl), "save spots: Downloads in the list sets Save to back to Downloads", w2.FolderForTest);
            w2.PressForTest("go");
            Check(got != null && got.Dir == "", "save spots: and Download saves to the downloads folder", got?.Dir);
        }
        finally { w2.Close(); w2.Dispose(); }

        // the arrow sits inside the picked button, the name stays centred, and there's no arrow button beside Download any more
        foreach (float sc in new[] { 1f, 1.5f, 2f })
        {
            var w3 = new QuickWindow(st, new DlRequest { Url = "https://files.example.com/c.pdf" }, sc);
            try
            {
                var c = w3.ChipsForTest;
                var cell = c.PickedCell;
                var at = c.ChevronAt(cell);
                string tag = " at " + (int)(sc * 100) + "%";
                Check(cell.Width > 0 && at.X > cell.X + cell.Width / 2f && at.X + 4 * sc < cell.Right - cell.Height / 4f && Math.Abs(at.Y - (cell.Y + cell.Height / 2f)) < 1,
                    "save to arrow: inside the picked button, at its right edge" + tag, cell + " " + at);
                int text = TextRenderer.MeasureText("Downloads", c.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                var (tr, chev) = c.PickedParts(cell);
                float groupL = tr.Left, groupR = chev.X + 4 * sc;   // the arrow is drawn 8 px wide at 100%
                Check(tr.Width >= text && chev.X > tr.Right && Math.Abs((groupL + groupR) / 2f - (cell.X + cell.Width / 2f)) <= 1.5f && groupL - cell.X >= 10 * sc,
                    "save to arrow: the folder name fits, and name and arrow are centred together" + tag, tr + " " + chev + " text " + text);
                Rectangle opened = Rectangle.Empty; int times = 0;
                w3.MenuForTest = r => { opened = r; times++; };
                c.OpenRecent();
                Check(times == 1 && opened == cell, "save to arrow: it opens the recent folders under the picked button" + tag);
                bool arrowBtn = w3.Controls.OfType<FlatBtn>().Any(b => b.Text == "\u25BE" || b.Text == "\u25BC");
                var go = w3.Controls.OfType<FlatBtn>().FirstOrDefault(b => b.Text == "Download");
                Check(!arrowBtn && go != null && go.Right - go.GlowRoom == w3.ClientSize.Width - (int)Math.Round(20 * sc), "save to arrow: Download is a plain button again (its capsule ends 20 px from the edge, glow room aside)" + tag, go?.Bounds.ToString());
                var later = w3.Controls.OfType<FlatBtn>().FirstOrDefault(b => b.Text == "Start later");
                Check(go != null && later != null && go.GlowRoom > 0 && go.Height - 2 * go.GlowRoom == (int)Math.Round(36 * sc) && later.Height == go.Height && later.Top == go.Top && go.Font.Bold && !later.Font.Bold && Math.Abs(go.Font.Size - later.Font.Size) < 0.01f,
                    "kit buttons: Download and Start later are the kit's 36 px capsules side by side, Download bold, with room for the glow" + tag, go?.Bounds + " / " + later?.Bounds);
            }
            finally { w3.Close(); w3.Dispose(); }
        }
    }
}

static partial class Test
{
    // after the merge: the converter answers the clipboard popup's "Download as ..." through ConvertBridge
    static void BigMergeTests()
    {
        var off = new Settings();
        Check(ConvertBridge.Targets(off, "a.docx").Count == 0, "merge: converter off, no Download as on the popup");
        var on = new Settings(); on.Cv.On = true;
        var t = ConvertBridge.Targets(on, "a.docx");
        Check(t.Count > 0, "merge: converter on, a Word file offers targets", string.Join(",", t));
        var oldF = ConvertHook.Formats; var oldL = ConvertHook.Label;
        try
        {
            ConvertHook.Formats = n => ConvertBridge.Targets(on, n); ConvertHook.Label = ConvertBridge.Label;
            var item = ClipCatch.Offer(ClipKind.File, "https://example.com/a.docx", false, false, r => { }, l => true);
            Check(item != null && item.Buttons.Count == 2 && item.Buttons[1].label == "Download as " + ConvertBridge.Label(t[0], "a.docx"), "merge: the popup names the target the converter's way", item?.Buttons.Count > 1 ? item.Buttons[1].label : "");
        }
        finally { ConvertHook.Formats = oldF; ConvertHook.Label = oldL; }
        Check(ConvertBridge.AfterDownload(off, "/nowhere/a.docx", "pdf") == null, "merge: converter off, a finished download is left as it is");
    }
}
