using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// What's new in 3.3: ten pages, the clips and their stills, the words inside the window at 100% and 150%
static partial class Test
{
    static void News330Tests()
    {
        var pages = WhatsNew.Newest(WhatsNew.All, "3.3.0");
        Check(pages.Count == 10 && pages.All(p => p.Version == new Version(3, 3, 0)) && WhatsNew.Heading(pages[0].Version) == "What's new in 3.3", "news: ten pages for 3.3", pages.Count.ToString());
        Check(pages.Take(8).All(p => p.Clip.EndsWith(".mp4") && p.Text.Count > 0 && p.Items.Count == 0) && pages.Skip(8).All(p => p.Items.Count > 0 && p.Clip.Length == 0), "news: eight with a clip, two lists");
        Check(string.Join("|", pages.Select(p => p.Go)) == "gallery:all|folders|folders|settings:search|settings:search||setup|settings:updates||", "news: Try it where there is a place to try", string.Join("|", pages.Select(p => p.Go)));
        var words = pages.SelectMany(p => new[] { p.Title }.Concat(p.Text).Concat(p.Items)).ToList();
        Check(!words.Any(x => x.Contains("\u2013") || x.Contains("\u2014") || x.ToLowerInvariant().Contains("osu")), "news: no dashes, nothing about osu!");

        float was = Theme.Zoom; var tooLong = new List<string>();
        try
        {
            foreach (float zoom in new[] { 1f, 1.5f })
            {
                Theme.Zoom = zoom; int W(float v) => (int)Math.Round(v * zoom);
                using (var title = Theme.UiSemi(11.5f)) using (var text = Theme.Body(9.5f))
                    foreach (var p in pages)
                    {
                        const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
                        if (TextRenderer.MeasureText(p.Title, title, Size.Empty, TextFormatFlags.NoPrefix).Width > W(412)) tooLong.Add(zoom + " " + p.Title);
                        if (p.Text.Count > 0 && TextRenderer.MeasureText(string.Join(" ", p.Text), text, new Size(W(412), 9999), wrap).Height > W(46)) tooLong.Add(zoom + " " + p.Title + " text");
                        foreach (var item in p.Items)
                            if (TextRenderer.MeasureText(item, text, new Size(W(392), 9999), wrap).Height > W(44)) tooLong.Add(zoom + " " + item);
                        if (p.Items.Count > 6) tooLong.Add(p.Title + ": too many rows");
                    }
            }
        }
        finally { Theme.Zoom = was; }
        Check(tooLong.Count == 0, "news: all of it fits at 100% and 150%", string.Join(" | ", tooLong));

        string at = Path.Combine(root, "news-go"), keep = Paths.DataDir; Paths.DataDir = Path.Combine(at, "data"); Directory.CreateDirectory(Paths.DataDir);
        var w = new MainWindow(new Settings { FilesRoot = Directory.CreateDirectory(Path.Combine(at, "Files")).FullName, WatchDownloads = false }, new History(Path.Combine(at, "h.log")), new Snapshot(Path.Combine(at, "s.txt"))) { forTest = true, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
        try
        {
            w.Show(); w.ClientSize = new Size(1100, 720); Pump(200);
            var wrong = new List<string>();
            foreach (var go in pages.Select(p => p.Go).Where(g => g.Length > 0).Distinct()) { w.NewsGoForTest(go); Pump(100); if (w.NewsAtForTest != go && !(go == "gallery:all" && w.GalleryShowsForTest == "all" && w.NewsAtForTest == "3")) wrong.Add(go + " opens " + w.NewsAtForTest); }
            Check(wrong.Count == 0, "news: each Try it opens its place", string.Join(", ", wrong));
        }
        finally { w.Close(); w.Dispose(); Paths.DataDir = keep; }

        // the clip plays and goes round; a broken one leaves the still
        string dir = Path.Combine(root, "news-clips"); Directory.CreateDirectory(dir);
        File.Copy(Fixture("clip.mp4"), Path.Combine(dir, "7-gallery.mp4"), true);
        File.WriteAllText(Path.Combine(dir, "8-folders.mp4"), "not a video");
        foreach (var n in new[] { "7-gallery.jpg", "8-folders.jpg" })
            using (var b = new Bitmap(824, 560)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.SteelBlue); b.Save(Path.Combine(dir, n), ImageFormat.Jpeg); }
        WhatsNew.ClipsForTest = dir;
        try
        {
            using (var d = new WhatsNewWindow(pages, 1f) { Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0) })
            {
                d.Show();
                var t = System.Diagnostics.Stopwatch.StartNew(); while (d.ClipLoopsForTest < 1 && t.ElapsedMilliseconds < 25000) Pump(50);
                Check(d.ClipPlayingForTest && d.ClipLoopsForTest >= 1 && d.StillForTest, "news: the clip plays and starts over", d.ClipPlayingForTest + " " + d.ClipLoopsForTest);
                d.StepForTest(1); Pump(2500);
                Check(!d.ClipPlayingForTest && d.StillForTest, "news: a clip Windows can't play leaves the still");
                d.StepForTest(8); Pump(100);
                Check(d.AtForTest == 9 && !d.ClipPlayingForTest && !d.StillForTest, "news: the list pages have no picture");
                Check(d.ListEndForTest <= d.ListRoomForTest && d.ListEndForTest < 44 + pages[9].Items.Count * 46, "news: a list item is as high as its words, and all fit", d.ListEndForTest + " of " + d.ListRoomForTest);
                d.StepForTest(-1); Check(d.ListEndForTest <= d.ListRoomForTest, "news: so does the other list", d.ListEndForTest + " of " + d.ListRoomForTest);
            }
            Check(!Directory.GetFiles(Path.GetTempPath(), "Refill-news-" + System.Diagnostics.Process.GetCurrentProcess().Id + "-*").Any(), "news: nothing is left in the temp folder");
        }
        finally { WhatsNew.ClipsForTest = null; }
    }
}
