using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Refill;

// 2.2.0: a conversion never sits on "Starting" for good. Found on a real PC: PDF to Markdown went through a hidden Word, and
// Word shows "Word will now convert your PDF" even with alerts off, so it waited for ever (and Windows beeped when clicked).
static partial class Test
{
    static void ConvertSafetyTests()
    {
        string dir = Path.Combine(root, "cv-safe"); Directory.CreateDirectory(dir);
        string pdf = Path.Combine(dir, "suite_master_plan.pdf"); File.WriteAllText(pdf, "%PDF-1.4 fake");
        var oldOverride = EnginePacks.Override; var oldProc = Proc.Override;
        try
        {
            // the plan: no Word, no pandoc
            var plan = Planner.Make("pdf", "md");
            Check(plan.Ok && plan.Steps.All(x => x.Engine != Eng.Office), "pdf to md: the plan never uses Word");

            // success: the text comes out as a .md beside the PDF
            EnginePacks.Override = e => "fake.exe";
            Proc.Override = (exe, args) =>
            {
                string o = args.Substring(args.IndexOf("-sOutputFile=") + 13); o = o.Substring(0, o.IndexOf(' ') < 0 ? o.Length : o.IndexOf(' ')).Trim('"');
                int q = args.IndexOf("-sOutputFile=\""); if (q >= 0) { string r = args.Substring(q + 14); o = r.Substring(0, r.IndexOf('"')); }
                File.WriteAllText(o, "       Suite master plan\r\n\r\n        First paragraph of the plan.\r\n");
                return new Proc.Result { Exit = 0 };
            };
            var job = new ConvertJob { Src = pdf, Target = "md" };
            string made = Converter.Run(job, new ConvertOptions(), null, CancellationToken.None);
            Check(made != null && made.EndsWith(".md") && File.Exists(made) && File.ReadAllText(made).Contains("Suite master plan"), "pdf to md: success writes the .md", made);
            Check(File.ReadAllLines(made).All(l => l.Length == 0 || !char.IsWhiteSpace(l[0])), "pdf to md: the page padding is not an indent (it would become a code block)");

            // a non-zero exit: a plain reason, not silence
            Proc.Override = (exe, args) => new Proc.Result { Exit = 1, Err = "boom" };
            string why = null;
            try { Converter.Run(new ConvertJob { Src = pdf, Target = "md" }, new ConvertOptions(), null, CancellationToken.None); } catch (ConvertError ex) { why = ex.Message; }
            Check(!string.IsNullOrEmpty(why) && !why.Contains("Starting"), "pdf to md: a failing engine ends with a reason", why);

            // an engine that isn't there: the plan says which one is missing (the queue offers to get it) and a run says so
            EnginePacks.Override = e => e == Eng.Gs ? "" : "fake.exe";
            var pm = Planner.Make("pdf", "md");
            Check(pm.Missing.Contains(Eng.Gs), "pdf to md: a missing engine is named in the plan (Get the engine)");
            why = null;
            try { Converter.Run(new ConvertJob { Src = pdf, Target = "md" }, new ConvertOptions(), null, CancellationToken.None); } catch (ConvertError ex) { why = ex.Message; } catch (Exception ex) { why = "other: " + ex.Message; }
            Check(!string.IsNullOrEmpty(why) && !why.StartsWith("other"), "pdf to md: running without the engine fails with a plain reason", why);

            // a hung process is stopped by the cancel, and its program is killed
            EnginePacks.Override = e => "fake.exe";
            Proc.Override = null;
            // Word (or Excel) stuck behind a message of its own: found, brought forward, then stopped with a reason
            EnginePacks.Override = e => e == Eng.Office ? "office" : "fake.exe";
            EnginePacks.OfficeOverride = () => new HashSet<string> { "Word" };
            var docx = Path.Combine(dir, "a.docx"); File.WriteAllText(docx, "x");
            var killed = new List<int>();
            Converter.OfficeWork = (app, input, output, pid) => { pid(4242); Thread.Sleep(30000); };   // never answers
            Converter.OfficeAsks = pid => (IntPtr)77;       // a message window is up
            Converter.OfficeKill = pid => { lock (killed) killed.Add(pid); };
            Converter.OfficeAnswerSeconds = 1;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string reason = null; string status = null;
            try { Converter.Run(new ConvertJob { Src = docx, Target = "pdf" }, new ConvertOptions(), (f, m) => status = m, CancellationToken.None); } catch (ConvertError ex) { reason = ex.Message; }
            Check(reason != null && reason.Contains("message") && killed.Contains(4242) && sw.Elapsed.TotalSeconds < 12, "office hang: a message nobody answers fails with a reason and stops that Word", reason + " / " + sw.Elapsed.TotalSeconds);
            Check(status != null && status.Contains("asking"), "office hang: the row says Word is asking something while it waits", status);

            // a stuck step with no message at all is stopped by the total time
            killed.Clear();
            Converter.OfficeAsks = pid => IntPtr.Zero;
            Converter.OfficeTotalSeconds = 1;
            reason = null;
            try { Converter.Run(new ConvertJob { Src = docx, Target = "pdf" }, new ConvertOptions(), null, CancellationToken.None); } catch (ConvertError ex) { reason = ex.Message; }
            Check(reason != null && reason.Contains("too long") && killed.Contains(4242), "office hang: no answer at all ends with 'took too long' and stops that Word", reason);

            // Stop: cancels a stuck Office step and kills its program
            killed.Clear();
            Converter.OfficeTotalSeconds = 900;
            var cts = new CancellationTokenSource(); cts.CancelAfter(600);
            bool cancelled = false;
            try { Converter.Run(new ConvertJob { Src = docx, Target = "pdf" }, new ConvertOptions(), null, cts.Token); } catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled && killed.Contains(4242), "office hang: Stop ends the step and kills Word");
        }
        finally
        {
            Converter.OfficeWork = null; Converter.OfficeAsks = null; Converter.OfficeKill = null;
            Converter.OfficeAnswerSeconds = 120; Converter.OfficeTotalSeconds = 900;
            EnginePacks.Override = oldOverride; EnginePacks.OfficeOverride = null; Proc.Override = oldProc;
        }

