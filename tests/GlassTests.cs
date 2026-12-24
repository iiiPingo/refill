using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// 2.4.0: the liquid glass look
static partial class Test
{
    static void GlassTests()
    {
        string f = Path.Combine(root, "glass.ini");
        var d = new Settings();
        Check(d.Glass && d.GlassClarity == 62 && !d.GlassReduce && !d.GlassAccent && !d.GlassLens && !d.GlassCalm, "glass: on, clear, soft light and lively to begin with");
        new Settings { Glass = false, GlassClarity = 15, GlassReduce = true, GlassAccent = true, GlassLens = true, GlassCalm = true }.Save(f);
        var t = Settings.Load(f);
        Check(!t.Glass && t.GlassClarity == 15 && t.GlassReduce && t.GlassAccent && t.GlassLens && t.GlassCalm, "glass: every choice comes back after a save");
        File.WriteAllText(f, "glassclarity=900\n");
        t = Settings.Load(f);
        Check(t.Glass && t.GlassClarity == 100, "glass: an older settings.ini gets the glass, and a wild number is kept in range");

        Check(Kit.Alpha(Color.FromArgb(26, 255, 255, 255), 1).A == 26 && Kit.Alpha(Color.FromArgb(200, 255, 255, 255), .5).A == 100 && Kit.Alpha(Color.White, .5).A == 127, "glass: a see-through colour stays see-through when it fades");
        // the light under the mouse travels only between linked parts; two buttons side by side are not linked
        using (var bar = new Panel())
        {
            var a = new FlatBtn("A", 1f) { Bounds = new Rectangle(0, 0, 100, 32) }; var b = new FlatBtn("B", 1f) { Bounds = new Rectangle(108, 0, 100, 32) };
            bar.Controls.AddRange(new Control[] { a, b });
            Check(!GlassHost.Linked(a, null, b, null), "glass: the light never travels from one button to its neighbour");
            Check(GlassHost.Linked(a, null, a, null) && GlassHost.Linked(bar, "pill 1", bar, "pill 1") && !GlassHost.Linked(bar, "pill 1", bar, "pill 2") && !GlassHost.Linked(bar, null, bar, "fold") && !GlassHost.Linked(bar, 1, bar, 2),
                "glass: inside one control it travels only between parts with the same link");
        }
        Check(700 / 2f * (GlassPen.RestZoom(700) - 1) <= 1.01f && GlassPen.RestZoom(34) <= 1.031f, "glass: a resting lens never shifts words more than a unit");
        // a row's buttons: one pill, edge to edge, inside the row in every view
        using (var host = new Form { ClientSize = new Size(700, 300) })
        {
            var list = new RowList(1f) { Size = new Size(600, 300) };
            host.Controls.Add(list);
            var row = new RowItem { Title = "a.txt", Right = "09:41" };
            for (int i = 0; i < 5; i++) row.Buttons.Add(("act" + i, Glyphs.Open, "tip"));
            list.SetRows(new[] { row });
            foreach (var view in new[] { RowView.Details, RowView.List, RowView.Tiles, RowView.Icons })
            {
                list.View = view;
                var box = list.RectForTest(0);
                var btns = Enumerable.Range(0, 5).Select(i => list.BtnRectForTest(row, "act" + i)).ToList();
                Check(btns.All(box.Contains) && Enumerable.Range(1, 4).All(i => btns[i].Right == btns[i - 1].Left && btns[i].Y == btns[0].Y), "rows: the buttons sit edge to edge inside the row (" + view + ")", box + " " + string.Join(" ", btns));
            }
        }

        Check(!GlassUi.On && ReferenceEquals(Palette.For(ThemeMode.Dark), Palette.Dark), "glass: tests and tools keep the flat look");
        bool was = Anim.Off;
        try
        {
            Anim.Off = false;
            GlassUi.Calm = false;
            int n = 0; float top = 0; var s = new Sway();
            while (s.Step(1 / 60f, 1, 24, .6f) && n < 600) { n++; top = Math.Max(top, s.X); }
            Check(n > 3 && n < 120 && s.X == 1 && top > 1.01f, "glass: a spring goes a little past, then stops for good", n + " steps, top " + top);
            GlassUi.Calm = true; n = 0; top = 0; s = new Sway();
            while (s.Step(1 / 60f, 1, 24, .6f) && n < 600) { n++; top = Math.Max(top, s.X); }
            Check(n < 120 && s.X == 1 && top <= 1.001f, "glass: Calm never goes past", n + " steps, top " + top);
            float Run(float dt) { var q = new Sway(); GlassUi.Calm = false; for (float at = 0; at < .1f - dt / 2; at += dt) q.Step(dt, 1, 24, .6f); return q.X; }
            Check(Math.Abs(Run(1 / 60f) - Run(1 / 240f)) < .04f, "glass: a spring moves the same at 60 and 240 frames a second", Run(1 / 60f) + " / " + Run(1 / 240f));
        }
        finally { Anim.Off = was; GlassUi.Calm = false; }
    }

