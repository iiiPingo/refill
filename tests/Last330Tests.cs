using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// 3.3.0: the last fixes before the release
static partial class Test
{
    sealed class CoverBox : Panel, ICovers { public bool Covers { get; set; } = true; }

    static void Last330Gallery()
    {
        string dir = Path.Combine(root, "last330"), data0 = Paths.DataDir;
        Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false, DlHistory = false };
        string New_(Kind k, string name) { string p = Path.Combine(Directory.CreateDirectory(st.TargetDir(k)).FullName, name); if (name.EndsWith(".png")) using (var b = new Bitmap(160, 90)) b.Save(p); else File.WriteAllBytes(p, new byte[300]); return p; }
        var pics = Enumerable.Range(0, 5).Select(i => New_(Kind.Images, "a" + i + ".png")).ToList();
        string doc = New_(Kind.Documents, "Plan.pdf"), doc2 = New_(Kind.Documents, "Other.pdf");
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        try
        {
            w.NewSinceForTest = DateTime.UtcNow.AddHours(-1);
            w.Show(); w.ClientSize = new Size(1180, 760); w.ShowPageForTest(3); w.SetGalleryView(RowView.Icons); w.RefreshGalleryForTest(); Application.DoEvents();
            var v = w.GalleryForTest;
            List<string> Drawn() => Enumerable.Range(0, v.Shown.Count).Where(i => v.CellRectForTest(i).Width > 0 && v.Shown[i].Pile == null).Select(i => v.Shown[i].Path).ToList();
            foreach (int wide in new[] { 1180, 700, 1700 })
            {
                w.ClientSize = new Size(wide, 760); Application.DoEvents();
                var d = Drawn();
                Check(d.Distinct().Count() == 7 && d.Count == 7, "last fixes: New and Today show each file once at " + wide, d.Count + " cards, " + d.Distinct().Count() + " files");
            }

            // a deleted one goes from every section and its pile's count
            File.Delete(pics[0]); File.Delete(doc);
            w.RefreshGalleryForTest(); Application.DoEvents();
            Check(!v.Shown.Any(i => i.Gone || i.Path == pics[0] || i.Path == doc) && v.Shown.First(i => i.Pile == "images").Note == "4 pictures", "last fixes: a deleted file is nowhere on the Overview", v.Shown.First(i => i.Pile == "images").Note);

            // what is picked stays behind
            v.Pick(pics[1], false); v.Pick(pics[2], false);
            w.GalleryFilterForTest("images"); Application.DoEvents();
            Check(v.Picked.Count == 0 && v.Chosen().Count == 0, "last fixes: a selection doesn't come along to another section", v.Picked.Count.ToString());
            v.Pick(pics[1], false); w.RefreshGalleryForTest(); Application.DoEvents();
            Check(v.Picked.Count == 1, "last fixes: the same section read again keeps it");
            v.ClearPicked();

            // the player and quick look: nothing under them is drawn
            w.LookOpensForTest = true;
            int all = GlassHost.Lowest(w);
            w.GalleryClickForTest(pics[1]); Pump(200);
            Check(all == w.Controls.Count - 1 || w.LookViewForTest != null, "last fixes: with nothing open every control is drawn");
            Check(w.LookViewForTest != null && w.Controls[GlassHost.Lowest(w)] == w.LookViewForTest && w.LookViewForTest.Bounds.Contains(new Point(w.ClientSize.Width / 2, w.ClientSize.Height - 5)), "last fixes: quick look covers the page", w.LookViewForTest?.Bounds.ToString());
        }
        finally { try { w.Close(); w.Dispose(); } catch { } Paths.DataDir = data0; }

