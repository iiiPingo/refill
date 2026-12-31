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
}
