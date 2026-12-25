using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Refill;

// One check for each bug the code audit reproduced, so none of them comes back. Made-up files only.
static partial class Test
{
    static string Text(string p) => File.Exists(p) ? File.ReadAllText(p) : null;

    // a FileOps whose Recycle Bin is a folder
    static FileOps BinOps(Engine e, string bin, Dictionary<string, string> binned)
    {
        Directory.CreateDirectory(bin);
        return new FileOps(e)
        {
            Recycler = p => { string to = Path.Combine(bin, Guid.NewGuid().ToString("N")); if (Directory.Exists(p)) Directory.Move(p, to); else File.Move(p, to); binned[p] = to; return true; },
            Restorer = (p, size) => { if (!binned.TryGetValue(p, out var from)) return false; if (Directory.Exists(from)) Directory.Move(from, p); else File.Move(from, p); return binned.Remove(p); },
        };
    }

    static void AuditFileTests()
    {
        string dir = Path.Combine(root, "audit-files");
        var e = NewEngine(out var st, "audit-files-data");
        var binned = new Dictionary<string, string>();
        var ops = BinOps(e, Path.Combine(dir, "bin"), binned);

        // several files that each fit the Recycle Bin, but not together
        string a = Put(dir, "a.bin", new string('a', 40)), b = Put(dir, "b.bin", new string('b', 40)), c = Put(dir, "c.bin", new string('c', 40));
        var room = DeleteFiles.RoomForTest;
        try
        {
            DeleteFiles.RoomForTest = drive => 100;
            var r = ops.Recycle(new[] { a, b, c });
            Check(r.Paths.Count == 2 && r.Errors.Count == 1 && File.Exists(c) && !File.Exists(a), "delete: what no longer fits the bin beside the others stays", string.Join("; ", r.Errors));
        }
        finally { DeleteFiles.RoomForTest = room; }

        // an undo that couldn't work (its name was taken) can be tried again
        string one = Put(dir, "one.txt", "mine");
        string batch = ops.Recycle(new[] { one }).Batch;
        Put(dir, "one.txt", "new");
        var blocked = ops.Undo(batch);
        bool away = ops.LastBatch() != batch;
        File.Delete(one);
        Check(!blocked.Ok && away && ops.LastBatch() == batch && ops.Undo(batch).Ok && Text(one) == "mine", "undo a delete: again once the name is free");
        string sub = Path.Combine(dir, "folder"); Put(sub, "in.txt", "in");
        batch = ops.Recycle(new[] { sub }).Batch;
        Check(!Directory.Exists(sub) && ops.Undo(batch).Ok && Text(Path.Combine(sub, "in.txt")) == "in", "undo a delete: a folder comes back");

        // Clean up looks once more before it sends anything
        string kept = Put(dir, "kept.txt", "same"), copy = Put(dir, "copy.txt", "same");
        var sg = new Suggestion { Path = copy, Kept = kept, Category = Cleanup.Duplicates, Size = 4 };
        bool fine = Cleanup.Changed(sg) == null;
        File.WriteAllText(kept, "diff");
        bool differs = Cleanup.Changed(sg) != null;
        File.Delete(kept);
        Check(fine && differs && Cleanup.Changed(sg) != null, "clean up: a duplicate stays when its other copy is gone or different");

        // a folder from search or the Shelf to another drive, and back
        var hist = new History(Path.Combine(dir, "history.log"));
        string tree = Path.Combine(dir, "tree"), to = Path.Combine(dir, "to");
        Put(tree, "top.txt", "top"); Put(Path.Combine(tree, "deep"), "low.txt", "low");
        Directory.CreateDirectory(to);
        Mover.ForceCopy = true;
        try
        {
            var r = FindActions.Move(hist, new[] { tree }, to);
            Check(r.Ok && Text(Path.Combine(to, "tree", "deep", "low.txt")) == "low" && !Directory.Exists(tree), "search: a folder moves to another drive", string.Join("; ", r.Errors));
            Check(FileByHand.Undo(hist, r.Batch).Ok && Text(Path.Combine(tree, "deep", "low.txt")) == "low" && Text(Path.Combine(tree, "top.txt")) == "top", "search: and Undo brings all of it back");
        }
        finally { Mover.ForceCopy = false; }
        var copied = FindActions.CopyTo(hist, new[] { tree }, to);
        Check(copied.Ok && Text(Path.Combine(to, "tree", "top.txt")) == "top" && File.Exists(Path.Combine(tree, "top.txt")) && hist.Everything.Any(m => m.Op == "copy" && m.Batch == copied.Batch), "search: a copy is in History too");

        // never-touch names inside a folder count
        st.NeverTouch.Add("*.keepme");
        string held = Path.Combine(dir, "held"); Put(held, "x.keepme"); Put(held, "y.txt");
        Check(!ops.Move(new[] { held }, to).Ok && Directory.Exists(held), "move: a folder with a never-touch file in it stays");
        st.Types[Kind.Folders].On = true;
        string dlHeld = Path.Combine(dl, "held folder"); Put(dlHeld, "x.keepme");
        Check(e.Evaluate(dlHeld, Mode.Explicit).Verdict == Verdict.Leave, "sort: and so does a new one");
        Directory.Delete(dlHeld, true);

        // the disk was full: found out before the copy, not after it, and tried again later and later
        string big = Put(dir, "big.mp4", new string('v', 5000));
        Mover.ForceCopy = true;
        try
        {
            e.FreeBytes = d => 1000;
            var rec = e.Sort(big, new Decision { Verdict = Verdict.Move, Kind = Kind.Videos, Why = "video" });
            Check(rec != null && rec.State == MoveState.Failed && rec.Error.Contains("disk space") && File.Exists(big) && !File.Exists(rec.To), "sort: a full drive is noticed before anything is copied");
        }
        finally { Mover.ForceCopy = false; e.FreeBytes = Native.FreeBytes; }
        var t0 = DateTime.UtcNow;
        var f1 = Watcher.FailedSort.After(null, "s", t0); var f2 = Watcher.FailedSort.After(f1, "s", t0); var f9 = f2;
        for (int i = 0; i < 20; i++) f9 = Watcher.FailedSort.After(f9, "s", t0);
        Check(f1.Next == t0.AddMinutes(2) && f2.Next == t0.AddMinutes(4) && f9.Next == t0.AddHours(6) && Watcher.FailedSort.After(f9, "changed", t0).Tries == 1, "sort: a failed one waits longer each time");

        // the end of history.log cut off by a power cut
        string log = Path.Combine(dir, "torn.log");
        var torn = new History(log);
        var first = torn.Plan("", Kind.Other, "/x/1", "/y/1", 1, "", ""); torn.Done(first.Id);
        File.AppendAllText(log, "P\thalf\tof a li");
        var again = new History(log);
        var next = again.Plan("", Kind.Other, "/x/2", "/y/2", 1, "", "");
        Check(next != null && new History(log).Get(next.Id) != null && new History(log).Get(first.Id)?.State == MoveState.Done, "history: a torn last line doesn't swallow the next move");

        // Minibar's Undo skips a move whose file is gone
        var last = StatusFile.LastMove(new[]
        {
            new MoveRecord { Id = "there", To = big, Size = 5000, When = t0.AddMinutes(-5), State = MoveState.Done },
            new MoveRecord { Id = "gone", To = Path.Combine(dir, "nothing"), When = t0, State = MoveState.Done },
        });
        Check(last?.Id == "there", "undo from Minibar: the newest file that's still there");

        // the hidden folder of an unpack that a crash cut short
        string left = Path.Combine(dir, Unpack.TempPrefix + "dead0001"), busy = Path.Combine(dir, Unpack.TempPrefix + "busy0001"), his = Path.Combine(dir, "his folder");
        Put(left, "half"); Put(busy, "half"); Put(his, "x");
        UnpackLeft.Begin(left)?.Dispose();   // the process died: nobody holds it
        UnpackLeft.Begin(his)?.Dispose();    // a name that isn't Refill's own is never touched
        using (UnpackLeft.Begin(busy)) UnpackLeft.Sweep();
        Check(!Directory.Exists(left) && Directory.Exists(busy) && Directory.Exists(his), "unpack: a start clears what a crash left, never one at work");
    }

