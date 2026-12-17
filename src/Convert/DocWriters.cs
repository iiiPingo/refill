using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;

namespace Refill
{
    // A plain (stored, uncompressed) zip writer: enough for a .docx, without System.IO.Compression.
    sealed class ZipStore : IDisposable
    {
        readonly Stream s;
        readonly List<(string name, uint crc, int size, long offset)> entries = new List<(string, uint, int, long)>();
        public ZipStore(Stream output) { s = output; }

        public void Add(string name, byte[] data)
        {
            long at = s.Position;
            uint crc = Crc32(data);
            var n = Encoding.UTF8.GetBytes(name);
            var w = new BinaryWriter(s, Encoding.UTF8, true);
            w.Write(0x04034b50); w.Write((short)20); w.Write((short)0x0800); w.Write((short)0); w.Write((short)0); w.Write((short)0x21);
            w.Write(crc); w.Write(data.Length); w.Write(data.Length); w.Write((short)n.Length); w.Write((short)0);
            w.Write(n); w.Write(data);
            w.Flush();
            entries.Add((name, crc, data.Length, at));
        }

        public void Dispose()
        {
            long dirAt = s.Position;
            var w = new BinaryWriter(s, Encoding.UTF8, true);
            foreach (var e in entries)
            {
                var n = Encoding.UTF8.GetBytes(e.name);
                w.Write(0x02014b50); w.Write((short)20); w.Write((short)20); w.Write((short)0x0800); w.Write((short)0); w.Write((short)0); w.Write((short)0x21);
                w.Write(e.crc); w.Write(e.size); w.Write(e.size); w.Write((short)n.Length); w.Write((short)0); w.Write((short)0);
                w.Write((short)0); w.Write((short)0); w.Write(0); w.Write((int)e.offset); w.Write(n);
            }
            long dirLen = s.Position - dirAt;
            w.Write(0x06054b50); w.Write((short)0); w.Write((short)0); w.Write((short)entries.Count); w.Write((short)entries.Count);
            w.Write((int)dirLen); w.Write((int)dirAt); w.Write((short)0);
            w.Flush();
        }

