using System;
using System.Collections.Generic;
using System.Linq;

namespace Refill
{
    // One hop of a conversion: an engine turns one format into another. Most conversions are one hop; some take two
    // (Markdown to PDF goes Markdown -> Word -> PDF), with the middle file kept in a temp folder.
    sealed class Step
    {
        public Eng Engine;
        public string From, To, Op;
        public string App;   // for Office steps: Word, Excel or PowerPoint
        public Step(Eng e, string from, string to, string op = null) { Engine = e; From = from; To = to; Op = op; }
        public override string ToString() => Engine + ":" + From + ">" + To + (Op != null ? "(" + Op + ")" : "");
    }

    sealed class Plan
    {
        public List<Step> Steps = new List<Step>();
        public string Error;
        public Preset Preset;
        public string To;
        public bool Ok => Error == null && Steps.Count > 0;
        public IEnumerable<Eng> Needs => Steps.Select(s => s.Engine).Distinct();
        public List<Eng> Missing => Needs.Where(e => !EnginePacks.Has(e)).ToList();
        public override string ToString() => Error ?? string.Join(" ", Steps);
    }

    static class Planner
    {
        public const string Searchable = "pdf-ocr";   // a target, not an extension: a PDF with a hidden text layer

        static readonly HashSet<string> gdiReads = new HashSet<string> { "jpg", "jpeg", "jfif", "png", "bmp", "gif", "tif", "tiff", "ico" };
        static readonly HashSet<string> wicReads = new HashSet<string> { "heic", "heif", "webp", "avif", "dng" };   // Windows' own codecs
        static readonly HashSet<string> builtInWrites = new HashSet<string> { "jpg", "png", "bmp", "gif", "tiff", "ico" };
        static readonly HashSet<string> wordOpens = new HashSet<string> { "doc", "docx", "odt", "rtf", "txt", "html", "htm" };

        // Word, Excel and PowerPoint when installed, else LibreOffice
        static Step Office(string app, string from, string to)
        {
            bool ms = EnginePacks.OfficeApps.Contains(app);
            return new Step(ms ? Eng.Office : Eng.Soffice, from, to) { App = app };
        }

        static Plan One(Step s) { var p = new Plan(); p.Steps.Add(s); return p; }
        static Plan Two(Step a, Step b) { var p = new Plan(); p.Steps.Add(a); p.Steps.Add(b); return p; }
        static Plan No(string why) => new Plan { Error = why };

        public static Plan Make(string from, string to, Preset preset = null, bool tesseract = false)
        {
            from = (from ?? "").TrimStart('.').ToLowerInvariant();
            if (preset != null) to = preset.To;
            to = (to ?? "").TrimStart('.').ToLowerInvariant();
            if (preset == null && Formats.Same(from, to) && Formats.FamilyOf(from) != Family.Word)
                return new Plan { Error = "It's already " + Formats.Label(from) + ".", To = to };
            var p = Route(from, to, preset, tesseract ? Eng.Tesseract : Eng.WinOcr);
            p.Preset = preset;
            p.To = to;
            return p;
        }

