using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Refill;

// The converter: formats, routes, presets, the built-in writers, OCR plumbing, scans, settings and the Convert page.
static partial class Test
{
    static void ConvertTests()
    {
        string cr = Path.Combine(root, "convert");
        Directory.CreateDirectory(cr);
        string keepData = Paths.DataDir;
        Paths.DataDir = Path.Combine(cr, "data");
        Directory.CreateDirectory(Paths.DataDir);
        // nothing is installed and nothing on this machine counts, unless a test says so
        var installed = new HashSet<Eng>();
        EnginePacks.Override = e => installed.Contains(e) ? "/fake/" + e : "";
        EnginePacks.OfficeOverride = () => new HashSet<string>();
        try
        {
            // ---- formats
            Check(Formats.Ext(@"C:\a\B.JPEG") == "jpeg" && Formats.FamilyOf("mp4") == Family.Video && Formats.FamilyOf("pdf") == Family.Pdf, "formats: endings and families");
            Check(Formats.Known("x.docx") && Formats.Known("x.heic") && !Formats.Known("x.zzz"), "formats: knows documents and phone photos, not made-up endings");
            Check(Formats.Best("heic") == "jpg" && Formats.Best("mkv") == "mp4" && Formats.Best("md") == "docx" || Formats.Best("md") == "pdf", "formats: the likely target first", Formats.Best("heic") + " " + Formats.Best("mkv") + " " + Formats.Best("md"));
            Check(!Formats.Targets("png").Contains("png") && Formats.Targets("png").Contains("pdf") && Formats.Targets("png").Contains(Planner.Searchable), "formats: a picture can become a PDF or searchable PDF, never itself");
            Check(Formats.Same("jpg", "jpeg") && Formats.Same("tif", "tiff"), "formats: jpg and jpeg are the same thing");
            Check(Formats.Ordered("pdf", true).IndexOf(Planner.Searchable) < 0 || Formats.Ordered("pdf", false).IndexOf(Planner.Searchable) <= Formats.Ordered("pdf", true).IndexOf(Planner.Searchable),
                  "formats: a scanned PDF (no text) offers Searchable sooner");
            string labels = string.Join(",", Formats.Ordered("mp4").Select(t => Formats.TargetLabel(t, "mp4")));
            Check(labels.IndexOf('\u2014') < 0 && labels.Length > 0, "formats: labels have no em dashes", labels);

            // ---- planner
            var p = Planner.Make("png", "jpg");
            Check(p.Ok && p.Steps.Count == 1 && p.Steps[0].Engine == Eng.BuiltIn && p.Missing.Count == 0, "planner: png to jpg needs nothing", p.ToString());
            p = Planner.Make("txt", "docx");
            Check(p.Ok && p.Steps.All(x => x.Engine == Eng.BuiltIn), "planner: text to Word is built in", p.ToString());
            p = Planner.Make("csv", "json");
            Check(p.Ok && p.Steps.All(x => x.Engine == Eng.BuiltIn), "planner: csv to json is built in", p.ToString());
            p = Planner.Make("srt", "vtt");
            Check(p.Ok && p.Steps.All(x => x.Engine == Eng.BuiltIn), "planner: subtitles srt to vtt are built in", p.ToString());
            p = Planner.Make("jpg", "pdf");
            Check(p.Ok && p.Steps.All(x => x.Engine == Eng.BuiltIn), "planner: a picture to PDF is built in", p.ToString());
            p = Planner.Make("mkv", "mp4");
            Check(p.Ok && p.Missing.Contains(Eng.Ffmpeg) && Planner.NeedsText(p).Contains("ffmpeg"), "planner: video needs ffmpeg, and says so plainly", Planner.NeedsText(p));
            p = Planner.Make("docx", "pdf");
            Check(p.Ok && p.Steps.Any(x => x.Engine == Eng.Soffice), "planner: without Office, Word to PDF uses LibreOffice", p.ToString());
            EnginePacks.OfficeOverride = () => new HashSet<string> { "Word", "Excel", "PowerPoint" };
            installed.Add(Eng.Office);
            p = Planner.Make("docx", "pdf");
            Check(p.Ok && p.Steps.Any(x => x.Engine == Eng.Office) && p.Missing.Count == 0, "planner: with Office installed, Word does it", p.ToString());
            EnginePacks.OfficeOverride = () => new HashSet<string>();
            installed.Remove(Eng.Office);
            p = Planner.Make("pdf", null, Presets.Get("pdfsmall"));
            Check(p.Ok && p.Steps.Any(x => x.Engine == Eng.Gs), "planner: making a PDF smaller uses Ghostscript", p.ToString());
            p = Planner.Make("zip", "7z");
            Check(p.Ok && p.Steps.Any(x => x.Engine == Eng.SevenZip), "planner: archives repack with 7-Zip", p.ToString());
            p = Planner.Make("png", "png");
            Check(!p.Ok && !string.IsNullOrEmpty(p.Error), "planner: same in and out is refused with a reason", p.Error ?? p.ToString());
            p = Planner.Make("png", Planner.Searchable);
            Check(p.Ok && p.Steps.Any(x => x.Engine == Eng.WinOcr), "planner: searchable PDF from a picture uses Windows OCR by default", p.ToString());
            p = Planner.Make("png", Planner.Searchable, null, true);
            Check(p.Ok && p.Steps.Any(x => x.Engine == Eng.Tesseract), "planner: with OCR+ on it uses Tesseract", p.ToString());

            // ---- presets and ffmpeg arguments
            Check(Presets.For("mp4").Any(x => x.Id == "discord") && Presets.For("pdf").Any(x => x.Id == "pdfsmall") && Presets.For("txt").Count == 0, "presets: offered by kind of file");
            int kbps = Presets.VideoKbps(Presets.Get("discord"), 60);
            Check(kbps > 100 && kbps * 60 / 8 < 10 * 1024, "presets: Discord's bitrate keeps a minute under 10 MB", kbps.ToString());
            string remux = Converter.FfmpegArgs("mkv", "mp4", null, new Converter.Probe { Seconds = 10, Video = "h264", Audio = "aac" });
            Check(remux.Contains("-c copy") || remux.Contains("-c:v copy"), "ffmpeg: mkv with h264 and aac is copied, not re-encoded", remux);
            string gif = Converter.FfmpegArgs("mp4", "gif", null, new Converter.Probe { Seconds = 5, Video = "h264" });
            Check(gif.Contains("palette"), "ffmpeg: GIFs use a palette", gif);

            // ---- built-in conversions, end to end
            string csv = Path.Combine(cr, "people.csv");
            File.WriteAllText(csv, "name;city\nAnas;RAK\n\"Sara, J\";Dubai\n");
            var job = new ConvertJob { Src = csv, Target = "json" };
            string outJson = Converter.Run(job, new ConvertOptions(), null, CancellationToken.None);
            string json = File.ReadAllText(outJson);
            Check(File.Exists(outJson) && json.Contains("\"city\"") && json.Contains("Sara, J") && Path.GetDirectoryName(outJson) == cr, "built in: csv with semicolons to json, beside the original", json);
            job = new ConvertJob { Src = outJson, Target = "csv" };
            string back = Converter.Run(job, new ConvertOptions(), null, CancellationToken.None);
            Check(File.ReadAllText(back).Contains("Anas"), "built in: and back to csv");
            string again = Converter.Run(new ConvertJob { Src = csv, Target = "json" }, new ConvertOptions(), null, CancellationToken.None);
            Check(again != outJson && File.Exists(outJson), "built in: never overwrites an earlier result", again);

            string srt = Path.Combine(cr, "film.srt");
            File.WriteAllText(srt, "1\r\n00:00:01,500 --> 00:00:03,000\r\nمرحبا\r\n\r\n2\r\n00:00:04,000 --> 00:00:05,250\r\nHi\r\n");
            string vtt = Converter.Run(new ConvertJob { Src = srt, Target = "vtt" }, new ConvertOptions(), null, CancellationToken.None);
            string vt = File.ReadAllText(vtt);
            Check(vt.StartsWith("WEBVTT") && vt.Contains("00:00:01.500 --> 00:00:03.000") && vt.Contains("مرحبا"), "built in: srt to vtt keeps times and Arabic", vt);

            string txt = Path.Combine(cr, "note.txt");
            File.WriteAllText(txt, "Hello\nالحلقة 3\n<&>");
            string docx = Converter.Run(new ConvertJob { Src = txt, Target = "docx" }, new ConvertOptions(), null, CancellationToken.None);
            byte[] z = File.ReadAllBytes(docx);
            string zs = Encoding.UTF8.GetString(z);
            Check(z.Length > 200 && z[0] == 'P' && z[1] == 'K' && zs.Contains("word/document.xml") && zs.Contains("&lt;&amp;&gt;") && zs.Contains("w:bidi"), "built in: text to Word makes a real docx (escaped, Arabic lines right to left)");

            string png = Path.Combine(cr, "pic.png");
            using (var b = new Bitmap(320, 200)) { using (var g = Graphics.FromImage(b)) { g.Clear(Color.White); g.FillRectangle(Brushes.Navy, 40, 40, 100, 60); } b.Save(png, ImageFormat.Png); }
            string jpg = Converter.Run(new ConvertJob { Src = png, Target = "jpg" }, new ConvertOptions(), null, CancellationToken.None);
            using (var j = Image.FromFile(jpg)) Check(j.RawFormat.Equals(ImageFormat.Jpeg) && j.Width == 320, "built in: png to jpg", jpg);
            string ico = Converter.Run(new ConvertJob { Src = png, Target = "ico" }, new ConvertOptions(), null, CancellationToken.None);
            byte[] ib = File.ReadAllBytes(ico);
            Check(ib.Length > 22 && ib[0] == 0 && ib[2] == 1 && ib[4] >= 5, "built in: picture to an icon with several sizes", ib.Length + "");
            string pdf = Converter.Run(new ConvertJob { Src = png, Target = "pdf" }, new ConvertOptions(), null, CancellationToken.None);
            string ps = Encoding.ASCII.GetString(File.ReadAllBytes(pdf));
            Check(ps.StartsWith("%PDF-") && ps.Contains("/DCTDecode") && ps.TrimEnd().EndsWith("%%EOF") && ps.Contains("startxref"), "built in: picture to PDF");

            // ---- OCR into a searchable PDF (the OCR itself is faked; Windows does it for real)
            Ocr.Override = (img, lang) =>
            {
                var pg = new OcrPage { Width = 320, Height = 200 };
                var line = new OcrLine(); line.Words.Add(new OcrWord { Text = "Invoice", X = 40, Y = 40, W = 100, H = 20 }); line.Words.Add(new OcrWord { Text = "فاتورة", X = 150, Y = 40, W = 80, H = 20 });
                pg.Lines.Add(line);
                return pg;
            };
            string spdf = Converter.Run(new ConvertJob { Src = png, Target = Planner.Searchable }, new ConvertOptions(), null, CancellationToken.None);
            string ss = Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(spdf));
            Check(Path.GetFileName(spdf).Contains("(searchable)") && ss.Contains("/ToUnicode") && ss.Contains("3 Tr") && ss.Contains("Identity-H"), "OCR: searchable PDF has a hidden Unicode text layer", Path.GetFileName(spdf));
            Check(ss.Contains("<0641>") || ss.Contains("0641"), "OCR: the Arabic letters are mapped so they copy out");
            string otxt = Converter.Run(new ConvertJob { Src = png, Target = "txt" }, new ConvertOptions(), null, CancellationToken.None);
            Check(File.ReadAllText(otxt).Contains("Invoice فاتورة"), "OCR: picture to text", File.ReadAllText(otxt));
            Ocr.Override = null;

            // ---- Markdown, both ways
            Check(Formats.Best("md") == "pdf" && Formats.Ordered("md")[0] == "pdf" && Formats.Ordered("markdown")[0] == "pdf", "markdown: PDF is the first pick for .md");
            Check(new[] { "pdf", "docx", "html", "txt", "epub" }.All(x => Formats.Ordered("md").Contains(x)), "markdown: offers PDF, Word, web page, text and EPUB", string.Join(",", Formats.Ordered("md")));
            Check(new[] { "docx", "html", "pdf", "txt", "png" }.All(x => Formats.Ordered(x).Contains("md")), "markdown: Word, web pages, PDFs, text and pictures (OCR) can become Markdown");
            p = Planner.Make("md", "html"); Check(p.Ok && p.Missing.Count == 0 && p.Steps.All(x => x.Engine == Eng.BuiltIn), "markdown: to a web page needs nothing", p.ToString());
            p = Planner.Make("md", "txt"); Check(p.Ok && p.Missing.Count == 0, "markdown: to text needs nothing", p.ToString());
            p = Planner.Make("md", "pdf"); Check(p.Ok && p.Steps[0].Op == "mdhtml" && p.Steps[1].Engine == Eng.Soffice && p.Missing.SequenceEqual(new[] { Eng.Soffice }), "markdown: to PDF without Office uses LibreOffice only (no pandoc)", p.ToString());
            p = Planner.Make("md", "docx"); Check(p.Ok && !p.Missing.Contains(Eng.Pandoc), "markdown: to Word without pandoc goes through the web page", p.ToString());
            installed.Add(Eng.Pandoc);
            p = Planner.Make("md", "docx"); Check(p.Ok && p.Steps.Single().Engine == Eng.Pandoc, "markdown: to Word uses pandoc when it's there", p.ToString());
            installed.Remove(Eng.Pandoc);
            p = Planner.Make("md", "epub"); Check(p.Ok && p.Steps.Single().Engine == Eng.Pandoc, "markdown: to EPUB uses pandoc", p.ToString());
            p = Planner.Make("docx", "md"); Check(p.Ok && p.Steps.Single().Engine == Eng.Pandoc, "markdown: Word to Markdown uses pandoc", p.ToString());
            p = Planner.Make("html", "md"); Check(p.Ok && p.Steps.Single().Engine == Eng.Pandoc, "markdown: web page to Markdown uses pandoc", p.ToString());
            p = Planner.Make("pdf", "md"); Check(p.Ok && p.Steps[0].Engine == Eng.Gs && p.Steps.Last().Engine == Eng.BuiltIn && p.Steps.Last().To == "md" && !p.Steps.Any(x => x.Engine == Eng.Office || x.Engine == Eng.Pandoc), "markdown: PDF to Markdown comes from the PDF's text (Ghostscript, then built in), never through Word", p.ToString());
            p = Planner.Make("txt", "md"); Check(p.Ok && p.Missing.Count == 0, "markdown: text to Markdown needs nothing", p.ToString());
            p = Planner.Make("jpg", "md"); Check(p.Ok && p.Steps.Single().Engine == Eng.WinOcr && p.Steps.Single().To == "md", "markdown: a picture's text (OCR) to Markdown", p.ToString());

            string md = Path.Combine(cr, "notes.md");
            File.WriteAllText(md, "# Plan\n\nSome **bold**, *italic*, `a<b` and [site](https://example.com) and [x](javascript:alert(1)).\n\n- one\n- two\n  - nested\n- [x] done\n\n1. first\n2. second\n\n> quote\n\n| Name | City |\n|---|:-:|\n| Anas | RAK |\n\n```cs\nvar x = 1 < 2;\n```\n\nالحلقة 3 جاهزة\n\n![pic](pic.png)\n");
            string html = Converter.Run(new ConvertJob { Src = md, Target = "html" }, new ConvertOptions(), null, CancellationToken.None);
            string h = File.ReadAllText(html);
            Check(h.Contains("<h1 dir=\"auto\">Plan</h1>") && h.Contains("<strong>bold</strong>") && h.Contains("<em>italic</em>") && h.Contains("<code>a&lt;b</code>")
                  && h.Contains("<a href=\"https://example.com\">site</a>"), "markdown to web page: headings, bold, italic, code and links", h);
            Check(!h.Contains("javascript:") && h.Contains("<ul>") && h.Contains("<li dir=\"auto\">nested</li>") && h.Contains("&#9745; done") && h.Contains("<ol>"),
                  "markdown to web page: lists, nested lists and task boxes; script links dropped");
            Check(h.Contains("<blockquote>") && h.Contains("<th dir=\"auto\">Name</th>") && h.Contains("text-align:center") && h.Contains("var x = 1 &lt; 2;") && h.Contains("class=\"language-cs\""),
                  "markdown to web page: quotes, tables and code blocks", h);
            Check(h.Contains("<p dir=\"auto\">الحلقة 3 جاهزة</p>") && h.Contains("<base href=\"file://") && h.Contains("<img src=\"pic.png\""), "markdown to web page: Arabic reads right to left, pictures beside the .md still load", h);
            string mtxt = Converter.Run(new ConvertJob { Src = md, Target = "txt" }, new ConvertOptions(), null, CancellationToken.None);
            string tt = File.ReadAllText(mtxt);
            Check(tt.Contains("Plan") && !tt.Contains("#") && tt.Contains("Some bold, italic, a<b and site (https://example.com)") && tt.Contains("[x] done") && tt.Contains("var x = 1 < 2;") && tt.Contains("Anas    RAK"),
                  "markdown to text: the formatting goes, the words stay", tt);
            string officeIn = null, officeApp = null;
            Converter.OfficeOverride = (app, input, output) => { officeApp = app; officeIn = File.ReadAllText(input); File.WriteAllText(output, "%PDF-1.4 fake"); };
            EnginePacks.OfficeOverride = () => new HashSet<string> { "Word" };
            installed.Add(Eng.Office);
            string mpdf = Converter.Run(new ConvertJob { Src = md, Target = "pdf" }, new ConvertOptions(), null, CancellationToken.None);
            Check(Path.GetFileName(mpdf) == "notes.pdf" && officeApp == "Word" && officeIn != null && officeIn.Contains("<h1 dir=\"auto\">Plan</h1>"), "markdown to PDF: Word prints the web page Refill made, no download", Path.GetFileName(mpdf));
            string mdocx = Converter.Run(new ConvertJob { Src = md, Target = "docx" }, new ConvertOptions(), null, CancellationToken.None);
            Check(File.Exists(mdocx) && Path.GetExtension(mdocx) == ".docx", "markdown to Word: through Word when pandoc isn't there");
            installed.Remove(Eng.Office);
            EnginePacks.OfficeOverride = () => new HashSet<string>();
            Converter.OfficeOverride = null;
            string ttxt = Path.Combine(cr, "plain.txt");
            File.WriteAllText(ttxt, "# not a heading\nprice *5* and 2_000\n\nnext");
            string tmd = Converter.Run(new ConvertJob { Src = ttxt, Target = "md" }, new ConvertOptions(), null, CancellationToken.None);
            string tm = File.ReadAllText(tmd);
            Check(tm.Contains("\\# not a heading") && tm.Contains("\\*5\\*") && Markdown.ToText(tm).Contains("price *5* and 2_000"), "text to Markdown: nothing turns into formatting by accident", tm);
            Ocr.Override = (img, lang) => { var pg = new OcrPage { Width = 10, Height = 10 }; var ln = new OcrLine(); ln.Words.Add(new OcrWord { Text = "Total:" }); ln.Words.Add(new OcrWord { Text = "*20*" }); pg.Lines.Add(ln); return pg; };
            string omd = Converter.Run(new ConvertJob { Src = png, Target = "md" }, new ConvertOptions(), null, CancellationToken.None);
            Check(Path.GetExtension(omd) == ".md" && File.ReadAllText(omd).Contains("Total: \\*20\\*"), "picture to Markdown: the text read from it", File.ReadAllText(omd));
            Ocr.Override = null;

            // ---- scans: corners found on a tilted page, then straightened
            string photo = Path.Combine(cr, "page.jpg");
            using (var b = new Bitmap(800, 600))
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.Clear(Color.FromArgb(60, 50, 40));
                    g.FillPolygon(Brushes.WhiteSmoke, new[] { new Point(150, 80), new Point(650, 120), new Point(620, 540), new Point(120, 500) });
                    g.DrawString("Text", new Font("DejaVu Sans", 30), Brushes.Black, 300, 280);
                }
                b.Save(photo, ImageFormat.Jpeg);
            }
            using (var b = ImageIo.Load(photo))
            {
                var q = Scan.FindCorners(b);
                bool near(PointF a, float x, float y) => Math.Abs(a.X - x) < 25 && Math.Abs(a.Y - y) < 25;
                Check(q.Length == 4 && near(q[0], 150, 80) && near(q[1], 650, 120) && near(q[2], 620, 540) && near(q[3], 120, 500), "scan: finds the page's four corners", string.Join(" ", q.Select(c => (int)c.X + "," + (int)c.Y)));
                using (var flat = Scan.Warp(b, q))
                using (var clean = Scan.Clean(flat, ScanMode.BlackWhite))
                {
                    Check(flat.Width > 450 && flat.Height > 380 && flat.Width < 560, "scan: straightened to the page's own size", flat.Width + "x" + flat.Height);
                    var c = clean.GetPixel(10, 10);
                    Check(c.R > 240 && c.G > 240, "scan: black and white turns the paper white", c.ToString());
                }
            }
            string scanPdf = Path.Combine(cr, "Scan.pdf");
            ScanWriter.Write(new List<ScanPage> { new ScanPage { File = photo }, new ScanPage { File = png } }, ScanMode.Grey, false, new ConvertOptions(), scanPdf, null, CancellationToken.None);
            string sp = Encoding.ASCII.GetString(File.ReadAllBytes(scanPdf));
            Check(sp.Contains("/Count 2"), "scan: two photos make a two-page PDF");
            string joined = PdfTools.Pictures(new[] { png, photo }, Path.Combine(cr, "joined.pdf"));
            Check(Encoding.ASCII.GetString(File.ReadAllBytes(joined)).Contains("/Count 2"), "PDF tools: pictures into one PDF");

            // ---- engines: unpinned downloads refuse, nothing runs
            var anyPack = new EnginePack { Id = "unpinned-test", Name = "Test pack", What = "", Url = "https://example.com/x.zip", Sha256 = "", Kind = PackKind.Zip, Exe = "x.exe" };
            string err = EnginePacks.Install(anyPack, null, CancellationToken.None);
            Check(err != null && !Directory.Exists(Path.Combine(EnginePacks.Root, anyPack.Id, "bin")), "engines: a pack without a checked fingerprint refuses to install", err);
            Check(EnginePacks.All.All(x => x.Url.StartsWith("https://")), "engines: every download is https");
            Check(EnginePacks.All.Count >= 9 && EnginePacks.All.All(EnginePacks.Pinned), "engines: every pack the Convert page offers has a checked fingerprint",
                string.Join(",", EnginePacks.All.Where(x => !EnginePacks.Pinned(x)).Select(x => x.Id)));
            Check(EnginePacks.All.All(x => x.What.IndexOf('\u2014') < 0 && x.Name.IndexOf('\u2014') < 0), "engines: no em dashes in what Settings shows");

            // ---- missing engine: a plain error, no crash
            string mkv = Path.Combine(cr, "clip.mkv");
            File.WriteAllBytes(mkv, new byte[100]);
            try { Converter.Run(new ConvertJob { Src = mkv, Target = "mp4" }, new ConvertOptions(), null, CancellationToken.None); Check(false, "missing engine: refused"); }
            catch (ConvertError ex) { Check(ex.Message.StartsWith("Needs"), "missing engine: says what it needs", ex.Message); }

            // ---- settings round trip
            string ini = Path.Combine(cr, "settings.ini");
            var st = new Settings();
            st.Cv.On = true; st.Cv.Explorer = true; st.Cv.OcrLang = "ar"; st.Cv.UseTesseract = true; st.Cv.JpgQuality = 77; st.Cv.ScanMode = ScanMode.BlackWhite; st.Cv.ScanOcr = false;
            st.Save(ini);
            var st2 = Settings.Load(ini);
            Check(st2.Cv.On && st2.Cv.Explorer && st2.Cv.OcrLang == "ar" && st2.Cv.UseTesseract && st2.Cv.JpgQuality == 77 && st2.Cv.ScanMode == ScanMode.BlackWhite && !st2.Cv.ScanOcr, "settings: converter choices survive a restart");
            var fresh = Settings.Load(Path.Combine(cr, "none.ini"));
            Check(!fresh.Cv.On && !fresh.Cv.Explorer && !fresh.Cv.UseTesseract && fresh.Cv.ScanOcr, "settings: the converter is off by default");

            // ---- the bridge for "Download and convert to..."
            Check(ConvertBridge.Targets(fresh, "a.csv").Count == 0 && ConvertBridge.AfterDownload(fresh, csv, "json") == null, "download hook: nothing while the converter is off");
            var bt = ConvertBridge.Targets(st2, "a.csv");
            string bout = bt.Contains("json") ? ConvertBridge.AfterDownload(st2, csv, "json") : null;
            Check(bt.Count > 0 && bt.Count <= 6 && bout != null && File.Exists(bout) && bout.EndsWith(".json"), "download hook: a finished csv becomes json beside it", string.Join(",", bt) + " " + bout);

            // ---- Explorer's Convert with Refill: the inbox
            ConvertInbox.Add(new[] { csv, txt });
            ConvertInbox.Add(new[] { png });
            var taken = ConvertInbox.Take();
            Check(taken.Count == 3 && taken[2] == png && ConvertInbox.Take().Count == 0, "Explorer: files arrive in order and are taken once");
            Check(ConvertInbox.FromArgs(new[] { "--convert", "a.png", "b.pdf" }).Count == 2 && ConvertInbox.FromArgs(new[] { "x" }).Count == 0, "Explorer: --convert reads the files after it");

            // ---- every format pair the page offers can be planned (nothing on the page is a dead end)
            var samples = new[] { "jpg", "png", "heic", "webp", "gif", "tif", "bmp", "svg", "mp4", "mkv", "mov", "webm", "avi", "mp3", "wav", "flac", "m4a", "ogg",
                                  "pdf", "docx", "doc", "odt", "rtf", "txt", "md", "html", "xlsx", "xls", "ods", "csv", "tsv", "json", "pptx", "odp", "epub", "srt", "vtt", "zip", "7z", "rar" };
            var dead = new List<string>();
            foreach (var ext in samples)
            {
                if (Formats.Info(ext) == null) continue;
                foreach (var t in Formats.Ordered(ext)) { var pl = Planner.Make(ext, t); if (!pl.Ok) dead.Add(ext + ">" + t + " (" + pl.Error + ")"); }
                foreach (var t in Formats.Ordered(ext, true)) { var pl = Planner.Make(ext, t); if (!pl.Ok && !dead.Contains(ext + ">" + t)) dead.Add(ext + ">" + t + " (" + pl.Error + ")"); }
            }
            Check(dead.Count == 0, "coverage: every target the page offers has a working plan", string.Join("; ", dead.Take(8)));
            Check(new[] { "flac", "ogg", "opus" }.All(x => Formats.Targets("mp4").Contains(x)) && Formats.TargetLabel("flac", "mp4").Contains("audio only"), "coverage: a video's sound can be saved as FLAC, OGG and Opus");
            Check(Formats.Targets("pdf").Contains("html") && Formats.Targets("xlsx").Contains("tsv") && Formats.Targets("xlsx").Contains("json") && Formats.Targets("csv").Contains("pdf"),
                  "coverage: PDF to web page, sheets to TSV and JSON, CSV to PDF");
            Check(!Formats.CanConvert("book.azw3") && !Formats.CanConvert("book.mobi") && Formats.WhyNot("book.azw3").Contains("EPUB") && Formats.WhyNot("x.zzz") != null,
                  "coverage: Kindle books aren't offered targets that can't work, and the reason says what to do", Formats.WhyNot("book.azw3"));
            Check(Formats.CanConvert("a.mp4") && Formats.WhyNot("a.mp4") == null, "coverage: a normal file has no reason not to convert");
            string tx = Path.Combine(cr, "plain.txt");
            File.WriteAllText(tx, "Hello <world>\nالحلقة 3\n");
            p = Planner.Make("txt", "html"); Check(p.Ok && p.Missing.Count == 0, "built in: text to a web page needs nothing", p.ToString());
            string th = File.ReadAllText(Converter.Run(new ConvertJob { Src = tx, Target = "html" }, new ConvertOptions(), null, CancellationToken.None));
            Check(th.Contains("Hello &lt;world&gt;") && th.Contains("الحلقة 3") && th.Contains("<html"), "built in: text to a web page, escaped, Arabic kept", th);

            // ---- presets, last choice, plain errors
            Check(Presets.Smaller("mp4")?.Id == "small" && Presets.Smaller("pdf")?.Id == "pdfsmall" && Presets.Smaller("jpg") != null && Presets.Smaller("txt") == null, "presets: Compress picks the right smaller preset per kind");
            Check(Presets.For("heic").Any(x => x.Id == "jpg") && Presets.For("webp").Any(x => x.Id == "jpg") && !Presets.For("jpg").Any(x => x.Id == "jpg"), "presets: HEIC and WebP get a one-click JPG, a JPG doesn't");
            Check(Presets.For("png").Any(x => x.Id == "imgpdf") && Presets.For("wav").Any(x => x.Id == "mp3") && !Presets.For("mp3").Any(x => x.Id == "mp3") && Presets.For("mov").Any(x => x.Id == "discord"),
                  "presets: pictures to PDF, audio to MP3, video for Discord");
            p = Planner.Make("heic", null, Presets.Get("jpg")); Check(p.Ok && p.Steps.Last().To == "jpg", "presets: HEIC to JPG plans", p.ToString());
            p = Planner.Make("png", null, Presets.Get("imgpdf")); Check(p.Ok && p.Missing.Count == 0, "presets: picture to PDF needs nothing", p.ToString());
            p = Planner.Make("wav", null, Presets.Get("mp3")); Check(p.Ok && p.Missing.Contains(Eng.Ffmpeg), "presets: audio to MP3 uses ffmpeg", p.ToString());
            var mediaPack = EnginePacks.Get("media");
            string md2 = EnginePacks.Dir(mediaPack);
            Directory.CreateDirectory(md2);
            File.WriteAllText(Path.Combine(md2, "ffmpeg.exe"), "x");
            File.WriteAllText(Path.Combine(md2, "path.txt"), "ffmpeg.exe");
            Check(!EnginePacks.Outdated(mediaPack), "engines: a copy installed before pins were kept counts as current");
            File.WriteAllText(Path.Combine(md2, "pin.txt"), mediaPack.Sha256);
            Check(!EnginePacks.Outdated(mediaPack), "engines: the pinned version installed needs no update");
            File.WriteAllText(Path.Combine(md2, "pin.txt"), new string('0', 64));
            Check(EnginePacks.Outdated(mediaPack), "engines: an older pinned version offers Update");
            EnginePacks.Remove(mediaPack);
            Check(!EnginePacks.Outdated(mediaPack), "engines: nothing installed, nothing to update");
            var lo = new ConvertOptions();
            lo.Remember("heic", "jpg", null); lo.Remember("mp4", null, "discord"); lo.Remember("bad,ext", "x", null);
            var sbo = new StringBuilder(); lo.Write(sbo);
            var lo2 = new ConvertOptions();
            foreach (var line in sbo.ToString().Split('\n')) { int eq = line.IndexOf('='); if (eq > 0) lo2.Read(line.Substring(0, eq), line.Substring(eq + 1).Trim()); }
            Check(lo2.LastFor("heic") == "jpg" && lo2.LastFor("mp4") == "@discord" && lo2.LastFor("txt") == null, "settings: the last choice per kind of file survives a restart", sbo.ToString());
            Check(!sbo.ToString().Contains("bad,ext"), "settings: odd endings are not written into the settings file");
            string ex1 = Converter.Explain("ffmpeg", "Permission denied"), ex2 = Converter.Explain("ffmpeg", "No space left on device"), ex3 = Converter.Explain("qpdf", "invalid password"), ex4 = Converter.Explain("ffmpeg", "Error while filtering: something odd");
            Check(ex1.Contains("permission") || ex1.Contains("allowed") || ex1.Contains("folder"), "errors: no permission is said plainly with what to do", ex1);
            Check(ex2.Contains("disk") || ex2.Contains("space"), "errors: a full disk is said plainly", ex2);
            Check(ex3.ToLowerInvariant().Contains("password"), "errors: a password problem is said plainly", ex3);
            Check(ex4.Contains("try another format") && ex4.Length < 260 && ex4.IndexOf('\u2014') < 0, "errors: anything else says what failed, what to do, and a short tail", ex4);

            // ---- the Convert page
            ExplorerMenu.FakeForTest = () => false;
            var wst = new Settings { FilesRoot = Path.Combine(cr, "Files"), WatchDownloads = false };
            var w = new MainWindow(wst, new History(Path.Combine(cr, "h.log")), new Snapshot(Path.Combine(cr, "s.txt"))) { forTest = true };
            w.CreateControl();
            // the black box: empty, the page shows the drop zone and nothing else; the format row paints the page under it
            Check(w.ConvertShowsDropForTest && !w.ConvertShowsListForTest && !w.ConvertShowsChipsForTest, "page: empty shows only the drop zone");
            Check(w.ConvertChipsForTest is ConvertFlow, "page: the format row paints the page's gradient, not a flat block");
            w.ConvertDropForTest.Over(true, 3);
            Check(w.ConvertDropForTest.Dragging && w.ConvertDropForTest.TitleForTest == "Let go to add 3 files", "page: dragging files lights the drop zone and counts them");
            w.ConvertDropForTest.Over(false);
            Check(!w.ConvertDropForTest.Dragging && w.ConvertDropForTest.TitleForTest == "Drop files to convert", "page: the drop zone settles when the drag leaves");
            Check(!w.NavShownForTest(10) && w.NavSlotForTest(9) == 9, "page: hidden while the converter is off, Settings stays put");
            wst.Cv.On = true;
            Check(w.NavShownForTest(10) && w.NavSlotForTest(10) == 9 && w.NavSlotForTest(9) == 10, "page: on, Convert sits above Settings");
            w.ConvertFiles(new[] { png, jpg });
            Check(w.ConvertJobsForTest.Count == 2, "page: dropped files are listed");
            var chips = w.ConvertChipsForTest.Controls.OfType<FlatBtn>().Select(b => b.Text).ToList();
            Check(chips.Count > 0, "page: format buttons appear for the picked files", string.Join(",", chips));
            Check(!w.ConvertShowsDropForTest && w.ConvertShowsListForTest && w.ConvertShowsChipsForTest, "page: files added, the queue takes the drop zone's place");
            Check(w.ConvertListForTest.Top >= w.ConvertChipsForTest.Bottom, "page: the list starts under the format buttons", w.ConvertChipsForTest.Bottom + " / " + w.ConvertListForTest.Top);
            w.ConvertFiles(new[] { png });
            Check(w.ConvertJobsForTest.Count == 2, "page: the same file twice is listed once");
            w.ConvertFiles(new[] { csv });
            Check(w.ConvertChipsForTest.Controls.OfType<FlatBtn>().Any(b => b.Text.Contains("JSON") || b.Text.Contains("Excel")), "page: the new file is picked, its buttons show", string.Join(",", w.ConvertChipsForTest.Controls.OfType<FlatBtn>().Select(b => b.Text)));
            // the queue bar: counts in words, Stop all stops what waits, Clear finished keeps failures
            var js = w.ConvertJobsForTest.ToList();
            Check(w.ConvertBarTextForTest.StartsWith("3 files"), "queue: the bar counts the files", w.ConvertBarTextForTest);
            js[0].Done = true; js[0].Out = js[0].Src + ".out";
            foreach (var j in js) j.Target = "pdf";
            js[1].Done = true; js[1].Error = "Couldn't read it. Try another format.";
            w.RefreshConvertForTest();
            Check(w.ConvertBarTextForTest.Contains("1 done") && w.ConvertBarTextForTest.Contains("1 failed"), "queue: the bar says what's done and what failed", w.ConvertBarTextForTest);
            w.ClearFinishedForTest();
            Check(w.ConvertJobsForTest.Count == 2 && w.ConvertJobsForTest.Any(j => j.Error != null), "queue: Clear finished keeps the failed one to retry", w.ConvertJobsForTest.Count + "");
            js[2].Status = "Waiting"; w.StopAllForTest();
            Check(js[2].Stopped && js[2].Done, "queue: Stop all stops what's still waiting");
            Check(w.ConvertBarTextForTest.Contains("stopped"), "queue: and says so", w.ConvertBarTextForTest);
            w.Dispose();
            ExplorerMenu.FakeForTest = null;
        }
        finally
        {
            EnginePacks.Override = null; EnginePacks.OfficeOverride = null; Ocr.Override = null;
            Paths.DataDir = keepData;
        }
    }
}