    static void AuditSettingsTests()
    {
        string dir = Path.Combine(root, "audit-settings"), file = Path.Combine(dir, "settings.ini");
        Directory.CreateDirectory(dir);
        new Settings { FilesRoot = "/files", WaitMinutes = 2 }.Save(file);
        var window = Settings.Load(file);
        var watcher = Settings.Load(file);
        watcher.Rules.Add(new Rule { BySite = true, Pattern = "example.com", Kind = Kind.Archives }); watcher.DlRecent = "/spot"; watcher.On = false;
        watcher.Save(file);
        window.WaitMinutes = 7; window.NeverTouch.Add("*.keep");
        window.Save(file);
        var now = Settings.Load(file);
        Check(now.WaitMinutes == 7 && now.NeverTouch.Contains("*.keep") && now.Rules.Count == 1 && now.DlRecent == "/spot" && !now.On, "settings: two open copies keep each other's changes");
        window.WaitMinutes = 9; window.Save(file);
        now = Settings.Load(file);
        Check(now.WaitMinutes == 9 && now.Rules.Count == 1, "settings: and again at the next save");
        window.NeverTouch.Clear(); window.Save(file);
        Check(Settings.Load(file).NeverTouch.Count == 0, "settings: an emptied list stays empty");
        string ini = File.ReadAllText(file);
        File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(ini, "debridkey=[^\r\n]*", "debridkey=dpapi:AAAA"));
        var locked = Settings.Load(file); locked.WaitMinutes = 3; locked.Save(file);
        Check(File.ReadAllText(file).Contains("debridkey=dpapi:AAAA"), "settings: a key this account can't open is kept, not wiped");

