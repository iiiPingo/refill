using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Refill;

// Smart groups. A made-up set of files with known answers: the bar is that nothing goes into a group it doesn't belong in.
static partial class Test
{
    // a plain PDF; its pages are numbered backwards, so reading them by number would start at the end
    static string GroupPdf(string dir, string name, params string[] pages)
    {
        Directory.CreateDirectory(dir);
        int n = pages.Length;
        var sb = new StringBuilder("%PDF-1.4\n1 0 obj\n<< /Type /Pages /Kids [" + string.Join(" ", Enumerable.Range(0, n).Select(i => (10 + (n - i) * 2) + " 0 R")) + "] /Count " + n + " /Resources << /Font << /F1 4 0 R >> >> >>\nendobj\n4 0 obj\n<< /Type /Font /Subtype /Type1 >>\nendobj\n");
        for (int i = 0; i < n; i++)
        {
            int id = 10 + (n - i) * 2; string text = "BT /F1 12 Tf 72 700 Td (" + pages[i].Replace("(", "\\(").Replace(")", "\\)") + ") Tj ET";
            sb.Append(id + " 0 obj\n<< /Type /Page /Parent 1 0 R /Contents " + (id + 1) + " 0 R >>\nendobj\n" + (id + 1) + " 0 obj\n<< /Length " + text.Length + " >>\nstream\n" + text + "\nendstream\nendobj\n");
        }
        string p = Path.Combine(dir, name);
        File.WriteAllText(p, sb.ToString(), Encoding.GetEncoding(28591));
        return p;
    }

    sealed class GroupBox
    {
        public string Dir, Dl, Uni; public Settings St; public Engine E; public Group Csci, Math, Receipts; string was;
        public GroupBox(string name, bool groups = true)
        {
            was = Paths.DataDir; Groups.InlineForTest = true;
            Dir = Path.Combine(root, name); Dl = Path.Combine(Dir, "Downloads"); Uni = Path.Combine(Dir, "Uni");
            Paths.DataDir = Path.Combine(Dir, "data"); Directory.CreateDirectory(Paths.DataDir); Directory.CreateDirectory(Dl);
            St = new Settings { FilesRoot = Path.Combine(Dir, "Files"), WatchDownloads = false, DlFolder = Dl, UniFolder = Uni, WaitMinutes = 0 };
            St.Watch.Add(Dl);
            E = new Engine(St, new History(Path.Combine(Dir, "h.log")), new Snapshot(Path.Combine(Dir, "s.txt"))) { Protected = new List<string> { Path.Combine(Dir, "Pour") } };
            E.Sys = new SystemState { RunningSource = () => new string[0], StartupSource = () => new string[0], ShortcutSource = () => new string[0] };
            E.Now = () => DateTime.UtcNow.AddMinutes(1);
            if (!groups) return;
            Sign S(SignKind k, string t) => new Sign { Kind = k, Text = t, Hits = 3 };
            Csci = Save("CSCI 211", Path.Combine(Uni, "CSCI 211"), S(SignKind.Course, "CSCI 211"), S(SignKind.Site, "bb.school.edu"));
            Math = Save("MATH 111", Path.Combine(Uni, "MATH 111"), S(SignKind.Course, "MATH 111"), S(SignKind.Site, "bb.school.edu"));
            Receipts = Save("Receipts", Path.Combine(St.FilesRoot, "Receipts"), S(SignKind.Word, "invoice"), S(SignKind.Site, "shop.example.com"), S(SignKind.Type, "pdf"));
        }
        public Group Save(string name, string folder, params Sign[] signs)
        {
            var g = new Group { Name = name, Folder = folder, Examples = 3, Signs = signs.ToList() };
            string err = E.SaveGroup(g); if (err != null) throw new Exception(name + ": " + err);
            return g;
        }
        public string From(string file, string site) { if (site != null) Mark(file, "https://" + site + "/x", null); return file; }
        public Decision See(string file) => E.Evaluate(file, Mode.Auto);
        public void Away() { Paths.DataDir = was; Groups.InlineForTest = false; Groups.Reader = FindText.ReadStart; Groups.ReadMs = 4000; }
    }

