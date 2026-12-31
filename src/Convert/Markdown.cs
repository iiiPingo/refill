using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // Markdown without an engine: to a web page (which Word or LibreOffice then turns into PDF or Word) and to plain text.
    // Covers what notes and READMEs use: headings, paragraphs, bold, italic, strike, code, code blocks, links, pictures,
    // lists (nested, numbered, task boxes), quotes, rules and tables. Arabic paragraphs read right to left (dir="auto").
    static class Markdown
    {
        public static string ToHtml(string md, string title, string baseFolder = null)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\n<html>\n<head>\n<meta charset=\"utf-8\">\n<title>").Append(Esc(title ?? "")).Append("</title>\n");
            // pictures beside the .md keep working once the page is copied elsewhere to become a PDF
            if (!string.IsNullOrEmpty(baseFolder)) sb.Append("<base href=\"").Append(Attr(new Uri(baseFolder.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar).AbsoluteUri)).Append("\">\n");
            sb.Append("<style>\n")
              .Append("body{font-family:'Segoe UI',Arial,sans-serif;font-size:11pt;line-height:1.5;max-width:46em;margin:2em auto;padding:0 1em;color:#1a1a1a}\n")
              .Append("pre{background:#f4f4f4;padding:.7em;border-radius:4px;overflow:auto;font-size:10pt}code{font-family:Consolas,monospace;background:#f4f4f4;padding:0 .2em}\n")
              .Append("pre code{background:none;padding:0}blockquote{border-left:3px solid #ccc;margin:0;padding-left:1em;color:#555}\n")
              .Append("table{border-collapse:collapse}th,td{border:1px solid #bbb;padding:.3em .6em}th{background:#f0f0f0}img{max-width:100%}\n")
              .Append("</style>\n</head>\n<body>\n");
            Blocks(Lines(md), sb);
            sb.Append("</body>\n</html>\n");
            return sb.ToString();
        }

        static List<string> Lines(string md) => (md ?? "").Replace("\u0001", "").Replace("\u0002", "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ").Split('\n').ToList();

        static readonly Regex heading = new Regex(@"^ {0,3}(#{1,6})\s+(.*?)\s*#*\s*$");
        static readonly Regex fence = new Regex(@"^ {0,3}(```+|~~~+)\s*([\w+#.-]*)");
        static readonly Regex rule = new Regex(@"^ {0,3}([-*_])( *\1){2,} *$");
        static readonly Regex bullet = new Regex(@"^( *)([-*+])\s+(.*)$");
        static readonly Regex number = new Regex(@"^( *)(\d{1,9})[.)]\s+(.*)$");
        static readonly Regex tableSep = new Regex(@"^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$");

        static void Blocks(List<string> lines, StringBuilder sb)
        {
            int i = 0;
            while (i < lines.Count)
            {
                string l = lines[i];
                if (l.Trim().Length == 0) { i++; continue; }
                Match m;
                if ((m = fence.Match(l)).Success)
                {
                    string close = m.Groups[1].Value;
                    var code = new List<string>();
                    i++;
                    while (i < lines.Count && !lines[i].TrimStart().StartsWith(close)) code.Add(lines[i++]);
                    i++;
                    sb.Append("<pre><code").Append(m.Groups[2].Value.Length > 0 ? " class=\"language-" + Esc(m.Groups[2].Value) + "\"" : "").Append(">")
                      .Append(Esc(string.Join("\n", code))).Append("</code></pre>\n");
                    continue;
                }
                if ((m = heading.Match(l)).Success)
                {
                    int n = m.Groups[1].Value.Length;
                    sb.Append("<h").Append(n).Append(" dir=\"auto\">").Append(Inline(m.Groups[2].Value)).Append("</h").Append(n).Append(">\n");
                    i++; continue;
                }
                if (rule.IsMatch(l)) { sb.Append("<hr>\n"); i++; continue; }
                if (l.TrimStart().StartsWith(">"))
                {
                    var inner = new List<string>();
                    while (i < lines.Count && lines[i].Trim().Length > 0 && lines[i].TrimStart().StartsWith(">"))
                    {
                        string t = lines[i].TrimStart().Substring(1);
                        inner.Add(t.StartsWith(" ") ? t.Substring(1) : t);
                        i++;
                    }
                    sb.Append("<blockquote>\n");
                    Blocks(inner, sb);
                    sb.Append("</blockquote>\n");
                    continue;
                }
                if (bullet.IsMatch(l) || number.IsMatch(l)) { i = List(lines, i, sb); continue; }
                if (l.Contains("|") && i + 1 < lines.Count && tableSep.IsMatch(lines[i + 1]) && lines[i + 1].Contains("-")) { i = Table(lines, i, sb); continue; }
                if (l.StartsWith("    ") && l.Trim().Length > 0)
                {
                    var code = new List<string>();
                    while (i < lines.Count && (lines[i].StartsWith("    ") || lines[i].Trim().Length == 0)) { code.Add(lines[i].Length >= 4 ? lines[i].Substring(4) : ""); i++; }
                    while (code.Count > 0 && code[code.Count - 1].Length == 0) code.RemoveAt(code.Count - 1);
                    sb.Append("<pre><code>").Append(Esc(string.Join("\n", code))).Append("</code></pre>\n");
                    continue;
                }
                // a paragraph: lines until a blank line or another block starts
                var para = new List<string>();
                while (i < lines.Count && lines[i].Trim().Length > 0
                       && !(para.Count > 0 && (heading.IsMatch(lines[i]) || fence.IsMatch(lines[i]) || rule.IsMatch(lines[i]) || lines[i].TrimStart().StartsWith(">") || bullet.IsMatch(lines[i]) || number.IsMatch(lines[i])
                           || (lines[i].Contains("|") && i + 1 < lines.Count && tableSep.IsMatch(lines[i + 1]) && lines[i + 1].Contains("-")))))
                {
                    // Setext headings: a line of === or --- under the text
                    if (para.Count > 0 && Regex.IsMatch(lines[i], @"^ {0,3}(=+|-+)\s*$"))
                    {
                        int n = lines[i].Trim()[0] == '=' ? 1 : 2;
                        sb.Append("<h").Append(n).Append(" dir=\"auto\">").Append(Inline(string.Join(" ", para.Select(x => x.Trim())))).Append("</h").Append(n).Append(">\n");
                        para.Clear(); i++;
                        goto next;
                    }
                    para.Add(lines[i]); i++;
                }
                sb.Append("<p dir=\"auto\">").Append(string.Join("<br>\n", Joined(para))).Append("</p>\n");
            next:;
            }
        }

        // lines of one paragraph: two trailing spaces (or a backslash) break the line, otherwise they run together
        static IEnumerable<string> Joined(List<string> para)
        {
            var cur = new StringBuilder();
            foreach (var raw in para)
            {
                bool hard = raw.EndsWith("  ") || raw.EndsWith("\\");
                string t = raw.Trim().TrimEnd('\\');
                if (cur.Length > 0) cur.Append(' ');
                cur.Append(t);
                if (hard) { yield return Inline(cur.ToString()); cur.Clear(); }
            }
            if (cur.Length > 0) yield return Inline(cur.ToString());
        }

        static int List(List<string> lines, int i, StringBuilder sb)
        {
            var first = bullet.Match(lines[i]);
            bool ordered = !first.Success;
            if (ordered) first = number.Match(lines[i]);
            int indent = first.Groups[1].Value.Length;
            string start = ordered && first.Groups[2].Value != "1" ? " start=\"" + int.Parse(first.Groups[2].Value) + "\"" : "";
            sb.Append(ordered ? "<ol" + start + ">\n" : "<ul>\n");
            while (i < lines.Count)
            {
                var m = ordered ? number.Match(lines[i]) : bullet.Match(lines[i]);
                if (!m.Success || m.Groups[1].Value.Length != indent) break;
                string text = m.Groups[3].Value;
                i++;
                // the item's own wrapped lines, and anything indented under it (a nested list)
                var sub = new List<string>();
                while (i < lines.Count)
                {
                    string l = lines[i];
                    if (l.Trim().Length == 0) { if (i + 1 < lines.Count && Indent(lines[i + 1]) > indent) { sub.Add(""); i++; continue; } break; }
                    int ind = Indent(l);
                    if (ind <= indent && (bullet.IsMatch(l) || number.IsMatch(l))) break;
                    if (ind <= indent && sub.Count == 0 && !bullet.IsMatch(l) && !number.IsMatch(l)) { text += " " + l.Trim(); i++; continue; }
                    if (ind <= indent) break;
                    sub.Add(l.Substring(Math.Min(l.Length, indent + 2)));
                    i++;
                }
                string box = "";
                var task = Regex.Match(text, @"^\[([ xX])\]\s+(.*)$");
                if (task.Success) { box = task.Groups[1].Value == " " ? "&#9744; " : "&#9745; "; text = task.Groups[2].Value; }
                sb.Append("<li dir=\"auto\">").Append(box).Append(Inline(text));
                if (sub.Count > 0) { sb.Append("\n"); Blocks(sub.Select(x => x.TrimStart().Length == 0 ? "" : x).ToList(), sb); }
                sb.Append("</li>\n");
            }
            sb.Append(ordered ? "</ol>\n" : "</ul>\n");
            return i;
        }

        static int Indent(string l) { int n = 0; while (n < l.Length && l[n] == ' ') n++; return n; }

        static int Table(List<string> lines, int i, StringBuilder sb)
        {
            var head = Cells(lines[i]);
            var align = Cells(lines[i + 1]).Select(c => c.StartsWith(":") && c.EndsWith(":") ? "center" : c.EndsWith(":") ? "right" : "").ToList();
            sb.Append("<table>\n<tr>");
            for (int c = 0; c < head.Count; c++) sb.Append(Cell("th", head[c], align, c));
            sb.Append("</tr>\n");
            i += 2;
            while (i < lines.Count && lines[i].Trim().Length > 0 && lines[i].Contains("|"))
            {
                var row = Cells(lines[i]);
                sb.Append("<tr>");
                for (int c = 0; c < head.Count; c++) sb.Append(Cell("td", c < row.Count ? row[c] : "", align, c));
                sb.Append("</tr>\n");
                i++;
            }
            sb.Append("</table>\n");
            return i;
        }

        static string Cell(string tag, string text, List<string> align, int c) =>
            "<" + tag + " dir=\"auto\"" + (c < align.Count && align[c].Length > 0 ? " style=\"text-align:" + align[c] + "\"" : "") + ">" + Inline(text) + "</" + tag + ">";

        static List<string> Cells(string row)
        {
            row = row.Trim();
            if (row.StartsWith("|")) row = row.Substring(1);
            if (row.EndsWith("|") && !row.EndsWith("\\|")) row = row.Substring(0, row.Length - 1);
            var cells = new List<string>(); var cur = new StringBuilder();
            for (int k = 0; k < row.Length; k++)
            {
                if (row[k] == '\\' && k + 1 < row.Length && row[k + 1] == '|') { cur.Append('|'); k++; }
                else if (row[k] == '|') { cells.Add(cur.ToString().Trim()); cur.Clear(); }
                else cur.Append(row[k]);
            }
            cells.Add(cur.ToString().Trim());
            return cells;
        }

        // ---------------------------------------------------------------- inline
        static readonly Regex codeSpan = new Regex(@"(`+)(.+?)\1");
        static readonly Regex image = new Regex(@"!\[([^\]]*)\]\(\s*<?([^)\s>]+)>?(?:\s+""([^""]*)"")?\s*\)");
        static readonly Regex link = new Regex(@"\[([^\]]+)\]\(\s*<?([^)\s>]+)>?(?:\s+""([^""]*)"")?\s*\)");
        static readonly Regex autoLink = new Regex(@"<(https?://[^>\s]+)>");

        public static string Inline(string s)
        {
            // code spans first: nothing inside them is touched
            var keep = new List<string>();
            string Hold(string html) { keep.Add(html); return "\u0001" + (keep.Count - 1) + "\u0002"; }
            s = codeSpan.Replace(s ?? "", m => Hold("<code>" + Esc(m.Groups[2].Value.Trim()) + "</code>"));
            s = Regex.Replace(s, @"\\([\\`*_{}\[\]()#+\-.!|~>])", m => Hold(Esc(m.Groups[1].Value)));
            s = image.Replace(s, m => Hold(SafePicture(m.Groups[2].Value) ? "<img src=\"" + Attr(m.Groups[2].Value) + "\" alt=\"" + Attr(m.Groups[1].Value) + "\">" : Esc(m.Groups[1].Value)));
            s = link.Replace(s, m => Hold("<a href=\"" + Attr(SafeUrl(m.Groups[2].Value)) + "\">" + Emphasis(Esc(m.Groups[1].Value)) + "</a>"));
            s = autoLink.Replace(s, m => Hold("<a href=\"" + Attr(m.Groups[1].Value) + "\">" + Esc(m.Groups[1].Value) + "</a>"));
            s = Emphasis(Esc(s));
            return Regex.Replace(s, "\u0001(\\d+)\u0002", m => keep[int.Parse(m.Groups[1].Value)]);
        }

        static string Emphasis(string s)
        {
            s = Regex.Replace(s, @"(\*\*\*|___)(?=\S)(.+?)(?<=\S)\1", "<strong><em>$2</em></strong>");
            s = Regex.Replace(s, @"(\*\*|__)(?=\S)(.+?)(?<=\S)\1", "<strong>$2</strong>");
            s = Regex.Replace(s, @"(?<![\w*])\*(?=\S)(.+?)(?<=\S)\*(?!\*)", "<em>$1</em>");
            s = Regex.Replace(s, @"(?<![\w_])_(?=\S)(.+?)(?<=\S)_(?![\w_])", "<em>$1</em>");
            s = Regex.Replace(s, @"~~(?=\S)(.+?)(?<=\S)~~", "<del>$1</del>");
            return s;
        }

        // Word and LibreOffice fetch every picture a page names. One on another computer (file://server, \\\\server, //server) would
        // send this Windows sign-in there, so only pictures beside the file and ones on the web are kept; others show their text
        internal static bool SafePicture(string u)
        {
            string p = (u ?? "").Trim(); try { p = Uri.UnescapeDataString(p); } catch (Exception hid) { Log.Hidden(hid); }
            p = p.Trim().Replace('\\', '/');
            if (p.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || p.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                return Uri.TryCreate(u.Trim(), UriKind.Absolute, out var web) && LookEdit.Outside(web);
            if (p.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return true;
            return p.Length > 0 && p[0] != '/' && !p.Contains(":") && !p.Any(char.IsControl) && !p.Split('/').Any(x => x.Trim() == "..");
        }

        // javascript: and the like never become a link
        static string SafeUrl(string u)
        {
            string l = (u ?? "").Trim().ToLowerInvariant();
            return l.StartsWith("javascript:") || l.StartsWith("vbscript:") || l.StartsWith("data:") ? "#" : u;
        }

        // only the characters HTML needs: Arabic and accents stay as they are (the page is UTF-8)
        static string Esc(string s) => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        static string Attr(string s) => Esc(s).Replace("\"", "&quot;");

        // ---------------------------------------------------------------- plain text
        public static string ToText(string md)
        {
            var o = new List<string>();
            bool inFence = false; string close = null;
            foreach (var raw in Lines(md))
            {
                string l = raw;
                var f = fence.Match(l);
                if (!inFence && f.Success) { inFence = true; close = f.Groups[1].Value; continue; }
                if (inFence) { if (l.TrimStart().StartsWith(close)) inFence = false; else o.Add(l); continue; }
                if (tableSep.IsMatch(l) && l.Contains("-")) continue;
                if (rule.IsMatch(l)) { o.Add(""); continue; }
                if (Regex.IsMatch(l, @"^ {0,3}(=+|-+)\s*$") && o.Count > 0 && o[o.Count - 1].Trim().Length > 0) continue;
                // escaped characters are held aside so they never start formatting, then put back as plain characters
                l = Regex.Replace(l, @"\\([\\`*_{}\[\]()#+\-.!|~>])", m => "\u0001" + (int)m.Groups[1].Value[0] + "\u0002");
                var h = heading.Match(l);
                if (h.Success) l = h.Groups[2].Value;
                l = Regex.Replace(l, @"^(\s*)>\s?", "$1");
                l = Regex.Replace(l, @"^(\s*)[-*+]\s+\[([ xX])\]\s+", m => m.Groups[1].Value + (m.Groups[2].Value == " " ? "[ ] " : "[x] "));
                l = Regex.Replace(l, @"^(\s*)[-*+]\s+", "$1- ");
                if (l.Contains("|") && l.Trim().StartsWith("|")) l = string.Join("    ", Cells(l));
                l = image.Replace(l, "$1");
                l = link.Replace(l, m => m.Groups[1].Value == m.Groups[2].Value ? m.Groups[1].Value : m.Groups[1].Value + " (" + m.Groups[2].Value + ")");
                l = autoLink.Replace(l, "$1");
                l = codeSpan.Replace(l, "$2");
                l = Regex.Replace(l, @"(\*\*\*|___|\*\*|__|~~)(?=\S)(.+?)(?<=\S)\1", "$2");
                l = Regex.Replace(l, @"(?<![\w*])\*(?=\S)(.+?)(?<=\S)\*", "$1");
                l = Regex.Replace(l, @"(?<![\w_])_(?=\S)(.+?)(?<=\S)_(?![\w_])", "$1");
                l = Regex.Replace(l, "\u0001(\\d+)\u0002", m => ((char)int.Parse(m.Groups[1].Value)).ToString());
                o.Add(l.TrimEnd());
            }
            return string.Join("\r\n", o).Trim('\r', '\n') + "\r\n";
        }

        // plain text (or OCR lines) as Markdown: each paragraph kept, characters that would turn into formatting escaped
        public static string FromText(IEnumerable<string> lines)
        {
            var sb = new StringBuilder();
            foreach (var raw in lines)
            {
                string l = (raw ?? "").TrimEnd();
                l = Regex.Replace(l, @"([\\`*_\[\]])", "\\$1");
                l = Regex.Replace(l, @"^(\s*)(#{1,6}\s|>|[-+]\s|\d+[.)]\s)", m => m.Groups[1].Value + "\\" + m.Groups[2].Value);
                sb.Append(l).Append(l.Length > 0 ? "  \n" : "\n");
            }
            return sb.ToString();
        }
    }
}
