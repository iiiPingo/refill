using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Refill
{
    // The converter's settings, kept in settings.ini as cv*= lines (hand-editable like the rest).
    sealed class ConvertOptions
    {
        public bool On;              // cvon=      the whole converter: a Convert page and right-click items (off by default)
        public bool Explorer;        // cvexplorer= "Convert with Refill" in Explorer's right-click menu (off by default)
        public string OcrLang = "";  // cvocrlang= "" = Windows' own languages, else a tag like ar-SA, or Tesseract's "ara+eng"
        public bool UseTesseract;    // cvocrplus= OCR+ instead of Windows' OCR
        public int JpgQuality = 90;  // cvjpg=
        public ScanMode ScanMode = ScanMode.Colour;   // cvscan= colour, grey, bw
        public bool ScanOcr = true;  // cvscanocr= scans come out searchable
        // cvlast= what each kind of file was last turned into (heic:jpg,mov:mp4,pdf:@pdfsmall): that choice is offered first next time
        public readonly Dictionary<string, string> Last = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string LastFor(string ext) => Last.TryGetValue(ext ?? "", out var t) ? t : null;
        public void Remember(string ext, string target, string presetId)
        {
            ext = (ext ?? "").TrimStart('.').ToLowerInvariant();
            string v = presetId != null ? "@" + presetId : target;
            bool ok(string x) => !string.IsNullOrEmpty(x) && x.Length <= 24 && x.All(c => char.IsLetterOrDigit(c) || c == '@' || c == '-' || c == '_');
            if (!ok(ext) || !ok(v)) return;
            Last[ext] = v;
            if (Last.Count > 60) Last.Remove(Last.Keys.First(k => k != ext));   // a short memory is enough
        }

        public void Read(string k, string v)
        {
            switch (k)
            {
                case "cvon": On = v == "1"; break;
                case "cvexplorer": Explorer = v == "1"; break;
                case "cvocrlang": OcrLang = (v ?? "").Trim(); break;
                case "cvocrplus": UseTesseract = v == "1"; break;
                case "cvjpg": if (int.TryParse(v, out int q)) JpgQuality = Math.Max(30, Math.Min(100, q)); break;
                case "cvscan": ScanMode = v == "grey" ? ScanMode.Grey : v == "bw" ? ScanMode.BlackWhite : ScanMode.Colour; break;
                case "cvscanocr": ScanOcr = v != "0"; break;
                case "cvlast":
                    Last.Clear();
                    foreach (var part in (v ?? "").Split(','))
                    {
                        int c = part.IndexOf(':');
                        if (c <= 0 || c == part.Length - 1) continue;
                        string e = part.Substring(0, c).Trim().ToLowerInvariant(), t = part.Substring(c + 1).Trim().ToLowerInvariant();
                        if (e.All(char.IsLetterOrDigit) && t.Length < 24 && t.All(ch => char.IsLetterOrDigit(ch) || ch == '@' || ch == '-')) Last[e] = t;
                    }
                    break;
            }
        }

        public void Write(StringBuilder sb)
        {
            sb.AppendLine("cvon=" + (On ? 1 : 0));
            sb.AppendLine("cvexplorer=" + (Explorer ? 1 : 0));
            sb.AppendLine("cvocrlang=" + OcrLang);
            sb.AppendLine("cvocrplus=" + (UseTesseract ? 1 : 0));
            sb.AppendLine("cvjpg=" + JpgQuality);
            sb.AppendLine("cvscan=" + (ScanMode == ScanMode.Grey ? "grey" : ScanMode == ScanMode.BlackWhite ? "bw" : "colour"));
            sb.AppendLine("cvscanocr=" + (ScanOcr ? 1 : 0));
            sb.AppendLine("cvlast=" + string.Join(",", Last.Select(kv => kv.Key + ":" + kv.Value)));
        }
    }

    // Files handed to Refill from outside ("Convert with Refill" in Explorer, refill.exe --convert a.heic b.docx):
    // written to a small inbox file, then the open window (or the one starting) picks them up. Windows starts one
    // Refill per selected file, so several can arrive within a second.
    static class ConvertInbox
    {
        public static string File => Path.Combine(Paths.DataDir, "convert-inbox.txt");

        public static void Add(IEnumerable<string> files)
        {
            var list = files.Where(f => !string.IsNullOrWhiteSpace(f) && (System.IO.File.Exists(f) || Directory.Exists(f))).ToList();
            if (list.Count == 0) return;
            for (int tries = 0; tries < 20; tries++)
            {
                try
                {
                    Directory.CreateDirectory(Paths.DataDir);
                    using (var fs = new FileStream(File, FileMode.Append, FileAccess.Write, FileShare.None))
                    using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
                        foreach (var f in list) w.WriteLine(Path.GetFullPath(f));
                    return;
                }
                catch (IOException) { Thread.Sleep(50); }
                catch (Exception ex) { Log.Write("convert inbox: " + ex.Message); return; }
            }
        }

        public static List<string> Take()
        {
            var res = new List<string>();
            for (int tries = 0; tries < 20; tries++)
            {
                try
                {
                    if (!System.IO.File.Exists(File)) return res;
                    using (var fs = new FileStream(File, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        using (var r = new StreamReader(fs, Encoding.UTF8, false, 4096, true))
                            res.AddRange(r.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries));
                        fs.SetLength(0);
                    }
                    return res.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                }
                catch (IOException) { Thread.Sleep(50); }
                catch (Exception ex) { Log.Write("convert inbox: " + ex.Message); return res; }
            }
            return res;
        }

        // the files after --convert on the command line
        public static List<string> FromArgs(string[] args)
        {
            int i = Array.FindIndex(args, a => string.Equals(a, "--convert", StringComparison.OrdinalIgnoreCase));
            return i < 0 ? new List<string>() : args.Skip(i + 1).Where(a => !a.StartsWith("--")).ToList();
        }
    }

    // "Convert with Refill" on every file's right-click menu (Windows 11 puts it under "Show more options").
    // Per user (HKCU), no admin rights; switched off again it's gone without a trace.
    static class ExplorerMenu
    {
        const string Key = @"Software\Classes\*\shell\RefillConvert";
        public static Func<bool?> FakeForTest;

        public static bool IsOn()
        {
            if (FakeForTest != null) return FakeForTest() == true;
            try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key + @"\command")) return k != null; } catch { return false; }
        }

        public static void Set(bool on, string exe)
        {
            if (FakeForTest != null) return;
            try
            {
                if (!on) { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(Key, false); return; }
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key))
                {
                    k.SetValue("", "Convert with Refill");
                    k.SetValue("Icon", "\"" + exe + "\",0");
                    k.SetValue("MultiSelectModel", "Player");
                }
                using (var c = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key + @"\command"))
                    c.SetValue("", "\"" + exe + "\" --convert \"%1\"");
            }
            catch (Exception ex) { Log.Write("explorer menu: " + ex.Message); }
        }
    }
}
