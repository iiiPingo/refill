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
}
