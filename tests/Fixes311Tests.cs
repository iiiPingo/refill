using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Refill;

// 3.1.1: the tick on a lifted Gallery card, and the selection after opening a file. Made-up files only.
static partial class Test
{
    static void Fixes311Selection()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        string dir = Path.Combine(root, "sel311"); Directory.CreateDirectory(dir);
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        Directory.CreateDirectory(st.TargetDir(Kind.Images));
        for (int i = 0; i < 4; i++) using (var b = new Bitmap(80, 60)) b.Save(Path.Combine(st.TargetDir(Kind.Images), "Picture " + i + ".png"));
        var mode = Theme.Mode; bool anim = Anim.Off;
        MainWindow w = null;
        try
        {
            Anim.Off = false;
            GlassUi.ResetForTest(); GlassUi.ForTest = true; GlassUi.Allow = true;
            st.ToGlass();
            bool glass = GlassUi.Start();
            Check(glass, "tick: glass starts", GlassUi.Why);
            w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
            w.Show(); w.SyncGlass(); w.ClientSize = new Size(1100, 720); w.ShowPageForTest(3); Pump(400);
            var v = w.GalleryForTest; w.GalleryFilterForTest("images"); w.SetGalleryView(RowView.Icons); Pump(600);
            var cell = v.CellRectForTest(1);
            var tick = v.TickForTest(cell); var bin = v.BinForTest(cell);
            Check(tick.Y + tick.Height / 2 == bin.Y + bin.Height / 2 && tick.X + tick.Width / 2 - cell.X == cell.Right - (bin.X + bin.Width / 2), "tick: level with the bin, as far from its side", tick + " " + bin);

            var host = GlassUi.Of(w);
            var mid = new Point(cell.X + cell.Width / 2, cell.Y + cell.Height / 2);
            host.MouseForTest = () => w.PointToClient(v.PointToScreen(mid));
            v.MoveForTest(mid); Pump(900);
            // where the top and left of the tick are DRAWN on the lifted card, just inside its rim
            foreach (var at in new[] { new Point(tick.X + tick.Width / 2, tick.Y + 2), new Point(tick.X + tick.Width / 2, tick.Bottom - 2), new Point(tick.X + 2, tick.Y + tick.Height / 2) })
            {
                v.ClearPicked(); w.GalleryRouteForTest = null;
                var p = v.LiftedForTest(1, at);
                v.MoveForTest(p); v.PressForTest(p, p); Pump(30);
                Check(w.GalleryRouteForTest == null && v.Picked.Count == 1 && v.Picked[0].Path == v.Shown[1].Path, "tick: a click on the drawn tick picks, it never opens", at + " drawn at " + p + ", route " + w.GalleryRouteForTest + ", picked " + v.Picked.Count);
            }
            Check(v.LiftedForTest(1, tick.Location).Y < tick.Y, "tick: the card really was lifted", v.LiftedForTest(1, tick.Location) + " " + tick.Location);

            // open from the keys, the menu or a plain click: what is picked stays
            v.ClearPicked(); v.Pick(v.Shown[2].Path); v.KeyForTest(System.Windows.Forms.Keys.Enter); Pump(30);
            Check(v.Picked.Count == 1, "selection: opening with Enter keeps it", v.Picked.Count.ToString());
            using (var m = Menus.Make(1f))
            {
                w.IconsForTest(m, v.Shown[2].Path).Act(FileMenu.OpenName).Run();
                Check(v.Picked.Count == 1, "selection: opening from the menu keeps it", v.Picked.Count.ToString());
            }
            var other = v.CellRectForTest(1); var c = new Point(other.X + other.Width / 2, other.Y + other.Height / 2);
            v.MoveForTest(c); v.PressForTest(c, c); Pump(30);
            Check(v.Picked.Count == 1 && v.Picked[0].Path == v.Shown[2].Path, "selection: a click that opens another card keeps the ticks", v.Picked.Count.ToString());

            // the bar at the foot lets them go
            var btn = v.PickButtonForTest;
            Check(!btn.IsEmpty && btn.Bottom <= v.Height, "bar: shown while something is ticked", btn.ToString());
            w.GalleryRouteForTest = null;
            var on = new Point(btn.X + btn.Width / 2, btn.Y + btn.Height / 2);
            v.MoveForTest(on); v.PressForTest(on, on); Pump(30);
            Check(v.Picked.Count == 0 && w.GalleryRouteForTest == null && v.PickButtonForTest.IsEmpty, "bar: Unselect lets go and opens nothing", v.Picked.Count + " " + w.GalleryRouteForTest);
        }
        finally { try { w?.Close(); w?.Dispose(); } catch { } GlassUi.ResetForTest(); Theme.SetMode(mode); Anim.Off = anim; }

