using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Refill;

// the osu! skin mixer, on small made-up skins in a temp folder
static partial class Test
{
    static byte[] MixPng(int w, int h, Color c)
    {
        using (var b = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        using (var ms = new MemoryStream())
        {
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) b.SetPixel(x, y, c);
            b.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }

    static string MixSkin(string parent, string name, string ini, Color colour, params string[] files)
    {
        string dir = Path.Combine(parent, name);
        Directory.CreateDirectory(dir);
        if (ini != null) File.WriteAllText(Path.Combine(dir, "skin.ini"), ini);
        foreach (var f in files)
        {
            string path = Path.Combine(dir, f.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, f.EndsWith(".png") ? MixPng(8, 8, colour) : System.Text.Encoding.UTF8.GetBytes(name + ":" + f));
        }
        return dir;
    }

    static string MixRead(string dir) => string.Join("|", MixManifest.Files(dir).OrderBy(f => f, StringComparer.Ordinal)
        .Select(f => f + "=" + Convert.ToBase64String(File.ReadAllBytes(MixManifest.Full(dir, f)))));

    static Color MixPixel(string file)
    {
        using (var ms = new MemoryStream(File.ReadAllBytes(file)))
        using (var b = new Bitmap(ms)) return b.GetPixel(b.Width / 2, b.Height / 2);
    }

    static void OsuMixTests()
    {
        string was = Paths.DataDir;
        var trash = MixStore.Trash;
        string dir = Path.Combine(Path.GetTempPath(), "refill-mix-" + Guid.NewGuid().ToString("N"));
        try
        {
            Paths.DataDir = Path.Combine(dir, "Refill");
            Directory.CreateDirectory(Paths.DataDir);
            MixStore.Trash = p => { if (Directory.Exists(p)) Directory.Delete(p, true); else File.Delete(p); };
            string skins = Path.Combine(dir, "Skins"), osk = Path.Combine(dir, "osk");
            var red = Color.FromArgb(200, 0, 0); var blue = Color.FromArgb(0, 0, 200);
            string mine = MixSkin(skins, "Mine", "[General]\r\nName: Mine\r\n// keep me\r\nCursorRotate: 1\r\n\r\n[Colours]\r\nCombo1: 1,2,3\r\n", red,
                "cursor.png", "cursor@2x.png", "cursortrail.png", "hitcircle.png", "default-1.png", "sliderb0.png", "normal-hitclap.wav", "menuhit.wav");
            string theirs = MixSkin(skins, "Theirs", "[General]\nName: Theirs\nCursorRotate: 0\nCursorExpand: 0\n[Colours]\nCombo2: 9,9,9\n[Fonts]\nHitCirclePrefix: fonts/n\n", blue,
                "cursor.png", "cursormiddle.png", "cursortrail.png", "hitcircle.png", "hitcircle@2x.png", "fonts/n-1.png", "sliderb.png", "normal-hitclap.ogg");

            Check(MixManifest.Classify("cursortrail@2x.png") == MixPart.Trail && MixManifest.Classify("cursormiddle.png") == MixPart.Trail
                && MixManifest.Classify("hitcircle.png") == MixPart.Circles && MixManifest.Classify("sliderb12.png") == MixPart.Sliders
                && MixManifest.Classify("default-3.png") == MixPart.Numbers && MixManifest.Classify("hit300.png") == MixPart.Extras, "mixer: files sort into the finer parts");

            MixRequest Ask(MixPart part) => new MixRequest
            {
                Targets = { mine }, Slots = { { part, new MixSlot(theirs, "Theirs") } },
                ToStable = true, StableSkinsDir = skins, ToOsk = true, OskDir = osk
            };

            var made = MixConvert.Run(Ask(MixPart.CursorHead), null, default(System.Threading.CancellationToken))[0];
            Check(made.Ok && made.Name == "Mine [Theirs]" && File.Exists(made.OskPath), "mixer: a new copy and its .osk", made.Error);
            Check(MixPixel(Path.Combine(made.FolderPath, "cursor.png")) == blue && !File.Exists(Path.Combine(made.FolderPath, "cursor@2x.png"))
                && MixPixel(Path.Combine(made.FolderPath, "cursortrail.png")) == red && !File.Exists(Path.Combine(made.FolderPath, "cursormiddle.png")), "mixer: the cursor alone leaves the trail");
            string ini = File.ReadAllText(Path.Combine(made.FolderPath, "skin.ini"));
            Check(ini.Contains("// keep me") && ini.Contains("CursorRotate: 0") && ini.Contains("CursorExpand: 0") && ini.Contains("Combo1: 1,2,3"), "mixer: only the picked part's skin.ini lines change", ini);

            var trail = MixConvert.Run(Ask(MixPart.Trail), null, default(System.Threading.CancellationToken))[0];
            Check(MixPixel(Path.Combine(trail.FolderPath, "cursor.png")) == red && MixPixel(Path.Combine(trail.FolderPath, "cursortrail.png")) == blue
                && File.Exists(Path.Combine(trail.FolderPath, "cursormiddle.png")), "mixer: the trail comes apart from the cursor, with its middle");
            var nums = MixConvert.Run(Ask(MixPart.Numbers), null, default(System.Threading.CancellationToken))[0];
            Check(File.Exists(Path.Combine(nums.FolderPath, "fonts", "n-1.png")) && !File.Exists(Path.Combine(nums.FolderPath, "default-1.png"))
                && MixPixel(Path.Combine(nums.FolderPath, "hitcircle.png")) == red, "mixer: numbers come without the circles");

            // the .osk reads back as the same skin
            var map = MixCache.Open(made.OskPath);
            Check(map.Files.ContainsKey("cursor.png") && map.Ini.Get("General", "Name") == "Mine [Theirs]", "mixer: the .osk opens again");

            // replace in place: a backup first, and a failure leaves the skin alone
            string before = MixRead(mine);
            var bad = Ask(MixPart.Circles);
            bad.InPlace = true; bad.Slots[MixPart.Circles] = new MixSlot(Path.Combine(dir, "gone"), "gone");
            try { MixConvert.Run(bad, null, default(System.Threading.CancellationToken)); } catch (FileNotFoundException) { }
            Check(MixRead(mine) == before && MixBackup.List().Count == 0, "mixer: a failed replace leaves the skin as it was");
            // 3.2.2: a made skin never reached lazer, it only lay in Downloads
            var wasDetect = OsuGet.Detect; var wasSend = OsuGet.Send; string wasTemp = OsuGet.TempRoot, wasWait = OsuGet.WaitRoot;
            try
            {
                OsuGet.TempRoot = Path.Combine(dir, "get"); OsuGet.WaitRoot = Path.Combine(dir, "wait");
                var sent = new List<string>();
                OsuGet.Send = (exe, files) => { sent.AddRange(files); foreach (var f in files) File.Delete(f); };   // lazer removes what it imports
                var results = new List<MixResult> { new MixResult { Name = "a", OskPath = made.OskPath } };
                OsuGet.Detect = (a, b) => new OsuInstalls { LazerExe = "lazer.exe", LazerRunning = true, LazerReady = true };
                MainWindow.MixSendToLazer(results, new OsuGetOptions());
                Check(sent.Count == 1 && sent[0] != made.OskPath && File.Exists(made.OskPath) && results[0].Notes[0] == "Sent to lazer", "mixer: a made skin is sent to an open lazer, his .osk stays", results[0].Notes[0]);
                OsuGet.Detect = (a, b) => new OsuInstalls { LazerExe = "lazer.exe" };
                MainWindow.MixSendToLazer(results, new OsuGetOptions { Target = "stable" });
                Check(sent.Count == 1 && OsuGet.Waiting().Count == 1 && File.Exists(made.OskPath), "mixer: with lazer closed it waits for lazer", results[0].Notes[0]);
                OsuGet.Detect = (a, b) => new OsuInstalls();
                MainWindow.MixSendToLazer(results, new OsuGetOptions());
                Check(results[0].Notes[0].StartsWith("Not in lazer yet"), "mixer: no lazer program is said, not hidden", results[0].Notes[0]);
            }
            finally { OsuGet.Detect = wasDetect; OsuGet.Send = wasSend; OsuGet.TempRoot = wasTemp; OsuGet.WaitRoot = wasWait; }
            var swap = Ask(MixPart.Circles); swap.InPlace = true; swap.ToOsk = false;
            var done = MixConvert.Run(swap, null, default(System.Threading.CancellationToken))[0];
            Check(done.Ok && done.Backup != null && MixPixel(Path.Combine(mine, "hitcircle.png")) == blue && File.Exists(Path.Combine(mine, "hitcircle@2x.png")), "mixer: replace in place", done.Error);
            MixBackup.List()[0].Restore();
            Check(MixRead(mine) == before, "mixer: the backup puts it back byte for byte");
            Check(!Directory.EnumerateDirectories(skins, ".refill-*").Any(), "mixer: no half-made folders left behind");

            // tweaks show in the map that both the play area and the files come from
            var t = new MixTweaks { NoTrail = true, CursorPercent = 200, MuteComboBreak = true };
            t.Combo[0] = Color.FromArgb(10, 20, 30); t.Combo[1] = Color.FromArgb(40, 50, 60);
            var tweaked = MixMap.Build(MixCache.Open(mine), null, t);
            var look = MixLook.From(tweaked);
            Check(look.CursorTrail.Blank && look.CursorScale == 2 && look.Combos[0] == Color.FromArgb(10, 20, 30) && look.Combos.Count == 2
                && tweaked.Files.ContainsKey("combobreak.wav"), "mixer: tweaks show in the preview, first swatch first");
            Check(MixRead(mine) == before, "mixer: previewing never writes to the skin");
            Check(look.HitSounds("clap").Count == 1 && look.Plain.Contains("approach circle") && !look.Plain.Contains("hit circle"), "mixer: sounds and stand-ins");

            // presets: saved, used after the source is gone, and Pour's read without being touched
            var preset = MixPreset.SaveMix(new Dictionary<MixPart, MixSlot> { { MixPart.Trail, new MixSlot(theirs, "Theirs") } }, new MixTweaks { HideLighting = true }, "Blue trail");
            Check(preset.Mix && preset.Parts == MixPart.Trail && preset.Tweaks.HideLighting && File.Exists(Path.Combine(preset.Dir, "cursortrail.png")), "mixer: a mix saved as a preset");
            string pour = Path.Combine(MixStore.PourPresetsRoot, "p1");
            MixSkin(MixStore.PourPresetsRoot, "p1", "[General]\r\n", blue, "cursor.png", "cursortrail.png");
            File.WriteAllText(Path.Combine(pour, "preset.ini"), "DisplayName=From Pour\r\nSourceSkin=x\r\nIncludedCategories=Cursor,Gameplay\r\nMix=0\r\n");
            string pourBefore = MixRead(pour);
            var all = MixPreset.List();
            var theirsP = all.Single(p => p.FromPour);
            theirsP.Rename("no"); theirsP.Delete();
            Check(all.Count == 2 && theirsP.Parts == (MixPart.Cursor | MixPart.Gameplay) && MixRead(pour) == pourBefore, "mixer: Pour's presets are read, never changed");
            string exported = preset.ExportOsk(osk);
            Check(File.Exists(exported) && !MixCache.Open(exported).Files.ContainsKey("preset.ini"), "mixer: a preset exports as a skin");

            // the play area: the mouse is the mixed cursor
            var stage = new MixStage();
            var plain = MixLook.From(MixMap.Build(MixCache.Open(theirs), null, null));
            stage.SetLooks(plain, plain);
            var canvas = new MixCanvas(640, 360);
            stage.Render(canvas, 10);
            stage.MoveTo(new PointF(320, 40), 20);
            stage.Render(canvas, 36);
            var p0 = canvas.At(320, 40);
            stage.MoveTo(new PointF(600, 300), 1200);
            stage.Render(canvas, 2000);     // the trail has faded by now
            Check(p0.B > 150 && p0.R < 80 && canvas.At(600, 300).B > 150 && canvas.At(320, 40).B < 80, "mixer: the cursor follows the mouse", p0 + " " + canvas.At(600, 300));
            List<MixFile> heard = null;
            stage.Play = (f, g) => heard = f;
            stage.MoveTo(new PointF(.27f * 640, .32f * 360), MixStage.LoopMs + 1540);
            stage.Render(canvas, MixStage.LoopMs + 1545);
            stage.Press(MixStage.LoopMs + 1550);
            Check(heard != null && heard.Count == 1, "mixer: clicking a circle plays its hitsound");
            stage.Dispose();
        }
        finally
        {
            MixStore.Trash = trash;
            MixCache.Forget();
            Paths.DataDir = was;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
