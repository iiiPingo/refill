using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Refill;

// Organising: what may be changed, keep-both and Undo, failures half way (cancel, full disk, crash), rules by size and age,
// course folders, flatten and rename. Everything happens in a sandbox with a stand-in Recycle Bin.
static partial class Test
{
    static void OrganiseTests()
    {
        string box = Path.Combine(root, "organise");
        string uni = Path.Combine(box, "Uni"), linked = Path.Combine(box, "Linked"), bin = Path.Combine(box, "bin");
        foreach (var d in new[] { box, linked, bin }) Directory.CreateDirectory(d);
        var st = new Settings { FilesRoot = Path.Combine(box, "Files"), WatchDownloads = false };
        st.Linked.Add(new LinkedFolder { Id = "uni001", Path = linked, Name = "My uni" });
        string journal = Path.Combine(box, "history.log");
        var e = new Engine(st, new History(journal), new Snapshot(Path.Combine(box, "snap.txt"))) { Protected = new List<string>() };
        var binned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        FileOps Ops(Engine engine) => new FileOps(engine)
        {
            Recycler = p => { string to = Path.Combine(bin, Guid.NewGuid().ToString("N")); if (Directory.Exists(p)) Directory.Move(p, to); else File.Move(p, to); binned[p] = to; return true; },
            Restorer = (p, size) => { if (!binned.TryGetValue(p, out var from)) return false; if (Directory.Exists(from)) Directory.Move(from, p); else File.Move(from, p); return true; },
            FreeBytes = p => -1,
        };
        var ops = Ops(e);
        string Make(string folder, string name, string text) { Directory.CreateDirectory(folder); string p = Path.Combine(folder, name); File.WriteAllText(p, text); return p; }
        string Read(string p) => File.Exists(p) ? File.ReadAllText(p) : null;

        // ---- a shown folder: Refill does nothing there until the switch is on; what he does himself works
        string note = Make(linked, "notes.txt", "mine");
        string outside = Make(box, "drop.txt", "from outside");
        var byHand = ops.Move(new[] { note }, Path.Combine(box, "other"));
        Check(byHand.Ok && ops.Undo(byHand.Batch).Ok && Read(note) == "mine", "organise: your own move out of a shown folder works, with Undo", string.Join("; ", byHand.Errors));
        Check(ops.RefillLeaves(note, out _) && !ops.Recycle(new[] { note }).Ok && Organise.Apply(ops, new[] { new PlanStep { From = note, Folder = Path.Combine(box, "other") } }).Paths.Count == 0 && Read(note) == "mine", "organise: Refill itself neither bins nor sorts there");
        var copyOut = ops.Copy(new[] { note }, Path.Combine(box, "out"));
        Check(copyOut.Ok && Read(copyOut.Paths[0]) == "mine" && Read(note) == "mine", "organise: copying out of it is allowed");
        st.OrganiseIds.Add("uni001");
        Check(ops.MayChange(note, out _) && !ops.MayChange(linked, out _), "organise: switch on allows its files, never the linked folder itself");

        // ---- name clash keeps both, and Undo puts everything back, also after a restart
        string there = Make(Path.Combine(box, "dest"), "notes.txt", "already there");
        var moved = ops.Move(new[] { note }, Path.Combine(box, "dest"));
        Check(moved.Ok && Path.GetFileName(moved.Paths[0]) == "notes (2).txt" && Read(there) == "already there" && !File.Exists(note), "organise: a clash keeps both");
        var again = Ops(new Engine(st, new History(journal), e.Snap) { Protected = new List<string>() });
        Check(again.LastBatch() == moved.Batch, "organise: the last change is known after a restart", again.LastBatch());
        var undone = again.Undo(moved.Batch);
        Check(undone.Ok && Read(note) == "mine" && Read(there) == "already there" && !File.Exists(moved.Paths[0]), "organise: Undo after a restart");

        var copied = ops.Copy(new[] { note }, linked);
        Check(copied.Ok && Read(copied.Paths[0]) == "mine" && Read(note) == "mine", "organise: a copy beside itself");
        Check(ops.Undo(copied.Batch).Ok && !File.Exists(copied.Paths[0]) && Read(note) == "mine", "organise: undoing a copy bins only the copy");
        var gone = ops.Recycle(new[] { note });
        Check(gone.Ok && !File.Exists(note), "organise: recycle");
        Check(ops.Undo(gone.Batch).Ok && Read(note) == "mine", "organise: undo brings it back");
        Check(e.Hist.All.All(m => m.Op.Length == 0), "organise: copies and deletes stay out of the move history");

        // ---- a copy to another drive: cancelled half way, disk full, crash
        string big = Path.Combine(linked, "big.bin");
        var bytes = new byte[5 << 20]; new Random(1).NextBytes(bytes); File.WriteAllBytes(big, bytes);
        Mover.ForceCopy = true;
        try
        {
            var stop = new OpControl { Portable = true };
            stop.AfterPiece = n => { if (n >= 2 << 20) stop.Cancel(); };
            string far = Path.Combine(box, "far");
            var r = ops.Move(new[] { big }, far, stop);
            Check(!r.Ok && File.ReadAllBytes(big).SequenceEqual(bytes) && !Directory.EnumerateFileSystemEntries(far).Any(), "organise: cancelled half way leaves the original and no half file");
            var full = new OpControl { Portable = true, AfterPiece = n => { if (n >= 2 << 20) throw new IOException("There is not enough space on the disk."); } };
            r = ops.Move(new[] { big }, far, full);
            Check(!r.Ok && File.ReadAllBytes(big).SequenceEqual(bytes) && !Directory.EnumerateFileSystemEntries(far).Any(), "organise: a full disk leaves the original and no half file", string.Join(";", r.Errors));
            var ok = new OpControl { Portable = true };
            r = ops.Move(new[] { big }, far, ok);
            Check(r.Ok && File.ReadAllBytes(r.Paths[0]).SequenceEqual(bytes) && !File.Exists(big) && ok.Done == bytes.Length, "organise: the piece-by-piece move arrives whole");
            Check(ops.Undo(r.Batch).Ok && File.ReadAllBytes(big).SequenceEqual(bytes), "organise: and undoes");
        }
        finally { Mover.ForceCopy = false; }
        string half = Path.Combine(box, "crash", "big.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(half));
        var planned = e.Hist.PlanOp("f-crash", "copy", big, half, bytes.Length);
        File.WriteAllBytes(half + Mover.PartialSuffix, new byte[10]);
        e.Hist.Recover();
        Check(e.Hist.Get(planned.Id).State == MoveState.Failed && !File.Exists(half + Mover.PartialSuffix) && File.Exists(big), "organise: a copy cut by a crash is cleared away, the original kept");

        // ---- a file another program holds (Windows only: elsewhere an open file can still move)
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            string held = Make(linked, "held.txt", "open");
            using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var r = ops.Move(new[] { held }, Path.Combine(box, "dest"));
                Check(!r.Ok && File.Exists(held) && !File.Exists(Path.Combine(box, "dest", "held.txt")), "organise: a file in use stays", string.Join(";", r.Errors));
            }
            File.Delete(held);
        }