        using (var l = new RowList(1f) { Size = new Size(500, 300) })
        {
            string opened = null;
            var rows = Enumerable.Range(0, 3).Select(i => new RowItem { Title = "file " + i, Key = "k" + i }).ToList();
            l.Act += (r, a) => { if (a == "open") opened = r.Title; };
            l.SetRows(rows);
            Check(l.PickButtonForTest.IsEmpty, "bar: not there with nothing picked");
            l.Select(rows[1]); l.KeyForTest(System.Windows.Forms.Keys.Enter);
            Check(opened == "file 1" && l.Selected.Count == 1, "selection: Enter on a list opens and keeps it", opened + " " + l.Selected.Count);
            opened = null; l.Select(rows[2]); l.DoubleClickForTest(rows[2]);
            Check(opened == "file 2" && l.Selected.Count == 1, "selection: a double-click opens and keeps it", opened + " " + l.Selected.Count);
            var btn = l.PickButtonForTest; var on = new Point(btn.X + btn.Width / 2, btn.Y + btn.Height / 2);
            l.PressForTest(on, on);
            Check(!btn.IsEmpty && l.Selected.Count == 0 && l.PickButtonForTest.IsEmpty, "bar: Unselect on a list lets go", btn + " " + l.Selected.Count);
        }
    }

    // H-03: a "link" that is really an option must never reach qbittorrent.exe
    static void Fixes311Qbit()
    {
        foreach (var bad in new[] { "--save-path=C:\\evil\\.torrent", "--profile=C:\\evil\\x.torrent", " -x.torrent", "\"--configuration=a\\.torrent", "relative.torrent" })
            Check(!Downloads.IsTorrent(bad), "H-03: not a torrent: " + bad);
        foreach (var good in new[] { "magnet:?xt=urn:btih:abc", "https://example.com/a.torrent", "https://example.com/a.torrent?x=1", Path.Combine(root, "a b.torrent") })
            Check(Downloads.IsTorrent(good), "H-03: still a torrent: " + good);
        var started = new System.Collections.Generic.List<string>();
        var exe = QBittorrent.ExeForTest; var start = QBittorrent.StartForTest;
        try
        {
            QBittorrent.ExeForTest = Path.Combine(root, "qbittorrent.exe"); QBittorrent.StartForTest = (e, a) => started.Add(a);
            var st = new Settings { DlTorrents = "qbittorrent", FilesRoot = Path.Combine(root, "Files"), WatchDownloads = false };
            var r = Downloads.Add(st, new DlRequest { Url = "--save-path=C:\\evil\\.torrent" });
            Check(r.Error != null && started.Count == 0, "H-03: adding it is refused and nothing starts", r.Error + " | " + string.Join(";", started));
            Check(QBittorrent.Send("--save-path=C:\\evil\\.torrent", "", false) != null && started.Count == 0, "H-03: and qBittorrent is never handed an option");
        }
        finally { QBittorrent.ExeForTest = exe; QBittorrent.StartForTest = start; }
    }

    // H-11: a skin link from Google Drive or GitHub is still a skin link when its turn comes
    static void Fixes311SkinLinks()
    {
        foreach (var url in new[] { "https://drive.google.com/file/d/1AbCdEfGhIjKlMnOpQr/view", "https://github.com/someone/skin/releases/latest", "https://github.com/someone/skin/releases/tag/v1", "https://github.com/someone/skin/archive/refs/heads/main.zip" })
        {
            var queued = OsuLink.Parse(url, true);
            var run = OsuQueue.LinkOf(new DlItem { Url = queued.Url });
            Check(run.Kind == OsuKind.Skin && (run.DirectUrl ?? run.GitHubApi ?? "").Length > 0, "H-11: " + url, run.Kind + " " + run.DirectUrl + run.GitHubApi);
        }
        var map = OsuQueue.LinkOf(new DlItem { Url = "https://osu.ppy.sh/beatmapsets/123" });
        Check(map.Kind == OsuKind.Map && map.SetId == 123, "H-11: a map link is still a map", map.Kind.ToString());
    }

    // M-06: a finished-download popup never starts a program for you
    static void Fixes311PopupOpen()
    {
        var note = new Notifier();
        foreach (var name in new[] { "setup.exe", "setup.msi", "run.ps1", "go.bat", "x.vbs", "game.lnk", "disc.iso", "disk.vhdx", "Photo.jpg", "notes.pdf", "a.zip" })
        {
            var p = note.Single(new DlItem { Id = "1", Name = name, Path = Path.Combine(root, name), State = "done" });
            bool safe = name.EndsWith(".jpg") || name.EndsWith(".pdf") || name.EndsWith(".zip");
            var texts = string.Join(",", p.Buttons.Select(b => b.Item1 + (b.Item2 ? "*" : "")));
            Check(texts == (safe ? "Open*,Show" : "Show*"), "M-06: " + name, texts);
        }
    }

    // M-02: read-only files (from git folders and archives) don't stop recovery after a crash
    static void Fixes311Recover()
    {
        string d = Path.Combine(root, "ro"), from = Path.Combine(d, "from"), to = Path.Combine(d, "to");
        Directory.CreateDirectory(from); Directory.CreateDirectory(to);
        string Make(string dir, string name, string text, bool ro) { string p = Path.Combine(dir, name); File.WriteAllText(p, text); if (ro) File.SetAttributes(p, FileAttributes.ReadOnly); return p; }
        var h = new History(Path.Combine(d, "history.log"));
        // copied across drives, original not removed yet
        string a = Make(from, "a.zip", "aa", true), a2 = Make(to, "a.zip", "aa", true);
        var p1 = h.Plan("", Kind.Archives, a, a2, 2, "archive", null);
        // stopped mid copy
        string b = Make(from, "b.zip", "b", true), b2 = Path.Combine(to, "b.zip"), bp = Make(to, "b.zip" + Mover.PartialSuffix, "half", true);
        var p2 = h.Plan("", Kind.Archives, b, b2, 1, "archive", null);
        // undo stopped after the copy back, and one stopped mid copy
        string c = Make(from, "c.zip", "cc", true), c2 = Make(to, "c.zip", "cc", true);
        var p3 = h.Plan("", Kind.Archives, c, c2, 2, "archive", null); h.Done(p3.Id); h.PlanUndo(p3.Id, c);
        string e = Path.Combine(from, "e.zip"), e2 = Make(to, "e.zip", "e", true), ep = Make(from, "e.zip" + Mover.PartialSuffix, "half", true);
        var p4 = h.Plan("", Kind.Archives, e, e2, 1, "archive", null); h.Done(p4.Id); h.PlanUndo(p4.Id, e);

        var after = new History(Path.Combine(d, "history.log"));
        after.Recover();
        Check(after.Get(p1.Id).State == MoveState.Failed && File.Exists(a) && !File.Exists(a2), "M-02: the read-only copy goes, the original stays", after.Get(p1.Id).State + " " + File.Exists(a2));
        Check(after.Get(p2.Id).State == MoveState.Failed && File.Exists(b) && !File.Exists(bp), "M-02: a read-only half copy goes", after.Get(p2.Id).State + " " + File.Exists(bp));
        Check(after.Get(p3.Id).State == MoveState.Done && !File.Exists(c) && File.Exists(c2), "M-02: a stopped undo settles", after.Get(p3.Id).State + " " + File.Exists(c));
        Check(!File.Exists(ep), "M-02: and its half copy goes");
        Check(new History(Path.Combine(d, "history.log")).Recover() == 0, "M-02: nothing left to recover the next time");
        foreach (var f in Directory.GetFiles(d, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
    }

    // H-09: a beatmap can't name an audio file outside its own folder
    static void Fixes311BeatAudio()
    {
        string d = Path.Combine(root, "h09"), map = Path.Combine(d, "map"), osz = Path.Combine(d, "osz");
        Directory.CreateDirectory(map);
        File.WriteAllText(Path.Combine(d, "outside.mp3"), "not the map's"); File.WriteAllText(Path.Combine(map, "inside.mp3"), "made up");
        string Try(string audio)
        {
            var doc = BsMap.Parse("osu file format v14\n\n[General]\nAudioFilename: " + audio + "\nMode: 0\n\n[Metadata]\nTitle:t\nArtist:a\nCreator:c\nVersion:v\n\n[Difficulty]\nHPDrainRate:5\nCircleSize:4\nOverallDifficulty:5\nApproachRate:5\nSliderMultiplier:1.4\nSliderTickRate:1\n\n[Events]\n\n[TimingPoints]\n0,500,4,2,0,50,1,0\n\n[HitObjects]\n256,192,1000,1,0\n256,192,2000,1,0\n", Path.Combine(map, "x.osu"));
            var ed = new BsEditor { Rate = 1.2m };
            string why = ed.Load(doc); if (why != null) return "load: " + why;
            try { BsExport.Run(ed, map, null, osz, Path.Combine(d, "no-ffmpeg.exe"), (a, b) => { }, System.Threading.CancellationToken.None); return "exported"; }
            catch (Exception ex) { return ex.Message; }
        }
        foreach (var bad in new[] { "..\\outside.mp3", "../outside.mp3", Path.Combine(d, "outside.mp3"), "\\\\127.0.0.1\\share\\a.mp3", "sub\\..\\..\\outside.mp3" })
        { string got = Try(bad); Check(got.Contains("outside its folder"), "H-09: refused: " + bad, got); }
        string fine = Try("inside.mp3");
        Check(fine.Contains("ffmpeg"), "H-09: its own audio still gets as far as ffmpeg", fine);
    }

    // H-10: a skin called "...osk" or "..osk" can't send the folders above its own to the bin, or unpack over them
    static void Fixes311SkinName()
    {
        foreach (var name in new[] { "..", ".", "...", ". .", "", "a\\..\\..", "..\\x" })
        { var got = MainWindow.UnpackedCopy(name); Check(got == null, "H-10: no copy to bin for '" + name + "'", got); }
        var real = MainWindow.UnpackedCopy("My skin");
        Check(real != null && real.EndsWith("My skin"), "H-10: a real skin's copy is found", real);

        string d = Path.Combine(root, "h10"), skins = Path.Combine(d, "tools", "skins"); Directory.CreateDirectory(skins);
        string src = Path.Combine(d, "src"); Directory.CreateDirectory(src); File.WriteAllText(Path.Combine(src, "skin.ini"), "[General]\nName: t\n");
        foreach (var file in new[] { "...osk", "..osk" })
        {
            string osk = Path.Combine(d, file); if (File.Exists(osk)) File.Delete(osk);
            System.IO.Compression.ZipFile.CreateFromDirectory(src, osk);
            string name = OsuPaths.ImportOskSkin(osk, skins);
            Check(name.TrimEnd('.', ' ').Length > 0 && File.Exists(Path.Combine(skins, name, "skin.ini")), "H-10: " + file + " unpacks into a folder of its own", name);
        }
        Check(!File.Exists(Path.Combine(d, "tools", "skin.ini")) && !File.Exists(Path.Combine(skins, "skin.ini")), "H-10: nothing lands in the folders above");
    }
}
