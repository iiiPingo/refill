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
            Text("0123456789abcdef0123456789abcdef"); Text("Player"); Text("fedcba9876543210fedcba9876543210");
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
            OsuAway(dir);   // the page looks for exports when it is built: not the ones on this PC

            Check(OsuLink.Parse("https://osu.ppy.sh/beatmapsets/123#osu/456").SetId == 123, "osu: a beatmapset link is a map");
            // renders go straight into the map: danser's seizure warning (and the 5 s it adds) and its logo are off, whatever its own file says
            foreach (var had in new[] { null, "{\"Playfield\":{\"SeizureWarning\":{\"Enabled\":true,\"Duration\":5},\"Logo\":{\"Enabled\":true,\"Dim\":{\"Intro\":0}},\"LeadInTime\":3}}" })
            {
                var field = OsuJson.EnsureObj(OsuJson.ParseObject(DanserConfig.BuildSettingsJson(new OsuRenderOptions { Skin = "Default" }, false, had)), "Playfield");
                Check(Equals(OsuJson.EnsureObj(field, "SeizureWarning")["Enabled"], false) && Equals(OsuJson.EnsureObj(field, "Logo")["Enabled"], false) && (had == null || field.ContainsKey("LeadInTime")),
                    "osu: no seizure warning and no danser logo in a render" + (had == null ? "" : ", even when danser's own settings had them on"));
            }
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
            string first = Path.Combine(exports, "Player playing Artist - Song (Mapper) [Hard] (2026-12-20_10-00).osr");
            WriteReplay(first, 500000, new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc));
            File.Copy(first, Path.Combine(exports, "same play again.osr"));
            OsuKept.Scan(new[] { exports }); OsuKept.Scan(new[] { exports });
            Check(OsuKept.List().Count == 1 && File.Exists(first), "osu kept: an export is listed once");
            var one = OsuKept.List()[0];
            Check(OsuKept.MapName("Player playing Artist - Song (Mapper) [Hard] (2026-12-20_10-00).osr", "Player") == "Artist - Song (Mapper) [Hard]", "osu kept: the row is named after the map");
            Check(OsuKept.MapName("Player - Artist - Song [Hard] (2026-12-20) Osu.osr", "Player") == "Artist - Song [Hard]", "osu kept: stable's names too");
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
            Check(w.NavShownForTest(11) && w.NavSlotForTest(11) == 4 && w.NavSlotForTest(900) == 5, "osu: the page sits above Manage");
            w.ShowPageForTest(11);
            Application.DoEvents();
            Check(w.OsuKitForTest.Rows.Count() > 20 && w.OsuKitForTest.CardsForTest.Count >= 6, "osu: the page builds");
            Check(w.KeptRowsForTest.Count == 1 && w.KeptRowsForTest[0].Buttons.Any(b => b.act == "open") && w.KeptRowsForTest[0].Sub.Contains("Rendered"), "osu kept: a rendered one offers Open");
            OsuRoundTwo(w, st, dir, exports);
        }
        finally
        {
            w?.Dispose();
            Paths.DataDir = was;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

// round 2: the wheel, drops, the Downloads and Practice tabs, the picture
static partial class Test
{
    static void OsuRoundTwo(MainWindow w, Settings st, string dir, string exports)
    {
        // a list with more than it shows keeps the wheel; at its end the page gets it only after a pause
        var list = new RowList(1f) { Width = 500, Height = 116 };
        list.SetRows(Enumerable.Range(0, 8).Select(i => new RowItem { Title = "row " + i, Key = "k" + i }));
        long now = 1000; list.Clock = () => now;
        Check(list.WheelForTest(-120), "osu wheel: the list takes the wheel while it can scroll");
        for (int i = 0; i < 20; i++) { list.WheelForTest(-120); now += 5; }
        Application.DoEvents();
        Check(list.WheelForTest(120), "osu wheel: and back up");
        list.SetRows(list.Rows.Take(1).ToList());
        Check(!list.WheelForTest(-120), "osu wheel: a list with nothing to scroll leaves the wheel to the page");
        list.SetRows(Enumerable.Range(0, 8).Select(i => new RowItem { Title = "row " + i, Key = "k" + i }));
        now += 10000;
        Check(!list.WheelForTest(120), "osu wheel: at the top, after a pause, the page scrolls");
        list.Dispose();

        // a dropped replay is used by the page, as a copy: the file stays and nothing sorts it
        string dropped = Path.Combine(dir, "Player playing Drop - Me [Easy] (2026-12-23_09-00).osr");
        WriteReplay(dropped, 700000, new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc));
        var data = new DataObject(DataFormats.FileDrop, new[] { dropped });
        Check(w.DragDropForTest(data) == DragDropEffects.Copy, "osu drop: a replay is taken as a copy");
        Application.DoEvents();
        Check(File.Exists(dropped) && OsuKept.List().Any(k => k.Replay.TotalScore == 700000) && Path.GetFileName(w.ChosenReplayForTest) == Path.GetFileName(dropped), "osu drop: kept, chosen, and the file stays");
        var other = Path.Combine(dir, "notes.txt"); File.WriteAllText(other, "x");
        Check(w.DragDropForTest(new DataObject(DataFormats.FileDrop, new[] { other })) == DragDropEffects.None && File.Exists(other), "osu drop: other files are not sorted from this page");

        // "and open" is remembered next to "render anyway"
        var full = OsuQueue.FullScreen;
        try
        {
            OsuQueue.FullScreen = () => true;
            var job = OsuQueue.AddRender(st, dropped, true);
            OsuQueue.RenderAnyway(job.Id);
            var x = DlStore.Load().Single(d => d.Id == job.Id);
            Check(x.Job.Contains("open") && x.Job.Contains("anyway"), "osu: render and open survives render anyway");
        }
        finally { OsuQueue.FullScreen = full; DlStore.Update(l => l.RemoveAll(x => true) > 0); }
        // held for a game: the replay's own row offers to start it, not only the Downloads page
        try
        {
            OsuQueue.FullScreen = () => true;
            var held = OsuQueue.AddRender(st, OsuKept.Get(dropped).Path);
            DlStore.Update(l => { var h = l.Single(d => d.Id == held.Id); h.State = "waiting"; h.Note = OsuQueue.WaitingForGame; return true; });
            w.KeptActForTest("look");
            w.KeptActForTest("redraw");
            var row = w.KeptRowsForTest.FirstOrDefault(r => r.Buttons.Any(x => x.Item1 == "stop"));
            Check(row != null && row.Buttons.Any(x => x.Item3 == "Render anyway"), "osu: a render held for a game offers Render anyway on its row", row == null ? "no row" : string.Join(",", row.Buttons.Select(x => x.Item3)));
        }
        finally { OsuQueue.FullScreen = full; DlStore.Update(l => l.RemoveAll(x => true) > 0); }

        string keptPath = OsuKept.Get(dropped).Path;
        OsuKept.Shared(keptPath, "https://files.catbox.moe/a.mp4");
        Check(OsuKept.Get(keptPath).Link == "https://files.catbox.moe/a.mp4", "osu kept: a shared link is remembered");

        // Downloads tab
        w.OsuTabForTest(MainWindow.OsuDownloadsTab);
        w.OsuAddForTest("https://osu.ppy.sh/beatmapsets/55 https://example.com/b.osk");
        Check(w.OsuQueueRowsForTest.Count == 2, "osu downloads: two pasted links are queued");
        DlStore.Update(l => l.RemoveAll(x => true) > 0);

        // the map's background is found in the Songs folder by the replay's hash
        string songs = Path.Combine(dir, "Songs"), set = Path.Combine(songs, "12 Artist - Song");
        Directory.CreateDirectory(set);
        string osu = Path.Combine(set, "Artist - Song (M) [Hard].osu");
        File.WriteAllText(osu, "osu file format v14\r\n\r\n[General]\r\nAudioFilename: a.mp3\r\nMode: 0\r\n\r\n[Metadata]\r\nTitle:Song\r\nArtist:Artist\r\nCreator:M\r\nVersion:Hard\r\n\r\n" +
            "[Difficulty]\r\nHPDrainRate:5\r\nCircleSize:4\r\nOverallDifficulty:7\r\nApproachRate:8\r\nSliderMultiplier:1.4\r\nSliderTickRate:1\r\n\r\n[Events]\r\n0,0,\"bg.jpg\",0,0\r\n\r\n[TimingPoints]\r\n0,500,4,2,0,60,1,0\r\n\r\n[HitObjects]\r\n64,64,1000,1,0\r\n128,128,2000,1,0\r\n");
        File.WriteAllText(Path.Combine(set, "bg.jpg"), "j");
        string md5;
        using (var m = System.Security.Cryptography.MD5.Create()) md5 = BitConverter.ToString(m.ComputeHash(File.ReadAllBytes(osu))).Replace("-", "");
        Check(OsuArt.FindInSongs(md5, "Artist - Song (M) [Hard]", new[] { songs }) == Path.Combine(set, "bg.jpg"), "osu picture: the map's background is found");
        Check(OsuArt.FindInSongs(new string('0', 32), "Artist - Song (M) [Hard]", new[] { songs }) == null, "osu picture: another map's isn't used");

        // Practice: offered as an install until the add-on is there, then it opens a map
        string addon = Path.Combine(dir, "beatsnap");
        try
        {
            BsAddon.Dir = addon;
            BsStore.FilePath = Path.Combine(dir, "beatsnap.ini");
            w.OsuTabForTest(MainWindow.OsuPracticeTab);
            Check(w.OsuKitForTest.Rows.Any(r => r.Name == "Practice add-on"), "osu practice: asks to install first");
            Directory.CreateDirectory(addon);
            foreach (var p in BsAddon.Parts) File.WriteAllText(Path.Combine(addon, p.File), "x");
            BsAddon.Recheck();
            w.OsuTabForTest(MainWindow.OsuPracticeTab);
            w.BsOpenForTest(osu);
            Application.DoEvents();
            Check(w.BsMapForTest == "Song" && w.OsuKitForTest.Rows.Any(r => r.Name == "OD") && w.OsuKitForTest.Rows.Any(r => r.Name.Contains("Artist - Song")), "osu practice: a map opens with its values");
        }
        finally { BsAddon.Dir = null; BsStore.FilePath = null; }
        w.OsuTabForTest(MainWindow.OsuReplaysTab);
    }
}