    // only on Windows: every shader is built and the real windows are drawn, on the software device when there is no graphics card
    static void GlassLiveTests()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        string dir = Path.Combine(root, "glass-live");
        Directory.CreateDirectory(dir);
        var mode = Theme.Mode;
        bool anim = Anim.Off;
        MainWindow w = null; QuickWindow q = null; Form around = null;
        try
        {
            Anim.Off = false;
            GlassUi.ResetForTest(); GlassUi.ForTest = true; GlassUi.Allow = true;
            var st = new Settings { FilesRoot = Path.Combine(root, "Files"), WatchDownloads = false };
            st.ToGlass();
            bool ok = GlassUi.Start();
            Check(ok, "glass: the graphics device starts and every shader builds", GlassUi.Why);
            if (!ok) return;
            Console.WriteLine("        " + (GlassUi.Gpu.Software ? "software device" : "graphics card"));
            Theme.SetMode(ThemeMode.Dark);
            w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
            w.Show();
            w.SyncGlass();
            var host = GlassUi.Of(w);
            Check(host != null, "glass: the main window wears it");
            Func<string, bool> fine = what => { bool good = GlassUi.On && GlassUi.Losses == 0 && GlassUi.Of(w) != null; Check(good, "glass: " + what + " draws without an error", GlassUi.Why); return good; };
            Pump(700);
            if (!fine("the main window")) return;
            Check(GlassHasPicture(GlassUi.Of(w)), "glass: the main window's picture has something on it");

            Pacer.Work = new List<double>(); Pacer.Gap = new List<double>();
            for (int i = 0; i < 10; i++) { w.ShowPageForTest(i); Pump(250); if (!fine("page " + i)) return; }
            foreach (var key in new[] { "appearance", "general", "downloads" }) if (w.SectionForTest(key) != null || key == "appearance") { w.SelectSectionForTest(key); Pump(200); if (!fine("Settings > " + key)) return; }
            Console.WriteLine("        steps " + Pacer.Work.Count + ", work ms: middle " + Mid(Pacer.Work) + ", worst " + (Pacer.Work.Count > 0 ? Pacer.Work.Max().ToString("0.0") : "-") + "; apart ms: middle " + Mid(Pacer.Gap));
            // the pace on its own: no waiting in between, beside what Windows itself gives on this machine
            Pacer.Work.Clear(); Pacer.Gap.Clear();
            for (int i = 0; i < 4; i++) { w.ShowPageForTest(i); var sw = System.Diagnostics.Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < 250) { Application.DoEvents(); System.Threading.Thread.Yield(); } }
            var gaps = Pacer.Gap.ToList(); var work = Pacer.Work.ToList();
            var own = new List<double>(); var c = System.Diagnostics.Stopwatch.StartNew(); double at0 = 0;
            for (int i = 0; i < 40; i++) { Pacer.WaitFrame(new System.Diagnostics.Stopwatch()); double t = c.Elapsed.TotalMilliseconds; if (i > 0) own.Add(t - at0); at0 = t; }
            Console.WriteLine("        free running: steps " + gaps.Count + ", apart ms: middle " + Mid(gaps) + " (the screen's own: " + Mid(own) + "), work ms: middle " + Mid(work));
            Pacer.Work = Pacer.Gap = null;

