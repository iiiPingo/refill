using System;
using System.IO;
using System.Linq;
using System.Text;
using Refill;

// A group's folder that he renamed, moved or deleted: followed when Refill can find it, asked about when it can't, never made again
static partial class Test
{
    static void GroupHomeTests()
    {
        var b = new GroupBox("groups-home");
        try
        {
            const string bb = "bb.school.edu"; int n = 0;
            string Hw() => b.From(GroupPdf(b.Dl, "CSCI211_hw" + ++n + ".pdf", "Homework " + n), bb);
            Group C() => Groups.Load().ById(b.Csci.Id);
            MoveRecord Go() { string f = Hw(); return b.E.Sort(f, b.See(f)); }
            string old = b.Csci.Folder, fresh = Path.Combine(b.Uni, "Data structures");

            Check(C().Home == "" && !Directory.Exists(old), "home: a new group has no folder yet");
            var r = Go(); Check(Paths.Under(r.To, old) && C().Home.Length > 1, "home: the first file makes it, and it is noted", r.To + " " + C().Home);
            Stars.Set(new[] { old }, true);
            Directory.Move(old, fresh);
            r = Go(); Check(Paths.Under(r.To, fresh) && !Directory.Exists(old) && Paths.Same(C().Folder, fresh), "home: renamed in Explorer: followed", r.To);
            Check(Stars.Is(fresh), "home: and its star too");
            // his whole Uni folder
            string uni = Path.Combine(b.Dir, "School"); Directory.Move(b.Uni, uni);
            r = Go(); Check(Paths.Under(r.To, Path.Combine(uni, "Data structures")) && !Directory.Exists(b.Uni), "home: the folder above it renamed: followed", r.To);
            // into a place no group may use: not followed
            string at = C().Folder, bad = Path.Combine(b.Dl, "Data structures"); Directory.Move(at, bad);
            string f1 = Hw(); var d = b.See(f1); r = b.E.Sort(f1, d);
            Check(d.Into == null && d.Ask?.Single() == b.Csci.Id && !Directory.Exists(at) && Path.GetDirectoryName(r.To) == b.St.TargetDir(Kind.Documents), "home: moved where a group can't be: asked", d + "");
            string err = b.E.Answer(r.To, C(), out var moved); Check(err != null && err.Contains("isn't where it was") && moved == null && File.Exists(r.To) && !Directory.Exists(at) && Groups.Asks().Count == 1, "home: his yes says what to do, and makes nothing", err);
            // deleted for good
            Directory.Delete(bad, true); d = b.See(f1 = Hw()); Check(d.Into == null && d.Ask?.Single() == b.Csci.Id && !Directory.Exists(at), "home: deleted: asked");
            Check(!b.E.Preview("CSCI 211 x.pdf").Contains(at), "home: Try a name doesn't promise it");
            var again = Groups.Parse(File.ReadAllText(Groups.File_)).ById(b.Csci.Id); Check(b.E.SaveGroup(again) == null && b.E.Answer(r.To, C(), out moved) == null && Paths.Under(moved.To, at), "home: saved as it is: made again, because he said so", moved?.To);
            // an old folder beside a new one with its name: the name he sees wins
            Directory.Move(at, at + " old"); Directory.CreateDirectory(at); r = Go(); Check(Paths.Under(r.To, at), "home: a new folder with the old name is the one", r.To);

            // to another drive through Refill (file by file), Undo and Redo
            string from = C().Folder, far = Path.Combine(b.Dir, "Far"); Directory.CreateDirectory(far); Stars.Set(new[] { from }, true);
            Mover.ForceCopy = true;
            try
            {
                var ops = new FileOps(b.E); var m = ops.Move(new[] { from }, far); string there = Path.Combine(far, Path.GetFileName(from));
                Check(m.Ok && Paths.Same(C().Folder, there) && Stars.Is(there) && !Directory.Exists(from), "home: to another drive: the group goes along", C().Folder + " " + string.Join(" ", m.Errors));
                r = Go(); Check(Paths.Under(r.To, there) && !Directory.Exists(from), "home: and the next file goes there", r.To); b.E.Undo(r.Id);
                ops.Undo(m.Batch); Check(Paths.Same(C().Folder, from) && Stars.Is(from) && Directory.Exists(from), "home: Undo brings the group back", C().Folder);
                ops.Redo(); Check(Paths.Same(C().Folder, there), "home: Redo", C().Folder);
            }
            finally { Mover.ForceCopy = false; }

            // Refill took the empty folder away itself: it is made again without a question
            string rec = Put(b.Dl, "a.txt", "x"); var res = Organise.Apply(new FileOps(b.E), new[] { new PlanStep { From = rec, Folder = b.Receipts.Folder, Label = "a" } }.ToList());
            Groups.SeeHomes(x => true); new FileOps(b.E).Undo(res.Batch);
            var bill = b.From(GroupPdf(b.Dl, "Invoice 5.pdf", "Invoice"), "shop.example.com");
            Check(!Directory.Exists(b.Receipts.Folder) && b.See(bill).Custom == "Receipts", "home: an Undo that took the empty folder away is no loss");
            // a folder above a watched one, from before that was refused, no longer stops everything
            Groups.Change(x => { x.ById(b.Math.Id).Folder = b.Dir; return true; });
            Check(b.See(Put(b.Dl, "letter.txt", "hello")).Verdict == Verdict.Move && b.E.GroupFolderProblem(b.Dir) != null, "home: a folder above Downloads can't be a group's, and an old one stops nothing");
        }
        finally { b.Away(); }
    }
}
