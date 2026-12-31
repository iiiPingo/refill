using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Refill;

// 3.2.0, from his testing of the trial build. Made-up files only.
static partial class Test
{
    static void Fixes320Look()
    {
        var mode = Theme.Mode; var accent = Theme.Picked;
        try
        {
            var st = new Settings { FilesRoot = Path.Combine(root, "Files"), Accent = "#E0443C", Glass = true, GlassAccent = false };
            GlassUi.ResetForTest(); GlassUi.ForTest = true;
            ArchiveCommands.Dress(st);
            if (!GlassUi.Start()) { Skipped("archive windows: mono", GlassUi.Why); return; }
            ArchiveCommands.Dress(st);
            Check(GlassUi.Mono && Theme.Accent.ToArgb() == Color.FromArgb(0xEC, 0xEC, 0xEC).ToArgb(), "archive windows from Explorer: Mono like Refill, not the accent", Theme.Accent.ToString());
        }
        finally { GlassUi.ResetForTest(); Theme.SetAccent(accent); Theme.SetMode(mode); }
    }

    static void Fixes320Gather()
    {
        int one = ArchiveCommands.Gather(() => 10, () => false, ms => { });
        Check(one <= 280, "compress from Explorer: one file opens the window at once", one + " ms");
        long n = 0; int at = 0;
        int many = ArchiveCommands.Gather(() => n, () => at < 600, ms => { at += ms; if (at <= 520) n += 20; });
        Check(n == 260 && many >= 600 && many < 1000, "compress from Explorer: it waits for files still arriving", n + " " + many);
        int other = ArchiveCommands.Gather(() => 10, () => true, ms => { });
        Check(other <= 1300, "compress from Explorer: a Refill that stays doesn't hold it", other + " ms");
    }