        static uint[] table;
        public static uint Crc32(byte[] data)
        {
            if (table == null)
            {
                var t = new uint[256];
                for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[i] = c; }
                table = t;
            }
            uint crc = 0xFFFFFFFF;
            foreach (var b in data) crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return ~crc;
        }
    }

    // Plain text to a Word file, one paragraph per line. Arabic (or any right-to-left) lines are marked right to left.
    static class DocxWriter
    {
        public static void Write(string path, IEnumerable<string> lines)
        {
            var body = new StringBuilder();
            foreach (var raw in lines)
            {
                string line = Clean(raw ?? "");
                bool rtl = Bidi.IsRtl(line);
                body.Append("<w:p>");
                if (rtl) body.Append("<w:pPr><w:bidi/></w:pPr>");
                if (line.Length > 0)
                    body.Append("<w:r>").Append(rtl ? "<w:rPr><w:rtl/></w:rPr>" : "").Append("<w:t xml:space=\"preserve\">").Append(SecurityElement.Escape(line)).Append("</w:t></w:r>");
                body.Append("</w:p>");
            }
            const string ns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
            string doc = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document " + ns + "><w:body>" + body +
                         "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\" w:header=\"0\" w:footer=\"0\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>";
            string types = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                           "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                           "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>";
            string rels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                          "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>";
            var utf8 = new UTF8Encoding(false);
            using (var fs = File.Create(path))
            using (var z = new ZipStore(fs))
            {
                z.Add("[Content_Types].xml", utf8.GetBytes(types));
                z.Add("_rels/.rels", utf8.GetBytes(rels));
                z.Add("word/document.xml", utf8.GetBytes(doc));
            }
        }

        // XML 1.0 has no room for most control characters
        static string Clean(string s) => new string(s.Where(c => c == '\t' || c >= 0x20 && c != 0xFFFE && c != 0xFFFF).ToArray());
    }

    static class Bidi
    {
        // the first strong character decides (Hebrew, Arabic, Syriac, Thaana, N'Ko and the Arabic presentation forms)
        public static bool IsRtl(string s)
        {
            foreach (char c in s ?? "")
            {
                if ((c >= 0x0590 && c <= 0x08FF) || (c >= 0xFB1D && c <= 0xFDFF) || (c >= 0xFE70 && c <= 0xFEFF)) return true;
                if (char.IsLetter(c)) return false;
            }
            return false;
        }
    }

    // A word found on a page: its text and box in the page picture's pixels (top-left origin).
    sealed class OcrWord { public string Text; public float X, Y, W, H; }
    sealed class OcrLine { public List<OcrWord> Words = new List<OcrWord>(); public string Text => string.Join(" ", Words.Select(w => w.Text)); }
    sealed class OcrPage { public int Width, Height; public List<OcrLine> Lines = new List<OcrLine>(); public string Text => string.Join("\r\n", Lines.Select(l => l.Text)); }

    // A small PDF writer for pages that are pictures: one JPEG per page, plus (for OCR) an invisible text layer so the PDF
    // can be searched and copied from. The hidden text uses one Unicode font (Identity-H with a ToUnicode map), so Arabic
    // and Latin both copy out right.
    sealed class PdfWriter : IDisposable
    {
        readonly Stream s;
        readonly List<long> offsets = new List<long> { 0 };
        readonly List<int> pages = new List<int>();
        int fontObj;
        static readonly CultureInfo inv = CultureInfo.InvariantCulture;

        public PdfWriter(Stream output)
        {
            s = output;
            Raw("%PDF-1.5\n%\xE2\xE3\xCF\xD3\n");
            offsets.Add(0); offsets.Add(0);   // 1 = catalog, 2 = pages: written at the end
        }

        void Raw(string text) { var b = Encoding.GetEncoding(28591).GetBytes(text); s.Write(b, 0, b.Length); }
        void Bytes(byte[] b) => s.Write(b, 0, b.Length);
        int NewObj() { offsets.Add(0); return offsets.Count - 1; }
        void Begin(int id) { offsets[id] = s.Position; Raw(id + " 0 obj\n"); }
        void End() => Raw("\nendobj\n");
        static string F(double v) => v.ToString("0.###", inv);

        int Font()
        {
            if (fontObj != 0) return fontObj;
            int type0 = NewObj(), cid = NewObj(), desc = NewObj(), cmap = NewObj();
            Begin(type0); Raw("<< /Type /Font /Subtype /Type0 /BaseFont /RefillHidden /Encoding /Identity-H /DescendantFonts [" + cid + " 0 R] /ToUnicode " + cmap + " 0 R >>"); End();
            Begin(cid); Raw("<< /Type /Font /Subtype /CIDFontType2 /BaseFont /RefillHidden /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor " + desc + " 0 R /DW 500 /CIDToGIDMap /Identity >>"); End();
            Begin(desc); Raw("<< /Type /FontDescriptor /FontName /RefillHidden /Flags 4 /FontBBox [0 -200 1000 900] /ItalicAngle 0 /Ascent 900 /Descent -200 /CapHeight 700 /StemV 80 >>"); End();
            var cm = new StringBuilder();
            cm.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
            cm.Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
            for (int block = 0; block < 256; block += 100)
            {
                int n = Math.Min(100, 256 - block);
                cm.Append(n).Append(" beginbfrange\n");
                for (int hi = block; hi < block + n; hi++) cm.AppendFormat("<{0:X2}00> <{0:X2}FF> <{0:X2}00>\n", hi);
                cm.Append("endbfrange\n");
            }
            cm.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend");
            Stream(cmap, Encoding.ASCII.GetBytes(cm.ToString()), "");
            fontObj = type0;
            return fontObj;
        }

        void Stream(int id, byte[] data, string dict)
        {
            Begin(id);
            Raw("<< " + dict + " /Length " + data.Length + " >>\nstream\n");
            Bytes(data);
            Raw("\nendstream");
            End();
        }

        // one page: the picture fills it; widthPt x heightPt is the page size in points (1/72 inch)
        public void AddPage(byte[] jpeg, int pxW, int pxH, double widthPt, double heightPt, OcrPage text = null, bool grey = false)
        {
            int img = NewObj();
            Stream(img, jpeg, "/Type /XObject /Subtype /Image /Width " + pxW + " /Height " + pxH + " /ColorSpace /" + (grey ? "DeviceGray" : "DeviceRGB") + " /BitsPerComponent 8 /Filter /DCTDecode");
            var c = new StringBuilder();
            c.Append("q ").Append(F(widthPt)).Append(" 0 0 ").Append(F(heightPt)).Append(" 0 0 cm /Im0 Do Q\n");
            bool hasText = text != null && text.Lines.Any(l => l.Words.Count > 0);
            if (hasText)
            {
                double kx = widthPt / Math.Max(1, text.Width), ky = heightPt / Math.Max(1, text.Height);
                c.Append("BT 3 Tr\n");
                foreach (var line in text.Lines)
                    foreach (var w in line.Words)
                    {
                        if (string.IsNullOrEmpty(w.Text) || w.W <= 0 || w.H <= 0) continue;
                        double size = Math.Max(1, w.H * ky * 0.95);
                        double natural = size * 0.5 * w.Text.Length;   // DW 500
                        double tz = natural > 0 ? w.W * kx / natural * 100 : 100;
                        double x = w.X * kx, y = heightPt - (w.Y + w.H) * ky + size * 0.2;
                        c.Append("/F1 ").Append(F(size)).Append(" Tf ").Append(F(tz)).Append(" Tz 1 0 0 1 ").Append(F(x)).Append(' ').Append(F(y)).Append(" Tm <");
                        foreach (char ch in w.Text) c.Append(((int)ch).ToString("X4"));
                        c.Append("> Tj\n");
                    }
                c.Append("ET\n");
            }
            int content = NewObj();
            Stream(content, Encoding.ASCII.GetBytes(c.ToString()), "");
            string fontRes = hasText ? " /Font << /F1 " + Font() + " 0 R >>" : "";
            int page = NewObj();
            Begin(page);
            Raw("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + F(widthPt) + " " + F(heightPt) + "] /Resources << /XObject << /Im0 " + img + " 0 R >>" + fontRes + " >> /Contents " + content + " 0 R >>");
            End();
            pages.Add(page);
        }

        public int PageCount => pages.Count;

        public void Dispose()
        {
            Begin(2); Raw("<< /Type /Pages /Count " + pages.Count + " /Kids [" + string.Join(" ", pages.Select(p => p + " 0 R")) + "] >>"); End();
            Begin(1); Raw("<< /Type /Catalog /Pages 2 0 R >>"); End();
            long xref = s.Position;
            Raw("xref\n0 " + offsets.Count + "\n0000000000 65535 f \n");
            for (int i = 1; i < offsets.Count; i++) Raw(offsets[i].ToString("D10") + " 00000 n \n");
            Raw("trailer\n<< /Size " + offsets.Count + " /Root 1 0 R /Info << /Producer (Refill) >> >>\nstartxref\n" + xref + "\n%%EOF\n");
            s.Flush();
        }

        // page size for a picture: A4-ish, long side 842 pt, keeping the picture's shape
        public static void PageSize(int pxW, int pxH, out double w, out double h)
        {
            double k = 842.0 / Math.Max(1, Math.Max(pxW, pxH));
            w = pxW * k; h = pxH * k;
        }
    }
}