        // ---- a junction is left alone, a normal folder is not one
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
            string target = Path.Combine(box, "elsewhere"), jump = Path.Combine(linked, "jump");
            string secret = Make(target, "secret.txt", "not yours");
            using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + jump + "\" \"" + target + "\"") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit();
            Check(Directory.Exists(jump) && FileOps.IsLink(jump) && !FileOps.IsLink(target), "organise: a junction is known as one");
            Check(!ops.Recycle(new[] { Path.Combine(jump, "secret.txt") }).Ok && File.Exists(secret) && Organise.Files(linked).All(f => !f.StartsWith(jump)), "organise: nothing is touched through a junction");
            Directory.Delete(jump);   // removes the junction only
        }

        // ---- rules by size and age, with dated folders; old rule lines unchanged
        var rule = new SmartRule { Kind = Kind.Videos, Only = SmartRule.CleanTypes("video, .iso"), MinBytes = SmartRule.ParseSize("1 KB"), OlderDays = 10, Dates = "month" };
        var back = SmartRule.Unpack(rule.Pack());
        Check(back != null && back.Only == "videos .iso" && back.MinBytes == 1024 && back.OlderDays == 10 && back.Dates == "month", "rules: a size and age rule survives the settings", rule.Pack());
        Check(SmartRule.Unpack("Videos|videos|oops|0|0|||") == null, "rules: a limit that can't be read drops the rule, never widens it");
        st.SmartRules.Add(rule); st.Rules.Add(Rule.Unpack("name|Audio|*podcast*"));
        string ini = Path.Combine(box, "set.ini");
        st.Save(ini);
        var loaded = Settings.Load(ini);
        Check(loaded.SmartRules.Count == 1 && loaded.Rules.Count == 1 && loaded.Rules[0].Pattern == "*podcast*" && loaded.OrganiseIds.Contains("uni001"), "rules: saved and loaded with the old rule unchanged");
        string clip = Make(Path.Combine(box, "in"), "clip.mp4", new string('x', 2000));
        var when = new DateTime(2025, 3, 5, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(clip, when);
        var dec = e.Evaluate(clip, Mode.Explicit);
        Check(dec.Verdict == Verdict.Move && dec.Kind == Kind.Videos && dec.Sub == Path.Combine("2025", "March"), "rules: files into year and month", dec + " " + dec.Sub);
        var sorted = e.Sort(clip, dec);
        Check(sorted.State == MoveState.Done && sorted.To == Path.Combine(st.TargetDir(Kind.Videos), "2025", "March", "clip.mp4"), "rules: lands there", sorted.To);
        Check(e.Undo(sorted.Id) == null && File.Exists(clip), "rules: and undoes");
        File.SetLastWriteTimeUtc(clip, DateTime.UtcNow);
        Check(e.Evaluate(clip, Mode.Explicit).Sub == "", "rules: a new file isn't old enough");

        // ---- sort by class
        var sites = new Settings { FilesRoot = "x" }; sites.ClassSites.Add("learn.school.test"); string sini = Path.Combine(box, "sites.ini"); sites.Save(sini); var sback = Settings.Load(sini);
        Check(new[] { "bb.school.test", "files.blackboard.com", "moodle.school.test", "canvas.school.test", "school.instructure.com", "learn.school.test" }.All(x => ClassSort.IsClassSite(x, sback)) && !new[] { "", null, "bbc.co.uk", "abb.com", "canvasprints.com", "github.com" }.Any(x => ClassSort.IsClassSite(x, sback)), "class: any Blackboard, Moodle or Canvas, and his own site from the settings");
        st.SmartRules.Clear();
        string src = Path.Combine(linked, "term");
        string a = Make(src, "CSCI211_Assignment 2.docx", "a");
        string b = Make(src, "Chapter 3.pptx", "b");
        Make(Path.Combine(src, "MATH 225"), "integrals.pdf", "c");
        Make(src, "IMG_001.jpg", "photo");
        Check(ClassSort.CourseIn("csci232 lab") == "CSCI 232" && ClassSort.CourseIn("IMG_001") == null && ClassSort.CleanCourse("artt102") == "ARTT 102" && ClassSort.CleanCourse("a/b") == null, "uni: courses are read from names");
        var steps = ClassSort.Plan(st, src, uni, out var unsure);
        Check(steps.Count == 2 && unsure.Count == 1 && unsure[0] == b, "uni: two placed, the lecture without a course is asked about", steps.Count + " " + unsure.Count);
        Check(!ClassSort.Remember(st, "Chapter *.pptx", "CSCI 211") && ClassSort.Remember(st, "Pottery slides *.pptx", "CSCI 232"), "uni: only a telling name is remembered");
        steps.Add(ClassSort.StepFor(b, "CSCI 211", uni));
        var done = Organise.Apply(ops, steps);
        Check(done.Ok && File.Exists(Path.Combine(uni, "CSCI 211", "Assignments", Path.GetFileName(a))) && File.Exists(Path.Combine(uni, "CSCI 211", "Lectures", "Chapter 3.pptx")) && File.Exists(Path.Combine(uni, "MATH 225", "integrals.pdf")), "uni: sorted into course folders", string.Join(";", done.Errors));
        Check(ops.Undo(done.Batch).Ok && File.Exists(a) && File.Exists(b) && !Directory.Exists(uni), "uni: one Undo puts all back and takes the new folders away");
        st.Watch.Add(box);
        Check(ClassSort.DestinationProblem(e, ops, uni) != null, "uni: never inside a watched folder");
        st.Watch.Clear();

        // ---- flatten, leaving programs alone
        string flat = Path.Combine(linked, "flat");
        string deep = Make(Path.Combine(flat, "one", "two"), "a.txt", "1");
        Make(flat, "a.txt", "top");
        string tool = Make(Path.Combine(flat, "app"), "lib.dll", "x");
        var plan = Organise.Flatten(flat);
        var fr = Organise.Apply(ops, plan, null, flat);
        Check(fr.Ok && plan.Count == 1 && Read(Path.Combine(flat, "a (2).txt")) == "1" && !Directory.Exists(Path.Combine(flat, "one")) && File.Exists(tool), "flatten: moved up, empty folders gone, a program folder left");
        Check(ops.Undo(fr.Batch).Ok && Read(deep) == "1" && Read(Path.Combine(flat, "a.txt")) == "top", "flatten: undo makes the folders again");

        // ---- rename many, including names that swap round
        string many = Path.Combine(linked, "many");
        var files = new[] { Make(many, "b2.txt", "two"), Make(many, "b10.txt", "ten") };
        var rp = Organise.RenamePlan(files, "Lecture {n}", 1, out string err);
        Check(err == null && rp[0].Name == "Lecture 01.txt" && rp[0].From == files[0], "rename: numbered in natural order", err);
        var rr = Organise.Rename(ops, rp);
        Check(rr.Ok && Read(Path.Combine(many, "Lecture 01.txt")) == "two" && Read(Path.Combine(many, "Lecture 02.txt")) == "ten", "rename: done", string.Join(";", rr.Errors));
        Check(ops.Undo(rr.Batch).Ok && Read(files[0]) == "two" && Read(files[1]) == "ten", "rename: undone");
        string s1 = Make(many, "01.txt", "first"), s2 = Make(many, "02.txt", "second");
        var swap = new List<PlanStep> { new PlanStep { From = s1, Folder = many, Name = "02.txt" }, new PlanStep { From = s2, Folder = many, Name = "01.txt" } };
        rr = Organise.Rename(ops, swap);
        Check(rr.Ok && Read(s1) == "second" && Read(s2) == "first", "rename: a swap", string.Join(";", rr.Errors));
        Check(ops.Undo(rr.Batch).Ok && Read(s1) == "first" && Read(s2) == "second", "rename: a swap undone");
        Check(Organise.RenamePlan(files, "a/b", 1, out err).Count == 0 && err != null, "rename: a bad name is refused");

        // ---- one file out of a zip
        if (Unpack.Tool() != null)
        {
            string zip = Path.Combine(box, "pack.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
                foreach (var n in new[] { "a [1].txt", "a 1.txt", "in/b.txt" })
                    using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write(n);
            string into = Path.Combine(box, "took"); Directory.CreateDirectory(into);
            string one = Unpack.ExtractOne(zip, "a [1].txt", into, out err);
            Check(one != null && Read(one) == "a [1].txt" && Directory.GetFileSystemEntries(into).Length == 1, "zip: takes exactly the one file", err);
            string sub = Unpack.ExtractOne(zip, "in/b.txt", into, out err);
            Check(sub != null && Path.GetFileName(sub) == "b.txt" && Read(sub) == "in/b.txt", "zip: from a folder inside", err);
            Check(Unpack.ExtractOne(zip, "../x", into, out err) == null, "zip: a name that climbs out is refused");
        }
        else Skipped("zip: take one file out", "no unpacker here");
        Check(FileUsers.Words(new List<string> { "Chrome", "Word", "Paint" }) == "Chrome and 2 more", "in use: says who");
    }
}