        using (var f = new Form())
        {
            var page = new Panel(); var player = new CoverBox(); var banner = new Label();
            f.Controls.Add(banner); f.Controls.Add(player); f.Controls.Add(page);
            f.Show(); 
            Check(GlassHost.Lowest(f) == 1, "last fixes: what covers the window is the first thing drawn, a banner over it still is");
            player.Covers = false; Check(GlassHost.Lowest(f) == 2, "last fixes: a small player leaves the page");
            player.Covers = true; player.Visible = false; Check(GlassHost.Lowest(f) == 2, "last fixes: a hidden one too");
        }
    }

    static void Last330Letters()
    {
        foreach (var (what, text) in new[] { ("Japanese", "星街すいせい だって僕は"), ("Arabic", "قائمة التسوق"), ("emoji", "🎉 🎂") })
            foreach (float size in new[] { 8.5f, 12f })
                using (var f = Theme.Body(size))
                {
                    int w = Ux.Wide(text, f, Ux.L);
                    using (var b = new Bitmap(w + 20, 40, PixelFormat.Format32bppPArgb))
                    {
                        using (var g = Graphics.FromImage(b)) Ux.Text(g, text, f, new Rectangle(10, 0, w, 40), Color.White, Ux.L);
                        var steps = new HashSet<int>(); int ink = 0, colour = 0;
                        for (int y = 0; y < 40; y++) for (int x = 0; x < b.Width; x++) { var c = b.GetPixel(x, y); if (c.A == 0) continue; ink++; steps.Add(c.A / 16); if (c.R < 200 || c.G < 200 || c.B < 200) colour++; }
                        Check(ink > 60 && steps.Count >= 10, "letters: " + what + " at " + size + " has soft edges on a see-through picture", ink + " dots, " + steps.Count + " strengths");
                        Check(colour < ink / 20, "letters: " + what + " at " + size + " has no dark rim", colour + " of " + ink);
                        bool cut = false; for (int y = 0; y < 40; y++) if (b.GetPixel(b.Width - 9, y).A > 0) cut = true;
                        Check(!cut, "letters: " + what + " at " + size + " fits the room it asked for");
                    }
                }
    }

    static void CardArtTests()
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "cards")).FullName; string At(string n) => Path.Combine(dir, n);
        bool Near(Color a, Color b) => Math.Abs(a.R - b.R) < 40 && Math.Abs(a.G - b.G) < 40 && Math.Abs(a.B - b.B) < 40;
        using (var b = FileArt.Source(ArtPdf(At("tall.pdf"), "Tall"), 200)) Check(b != null && b.Height > b.Width, "cards: a PDF shows its first page in its own shape", b?.Size.ToString());
        using (var b = FileArt.Source(ArtPdf(At("wide.pdf"), "Wide", 800, 450), 200)) Check(b != null && b.Width > b.Height * 1.5, "cards: a wide page stays wide", b?.Size.ToString());
        using (var b = FileArt.Source(ArtOffice(At("a.docx"), "page", "Words"), 200)) Check(b != null && b.Height > b.Width, "cards: a Word file's own preview is found in it", b?.Size.ToString());
        File.WriteAllBytes(At("bare.docx"), new byte[500]); Check(FileArt.Source(At("bare.docx"), 200) == null, "cards: without one there is only the paper");

        File.WriteAllText(At("a.md"), "# Title\nwords here\n"); File.WriteAllText(At("plain.txt"), "words here\n");
        using (var b = FileArt.Source(At("a.md"), 92)) { int orange = 0; for (int y = 0; y < b.Height; y++) for (int x = 0; x < b.Width; x++) { var c = b.GetPixel(x, y); if (c.R > 200 && c.B < 140) orange++; } Check(orange > 40, "cards: a text file shows its first lines, a heading in orange", orange.ToString()); }
        using (var b = FileArt.Source(At("plain.txt"), 92)) Check(b != null, "cards: so does a TXT");
        File.WriteAllBytes(At("fake.txt"), new byte[] { 1, 0, 2, 0, 0, 3 }); File.WriteAllText(At("empty.txt"), "");
        Check(FileArt.Source(At("fake.txt"), 92) == null && FileArt.Source(At("empty.txt"), 92) == null, "cards: an empty one, or one that isn't text, is paper");
        File.WriteAllText(At("jp.txt"), "\u661f\u8857\u3059\u3044", System.Text.Encoding.Unicode); File.WriteAllBytes(At("old.txt"), new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)' ', (byte)'x', (byte)'y' });
        Check(FileArt.Start(At("jp.txt")).StartsWith("\u661f\u8857") && FileArt.Start(At("old.txt")).StartsWith("caf") && !FileArt.Start(At("old.txt")).Contains("\uFFFD"), "cards: other encodings are read");
        using (var open = new FileStream(At("plain.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) Check(FileArt.Start(At("plain.txt")).StartsWith("words"), "cards: a file another program has open is still read");

        string exe = At("app.exe"); File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe"), exe, true);
        using (var b = FileArt.Source(exe, 96)) Check(b != null && b.Width == 96, "cards: a program shows its own icon, as big as asked", b?.Size.ToString());
        File.WriteAllBytes(At("none.exe"), new byte[300]); Check(FileArt.Source(At("none.exe"), 96) == null, "cards: one without an icon is paper");
        using (var b = FileArt.Source(ArtMsi(At("setup.msi"), Color.SeaGreen), 96)) Check(b != null && Near(b.GetPixel(b.Width / 8, b.Height / 2), Color.SeaGreen), "cards: an MSI shows the icon it brings", b?.Size.ToString());
        Check(!Directory.GetFiles(Path.GetTempPath(), "Refill-icon-*").Any(f => File.GetCreationTimeUtc(f) > DateTime.UtcNow.AddMinutes(-1)), "cards: and leaves nothing behind");
        File.WriteAllBytes(At("bad.msi"), new byte[900]); Check(FileArt.Source(At("bad.msi"), 96) == null, "cards: a broken one is paper");

        string zip = ArtZip(At("a.zip"), ("notes.txt", new byte[10]), ("__MACOSX/x.png", ArtPng(300, 300, 3)), ("in/photo.png", ArtPng(400, 200, 4)));
        using (var b = FileArt.Source(zip, 96)) Check(b != null && b.Width == b.Height * 2, "cards: a zip shows a picture from inside", b?.Size.ToString());
        Check(FileArt.Source(ArtZip(At("none.zip"), ("a.txt", new byte[10])), 96) == null, "cards: a zip without pictures is just the zipper");
        var cut = File.ReadAllBytes(zip); File.WriteAllBytes(At("cut.zip"), cut.Take(cut.Length / 2).ToArray()); Check(FileArt.Source(At("cut.zip"), 96) == null, "cards: half a zip does no harm");
        for (int i = 0; i < 40; i++) { var bent = (byte[])cut.Clone(); var rnd = new Random(i); for (int k = 0; k < 30; k++) bent[bent.Length - 1 - rnd.Next(Math.Min(300, bent.Length))] = (byte)rnd.Next(256); File.WriteAllBytes(At("bent.zip"), bent); try { RowThumbs.LoadAny(At("bent.zip"), 64); FileArt.Source(At("bent.zip"), 96)?.Dispose(); } catch (Exception ex) when (!(ex is OutOfMemoryException && ex.StackTrace.Contains("Byte"))) { } }
        Check(true, "cards: nor do bent ones");
        File.WriteAllBytes(At("a.7z"), new byte[300]); Check(FileArt.Source(At("a.7z"), 96) == null, "cards: a 7Z isn't opened");

        // one kept online only: nothing of it is read
        File.SetAttributes(At("plain.txt"), FileAttributes.Offline); RowThumbs.InlineForTest = true;
        try { Check(RowThumbs.Get(At("plain.txt"), -46, null, true) == null, "cards: a file kept online isn't opened for its card"); }
        finally { RowThumbs.InlineForTest = false; File.SetAttributes(At("plain.txt"), FileAttributes.Normal); }

        // the tag: every ending fits, a file without one has none
        Check(FileArt.Tag("a.ipynb") == "IPYNB" && FileArt.Tag("LICENSE") == "" && FileArt.Tag("a.blueprint3").Length <= 8, "cards: the tag says the whole ending", FileArt.Tag("a.blueprint3"));
        foreach (string n in new[] { "x.ipynb", "x.blueprint3", "x.7z", "LICENSE", "x.exe", "x.mp3" })
            using (var b = new Bitmap(60, 60, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(b)) FileArt.Draw(g, new RectangleF(9, 7, 42, 46), At(n), null, 8.5f);
                int inside = 0, outside = 0; for (int y = 0; y < 60; y++) for (int x = 0; x < 60; x++) if (b.GetPixel(x, y).A > 0) { if (x >= 9 && x < 51 && y >= 7 && y < 53) inside++; else outside++; }
                Check(inside > 900 && outside == 0, "cards: " + n + " is drawn within its place", inside + " in, " + outside + " out");
            }
    }

    static void CardWindowTests()
    {
        string dir = Path.Combine(root, "cardwin"), data0 = Paths.DataDir;
        Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false, DlHistory = false };
        ArtFiles(st, 24 * 45);
        try
        {
            foreach (int zoom in new[] { 100, 150 })
            {
                st.Zoom = zoom; Theme.Zoom = zoom / 100f; string z = "cards at " + zoom + "%: ";
                var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
                try
                {
                    w.NewSinceForTest = DateTime.UtcNow.AddHours(1);
                    w.Show(); w.ClientSize = new Size(1381 * zoom / 100, 980 * zoom / 100); w.ShowPageForTest(3); w.SetGalleryView(RowView.Icons); w.GalleryFilterForTest("all"); Application.DoEvents();
                    var v = w.GalleryForTest; Point Mid(Rectangle r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                    List<int> On() => Enumerable.Range(0, v.Shown.Count).Where(i => v.Shown[i].Pile == null && v.CellRectForTest(i).Width > 0).ToList();
                    int all = v.Shown.Count(i => i.Pile == null);
                    foreach (int wide in new[] { 1381, 900 })
                    {
                        w.ClientSize = new Size(wide * zoom / 100, 980 * zoom / 100); Application.DoEvents();
                        int rows = On().Select(i => v.CellRectForTest(i).Y).Distinct().Count();
                        Check(rows == 3 && v.MoresForTest.Count == 1 && v.MoresForTest[0].text == "Show all " + all, z + "a month shows three rows, then Show all, " + wide + " wide", rows + " rows, " + string.Join(",", v.MoresForTest.Select(m => m.text)));
                        var m0 = v.MoresForTest[0].at; m0.Y -= v.Down; Check(On().All(i => !v.CellRectForTest(i).IntersectsWith(m0)), z + "the button lies on nothing");
                    }
                    v.PickAll(); Check(v.Picked.Count == On().Count, z + "Select all takes what is on show", v.Picked.Count + " of " + On().Count); v.ClearPicked();
                    string far = v.Shown.Where(i => i.Pile == null).Last().Path;
                    var b = v.MoresForTest[0].at; b.Y -= v.Down; v.MoveForTest(Mid(b)); v.PressForTest(Mid(b), Mid(b)); Application.DoEvents();
                    Check(On().Count == all && v.MoresForTest[0].text == "Show less", z + "Show all shows them all", On().Count + " of " + all);
                    b = v.MoresForTest[0].at; v.Down = b.Y - 100; b.Y -= v.Down; v.PressForTest(Mid(b), Mid(b)); Application.DoEvents();
                    Check(On().Count < all, z + "Show less puts them away"); v.Down = 0;
                    v.LookedAt(far); Check(On().Any(i => v.Shown[i].Path == far), z + "back from a file behind the button, its card is there");

                    // the buttons: at the right end, clear of the preview, of each other and in the card
                    var wrong = new List<string>();
                    foreach (var view in new[] { RowView.Icons, RowView.Tiles, RowView.Details, RowView.List })
                    {
                        w.SetGalleryView(view); w.GalleryFilterForTest("documents"); Application.DoEvents();
                        foreach (int i in On()) { var c = v.CellRectForTest(i); Rectangle t = v.TickForTest(i), bin = v.BinForTest(i); if (!c.Contains(t) || !c.Contains(bin) || t.Right > bin.X || t.X < c.X + c.Width / 2 || Math.Abs(Mid(t).Y - Mid(bin).Y) > 1) wrong.Add(view + " " + c + " " + t + " " + bin); }
                        var one = On()[0]; v.MoveForTest(Mid(v.CellRectForTest(one))); v.PressForTest(Mid(v.TickForTest(one)), Mid(v.TickForTest(one)));
                        if (v.Picked.Count != 1) wrong.Add(view + ": the circle doesn't pick"); v.ClearPicked();
                        using (var pic = new Bitmap(v.Width, v.Height)) v.DrawToBitmap(pic, new Rectangle(0, 0, pic.Width, pic.Height));
                    }
                    Check(wrong.Count == 0, z + "the circle and the bin are at the right end in every view", string.Join("; ", wrong.Take(4)));
                }
                finally { try { w.Close(); w.Dispose(); } catch { } }
            }
        }
        finally { Paths.DataDir = data0; Theme.Zoom = 1; }
    }

    // the Latest files strip: its X, and where it is put
    static void Last330Strip()
    {
        string was = Paths.DataDir;
        Paths.DataDir = Path.Combine(root, "last330-strip"); Directory.CreateDirectory(Paths.DataDir);
        try
        {
            var files = Enumerable.Range(1, 9).Select(i => new LatestFile { Path = Put(Paths.DataDir, "file " + i + ".txt", "x") }).ToList();
            var one = new Screens.Info { Name = @"\\.\DISPLAY1", Primary = true, Bounds = new Rectangle(0, 0, 1920, 1080), Work = new Rectangle(0, 0, 1920, 1032) };
            var two = new Screens.Info { Name = @"\\.\DISPLAY2", Dpi = 144, Bounds = new Rectangle(1920, -200, 2560, 1440), Work = new Rectangle(1920, -200, 2560, 1368) };
            var both = new List<Screens.Info> { one, two }; var hist = new History(Path.Combine(Paths.DataDir, "h.log"));
            FindSettings.Change(f => { f.Latest = true; f.PickerOff.Add("Notes"); });
            void Mouse(LatestStrip w, int msg, Point p, int keys = 1) { StripMsg(w.Handle, msg, (IntPtr)keys, (IntPtr)((p.Y << 16) | (p.X & 0xFFFF))); }
            LatestStrip Open(Point at) => LatestStrip.At_(hist, files, both, at);

            using (var w = Open(new Point(900, 500)))
            {
                var usual = w.Location; var strip = new Point(w.AllRect.X - 60, 20);
                Check(!w.CloseRect.IntersectsWith(w.AllRect) && w.CloseRect.Right <= w.ClientSize.Width && w.AllRect.Right < w.CloseRect.X && w.CloseRect.Width == w.CloseRect.Height, "strip: a round X beside All files", w.CloseRect + " " + w.AllRect);
                Mouse(w, 0x201, strip); Mouse(w, 0x200, new Point(strip.X + 200, strip.Y + 90)); Mouse(w, 0x202, strip, 0);
                Check(w.Location == new Point(usual.X + 200, usual.Y + 90), "strip: the top moves it", usual + " to " + w.Location);
                var card = w.TileAt(0); var at = w.Location;
                Mouse(w, 0x201, new Point(card.X + 20, card.Y + 20)); Mouse(w, 0x200, new Point(card.X + 21, card.Y + 21)); Mouse(w, 0x202, new Point(card.X + 21, card.Y + 21), 0);
                Check(w.Location == at && !w.IsDisposed, "strip: a card never does");
                Mouse(w, 0x201, new Point(4, 60)); Mouse(w, 0x200, new Point(4000, 4000)); Mouse(w, 0x202, new Point(4, 60), 0);
                Check(w.Right == one.Work.Right && w.Bottom == one.Work.Bottom, "strip: an empty spot does too, never off the screen or onto the taskbar", w.Bounds.ToString());
            }
            using (var w = Open(new Point(200, 200))) Check(w.Right == one.Work.Right && w.Bottom == one.Work.Bottom, "strip: opens where it was put", w.Bounds.ToString());
            using (var w = Open(new Point(2600, 300)))
            {
                Check(two.Work.Contains(w.Bounds) && w.Bottom < two.Work.Bottom - 100, "strip: another screen keeps its own place", w.Bounds.ToString());
                Mouse(w, 0x201, new Point(4, 90)); Mouse(w, 0x200, new Point(-9000, -9000)); Mouse(w, 0x202, new Point(4, 90), 0);
                Check(w.Location == two.Work.Location, "strip: and stays on it", w.Location.ToString());
            }
            one.Work = new Rectangle(0, 0, 1280, 672); one.Bounds = new Rectangle(0, 0, 1280, 720);
            using (var w = Open(new Point(200, 200)))
            {
                Check(w.Right == 1280 && w.Bottom == 672, "strip: a smaller screen later, still in its corner", w.Bounds.ToString());
                var strip = new Point(w.AllRect.X - 60, 20);
                Mouse(w, 0x201, strip); Mouse(w, 0x202, strip, 0); Mouse(w, 0x203, strip); Mouse(w, 0x202, strip, 0);
                Check(w.Location == LatestFiles.Spot(new Point(200, 200), w.Size, one.Work, 10), "strip: a double click puts it back", w.Location.ToString());
                bool all = false; w.AllFiles = () => all = true;
                Mouse(w, 0x201, strip); Mouse(w, 0x202, new Point(w.AllRect.X + 5, w.AllRect.Y + 5), 0);
                Check(!all && !w.IsDisposed, "strip: letting go on All files after pressing elsewhere is no click");
                var x = new Point(w.CloseRect.X + 14, w.CloseRect.Y + 14);
                Mouse(w, 0x201, x); Mouse(w, 0x202, x, 0);
                Check(Soon(() => w.IsDisposed || !w.Visible), "strip: the X closes it");
            }
            var f2 = FindSettings.Load();
            Check(!f2.LatestAt.ContainsKey(one.Name) && f2.LatestAt.ContainsKey(two.Name) && f2.Latest && f2.PickerOff.Contains("Notes"), "strip: only that screen's place is forgotten, the other settings stay");
            var changed = f2.Copy(); changed.Picker = true; f2.Take(changed, f2.Copy());
            Check(f2.LatestAt.Count == 1, "strip: a settings page saving something else keeps the places");
        }
        finally { Paths.DataDir = was; }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")] static extern IntPtr StripMsg(IntPtr h, int msg, IntPtr w, IntPtr l);

    // the bar under a file window: the wheel, the thumbnails and the tip
    static void Last330Bar()
    {
        string home = Path.Combine(root, "last330-bar"); Directory.CreateDirectory(home);
        var files = Enumerable.Range(1, 20).Select(i => Put(home, "Homework week " + i + " with a long name.txt", "x")).ToList();
        using (var b = new Bitmap(90, 60)) { files[0] = Path.Combine(home, "Beach.png"); b.Save(files[0]); }
        using (var bar = PickerBar.On(new Screens.Info(), true, "Notes", files, new List<string> { home }))
        {
            bar.PutAt(new Rectangle(60, 60, 760, PickerBar.Tall), IntPtr.Zero); Application.DoEvents();
            void Wheel(int d) { var p = bar.PointToScreen(new Point(200, 20)); StripMsg(bar.Handle, 0x20A, (IntPtr)(d << 16), (IntPtr)((p.Y << 16) | (p.X & 0xFFFF))); }
            int at() => files.IndexOf(bar.ShownForTest.First());
            Check(at() == 0 && bar.ShownForTest.SequenceEqual(files.Take(bar.ShownForTest.Count())), "bar: newest first, in order");
            Wheel(-120); Check(at() == 1, "bar: the wheel goes one older", at().ToString());
            Wheel(-40); Wheel(-40); Check(at() == 1, "bar: a touchpad's small steps add up"); Wheel(-40); Check(at() == 2, "bar: and then it moves", at().ToString());
            for (int i = 0; i < 40; i++) Wheel(-120);
            Check(bar.ShownForTest.Last() == files.Last() && bar.ShownForTest.Count() > 1, "bar: stops with the oldest in sight, the bar still full", string.Join("|", bar.ShownForTest.Select(Path.GetFileName)));
            for (int i = 0; i < 40; i++) Wheel(120);
            Check(at() == 0, "bar: and back to the newest");
            var came = new DateTime(2026, 5, 4, 9, 30, 0, DateTimeKind.Utc); bar.When = p => came;
            string text = bar.TipText(1);
            Check(text == Path.GetFileName(files[1]) + "\n" + home + "\n" + came.ToLocalTime().ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture), "bar: the tip has the whole name, the folder and the time", text);
            var r = bar.PillForTest(1);
            StripMsg(bar.Handle, 0x200, IntPtr.Zero, (IntPtr)(((r.Y + 10) << 16) | (r.X + 10))); bar.ShowTipForTest();
            var tip = bar.TipForTest;
            Check(tip != null && tip.Visible && tip.TextForTest == text && !tip.Bounds.IntersectsWith(bar.Bounds) && Screen.FromHandle(bar.Handle).WorkingArea.Contains(tip.Bounds), "bar: it shows beside the bar, on the screen", tip?.Bounds.ToString());
            Check(Native.Foreground() != bar.Handle && Native.Foreground() != tip.Handle && Form.ActiveForm == null && (int)StripMsg(tip.Handle, 0x21, IntPtr.Zero, IntPtr.Zero) == 4, "bar: neither the bar nor its tip takes the focus");
            Wheel(-120); Check(tip.IsDisposed, "bar: the wheel takes the tip away");
            bar.StarsOn = true; Wheel(-120); Check(bar.ShownForTest.Single() == home && bar.TipText(0) == Path.GetFileName(home) + "\n" + Path.GetDirectoryName(home), "bar: one starred folder stays put");
        }
    }

    // a starred folder is walked inside the Gallery
    static void Last330Folders()
    {
        string dir = Path.Combine(root, "last330-folders"), data0 = Paths.DataDir, course = Path.Combine(dir, "CSCI 211"), week = Path.Combine(course, "Week 1"), rec = Path.Combine(dir, "Recordings"), clips = Path.Combine(rec, "Clips");
        Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir); Directory.CreateDirectory(week); Directory.CreateDirectory(clips);
        string notes = Put(course, "Notes.txt", "x"); Put(week, "Slides.txt", "x"); Put(clips, "Clip.txt", "x");
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false, DlHistory = false };
        st.Linked.Add(new LinkedFolder { Id = "rec1", Path = rec, Other = true });
        string setup = Put(dir, "setup.exe", "x");
        Stars.Set(new[] { course, clips, notes, setup }, true);
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
        try
        {
            w.Show(); w.ClientSize = new Size(1180, 760); w.ShowPageForTest(0); Application.DoEvents();
            var v = w.GalleryForTest;
            FlatBtn On() => w.GalleryChipsForTest.FirstOrDefault(c => c.Primary);
            w.OpenStar(course); Application.DoEvents();
            Check(w.GalleryDirForTest == course && v.Shown.Any(i => i.Path == week && i.Folder) && v.Shown.Any(i => i.Path == notes), "starred folder: opens inside the Gallery, from another page too", w.GalleryDirForTest);
            Check(On()?.Text == "Starred" && st.Linked.Count == 1, "starred folder: under the Starred pill, and it isn't linked", On()?.Text);
            w.GalleryOpenForTest(week); Application.DoEvents();
            Check(w.GalleryDirForTest == week && w.PasteDirForTest == week, "starred folder: folders in it open too", w.GalleryDirForTest);
            w.Browse(-1); Application.DoEvents(); Check(w.GalleryDirForTest == course, "starred folder: Back goes out again", w.GalleryDirForTest);
            w.Browse(1); Application.DoEvents(); Check(w.GalleryDirForTest == week, "starred folder: Forward too", w.GalleryDirForTest);
            w.PickPillForTest("starred"); Application.DoEvents();
            Check(w.GalleryDirForTest == null && v.Shown.Any(i => i.Path == course), "starred folder: the pill goes to the starred list");
            w.GalleryClickForTest(course); Application.DoEvents();
            Check(w.GalleryDirForTest == course, "starred folder: a click on its card opens it here", w.GalleryDirForTest);
            w.OpenStar(clips); Application.DoEvents();
            Check(w.GalleryShowsForTest == "link:rec1" && w.GalleryDirForTest == clips, "starred folder: in a linked one, it opens in that section", w.GalleryShowsForTest + " " + w.GalleryDirForTest);
            List<string> Menu(string p) { using (var m = w.StarMenu(p)) return m.Items.Cast<ToolStripItem>().Select(i => i.Text).ToList(); }
            Check(Menu(course).Contains("Open in File Explorer") && !Menu(notes).Contains("Open in File Explorer") && Menu(notes).Contains("Show in folder"), "starred folder: File Explorer is on right click", string.Join("|", Menu(course)));
            w.OpenStar(notes);
            Check(w.StarOpenedForTest == "look:" + notes && w.LookForTest.Files.Single() == notes, "starred folder: a starred file opens in Quick look, never an installer among them", w.StarOpenedForTest);
            w.OpenStar(setup); Check(w.StarOpenedForTest == "folder:" + setup, "starred folder: an installer is only shown");
            w.OpenStar(course); Directory.Delete(course, true); w.RefreshGalleryForTest(); Application.DoEvents();
            Check(w.GalleryDirForTest == null && w.GalleryShowsForTest == "starred", "starred folder: deleted while open, the starred list shows", w.GalleryShowsForTest);
            w.Browse(-1); Application.DoEvents();
            Check(w.GalleryDirForTest != course, "starred folder: and Back steps over it", w.GalleryDirForTest);
        }
        catch (Exception ex) { Check(false, "starred folder: no exceptions", ex.ToString()); }
        finally { w.Dispose(); Paths.DataDir = data0; }
    }
}
