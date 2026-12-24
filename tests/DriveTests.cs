using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Refill;

// Drives and cleaning: the walk, its saved copy, what grew, matching apps to their data, and what Clean may touch.
static partial class Test
{
    static void Sized(string path, int bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, new byte[bytes]);
    }

    static void Aged(string path, int days)
    {
        var t = DateTime.UtcNow.AddDays(-days);
        File.SetCreationTimeUtc(path, t); File.SetLastWriteTimeUtc(path, t);
    }

    static void DriveTests()
    {
        string was = Paths.DataDir, dir = Path.Combine(root, "drives");
        Paths.DataDir = Path.Combine(dir, "data");
        try
        {
            string disk = Path.Combine(dir, "disk");
            Sized(Path.Combine(disk, "Games", "Big", "a.pak"), 400000);
            Sized(Path.Combine(disk, "Videos", "clip.mp4"), 200000);
            Sized(Path.Combine(disk, "tiny.txt"), 10);
            var scan = new DiskScanner { KeepFolder = 0, KeepBig = 100000 };
            scan.Rules[Path.Combine(disk, "Games")] = DiskCat.Games;
            scan.Wanted.Add(Path.Combine(disk, "Games", "Big"));
            var r = scan.Run(disk, DateTime.UtcNow, CancellationToken.None);
            Check(r.Cats[(int)DiskCat.Games] >= 400000 && r.Cats[(int)DiskCat.Other] >= 200000 && r.Tree.Files == 3, "drive scan: folders take their rule's kind, the rest is Other", string.Join(",", r.Cats));
            Check(r.Tree.Size == r.Cats.Sum() && r.Folders[Path.Combine(disk, "Games", "Big")] >= 400000 && r.Big.Count == 2 && r.Big[0].Path.EndsWith("a.pak"), "drive scan: sizes add up, asked folders are measured, biggest first");
            r.Total = 10000000; r.Free = r.Total - r.Tree.Size - 5000;
            var (cats, unread) = r.Parts();
            Check(cats.Sum() + unread == r.Used && unread == 5000, "drive scan: the parts and Couldn't read add up to the used space");
            r.Free = r.Total - r.Tree.Size + 1000;
            (cats, unread) = r.Parts();
            Check(cats.Sum() + unread == r.Used && unread == 0, "drive scan: space counted twice (hard links) comes off, never a negative");

            bool linked = false;
            try
            {
                if (Environment.OSVersion.Platform != PlatformID.Win32NT) linked = System.Diagnostics.Process.Start("ln", "-s \"" + Path.Combine(disk, "Games") + "\" \"" + Path.Combine(disk, "Link") + "\"").WaitForExit(5000);
                else { System.Diagnostics.Process.Start("cmd", "/c mklink /J \"" + Path.Combine(disk, "Link") + "\" \"" + Path.Combine(disk, "Games") + "\" >nul").WaitForExit(5000); linked = Directory.Exists(Path.Combine(disk, "Link")); }
            }
            catch (Exception ex) { Console.WriteLine(ex.Message); }
            if (linked)
            {
                var again = new DiskScanner { KeepFolder = 0 }.Run(disk, DateTime.UtcNow, CancellationToken.None);
                Check(again.Tree.Files == 3 && again.Tree.Kid("Link") == null, "drive scan: a junction is never followed", again.Tree.Files.ToString());
            }
            else Skipped("drive scan: a junction is never followed", "couldn't make one");

            r.Root = disk; r.Denied.Add("x");
            DiskStore.Save(r);
            var back = DiskStore.Load(disk);
            Check(back != null && back.Tree.Size == r.Tree.Size && back.Tree.Kid("Games").Kid("Big").Size == r.Tree.Kid("Games").Kid("Big").Size && back.Big.Count == 2 && back.Cats.SequenceEqual(r.Cats) && back.Total == r.Total && back.Folders.Count == 1 && back.Denied.Count == 1,
                "drive scan: saved and read back");

            DiskNode Node(string name, long size, params DiskNode[] kids) { var n = new DiskNode { Name = name, Size = size, Kids = kids.ToList() }; foreach (var k in kids) k.Parent = n; return n; }
            const long GB = 1L << 30;
            var before = Node("C", 10 * GB, Node("Users", 5 * GB, Node("Videos", 1 * GB)), Node("Games", 5 * GB));
            var after = Node("C", 17 * GB, Node("Users", 9 * GB, Node("Videos", 5 * GB)), Node("Games", 5 * GB), Node("New", 3 * GB));
            var grew = Growth.Since(before, after);
            Check(grew.Count == 2 && grew[0].Path.EndsWith("Videos") && grew[0].Grew == 4 * GB && grew[1].Path.EndsWith("New"), "what grew: named by the deepest folder that explains it", string.Join(" | ", grew.Select(g => g.Path + " " + g.Grew)));

            Check(DiskApps.Norm("Discord (x64) 1.0.9") == "discord" && DiskApps.Norm("7-Zip 24.08 (x64)") == "7zip", "apps: names compared without versions");
            var app = new DiskApp { Name = "Blender Foundation Blender", InstallDir = Path.Combine(disk, "Apps", "Blender") };
            var game = new DiskApp { Name = "Stardew Valley", InstallDir = Path.Combine(disk, "Apps", "SV"), Game = true, Estimate = 77 };
            var apps = new List<DiskApp> { app, game };
            string roaming = Path.Combine(disk, "Roaming");
            DiskApps.MatchData(apps, new[] { Path.Combine(roaming, "StardewValley"), Path.Combine(roaming, "Blender Foundation", "Blender"), Path.Combine(roaming, "Data"), Path.Combine(roaming, "Stardew") });
            Check(game.DataDirs.Count == 1 && app.DataDirs.Count == 1 && app.DataDirs[0].EndsWith("Blender"), "apps: saves and data matched on exact names only", string.Join(",", app.DataDirs) + " / " + string.Join(",", game.DataDirs));
            var size = DiskApps.Size(game, new Dictionary<string, long> { { game.DataDirs[0], 5 } });
            Check(size.program == 77 && size.data == 5 && !size.measured, "apps: the estimate stands in until the folder is measured");
            var client = new DiskApp { Name = "Steam", InstallDir = Path.Combine(disk, "Steam") };
            var inside = new DiskApp { Name = "Hades", InstallDir = Path.Combine(client.InstallDir, "steamapps", "common", "Hades"), Game = true };
            var inSteam = DiskApps.Size(client, new Dictionary<string, long> { { client.InstallDir, 100 }, { inside.InstallDir, 60 } }, DiskApps.Claimed(new[] { client, inside }));
            Check(inSteam.program == 40, "apps: a game inside Steam isn't counted twice", inSteam.program.ToString());
            var steam = DiskApps.SteamApp("\"AppState\" { \"appid\" \"413150\" \"name\" \"Stardew Valley\" \"installdir\" \"Stardew Valley\" \"SizeOnDisk\" \"123\" }", disk);
            Check(steam != null && steam.SteamId == "413150" && steam.Estimate == 123 && steam.Game && steam.InstallDir.EndsWith("Stardew Valley"), "apps: a Steam manifest is read");

            string cache = Path.Combine(dir, "cache"), busy = Path.Combine(dir, "browser"), keep = Path.Combine(cache, "keep-me.bin");
            string old = Path.Combine(cache, "sub", "old.bin"), fresh = Path.Combine(cache, "fresh.bin"), held = Path.Combine(cache, "held.bin");
            foreach (var f in new[] { old, fresh, held, keep, Path.Combine(busy, "x.bin") }) Sized(f, 1000);
            foreach (var f in new[] { old, held, keep, Path.Combine(busy, "x.bin") }) Aged(f, 3);
            var specs = new List<CleanSpec>
            {
                new CleanSpec { Key = "temp", Title = "Temporary files", Places = { (cache, null, null) } },
                new CleanSpec { Key = "browser", Title = "Browser caches", Places = { (busy, "chrome", "Chrome") } },
            };
            var st = new Settings { NeverTouch = { "keep-*" } };
            var kinds = DiskClean.Look(st, DateTime.UtcNow, specs: specs, running: p => p == "chrome");
            var listed = kinds[0].Files.Select(f => Path.GetFileName(f.Path)).OrderBy(n => n).ToList();
            // Linux keeps no creation time to set, so there the age checks can only use the write time
            bool ages = File.GetCreationTimeUtc(old) < DateTime.UtcNow.AddDays(-2);
            if (ages) Check(listed.SequenceEqual(new[] { "held.bin", "old.bin" }), "clean: only day-old files, never his Never list", string.Join(",", listed));
            else Skipped("clean: only day-old files, never his Never list", "this system can't age a file");
            Check(kinds[1].Files.Count == 0 && kinds[1].Blocked.SequenceEqual(new[] { "Chrome" }), "clean: an open browser's cache is left");

            var later = DateTime.UtcNow.AddDays(10);
            var sent = new List<string>();
            var all = new[] { old, held, keep, Path.Combine(cache, "gone.bin") }.Select(f => new CleanFile { Path = f, Size = 1000 }).ToList();
            DiskClean.Done done;
            using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
                done = DiskClean.Recycle(st, all, later, paths => { sent.AddRange(paths); foreach (var p in paths) File.Delete(p); });
            Check(sent.Count == 1 && sent[0].EndsWith("old.bin") && done.Gone == 1 && done.Freed == 1000 && done.InUse == 1, "clean: only what is still there, his to lose and not open goes to the bin", string.Join(",", sent) + " inUse " + done.InUse);
            Check(File.Exists(keep) && File.Exists(held), "clean: the rest stays");

            var kindsBig = new List<CleanKind> { new CleanKind { Title = "Temporary files", Files = { new CleanFile { Size = Tidy.WorthTelling } } }, new CleanKind { Title = "Crash reports" } };
            var words = Tidy.Words(kindsBig);
            Check(words != null && words.Value.title.StartsWith("Weekly tidy:") && words.Value.sub.StartsWith("temporary files") && Tidy.Words(new List<CleanKind>()) == null, "tidy: names what could go, quiet when there's little");
            var now = DateTime.UtcNow;
            bool due = Tidy.Due(now); Tidy.Looked(now);
            Check(due && !Tidy.Due(now.AddDays(6)) && Tidy.Due(now.AddDays(8)), "tidy: once a week");
            var s2 = new Settings { FilesRoot = dir, WeeklyTidy = true };
            string ini = Path.Combine(dir, "s.ini"); s2.Save(ini);
            Check(!new Settings().WeeklyTidy && Settings.Load(ini).WeeklyTidy, "tidy: off until turned on, and the switch is kept");

            var line = MainWindow.Line(disk, "Local disk (C:)", 10000000, 4000000, back);
            Check(line.Space.Contains("used") && line.Space.Contains("free") && (line.First + line.Second).Contains("Games") && line.Used > 0.59 && line.Used < 0.61, "stats: a drive's tile says used, free, total and what it's spent on", line.First);
            var rows = new List<RowItem>();
            back.Free = back.Total - back.Tree.Size - 5000;
            MainWindow.WhereRows(rows, back, null);
            Check(rows.Any(x => x.Title == "Couldn't read") && rows.Any(x => x.Title == "What grew"), "drive page: where it went, with what couldn't be read");
            var blocks = SpaceMap.Squares(new long[] { 6, 6, 4, 3, 2, 2, 1 }, new RectangleF(0, 0, 600, 400));
            Check(Math.Abs(blocks.Sum(b => b.Width * b.Height) - 240000) < 50 && blocks.All(b => b.X >= -.5f && b.Y >= -.5f && b.Right <= 600.5f && b.Bottom <= 400.5f), "space map: the blocks fill the box and stay inside it");

            // the weekly and monthly figures use the calendar, as the chart does
            var local = DateTime.Now.Date;
            var monday = local.AddDays(-(((int)local.DayOfWeek + 6) % 7));
            var recs = new List<MoveRecord>
            {
                new MoveRecord { State = MoveState.Done, When = DateTime.UtcNow, Kind = Kind.Images },
                new MoveRecord { State = MoveState.Done, When = monday.AddHours(-1).ToUniversalTime(), Kind = Kind.Images },
            };
            var sd = MainWindow.MakeStats(recs, new Settings { FilesRoot = dir });
            Check(sd.Week == 1 && sd.Weeks[0].value == 1 && sd.Month == (monday.AddHours(-1).Month == local.Month ? 2 : 1), "stats: this week is the chart's week, this month the calendar month", sd.Week + " / " + sd.Month);
        }
        finally { Paths.DataDir = was; }
    }
}