        // back up: the old zip is only replaced by a whole new one; a backup picked long ago doesn't replace newer settings
        string was = Paths.DataDir, zip = Path.Combine(dir, "backup.zip");
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            new Settings { FilesRoot = "/first" }.Save();
            bool saved = Backup.Save(zip) == null && Backup.Save(zip) == null && !File.Exists(zip + ".tmp");
            using (var hold = new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
                if (Environment.OSVersion.Platform == PlatformID.Win32NT) Backup.Save(zip);
            Check(saved && Backup.Prepare(zip) == null && Backup.Waiting, "back up: a failed one leaves the last zip whole");
            Check(!Backup.ClearTheWay(() => true, 200) && Backup.ClearTheWay(() => false), "restore: waits for the other half to close");
            var changed = Settings.Load(); changed.FilesRoot = "/newer"; changed.Save();
            File.SetLastWriteTimeUtc(Paths.SettingsFile, DateTime.UtcNow.AddHours(5));
            Check(!Backup.ApplyPending() && !Backup.Waiting && Settings.Load().FilesRoot == "/newer", "restore: never over settings changed long after");
            Backup.Prepare(zip);
            File.SetLastWriteTimeUtc(Paths.SettingsFile, DateTime.UtcNow);
            Check(Backup.ApplyPending() && Settings.Load().FilesRoot == "/first", "restore: goes in at the next start of either half");
        }
        finally { Paths.DataDir = was; }
    }

    static void AuditDownloadTests()
    {
        string r = Path.Combine(root, "audit-dl"), was = Paths.DataDir;
        Directory.CreateDirectory(r);
        try
        {
            Paths.DataDir = Path.Combine(r, "data"); Directory.CreateDirectory(Paths.DataDir);

            // the connection: time offline uses up no try, and there are over two hours of tries with it
            var it = new DlItem { Url = "https://example.com/a.zip", Kind = "file", State = "error", Gid = "x" };
            for (int i = 0; i < 50; i++) if (!Downloads.TryLater(it, "19", "", true)) break;
            Check(it.State == "paused" && it.Tries == 0 && it.StartAt > DateTime.UtcNow, "retry: offline, it waits as long as it takes");
            int tries = 0; double wait = 0;
            while (tries < 100 && Downloads.TryLater(it, "2", "")) { tries++; wait += (it.StartAt - DateTime.UtcNow).TotalMinutes; }
            Check(tries == Downloads.RetryWaits.Length && wait > 120, "retry: online, over two hours of tries", tries + " in " + (int)wait + " min");
            Check(Downloads.TryLater(new DlItem { Kind = "torrent", State = "error" }, "2", "") && !Downloads.TryLater(new DlItem { Kind = "file", State = "error" }, "3", ""), "retry: torrents too, a missing file never");
            Check(Awake.Wanted(new List<DlItem> { new DlItem { State = "paused", Tries = 2, StartAt = DateTime.UtcNow.AddMinutes(2) } }) && !Awake.Wanted(new List<DlItem> { new DlItem { State = "paused" } }), "retry: the PC stays awake for it");

            // a finished source file that starts like a web page is his file, a pdf that does isn't
            string vue = Put(r, "App.vue", "<html><body>"), odd = Put(r, "page.cshtml", "<!DOCTYPE html>"), pdf = Put(r, "report.pdf", "<!DOCTYPE html>");
            Check(!Downloads.IsWebPageInstead(vue) && !Downloads.IsWebPageInstead(odd) && Downloads.IsWebPageInstead(pdf), "a page instead of the file: only where that can't be right");

            // "when done": something new in the last minute puts it off, and it comes due again after it
            WhenDone.ResetForTest(); WhenDone.Set("nothing");
            WhenDone.Again("sleep");
            var busy = new List<DlItem> { new DlItem { State = "active" } }; var ended = new List<DlItem> { new DlItem { State = "done", Finished = DateTime.UtcNow } };
            Check(WhenDone.Due(busy) == null && WhenDone.Due(ended) == "sleep" && WhenDone.Get() == "nothing", "when done: a late download is waited for, then it happens once");

            // TorBox answers with another torrent than the one asked for
            var other = DebridClient.ParseTorBoxTorrentInfo("{\"success\":true,\"data\":[{\"id\":7,\"name\":\"other\",\"download_present\":true,\"files\":[]}]}", 42);
            Check(!other.IsOk, "TorBox: never another torrent's files");

            // torrent copies nothing needs any more
            string old = Put(TorrentGet.Folder, "old.torrent"), kept = Put(TorrentGet.Folder, "kept.torrent"), fresh = Put(TorrentGet.Folder, "fresh.torrent");
            foreach (var f in new[] { old, kept }) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-3));
            TorrentGet.Sweep(null, DateTime.UtcNow);
            bool untouched = File.Exists(old);
            TorrentGet.Sweep(new List<DlItem> { new DlItem { Id = "1", Url = kept } }, DateTime.UtcNow);
            Check(untouched && !File.Exists(old) && File.Exists(kept) && File.Exists(fresh), "torrents: old copies go, one in the list stays");

            Check(QuickDl.MaybeOnce("https://h.example/f.zip?token=abc") && !QuickDl.MaybeOnce("https://h.example/f.zip?v=2"), "one-time links aren't asked for twice");
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                DlStore.Update(l => { l.Add(new DlItem { Id = "v", Kind = "video", State = "active", Url = "x" }); return true; });
                using (File.Open(DlStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.None)) Check(DlStore.LoadOrNull() == null, "downloads list: can't be read isn't the same as empty");
                DlStore.Update(l => { l.Clear(); return true; });
            }
            AuditAria(r);
        }
        finally { Paths.DataDir = was; }
    }

    // needs aria2c on this machine; nothing goes online (every download is added paused, at an address on this PC nobody answers)
    static void AuditAria(string r)
    {
        string aria = File.Exists("/usr/bin/aria2c") ? "/usr/bin/aria2c" : Environment.GetEnvironmentVariable("REFILL_TEST_ARIA2");
        if (string.IsNullOrEmpty(aria) || !File.Exists(aria)) { Skipped("audit: long queues", "aria2 isn't on this machine"); return; }
        Environment.SetEnvironmentVariable("REFILL_ARIA2", aria);
        var st = new Settings { DlFolder = Path.Combine(r, "got"), FilesRoot = Path.Combine(r, "Files") };
        int page = Downloads.Page; var stray = Downloads.StrayTime;
        try
        {
            Downloads.Page = 4;
            string url = "http://127.0.0.1:9/";
            for (int i = 0; i < 14; i++) Downloads.Add(st, new DlRequest { Url = url + "f" + i + ".zip", Paused = true });
            var list = Downloads.Refresh(st, true, out _, out string problem);
            Check(list.Count == 14 && list.All(x => x.State == "paused" && x.Gid.Length > 0), "queue: longer than one answer of aria2, none is called lost", problem + " " + string.Join(",", list.Select(x => x.State).Distinct()));

            // pause all and resume all: videos, osu! jobs and one between two tries
            DlStore.Update(l =>
            {
                l.RemoveAll(x => x.Name != "f0.zip" && x.Name != "f1.zip");
                l.Add(new DlItem { Id = "vid", Kind = "video", State = "active", Url = "x" });
                l.Add(new DlItem { Id = "osu", Kind = "osu", State = "waiting", Url = "x" });
                l.Add(new DlItem { Id = "again", Kind = "file", State = "paused", Tries = 2, Url = url + "again.zip", Name = "again.zip", Dir = st.DlFolder, StartAt = DateTime.UtcNow.AddMinutes(5) });
                return true;
            });
            Downloads.PauseAll();
            var paused = DlStore.Load();
            Downloads.ResumeAll(st);
            var on = DlStore.Load();
            Check(paused.All(x => x.State == "paused"), "pause all: videos and osu! too", string.Join(",", paused.Select(x => x.Kind + " " + x.State)));
            Check(on.All(x => x.State == "waiting") && on.First(x => x.Id == "again").Gid.Length > 0, "resume all: also one that was between two tries", string.Join(",", on.Select(x => x.Kind + " " + x.State)));

            // the 12 whose rows are gone: nothing downloads unseen
            Downloads.StrayTime = TimeSpan.Zero;
            Downloads.Refresh(st, true, out _, out _); System.Threading.Thread.Sleep(30); Downloads.Refresh(st, true, out _, out _); System.Threading.Thread.Sleep(300);
            int left = (Aria2.Call("aria2.tellWaiting", 0, 100, new[] { "gid" }) as List<object>)?.Count ?? -1;
            Check(left >= 0 && left <= 3, "queue: a download without a row is stopped", left.ToString());

            // killed right after one was added (a crash, a power cut)
            DlStore.Update(l => { l.Clear(); return true; });
            var late = Downloads.Add(st, new DlRequest { Url = url + "late.zip", Paused = true });
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("aria2c")) using (p) try { if (File.ReadAllText(Aria2.RpcFile).Trim().EndsWith(" " + p.Id)) { p.Kill(); p.WaitForExit(5000); } } catch (Exception) { }
            DlStore.Update(l => { l[0].State = "waiting"; return true; });
            Downloads.Refresh(st, true, out _, out _);
            var back = Item(late.Item.Id);
            Check(back != null && back.State != "error", "queue: one added just before a crash carries on", back?.State + " " + back?.Error);
        }
        finally { Downloads.Page = page; Downloads.StrayTime = stray; Aria2.Shutdown(); }
    }

    static void AuditConvertTests()
    {
        string r = Path.Combine(root, "audit-cv"); Directory.CreateDirectory(r);

        Check(Converter.GsOut(@"C:\x\100% done.pdf").Contains("100%% done.pdf") && Converter.GsPages(@"C:\x\50%off", "png").Contains("50%%off") && Converter.GsPages("d", "png").Contains("page-%03d.png"), "ghostscript: a % in a name isn't a page number");
        string mov = Converter.FfmpegArgs("mov", "mkv", null, null), ts = Converter.FfmpegArgs("ts", "mkv", null, null);
        Check(mov.Contains("-map 0:V?") && !mov.Contains("-map 0 ") && mov.Contains("-c:s srt") && !ts.Contains("srt"), "mkv: only the tracks that fit in it", mov);

        // CSV to JSON and back is the same file
        string csv = "id,phone,sci,price,year,zero,neg\r\n283746529384756293,+971501234567,1e5,1.10,2026,007,-4.5\r\n";
        string a = Put(r, "t.csv", csv), j = Path.Combine(r, "t.json"), b = Path.Combine(r, "back.csv");
        Converter.Data(a, j); Converter.Data(j, b);
        string js = File.ReadAllText(j);
        Check(File.ReadAllText(b) == csv, "tables: long numbers, phone numbers and prices survive JSON and back", File.ReadAllText(b));
        Check(js.Contains("2026") && !js.Contains("\"2026\"") && js.Contains("\"1.10\"") && js.Contains("-4.5"), "tables: a plain number is still a number", js);
        string big = Put(r, "big.json", "[{\"id\":283746529384756293,\"list\":[1.10,2]}]"), bigCsv = Path.Combine(r, "big.csv");
        Converter.Data(big, bigCsv);
        Check(File.ReadAllText(bigCsv).Contains("283746529384756293") && File.ReadAllText(bigCsv).Contains("1.10"), "tables: digits from JSON stay as written", File.ReadAllText(bigCsv));
        foreach (var cut in new[] { "[{\"a\":1},{\"a\":2", "[{\"a\":\"x}]", "[1]]" })
        {
            string err = null;
            try { Converter.Data(Put(r, "cut.json", cut), Path.Combine(r, "cut.csv")); } catch (ConvertError ex) { err = ex.Message; }
            Check(err != null && !File.Exists(Path.Combine(r, "cut.csv")), "tables: a JSON file cut short is refused", cut);
        }
        Check(MiniJson.Whole("{\"a\":\"\\\"}\"}"), "tables: a bracket inside a text isn't counted");

        Check(string.Join(" ", Converter.PageOrder(new[] { "page-1000.jpg", "page-002.jpg", "page-999.jpg", "page-1001.jpg" })) == "page-002.jpg page-999.jpg page-1000.jpg page-1001.jpg", "ocr: page 1000 after 999");

        // pictures into a PDF with a broken one: no half file
        string pdf = Path.Combine(r, "pics.pdf"); bool failed = false;
        try { PdfTools.Pictures(new[] { Png(r, "ok.png", 40, 30, false), Put(r, "broken.png", "not a picture") }, pdf); } catch (Exception) { failed = true; }
        Check(failed && !File.Exists(pdf), "pictures into a PDF: a broken picture leaves no half PDF");

        // an engine in use is left whole
        var pack = EnginePacks.All.First();
        string dir = Path.Combine(EnginePacks.Root, pack.Id);
        if (Environment.OSVersion.Platform == PlatformID.Win32NT && !Directory.Exists(dir))
        {
            string one = Put(dir, "a.dll"), two = Put(dir, "b.dll");
            using (File.Open(two, FileMode.Open, FileAccess.Read, FileShare.Read)) Check(!EnginePacks.Remove(pack) && File.Exists(one) && File.Exists(two), "engines: one in use isn't half deleted");
            Check(EnginePacks.Remove(pack) && !Directory.Exists(dir), "engines: and goes whole when it isn't");
        }
    }

    static void AuditSearchTests()
    {
        string r = Path.Combine(root, "audit-find"); Directory.CreateDirectory(r);
        var none = System.Threading.CancellationToken.None;
        var t0 = new DateTime(2026, 1, 1);
        FindItem F(int i, string ext = ".txt") { string p = Put(r, "f" + i + ext, "x"); return new FindItem { Path = p, Name = Path.GetFileName(p), Size = ext == ".png" ? 9000 : 10, Ticks = t0.AddDays(i).Ticks }; }
        string W(string path) => "word" + Path.GetFileNameWithoutExtension(path);

        // a full index: the newest files are in it, the oldest made room, and it settles
        var ix = new ContentIndex(Path.Combine(r, "a.idx")) { MaxChars = 100, Reader = (p, c) => W(p) };
        var thirty = Enumerable.Range(0, 30).Select(i => F(i)).ToList();
        ix.Update(thirty.Take(20).ToList(), false, null, none);
        ix.Update(thirty, false, null, none);
        bool newest = ix.Search(new[] { "wordf29" }, 5).Count == 1 && ix.Search(new[] { "wordf0" }, 5).Count == 0;
        Check(newest && ix.Update(thirty, false, null, none) == 0, "inside files: a full index takes the newest files and drops the oldest");

        // an unplugged drive
        var was = ContentIndex.DriveThere;
        try
        {
            var two = new ContentIndex(Path.Combine(r, "b.idx")) { Reader = (p, c) => W(p) };
            var few = thirty.Take(3).ToList();
            two.Update(few, false, null, none);
            ContentIndex.DriveThere = d => false; two.Update(new List<FindItem>(), false, null, none);
            int away = two.Count;
            ContentIndex.DriveThere = d => true; two.Update(new List<FindItem>(), false, null, none);
            Check(away == 3 && two.Count == 0, "inside files: an unplugged drive isn't forgotten, deleted files are", away + " " + two.Count);
        }
        finally { ContentIndex.DriveThere = was; }

        // locked for a moment, or Windows without a language to read with: tried again
        bool busy = true, blind = true;
        var three = new ContentIndex(Path.Combine(r, "c.idx"))
        {
            Reader = (p, c) =>
            {
                if (busy && p.EndsWith(".txt")) throw new SharingError();
                if (blind && p.EndsWith(".png")) throw new ConvertError("Windows has no OCR for your languages.");
                return W(p);
            }
        };
        var mix = new List<FindItem> { F(1), F(2, ".png") };
        three.Update(mix, true, null, none); int before = three.Count;
        busy = blind = false; three.Update(mix, true, null, none);
        Check(before == 0 && three.Count == 2, "inside files: one that was in use is read next time", before + " " + three.Count);

        // a folder that only "changed" doesn't start the whole tree again
        string dir = Path.Combine(r, "linked"), sub = Path.Combine(dir, "sub"); Put(sub, "one.png");
        var clock = DateTime.UtcNow;
        var lf = new LinkedFolder { Id = "L", Path = dir, Subfolders = true, Images = true };
        int raised = 0;
        var li = new LinkedIndex(() => new List<LinkedFolder> { lf }, a => a()) { Sync = true, UseWatchers = false, Now = () => clock, CanOpen = p => true };
        li.Refresh(); clock = clock.AddMinutes(1); li.Settle(); clock = clock.AddMinutes(1); li.Settle(); li.Changed += () => raised++;
        li.NoteChanged("L", sub); clock = clock.AddMinutes(1); li.Settle(); li.Settle();
        int quiet = raised;
        li.Note("L", sub); clock = clock.AddMinutes(1); li.Settle(); li.Settle();
        Check(quiet == 0 && raised > 0, "linked folders: a busy subfolder isn't read again and again", quiet + " " + raised);
    }

    sealed class SharingError : IOException { public SharingError() : base("in use") { HResult = unchecked((int)0x80070020); } }

    // needs a window
    static void AuditSearchBoxTests()
    {
        using (var l = new FindList(1f) { Width = 400, Height = 200 })
        {
            List<FindRow> Rows(params string[] names) => names.Select(n => new FindRow { Hit = new FindHit { Item = new FindItem { Path = n, Name = n } } }).ToList();
            l.Set(Rows("a", "b", "c")); l.Step(1);
            l.Set(Rows("new", "a", "b", "c"), true);
            string kept = l.Current.Path;
            l.Set(Rows("new", "a", "c"), true);
            string gone = l.Current.Path;
            l.Step(1); l.Set(Rows("x", "a"));
            Check(kept == "b" && gone == "new" && l.Current.Path == "x", "search: a fresher list keeps the row you are on", kept + " " + gone + " " + l.Current.Path);
        }
    }

    static void AuditOsuTests()
    {
        string r = Path.Combine(root, "audit-osu"); Directory.CreateDirectory(r);

        // a skin folder and a .osk of it
        string Skin(string at, string look)
        {
            Put(at, "skin.ini", "[General]\nName: " + look + "\nVersion: 2.5\n"); Png(at, "cursor.png", 20, 20, true); Png(at, "hitcircle.png", 64, 64, true);
            return at;
        }
        string Osk(string from, string to) { if (File.Exists(to)) File.Delete(to); System.IO.Compression.ZipFile.CreateFromDirectory(from, to); return to; }

        // the same .osk downloaded again, newer
        string cache = Path.Combine(r, "cache"), osk = Path.Combine(r, "Nice.osk");
        Osk(Skin(Path.Combine(r, "v1"), "one"), osk); File.SetLastWriteTimeUtc(osk, DateTime.UtcNow.AddHours(-1));
        OsuPaths.ImportOskSkin(osk, cache);
        Osk(Skin(Path.Combine(r, "v2"), "two"), osk); File.SetLastWriteTimeUtc(osk, DateTime.UtcNow.AddHours(1));
        OsuPaths.ImportOskSkin(osk, cache);
        string ini = Path.Combine(cache, "Nice", "skin.ini");
        bool fresh = File.ReadAllText(ini).Contains("two");
        File.AppendAllText(ini, "// kept");
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) File.SetLastWriteTimeUtc(osk, DateTime.UtcNow.AddMinutes(-5));   // no folder birthdays to set there
        OsuPaths.ImportOskSkin(osk, cache);
        Check(fresh && File.ReadAllText(ini).Contains("// kept"), "osu: a newer .osk replaces the unpacked copy, the same one doesn't", File.ReadAllText(ini));
        File.WriteAllText(osk, "broken"); File.SetLastWriteTimeUtc(osk, DateTime.UtcNow.AddHours(3));
        try { OsuPaths.ImportOskSkin(osk, cache); } catch (Exception) { }
        Check(File.Exists(ini), "osu: a broken .osk leaves the copy that works");

        // cancelled after the first of three
        var targets = new[] { "A", "B", "C" }.Select(n => Skin(Path.Combine(r, "skins", n), n)).ToList();
        var ask = new MixRequest { InPlace = true, Targets = targets };
        ask.Slots[MixPart.Cursor] = new MixSlot(Skin(Path.Combine(r, "donor"), "donor"), "donor");
        string mixData = Paths.DataDir; Paths.DataDir = Path.Combine(r, "data");
        try
        {
            using (var cts = new System.Threading.CancellationTokenSource())
            {
                MixStopped stopped = null;
                try { MixConvert.Run(ask, (m, part) => { if (m.StartsWith("2/3")) cts.Cancel(); }, cts.Token); } catch (MixStopped ex) { stopped = ex; }
                Check(stopped != null && stopped.Done.Count == 1 && stopped.Done[0].Backup != null, "skin mixer: Cancel knows which skins were already changed", stopped?.Done.Count + "");
            }
        }
        finally { Paths.DataDir = mixData; }
        Check(MixStopped.Say(0, 3, true).Contains("Nothing") && MixStopped.Say(1, 3, true).Contains("1 of 3"), "skin mixer: and says so", MixStopped.Say(1, 3, true));

        // a finished video isn't lost when its new copy can't take its place
        string video = Put(r, "v.mp4", "old"), copy = Put(r, "v_fast.mp4", "new");
        OsuEngine.SwapIn(copy, video);
        bool swapped = File.ReadAllText(video) == "new" && !File.Exists(copy);
        try { OsuEngine.SwapIn(copy, video); } catch (Exception) { }
        Check(swapped && File.ReadAllText(video) == "new", "osu: the finished video is there whatever happens");

        // the glass comes back after a driver restart, however many days Refill has been on
        var times = new List<DateTime>(); var at0 = DateTime.UtcNow; bool off = false;
        for (int i = 0; i < 10; i++) off |= GlassUi.TooMany(times, at0.AddHours(i));
        bool burst = GlassUi.TooMany(times, at0.AddHours(20)) | GlassUi.TooMany(times, at0.AddHours(20).AddSeconds(1)) | GlassUi.TooMany(times, at0.AddHours(20).AddSeconds(2));
        Check(!off && burst, "glass: a reset now and then is fine, three in a row isn't");
    }
}
