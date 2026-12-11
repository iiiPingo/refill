using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Refill;
using WK = System.Windows.Forms.Keys;

// The Unified Plan, the power-ups and Rename: animation math, smart download features, torrent sorting.
static partial class Test
{
    static bool Near(double a, double b, double eps = 1e-6) => Math.Abs(a - b) <= eps;

    static void AnimTests()
    {
        // ---- easing math
        Check(Near(Ease.OutCubic(0), 0) && Near(Ease.OutCubic(1), 1) && Near(Ease.OutCubic(0.5), 0.875), "ease: out cubic 0, 0.5, 1");
        Check(Near(Ease.OutCubic(-3), 0) && Near(Ease.OutCubic(7), 1), "ease: clamped outside 0..1");
        bool mono = true; double prev = -1;
        for (int i = 0; i <= 100; i++) { double v = Ease.OutCubic(i / 100.0); if (v < prev) mono = false; prev = v; }
        Check(mono, "ease: out cubic never goes backwards");
        double peak = Enumerable.Range(0, 101).Select(i => Ease.OutBack(i / 100.0)).Max();
        Check(peak > 1.0 && peak < 1.12 && Near(Ease.OutBack(1), 1) && Near(Ease.OutBack(0), 0), "ease: the spring goes a little past the end and settles", peak.ToString("0.000"));
        Check(Near(Ease.InOutCubic(0.5), 0.5) && Near(Ease.InOutCubic(0), 0) && Near(Ease.InOutCubic(1), 1), "ease: in-out cubic is symmetric");
        Check(Near(Ease.Progress(90, 180), 0.5) && Near(Ease.Progress(400, 180), 1) && Near(Ease.Progress(5, 0), 1), "ease: progress by time, zero length lands at once");
        var mix = Ease.Mix(Color.FromArgb(255, 0, 0, 0), Color.FromArgb(255, 200, 100, 50), 0.5);
        Check(mix.R == 100 && mix.G == 50 && mix.B == 25 && mix.A == 255, "ease: colours mix half way", mix.ToString());
        double f1 = Ease.Follow(0.2, 0.6, 90);
        Check(Near(f1, 0.4, 1e-9), "progress bar: half the gap closes every 90 ms", f1.ToString());
        Check(Ease.Follow(0.8, 0.3, 10) == 0.3, "progress bar: a value that goes down lands at once (no slide backwards)");
        Check(Ease.Follow(0.5995, 0.6, 1) == 0.6, "progress bar: snaps when it's close");
        Check(Ease.Follow(double.NaN, 0.4, 5) == 0.4, "progress bar: a new bar starts at its value");
        Check(Near(Ease.Coast(2, 110), 1) && Ease.Coast(2, 1000) < 0.01, "momentum: speed halves every 110 ms");

        // ---- the clock: runs only while something moves, a hand-stepped clock in tests
        bool keepOff = Anim.Off, keepSmooth = Ux.Smooth;
        try
        {
            Anim.Off = false; Ux.Smooth = true; Anim.NowForTest = 0;
            int frames = 0;
            var t = new Tween(0, () => frames++);
            bool done = false; t.Done += () => done = true;
            t.To(1, 180);
            Check(t.Running && Anim.Running == 1 && Near(t.Value, 0), "tween: starts where it was");
            Anim.AdvanceForTest(90);
            Check(Near(t.Value, Ease.OutCubic(0.5)) && frames == 1, "tween: half way in time is 87.5% of the way (ease out)", t.Value.ToString("0.000"));
            Anim.AdvanceForTest(100);
            Check(Near(t.Value, 1) && !t.Running && done && Anim.Running == 0, "tween: lands, says done, the clock has nothing left");
            Check(!Anim.TimerOn, "idle: no timer running once everything has landed (0% CPU)");
            t.To(0, 200); Anim.AdvanceForTest(50); t.To(0, 200);
            Check(t.Running && Anim.Running == 1, "tween: asking for the same target again doesn't restart it");
            t.Snap(0.25);
            Check(!t.Running && Near(t.Value, 0.25) && Anim.Running == 0, "tween: snap stops it on the spot");
            Ux.Smooth = false;
            t.To(1, 200);
            Check(!t.Running && Near(t.Value, 1), "Smooth off: values land at once");
            Ux.Smooth = true; Anim.Off = true;
            t.To(0, 200);
            Check(!t.Running && Near(t.Value, 0), "tests and renders: values land at once");
            Anim.Off = false;

            // controls
            var btn = new FlatBtn("Go", 1f);
            btn.CreateControl();
            Anim.NowForTest = 0;
            typeof(System.Windows.Forms.Control).GetMethod("OnMouseEnter", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(btn, new object[] { EventArgs.Empty });
            Anim.AdvanceForTest(60);
            Check(btn.HoverForTest > 0.5 && btn.HoverForTest < 1, "button: the hover colour fades in", btn.HoverForTest.ToString("0.00"));
            Anim.AdvanceForTest(100);
            Check(Near(btn.HoverForTest, 1), "button: fully lit after 120 ms");
            var tog = new Toggle("Thing", 1f);
            tog.On = true;
            Check(Near(tog.KnobForTest, 1), "toggle: set from the code, the knob is already there");
            tog.CreateControl();
            typeof(System.Windows.Forms.Control).GetMethod("OnClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(tog, new object[] { EventArgs.Empty });
            Check(!tog.On && tog.KnobForTest > 0.9, "toggle: a click flips it at once and the knob starts sliding");
            Anim.AdvanceForTest(110);
            Check(tog.KnobForTest > -0.15 && tog.KnobForTest < 0.6, "toggle: the knob is on its way", tog.KnobForTest.ToString("0.00"));
            Anim.AdvanceForTest(200);
            Check(Near(tog.KnobForTest, 0), "toggle: and lands");
            var seg = new Segmented(1f, "A", "B", "C");
            seg.Pick(2);
            Anim.AdvanceForTest(100);
            Check(seg.Index == 2 && seg.SlideForTest > 1 && seg.SlideForTest < 2, "segmented: the raised pill glides to the pick", seg.SlideForTest.ToString("0.00"));
            Anim.AdvanceForTest(200);
            Check(Near(seg.SlideForTest, 2), "segmented: and stops under it");
            seg.Index = 0;
            Check(Near(seg.SlideForTest, 0), "segmented: set from the code, it jumps");
            btn.Dispose(); tog.Dispose(); seg.Dispose();
        }
        finally { Anim.ResetForTest(); Anim.Off = keepOff; Ux.Smooth = keepSmooth; }

        // ---- the sidebar header
        string r = Path.Combine(root, "header");
        Directory.CreateDirectory(r);
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        using (var w = new MainWindow(st, new History(Path.Combine(r, "h.log")), new Snapshot(Path.Combine(r, "s.txt"))) { forTest = true })
        {
            w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
            var open = w.FoldBoxForTest;
            Check(open.X < (int)(30 * 1f) && open.Width >= 30, "header: open, the glyph sits at the left, beside the wordmark", open.ToString());
            Check(w.NavTipForTest(1000) == "Collapse sidebar", "header: tooltip says Collapse sidebar when open");
            w.FoldNav(true);
            var shut = w.FoldBoxForTest;
            Check(Math.Abs(shut.X + shut.Width / 2 - 30) <= 1, "header: folded, the glyph is centred in the slim menu", shut.ToString());
            Check(w.NavTipForTest(1000) == "Expand sidebar", "header: tooltip says Expand sidebar when folded");
            w.FoldNav(false);
        }
        using (var g1 = Theme.RenderGlyph(28, Color.White))
        {
            int lit = 0, edge = 0;
            for (int y = 0; y < 28; y++) for (int x = 0; x < 28; x++) { var c = g1.GetPixel(x, y); if (c.A > 128) { lit++; if (x == 0 || x == 27) edge++; } }
            Check(lit > 150 && edge > 0 && g1.GetPixel(14, 3).A < 40, "header: the glyph has no tile, fills the square edge to edge", lit + " lit, " + edge + " at the sides");
        }
        Check(Theme.Edge != Color.Empty, "hairlines: every theme has a colour for the 1px lines");
    }

    static byte[] B(params int[] x) { var b = new byte[Math.Max(x.Length, 16)]; for (int i = 0; i < x.Length; i++) b[i] = (byte)x[i]; return b; }

    // missing file endings, previews on rows
    static void SniffTests()
    {
        Check(Sniff.Ext(B(0xFF, 0xD8, 0xFF, 0xE0), 16) == ".jpg", "sniff: jpg");
        Check(Sniff.Ext(B(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A), 16) == ".png", "sniff: png");
        var webp = B('R', 'I', 'F', 'F', 0, 0, 0, 0, 'W', 'E', 'B', 'P');
        Check(Sniff.Ext(webp, 16) == ".webp", "sniff: webp");
        var mp4 = B(0, 0, 0, 0x20, 'f', 't', 'y', 'p', 'i', 's', 'o', 'm');
        Check(Sniff.Ext(mp4, 16) == ".mp4", "sniff: mp4", Sniff.Ext(mp4, 16));
        Check(Sniff.Ext(B('%', 'P', 'D', 'F', '-'), 16) == ".pdf", "sniff: pdf");
        Check(Sniff.Ext(B('P', 'K', 3, 4), 16) == ".zip", "sniff: zip");
        Check(Sniff.Ext(B('M', 'Z'), 16) == ".exe", "sniff: a program");
        Check(Sniff.Ext(B(1, 2, 3, 4), 16) == null, "sniff: unknown bytes stay unknown");
        Check(Sniff.FromMime("image/jpeg; charset=x") == ".jpg" && Sniff.FromMime("application/pdf") == ".pdf", "sniff: from the site's Content-Type");

        string d = Path.Combine(root, "sniff"); Directory.CreateDirectory(d);
        string twitter = Path.Combine(d, "HZOJvdqWAAENWyX");
        File.WriteAllBytes(twitter, B(0xFF, 0xD8, 0xFF, 0xE1, 1, 2, 3));
        Check(Sniff.NameWithEnding(twitter) == "HZOJvdqWAAENWyX.jpg", "ending: a browser picture with no ending gets .jpg", Sniff.NameWithEnding(twitter) ?? "null");
        string pdf = Path.Combine(d, "a.pdf"); File.WriteAllBytes(pdf, B('%', 'P', 'D', 'F'));
        Check(Sniff.NameWithEnding(pdf) == null, "ending: a file with its ending is left alone");
        string large = Path.Combine(d, "photo.jpg_large"); File.WriteAllBytes(large, B(0xFF, 0xD8, 0xFF, 0xE0));
        Check(Sniff.NameWithEnding(large) == "photo.jpg_large.jpg", "ending: a broken ending like .jpg_large gets a real one", Sniff.NameWithEnding(large) ?? "null");

        // the sorter: off by default it explains, on it adds the ending and sorts; Undo brings back the old name
        // (a PDF here: a picture would go through Windows' image reader, which Mono can't run)
        var e = NewEngine(out var st, "data-sniff");
        string raw = Path.Combine(dl, "AQ4ZtYbH8kPmvR");
        File.WriteAllBytes(raw, B('%', 'P', 'D', 'F', '-', '1', '.', '7'));
        var dOff = Ev(e, raw);
        Check(!st.FixEndings && dOff.Verdict == Verdict.Leave && dOff.Why.Contains("Add missing file endings"), "endings off (default): left, and the reason names the switch", dOff.ToString());
        st.FixEndings = true;
        var dOn = Ev(e, raw);
        Check(dOn.Verdict == Verdict.Move && dOn.Name == "AQ4ZtYbH8kPmvR.pdf", "endings on: sorted as a document with .pdf", dOn.ToString());
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)   // moves use MoveFileEx, which Mono doesn't have: Windows only
        {
            var m = e.Sort(raw, dOn);
            Check(m != null && m.To.EndsWith("AQ4ZtYbH8kPmvR.pdf") && File.Exists(m.To) && !File.Exists(raw), "endings on: it lands with its ending", m?.To ?? "");
            Check(m != null && e.Undo(m.Id) == null && File.Exists(raw), "endings: Undo puts it back under its old name");
        }

        var st2 = new Settings();
        st2.FixEndings = true; st2.DlDupGuard = false; st2.DlTempDays = 3; st2.DlGameThrottle = true; st2.DlTorrentSort = "leave";
        string ini = Path.Combine(d, "s.ini"); st2.Save(ini);
        var back = Settings.Load(ini);
        Check(back.FixEndings && !back.DlDupGuard && back.DlTempDays == 3 && back.DlGameThrottle && back.DlTorrentSort == "leave", "settings: the new switches round-trip");

        // previews: centre crop to a square, the kind of preview a file gets
        using (var wide = new Bitmap(200, 100))
        {
            using (var g = Graphics.FromImage(wide)) { g.Clear(Color.Red); g.FillRectangle(Brushes.Blue, 50, 0, 100, 100); }
            using (var sq = RowThumbs.Square(wide, 40))
                Check(sq.Width == 40 && sq.Height == 40 && sq.GetPixel(20, 20).B > 200 && sq.GetPixel(2, 20).B > 200, "previews: a wide picture is cropped from the middle");
        }
        Check(RowThumbs.KindOf(twitter) == "picture" && RowThumbs.KindOf(pdf) == "shell", "previews: a picture without an ending still previews as a picture", RowThumbs.KindOf(twitter) + " " + RowThumbs.KindOf(pdf));
    }

    static void UndoTimerTests()
    {
        Check(new Settings().UndoSeconds == 5, "undo popup: 5 seconds by default");
        string f = Path.Combine(root, "undosec.ini");
        new Settings { UndoSeconds = 2 }.Save(f);
        Check(Settings.Load(f).UndoSeconds == 2, "undo popup: the choice is kept");
        File.WriteAllText(f, "undosec=40\r\n");
        Check(Settings.Load(f).UndoSeconds == 5, "undo popup: a hand-edited 40 is held to 5");
        var host = new PopupHost();
        var it = new PopupItem { Title = "Moved a.png to Logos", Moves = new List<MoveRecord>(), Seconds = 2 };
        it.Buttons.Add(("Undo", true, () => null));
        var pop = new Popup(it, host) { StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0) };
        try
        {
            pop.Show();
            Check(pop.LeftForTest > 0.9, "undo popup: the ring starts full", pop.LeftForTest.ToString("0.00"));
            System.Threading.Thread.Sleep(1100);
            Check(pop.LeftForTest < 0.55 && pop.LeftForTest > 0.2, "undo popup: after 1 of 2 seconds about half is left", pop.LeftForTest.ToString("0.00"));
        }
        finally { if (!pop.IsDisposed) pop.Close(); host.Dispose(); }
    }

