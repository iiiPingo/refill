using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// 2.0.2: the tray switch, everything centred, Fizz's theme cards and Echoa's colour row (with Refill's own colour picker)
static partial class Test
{
    static void V202Tests()
    {
        // renaming to a name Windows forbids: refused with a plain message, never a crash. Windows' Path functions
        // throw on " < > | and control characters (Mono doesn't), so TidyName must not hand them what he typed.
        string bad = "<>:\"/\\|?*";
        bool allTidy = true, allSaid = true;
        foreach (char c in bad + "\u0001\t")
        {
            string typed = "my" + c + "file", n = null;
            try { n = Engine.TidyName(@"C:\d\report.pdf", typed); } catch { allTidy = false; continue; }
            if (n != typed + ".pdf") allTidy = false;
            if (Engine.BadName(n) == null) allSaid = false;
        }
        Check(allTidy, "rename: a name with any character Windows forbids is tidied without an error");
        Check(allSaid, "rename: and every one of them is refused with a message");
        Check(Engine.BadName(Engine.TidyName(@"C:\d\a.pdf", "a\"b")) == "Names can't have \" in them.", "rename: the message names the character", Engine.BadName(Engine.TidyName(@"C:\d\a.pdf", "a\"b")));
        Check(Engine.TidyName(@"C:\d\a.pdf", "x.tar.gz") == "x.tar.gz" && Engine.TidyName(@"C:\d\a.pdf", "x.") == "x..pdf" && Engine.TidyName(@"C:\d.v2\a", "b") == "b"
              && Engine.TidyName(@"C:\d\a.pdf", "") == "" && Engine.TidyName(null, "b") == "b" && Engine.TidyName(@"C:\d\a.pdf", null) == "",
              "rename: endings are found the same way as before (dots in folder names ignored, empty and missing names safe)");
        {
            string rr = Path.Combine(root, "rename202");
            Directory.CreateDirectory(rr);
            var h = new History(Path.Combine(rr, "h.log"));
            var e = new Engine(new Settings { FilesRoot = Path.Combine(rr, "Files"), WatchDownloads = false }, h, new Snapshot(Path.Combine(rr, "s.txt")));
            string file = Path.Combine(rr, "notes.txt");
            File.WriteAllText(file, "x");
            bool refused = true; string firstErr = null;
            foreach (string t in new[] { "a\"b", "a<b", "a>b", "a|b", "a\u0007b", "a?b", "a*b" })
            {
                string err = null; MoveRecord moved = null;
                try { moved = e.Rename(file, t, out err); } catch (Exception ex) { err = null; firstErr = firstErr ?? t + ": " + ex.Message; refused = false; continue; }
                if (moved != null || err == null || !File.Exists(file)) { refused = false; firstErr = firstErr ?? t; }
            }
            Check(refused, "rename: the engine turns down each forbidden name and leaves the file as it was", firstErr);
        }

        // the popup's fade: closing or disposing it mid-fade stops its timers, so no tick touches a disposed window
        {
            string Pump(int ms)
            {
                var until = DateTime.UtcNow.AddMilliseconds(ms);
                try { while (DateTime.UtcNow < until) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(10); } }
                catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
                return null;
            }
            PopupItem Item() { var it = new PopupItem { Title = "Downloaded cat.jpg", Sub = "120 KB" }; it.Buttons.Add(("Open", true, () => null)); return it; }

            var host = new PopupHost();
            try
            {
                var a = new Popup(Item(), host);
                a.ShowQuietly();
                bool fadingIn = a.FadingForTest;
                a.Close(); a.Dispose();
                string e1 = Pump(400);
                Check(fadingIn && e1 == null && !a.FadingForTest, "popup: closed while it fades in, its timer stops (no error after)", e1);

                var b = new Popup(Item(), host);
                b.ShowQuietly();
                b.Dispose();
                string e2 = Pump(400);
                Check(e2 == null && !b.FadingForTest, "popup: disposed while it fades in, nothing touches it after", e2);

                var c = new Popup(Item(), host);
                c.ShowQuietly();
                Pump(250);
                c.FadeOutForTest();
                bool fadingOut = c.FadingForTest;
                Pump(40);
                c.Close(); c.Dispose();
                string e3 = Pump(400);
                Check(fadingOut && e3 == null && !c.FadingForTest, "popup: closed while it fades out, its timer stops too", e3);

                var d = new Popup(Item(), host);
                d.ShowQuietly();
                d.FadeOutForTest();
                string e4 = Pump(1200);
                Check(e4 == null && d.IsDisposed, "popup: a normal fade out still closes and disposes it", e4);
            }
            finally { host.Dispose(); }
        }

