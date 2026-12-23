using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// osu mode: what counts as an osu! link, following Pour's switch, the queue, and the page coming and going
static partial class Test
{
    static void OsuModeTests()
    {
        string was = Paths.DataDir;
        string dir = Path.Combine(Path.GetTempPath(), "refill-osu-" + Guid.NewGuid().ToString("N"));
        MainWindow w = null;
        try
        {
            Paths.DataDir = Path.Combine(dir, "Refill");
            Directory.CreateDirectory(Paths.DataDir);
            Directory.CreateDirectory(PourLink.Dir);

            Check(OsuLink.Parse("https://osu.ppy.sh/beatmapsets/123#osu/456").SetId == 123, "osu: a beatmapset link is a map");
            Check(OsuLink.Parse("https://osu.ppy.sh/users/2").Kind == OsuKind.None, "osu: a profile link is left alone");
            Check(OsuLink.Parse("https://example.com/a.osk").Kind == OsuKind.Skin, "osu: an .osk link is a skin");

            Check(!OsuSettings.Load().On, "osu: off without Pour or a choice");
            File.WriteAllText(OsuSettings.PourFile, "osumode=1\r\nosuskin=Mine\r\n");
            Check(OsuSettings.Load().On && OsuSettings.Load().OsuSkin == "Mine", "osu: follows Pour's switch and skin");
            OsuSettings.Load().Set("mode", "off");
            Check(!OsuSettings.Load().On, "osu: can be off in Refill only");
            Check(File.ReadAllText(OsuSettings.PourFile) == "osumode=1\r\nosuskin=Mine\r\n", "osu: Pour's settings are never written");

            OsuSettings.Load().Set("cursor.trail", "off");
            OsuSettings.Load().SaveLook("Clean", new[] { "cursor.trail" });
            OsuSettings.Load().Set("cursor.trail", "long");
            OsuSettings.Load().UseLook("Clean", new[] { "cursor.trail" });
            Check(OsuSettings.Load().Get("cursor.trail") == "off", "osu: a saved look comes back");

            var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
            var map = OsuLink.Parse("https://osu.ppy.sh/beatmapsets/123");
            Check(OsuQueue.AddLink(st, map) != null && OsuQueue.AddLink(st, map) == null, "osu: a link is queued once");

            var full = OsuQueue.FullScreen;
            try
            {
                OsuQueue.FullScreen = () => true;
                DlStore.Update(l => l.RemoveAll(x => true) > 0);   // only the render from here: nothing is downloaded
                var render = OsuQueue.AddRender(st, Path.Combine(dir, "play.osr"));
                OsuQueue.Pump(st);
                var held = DlStore.Load().Single(x => x.Id == render.Id);
                Check(OsuQueue.Held(held) && Downloads.Describe(held).StartsWith(OsuQueue.WaitingForGame), "osu: a render waits while a game is full screen");
                OsuQueue.RenderAnyway(render.Id);
                Check(!OsuQueue.Held(DlStore.Load().Single(x => x.Id == render.Id)), "osu: Render anyway lets it go");
            }
            finally { OsuQueue.FullScreen = full; DlStore.Update(l => l.RemoveAll(x => true) > 0); }

            OsuSettings.Load().Set("mode", "on");
            w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
            Check(w.NavShownForTest(11) && w.NavSlotForTest(11) == 9 && w.NavSlotForTest(9) == 10, "osu: the page sits above Settings");
            w.ShowPageForTest(11);
            Application.DoEvents();
            Check(w.PageForTest(11).Controls.Count > 20, "osu: the page builds");
        }
        finally
        {
            w?.Dispose();
            Paths.DataDir = was;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
