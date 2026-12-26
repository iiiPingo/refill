using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// the Replays tab: the replay on top, the short list under it, the look pills, and the look kept with each render
static partial class Test
{
    static void OsuHeroTests()
    {
        string was = Paths.DataDir;
        string dir = Path.Combine(Path.GetTempPath(), "refill-osuhero-" + Guid.NewGuid().ToString("N"));
        MainWindow w = null;
        var full = OsuQueue.FullScreen;
        try
        {
            Paths.DataDir = Path.Combine(dir, "Refill");
            Directory.CreateDirectory(Paths.DataDir);
            Directory.CreateDirectory(PourLink.Dir);
            OsuSettings.Load().Set("mode", "on");
            OsuAway(dir);
            string exports = Path.Combine(dir, "exports"); Directory.CreateDirectory(exports);
            string Play(int day, int score)
            {
                string f = Path.Combine(exports, "Player playing Artist - Song " + day + " [Hard] (2026-12-" + day.ToString("00") + "_10-00).osr");
                WriteReplay(f, score, new DateTime(2026, 12, day, 10, 0, 0, DateTimeKind.Utc));
                return OsuKept.Add(f);
            }
            for (int i = 1; i <= 8; i++) Play(i, 100000 + i);
            var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
            OsuQueue.FullScreen = () => true;   // nothing renders for real

            w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
            w.Show(); w.ClientSize = new Size(1200, 760); w.ShowPageForTest(11); Pump(200);
            var h = w.OsuHeroForTest;
            Check(w.OsuHeroTitleForTest == "Newest replay" && h.Title.Text.Contains("Song 8") && !h.Wanted(h.Newest), "replays: the newest one is on top", h.Title.Text);
            Check(w.KeptRowsForTest.Count == 5, "replays: five rows under it", w.KeptRowsForTest.Count.ToString());
            var page = (ScrollableControl)w.PageForTest(11);
            RowList List() => page.Controls.Cast<Control>().SelectMany(c => c.Controls.Cast<Control>()).OfType<RowList>().First();
            int Under() => List().Parent.Controls.Cast<Control>().OfType<FlatBtn>().First(b => b.Text.StartsWith("Show ")).Top - List().Bottom;
            w.ShowAllForTest(); Pump(100);
            Check(w.KeptRowsForTest.Count == 8 && !List().Scrolls && List().Height >= 8 * List().RowHeight(w.KeptRowsForTest[0]) && Under() >= 0, "replays: Show all has every one, with no scrolling inside the box", w.KeptRowsForTest.Count + " " + List().Height + " " + Under());
            page.AutoScrollPosition = new Point(0, 400); Pump(50); int spot = page.AutoScrollPosition.Y;
            w.OsuTabForTest(MainWindow.OsuReplaysTab); Pump(150);
            Check(spot < 0 && page.AutoScrollPosition.Y == spot, "replays: a rebuild keeps the scroll spot", spot + " " + page.AutoScrollPosition.Y);
            page.AutoScrollPosition = Point.Empty; h = w.OsuHeroForTest;
            w.ShowAllForTest(); Pump(100);
            Check(h.Shot.Left == 0 && h.Title.Left > h.Shot.Right && h.Render.Left > h.Shot.Right - h.Render.Inset && Math.Abs(h.Shot.Height + 4 - h.Height) <= 2, "replays: wide, the picture stands left, as high as the rest beside it", h.Shot.Bounds + " " + h.Title.Bounds);
            Check(h.Preview.Text == "Preview 30 s" && !h.Preview.CutForTest, "replays: Preview says its length", h.Preview.Text);
            Overlaps("replays card, wide", h);

            // ---- a pick stays; a new export takes the top only when nothing was picked and nothing there renders
            w.PickRowForTest(2); Pump(50);
            Check(w.OsuPickedForTest && w.OsuHeroTitleForTest == "Chosen replay" && h.Title.Text.Contains("Song 6") && h.Wanted(h.Newest), "replays: a click on a row puts it on top", h.Title.Text);
            Play(20, 200000); w.TickKeptForTest(); Pump(50);
            Check(w.OsuHeroForTest.Title.Text.Contains("Song 6"), "replays: a new export leaves a picked one on top");
            w.OsuTabForTest(MainWindow.OsuDownloadsTab); w.OsuTabForTest(MainWindow.OsuReplaysTab); Pump(100);
            h = w.OsuHeroForTest;
            Check(h.Title.Text.Contains("Song 6") && w.OsuPickedForTest, "replays: a rebuild keeps the pick", h.Title.Text);
            h.Newest.PerformClickForTest(); Pump(50);
            Check(h.Title.Text.Contains("Song 20") && w.OsuHeroTitleForTest == "Newest replay", "replays: Newest goes back to the newest", h.Title.Text);
            h.Render.PerformClickForTest(); OsuQueue.Pump(st); w.TickKeptForTest(); Pump(50);
            Check(h.Wanted(h.Cancel) && h.Wanted(h.Anyway) && h.Status.Text == OsuQueue.WaitingForGame && !h.Wanted(h.Render), "replays: progress and Cancel in the same card", h.Status.Text);
            Play(21, 210000); w.TickKeptForTest(); Pump(50);
            Check(h.Title.Text.Contains("Song 20"), "replays: nothing takes the place of one that is rendering", h.Title.Text);
            h.Cancel.PerformClickForTest(); Pump(100); w.TickKeptForTest(); Pump(50);
            Check(!h.Wanted(h.Cancel), "replays: Cancel ends it");
            Play(22, 220000); w.TickKeptForTest(); Pump(50);
            Check(h.Title.Text.Contains("Song 22"), "replays: after that a new export takes the top", h.Title.Text);
            string video = Path.Combine(dir, "made.mp4"); File.WriteAllText(video, "v");
            OsuKept.Rendered(OsuKept.List()[0].Path, video); w.TickKeptForTest(); Pump(50);
            Check(h.Wanted(h.Open) && h.Wanted(h.Copy) && h.Wanted(h.Share) && h.Render.Text == "Render again" && h.Score.Text.EndsWith("Rendered"), "replays: then Open, Copy and Share there", h.Score.Text);
            Overlaps("replays card with a video", h);

            // ---- looks
            string Lit() => string.Join(",", h.Looks.Where(b => b.Primary).Select(b => b.Text));
            Check(string.Join(",", h.Looks.Select(b => b.Text)) == "Normal,Clean,Discord" && Lit() == "Normal" && !h.Wanted(h.Edited), "looks: three built in, Normal lit at first", Lit());
            OsuSettings.Load().Set("osuskin", "MySkin"); OsuSettings.Load().Set("cursor.size", "150");
            h.Looks[1].PerformClickForTest(); Pump(100); h = w.OsuHeroForTest;
            var o = OsuSettings.Load();
            Check(o.OsuCleanPlay && !o.OsuPp && !o.OsuHitError && OsuSettings.Hud.All(x => !o.Flag("hud." + x.key, true)) && Lit() == "Clean", "looks: Clean shows only the play", Lit());
            Check(o.OsuSkin == "MySkin" && o.Get("cursor.size") == "150", "looks: a built-in one never changes the skin or cursor");
            h.Looks[2].PerformClickForTest(); Pump(100); h = w.OsuHeroForTest; o = OsuSettings.Load();
            Check(o.OsuQuality == "compact" && o.OsuPp && !o.OsuCleanPlay && Lit() == "Discord", "looks: Discord is Normal made small", Lit());
            OsuSettings.Load().Set("osudim", "40"); w.OsuTabForTest(MainWindow.OsuReplaysTab); Pump(100); h = w.OsuHeroForTest;
            Check(Lit() == "" && h.Wanted(h.Edited), "looks: Edited after a change", Lit());
            w.SaveLookForTest("Dim little"); Pump(50); h = w.OsuHeroForTest;
            Check(h.Looks.Count == 4 && Lit() == "Dim little" && !h.Wanted(h.Edited), "looks: + Save adds mine and lights it", Lit());
            OsuSettings.Load().Set("osudim", "70"); w.OsuTabForTest(MainWindow.OsuReplaysTab); Pump(100); h = w.OsuHeroForTest;
            Raise(h.Looks.Last(), "OnClick", new MouseEventArgs(MouseButtons.Right, 1, 5, 5, 0)); Pump(50);
            Check(OsuSettings.Load().OsuDim == 70, "looks: a right click opens the menu and doesn't put the look on", OsuSettings.Load().OsuDim.ToString());
            Raise(h.Looks.Last(), "OnClick", new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0)); Pump(100); h = w.OsuHeroForTest;
            Check(OsuSettings.Load().OsuDim == 40, "looks: a left click does");
            using (var m = w.LookMenu("Dim little"))
                Check(string.Join(",", m.Items.OfType<ToolStripMenuItem>().Select(x => x.Text)) == "Rename\u2026,Save over,Delete", "looks: mine has Rename, Save over, Delete");
            w.RenameLookForTest("Dim little", "Small"); Pump(50);
            Check(h.Looks.Last().Text == "Small" && Lit() == "Small" && OsuSettings.Load().Looks().SequenceEqual(new[] { "Small" }), "looks: renamed", Lit());
            Check(!w.OsuKitForTest.Rows.Any(r => r.Name == "Save this look"), "looks: the old Saved looks section is gone");

            // ---- the look goes with the job: changed after the press, the render keeps what he asked for
            DlStore.Update(l => l.RemoveAll(x => true) > 0);
            var job = OsuQueue.AddRender(st, OsuKept.List()[0].Path);
            OsuSettings.Load().Set("osudim", "99"); OsuSettings.Load().Set("osuquality", "720p60");
            var row = DlStore.Load().Single(x => x.Id == job.Id);
            var at = OsuSettings.Load(); at.Wear(row.Look);
            Check(at.OsuDim == 40 && at.OsuQuality == "compact" && at.OsuSkin == "MySkin" && OsuSettings.Load().OsuDim == 99, "looks: a waiting render keeps the look it was asked with", at.OsuDim + " " + at.OsuQuality);
            Check(DlItem.Unpack(row.Pack()).Look == row.Look, "looks: and it is saved with the job");

            // ---- narrow: one under the other
            w.ClientSize = new Size(820, 700); Pump(300); h = w.OsuHeroForTest;
            Check(h.Title.Top >= h.Shot.Bottom || h.Width >= 520, "replays: narrow, the rest goes under the picture", h.Shot.Bounds + " " + h.Title.Bounds + " in " + h.Width);
            Overlaps("replays card, narrow", h);

            // ---- at 150%, wide and narrow, and with the page scrolled
            w.SetZoom(150); Pump(400);
            foreach (var (size, name) in new[] { (new Size(1400, 820), "wide"), (new Size(900, 700), "narrow") })
            {
                w.ClientSize = size; Pump(300); h = w.OsuHeroForTest;
                Overlaps("replays card at 150%, " + name, h);
                var scroller = (ScrollableControl)w.PageForTest(11); scroller.AutoScrollPosition = new Point(0, 300); Pump(100);
                Overlaps("replays card at 150%, " + name + ", scrolled", h);
                scroller.AutoScrollPosition = Point.Empty;
            }
        }
        finally
        {
            OsuQueue.FullScreen = full;
            w?.Dispose();
            Paths.DataDir = was;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // made-up osu! folders: the page looks for exports when it is built, and must not find the ones on this PC
    internal static void OsuAway(string dir)
    {
        string stable = Path.Combine(dir, "osu-stable"), lazer = Path.Combine(dir, "osu-lazer");
        Directory.CreateDirectory(Path.Combine(stable, "Replays")); Directory.CreateDirectory(Path.Combine(stable, "Songs")); Directory.CreateDirectory(Path.Combine(lazer, "exports"));
        File.WriteAllText(Path.Combine(stable, "osu!.exe"), ""); File.WriteAllText(Path.Combine(lazer, "client.realm"), "");
        OsuSettings.Load().Set("osustabledir", stable); OsuSettings.Load().Set("osulazerdir", lazer);
    }

    // no two things in the card stand on each other (buttons by their capsules)
    static void Overlaps(string where, OsuHero h)
    {
        Rectangle Seen(Control c) => c is FlatBtn b ? Rectangle.Inflate(c.Bounds, -b.Inset, -1) : c.Bounds;
        var cs = h.Controls.Cast<Control>().Where(h.Wanted).ToList();
        var bad = (from a in cs from b in cs where cs.IndexOf(a) < cs.IndexOf(b) && Seen(a).IntersectsWith(Seen(b)) select a.GetType().Name + " '" + a.Text + "' / " + b.GetType().Name + " '" + b.Text + "'").ToList();
        var outside = cs.Where(c => Seen(c).Right > h.Width || Seen(c).Bottom > h.Height).Select(c => c.GetType().Name + " " + c.Text).ToList();
        Check(bad.Count == 0 && outside.Count == 0, where + ": nothing overlaps or is cut off", string.Join("; ", bad.Concat(outside)));
    }
}