        // the smallest window: asking for a tiny client size gives the smallest real one, and the pages fill it.
        // On Windows the window was clamped but ClientSize said 1 x 1, so every page was laid out 0 pixels wide.
        {
            string rr = Path.Combine(root, "smallest202");
            Directory.CreateDirectory(rr);
            var st2 = new Settings { FilesRoot = Path.Combine(rr, "Files"), WatchDownloads = false };
            using (var win = new MainWindow(st2, new History(Path.Combine(rr, "h.log")), new Snapshot(Path.Combine(rr, "s.txt"))) { forTest = true })
            {
                win.StartPosition = System.Windows.Forms.FormStartPosition.Manual; win.Location = new Point(0, 0); win.Show();
                foreach (int z in new[] { 100, 90 })
                {
                    win.SetZoom(z);
                    win.ClientSize = new Size(1, 1);
                    for (int i = 0; i < 3; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                    float sc = win.ScaleForTest;
                    var min = new Size((int)Math.Round(780 * sc), (int)Math.Round(520 * sc));
                    Check(win.ClientSize.Width >= min.Width && win.ClientSize.Height >= min.Height, "smallest window at " + z + "%: a tiny size asked for gives the smallest real window", win.ClientSize + " vs " + min);
                    win.ShowPageForTest(0);
                    var pg = win.PageForTest(0);
                    Check(pg.ClientSize.Width > min.Width / 2, "smallest window at " + z + "%: the page fills it (not 0 wide)", pg.ClientSize.Width.ToString());
                }
                win.SetZoom(100);
            }
        }

        // the test run itself: a dialog that pops up during a test closes itself and is noted, instead of freezing the run
        {
            var t0 = DateTime.UtcNow;
            DarkDialog.Tell(null, "Stray message for the test", "This closes by itself.", 1f);
            bool noted;
            lock (DarkDialog.OpenedForTest) { noted = DarkDialog.OpenedForTest.Remove("Stray message for the test"); }
            Check(noted && (DateTime.UtcNow - t0).TotalSeconds < 20, "tests: a dialog opened during the run closes itself and is reported (no frozen run)");
        }

        // the setting: off unless turned on, and it survives a save
        Check(!new Settings().Tray, "tray: off by default (no icon unless you ask for one)");
        var f = Path.Combine(root, "tray-settings.ini");
        File.WriteAllText(f, "popups=1\r\n");
        Check(!Settings.Load(f).Tray, "tray: an older settings.ini without the line keeps it off");
        var st = new Settings { Tray = true }; st.Save(f);
        Check(Settings.Load(f).Tray, "tray: turned on, it stays on after a save and load");
        st.Tray = false; st.Save(f);
        Check(!Settings.Load(f).Tray, "tray: turned off again, it stays off");

        // the icon: there only while the switch is on, gone at once when it's turned off or Refill exits
        var cur = new Settings { Tray = true };
        var edits = new List<Settings>();
        bool opened = false, exited = false;
        var tray = new TrayIcon(() => opened = true, () => exited = true, () => cur, change => { change(cur); edits.Add(cur); });
        tray.Sync(new Settings { Tray = false });
        Check(!tray.Shown, "tray: switch off, no icon");
        tray.Sync(cur);
        Check(tray.Shown, "tray: switch on, the icon shows");
        Check(tray.TipForTest == "Refill", "tray: its tooltip says Refill", tray.TipForTest);
        tray.Sync(new Settings { Tray = false });
        Check(!tray.Shown, "tray: switched off again, the icon is taken away");
        tray.Sync(cur); tray.Dispose();
        Check(!tray.Shown, "tray: Refill exiting takes the icon away (no dead icon by the clock)");
        Check(TrayIcon.Tip(new Settings { PausedUntil = DateTime.MaxValue }) == "Refill: paused", "tray: the tooltip says when sorting is paused");
        Check(TrayIcon.Tip(new Settings { On = false }) == "Refill: sorting is off", "tray: and when sorting is off");

        var m = tray.BuildMenu();
        var items = m.Items.OfType<ToolStripMenuItem>().Select(i => i.Text).ToList();
        Check(items.SequenceEqual(new[] { "Open Refill", "Search files", "Shelf", "Pause 1 hour", "Pause until I resume", "Hide this icon", "Exit Refill" }), "tray menu: Open, Pause, Hide, Exit", string.Join(", ", items));
        m.Items.OfType<ToolStripMenuItem>().First(i => i.Text == "Pause 1 hour").PerformClick();
        Check(cur.PausedUntil > DateTime.UtcNow.AddMinutes(55), "tray menu: Pause 1 hour pauses sorting");
        Menus.Free(m);
        m = tray.BuildMenu();
        items = m.Items.OfType<ToolStripMenuItem>().Select(i => i.Text).ToList();
        Check(items.Contains("Resume sorting") && !items.Contains("Pause 1 hour"), "tray menu: paused, it offers Resume instead", string.Join(", ", items));
        m.Items.OfType<ToolStripMenuItem>().First(i => i.Text == "Resume sorting").PerformClick();
        Check(cur.PausedUntil < DateTime.UtcNow, "tray menu: Resume sorting resumes");
        m.Items.OfType<ToolStripMenuItem>().First(i => i.Text == "Open Refill").PerformClick();
        m.Items.OfType<ToolStripMenuItem>().First(i => i.Text == "Exit Refill").PerformClick();
        Check(opened && exited, "tray menu: Open Refill and Exit Refill do what they say");
        m.Items.OfType<ToolStripMenuItem>().First(i => i.Text == "Hide this icon").PerformClick();
        Check(!cur.Tray, "tray menu: Hide this icon turns the switch off");
        Menus.Free(m);

        // drawn glyphs: + and - sit in the exact middle of their buttons at every zoom
        Check(Icons.Has("") && Icons.Has("") && Icons.Has(""), "centring: +, - and x have drawn shapes");
        foreach (float z in new[] { 0.8f, 1f, 1.25f, 1.5f })
            foreach (var t in new[] { "+", "−", "-" })
            {
                using (var b = new FlatBtn(t, z) { Size = new Size((int)Math.Round(40 * z), (int)Math.Round(32 * z)) })
                using (var bmp = new Bitmap(b.Width, b.Height))
                {
                    b.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    var box = Ink(bmp, Theme.Text);
                    float dx = box.X + box.Width / 2f - bmp.Width / 2f, dy = box.Y + box.Height / 2f - bmp.Height / 2f;
                    Check(box.Width > 2 && Math.Abs(dx) <= 1.01f && Math.Abs(dy) <= 1.01f, "centring: \"" + t + "\" in the middle of its button at " + (int)(z * 100) + "%", "off by " + dx + ", " + dy + " box " + box);
                }
            }

        // the colour maths behind the picker
        foreach (var c in Theme.Presets)
        {
            ColourPad.ToHsv(c, out var h, out var s, out var v);
            var back = ColourPad.FromHsv(h, s, v);
            Check(Math.Abs(back.R - c.R) <= 1 && Math.Abs(back.G - c.G) <= 1 && Math.Abs(back.B - c.B) <= 1, "colour picker: " + Theme.Hex(c) + " goes round HSV unchanged", Theme.Hex(back));
        }

        // Echoa's colour row: presets pick at once, the + circle opens the picker, Cancel changes nothing
        var row = new SwatchRow(1f) { Width = 600 };
        Color? got = null; int fired = 0;
        row.Picked += c => { got = c; fired++; };
        row.Choose(2);
        Check(fired == 1 && got.Value.ToArgb() == Theme.Presets[2].ToArgb(), "colour row: a family colour is picked with one click");
        row.AskCustom = c => null;
        row.Choose(row.Count - 1);
        Check(fired == 1 && row.Value.ToArgb() == Theme.Presets[2].ToArgb(), "colour row: Cancel in the colour picker changes nothing");
        row.AskCustom = c => Color.FromArgb(18, 52, 86);
        row.Choose(row.Count - 1);
        Check(fired == 2 && row.Value.ToArgb() == Color.FromArgb(18, 52, 86).ToArgb(), "colour row: a custom colour from the picker is used");
        Check(row.Cell(0).Width == 36 && row.Cell(0).Y == 0, "colour row: 36 px circles, centred in the 36 px row", row.Cell(0).ToString());
        row.Dispose();

        // Refill's own colour picker (no white Windows dialog)
        using (var dlg = new ColourDialog(Color.FromArgb(255, 176, 32), 1f))
        {
            Check(dlg.Value.ToArgb() == Color.FromArgb(255, 176, 32).ToArgb(), "colour picker: starts on the current colour");
            dlg.TypeHexForTest("#3366ff");
            Check(dlg.Value.ToArgb() == Color.FromArgb(0x33, 0x66, 0xff).ToArgb(), "colour picker: typing a hex code sets the colour", Theme.Hex(dlg.Value));
            dlg.TypeHexForTest("12ab");
            Check(dlg.Value.ToArgb() == Color.FromArgb(0x33, 0x66, 0xff).ToArgb(), "colour picker: half a hex code is ignored until it's whole");
            dlg.PickSwatchForTest(4);
            Check(dlg.Value.ToArgb() == Theme.Presets[4].ToArgb(), "colour picker: its family colours work");
            dlg.DragForTest(new PointF(1, 0), 0);
            Check(dlg.Value.ToArgb() == Color.FromArgb(255, 0, 0).ToArgb(), "colour picker: the square and hue bar give full red at the top right", Theme.Hex(dlg.Value));
            Check(dlg.BackColor.ToArgb() == Theme.Bg.ToArgb(), "colour picker: dark like the rest of Refill");
        }

        // Fizz's theme cards
        var cards = new ThemeCards(1f) { Width = 600, Mode = ThemeMode.Dark };
        ThemeMode? pickedMode = null;
        cards.Picked += x => pickedMode = x;
        cards.Pick(1);
        Check(pickedMode == null, "theme cards: clicking the one in use does nothing");
        cards.Pick(2);
        Check(pickedMode == ThemeMode.Light && cards.Mode == ThemeMode.Light, "theme cards: OLED, Dark, Light in that order, a click picks");
        Check(cards.Cell(0).Width == cards.Cell(1).Width && Math.Abs(cards.Cell(2).Width - cards.Cell(0).Width) <= 2 && cards.Cell(2).Right == 600, "theme cards: three equal cards fill the row");
        cards.Dispose();

        // Settings: the cards, the colour row and the tray switch, on one field column
        var dir = Path.Combine(root, "s202"); Directory.CreateDirectory(dir);
        var wst = new Settings { FilesRoot = Path.Combine(root, "Files"), WatchDownloads = false };
        var w = new MainWindow(wst, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
        try
        {
            w.ShowPageForTest(9);
            Check(w.TrayToggleForTest != null && !w.TrayToggleForTest.On, "settings: the tray switch is there, off");
            Check(w.ThemeCardsForTest != null && w.ThemeCardsForTest.Mode == Theme.Mode, "settings: the theme cards show the theme in use");
            // 2.2.0: Settings is in sections; every labelled picker in every section starts on the same line
            var left = new List<int>(); int segCount = 0;
            foreach (var key in SettingsKeys)
            {
                w.SelectSectionForTest(key); Application.DoEvents();
                var page = w.SettingsScrollForTest;
                int col0 = page.Controls.OfType<Label>().Where(l => l.Text.Length > 0).Min(x => x.Left);   // the cards' inner left edge
                // pickers with a label in front of them (the TorBox one stands alone under its heading)
                var segs = page.Controls.OfType<Segmented>().Where(x => x.Left > col0).ToList();
                segCount += segs.Count; left.AddRange(segs.Select(x => x.Left));
                foreach (var sg in segs)
                {
                    var lbl = page.Controls.OfType<Label>().FirstOrDefault(l => l.Left == col0 && l.Right <= sg.Left && Math.Abs(l.Top - sg.Top) < 6);
                    Check(lbl != null && (lbl.Top == sg.Top && lbl.Height == sg.Height), "centring: the label beside " + string.Join("/", sg.Items) + " is the same height (text centred on the picker)", lbl == null ? "no label" : lbl.Top + "/" + lbl.Height + " vs " + sg.Top + "/" + sg.Height);
                }
                // steppers: the value sits exactly between its - and + buttons
                foreach (var v in page.Controls.OfType<Label>().Where(l => l.TextAlign == ContentAlignment.MiddleCenter))
                {
                    var minus = page.Controls.OfType<FlatBtn>().FirstOrDefault(bt => bt.Text == "\u2212" && bt.Top == v.Top && bt.Right <= v.Left && v.Left - bt.Right < 12);
                    var plus = page.Controls.OfType<FlatBtn>().FirstOrDefault(bt => bt.Text == "+" && bt.Top == v.Top && bt.Left >= v.Right && bt.Left - v.Right < 12);
                    if (minus == null || plus == null) continue;
                    Check(v.Left - minus.Right == plus.Left - v.Right && v.Height == minus.Height, "centring: stepper value \"" + v.Text + "\" sits in the middle of its - and + buttons", (v.Left - minus.Right) + " vs " + (plus.Left - v.Right));
                }
            }
            Check(segCount >= 8 && left.Distinct().Count() == 1, "centring: every labelled picker in Settings starts at the same x", string.Join(",", left.Distinct()));
            var sw = w.SwatchesForTest;
            Check(sw != null && left.Count > 0 && sw.Left == left[0], "centring: the colour row starts on that line too", sw?.Left + " vs " + (left.Count > 0 ? left[0] : -1));
            foreach (int z in new[] { 80, 150, 100 })
            {
                w.SetZoom(z);
                foreach (var key in SettingsKeys)
                {
                    w.SelectSectionForTest(key); Application.DoEvents();
                    var pg = w.SettingsScrollForTest;
                    var widest = pg.Controls.Cast<Control>().OrderByDescending(c => c.Right).First();
                    Check(widest.Right <= pg.ClientSize.Width + 1, "centring: nothing in Settings (" + key + ") runs past the page at " + z + "% (no sideways scrolling)", widest.GetType().Name + " " + widest.Text + " ends at " + widest.Right + " of " + pg.ClientSize.Width);
                }
            }
            Theme.Zoom = 1f;
            w.ThemeCardsForTest.Pick(2);
            Check(Theme.Mode == ThemeMode.Light && w.ThemeCardsForTest.Mode == ThemeMode.Light, "settings: picking the Light card switches the theme (and the rebuilt page keeps it)");
            w.SetTheme(ThemeMode.Dark);

            // 2.0.3: Settings says whether the browser extension is set up
            LocalApi.ForgetSeenForTest();
            w.SetTheme(ThemeMode.Light);
            Func<Label> extLbl = () => w.SectionForTest("browser").Controls.OfType<Label>().FirstOrDefault(l => l.Text.StartsWith("Not set up yet") || l.Text.StartsWith("Connected to") || l.Text.StartsWith("Browser downloads are off"));
            Check(extLbl()?.Text.StartsWith("Not set up yet. Click Get the extension") == true, "2.0.3 browser: before the extension calls in, Settings says how to set it up", extLbl()?.Text);
            var ua = "Mozilla/5.0 (Windows NT 10.0) AppleWebKit/537.36 Chrome/131.0 Safari/537.36";
            var badReq = new Http.Request { Method = "GET", Path = "/ping" }; badReq.Headers["Host"] = "127.0.0.1:17345"; badReq.Headers["X-Refill-Token"] = "wrong"; badReq.Headers["User-Agent"] = ua;
            LocalApi.Handle(badReq, wst);
            Check(!File.Exists(LocalApi.SeenFile), "2.0.3 browser: an unpaired call doesn't count as set up");
            var okReq = new Http.Request { Method = "GET", Path = "/ping" }; okReq.Headers["Host"] = "127.0.0.1:17345"; okReq.Headers["X-Refill-Token"] = wst.DlToken; okReq.Headers["User-Agent"] = ua;
            LocalApi.Handle(okReq, wst);
            Check(LocalApi.LastSeen(out var seenB, out var seenT) && seenB == "Chrome" && (DateTime.UtcNow - seenT).TotalMinutes < 1, "2.0.3 browser: a paired call is noted with the browser's name", seenB);
            w.SetTheme(ThemeMode.Dark);
            Check(extLbl()?.Text.StartsWith("Connected to Chrome (last seen just now)") == true, "2.0.3 browser: then Settings says it's connected", extLbl()?.Text);
            var now = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
            Check(MainWindow.ExtensionStatus(true, "Edge", now.AddHours(-3), now).Contains("Edge (last seen 3 hours ago)")
                  && MainWindow.ExtensionStatus(true, "Edge", now.AddDays(-1.2), now).Contains("yesterday")
                  && MainWindow.ExtensionStatus(false, "Edge", now, now).StartsWith("Browser downloads are off")
                  && !MainWindow.ExtensionStatus(true, null, now, now).Contains("\u2014"), "2.0.3 browser: the status reads right for hours, days and switched off");
            LocalApi.ForgetSeenForTest();

            // 2.0.3: rows laid out again while the page is scrolled land where they belong (no cards on top of each other)
            {
                w.ShowPageForTest(9);
                if (!w.Visible) w.Show();
                w.SelectSectionForTest("downloads");
                for (int i = 0; i < 5; i++) Application.DoEvents();
                var pg = w.SettingsScrollForTest;
                var tops = pg.Controls.Cast<Control>().ToDictionary(c => c, c => c.Top - pg.AutoScrollPosition.Y);
                pg.AutoScrollPosition = new Point(0, 700);
                int w0 = w.Width;
                w.Width = w0 + 60; Application.DoEvents();
                w.Width = w0; Application.DoEvents();
                var moved = tops.Where(kv => kv.Key.Top - pg.AutoScrollPosition.Y != kv.Value).Select(kv => kv.Key.GetType().Name + " " + kv.Key.Text + " " + kv.Value + "->" + (kv.Key.Top - pg.AutoScrollPosition.Y)).ToList();
                Check(pg.AutoScrollPosition.Y != 0 && moved.Count == 0, "2.0.3 settings: after a resize while scrolled, every row is back in its own place", pg.AutoScrollPosition.Y + " / " + string.Join("; ", moved.Take(4)));
            }
        }
        finally { w.Close(); w.Dispose(); Theme.SetMode(ThemeMode.Dark); }
    }

    // the bounding box of pixels close to a colour
    static Rectangle Ink(Bitmap b, Color c)
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
            {
                var p = b.GetPixel(x, y);
                if (Math.Abs(p.R - c.R) + Math.Abs(p.G - c.G) + Math.Abs(p.B - c.B) > 90) continue;
                x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
            }
        return x1 < 0 ? Rectangle.Empty : Rectangle.FromLTRB(x0, y0, x1 + 1, y1 + 1);
    }

