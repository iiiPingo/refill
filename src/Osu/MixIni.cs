using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Refill
{
    // skin.ini editor that only touches the lines it is asked to: comments, blank lines, indentation,
    // unknown keys, line endings and encoding all stay as the skin's author wrote them.
    sealed class MixIni
    {
        readonly List<string> lines = new List<string>();
        string newline = "\r\n";
        bool endsWithNewline = true;
        Encoding encoding = new UTF8Encoding(false);
        byte[] bom = new byte[0];

        public bool Changed { get; private set; }

        // not valid UTF-8 (old Japanese or European skins): read byte for byte so nothing gets mangled
        static readonly Encoding Bytes = Encoding.GetEncoding(28591);

        // the same text, encoding and line endings, with Changed starting false
        public MixIni Clone()
        {
            var c = new MixIni { newline = newline, endsWithNewline = endsWithNewline, encoding = encoding, bom = bom, Changed = Changed };
            c.lines.AddRange(lines);
            return c;
        }

        public static MixIni Parse(string text)
        {
            var ini = new MixIni();
            ini.Read(text ?? "");
            return ini;
        }

        public static MixIni Load(string path) => Load(File.ReadAllBytes(path));
        static MixIni Load(byte[] data)
        {
            var ini = new MixIni();
            int skip = 0;
            if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) { skip = 3; ini.encoding = new UTF8Encoding(false); }
            else if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) { skip = 2; ini.encoding = new UnicodeEncoding(false, false); }
            else if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) { skip = 2; ini.encoding = new UnicodeEncoding(true, false); }
            else
            {
                try { new UTF8Encoding(false, true).GetString(data); ini.encoding = new UTF8Encoding(false); }
                catch (DecoderFallbackException) { ini.encoding = Bytes; }
            }
            ini.bom = data.Take(skip).ToArray();
            ini.Read(ini.encoding.GetString(data, skip, data.Length - skip));
            return ini;
        }

        // the skin.ini inside a .osk, the one nearest the top; null when it has none
        public static MixIni FromOsk(string osk)
        {
            using (var zip = System.IO.Compression.ZipFile.OpenRead(osk))
            {
                var e = zip.Entries.Where(x => x.Name.Equals("skin.ini", StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.FullName.Length).FirstOrDefault();
                if (e == null || e.Length > 1 << 20) return null;
                using (var from = e.Open())
                using (var to = new MemoryStream()) { from.CopyTo(to); return Load(to.ToArray()); }
            }
        }

        // the skin.ini of a skin folder, or a new minimal one when it has none
        public static MixIni LoadOrNew(string skinDir, string name)
        {
            string path = FindIn(skinDir);
            return path != null ? Load(path) : New(name);
        }

        public static string FindIn(string skinDir)
        {
            if (string.IsNullOrEmpty(skinDir) || !Directory.Exists(skinDir)) return null;
            return Directory.EnumerateFiles(skinDir, "*.ini", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(f => Path.GetFileName(f).Equals("skin.ini", StringComparison.OrdinalIgnoreCase));
        }

        public static MixIni New(string name)
        {
            var ini = Parse("[General]\r\nName: " + OneLine(name) + "\r\nVersion: 2.5\r\n");
            ini.Changed = true;
            return ini;
        }

        void Read(string text)
        {
            newline = text.Contains("\r\n") || !text.Contains("\n") ? "\r\n" : "\n";
            endsWithNewline = text.Length == 0 || text.EndsWith("\n");
            var parts = text.Split('\n');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i == parts.Length - 1 && parts[i].Length == 0) break;
                string l = parts[i];
                if (newline == "\r\n" && l.EndsWith("\r")) l = l.Substring(0, l.Length - 1);
                lines.Add(l);
            }
        }

        public string Text => string.Join(newline, lines) + (endsWithNewline && lines.Count > 0 ? newline : "");

        public byte[] ToBytes() => bom.Concat(encoding.GetBytes(Text)).ToArray();

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            File.WriteAllBytes(path, ToBytes());
        }

        static string SectionName(string line)
        {
            string t = line.Trim();
            if (!t.StartsWith("[")) return null;
            int end = t.IndexOf(']');
            return end > 1 ? t.Substring(1, end - 1).Trim() : null;
        }

        static bool TryKey(string line, out string key, out string value)
        {
            key = value = null;
            string t = line.Trim();
            if (t.Length == 0 || t.StartsWith("//") || t.StartsWith("[")) return false;
            int i = t.IndexOf(':');
            if (i <= 0) return false;
            key = t.Substring(0, i).Trim();
            value = t.Substring(i + 1);
            int comment = value.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0) value = value.Substring(0, comment);
            value = value.Trim();
            return key.Length > 0;
        }

        // line numbers of every "key:" line inside any section with this name
        List<int> Find(string section, string key)
        {
            var found = new List<int>();
            bool inside = false;
            for (int i = 0; i < lines.Count; i++)
            {
                string s = SectionName(lines[i]);
                if (s != null) { inside = s.Equals(section, StringComparison.OrdinalIgnoreCase); continue; }
                if (inside && TryKey(lines[i], out var k, out _) && k.Equals(key, StringComparison.OrdinalIgnoreCase)) found.Add(i);
            }
            return found;
        }

        int SectionStart(string section) => lines.FindIndex(l => string.Equals(SectionName(l), section, StringComparison.OrdinalIgnoreCase));

        public bool HasSection(string section) => SectionStart(section) >= 0;

        public string Get(string section, string key)
        {
            var at = Find(section, key);
            if (at.Count == 0) return null;
            TryKey(lines[at[at.Count - 1]], out _, out var v);
            return v;
        }

        public IEnumerable<KeyValuePair<string, string>> Entries(string section)
        {
            bool inside = false;
            foreach (var l in lines)
            {
                string s = SectionName(l);
                if (s != null) { inside = s.Equals(section, StringComparison.OrdinalIgnoreCase); continue; }
                if (inside && TryKey(l, out var k, out var v)) yield return new KeyValuePair<string, string>(k, v);
            }
        }

        public void Set(string section, string key, string value)
        {
            value = OneLine(value);
            if (encoding == Bytes && value.Any(c => c > 255)) value = Bytes.GetString(Encoding.UTF8.GetBytes(value));
            var at = Find(section, key);
            if (at.Count > 0)
            {
                if (at.Count == 1 && Get(section, key) == value) return;
                string old = lines[at[0]];
                string indent = old.Substring(0, old.Length - old.TrimStart().Length);
                string name = old.TrimStart();
                name = name.Substring(0, name.IndexOf(':')).TrimEnd();
                lines[at[0]] = indent + name + ": " + value;
                for (int i = at.Count - 1; i > 0; i--) lines.RemoveAt(at[i]);
                Changed = true;
                return;
            }

            int start = SectionStart(section);
            if (start < 0)
            {
                if (section.Equals("General", StringComparison.OrdinalIgnoreCase))
                {
                    lines.InsertRange(0, new[] { "[General]", key + ": " + value, "" });
                }
                else
                {
                    if (lines.Count > 0 && lines[lines.Count - 1].Trim().Length > 0) lines.Add("");
                    lines.Add("[" + section + "]");
                    lines.Add(key + ": " + value);
                }
                Changed = true;
                return;
            }

            // after the section's last line that says something
            int last = start;
            for (int i = start + 1; i < lines.Count && SectionName(lines[i]) == null; i++)
                if (TryKey(lines[i], out _, out _)) last = i;
            lines.Insert(last + 1, key + ": " + value);
            Changed = true;
        }

        public void Remove(string section, string key)
        {
            var at = Find(section, key);
            for (int i = at.Count - 1; i >= 0; i--) { lines.RemoveAt(at[i]); Changed = true; }
        }

        // every section with this name, header and body
        public void RemoveSection(string section)
        {
            for (int start = SectionStart(section); start >= 0; start = SectionStart(section))
            {
                int end = start + 1;
                while (end < lines.Count && SectionName(lines[end]) == null) end++;
                lines.RemoveRange(start, end - start);
                Changed = true;
            }
        }

        // a [General] block is needed; "Version" is only added to files Refill creates, because adding it
        // to an old skin that never had one would change how osu! draws it
        public void EnsureGeneral()
        {
            if (HasSection("General")) return;
            lines.InsertRange(0, new[] { "[General]", "" });
            Changed = true;
        }

        public string Name
        {
            get => Get("General", "Name");
            set { EnsureGeneral(); Set("General", "Name", value); }
        }

        public string Author => Get("General", "Author");

        static string OneLine(string v) => (v ?? "").Replace("\r", " ").Replace("\n", " ").Replace("//", "/").Trim();
    }
}
