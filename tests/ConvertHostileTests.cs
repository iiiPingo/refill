using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Refill;

// Converting a file someone sent you must not run its macros, close the PowerPoint you are working in, or pull other
// files into the result. Office is played by the stand-ins below, so this runs without Office installed.
static partial class Test
{
    public sealed class FakeOffice
    {
        public int Security = 1, SecurityAtOpen = -1, Quits, Closed;
        public bool RefuseSecurity;
        public string Opened;
        public Action OnSave;
        public readonly FakeDocs Docs;
        public FakeOffice() { Docs = new FakeDocs(this); }
        public int AutomationSecurity { get => Security; set { if (RefuseSecurity) throw new InvalidOperationException("no"); Security = value; } }
        public object DisplayAlerts { get; set; } = 2;
        public object Visible { get; set; } = 0;
        public FakeDocs Documents => Docs;
        public FakeDocs Workbooks => Docs;
        public FakeDocs Presentations => Docs;
        public void Quit() => Quits++;
    }

    public sealed class FakeDocs
    {
        readonly FakeOffice app;
        public readonly List<FakeDoc> List = new List<FakeDoc>();
        public FakeDocs(FakeOffice a) { app = a; }
        public int Count => List.Count;
        public FakeDoc Item(int i) => List[i - 1];
        FakeDoc Add(string file) { app.Opened = file; app.SecurityAtOpen = app.Security; var d = new FakeDoc(app, Path.GetFileName(file)); List.Add(d); return d; }
        public FakeDoc Open(string file, bool confirm, bool readOnly, bool recent) => Add(file);   // Word
        public FakeDoc Open(string file, int links, bool readOnly) => Add(file);                     // Excel
        public FakeDoc Open(string file, int readOnly, int untitled, int window) => Add(file);      // PowerPoint
    }

    public sealed class FakeDoc
    {
        readonly FakeOffice app;
        public string Name { get; }
        public FakeDoc(FakeOffice a, string name) { app = a; Name = name; }
        void Save(string output) { app.OnSave?.Invoke(); File.WriteAllText(output, "made"); }
        public void SaveAs2(string output, int format) => Save(output);
        public void SaveAs(string output, int format) => Save(output);
        public void ExportAsFixedFormat(int type, string output) => Save(output);
        public void Close() { app.Closed++; app.Docs.List.Remove(this); }
        public void Close(int save) => Close();
        public void Close(bool save) => Close();
    }

    static void ConvertHostileTests()
    {
        string dir = Path.Combine(root, "cv-hostile"); Directory.CreateDirectory(dir);
        var oldEngines = EnginePacks.Override; var oldApps = EnginePacks.OfficeOverride;
        var start = Converter.OfficeStart; var running = Converter.PowerPointRunning; var users = Converter.UsersPowerPoint; var kill = Converter.OfficeKill;
        try
        {
            EnginePacks.Override = e => e == Eng.Office ? "office" : "fake.exe";
            EnginePacks.OfficeOverride = () => new HashSet<string> { "Word", "Excel", "PowerPoint" };
            Converter.PowerPointRunning = () => false;
            Converter.UsersPowerPoint = pid => false;
            FakeOffice office = null;
            Converter.OfficeStart = app => office;
            Func<string, string> source = name => { string f = Path.Combine(dir, name); File.WriteAllText(f, "x"); return f; };
            Func<string, CancellationToken, string> toPdf = (file, ct) => Converter.Run(new ConvertJob { Src = file, Target = "pdf" }, new ConvertOptions(), null, ct);
            Func<string, string> why = file => { try { toPdf(file, CancellationToken.None); return null; } catch (ConvertError ex) { return ex.Message; } };

            foreach (var name in new[] { "letter.doc", "sums.xls", "slides.ppt" })
            {
                office = new FakeOffice();
                string made = toPdf(source(name), CancellationToken.None);
                Check(office.SecurityAtOpen == 3 && File.Exists(made), "macros: off before " + name + " is opened", "AutomationSecurity " + office.SecurityAtOpen);
                office = new FakeOffice { RefuseSecurity = true };
                string reason = why(source(name));
                Check(office.Opened == null && reason != null && reason.Contains("macros"), "macros: " + name + " stays shut if they can't be turned off", reason);
            }

            string deck = source("deck.pptx");
            office = new FakeOffice();
            toPdf(deck, CancellationToken.None);
            Check(office.Quits == 1 && office.Closed == 1, "PowerPoint: the one Refill started is closed again");

            office = new FakeOffice();
            Converter.PowerPointRunning = () => true;
            toPdf(deck, CancellationToken.None);
            Check(office.Quits == 0 && office.Closed == 1, "PowerPoint: one that was already running is left open");
            Check(office.AutomationSecurity == 1 && Equals(office.DisplayAlerts, 2), "PowerPoint: its settings are put back as they were");
            Converter.PowerPointRunning = () => false;

            office = new FakeOffice { Visible = -1 };
            toPdf(deck, CancellationToken.None);
            Check(office.Quits == 0, "PowerPoint: a window on screen means it is left open");

            office = new FakeOffice();
            office.OnSave = () => office.Docs.List.Add(new FakeDoc(office, "mine.pptx"));
            toPdf(deck, CancellationToken.None);
            Check(office.Quits == 0 && office.Docs.List.Single().Name == "mine.pptx", "PowerPoint: a file opened while converting stays open");

            office = new FakeOffice();
            var mine = new FakeDoc(office, "deck.pptx"); office.Docs.List.Add(mine);
            toPdf(deck, CancellationToken.None);
            Check(office.Opened != deck && office.Docs.List.Single() == mine && office.Quits == 0, "PowerPoint: a file you have open is converted from a copy and stays open", office.Opened);

            // Stop while the user's own PowerPoint is busy: it isn't killed, and nothing appears beside the file later
            office = new FakeOffice { Visible = -1 };
            var gate = new ManualResetEvent(false); var saved = new ManualResetEvent(false);
            office.OnSave = () => { gate.WaitOne(10000); saved.Set(); };
            var killed = new List<int>(); Converter.OfficeKill = pid => { lock (killed) killed.Add(pid); };
            string slow = source("slow.pptx");
            var cts = new CancellationTokenSource(); cts.CancelAfter(600);
            bool stopped = false;
            try { toPdf(slow, cts.Token); } catch (OperationCanceledException) { stopped = true; }
            gate.Set(); saved.WaitOne(10000); Thread.Sleep(300);
            Check(stopped && killed.Count == 0 && office.Quits == 0, "PowerPoint: Stop never ends the user's own");
            Check(!File.Exists(Path.ChangeExtension(slow, ".pdf")), "PowerPoint: a stopped job leaves no file behind");

            HostilePandoc(dir);
        }
        finally
        {
            EnginePacks.Override = oldEngines; EnginePacks.OfficeOverride = oldApps;
            Converter.OfficeStart = start; Converter.PowerPointRunning = running; Converter.UsersPowerPoint = users; Converter.OfficeKill = kill;
        }
    }