    static void GroupSortTests()
    {
        var b = new GroupBox("groups-sort");
        try
        {
            const string bb = "bb.school.edu";
            string Pdf(string name, string site, params string[] pages) => b.From(GroupPdf(b.Dl, name, pages), site);
            string ids(params Group[] g) => string.Join(",", g.Select(x => x.Id).OrderBy(x => x));
            // file, the group it goes into by itself (null: none), the groups he is asked about
            void Is(string file, Group into, string ask, string why, string what)
            {
                var d = b.See(file);
                string got = d.Into == null ? null : d.Custom, asks = d.Ask == null ? "" : string.Join(",", d.Ask.OrderBy(x => x));
                Check(got == into?.Name && asks == ask && (why == null || d.Why == why), "groups: " + what, (got ?? "no group") + " (" + d.Why + "), asks " + (d.Ask == null ? "nothing" : string.Join(", ", d.Ask.Select(i => Groups.Load().ById(i).Name))));
            }
            string code = Pdf("CSCI211_Homework 4.pdf", null, "Homework");
            int reads = Groups.ReadsForTest;
            Is(code, b.Csci, "", "the name says CSCI 211", "a class in the name is enough");
            Check(Groups.ReadsForTest == reads + 1, "groups: a class in the name: the file is opened, it may say another");
            Check(b.See(code).Into == Path.Combine(b.Uni, "CSCI 211", "Assignments"), "groups: Assignments, as Sort by class does it", b.See(code).Into);
            Is(Pdf("Chapter 3.pdf", bb, "CSCI 211 Data Structures. Chapter 3", "Lists and trees"), b.Csci, "", "page 1 says CSCI 211, from Blackboard", "page 1 and the site agree");
            Is(Pdf("Quiz 2.pdf", null, "Quiz 2 for MATH 111"), null, ids(b.Math), null, "one sign only: asked");
            Is(Pdf("Handout.pdf", "notes.random.com", "CSCI 211 cheat sheet"), null, ids(b.Csci), null, "a CSCI file from some other site: asked");
            Is(Pdf("Two codes.pdf", bb, "CSCI 211 and MATH 111 joint seminar"), null, ids(b.Csci, b.Math), null, "two classes on one page: asked");
            Is(Pdf("Needs.pdf", bb, "Algorithms. Prerequisite: CSCI 211 with a pass"), null, ids(b.Csci), null, "a class that is only needed first: asked");
            Is(Pdf("Second page.pdf", bb, "CSCI 211 slides", "next course CSCI 232"), null, ids(b.Csci), null, "another class on page 2: asked");
            Is(Pdf("Other class.pdf", bb, "PHYS 101 lab"), null, "", null, "another class altogether: no group, no question");
            Is(Pdf("CSCI 211 vs MATH 111.pdf", bb, "x"), null, ids(b.Csci, b.Math), null, "two classes in the name: asked");
            Is(Pdf("CSCI 211 and 232 plan.pdf", bb, "x"), null, ids(b.Csci), null, "CSCI 211 and 232 are two classes");
            Is(Pdf("Parking permit.pdf", bb, "Parking rules for visitors"), null, ids(b.Csci, b.Math), null, "not a class file, from Blackboard: never moved");
            Is(Pdf("Invoice 88.pdf", "shop.example.com", "Invoice for one lamp"), b.Receipts, "", "page 1 says invoice, from shop.example.com", "a word and a site agree");
            Is(Pdf("Bill.pdf", "shop.example.com", "Terms and conditions"), null, ids(b.Receipts), null, "a website alone is never enough");
            Is(Pdf("How to write.pdf", null, "What is an invoice?"), null, ids(b.Receipts), null, "a word alone: asked");
            Is(b.From(Put(b.Dl, "invoice note.txt", "invoice inside"), "shop.example.com"), null, "", null, "another type than its files: left out");
            Is(Pdf("Seminar invoice.pdf", "shop.example.com", "Invoice. MATH 111 workshop"), null, ids(b.Math, b.Receipts), null, "two groups fit: asked");
            Is(b.From(GroupPdf(b.Dl, "Empty.pdf", ""), bb), null, ids(b.Csci, b.Math), null, "an empty PDF");
            Is(b.From(Put(b.Dl, "Scan.pdf", "%PDF-1.4\n1 0 obj\n<< /Type /Page /Contents 2 0 R >>\nendobj\n2 0 obj\n<< /Subtype /Image /Filter /DCTDecode /Length 4 >>\nstream\nabcd\nendstream\nendobj"), null), null, "", null, "a scan");
            Is(b.From(Put(b.Dl, "Locked.pdf", "%PDF-1.4\n1 0 obj\n<< /Type /Page /Contents 2 0 R >>\nendobj\n2 0 obj\n<< /Length 30 >>\nstream\nBT (CSCI 211) Tj ET\nendstream\nendobj\ntrailer << /Encrypt 9 0 R >>"), bb), null, ids(b.Csci, b.Math), null, "an encrypted PDF has no words");
            // the same name in two classes
            string a1 = Pdf("Lecture 1.pdf", bb, "MATH 111 lecture"), a2 = b.From(GroupPdf(Path.Combine(b.Dir, "other"), "Lecture 1.pdf", "CSCI 211 lecture"), bb);
            Check(b.See(a1).Custom == "MATH 111" && b.E.Evaluate(a2, Mode.Explicit).Custom == "CSCI 211", "groups: the same name in two classes goes by what is inside");
            string huge = Path.Combine(b.Dl, "CSCI book.pdf"); using (var f = File.Create(huge)) f.SetLength(31L << 20); b.From(huge, bb);
            Is(huge, null, ids(b.Csci, b.Math), null, "a huge PDF isn't read");
            Is(Put(b.Dl, "CSCI 211 lab.java", "class A {}"), b.Csci, "", null, "code that says its class goes with it");
            var plain = b.See(Put(b.Dl, "helper.java", "class B {}"));
            Check(plain.Into == null && plain.Kind == Kind.Other && plain.Ask == null, "groups: other code goes where it always did", plain.ToString());
            var exe = b.See(Put(b.Dl, "CSCI 211 setup.exe", "MZ"));
            Check(exe.Into == null && exe.Ask == null, "groups: never a program", exe.ToString());

            // ---- slow: no words, and the file is sorted as always
            Groups.ReadMs = 150; Groups.Reader = (p, ct) => { Thread.Sleep(1500); return new List<string> { "CSCI 211" }; };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var slow = b.See(Pdf("Slow.pdf", bb, "CSCI 211"));
            Check(slow.Into == null && slow.Kind == Kind.Documents && sw.ElapsedMilliseconds < 1300, "groups: a file too slow to read isn't waited for", sw.ElapsedMilliseconds + " ms, " + slow);
            Groups.ReadMs = 4000; Groups.Reader = FindText.ReadStart;

            // ---- his own choices come first
            b.St.Rules.Add(new Rule { Pattern = "CSCI211*", Kind = Kind.Documents });
            Check(b.See(code).Into == null && b.See(code).Kind == Kind.Documents, "groups: a rule of his comes first");
            b.St.Rules.Clear();
            b.E.PickedFor = p => (Kind.Documents, null);
            Check(b.See(code).Into == null && b.See(code).Why.StartsWith("you picked"), "groups: what he picked for the download comes first");
            b.E.PickedFor = p => null;
            b.St.NeverTouch.Add("CSCI211*"); Check(b.See(code).Verdict == Verdict.Leave, "groups: never-touch still wins"); b.St.NeverTouch.Clear();
            b.St.Custom.Add(new CustomType { Name = "Papers", Folder = "Papers", Exts = { ".pdf" } });
            Check(b.See(code).Custom == "CSCI 211" && b.See(Path.Combine(b.Dl, "How to write.pdf")).Custom == "Papers", "groups: before his own types");
            b.St.Custom.Clear();
            Check(b.E.Preview("CSCI 211 notes.pdf").Contains("the name says CSCI 211"), "groups: Try a name knows them", b.E.Preview("CSCI 211 notes.pdf"));

            // ---- a folder that can't be used: sorted as always
            string gone = b.Csci.Folder;
            Groups.Change(d => { d.ById(b.Csci.Id).Folder = Path.Combine(b.Dl, "CSCI"); return true; });
            Check(b.See(code).Into == null && b.See(code).Kind == Kind.Documents, "groups: a folder Refill watches is never used");
            Groups.Change(d => { d.ById(b.Csci.Id).Folder = gone; return true; });
            foreach (var (bad, what) in new[] { (Path.Combine(b.Dir, "Pour", "x"), "a folder that is never touched"), (b.Uni + "\\a|b", "a name with | in it"), (Path.Combine(b.Uni, "CON"), "a name Windows keeps"), ("Uni\\x", "half a path"), (b.St.FilesRoot, "the files folder itself"), (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\x", "Program Files") })
                Check(b.E.GroupFolderProblem(bad) != null, "groups: no folder: " + what);
            string repo = Path.Combine(b.Dir, "code"); Directory.CreateDirectory(Path.Combine(repo, ".git"));
            Check(b.E.GroupFolderProblem(Path.Combine(repo, "docs")) != null, "groups: no folder: a code project");

            // ---- the move itself, the question, and Undo
            var asked = Path.Combine(b.Dl, "Quiz 2.pdf"); var dq = b.See(asked); var rq = b.E.Sort(asked, dq);
            Check(rq.State == MoveState.Done && Path.GetDirectoryName(rq.To) == b.St.TargetDir(Kind.Documents), "groups: not sure: sorted as always", rq.To);
            Check(Groups.Asks().Count == 1 && Groups.Asks()[0].Path == rq.To && Groups.Asks()[0].Guesses.Single() == b.Math.Id, "groups: and it is on the list");
            var rc = b.E.Sort(code, b.See(code));
            Check(rc.State == MoveState.Done && rc.Kind == Kind.Custom && rc.Custom == "CSCI 211" && File.Exists(rc.To) && Engine.GroupOf(rc)?.Id == b.Csci.Id, "groups: moved, and History knows the group", rc.To);
            Check(b.E.Evaluate(rc.To, Mode.Explicit).Why == "already sorted", "groups: what is in a group's folder stays there");
            Check(b.E.Undo(rc.Id) == null && File.Exists(code) && b.See(code).Why == "you undid this before", "groups: Undo puts it back, and it stays back");
            Check(!File.ReadAllText(Groups.File_).Contains("Homework") && !File.ReadAllText(Path.Combine(b.Dir, "h.log")).Contains("Data Structures"), "groups: nothing a file says is written down");
        }
        finally { b.Away(); }

        // ---- no groups: everything as before, and no file opened
        var none = new GroupBox("groups-none", false);
        try
        {
            int reads = Groups.ReadsForTest;
            string p = none.From(GroupPdf(none.Dl, "CSCI 211 Chapter 3.pdf", "CSCI 211"), "bb.school.edu"), j = Put(none.Dl, "CSCI 211.java", "x");
            var d = none.See(p); var r = none.E.Sort(p, d);
            Check(d.Kind == Kind.Documents && d.Why == "document" && d.Into == null && d.Ask == null && d.NewClass == null && Path.GetDirectoryName(r.To) == none.St.TargetDir(Kind.Documents), "no groups: sorted as before", d.ToString());
            Check(none.See(j).Kind == Kind.Other && none.See(j).Why.StartsWith("other file") && Groups.ReadsForTest == reads && !File.Exists(Groups.File_) && Groups.Asks().Count == 0, "no groups: nothing read, nothing written");
        }
        finally { none.Away(); }
    }

    static void GroupLearnTests()
    {
        var b = new GroupBox("groups-learn");
        try
        {
            const string bb = "bb.school.edu";
            Group Now(Group g) => Groups.Load().ById(g.Id);
            string Pdf(string name, string site, params string[] pages) => b.From(GroupPdf(b.Dl, name, pages), site);

            // ---- what examples share
            string ex = Path.Combine(b.Dir, "examples");
            var others = Enumerable.Range(0, 10).Select(i => GroupPdf(Path.Combine(b.St.FilesRoot, "Documents"), "Letter " + i + ".pdf", "Dear reader, customer service writes about payment " + i)).ToList();
            var bills = new[] { "Amber", "Birch", "Cedar" }.Select((n, i) => b.From(GroupPdf(ex, n + " " + i + ".pdf", "Invoice number " + i + ". Payment by the customer. Item " + n), "shop.example.com")).ToList();
            var p = b.E.Propose(bills, CancellationToken.None);
            string Signs(Group g) => string.Join(", ", g.Signs.Select(x => x.Kind + ":" + x.Text));
            Check(p.Group.Find(SignKind.Word, "invoice") != null && p.Group.Find(SignKind.Site, "shop.example.com") != null && p.Group.Find(SignKind.Type, "pdf") != null, "examples: the word, the site and the type they share", Signs(p.Group));
            Check(p.Group.Find(SignKind.Word, "payment") == null && p.Group.Find(SignKind.Word, "customer") == null && p.Group.Name == "Invoice", "examples: a word his other files have too is no sign", Signs(p.Group));
            var cls = b.E.Propose(new[] { GroupPdf(ex, "Chapter 1.pdf", "CHEM 101 Atoms"), GroupPdf(ex, "Chapter 2.pdf", "CHEM 101 Bonds") }, CancellationToken.None);
            Check(cls.Group.IsClass && cls.Group.Name == "CHEM 101" && cls.Group.Folder == Path.Combine(b.Uni, "CHEM 101") && cls.Group.Find(SignKind.Name, "Chapter #") == null, "examples: a class, beside the others; Chapter is no sign", Signs(cls.Group) + " " + cls.Group.Folder);
            var nothing = b.E.Propose(new[] { GroupPdf(ex, "One.pdf", "apples"), Put(ex, "Two.txt", "windows") }, CancellationToken.None);
            Check(nothing.Group.Signs.Count == 0 && b.E.SaveGroup(nothing.Group) != null, "examples: nothing shared, nothing saved", Signs(nothing.Group));
            var named = b.E.Propose(new[] { Put(ex, "Payslip 1.txt", "a"), Put(ex, "Payslip 22.txt", "b") }, CancellationToken.None);
            Check(named.Group.Find(SignKind.Name, "Payslip #") != null, "examples: names that are alike", Signs(named.Group));

            // ---- would also have caught: looked at, never moved
            string old = b.From(GroupPdf(Path.Combine(b.St.FilesRoot, "Documents"), "Old.pdf", "Invoice from last year"), "shop.example.com");
            Groups.Change(d => d.List.RemoveAll(g => g.Name == "Receipts") > 0);
            var caught = b.E.WouldCatch(p.Group, bills, CancellationToken.None);
            Check(caught.Count == 1 && caught[0].From == old && File.Exists(old) && caught[0].Folder == p.Group.Folder, "examples: the files he already has that fit", string.Join("|", caught.Select(c => c.Label)));
            var done = Organise.Apply(new FileOps(b.E), caught); Check(done.Paths.Count == 1 && !File.Exists(old) && new FileOps(b.E).Undo(done.Batch).Ok && File.Exists(old), "examples: moving them is one Undo");
            Check(Sign.From("csci211").Is(SignKind.Course, "CSCI 211") && Sign.From("www.shop.com").Is(SignKind.Site, "shop.com") && Sign.From("Quiz #").Is(SignKind.Name, "Quiz #") && Sign.From(".docx").Is(SignKind.Type, "word") && Sign.From("Total due").Is(SignKind.Word, "total due") && Sign.From(" * ") == null, "signs he types");

            // ---- his answer moves it and teaches; the second alike is sure
            string q = Pdf("Tutorial sheet.pdf", "tutor.example.org", "MATH 111 sheet"); var r = b.E.Sort(q, b.See(q));
            Check(b.E.Answer(r.To, Now(b.Math), out var moved) == null && moved.State == MoveState.Done && Paths.Under(moved.To, b.Math.Folder) && Groups.Asks().Count == 0, "answer: moved into the group, the question is gone", moved?.To);
            Check(Now(b.Math).Find(SignKind.Site, "tutor.example.org")?.Pending == true, "answer: a site seen once is only kept in mind");
            string q2 = Pdf("Tutorial two.pdf", "tutor.example.org", "MATH 111 sheet two"); Check(b.See(q2).Into == null, "answer: so the next one is asked too");
            r = b.E.Sort(q2, b.See(q2)); b.E.Answer(r.To, Now(b.Math), out _);
            Check(b.See(Pdf("Tutorial three.pdf", "tutor.example.org", "MATH 111 sheet three")).Custom == "MATH 111", "answer: after two it knows the site");

            // ---- None: the guess counts for less, the file stays
            string n1 = Pdf("Permit.pdf", bb, "Parking"); r = b.E.Sort(n1, b.See(n1));
            Check(b.E.Answer(r.To, null, out moved) == null && moved == null && File.Exists(r.To) && Groups.Asks().Count == 0 && Now(b.Csci).Find(SignKind.Site, bb).Weak == 1, "None: it stays, and the site counts for less");
            Groups.Ask(r.To, new[] { b.Csci.Id }); Check(Groups.Asks().Count == 0, "None: that file isn't asked about again");
            Check(b.See(Pdf("Later.pdf", bb, "CSCI 211 later")).Into == null, "None: with a weaker site it asks again");
            for (int i = 0; i < 3; i++) Groups.Learn(b.Csci.Id, Groups.Look(Pdf("Right " + i + ".pdf", bb, "CSCI 211 right")));
            Check(b.See(Path.Combine(b.Dl, "Later.pdf")).Custom == "CSCI 211", "None: right answers make it sure again");

            // ---- Wrong place?
            string w = Pdf("CSCI 211 mix up.pdf", null, "x"); r = b.E.Sort(w, b.See(w));
            Check(b.E.WrongPlace(r, Now(b.Math), out moved) == null && Paths.Under(moved.To, b.Math.Folder) && !File.Exists(r.To) && Now(b.Csci).Find(SignKind.Course, "CSCI 211").Weak == Sign.Misled, "wrong place: moved to the right one, the sign weakened", moved?.To);
            Check(b.See(Pdf("CSCI 211 again.pdf", null, "y")).Into == null, "wrong place: the weakened sign no longer moves by itself");
            Check(b.E.Undo(moved.Id) == null && File.Exists(r.To), "wrong place: with its own Undo");
            Groups.Change(d => { d.ById(b.Csci.Id).Signs.ForEach(x => x.Weak = 0); return true; });
            w = Pdf("CSCI 211 menu.pdf", null, "z"); r = b.E.Sort(w, b.See(w));
            Check(b.E.WrongPlace(r, null, out moved) == null && Path.GetDirectoryName(moved.To) == b.St.TargetDir(Kind.Documents), "wrong place: in no group, it goes where it always did", moved?.To);

            // ---- what he moves in himself teaches, and Forget stays forgotten
            string h1 = Pdf("Reading list.pdf", "library.example.net", "books"), h2 = Pdf("Reading more.pdf", "library.example.net", "books");
            Groups.Change(d => { d.ById(b.Csci.Id).Signs.ForEach(x => x.Weak = 0); return true; });
            new FileOps(b.E).Move(new[] { h1, h2 }, b.Csci.Folder);
            var lib = Now(b.Csci).Find(SignKind.Site, "library.example.net");
            Check(lib != null && !lib.Pending, "moved in by hand: the group learns the site");
            Groups.Forget(b.Csci.Id, lib);
            new FileOps(b.E).Move(new[] { Pdf("Reading three.pdf", "library.example.net", "books"), Pdf("Reading four.pdf", "library.example.net", "books") }, b.Csci.Folder);
            Check(Now(b.Csci).Find(SignKind.Site, "library.example.net") == null, "Forget: it isn't learned again");

            // ---- suggested, once, and never made by itself
            var ph = b.See(Pdf("PHYS 101 notes.pdf", bb, "first day")); Check(ph.NewClass == "PHYS 101" && b.See(Pdf("Report ABCD 123.pdf", null, "x")).NewClass == null && !Directory.Exists(Path.Combine(b.Uni, "PHYS 101")), "a new class is noticed, no folder is made", ph + " " + ph.Why + " " + ph.NewClass);
            Check(Groups.Offer("class PHYS 101") && !Groups.Offer("class PHYS 101"), "a new class is offered once");
            var phys = b.E.ClassGroup("PHYS 101", bb); Check(phys.Folder == Path.Combine(b.Uni, "PHYS 101") && b.E.SaveGroup(phys) == null && b.See(Path.Combine(b.Dl, "PHYS 101 notes.pdf")).Custom == "PHYS 101", "a new class, when he says so", phys.Folder + " " + b.E.GroupFolderProblem(phys.Folder));
            string trips = Path.Combine(b.Dir, "Trips");
            for (int i = 0; i < 2; i++) new FileOps(b.E).Move(new[] { Put(b.Dl, "Boarding pass " + i + ".txt", "x" + i) }, trips);
            Check(b.E.MovedAlike() == null, "moved by hand twice: nothing yet");
            new FileOps(b.E).Move(new[] { Put(b.Dl, "Boarding pass 7.txt", "x7") }, trips);
            var alike = b.E.MovedAlike(); Check(alike != null && alike.Value.folder == trips && alike.Value.files.Count == 3, "moved by hand three times the same way: a group is offered");
            Groups.Offer(alike.Value.key); Check(b.E.MovedAlike() == null, "and only once");
        }
        finally { b.Away(); }
    }

    static void GroupWindowTests()
    {
        foreach (float zoom in new[] { 1f, 1.5f })
        {
            float was = Theme.Zoom; Theme.Zoom = zoom;
            var b = new GroupBox("groups-window" + (int)(zoom * 100));
            var hist = b.E.Hist; MainWindow w = null; string at = "at " + (int)(zoom * 100) + "%: ";
            try
            {
                string docs = Path.Combine(b.St.FilesRoot, "Documents");
                string q1 = GroupPdf(docs, "Quiz 2.pdf", "MATH 111 quiz"), q2 = GroupPdf(docs, "A handout with a very long name that has to end in dots somewhere.pdf", "MATH 111 more");
                Groups.Ask(q1, new[] { b.Math.Id, b.Csci.Id }); Groups.Ask(q2, new[] { b.Csci.Id });
                b.St.Zoom = (int)(zoom * 100);
                w = new MainWindow(b.St, hist, new Snapshot(Path.Combine(b.Dir, "s2.txt"))) { forTest = true, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
                w.Show(); w.ClientSize = new Size((int)(1100 * zoom), (int)(760 * zoom)); w.ShowPageForTest(2); Pump(300);
                void Wait(Func<bool> until) { var t = System.Diagnostics.Stopwatch.StartNew(); while (!until() && t.ElapsedMilliseconds < 8000) Pump(40); }
                var ask = w.AskForTest; var grid = w.GroupsForTest;
                Check(ask != null && ask.Title == "2 files need you" && grid.Items.Count == 3, at + "Folders shows the question and a card for each group", ask?.Title);
                int shut = ask.Height; ask.ButtonsForTest[0].PerformClickForTest(); Pump(60);
                Check(ask.Open && ask.Title == "Where does Quiz 2.pdf go?" && ask.ButtonsForTest.Select(x => x.Text).SequenceEqual(new[] { "MATH 111", "CSCI 211", "Other", "None" }) && ask.ButtonsForTest[0].Primary, at + "Look opens it in place, best guess first", ask.Title + " " + string.Join(",", ask.ButtonsForTest.Select(x => x.Text)));
                Check(ask.Height > shut && ask.ButtonsForTest.All(x => x.Bottom <= ask.Height && x.Right <= ask.Width) && ask.Bottom <= grid.Top, at + "the buttons fit, and the cards make room", ask.Bounds + " " + grid.Bounds);
                var rects = Enumerable.Range(0, 4).Select(grid.CardRect).ToList();
                Check(rects.All(r => r.Right <= grid.Width && r.Bottom <= grid.Height) && !rects.Where((r, i) => rects.Skip(i + 1).Any(r.IntersectsWith)).Any(), at + "no card over another", string.Join(" ", rects));
                using (var bmp = new Bitmap(grid.Width, grid.Height)) grid.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                ask.ButtonsForTest[0].PerformClickForTest(); Wait(() => w.AskForTest != ask);
                Check(!File.Exists(q1) && Directory.GetFiles(b.Math.Folder, "Quiz 2.pdf", SearchOption.AllDirectories).Length == 1 && w.AskForTest?.Items.Count == 1 && w.AskForTest.Open, at + "an answer moves the file and the next one shows");
                ask = w.AskForTest; ask.ButtonsForTest.Last().PerformClickForTest(); Wait(() => w.AskForTest == null);
                Check(w.AskForTest == null && File.Exists(q2), at + "None: the file stays and the card is gone");

                // files dropped on the dashed card
                string ex = Path.Combine(b.Dir, "bills"); var files = new[] { 1, 2, 3 }.Select(i => GroupPdf(ex, "Payslip " + i + ".pdf", "salary slip for the month")).ToArray();
                DragEventArgs Over(int card, string[] what) { var g = w.GroupsForTest; ((ScrollableControl)g.Parent).ScrollControlIntoView(g); var pg = (ScrollableControl)g.Parent; pg.AutoScrollPosition = new Point(0, -pg.AutoScrollPosition.Y + g.Top + g.CardRect(card).Top - 20); Pump(50); var r = g.CardRect(card); var p = g.PointToScreen(new Point(r.X + r.Width / 2, r.Y + r.Height / 2)); return new DragEventArgs(new DataObject(DataFormats.FileDrop, what), 0, p.X, p.Y, DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None); }
                string said = null;
                w.GroupDialogForTest = d =>
                {
                    Wait(() => d.ReadyForTest); said = d.SaidForTest;
                    var kids = d.Controls.Cast<Control>().Where(c => c.Visible && c.Text != "" || c is SignChips || c is DarkBox).ToList();
                    var over = kids.SelectMany((c, i) => kids.Skip(i + 1).Where(o => c.Bounds.IntersectsWith(o.Bounds)).Select(o => c.Text + " / " + o.Text)).ToList();
                    Check(over.Count == 0 && kids.All(c => c.Right <= d.ClientSize.Width && c.Bottom <= d.ClientSize.Height), at + "group window: nothing overlaps", string.Join("; ", over));
                    d.NameForTest.Box.Text = "Pay"; d.BringForTest.On = true; d.DialogResult = DialogResult.OK; d.Close();
                };
                var e = Over(3, files); w.DropOnGroupsForTest(e); Wait(() => w.GroupsForTest.Items.Count == 4);
                var pay = Groups.Load().List.FirstOrDefault(g => g.Name == "Pay");
                Check(pay != null && pay.Folder == Path.Combine(b.St.FilesRoot, "Pay") && pay.Find(SignKind.Name, "Payslip #") != null && files.All(f => !File.Exists(f)) && Directory.GetFiles(pay.Folder).Length == 3 && e.Effect == DragDropEffects.None, at + "dropped files make a group, and move when he says so", said);
                w.GroupDialogForTest = d => { Wait(() => d.ReadyForTest); d.Close(); };
                w.DropOnGroupsForTest(Over(4, new[] { q2 })); Check(File.Exists(q2) && Groups.Load().List.Count == 4, at + "Cancel makes nothing");
                w.DropOnGroupsForTest(Over(1, new[] { q2 })); Wait(() => !File.Exists(q2));
                Check(!File.Exists(q2) && Directory.GetFiles(b.Math.Folder, "A handout*", SearchOption.AllDirectories).Length == 1, at + "dropped on a group: it moves there");
                using (var m = w.GroupMenu(pay)) Check(m.Items.Cast<ToolStripItem>().Any(i => i.Text == "Forget") && m.Items.Cast<ToolStripItem>().Any(i => i.Text == "Remove group"), at + "a group's menu", string.Join(",", m.Items.Cast<ToolStripItem>().Select(i => i.Text)));
                Check(!File.Exists(Path.Combine(Paths.DataDir, "crash.log")), at + "nothing went wrong unseen", File.Exists(Path.Combine(Paths.DataDir, "crash.log")) ? File.ReadAllText(Path.Combine(Paths.DataDir, "crash.log")) : null);
            }
            finally { w?.Close(); w?.Dispose(); b.Away(); Theme.Zoom = was; }
        }
    }

    // what really stands in the window (DrawToBitmap would paint it anew, and so never show leftovers)
    static Bitmap AsItStands(Form w)
    {
        var b = new Bitmap(w.Width, w.Height);
        using (var g = Graphics.FromImage(b)) g.CopyFromScreen(w.Location, Point.Empty, b.Size);
        return b;
    }
    // the share of the page's points that a full repaint changes
    static double Leftover(Form w, Control page)
    {
        using (var a = AsItStands(w))
        {
            page.Invalidate(true); page.Update(); Pump(200);
            using (var c = AsItStands(w))
            {
                var o = page.PointToScreen(Point.Empty); int x0 = o.X - w.Left, y0 = o.Y - w.Top, bad = 0, all = 0;
                for (int y = y0 + 4; y < y0 + page.ClientSize.Height - 4 && y < a.Height; y += 3)
                    for (int x = x0 + 4; x < x0 + page.ClientSize.Width - 40 && x < a.Width; x += 3)
                    { all++; Color p = a.GetPixel(x, y), q = c.GetPixel(x, y); if (Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B) > 60) bad++; }
                return all == 0 ? 1 : bad / (double)all;
            }
        }
    }

    // answered while scrolled down: the page is made again, and nothing of the old picture stays
    static void GroupScrolledTests()
    {
        var b = new GroupBox("groups-scrolled"); MainWindow w = null; bool wasOff = Anim.Off, drops = MainWindow.TakesDrops; Anim.Off = false; Anim.ResetForTest(); MainWindow.TakesDrops = true;
        try
        {
            string docs = Path.Combine(b.St.FilesRoot, "Documents");
            foreach (int i in new[] { 1, 2, 3 }) Groups.Ask(GroupPdf(docs, "Quiz " + i + ".pdf", "MATH 111 quiz"), new[] { b.Math.Id });
            w = new MainWindow(b.St, b.E.Hist, new Snapshot(Path.Combine(b.Dir, "s2.txt"))) { forTest = true, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), ShowInTaskbar = false, FadeForTest = true, TopMost = true };
            w.Show(); w.ClientSize = new Size(926, 500); w.ShowPageForTest(2); Pump(500);
            var page = (ScrollableControl)w.PageForTest(2); var bar = w.BarForTest(2);
            for (int n = 0; n < 3; n++)
            {
                var ask = w.AskForTest;
                for (int i = 0; i < 30; i++) { bar.Wheel(-120); Pump(20); }
                Pump(900);
                if (!ask.Open)
                {
                    w.Activate(); ask.ButtonsForTest[0].Focus(); Pump(50);
                    int stood = bar.ValueForTest; ask.ButtonsForTest[0].PerformClickForTest(); Pump(400);
                    Check(bar.ValueForTest == stood, "Look: the page doesn't jump away", stood + " -> " + bar.ValueForTest);
                    Check(ask.ButtonsForTest[0].Focused, "Look: the first answer has the focus");
                }
                w.Activate(); bool has = ask.ButtonsForTest.Last().Focus(); Pump(50);   // as a real click leaves it
                int was = bar.ValueForTest;
                Check(has, "answer " + (n + 1) + ": the button has the focus");
                ask.ButtonsForTest.Last().PerformClickForTest();
                var t = System.Diagnostics.Stopwatch.StartNew(); while (w.AskForTest == ask && t.ElapsedMilliseconds < 8000) Pump(20);
                Pump(700);
                int want = Math.Min(was, bar.MaxForTest);
                Check(was > 0 && Math.Abs(bar.ValueForTest - want) <= 2, "answer " + (n + 1) + ": the page stays where it was scrolled to", was + " -> " + bar.ValueForTest + " of " + bar.MaxForTest);
                double left = Leftover(w, page);
                Check(left < 0.004, "answer " + (n + 1) + ": nothing of the old picture stays", left.ToString("P1"));
            }
        }
        finally { w?.Close(); w?.Dispose(); b.Away(); Anim.Off = wasOff; Anim.ResetForTest(); MainWindow.TakesDrops = drops; }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetThreadDpiAwarenessContext();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);
    // what comes back from another thread builds in the window's own scale (seen on a second screen: a page twice, one too small)
    static void ScreenScaleTests()
    {
        bool same = false, task = false; Exception bad = null;
        var th = new Thread(() =>
        {
            try
            {
                UiTasks.Begin();
                bool Mine() => AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), Native.PerMonitorV2);
                var t = System.Threading.Tasks.Task.Run(() => { }).ContinueWith(_ => task = Mine(), UiTasks.Here);
                SynchronizationContext.Current.Post(_ => same = Mine(), null);
                var sw = System.Diagnostics.Stopwatch.StartNew(); while ((!t.IsCompleted || !same) && sw.ElapsedMilliseconds < 3000) { Application.DoEvents(); Thread.Sleep(5); }
            }
            catch (Exception ex) { bad = ex; }
        });
        th.SetApartmentState(ApartmentState.STA); th.Start(); th.Join();
        Check(bad == null && same, "work posted back keeps the screen's scale", bad?.Message);
        Check(task, "a finished file job keeps it too");
    }