    static void Fixes320Leftovers()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        bool cleaned = false, started = false;
        var job = new ArchiveWindow.Job
        {
            Title = "Compressing", File = "x.zip",
            Run = (at, password) => { started = true; while (!at.Cancelled) Thread.Sleep(10); Thread.Sleep(600); cleaned = true; return new ArchiveWindow.Outcome { Cancelled = true }; },
        };
        using (var w = new ArchiveWindow(new[] { job }, 1f))
        {
            w.Show(); for (int i = 0; i < 200 && !started; i++) Pump(10);
            Check(ArchiveWindow.Open.Contains(w), "leftovers: an open job window is known");
            w.Close();
            Check(ArchiveWindow.Settle() && cleaned, "leftovers: closing the window still waits for the job's own clean-up", cleaned.ToString());
            Check(ArchiveWindow.Open.Count == 0, "leftovers: and it is off the list");
        }
        string d = Path.Combine(root, "left320", Unpack.TempPrefix + "aaaa1111"); Directory.CreateDirectory(d);
        string f = Path.Combine(d, "held.bin"); File.WriteAllText(f, "x");
        var hold = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None);
        var let = new Thread(() => { Thread.Sleep(400); hold.Dispose(); }); let.Start();
        Unpack.RemoveTemp(d); let.Join();
        Check(!Directory.Exists(d), "leftovers: a file held for a moment doesn't leave the working folder behind");
    }

    static void Fixes320IconAndUndo()
    {
        string ico = ArchiveIcon.WriteIco(Path.Combine(root, "icon320", "a.ico"));
        Check(File.ReadAllBytes(ico).SequenceEqual(File.ReadAllBytes(Path.Combine(RepoRoot(), "src", "archive.ico"))), "icon: the .ico is his, byte for byte");
        foreach (int n in new[] { 16, 20, 24, 32, 40, 48, 64, 70, 256 }) { var b = ArchiveIcon.Get(n); Check(b.Width == n && b.GetPixel(n / 2, n / 2).A > 200, "icon: " + n + " px draws", b.GetPixel(n / 2, n / 2).ToString()); }

        bool Row(RowItem r) { if (r.Glyph == Glyphs.Folder) r.Glyph = Glyphs.Of(Kind.Archives); return RowList.ArchiveRowForTest(r); }
        Check(Row(new RowItem { Title = "photos.zip" }) && Row(new RowItem { Title = "a", DragPath = @"C:\x\b.7z" }) && Row(new RowItem { Title = "c.RAR" }), "rows: zip, 7z and rar wear the icon");
        Check(!Row(new RowItem { Title = "notes.txt" }) && !Row(new RowItem { Title = "gone.zip", Dim = true }) && !RowList.ArchiveRowForTest(new RowItem { Title = "x.zip", Glyph = Glyphs.Folder }), "rows: nothing else does");

        string d = Path.Combine(root, "undo320"); Directory.CreateDirectory(d);
        var st = new Settings { FilesRoot = Path.Combine(d, "Files"), WatchDownloads = false };
        var ops = new FileOps(new Engine(st, new History(Path.Combine(d, "h.log")), new Snapshot(Path.Combine(d, "s.txt"))));
        string zip = Path.Combine(d, "photos.zip"), folder = Path.Combine(d, "unpacked"); File.WriteAllText(zip, "z"); Directory.CreateDirectory(folder);
        var packed = ops.Archived(zip, true); var unpacked = ops.Archived(folder, false);
        Check(ops.Describe(packed.Batch) == "Compress photos.zip", "undo: a compress is named as one", ops.Describe(packed.Batch));
        Check(ops.Describe(unpacked.Batch) == "Extract unpacked" && ops.LastBatch() == unpacked.Batch, "undo: and an extract", ops.Describe(unpacked.Batch));
    }

    static string RepoRoot()
    {
        var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "src", "Refill.csproj"))) d = d.Parent;
        return d?.FullName ?? "";
    }

    static void Fixes320View()
    {
        // one ticked file stays the ticked one after another is looked at (found by clicking on the real app)
        using (var view = new GalleryView(1f) { Size = new Size(700, 500) })
        {
            string a = Path.Combine(root, "tick-a.png"), b = Path.Combine(root, "tick-b.png");
            view.SetItems(new[] { new GalleryItem { Path = a }, new GalleryItem { Path = b } });
            view.Pick(a, false);   // as the round tick does
            view.LookedAt(b);
            Check(view.Picked.Count == 1 && view.Picked[0].Path == a, "selection: one ticked file stays ticked after looking at another", string.Join(",", view.Picked.Select(x => x.Path)));
            view.Pick(b, false); view.LookedAt(a); view.LookedAt(b);
            Check(view.Picked.Count == 2, "selection: two ticked files stay ticked too", view.Picked.Count.ToString());
        }
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        string d = Path.Combine(root, "view320"), src = Path.Combine(d, "src"); Directory.CreateDirectory(Path.Combine(src, "sub"));
        File.WriteAllText(Path.Combine(src, "one.txt"), "first file"); File.WriteAllText(Path.Combine(src, "sub", "two.txt"), "second"); File.WriteAllText(Path.Combine(src, "run.exe"), "not really");
        string seven = SevenZipCopy(Path.Combine(d, "7z"));
        if (seven == null) { Skipped("show what's inside", "no 7-Zip on this PC"); return; }
        string was = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        Environment.SetEnvironmentVariable("REFILL_UNPACK", seven);
        try
        {
            foreach (var hide in new[] { false, true })
            {
                var made = Archives.Compress(new PackAsk { Paths = { src }, Folder = d, Name = hide ? "hidden" : "locked", Type = "7z", Password = "secret", HideNames = hide });
                Check(made.File != null, "view: made a locked 7z", made.Error);
                if (made.File == null) return;
                using (var w = new ArchiveViewWindow(made.File, 1f))
                {
                    int asked = 0; string opened = null;
                    w.AskPassword = (f, wrong) => { asked++; return "secret"; };
                    w.Start = p => opened = p;
                    void Wait() { for (int i = 0; i < 1500 && (w.BusyForTest || w.ListForTest.Rows.Count == 0); i++) Pump(20); }
                    w.Show(); Wait();
                    Check(w.ListForTest.Rows.Count == 3 && w.AboutForTest.StartsWith("3 files") && asked == (hide ? 1 : 0), "view: lists the files" + (hide ? " after the password" : ""), w.AboutForTest + " " + asked);
                    string entry = w.ListForTest.Rows.First(r => r.Title.EndsWith("one.txt")).Title;
                    w.OpenForTest(entry); for (int i = 0; i < 1500 && opened == null; i++) Pump(20);
                    Check(opened != null && File.ReadAllText(opened) == "first file" && opened.StartsWith(ArchiveViewWindow.Root) && asked == 1 && (File.GetAttributes(opened) & FileAttributes.ReadOnly) != 0, "view: opens one file as a read-only copy", opened + " " + asked + " " + w.AboutForTest);
                    if (opened != null) { File.SetAttributes(opened, FileAttributes.Normal); File.Delete(opened); Directory.Delete(Path.GetDirectoryName(opened)); }
                    opened = null;
                    w.OpenForTest(w.ListForTest.Rows.First(r => r.Title.EndsWith("run.exe")).Title); Pump(300);
                    Check(opened == null && w.AboutForTest.Contains("program"), "view: a program is never started", w.AboutForTest);
                    w.ExtractForTest();
                    var got = w.Chosen?.Run(new ArchiveProgress(), null);
                    Check(got?.Made != null && Directory.GetFiles(got.Made, "two.txt", SearchOption.AllDirectories).Length == 1, "view: Extract takes the password along", got?.Error);
                }
            }
        }
        finally { Environment.SetEnvironmentVariable("REFILL_UNPACK", was); }

        string ini = Path.Combine(d, "choice.ini");
        new Settings { ArchiveExtracts = true }.Save(ini);
        Check(Settings.Load(ini).ArchiveExtracts && File.ReadAllText(ini).Contains("archiveopen=extract"), "double-click: the choice is saved and read back");
        Check(!new Settings().ArchiveExtracts, "double-click: shows what's inside to begin with");
        var was2 = DefaultApp.FakeForTest;
        try
        {
            DefaultApp.FakeForTest = new Dictionary<string, string>();
            ArchiveShell.Make(@"C:\Apps\Refill.exe", out _);
            Check(DefaultApp.Read(@"Software\Classes\Refill.Zip\shell\open\command", "").Contains("--open") && ArchiveCommands.Wants(new[] { "--open", "a.zip" }), "double-click: Windows hands it to --open");
        }
        finally { DefaultApp.FakeForTest = was2; }
    }

    static void Fixes320OsuQueue()
    {
        var st = new Settings { FilesRoot = Path.Combine(root, "osuq", "Files"), WatchDownloads = false, DlFolder = Path.Combine(root, "osuq", "Downloads") };
        Directory.CreateDirectory(st.DownloadDir);
        DlStore.Update(l => { l.RemoveAll(x => x.Kind == "osu"); return true; });
        OsuSettings.Load().Set(OsuQueue.AutoKey, false);
        var a = OsuQueue.AddLink(st, OsuLink.Parse("https://osu.ppy.sh/beatmapsets/111111", true));
        var b = OsuQueue.AddLink(st, OsuLink.Parse("https://osu.ppy.sh/beatmapsets/222222", true));
        var skin = OsuQueue.AddLink(st, OsuLink.Parse("https://github.com/someone/skin/releases/latest", true));
        Check(OsuQueue.Waits(a) && OsuQueue.Waits(b) && skin.State == "waiting", "osu queue: maps wait, a skin goes as before", a.State + " " + skin.State);
        Check(Downloads.Describe(a).Contains("queue"), "osu queue: the row says it is waiting in the queue", Downloads.Describe(a));
        Check(OsuQueue.Download(new[] { a.Id }) == 1 && DlStore.Load().First(x => x.Id == a.Id).State == "waiting" && OsuQueue.Waits(DlStore.Load().First(x => x.Id == b.Id)), "osu queue: only the ticked one starts");
        Check(Downloads.Resume(st, b.Id) == null && DlStore.Load().First(x => x.Id == b.Id).State == "waiting" && !OsuQueue.Waits(DlStore.Load().First(x => x.Id == b.Id)), "osu queue: Resume on one starts it too");
        OsuSettings.Load().Set(OsuQueue.AutoKey, true);
        var c = OsuQueue.AddLink(st, OsuLink.Parse("https://osu.ppy.sh/beatmapsets/333333", true));
        Check(c.State == "waiting", "osu queue: with the switch on, a map downloads by itself");
        OsuSettings.Load().Set(OsuQueue.AutoKey, false);
        var e = OsuQueue.AddLink(st, OsuLink.Parse("https://osu.ppy.sh/beatmapsets/444444", true), now: true);
        Check(e.State == "waiting", "osu queue: an explicit Download again starts at once");
        DlStore.Update(l => { l.RemoveAll(x => x.Kind == "osu"); return true; });
    }

    static void Fixes320Everyday()
    {
        // "Try it" from a window that has the keyboard: the popup must not take it, or its clock waits for ever
        using (var front = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), Size = new Size(300, 200), ShowInTaskbar = false, Text = "TEST" })
        using (var host = new PopupHost { Always = true })
        {
            front.Show(); front.Activate(); Pump(200);
            host.Try(MainWindow.SamplePopup("move")); Pump(600);
            var pop = host.OpenForTest.LastOrDefault();
            Check(pop != null && Native.Foreground() != pop.Handle, "popup: Try it does not take the keyboard", pop == null ? "no popup" : "it did");
            pop?.Close();
        }
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        var st = new Settings { FilesRoot = Path.Combine(root, "Files"), WatchDownloads = false };
        var w = new MainWindow(st, new History(Path.Combine(root, "ev.log")), new Snapshot(Path.Combine(root, "ev.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        try
        {
            w.Show(); w.ClientSize = new Size(1100, 720); w.ShowPageForTest(9); Pump(300);
            var moved = new[] { "Download folder", "Unzip archives", "Temporary downloads", "Tidy download names", "Add missing file endings", "Open media in default player", "Hidden cards" };
            foreach (var label in moved) Check(w.SettingEntriesForTest.Count(x => x.Label == label && x.Section == "everyday") == 1 && w.SettingEntriesForTest.Count(x => x.Label == label) == 1, "everyday: " + label + " moved there, once");
            Check(w.SettingEntriesForTest.Any(x => x.Label == "Double-click on an archive" && x.Section == "downloads"), "everyday: the archive choice stays in Settings");
            w.SelectSectionForTest("general"); w.SearchSettingsForTest("temporary downloads"); Pump(200);
            var item = w.SectionListForTest.Items.FirstOrDefault(i => i.Key == "everyday");
            Check(item != null && item.Hits == 1, "everyday: the Settings search still finds it", item?.Hits.ToString());
            w.SelectSectionForTest("everyday"); Pump(300);
            Check(w.PageForTest(12).Visible, "everyday: and takes him there");
            w.ShowPageForTest(9); w.SearchSettingsForTest(""); Pump(200);
            Check(!w.SectionListForTest.Items.Any(i => i.Key == "everyday"), "everyday: the extra entry goes with the search");
            w.SearchSettingsForTest("what's new"); Pump(100); Check(w.SectionListForTest.Items.First(i => i.Key == "updates").Hits > 0, "settings: the search finds What's new"); w.SearchSettingsForTest(""); Pump(100);
            // the fade between two sections lies in front of the page while it is laid out: the title stayed on the line under it
            var host = w.SettingsHostForTest; var name = host.Controls.OfType<Label>().First(x => x.Text == "Settings"); var line = host.Controls.OfType<Label>().First(x => x.Text.StartsWith("Everything here"));
            using (var fade = new Control { Size = new Size(10, 10) })
            {
                host.Controls.Add(fade); fade.BringToFront(); w.SearchSettingsForTest("no such setting"); w.SearchSettingsForTest(""); Pump(100);
                Check(name.Top == 0 && line.Top > 0 && fade.Size == new Size(10, 10), "settings: a fade in front doesn't push the title down", name.Top + " " + line.Top);
            }
            w.SetTheme(ThemeMode.Oled); Pump(300);
            Check(w.SettingEntriesForTest.Count(x => x.Section == "everyday" && x.Label == "Download folder") == 1, "everyday: still there once after a new theme");
        }
        finally { w.Close(); w.Dispose(); Theme.SetMode(ThemeMode.Dark); }
    }
}
