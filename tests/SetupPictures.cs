using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Refill;

// 3.3.0: the Setup screens and the Setup page in Manage, pressed the way a person would. Made-up folders, fake doors into Windows.
// The look tool's order "setup" opens the same screens: before the window it makes a new user, after it "setup 1..7" goes to a screen.
static partial class Test
{
    static void SetupPicture(MainWindow w, int n) => w.SetupStepForTest(n - 1);

    static FlatBtn SetupBtn(MainWindow w, string text) => AllControls(w.SetupPanelForTest).OfType<FlatBtn>().FirstOrDefault(b => b.Text == text);
    static void SetupPress(MainWindow w, string text)
    {
        var quiet = AllControls(w.SetupPanelForTest).OfType<QuietBtn>().FirstOrDefault(b => b.Text == text);
        var b = SetupBtn(w, text);
        if (quiet != null) quiet.PressForTest(); else if (b != null) typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(b, new object[] { EventArgs.Empty });
        else Check(false, "setup: there is a '" + text + "' to press", w.SetupForTest?.Page ?? "no setup");
        Pump(60);
    }
    static MainWindow SetupOpen(string dir, DoorLog log)
    {
        var w = new MainWindow(Settings.Load(), new History(Path.Combine(dir, "h.log")), new Snapshot()) { forTest = true, Text = "TEST", ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), SetupDoorsForTest = log.Doors };
        w.Show(); w.ClientSize = new Size(1000, 720); Pump(100);
        return w;
    }
    static Toggle SetupSwitch(MainWindow w, int i) => AllControls(w.SetupBodyForTest).OfType<Toggle>().Where(t => t.Visible).OrderBy(t => t.Top).ElementAt(i);

    static void SetupKeys330() => ScreenSet(() => { ScreensTab(); ScreensSearch(); });
    // Tab goes through each screen in the order the eye does, and Esc leaves it where it is
    static void ScreensTab()
    {
        string dir = SetupHome("s-tab", out _); var log = FakeDoors();
        using (var w = SetupOpen(dir, log))
            for (int n = 0; n < 7; n++)
            {
                w.SetupStepForTest(n); Pump(120);
                var panel = w.SetupPanelForTest; var order = new List<Control>();
                for (var c = panel.GetNextControl(null, true); c != null; c = panel.GetNextControl(c, true))
                    if (c.TabStop && c.CanSelect) order.Add(c);
                Rectangle At(Control c) => panel.RectangleToClient(c.Parent.RectangleToScreen(c.Bounds));
                var wrong = new List<string>();
                for (int i = 1; i < order.Count; i++)
                {
                    Rectangle p = At(order[i - 1]), r = At(order[i]);
                    bool below = r.Top + r.Height / 2 >= p.Bottom, along = r.Left >= p.Left && r.Top + r.Height / 2 >= p.Top, inside = p.Contains(r);
                    if (!below && !along && !inside) wrong.Add(order[i - 1].GetType().Name + " '" + order[i - 1].Text + "' " + p + " then " + order[i].GetType().Name + " '" + order[i].Text + "' " + r);
                }
                Check(order.Count > 0 && wrong.Count == 0, "setup keys: screen " + n + " tabs in the order you see (" + order.Count + " stops)", string.Join("; ", wrong));
                int step = w.SetupForTest.Step;
                var msg = new Message(); var keys = typeof(MainWindow).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic);
                var args = new object[] { msg, System.Windows.Forms.Keys.Escape };
                keys.Invoke(w, args); Pump(30);
                Check(w.SetupForTest != null && w.SetupForTest.Step == step && panel.Visible, "setup keys: Esc does nothing on screen " + n);
            }
    }
    // the Setup page is found from Settings' search
    static void ScreensSearch()
    {
        string dir = SetupHome("s-find", out _); var mine = Settings.Load(); mine.FilesRoot = Path.Combine(dir, "Mine"); mine.Save(); Directory.CreateDirectory(mine.FilesRoot);
        using (var w = SetupOpen(dir, FakeDoors()))
        {
            w.ShowPageForTest(9); Pump(200);
            foreach (var q in new[] { "setup", "run setup again", "browser extension" })
            {
                w.SearchSettingsForTest(q); Pump(120);
                var it = w.SectionListForTest.Items.FirstOrDefault(i => i.Key == "setup");
                Check(it != null && it.Hits > 0, "setup keys: searching '" + q + "' finds the Setup page", it == null ? "no entry" : it.Hits.ToString());
            }
        }
    }
    static void SetupScreens330() => ScreenSet(() => { ScreensClosed(); ScreensSkipped(); ScreensQuick(); ScreensTrouble(); });
    static void SetupManage330() => ScreenSet(ScreensManage);
    static void SetupFit330() => ScreenSet(ScreensFit);
    static void ScreenSet(Action act)
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        string was = Paths.DataDir;
        try { act(); }
        finally { Paths.DataDir = was; Theme.SetMode(ThemeMode.Dark); Theme.SetAccent(Theme.DefaultAccent); new Settings().ToGlass(); }
    }

    // closed half way: Welcome again, nothing kept
    static void ScreensClosed()
    {
        string dir = SetupHome("s-closed", out _), ini = File.ReadAllText(Paths.SettingsFile); var log = FakeDoors();
        using (var w = SetupOpen(dir, log))
        {
            Check(w.SetupForTest != null && w.SetupForTest.Step == 0 && w.SetupPanelForTest.Visible, "setup: a new user gets Welcome");
            SetupPress(w, "Start"); SetupPress(w, "Next"); SetupPress(w, "Next");
            Check(w.SetupForTest.Page == "popups", "setup: Next goes on", w.SetupForTest.Page);
            w.SetupStepForTest(5);
            var theme = AllControls(w.SetupBodyForTest).OfType<Segmented>().First(); var mode = Theme.Mode;
            theme.Index = 1; Pump(100);
            typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(theme, new object[] { new KeyEventArgs(System.Windows.Forms.Keys.Left) }); Pump(150);
            Check(w.SetupForTest.Page == "look" && !w.SetupBodyForTest.IsDisposed, "setup: the look changes and the screen stays", w.SetupForTest.Page);
            w.Close();
        }
        // (the window's own place and the browser pairing code are kept: they are not choices)
        string Choices(string text) => string.Join("\n", text.Split('\n').Select(x => x.Trim()).Where(x => !x.StartsWith("window=") && !x.StartsWith("dltoken=")));
        Check(Choices(File.ReadAllText(Paths.SettingsFile)) == Choices(ini) && !Directory.Exists(Paths.FilesForTest) && log.Did.Count == 0, "setup: closed half way, nothing is applied", string.Join(",", log.Did));
        using (var w = SetupOpen(dir, log)) { Check(w.SetupForTest?.Step == 0, "setup: and it opens at Welcome again"); w.Close(); }
    }

    static void ScreensSkipped()
    {
        string dir = SetupHome("s-skip", out _); var log = FakeDoors();
        using (var w = SetupOpen(dir, log))
        {
            string files = w.SetupForTest.C.St.FilesRoot; bool dl = w.SetupForTest.C.St.ClipCatch;
            SetupPress(w, "Start"); SetupPress(w, "Skip");
            var clip = SetupSwitch(w, 2); clip.FlipForTest(); Pump(30);
            Check(w.SetupForTest.C.St.ClipCatch != dl, "setup: a switch changes the copy");
            SetupPress(w, "Skip");
            Check(w.SetupForTest.C.St.ClipCatch == dl, "setup: Skip leaves it as it was");
            SetupPress(w, "Skip"); SetupPress(w, "Skip"); SetupPress(w, "Skip");
            Check(w.SetupForTest.Step == SetupRun.Ready && w.SetupForTest.Skipped.Count == 5, "setup: five screens can be skipped", w.SetupForTest.Skipped.Count + "");
            SetupPress(w, "Finish");
            Check(w.SetupForTest == null && !w.SetupPanelForTest.Visible && w.PageNowForTest == 0 && Directory.Exists(files), "setup: Finish opens Home and makes the folder", (w.SetupForTest == null) + " " + w.SetupPanelForTest.Visible + " " + w.PageNowForTest + " " + files);
            Check(Settings.Load().SetupLeft == "sorting|downloads|popups|more|look|extension" && w.SetupCountForTest == 6, "setup: what was skipped waits in Manage", Settings.Load().SetupLeft);
            w.ShowPageForTest(13); Pump(60);
            Check(w.SetupLeftForTest.Count() == 6, "setup page: and is listed there", string.Join(",", w.SetupLeftForTest));
            AllControls(w.PageForTest(13)).OfType<QuietBtn>().First(b => b.Visible).PressForTest(); Pump(60);
            Check(w.SetupCountForTest == 5 && !Settings.Load().SetupLeft.Contains("extension"), "setup page: Not needed drops one for good", Settings.Load().SetupLeft);
            w.Close();
        }
    }

    static void ScreensQuick()
    {
        string dir = SetupHome("s-quick", out _); var log = FakeDoors();
        using (var w = SetupOpen(dir, log))
        {
            SetupPress(w, "Set it up");
            Check(w.SetupForTest.Step == SetupRun.Ready && log.Did.Count == 0, "quick setup: shows the choices first");
            SetupPress(w, "Back"); Check(w.SetupForTest.Step == 0, "quick setup: Back goes to Welcome");
            SetupPress(w, "Set it up");
            AllControls(w.SetupBodyForTest).OfType<SetupLines>().Single().PressForTest("sorting"); Pump(60);
            Check(w.SetupForTest.Page == "sorting" && !AllControls(w.SetupPanelForTest).OfType<QuietBtn>().Any(b => b.Text == "Skip"), "ready: a line opens its screen, with no Skip");
            AllControls(w.SetupBodyForTest).OfType<Pills>().Single().Flip(1);
            SetupPress(w, "Next");
            Check(w.SetupForTest.Step == SetupRun.Ready, "ready: and Next comes back to it");
            SetupPress(w, "Finish"); var got = Settings.Load();
            Check(got.On && !got.Types[Kind.Videos].On && got.Types[Kind.Images].On && !got.Types[Kind.Other].On && got.SetupLeft == "extension", "quick setup: only the extension is left", got.SetupLeft);
            Check(log.Did.Last() == "watch" && !log.Did.Any(x => x.StartsWith("archives") || x.StartsWith("torrents") || x.StartsWith("claude")), "quick setup: Windows is asked nothing that wasn't picked", string.Join(",", log.Did));
            w.Close();
        }
    }

    // someone who has it already: no Setup and no number; each line opens one screen, saved or not
    static void ScreensManage()
    {
        string dir = SetupHome("s-manage", out _); var mine = Settings.Load(); mine.FilesRoot = Path.Combine(dir, "Mine"); mine.Save(); Directory.CreateDirectory(mine.FilesRoot);
        var log = FakeDoors();
        using (var w = SetupOpen(dir, log))
        {
            Check(w.SetupForTest == null && !w.SetupPanelForTest.Visible && w.SetupCountForTest == 0, "setup: someone updating is not asked anything");
            foreach (var key in SetupRun.Keys)
            {
                string ini = File.ReadAllText(Paths.SettingsFile);
                w.ShowPageForTest(13); w.ManageLinesForTest.PressForTest(key); Pump(60);
                Check(w.SetupForTest?.One == key && SetupBtn(w, "Save") != null, "setup page: " + key + " opens by itself");
                var sw = key == "look" ? SetupSwitch(w, 0) : key == "downloads" ? SetupSwitch(w, 0) : key == "more" ? SetupSwitch(w, 6) : SetupSwitch(w, 0);
                sw.FlipForTest(); Pump(120);
                SetupPress(w, "Cancel");
                Check(w.SetupForTest == null && w.PageNowForTest == 13 && File.ReadAllText(Paths.SettingsFile) == ini, "setup page: " + key + " cancelled keeps nothing");
                w.ManageLinesForTest.PressForTest(key); Pump(60);
                (key == "more" ? SetupSwitch(w, 6) : SetupSwitch(w, 0)).FlipForTest(); Pump(120);
                SetupPress(w, "Save");
                Check(w.SetupForTest == null && w.PageNowForTest == 13 && File.ReadAllText(Paths.SettingsFile) != ini, "setup page: " + key + " saved is kept");
                if (key == "more")
                {
                    w.ManageLinesForTest.PressForTest(key); Pump(60); SetupSwitch(w, 5).FlipForTest(); Pump(120); bool early = FindSettings.Load().Picker; SetupPress(w, "Save");
                    Check(!early && FindSettings.Load().Picker, "setup page: the bar under file windows is off, and on only once saved");
                }
            }
            // the latest files switch is kept in search's own file, and only by Save
            foreach (var press in new[] { "Cancel", "Save" })
            {
                w.ShowPageForTest(13); w.ManageLinesForTest.PressForTest("more"); Pump(60);
                SetupSwitch(w, 4).FlipForTest(); Pump(120);
                SetupPress(w, press);
                Check(FindSettings.Load().Latest == (press == "Save"), "setup page: latest files, " + press);
            }
            Check(!GlassUi.On, "setup page: the glass switched off there is off");
            typeof(MainWindow).GetMethod("OpenSetup", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(w, new object[] { null }); Pump(60);
            Check(w.SetupForTest.Page == "sorting" && SetupBtn(w, "Cancel") != null, "run again: starts at Sorting, and can be left");
            for (int i = 0; i < 5; i++) SetupPress(w, "Next");
            string before = File.ReadAllText(Paths.SettingsFile); SetupPress(w, "Finish");
            Check(File.ReadAllText(Paths.SettingsFile) == before && w.PageNowForTest == 13, "run again: nothing touched, nothing changed");
            w.Close();
        }
    }

    // a folder that can't be made: Setup stays open with everything still picked
    static void ScreensTrouble()
    {
        string dir = SetupHome("s-trouble", out _), file = Put(dir, "a file", "x"); var log = FakeDoors();
        using (var w = SetupOpen(dir, log))
        using (var shut = new Timer { Interval = 100 })
        {
            SetupPress(w, "Set it up"); w.SetupForTest.C.St.FilesRoot = Path.Combine(file, "Refill"); w.SetupForTest.C.St.WaitMinutes = 10;
            bool told = false; shut.Tick += (o, e) => { foreach (var d in Application.OpenForms.OfType<DarkDialog>().ToList()) { told = true; d.Close(); } }; shut.Start();
            SetupPress(w, "Finish");
            lock (DarkDialog.OpenedForTest) told |= DarkDialog.OpenedForTest.Remove("Can't use that folder");
            Check(told && w.SetupForTest?.Step == SetupRun.Ready && w.SetupForTest.C.St.WaitMinutes == 10 && log.Did.Count == 0 && Setup.Waiting(Settings.Load()), "setup: a folder that can't be made is told, and Setup stays");
            w.Close();
        }
    }

    // nothing on anything else, and nothing past the edge, at both ends of the text size and in the smallest window
    static void ScreensFit()
    {
        string dir = SetupHome("s-fit", out _); var log = FakeDoors(); var wrong = new List<string>();
        using (var w = SetupOpen(dir, log))
        {
            foreach (int z in new[] { 100, 150 }) foreach (bool small in new[] { false, true }) for (int n = 0; n < 7; n++)
            {
                w.SetZoom(z); w.ClientSize = small ? new Size(1, 1) : new Size(1200, 1000); w.SetupStepForTest(n); Pump(40);
                string what = z + (small ? " small " : " big ") + n + ": ";
                foreach (Control box in new[] { w.SetupPanelForTest, w.SetupBodyForTest })
                {
                    var all = box.Controls.Cast<Control>().Where(c => c.Visible && !(c is OverlayScroll)).ToList();
                    foreach (var c in all) if (c.Left < 0 || c.Right > box.Width + 1) wrong.Add(what + c.GetType().Name + " '" + c.Text + "' leaves the edge " + c.Bounds + " of " + box.Width);
                    for (int i = 0; i < all.Count; i++) for (int j = i + 1; j < all.Count; j++)
                        { var x = Rectangle.Intersect(all[i].Bounds, all[j].Bounds); if (x.Width > 2 && x.Height > 2) wrong.Add(what + all[i].GetType().Name + " '" + all[i].Text + "' on " + all[j].GetType().Name + " '" + all[j].Text + "'"); }
                }
            }
            w.Close();
        }
        Check(wrong.Count == 0, "setup: every screen fits at 100% and 150%, down to the smallest window", string.Join("; ", wrong.Distinct().Take(12)));
    }
}