    // 2.0.2 renders: the Look card (theme cards, colour row), the colour picker, the tray menu, at 80 / 100 / 150% and in Light
    static void Render202(string outDir, Settings st, History hist, Action settle)
    {
        var w = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "snapshot.txt"))) { forTest = true };
        Shot(w, 9, Path.Combine(outDir, "202-1-settings-top.png"), false, settle);
        Shot(w, 9, Path.Combine(outDir, "202-2-settings-look.png"), false, () => { w.ScrollToThemeForTest(); settle(); w.SwatchesForTest?.HoverForTest(3); w.ThemeCardsForTest?.HoverForTest(0); settle(); });
        w.SetTheme(ThemeMode.Light);
        Shot(w, 9, Path.Combine(outDir, "202-3-settings-look-light.png"), false, () => { w.ScrollToThemeForTest(); settle(); });
        w.SetTheme(ThemeMode.Oled);
        Shot(w, 9, Path.Combine(outDir, "202-4-settings-look-oled.png"), false, () => { w.ScrollToThemeForTest(); settle(); });
        w.SetTheme(ThemeMode.Dark);
        foreach (int z in new[] { 80, 150 })
        {
            w.SetZoom(z);
            Shot(w, 9, Path.Combine(outDir, "202-5-settings-look-" + z + ".png"), false, () => { w.ScrollToThemeForTest(); settle(); });
            Shot(w, 9, Path.Combine(outDir, "202-6-settings-downloads-" + z + ".png"), false, () => { w.ScrollSettingsForTest(0); settle(); });
        }
        w.SetZoom(100);
        Shot(w, 9, Path.Combine(outDir, "202-6-settings-downloads-100.png"), true, () => { w.ScrollSettingsForTest(0); settle(); });
        Theme.Zoom = 1f;

        Shot(new ColourDialog(Color.FromArgb(76, 168, 255), 1f), -2, Path.Combine(outDir, "202-7-colour-picker.png"));
        Shot(new ColourDialog(Color.FromArgb(76, 168, 255), 1.5f), -2, Path.Combine(outDir, "202-7-colour-picker-150.png"));
        Theme.SetMode(ThemeMode.Light);
        Shot(new ColourDialog(Color.FromArgb(255, 92, 158), 1f), -2, Path.Combine(outDir, "202-8-colour-picker-light.png"));
        Theme.SetMode(ThemeMode.Dark);

        // the tray menu, running and paused (Mono's menu layout can't show this kind of menu, so it's skipped there)
        int n = 0;
        foreach (var paused in new[] { false, true })
        try
        {
            var cur = new Settings { Tray = true, PausedUntil = paused ? DateTime.MaxValue : DateTime.MinValue };
            var t = new TrayIcon(() => { }, () => { }, () => cur, x => { });
            var m = t.BuildMenu();
            Menus.Even(m);
            // shown over a plain window (Mono needs an owner), then captured off the screen
            using (var under = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), Size = new Size(m.Width + 80, m.Height + 80), BackColor = Color.FromArgb(40, 44, 52), ShowInTaskbar = false })
            {
                under.Show();
                for (int i = 0; i < 5; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                m.Show(under, new Point(40, 40));
                for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                using (var b = new Bitmap(under.Width, under.Height))
                {
                    using (var g = Graphics.FromImage(b)) g.CopyFromScreen(Point.Empty, Point.Empty, b.Size);
                    b.Save(Path.Combine(outDir, "202-9-tray-menu" + (++n == 1 ? "" : "-paused") + ".png"), ImageFormat.Png);
                }
                m.Close();
            }
            Menus.Free(m);
            t.Dispose();
        }
        catch (NullReferenceException) when (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (tray menu: not drawn under Mono)"); }
    }

    static int Render202Only(string outDir)
    {
        Directory.CreateDirectory(outDir);
        dl = Path.Combine(root, "Downloads"); files = Path.Combine(root, "Files"); data = Path.Combine(root, "AppData");
        Directory.CreateDirectory(dl); Directory.CreateDirectory(files);
        Paths.DataDir = data;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) AppFonts.UseInstalled("Lexend Medium", "Lexend");
        Action settle = () => { for (int i = 0; i < 40; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); } };
        try
        {
            var st = new Settings { FilesRoot = files, WatchDownloads = false };
            st.Watch.Add(dl);
            Render202(outDir, st, new History(Path.Combine(data, "history.log")), settle);
            Console.WriteLine("rendered to " + outDir);
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
