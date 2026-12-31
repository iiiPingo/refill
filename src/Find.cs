using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Refill
{
    // Quick search: the file names in the folders Refill sorts, watches or has linked, plus what only Refill knows about
    // them (the website a file came from, what it was called before, when it arrived). Its own settings file (find.ini),
    // so settings.ini is left as it is.
    class FindSettings
    {
        public bool Hotkey = true;            // key_on=
        public string Key = "Alt+Space";      // key=
        public bool Content;                  // content= search inside files (off until he turns it on)
        public bool Photos = true;            // photos= read the words in pictures too (only with content on)
        public long Cleared;                  // cleared= when the content index was last cleared (the watcher drops its copy)
        public bool Latest;                   // latest_on= the latest files strip (off until he turns it on, so nobody loses a key)
        public string LatestKey = "Ctrl+Alt+V";   // latest_key=
        public Dictionary<string, Point> LatestAt = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);   // latest_at= where he put it on each screen, in ten thousandths of the room there
        public bool Picker;                   // pickerbar= the bar under other apps' file windows (off until he turns it on)
        public List<string> PickerOff = new List<string>();   // pickeroff= apps it stays away from, their exe names with | between

        public static string File_ => Path.Combine(Paths.DataDir, "find.ini");

        public static FindSettings Load() { try { return Read(); } catch (Exception hid) { Log.Hidden(hid); return new FindSettings(); } }
        static FindSettings Read()
        {
            var s = new FindSettings();
            foreach (var line in (DataFile.ReadText(File_) ?? "").Split('\n'))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                if (k == "key_on") s.Hotkey = v != "0";
                else if (k == "key" && v.Length > 0) s.Key = v;
                else if (k == "content") s.Content = v == "1";
                else if (k == "photos") s.Photos = v != "0";
                else if (k == "cleared") long.TryParse(v, out s.Cleared);
                else if (k == "latest_on") s.Latest = v == "1";
                else if (k == "latest_key" && v.Length > 0) s.LatestKey = v;
                else if (k == "latest_at")
                    foreach (var one in v.Split('|'))
                    {
                        var p = one.Split('>');
                        if (p.Length == 3 && p[0].Length > 0 && int.TryParse(p[1], out int x) && int.TryParse(p[2], out int y)) s.LatestAt[p[0]] = new Point(x, y);
                    }
                else if (k == "pickerbar") s.Picker = v == "1";
                else if (k == "pickeroff") s.PickerOff = v.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            }
            return s;
        }

        // what was changed on a page since `was` was read; the rest may have been changed elsewhere meanwhile
        public void Take(FindSettings mine, FindSettings was)
        {
            if (mine.Hotkey != was.Hotkey) Hotkey = mine.Hotkey;
            if (mine.Key != was.Key) Key = mine.Key;
            if (mine.Content != was.Content) Content = mine.Content;
            if (mine.Photos != was.Photos) Photos = mine.Photos;
            if (mine.Cleared != was.Cleared) Cleared = mine.Cleared;
            if (mine.Latest != was.Latest) Latest = mine.Latest;
            if (mine.LatestKey != was.LatestKey) LatestKey = mine.LatestKey;
            if (mine.Picker != was.Picker) Picker = mine.Picker;
        }
        public FindSettings Copy() { var c = (FindSettings)MemberwiseClone(); c.PickerOff = PickerOff.ToList(); c.LatestAt = new Dictionary<string, Point>(LatestAt, LatestAt.Comparer); return c; }

        // read, change, write, with no other Refill process in between (the window and the hidden half both save it)
        public static void Change(Action<FindSettings> change)
        {
            try { DataFile.Locked("Local\\Refill.Find.v1", 5000, () => { var s = Read(); change(s); s.Save(); return true; }); }
            catch (Exception ex) { Log.Write("find settings: " + ex.Message); }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                DataFile.Write(File_, "key_on=" + (Hotkey ? 1 : 0) + "\nkey=" + Key + "\ncontent=" + (Content ? 1 : 0)
                    + "\nphotos=" + (Photos ? 1 : 0) + "\ncleared=" + Cleared.ToString(CultureInfo.InvariantCulture)
                    + "\nlatest_on=" + (Latest ? 1 : 0) + "\nlatest_key=" + LatestKey
                    + "\nlatest_at=" + string.Join("|", LatestAt.Select(a => a.Key + ">" + a.Value.X.ToString(CultureInfo.InvariantCulture) + ">" + a.Value.Y.ToString(CultureInfo.InvariantCulture)))
                    + "\npickerbar=" + (Picker ? 1 : 0) + "\npickeroff=" + string.Join("|", PickerOff) + "\n");
            }
            catch (Exception ex) { Log.Write("find settings: " + ex.Message); }
        }
    }

    // what he opens from search comes first next time. opened.tsv: path, how often, when last
    static class FindOpened
    {
        public static string File_ => Path.Combine(Paths.DataDir, "opened.tsv");
        public const int Keep = 500;

        public static Dictionary<string, (int count, DateTime last)> Load()
        {
            var d = new Dictionary<string, (int, DateTime)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(File_)) return d;
                foreach (var line in File.ReadAllLines(File_, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p.Length == 3 && int.TryParse(p[1], out int n) && long.TryParse(p[2], out long t) && t > 0 && t < DateTime.MaxValue.Ticks)
                        d[p[0]] = (n, new DateTime(t, DateTimeKind.Utc));
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return d;
        }

        public static void Note(string path)
        {
            try
            {
                var d = Load();
                d[path] = ((d.TryGetValue(path, out var v) ? v.count : 0) + 1, DateTime.UtcNow);
                Directory.CreateDirectory(Paths.DataDir);
                DataFile.Write(File_, string.Concat(d.OrderByDescending(x => x.Value.last).Take(Keep)
                    .Select(x => x.Key + "\t" + x.Value.count.ToString(CultureInfo.InvariantCulture) + "\t" + x.Value.last.Ticks.ToString(CultureInfo.InvariantCulture) + "\n")));
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
    }

    class FindItem
    {
        public string Path = "", Name = "", Site = "", Was = "";   // Was: its name before Refill moved or renamed it
        public bool IsDir, Linked;
        public long Size, Ticks;              // Ticks: last written (UTC)
        public DateTime When;                 // when it arrived or last changed (UTC)

        string lower, stem, ext, parent;
        string[] words;
        public string Lower => lower ?? (lower = Name.ToLowerInvariant());
        public string Ext => ext ?? (ext = IsDir ? "" : System.IO.Path.GetExtension(Lower));
        public string Stem => stem ?? (stem = Ext.Length > 0 && Ext.Length < Lower.Length ? Lower.Substring(0, Lower.Length - Ext.Length) : Lower);
        public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
        public string Parent => parent ?? (parent = (System.IO.Path.GetFileName(Folder) ?? "").ToLowerInvariant());
        // the words of the name, with where each starts: "DataStructures_hw2" is data, structures, hw, 2
        public string[] Words => words ?? (words = SplitWords(Name).Select(w => Stem.Substring(Math.Min(w.at, Stem.Length), Math.Max(0, Math.Min(w.len, Stem.Length - w.at)))).Where(w => w.Length > 0).ToArray());

        public static List<(int at, int len)> SplitWords(string name)
        {
            var list = new List<(int, int)>();
            int start = -1;
            for (int i = 0; i <= (name ?? "").Length; i++)
            {
                bool inWord = i < name.Length && char.IsLetterOrDigit(name[i]);
                bool split = inWord && start >= 0 && (char.IsUpper(name[i]) && char.IsLower(name[i - 1]) || char.IsDigit(name[i]) != char.IsDigit(name[i - 1]));
                if (start >= 0 && (!inWord || split)) { list.Add((start, i - start)); start = -1; }
                if (inWord && start < 0) start = i;
            }
            return list;
        }
    }

    // ---------------------------------------------------------------- the list of files
    static class FindIndex
    {
        public const int MaxItems = 150000, MaxDepth = 24;
        // cloud files that aren't on this PC (OneDrive files on demand): listed by name, never opened by the content index
        public const int CloudOnly = 0x1000 | 0x40000 | 0x400000;   // Offline, RecallOnOpen, RecallOnDataAccess

        public static List<(string dir, bool linked, bool deep)> Roots(Settings st)
        {
            var list = new List<(string, bool, bool)>();
            void Add(string dir, bool linked, bool deep)
            {
                if (string.IsNullOrWhiteSpace(dir)) return;
                string full = Paths.Full(dir);
                if (full.Length < 3 || full.TrimEnd(System.IO.Path.DirectorySeparatorChar, ':').Length <= 2) return;   // never a whole drive
                list.Add((full, linked, deep));
            }
            foreach (var lf in st.Linked) Add(lf.Path, true, lf.Subfolders);   // first: a linked folder keeps its "look only"
            if (!string.IsNullOrWhiteSpace(st.FilesRoot))
            {
                Add(st.FilesRoot, false, true);
                foreach (var d in st.AllTypeDirs()) Add(d, false, true);
            }
            foreach (var d in st.WatchedFolders()) Add(d, false, true);
            Add(st.DownloadDir, false, true);
            return list;
        }

        static bool Skip(string name, bool dir) =>
            name.Length == 0 || name[0] == '.' || name[0] == '$' || name[0] == '~'
            || (dir ? name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
                    : name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase)
                      || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

        public static List<FindItem> Build(Settings st, IList<MoveRecord> moves, IList<DlItem> downloads, CancellationToken ct, int max = MaxItems)
        {
            var list = new List<FindItem>();
            var byPath = new Dictionary<string, FindItem>(StringComparer.OrdinalIgnoreCase);
            var walked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = Roots(st);

            FindItem Put(FileSystemInfo f, bool isDir, bool linked)
            {
                if (byPath.TryGetValue(f.FullName, out var old)) return old;
                if (list.Count >= max) return null;
                var it = new FindItem { Path = f.FullName, Name = f.Name, IsDir = isDir };
                try { it.When = f.LastWriteTimeUtc; it.Ticks = it.When.Ticks; if (f is FileInfo fi) it.Size = fi.Length; } catch (Exception hid) { Log.Hidden(hid); }
                it.Linked = linked;   // linked folders are walked first, so a file in one stays "look only"
                list.Add(it);
                byPath[it.Path] = it;
                return it;
            }

            foreach (var root in roots)
            {
                var stack = new Stack<(DirectoryInfo dir, int depth)>();
                try { var d = new DirectoryInfo(root.dir); if (d.Exists) stack.Push((d, 0)); } catch (Exception hid) { Log.Hidden(hid); }
                while (stack.Count > 0 && list.Count < max)
                {
                    ct.ThrowIfCancellationRequested();
                    var (dir, depth) = stack.Pop();
                    if (!walked.Add(dir.FullName.TrimEnd(System.IO.Path.DirectorySeparatorChar))) continue;
                    try
                    {
                        foreach (var f in dir.EnumerateFileSystemInfos())
                        {
                            var at = f.Attributes;
                            bool isDir = (at & FileAttributes.Directory) != 0;
                            if ((at & (FileAttributes.Hidden | FileAttributes.System)) != 0 || Skip(f.Name, isDir)) continue;
                            Put(f, isDir, root.linked);
                            // junctions and links are never followed
                            if (isDir && root.deep && depth < MaxDepth && !FileOps.IsLink(f)) stack.Push(((DirectoryInfo)f, depth + 1));
                        }
                    }
                    catch (Exception hid) { Log.Hidden(hid); }   // no access, or gone while looking
                }
            }

            // what Refill remembers: moves he picked into other places, the website, the old name
            foreach (var m in moves ?? new List<MoveRecord>())
            {
                if (m.State != MoveState.Done || string.IsNullOrEmpty(m.To)) continue;
                if (!byPath.TryGetValue(m.To, out var it))
                {
                    try
                    {
                        if (File.Exists(m.To)) it = Put(new FileInfo(m.To), false, false);
                        else if (Directory.Exists(m.To)) it = Put(new DirectoryInfo(m.To), true, false);
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
                }
                if (it == null) continue;
                if (!string.IsNullOrEmpty(m.Site)) it.Site = m.Site;
                string was = System.IO.Path.GetFileName(m.From) ?? "";
                if (was.Length > 0 && !was.Equals(it.Name, StringComparison.OrdinalIgnoreCase)) it.Was = was.ToLowerInvariant();
                if (m.When > it.When) it.When = m.When;
            }
            foreach (var d in downloads ?? new List<DlItem>())
                if (d.State == "done" && d.Path.Length > 0 && byPath.TryGetValue(d.Path, out var it) && it.Site.Length == 0 && Downloads.IsWebLink(d.Url))
                    it.Site = Downloads.HostOf(d.Url);
            return list;
        }
    }

    // ---------------------------------------------------------------- what he typed
    class FindFilter
    {
        public string Word = "", Label = "";
        public Func<FindItem, bool> Test;
        public bool Passes(FindItem it) => Test(it) || Word.Length > 0 && it.Lower.Contains(Word);   // "big" also finds "big-o notes.pdf"
    }

    class FindQuery
    {
        public List<string> Terms = new List<string>();
        public List<FindFilter> Filters = new List<FindFilter>();
        public bool Empty => Terms.Count == 0 && Filters.Count == 0;
        public string FilterText => string.Join(" · ", Filters.Select(f => f.Label));

        static readonly Dictionary<string, (string label, string[] ext)> Types = new Dictionary<string, (string, string[])>
        {
            ["pdf"] = ("PDF", new[] { ".pdf" }),
            ["word"] = ("Word", new[] { ".doc", ".docx", ".odt", ".rtf" }),
            ["slides"] = ("Slides", new[] { ".ppt", ".pptx", ".odp", ".key" }),
            ["excel"] = ("Sheets", new[] { ".xls", ".xlsx", ".ods", ".csv" }),
            ["doc"] = ("Documents", new[] { ".pdf", ".doc", ".docx", ".odt", ".rtf", ".txt", ".md", ".ppt", ".pptx", ".xls", ".xlsx", ".epub" }),
            ["image"] = ("Pictures", new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".svg", ".avif" }),
            ["video"] = ("Videos", new[] { ".mp4", ".mkv", ".mov", ".webm", ".avi", ".wmv", ".m4v", ".flv", ".ts" }),
            ["audio"] = ("Audio", new[] { ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma" }),
            ["zip"] = ("Archives", new[] { ".zip", ".7z", ".rar", ".tar", ".gz", ".iso", ".osz" }),
            ["app"] = ("Programs", new[] { ".exe", ".msi", ".msix", ".appx" }),
            ["code"] = ("Code", new[] { ".cs", ".java", ".py", ".js", ".ts", ".c", ".h", ".cpp", ".rs", ".go", ".html", ".css", ".sql", ".sh", ".ps1", ".ipynb", ".asm" }),
        };
        static readonly Dictionary<string, string> Same = new Dictionary<string, string>
        {
            ["pdfs"] = "pdf", ["docs"] = "doc", ["document"] = "doc", ["documents"] = "doc", ["images"] = "image", ["photo"] = "image", ["photos"] = "image",
            ["picture"] = "image", ["pictures"] = "image", ["videos"] = "video", ["song"] = "audio", ["songs"] = "audio", ["music"] = "audio",
            ["zips"] = "zip", ["archive"] = "zip", ["archives"] = "zip", ["apps"] = "app", ["program"] = "app", ["programs"] = "app", ["installer"] = "app",
            ["installers"] = "app", ["powerpoint"] = "slides", ["spreadsheet"] = "excel", ["spreadsheets"] = "excel",
        };
        static readonly string[] Months = { "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december" };

        public static FindQuery Parse(string text, DateTime? nowLocal = null)
        {
            var q = new FindQuery();
            var now = nowLocal ?? DateTime.Now;
            var w = (text ?? "").ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            void Range(string word, string label, DateTime fromLocal, DateTime toLocal)
            {
                DateTime a = fromLocal.ToUniversalTime(), b = toLocal.ToUniversalTime();
                q.Filters.Add(new FindFilter { Word = word, Label = label, Test = it => it.When >= a && it.When < b });
            }
            var day = now.Date;
            var week = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));   // Monday
            var month = new DateTime(day.Year, day.Month, 1);
            for (int i = 0; i < w.Length; i++)
            {
                string t = w[i], next = i + 1 < w.Length ? w[i + 1] : "";
                if ((t == "this" || t == "last") && (next == "week" || next == "month" || next == "year"))
                {
                    bool last = t == "last";
                    DateTime from = next == "week" ? week.AddDays(last ? -7 : 0) : next == "month" ? month.AddMonths(last ? -1 : 0) : new DateTime(day.Year - (last ? 1 : 0), 1, 1);
                    DateTime to = !last ? day.AddDays(1) : next == "week" ? week : next == "month" ? month : new DateTime(day.Year, 1, 1);
                    Range(t + " " + next, t + " " + next, from, to);
                    i++;
                    continue;
                }
                if (t == "from" && next.Length > 0)
                {
                    string site = next;
                    q.Filters.Add(new FindFilter { Word = "", Label = "from " + site, Test = it => it.Site.IndexOf(site, StringComparison.OrdinalIgnoreCase) >= 0 || it.Parent.Contains(site) });
                    i++;
                    continue;
                }
                string kind = Same.TryGetValue(t, out var s) ? s : t;
                if (kind == "folder" || kind == "folders") { q.Filters.Add(new FindFilter { Word = t, Label = "Folders", Test = it => it.IsDir }); continue; }
                if (Types.TryGetValue(kind, out var type))
                {
                    var ext = new HashSet<string>(type.ext);
                    q.Filters.Add(new FindFilter { Word = t, Label = type.label, Test = it => !it.IsDir && ext.Contains(it.Ext) });
                    continue;
                }
                if (t == "today") { Range(t, "today", day, day.AddDays(1)); continue; }
                if (t == "yesterday") { Range(t, "yesterday", day.AddDays(-1), day); continue; }
                if (t == "big" || t == "large") { q.Filters.Add(new FindFilter { Word = t, Label = "over 100 MB", Test = it => it.Size >= 100L << 20 }); continue; }
                if (t == "huge") { q.Filters.Add(new FindFilter { Word = t, Label = "over 1 GB", Test = it => it.Size >= 1L << 30 }); continue; }
                if (t == "small") { q.Filters.Add(new FindFilter { Word = t, Label = "under 1 MB", Test = it => !it.IsDir && it.Size < 1L << 20 }); continue; }
                int m = Array.IndexOf(Months, t);
                if (m >= 0)
                {
                    var from = new DateTime(m + 1 > day.Month ? day.Year - 1 : day.Year, m + 1, 1);
                    Range(t, char.ToUpperInvariant(t[0]) + t.Substring(1), from, from.AddMonths(1));
                    continue;
                }
                q.Terms.Add(t);
            }
            return q;
        }
    }

    // ---------------------------------------------------------------- ranking
    class FindHit
    {
        public FindItem Item;
        public int Score;
        public List<(int at, int len)> Marks = new List<(int, int)>();   // the matched letters in the name
    }

    static class FindRank
    {
        public static List<FindHit> Run(IList<FindItem> items, FindQuery q, Dictionary<string, (int count, DateTime last)> opened, int limit, CancellationToken ct, DateTime? nowUtc = null)
        {
            var now = nowUtc ?? DateTime.UtcNow;
            var hits = new List<FindHit>();
            var rest = new List<FindItem>();
            for (int i = 0; i < items.Count; i++)
            {
                if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                var it = items[i];
                if (!q.Filters.All(f => f.Passes(it))) continue;
                var h = Score(it, q.Terms, false);
                if (h != null) hits.Add(h); else rest.Add(it);
            }
            // nothing much spelled right: allow a typo or two
            if (hits.Count < 5 && q.Terms.Any(t => t.Length >= 4))
                for (int i = 0; i < rest.Count; i++)
                {
                    if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                    var h = Score(rest[i], q.Terms, true);
                    if (h != null) hits.Add(h);
                }
            var starred = new HashSet<string>(Stars.All(), StringComparer.OrdinalIgnoreCase);
            // a star is worth less than any step in how well the name matched: it settles near ties and brings nothing up by itself
            foreach (var h in hits) h.Score += Bonus(h.Item, opened, now) + (starred.Contains(h.Item.Path) ? 4 : 0);
            return hits.OrderByDescending(h => h.Score).ThenByDescending(h => h.Item.When).Take(limit).ToList();
        }

        public static int Bonus(FindItem it, Dictionary<string, (int count, DateTime last)> opened, DateTime now)
        {
            int b = 0;
            if (opened != null && opened.TryGetValue(it.Path, out var o))
            {
                double age = (now - o.last).TotalDays;
                b += Math.Min(o.count, 10) * 4 + (age < 1 ? 30 : age < 7 ? 18 : age < 30 ? 8 : 0);
            }
            double days = (now - it.When).TotalDays;
            b += days < 2 ? 10 : days < 14 ? 5 : 0;
            return b - Math.Min(it.Name.Length, 60) / 10;
        }

        // null = a word of the query isn't in it
        public static FindHit Score(FindItem it, List<string> terms, bool typos)
        {
            var hit = new FindHit { Item = it };
            foreach (var t in terms)
            {
                int s = 0, at = it.Lower.IndexOf(t, StringComparison.Ordinal);
                if (at >= 0)
                {
                    int word = WordStart(it, t);
                    if (word >= 0) at = word;
                    s = it.Stem == t || it.Lower == t ? 100 : at == 0 ? 85 : word >= 0 ? 70 : 55;
                    hit.Marks.Add((at, t.Length));
                }
                else if (Initials(it, t, hit.Marks)) s = 45;
                else if (it.Was.Contains(t)) s = 35;
                else if (it.Site.Length > 0 && it.Site.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) s = 30;
                else if (it.Parent.Contains(t)) s = 25;
                else if (typos) s = Typo(it, t, hit.Marks);
                if (s == 0) return null;
                hit.Score += s;
            }
            return hit;
        }

        // where t starts a word of the name, or -1
        static int WordStart(FindItem it, string t)
        {
            foreach (var w in FindItem.SplitWords(it.Name))
                if (w.at + t.Length <= it.Lower.Length && string.CompareOrdinal(it.Lower, w.at, t, 0, t.Length) == 0) return w.at;
            return -1;
        }

        // "dsa" for "Data Structures Assignment"
        static bool Initials(FindItem it, string t, List<(int, int)> marks)
        {
            if (t.Length < 2) return false;
            var words = FindItem.SplitWords(it.Name);
            for (int start = 0; start + t.Length <= words.Count; start++)
            {
                int i = 0;
                while (i < t.Length && words[start + i].at < it.Lower.Length && it.Lower[words[start + i].at] == t[i]) i++;
                if (i < t.Length) continue;
                for (i = 0; i < t.Length; i++) marks.Add((words[start + i].at, 1));
                return true;
            }
            return false;
        }

        static int Typo(FindItem it, string t, List<(int, int)> marks)
        {
            if (t.Length < 4) return 0;
            int allow = t.Length >= 8 ? 2 : 1;
            foreach (var w in FindItem.SplitWords(it.Name))
            {
                if (w.at >= it.Lower.Length) continue;
                string word = it.Lower.Substring(w.at, Math.Min(w.len, it.Lower.Length - w.at));
                if (word.Length < 3) continue;
                if (Distance(word, t, allow) <= allow) { marks.Add((w.at, word.Length)); return 30; }
                if (word.Length > t.Length && Distance(word.Substring(0, t.Length), t, 1) <= 1) { marks.Add((w.at, t.Length)); return 22; }
            }
            return 0;
        }

        // edits between two words, a swap of neighbours counting as one; more than max comes back as max + 1
        public static int Distance(string a, string b, int max)
        {
            if (Math.Abs(a.Length - b.Length) > max) return max + 1;
            var two = new int[b.Length + 1];
            var one = new int[b.Length + 1];
            var cur = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) one[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                int best = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    int v = Math.Min(Math.Min(one[j] + 1, cur[j - 1] + 1), one[j - 1] + cost);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, two[j - 2] + 1);
                    cur[j] = v;
                    best = Math.Min(best, v);
                }
                if (best > max) return max + 1;
                var free = two; two = one; one = cur; cur = free;
            }
            return Math.Min(one[b.Length], max + 1);
        }
    }
}
