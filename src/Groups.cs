using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // Smart groups: a name, a folder and the signs its files share, learned from example files. groups.txt in the data
    // folder holds the signs and nothing else of a file; an older Refill leaves that file alone. A file's own words are only
    // ever compared with the signs: they are never written down, never logged and never become a path.
    enum SignKind { Course, Word, Site, Name, Type }

    sealed class Sign
    {
        public SignKind Kind; public string Text = "";
        public int Hits = 1;      // how many of his files had it
        public int Weak;          // it misled: it can't make Refill sure until as many right answers have come
        public bool Pending;      // seen in one of his answers only: it counts from the second one on
        public const int Misled = 3, Dead = 9;
        public bool Counts => !Pending && Weak < Dead;
        public bool Is(SignKind k, string text) => Kind == k && string.Equals(Text, text, StringComparison.OrdinalIgnoreCase);

        // as a small tag
        public string Label
        {
            get
            {
                switch (Kind)
                {
                    case SignKind.Site: return Groups.SiteName(Text);
                    case SignKind.Type: return Groups.TypeName(Text);
                    default: return Text;
                }
            }
        }

        // what he typed as a sign: a class, a file ending, a website, a name with # or *, else words that stand in the file
        public static Sign From(string typed)
        {
            string t = Groups.Plain(typed);
            if (t.Length == 0 || t.Length > 80) return null;
            var course = ClassSort.CoursesIn(ClassSort.CleanCourse(t) ?? "");
            if (course.Count == 1 && course[0].Length == (ClassSort.CleanCourse(t) ?? "").Length) return new Sign { Kind = SignKind.Course, Text = course[0] };
            if (t.IndexOf('#') >= 0 || t.IndexOf('*') >= 0) return t.Trim('#', '*', ' ', '.', '-', '_').Length < 2 ? null : new Sign { Kind = SignKind.Name, Text = t };
            if (Regex.IsMatch(t, @"^\.[A-Za-z0-9]{1,8}$")) return new Sign { Kind = SignKind.Type, Text = Groups.TypeOf(t) };
            string host = Zone.HostOf(t) ?? (Regex.IsMatch(t, @"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$") ? Zone.HostOf("https://" + t) : null);
            if (host != null) return new Sign { Kind = SignKind.Site, Text = host };
            string words = FindText.Words(t).Trim();
            return words.Length < 3 ? null : new Sign { Kind = SignKind.Word, Text = words };
        }
    }

    sealed class Group
    {
        public string Id = "", Name = "", Folder = "";
        public string Home = "";   // the folder itself as the drive knows it ("+": there, but the drive has no such ids), so a renamed one is found again; "": not made yet
        public int Examples; public bool Photos;   // Photos: made from pictures with words in them, so pictures are read for it
        public List<Sign> Signs = new List<Sign>(), Forgotten = new List<Sign>();
        public bool IsClass => Signs.Any(x => x.Kind == SignKind.Course && !x.Pending);
        public Sign Find(SignKind k, string text) => Signs.FirstOrDefault(x => x.Is(k, text));

        // "PDFs that say invoice, mostly from example.com."
        public string Sentence()
        {
            var live = Signs.Where(x => x.Counts).ToList();
            string Any(SignKind k) => string.Join(" or ", live.Where(x => x.Kind == k).OrderByDescending(x => x.Hits).Take(2).Select(x => x.Label));
            string says = Any(SignKind.Course), site = Any(SignKind.Site), name = Any(SignKind.Name);
            if (says.Length == 0) says = Any(SignKind.Word);
            var types = live.Where(x => x.Kind == SignKind.Type).ToList();
            string what = types.Count == 1 ? Groups.TypeMany(types[0].Text) : "Files";
            if (says.Length > 0) return what + " that say " + says + (site.Length > 0 ? ", mostly from " + site : "") + ".";
            if (name.Length > 0) return what + " named like " + name + (site.Length > 0 ? ", from " + site : "") + ".";
            return site.Length > 0 ? what + " from " + site + "." : "It hasn't learned any signs yet.";
        }
    }

    // what can be told about one file, for one look
    sealed class FileFacts
    {
        public string Path = "", Name = "", Ext = "", Site;
        public List<string> InName = new List<string>(), Inside = new List<string>(), OnFirst = new List<string>(), Heading = new List<string>();   // class codes; Heading: near the top of page 1
        public bool Doubt;          // the class inside may only be one that is needed first
        public string Words = "", FirstWords = "", NameWords = "";
        public bool Pages;
    }

    sealed class GroupFit
    {
        public Group Group;
        public List<Sign> Used = new List<Sign>();
        public bool Sure, NameCode, Says, FromSite, Named, TypeOk = true;
        public string Why = "";
        public bool Any => Used.Count > 0;
        public int Score => (NameCode ? 8 : 0) + (Says ? 4 : 0) + (Named ? 2 : 0) + (FromSite ? 1 : 0);
    }

    sealed class AskItem { public string Path = ""; public List<string> Guesses = new List<string>(); public DateTime When; }

    static class Groups
    {
        public sealed class Data
        {
            public List<Group> List = new List<Group>();
            public HashSet<string> Offered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public List<string> Other = new List<string>();   // lines a newer Refill wrote: kept as they are
            public Group ById(string id) => List.FirstOrDefault(g => g.Id == id);
        }

        public static string File_ => System.IO.Path.Combine(Paths.DataDir, "groups.txt");
        static string AskFile => System.IO.Path.Combine(Paths.DataDir, "group-ask.txt");
        const string Lock = "Local\\Refill.Groups.v1";
        const int MostAsks = 100;

        // ------------------------------------------------------------ the file
        public static string Plain(string text) => Regex.Replace(text ?? "", @"[\p{C}\s]+", " ").Trim();

        public static Data Parse(string text)
        {
            var d = new Data();
            foreach (var line in (text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0))
            {
                var p = line.Split('\t');
                int Num(int i) => i < p.Length && int.TryParse(p[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? Math.Max(0, n) : 0;
                if (p[0] == "G" && p.Length >= 4 && p[1].Length > 0 && p[2].Length > 0) d.List.Add(new Group { Id = p[1], Name = p[2], Folder = p[3], Examples = Num(4), Photos = Num(5) == 1, Home = p.Length > 6 ? p[6] : "" });
                else if ((p[0] == "S" || p[0] == "F") && p.Length >= 4 && p[3].Length > 0 && Enum.TryParse(p[2], out SignKind k) && Enum.IsDefined(typeof(SignKind), k) && d.ById(p[1]) is Group g)
                    (p[0] == "S" ? g.Signs : g.Forgotten).Add(new Sign { Kind = k, Text = p[3], Hits = Num(4), Weak = Num(5), Pending = Num(6) == 1 });
                else if (p[0] == "O" && p.Length == 2) d.Offered.Add(p[1]);
                else d.Other.Add(line);
            }
            return d;
        }

        public static string Pack(Data d)
        {
            var sb = new StringBuilder();
            void Line(params object[] p) => sb.Append(string.Join("\t", p.Select(x => x is string s ? s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ') : Convert.ToString(x, CultureInfo.InvariantCulture)))).Append("\r\n");
            foreach (var g in d.List)
            {
                Line("G", g.Id, g.Name, g.Folder, g.Examples, g.Photos ? 1 : 0, g.Home);
                foreach (var x in g.Signs) Line("S", g.Id, x.Kind.ToString(), x.Text, x.Hits, x.Weak, x.Pending ? 1 : 0);
                foreach (var x in g.Forgotten) Line("F", g.Id, x.Kind.ToString(), x.Text);
            }
            foreach (var o in d.Offered) Line("O", o);
            foreach (var o in d.Other) sb.Append(o).Append("\r\n");
            return sb.ToString();
        }

        static readonly object gate = new object();
        static Data now; static string nowOf;
        // what the files on the disk look like: another Refill process may have changed them
        public static string Stamp()
        {
            var sb = new StringBuilder();
            foreach (var f in new[] { File_, AskFile })
                try { var i = new FileInfo(f); sb.Append(f).Append(i.Exists ? i.LastWriteTimeUtc.Ticks + ":" + i.Length : "-").Append('|'); } catch (Exception hid) { Log.Hidden(hid); }
            return sb.ToString();
        }

        // read again only when the file changed. For looking at, never for changing (that is Change)
        public static Data Load()
        {
            lock (gate)
            {
                string stamp;
                try { var i = new FileInfo(File_); if (!i.Exists) { now = null; nowOf = null; return new Data(); } stamp = File_ + i.LastWriteTimeUtc.Ticks + ":" + i.Length; }
                catch (Exception hid) { Log.Hidden(hid); return now ?? new Data(); }
                if (now != null && nowOf == stamp) return now;
                try { now = Parse(DataFile.ReadText(File_)); nowOf = stamp; }
                catch (Exception ex) { Log.Write("groups: " + ex.Message); now = null; return new Data(); }
                return now;
            }
        }

        // a list that is there and can't be read throws, so an empty one is never saved over it
        public static bool Change(Func<Data, bool> edit)
        {
            try
            {
                return DataFile.Locked(Lock, 10000, () =>
                {
                    var d = Parse(DataFile.ReadText(File_));
                    if (!edit(d)) return false;
                    DataFile.Write(File_, Pack(d));
                    lock (gate) now = null;
                    return true;
                });
            }
            catch (Exception ex) { Log.Write("groups: " + ex.Message); return false; }
        }

        public static bool Offered(string key) => Load().Offered.Contains(key);
        public static bool Offer(string key) => Change(d => d.Offered.Add(Plain(key)));   // true: the first time

        // ------------------------------------------------------------ names of things
        public static string SiteName(string site)
        {
            site = site ?? "";
            if (Regex.IsMatch(site, @"(^|\.)(bb\d*|blackboard)\.", RegexOptions.IgnoreCase)) return "Blackboard";
            if (Regex.IsMatch(site, @"(^|\.)moodle(cloud)?\d*\.", RegexOptions.IgnoreCase)) return "Moodle";
            if (Regex.IsMatch(site, @"(^|\.)(canvas\d*|instructure)\.", RegexOptions.IgnoreCase)) return "Canvas";
            return site;
        }

        public static string TypeOf(string ext)
        {
            ext = (ext ?? "").ToLowerInvariant();
            if (Classifier.ImageExt.Contains(ext)) return "picture";
            switch (ext)
            {
                case ".doc": case ".docx": case ".odt": case ".rtf": return "word";
                case ".ppt": case ".pptx": case ".odp": return "slides";
                case ".xls": case ".xlsx": case ".ods": case ".csv": return "sheet";
                default: return ext.TrimStart('.');
            }
        }
        public static string TypeName(string type) => type == "picture" ? "Picture" : type == "word" ? "Word" : type == "slides" ? "Slides" : type == "sheet" ? "Sheet" : (type ?? "").ToUpperInvariant();
        public static string TypeMany(string type) => type == "picture" ? "Pictures" : type == "word" ? "Word files" : type == "slides" ? "Slides" : type == "sheet" ? "Sheets" : (type ?? "").ToUpperInvariant() + (type == "pdf" || type == "zip" ? "s" : " files");

        // "Invoice 12 (2).pdf" is named like "Invoice #"
        static string Stem(string fileName) => Plain(Regex.Replace(System.IO.Path.GetFileNameWithoutExtension(fileName) ?? "", @"( - Copy)?\s*\(\d+\)$", ""));
        public static string NameSign(string fileName)
        {
            string stem = Stem(fileName);
            return Plain(Regex.Replace(stem, @"(?<!\d)\d{1,2}(?!\d)", "#"));   // a number of three or more says which one it is
        }
        // several examples: only the numbers that differ are open
        internal static string NameSign(IEnumerable<string> names)
        {
            var stems = names.Select(Stem).ToList();
            var nums = stems.Select(x => Regex.Matches(x, @"\d+").Cast<Match>().Select(m => m.Value).ToList()).ToList();
            int i = -1;
            return Regex.Replace(stems[0], @"\d+", m => { i++; return nums.All(n => n.Count > i && n[i] == nums[0][i]) ? m.Value : "#"; });
        }
        public static string Shape(string fileName) => Regex.Replace(Stem(fileName), @"\d+", "#");   // how it is named, whatever the numbers
        static bool Named(string sign, string fileName)
        {
            string p = "^" + Regex.Escape(sign).Replace("\\#", "[0-9#]+").Replace("\\*", ".*") + "$";
            return Regex.IsMatch(Stem(fileName), p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        static bool Has(string words, string wanted) => words.Length > 0 && wanted.Split(' ').All(w => words.IndexOf(" " + w + " ", StringComparison.Ordinal) >= 0);

        // ------------------------------------------------------------ looking at a file
        public static int ReadMs = 4000;
        public static Func<string, CancellationToken, List<string>> Reader = FindText.ReadStart;   // tests: a slow one
        public static int ReadsForTest;

        static readonly Regex Needed = new Regex(@"(pre-?\s*req\w*|co-?\s*req\w*|equivalent|cross-?\s*listed|completed|passed|before\s+taking|after\s+taking)[^.]{0,120}?[A-Za-z]{3,4}[ _-]?\d{3}"
            + @"|\b(not|unlike|instead\s+of|replaces|similar\s+to|compared?\s+(to|with)|students\s+(of|in|from)|see\s+also|as\s+in|like\s+in|taken)\s+((the|for|in|a|our|class|course)\s+)*[A-Za-z]{3,4}[ _-]?\d{3}", RegexOptions.IgnoreCase);

        public static FileFacts NameFacts(string path, string site)
        {
            string name = System.IO.Path.GetFileName(path), stem = System.IO.Path.GetFileNameWithoutExtension(name) ?? "";
            return new FileFacts
            {
                Path = path, Name = name, Ext = (System.IO.Path.GetExtension(name) ?? "").ToLowerInvariant(), Site = site,
                InName = ClassSort.CoursesIn(stem, true), Doubt = Needed.IsMatch(stem), NameWords = FindText.Words(stem),
            };
        }

        // the first pages, on a thread of its own and never for longer than ReadMs. A file that is too big, too slow, locked,
        // only online or a scan just has no words. photos: pictures too (only when a group was made from such pictures)
        public static void ReadInto(FileFacts f, bool photos)
        {
            try
            {
                var fi = new FileInfo(f.Path);
                if (!fi.Exists || FileOps.OnlineOnly(fi.Attributes) || !FindText.Supports(f.Ext, fi.Length, photos)) return;
                Interlocked.Increment(ref ReadsForTest);
                var cts = new CancellationTokenSource();
                List<string> pages = null;
                var read = Task.Factory.StartNew(() => { pages = Reader(f.Path, cts.Token); }, cts.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                var after = read.ContinueWith(t => { var seen = t.Exception; cts.Dispose(); });   // a file that can't be read is no news
                try { if (!read.Wait(ReadMs)) { cts.Cancel(); return; } }
                catch (AggregateException) { return; }
                if (pages == null || pages.Count == 0) return;
                string all = string.Join(" \n ", pages);
                f.Pages = f.Ext == ".pdf";
                f.Inside = ClassSort.CoursesIn(all); f.OnFirst = ClassSort.CoursesIn(pages[0]);
                f.Heading = ClassSort.CoursesIn(pages[0].TrimStart().Substring(0, Math.Min(400, pages[0].TrimStart().Length)));
                f.Doubt |= Needed.IsMatch(all);
                f.Words = FindText.Words(all); f.FirstWords = FindText.Words(pages[0]);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        public static FileFacts Look(string path, bool read = true, bool photos = false)
        {
            var f = NameFacts(path, Zone.Site(path));
            if (read) ReadInto(f, photos);
            return f;
        }

        // ------------------------------------------------------------ does it fit?
        public static GroupFit FitOf(Group g, FileFacts f)
        {
            var fit = new GroupFit { Group = g };
            var mine = g.Signs.Where(x => x.Counts).ToList();
            bool cls = mine.Any(x => x.Kind == SignKind.Course);   // a class sign that misled too often can't hold the others back
            if (g.IsClass)
            {
                // it names another class: whatever else it has in common with this one says nothing
                var codes = f.InName.Count > 0 ? f.InName : f.Inside;
                if (codes.Count > 0 && !g.Signs.Any(x => x.Kind == SignKind.Course && !x.Pending && codes.Contains(x.Text))) return fit;
            }
            var why = new List<string>();
            bool strongSays = false, strongSite = false, strongName = false, many = false, nameKnown = false;
            // a sign all his examples had and this file hasn't speaks against it
            bool Always(Sign x) => x.Weak == 0 && x.Hits >= Math.Max(1, g.Examples);
            bool missing = mine.Any(x => x.Kind == SignKind.Word && Always(x) && !Has(f.Words, x.Text) && !Has(f.NameWords, x.Text));
            bool elsewhere = !string.IsNullOrEmpty(f.Site) && mine.Any(x => x.Kind == SignKind.Site && Always(x) && !ClassSort.ManyThings(x.Text)) && !mine.Any(x => x.Kind == SignKind.Site && Zone.SiteMatches(f.Site, x.Text));
            foreach (var x in mine)
            {
                bool strong = x.Weak == 0;
                switch (x.Kind)
                {
                    case SignKind.Course:
                        if (f.InName.Contains(x.Text)) { fit.NameCode = true; if (f.InName.Count == 1 && strong && !f.Doubt) fit.Sure = true; why.Insert(0, "the name says " + x.Text); }
                        else if (f.InName.Count == 0 && f.Inside.Contains(x.Text)) { fit.Says = true; if (f.Inside.Count == 1 && !f.Doubt && f.Heading.Contains(x.Text)) strongSays |= strong; why.Insert(0, Where(f, f.OnFirst.Contains(x.Text)) + x.Text); }
                        else continue;
                        break;
                    case SignKind.Word:
                        if (Has(f.Words, x.Text)) { fit.Says = true; if (!cls) strongSays |= strong; why.Insert(0, Where(f, Has(f.FirstWords, x.Text)) + x.Text); }
                        else if (Has(f.NameWords, x.Text)) { fit.Named = true; if (!cls) strongSays |= strong; why.Add("the name says " + x.Text); }
                        else continue;
                        break;
                    case SignKind.Site:
                        if (!Zone.SiteMatches(f.Site, x.Text)) continue;
                        fit.FromSite = true; strongSite |= strong; many |= ClassSort.ManyThings(x.Text); why.Add("from " + SiteName(x.Text));
                        break;
                    case SignKind.Name:
                        if (!Named(x.Text, f.Name)) continue;
                        fit.Named = true; strongName |= strong; nameKnown |= strong && x.Hits >= 3; why.Add("named like " + x.Text);
                        break;
                    default: continue;
                }
                fit.Used.Add(x);
            }
            // the type only ever speaks against: a video is no receipt because the receipts were PDFs
            var types = mine.Where(x => x.Kind == SignKind.Type).ToList();
            fit.TypeOk = types.Count == 0 || types.Any(x => x.Text == TypeOf(f.Ext));
            // sure: the class is in the name, or two different kinds of sign agree. For a class one of the two is the class itself.
            // Words in the name and words inside are one kind, and a site that holds everything (Blackboard, Google) says little:
            // it only counts next to a name he has shown three times
            if (!fit.Sure && fit.TypeOk && !fit.NameCode)
                fit.Sure = cls ? strongSays && (strongSite || strongName) : strongName ? strongSays && !elsewhere || strongSite && (!many || nameKnown) : strongSays && strongSite && !many && !missing && !mine.Any(x => x.Kind == SignKind.Name);
            // the name says one class and the file only others
            if (fit.NameCode && f.OnFirst.Concat(f.Inside.Where(ClassSort.KnownSubject)).Any() && !f.Inside.Any(c => f.InName.Contains(c))) fit.Sure = false;
            fit.Why = string.Join(", ", why.Distinct().Take(3));
            return fit;
        }
        static string Where(FileFacts f, bool first) => f.Pages && first ? "page 1 says " : "it says ";

        // one sure group and nothing against it, or the groups to ask about, best guess first
        public static GroupFit Decide(IEnumerable<Group> groups, FileFacts f, out List<GroupFit> ask)
        {
            var fits = groups.Select(g => FitOf(g, f)).Where(x => x.Any).OrderByDescending(x => x.Score).ToList();
            var sure = fits.Where(x => x.Sure).ToList();
            ask = new List<GroupFit>();
            if (sure.Count == 1)
            {
                var s = sure[0];
                if (fits.All(x => x == s || !x.Says && !x.Named && !x.NameCode)) return s;
            }
            ask = fits.Where(x => x.TypeOk || x.NameCode).Take(3).ToList();
            return null;
        }

        // must the file be opened to decide? Signs that are not about words don't need it. A class in the name does: the file may say another
        public static bool NeedsWords(IEnumerable<Group> groups, FileFacts f)
        {
            return groups.Any(g => g.Signs.Any(x => x.Counts && (x.Kind == SignKind.Course || x.Kind == SignKind.Word)));
        }

        // ------------------------------------------------------------ learning
        // words that stand in all sorts of files
        static readonly HashSet<string> Common = new HashSet<string>(("about above after again against also although always among another around because been before being below between both came cannot come could date dear does doing done down during each email even ever every file files first following from further general good have having here however http https inside into info information just kind kindly know last like made make many more most much must name names need never next note notes number once only other others over page pages part people phone please same second section shall should since some still such take than thank thanks that their them then there these they thing this those three through time today total under until upon used using very want well were what when where which while will with within without would www year years your yours "
            + "january february march april june july august september october november december monday tuesday wednesday thursday friday saturday sunday "
            + "chapter lecture lectures slide slides week assignment assignments homework quiz module unit final midterm exam report project reading readings introduction example examples question questions answer answers university college course student students instructor professor fall spring summer winter semester document copy version draft untitled "
            + "syllabus copyright reserved rights department faculty school class classes course website email address contact telephone customer service services item items amount quantity price description details notice confidential welcome dear regards sincerely "
            + "جامعة الجامعة محاضرة المحاضرة الفصل الدراسي تاريخ التاريخ الطالب الطلاب الاسم اسم ملف واجب الواجب درس الدرس قسم كلية أستاذ الأستاذ الدكتور سؤال أسئلة جواب رقم صفحة السلام عليكم").Split(' '), StringComparer.Ordinal);
        // what a type or a file is called says nothing about which files are meant: never a sign, never a name
        static readonly HashSet<string> FileWords = new HashSet<string>(("image images picture pictures pic pics photo photos video videos document documents doc docs archive archives file files folder folders music audio song songs installer installers program programs download downloads "
            + "word words sheet sheets spreadsheet spreadsheets presentation presentations slide slides pdf pdfs zip zips logo logos icon icons pfps other others screenshot screenshots "
            + "صورة صور فيديو مستند مستندات ملف ملفات").Split(' '), StringComparer.OrdinalIgnoreCase);
        // true when there is nothing in it but such words (numbers and marks aside)
        internal static bool OnlyFileWords(string text)
        {
            var words = Regex.Split(text ?? "", @"[^\p{L}]+").Where(w => w.Length > 0).ToList();
            return words.Count > 0 && words.All(FileWords.Contains);
        }
        static bool Telling(string w) => w.Length >= 4 && w.All(char.IsLetter) && !Common.Contains(w) && !FileWords.Contains(w);

        // what the examples share. others: some of his other files, so a word that stands everywhere isn't taken for a sign
        public static List<Sign> Shared(IList<FileFacts> files, IList<FileFacts> others)
        {
            var signs = new List<Sign>();
            if (files.Count == 0) return signs;
            int most = files.Count <= 2 ? files.Count : (int)Math.Ceiling(files.Count * .7);
            IEnumerable<(string text, int n)> Count(Func<FileFacts, IEnumerable<string>> of) => files.SelectMany(f => of(f).Distinct(StringComparer.OrdinalIgnoreCase)).GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.First(), g.Count())).Where(x => x.Item2 >= most).OrderByDescending(x => x.Item2);
            // guess: too little to go by, so it only asks until he has said yes once
            void Add(SignKind k, string text, int n, bool guess = false) { if (!signs.Any(x => x.Is(k, text))) signs.Add(new Sign { Kind = k, Text = text, Hits = n, Weak = guess ? 1 : 0 }); }

            // a class: the one in the names, else the only one that every example says
            var codes = Count(f => f.InName).ToList();
            if (codes.Count == 0) codes = Count(f => f.InName.Count > 0 ? f.InName : f.Doubt ? new List<string>() : f.Inside).ToList();
            if (codes.Count == 1) Add(SignKind.Course, codes[0].text, codes[0].n);
            foreach (var x in Count(f => f.Site == null ? new string[0] : new[] { f.Site }).Take(1)) Add(SignKind.Site, x.text, x.n);
            foreach (var x in Count(f => new[] { files.Count == 1 ? NameSign(f.Name) : Shape(f.Name) }).Select(x => files.Count == 1 ? x : (text: NameSign(files.Where(f => Shape(f.Name).Equals(x.text, StringComparison.OrdinalIgnoreCase)).Select(f => f.Name)), n: x.n)).Where(x => ClassSort.SaysSomething(x.text) && ClassSort.CoursesIn(x.text).Count == 0 && !OnlyFileWords(x.text) && (files.Count > 1 || x.text.IndexOf('#') >= 0)).Take(1)) Add(SignKind.Name, x.text, x.n, files.Count == 1);
            if (codes.Count == 0)   // a class is told by its code: words two classes share would only mislead
            {
                bool Rare(string w) => others.Count == 0 || others.Count(o => Has(o.Words, w) || Has(o.NameWords, w)) <= Math.Max(1, others.Count / 5);
                bool named = signs.Any(x => x.Kind == SignKind.Name);   // the name is a sign already: only words inside add something
                IEnumerable<string> Of(FileFacts f) => (named ? f.Words : f.Words + f.NameWords).Split(' ').Where(Telling);
                // one example shares nothing with anything: only a word that is both in it and in its name
                var words = files.Count == 1 ? Of(files[0]).Distinct().Where(w => Has(files[0].Words, w) && Has(files[0].NameWords, w)).Select(w => (w, 1)) : Count(Of);
                // a word in the names counts from about half of the examples, and goes ahead of one that is only inside
                int half = files.Count <= 2 ? files.Count : Math.Max(2, files.Count / 2);
                var inNames = new Dictionary<string, int>(StringComparer.Ordinal);
                if (!named && files.Count > 1) foreach (var w in files.SelectMany(f => f.NameWords.Split(' ').Where(Telling).Distinct())) { inNames.TryGetValue(w, out int had); inNames[w] = had + 1; }
                var told = inNames.Where(x => x.Value >= half).ToList();
                words = told.Select(x => (x.Key, x.Value)).Concat(words.Where(x => !told.Any(t => t.Key == x.Item1))).ToList();
                int InName(string w) => inNames.TryGetValue(w, out int n) && n >= half ? n : files.Count == 1 && Has(files[0].NameWords, w) ? 1 : 0;
                foreach (var x in words.Where(x => Rare(x.Item1)).OrderByDescending(x => InName(x.Item1)).ThenByDescending(x => x.Item2)
                    .ThenBy(x => others.Count(o => Has(o.Words, x.Item1))).ThenBy(x => FirstAt(files[0], x.Item1)).Take(2)) Add(SignKind.Word, x.Item1, x.Item2, files.Count <= 2 && others.Count < 5);
            }
            var types = files.Select(f => TypeOf(f.Ext)).Distinct().ToList();
            if (types.Count == 1 && types[0].Length > 0 && signs.Count > 0 && codes.Count == 0) Add(SignKind.Type, types[0], files.Count);
            return signs;
        }
        static int FirstAt(FileFacts f, string w) { int i = f.Words.IndexOf(" " + w + " ", StringComparison.Ordinal); return i < 0 ? int.MaxValue : i; }

        // a name to start from; "" when nothing says one
        public static string NameFor(IList<Sign> signs, IList<FileFacts> files = null)
        {
            string t = signs.FirstOrDefault(x => x.Kind == SignKind.Course)?.Text ?? signs.FirstOrDefault(x => x.Kind == SignKind.Name)?.Text.Replace("#", "").Replace("*", "").Trim(' ', '-', '_', '.')
                ?? signs.FirstOrDefault(x => x.Kind == SignKind.Word)?.Text ?? "";
            t = Plain(t);
            if (OnlyFileWords(t)) return "";
            if (t.Length > 0) t = char.ToUpper(t[0], CultureInfo.InvariantCulture) + t.Substring(1);
            if (files != null && signs.FirstOrDefault()?.Kind != SignKind.Course && signs.All(x => x.Kind != SignKind.Name)) t = WithCapitals(t, files);
            return Engine.BadName(t) == null ? t : "";
        }
        // "comparative" whose names say "Comparative_AI_...": the short capitals beside it are kept
        static string WithCapitals(string word, IList<FileFacts> files)
        {
            if (word.Length == 0) return word;
            var seen = new List<string>(); int with = 0;
            foreach (var f in files)
            {
                var parts = Regex.Split(System.IO.Path.GetFileNameWithoutExtension(f.Name) ?? "", @"[^\p{L}\p{N}]+").Where(p => p.Length > 0).ToList();
                int at = parts.FindIndex(p => string.Equals(p, word, StringComparison.OrdinalIgnoreCase));
                if (at < 0) continue;
                with++;
                bool Short(int i) => i >= 0 && i < parts.Count && parts[i].Length >= 2 && parts[i].Length <= 3 && parts[i].All(char.IsUpper) && !FileWords.Contains(parts[i]);
                if (Short(at + 1)) seen.Add(word + " " + parts[at + 1]); else if (Short(at - 1)) seen.Add(parts[at - 1] + " " + word);
            }
            var best = seen.GroupBy(x => x).OrderByDescending(x => x.Count()).FirstOrDefault();
            return best != null && best.Count() * 2 > with ? best.Key : word;
        }

        // a file he put there himself: its signs are right, and what else it has is kept in mind until a second one has it too
        public static void Learn(string id, FileFacts f) => Change(d =>
        {
            var g = d.ById(id);
            if (g == null) return false;
            g.Examples++;
            void Take(SignKind k, string text)
            {
                if (string.IsNullOrEmpty(text) || g.Forgotten.Any(x => x.Is(k, text))) return;
                var x0 = g.Find(k, text);
                if (x0 == null) { if (g.Signs.Count < 40) g.Signs.Add(new Sign { Kind = k, Text = text, Pending = g.Signs.Count > 0 }); return; }
                x0.Hits++; x0.Weak = Math.Max(0, x0.Weak - 1); if (x0.Hits > 1) x0.Pending = false;
            }
            foreach (var x in g.Signs.ToList())
                if (x.Kind == SignKind.Course && (f.InName.Contains(x.Text) || f.InName.Count == 0 && f.Inside.Contains(x.Text)) || x.Kind == SignKind.Word && (Has(f.Words, x.Text) || Has(f.NameWords, x.Text)))
                    { x.Hits++; x.Weak = Math.Max(0, x.Weak - 1); if (x.Hits > 1) x.Pending = false; }
            var site = g.Signs.FirstOrDefault(x => x.Kind == SignKind.Site && Zone.SiteMatches(f.Site, x.Text));
            Take(SignKind.Site, site?.Text ?? f.Site);
            var like = g.Signs.FirstOrDefault(x => x.Kind == SignKind.Name && Named(x.Text, f.Name));
            string name = like?.Text ?? NameSign(f.Name);
            if (like != null || ClassSort.SaysSomething(name) && f.InName.Count == 0) Take(SignKind.Name, name);
            return true;
        });

        // it went in wrongly, or was only guessed: the signs that said so count for less
        public static void Weaken(string id, FileFacts f, int by = Sign.Misled) => Change(d =>
        {
            var g = d.ById(id);
            var fit = g == null ? null : FitOf(g, f);
            if (fit == null || !fit.Any) return false;
            foreach (var x in fit.NameCode ? fit.Used.Where(x => x.Kind == SignKind.Course) : fit.Used) x.Weak = Math.Min(Sign.Dead, x.Weak + by);
            return true;
        });

        public static void Forget(string id, Sign s) => Change(d =>
        {
            var g = d.ById(id);
            if (g == null || g.Signs.RemoveAll(x => x.Is(s.Kind, s.Text)) == 0) return false;
            g.Forgotten.Add(new Sign { Kind = s.Kind, Text = s.Text });
            return true;
        });

        // files he moved into a group's folder himself teach it, a little later and off the window's thread
        public static bool InlineForTest;
        public static void Taught(IEnumerable<string> paths, string folder)
        {
            if (!File.Exists(File_)) return;
            var g = Load().List.Where(x => Paths.Under(folder, x.Folder)).OrderByDescending(x => x.Folder.Length).FirstOrDefault();
            var some = g == null ? null : paths.Where(File.Exists).Take(10).ToList();
            if (some == null || some.Count == 0) return;
            void Do() { foreach (var p in some) try { Learn(g.Id, Look(p, true, g.Photos)); } catch (Exception ex) { Log.Crash(ex); } }
            if (InlineForTest) Do(); else Task.Run(() => Do());
        }

        // ------------------------------------------------------------ files to ask about
        static List<AskItem> ReadAsks(string text) => (text ?? "").Split('\n').Select(l => l.TrimEnd('\r').Split('\t')).Where(p => p.Length >= 3 && p[0].Length > 0)
            .Select(p => new AskItem { Path = p[0], Guesses = p[1].Split(',').Where(x => x.Length > 0).ToList(), When = DateTime.TryParse(p[2], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var w) ? w : DateTime.MinValue }).ToList();
        static void ChangeAsks(Func<List<AskItem>, bool> edit)
        {
            try
            {
                DataFile.Change(AskFile, "Local\\Refill.GroupAsk.v1", text =>
                {
                    var list = ReadAsks(text);
                    return edit(list) ? string.Concat(list.Select(a => a.Path + "\t" + string.Join(",", a.Guesses) + "\t" + a.When.ToString("o", CultureInfo.InvariantCulture) + "\r\n")) : null;
                });
            }
            catch (Exception ex) { Log.Write("group questions: " + ex.Message); }
        }

        // the ones that can be asked now: the file is there and one of the groups still is
        public static List<AskItem> Asks()
        {
            try
            {
                if (!File.Exists(AskFile)) return new List<AskItem>();
                var d = Load();
                var list = ReadAsks(DataFile.ReadText(AskFile));
                foreach (var a in list) a.Guesses = a.Guesses.Where(id => d.ById(id) != null).ToList();
                return list.Where(a => a.Guesses.Count > 0 && File.Exists(a.Path)).ToList();
            }
            catch (Exception ex) { Log.Write("group questions: " + ex.Message); return new List<AskItem>(); }
        }

        public static void Ask(string path, IEnumerable<string> guesses)
        {
            var ids = guesses.ToList();
            if (ids.Count == 0 || string.IsNullOrEmpty(path)) return;
            ChangeAsks(list =>
            {
                if (list.Any(a => a.Guesses.Count == 0 && Paths.Same(a.Path, path))) return false;   // he said None: not asked about it again
                list.RemoveAll(a => Paths.Same(a.Path, path));
                list.Add(new AskItem { Path = Paths.Full(path), Guesses = ids, When = DateTime.UtcNow });
                if (list.Count > MostAsks) list.RemoveRange(0, list.Count - MostAsks);
                return true;
            });
        }
        public static void AnsweredNone(string path) => ChangeAsks(list => { var a = list.FirstOrDefault(x => Paths.Same(x.Path, path)); a?.Guesses.Clear(); return a != null; });
        public static void Answered(string path) => ChangeAsks(list => list.RemoveAll(a => Paths.Same(a.Path, path)) > 0);

        // ------------------------------------------------------------ where a group's folder is
        static string HomeOf(string folder) => !Directory.Exists(folder) ? "" : DlHistory.FileId(folder) ?? "+";
        // it was there and isn't now: he renamed, moved or deleted it. Refill never makes the old one again by itself
        public static bool Lost(Group g) => g.Home.Length > 0 && !Directory.Exists(g.Folder);
        public static string LostWhy(Group g) => "The folder of " + g.Name + " isn't where it was. Open the group on the Folders page and pick where it is now, or save it as it is to make the folder again.";

        // notes the folders that are there, and follows one he renamed or moved in Explorer. fits: may a group use that folder
        public static void SeeHomes(Func<string, bool> fits)
        {
            try
            {
                foreach (var g in Load().List.Where(g => g.Folder.Length > 0).ToList())
                {
                    string home = HomeOf(g.Folder);
                    if (home.Length > 0) { if (home != g.Home) Change(d => { var x = d.ById(g.Id); if (x == null || !Paths.Same(x.Folder, g.Folder)) return false; x.Home = home; return true; }); continue; }
                    if (g.Home.Length < 2) continue;
                    string at = DlHistory.PathOfId(g.Home, g.Folder);
                    if (at == null || !Directory.Exists(at) || at.IndexOf(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase) >= 0 || !fits(at)) continue;
                    Log.Write("groups: the folder of a group has another name now, followed");
                    Stars.Moved(g.Folder, at); Moved(g.Folder, at);
                }
            }
            catch (Exception ex) { Log.Write("groups: " + ex.Message); }
        }
        // Refill took the empty folder away itself (an Undo): it may be made again
        public static void Emptied(string folder)
        {
            if (File.Exists(File_) && Load().List.Any(g => g.Home.Length > 0 && Paths.Same(g.Folder, folder)))
                Change(d => { foreach (var g in d.List.Where(g => Paths.Same(g.Folder, folder))) g.Home = ""; return true; });
        }
        public static string HomeFor(string folder) => HomeOf(folder);

        // a file or folder went from one place to another: the question about it goes along (or is answered, when it went into a
        // group), and a group whose folder moved keeps it
        public static void Moved(string from, string to)
        {
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || !File.Exists(File_)) return;
            try
            {
                string To(string p) => Paths.Same(p, from) ? to : to.TrimEnd('\\') + Paths.Full(p).Substring(Paths.Full(from).Length);
                if (Load().List.Any(g => Paths.Under(g.Folder, from)))
                    Change(d => { foreach (var g in d.List.Where(g => Paths.Under(g.Folder, from))) { g.Folder = To(g.Folder); g.Home = HomeOf(g.Folder); } return true; });
                if (!File.Exists(AskFile) || ReadAsks(DataFile.ReadText(AskFile)).All(a => !Paths.Under(a.Path, from))) return;
                var homes = Load().List.Select(g => g.Folder).ToList();
                ChangeAsks(list =>
                {
                    foreach (var a in list.Where(a => Paths.Under(a.Path, from)).ToList())
                    {
                        a.Path = To(a.Path);
                        if (homes.Any(h => Paths.Under(a.Path, h))) list.Remove(a);
                    }
                    return true;
                });
            }
            catch (Exception ex) { Log.Write("groups: " + ex.Message); }
        }
    }

    // ---------------------------------------------------------------- the engine's side: groups while sorting, and his answers
    partial class Engine
    {
        FileOps groupOps;
        FileOps GroupOps => groupOps ?? (groupOps = new FileOps(this));

        // why a group can't use this folder, else null
        public string GroupFolderProblem(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return "Pick a folder for it.";
            try
            {
                if (!Path.IsPathRooted(folder) || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "That isn't a folder's full path.";
                string full = Paths.Full(folder), drive = Path.GetPathRoot(full);
                if (Paths.Same(full, drive)) return "Pick a folder, not a whole drive.";
                foreach (var part in full.Substring(drive.Length).Split('\\', '/').Where(x => x.Length > 0)) if (BadName(part) is string bad) return bad;
                if (!Directory.Exists(drive)) return "That drive isn't there right now.";
                foreach (var no in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                    if (Environment.GetFolderPath(no) is string sys && sys.Length > 0 && Paths.Under(full, sys)) return "Programs live there. Pick another folder.";
                if (Paths.Under(full, Paths.DataDir)) return "Refill keeps its own files there.";
                if (!string.IsNullOrEmpty(St.FilesRoot) && Paths.Same(full, St.FilesRoot)) return "That's your files folder. Pick a folder inside it.";
                if (TypeFolder(full)) return "A type's files go there. Pick a folder of its own.";
                if (St.WatchedFolders().Any(w => Paths.Under(full, w))) return "Refill watches that folder, so it would sort these files away again. Pick one outside it.";
                // a group is his own choice of a folder: a linked folder with "Let Refill organise this" off may hold it (nothing
                // else in there is sorted). Protected and never-touch folders still say no
                if (!GroupOps.MayPutInto(full, out string why)) return why;
                if (St.WatchedFolders().Any(w => Paths.Under(w, full))) return "A folder Refill watches is inside it, so nothing there would be sorted. Pick another one.";
                for (string d = full; d != null && !Paths.Same(d, drive); d = Path.GetDirectoryName(d))
                {
                    if (!Directory.Exists(d)) continue;
                    if (Directory.Exists(Path.Combine(d, ".git")) || Directory.EnumerateFiles(d, "*.sln").Any()) return "A code project is kept there. Pick another folder.";
                    if (Paths.Same(d, full) && Directory.EnumerateFiles(d, "*.dll").Any()) return "A program is kept there. Pick another folder.";
                }
                return null;
            }
            catch (Exception hid) { Log.Hidden(hid); return "Refill can't use that folder."; }
        }

        // Assignments, Readings and Lectures inside a class folder, exactly as Sort by class does it
        public string GroupTarget(Group g, string file)
        {
            string top = Paths.Full(g.Folder), uni = Path.GetDirectoryName(top);
            if (!g.IsClass || St.UniFolder.Length == 0 || uni == null || !Paths.Same(uni, St.UniFolder)) return top;
            return ClassSort.StepFor(file, Path.GetFileName(top), uni)?.Folder ?? top;
        }

        bool TypeFolder(string folder) => !string.IsNullOrEmpty(St.FilesRoot) && St.AllTypeDirs().Any(d => Paths.Same(d, folder));

        static bool Program(string ext) => ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || Classifier.InstallerExt.Contains(ext);

        sealed class GroupLook { public GroupFit Sure; public List<string> Ask = new List<string>(); public string NewClass; public bool Any => Sure != null || Ask.Count > 0 || NewClass != null; }

        // null: no groups, or none has anything to say
        GroupLook LookAtGroups(string path, string site)
        {
            if (Groups.Load().List.Count == 0 || Program(Path.GetExtension(path))) return null;
            Groups.SeeHomes(x => GroupFolderProblem(x) == null);
            var groups = Groups.Load().List;
            var f = Groups.NameFacts(path, site);
            bool photos = groups.Any(g => g.Photos);
            if (Groups.NeedsWords(groups, f)) Groups.ReadInto(f, photos);
            var look = new GroupLook { Sure = Groups.Decide(groups, f, out var ask) };
            if (look.Sure != null && (Groups.Lost(look.Sure.Group) || GroupFolderProblem(look.Sure.Group.Folder) != null)) { ask.Insert(0, look.Sure); look.Sure = null; }   // asked, and sorted the usual way until its folder is right
            look.Ask = ask.Select(x => x.Group.Id).ToList();
            if (look.Sure == null && groups.Any(g => g.IsClass))
            {
                var codes = f.InName.Count > 0 ? f.InName : f.Doubt ? new List<string>() : f.Inside;
                bool school = ClassSort.IsClassSite(site, St);
                if (codes.Count == 1 && (school || f.InName.Count == 1 && ClassSort.KnownSubject(codes[0]) && !Regex.IsMatch(codes[0], @" 20[1-3]\d$")) && !groups.Any(g => g.Signs.Any(x => x.Kind == SignKind.Course && x.Text == codes[0]))) look.NewClass = codes[0];
            }
            return look.Any ? look : null;
        }

        // the group a sorted file went into by itself
        public static Group GroupOf(MoveRecord m) => m == null || m.Kind != Kind.Custom || m.State != MoveState.Done ? null
            : Groups.Load().List.FirstOrDefault(g => string.Equals(g.Name, m.Custom, StringComparison.OrdinalIgnoreCase) && Paths.Under(m.To, g.Folder));

        MoveRecord IntoGroup(string path, Group g, string why, string batch)
        {
            Groups.SeeHomes(x => GroupFolderProblem(x) == null); g = Groups.Load().ById(g.Id) ?? g;
            if (Groups.Lost(g)) throw new InvalidOperationException(Groups.LostWhy(g));
            if (GroupFolderProblem(g.Folder) is string bad) throw new InvalidOperationException(bad);
            if (!GroupOps.MayChange(path, out string no)) throw new InvalidOperationException(no);
            if (SafetyBlock(path) is string risk) throw new InvalidOperationException("It stays where it is: " + risk + ".");
            return Sort(path, new Decision { Verdict = Verdict.Move, Kind = Kind.Custom, Custom = g.Name, Why = why, Site = Zone.Site(path), Into = GroupTarget(g, path) }, batch);
        }

        // his answer to "Where does it go?". null: none of them. What went wrong, or null; moved: the move, for Undo
        public string Answer(string path, Group g, out MoveRecord moved)
        {
            moved = null;
            var item = Groups.Asks().FirstOrDefault(a => Paths.Same(a.Path, path));
            if (!File.Exists(path)) { Groups.Answered(path); return "It isn't there anymore."; }
            var f = Groups.Look(path, true, Groups.Load().List.Any(x => x.Photos));
            if (g != null)
            {
                try { moved = IntoGroup(path, g, "you said it goes here", FileOps.NewBatch()); }
                catch (InvalidOperationException ex) { return ex.Message; }
                if (moved == null || moved.State != MoveState.Done) return "Refill couldn't move it" + (moved?.Error != null ? ": " + moved.Error : ".");
                Groups.Learn(g.Id, f);
            }
            else foreach (var id in item?.Guesses ?? new List<string>()) Groups.Weaken(id, f, 1);   // only a guess: less than a wrong move
            if (g == null) Groups.AnsweredNone(path); else Groups.Answered(path);
            return null;
        }

        // "Wrong place?": it moves to the right group, which learns from it, and what misled the wrong one counts for less.
        // right null: to where it goes without groups, or back when that is nowhere
        public string WrongPlace(MoveRecord m, Group right, out MoveRecord moved)
        {
            moved = null;
            m = m == null ? null : Hist.Get(m.Id) ?? m;
            if (m != null && m.State != MoveState.Done) return "It was already put back.";
            var wrong = GroupOf(m);
            if (m == null || !File.Exists(m.To)) return "It isn't there anymore.";
            if (right != null && wrong != null && right.Id == wrong.Id) return null;
            var f = Groups.Look(m.To, true, Groups.Load().List.Any(x => x.Photos));
            string from = m.To, batch = FileOps.NewBatch();
            if (right != null)
            {
                try { moved = IntoGroup(from, right, "you said it goes here", batch); }
                catch (InvalidOperationException ex) { return ex.Message; }
            }
            else if (Usual(from) is Decision usual) { usual.Why = "you said it doesn't go in " + (wrong?.Name ?? m.Custom); moved = Sort(from, usual, batch); }
            else { string err = Undo(m.Id); if (err != null) return err; if (wrong != null) Groups.Weaken(wrong.Id, f); return null; }
            if (moved == null || moved.State != MoveState.Done) return "Refill couldn't move it" + (moved?.Error != null ? ": " + moved.Error : ".");
            if (wrong != null) Groups.Weaken(wrong.Id, f);
            if (right != null) Groups.Learn(right.Id, f);
            return null;
        }

        // by his types and the file's ending, as if there were no groups
        Decision Usual(string path)
        {
            string name = Path.GetFileName(path);
            var mine = St.Custom.FirstOrDefault(c => c.Matches(name));
            if (mine != null) return new Decision { Verdict = Verdict.Move, Kind = Kind.Custom, Custom = mine.Name, Site = Zone.Site(path) };
            var k = Classifier.ByExtension(name) ?? (Classifier.OtherOk(name) ? Kind.Other : (Kind?)null);
            if (k == null) return null;
            if (Classifier.ImageExt.Contains(Path.GetExtension(name))) k = Classifier.Image(name, ImageProbe.Read(path)).kind;
            return St.Types[k.Value].On ? new Decision { Verdict = Verdict.Move, Kind = k.Value, Site = Zone.Site(path) } : null;
        }

        // ------------------------------------------------------------ making one
        public sealed class Proposal { public Group Group = new Group(); public List<string> Files = new List<string>(); }

        // looks at the examples and at some of his other documents. Slow: never on the window's thread
        public Proposal Propose(IEnumerable<string> examples, CancellationToken ct, string name = null, string folder = null)
        {
            var p = new Proposal { Files = examples.Where(x => File.Exists(x) && !Program(Path.GetExtension(x)) && !Classifier.IsPartial(Path.GetFileName(x))).Take(30).ToList() };
            var facts = p.Files.TakeWhile(_ => !ct.IsCancellationRequested).Select(x => Groups.Look(x, true, true)).ToList();
            var others = new List<FileFacts>();
            var until = DateTime.UtcNow.AddSeconds(6);
            if (facts.Count > 0 && facts.All(f => f.InName.Count == 0) && !string.IsNullOrEmpty(St.FilesRoot))
                foreach (var o in Organise.Files(St.FilesRoot).Where(x => FindText.Supports(Path.GetExtension(x), 1, false) && !p.Files.Any(y => Paths.Same(x, y))).Take(2000).OrderBy(x => Path.GetFileName(x).GetHashCode()).Take(40))
                {
                    if (ct.IsCancellationRequested || DateTime.UtcNow > until) break;
                    others.Add(Groups.Look(o));
                }
            p.Group.Signs = Groups.Shared(facts, others);
            p.Group.Examples = facts.Count;
            p.Group.Photos = p.Group.Signs.Any(x => x.Kind == SignKind.Word || x.Kind == SignKind.Course) && facts.Any(f => FindText.IsPhoto(f.Ext) && (f.Words.Length > 0 || f.Inside.Count > 0));
            p.Group.Name = name ?? Groups.NameFor(p.Group.Signs, facts);
            p.Group.Folder = folder ?? GroupFolderFor(p.Group);
            return p;
        }

        // where a new group's folder would be: with the other classes, or in the files folder
        public string GroupFolderFor(Group g)
        {
            if (BadName(g.Name) != null) return "";
            if (g.IsClass)
            {
                string uni = St.UniFolder.Length > 0 ? St.UniFolder : Groups.Load().List.Where(x => x.IsClass).Select(x => Path.GetDirectoryName(Paths.Full(x.Folder))).FirstOrDefault();
                if (uni != null && GroupFolderProblem(Path.Combine(uni, g.Name)) == null) return Path.Combine(uni, g.Name);
            }
            string own = string.IsNullOrEmpty(St.FilesRoot) ? "" : Path.Combine(St.FilesRoot, g.Name);
            return own.Length == 0 || TypeFolder(own) ? "" : own;
        }

        // how many of the files picked for it its signs would catch
        public int Catches(Group g, IEnumerable<string> picked)
        {
            int n = 0;
            foreach (var file in picked.Where(File.Exists))
            {
                var f = Groups.NameFacts(file, Zone.Site(file));
                if (Groups.NeedsWords(new List<Group> { g }, f)) Groups.ReadInto(f, g.Photos);
                var fit = Groups.FitOf(g, f);
                if (fit.Any && fit.TypeOk) n++;
            }
            return n;
        }

        // his sorted files this group would have taken by itself. Reads, moves nothing
        public List<PlanStep> WouldCatch(Group g, IEnumerable<string> not, CancellationToken ct, int seconds = 30)
        {
            var steps = new List<PlanStep>();
            if (string.IsNullOrEmpty(St.FilesRoot) || !Directory.Exists(St.FilesRoot)) return steps;
            var skip = new HashSet<string>(not.Select(Paths.Full), StringComparer.OrdinalIgnoreCase);
            var data = Groups.Load().List.Where(x => x.Id != g.Id).ToList();
            var all = data.Concat(new[] { g }).ToList();
            var until = DateTime.UtcNow.AddSeconds(seconds);
            foreach (var file in Organise.Files(St.FilesRoot).Take(5000))
            {
                if (ct.IsCancellationRequested || DateTime.UtcNow > until) break;
                if (skip.Contains(Paths.Full(file)) || all.Any(x => x.Folder.Length > 0 && Paths.Under(file, x.Folder)) || Program(Path.GetExtension(file)) || SafetyBlock(file) != null) continue;
                var f = Groups.NameFacts(file, Zone.Site(file));
                if (Groups.NeedsWords(all, f)) Groups.ReadInto(f, g.Photos);
                if (Groups.Decide(all, f, out _)?.Group != g) continue;
                steps.Add(new PlanStep { From = file, Folder = GroupTarget(g, file), Label = Path.GetFileName(file) + "  (in " + Path.GetFileName(Path.GetDirectoryName(file)) + ")" });
            }
            return steps;
        }

        // why it can't be saved, or null when it was
        public string SaveGroup(Group g)
        {
            g.Name = Groups.Plain(g.Name);
            if (BadName(g.Name) is string bad) return bad;
            if (GroupFolderProblem(g.Folder) is string no) return no;
            if (!g.Signs.Any(x => x.Kind != SignKind.Type)) return "Add a sign first, such as a class or a word its files say.";
            string why = null;
            bool ok = Groups.Change(d =>
            {
                if (d.List.Any(x => x.Id != g.Id && string.Equals(x.Name, g.Name, StringComparison.OrdinalIgnoreCase)) || St.FindCustom(g.Name) != null) { why = "There's already something called " + g.Name + "."; return false; }
                g.Folder = Paths.Full(g.Folder); g.Home = Groups.HomeFor(g.Folder);
                if (g.Id.Length == 0) g.Id = History.NewId();
                int at = d.List.FindIndex(x => x.Id == g.Id);
                if (at >= 0) d.List[at] = g; else d.List.Add(g);
                return true;
            });
            return ok ? null : why ?? "Refill couldn't save it. Try again.";
        }

        // ------------------------------------------------------------ groups to suggest (made only when he says so)
        // a class seen for the first time, next to the classes he has
        public Group ClassGroup(string course, string site)
        {
            var g = new Group { Name = course, Examples = 1, Signs = { new Sign { Kind = SignKind.Course, Text = course } } };
            if (ClassSort.IsClassSite(site, St)) g.Signs.Add(new Sign { Kind = SignKind.Site, Text = site });
            g.Folder = GroupFolderFor(g);
            return g;
        }

        // three files he moved by hand from the same site, or named alike, or of one class, into the same folder
        public (string key, string folder, List<string> files)? MovedAlike()
        {
            DateTime since = Now() - TimeSpan.FromDays(60);
            var homes = Groups.Load();
            var mine = Hist.All.Where(m => m.State == MoveState.Done && m.Op.Length == 0 && m.Reason == "you moved it here" && m.When > since && !string.IsNullOrEmpty(m.To)).ToList();
            foreach (var g in mine.GroupBy(m => Path.GetDirectoryName(m.To), StringComparer.OrdinalIgnoreCase).Where(g => g.Key != null && g.Count() >= 3))
            {
                if (St.AllTypeDirs().Any(t => Paths.Same(t, g.Key)) || homes.List.Any(x => Paths.Under(g.Key, x.Folder))) continue;
                IEnumerable<string> Ways(MoveRecord m)
                {
                    if (!string.IsNullOrEmpty(m.Site)) yield return "site " + m.Site;
                    string like = Groups.Shape(m.Name);
                    if (ClassSort.SaysSomething(like)) yield return "name " + like;
                    var codes = ClassSort.CoursesIn(Path.GetFileNameWithoutExtension(m.Name));
                    if (codes.Count == 1) yield return "class " + codes[0];
                }
                var way = g.SelectMany(m => Ways(m).Select(w => (w, m.To))).GroupBy(x => x.w, StringComparer.OrdinalIgnoreCase)
                    .Select(w => (w.Key, files: w.Select(x => x.To).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToList())).Where(w => w.files.Count >= 3).OrderByDescending(w => w.files.Count).FirstOrDefault();
                if (way.files == null || homes.Offered.Contains("moves " + g.Key) || GroupFolderProblem(g.Key) != null) continue;
                return ("moves " + g.Key, g.Key, way.files);
            }
            return null;
        }
    }
}
