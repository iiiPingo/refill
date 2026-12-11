using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Refill;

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
}