    static void GroupStoreTests()
    {
        var b = new GroupBox("groups-file");
        try
        {
            string text = File.ReadAllText(Groups.File_);
            Check(Groups.Pack(Groups.Parse(text)) == text && Groups.Parse(text).List.Count == 3, "groups file: read and written the same");
            string more = text + "Z\tsomething newer\r\n";
            Check(Groups.Pack(Groups.Parse(more)).Contains("Z\tsomething newer") && Groups.Parse("S\tnobody\tWord\tx\r\nG\r\nG\ta\tName\tC:\\x\r\nS\ta\tOdd\tx\r\nS\ta\t99\tx\r\nS\ta\tWord\t\r\n").List.Single().Signs.Count == 0, "groups file: odd lines do no harm");
            // the settings know nothing of groups, so an older Refill reads and saves them as always
            b.St.Save(); string ini = File.ReadAllText(Paths.SettingsFile);
            Check(ini.IndexOf("CSCI", StringComparison.Ordinal) < 0 && Settings.Load().UniFolder == b.Uni, "groups file: settings.ini is as it was");
            Settings.Load().Save(); Check(File.ReadAllText(Groups.File_) == text, "groups file: saving the settings leaves it alone");
            string zip = Path.Combine(b.Dir, "b.zip"); Check(Backup.Save(zip) == null, "groups file: backed up");
            using (var z = System.IO.Compression.ZipFile.OpenRead(zip)) Check(z.GetEntry("groups.txt") != null, "groups file: is in the backup");
            // a file that can't be read is never saved over
            using (new FileStream(Groups.File_, FileMode.Open, FileAccess.Read, FileShare.None)) Check(!Groups.Change(d => { d.List.Clear(); return true; }), "groups file: locked: nothing is changed");
            Check(File.ReadAllText(Groups.File_) == text, "groups file: and it is still whole");
            // moving a group's folder, and a file he is asked about
            string f = Put(Path.Combine(b.St.FilesRoot, "Documents"), "Q.pdf"), to = Path.Combine(b.Dir, "Else", "Q.pdf");
            Groups.Ask(f, new[] { b.Math.Id }); Directory.CreateDirectory(Path.GetDirectoryName(to)); File.Move(f, to); Groups.Moved(f, to);
            Check(Groups.Asks().Single().Path == to, "questions: follow the file");
            string inside = Path.Combine(b.Math.Folder, "Q.pdf"); Directory.CreateDirectory(b.Math.Folder); File.Move(to, inside); Groups.Moved(to, inside);
            Check(Groups.Asks().Count == 0, "questions: gone once it is in a group");
            Groups.Moved(b.Uni, Path.Combine(b.Dir, "School")); Check(Groups.Load().ById(b.Csci.Id).Folder == Path.Combine(b.Dir, "School", "CSCI 211"), "groups file: a folder that moved keeps its group");
            Check(b.Csci.Sentence() == "Files that say CSCI 211, mostly from Blackboard." && b.Receipts.Sentence().StartsWith("PDFs that say invoice"), "groups: one plain sentence", b.Receipts.Sentence());
            var pages = FindText.ReadStart(GroupPdf(b.Dir, "Long.pdf", "alpha", "beta", "gamma"), CancellationToken.None);
            Check(pages.Count == 2 && pages[0].Contains("alpha") && pages[1].Contains("beta"), "first pages: in reading order, two at most", string.Join("|", pages));
            Check(string.Join(",", ClassSort.CoursesIn("CSCI 211/212, then math111 and IMG 204")) == "CSCI 211,CSCI 212,MATH 111", "every class in a text", string.Join(",", ClassSort.CoursesIn("CSCI 211/212, then math111 and IMG 204")));
        }
        finally { b.Away(); }
    }
}
