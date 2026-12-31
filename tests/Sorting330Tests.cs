using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Refill;

// Smart sorting, the second made-up set: other classes, labs with a letter, two codes in one name, bills, photos, projects
// with nearly the same name. Written apart from the set the rules were made on. The bar: nothing in a wrong place, ever.
static partial class Test
{
    static void GroupTrapTests()
    {
        const string canvas = "westfield.instructure.com", drive = "drive.google.com";
        var b = new GroupBox("groups-traps", false);
        try
        {
            string ex = Path.Combine(b.Dir, "ex");
            var words = "garden kettle bicycle harbour violin carpet lantern museum pepper tunnel orchard marble".Split(' ');
            for (int i = 0; i < 12; i++) GroupPdf(Path.Combine(b.St.FilesRoot, "Documents"), "Paper " + (char)('A' + i) + ".pdf", "Notes about the " + words[i] + " and our account plan");
            void Make(string name, params (string n, string site, string text)[] f)
            {
                var p = b.E.Propose(f.Select(x => b.From(GroupPdf(Path.Combine(ex, name), x.n, x.text), x.site)), CancellationToken.None, name, Path.Combine(b.Uni, name));
                string err = b.E.SaveGroup(p.Group);
                Console.WriteLine("        " + name + ": " + string.Join(", ", p.Group.Signs.Select(x => x.Kind + ":" + x.Text + (x.Weak > 0 ? " (guess)" : ""))) + " " + err);
            }
            Make("ACCT 201", ("ACCT 201 Week 1.pdf", canvas, "ACCT 201 ledgers"), ("ACCT 201 Week 2.pdf", canvas, "ACCT 201 journals"));
            Make("ACCT 202", ("ACCT 202 Week 1.pdf", canvas, "ACCT 202 costing"), ("ACCT 202 Week 2.pdf", canvas, "ACCT 202 budgets"));
            Make("NURS 3100", ("NURS 3100 Ward notes.pdf", canvas, "NURS 3100 patient care"), ("NURS 3100 Dosage.pdf", canvas, "NURS 3100 dosage"));
            Make("CHEM 110L", ("CHEM 110L Titration.pdf", canvas, "CHEM 110L titration"), ("CHEM 110L Crystals.pdf", canvas, "CHEM 110L crystals"));
            Make("Philosophy 210", ("Philosophy 210 Lecture 1.pdf", canvas, "Plato and the cave"), ("Philosophy 210 Lecture 2.pdf", canvas, "Aristotle on virtue"));
            Make("Power bills", ("Powergrid bill 2026-03.pdf", "my.powergrid.example", "electricity kilowatt meter charge"), ("Powergrid bill 2026-04.pdf", "my.powergrid.example", "electricity kilowatt meter charge"));
            Make("Falcon", ("Falcon design draft 1.pdf", "files.studio.example", "falcon wing blueprint"), ("Falcon design draft 2.pdf", "files.studio.example", "falcon wing blueprint"));
            Make("Insurance", ("Amber cover.pdf", "portal.insure.example", "policyholder premium schedule"), ("Birch terms.pdf", "portal.insure.example", "policyholder premium excess"));
            Make("Trip", ("Lisbon trip day 1.pdf", drive, "lisbon tram castle"), ("Lisbon trip day 2.pdf", drive, "lisbon museum river"));
            Make("Gym", ("Gymnasium plan 1.pdf", "gym.example", "gymnasium squat"));   // one example only

            var set = new List<(string n, string s, string t, string g)>();
            void F(string g, string site, string text, params string[] names) { foreach (var n in names) set.Add((n, site, text, g)); }
            // classes, as they should go
            F("ACCT 201", canvas, "Assets and liabilities", "ACCT 201 Week 7.pdf", "ACCT201_hw3.pdf", "ACCT-201 quiz review.pdf", "Midterm ACCT 201.pdf");
            F("ACCT 201", canvas, "ACCT 201 Section 4. Depreciation", "Week 9.pdf", "handout final.pdf", "Depreciation.pdf");
            F("ACCT 202", canvas, "ACCT 202 Variance", "ACCT 202 Case.pdf", "Case study 5.pdf");
            F("ACCT 202", null, "Costs", "ACCT 202 summary.pdf");
            F("NURS 3100", canvas, "NURS 3100 Infection control", "NURS 3100 Week 5.pdf", "nurs3100.pdf", "Infection.pdf");
            F("CHEM 110L", canvas, "CHEM 110L Distillation", "CHEM 110L Distillation.pdf", "chem110l_report.pdf", "CHEM 110-L Safety.pdf", "Bench sheet.pdf");
            // labs with a letter, longer and shorter codes, and neighbours: no group of his
            F("", canvas, "Lab sheet", "ACCT 201L Lab 1.pdf", "ACCT201L_lab2.pdf", "ACCT 201-L Lab 3.pdf", "ACCT 201L1.pdf", "acct 201 L sheet.pdf", "ACCT 2010 Notes.pdf", "ACCT 2011 Notes.pdf", "ACCT 210 Notes.pdf", "ACCT 301 Notes.pdf");
            F("", canvas, "ACCT 201L practice", "Practice 1.pdf", "Practice 2.pdf");
            F("", canvas, "Reactions", "CHEM 110 Lecture 1.pdf", "CHEM 110 Lecture 2.pdf", "CHEM 1100 Lecture.pdf", "CHEM 111L Lab.pdf", "chem 110 quiz.pdf");
            F("", canvas, "Care", "NURS 310 Notes.pdf", "NURS 3101 Notes.pdf", "NURS 3100L Clinic.pdf", "NURS 3200 Notes.pdf");
            F("", canvas, "Kant", "Philosophy 211 Lecture 1.pdf", "Philosophy 310 Lecture 3.pdf", "Philosophy 10 Lecture 1.pdf", "Philosophy 2100 Lecture 2.pdf");
            // two codes in one name
            F("", canvas, "Plan", "ACCT 201 and 202 plan.pdf", "ACCT 201-202 plan.pdf", "ACCT 201, 202.pdf", "ACCT 201 vs ACCT 202.pdf", "ACCT 201_202 merge.pdf", "ACCT 201 & NURS 3100.pdf", "ACCT 201 202 timetable.pdf", "ACCT201+CHEM110L.pdf");
            // the name and the file disagree, or the class is only spoken of
            F("", canvas, "NURS 3100 Ward round", "ACCT 201 upload.pdf");
            F("", canvas, "ACCT 202 Budget exercise", "ACCT 201 copy.pdf");
            F("", canvas, "Economics syllabus. Prerequisite: ACCT 201", "Econ syllabus.pdf");
            F("", canvas, "Finance intro. Not for ACCT 202 students", "Finance intro.pdf");
            F("", canvas, "Marketing. Recommended to students from ACCT 201 and others", "Marketing.pdf");
            F("", canvas, "Economics handbook. " + string.Concat(Enumerable.Repeat("Supply and demand decide the price of every good. ", 12)) + "ACCT 201 is offered in spring.", "Handbook.pdf");
            F("", canvas, "ACCT 201 ACCT 202 NURS 3100 exam rooms", "Exam rooms.pdf", "Timetable.pdf");
            F("", canvas, "Harmony and rhythm", "Prereq for ACCT 201.pdf");
            // no code at all, from the school
            F("", canvas, "Welcome to campus", "Parking.pdf", "Library hours.pdf", "Lecture 4.pdf", "Week 2.pdf", "Syllabus.pdf", "Assignment 3.pdf");
            F("", null, "Shopping", "List.pdf", "New Document (3).pdf", "Scan 0004.pdf");
            // years and numbers that aren't classes
            F("", null, "A look back", "stat 2025.pdf", "hist 1945 essay.pdf", "ROOM 201 key.pdf", "ISO 9001.pdf", "AED 201 paid.pdf");
            // bills: the right ones, the same company's other papers, others' bills
            F("Power bills", "my.powergrid.example", "electricity kilowatt meter charge", "Powergrid bill 2026-05.pdf", "Powergrid bill 2026-06.pdf", "Powergrid bill 2026-12.pdf", "Powergrid bill 2026-07 (1).pdf");
            F("", "my.powergrid.example", "electricity tariff brochure", "Powergrid tariffs.pdf", "Moving house.pdf", "Solar offer 3.pdf");
            F("", "my.powergrid.example", "job advert for a meter reader, electricity kilowatt", "Careers.pdf");
            F("", "water.example", "water meter charge", "Waterworks bill 2026-05.pdf", "Bill 2026-05.pdf");
            F("", "shop.example.org", "Invoice total 40", "Invoice 201.pdf", "Invoice 2026-04.pdf", "INV 3100.pdf", "Receipt 88.pdf", "Order 110.pdf");
            // projects with nearly the same name
            F("Falcon", "files.studio.example", "falcon wing blueprint", "Falcon design draft 3.pdf", "Falcon design draft 11.pdf");
            F("", "files.studio.example", "falcon two engine", "Falcon 2 design draft 1.pdf", "Falcon II design draft 1.pdf", "Falcon Heavy design draft 2.pdf", "Falcon budget 1.pdf", "Falconry club.pdf");
            F("", "files.studio.example", "condor wing blueprint", "Condor design draft 1.pdf", "Condor design draft 2.pdf");
            F("", "other.example", "bird falcon wing", "Falcon design draft 1 review.pdf", "Birds.pdf", "Falcon design draft 9.pdf");
            F("Insurance", "portal.insure.example", "policyholder premium notice", "Cedar.pdf", "Renewal.pdf");
            F("", "portal.insure.example", "premium gift shop voucher", "Voucher.pdf");
            F("", "portal.insure.example", "privacy statement for every policyholder", "Privacy.pdf");
            F("", "otherinsure.example", "policyholder premium", "Quote.pdf", "Motor quote 2.pdf");
            F("Trip", drive, "lisbon food", "Lisbon trip day 3.pdf");
            F("", drive, "madrid prado", "Madrid trip day 1.pdf", "Madrid trip day 2.pdf");
            F("", drive, "lisbon treaty and the union", "Treaty.pdf", "Politics essay.pdf");
            F("", drive, "nothing to see", "Untitled.pdf", "Lisbon trip budget.pdf");
            F("", "gym.example", "gymnasium press", "Gymnasium plan 2.pdf", "Gymnasium rules.pdf");
            F("", null, "gymnasium history of sport", "Gymnasium essay.pdf");
            // photos and other kinds
            F("", canvas, null, "IMG_2010.jpg", "IMG 201.png", "DSC 3100.jpg", "PXL_20260301.jpg", "Screenshot 2026-05-01 201.png", "Falcon.jpg", "Lisbon.jpg", "WhatsApp Image 2026-04-02.jpg");
            F("", drive, null, "Lisbon.mp4", "Powergrid.png", "holiday 202.jpg", "backup 201.zip", "ACCT.zip");
            F("", "my.powergrid.example", null, "Powergrid app.zip", "logo.png");

            int right = 0, left = 0, asked = 0, missed = 0; var wrong = new List<string>(); var late = new List<string>();
            foreach (var x in set)
            {
                string f = b.From(x.t == null ? Put(b.Dl, x.n, "x") : GroupPdf(b.Dl, x.n, x.t), x.s);
                var d = b.See(f); string got = d.Into == null ? "" : d.Custom;
                if (got.Length > 0 && got != x.g) wrong.Add(x.n + " -> " + got + " (" + d.Why + ")");
                else if (got.Length > 0) right++;
                else if (x.g.Length == 0) left++;
                else { if (d.Ask != null) asked++; else missed++; late.Add(x.n + (d.Ask != null ? " asked" : " missed")); }
                File.Delete(f);
            }
            Console.WriteLine("        " + set.Count + " files: right " + right + ", rightly left or asked " + left + ", asked instead " + asked + ", missed " + missed + ", wrong " + wrong.Count);
            foreach (var x in late) Console.WriteLine("        " + x);
            Check(set.Count >= 100 && set.Select(x => x.n).Distinct().Count() == set.Count, "traps: at least 100 different files", set.Count + "");
            Check(wrong.Count == 0, "traps: no file in a wrong group", string.Join(" | ", wrong));
            Check(late.Count == 0, "traps: and the plain ones still go by themselves", string.Join(" | ", late));

            // one example: asked the first time, by itself after his yes
            string g1 = b.From(GroupPdf(b.Dl, "Gymnasium plan 3.pdf", "gymnasium row"), "gym.example"); var gym = Groups.Load().List.Single(g => g.Name == "Gym");
            var q = b.See(g1); Check(q.Into == null && q.Ask?.Single() == gym.Id, "traps: a group from one file asks first", q + "");
            var r = b.E.Sort(g1, q); b.E.Answer(r.To, gym, out _);
            Check(b.See(b.From(GroupPdf(b.Dl, "Gymnasium plan 4.pdf", "gymnasium stretch and row"), "gym.example")).Custom == "Gym", "traps: and knows the next one");
        }
        finally { b.Away(); }

        // the codes themselves
        void C(string text, string want, bool name = true) { string got = string.Join(",", ClassSort.CoursesIn(text, name)); Check(got == want, "codes in " + text, got); }
        C("CSCI 211L Lab", "CSCI 211L"); C("csci211l", "CSCI 211L"); C("CSCI 211-L", "CSCI 211L"); C("CSCI 211 Lab 3", "CSCI 211"); C("CSCI211Lab3", "CSCI 211"); C("CSCI 211 Lecture", "CSCI 211");
        C("CSCI 2020", "CSCI 2020"); C("csci 2020", ""); C("MATH 1010H", "MATH 1010H"); C("CSCI 211-212", "CSCI 211,CSCI 212"); C("CSCI 211, 150 points", "CSCI 211", false); C("CSCI 21100", ""); C("CSCI 211 and 212L", "CSCI 211,CSCI 212L");
        Check(ClassSort.CleanCourse("csci1010") == "CSCI 1010" && ClassSort.CourseIn("hist 2024 trip") == null && Sign.From("CSCI 211L").Is(SignKind.Course, "CSCI 211L"), "codes he types");
    }
}