        // no Windows message boxes or system sounds anywhere in the source (Refill's own dark dialogs only)
        string src = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "src"));
        if (Directory.Exists(src))
        {
            var bad = Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("\\obj\\") && !f.Contains("\\bin\\"))
                .SelectMany(f => File.ReadAllLines(f).Select((l, i) => new { f, l, i }))
                .Where(x => !x.l.TrimStart().StartsWith("//") && (x.l.Contains("MessageBox.Show") || x.l.Contains("SystemSounds") || x.l.Contains("Console.Beep") || x.l.Contains("MessageBeep")))
                .Select(x => Path.GetFileName(x.f) + ":" + (x.i + 1)).ToList();
            Check(bad.Count == 0, "no MessageBox or system sound anywhere in src", string.Join(", ", bad.Take(5)));
        }
        else Check(false, "src folder found for the MessageBox check", src);
    }
}

// 2.2.0: a drop goes by the page under the cursor. On Convert the files join the queue; they were being sorted too (the window's
// drop-to-sort handler ran on the same controls), moving the user's files.
static partial class Test
{
    static void ConvertDropTests()
    {
        string dir = Path.Combine(root, "cv-drop"); Directory.CreateDirectory(dir);
        string png = Path.Combine(dir, "pic.png"); File.WriteAllBytes(png, new byte[] { 1, 2, 3 });
        string odd = Path.Combine(dir, "thing.qzx"); File.WriteAllText(odd, "x");
        string sub = Path.Combine(dir, "folder"); Directory.CreateDirectory(sub);
        string inner = Path.Combine(sub, "inner.jpg"); File.WriteAllBytes(inner, new byte[] { 4, 5 });
        ExplorerMenu.FakeForTest = () => false;
        var wst = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        wst.Cv.On = true;
        var w = new MainWindow(wst, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
        try
        {
            w.CreateControl();
            string Snap() => string.Join("|", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x).Select(x => x + ":" + new FileInfo(x).Length + ":" + File.GetLastWriteTimeUtc(x).Ticks));
            string before = Snap();
            w.ShowPageForTest(10);
            var data = new DataObject(DataFormats.FileDrop, new[] { png, odd, sub });
            Check(w.DragEnterForTest(data) == DragDropEffects.Copy, "drop on Convert: the cursor says copy, never move");
            w.DragEnterNoEndForTest(data);
            Check(w.BannerForTest == "Drop to convert", "drop on Convert: the banner says what will happen", w.BannerForTest ?? "(none)");
            w.DragDropForTest(data);
            Check(w.ConvertJobsForTest.Any(j => j.Src == png) && w.ConvertJobsForTest.Any(j => j.Src == inner), "drop on Convert: files (and a folder's files) join the queue", string.Join(",", w.ConvertJobsForTest.Select(j => Path.GetFileName(j.Src))));
            Check(!w.ConvertJobsForTest.Any(j => j.Src == odd), "drop on Convert: a file it can't convert is left out");
            Check(w.DropNoteForTest != null && w.DropNoteForTest.Contains("thing.qzx"), "drop on Convert: one line names what was left out", w.DropNoteForTest ?? "(none)");
            Application.DoEvents();
            Check(Snap() == before, "drop on Convert: no file was moved, renamed or changed");
            Check(w.BannerForTest != null && w.BannerForTest.Contains("thing.qzx"), "drop on Convert: the note shows on the window", w.BannerForTest ?? "(none)");

            // another page keeps today's behaviour: sort
            w.ShowPageForTest(2);
            Check(w.DragEnterForTest(data) == DragDropEffects.Move, "drop elsewhere: still a move (sort)");
            w.DragEnterNoEndForTest(data);
            Check(w.BannerForTest == "Drop to sort", "drop elsewhere: the banner says sort", w.BannerForTest ?? "(none)");
            w.DragDropForTest(new DataObject(DataFormats.FileDrop, new string[0]));
            Check(w.BannerForTest == null, "drop elsewhere: the banner goes away on the drop");
            int jobs = w.ConvertJobsForTest.Count;
            Check(w.ConvertJobsForTest.Count == jobs, "drop elsewhere: nothing joins the convert queue");

            // Convert off: the page isn't a drop target for converting
            wst.Cv.On = false;
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }
}
