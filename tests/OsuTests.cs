using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// osu mode: what counts as an osu! link, following Pour's switch, the queue, and the page coming and going
static partial class Test
{
    // the header of an .osr, as osu! writes it
    static void WriteReplay(string path, int score, DateTime when)
    {
        using (var w = new BinaryWriter(File.Create(path)))
        {
            void Text(string t) { w.Write((byte)0x0b); w.Write(t); }
            w.Write((byte)0); w.Write(20260101);
            Text("0123456789abcdef0123456789abcdef"); Text("Pingo"); Text("fedcba9876543210fedcba9876543210");
            w.Write((ushort)300); w.Write((ushort)5); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)1);
            w.Write(score); w.Write((ushort)512); w.Write((byte)0); w.Write(8);
            w.Write((byte)0);
            w.Write(when.Ticks);
            w.Write(0);
        }
    }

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

            // the kept replay list: once per play, a copy of its own, survives the export going, never touches osu!'s file
            string exports = Path.Combine(dir, "exports");
            Directory.CreateDirectory(exports);
            string first = Path.Combine(exports, "Pingo playing Artist - Song (Mapper) [Hard] (2026-12-20_10-00).osr");
            WriteReplay(first, 500000, new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc));
            File.Copy(first, Path.Combine(exports, "same play again.osr"));
            OsuKept.Scan(new[] { exports }); OsuKept.Scan(new[] { exports });
            Check(OsuKept.List().Count == 1 && File.Exists(first), "osu kept: an export is listed once");
            var one = OsuKept.List()[0];
            Check(OsuKept.MapName("Pingo playing Artist - Song (Mapper) [Hard] (2026-12-20_10-00).osr", "Pingo") == "Artist - Song (Mapper) [Hard]", "osu kept: the row is named after the map");
            Check(OsuKept.MapName("Pingo - Artist - Song [Hard] (2026-12-20) Osu.osr", "Pingo") == "Artist - Song [Hard]", "osu kept: stable's names too");
            File.Delete(first); File.Delete(Path.Combine(exports, "same play again.osr"));
            Check(OsuKept.List().Count == 1, "osu kept: still there after osu! clears its exports");
            string video = Path.Combine(dir, "video.mp4");
            File.WriteAllText(video, "v");
            OsuKept.Rendered(one.Path, video);
            Check(OsuKept.List()[0].Video == video, "osu kept: remembers its video");
            WriteReplay(Path.Combine(exports, "newer.osr"), 600000, new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc));
            OsuKept.Scan(new[] { exports });
            Check(OsuKept.List().Count == 2 && OsuKept.List()[0].Replay.TotalScore == 600000, "osu kept: newest first");
            OsuKept.Remove(OsuKept.List()[0].Path);
            OsuKept.Scan(new[] { exports });
            Check(OsuKept.List().Count == 1 && File.Exists(Path.Combine(exports, "newer.osr")), "osu kept: taken off stays off, osu!'s file stays");

            OsuSettings.Load().Set("mode", "on");
            w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
            Check(w.NavShownForTest(11) && w.NavSlotForTest(11) == 9 && w.NavSlotForTest(9) == 10, "osu: the page sits above Settings");
            w.ShowPageForTest(11);
            Application.DoEvents();
            Check(w.PageForTest(11).Controls.Count > 20, "osu: the page builds");
            Check(w.KeptRowsForTest.Count == 1 && w.KeptRowsForTest[0].Buttons.Any(b => b.act == "open") && w.KeptRowsForTest[0].Sub.Contains("Rendered"), "osu kept: a rendered one offers Open");
        }
        finally
        {
            w?.Dispose();
            Paths.DataDir = was;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
