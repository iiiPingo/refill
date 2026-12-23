using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// 2.2.0: Settings in sections, the (i) tips, the engine list, the health card and linked folders
static partial class Test
{
    static readonly string[] SettingsKeys = { "general", "downloads", "speed", "browser", "convert", "gallery", "search", "appearance", "updates" };

    // offscreen pictures of every Settings section (wide, then narrow with the drop-down)
    static int RenderSettings(string outDir)
    {
        Directory.CreateDirectory(outDir);
        dl = Path.Combine(root, "Downloads"); files = Path.Combine(root, "Files"); data = Path.Combine(root, "AppData");
        Directory.CreateDirectory(dl); Directory.CreateDirectory(files); Directory.CreateDirectory(data);
        Paths.DataDir = data;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            string rec = Path.Combine(root, "Videos", "Desktop recordings");
            Directory.CreateDirectory(rec);
            for (int i = 0; i < 4; i++) File.WriteAllText(Path.Combine(rec, "2026-12-1" + i + " 21-0" + i + "-11.mp4"), "x");
            var st = new Settings { FilesRoot = files, WatchDownloads = false };
            st.Linked.Add(new LinkedFolder { Id = "aaaa1111", Path = rec, Name = "Recordings", Videos = true, Images = true, Gallery = true, Subfolders = true });
            st.Linked.Add(new LinkedFolder { Id = "bbbb2222", Path = @"E:\Clips\OBS", Name = "OBS clips", Videos = true, Gallery = true });
            var w = new MainWindow(st, new History(Path.Combine(data, "h.log")), new Snapshot(Path.Combine(data, "s.txt"))) { forTest = true };
            w.ClientSize = new Size(1200, 820);
            Action settle = () => { for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); } };
            foreach (var key in new[] { "general", "downloads", "speed", "browser", "convert", "gallery", "appearance", "updates" })
                Shot(w, 9, Path.Combine(outDir, "s-" + key + ".png"), false, () => { w.SelectSectionForTest(key); settle(); });
            Shot(w, -2, Path.Combine(outDir, "s-convert-open.png"), false, () => { w.SelectSectionForTest("convert"); w.EnginesForTest.ClickRowForTest(1); w.EnginesForTest.ClickRowForTest(2); settle(); w.SectionForTest("convert").AutoScrollPosition = new Point(0, 400); settle(); });
            Shot(w, -2, Path.Combine(outDir, "s-search.png"), false, () => { w.SearchSettingsForTest("folder"); settle(); });
            w.SearchSettingsForTest("");
            w.ClientSize = new Size(880, 760);
            Shot(w, -2, Path.Combine(outDir, "s-narrow.png"), true, () => { w.SelectSectionForTest("downloads"); settle(); });
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    static MainWindow SettingsWindow(string tag, int width = 1200, int height = 820)
    {
        string d = Path.Combine(root, "set-" + tag); Directory.CreateDirectory(d);
        ExplorerMenu.FakeForTest = () => false;
        var st = new Settings { FilesRoot = Path.Combine(d, "Files"), WatchDownloads = false };
        var w = new MainWindow(st, new History(Path.Combine(d, "h.log")), new Snapshot(Path.Combine(d, "s.txt"))) { forTest = true };
        w.StartPosition = FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
        w.ClientSize = new Size(width, height);
        Application.DoEvents();
        w.ShowPageForTest(9);
        foreach (var k in SettingsKeys) w.SelectSectionForTest(k);
        w.SelectSectionForTest("general");
        return w;
    }

    // typing in the Settings search: names, hints and tips are all searched; nothing found says so; clearing brings everything back
    static void SettingsSearchTests()
    {
        var w = SettingsWindow("search");
        try
        {
            var entries = w.SettingEntriesForTest;
            Check(entries.Count > 40, "search: every setting is listed for search", entries.Count.ToString());

            // the case that was reported: "extension" must find the browser extension row
            w.SearchSettingsForTest("extension");
            var hit = entries.Where(e => SettingsPagesMatch(e, "extension")).ToList();
            Check(hit.Count > 0 && hit.Any(e => e.Section == "browser"), "search: 'extension' finds the browser extension", string.Join(",", hit.Select(e => e.Label)));
            Check(!w.SettingsEmptyForTest.Visible, "search: a word that matches shows no empty message");
            Check(w.SectionListForTest.Items.First(i => i.Key == "browser").Hits > 0, "search: the Browser section shows its hit count");
            Check(w.SectionKeyForTest == "browser" || w.SectionListForTest.Items.First(i => i.Key == w.SectionKeyForTest).Hits > 0, "search: it lands on a section that has a match", w.SectionKeyForTest);
            Check(w.SectionForTest(w.SectionKeyForTest).Visible, "search: the section stays on screen");

            // by title, by hint and by tip words: the first long word of each
            int found = 0, tried = 0; var missed = new List<string>();
            foreach (var e in entries.Take(60))
            {
                var word = (e.Label + " " + e.Info).Split(' ', ',', '.', ':', '(', ')', '-').Select(x => x.Trim('“', '”', '\'', '’')).Where(x => x.Length >= 6 && x.All(char.IsLetter)).OrderByDescending(x => x.Length).FirstOrDefault();
                if (word == null) continue;
                tried++;
                w.SearchSettingsForTest(word);
                var its = w.SectionListForTest.Items.First(i => i.Key == e.Section);
                if (its.Hits > 0 && !w.SettingsEmptyForTest.Visible) found++; else missed.Add(e.Label + " / " + word);
            }
            Check(tried > 30 && found == tried, "search: a word from each setting's name, hint or tip finds it (" + found + " of " + tried + ")", string.Join("; ", missed.Take(4)));
            // hint words: a word that only the info text has
            var viaInfo = entries.FirstOrDefault(e => e.Info.Length > 30);
            Check(viaInfo != null, "search: settings carry their hint and tip text");

            // several words must all match
            w.SearchSettingsForTest("browser extension");
            Check(!w.SettingsEmptyForTest.Visible, "search: two words narrow, they don't empty");
            w.SearchSettingsForTest("extension zzzqq");
            Check(w.SettingsEmptyForTest.Visible, "search: a word nothing has empties the result even next to one that matches");

            // nothing at all: a plain message, no blank page
            w.SearchSettingsForTest("zzzqqq");
            Check(w.SettingsEmptyForTest.Visible && w.SettingsEmptyForTest.Text.StartsWith("No settings match") && w.SettingsEmptyForTest.Text.Contains("zzzqqq"), "search: no match says 'No settings match ...'", w.SettingsEmptyForTest.Text);
            Check(w.SettingsEmptyForTest.Text.IndexOf('\u2014') < 0, "search: the empty message has no em dash");
            Check(w.SettingsEmptyForTest.Width > 100 && w.SettingsEmptyForTest.Height > 10 && w.SettingsEmptyForTest.Bottom <= w.SettingsHostForTest.Height, "search: the empty message has room on the page");
            Check(w.SectionListForTest.Items.All(i => i.Hits == 0), "search: every section shows zero hits");

            // clear: everything is back
            w.SearchSettingsForTest("");
            Check(!w.SettingsEmptyForTest.Visible && w.SectionForTest(w.SectionKeyForTest).Visible, "search: clearing brings the page back");
            Check(w.SectionListForTest.Items.All(i => i.Hits == -1), "search: clearing removes the hit counts");
            Check(entries.All(e => e.Row.ForeColor != Theme.AccentText || e.Was == null), "search: clearing removes the highlight");

            // Esc in the box clears it
            w.SettingsSearchForTest.Box.Text = "folder";
            w.SettingsSearchForTest.Box.Focus();
            var esc = new KeyEventArgs(System.Windows.Forms.Keys.Escape);
            typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(w.SettingsSearchForTest.Box, new object[] { esc });
            Application.DoEvents();
            Check(w.SettingsSearchForTest.Box.Text == "" && !w.SettingsEmptyForTest.Visible, "search: Esc clears the box and restores the page");

            // scroll position survives a search, a clear and a section switch
            w.ClientSize = new Size(1200, 520);
            Application.DoEvents();
            w.SelectSectionForTest("downloads");
            var dl = w.SectionForTest("downloads");
            dl.AutoScrollPosition = new Point(0, 220);
            int y0 = -dl.AutoScrollPosition.Y;
            Check(y0 > 0, "scroll: the Downloads section can scroll at this size", y0.ToString());
            w.SelectSectionForTest("speed"); w.SelectSectionForTest("downloads");
            Check(Math.Abs(-dl.AutoScrollPosition.Y - y0) <= 2, "scroll: coming back to a section keeps its place", y0 + " / " + (-dl.AutoScrollPosition.Y));
            w.SearchSettingsForTest("zzzqqq"); w.SearchSettingsForTest("");
            Check(Math.Abs(-dl.AutoScrollPosition.Y - y0) <= 2 && dl.Visible, "scroll: a search that found nothing, then cleared, keeps the place", y0 + " / " + (-dl.AutoScrollPosition.Y));

            // narrow window: the sections are a drop-down and search works the same
            w.ClientSize = new Size(820, 700);
            Application.DoEvents();
            w.SelectSectionForTest("general");
            Check(w.SectionDropForTest.Visible && !w.SectionListForTest.Visible, "narrow: the section list becomes a drop-down");
            w.SearchSettingsForTest("pairing");
            Check(w.SectionKeyForTest == "browser" && w.SectionDropForTest.Title.StartsWith("Browser"), "narrow: search lands on the browser section and the drop-down says so", w.SectionKeyForTest + " / " + w.SectionDropForTest.Title);
            w.SearchSettingsForTest("zzzqqq");
            Check(w.SettingsEmptyForTest.Visible, "narrow: no match shows the message too");
            w.SearchSettingsForTest("");
            Check(w.SectionForTest(w.SectionKeyForTest).Visible && !w.SettingsEmptyForTest.Visible, "narrow: clearing restores the page");

            // long hints wrap by line, never a word to a line; nothing sticks out of the page
            var bad = new List<string>();
            foreach (var k in SettingsKeys)
            {
                w.SelectSectionForTest(k);
                var p = w.SectionForTest(k);
                foreach (var tg in AllControls(p).OfType<Toggle>())
                {
                    if (tg.Width < (int)(300 * w.DeviceDpi / 96f)) bad.Add(k + ": narrow toggle " + tg.Width);
                    if (tg.Height > (int)(104 * w.DeviceDpi / 96f)) bad.Add(k + ": tall toggle " + tg.Height + " " + tg.Hint);
                    if (tg.Right > p.ClientSize.Width + 1) bad.Add(k + ": toggle sticks out");
                }
            }
            Check(bad.Count == 0, "narrow: hints wrap in lines, rows stay on the page", string.Join("; ", bad.Take(4)));
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    static bool SettingsPagesMatch(SettingEntry e, string word) => e.Label.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0 || e.Info.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
    static IEnumerable<Control> AllControls(Control c) { foreach (Control k in c.Controls) { yield return k; foreach (var x in AllControls(k)) yield return x; } }

    // the scroll bar of a page must never throw when its window can't be made yet, and pickers that don't fit beside their label go under it
    static void SettingsBarAndPickerTests()
    {
        var w = SettingsWindow("bar", 1000, 480);
        try
        {
            w.SelectSectionForTest("downloads"); Application.DoEvents();
            var bar = w.BarForTest(9);
            Check(bar != null, "bar: the section has a scroll bar");
            var page = w.SectionForTest("downloads");
            bool threw = false;
            try
            {
                OverlayScroll.FailNextForTest = 2;   // the bar has to hide with its page, and the first tries fail
                page.Visible = false;
                bar.Sync();
            }
            catch (Exception) { threw = true; }
            Check(!threw, "bar: a missing window handle does not throw out of the bar");
            for (int i = 0; i < 12; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            Check(OverlayScroll.FailNextForTest == 0 && !bar.Visible, "bar: it tries again and ends up hidden with its page", OverlayScroll.FailNextForTest + " " + bar.Visible);
            OverlayScroll.FailNextForTest = 0;
            page.Visible = true; bar.Sync();
            Check(bar.Visible == page.VerticalScroll.Visible, "bar: and shows again with its page");

            // pickers: narrow windows put them under their label; none overlaps text or leaves the page
            foreach (var size in new[] { new Size(1000, 700), new Size(820, 700), new Size(700, 700) })
            {
                w.ClientSize = size; Application.DoEvents();
                var bad = new List<string>();
                foreach (var k in SettingsKeys)
                {
                    w.SelectSectionForTest(k); Application.DoEvents();
                    var p = w.SectionForTest(k);
                    var picks = AllControls(p).Where(c => c is Segmented || c is MultiPick).ToList();
                    var labels = AllControls(p).Where(c => c is Label && c.Visible && c.Parent == p).ToList();
                    var dots = AllControls(p).Where(c => c is InfoDot && c.Visible && c.Parent == p).ToList();
                    foreach (var pk in picks)
                    {
                        if (!pk.Visible) continue;
                        foreach (var dot in dots) if (dot.Bounds.IntersectsWith(pk.Bounds)) bad.Add(k + ": an (i) sits on a picker at " + size.Width);
                        if (pk.Right > p.ClientSize.Width + 1) bad.Add(k + ": picker sticks out " + pk.Right + "/" + p.ClientSize.Width + " at " + size.Width);
                        foreach (var lb in labels)
                        {
                            var ov = Rectangle.Intersect(lb.Bounds, pk.Bounds);   // a label's box is a little taller than its text
                            if (ov.Width > 4 && ov.Height > 5 && lb.Width > 8) bad.Add(k + ": picker over text '" + lb.Text + "' at " + size.Width);
                        }
                    }
                }
                Check(bad.Count == 0, "pickers at " + size.Width + " px: none sticks out or covers text", string.Join("; ", bad.Take(3)));
            }
        }
        finally { OverlayScroll.FailNextForTest = 0; try { w.Close(); w.Dispose(); } catch { } }
    }

    static void SettingsSectionsAndSavingTests()
    {
        var w = SettingsWindow("sections");
        try
        {
            var titles = w.SectionListForTest.Items.Select(i => i.Title).ToList();
            Check(string.Join("|", titles) == "General|Downloads|Speed & Connections|Browser & Clipboard|Convert & Engines|Gallery & Player|Search & Shelf|Appearance|Updates", "sections: the nine, in order", string.Join("|", titles));
            Check(w.SettingsSearchForTest != null && w.SettingsSearchForTest.Box != null, "sections: there is a search box");
            foreach (var k in SettingsKeys)
            {
                w.SelectSectionForTest(k);
                int shown = SettingsKeys.Count(x => w.SectionForTest(x).Visible);
                Check(shown == 1 && w.SectionForTest(k).Visible, "sections: " + k + " is the only one on screen", shown.ToString());
            }

            // remembered
            w.SelectSectionForTest("speed");
            string ini = Path.Combine(root, "set-sections", "remember.ini");
            w.StateForTest.Save(ini);
            Check(File.ReadAllText(ini).Contains("settingssection=speed") && Settings.Load(ini).SettingsSection == "speed", "sections: the last section is saved in the settings and read back");
            Check(new Settings().SettingsSection == "general", "sections: a fresh install opens on General");

            // every switch: has its (i), one plain line, and is saved when flipped (the ones that change the PC itself are not flipped here)
            var skip = new[] { "Start with Windows", "Show Refill in the tray", "right-click", "Explorer", "game", "Game" };
            var toggles = new List<Toggle>(); var longTips = new List<string>(); var noTip = new List<string>();
            foreach (var k in SettingsKeys)
            {
                w.SelectSectionForTest(k);
                foreach (var tg in AllControls(w.SectionForTest(k)).OfType<Toggle>())
                {
                    toggles.Add(tg);
                    if (string.IsNullOrWhiteSpace(tg.Info)) noTip.Add(k + ": " + tg.Text);
                    else
                    {
                        if (tg.Info.Length > 170) longTips.Add(tg.Text + " (" + tg.Info.Length + ")");
                        if (tg.Info.IndexOf('\u2014') >= 0 || tg.Info.Contains("  ") || tg.Info.Contains("\n")) longTips.Add(tg.Text + " has odd characters");
                    }
                }
            }
            Check(toggles.Count > 20, "tips: the page has its switches", toggles.Count.ToString());
            Check(noTip.Count == 0, "tips: every switch has an (i)", string.Join("; ", noTip.Take(5)));
            Check(longTips.Count == 0, "tips: every tip is one plain line, no em dash", string.Join("; ", longTips.Take(6)));
            var labs = w.SettingEntriesForTest.Where(e => !(e.Row is Toggle) && e.Row is Label).ToList();
            Check(labs.Count > 8 && labs.All(e => e.Info.Length > 0 && e.Info.Length <= 170 && e.Info.IndexOf('\u2014') < 0), "tips: every field's name has its (i) too, short", string.Join("; ", labs.Where(e => e.Info.Length == 0 || e.Info.Length > 170).Select(e => e.Label + " " + e.Info.Length).Take(5)));

            // the tip shows on hover and goes away; a click on the (i) never flips the switch
            w.SelectSectionForTest("general");
            var t0 = toggles.First(t => t.Parent == w.SectionForTest("general") && !string.IsNullOrEmpty(t.Info));
            t0.HoverInfoForTest(true);
            Check(InfoTip.WaitingText == t0.Info || InfoTip.ShowingText == t0.Info, "tips: hovering the (i) starts its tip");
            bool was = t0.On; t0.ClickForTest();
            Check(t0.On == was && InfoTip.ShowingText == t0.Info, "tips: a click on the (i) shows the tip and does not flip the switch");
            t0.HoverInfoForTest(false);
            Check(InfoTip.ShowingText == null, "tips: moving off hides it");

            // saved when flipped
            int flipped = 0; var notSaved = new List<string>();
            foreach (var tg in toggles)
            {
                if (skip.Any(x => tg.Text.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                string a = (File.Exists(Paths.SettingsFile) ? File.ReadAllText(Paths.SettingsFile) : "") + (File.Exists(FindSettings.File_) ? File.ReadAllText(FindSettings.File_) : "");
                try { tg.FlipForTest(); } catch (Exception ex) { notSaved.Add(tg.Text + ": " + ex.Message); continue; }
                string b = (File.Exists(Paths.SettingsFile) ? File.ReadAllText(Paths.SettingsFile) : "") + (File.Exists(FindSettings.File_) ? File.ReadAllText(FindSettings.File_) : "");
                if (a == b) notSaved.Add(tg.Text);
                try { tg.FlipForTest(); } catch { }
                flipped++;
            }
            Check(flipped > 15 && notSaved.Count == 0, "saving: flipping a switch writes the settings (" + flipped + " switches tried)", string.Join("; ", notSaved.Take(5)));
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    static void EngineListTests()
    {
        // an empty PC: nothing installed, nothing found on the PATH or in Program Files
        string empty = Path.Combine(root, "set-engines-empty"); Directory.CreateDirectory(empty);
        var saved = new Dictionary<string, string>();
        foreach (var k in new[] { "LOCALAPPDATA", "ProgramFiles", "ProgramFiles(x86)", "PATH" }) { saved[k] = Environment.GetEnvironmentVariable(k); Environment.SetEnvironmentVariable(k, empty); }
        EnginePacks.OfficeOverride = () => new HashSet<string>();
        var oldOverride = EnginePacks.Override;
        EnginePacks.Override = e => "";
        try
        {
            var el = new EngineList(1f) { Width = 760 };
            Check(el.Rows.Count == 10, "engines: all ten are listed, Media (ffmpeg) and Video sites (yt-dlp) included", el.Rows.Count.ToString());
            Check(el.Rows.Any(r => r.Pack.Id == "media"), "engines: Media is one of them");
            Check(el.Rows.All(r => r.Plain.Length > 2 && r.Info.Length > 10 && r.Powers.Length > 0), "engines: each has a plain name, an (i) line and what it powers");
            Check(el.Rows.All(r => r.Pill != "Not needed"), "engines: there is no 'Not needed' button, only a status");
            Check(el.Rows.All(r => new[] { "Installed", "From Pour", "From this PC", "Not installed", "Update ready" }.Contains(r.Pill)), "engines: each shows one status pill", string.Join(",", el.Rows.Select(r => r.Pill).Distinct()));
            // the runner comes with some engines in Program Files, which the emptied environment can't hide
            bool preinstalled = Environment.GetEnvironmentVariable("CI") != null && el.Summary != "none installed yet";
            if (preinstalled) Skipped("engines: none installed", "the runner ships " + el.Summary);
            else Check(el.Summary == "none installed yet", "engines: the header says so when none are installed", el.Summary);
            var need = el.Needed();
            Check(!need.Any(x => x.Id == "ocr" || x.Id == "ocr-ara") && (preinstalled || need.Count == 7), "engines: Get all I need leaves out the two OCR packs", need.Count + ": " + string.Join(",", need.Select(x => x.Id)));
            Check(el.Rows.All(r => !el.RemoveShownForTest(el.Rows.IndexOf(r))), "engines: Remove is not shown on a closed or missing row");

            EnginePack got = null; int all = 0;
            el.Get += pk => got = pk; el.GetAll += () => all++;
            el.Act(1, "get"); el.Act(-1, "all");
            Check(got == el.Rows[1].Pack && all == 1, "engines: Get and Get all raise their events");
            Check(el.Rows.All(r => r.Pack.SizeMB > 0), "engines: every download has a size for 'Get · N MB'");
            el.Busy = () => true; got = null; el.Act(1, "get");
            Check(got == null, "engines: while one is downloading, another Get waits");
            el.Dispose();
        }
        finally
        {
            foreach (var kv in saved) Environment.SetEnvironmentVariable(kv.Key, kv.Value);
            EnginePacks.OfficeOverride = null; EnginePacks.Override = oldOverride;
        }

        // animations off: choosing a section does not fade
        var w = SettingsWindow("anim-off");
        bool smooth = Ux.Smooth;
        try
        {
            Ux.Smooth = false;
            w.SelectSectionForTest("speed", true);
            Check(!AllControls(w.SettingsHostForTest).OfType<PageFade>().Any() && !AllControls(w).OfType<PageFade>().Any(), "animations off: switching section just switches");
            Check(w.SectionForTest("speed").Visible, "animations off: and the section is there at once");
        }
        finally { Ux.Smooth = smooth; try { w.Close(); w.Dispose(); } catch { } }
    }
}

static partial class Test
{
    // four layout bugs seen on the real window: the clarity slider squashed to nothing, the settings section staying
    // narrow after the window grew, the side menu's glass a row below the page with osu mode on, and a short View button
    static void GlassLayoutTests()
    {
        string d = Path.Combine(root, "glass-layout"); Directory.CreateDirectory(d);
        var was = Paths.DataDir; Paths.DataDir = d;
        ExplorerMenu.FakeForTest = () => false;
        OsuSettings.Load().Set("mode", "on");
        var st = new Settings { FilesRoot = Path.Combine(d, "Files"), WatchDownloads = false, Glass = true };
        st.ToGlass();
        var w = new MainWindow(st, new History(Path.Combine(d, "h.log")), new Snapshot(Path.Combine(d, "s.txt"))) { forTest = true };
        try
        {
            w.StartPosition = FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
            Action<int, int> size = (x, y) => { w.ClientSize = new Size(x, y); for (int i = 0; i < 20; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); } };
            size(1500, 1000);
            w.ShowPageForTest(9); w.SelectSectionForTest("appearance"); size(1500, 1000);
            var page = w.SectionForTest("appearance");
            var slider = page.Controls.OfType<Slider>().FirstOrDefault();
            Check(slider != null && slider.Height >= 20 && slider.Width >= 100, "layout: the glass clarity slider shows", slider == null ? "none" : slider.Size.ToString());
            int wide = page.Width;
            size(1000, 760); size(1500, 1000);
            Check(page.Width == wide, "layout: the settings section grows back with the window", page.Width + " vs " + wide);
            foreach (int i in new[] { 0, 9 })
            {
                w.ShowPageForTest(i); Application.DoEvents();
                Check(Math.Abs(w.NavLensForTest.Y - w.NavChosenForTest.Y) < 1, "layout: the side menu's glass sits on the chosen page", w.NavLensForTest.Y + " vs " + w.NavChosenForTest.Y);
            }
        }
        finally { w.Dispose(); Paths.DataDir = was; st.Glass = false; st.ToGlass(); }
    }
}