            // at rest nothing runs
            for (int i = 0; i < 60 && Pacer.Running; i++) Pump(100);
            bool rest = !Pacer.Running; long frame = GlassUi.Of(w).FrameNo;
            Pump(1000);
            Check(rest && GlassUi.Of(w).FrameNo - frame <= 2, "glass: with nothing moving, nothing is drawn", "running " + Pacer.Running + ", frames in a second " + (GlassUi.Of(w).FrameNo - frame));

            var m = new ContextMenuStrip();
            m.Items.Add("Open"); m.Items.Add("Rename"); m.Items.Add(new ToolStripSeparator()); m.Items.Add("Delete");
            KitMenu.Open(m, w.PointToScreen(new Point(200, 200)));
            Pump(500);
            if (!fine("a menu")) return;
            Check(KitMenu.Current != null && GlassHasPicture(GlassUi.Of(KitMenu.Current)), "glass: the menu is drawn");
            KitMenu.Current?.Close(); Pump(300);

            // several picked at once (Settings > Gallery > Show in the Gallery): the words must read on the pills
            around = new Form { ShowInTaskbar = false, BackColor = Theme.Bg, ClientSize = new Size(460, 60) };
            var many = new MultiPick(1f, "Videos", "Images", "Audio", "All files") { Location = new Point(10, 10) };
            many[0] = many[1] = true;
            around.Controls.Add(many); around.Show(w); GlassUi.Wear(around); Pump(500);
            using (var b = GlassUi.Of(around)?.Shot())
            {
                int light = 0, all = 0;
                if (b != null) for (int y = 18; y < 38; y++) for (int x = 24; x < many.Width / 2; x++) { all++; if (b.GetPixel(x, y).GetBrightness() > .6f) light++; }
                Check(all > 0 && light > 20 && light < all * .35, "glass: picked parts are quiet pills with light words on them", light + " light of " + all);
            }
            around.Hide();
            var dlg = new DarkConfirm("Delete this file?", "It goes to the Recycle Bin.", "Delete", 1f);
            using (dlg) { dlg.Show(w); Pump(500); if (!fine("a dialog")) return; Check(GlassHasPicture(GlassUi.Of(dlg)), "glass: the dialog is drawn"); dlg.Close(); }
            Pump(200);

            q = new QuickWindow(st, new DlRequest { Url = "https://files.example.com/pack.zip" }, 1f);
            q.Show(); Pump(500);
            if (!fine("the download window")) return;
            q.Close(); q.Dispose(); q = null;

            QuickLookOnGlass(w);
            // Soft light and Clear lens reach everything that can be hovered, on every page and in every window of its own
            var seen = new List<string>(); var dark = new List<string>(); var cut = new HashSet<string>();
            GlassPen.OverForTest = new HashSet<string>();
            CrumbTests("glass, ");
            foreach (bool lens in new[] { false, true })
            {
                st.GlassLens = lens; st.ToGlass();
                for (int i = 0; i < 10; i++) { w.ShowPageForTest(i); Pump(150); dark.AddRange(DarkParts(w, (lens ? "lens, " : "") + "page " + i, seen)); foreach (var b in AllControls(w).OfType<FlatBtn>().Where(b => b.Visible && b.CutForTest)) cut.Add(b.Text); }
            }
            using (var pick = new PickFilesDialog("Made-up show", new List<Downloads.TorrentFile> { new Downloads.TorrentFile { Index = 1, Path = "one.mkv", Size = 9 }, new Downloads.TorrentFile { Index = 2, Path = "two.mkv", Size = 9 } }, 1f)) { pick.Show(w); Pump(300); dark.AddRange(DarkParts(pick, "file picker", seen)); pick.Close(); }
            using (var asks = new QuickWindow(st, new DlRequest { Url = "https://files.example.com/pack.zip" }, 1f)) { asks.Show(); Pump(400); dark.AddRange(DarkParts(asks, "download window", seen)); asks.Close(); }
            using (var toast = new Popup(new PopupItem { Title = "Moved a.png to Images", Sub = "photo or image", Buttons = new List<(string, bool, Func<string>)> { ("Undo", true, () => null), ("Show", false, () => null) } }, new PopupHost())) { toast.ShowQuietly(); Pump(300); dark.AddRange(DarkParts(toast, "popup", seen)); toast.Close(); }
            Check(dark.Count == 0, "glass: everything that can be hovered gets the light, soft or lens (" + seen.Distinct().Count() + " kinds of control)", string.Join("; ", dark));
            Check(cut.Count == 0 && GlassPen.OverForTest.Count == 0, "glass: every button and line of words fits the room it was measured for", string.Join(", ", cut) + " | " + string.Join(", ", GlassPen.OverForTest));
            GlassPen.OverForTest = null;
            Console.WriteLine("        " + string.Join(", ", seen.Distinct()));
            st.GlassLens = false; st.ToGlass();
            if (!fine("quick look")) return;

