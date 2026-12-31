using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Refill;

// Refill engine tests. Everything happens under %TEMP%\RefillTests-<id> with fake files;
// the real Downloads folder and the real %APPDATA%\Refill are never used.
static partial class Test
{
    static int pass, fail, skipped;
    static string root, dl, files, data;

    static void Check(bool ok, string name, string detail = "")
    {
        if (ok) pass++; else fail++;
        lastCheck = name;
        Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + name + (ok || detail.Length == 0 ? "" : "   (" + detail + ")"));
    }

    // a check that couldn't look (the screen is off or locked, so the capture is all black): reported, never counted as a pass or a failure
    static void Skipped(string name, string why)
    {
        skipped++;
        lastCheck = name;
        Console.WriteLine("  skip  " + name + "   (" + why + ")");
    }

    // a capture of a screen that is off or locked is black through and through; a window that really failed to paint still has its own background
    // a screen that is off or locked captures black. Only the part that was really captured counts (a window bigger than the screen leaves
    // the rest empty), and a few stray pixels (a cursor, a sleeping monitor's noise) don't make it a picture: 99% black or darker is "off".
    static bool AllBlack(Bitmap b, Rectangle? part = null)
    {
        var r = part ?? new Rectangle(0, 0, b.Width, b.Height);
        r.Intersect(new Rectangle(0, 0, b.Width, b.Height));
        if (r.Width < 8 || r.Height < 8) return false;
        int n = 0, lit = 0;
        for (int y = r.Top; y < r.Bottom; y += 7) for (int x = r.Left; x < r.Right; x += 7) { var c = b.GetPixel(x, y); n++; if (c.R + c.G + c.B > 12) lit++; }
        return n > 0 && lit * 100 <= n;
    }

    [STAThread]
    static int Main(string[] args)
    {
        root = Path.Combine(Path.GetTempPath(), "RefillTests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        QuickWindow.AddHook = FakeAdd;   // the New download window starts by itself: never a real download from a test
        QuickWindow.FullScreen = () => false;   // whatever the test PC has in front
        Anim.Off = true;   // every slide and fade lands at once; the animation tests switch it on with a hand-stepped clock
        if (args.Length >= 4 && args[0] == "--picker-host") return PickerHost(args[1], args[2], args[3], args.Length > 4 ? args[4] : "", args.Length > 5 ? args[5] : "");
        if (args.Length == 2 && args[0] == "--picker-probe") return PickerProbe(args[1]);
        if (args.Length == 2 && args[0] == "--render") return Render(args[1]);
        if (args.Length == 4 && args[0] == "--shrink-child") return ShrinkChild(args[1], args[2], int.Parse(args[3]));
        if (args.Length == 3 && args[0] == "--shrink-big") return ShrinkBig(args[1], int.Parse(args[2]));
        if (args.Length == 2 && args[0] == "--qr") return QrTool(args[1]);
        if (args.Length >= 3 && args[0] == "--phone") return PhoneTool(int.Parse(args[1]), args[2], args.Skip(3).ToArray());
        if (args.Length == 3 && args[0] == "--look") { NoWaiting(); return LookTool(args[1], args[2]); }
        if (args.Length == 2 && args[0] == "--render202") return Render202Only(args[1]);
        if (args.Length == 2 && args[0] == "--render-settings") return RenderSettings(args[1]);
        if (args.Length == 2 && args[0] == "--render-video") return RenderVideo(args[1]);
        if (args.Length == 4 && args[0] == "--hand-video") return HandVideo(args[1], args[2], args[3]);
        if (args.Length == 2 && args[0] == "--render-convert") return RenderConvert(args[1]);
        // an option this build doesn't know (an older build, a typo) must not turn into the whole long run
        if (args.Length > 0 && args[0] != "--only" && args[0] != "--skip") { Console.WriteLine("Unknown option " + args[0]); return 2; }
        dl = Path.Combine(root, "Downloads");
        files = Path.Combine(root, "Files");
        data = Path.Combine(root, "AppData");
        Directory.CreateDirectory(dl); Directory.CreateDirectory(files); Directory.CreateDirectory(data);
        Paths.DataDir = data;
        Console.WriteLine("Refill tests in " + root);
        NoWaiting();
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) AppFonts.UseInstalled("Lexend Medium", "Lexend");   // Mono: see Render
        for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "--only") only = args[i + 1];
        for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "--skip") skip = args[i + 1].Split(',');   // sections that crash Mono (WIC and the like)
        try
        {
            Run("audit: files, deleting, undo", AuditFileTests);
            Run("audit: settings and back up", AuditSettingsTests);
            Run("audit: downloads", AuditDownloadTests);
            Run("audit: converter", AuditConvertTests);
            Run("audit: search and linked folders", AuditSearchTests);
            Run("audit: osu and glass", AuditOsuTests);
            Run("audit: search box", AuditSearchBoxTests);
            Run("downloads", DownloadTests);
            Run("new download window", DownloadWindowTests);
            Run("new download card: widget, options, picture, screen", NewDownloadCardTests);
            Run("menus over pictures", MenuOverPictureTests);
            Run("hold to see the original", HoldOriginalTests);
            Run("pill drop and shown folders", PillDropTests);
            Run("pages open filled", PageFirstTests);
            Run("phone: the way in", PhoneServerTests);
            Run("phone: the window", PhoneWindowTests);
            Run("search: names, filters, ranking", FindTests);
            Run("search: inside files", ContentTests);
            Run("search: Shelf and moving", ShelfTests);
            Run("search: watch while downloading", PeekTests);
            Run("search: the box and the Shelf window", FindWindowTests);
            Run("fixes and features 2.3", FixAndFeatureTests);
            Run("2.2.1: debrid routing, give-up, size limit, fallback", DebridFallbackTests);
            Run("settings", SettingsRoundTrip);
            Run("keep safe: damaged settings and downloads list", KeepSafeTests);
            Run("names and types", Names);
            Run("images (WIC)", Images);
            Run("exe checks", Exes);
            Run("system lists", SystemLists);
            Run("sorting", Sorting);
            Run("organising", OrganiseTests);
            Run("menus and delete", MenuTests);
            Run("background file work", BackgroundWorkTests);
            Run("drives and cleaning", DriveTests);
            Run("undo", Undo);
            Run("sort this folder now", SortNow);
            Run("crash recovery", Recovery);
            Run("extras", Extras);
            Run("fixing guesses and rules", Fixes);
            Run("FDM download list", FdmCheck);
            Run("clean up, left alone, gallery, stats", CleanupTests);
            Run("your own types", CustomTypes);
            Run("whole folders", FolderTests);
            Run("0.8.0: Images layout, Other, rules to your types", V080Tests);
            Run("1.0.0: status.txt and Minibar's buttons", V100Tests);
            Run("1.1.0: Refill folder made on first start", V110Tests);
            Run("1.2.0: videos in the Gallery, Pour, quick player", V120Tests);
            Run("1.2.1: zoom", V130Tests);
            Run("1.3.0: Dark, OLED and Light themes", ThemeTests);
            Run("theme switch with Convert built, then close", ThemeConvertCloseTests);
            Run("polish: slim scroll bars, folding menu, smooth switch", PolishTests);
            Run("gallery: the Downloads chip", GalleryDownloadsTests);
            Run("plan: animations and the sidebar header", AnimTests);
        Run("plan: missing endings and row previews", SniffTests);
        Run("plan: undo popup timer", UndoTimerTests);
        Run("plan: shared list, selection and views", ListTests);
        Run("plan: rename", RenameTests);
        Run("plan: smart extras", SmartTests);
        Run("plan: power-ups", PowerTests);
        Run("bug hunt: fixes", HuntTests);
        Run("premium: the new look", PremiumTests);
        Run("second pass: the leftovers", SecondPassTests);
        Run("2.0.0: no stray focus outlines, Minibar theme sync", OutlineTests);
        Run("2.0.2: tray switch, centring, theme cards and colour picker", V202Tests);
        Run("big update: settings page switch", BigSettingsTests);
        Run("glass: settings, springs and colours", GlassTests);
        Run("page kit: cards, rows and edges", PageKitTests);
        Run("pages: folders, rules, stats and drives", PagesTests);
        Run("glass: live windows on the graphics device", GlassLiveTests);
        Run("glass: resizing and moving the window", GlassWindowTests);
        Run("osu mode", OsuModeTests);
        Run("osu replays page", OsuHeroTests);
        Run("osu mixer", OsuMixTests);
        Run("flat themes move", FlatMotion322);
        Run("osu mixer: page", OsuMixPage322);
        Run("kit: live page switch", KitLiveTests);
        Run("kit: motion, glow seams, menus", KitMotionTests);
        Run("kit: press moves text, bump stays inside", KitPressTests);
        Run("big update: unzip switch", BigUnzipTests);
        Run("big update: clipboard catcher, Open with Refill, drag", BigClipTests);
        Run("gallery: default player switch", GalleryPlayerTests);
        Run("big update: downloads history", BigHistoryTests);
        Run("big update: recent save folders", BigSaveSpotsTests);
        Run("big update: merge with the converter", BigMergeTests);
        Run("converter: formats, OCR, scans and the Convert page", ConvertTests);
        Run("converter: never stuck on Starting (Word messages, hangs, missing engines)", ConvertSafetyTests);
        Run("converter: hostile files (macros, the user's PowerPoint, pulled-in files)", ConvertHostileTests);
        Run("converter: drops go by the page under the cursor", ConvertDropTests);
        Run("linked folders: in place, kinds, settle, missing, overlaps, watchers", LinkedFolderTests);
        Run("linked folders: window, chips, player, + Folder", LinkedWindowTests);
        Run("window: at rest after a resize, and text size keeps the place", RestTests);
        Run("downloads: the bar over the list", DownloadsBarTests);
        Run("side menu: Manage", ManageTests);
        Run("home: tiles, Sort now, days", HomeTests);
        Run("drive page: big files", BigFileTests);
        Run("gallery: pills", PillTests);
        Run("gallery: view types", GalleryViewTests);
        Run("back, forward, undo, redo", TrailTests);
        Run("gallery: the folder path", CrumbTests);
        Run("gallery: folder view, clipboard, undo", GalleryFolderTests);
        Run("quick look", QuickLookTests); Run("quick look: closer, and words", LookZoomTests);
        Run("look: every list, Edit and the Shelf key", LookListTests);
        Run("popups: places and times", PopupsCardTests);
        Run("setup: the screens", SetupScreens330); Run("setup: its page in Manage", SetupManage330); Run("setup: every size", SetupFit330); Run("setup: keys and search", SetupKeys330);
        Run("popups card", PopupsPageTests);
        Run("popups: hover holds the countdown", PopupHoverTests);
        Run("claude: connect and disconnect", ClaudeLinkTests);
        Run("upscale: for real", UpscaleReal);
        Run("upscale core", UpscaleCore);
        Run("upscale window", UpscaleWindowTests);
        Run("upscale editor", UpscaleEditorTests);
        Run("picture editor", LookEditTests);
        Run("video editor: ffmpeg arguments", VideoEditArgsTests);
        Run("3.1.0 hunt: files", Fixes310Files);
        Run("3.1.1: archives", ArchiveSafetyTests);
        Run("3.2.0: archive parts and progress", ArchivePartsTests);
        Run("3.2.0: making and opening archives", ArchiveEngineTests);
        Run("3.2.0: the quick way", FastArchiveTests);
        Run("3.2.0: the archive windows", ArchiveWindowsTests);
        Run("3.2.0: the archive icon and Windows", ArchiveShellTests);
        Run("3.2.0: archive layout", ArchiveLayoutTests);
        Run("3.1.1: tick and selection", Fixes311Selection);
        Run("3.2.0 fixes: Explorer windows look", Fixes320Look);
        Run("3.2.0 fixes: nothing left behind", Fixes320Leftovers);
        Run("3.2.0 fixes: compress from Explorer", Fixes320Gather);
        Run("3.2.0 fixes: icon and undo", Fixes320IconAndUndo);
        Run("3.2.0 fixes: show what's inside", Fixes320View);
        Run("3.2.0 fixes: osu queue", Fixes320OsuQueue);
        Run("3.2.0 fixes: everyday page", Fixes320Everyday);
        Run("3.1.1: H-03 qbittorrent options", Fixes311Qbit);
        Run("3.1.1: H-11 skin links", Fixes311SkinLinks);
        Run("3.1.1: M-06 no Open on programs", Fixes311PopupOpen);
        Run("3.1.1: M-02 recovery with read-only files", Fixes311Recover);
        Run("3.1.1: H-09 beatmap audio path", Fixes311BeatAudio);
        Run("3.1.1: H-10 skin names made of dots", Fixes311SkinName);
        Run("3.3.0: smart groups, sorting", GroupSortTests); Run("3.3.0: smart groups, learning", GroupLearnTests); Run("3.3.0: smart groups, inside a linked folder", GroupLinkedTests); Run("3.3.0: what's new, the dot", NewsDotTests); Run("3.3.0: the drawn folder", FolderArtTests);
        Run("3.3.0: last fixes, the Gallery", Last330Gallery); Run("3.3.0: last fixes, letters", Last330Letters); Run("3.3.0: file cards, previews", CardArtTests); Run("3.3.0: file cards, the window", CardWindowTests); Run("3.3.0: small windows, latest files", Last330Strip); Run("3.3.0: small windows, file bar", Last330Bar); Run("3.3.0: small windows, starred folders", Last330Folders);
        Run("3.3.0: the Gallery wall", WallTests); Run("3.3.0: smart groups, answered while scrolled", GroupScrolledTests); Run("3.3.0: second screen, scale of what comes back", ScreenScaleTests); Run("3.3.0: smart groups, traps", GroupTrapTests); Run("3.3.0: smart groups, its folder", GroupHomeTests); Run("3.3.0: smart groups, the file", GroupStoreTests); Run("3.3.0: smart groups, the window", GroupWindowTests);
        Run("3.2.1: read-only folders", Fixes321ReadOnlyFolder);
        Run("3.2.1: selection look", Fixes321SelectionLook);
        Run("3.2.2: confirmed audit fixes", Fixes322ConfirmedAudit);
        Run("3.2.2: rest of the audit", Rest322);
        Run("3.2.2: 3.1.0 audit, web and files", Open322Web); Run("3.2.2: 3.1.0 audit, leaks and idle", Open322Quiet); Run("3.2.2: 3.1.0 audit, medium", Open322Medium); Run("3.2.2: 3.1.0 audit, low", Open322Low); Run("3.2.2: problem report", Report322); Run("3.2.2: the last few", Last322); Run("3.3.0: simple fixes", SimpleFixTests); Run("3.3.0: whats new", News330Tests); Run("3.3.0: setup, underneath", Setup330); ShrinkSets(); ShrinkAuditSets(); Run("3.3.0: latest files", Latest330); Run("3.3.0: file picker bar, rules", PickerRuleTests); Run("3.3.0: file picker bar, folders", PickerFolderTests); Run("3.3.0: file picker bar, same name", PickerSameNameTests); Run("3.3.0: file picker bar, files", PickerFileTests); Run("3.3.0: file picker bar, too early", PickerEarlyTests); Run("3.3.0: file picker bar, the bar", PickerBarTests); Run("3.3.0: file picker bar, gone and stuck", PickerGoneTests); Run("3.3.0: file picker bar, its switch", PickerSwitchTests); Run("3.3.0: stars", Stars330); Run("3.3.0: remove Refill", Remove330); Run("3.3.0: update, getting it", UpdateGet330); Run("3.3.0: update, putting it in", UpdateApply330); Run("3.3.0: update, the button", UpdateButton330); Run("3.3.0: an archive at work", ArchiveBusyTests); Run("3.3.0: long names and carrying on", LongUnpackTests); Run("3.3.0: file bar order", BarOrderTests); Run("3.3.0: ending in the middle", MidWorkTests); Run("3.3.0: links that lead home", ClaudeLinkGuardTests); Run("3.3.0: installer, putting it in", Install330); Run("3.3.0: installer, taking it out", Uninstall330); Run("3.3.0: installer, its window", InstallWindow330); Run("3.3.1: gallery size and ctrl zoom", Gallery331); Run("3.3.1: one file out of an archive", Unpack331); Run("3.3.1: closing when done", CloseWindow331); Run("3.3.1: new group guesses", Groups331); Run("3.3.1: setup", Setup331);
        Run("3.1.0 hunt: video editor", Fixes310Editor);
        Run("settings: sections, tips and saving", SettingsSectionsAndSavingTests);
        Run("settings: engine list and animations off", EngineListTests);
        Run("settings: search", SettingsSearchTests);
        Run("settings: kept through a new theme", SettingsKeptTests);
        Run("settings: glass layout", GlassLayoutTests);
        Run("settings: scroll bar handle and picker stacking", SettingsBarAndPickerTests);
        VideoTests();
        Run("web grabber: one extension for Refill and Pour", GrabberTests);
        }
        finally
        {
            Mover.ForceCopy = false;
            try { Directory.Delete(root, true); } catch (Exception ex) { Console.WriteLine("  (couldn't remove temp folder: " + ex.Message + ")"); }
        }
        Console.WriteLine();
        Console.WriteLine(fail == 0 ? "ALL " + pass + " PASSED" + (skipped > 0 ? ", " + skipped + " skipped (screen off)" : "") : fail + " FAILED, " + pass + " passed" + (skipped > 0 ? ", " + skipped + " skipped" : ""));
        return fail == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- offscreen screenshots of the window (fake data in a temp folder)
    static int Render(string outDir)
    {
        Directory.CreateDirectory(outDir);
        dl = Path.Combine(root, "Downloads"); files = Path.Combine(root, "Files"); data = Path.Combine(root, "AppData");
        Directory.CreateDirectory(dl); Directory.CreateDirectory(files);
        Paths.DataDir = data;
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        // Mono can't draw Refill's built-in fonts in controls: use Lexend installed on the machine (copy src/fonts to ~/.fonts)
        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
        {
            AppFonts.UseInstalled("Lexend Medium", "Lexend");
            ImageProbe.Override = p => { using (var b = new Bitmap(p)) return new ImageInfo { Width = b.Width, Height = b.Height, Transparent = Image.IsAlphaPixelFormat(b.PixelFormat) && b.GetPixel(0, 0).A < 255 }; };
        }
        try
        {
            // first run screen
            var blank = new Settings { WatchDownloads = false };
            Shot(new MainWindow(blank, new History(Path.Combine(root, "h0.log")), new Snapshot(Path.Combine(root, "s0.txt"))) { forTest = true }, -1, Path.Combine(outDir, "0-setup.png"));

            var st = new Settings { FilesRoot = files, WatchDownloads = false };
            st.Watch.Add(dl); st.Watch.Add(Path.Combine(root, "Desktop inbox"));
            st.NeverTouch.Add("*invoice*");
            st.Rules.Add(new Rule { BySite = true, Pattern = "nexusmods.com", Kind = Kind.Archives });
            var hist = new History(Path.Combine(data, "history.log"));
            var e = new Engine(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt")));
            e.Sys = new SystemState { RunningSource = () => new string[0], StartupSource = () => new string[0], ShortcutSource = () => new string[0] };
            e.Now = () => DateTime.UtcNow.AddHours(1);
            string[] made =
            {
                Png(dl, "pepe-sad.png", 128, 128, true), Png(dl, "pfp_new.png", 512, 512, false), Png(dl, "Screenshot 2026-11-27 101530.png", 1920, 1080, false),
                Put(dl, "Rocket League 2026.11.26 - 21.10.13.02.DVR - Trim.mp4", "v1"), Put(dl, "lofi beat.mp3", "a1"), Put(dl, "OpenTabletDriver-0.6.8.1_win-x64.zip", "z1"),
                Put(dl, "VideoJaNai-Setup-2.14.2.exe", "MZ"), Put(dl, "AwqatSalaat.WinUI_4.2.3_Release-x64.msi", "m1"), Png(dl, "wallpaper 4k.jpg", 3840, 2160, false),
            };
            foreach (var f in made) { var d = e.Evaluate(f, Mode.SortNow); e.Sort(f, d); }
            var undone = hist.All.First(m => m.Name.StartsWith("lofi"));
            e.Undo(undone.Id);
            // things for Clean up, Left alone and the Gallery (all inside the temp folder)
            string junk = Path.Combine(root, "Junk");
            var oldMsi = Put(junk, "EpicInstaller-18.5.0.msi", new string('m', 4000)); File.SetLastWriteTimeUtc(oldMsi, DateTime.UtcNow.AddDays(-200));
            var exp = Put(junk, "animelist_1786277702_-_15727427.xml.gz", "x"); File.SetLastWriteTimeUtc(exp, DateTime.UtcNow.AddDays(-90));
            Put(junk, "DesktopOK.zip", new string('z', 3000)); Put(Path.Combine(junk, "DesktopOK"), "DesktopOK.exe", "MZ");
            Put(junk, "modmanager.zip", "same bytes"); Put(junk, "modmanager - Copy.zip", "same bytes");
            var tmpf = Put(junk, "7e049926-5a85-4dca-b3b7-d73236afcf9e.tmp", "t"); File.SetLastWriteTimeUtc(tmpf, DateTime.UtcNow.AddDays(-120));
            Directory.CreateDirectory(Path.Combine(junk, "empty stuff"));
            LeftStore.Save(new[]
            {
                new LeftEntry { When = DateTime.UtcNow.AddMinutes(-5), Size = 10, Path = Put(dl, "BeatmapExporter.exe", "MZ"), Why = "a program, not an installer" },
                new LeftEntry { When = DateTime.UtcNow.AddMinutes(-30), Size = 10, Path = Put(dl, "941601 TIN - Ticking.osz", "o"), Why = "not a type Refill sorts" },
                new LeftEntry { When = DateTime.UtcNow.AddHours(-3), Size = 10, Path = Put(dl, "app.py", "p"), Why = "not a type Refill sorts" },
            });
            for (int i = 0; i < 9; i++) Png(Path.Combine(files, "Images", "PFPs"), "pfp" + i + ".png", 200, 200, i % 3 == 0);
            st.Rules.Add(new Rule { BySite = false, Pattern = "*_emote_*.png", Kind = Kind.PFPs });
            st.Rules.Add(new Rule { BySite = true, Pattern = "ppy.sh", Kind = Kind.Archives });
            foreach (var c in CustomType.Suggested) st.Custom.Add(new CustomType { Name = c.Name, Folder = c.Folder, Exts = c.Exts.ToList(), On = c.Name != "JSON backups" });
            Put(junk, "Desktop 2026.07.26 - 22.44.38.36-proj.llc", "llc");

            Action settle = () => { for (int i = 0; i < 40; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(50); } };
            var names = new[] { "home", "downloads", "folders", "gallery", "stats", "rules", "cleanup", "left-alone", "history", "settings" };
            var w = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true, DownloadsForTest = true, CleanRootsForTest = new List<string> { junk } };
            for (int i = 0; i < names.Length; i++) Shot(w, i, Path.Combine(outDir, (i + 1) + "-" + names[i] + ".png"), i == names.Length - 1, settle);
            w = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true };
            Shot(w, 2, Path.Combine(outDir, "3b-folders-bottom.png"), true, () => ((MainWindow)w).ScrollFoldersForTest());
            // Gallery with videos (real clip -> Windows thumbnail) and Pour's folder
            string clipSrc = Fixture("clip.mp4");
            string pourDir = Path.Combine(root, "Poured videos");
            if (clipSrc != null)
            {
                Directory.CreateDirectory(st.TargetDir(Kind.Videos)); Directory.CreateDirectory(Path.Combine(pourDir, "Singles"));
                File.Copy(clipSrc, Path.Combine(st.TargetDir(Kind.Videos), "Rocket League clip.mp4"));
                File.Copy(clipSrc, Path.Combine(st.TargetDir(Kind.Videos), "valorant ace.mp4"));
                File.Copy(clipSrc, Path.Combine(pourDir, "Singles", "song video.mp4"));
            }
            var wg = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true, PourFolderForTest = pourDir };
            Shot(wg, 3, Path.Combine(outDir, "4b-gallery-all.png"), false, () => { settle(); settle(); });
            Shot(wg, -2, Path.Combine(outDir, "4c-gallery-videos.png"), false, () => { wg.GalleryFilterForTest("videos"); settle(); });
            Shot(wg, -2, Path.Combine(outDir, "4d-gallery-pour.png"), true, () => { wg.GalleryFilterForTest("pour"); settle(); });
            // the Downloads chip: everything downloaded, pictures and clips with previews, other files as type tiles
            string dd = Path.Combine(root, "Rendered downloads");
            var dlist = new List<DlItem>();
            var t0 = DateTime.UtcNow;
            void D(string path) => dlist.Add(new DlItem { Id = dlist.Count.ToString(), State = "done", Path = path, Finished = t0.AddMinutes(-dlist.Count) });
            D(Photo(dd, "wallpaper-mountains.png", 640, 360, 20));
            D(Photo(dd, "beach sunset.jpg", 800, 600, 330));
            D(Photo(dd, "IMG_2041.jpg", 600, 800, 200));
            if (clipSrc != null) { string c = Path.Combine(dd, "trailer.mp4"); File.Copy(clipSrc, c); D(c); }
            D(Put(dd, "blender-4.3.0-windows-x64.msi", "x"));
            D(Put(dd, "photos-2024.zip", "PK"));
            D(Put(dd, "invoice-december.pdf", "%PDF"));
            D(Png(dd, "avatar.png", 200, 200, true));
            D(Put(dd, "Lofi Beats Vol 3.flac", "a"));
            D(Put(dd, "budget.xlsx", "x"));
            D(Put(dd, "ubuntu-24.04.1-desktop-amd64.iso", "x"));
            D(Put(dd, "notes.txt", "t"));
            D(Put(dd, "setup-7zip.exe", "MZ"));
            D(Put(dd, "slides.pptx", "x"));
            D(Put(dd, "big-buck-bunny.torrent", "d"));
            D(Put(dd, "thesis-draft.docx", "x"));
            D(Put(dd, "font-pack.ttf", "x"));
            D(Put(dd, "readme", "x"));
            var wd = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true, GalleryDownloadsForTest = dlist };
            Shot(wd, 3, Path.Combine(outDir, "4e-gallery-downloads.png"), true, () => { wd.GalleryFilterForTest("downloads"); settle(); settle(); });
            // the quick player, on screen for a moment so the real video frame is in the capture
            if (clipSrc != null)
                using (var pf = new System.Windows.Forms.Form { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(40, 40), Size = new Size(800, 560), ShowInTaskbar = false, TopMost = true })
                {
                    var vp = new VideoPlayer(Path.Combine(pourDir, "Singles", "song video.mp4"), 1f) { Dock = System.Windows.Forms.DockStyle.Fill };
                    pf.Controls.Add(vp); pf.Show(); vp.Start(); vp.HandleKey(System.Windows.Forms.Keys.M);   // silent
                    for (int i = 0; i < 40; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                    using (var b = new Bitmap(pf.Width, pf.Height))
                    {
                        using (var g = Graphics.FromImage(b)) g.CopyFromScreen(pf.Location, Point.Empty, pf.Size);
                        b.Save(Path.Combine(outDir, "3e-player.png"), ImageFormat.Png);
                    }
                    using (var b = new Bitmap(pf.Width, pf.Height)) { pf.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(outDir, "3f-player-controls.png"), ImageFormat.Png); }
                    vp.Stop(); pf.Controls.Remove(vp); vp.Dispose();
                    string songSrc = Fixture("song.mp3");
                    if (songSrc != null)
                    {
                        string song = Path.Combine(pourDir, "Singles", "lofi beat.mp3"); File.Copy(songSrc, song);
                        vp = new VideoPlayer(song, 1f) { Dock = System.Windows.Forms.DockStyle.Fill };
                        pf.Controls.Add(vp); vp.Start(); vp.HandleKey(System.Windows.Forms.Keys.M);
                        for (int i = 0; i < 40; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                        using (var b = new Bitmap(pf.Width, pf.Height)) { pf.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(outDir, "3g-player-audio.png"), ImageFormat.Png); }
                    }
                    vp.Stop();
                }
            // zoomed: every page at 150% (rebuilt in place, as Ctrl + wheel does), the Gallery and the player too
            var wz = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true, DownloadsForTest = true, CleanRootsForTest = new List<string> { junk }, PourFolderForTest = pourDir };
            Shot(wz, 0, Path.Combine(outDir, "z0-home-100.png"), false);
            wz.SetZoom(150);
            for (int i = 0; i < names.Length; i++) Shot(wz, i, Path.Combine(outDir, "z150-" + (i + 1) + "-" + names[i] + ".png"), false, settle);
            wz.SetZoom(80);
            Shot(wz, 3, Path.Combine(outDir, "z80-gallery.png"), false, settle);
            Shot(wz, 9, Path.Combine(outDir, "z80-settings.png"), false);
            wz.SetZoom(90);
            Shot(wz, 9, Path.Combine(outDir, "z90-settings.png"), false, settle);
            wz.SetZoom(125);
            Shot(wz, 9, Path.Combine(outDir, "z125-settings-narrow.png"), false, () => { wz.ClientSize = new Size(1, 1); settle(); });   // the smallest window it allows
            Shot(wz, 9, Path.Combine(outDir, "z125-settings-narrow-downloads.png"), true, () => { wz.ScrollSettingsForTest(1900); settle(); });
            Theme.Zoom = 1f;
            if (clipSrc != null)
                using (var pf = new System.Windows.Forms.Form { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 40), Size = new Size(1000, 700), ShowInTaskbar = false })
                {
                    var vp = new VideoPlayer(Path.Combine(pourDir, "Singles", "song video.mp4"), 1f) { Dock = System.Windows.Forms.DockStyle.Fill };
                    pf.Controls.Add(vp); pf.Show(); vp.Start(); vp.HandleKey(System.Windows.Forms.Keys.M);
                    for (int i = 0; i < 20; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                    Theme.Zoom = 1.5f; vp.Rescale(1.5f);
                    for (int i = 0; i < 10; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(25); }
                    using (var b = new Bitmap(pf.Width, pf.Height)) { pf.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(outDir, "z150-player.png"), ImageFormat.Png); }
                    vp.Stop(); Theme.Zoom = 1f;
                }
            st.PausedUntil = DateTime.UtcNow.AddHours(1);
            var w2 =new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true };
            Shot(w2, 0, Path.Combine(outDir, "1b-home-paused.png"), false);
            // the side menu folded to its icons
            w2.FoldNav(true);
            Shot(w2, 1, Path.Combine(outDir, "14-menu-folded-downloads.png"), false);
            Shot(w2, 9, Path.Combine(outDir, "14b-menu-folded-settings.png"), false);
            w2.FoldNav(false);
            w2.ShowPageForTest(8); w2.SearchForTest("png");
            Shot(w2, -2, Path.Combine(outDir, "9b-history-search.png"));
            // Settings > Downloads (TorBox / Real-Debrid, the browser extension, Claude)
            var wsd = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true, DownloadsForTest = true };
            Shot(wsd, 9, Path.Combine(outDir, "10b-settings-downloads.png"), false, () => wsd.ScrollSettingsForTest(0));
            Shot(wsd, -2, Path.Combine(outDir, "10c-settings-downloads-2.png"), false, () => wsd.ScrollSettingsForTest(560));
            Shot(wsd, -2, Path.Combine(outDir, "10d-settings-smart-extras.png"), false, () => wsd.ScrollSettingsForTest(830));
            Shot(wsd, -2, Path.Combine(outDir, "10e-settings-browser-keeps.png"), true, () => wsd.ScrollSettingsForTest(1900));
            // the Downloads page in Tiles view, and the Failed filter with a search
            // finished rows point at real pictures, so their previews are real (not the type tiles)
            var rows = MainWindow.SampleDownloads().Where(x => x.State != "done").ToList();
            var tf = DateTime.UtcNow;
            void F(string path, int minsAgo) => rows.Add(new DlItem { Id = "r" + rows.Count, Name = Path.GetFileName(path), Kind = "file", State = "done", Path = path, Size = new FileInfo(path).Length, Finished = tf.AddMinutes(-minsAgo), Added = tf.AddMinutes(-minsAgo - 1) });
            string fin = Path.Combine(root, "Finished downloads");
            F(Photo(fin, "wallpaper-mountains.png", 640, 360, 20), 2);
            F(Photo(fin, "beach sunset.jpg", 800, 600, 330), 5);
            F(Photo(fin, "IMG_2041.jpg", 600, 800, 200), 9);
            F(Put(fin, "Lofi Beats Vol 3.flac", new string('a', 4000)), 30);
            F(Put(fin, "setup-7zip.exe", "MZ" + new string('x', 2000)), 120);
            RowThumbs.InlineForTest = true;
            var wv = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true, DownloadsForTest = true, SampleDownloadsForTest = rows };
            Shot(wv, 1, Path.Combine(outDir, "2f-downloads-finished-previews.png"), false, () => wv.FindForTest("", 2));
            Shot(wv, 1, Path.Combine(outDir, "2g-downloads-finished-tiles.png"), false, () => { wv.SetView("downloads", wv.DownloadListForTest, RowView.Tiles); wv.FindForTest("", 2); });
            wv.SetView("downloads", wv.DownloadListForTest, RowView.Details); wv.FindForTest("", 0);
            Shot(wv, 1, Path.Combine(outDir, "2c-downloads-tiles.png"), false, () => wv.SetView("downloads", wv.DownloadListForTest, RowView.Tiles));
            Shot(wv, 1, Path.Combine(outDir, "2d-downloads-icons.png"), false, () => wv.SetView("downloads", wv.DownloadListForTest, RowView.Icons));
            // the Torrents pill: a magnet running, one handed to qBittorrent
            rows.Add(new DlItem { Id = "tor1", Name = "debian-12.8.0-amd64-netinst", Kind = "torrent", State = "active", Url = "magnet:?xt=urn:btih:c12fe1c06bba254a9dc9f519b335aa7c1367a88a", Size = 663748608, Have = 398458880, Speed = 3400000, Source = "Pasted", Added = tf });
            rows.Add(new DlItem { Id = "tor2", Name = "Big Buck Bunny 1080p", Kind = "qbit", State = "done", Url = "magnet:?xt=urn:btih:dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c", Source = "qBittorrent", Finished = tf.AddMinutes(-12), Added = tf.AddMinutes(-13) });
            Shot(wv, 1, Path.Combine(outDir, "2h-downloads-torrents.png"), false, () => { wv.SetView("downloads", wv.DownloadListForTest, RowView.Details); wv.FindForTest("", 4); });
            Shot(wv, 1, Path.Combine(outDir, "2e-downloads-find.png"), true, () => { wv.SetView("downloads", wv.DownloadListForTest, RowView.Details); wv.FindForTest("", 3); });
            RowThumbs.InlineForTest = false;
            // Downloads before aria2 is installed: the install card
            Shot(new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true }, 1, Path.Combine(outDir, "2b-downloads-install.png"));
            // the Quick Download window and the torrent file picker
            var qst = new Settings { WatchDownloads = true, FilesRoot = files, DlRecent = data };
            var qreq = new DlRequest { Url = "https://cdn.example.com/files/Blender-4.3-windows-x64.msi", Source = "Browser", SizeHint = 362L * 1024 * 1024 };
            Shot(new QuickWindow(qst, qreq, 1f), -2, Path.Combine(outDir, "11-quick-download.png"));
            Shot(new QuickWindow(qst, new DlRequest { Url = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Ubuntu+24.04+Desktop" }, 1f), -2, Path.Combine(outDir, "11b-quick-download-torrent.png"));
            var tfiles = new List<Downloads.TorrentFile>
            {
                new Downloads.TorrentFile { Index = 1, Path = @"Season 1\Episode 01.mkv", Size = 1200L << 20, Selected = true },
                new Downloads.TorrentFile { Index = 2, Path = @"Season 1\Episode 02.mkv", Size = 1180L << 20, Selected = true },
                new Downloads.TorrentFile { Index = 3, Path = @"Season 1\Extras\Behind the scenes.mkv", Size = 640L << 20, Selected = false },
                new Downloads.TorrentFile { Index = 4, Path = "Subtitles.zip", Size = 2L << 20, Selected = true },
                new Downloads.TorrentFile { Index = 5, Path = "Readme.txt", Size = 3 << 10, Selected = false },
            };
            Shot(new PickFilesDialog("Show Season 1", tfiles, 1f), -2, Path.Combine(outDir, "12-pick-files.png"));
            Render202(outDir, st, hist, settle);
            // every drawn icon at 16, 20, 24 and 32 px, in the text colour and the accent
            var glyphs = typeof(Icons).GetField("Paths", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null) as Dictionary<char, string>;
            using (var sheet = new Bitmap(10 * 92, ((glyphs.Count + 9) / 10) * 64))
            {
                using (var g = Graphics.FromImage(sheet))
                {
                    g.Clear(Theme.Bg);
                    int n = 0;
                    foreach (var k in glyphs.Keys)
                    {
                        int x = (n % 10) * 92, y = (n / 10) * 64; n++;
                        int cx = x + 4;
                        foreach (int px in new[] { 16, 20, 24, 32 }) { Icons.Draw(g, k.ToString(), new RectangleF(cx, y + 6, px, px), px == 32 ? Theme.Accent : Theme.Text, px); cx += px + 2; }
                        using (var f = new Font("DejaVu Sans", 7f)) g.DrawString(((int)k).ToString("X4"), f, Brushes.Gray, x + 4, y + 44);
                    }
                }
                sheet.Save(Path.Combine(outDir, "13-icons.png"), ImageFormat.Png);
            }
            // the logo in a few accents (honey = the built-in colours), at 96 / 30 / 16 px
            using (var strip = new Bitmap(5 * 150, 150))
            {
                using (var g = Graphics.FromImage(strip))
                {
                    g.Clear(Theme.Nav);
                    var accents = new[] { Theme.DefaultAccent, Color.FromArgb(76, 168, 255), Color.FromArgb(61, 219, 176), Color.FromArgb(255, 92, 158), Color.FromArgb(200, 200, 200) };
                    for (int i = 0; i < accents.Length; i++)
                    {
                        Theme.SetAccent(accents[i]);
                        Theme.DrawLogo(g, new RectangleF(i * 150 + 27, 8, 96, 96));
                        Theme.DrawLogo(g, new RectangleF(i * 150 + 40, 115, 30, 30));
                        Theme.DrawLogo(g, new RectangleF(i * 150 + 90, 122, 16, 16));
                    }
                    Theme.SetAccent(Theme.DefaultAccent);
                }
                strip.Save(Path.Combine(outDir, "8-logo-accents.png"), ImageFormat.Png);
            }

            // popups
            var host = new PopupHost();
            var one = new PopupItem { Title = "Moved pepe-sad.png to Logos", Sub = "image with transparency", Moves = new List<MoveRecord>(), Seconds = 5 };
            one.Buttons.Add(("Undo", true, () => null)); one.Buttons.Add(("Show", false, () => null));
            var many = new PopupItem { Title = "Moved 4 files", Sub = "to Images, Videos, Installers" };
            many.Buttons.Add(("Undo all", true, () => null));
            var man = new PopupItem { Title = "You moved emote_77.png to PFPs", Sub = "Always do this for files named like emote_*.png?" };
            man.Buttons.Add(("Always", true, () => null));
            int pi = 0;
            foreach (var it in new[] { one, many, man })
            {
                var pop = new Popup(it, host) { StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0) };
                pop.Show();
                for (int i = 0; i < 3; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                using (var b = new Bitmap(pop.Width, pop.Height)) { pop.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(outDir, "7-popup-" + (++pi) + ".png"), ImageFormat.Png); }
                pop.Close();
            }
            // themes: every page in OLED (switched live, as Settings > Theme does), plus a popup and a dialog
            foreach (var tm in new[] { ThemeMode.Oled })
            {
                string tn = Theme.ModeName(tm);
                var wt = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true, DownloadsForTest = true, CleanRootsForTest = new List<string> { junk }, PourFolderForTest = pourDir };
                Shot(wt, 0, Path.Combine(outDir, "t-" + tn + "-0.png"), false);
                wt.SetTheme(tm);
                for (int i = 0; i < names.Length; i++) Shot(wt, i, Path.Combine(outDir, "t-" + tn + "-" + (i + 1) + "-" + names[i] + ".png"), i == names.Length - 1, settle);
                var pop = new Popup(one, host) { StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0) };
                pop.Show();
                for (int i = 0; i < 3; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                using (var b = new Bitmap(pop.Width, pop.Height)) { pop.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(outDir, "t-" + tn + "-popup.png"), ImageFormat.Png); }
                pop.Close();
            }
            Theme.SetMode(ThemeMode.Dark);
            Console.WriteLine("rendered to " + outDir);
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    static void Shot(System.Windows.Forms.Form w, int page, string path, bool close = true, Action before = null)
    {
        w.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
        bool linux = Environment.OSVersion.Platform != PlatformID.Win32NT;   // Mono's DrawToBitmap skips child controls: capture the (virtual) screen instead
        w.Location = linux ? new Point(0, 0) : new Point(-20000, 0);
        if (!w.Visible) w.Show();
        if (page >= 0) ((MainWindow)w).ShowPageForTest(page);
        for (int i = 0; i < 5; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(30); }
        if (before != null) { before(); for (int i = 0; i < 5; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(30); } }
        if (linux)
        {
            w.Activate(); w.Refresh();
            for (int i = 0; i < 5; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(30); }
            var cp = w.PointToScreen(Point.Empty);
            using (var b = new Bitmap(w.ClientSize.Width, w.ClientSize.Height))
            {
                using (var g = Graphics.FromImage(b)) g.CopyFromScreen(cp, Point.Empty, b.Size);
                b.Save(path, ImageFormat.Png);
            }
            if (close) w.Close();
            return;
        }
        using (var b = new Bitmap(w.ClientSize.Width, w.ClientSize.Height))
        {
            var pt = w.PointToScreen(Point.Empty);
            // DrawToBitmap misses some owner-drawn children; draw the client area with each control's own painting
            w.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
            using (var full = new Bitmap(w.Width, w.Height))
            {
                w.DrawToBitmap(full, new Rectangle(0, 0, w.Width, w.Height));
                int ox = pt.X - w.Left, oy = pt.Y - w.Top;
                using (var g = Graphics.FromImage(b)) g.DrawImage(full, -ox, -oy);
            }
            b.Save(path, ImageFormat.Png);
        }
        if (close) w.Close();
    }

    static string only;
    static string[] skip;
    static void Run(string title, Action a)
    {
        if (only != null && (only.StartsWith("=") ? title != only.Substring(1) : title.IndexOf(only, StringComparison.OrdinalIgnoreCase) < 0)) return;   // "=title" runs just that section
        if (skip != null && skip.Any(k => k.Length > 0 && title.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)) { Console.WriteLine(title + "  (skipped)"); return; }
        Console.WriteLine(title);
        int dialogs;
        lock (DarkDialog.OpenedForTest) { DarkDialog.OpenedForTest.Clear(); }
        lock (watch) { section = title; sectionStart = DateTime.UtcNow; lastCheck = "(start of section)"; }
        try { a(); }
        catch (Exception ex) { fail++; Console.WriteLine("  FAIL  crashed: " + ex); }
        finally { lock (watch) section = null; }
        // a dialog that popped up on its own (an error message nobody expected) is a failure, not a silent pass
        lock (DarkDialog.OpenedForTest) { dialogs = DarkDialog.OpenedForTest.Count; foreach (var t in DarkDialog.OpenedForTest) Console.WriteLine("  FAIL  a dialog opened during the tests: " + t); }
        fail += dialogs;
    }

    // ---------------------------------------------------------------- 2.0.2: the suite never hangs
    // On Windows a stray exception inside a click or paint handler shows .NET's "unhandled exception" window, and a
    // dialog opened by a test waits for a click: both froze the run with nothing on screen to say why. Now exceptions
    // reach the test that caused them, dark dialogs close themselves, and a watchdog closes anything else left open
    // after 90 seconds in one section, or ends the run with the section's name after 3 minutes.
    static readonly object watch = new object();
    static string section, lastCheck;
    static DateTime sectionStart;
    static int testThread;
    static System.Threading.Thread testRunner;
    static readonly int stuckAfter = int.TryParse(Environment.GetEnvironmentVariable("REFILL_TEST_STUCK"), out int sa) ? sa : 90;

    // what the tests' thread is doing right now, for a section that hangs
    static string WhereStuck()
    {
        System.Diagnostics.StackTrace t = null;
#pragma warning disable 618
        try { testRunner.Suspend(); try { t = new System.Diagnostics.StackTrace(testRunner, false); } finally { testRunner.Resume(); } } catch (Exception ex) { return "    (" + ex.Message + ")"; }
#pragma warning restore 618
        return string.Join("\n", t.ToString().Split('\n').Take(30));
    }

    static void NoWaiting()
    {
        DarkDialog.NeverWaitForTest = true; MainWindow.TakesDrops = false;
        try { System.Windows.Forms.Application.SetUnhandledExceptionMode(System.Windows.Forms.UnhandledExceptionMode.ThrowException); } catch { }
        System.Windows.Forms.Application.ThreadException += (o, e) => { fail++; Console.WriteLine("  FAIL  unhandled in a window: " + e.Exception); };
        AppDomain.CurrentDomain.UnhandledException += (o, e) => Console.WriteLine("  FAIL  unhandled on another thread: " + e.ExceptionObject);
        testThread = GetCurrentThreadIdSafe(); testRunner = System.Threading.Thread.CurrentThread;
        var dog = new System.Threading.Thread(Watchdog) { IsBackground = true, Name = "test watchdog" };
        dog.Start();
    }

    static void Watchdog()
    {
        string poked = null;
        while (true)
        {
            System.Threading.Thread.Sleep(2000);
            string sec, last; double secs;
            lock (watch) { sec = section; last = lastCheck; secs = (DateTime.UtcNow - sectionStart).TotalSeconds; }
            if (sec == null) { poked = null; continue; }
            if (secs > stuckAfter && poked != sec)
            {
                poked = sec;
                Console.WriteLine("  FAIL  \"" + sec + "\" is stuck after \"" + last + "\"; closing open windows");
                Console.WriteLine(WhereStuck());
                System.Threading.Interlocked.Increment(ref fail);
                CloseThreadWindows();
            }
            if (secs > 180)
            {
                Console.WriteLine("  FAIL  \"" + sec + "\" still stuck after \"" + last + "\"; ending the run");
                Console.WriteLine();
                Console.WriteLine((fail + 1) + " FAILED, " + pass + " passed (run ended early)");
                Console.Out.Flush();
                Environment.Exit(2);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumThreadWindows(int thread, EnumProc cb, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    static int GetCurrentThreadIdSafe()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return 0;
        try { return GetCurrentThreadId(); } catch { return 0; }
    }

    // posts WM_CLOSE to every visible window of the test thread (a message box, the unhandled-exception window, a dialog)
    static void CloseThreadWindows()
    {
        if (testThread == 0) return;
        try { EnumThreadWindows(testThread, (h, l) => { if (IsWindowVisible(h)) PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); return true; }, IntPtr.Zero); }
        catch (Exception ex) { Console.WriteLine("  (couldn't close windows: " + ex.Message + ")"); }
    }

    // ---------------------------------------------------------------- 1.2.0
    static string Fixture(string name)
    {
        for (var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); d != null; d = d.Parent)
        {
            string f = Path.Combine(d.FullName, "fixtures", name);
            if (File.Exists(f)) return f;
        }
        return null;
    }

    static void V130Tests()
    {
        string r = Path.Combine(root, "v130");
        Directory.CreateDirectory(r);
        // settings.ini keeps the zoom; odd values are clamped, "125%" is read too
        string f = Path.Combine(r, "settings.ini");
        Check(new Settings().Zoom == 100, "zoom starts at 100%");
        var a = new Settings { Zoom = 150 }; a.Save(f);
        Check(File.ReadAllText(f).Contains("zoom=150"), "zoom saved in settings.ini");
        Check(Settings.Load(f).Zoom == 150, "zoom read back");
        File.WriteAllText(f, "zoom=999\r\n"); Check(Settings.Load(f).Zoom == 200, "too big: 200%");
        File.WriteAllText(f, "textsize=2\r\nzoom=10\r\n"); Check(Settings.Load(f).Zoom == 80, "too small: 80%");
        File.WriteAllText(f, "zoom=125%\r\n"); Check(Settings.Load(f).Zoom == 130, "an old 125% with a percent sign: Bigger (130)");
        File.WriteAllText(f, "zoom=abc\r\n"); Check(Settings.Load(f).Zoom == 115, "junk: the old default, now Normal");
        File.WriteAllText(f, "zoom=100\r\n"); Check(Settings.Load(f).Zoom == 115 && MainWindow.TextSizeIndex(115) == 1, "old 100%: Normal, so nothing shrinks");
        File.WriteAllText(f, "zoom=150\r\n"); Check(Settings.Load(f).Zoom == 150 && MainWindow.TextSizeIndex(150) == 3, "old 150%: Biggest");
        File.WriteAllText(f, "textsize=2\r\nzoom=100\r\n"); Check(Settings.Load(f).Zoom == 100 && MainWindow.TextSizeIndex(100) == 0, "a size picked since (Small) is kept as it is");

        // keys
        var K = System.Windows.Forms.Keys.Control;
        Check(MainWindow.ZoomKey(K | System.Windows.Forms.Keys.Oemplus) == 1 && MainWindow.ZoomKey(K | System.Windows.Forms.Keys.Shift | System.Windows.Forms.Keys.Oemplus) == 1 && MainWindow.ZoomKey(K | System.Windows.Forms.Keys.Add) == 1, "Ctrl + zooms in");
        Check(MainWindow.ZoomKey(K | System.Windows.Forms.Keys.OemMinus) == -1 && MainWindow.ZoomKey(K | System.Windows.Forms.Keys.Subtract) == -1, "Ctrl - zooms out");
        Check(MainWindow.ZoomKey(K | System.Windows.Forms.Keys.D0) == 2 && MainWindow.ZoomKey(K | System.Windows.Forms.Keys.NumPad0) == 2, "Ctrl 0 resets");
        Check(MainWindow.ZoomKey(System.Windows.Forms.Keys.Oemplus) == 0 && MainWindow.ZoomKey(K | System.Windows.Forms.Keys.Alt | System.Windows.Forms.Keys.Oemplus) == 0 && MainWindow.ZoomKey(K | System.Windows.Forms.Keys.D1) == 0, "other keys left alone");

        // the window rebuilds in place; every page still lays out without overlaps or cut-off controls
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        var w = new MainWindow(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true };
        try
        {
            w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
            var base100 = Overlaps(w);
            w.StepZoom(+1); Check(w.ZoomPercent == 110 && Math.Abs(Theme.Zoom - 1.1f) < 0.001f, "step up: 110%", w.ZoomPercent + "");
            w.SetZoom(125); Check(w.ZoomPercent == 125, "set 125%", w.ZoomPercent + "");
            Check(Settings.Load().Zoom == 125, "the new zoom is saved straight away");
            var z125 = Overlaps(w);
            Check(z125.Count <= base100.Count, "no new overlapping controls at 125%", string.Join("; ", z125.Except(base100)));
            Check(w.ClientSize.Width >= (int)(780 * 1.25f * w.DeviceDpi / 96f) - 2, "window grew to fit the zoom", w.ClientSize + "");
            for (int i = 0; i < 6; i++) w.StepZoom(-1);
            Check(w.ZoomPercent == 80, "steps down to 80% and stops", w.ZoomPercent + "");
            var z80 = Overlaps(w);
            Check(z80.Count <= base100.Count, "no new overlapping controls at 80%", string.Join("; ", z80.Except(base100)));
            w.SetZoom(100); Check(w.ZoomPercent == 100 && Theme.Zoom == 1f, "back to 100%");
            st.Zoom = 150;
            var w2 = new MainWindow(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true };
            Check(Math.Abs(Theme.Zoom - w2.ZoomPercent / 100f) < 0.001f && w2.ZoomPercent >= 100, "a saved zoom is used on the next start", w2.ZoomPercent + "");
            w2.Dispose();
        }
        finally { w.Close(); Theme.Zoom = 1f; }
    }

    static void GalleryDownloadsTests()
    {
        string r = Path.Combine(root, "gallery-downloads"), dl = Path.Combine(r, "Downloads");
        Directory.CreateDirectory(r);
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        var hist = new History(Path.Combine(r, "h.log"));
        var now = DateTime.UtcNow;
        string pic = Png(dl, "photo.png", 40, 30, false), clip = Put(dl, "clip.mp4", "v"), song = Put(dl, "song.flac", "a");
        string exe = Put(dl, "setup-7zip.exe", "MZ"), pdf = Put(dl, "report.pdf", "%PDF"), zip = Put(dl, "pack.zip", "PK"), odd = Put(dl, "data.xyz", "?"), bare = Put(dl, "LICENSE", "l");
        string show = Path.Combine(dl, "Big Show");
        Put(show, "ep1.mkv", "v"); Put(Path.Combine(show, "Extras"), "notes.nfo", "n"); Put(show, "ep2.mkv.aria2", "p"); Put(show, "ep3.mkv.part", "p");
        Put(Path.Combine(dl, "pack"), "inside.txt", "t");   // where pack.zip was unpacked
        // a picture the sorter has moved since it finished
        string gone = Path.Combine(dl, "cat.jpg"), sorted = Png(st.TargetDir(Kind.Images), "cat.png", 20, 20, false);
        var rec = hist.Plan("", Kind.Images, gone, sorted, 4, "test", ""); hist.Done(rec.Id);
        var list = new List<DlItem>
        {
            new DlItem { Id = "1", State = "done", Path = pic, Finished = now.AddMinutes(-1) },
            new DlItem { Id = "2", State = "done", Path = clip, Finished = now.AddMinutes(-2) },
            new DlItem { Id = "3", State = "done", Path = song, Finished = now.AddMinutes(-3) },
            new DlItem { Id = "4", State = "done", Path = exe, Finished = now.AddMinutes(-4) },
            new DlItem { Id = "5", State = "done", Path = pdf, Finished = now.AddMinutes(-5) },
            new DlItem { Id = "6", State = "done", Path = zip, Unzip = "done", Finished = now.AddMinutes(-6) },
            new DlItem { Id = "7", State = "done", Path = odd, Finished = now.AddMinutes(-7) },
            new DlItem { Id = "8", State = "done", Path = bare, Finished = now.AddMinutes(-8) },
            new DlItem { Id = "9", Kind = "torrent", State = "done", Path = show, Finished = now.AddMinutes(-9) },
            new DlItem { Id = "10", State = "done", Path = gone, Finished = now.AddMinutes(-10) },
            new DlItem { Id = "11", State = "done", Path = Path.Combine(dl, "deleted.iso"), Finished = now.AddMinutes(-11) },
            new DlItem { Id = "12", State = "active", Path = Path.Combine(dl, "half.bin"), Added = now },
            new DlItem { Id = "13", State = "done", Path = pic, Finished = now.AddMinutes(-12) },   // the same file twice: shown once
        };
        Put(dl, "half.bin", "h");
        var w = new MainWindow(st, hist, new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true, GalleryDownloadsForTest = list };
        try
        {
            var items = w.GalleryItems("downloads", null);
            var names = items.Select(i => Path.GetFileName(i.Path)).ToList();
            string got = string.Join(",", names);
            Check(items.Count == 12, "every finished download shows, whatever its type", got);
            Check(names.Contains("LICENSE") && names.Contains("data.xyz") && names.Contains("setup-7zip.exe") && names.Contains("pack.zip"), "no exceptions: programs, archives, unknown types, no extension", got);
            Check(names.Contains("ep1.mkv") && names.Contains("notes.nfo"), "a torrent's folder shows each file, subfolders too", got);
            Check(!names.Any(n => n.EndsWith(".aria2") || n.EndsWith(".part")), "never half-done pieces", got);
            Check(names.Contains("inside.txt"), "the folder a zip was unpacked into shows too", got);
            Check(names.Contains("cat.png") && items.First(i => i.Path == sorted).Kind == Kind.Images, "a download the sorter moved is found where it is now", got);
            Check(!names.Contains("deleted.iso") && !names.Contains("half.bin"), "deleted and unfinished downloads are left out", got);
            Check(items.All(i => i.Dl && !i.Pour), "all marked as downloads (browse only)");
            var byName = items.ToDictionary(i => Path.GetFileName(i.Path), i => i);
            Check(!byName["photo.png"].Doc && !byName["photo.png"].Video, "pictures get thumbnails");
            Check(byName["clip.mp4"].Video && !byName["clip.mp4"].Doc && byName["song.flac"].Audio, "videos and songs play in the quick player");
            Check(byName["report.pdf"].Doc && byName["setup-7zip.exe"].Doc && byName["LICENSE"].Doc, "other files get type tiles");
            Check(names.IndexOf("photo.png") < names.IndexOf("clip.mp4") && names.IndexOf("clip.mp4") < names.IndexOf("ep1.mkv"), "newest first", got);
            Check(GalleryItem.IsProgram("a.EXE") && GalleryItem.IsProgram("b.msi") && !GalleryItem.IsProgram("c.pdf"), "programs are known (a click shows them instead of running them)");
            Check(GalleryView.TypeColour("a.pdf") != GalleryView.TypeColour("a.zip") && GalleryView.TypeColour("a.zip") != GalleryView.TypeColour("a.xyz"), "each kind of file has its own colour");
            Check(w.GalleryItems("all", null).All(i => !i.Dl), "All stays as before (sorted files only)");
            var none = new MainWindow(st, hist, new Snapshot(Path.Combine(r, "s2.txt"))) { forTest = true, GalleryDownloadsForTest = new List<DlItem>() };
            try { Check(none.GalleryItems("downloads", null).Count == 0, "nothing downloaded: an empty list"); } finally { none.Dispose(); }
        }
        finally { w.Dispose(); }
    }

    static void PolishTests()
    {
        string r = Path.Combine(root, "polish");
        Directory.CreateDirectory(r);
        string f = Path.Combine(r, "settings.ini");
        Check(new Settings().Smooth && !new Settings().NavFold, "smooth on, menu open by default");
        new Settings { Smooth = false, NavFold = true }.Save(f);
        var back = Settings.Load(f);
        Check(!back.Smooth && back.NavFold, "smooth and menu fold saved and read back");
        File.WriteAllText(f, "theme=dark" + Environment.NewLine);
        Check(Settings.Load(f).Smooth && !Settings.Load(f).NavFold, "older settings: smooth on, menu open");

        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        var w = new MainWindow(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true };
        bool smooth0 = Ux.Smooth;
        try
        {
            w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
            w.ShowPageForTest(9);
            System.Windows.Forms.Application.DoEvents();
            var page = w.SettingsScrollForTest;   // 2.2.0: the section that shows scrolls, inside the Settings page
            var host = w.PageForTest(9);
            var bar = w.BarForTest(9);
            var c = w.ContentForTest;
            Check(bar != null && w.BarForTest(0) == null, "Settings has a slim bar, Home doesn't need one");
            Check(bar != null && bar.MaxForTest > 0 && bar.Visible, "Settings is taller than the window: the slim bar shows");
            int nw = System.Windows.Forms.SystemInformation.VerticalScrollBarWidth;
            Check(bar != null && host.Left + page.Right == w.SettingsColumnForTest.Right + nw && bar.Left <= page.Right - nw && bar.Right >= page.Right, "the white Windows bar is tucked under the slim one");
            Check(bar != null && host.Left + bar.Right == w.ClientSize.Width, "the slim bar sits at the window's edge");
            // (Mono draws scroll bars as child controls and doesn't take them off the client width, so this one is Windows only)
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                Check(host.Left + page.Left + page.ClientSize.Width == w.SettingsColumnForTest.Right, "the page keeps its full width (nothing jumps when the bar comes and goes)");
            Ux.Smooth = false;
            bar.Wheel(-120);
            Check(bar.ValueForTest > 0, "Smooth off: one wheel notch jumps straight down");
            int v1 = bar.ValueForTest;
            Ux.Smooth = true;
            bar.Wheel(-120);
            var until = DateTime.Now.AddSeconds(2);
            while (DateTime.Now < until && bar.ValueForTest < v1 + 10) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(15); }
            Check(bar.ValueForTest > v1, "Smooth on: the wheel glides down");
            until = DateTime.Now.AddMilliseconds(1000);   // the spring has come to rest by then
            while (DateTime.Now < until) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(15); }
            page.AutoScrollPosition = new Point(0, 0);
            page.Refresh();
            System.Windows.Forms.Application.DoEvents();
            Check(bar.ValueForTest == 0 && bar.ShownForTest == 0, "scrolling the page any other way moves the slim bar too");

            // a bigger window: the page grows with it, the bar stays at the edge, and Settings stops at a comfortable width
            w.ClientSize = new Size(w.ClientSize.Width + 700, w.ClientSize.Height + 120);
            System.Windows.Forms.Application.DoEvents();
            var cw = w.ContentForTest;
            Check(host.Top == cw.Top && host.Height == cw.Height && page.Bottom == host.Height, "resized: the page fills the new height");
            Check(host.Left + bar.Right == w.ClientSize.Width, "resized: the slim bar is still at the window's edge");
            Check(w.SettingsColumnForTest.Width <= (int)(1120 * w.ScaleForTest) + 1 && w.SettingsColumnForTest.Width < cw.Width, "wide window: Settings keeps a readable column", w.SettingsColumnForTest.Width + " of " + cw.Width);
            w.ClientSize = new Size(w.ClientSize.Width - 700, w.ClientSize.Height - 120);
            System.Windows.Forms.Application.DoEvents();
            c = w.ContentForTest;

            int left0 = c.Left;
            w.FoldNav(true);
            var c2 = w.ContentForTest;
            Check(st.NavFold && c2.Left < left0 && c2.Width > c.Width, "folded: the pages get the menu's room");
            Check(w.PageForTest(9).Left == c2.Left, "the page moved over with it");
            Check(Settings.Load().NavFold, "folding is saved");
            Check(!w.NamesToggleForTest, "the Settings switch follows the arrow");
            w.FoldNav(false);
            Check(!st.NavFold && w.ContentForTest.Left == left0 && w.NamesToggleForTest, "opened again: back where it was");
        }
        finally { Ux.Smooth = smooth0; w.Close(); w.Dispose(); }
    }

    static void ThemeTests()
    {
        string r = Path.Combine(root, "themes");
        Directory.CreateDirectory(r);
        string f = Path.Combine(r, "settings.ini");
        Check(new Settings().Theme == "dark", "theme starts as Dark");
        var a = new Settings { Theme = "oled" }; a.Save(f);
        Check(File.ReadAllText(f).Contains("theme=oled"), "theme saved in settings.ini");
        Check(Settings.Load(f).Theme == "oled", "theme read back");
        File.WriteAllText(f, "theme=LIGHT" + Environment.NewLine); Check(Settings.Load(f).Theme == "dark", "a saved light theme becomes Dark");
        File.WriteAllText(f, "theme=OLED" + Environment.NewLine); Check(Settings.Load(f).Theme == "oled", "any case is read");
        File.WriteAllText(f, "theme=purple" + Environment.NewLine); Check(Settings.Load(f).Theme == "dark", "junk: Dark");
        File.WriteAllText(f, "accent=#4CA8FF" + Environment.NewLine); Check(Settings.Load(f).Theme == "dark", "no theme line (older settings): Dark");

        // DrinkUIKit's colours (Colors.For in the kit), every theme
        Theme.SetMode(ThemeMode.Dark);
        Check(Theme.Bg == Kit.Rgb(0x1C1C1E) && Theme.Nav == Kit.Rgb(0x18181A) && Theme.P.GCard == Kit.Rgb(0x252528) && Theme.Inner == Kit.Rgb(0x2F2F33)
            && Theme.Text == Kit.Rgb(0xF2F2F2) && Theme.Raised == Kit.Rgb(0x2A2A2E), "Dark: the kit's Dark colours");
        Check(Theme.AccentText == Theme.Accent, "Dark: accent text is the accent");
        Theme.SetMode(ThemeMode.Oled);
        Check(Theme.Bg.ToArgb() == Color.Black.ToArgb() && Theme.Nav.ToArgb() == Color.Black.ToArgb() && Theme.P.GCard == Kit.Rgb(0x0C0C0E) && Theme.Hairline == Kit.Rgb(0x222227), "OLED: pure black, the kit's cards and lines");
        foreach (var m in new[] { ThemeMode.Dark, ThemeMode.Oled })
            Check(Theme.ParseMode(Theme.ModeName(m)) == m, "name round trip " + m);
        // the title bar melts into the page: same colour as the page in every theme, so no separate bar shows above Refill
        foreach (var m in new[] { ThemeMode.Dark, ThemeMode.Oled })
        {
            Theme.SetMode(m);
            Check(Theme.CaptionColor.ToArgb() == Theme.Bg.ToArgb(), "title bar: " + m + " caption is the page's colour (no separate bar)", Theme.CaptionColor + " vs " + Theme.Bg);
        }
        Theme.SetMode(ThemeMode.Dark);

        // switching live: every page is built again in the new colours, nothing left over from Dark, nothing overlapping
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        var w = new MainWindow(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true };
        try
        {
            w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
            var base0 = Overlaps(w);
            w.ShowPageForTest(9);
            var darkBg = Palette.Dark.Bg.ToArgb();
            w.SetTheme(ThemeMode.Oled);
            Check(Theme.Mode == ThemeMode.Oled && st.Theme == "oled", "OLED picked");
            Check(Settings.Load().Theme == "oled", "saved straight away (the watcher's popups follow it)");
            var left = new List<string>();
            Action<System.Windows.Forms.Control> walk = null;
            walk = c => { if (c.BackColor.ToArgb() == darkBg && !c.IsDisposed) left.Add(c.GetType().Name + " '" + c.Text + "'"); foreach (System.Windows.Forms.Control k in c.Controls) walk(k); };
            walk(w);
            Check(left.Count == 0, "no control keeps Dark's background", string.Join("; ", left.Take(5)));
            Check(w.BackColor.ToArgb() == Theme.Bg.ToArgb(), "window background follows");
            Check(w.FormBorderStyle == System.Windows.Forms.FormBorderStyle.Sizable && w.ControlBox && w.MaximizeBox && w.MinimizeBox,
                "title bar: Refill keeps the normal Windows frame, so resize, snap, drag and min/max/close still work");
            var lo = Overlaps(w);
            Check(lo.Count <= base0.Count, "no new overlapping controls on OLED", string.Join("; ", lo.Except(base0)));
            w.SetTheme(ThemeMode.Dark);
            Check(Theme.Mode == ThemeMode.Dark && Overlaps(w).Count <= base0.Count, "back to Dark");
        }
        finally { w.Close(); Theme.SetMode(ThemeMode.Dark); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    // Dec 17, Windows run of 24c1aad: closing the window after a theme switch threw "Dispose() cannot be called while doing
    // CreateHandle()" and the next section hung. A background refresh's follow-up ran on a thread-pool thread (WinForms had
    // put back a plain SynchronizationContext after a DoEvents) and built controls there. This sets up that same state on
    // purpose, with the Convert page built and shown, switches theme, waits for the follow-ups and closes the window.
    static void ThemeConvertCloseTests()
    {
        string r = Path.Combine(root, "theme-convert-close");
        Directory.CreateDirectory(Path.Combine(r, "Files"));
        var keepCtx = System.Threading.SynchronizationContext.Current;
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        st.Cv.On = true;
        MainWindow w = null;
        try
        {
            w = new MainWindow(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true };
            w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
            int before = w.FollowUpsForTest;
            foreach (var m in new[] { ThemeMode.Oled, ThemeMode.Dark, ThemeMode.Oled })
            {
                // what WinForms leaves behind once a DoEvents ends outside Application.Run: "current" means the thread pool
                // (set again right before each page that starts background work: building controls puts WinForms' own back)
                void Plain() => System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Threading.SynchronizationContext());
                w.ShowPageForTest(10);           // Convert: drop zone, queue, chips
                Plain(); w.ShowPageForTest(1);   // Downloads: refreshes its list in the background
                Plain(); w.ShowPageForTest(4);   // Stats: works its numbers out in the background
                w.SetTheme(m);                   // every page built again, Convert included
                Plain(); w.ShowPageForTest(1);
                var wait = DateTime.UtcNow.AddSeconds(5);
                int had = w.FollowUpsForTest;
                while (w.FollowUpsForTest == had && DateTime.UtcNow < wait) System.Threading.Thread.Sleep(10);   // no pumping: a pool thread would show here
            }
            var until = DateTime.UtcNow.AddSeconds(8);
            while (w.FollowUpsForTest < before + 3 && DateTime.UtcNow < until) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(10); }
            for (int i = 0; i < 20; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(10); }
            Check(w.FollowUpsForTest > before, "the background refreshes finished", (w.FollowUpsForTest - before) + " ran");
            Check(w.OffThreadFollowUpsForTest == 0, "their follow-ups ran on the window's own thread, not the thread pool", w.OffThreadFollowUpsForTest + " of " + (w.FollowUpsForTest - before) + " ran elsewhere");
            if (Type.GetType("Mono.Runtime") == null)
            {
                var wrong = new List<string>();
                int me = GetCurrentThreadId();
                void Walk(System.Windows.Forms.Control c)
                {
                    if (c.IsHandleCreated && GetWindowThreadProcessId(c.Handle, out _) != me) wrong.Add(c.GetType().Name + " '" + c.Text + "'");
                    foreach (System.Windows.Forms.Control k in c.Controls) Walk(k);
                }
                Walk(w);
                Check(wrong.Count == 0, "every control's window belongs to the UI thread", string.Join("; ", wrong.Take(5)));
            }
            Exception closing = null;
            try { w.Close(); } catch (Exception ex) { closing = ex; }
            Check(closing == null && w.IsDisposed, "the window closes cleanly after the theme switches", closing?.GetType().Name + ": " + closing?.Message);
        }
        finally
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(keepCtx);
            try { if (w != null && !w.IsDisposed) w.Dispose(); } catch { }
            Theme.SetMode(ThemeMode.Dark);
        }
    }

    // sibling controls on each page that overlap or stick out past the page's right edge
    static List<string> Overlaps(MainWindow w)
    {
        var bad = new List<string>();
        for (int pg = 0; pg < 10; pg++)
        {
            w.ShowPageForTest(pg);
            for (int i = 0; i < 3; i++) System.Windows.Forms.Application.DoEvents();
            var page = w.Controls.Cast<System.Windows.Forms.Control>().FirstOrDefault(c => c.Visible && c is System.Windows.Forms.Panel);
            if (page == null) continue;
            var kids = page.Controls.Cast<System.Windows.Forms.Control>().Where(c => c.Visible).ToList();
            int right = page.ClientSize.Width + 1;
            foreach (var k in kids) if (k.Right > right && !(page is System.Windows.Forms.ScrollableControl sc && sc.AutoScroll && sc.HorizontalScroll.Visible)) bad.Add(pg + ":" + k.GetType().Name + " '" + k.Text + "' past the edge");
            for (int i = 0; i < kids.Count; i++)
                for (int j = i + 1; j < kids.Count; j++)
                    if (kids[i].Bounds.IntersectsWith(kids[j].Bounds)) bad.Add(pg + ":" + kids[i].GetType().Name + " '" + kids[i].Text + "' x " + kids[j].GetType().Name + " '" + kids[j].Text + "'");
        }
        return bad;
    }

    static void V120Tests()
    {
        string r = Path.Combine(root, "v120");
        // Pour's folder: folder= in its settings.ini (env vars expanded), nothing when unset
        string ini = Put(Path.Combine(r, "PourData"), "settings.ini", "accent=#D0644A\r\nfolder=%TEMP%\\Poured\r\n");
        Check(Engine.PourSetting(ini) == Path.Combine(Path.GetTempPath().TrimEnd('\\'), "Poured"), "Pour's folder read from its settings", Engine.PourSetting(ini));
        string ini2 = Put(Path.Combine(r, "PourData2"), "settings.ini", "folder=\r\n");
        Check(Engine.PourSetting(ini2) == null, "an empty folder= means Pour's default");
        Check(Engine.PourSetting(Path.Combine(r, "nope.ini")) == null, "no Pour settings: Pour's default");
        Check(Engine.PourFolder().Length > 0, "Pour's folder always has an answer");

        // Gallery lists: images, Refill's videos, and Pour's videos (subfolders too), never partial downloads
        string fr = Path.Combine(r, "Files"), pour = Path.Combine(r, "Poured videos");
        var st = new Settings { FilesRoot = fr, WatchDownloads = false };
        Png(st.TargetDir(Kind.Images), "photo.png", 40, 30, false);
        Png(st.TargetDir(Kind.PFPs), "me.png", 40, 40, false);
        Put(st.TargetDir(Kind.Videos), "clip one.mp4", "v"); Put(st.TargetDir(Kind.Videos), "clip two.webm", "v");
        Put(st.TargetDir(Kind.Videos), "notes.txt", "t"); Put(st.TargetDir(Kind.Videos), "half.mp4.part", "p");
        Put(st.TargetDir(Kind.Audio), "beat.mp3", "a"); Put(st.TargetDir(Kind.Audio), "readme.txt", "t");
        Put(pour, "top.mkv", "v"); Put(Path.Combine(pour, "Singles"), "song video.mp4", "v"); Put(Path.Combine(pour, "Singles"), "song.mp3", "a");
        Put(Path.Combine(pour, "Singles"), "frag.mp4.part-Frag3", "p");
        var hist = new History(Path.Combine(r, "h.log"));
        var w = new MainWindow(st, hist, new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true, PourFolderForTest = pour };
        try
        {
            var all = w.GalleryItems("all", pour);
            Check(all.Count == 5 && all.Count(i => i.Video) == 3 && all.Count(i => i.Audio) == 1, "All: images, Refill's videos and audio", all.Count + "");
            var au = w.GalleryItems("audio", pour);
            Check(au.Count == 1 && au[0].Audio && au[0].Video && au[0].Kind == Kind.Audio, "Audio chip: songs, playable", au.Count + "");
            Check(all.All(i => !i.Pour), "All leaves Pour's folder to its own chip");
            var vids = w.GalleryItems("videos", pour);
            Check(vids.Count == 2 && vids.All(i => i.Video && i.Kind == Kind.Videos), "Videos: only video files, no .part", string.Join(",", vids.Select(i => Path.GetFileName(i.Path))));
            var pv = w.GalleryItems("pour", pour);
            Check(pv.Count == 3 && pv.All(i => i.Pour && i.Video) && pv.Count(i => i.Audio) == 1, "Pour: its videos and mp3s, subfolders included, no fragments", string.Join(",", pv.Select(i => Path.GetFileName(i.Path))));
            Check(w.GalleryItems("pour", null).Count == 0, "no Pour folder: nothing");
            Check(w.GalleryItems("pfps", pour).Count == 1, "PFPs chip still works");
            Check(GalleryItem.IsVideo("a.MKV") && !GalleryItem.IsVideo("a.png"), "video endings");

            // a Pour subfolder he can't read is skipped; the folders after it still show
            string locked = Path.Combine(pour, "A locked"), later = Path.Combine(pour, "Z later");
            Put(locked, "hidden.mp4", "v"); Put(later, "after.mp4", "v");
            var me = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            var deny = new System.Security.AccessControl.FileSystemAccessRule(me, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
            var acl = Directory.GetAccessControl(locked); acl.AddAccessRule(deny); Directory.SetAccessControl(locked, acl);
            try
            {
                var pl = w.GalleryItems("pour", pour);
                Check(pl.Any(i => Path.GetFileName(i.Path) == "after.mp4") && pl.Count == 4, "Pour: an unreadable subfolder is skipped, the rest still shows", string.Join(",", pl.Select(i => Path.GetFileName(i.Path))));
            }
            finally { acl = Directory.GetAccessControl(locked); acl.RemoveAccessRule(deny); Directory.SetAccessControl(locked, acl); }
        }
        finally { w.Dispose(); }

        // Task Manager's startup switch (StartupApproved\Run): first byte odd = off
        Check(Watcher.ApprovedOff(new byte[] { 3, 0, 0, 0 }) && !Watcher.ApprovedOff(new byte[] { 2, 0, 0, 0 }) && !Watcher.ApprovedOff(new byte[] { 6, 0 }) && !Watcher.ApprovedOff(null) && !Watcher.ApprovedOff(new byte[0]),
            "Task Manager's off switch is read (03 off; 02, 06, missing = on)");

        // the protected list still has Pour's folders, so the sorter leaves them alone
        Check(Engine.DefaultProtected().Any(p => p.EndsWith("\\Pour", StringComparison.OrdinalIgnoreCase)), "Downloads\\Pour still protected");

        // a real clip: Windows' thumbnail, then the player plays it and lets go of the file when closed
        string src = Fixture("clip.mp4");
        if (src == null) { Check(false, "tests\\fixtures\\clip.mp4 is there"); return; }
        string clip = Path.Combine(r, "Play me.mp4");
        File.Copy(src, clip);
        Exception thErr = null; System.Drawing.Bitmap th = null;
        var t = new System.Threading.Thread(() => { try { th = VideoProbe.Thumb(clip, 120); } catch (Exception ex) { thErr = ex; } });
        t.SetApartmentState(System.Threading.ApartmentState.STA); t.Start(); t.Join();
        Check(th != null && Math.Max(th.Width, th.Height) <= 180 && th.Width > th.Height, "video thumbnail from Windows", th == null ? (thErr?.Message ?? "none") : th.Width + "x" + th.Height);
        th?.Dispose();

        using (var form = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0), Size = new Size(640, 480) })
        {
            var p = new VideoPlayer(clip, 1f) { Dock = System.Windows.Forms.DockStyle.Fill };
            form.Controls.Add(p);
            form.Show();
            p.Start();
            p.HandleKey(System.Windows.Forms.Keys.M);   // muted: no tone from the speakers during tests
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!p.Ready && p.Error == null && DateTime.UtcNow < until) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            Check(p.Ready && p.Error == null, "the player opens the clip", p.Error ?? (p.Ready ? "" : "timed out"));
            Check(p.Duration > 15_000_000 && p.Duration < 25_000_000, "and knows it is 2 s long", (p.Duration / 1e7) + " s");
            for (int i = 0; i < 20; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            bool lockedWhilePlaying;
            try { using (new FileStream(clip, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) lockedWhilePlaying = false; } catch (IOException) { lockedWhilePlaying = true; }
            Check(lockedWhilePlaying, "the file is in use while it plays (the check below means something)");
            Check(p.HandleKey(System.Windows.Forms.Keys.Space) && p.HandleKey(System.Windows.Forms.Keys.Right) && !p.HandleKey(System.Windows.Forms.Keys.A), "Space / arrows handled, other keys passed on");
            Check(p.HandleKey(System.Windows.Forms.Keys.Tab) && p.HandleKey(System.Windows.Forms.Keys.Tab | System.Windows.Forms.Keys.Shift) && p.HandleKey(System.Windows.Forms.Keys.Enter),
                "Tab / Shift+Tab / Enter kept from the buttons behind the player");
            p.Stop();
            string moved = Path.Combine(r, "Moved.mp4");
            try { File.Move(clip, moved); Check(true, "closing the player lets go of the file (moved right after)"); }
            catch (Exception ex) { Check(false, "closing the player lets go of the file (moved right after)", ex.Message); }
            p.Dispose();
        }

        // an mp3 plays in the same player (no picture) and is let go of too
        string songSrc = Fixture("song.mp3");
        if (songSrc == null) { Check(false, "tests\\fixtures\\song.mp3 is there"); return; }
        string song = Path.Combine(r, "Song.mp3");
        File.Copy(songSrc, song);
        using (var form = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0), Size = new Size(640, 480) })
        {
            var p = new VideoPlayer(song, 1f) { Dock = System.Windows.Forms.DockStyle.Fill };
            form.Controls.Add(p);
            form.Show();
            p.Start();
            p.HandleKey(System.Windows.Forms.Keys.M);   // muted
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!p.Ready && p.Error == null && DateTime.UtcNow < until) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            if (Environment.GetEnvironmentVariable("CI") != null && p.Error != null && p.Error.Contains("0xC00D36FA")) Skipped("the player opens an mp3", "no audio device on the runner");
            else
            {
                Check(p.Ready && p.Error == null, "the player opens an mp3", p.Error ?? (p.Ready ? "" : "timed out"));
                Check(p.Duration > 15_000_000 && p.Duration < 25_000_000, "and knows it is 2 s long", (p.Duration / 1e7) + " s");
            }
            p.Stop();
            try { File.Move(song, Path.Combine(r, "Moved.mp3")); Check(true, "closing lets go of the mp3"); }
            catch (Exception ex) { Check(false, "closing lets go of the mp3", ex.Message); }
            p.Dispose();
        }
    }

    // ---------------------------------------------------------------- 1.1.0
    static void V110Tests()
    {
        string r = Path.Combine(root, "v110"), d = Path.Combine(r, "data"), w = Path.Combine(r, "dl"), target = Path.Combine(r, "Home", "Refill");
        Directory.CreateDirectory(d);
        string oldFile = Put(w, "already here.png", "x");
        string keepData = Paths.DataDir; Paths.DataDir = d;
        try
        {
            var st = new Settings { WatchDownloads = false };   // never look at the real Downloads in a test
            st.Watch.Add(w);
            st.Save();
            var snap = new Snapshot(Path.Combine(d, "snapshot.txt"));
            var off = new Setup.Doors { Startup = on => { }, Watch = () => { } };
            Setup.Finish(new SetupChoices(target), snap, out _, off); var got = Settings.Load();
            Check(Directory.Exists(target), "the Refill folder is made");
            Check(Paths.Same(got.FilesRoot, target), "and picked as the files folder", got.FilesRoot);
            Check(Paths.Same(Settings.Load().FilesRoot, target), "and saved");
            Check(snap.IsOld(new FileInfo(oldFile)), "files already in a watched folder stay where they are");
            Check(new Snapshot(Path.Combine(d, "snapshot.txt")).Has(w), "the snapshot is saved");
            // a set-up Refill keeps its folder
            var mine = new Settings { FilesRoot = Path.Combine(r, "Mine"), WatchDownloads = false };
            mine.Save();
            Setup.Finish(new SetupChoices(Path.Combine(r, "Other")), snap, out _, off); var again = Settings.Load();
            Check(Paths.Same(again.FilesRoot, Path.Combine(r, "Mine")) && !Directory.Exists(Path.Combine(r, "Other")), "an existing files folder is never replaced");
            Check(Path.GetFileName(Paths.DefaultFilesRoot) == "Refill", "the default folder is called Refill", Paths.DefaultFilesRoot);
        }
        finally { Paths.DataDir = keepData; }
    }

    // ---------------------------------------------------------------- 0.8.0
    static void V080Tests()
    {
        string r = Path.Combine(root, "v080"), fr = Path.Combine(r, "Files"), d = Path.Combine(r, "data");
        Directory.CreateDirectory(d);
        // his settings from 0.7.0 still name the old top-level folders
        var old = new Settings { FilesRoot = fr };
        old.Types[Kind.Logos].Folder = "Logos & Icons"; old.Types[Kind.PFPs].Folder = "PFPs";
        string settingsFile = Path.Combine(d, "settings.ini");
        old.Save(settingsFile);
        var hist = new History(Path.Combine(d, "history.log"));
        string logo = Put(Path.Combine(fr, "Logos & Icons"), "pepe.png", "logo");
        var rec = hist.Plan("", Kind.Logos, Path.Combine(r, "dl", "pepe.png"), logo, 4, "test", "");
        hist.Done(rec.Id);
        var loaded = Settings.Load(settingsFile);
        string keepData = Paths.DataDir; Paths.DataDir = d;
        try { Migrate.IntoImages(loaded, hist); } finally { Paths.DataDir = keepData; }
        string newLogo = Path.Combine(fr, "Images", "Logos & Icons", "pepe.png");
        Check(File.Exists(newLogo) && !Directory.Exists(Path.Combine(fr, "Logos & Icons")), "Logos & Icons moved inside Images");
        Check(loaded.Types[Kind.Logos].Folder == @"Images\Logos & Icons" && loaded.Types[Kind.PFPs].Folder == @"Images\PFPs", "settings point at the new folders (PFPs had no folder yet)");
        Check(Settings.Load(settingsFile).Types[Kind.Logos].Folder == @"Images\Logos & Icons", "and they're saved");
        Check(Paths.Same(hist.Get(rec.Id).To, newLogo), "History follows the move", hist.Get(rec.Id).To);
        Check(Paths.Same(new History(Path.Combine(d, "history.log")).Get(rec.Id).To, newLogo), "also after reading the log again");
        // a second run does nothing
        Migrate.IntoImages(loaded, hist);
        Check(File.Exists(newLogo), "running it again changes nothing");
        // the new place already there: leave it as it was
        var clash = new Settings { FilesRoot = Path.Combine(r, "Files2") };
        clash.Types[Kind.PFPs].Folder = "PFPs";
        Put(Path.Combine(clash.FilesRoot, "PFPs"), "a.png", "a"); Put(Path.Combine(clash.FilesRoot, "Images", "PFPs"), "b.png", "b");
        Migrate.IntoImages(clash, hist);
        Check(clash.Types[Kind.PFPs].Folder == "PFPs" && File.Exists(Path.Combine(clash.FilesRoot, "PFPs", "a.png")), "both there: nothing moved");
        // undo still finds the moved file
        var e = new Engine(loaded, hist, new Snapshot(Path.Combine(d, "snap.txt")));
        e.Sys = new SystemState { RunningSource = () => new string[0], StartupSource = () => new string[0], ShortcutSource = () => new string[0] };
        Check(e.Undo(rec.Id) == null && File.Exists(Path.Combine(r, "dl", "pepe.png")), "Undo works after the move");

        // names shown in the window
        var s2 = new Settings { FilesRoot = fr };
        Check(s2.Name(Kind.PFPs) == "PFPs" && s2.Name(Kind.Logos) == "Logos & Icons" && s2.Name(Kind.Images) == "Images", "type names, not folder paths");
        s2.Types[Kind.PFPs].Folder = @"Media\Avatars";
        Check(s2.Name(Kind.PFPs) == "Avatars", "a renamed folder shows its own name");
        Check(s2.Types[Kind.Other].On, "Other is on by default");

        // rules to his own types survive a save
        var s3 = new Settings { FilesRoot = fr };
        s3.Custom.Add(new CustomType { Name = "osu!", Folder = "osu!", Exts = { ".osz" } });
        s3.Rules.Add(new Rule { BySite = true, Pattern = "ppy.sh", Kind = Kind.Custom, Custom = "osu!" });
        string f3 = Path.Combine(d, "s3.ini"); s3.Save(f3);
        var t3 = Settings.Load(f3);
        Check(t3.Rules.Count == 1 && t3.Rules[0].Kind == Kind.Custom && t3.Rules[0].Custom == "osu!", "a website rule to osu! comes back");

        // the Gallery's "Move to another folder": a move into a folder he picked, with Undo
        string pic = Put(Path.Combine(fr, "Images"), "cat.png", "cat"), other = Path.Combine(r, "Picked");
        Directory.CreateDirectory(other);
        var m = e.Sort(pic, new Decision { Verdict = Verdict.Move, Kind = Kind.Images, Why = "you moved it here" }, "", other);
        Check(m != null && m.State == MoveState.Done && File.Exists(Path.Combine(other, "cat.png")), "moved into the picked folder");
        Check(e.Undo(m.Id) == null && File.Exists(pic), "and Undo puts it back");

        // the rounded menu builds without a window
        using (var menu = Menus.Make(1f))
        {
            menu.Head("Move to", 1f); menu.Item("Images", () => { }, 1f); menu.Sep(1f); menu.Item("A much longer item name here", () => { }, 1f);
            Menus.Even(menu);
            int w = menu.Items[0].Width;
            Check(menu.Items.Count == 4 && menu.Items.Cast<System.Windows.Forms.ToolStripItem>().All(i => i.Width == w) && w >= menu.DisplayRectangle.Width && menu.Width - w <= 4, "rounded menu: rows as wide as the menu", string.Join(",", menu.Items.Cast<System.Windows.Forms.ToolStripItem>().Select(i => i.GetType().Name + ":" + i.Width)) + " want " + w + " menu " + menu.Width + "/" + menu.DisplayRectangle + " h " + menu.Items[1].Height);
        }
    }

    // ---------------------------------------------------------------- helpers
    // a real zip holding these files
    static string Zip(string dir, string name, params (string name, string text)[] files)
    {
        Directory.CreateDirectory(dir);
        string p = Path.Combine(dir, name);
        using (var z = new ZipArchive(File.Create(p), ZipArchiveMode.Create))
            foreach (var f in files)
                using (var w = new StreamWriter(z.CreateEntry(f.name).Open())) w.Write(f.text);
        return p;
    }

    static string Put(string dir, string name, string text = "x")
    {
        Directory.CreateDirectory(dir);
        string p = Path.Combine(dir, name);
        File.WriteAllText(p, text);
        return p;
    }

    // a picture that looks like a photo (sky, sun, hills), so the previews in the renders are plainly real images
    static string Photo(string dir, string name, int w, int h, int hue)
    {
        Directory.CreateDirectory(dir);
        string p = Path.Combine(dir, name);
        Color Hsv(double hh, double ss, double vv)
        {
            hh = ((hh % 360) + 360) % 360; int i = (int)(hh / 60) % 6; double f = hh / 60 - Math.Floor(hh / 60);
            double pp = vv * (1 - ss), q = vv * (1 - f * ss), t = vv * (1 - (1 - f) * ss);
            double r, g, bb;
            switch (i) { case 0: r = vv; g = t; bb = pp; break; case 1: r = q; g = vv; bb = pp; break; case 2: r = pp; g = vv; bb = t; break; case 3: r = pp; g = q; bb = vv; break; case 4: r = t; g = pp; bb = vv; break; default: r = vv; g = pp; bb = q; break; }
            return Color.FromArgb((int)(r * 255), (int)(g * 255), (int)(bb * 255));
        }
        using (var b = new Bitmap(w, h, PixelFormat.Format24bppRgb))
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var sky = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, w, h), Hsv(hue, 0.55, 0.95), Hsv(hue + 40, 0.35, 0.55), 90f)) g.FillRectangle(sky, 0, 0, w, h);
            using (var sun = new SolidBrush(Hsv(hue + 180, 0.25, 1.0))) g.FillEllipse(sun, w * 0.62f, h * 0.14f, h * 0.28f, h * 0.28f);
            using (var far = new SolidBrush(Hsv(hue + 200, 0.45, 0.45)))
                g.FillPolygon(far, new[] { new PointF(0, h * 0.70f), new PointF(w * 0.25f, h * 0.42f), new PointF(w * 0.48f, h * 0.66f), new PointF(w * 0.72f, h * 0.38f), new PointF(w, h * 0.64f), new PointF(w, h), new PointF(0, h) });
            using (var near = new SolidBrush(Hsv(hue + 220, 0.55, 0.25)))
                g.FillPolygon(near, new[] { new PointF(0, h * 0.82f), new PointF(w * 0.35f, h * 0.68f), new PointF(w * 0.6f, h * 0.84f), new PointF(w, h * 0.74f), new PointF(w, h), new PointF(0, h) });
            b.Save(p, name.EndsWith(".jpg") ? ImageFormat.Jpeg : ImageFormat.Png);
        }
        return p;
    }

    static string Png(string dir, string name, int w, int h, bool transparent, bool alphaChannel = true)
    {
        Directory.CreateDirectory(dir);
        string p = Path.Combine(dir, name);
        using (var b = new Bitmap(w, h, alphaChannel ? PixelFormat.Format32bppArgb : PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(b))
            {
                g.Clear(Color.FromArgb(255, 200, 120, 40));
                if (transparent) using (var br = new SolidBrush(Color.FromArgb(0, 0, 0, 0))) { g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy; g.FillRectangle(br, 0, 0, w / 2, h); }
            }
            b.Save(p, name.EndsWith(".jpg") ? ImageFormat.Jpeg : ImageFormat.Png);
        }
        return p;
    }

    static void Mark(string path, string referrer, string host)
    {
        var text = "[ZoneTransfer]\r\nZoneId=3\r\n" + (referrer != null ? "ReferrerUrl=" + referrer + "\r\n" : "") + (host != null ? "HostUrl=" + host + "\r\n" : "");
        Native.WriteStream(path, "Zone.Identifier", Encoding.ASCII.GetBytes(text));
    }

    static Engine NewEngine(out Settings st, string dataName)
    {
        string d = Path.Combine(root, dataName);
        Directory.CreateDirectory(d);
        st = new Settings { FilesRoot = files, WatchDownloads = false, WaitMinutes = 2 };
        st.Watch.Add(dl);
        var e = new Engine(st, new History(Path.Combine(d, "history.log")), new Snapshot(Path.Combine(d, "snapshot.txt")));
        e.Protected = new List<string> { Path.Combine(root, "Pour"), Path.Combine(root, "Claude Projects") };
        // files made from here on carry the real time: a clock left at the run's start would still be "waiting" after a slow earlier section
        if (clock < DateTime.UtcNow) clock = DateTime.UtcNow;
        e.Now = () => clock;
        e.Sys = new SystemState { RunningSource = () => new string[0], StartupSource = () => new string[0], ShortcutSource = () => new string[0] };
        return e;
    }

    // the engine's clock: tests move it forward instead of waiting
    static DateTime clock = DateTime.UtcNow;
    static DateTime Later(int minutes = 3) => clock = clock.AddMinutes(minutes);

    // look at a file, let the quiet time pass, look again (what the watcher does)
    static Decision Ev(Engine e, string p)
    {
        e.Evaluate(p, Mode.Auto);
        Later(3);
        return e.Evaluate(p, Mode.Auto);
    }

    // ---------------------------------------------------------------- tests
    static void SettingsRoundTrip()
    {
        var s = new Settings { FilesRoot = @"C:\Users\Me\Desktop\Files", WaitMinutes = 3.5, On = false, PausedUntil = DateTime.MaxValue, Popups = false, Accent = "#F2C14E", Window = "10,20,880,660" };
        s.Watch.Add(@"D:\Inbox"); s.NeverTouch.Add("*keep*"); s.NeverTouch.Add(@"C:\Stuff");
        s.Rules.Add(new Rule { BySite = true, Pattern = "nexusmods.com", Kind = Kind.Archives });
        s.Rules.Add(new Rule { BySite = false, Pattern = "*_emote*", Kind = Kind.PFPs });
        s.Types[Kind.PFPs].Folder = "Images"; s.Types[Kind.Audio].On = false;
        string f = Path.Combine(data, "settings-test.ini");
        s.Save(f);
        var t = Settings.Load(f);
        Check(t.FilesRoot == s.FilesRoot && t.WaitMinutes == 3.5 && !t.On && t.PausedUntil == DateTime.MaxValue && !t.Popups, "basic values come back");
        Check(t.Watch.SequenceEqual(s.Watch) && t.NeverTouch.SequenceEqual(s.NeverTouch), "lists come back");
        Check(t.Rules.Count == 2 && t.Rules[0].BySite && t.Rules[0].Kind == Kind.Archives && t.Rules[1].Pattern == "*_emote*", "rules come back");
        Check(t.Types[Kind.PFPs].Folder == "Images" && !t.Types[Kind.Audio].On && t.Types[Kind.Logos].Folder == @"Images\Logos & Icons", "type folders and switches come back");
        Check(Settings.Load(Path.Combine(data, "missing.ini")).WaitMinutes == 2, "missing file = defaults");
        var p = new Settings { PausedUntil = new DateTime(2026, 11, 27, 15, 0, 0, DateTimeKind.Utc) };
        p.Save(f);
        Check(Settings.Load(f).PausedUntil == p.PausedUntil, "pause time comes back");
        new Settings { DlQuickCorner = "top-right", MainScreenAt = "1930,-20" }.Save(f);
        Check(Settings.Load(f).DlQuickCorner == "top-right" && Settings.Load(f).MainScreenAt == "1930,-20", "the Quick Download window's corner and Refill's last screen come back");
    }

    static void Names()
    {
        foreach (var n in new[] { "a.crdownload", "Unconfirmed 123456.crdownload", "movie.mp4.part", "x.tmp", "~$report.docx", "~WRL0009.tmp", "v.f137.mp4.part", "setup.exe.fdmdownload", "y.part-Frag12" })
            Check(Classifier.IsPartial(n), "partial: " + n);
        Check(!Classifier.IsPartial("party.mp4") && !Classifier.IsPartial("report.pdf"), "finished names aren't partial");

        foreach (var n in new[] { "CSCI 232 HW.docx", "CSCI232_Final_Report.pdf", "ENGL202_Meeting3_Minutes.pdf", "lecture CSCI-201 slides.png", "MATH 101A notes.jpg" })
            Check(Classifier.HasCourseCode(n), "course code: " + n);
        foreach (var n in new[] { "Rocket League 2026.07.27 - 16.10.13.02.DVR - Trim.mp4", "RTX 4070 review.png", "mp4 tips.png", "Screenshot 2026-09-25 163529.png", "qbittorrent_5.2.3_x64_setup.exe", "DDU v18.1.3.7_setup.exe" })
            Check(!Classifier.HasCourseCode(n), "no course code: " + n);

        foreach (var n in new[] { "Screenshot 2026-09-25 163529.png", "Screen Shot 2026-01-01 at 10.png", "Capture.PNG", "Snip_2.png", "Screenshot_20261101-101010_Discord.jpg" })
            Check(Classifier.LooksLikeScreenshot(n), "screenshot name: " + n);
        Check(!Classifier.LooksLikeScreenshot("cat.png"), "not a screenshot: cat.png");

        Check(Classifier.ByExtension("a.SVG") == Kind.Logos && Classifier.ByExtension("a.ico") == Kind.Logos, "svg/ico = Logos");
        Check(Classifier.ByExtension("a.webp") == Kind.Images && Classifier.ByExtension("a.jfif") == Kind.Images, "webp/jfif = image");
        Check(Classifier.ByExtension("a.mkv") == Kind.Videos && Classifier.ByExtension("a.opus") == Kind.Audio, "video/audio");
        Check(Classifier.ByExtension("a.7z") == Kind.Archives && Classifier.ByExtension("a.gz") == Kind.Archives, "archives");
        Check(Classifier.ByExtension("a.pdf") == Kind.Documents && Classifier.ByExtension("a.docx") == Kind.Documents && Classifier.ByExtension("a.md") == Kind.Documents, "documents");
        Check(Classifier.ByExtension("a.msi") == Kind.Installers && Classifier.ByExtension("a.exe") == Kind.Installers, "installers");
        foreach (var n in new[] { "a.json", "a.py", "a.osz", "a.llc", "a.ttf", "a.dll", "a.ts", "a.winmd", "noext" })
            Check(Classifier.ByExtension(n) == null, "left alone: " + n);

        Check(Zone.HostOf("https://www.nexusmods.com/eldenring/mods/1") == "nexusmods.com" && Zone.HostOf("about:internet") == null, "website from a URL");
        Check(Zone.SiteMatches("bm15.ppy.sh", "ppy.sh") && !Zone.SiteMatches("notppy.sh", "ppy.sh"), "website rule matches subdomains only");
    }

    static void Images()
    {
        string d = Path.Combine(root, "img");
        var t = ImageProbe.Read(Png(d, "t.png", 64, 64, true));
        Check(t != null && t.Width == 64 && t.Transparent, "transparent PNG: seen as transparent", t == null ? "null" : t.Width + " " + t.Transparent);
        var o = ImageProbe.Read(Png(d, "o.png", 512, 512, false));
        Check(o != null && !o.Transparent && o.Width == 512, "opaque PNG with an alpha channel: not transparent");
        var r = ImageProbe.Read(Png(d, "rgb.png", 300, 200, false, false));
        Check(r != null && !r.Transparent && r.Width == 300 && r.Height == 200, "24-bit PNG: size read");
        var big = ImageProbe.Read(Png(d, "big.png", 6000, 4000, true));
        Check(big != null && big.Width == 6000 && big.Transparent, "6000x4000 image read through the scaler");
        var j = ImageProbe.Read(Png(d, "photo.jpg", 1920, 1080, false));
        Check(j != null && j.Width == 1920 && !j.Transparent, "JPEG read");
        string webp = Path.Combine(d, "one.webp");
        File.WriteAllBytes(webp, Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA=="));
        var w = ImageProbe.Read(webp);
        if (w == null && Environment.GetEnvironmentVariable("CI") != null) Skipped("webp read through WIC", "no WebP codec on the runner");
        else Check(w != null && w.Width == 1 && w.Height == 1, "webp read through WIC", w == null ? "this PC has no WebP codec" : "");
        Check(ImageProbe.Read(Put(d, "fake.png", "not an image")) == null, "broken image = null, no crash");

        Check(Classifier.Image("a.png", t).kind == Kind.Logos, "transparent -> Logos & Icons");
        Check(Classifier.Image("a.png", o).kind == Kind.PFPs, "512x512 opaque -> PFPs");
        Check(Classifier.Image("a.png", new ImageInfo { Width = 1400, Height = 1300 }).kind == Kind.PFPs, "1400x1300 -> PFPs (roughly square)");
        Check(Classifier.Image("a.png", new ImageInfo { Width = 2000, Height = 2000 }).kind == Kind.Images, "2000x2000 -> Images (too big for a PFP)");
        Check(Classifier.Image("a.png", new ImageInfo { Width = 1920, Height = 1080 }).kind == Kind.Images, "1920x1080 -> Images");
        Check(Classifier.Image("Screenshot 2026-11-01 101010.png", t).kind == Kind.Images, "screenshot name beats transparency");
        Check(Classifier.Image("a.png", null).kind == Kind.Images, "unreadable image -> Images");
    }

    static void Exes()
    {
        string d = Path.Combine(root, "exe");
        string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
        Check(ExeProbe.Imports(self).Any(x => x.Equals("mscoree.dll", StringComparison.OrdinalIgnoreCase)), "PE imports read (mscoree.dll)");
        string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        if (File.Exists(notepad)) Check(ExeProbe.Imports(notepad).Count > 3, "PE32+ imports read (notepad.exe)");
        Check(ExeProbe.Imports(Put(d, "junk.exe", "MZ not really")).Count == 0, "junk exe: no imports, no crash");

        Check(ExeProbe.IsInstaller(Put(d, "VideoJaNai-Setup-2.14.2.exe", "MZ")), "installer by name: -Setup");
        Check(ExeProbe.IsInstaller(Put(d, "vc_redist.x64.exe", "MZ")), "installer by name: redist");
        Check(ExeProbe.IsInstaller(Put(d, "tool2.exe", "MZ....Nullsoft.NSIS.exehead....")), "installer by NSIS marker");
        Check(ExeProbe.IsInstaller(Put(d, "tool3.exe", "MZ....Inno Setup Setup Data (6.2.0)....")), "installer by Inno marker");
        Check(!ExeProbe.IsInstaller(Put(d, "SpecialK.exe", "MZ just a tool")), "portable tool isn't an installer");
        Check(!ExeProbe.IsFamily(self), "test exe isn't a Pingo app");

        string refill = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(self), @"..\..\..\..\src\bin\Release\net48\Refill.exe"));
        if (File.Exists(refill))
        {
            string renamed = Path.Combine(d, "Refill (2).exe");
            File.Copy(refill, renamed);
            Check(ExeProbe.IsFamily(renamed), "renamed Refill.exe still known by ProductName");
        }
        else Console.WriteLine("  skip  family check (build src first)");

        string copy = Path.Combine(d, "beside", "Real-Setup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(copy));
        File.Copy(self, copy);
        Check(ExeProbe.LocalDll(copy) == null, "no DLL beside it");
        Put(Path.GetDirectoryName(copy), "mscoree.dll", "fake");
        Check(ExeProbe.LocalDll(copy) != null, "DLL it imports sits beside it");
        Put(Path.GetDirectoryName(copy), "libEGL.dll", "fake");
        File.Delete(Path.Combine(Path.GetDirectoryName(copy), "mscoree.dll"));
        Check(ExeProbe.LocalDll(copy) == null, "an unrelated DLL beside it doesn't count");

        Check(SystemState.ExeFromCommand("\"C:\\Program Files\\A\\a.exe\" --tray") == @"C:\Program Files\A\a.exe", "Run value with quotes");
        Check(SystemState.ExeFromCommand(@"C:\Tools\b.exe -silent") == @"C:\Tools\b.exe", "Run value without quotes");
        Check(SystemState.ExeFromCommand("%WINDIR%\\notepad.exe").EndsWith("notepad.exe", StringComparison.OrdinalIgnoreCase), "Run value with %VAR%");
    }

    static void SystemLists()
    {
        string self = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
        Check(SystemState.RunningNow().Any(p => Paths.Same(p, self)), "running list includes this test");
        int n = SystemState.StartupEntries().Count();
        Console.WriteLine("        (start-with-Windows entries found on this PC: " + n + ")");
        Check(true, "start-with-Windows list read without crashing");

        string d = Path.Combine(root, "lnk");
        Directory.CreateDirectory(d);
        string target = Put(Path.Combine(root, "exe2"), "Pinned-Setup.exe", "MZ");
        bool made = SystemState.MakeShortcut(Path.Combine(d, "Pinned.lnk"), target);
        Check(made, "test shortcut made");
        Check(SystemState.ShortcutTargets(new[] { d }).Any(t => Paths.Same(t, target)), "shortcut target read");
    }

    static void Sorting()
    {
        var e = NewEngine(out var st, "data-sort");
        Put(dl, "old-photo.jpg", "old");
        Check(!e.NewFiles(dl).Any(), "first look takes a snapshot, nothing is new");
        string fresh = Png(dl, "logo.png", 64, 64, true);
        var nf = e.NewFiles(dl).ToList();
        Check(nf.Count == 1 && Paths.Same(nf[0], fresh), "only the new file is new");

        var d = e.Evaluate(fresh, Mode.Auto);
        Check(d.Verdict == Verdict.Wait, "brand-new file waits the quiet time", d.ToString());
        Later(1);
        d = e.Evaluate(fresh, Mode.Auto);
        Check(d.Verdict == Verdict.Wait, "still waiting after 1 minute", d.ToString());
        Later(2);
        d = e.Evaluate(fresh, Mode.Auto);
        Check(d.Verdict == Verdict.Move && d.Kind == Kind.Logos, "after 2 quiet minutes: Logos & Icons", d.ToString());

        string growing = Put(dl, "clip.mp4", "1");
        e.Evaluate(growing, Mode.Auto);
        Later(5);
        File.AppendAllText(growing, "more");
        d = e.Evaluate(growing, Mode.Auto);
        Check(d.Verdict == Verdict.Wait && d.Why.Contains("changing"), "growing file waits", d.ToString());
        Later(1);
        Check(e.Evaluate(growing, Mode.Auto).Verdict == Verdict.Wait, "quiet time starts again after it grew");
        Later(2);
        d = e.Evaluate(growing, Mode.Auto);
        Check(d.Verdict == Verdict.Move && d.Kind == Kind.Videos, "then it moves", d.ToString());

        string partial = Put(dl, "big.zip.crdownload");
        Check(Ev(e, partial).Verdict == Verdict.Wait, "partial download waits");
        string locked = Put(dl, "song.mp3", "abc");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            d = Ev(e, locked);
            Check(d.Verdict == Verdict.Wait && d.Why == "in use", "open file waits", d.ToString());
        }
        d = e.Evaluate(locked, Mode.Auto);
        Check(d.Verdict == Verdict.Move && d.Kind == Kind.Audio, "moves once it's closed", d.ToString());

        Func<string, Decision> ev = p => Ev(e, p);
        Check(ev(Put(dl, "notes.pdf", "pdf-notes")).Kind == Kind.Documents, "pdf -> Documents");
        Check(ev(Put(dl, "script.py")).Kind == Kind.Other, "code file -> Other");
        Check(ev(Put(dl, "941601 TIN - Ticking.osz")).Kind == Kind.Other, "unknown type -> Other");
        Check(ev(Png(dl, "CSCI 232 diagram.png", 100, 100, false)).Verdict == Verdict.Move, "course file sorted like any other");
        string hidden = Put(dl, "desktop.ini");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        Check(ev(hidden).Verdict == Verdict.Leave, "hidden/system file left alone");
        Check(ev(Put(Path.Combine(root, "Pour"), "video.mp4")).Verdict == Verdict.Leave, "Pour's folder left alone");
        Check(ev(Put(Path.Combine(root, "Claude Projects", "X"), "a.zip")).Verdict == Verdict.Leave, "Claude Projects left alone");
        st.NeverTouch.Add("*keep*");
        Check(ev(Put(dl, "keep-this.zip")).Why == "on your never-touch list", "never-touch pattern");

        // moving: folders appear only when needed, nothing is overwritten, the download mark stays
        Check(!Directory.Exists(Path.Combine(files, "Audio")), "Audio folder not made before an audio file");
        var moved = e.Sort(fresh, ev(fresh));
        Check(moved != null && moved.State == MoveState.Done && File.Exists(Path.Combine(files, "Images", "Logos & Icons", "logo.png")) && !File.Exists(fresh), "logo.png moved to Logos & Icons");

        Directory.CreateDirectory(Path.Combine(files, "Videos"));
        File.WriteAllText(Path.Combine(files, "Videos", "clip.mp4"), "already here");
        var v = e.Sort(growing, ev(growing));
        Check(v != null && Path.GetFileName(v.To) == "clip (2).mp4" && File.ReadAllText(Path.Combine(files, "Videos", "clip.mp4")) == "already here", "name taken: saved as clip (2).mp4, old one untouched");

        string zip = Put(dl, "mod.zip", "zipdata");
        Mark(zip, "https://www.nexusmods.com/eldenring/mods/1", "https://files.nexus-cdn.com/x.zip");
        d = ev(zip);
        Check(d.Site == "nexusmods.com", "website read from the download mark", d.Site ?? "null");
        var z = e.Sort(zip, d);
        Check(z != null && Native.ReadStream(z.To, "Zone.Identifier") != null, "download mark kept after the move");

        Mover.ForceCopy = true;
        string far = Put(dl, "far.mp3", new string('a', 300000));
        Mark(far, null, "https://example.com/far.mp3");
        var f = e.Sort(far, ev(far));
        Mover.ForceCopy = false;
        Check(f != null && f.State == MoveState.Done && !File.Exists(far) && File.ReadAllText(f.To).Length == 300000, "other-drive path: copied, checked, original removed");
        Check(Native.ReadStream(f.To, "Zone.Identifier") != null, "other-drive path keeps the download mark");
        Check(!Directory.EnumerateFiles(files, "*" + Mover.PartialSuffix, SearchOption.AllDirectories).Any(), "no partial copy left behind");

        // types, rules, switches, duplicates
        Check(ev(Png(dl, "pfp.png", 400, 400, false)).Kind == Kind.PFPs, "square opaque -> PFPs");
        Check(ev(Png(dl, "wall.jpg", 1920, 1080, false)).Kind == Kind.Images, "wide photo -> Images");
        Check(ev(Png(dl, "Screenshot 2026-09-25 163529.png", 64, 64, true)).Kind == Kind.Images, "screenshot -> Images");
        Check(ev(Put(dl, "icon.svg", "<svg/>")).Kind == Kind.Logos, "svg -> Logos & Icons");
        Check(ev(Put(dl, "AwqatSalaat.msi")).Kind == Kind.Installers, "msi -> Installers");
        Check(ev(Put(dl, "Kairos-Setup.exe", "MZ")).Kind == Kind.Installers, "setup exe -> Installers");
        Check(ev(Put(dl, "BeatmapExporter.exe", "MZ tool")).Why == "a program, not an installer", "portable exe left alone");

        st.Rules.Add(new Rule { BySite = false, Pattern = "*_emote*", Kind = Kind.PFPs });
        Check(ev(Png(dl, "pepe_emote_big.png", 2000, 1000, false)).Kind == Kind.PFPs, "name rule beats the image check");
        string osz = Put(dl, "map.osz");
        Mark(osz, null, "https://bm15.ppy.sh/d/1");
        st.Rules.Add(new Rule { BySite = true, Pattern = "ppy.sh", Kind = Kind.Archives });
        d = ev(osz);
        Check(d.Verdict == Verdict.Move && d.Kind == Kind.Archives && d.Why.StartsWith("your rule"), "website rule", d.ToString());

        st.Types[Kind.Audio].On = false;
        Check(ev(Put(dl, "voice.wav")).Why.Contains("turned off"), "turned-off type left alone");
        st.Types[Kind.Audio].On = true;
        st.Types[Kind.PFPs].Folder = "Images";
        var p2 = e.Sort(Png(dl, "pfp2.png", 300, 300, false), ev(Path.Combine(dl, "pfp2.png")));
        Check(p2 != null && Paths.Same(Path.GetDirectoryName(p2.To), Path.Combine(files, "Images")), "two types pointed at one folder");
        st.Types[Kind.PFPs].Folder = "PFPs";

        string dupe = Path.Combine(dl, "mod-again.zip");
        File.Copy(z.To, dupe);
        d = ev(dupe);
        Check(d.Verdict == Verdict.Leave && d.Why.StartsWith("same as mod.zip"), "duplicate of a sorted file left alone", d.ToString());
        Check(ev(z.To).Why == "already sorted", "a file in a type folder isn't sorted again");

        // exe safety
        string inst = Put(dl, "Thing-Setup.exe", "MZ");
        e.Sys.RunningSource = () => new[] { inst };
        Check(ev(inst).Why == "running right now", "running exe left alone");
        e.Sys.RunningSource = () => new string[0];
        e.Sys.StartupSource = () => new[] { inst }; e.Sys.Forget();
        Check(ev(inst).Why == "starts with Windows", "start-with-Windows exe left alone");
        e.Sys.StartupSource = () => new string[0]; e.Sys.ShortcutSource = () => new[] { inst }; e.Sys.Forget();
        Check(ev(inst).Why == "has a shortcut", "exe with a shortcut left alone");
        e.Sys.ShortcutSource = () => new string[0]; e.Sys.Forget();
        Check(ev(inst).Verdict == Verdict.Move, "then it may move");
        string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
        string withDll = Path.Combine(dl, "Real-Setup.exe");
        File.Copy(self, withDll);
        Put(dl, "mscoree.dll", "fake");
        Check(ev(withDll).Why == "needs mscoree.dll next to it", "exe that loads a DLL beside it left alone");
        File.Delete(Path.Combine(dl, "mscoree.dll"));

        st.FilesRoot = "";
        Check(ev(Put(dl, "later.zip")).Why == "no files folder picked yet", "nothing moves before a files folder is picked");
        st.FilesRoot = files;
    }

    static void Undo()
    {
        var e = NewEngine(out var st, "data-undo");
        Func<string, Decision> ev = p => Ev(e, p);
        string a = Put(dl, "undo-me.zip", "1");
        var m = e.Sort(a, ev(a));
        Check(m != null && !File.Exists(a), "moved");
        Check(e.Undo(m.Id) == null && File.Exists(a) && !File.Exists(m.To), "Undo puts it back");
        Check(e.Hist.Get(m.Id).State == MoveState.Undone, "history says undone");
        var d = ev(a);
        Check(d.Verdict == Verdict.Leave && d.Why == "you undid this before", "an undone file is never moved again", d.ToString());
        Check(e.Evaluate(a, Mode.Explicit).Verdict == Verdict.Move, "...unless dropped on the window on purpose");

        string b = Put(dl, "taken.mp4", "first");
        var mb = e.Sort(b, ev(b));
        File.WriteAllText(b, "a new file with the same name");
        Check(e.Undo(mb.Id) == null && File.ReadAllText(Path.Combine(dl, "taken (2).mp4")) == "first" && File.ReadAllText(b) == "a new file with the same name", "Undo never overwrites: back as taken (2).mp4");

        string c = Put(dl, "gone.mp4", "x");
        var mc = e.Sort(c, ev(c));
        File.Delete(mc.To);
        string err = e.Undo(mc.Id);
        Check(err != null && err.Contains("isn't in"), "Undo of a file that's gone explains why", err ?? "");

        var h2 = new History(Path.Combine(root, "data-undo", "history.log"));
        Check(h2.Get(m.Id)?.State == MoveState.Undone && h2.Get(mb.Id)?.State == MoveState.Undone, "a second reader (the other process) sees the same history");

        string t1 = Put(dl, "today1.mp4", "1"), t2 = Put(dl, "today2.mp3", "2");
        e.Sort(t1, ev(t1)); e.Sort(t2, ev(t2));
        e.Now = () => DateTime.UtcNow;
        int n = e.UndoToday(out var errs);
        Check(n == 2 && File.Exists(t1) && File.Exists(t2), "Undo today", n + " " + string.Join(";", errs));
    }

    static void SortNow()
    {
        string folder = Path.Combine(root, "OldDownloads");
        var e = NewEngine(out var st, "data-now");
        st.Watch.Add(folder);
        Png(folder, "old-pfp.png", 256, 256, false);
        Put(folder, "old-setup.msi", "msi");
        Put(folder, "old-notes.pdf", "pdf");
        Put(folder, "old-script.py", "py");
        Put(folder, "old-clip.mp4", "mp4");
        Directory.CreateDirectory(Path.Combine(folder, "a folder"));
        Put(Path.Combine(folder, "a folder"), "inside.mp4");
        foreach (var f in Directory.GetFiles(folder)) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-5));
        foreach (var f in Directory.GetFiles(folder)) File.SetCreationTimeUtc(f, DateTime.UtcNow.AddDays(-5));
        e.NewFiles(folder);
        Check(!e.NewFiles(folder).Any(), "old files aren't new");
        e.Now = () => DateTime.UtcNow;
        string batch = e.SortFolderNow(folder, out var moved, out int waiting);
        Check(moved.Count == 5 && moved.All(x => x.Batch == batch), "Sort this folder now moved 5 old files in one batch", moved.Count + " moved, " + waiting + " waiting");
        Check(File.Exists(Path.Combine(files, "Other", "old-script.py")) && File.Exists(Path.Combine(folder, "a folder", "inside.mp4")) && File.Exists(Path.Combine(files, "Documents", "old-notes.pdf")), "pdf went to Documents, code file to Other; folder contents stayed");
        int back = e.UndoBatch(batch, out var errs);
        Check(back == 5 && File.Exists(Path.Combine(folder, "old-pfp.png")) && File.Exists(Path.Combine(folder, "old-clip.mp4")), "one Undo puts the whole batch back", back + " " + string.Join(";", errs));
    }

    static void Recovery()
    {
        string d = Path.Combine(root, "data-crash");
        var h = new History(Path.Combine(d, "history.log"));
        string src1 = Put(dl, "crash1.zip", "1"), dst1 = Path.Combine(files, "Archives", "crash1.zip");
        var p1 = h.Plan("", Kind.Archives, src1, dst1, 1, "archive", null);           // crashed before the move
        string src2 = Path.Combine(dl, "crash2.zip"), dst2 = Put(Path.Combine(files, "Archives"), "crash2.zip", "2");
        var p2 = h.Plan("", Kind.Archives, src2, dst2, 1, "archive", null);           // crashed after the move
        string src3 = Put(dl, "crash3.zip", "33"), dst3 = Put(Path.Combine(files, "Archives"), "crash3.zip", "33");
        var p3 = h.Plan("", Kind.Archives, src3, dst3, 2, "archive", null);           // crashed after a cross-drive copy
        string dst4 = Path.Combine(files, "Archives", "crash4.zip");
        string src4 = Put(dl, "crash4.zip", "4");
        Put(Path.Combine(files, "Archives"), "crash4.zip" + Mover.PartialSuffix, "half");
        var p4 = h.Plan("", Kind.Archives, src4, dst4, 1, "archive", null);           // crashed mid copy

        var after = new History(Path.Combine(d, "history.log"));
        int n = after.Recover();
        Check(n == 4, "4 unfinished moves found after a crash", n.ToString());
        Check(after.Get(p1.Id).State == MoveState.Failed && File.Exists(src1), "not moved yet: marked not done, file in place");
        Check(after.Get(p2.Id).State == MoveState.Done && File.Exists(dst2), "already moved: marked done");
        Check(after.Get(p3.Id).State == MoveState.Failed && File.Exists(src3) && !File.Exists(dst3), "copied twice: Refill's copy removed, original kept");
        Check(after.Get(p4.Id).State == MoveState.Failed && File.Exists(src4) && !File.Exists(dst4 + Mover.PartialSuffix), "half copy removed, original kept");
        Check(new History(Path.Combine(d, "history.log")).Recover() == 0, "nothing left to recover the second time");

        string hl = Path.Combine(d, "history.log");
        File.AppendAllText(hl, "P\tbroken line without tabs");
        Check(new History(hl).All.Count == 4, "a half-written last line is ignored");
    }

    static void Fixes()
    {
        Check(Engine.NamePattern("pepe_emote_123.png") == "pepe_emote_*.png", "name pattern: numbers become *", Engine.NamePattern("pepe_emote_123.png"));
        Check(Engine.NamePattern("Rocket League 2026.11.26 - 21.10.13.02.DVR - Trim.mp4") == "Rocket League *.DVR - Trim.mp4", "name pattern for a game clip", Engine.NamePattern("Rocket League 2026.11.26 - 21.10.13.02.DVR - Trim.mp4"));
        Check(Engine.NamePattern("12345.jpg") == "12345.jpg", "only numbers: name kept");
        Check(Engine.SuggestRule(new MoveRecord { To = @"C:\x\a.zip", Site = "nexusmods.com" }, Kind.Archives).BySite, "site known: rule by website");

        var e = NewEngine(out var st, "data-fix");
        Func<string, Decision> ev = p => Ev(e, p);
        string big = Png(dl, "emote_77.png", 2000, 900, false);
        var m = e.Sort(big, ev(big));
        Check(m != null && m.Kind == Kind.Images, "sorted as an image first");
        var m2 = e.MoveTo(m, Kind.PFPs);
        Check(m2 != null && m2.State == MoveState.Done && File.Exists(Path.Combine(files, "Images", "PFPs", "emote_77.png")) && !File.Exists(m.To), "Move to… PFPs");
        Check(e.Undo(m2.Id) == null && File.Exists(m.To), "Undo of Move to… puts it back in Images");

        // he moves a sorted file himself in Explorer
        string clip = Put(dl, "manual.mp4", "manual-move");
        var mc = e.Sort(clip, ev(clip));
        Directory.CreateDirectory(Path.Combine(files, "Audio"));
        string mine = Path.Combine(files, "Audio", "manual.mp4");
        File.Move(mc.To, mine);
        var found = e.FindManualMoves(TimeSpan.FromDays(1));
        Check(found.Count == 1 && found[0].kind == Kind.Audio && Paths.Same(found[0].now, mine), "his own move to Audio noticed", found.Count.ToString());
        e.RecordManual(found[0].rec, found[0].now, found[0].kind);
        Check(e.FindManualMoves(TimeSpan.FromDays(1)).Count == 0, "noticed only once");
    }

    [System.Runtime.InteropServices.DllImport("winsqlite3.dll")] static extern int sqlite3_open(byte[] f, out IntPtr db);
    [System.Runtime.InteropServices.DllImport("winsqlite3.dll")] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, IntPtr err);
    [System.Runtime.InteropServices.DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);
    static byte[] Z(string s) => Encoding.UTF8.GetBytes(s + "\0");

    static void FdmCheck()
    {
        // a fake FDM database with the same columns Refill reads
        string dbFile = Path.Combine(root, "fdm test", "db.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(dbFile));
        Check(sqlite3_open(Z(dbFile), out IntPtr db) == 0, "fake FDM database made");
        string dir = dl.Replace('\\', '/');
        string blobName = BitConverter.ToString(Encoding.BigEndianUnicode.GetBytes("bigfile.zip")).Replace("-", "");
        sqlite3_exec(db, Z("create table downloads (destinationPath text, title text, files blob, finishedTime integer, cookies text);" +
            "insert into downloads values ('" + dir + "', 'something', x'0000000A" + blobName + "', null, 'secret');" +
            "insert into downloads values ('" + dir + "', 'done.zip', null, 1792240807767, null);" +
            "insert into downloads values ('C:/Other', 'other.zip', null, null, null);"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        sqlite3_close(db);
        string keep = Fdm.DbPath;
        Fdm.DbPath = dbFile;
        try
        {
            Check(Fdm.IsUnfinished(Path.Combine(dl, "bigfile.zip")), "unfinished FDM download found by its file name");
            Check(!Fdm.IsUnfinished(Path.Combine(dl, "done.zip")), "finished FDM download isn't held");
            Check(!Fdm.IsUnfinished(Path.Combine(dl, "other.zip")), "same name in another folder isn't held");
            var e = NewEngine(out var st, "data-fdm");
            e.UnfinishedDownload = Fdm.IsUnfinished;
            string f = Put(dl, "bigfile.zip", "partly");
            Check(Ev(e, f).Why == "download manager isn't done", "engine waits for FDM");
        }
        finally { Fdm.DbPath = keep; }
    }

    static void CleanupTests()
    {
        string j = Path.Combine(root, "cleanjunk"), sorted = Path.Combine(root, "cleanfiles");
        var st = new Settings { FilesRoot = sorted, WatchDownloads = false };
        DateTime now = DateTime.UtcNow;
        void Old(string p, int days) { if (Directory.Exists(p)) Directory.SetLastWriteTimeUtc(p, now.AddDays(-days)); else File.SetLastWriteTimeUtc(p, now.AddDays(-days)); }

        string oldMsi = Put(j, "old.msi", "msi"); Old(oldMsi, 40);
        string newMsi = Put(j, "new.msi", "msi2");
        string oldSetup = Put(j, "Thing-Setup.exe", "MZ"); Old(oldSetup, 45);
        string tool = Put(j, "SpecialK.exe", "MZ tool"); Old(tool, 400);
        string exp = Put(j, "animelist_1_-_2.xml.gz", "e"); Old(exp, 60);
        string expDir = Path.Combine(j, "animelist_1_-_2.xml"); Put(expDir, "animelist.xml", "x"); Old(expDir, 60);
        string expNew = Put(j, "animelist_9_-_9.xml.gz", "n");
        string zip = Zip(j, "DesktopOK.zip", ("DesktopOK.exe", "MZ")); Put(Path.Combine(j, "DesktopOK"), "DesktopOK.exe", "MZ");
        string zip2 = Zip(j, "LosslessCut-win-x64 (1).zip", ("LosslessCut-win-x64/a.txt", "a")); Put(Path.Combine(j, "LosslessCut-win-x64"), "a.txt", "a");
        // folders that only share the zip's name: other files, a file missing, another size
        string other = Zip(j, "Photos.zip", ("cat.jpg", "cat")); Put(Path.Combine(j, "Photos"), "dog.jpg", "dog");
        string half = Zip(j, "Album.zip", ("1.mp3", "a"), ("2.mp3", "b")); Put(Path.Combine(j, "Album"), "1.mp3", "a");
        string changed = Zip(j, "Game.zip", ("run.exe", "new build")); Put(Path.Combine(j, "Game"), "run.exe", "old");
        string junk = Put(j, "Broken.zip", "not a zip"); Put(Path.Combine(j, "Broken"), "a.txt", "a");
        string lone = Put(j, "lonely.zip", "lonely");
        Directory.CreateDirectory(Path.Combine(j, "emptyzip"));
        string emptyZip = Put(j, "emptyzip.zip", "ez");
        string keep = Put(Path.Combine(sorted, "Archives"), "mod.zip", "duplicate bytes");
        string dupe = Put(j, "mod (1).zip", "duplicate bytes");
        string part = Put(j, "big.zip.crdownload", "half"); Old(part, 3);
        string freshPart = Put(j, "now.mp4.part", "half");
        string empty = Path.Combine(j, "ABDM"); Directory.CreateDirectory(Path.Combine(empty, "Music"));
        string hiddenTmp = Put(j, "~WRL0009.tmp", "w"); Old(hiddenTmp, 30); File.SetAttributes(hiddenTmp, FileAttributes.Hidden);
        string pourDir = Path.Combine(j, "Pour"); Directory.CreateDirectory(pourDir);
        string never = Put(j, "keep-invoice.msi", "k"); Old(never, 90); st.NeverTouch.Add("*invoice*");

        var found = Cleanup.Scan(st, new[] { j, Path.Combine(sorted, "Archives") }, new List<string> { pourDir }, now);
        Func<string, Suggestion> F = p => found.FirstOrDefault(x => Paths.Same(x.Path, p));
        Check(F(oldMsi)?.Category == Cleanup.Installers && F(oldSetup)?.Category == Cleanup.Installers, "old installers suggested");
        Check(F(newMsi) == null && F(tool) == null, "new installers and portable tools aren't");
        Check(F(exp)?.Category == Cleanup.Exports && F(expDir)?.Category == Cleanup.Exports && F(expDir).IsDir && F(expNew) == null, "old animelist exports (file and folder) suggested, new one isn't");
        Check(F(zip)?.Category == Cleanup.Unpacked && F(zip2)?.Category == Cleanup.Unpacked, "zips with their unpacked folder suggested (also \"name (1).zip\")");
        Check(F(other) == null && F(half) == null && F(changed) == null && F(junk) == null, "a folder that only shares the zip's name doesn't count as unpacked");
        Check(F(lone) == null && F(emptyZip) == null, "zips without a filled folder beside them aren't");
        Check(F(dupe)?.Category == Cleanup.Duplicates && F(keep) == null, "duplicate suggested, the sorted copy kept");
        Check(F(part)?.Category == Cleanup.Leftovers && F(freshPart) == null, "old partial download suggested, a fresh one isn't");
        Check(F(empty)?.Category == Cleanup.Leftovers && F(empty).IsDir, "folder with only empty folders inside suggested");
        Check(F(hiddenTmp) == null && F(pourDir) == null && F(never) == null, "hidden files, protected folders and never-touch skipped");
        Check(found.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == found.Count, "nothing suggested twice");
        Check(!Directory.Exists(Path.Combine(sorted, "Archives")) || F(Path.Combine(sorted, "Archives")) == null, "a type folder is never suggested as empty");

        // settings: the export names are saved, and an empty list stays empty
        string sf = Path.Combine(data, "settings-cleanup.ini");
        var s1 = new Settings(); s1.CleanupPatterns = new List<string> { "a*", "b*" }; s1.Save(sf);
        Check(Settings.Load(sf).CleanupPatterns.SequenceEqual(new[] { "a*", "b*" }), "clean-up names saved");
        s1.CleanupPatterns.Clear(); s1.Save(sf);
        Check(Settings.Load(sf).CleanupPatterns.Count == 0, "an emptied list stays empty");
        Check(new Settings().CleanupPatterns.Contains("animelist_*.xml*"), "animelist exports are in the list by default");

        // left alone: recorded, updated, gone files dropped, forgotten
        string lf = Path.Combine(root, "left-test.txt");
        string a = Put(dl, "left-a.py", "a"), b = Put(dl, "left-b.osz", "b");
        LeftStore.Save(new[] { new LeftEntry { When = now, Size = 1, Path = a, Why = "not a type Refill sorts" }, new LeftEntry { When = now.AddMinutes(-1), Size = 1, Path = b, Why = "x\ty" } }, lf);
        var back = LeftStore.Load(lf);
        Check(back.Count == 2 && back[0].Path == a && back[1].Why == "x y", "left-alone list saved and read");
        Check(!LeftStore.Worth("hidden or system file") && LeftStore.Worth("a program, not an installer"), "boring reasons aren't listed");

        var thumb = ImageProbe.Thumb(Png(Path.Combine(root, "th"), "t.png", 800, 400, true), 120);
        Check(thumb != null && thumb.Width == 120 && thumb.Height == 60, "gallery thumbnail made (120x60)");
        thumb?.Dispose();

        var recs = new List<MoveRecord>
        {
            new MoveRecord { State = MoveState.Done, When = now, Kind = Kind.Images, Site = "x.com" },
            new MoveRecord { State = MoveState.Done, When = now.AddDays(-10), Kind = Kind.Images, Site = "x.com" },
            new MoveRecord { State = MoveState.Done, When = now.AddDays(-40), Kind = Kind.Videos },
            new MoveRecord { State = MoveState.Undone, When = now, Kind = Kind.Audio },
        };
        var sd = MainWindow.MakeStats(recs, new Settings { FilesRoot = sorted });
        // the week starts on Monday and the month on the 1st, so a record 10 days old is in the month only some days
        int month = now.AddDays(-10).ToLocalTime().Month == DateTime.Now.Month ? 2 : 1;
        Check(sd.Week == 1 && sd.Month == month && sd.Total == 3 && sd.Undone == 1, "stats: week / month / all time / undone");
        Check(sd.Sites.Count == 1 && sd.Sites[0].value == 2 && sd.Types[0].label == "Images" && sd.Weeks.Count == 8, "stats: sites, types, 8 weeks");
    }

    static void CustomTypes()
    {
        Check(CustomType.ParseExts("osz .OSK, *.osr  ").SequenceEqual(new[] { ".osz", ".osk", ".osr" }), "endings read from free text");
        var packed = new CustomType { Name = "osu!", Folder = "osu!", Exts = { ".osz", ".osk" }, On = false }.Pack();
        var back = CustomType.Unpack(packed);
        Check(back != null && back.Name == "osu!" && !back.On && back.Exts.Count == 2, "custom type packs and unpacks", packed);

        var e = NewEngine(out var st, "data-custom");
        st.Custom.Add(new CustomType { Name = "osu!", Folder = "osu!", Exts = { ".osz", ".osk", ".osr" } });
        st.Custom.Add(new CustomType { Name = "Fonts", Folder = "Fonts", Exts = { ".ttf", ".otf" } });
        st.Custom.Add(new CustomType { Name = "JSON backups", Folder = "Backups", Exts = { ".json" }, On = false });
        string sf = Path.Combine(data, "settings-custom.ini"); st.Save(sf);
        Check(Settings.Load(sf).Custom.Count == 3 && !Settings.Load(sf).FindCustom("JSON backups").On, "custom types saved in settings.ini");

        string osz = Put(dl, "941601 TIN - Ticking.osz", "beatmap");
        var d = Ev(e, osz);
        Check(d.Verdict == Verdict.Move && d.Kind == Kind.Custom && d.Custom == "osu!", "osz -> osu! (his type)", d.ToString());
        var m = e.Sort(osz, d);
        Check(m != null && File.Exists(Path.Combine(files, "osu!", "941601 TIN - Ticking.osz")), "sorted into the osu! folder");
        var reread = new History(Path.Combine(root, "data-custom", "history.log")).Get(m.Id);
        Check(reread.Kind == Kind.Custom && reread.Custom == "osu!", "history remembers the type name");
        Check(Ev(e, m.To).Why == "already sorted", "a file in his type's folder isn't sorted again");
        Check(e.Undo(m.Id) == null && File.Exists(osz), "Undo works for his types");

        Check(Ev(e, Put(dl, "SF-Arabic.ttf", "font")).Custom == "Fonts", "fonts -> Fonts");
        Check(Ev(e, Put(dl, "zzz-rngmoe-backup.json", "{}")).Kind == Kind.Other, "a type switched off falls back to the usual rules (json -> Other)");
        st.Custom.Add(new CustomType { Name = "Docs2", Folder = "Docs2", Exts = { ".pdf" } });
        Check(Ev(e, Put(dl, "paper.pdf", "pdf2")).Custom == "Docs2", "his type beats a built-in type");
        st.Rules.Add(new Rule { BySite = false, Pattern = "paper2*", Kind = Kind.Documents });
        Check(Ev(e, Put(dl, "paper2.pdf", "pdf3")).Kind == Kind.Documents, "a rule beats his type");

        string img = Png(dl, "move-me.png", 300, 300, false);
        var mi = e.Sort(img, Ev(e, img));
        var mo = e.MoveTo(mi, Kind.Custom, "Fonts");
        Check(mo != null && mo.State == MoveState.Done && File.Exists(Path.Combine(files, "Fonts", "move-me.png")), "Move to… one of his types");

        string llc = Put(dl, "Desktop 2026.07.26 - 22.44.38.36-proj.llc", "llc");
        var found = Cleanup.Scan(new Settings { FilesRoot = files, WatchDownloads = false }, new[] { dl }, new List<string>(), DateTime.UtcNow);
        var s = found.FirstOrDefault(x => Paths.Same(x.Path, llc));
        Check(s != null && s.Category == Cleanup.Lossless && !s.Checked, "LosslessCut project suggested, unticked");
    }

    static void FolderTests()
    {
        string inbox = Path.Combine(root, "FolderInbox");
        Directory.CreateDirectory(inbox);
        string oldDir = Path.Combine(inbox, "MHWILDS mods"); Put(oldDir, "mod.txt", "m");
        var e = NewEngine(out var st, "data-folders");
        st.Watch.Clear(); st.Watch.Add(inbox);
        e.Protected.Add(Path.Combine(inbox, "Pour"));

        // a snapshot from before folders were sorted (no "#D" line): the first look only learns the folders
        File.WriteAllText(Path.Combine(root, "data-folders", "snapshot.txt"), "#" + Paths.Full(inbox) + "\r\n");
        e.Snap = new Snapshot(Path.Combine(root, "data-folders", "snapshot.txt"));
        Check(!e.NewDirs(inbox).Any() && e.Snap.HasDirs(inbox), "old snapshot: folders already there are learned, not moved");
        Check(!e.NewDirs(inbox).Any(), "the old folder stays old");

        string fresh = Path.Combine(inbox, "DesktopOK"); Put(fresh, "DesktopOK.exe", "MZ"); Put(fresh, "readme.txt", "r");
        Check(e.NewDirs(inbox).Count() == 1, "a new folder is noticed");
        var d = Ev(e, fresh);
        Check(d.Verdict == Verdict.Move && d.Kind == Kind.Folders, "finished new folder -> Folders", d.ToString());

        Put(fresh, "more.txt", "growing");
        Check(e.Evaluate(fresh, Mode.Auto).Verdict == Verdict.Wait, "a file added inside: waits again");
        Check(Ev(e, fresh).Verdict == Verdict.Move, "then quiet again: moves");

        string half = Path.Combine(inbox, "Extracting"); Put(half, "big.bin.part", "x");
        Check(Ev(e, half).Verdict == Verdict.Wait, "folder with an unfinished file waits");
        string locked = Path.Combine(inbox, "Locked"); string lf = Put(locked, "open.bin", "x");
        using (new FileStream(lf, FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(Ev(e, locked).Why == "in use", "folder with a file still open waits");
        string empty = Path.Combine(inbox, "Empty"); Directory.CreateDirectory(Path.Combine(empty, "sub"));
        Check(Ev(e, empty).Why == "empty folder", "empty folder left alone");
        string portable = Path.Combine(inbox, "SpecialK"); string pexe = Put(portable, "SpecialK.exe", "MZ");
        e.Sys.RunningSource = () => new[] { pexe };
        Check(Ev(e, portable).Why == "has a program inside that's running", "folder with a running program left alone");
        e.Sys.RunningSource = () => new string[0];
        string pour = Path.Combine(inbox, "Pour"); Put(pour, "v.mp4", "v");
        Check(Ev(e, pour).Verdict == Verdict.Leave, "Pour's folder left alone");
        st.NeverTouch.Add("*keepme*");
        string kept = Path.Combine(inbox, "keepme stuff"); Put(kept, "a.txt", "a");
        Check(Ev(e, kept).Why == "on your never-touch list", "never-touch pattern works for folders");

        // moving, name clashes, undo
        Directory.CreateDirectory(Path.Combine(files, "Folders", "DesktopOK"));
        var m = e.Sort(fresh, Ev(e, fresh));
        Check(m != null && m.State == MoveState.Done && Directory.Exists(Path.Combine(files, "Folders", "DesktopOK (2)")) && File.Exists(Path.Combine(files, "Folders", "DesktopOK (2)", "readme.txt")) && !Directory.Exists(fresh), "whole folder moved, never overwriting (DesktopOK (2))");
        Check(Ev(e, m.To).Verdict == Verdict.Leave, "a folder already in Folders isn't sorted again");
        Check(e.Undo(m.Id) == null && File.Exists(Path.Combine(fresh, "DesktopOK.exe")), "Undo puts the folder back");
        Check(Ev(e, fresh).Why == "you undid this before", "an undone folder isn't moved again");

        // the zip stays; Clean up still knows it was unpacked after its folder moved
        string zip = Zip(inbox, "Upscale.zip", ("u.exe", "MZ")); string up = Path.Combine(inbox, "Upscale"); Put(up, "u.exe", "MZ");
        var mu = e.Sort(up, Ev(e, up));
        Check(mu != null && File.Exists(zip), "folder moved, its zip stays");
        var sug = Cleanup.Scan(st, new[] { inbox }, new List<string>(), DateTime.UtcNow);
        Check(sug.Any(x => Paths.Same(x.Path, zip) && x.Category == Cleanup.Unpacked), "Clean up: zip whose folder is in Folders counts as unpacked");

        // switched off; Sort now takes old folders; crash recovery
        st.Types[Kind.Folders].On = false;
        Check(!e.NewDirs(inbox).Any() && e.Evaluate(kept + "x", Mode.Auto).Verdict == Verdict.Leave, "Folders switched off: no folders noticed");
        st.Types[Kind.Folders].On = true;
        st.NeverTouch.Clear();
        foreach (var dd in new DirectoryInfo(inbox).GetDirectories()) { dd.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-3); dd.CreationTimeUtc = DateTime.UtcNow.AddDays(-3); foreach (var ff in dd.GetFiles("*", SearchOption.AllDirectories)) ff.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-3); }
        e.SortFolderNow(inbox, out var moved, out int waiting);
        Check(moved.Any(x => x.Name == "MHWILDS mods") && Directory.Exists(pour) && Directory.Exists(empty), "Sort now also moves old folders (not Pour's or empty ones)", string.Join(", ", moved.Select(x => x.Name)));

        var h = new History(Path.Combine(root, "data-folders", "history.log"));
        string src = Path.Combine(inbox, "CrashDir"); Put(src, "a.txt", "a");
        var p1 = h.Plan("", Kind.Folders, src, Path.Combine(files, "Folders", "CrashDir"), 1, "folder", null);
        Check(new History(Path.Combine(root, "data-folders", "history.log")).Recover() >= 1 && new History(Path.Combine(root, "data-folders", "history.log")).Get(p1.Id).State == MoveState.Failed && Directory.Exists(src), "crash before a folder move: marked not done, folder in place");

        string sf = Path.Combine(data, "settings-folders.ini"); var s2 = new Settings(); s2.Types[Kind.Folders].On = false; s2.Save(sf);
        Check(!Settings.Load(sf).Types[Kind.Folders].On && new Settings().Types[Kind.Folders].Folder == "Folders", "Folders type saved; default folder name Folders");
    }

    static void Extras()
    {
        string d = Path.Combine(root, "inst");
        string oldMsi = Put(d, "old.msi"), newMsi = Put(d, "new.msi"), oldTool = Put(d, "tool.exe", "MZ tool"), oldSetup = Put(d, "x-setup.exe", "MZ");
        foreach (var f in new[] { oldMsi, oldTool, oldSetup }) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-40));
        var list = Engine.OldInstallers(new[] { d }, 30, DateTime.UtcNow).Select(f => f.Name).ToList();
        Check(list.Count == 2 && list.Contains("old.msi") && list.Contains("x-setup.exe"), "installers older than 30 days listed (not tools, not new ones)", string.Join(",", list));
        Check(Engine.IsOnlineOnly(0x400000) && Engine.IsOnlineOnly(0x40000) && !Engine.IsOnlineOnly((int)FileAttributes.Archive), "OneDrive online-only attributes");
        // Recycle Bin isn't tested here: it would put a test file in his real Recycle Bin
    }

    // ---------------------------------------------------------------- 1.0.0: status.txt for Minibar, --undo-last / --pause / --resume
    static Dictionary<string, string> Keys(string text) =>
        text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && l[0] != '#' && l.Contains("="))
            .ToDictionary(l => l.Substring(0, l.IndexOf('=')), l => l.Substring(l.IndexOf('=') + 1));

    static void V100Tests()
    {
        var now = DateTime.UtcNow;
        var st = new Settings { FilesRoot = files };
        var none = StatusFile.Build(st, new List<MoveRecord>(), @"C:\Apps\Refill (2).exe", now);
        var k = Keys(none);
        Check(k["exe"] == @"C:\Apps\Refill (2).exe" && k["sorted_today"] == "0" && k["last_file"] == "" && k["last_folder"] == "" && k["paused_until"] == "",
            "empty history: 0 today, no last file, not paused", none);
        Check(new[] { "exe", "sorted_today", "last_file", "last_folder", "paused_until" }.All(k.ContainsKey) && k.Count == 5, "exactly the five keys");
        Check(!none.Contains("\n\n") && none.EndsWith("\r\n"), "one key per line, CRLF");

        var recs = new List<MoveRecord>
        {
            new MoveRecord { Id = "a", When = now.AddDays(-1), Kind = Kind.Videos, To = @"C:\F\Videos\old.mp4", State = MoveState.Done },
            new MoveRecord { Id = "b", When = now.AddMinutes(-5), Kind = Kind.Logos, To = @"C:\F\Images\Logos & Icons\logo.png", State = MoveState.Done },
            new MoveRecord { Id = "c", When = now.AddMinutes(-2), Kind = Kind.Archives, To = @"C:\F\Archives\undone.zip", State = MoveState.Undone },
            new MoveRecord { Id = "d", When = now.AddMinutes(-1), Kind = Kind.Archives, To = @"C:\F\Archives\failed.zip", State = MoveState.Failed },
        };
        if (now.ToLocalTime().Date != now.AddMinutes(-5).ToLocalTime().Date) recs[1].When = now;   // just after midnight
        var there = StatusFile.StillThere;
        StatusFile.StillThere = m => true;   // made-up paths
        k = Keys(StatusFile.Build(st, recs, "x", now));
        Check(k["sorted_today"] == "1", "sorted today counts done moves of today only", k["sorted_today"]);
        Check(k["last_file"] == "logo.png" && k["last_folder"] == st.Name(Kind.Logos), "last move = newest still done (undone and failed skipped)", k["last_file"] + " / " + k["last_folder"]);
        Check(StatusFile.LastMove(recs).Id == "b", "--undo-last picks the same move");

        st.PausedUntil = DateTime.MaxValue;
        Check(Keys(StatusFile.Build(st, recs, "x", now))["paused_until"] == "resume", "paused until resumed");
        st.PausedUntil = new DateTime(2026, 11, 27, 15, 40, 0, DateTimeKind.Utc);
        string pu = Keys(StatusFile.Build(st, recs, "x", new DateTime(2026, 11, 27, 15, 0, 0, DateTimeKind.Utc)))["paused_until"];
        Check(pu == "2026-11-27T15:40:00Z", "timed pause is a UTC time", pu);
        Check(Keys(StatusFile.Build(st, recs, "x", new DateTime(2026, 11, 27, 16, 0, 0, DateTimeKind.Utc)))["paused_until"] == "", "an ended pause reads as not paused");
        st.On = false;
        Check(Keys(StatusFile.Build(st, recs, "x", now))["paused_until"] == "off", "switched off");
        var line = Keys(StatusFile.Build(st, new List<MoveRecord> { new MoveRecord { When = now, Kind = Kind.Other, To = "C:\\F\\a\nb.txt", State = MoveState.Done } }, "x", now));
        Check(!line["last_file"].Contains("\n"), "a newline in a name can't break the file");
        StatusFile.StillThere = there;

        Check(Commands.Minutes(new[] { "--pause", "60" }) == 60 && Commands.Minutes(new[] { "--pause", "15" }) == 15 && Commands.Minutes(new[] { "--pause" }) == 60 && Commands.Minutes(new[] { "--pause", "abc" }) == 60,
            "--pause minutes (missing or odd = 60)");

        // the switches work on the data folder (temp here): settings.ini and history.log
        var real = new Settings { FilesRoot = files, WatchDownloads = false };
        real.Watch.Add(dl);
        real.Save();
        var before = DateTime.UtcNow;
        Check(Commands.Pause(60) == 0, "--pause 60 runs");
        var after = Settings.Load();
        Check(after.PausedUntil > before.AddMinutes(59) && after.PausedUntil < DateTime.UtcNow.AddMinutes(61), "--pause 60 pauses for an hour", after.PausedUntil.ToString("o"));
        Check(after.FilesRoot == files && after.Watch.Count == 1, "--pause keeps the other settings");
        after.On = false; after.Save();
        Check(Commands.Resume() == 0 && !Settings.Load().Paused(DateTime.UtcNow) && Settings.Load().On, "--resume ends the pause and switches sorting on");

        var e = new Engine(Settings.Load(), new History(), new Snapshot()) { Now = () => DateTime.UtcNow };
        e.Sys = new SystemState { RunningSource = () => new string[0], StartupSource = () => new string[0], ShortcutSource = () => new string[0] };
        string f1 = Put(dl, "first.zip", "1"), f2 = Put(dl, "second.mp4", "2");
        var m1 = e.Sort(f1, e.Evaluate(f1, Mode.Explicit));
        var m2 = e.Sort(f2, e.Evaluate(f2, Mode.Explicit));
        Check(m1?.State == MoveState.Done && m2?.State == MoveState.Done, "two files sorted (setup)");
        Check(Commands.UndoLast() == 0 && File.Exists(f2) && !File.Exists(f1), "--undo-last puts back only the newest move");
        Check(Commands.UndoLast() == 0 && File.Exists(f1), "...and again puts back the one before");
        Check(Commands.UndoLast() == 0, "--undo-last with nothing left to undo is fine");
        File.Delete(f1); File.Delete(f2);

        // writing: a status.txt that is there, whole, and gone after Delete
        StatusFile.Write(Settings.Load(), new History(), @"C:\x\Refill.exe");
        Check(File.Exists(StatusFile.FilePath) && Keys(File.ReadAllText(StatusFile.FilePath))["exe"] == @"C:\x\Refill.exe", "Write puts status.txt in the data folder");
        Check(!File.Exists(StatusFile.FilePath + ".tmp"), "no .tmp left behind");
        var bytes = File.ReadAllBytes(StatusFile.FilePath);
        Check(!(bytes.Length > 2 && bytes[0] == 0xEF), "UTF-8 without BOM");
        StatusFile.Write(Settings.Load(), new History(), @"C:\x\Refill.exe");
        Check(File.Exists(StatusFile.FilePath), "writing it again replaces it");
        StatusFile.Delete();
        Check(!File.Exists(StatusFile.FilePath), "Delete removes it (watcher closing)");
        StatusFile.Delete();
        Check(true, "Delete when it's already gone doesn't throw");
        File.Delete(Paths.SettingsFile);
    }
}