    // ---- one shared list on every page: Explorer-style selection and views
    static void ListTests()
    {
        var list = new RowList(1f) { Size = new Size(900, 600) };
        var rows = new List<RowItem>();
        for (int i = 0; i < 8; i++) rows.Add(new RowItem { Title = "file" + i + ".png", Key = "k" + i, Sub = "Images" });
        list.SetRows(rows);
        list.ClickForTest(rows[1], WK.None);
        Check(list.Selected.Count == 1 && list.IsSelected(rows[1]), "select: a click picks one");
        list.ClickForTest(rows[4], WK.Shift);
        Check(list.Selected.Count == 4 && list.IsSelected(rows[2]) && list.IsSelected(rows[4]), "select: Shift+click takes the range", list.Selected.Count.ToString());
        list.ClickForTest(rows[3], WK.Control);
        Check(list.Selected.Count == 3 && !list.IsSelected(rows[3]), "select: Ctrl+click takes one out");
        list.ClickForTest(rows[6], WK.Control);
        Check(list.Selected.Count == 4 && list.IsSelected(rows[6]), "select: Ctrl+click adds one");
        list.ClickForTest(rows[7], WK.None);
        Check(list.Selected.Count == 1 && list.IsSelected(rows[7]), "select: a plain click starts over");
        list.KeyForTest(WK.Control | WK.A);
        Check(list.Selected.Count == 8, "select: Ctrl+A takes everything");
        list.KeyForTest(WK.Escape);
        Check(list.Selected.Count == 0, "select: Esc clears it");
        list.ClickForTest(rows[0], WK.None);
        list.KeyForTest(WK.Shift | WK.Down); list.KeyForTest(WK.Shift | WK.Down);
        Check(list.Selected.Count == 3, "select: Shift+Down grows it like Explorer", list.Selected.Count.ToString());
        // a refresh with new row objects keeps the selection (it's by key, not by object)
        var again = rows.Select(r => new RowItem { Title = r.Title, Key = r.Key }).ToList();
        list.SetRows(again);
        Check(list.Selected.Count == 3, "select: kept across a refresh");
        list.SetRows(again.Take(1));
        Check(list.Selected.Count == 1, "select: rows that left the list leave the selection");
        list.SetRows(rows);

        int detailsH = list.RowHeight(rows[0]);
        list.View = RowView.List;
        Check(list.RowHeight(rows[0]) < detailsH, "views: List is the slim one-line view", list.RowHeight(rows[0]) + " vs " + detailsH);
        list.View = RowView.Tiles;
        var t0 = list.RectForTest(0); var t1 = list.RectForTest(1);
        Check(t1.Top == t0.Top && t1.Left > t0.Left, "views: Tiles sit side by side", t0 + " " + t1);
        list.View = RowView.Icons;
        var i0 = list.RectForTest(0); var i1 = list.RectForTest(1);
        Check(i1.Top == i0.Top && i0.Height > i0.Width, "views: Large icons are tall cells in a grid", i0.ToString());
        list.ClickForTest(rows[0], WK.None);
        list.KeyForTest(WK.Right);
        Check(list.IsSelected(rows[1]) && list.Selected.Count == 1, "views: arrow keys move across the grid");
        list.KeyForTest(WK.Down);
        int perRow = list.ColumnsForTest;
        Check(perRow > 1 && list.IsSelected(rows[Math.Min(7, 1 + perRow)]), "views: Down drops a whole row in the grid", perRow + " a row");

        var checks = new RowList(1f) { Size = new Size(900, 600) };
        var crow = new List<RowItem>();
        for (int i = 0; i < 6; i++) crow.Add(new RowItem { Title = "old" + i, Key = "c" + i, Checkable = true, Check = false });
        checks.SetRows(crow);
        checks.CheckClickForTest(crow[1], WK.None);
        checks.CheckClickForTest(crow[4], WK.Shift);
        Check(crow.Count(c => c.Check) == 4 && crow[2].Check && crow[3].Check, "clean up: Shift+click ticks the range", crow.Count(c => c.Check).ToString());
        checks.KeyForTest(WK.Control | WK.A);
        Check(crow.All(c => c.Check), "clean up: Ctrl+A ticks them all");

        string v = ListViews.Set("", "downloads", RowView.Tiles);
        v = ListViews.Set(v, "history", RowView.List);
        v = ListViews.Set(v, "downloads", RowView.Icons);
        var st = new Settings { Views = v };
        Check(ListViews.Get(st, "downloads") == RowView.Icons && ListViews.Get(st, "history") == RowView.List && ListViews.Get(st, "cleanup") == RowView.Details, "views: each page keeps its own", v);
        string f = Path.Combine(root, "views.ini");
        st.Save(f);
        Check(ListViews.Get(Settings.Load(f), "downloads") == RowView.Icons, "views: kept in settings.ini");
        File.WriteAllText(f, "views=downloads:bogus\r\n");
        Check(ListViews.Get(Settings.Load(f), "downloads") == RowView.Details, "views: a broken value falls back to Details");
        list.Dispose(); checks.Dispose();
    }