            // the choices, live, then off and on again
            foreach (var set in new Action[] { () => st.GlassLens = true, () => st.GlassReduce = true, () => st.GlassClarity = 0, () => st.GlassAccent = true }) { set(); st.ToGlass(); GlassUi.WakeAll(); Pump(120); }
            if (!fine("each choice")) return;
            st.Glass = false; st.ToGlass(); w.GlassSwitched(); Pump(300);
            Check(GlassUi.Of(w) == null && ReferenceEquals(Theme.P, Palette.Dark), "glass: switched off, the flat look is back");
            st.Glass = true; st.ToGlass(); w.GlassSwitched(); Pump(500);
            Check(GlassUi.Of(w) != null && GlassHasPicture(GlassUi.Of(w)), "glass: and on again", GlassUi.Why);
            fine("the window after that");
        }
        finally
        {
            q?.Dispose(); around?.Dispose(); w?.Close(); w?.Dispose();
            GlassPen.OverForTest = null; GlassUi.ResetForTest(); GlassUi.Allow = false; GlassUi.ForTest = false; new Settings().ToGlass();
            Anim.Off = anim; Theme.SetMode(mode);
        }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    // The mouse over every part of a window that shows a hand (or a list's rows): something must get the light. Returns what
    // stayed dark. Only dragged things are left out: they have a knob, not a hover.
    static List<string> DarkParts(Form f, string where, List<string> seen = null)
    {
        var dark = new List<string>(); var host = GlassUi.Of(f);
        if (host == null) return new List<string> { where + ": no glass" };
        f.Cursor = Cursors.Default;   // the side menu's hand, left on by an earlier move, is not each label's own
        IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().Where(x => x.Visible).SelectMany(x => new[] { x }.Concat(All(x)));
        foreach (var c in All(f).ToList())
        {
            if (!c.Enabled || c.Width < 4 || c.Height < 4 || c is Slider || c is ColourPad || c is VideoSurface || c is OverlayScroll || c is TextBoxBase || c is Label) continue;
            var on = f.RectangleToClient(c.RectangleToScreen(c.ClientRectangle)); on.Intersect(f.ClientRectangle);
            if (on.Width < 4 || on.Height < 4) continue;
            var list = c as RowList;
            bool hand = false, lit = false;
            for (int y = 8; y < c.Height && y < 1200 && !(hand && lit); y += Math.Max(14, c.Height / 14))
                for (int x = 10; x < c.Width && !(hand && lit); x += Math.Max(22, c.Width / 9))
                {
                    if (c.GetChildAtPoint(new Point(x, y)) != null) continue;
                    SendMessage(c.Handle, 0x200, IntPtr.Zero, (IntPtr)(y << 16 | x & 0xffff));
                    if (list != null) { if (list.HoverForTest == null || list.HoverForTest.Dim) continue; } else if (c.Cursor != Cursors.Hand) continue;
                    hand = true;
                    lit |= host.LightsForTest(c);
                }
            SendMessage(c.Handle, 0x2A3, IntPtr.Zero, IntPtr.Zero);
            if (!hand) continue;
            seen?.Add(c.GetType().Name);
            if (!lit) dark.Add(where + ": " + c.GetType().Name + " " + c.Text);
        }
        return dark;
    }

    static string Mid(List<double> l) { if (l.Count == 0) return "-"; var o = l.OrderBy(x => x).ToList(); return o[o.Count / 2].ToString("0.0"); }
    static bool GlassHasPicture(GlassHost h)
    {
        using (var b = h?.Shot())
        {
            if (b == null) return false;
            var seen = new HashSet<int>();
            for (int y = 2; y < b.Height; y += 5) for (int x = 2; x < b.Width; x += 5) seen.Add(b.GetPixel(x, y).ToArgb());
            return seen.Count > 8;
        }
    }
}