        static Plan Route(string from, string to, Preset preset, Eng ocr)
        {
            var ff = Formats.FamilyOf(from);
            var tf = to == Searchable ? Family.Pdf : Formats.FamilyOf(to);
            if (ff == Family.None) return No("Refill doesn't know ." + from + " files yet.");
            if (tf == Family.None) return No("Refill can't make ." + to + " files.");
            bool media(Family f) => f == Family.Video || f == Family.Audio;

            if (preset != null && preset.Engine != Eng.BuiltIn && preset.Engine != Eng.Ffmpeg)
                return One(new Step(preset.Engine, from, to, preset.Id));

            // video, audio and animated GIFs
            if (media(ff) || (from == "gif" && media(tf)))
            {
                if (media(tf) || to == "gif") return One(new Step(Eng.Ffmpeg, from, to, preset?.Id));
                return No("A " + Formats.Label(from) + " can become video or audio.");
            }

            switch (ff)
            {
                case Family.Image:
                    {
                        bool readable = gdiReads.Contains(from) || wicReads.Contains(from);
                        if (to == Searchable) return readable ? One(new Step(ocr, from, "pdf", "ocrpdf")) : Two(new Step(Eng.Magick, from, "png"), new Step(ocr, "png", "pdf", "ocrpdf"));
                        if (to == "txt" || to == "docx" || to == "md") return readable ? One(new Step(ocr, from, to, "ocr")) : Two(new Step(Eng.Magick, from, "png"), new Step(ocr, "png", to, "ocr"));
                        if (to == "pdf") return readable ? One(new Step(Eng.BuiltIn, from, "pdf", "imgpdf")) : Two(new Step(Eng.Magick, from, "png"), new Step(Eng.BuiltIn, "png", "pdf", "imgpdf"));
                        if (tf != Family.Image) return No("A picture can become another picture, a PDF or text (OCR).");
                        if (readable && builtInWrites.Contains(Norm(to))) return One(new Step(Eng.BuiltIn, from, to, preset?.Id ?? "image"));
                        return One(new Step(Eng.Magick, from, to, preset?.Id));
                    }
                case Family.Pdf:
                    if (preset != null) return One(new Step(Eng.Gs, from, "pdf", preset.Id));
                    if (to == Searchable) return Two(new Step(Eng.Gs, "pdf", "jpg", "pages"), new Step(ocr, "jpg", "pdf", "ocrpdf"));
                    if (to == "png" || to == "jpg") return One(new Step(Eng.Gs, "pdf", to, "pages"));
                    if (to == "txt") return One(new Step(Eng.Gs, "pdf", "txt"));
                    // Word, too, used to open the PDF (and stop on its convert notice); the text goes into a plain Word file instead
                    if (to == "docx") return Two(new Step(Eng.Gs, "pdf", "txt"), new Step(Eng.BuiltIn, "txt", "docx", "pdfdocx"));
                    // Markdown and web pages come from the PDF's text. They used to go through Word, whose "convert your PDF" message
                    // stops a hidden Word for good (it asks even with alerts off), so the row sat on Starting for ever (2.2.0)
                    if (to == "md" || to == "html") return Two(new Step(Eng.Gs, "pdf", "txt"), new Step(Eng.BuiltIn, "txt", to, to == "md" ? "pdfmd" : "pdfhtml"));
                    return No("A PDF can become Word, pictures, text, Markdown or a web page.");
                case Family.Text:
                case Family.Word:
                case Family.Ebook:
                    {
                        if (from == "mobi" || from == "azw" || from == "azw3") return No("Can't convert Kindle books yet. Make it EPUB with Calibre first, then convert the EPUB.");
                        if (from == "txt" && to == "docx") return One(new Step(Eng.BuiltIn, "txt", "docx", "txtdocx"));
                        if (from == "txt" && to == "md") return One(new Step(Eng.BuiltIn, "txt", "md", "txtmd"));
                        if (from == "txt" && to == "html") return One(new Step(Eng.BuiltIn, "txt", "html", "txthtml"));
                        if (from == "md" || from == "markdown")
                        {
                            // Markdown needs no download for a web page or text; Word (or LibreOffice) turns that page into PDF or Word.
                            // pandoc, when it's there, makes the better Word file and is the only way to EPUB.
                            if (to == "html") return One(new Step(Eng.BuiltIn, from, "html", "mdhtml"));
                            if (to == "txt") return One(new Step(Eng.BuiltIn, from, "txt", "mdtxt"));
                            if (to == "epub") return One(new Step(Eng.Pandoc, from, to));
                            if (to == "docx" && EnginePacks.Has(Eng.Pandoc)) return One(new Step(Eng.Pandoc, from, to));
                            if (to == "pdf" || to == "docx" || to == "odt" || to == "rtf") return Two(new Step(Eng.BuiltIn, from, "html", "mdhtml"), Office("Word", "html", to));
                        }
                        bool word = wordOpens.Contains(from);
                        if (to == "pdf")
                            return word ? One(Office("Word", from, "pdf")) : Two(new Step(Eng.Pandoc, from, "docx"), Office("Word", "docx", "pdf"));
                        if (from == "doc")   // pandoc can't read the old binary format: Word (or LibreOffice) opens it first
                            return to == "docx" || to == "odt" || to == "rtf" ? One(Office("Word", "doc", to)) : Two(Office("Word", "doc", "docx"), new Step(Eng.Pandoc, "docx", to));
                        if ((to == "odt" || to == "rtf") && word && from != "txt") return One(Office("Word", from, to));
                        if (tf == Family.Text || tf == Family.Word || to == "epub") return One(new Step(Eng.Pandoc, from, to));
                        return No("Documents can become PDF, Word, Markdown, web pages or text.");
                    }
                case Family.Sheet:
                    if (to == "pdf" || to == "xlsx" || to == "ods" || to == "csv") return One(Office("Excel", from, to));
                    if (to == "tsv" || to == "json") return Two(Office("Excel", from, "csv"), new Step(Eng.BuiltIn, "csv", to, "data"));
                    return No("A sheet can become PDF, Excel, OpenDocument, CSV, TSV or JSON.");
                case Family.Data:
                    if (tf == Family.Data) return One(new Step(Eng.BuiltIn, from, to, "data"));
                    if (to == "xlsx" || to == "ods" || to == "pdf")
                        return from == "csv" ? One(Office("Excel", "csv", to)) : Two(new Step(Eng.BuiltIn, from, "csv", "data"), Office("Excel", "csv", to));
                    return No("A table can become Excel, OpenDocument, PDF, CSV, TSV or JSON.");
                case Family.Slides:
                    if (to == "pdf" || to == "pptx" || to == "odp") return One(Office("PowerPoint", from, to));
                    return No("Slides can become PDF, PowerPoint or OpenDocument.");
                case Family.Archive:
                    if (tf == Family.Archive) return One(new Step(Eng.SevenZip, from, to, "repack"));
                    return No("An archive can become another kind of archive.");
                case Family.Subtitle:
                    if (tf != Family.Subtitle) return No("Subtitles can become other subtitles.");
                    if ((from == "srt" && to == "vtt") || (from == "vtt" && to == "srt")) return One(new Step(Eng.BuiltIn, from, to, "subs"));
                    return One(new Step(Eng.Ffmpeg, from, to));
            }
            return No("Refill can't turn " + Formats.Label(from) + " into " + Formats.TargetLabel(to) + ".");
        }

        static string Norm(string e) => e == "jpeg" || e == "jfif" ? "jpg" : e == "tif" ? "tiff" : e;

        // what to call a missing engine, for "Needs Media (ffmpeg), 90 MB"
        public static string NeedsText(Plan p)
        {
            var names = new List<string>();
            int mb = 0;
            foreach (var e in p.Missing)
            {
                if (e == Eng.Office) continue;
                var pack = EnginePacks.For(e);
                if (pack == null) continue;
                names.Add(pack.Name);
                mb += pack.SizeMB;
                if (pack.Needs != null && !EnginePacks.Has(EnginePacks.Get(pack.Needs).Engine)) mb += EnginePacks.Get(pack.Needs).SizeMB;
            }
            return names.Count == 0 ? null : string.Join(" and ", names) + ", about " + mb + " MB";
        }
    }
}
