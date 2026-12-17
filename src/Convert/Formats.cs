using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Refill
{
    // The converter's list of formats: what family each file ending is, what it can become, and the likely pick.
    // Plain data, no engines: the route planner (Planner.cs) decides how to get from one to the other.
    enum Family { None, Video, Audio, Image, Pdf, Text, Word, Sheet, Slides, Ebook, Archive, Data, Subtitle }

    sealed class FormatInfo
    {
        public string Ext;        // "mp4" (no dot, lower case)
        public string Label;      // "MP4 video"
        public Family Family;
        public FormatInfo(string ext, string label, Family f) { Ext = ext; Label = label; Family = f; }
    }

    static class Formats
    {
        static readonly Dictionary<string, FormatInfo> all = new Dictionary<string, FormatInfo>(StringComparer.OrdinalIgnoreCase);

        static void Add(Family f, string label, params string[] exts) { foreach (var e in exts) all[e] = new FormatInfo(e, label, f); }

        static Formats()
        {
            Add(Family.Video, "MP4 video", "mp4", "m4v");
            Add(Family.Video, "MKV video", "mkv");
            Add(Family.Video, "WebM video", "webm");
            Add(Family.Video, "MOV video", "mov");
            Add(Family.Video, "AVI video", "avi");
            Add(Family.Video, "WMV video", "wmv");
            Add(Family.Video, "FLV video", "flv");
            Add(Family.Video, "MPEG video", "mpg", "mpeg", "ts", "m2ts", "mts", "3gp", "vob");
            Add(Family.Audio, "MP3 audio", "mp3");
            Add(Family.Audio, "M4A audio", "m4a");
            Add(Family.Audio, "AAC audio", "aac");
            Add(Family.Audio, "WAV audio", "wav");
            Add(Family.Audio, "FLAC audio", "flac");
            Add(Family.Audio, "OGG audio", "ogg", "oga");
            Add(Family.Audio, "Opus audio", "opus");
            Add(Family.Audio, "WMA audio", "wma");
            Add(Family.Audio, "AIFF audio", "aiff", "aif");
            Add(Family.Image, "JPG picture", "jpg", "jpeg", "jfif");
            Add(Family.Image, "PNG picture", "png");
            Add(Family.Image, "WebP picture", "webp");
            Add(Family.Image, "HEIC photo", "heic", "heif");
            Add(Family.Image, "AVIF picture", "avif");
            Add(Family.Image, "GIF picture", "gif");
            Add(Family.Image, "BMP picture", "bmp");
            Add(Family.Image, "TIFF picture", "tif", "tiff");
            Add(Family.Image, "Icon", "ico");
            Add(Family.Image, "Photoshop file", "psd");
            Add(Family.Image, "SVG drawing", "svg");
            Add(Family.Image, "Camera RAW photo", "dng", "cr2", "cr3", "nef", "arw", "raf", "orf", "rw2");
            Add(Family.Pdf, "PDF", "pdf");
            Add(Family.Text, "Markdown", "md", "markdown");
            Add(Family.Text, "Plain text", "txt");
            Add(Family.Text, "Web page", "html", "htm");
            Add(Family.Text, "LaTeX", "tex");
            Add(Family.Text, "reStructuredText", "rst");
            Add(Family.Word, "Word document", "docx");
            Add(Family.Word, "Old Word document", "doc");
            Add(Family.Word, "OpenDocument text", "odt");
            Add(Family.Word, "Rich text", "rtf");
            Add(Family.Sheet, "Excel sheet", "xlsx");
            Add(Family.Sheet, "Old Excel sheet", "xls");
            Add(Family.Sheet, "OpenDocument sheet", "ods");
            Add(Family.Slides, "PowerPoint", "pptx");
            Add(Family.Slides, "Old PowerPoint", "ppt");
            Add(Family.Slides, "OpenDocument slides", "odp");
            Add(Family.Ebook, "EPUB book", "epub");
            Add(Family.Ebook, "Kindle book", "mobi", "azw3", "azw");
            Add(Family.Archive, "ZIP archive", "zip");
            Add(Family.Archive, "7z archive", "7z");
            Add(Family.Archive, "RAR archive", "rar");
            Add(Family.Archive, "TAR archive", "tar");
            Add(Family.Archive, "Packed TAR", "gz", "tgz", "bz2", "xz");
            Add(Family.Data, "CSV table", "csv");
            Add(Family.Data, "TSV table", "tsv");
            Add(Family.Data, "JSON", "json");
            Add(Family.Subtitle, "SRT subtitles", "srt");
            Add(Family.Subtitle, "WebVTT subtitles", "vtt");
            Add(Family.Subtitle, "ASS subtitles", "ass", "ssa");
        }

        public static string Ext(string path) => (Path.GetExtension(path ?? "") ?? "").TrimStart('.').ToLowerInvariant();
        public static FormatInfo Info(string ext) => all.TryGetValue((ext ?? "").TrimStart('.'), out var f) ? f : null;
        public static Family FamilyOf(string ext) => Info(ext)?.Family ?? Family.None;
        public static string Label(string ext) => Info(ext)?.Label ?? (ext ?? "").ToUpperInvariant();
        public static bool Known(string path) => Info(Ext(path)) != null;

        // the formats each family can turn into, most useful first
        static readonly Dictionary<Family, string[]> targets = new Dictionary<Family, string[]>
        {
            [Family.Video] = new[] { "mp4", "mp3", "gif", "mkv", "webm", "mov", "m4a", "wav", "avi", "flac", "ogg", "opus" },
            [Family.Audio] = new[] { "mp3", "m4a", "wav", "flac", "ogg", "opus" },
            [Family.Image] = new[] { "jpg", "png", "webp", "pdf", "avif", "bmp", "tiff", "gif", "ico", "txt", "docx", "md" },
            [Family.Pdf] = new[] { "docx", "png", "jpg", "txt", "md", "html" },
            [Family.Text] = new[] { "pdf", "docx", "html", "md", "odt", "rtf", "txt", "epub" },
            [Family.Word] = new[] { "pdf", "docx", "md", "odt", "rtf", "txt", "html", "epub" },
            [Family.Sheet] = new[] { "pdf", "xlsx", "csv", "ods", "tsv", "json" },
            [Family.Slides] = new[] { "pdf", "pptx", "odp" },
            [Family.Ebook] = new[] { "pdf", "docx", "md", "html", "txt" },
            [Family.Archive] = new[] { "zip", "7z", "tar" },
            [Family.Data] = new[] { "xlsx", "csv", "tsv", "json", "ods", "pdf" },
            [Family.Subtitle] = new[] { "srt", "vtt", "ass" },
        };

        // what a file can become (its own format left out, except where re-saving is the point: Word to Word is .doc to .docx)
        public static List<string> Targets(string ext)
        {
            ext = (ext ?? "").TrimStart('.').ToLowerInvariant();
            var f = FamilyOf(ext);
            if (!targets.TryGetValue(f, out var list) || Kindle(ext)) return new List<string>();
            var res = list.Where(t => !Same(t, ext)).ToList();
            // a picture or a scanned PDF can become a searchable PDF (OCR)
            if (f == Family.Image) { int i = res.IndexOf("pdf"); res.Insert(i < 0 ? res.Count : i + 1, Planner.Searchable); }
            return res;
        }

        static bool Kindle(string ext) => ext == "mobi" || ext == "azw" || ext == "azw3";

        // known and something Refill can turn it into (a Kindle book is known, so it gets its name, but can't be converted yet)
        public static bool CanConvert(string path) => Targets(Ext(path)).Count > 0;

        // why a file is listed with nothing to pick, and what to do instead
        public static string WhyNot(string path)
        {
            string ext = Ext(path);
            if (CanConvert(path)) return null;
            if (Kindle(ext)) return "Can't convert Kindle books yet. Make it EPUB with Calibre first";
            if (!Known(path)) return "Refill doesn't know ." + ext + " files yet";
            return "Refill can't convert " + Label(ext) + " files yet";
        }

        public static bool Same(string a, string b)
        {
            string N(string x) => x == "jpeg" || x == "jfif" ? "jpg" : x == "tif" ? "tiff" : x == "htm" ? "html" : x == "markdown" ? "md" : x == "heif" ? "heic" : x == "m4v" ? "mp4" : x;
            return string.Equals(N(a), N(b), StringComparison.OrdinalIgnoreCase);
        }

        // the likely pick for a file, put first (HEIC to JPG, MKV to MP4, Markdown to PDF...). hasText: a PDF with real text
        // in it (null when unknown); a scanned one (no text) is best made searchable.
        public static string Best(string ext, bool? pdfHasText = null)
        {
            ext = (ext ?? "").TrimStart('.').ToLowerInvariant();
            switch (ext)
            {
                case "heic": case "heif": case "avif": case "jfif": case "bmp": case "tif": case "tiff":
                case "dng": case "cr2": case "cr3": case "nef": case "arw": case "raf": case "orf": case "rw2": return "jpg";
                case "webp": case "svg": case "ico": case "psd": case "jpg": case "jpeg": return "png";
                case "png": return "jpg";
                case "gif": return "mp4";
                case "mp4": case "m4v": return "mp3";
                case "mp3": return "m4a";
                case "csv": return "xlsx";
                case "tsv": case "json": return "csv";
                case "xlsx": case "xls": case "ods": return "pdf";
                case "zip": return "7z";
                case "srt": return "vtt";
                case "vtt": case "ass": case "ssa": return "srt";
                case "pdf": return pdfHasText == false ? Planner.Searchable : "docx";
                case "txt": return "docx";
                case "md": case "markdown": return "pdf";
                case "doc": return "docx";
            }
            switch (FamilyOf(ext))
            {
                case Family.Video: return "mp4";
                case Family.Audio: return "mp3";
                case Family.Text: case Family.Word: case Family.Ebook: case Family.Slides: return "pdf";
                case Family.Archive: return "zip";
            }
            return Targets(ext).FirstOrDefault();
        }

        // the targets with the best one first; for a PDF the OCR choice is offered too
        public static List<string> Ordered(string ext, bool? pdfHasText = null)
        {
            var list = Targets(ext);
            if (FamilyOf(ext) == Family.Pdf && !list.Contains(Planner.Searchable)) list.Insert(0, Planner.Searchable);
            string best = Best(ext, pdfHasText);
            if (best != null) { list.RemoveAll(t => t == best); list.Insert(0, best); }
            return list;
        }

        // what a target is called on its button
        public static string TargetLabel(string t, string fromExt = null)
        {
            if (t == Planner.Searchable) return "Searchable PDF (OCR)";
            var f = FamilyOf(fromExt);
            if (f == Family.Image && (t == "txt" || t == "docx")) return (t == "txt" ? "Text" : "Word") + " (OCR)";
            if (f == Family.Video && (t == "mp3" || t == "m4a" || t == "wav" || t == "flac" || t == "ogg" || t == "opus")) return t.ToUpperInvariant() + " (audio only)";
            return t.ToUpperInvariant();
        }

        // a PDF with no font anywhere is pictures of pages (a scan): worth making searchable
        public static bool? PdfHasText(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return null;
                using (var f = File.OpenRead(path))
                {
                    var buf = new byte[Math.Min(fi.Length, 8L * 1024 * 1024)];
                    int n = 0, r;
                    while (n < buf.Length && (r = f.Read(buf, n, buf.Length - n)) > 0) n += r;
                    string s = System.Text.Encoding.ASCII.GetString(buf, 0, n);
                    if (s.Contains("/Font") || s.Contains("/ToUnicode")) return true;
                    // compressed object streams hide /Font; only say "no text" when the file is small enough to be sure
                    if (s.Contains("/ObjStm") || fi.Length > buf.Length) return null;
                    return false;
                }
            }
            catch { return null; }
        }
    }
}