    // needs a real pandoc: REFILL_TEST_PANDOC (CI sets it) or one on PATH
    static void HostilePandoc(string dir)
    {
        string exe = Environment.GetEnvironmentVariable("REFILL_TEST_PANDOC");
        if (string.IsNullOrEmpty(exe)) exe = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .SelectMany(p => new[] { "pandoc.exe", "pandoc" }.Select(n => { try { return Path.Combine(p.Trim('"'), n); } catch { return ""; } }))
            .FirstOrDefault(File.Exists);
        if (exe == null) { Skipped("pandoc: hostile documents", "pandoc isn't installed"); return; }
        EnginePacks.Override = e => e == Eng.Pandoc ? exe : "";
        string box = Path.Combine(dir, "box"), sub = Path.Combine(box, "doc folder صور"); Directory.CreateDirectory(sub);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");
        File.WriteAllBytes(Path.Combine(sub, "my pic é.png"), png);
        File.WriteAllBytes(Path.Combine(box, "private.png"), png.Concat(new byte[] { 0 }).ToArray());
        File.WriteAllText(Path.Combine(box, "secret.txt"), "TOPSECRET");
        Func<string, string, string> convert = (name, to) => Converter.Run(new ConvertJob { Src = Path.Combine(sub, name), Target = to }, new ConvertOptions(), null, CancellationToken.None);

        File.WriteAllText(Path.Combine(sub, "a.rst"), "Hello\n\n.. include:: ../secret.txt\n", new UTF8Encoding(false));
        string txt = File.ReadAllText(convert("a.rst", "txt"));
        Check(txt.Contains("Hello") && !txt.Contains("TOPSECRET"), "pandoc: an include can't pull another file in", txt);

        // pictures: the one beside the document goes along (into the Word file, then back out), the one above it doesn't
        File.WriteAllText(Path.Combine(sub, "b.md"), "![mine](<my pic é.png>)\n\n![a](../private.png) ![b](%2e%2e/private.png) ![c](" + Path.Combine(box, "private.png").Replace('\\', '/') + ")\n", new UTF8Encoding(false));
        string docx = convert("b.md", "docx");
        string back = Converter.Run(new ConvertJob { Src = docx, Target = "md" }, new ConvertOptions(), null, CancellationToken.None);
        string media = Path.Combine(sub, Path.GetFileNameWithoutExtension(back) + " files");
        var got = Directory.Exists(media) ? Directory.GetFiles(media, "*", SearchOption.AllDirectories) : new string[0];
        Check(got.Length == 1 && new FileInfo(got[0]).Length == png.Length, "pandoc: the picture beside the document goes along, nothing from elsewhere", got.Length + " in the Word file");

        File.WriteAllText(Path.Combine(sub, "c.md"), "---\ntitle: Book\ncover-image: ../private.png\n---\n\ntext\n", new UTF8Encoding(false));
        Check(File.Exists(convert("c.md", "epub")), "pandoc: a cover named inside the document doesn't stop an EPUB");

        File.WriteAllText(Path.Combine(sub, "d.html"), "<h1>Title</h1><p>text <img src=\"my%20pic%20%C3%A9.png\"></p>", new UTF8Encoding(false));
        Check(new[] { "md", "docx", "epub" }.All(to => File.Exists(convert("d.html", to))), "pandoc: Markdown, Word and EPUB still work from a web page");
    }
}