    // ---- Rename on finished rows, History and Recent moves
    static void RenameTests()
    {
        Check(Engine.BadName("") != null && Engine.BadName("a:b.png") != null && Engine.BadName("what?.jpg") != null, "rename: empty names and Windows' forbidden characters are refused");
        Check(Engine.BadName("CON.txt") != null && Engine.BadName("nul") != null && Engine.BadName("photo.") != null && Engine.BadName("photo ") != null, "rename: reserved names and a trailing dot or space are refused");
        Check(Engine.BadName("Holiday 2026 (1).jpg") == null, "rename: an ordinary name is fine");
        Check(Engine.TidyName(@"C:\d\a.jpg", " beach ") == "beach.jpg", "rename: the ending stays when it's left off");
        Check(Engine.TidyName(@"C:\d\a.jpg", "beach.png") == "beach.png", "rename: a new ending he types is used");
        Check(Engine.TidyName(@"C:\d\HZOJvdqWAAENWyX", "HZOJvdqWAAENWyX.jpg") == "HZOJvdqWAAENWyX.jpg", "rename: a file with no ending takes the one he types");

        string r = Path.Combine(root, "rename");
        if (Directory.Exists(r)) Directory.Delete(r, true);
        Directory.CreateDirectory(r);
        var hist = new History(Path.Combine(r, "h.log"));
        var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
        var eng = new Engine(st, hist, new Snapshot(Path.Combine(r, "s.txt")));
        string a = Path.Combine(r, "HZOJvdqWAAENWyX");
        File.WriteAllBytes(a, B('%', 'P', 'D', 'F', '-'));
        var rec = eng.Rename(a, "HZOJvdqWAAENWyX.pdf", out string err);
        Check(err == null && rec != null && File.Exists(Path.Combine(r, "HZOJvdqWAAENWyX.pdf")) && !File.Exists(a), "rename: the real file gets the new name", err);
        Check(rec != null && rec.Reason == "you renamed it" && Paths.Same(rec.From, a) && hist.All.Any(x => x.Id == rec.Id && x.State == MoveState.Done), "rename: written in the history, so Undo and Downloads can follow it");
        File.WriteAllText(Path.Combine(r, "taken.pdf"), "x");
        Check(eng.Rename(rec.To, "taken", out err) == null && err != null && File.Exists(rec.To), "rename: never over another file", err);
        Check(eng.Rename(rec.To, "bad|name", out err) == null && err != null, "rename: a bad name is refused before anything moves");
        Check(eng.Rename(Path.Combine(r, "gone.pdf"), "x", out err) == null && err != null, "rename: a file that's gone says so");
        var again = eng.Rename(rec.To, "hzojvdqwaaenwyx.PDF", out err);
        Check(err == null && again != null && Directory.GetFiles(r, "*.PDF").Any(x => Path.GetFileName(x) == "hzojvdqwaaenwyx.PDF"), "rename: a change of capitals only works too", err);

        // the window: History's Rename button and the dialog's answer
        using (var w = new MainWindow(st, hist, new Snapshot(Path.Combine(r, "s2.txt"))) { forTest = true })
        {
            w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show();
            w.RenameAnswerForTest = old => "Final report";
            w.RenameForTest(again.To);
            var until = DateTime.Now.AddSeconds(5);
            while (w.RenamedForTest == null && DateTime.Now < until) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            Check(w.RenamedForTest != null && Path.GetFileName(w.RenamedForTest) == "Final report.PDF" && File.Exists(w.RenamedForTest), "rename: from the window, the ending kept", w.RenamedForTest);
            Check(w.ViewBtnForTest("history") != null && w.ViewBtnForTest("home") != null && w.ViewBtnForTest("cleanup") != null && w.ViewBtnForTest("left") != null, "views: History, Home, Clean up and Left alone each have a View button");
            w.SetView("history", w.HistoryListForTest, RowView.Tiles);
            Check(ListViews.Get(st, "history") == RowView.Tiles && w.ViewBtnForTest("history").Text == "View: Tiles", "views: picking one updates the button and settings");
        }
        var box = new RenameBox("a.png", null, t => Engine.BadName(t), 1f);
        box.TypeForTest("a?b.png");
        Check(box.ErrorForTest.Length > 0, "rename box: says why as you type", box.ErrorForTest);
        box.TypeForTest("fine.png");
        Check(box.ErrorForTest.Length == 0, "rename box: the message goes when the name is fine");
        box.Dispose();
    }

