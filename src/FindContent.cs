using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Refill
{
    // Search inside files. The words of each file (not the text itself) are kept in content.idx in Refill's data folder,
    // on this PC only. Text and code are read directly, Word / PowerPoint / Excel / OpenDocument from their zipped XML,
    // PDFs with PdfText below, and pictures through Windows' own OCR (Ocr.cs).
    static class FindText
    {
        const int MaxPlain = 2 << 20, MaxPdf = 30 << 20, MaxOffice = 60 << 20, MaxPhoto = 20 << 20, MaxText = 400000;

        static readonly HashSet<string> Plain = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".md", ".markdown", ".csv", ".tsv", ".log", ".json", ".xml", ".yml", ".yaml", ".ini", ".cfg", ".toml", ".tex", ".srt", ".vtt", ".html", ".htm", ".css",
            ".js", ".ts", ".jsx", ".tsx", ".cs", ".java", ".kt", ".py", ".ipynb", ".c", ".h", ".cpp", ".hpp", ".cc", ".rs", ".go", ".rb", ".php", ".swift", ".sql", ".sh", ".ps1",
            ".bat", ".cmd", ".asm", ".s", ".m", ".r", ".lua", ".dart",
        };
        static readonly HashSet<string> Office = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".docx", ".pptx", ".xlsx", ".odt", ".odp", ".ods", ".epub" };
        static readonly HashSet<string> Photo = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff" };

        public static bool IsPhoto(string ext) => Photo.Contains(ext);
        public static bool Supports(string ext, long size, bool photos) =>
            Plain.Contains(ext) ? size <= MaxPlain * 4L : ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? size <= MaxPdf
            : Office.Contains(ext) ? size <= MaxOffice : photos && Photo.Contains(ext) && size <= MaxPhoto && size > 4096;

        // the words-bearing text of a file; "" when it has none
        public static string Read(string path, CancellationToken ct)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (Plain.Contains(ext)) return ReadPlain(path);
            if (Office.Contains(ext)) return ReadOffice(path, ext, ct);
            if (ext == ".pdf")
            {
                using (var fs = Open(path)) { var b = new byte[Math.Min(fs.Length, MaxPdf)]; ReadFull(fs, b, b.Length); return PdfText.Read(b, ct); }
            }
            if (Photo.Contains(ext))
                return string.Join(" ", Ocr.Read(path, Eng.WinOcr, "", ct).Lines.SelectMany(l => l.Words).Select(w => w.Text));
            return "";
        }

        // only how it starts, for the groups: the first pages of a PDF, the first slides, the first lines of anything else. One
        // text for each page (one in all where there are no pages); nothing for a locked, scanned or empty file
        public const int StartPages = 2, StartText = 8000;
        public static List<string> ReadStart(string path, CancellationToken ct)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            var pages = new List<string>();
            if (ext == ".pdf")
                using (var fs = Open(path)) { var b = new byte[Math.Min(fs.Length, MaxPdf)]; ReadFull(fs, b, b.Length); PdfText.Read(b, ct, StartPages, pages); }
            else pages.Add(Office.Contains(ext) ? ReadOffice(path, ext, ct, StartPages) : Read(path, ct));
            return pages.Select(p => p.Length > StartText ? p.Substring(0, StartText) : p).ToList();
        }

        // shared: a file someone else is using is still read, and Refill's sorter can still move it
        static FileStream Open(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        static int ReadFull(Stream s, byte[] b, int count)
        {
            int got = 0, n;
            while (got < count && (n = s.Read(b, got, count - got)) > 0) got += n;
            return got;
        }

        static string ReadPlain(string path)
        {
            byte[] b;
            int n;
            using (var fs = Open(path)) { b = new byte[(int)Math.Min(fs.Length, MaxPlain)]; n = ReadFull(fs, b, b.Length); }
            if (n >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, n - 2);
            if (n >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, n - 2);
            for (int i = 0; i < Math.Min(n, 4096); i++) if (b[i] == 0) return "";   // not text after all
            return Encoding.UTF8.GetString(b, 0, n);
        }

        static readonly Regex Breaks = new Regex(@"</(w:p|a:p|text:p|text:h|si|c|row|p|h[1-6]|div|li)>|<(w:tab|w:br|a:br|text:s|text:tab|br)\b[^>]*>", RegexOptions.Compiled);
        static readonly Regex Tags = new Regex("<[^>]*>", RegexOptions.Compiled);

        static string ReadOffice(string path, string ext, CancellationToken ct, int slides = 0)
        {
            var sb = new StringBuilder();
            int taken = 0;
            using (var fs = Open(path))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
                foreach (var e in slides == 0 ? (IEnumerable<ZipArchiveEntry>)zip.Entries : zip.Entries.OrderBy(x => x.FullName.Length).ThenBy(x => x.FullName, StringComparer.Ordinal))   // slide2 before slide10
                {
                    ct.ThrowIfCancellationRequested();
                    string n = e.FullName;
                    bool text = ext == ".docx" ? n.StartsWith("word/") && (n == "word/document.xml" || n.StartsWith("word/header") || n.StartsWith("word/footnotes"))
                        : ext == ".pptx" ? (n.StartsWith("ppt/slides/slide") || n.StartsWith("ppt/notesSlides/notesSlide")) && n.EndsWith(".xml")
                        : ext == ".xlsx" ? n == "xl/sharedStrings.xml" || n.StartsWith("xl/worksheets/sheet")
                        : ext == ".epub" ? n.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                        : n == "content.xml";
                    if (!text || slides > 0 && n.StartsWith("ppt/notesSlides")) continue;
                    if (slides > 0 && (ext == ".pptx" && taken++ >= slides || sb.Length > StartText)) break;
                    var b = new byte[4 << 20];
                    int got;
                    using (var s = e.Open()) got = ReadFull(s, b, b.Length);
                    string xml = Encoding.UTF8.GetString(b, 0, got);
                    // a spreadsheet's cells hold numbers or places in the shared list, not words, unless written in the cell itself
                    if (ext == ".xlsx" && n != "xl/sharedStrings.xml") xml = string.Concat(Regex.Matches(xml, "<is>.*?</is>", RegexOptions.Singleline).Cast<Match>().Select(m => m.Value + " "));
                    // Word splits a word across several pieces: tags vanish, paragraphs and breaks become spaces
                    sb.Append(WebUtility.HtmlDecode(Tags.Replace(Breaks.Replace(xml, " "), ""))).Append(' ');
                    if (sb.Length > MaxText) break;
                }
            return sb.ToString();
        }

        // distinct lower-case words, ready to be searched by their beginnings: " data structures recursion "
        public static string Words(string text, int maxWords = 8000)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var sb = new StringBuilder(" ");
            int start = -1;
            for (int i = 0; i <= text.Length && seen.Count < maxWords; i++)
            {
                if (i < text.Length && (char.IsLetterOrDigit(text[i]) || CharUnicodeInfo.GetUnicodeCategory(text[i]) == UnicodeCategory.NonSpacingMark)) { if (start < 0) start = i; continue; }
                if (start < 0) continue;
                int len = i - start;
                if (len >= 2 && len <= 30)
                {
                    string w = text.Substring(start, len).ToLowerInvariant();
                    if (seen.Add(w)) sb.Append(w).Append(' ');
                }
                start = -1;
            }
            return sb.Length > 1 ? sb.ToString() : "";
        }
    }

    // ---------------------------------------------------------------- the text of a PDF, without any library
    // Finds the objects, unpacks the compressed ones, and reads each page's Tj / TJ strings through the fonts' ToUnicode
    // tables. Scanned pages (pictures of text) and locked PDFs give nothing.
    static class PdfText
    {
        class Obj { public string Dict = ""; public int At, Len; public byte[] Unpacked; }
        class Cmap { public int Bytes = 1; public Dictionary<int, string> Map = new Dictionary<int, string>(); public bool Unreadable; }

        static readonly Encoding Latin = Encoding.GetEncoding(28591);
        static readonly Regex ObjAt = new Regex(@"(?<![0-9])(\d+)\s+\d+\s+obj\b", RegexOptions.Compiled);
        const int MaxStream = 8 << 20, MaxOut = 400000;

        // pages: only the first so many, in the order they are read, each one's text added to `each`
        public static string Read(byte[] file, CancellationToken ct, int pages = 0, List<string> each = null)
        {
            string s = Latin.GetString(file);   // one char per byte, so positions are the file's
            if (s.IndexOf("/Encrypt", StringComparison.Ordinal) >= 0 && Regex.IsMatch(s, @"/Encrypt\s+\d+\s+\d+\s+R")) return "";
            var objs = new Dictionary<int, Obj>();
            int skipTo = 0;
            foreach (Match m in ObjAt.Matches(s))
            {
                if (m.Index < skipTo || !int.TryParse(m.Groups[1].Value, out int id)) continue;
                int body = m.Index + m.Length;
                int end = s.IndexOf("endobj", body, StringComparison.Ordinal);
                int stream = s.IndexOf("stream", body, StringComparison.Ordinal);
                var o = new Obj();
                if (stream >= 0 && (end < 0 || stream < end))
                {
                    o.Dict = s.Substring(body, stream - body);
                    int a = stream + 6;
                    if (a < s.Length && s[a] == '\r') a++;
                    if (a < s.Length && s[a] == '\n') a++;
                    int b = s.IndexOf("endstream", a, StringComparison.Ordinal);
                    if (b < 0) b = s.Length;
                    o.At = a; o.Len = b - a; skipTo = b;
                }
                else o.Dict = s.Substring(body, (end < 0 ? s.Length : end) - body);
                objs[id] = o;   // a later one (an edited PDF) wins
            }
            // objects packed inside object streams
            foreach (var o in objs.Values.Where(x => x.Len > 0 && x.Dict.Contains("/ObjStm")).ToList())
            {
                ct.ThrowIfCancellationRequested();
                var data = Data(file, o);
                if (data == null) continue;
                string t = Latin.GetString(data);
                if (!int.TryParse(Value(o.Dict, "N"), out int n) || !int.TryParse(Value(o.Dict, "First"), out int first) || first > t.Length) continue;
                var head = t.Substring(0, first).Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < n && i * 2 + 1 < head.Length; i++)
                {
                    if (!int.TryParse(head[i * 2], out int id) || !int.TryParse(head[i * 2 + 1], out int off)) break;
                    int to = i * 2 + 3 < head.Length && int.TryParse(head[i * 2 + 3], out int next) ? next : t.Length - first;
                    if (off >= 0 && to > off && first + to <= t.Length && !objs.ContainsKey(id)) objs[id] = new Obj { Dict = t.Substring(first + off, to - off) };
                }
            }

            var fonts = new Dictionary<int, Cmap>();
            var sb = new StringBuilder();
            var done = new HashSet<int>();
            var all = objs.Where(x => Regex.IsMatch(x.Value.Dict, @"/Type\s*/Page(?![A-Za-z])")).OrderBy(x => x.Key).ToList();
            foreach (var kv in pages == 0 ? all : InOrder(objs, all).Take(pages).ToList())
            {
                int from = sb.Length;
                ct.ThrowIfCancellationRequested();
                var names = FontsOf(file, objs, fonts, kv.Value.Dict);
                var contents = Regex.Match(kv.Value.Dict, @"/Contents\s*(\[[^\]]*\]|\d+\s+\d+\s+R)");
                if (!contents.Success) continue;
                var refs = Refs(contents.Groups[1].Value);
                // /Contents can point at an array kept as its own object
                if (refs.Count == 1 && objs.TryGetValue(refs[0], out var arr) && arr.Len == 0) refs = Refs(arr.Dict);
                foreach (int r in refs)
                    if (objs.TryGetValue(r, out var c) && done.Add(r)) Content(Data(file, c), names, sb);
                each?.Add(sb.ToString(from, sb.Length - from));
                if (sb.Length > MaxOut) break;
            }
            if (pages > 0 && all.Count > pages) return sb.ToString();   // a form can belong to any page
            // text kept in forms (some printers put the whole page in one)
            foreach (var kv in objs.Where(x => x.Value.Len > 0 && Regex.IsMatch(x.Value.Dict, @"/Subtype\s*/Form(?![A-Za-z])")).ToList())
            {
                if (sb.Length > MaxOut) break;
                ct.ThrowIfCancellationRequested();
                if (done.Add(kv.Key)) Content(Data(file, kv.Value), FontsOf(file, objs, fonts, kv.Value.Dict), sb);
            }
            if (each != null && each.All(string.IsNullOrWhiteSpace)) { each.Clear(); each.Add(sb.ToString()); }
            return sb.ToString();
        }

        // the pages as the page tree lists them; as they are numbered when the tree doesn't lead to them all
        static List<KeyValuePair<int, Obj>> InOrder(Dictionary<int, Obj> objs, List<KeyValuePair<int, Obj>> pages)
        {
            var isPage = new HashSet<int>(pages.Select(p => p.Key)); var seen = new HashSet<int>(); var found = new List<KeyValuePair<int, Obj>>();
            var root = objs.Where(x => Regex.IsMatch(x.Value.Dict, @"/Type\s*/Pages(?![A-Za-z])") && !x.Value.Dict.Contains("/Parent")).Select(x => x.Key).ToList();
            var todo = new Stack<int>(root);
            while (todo.Count > 0)
            {
                int id = todo.Pop();
                if (!seen.Add(id) || !objs.TryGetValue(id, out var o)) continue;
                if (isPage.Contains(id)) { found.Add(new KeyValuePair<int, Obj>(id, o)); continue; }
                var kids = Regex.Match(o.Dict, @"/Kids\s*\[([^\]]*)\]");
                if (kids.Success) foreach (int k in Enumerable.Reverse(Refs(kids.Groups[1].Value))) todo.Push(k);
            }
            return found.Count == pages.Count ? found : pages;
        }

        static List<int> Refs(string text) => Regex.Matches(text, @"(\d+)\s+\d+\s+R").Cast<Match>().Select(m => int.TryParse(m.Groups[1].Value, out int i) ? i : -1).ToList();

        static string Value(string dict, string name)
        {
            var m = Regex.Match(dict, "/" + name + @"\s+(\d+)");
            return m.Success ? m.Groups[1].Value : "";
        }

        // the dictionary that follows /name: written there, or in the object it points to
        static string Sub(Dictionary<int, Obj> objs, string dict, string name)
        {
            var m = Regex.Match(dict, "/" + name + @"(?![A-Za-z])\s*(<<|(\d+)\s+\d+\s+R)");
            if (!m.Success) return null;
            if (m.Groups[2].Success) return int.TryParse(m.Groups[2].Value, out int id) && objs.TryGetValue(id, out var o) ? o.Dict : null;
            int depth = 0, i = m.Groups[1].Index;
            for (int k = i; k + 1 < dict.Length; k++)
            {
                if (dict[k] == '<' && dict[k + 1] == '<') { depth++; k++; }
                else if (dict[k] == '>' && dict[k + 1] == '>') { depth--; k++; if (depth == 0) return dict.Substring(i, k + 1 - i); }
            }
            return dict.Substring(i);
        }

        static Dictionary<string, Cmap> FontsOf(byte[] file, Dictionary<int, Obj> objs, Dictionary<int, Cmap> cache, string page)
        {
            var names = new Dictionary<string, Cmap>(StringComparer.Ordinal);
            string res = Sub(objs, page, "Resources");
            // inherited from the page tree
            var node = page;
            for (int up = 0; res == null && up < 8; up++)
            {
                var p = Regex.Match(node, @"/Parent\s+(\d+)");
                if (!p.Success || !int.TryParse(p.Groups[1].Value, out int pid) || !objs.TryGetValue(pid, out var parent)) break;
                node = parent.Dict;
                res = Sub(objs, node, "Resources");
            }
            string fonts = res == null ? null : Sub(objs, res, "Font");
            if (fonts == null) return names;
            foreach (Match m in Regex.Matches(fonts, @"/([^\s/<>\[\]()]+)\s+(\d+)\s+\d+\s+R"))
            {
                if (!int.TryParse(m.Groups[2].Value, out int id) || !objs.TryGetValue(id, out var font)) continue;
                if (!cache.TryGetValue(id, out var cm))
                {
                    var tu = Regex.Match(font.Dict, @"/ToUnicode\s+(\d+)");
                    if (tu.Success && int.TryParse(tu.Groups[1].Value, out int tid) && objs.TryGetValue(tid, out var table)) cm = ReadCmap(Data(file, table));
                    else cm = new Cmap { Unreadable = Regex.IsMatch(font.Dict, @"/Subtype\s*/Type0") };   // glyph numbers with no way back to letters
                    cache[id] = cm;
                }
                names[m.Groups[1].Value] = cm;
            }
            return names;
        }

        static byte[] Data(byte[] file, Obj o)
        {
            if (o.Unpacked != null) return o.Unpacked;
            if (o.Len <= 0) return null;
            if (o.Dict.Contains("/Image") || o.Dict.Contains("/DCTDecode") || o.Dict.Contains("/JPXDecode")) return null;
            try
            {
                if (!o.Dict.Contains("/Filter"))
                {
                    var raw = new byte[Math.Min(o.Len, MaxStream)];
                    Buffer.BlockCopy(file, o.At, raw, 0, raw.Length);
                    return raw;
                }
                if (!o.Dict.Contains("/FlateDecode") || o.Len < 3) return null;
                byte[] src = file;
                int at0 = o.At, len = o.Len;
                if (o.Dict.Contains("/ASCII85Decode")) { src = Ascii85(file, o.At, o.Len); at0 = 0; len = src.Length; }   // written as text first (some libraries do)
                if (len < 3) return null;
                var ms = new MemoryStream();
                try
                {
                    using (var z = new DeflateStream(new MemoryStream(src, at0 + 2, len - 2), CompressionMode.Decompress))   // past the zlib header
                    {
                        var buf = new byte[16384];
                        int n;
                        while (ms.Length < MaxStream && (n = z.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                    }
                }
                catch (InvalidDataException) { if (ms.Length == 0) return null; }
                return o.Unpacked = ms.ToArray();
            }
            catch (Exception hid) { Log.Hidden(hid); return null; }
        }

        static byte[] Ascii85(byte[] b, int at, int len)
        {
            var o = new MemoryStream();
            uint v = 0;
            int n = 0;
            for (int i = at; i < at + len && o.Length < MaxStream; i++)
            {
                byte c = b[i];
                if (c == '~') break;
                if (c == 'z' && n == 0) { o.Write(new byte[4], 0, 4); continue; }
                if (c < '!' || c > 'u') continue;
                unchecked { v = v * 85 + (uint)(c - '!'); }
                if (++n < 5) continue;
                for (int k = 3; k >= 0; k--) o.WriteByte((byte)(v >> (k * 8)));
                v = 0; n = 0;
            }
            if (n > 1)
            {
                for (int k = n; k < 5; k++) unchecked { v = v * 85 + 84; }
                for (int k = 0; k < n - 1; k++) o.WriteByte((byte)(v >> (24 - k * 8)));
            }
            return o.ToArray();
        }

        static Cmap ReadCmap(byte[] data)
        {
            var cm = new Cmap();
            if (data == null) { cm.Unreadable = true; return cm; }
            string t = Latin.GetString(data);
            string Uni(string hex)
            {
                var sb = new StringBuilder();
                for (int i = 0; i + 4 <= hex.Length; i += 4) sb.Append((char)Convert.ToInt32(hex.Substring(i, 4), 16));
                return hex.Length == 2 ? ((char)Convert.ToInt32(hex, 16)).ToString() : sb.ToString();
            }
            int Code(string hex) { if (hex.Length / 2 > cm.Bytes) cm.Bytes = Math.Min(2, hex.Length / 2); return hex.Length <= 4 ? Convert.ToInt32(hex, 16) : -1; }
            foreach (Match block in Regex.Matches(t, @"beginbfchar(.*?)endbfchar", RegexOptions.Singleline))
                foreach (Match m in Regex.Matches(block.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]*)>"))
                    cm.Map[Code(m.Groups[1].Value)] = Uni(m.Groups[2].Value);
            foreach (Match block in Regex.Matches(t, @"beginbfrange(.*?)endbfrange", RegexOptions.Singleline))
                foreach (Match m in Regex.Matches(block.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*(<[0-9A-Fa-f]*>|\[[^\]]*\])"))
                {
                    int lo = Code(m.Groups[1].Value), hi = Code(m.Groups[2].Value);
                    if (lo < 0 || hi < lo || hi - lo > 4096) continue;
                    string dst = m.Groups[3].Value;
                    if (dst[0] == '[')
                    {
                        int c = lo;
                        foreach (Match d in Regex.Matches(dst, "<([0-9A-Fa-f]*)>")) if (c <= hi) cm.Map[c++] = Uni(d.Groups[1].Value);
                    }
                    else
                    {
                        string first = Uni(dst.Trim('<', '>'));
                        if (first.Length == 0) continue;
                        for (int c = lo; c <= hi; c++) cm.Map[c] = first.Substring(0, first.Length - 1) + (char)(first[first.Length - 1] + (c - lo));
                    }
                }
            return cm;
        }

        // walks a page's drawing commands: strings drawn by Tj, TJ, ' and " become text
        static void Content(byte[] data, Dictionary<string, Cmap> fonts, StringBuilder sb)
        {
            if (data == null) return;
            var strings = new List<byte[]>();
            var nums = new List<double>();
            Cmap font = null;
            string name = null;
            bool inArray = false;
            double lineY = double.NaN;
            void Space() { if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' '); }
            void Show(byte[] b)
            {
                if (font == null) { sb.Append(Latin.GetString(b)); return; }
                if (font.Unreadable) return;
                if (font.Map.Count == 0) { sb.Append(Latin.GetString(b)); return; }
                for (int i = 0; i + font.Bytes <= b.Length; i += font.Bytes)
                {
                    int code = font.Bytes == 2 ? (b[i] << 8) | b[i + 1] : b[i];
                    if (font.Map.TryGetValue(code, out var u)) sb.Append(u);
                    else if (font.Bytes == 1 && code >= 32) sb.Append((char)code);
                }
            }
            bool Delim(byte c) => c <= 32 || c == '(' || c == ')' || c == '<' || c == '>' || c == '[' || c == ']' || c == '/' || c == '%';
            int n = data.Length, p = 0;
            while (p < n && sb.Length <= MaxOut)
            {
                byte c = data[p];
                if (c <= 32) { p++; continue; }
                if (c == '%') { while (p < n && data[p] != '\n' && data[p] != '\r') p++; continue; }
                if (c == '(')
                {
                    var str = new List<byte>();
                    int depth = 1;
                    for (p++; p < n; p++)
                    {
                        byte d = data[p];
                        if (d == '\\' && p + 1 < n)
                        {
                            byte e = data[++p];
                            if (e >= '0' && e <= '7')
                            {
                                int v = 0, k = 0;
                                while (k < 3 && p < n && data[p] >= '0' && data[p] <= '7') { v = v * 8 + data[p] - '0'; p++; k++; }
                                p--;
                                str.Add((byte)v);
                            }
                            else if (e == 'n') str.Add((byte)'\n');
                            else if (e == 'r') str.Add((byte)'\r');
                            else if (e == 't') str.Add((byte)'\t');
                            else if (e != '\n' && e != '\r') str.Add(e);
                            continue;
                        }
                        if (d == '(') depth++;
                        else if (d == ')' && --depth == 0) break;
                        str.Add(d);
                    }
                    p++;
                    strings.Add(str.ToArray());
                    continue;
                }
                if (c == '<')
                {
                    if (p + 1 < n && data[p + 1] == '<') { p += 2; continue; }
                    var str = new List<byte>();
                    int half = -1;
                    for (p++; p < n && data[p] != '>'; p++)
                    {
                        int v = data[p] >= '0' && data[p] <= '9' ? data[p] - '0' : data[p] >= 'a' && data[p] <= 'f' ? data[p] - 'a' + 10 : data[p] >= 'A' && data[p] <= 'F' ? data[p] - 'A' + 10 : -1;
                        if (v < 0) continue;
                        if (half < 0) half = v; else { str.Add((byte)(half * 16 + v)); half = -1; }
                    }
                    if (half >= 0) str.Add((byte)(half * 16));
                    p++;
                    strings.Add(str.ToArray());
                    continue;
                }
                if (c == '>') { p++; continue; }
                if (c == '[') { inArray = true; strings.Clear(); p++; continue; }
                if (c == ']') { inArray = false; p++; continue; }
                int start = p++;
                while (p < n && !Delim(data[p])) p++;
                string tok = Latin.GetString(data, start, p - start);
                if (tok[0] == '/') { name = tok.Substring(1); continue; }
                if (double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
                {
                    if (inArray) { if (num < -150) strings.Add(new byte[] { 0 }); }   // a gap wide enough to be a space
                    else nums.Add(num);
                    continue;
                }
                switch (tok)
                {
                    case "Tf": if (name != null) fonts.TryGetValue(name, out font); break;
                    case "Tj": case "'": case "\"": if (tok != "Tj") Space(); if (strings.Count > 0) Show(strings[strings.Count - 1]); break;
                    case "TJ": foreach (var b in strings) if (b.Length == 1 && b[0] == 0 && (font == null || font.Bytes == 1)) Space(); else Show(b); break;
                    case "Td": case "TD": if (nums.Count >= 2 && Math.Abs(nums[nums.Count - 1]) > 0.01) Space(); break;
                    case "Tm": if (nums.Count >= 6) { double y = nums[nums.Count - 1]; if (!(Math.Abs(y - lineY) < 0.5)) Space(); lineY = y; } break;
                    case "T*": case "ET": Space(); if (tok == "ET") lineY = double.NaN; break;
                    case "BI":   // a picture written into the page: skip to its end
                        while (p + 1 < n && !(data[p] == 'E' && data[p + 1] == 'I' && (p + 2 >= n || data[p + 2] <= 32))) p++;
                        p += 2;
                        break;
                }
                strings.Clear(); nums.Clear();
            }
            Space();
        }
    }

    // ---------------------------------------------------------------- the index file
    class ContentIndex
    {
        class Entry { public long Ticks, Size; public string Words = ""; }
        readonly Dictionary<string, Entry> all = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        readonly string file;
        readonly object gate = new object();
        long chars;
        public long MaxChars = 24L << 20;       // all the words together: keeps the file and the memory small
        public Func<string, CancellationToken, string> Reader = FindText.Read;
        public static string DefaultFile => Path.Combine(Paths.DataDir, "content.idx");

        public ContentIndex(string path = null)
        {
            file = path ?? DefaultFile;
            try
            {
                if (!File.Exists(file)) return;
                using (var r = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8))
                {
                    string line = r.ReadLine();
                    if (line == null || !line.StartsWith("#refill-content 1")) return;
                    while ((line = r.ReadLine()) != null)
                    {
                        var p = line.Split(new[] { '\t' }, 4);
                        if (p.Length < 4 || !long.TryParse(p[1], out long t) || !long.TryParse(p[2], out long size)) continue;
                        all[p[0]] = new Entry { Ticks = t, Size = size, Words = p[3] };
                        chars += p[3].Length;
                    }
                }
            }
            catch (Exception ex) { Log.Write("content index: " + ex.Message); all.Clear(); chars = 0; }
        }

        internal static Func<string, bool> DriveThere = Directory.Exists;   // tests

        public int Count { get { lock (gate) return all.Count(x => x.Value.Words.Length > 0); } }

        // how many files the saved index holds, without reading it (for Settings)
        public static int SavedCount(string path = null)
        {
            try
            {
                using (var r = new StreamReader(new FileStream(path ?? DefaultFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8))
                {
                    var p = (r.ReadLine() ?? "").Split(' ');
                    return p.Length == 3 && int.TryParse(p[2], out int n) ? n : 0;
                }
            }
            catch { return 0; }
        }

        // cleared by him: whatever a pass still at work has read is not written any more
        readonly object saving = new object(); bool dropped;
        public void Drop() { lock (saving) dropped = true; }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var sb = new StringBuilder();
                lock (gate)
                {
                    sb.Append("#refill-content 1 ").Append(all.Count(x => x.Value.Words.Length > 0)).Append('\n');
                    foreach (var kv in all)
                        sb.Append(kv.Key).Append('\t').Append(kv.Value.Ticks).Append('\t').Append(kv.Value.Size).Append('\t').Append(kv.Value.Words).Append('\n');
                }
                lock (saving) if (!dropped) DataFile.Write(file, sb.ToString());
            }
            catch (Exception ex) { Log.Write("content index save: " + ex.Message); }
        }

        public static void Delete(string path = null)
        {
            try { File.Delete(path ?? DefaultFile); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // reads what is new or changed, forgets what is gone. wait() returns false to stop (a game is full screen, or it was
        // switched off); what was read so far is kept and the next pass carries on.
        public int Update(IList<FindItem> files, bool photos, Func<bool> wait, CancellationToken ct)
        {
            var here = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files) if (!f.IsDir) here.Add(f.Path);
            int read = 0, unsaved = 0;
            // a drive that isn't plugged in right now took its files along: they aren't gone. Asked with nothing held: a drive
            // that is asleep takes seconds to answer, and a search would wait for it
            var there = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            bool Away(string path)
            {
                string drive = "";
                try { drive = Path.GetPathRoot(path) ?? ""; } catch (Exception hid) { Log.Hidden(hid); }
                if (drive.Length == 0) return false;
                if (!there.TryGetValue(drive, out bool yes)) there[drive] = yes = DriveThere(drive);
                return !yes;
            }
            List<string> missing; lock (gate) missing = all.Keys.Where(k => !here.Contains(k)).ToList();
            missing.RemoveAll(Away);
            lock (gate) foreach (var gone in missing) if (all.TryGetValue(gone, out var e)) { chars -= e.Words.Length; all.Remove(gone); unsaved++; }
            bool ocr = photos;
            SortedSet<(long ticks, string path)> byAge = null;   // made only once the index is full
            // documents first, the newest first; pictures (the slow ones) after them
            foreach (var f in files.Where(x => !x.IsDir && FindText.Supports(x.Ext, x.Size, photos)).OrderBy(x => FindText.IsPhoto(x.Ext)).ThenByDescending(x => x.Ticks))
            {
                if (ct.IsCancellationRequested) break;
                lock (gate)
                {
                    if (all.TryGetValue(f.Path, out var had) && had.Ticks == f.Ticks && had.Size == f.Size) continue;
                    if (chars >= MaxChars)
                    {
                        // full: the oldest files make room for newer ones, never the other way round
                        if (byAge == null) byAge = new SortedSet<(long, string)>(all.Where(x => x.Value.Words.Length > 0).Select(x => (x.Value.Ticks, x.Key)));
                        while (chars >= MaxChars && byAge.Count > 0 && byAge.Min.ticks < f.Ticks)
                        {
                            var old = byAge.Min; byAge.Remove(old);
                            if (all.TryGetValue(old.path, out var e) && e.Ticks == old.ticks) { chars -= e.Words.Length; all.Remove(old.path); unsaved++; }
                        }
                        if (chars >= MaxChars) continue;
                    }
                }
                if (!ocr && FindText.IsPhoto(f.Ext)) continue;
                if (wait != null && !wait()) break;
                try { if (((int)File.GetAttributes(f.Path) & FindIndex.CloudOnly) != 0) continue; } catch { continue; }   // never download a cloud file just to index it
                string words = "";
                try { words = FindText.Words(Reader(f.Path, ct)); }
                catch (OperationCanceledException) { break; }
                catch (ConvertError ex)
                {
                    Log.Write("content index: " + ex.Message);
                    if (FindText.IsPhoto(f.Ext) && ex.Message.Contains("no OCR")) { ocr = false; continue; }   // Windows can't read pictures yet: this one is read once it can
                }
                catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33) { continue; }   // in use: the next pass reads it
                catch (Exception ex) { Log.Hidden(ex); }   // damaged or not his to read: remembered as empty until it changes
                lock (gate)
                {
                    if (all.TryGetValue(f.Path, out var old)) chars -= old.Words.Length;
                    all[f.Path] = new Entry { Ticks = f.Ticks, Size = f.Size, Words = words };
                    chars += words.Length;
                    if (byAge != null && words.Length > 0) byAge.Add((f.Ticks, f.Path));
                }
                read++;
                if (++unsaved >= 200) { Save(); unsaved = 0; }
            }
            if (unsaved > 0 && !ct.IsCancellationRequested) Save();
            return read;
        }

        // files whose words start with every term
        public List<string> Search(IList<string> terms, int max)
        {
            var found = new List<(string path, long ticks, int whole)>();
            var keys = terms.Where(t => t.Length >= 2).Select(t => " " + t).ToList();
            if (keys.Count == 0) return new List<string>();
            lock (gate)
                foreach (var kv in all)
                {
                    if (kv.Value.Words.Length == 0 || !keys.All(k => kv.Value.Words.IndexOf(k, StringComparison.Ordinal) >= 0)) continue;
                    found.Add((kv.Key, kv.Value.Ticks, keys.Count(k => kv.Value.Words.IndexOf(k + " ", StringComparison.Ordinal) >= 0)));
                }
            return found.OrderByDescending(x => x.whole).ThenByDescending(x => x.ticks).Take(max).Select(x => x.path).ToList();
        }
    }
}