static partial class Test
{
    // pictures of the Convert page (empty, dragging, a queue, errors) in every theme and a few zooms, for checking it by eye
    static int RenderConvert(string outDir)
    {
        Directory.CreateDirectory(outDir);
        data = Path.Combine(root, "AppData"); Directory.CreateDirectory(data); Paths.DataDir = data;
        string src = Path.Combine(root, "Files"); Directory.CreateDirectory(src);
        System.Windows.Forms.Application.EnableVisualStyles();
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) AppFonts.UseInstalled("Lexend Medium", "Lexend");
        ExplorerMenu.FakeForTest = () => false;
        try
        {
            string png = Png(src, "holiday photo.png", 64, 48, false), mov = Put(src, "Clip from the match.mov", "v"), pdf = Put(src, "Lease agreement.pdf", "%PDF-1.4"), mobi = Put(src, "Old novel.mobi", "m");
            foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled, ThemeMode.Light })
            foreach (var zoom in mode == ThemeMode.Dark ? new[] { 100, 80, 125, 150 } : new[] { 100 })
            {
                string tag = mode.ToString().ToLowerInvariant() + "-" + zoom;
                var st = new Settings { FilesRoot = src, WatchDownloads = false };
                st.Cv.On = true;
                Theme.SetMode(mode);
                var w = new MainWindow(st, new History(Path.Combine(root, "h-" + tag + ".log")), new Snapshot(Path.Combine(root, "s-" + tag + ".txt"))) { forTest = true };
                if (zoom != 100) w.SetZoom(zoom);
                Shot(w, 10, Path.Combine(outDir, tag + "-1-empty.png"), false);
                if (zoom != 100) { w.Close(); Theme.Zoom = 1f; continue; }
                Shot(w, 10, Path.Combine(outDir, tag + "-2-drag.png"), false, () => w.ConvertDropForTest.Over(true, 3));
                w.ConvertDropForTest.Over(false);
                w.ConvertFiles(new[] { png, mov, pdf, mobi });
                Shot(w, 10, Path.Combine(outDir, tag + "-3-queue.png"), false);
                var jobs = w.ConvertJobsForTest;
                jobs[0].Target = "jpg"; jobs[0].Done = true; jobs[0].Out = Path.Combine(src, "holiday photo.jpg"); jobs[0].Status = "Done: holiday photo.jpg (12 KB to 8 KB)";
                jobs[1].Target = "mp4"; jobs[1].Running = true; jobs[1].Progress = 0.42; jobs[1].Status = "Converting… 42%";
                jobs[2].Target = "docx"; jobs[2].Done = true; jobs[2].Error = "LibreOffice couldn't convert this file. The PDF may be damaged."; jobs[2].Status = jobs[2].Error;
                w.RefreshConvertForTest();
                Shot(w, 10, Path.Combine(outDir, tag + "-4-states.png"), true);
                Theme.Zoom = 1f;
            }
            Console.WriteLine("rendered to " + outDir);
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally { ExplorerMenu.FakeForTest = null; Theme.SetMode(ThemeMode.Dark); }
    }
}