    static void SmartTests()
    {
        string r = Path.Combine(root, "smart");
        if (Directory.Exists(r)) Directory.Delete(r, true);
        Directory.CreateDirectory(r);
        string keepData = Paths.DataDir; Paths.DataDir = Path.Combine(r, "data");
        try
        {
            var hist = new History(Path.Combine(r, "h.log"));
            var st = new Settings { FilesRoot = Path.Combine(r, "Files"), WatchDownloads = false };
            var eng = new Engine(st, hist, new Snapshot(Path.Combine(r, "s.txt"))) { PickedFor = p => DlSortTo.For(p) };
            string inbox = Path.Combine(r, "in"); Directory.CreateDirectory(inbox);

            // "When it's done, sort it to…": his pick wins over the file's type
            string pdf = Path.Combine(inbox, "notes.pdf");
            File.WriteAllBytes(pdf, B('%', 'P', 'D', 'F', '-'));
            Check(eng.Evaluate(pdf, Mode.Explicit).Kind == Kind.Documents, "sort to: a PDF goes to Documents by itself");
            DlSortTo.Set(pdf, Kind.Images);
            var d = eng.Evaluate(pdf, Mode.Explicit);
            Check(d.Verdict == Verdict.Move && d.Kind == Kind.Images && d.Why.Contains("you picked"), "sort to: his pick wins and says why", d.ToString());
            DlSortTo.Clear(pdf);
            System.Threading.Thread.Sleep(10);
            Check(DlSortTo.For(pdf) == null && eng.Evaluate(pdf, Mode.Explicit).Kind == Kind.Documents, "sort to: The usual way puts it back");

            // a torrent pack: the folder moves as one, to the type most of its bytes are
            string pack = Path.Combine(inbox, "Show S01");
            Directory.CreateDirectory(pack);
            File.WriteAllBytes(Path.Combine(pack, "e01.mkv"), new byte[4000]);
            File.WriteAllBytes(Path.Combine(pack, "e02.mkv"), new byte[4000]);
            File.WriteAllText(Path.Combine(pack, "info.txt"), "x");
            Check(DlSortTo.MainKind(pack) == Kind.Videos, "torrent pack: mostly videos", DlSortTo.MainKind(pack).ToString());
            DlSortTo.Pack(st, pack, false);
            d = eng.Evaluate(pack, Mode.Explicit);
            Check(d.Verdict == Verdict.Move && d.Kind == Kind.Videos && d.Why.Contains("torrent pack"), "torrent pack: moved as one folder to Videos", d.ToString());
            st.Types[Kind.Folders].On = false;
            d = eng.Evaluate(pack, Mode.Explicit);
            Check(d.Verdict == Verdict.Move && d.Kind == Kind.Videos, "torrent pack: works with Folders turned off", d.ToString());
            st.Types[Kind.Folders].On = true;
            string pack2 = Path.Combine(inbox, "Other pack"); Directory.CreateDirectory(pack2);
            st.DlTorrentSort = "leave";
            DlSortTo.Pack(st, pack2, false);
            Check(DlSortTo.For(pack2) == null && Downloads.IsKept(pack2), "torrent pack: Leave it keeps the folder where it lands");
            st.DlTorrentSort = "folder";

            // duplicate warning in the Ask window
            Directory.CreateDirectory(st.TargetDir(Kind.Documents));
            File.WriteAllBytes(Path.Combine(st.TargetDir(Kind.Documents), "report.pdf"), new byte[100]);
            string dup = QuickDl.Duplicate(st, "report.pdf", 100, inbox);
            Check(dup != null && QuickDl.DuplicateNote(st, dup).Contains("Documents"), "duplicates: a sorted copy of the same size is found", dup);
            Check(QuickDl.Duplicate(st, "report.pdf", 101, inbox) == null, "duplicates: a different size isn't the same file");
            st.DlDupGuard = false;
            Check(QuickDl.Duplicate(st, "report.pdf", 100, inbox) == null, "duplicates: off means no warning");
            st.DlDupGuard = true;

            // temporary downloads show up in Clean up after the days he picked
            string tmp = Path.Combine(inbox, "setup-helper.pdf"); File.WriteAllText(tmp, "x");
            var now = DateTime.UtcNow;
            var items = new List<DlItem>
            {
                new DlItem { State = "done", Temp = true, Path = tmp, Finished = now.AddDays(-8) },
                new DlItem { State = "done", Temp = true, Path = pdf, Finished = now.AddDays(-2) },
                new DlItem { State = "done", Temp = false, Path = pdf, Finished = now.AddDays(-30) },
            };
            var sug = Cleanup.TempDownloads(st, items, x => x, now);
            Check(sug.Count == 1 && Paths.Same(sug[0].Path, tmp) && sug[0].Category == Cleanup.Temporary, "temporary: only the old one marked Temporary is suggested", sug.Count.ToString());
            st.DlTempDays = 1;
            Check(Cleanup.TempDownloads(st, items, x => x, now).Count == 2, "temporary: the days follow Settings");
            st.DlTempDays = 7;

            // low disk guard
            var running = new List<DlItem> { new DlItem { Gid = "g1", State = "active", Path = Path.Combine(inbox, "big.iso") } };
            var keepFree = Downloads.FreeBytes;
            try
            {
                Downloads.ResetDiskGuardForTest();
                Downloads.FreeBytes = _ => 100L * 1024 * 1024;
                string note = Downloads.DiskGuard(st, running);
                Check(note != null && note.Contains("left on the drive"), "low disk: downloads pause and it says why", note);
                Check(Downloads.DiskGuard(st, running) == null, "low disk: it says so once, not every tick");
                Downloads.ResetDiskGuardForTest();
                Downloads.FreeBytes = _ => 50L * 1024 * 1024 * 1024;
                Check(Downloads.DiskGuard(st, running) == null, "low disk: plenty of room, nothing happens");
                st.DlMinFreeMB = 0;
                Downloads.FreeBytes = _ => 1;
                Check(Downloads.DiskGuard(st, running) == null, "low disk: Off never pauses");
                st.DlMinFreeMB = 2048;
            }
            finally { Downloads.FreeBytes = keepFree; Downloads.ResetDiskGuardForTest(); }

            // slow down while a game is full screen
            var keepFs = Aria2.FullScreen;
            try
            {
                Aria2.ResetThrottleForTest();
                bool fs = true; Aria2.FullScreen = () => fs;
                Check(!Aria2.GameCheck(st) && !Aria2.Throttled, "game: off by default, a full screen game changes nothing");
                st.DlGameThrottle = true; st.DlGameKB = 512; st.DlLimitKB = 0;
                Check(Aria2.GameCheck(st) && Aria2.Throttled && Aria2.EffectiveKB(st) == 512, "game: full screen slows downloads to the speed picked");
                st.DlLimitKB = 200;
                Check(Aria2.EffectiveKB(st) == 200, "game: a lower limit of his own still holds");
                fs = false;
                Check(Aria2.GameCheck(st) && !Aria2.Throttled && Aria2.EffectiveKB(st) == 200, "game: back to normal when the game closes");
            }
            finally { Aria2.FullScreen = keepFs; Aria2.ResetThrottleForTest(); st.DlGameThrottle = false; st.DlLimitKB = 0; }

            // the row says where a download is going, and a site rule made from a row
            string dlDir = Path.Combine(r, "dl"); Directory.CreateDirectory(dlDir);
            st.DlFolder = dlDir; st.Watch.Add(dlDir);
            using (var w = new MainWindow(st, hist, new Snapshot(Path.Combine(r, "s2.txt"))) { forTest = true })
            {
                var go = new DlItem { State = "active", Gid = "g2", Dir = dlDir, Name = "song.mp3", Path = Path.Combine(dlDir, "song.mp3"), Referer = "https://music.example.com/a" };
                Check(w.SortingTo(go) == "Sorting to " + st.Name(Kind.Audio), "sorting to: an unfinished download says where it goes", w.SortingTo(go));
                go.NoSort = true;
                Check(w.SortingTo(go) == "Stays where it lands", "sorting to: Don't sort says it stays");
                go.NoSort = false;
                var tor = new DlItem { State = "active", Gid = "g3", Dir = dlDir, Kind = "torrent", Torrent = true, Name = "Pack" };
                Check(w.SortingTo(tor) == "Sorted when it's done", "sorting to: a torrent is sorted as a whole when done", w.SortingTo(tor));
                Check(w.SortingTo(new DlItem { State = "done", Dir = dlDir, Name = "x.mp3" }) == null, "sorting to: finished rows don't say it");
                w.SiteRuleFromRow(go, "music.example.com", Kind.Documents, null);
                System.Threading.Thread.Sleep(10);
                Check(st.Rules.Any(x => x.BySite && x.Pattern == "music.example.com" && x.Kind == Kind.Documents), "site rule: added from the row");
                var pk = DlSortTo.For(go.Path);
                Check(pk != null && pk.Value.kind == Kind.Documents, "site rule: this download goes there too");
                Check(w.SortingTo(go) == "Sorting to " + st.Name(Kind.Documents), "site rule: the row says so", w.SortingTo(go));
            }
        }
        finally { Paths.DataDir = keepData; }
    }
}
