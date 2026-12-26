using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// the New download card: a widget (not a window), its options rows, the square picture, and which screen it opens on
static partial class Test
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);

    static void NewDownloadCardTests()
    {
        string r = Path.Combine(root, "card"), dl = Path.Combine(r, "Got"), oldData = Paths.DataDir;
        Directory.CreateDirectory(dl);
        Paths.DataDir = Path.Combine(r, "data"); Directory.CreateDirectory(Paths.DataDir);
        bool full = false; var wasFull = QuickWindow.FullScreen; QuickWindow.FullScreen = () => full;
        try
        {
            var st = new Settings { DlFolder = dl, WatchDownloads = false, FilesRoot = Path.Combine(r, "Files") };
            st.Save();
            QuickWindow W(float sc, params string[] urls)
            {
                var w = new QuickWindow(st, new DlRequest { Url = urls[0], Source = "Edge" }, sc) { BusyForTest = true };
                w.Show(); w.Location = new Point(-20000, 0);
                foreach (var u in urls.Skip(1)) w.Enqueue(new DlRequest { Url = u, Source = "Edge" });
                return w;
            }

            // a widget: no taskbar button, no Alt+Tab entry, on top
            using (var w = W(1f, "https://files.example.com/one.zip"))
            {
                int ex = GetWindowLong(w.Handle, -20);
                Check(!w.ShowInTaskbar && (ex & 0x80) != 0 && (ex & 0x40000) == 0, "card: no taskbar button and no Alt+Tab entry", ex.ToString("X"));
                Check(w.TopMost && (ex & 0x8) != 0, "card: above other windows");

                full = true; w.StayOutForTest();
                Check(!w.Visible && w.Alive && w.TuckedForTest, "card: out of the way of a full screen app, still open");
                full = false; w.StayOutForTest();
                Check(w.Visible && !w.TuckedForTest, "card: and back after it");

                // "..." grows the card: every action of the old menu is a row
                int before = w.Height;
                w.PressForTest("more");
                var rows = w.RowsForTest;
                Check(w.MoreForTest && w.Height > before + 150 && rows.SequenceEqual(new[] { "Priority", "Temporary, " + st.DlTempDays + " days", "Unzip when done", "Remember this folder", "Keep window open", "Don't ask again" }),
                    "card: ... grows it with every option as a row", string.Join(" | ", rows));
                Check(w.ButtonsForTest.Contains("Turn off") && w.ButtonsForTest.Contains("Start later"), "card: Turn off and Start later are in it", string.Join(", ", w.ButtonsForTest));
                var temp = w.Controls.OfType<Toggle>().First(t => t.AccessibleName.StartsWith("Temporary"));
                temp.FlipForTest();
                var keep = w.Controls.OfType<Toggle>().First(t => t.AccessibleName == "Keep window open");
                keep.FlipForTest(); Pump(200);
                Check(w.PinnedForTest && Settings.Load().DlQuickPin, "card: Keep window open is the old pin, and it is kept");
                w.PressForTest("more");
                Check(!w.MoreForTest && w.Height == before, "card: ... again closes it");
            }
            st.DlQuickPin = false; QuickDl.SaveWindowChoice("", false);

            // nothing on anything else, closed and open, with several waiting, at 100% and 150%
            foreach (float sc in new[] { 1f, 1.5f })
                using (var w = W(sc, "https://files.example.com/long%20name%20of%20an%20archive%20" + sc + ".zip", "https://files.example.com/b" + sc + ".zip"))
                {
                    foreach (bool open in new[] { false, true })
                    {
                        if (w.MoreForTest != open) w.PressForTest("more");
                        var b = w.Controls.Cast<Control>().Where(c => c.Visible).Select(c => c is FlatBtn f ? Rectangle.Inflate(f.Bounds, -f.Inset, -f.GlowRoom) : c.Bounds).ToList();
                        var round = new[] { new Rectangle(w.ClientSize.Width - (int)(42 * sc), (int)(12 * sc), (int)(30 * sc), (int)(30 * sc)), new Rectangle(w.ClientSize.Width - (int)(76 * sc), (int)(12 * sc), (int)(30 * sc), (int)(30 * sc)) };
                        bool clear = !b.Any(x => b.Where((y, i) => i != b.IndexOf(x)).Any(y => x.IntersectsWith(y))) && !b.Any(x => round.Any(x.IntersectsWith));
                        Check(clear && b.All(x => w.ClientRectangle.Contains(x)), "card: nothing overlaps, " + (open ? "open" : "closed") + " at " + (int)(sc * 100) + "%", string.Join(" ", b));
                        Check(!w.Controls.OfType<FlatBtn>().Any(f => f.CutForTest), "card: no button's words are cut, " + (open ? "open" : "closed") + " at " + (int)(sc * 100) + "%");
                    }
                }

            // a photo fills the square; an icon, something tiny or with a clear back is shown whole
            var fills = typeof(QuickWindow).GetMethod("Fills", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            bool Fills(string name, int side, bool clear)
            {
                using (var b = new Bitmap(side, side, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    using (var g = Graphics.FromImage(b)) { g.Clear(Color.SteelBlue); if (clear) { g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy; g.FillRectangle(Brushes.Transparent, 0, 0, side / 2, side); } }
                    return (bool)fills.Invoke(null, new object[] { name, b, 76 });
                }
            }
            Check(Fills("a.jpg", 200, false) && Fills("a.mp4", 200, false), "card: a photo and a video frame fill the square");
            Check(!Fills("a.png", 32, false) && !Fills("a.png", 200, true) && !Fills("a.ico", 200, false) && !Fills("a.exe", 200, false) && !Fills("a.pdf", 200, false),
                "card: tiny, clear-backed, icons and pages are shown whole");

            // where Auto will put it is said when the name is enough to know
            var sorting = new Settings { DlFolder = dl, WatchDownloads = true, FilesRoot = Path.Combine(r, "Files"), On = true };
            sorting.Watch.Add(dl);
            var req = new DlRequest { Url = "https://files.example.com/x.jpg" };
            Check(Paths.Same(QuickDl.AutoFolder(sorting, req, "x.jpg") ?? "", sorting.TargetDir(Kind.Images, null)), "card: Auto names the folder a picture will go to", QuickDl.AutoFolder(sorting, req, "x.jpg"));
            Check(QuickDl.AutoFolder(sorting, req, "x.qqq") == null, "card: and says nothing when it can't know");

            // the screen: the picked one while plugged in, else the front window's; the choice is kept
            var two = new List<Screens.Info>
            {
                new Screens.Info { Name = @"\\.\DISPLAY1", Bounds = new Rectangle(0, 0, 1920, 1080), Work = new Rectangle(0, 0, 1920, 1040), Primary = true },
                new Screens.Info { Name = @"\\.\DISPLAY2", Bounds = new Rectangle(1920, 0, 2560, 1440), Work = new Rectangle(1920, 0, 2560, 1400), Dpi = 144 },
            };
            Screens.ListForTest = () => two; Screens.FrontForTest = () => @"\\.\DISPLAY2";
            Check(Screens.Pick("").Number == 2 && Screens.Pick(@"\\.\DISPLAY1").Number == 1, "card: Auto is the front window's screen, a picked one wins");
            Screens.ListForTest = () => two.Take(1).ToList();
            Check(Screens.Pick(@"\\.\DISPLAY2").Number == 1, "card: a picked screen that is unplugged falls back to Auto");
            Screens.ListForTest = () => two;
            var keepIt = new Settings { PopScreen = @"\\.\DISPLAY2" }; keepIt.Save();
            Check(Settings.Load().PopScreen == @"\\.\DISPLAY2", "card: the picked screen is kept in the settings", Settings.Load().PopScreen);
            using (var w = new QuickWindow(keepIt, new DlRequest { Url = "https://files.example.com/s.zip" }, 1f))
            {
                var at = w.PlaceForTest(0);
                Check(two[1].Work.Contains(at), "card: it opens on the picked screen", at.ToString());
            }
        }
        finally { Screens.ListForTest = null; Screens.FrontForTest = null; QuickWindow.FullScreen = wasFull; Paths.DataDir = oldData; }
    }
}
