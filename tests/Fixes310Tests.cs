using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using Refill;

// 3.1.0: the bugs from the hunt that could lose or misplace a file. Made-up files in temp folders only
static partial class Test
{
    static void Fixes310Files()
    {
        string here = Path.Combine(root, "fix310"), bin = Path.Combine(here, "bin"), to = Path.Combine(here, "to");
        Directory.CreateDirectory(bin); Directory.CreateDirectory(to);
        var e = NewEngine(out var st, "data-fix310");
        clock = DateTime.UtcNow.AddHours(1);
        e.Now = () => clock;
        var ops = new FileOps(e)
        {
            Recycler = p => { string t = Path.Combine(bin, Guid.NewGuid().ToString("N")); if (Directory.Exists(p)) Directory.Move(p, t); else File.Move(p, t); return true; },
        };

        // a copied folder: Undo only while it is exactly what landed
        string pack = Path.Combine(here, "from", "Pack");
        Put(pack, "a.txt", "one"); Put(Path.Combine(pack, "sub"), "b.txt", "two");
        var copy = ops.Copy(new[] { pack }, to);
        string landed = copy.Paths[0];
        Put(Path.Combine(landed, "sub"), "mine.txt", "new work");
        var u = ops.Undo(copy.Batch);
        Check(!u.Ok && File.Exists(Path.Combine(landed, "sub", "mine.txt")), "Undo leaves a copied folder that got a new file", string.Join(";", u.Errors));
        File.Delete(Path.Combine(landed, "sub", "mine.txt"));
        File.WriteAllText(Path.Combine(landed, "a.txt"), "edited");
        u = ops.Undo(copy.Batch);
        Check(!u.Ok && Directory.Exists(landed), "...or had a file edited", string.Join(";", u.Errors));

        // a freshly unpacked zip, whose files carry old and odd dates
        string zip = Path.Combine(here, "zip");
        File.SetLastWriteTimeUtc(Put(zip, "old.txt"), new DateTime(1980, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(Put(Path.Combine(zip, "in"), "odd.txt"), DateTime.UtcNow.AddYears(20));
        var made = ops.Created(new[] { zip });
        u = ops.Undo(made.Batch);
        Check(u.Ok && !Directory.Exists(zip), "Undo still takes back an untouched unpacked folder", string.Join(";", u.Errors));
        string zip2 = Path.Combine(here, "zip2");
        Put(zip2, "x.txt");
        made = ops.Created(new[] { zip2 });
        Put(zip2, "added.txt");
        u = ops.Undo(made.Batch);
        Check(!u.Ok && File.Exists(Path.Combine(zip2, "added.txt")), "an unpacked folder with a file added stays");

        // a folder that can't all be read, and a junction
        string shut = Path.Combine(dl, "shut"), locked = Path.Combine(shut, "locked"), linked = Path.Combine(here, "linked");
        Put(shut, "ok.txt"); Directory.CreateDirectory(locked); Put(linked, "big.bin", new string('x', 5000));
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = Directory.GetAccessControl(locked); acl.AddAccessRule(deny); Directory.SetAccessControl(locked, acl);
        try
        {
            var d = e.Evaluate(shut, Mode.Auto);
            Check(d.Verdict == Verdict.Leave && d.Why.Contains("can't be read"), "a folder with a locked part is not moved by itself", d.ToString());
            Check(!Native.FitsRecycleBin(shut, out bool unread) && unread, "...and isn't said to fit in the Recycle Bin");
            Check(!new BinRoom().Fits(shut) || Native.RecycleBinRoom(shut) == long.MaxValue, "...nor in what is left of it");
            Check(FileOps.Inside(shut) == "", "...and Undo can't tell what is in it");
        }
        finally { acl.RemoveAccessRule(deny); Directory.SetAccessControl(locked, acl); }
        string hop = Path.Combine(shut, "hop");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + hop + "\" \"" + linked + "\"") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit(10000);
        Check(Directory.Exists(hop) && FileOps.WholeSize(shut) == 1, "a junction isn't followed", FileOps.WholeSize(shut).ToString());
        Directory.Delete(hop);

        // undone, then edited again: it stays
        string note = Put(dl, "note310.txt", "start");
        var dec = Ev(e, note);
        var m = e.Sort(note, dec);
        Check(m != null, "sorted to start with", dec.ToString());
        File.AppendAllText(m.To, " edited");
        Check(e.Undo(m.Id) == null && File.Exists(note), "an edited file can be undone");
        File.AppendAllText(note, " and again");
        var v = Ev(e, note);
        Check(v.Verdict == Verdict.Leave && v.Why == "you undid this before", "...and isn't moved again after more edits", v.ToString());
        File.WriteAllText(note, "another file with that name, also longer");
        File.SetCreationTimeUtc(note, DateTime.UtcNow.AddMinutes(30));
        v = Ev(e, note);
        Check(v.Why != "you undid this before", "a new file with its name is not held back", v.ToString());

        // redo of a capitals-only rename, and of a swap
        string ren = Path.Combine(here, "ren");
        string photo = Put(ren, "photo.jpg", "p");
        var r = ops.Rename(photo, "Photo.jpg");
        ops.Undo(r.Batch);
        var again = ops.Redo();
        Check(again.Ok && Directory.GetFiles(ren).Select(Path.GetFileName).Single() == "Photo.jpg", "redo gives the capitals back, with no number", string.Join(";", again.Errors));
        string swap = Path.Combine(here, "swap");
        string one = Put(swap, "1.txt", "first"), two = Put(swap, "2.txt", "second");
        r = Organise.Rename(ops, new[] { new PlanStep { From = one, Folder = swap, Name = "2.txt" }, new PlanStep { From = two, Folder = swap, Name = "1.txt" } });
        ops.Undo(r.Batch);
        again = ops.Redo();
        Check(again.Ok && File.ReadAllText(one) == "second" && File.ReadAllText(two) == "first" && Directory.GetFiles(swap).Length == 2, "redo of a swap leaves no temporary name", string.Join(";", again.Errors));

        // a leftover half copy keeps its name taken
        Directory.CreateDirectory(Path.Combine(here, "free", "Pack" + Mover.PartialSuffix));
        Check(Path.GetFileName(Mover.FreeName(Path.Combine(here, "free"), "Pack", true)) == "Pack (2)", "a half-made folder's name isn't used again");

        // online-only files are left out of Flatten and Sort by class
        string cloud = Path.Combine(here, "cloud");
        string there = Put(cloud, "here.txt"), away = Put(cloud, "away.txt");
        File.SetAttributes(away, FileAttributes.Offline);
        Check(Organise.Files(cloud).SequenceEqual(new[] { there }), "an online-only file isn't reorganised");
        File.SetAttributes(away, FileAttributes.Normal);

        // cancel: a half file that is held keeps its .aria2
        string half = Put(here, "half.bin", "h"), ctl = Put(here, "half.bin.aria2", "c");
        using (new FileStream(half, FileMode.Open, FileAccess.Read, FileShare.None)) Downloads.DeleteHalf(half);
        Check(File.Exists(half) && File.Exists(ctl), "a locked half file keeps its .aria2, so it never looks finished");
        Downloads.DeleteHalf(half);
        Check(!File.Exists(half) && !File.Exists(ctl), "a free one goes, with its .aria2");

        // unpack's working folder with a read-only file
        string tmp = Path.Combine(here, Unpack.TempPrefix + "test");
        File.SetAttributes(Put(Path.Combine(tmp, "d"), "ro.txt"), FileAttributes.ReadOnly);
        Unpack.RemoveTemp(tmp);
        Check(!Directory.Exists(tmp), "a read-only file doesn't keep the unpack folder");

        // an osu! render: a video that was there before is not this one
        string outDir = Path.Combine(here, "osu"), other = Path.Combine(here, "danser");
        File.SetLastWriteTimeUtc(Put(outDir, "play.mp4"), DateTime.UtcNow.AddDays(-1));
        Check(OsuEngine.FindRenderedMp4(outDir, other, "play", DateTime.UtcNow.AddSeconds(-5)) == null, "an old video isn't taken for the render");
        string fresh = Put(other, "play.mp4");
        Check(OsuEngine.FindRenderedMp4(outDir, other, "play", DateTime.UtcNow.AddSeconds(-5)) == fresh, "the new one is found where danser put it");
    }
}
