using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// DrinkUIKit pass 3: Settings after a real page change (the fade on, the real clock running), as on Pingo's PC.
static partial class Test
{
    static void Pump(int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); System.Threading.Thread.Sleep(5); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);

    // a row has read blank once on GitHub and not since: say what was there, so the next time shows why
    static void WhyBlank(MainWindow w, Toggle t, Rectangle r, Bitmap shot)
    {
        var at = w.PointToScreen(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
        var h = WindowFromPoint(at);
        var cls = new System.Text.StringBuilder(100); GetClassName(h, cls, 100);
        var c = Control.FromHandle(h);
        Console.WriteLine("        why: at " + at + " window " + cls + " is " + (c == null ? "not ours" : c.GetType().Name + " \"" + c.Text + "\"") + "; row " + t.Bounds + " mouse " + Cursor.Position);
        Func<Bitmap, string> png = b => { using (var crop = b.Clone(new Rectangle(0, Math.Max(0, r.Y - 30), Math.Min(b.Width, 700), Math.Min(84, b.Height - Math.Max(0, r.Y - 30))), b.PixelFormat)) using (var m = new MemoryStream()) { crop.Save(m, System.Drawing.Imaging.ImageFormat.Png); return Convert.ToBase64String(m.ToArray()); } };
        Console.WriteLine("        png-first " + png(shot));
        Pump(1000);
        using (var later = new Bitmap(shot.Width, shot.Height))
        {
            using (var g = Graphics.FromImage(later)) g.CopyFromScreen(w.PointToScreen(Point.Empty), Point.Empty, later.Size);
            Console.WriteLine("        png-later " + png(later));
        }
        using (var own = new Bitmap(t.Width, t.Height))
        {
            t.DrawToBitmap(own, new Rectangle(Point.Empty, own.Size));
            using (var m = new MemoryStream()) { own.Save(m, System.Drawing.Imaging.ImageFormat.Png); Console.WriteLine("        png-row " + Convert.ToBase64String(m.ToArray())); }
        }
    }

    static void KitLiveTests()
    {
        string dir = Path.Combine(root, "kit-live");
        Directory.CreateDirectory(dir);
        bool wasOff = Anim.Off;
        Anim.Off = false;
        Anim.ResetForTest();
        foreach (int zoom in new[] { 100, 125, 150, 80 })
        {
            var wst = new Settings { FilesRoot = Path.Combine(root, "Files"), WatchDownloads = false, Zoom = zoom };
            var w = new MainWindow(wst, new History(Path.Combine(dir, "h" + zoom + ".log")), new Snapshot(Path.Combine(dir, "s" + zoom + ".txt"))) { forTest = true, FadeForTest = true };
            try
            {
                w.StartPosition = FormStartPosition.Manual; w.Location = new Point(0, 0);
                w.Show();
                Pump(150);
                const int folders = 2, settings = 9;
                for (int round = 0; round < 2; round++)
                {
                    w.ShowPageForTest(folders); Pump(400);
                    w.ShowPageForTest(settings);
                    bool faded = w.ShownPagesForTest.Any(c => c is PageFade);
                    Pump(600);
                    var shown = w.ShownPagesForTest.ToList();
                    Check(shown.Count == 1 && shown[0] == w.PageForTest(settings), "kit live: at " + zoom + "% the page fade has gone 600 ms after opening Settings, leaving the live page" + (round == 1 ? " (second visit)" : ""),
                        "fade shown at start: " + faded + "; on screen now: " + string.Join(", ", shown.Select(c => c.GetType().Name)));
                    var pg = w.SettingsScrollForTest;   // 2.2.0: the section that shows
                    // every row inside the window paints: grab the screen and look for each row's text colour inside its box
                    using (var shot = new Bitmap(w.ClientSize.Width, w.ClientSize.Height))
                    {
                        // only the part that's on the screen (at 150% the window can be bigger than the test screen)
                        var o = w.PointToScreen(Point.Empty);
                        var vis = Rectangle.Intersect(Screen.PrimaryScreen.WorkingArea, new Rectangle(o, shot.Size));   // rows under the taskbar are not on screen
                        var visClient = new Rectangle(vis.X - o.X, vis.Y - o.Y, vis.Width, vis.Height);
                        using (var g = Graphics.FromImage(shot))
                            if (vis.Width > 0 && vis.Height > 0) try { g.CopyFromScreen(vis.Location, visClient.Location, vis.Size); } catch (System.ComponentModel.Win32Exception) { }   // no display: the shot stays black and reports Skipped
                        if (round == 0) shot.Save(Path.Combine(dir, "settings-" + zoom + ".png"));
                        var rows = pg.Controls.OfType<Toggle>().Where(t => t.Visible && t.Bottom > 0 && t.Top < pg.ClientSize.Height - 10).ToList();
                        int blank = 0;
                        foreach (var t in rows)
                        {
                            // the name itself: not the top of the row (above the text at 150%), and not the switch or the (i), which would
                            // make a row with no text look painted
                            var name = t.NameRect;
                            if (!t.InfoRect.IsEmpty) name.Width = t.InfoRect.Left - name.Left;
                            var r = w.RectangleToClient(t.RectangleToScreen(name));
                            r.Intersect(visClient);
                            if (r.Width < 8 || r.Height < 8) continue;   // off the test screen
                            int bright = 0;
                            for (int y = r.Top; y < r.Bottom; y += 2) for (int x = r.Left; x < r.Right; x += 2) { var c = shot.GetPixel(x, y); if (c.R + c.G + c.B > 450) bright++; }
                            if (bright < 4) { blank++; Console.WriteLine("        blank row: \"" + t.Text + "\" enabled=" + t.Enabled + " at " + r + " of " + visClient); WhyBlank(w, t, r, shot); }
                        }
                        string rowsName = "kit live: at " + zoom + "% every switch row in view shows on screen" + (round == 1 ? " (second visit)" : "");
                        if (blank > 0 && AllBlack(shot, visClient)) Skipped(rowsName, "screen off");   // a dark screen captures black; a real paint failure still fails
                        else Check(rows.Count >= 3 && blank == 0, rowsName, rows.Count + " rows in view, " + blank + " blank");
                    }
                }
                // a narrow moment (minimised, or the window squeezed while layout waits) must not leave a switch thousands of pixels tall
                var page = w.SettingsScrollForTest;
                var tall0 = page.Controls.OfType<Toggle>().Max(t => t.Height);
                w.WindowState = FormWindowState.Minimized; Pump(200);
                w.WindowState = FormWindowState.Normal; Pump(300);
                var sz = w.ClientSize; w.ClientSize = new Size(10, 10); Pump(100); w.ClientSize = sz; Pump(300);
                page.Width = 40; Pump(50); w.PerformLayout(); Pump(200);
                // the rows' own widths lag behind (their layout comes after the page shows): the heights still come out right
                w.ShowPageForTest(2); Pump(50);
                foreach (var t in page.Controls.OfType<Toggle>()) t.Width = 5;
                w.ShowPageForTest(9); Pump(300);
                var tall = page.Controls.OfType<Toggle>().OrderByDescending(t => t.Height).First();
                Check(tall.Height <= tall0 + 2, "kit live: at " + zoom + "% Settings rows keep their height after the window was minimised or squeezed", tall.Text + " " + tall0 + " -> " + tall.Height);
                var thin = page.Controls.OfType<Toggle>().Where(t => t.Width < page.Width / 2).Select(t => t.Text + " " + t.Width).ToList();
                Check(thin.Count == 0, "kit live: at " + zoom + "% Settings rows that lagged behind the page get their full width back when it shows", string.Join("; ", thin.Take(3)));
            }
            finally { w.Dispose(); }
        }
        Anim.ResetForTest();
        Anim.Off = wasOff;
    }
}
