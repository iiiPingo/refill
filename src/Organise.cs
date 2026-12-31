using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Refill
{
    // one planned move or rename, shown to him before anything happens
    class PlanStep
    {
        public string From;       // the file
        public string Folder;     // where it goes
        public string Name;       // its new name (rename), else null
        public string Label;      // the line in the preview
        public bool Guess;        // from an earlier answer of his, not from the file itself
    }

    // ---------------------------------------------------------------- sort by class: <his folder>\<class>\Lectures | Assignments | Readings
    static class ClassSort
    {
        // where class files come from: any school's Blackboard, Moodle or Canvas, by its address (bb.school.edu, moodle.school.org,
        // school.instructure.com), and the sites he names himself (classsite= in the settings)
        static readonly Regex Learning = new Regex(@"(^|\.)(bb|blackboard|moodle|canvas)\d*\.|(^|\.)(blackboard|instructure|moodlecloud)\.com$", RegexOptions.IgnoreCase);
        public static bool ManyThings(string site) => !string.IsNullOrEmpty(site) && (Learning.IsMatch(site) || Regex.IsMatch(site, @"(^|\.)(google|googleusercontent|dropbox|dropboxusercontent|mediafire|mega|discordapp|discord|github|sharepoint|office|office365|live|outlook|onedrive|icloud|yahoo|wetransfer|box|slack|notion|teams|zoom|whatsapp|telegram)\.", RegexOptions.IgnoreCase));
        public static bool IsClassSite(string site, Settings st) => !string.IsNullOrEmpty(site) && (Learning.IsMatch(site) || st.ClassSites.Any(x => Zone.SiteMatches(site, x)));

        // CSCI 211, CSCI232_Final, ARTT-102. Upper case for any letters; the usual subjects in any case too
        // (CSCI 2020 is a class, "stat 2025" a year). A letter behind the number makes it another class: CSCI 211L is the lab
        const string Letter = @"(?:[ _-]?[Ll](?![A-Za-z0-9])|[A-Za-z](?![A-Za-z]))?";
        static readonly Regex Upper = new Regex(@"(?<![A-Za-z])([A-Z]{3,4})[ _-]?((?:\d{3}|(?!19|20)\d{4})(?![0-9])" + Letter + ")");
        static readonly Regex Known = new Regex(@"(?<![A-Za-z])(csci|math|artt|engl|phys|chem|biol|stat|econ|mgmt|arab|islm|hist|psyc|comm|infs|engr|swen)[ _-]?(\d{3,4}(?![0-9])" + Letter + ")", RegexOptions.IgnoreCase);
        static bool Year(Match m) => Regex.IsMatch(m.Groups[2].Value, @"^(19|20)\d\d$") && m.Groups[1].Value != m.Groups[1].Value.ToUpperInvariant();
        static string CodeOf(Match m) => m.Groups[1].Value.ToUpperInvariant() + " " + Regex.Replace(m.Groups[2].Value, "[ _-]", "").ToUpperInvariant();
        static readonly HashSet<string> NotCourses = new HashSet<string> { "IMG", "DSC", "VID", "MOV", "PIC", "RTX", "GTX", "UTF", "ISO", "VOL", "LAB", "PAGE", "FIG", "PART", "SCAN", "DOC", "PDF", "APP", "WEEK", "UNIT",
            "USD", "EUR", "GBP", "AED", "SAR", "INV", "REF", "TEL", "FAX", "BOX", "ROOM", "FORM", "HTTP", "PORT", "BILL", "RENT", "EXAM", "TEST", "QUIZ", "NOTE", "FILE", "ITEM", "STEP", "TASK", "CODE", "YEAR", "FALL" };

        public static string CourseIn(string text)
        {
            foreach (Match k in Known.Matches(text ?? "")) if (!Year(k)) return CodeOf(k);
            foreach (Match m in Upper.Matches(text ?? ""))
                if (!NotCourses.Contains(m.Groups[1].Value)) return CodeOf(m);
            return null;
        }

        // every class named in it, in the order they come. "CSCI 211/212" and "CSCI 211 and 212" name two
        static readonly Regex Also = new Regex(@"\G\s*(?:/|&|,?\s*and\b|\bor\b)\s*(\d{3,4}(?![0-9])[A-Za-z]?(?![A-Za-z]))", RegexOptions.IgnoreCase);
        // in a name also "CSCI 211-212" and "CSCI 211 212"
        static readonly Regex AlsoName = new Regex(@"\G(?:\s*(?:/|&|\+|,|,?\s*and\b|\bor\b|\bvs\b\.?)\s*|[ _-])([1-9]\d{2,3}(?![0-9])[A-Za-z]?(?![A-Za-z]))", RegexOptions.IgnoreCase);
        public static List<string> CoursesIn(string text, bool name = false)
        {
            var next = name ? AlsoName : Also;
            text = text ?? "";
            var at = new SortedDictionary<int, string>();
            void Take(Match m)
            {
                string letters = m.Groups[1].Value.ToUpperInvariant();
                at[m.Index] = CodeOf(m);
                for (var more = next.Match(text, m.Index + m.Length); more.Success; more = next.Match(text, more.Index + more.Length)) at[more.Index] = letters + " " + more.Groups[1].Value.ToUpperInvariant();
            }
            foreach (Match m in Upper.Matches(text)) if (!NotCourses.Contains(m.Groups[1].Value)) Take(m);
            foreach (Match m in Known.Matches(text)) if (!Year(m)) Take(m);
            return at.Values.Distinct().ToList();
        }

        // an answer he typed: "baking basics" stays as typed, "csci211" becomes CSCI 211; null when it can't be a folder name
        public static string CleanCourse(string typed)
        {
            string t = (typed ?? "").Trim();
            if (t.Length == 0) return null;
            var m = Regex.Match(t, @"^([A-Za-z]{2,4})[ _-]?(\d{3,4}[A-Za-z]?)$");
            if (m.Success) return m.Groups[1].Value.ToUpperInvariant() + " " + m.Groups[2].Value.ToUpperInvariant();
            return Engine.BadName(t) == null && t.IndexOf('|') < 0 ? t : null;
        }

        public static bool KnownSubject(string course) => Known.IsMatch(course ?? "");

        static bool Word(string text, string words) => Regex.IsMatch(text, "(?<![a-z])(?:" + words + ")(?![a-z])", RegexOptions.IgnoreCase);

        public static string CategoryOf(string fileName)
        {
            string stem = Regex.Replace(Path.GetFileNameWithoutExtension(fileName) ?? "", @"[_\-.()\[\]]+", " ");
            string ext = (Path.GetExtension(fileName) ?? "").ToLowerInvariant();
            if (Word(stem, @"assignments?|assign|hw ?\d*|homework|labs? ?\d*|project|quiz ?\d*|worksheet|exercises?")) return "Assignments";
            if (ext == ".epub" || Word(stem, "readings?|textbook|ebook|article|paper")) return "Readings";
            if (ext == ".ppt" || ext == ".pptx" || ext == ".odp" || ext == ".key" || Word(stem, @"lectures?|lec ?\d*|slides?|week ?\d*|chapter ?\d*|ch ?\d+|module ?\d*|unit ?\d*")) return "Lectures";
            return "";
        }

        static readonly HashSet<string> Code = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".java", ".py", ".c", ".cpp", ".h", ".cs", ".asm", ".s", ".ipynb", ".sql", ".m" };
        static bool Study(string ext) => Classifier.DocumentExt.Contains(ext) || Code.Contains(ext);
        public static bool Takes(string ext) => Study(ext) || Classifier.ImageExt.Contains(ext) || Classifier.ArchiveExt.Contains(ext) || Classifier.VideoExt.Contains(ext) || Classifier.AudioExt.Contains(ext);

        // why course folders can't go here, else null
        public static string DestinationProblem(Engine engine, FileOps ops, string uniFolder)
        {
            if (string.IsNullOrWhiteSpace(uniFolder)) return "Pick the folder your class folders go in.";
            if (engine.St.WatchedFolders().Any(w => Paths.Under(uniFolder, w))) return "Refill watches that folder, so it would sort your class folders away. Pick one outside it.";
            return !ops.RefillLeaves(uniFolder, out string why) && ops.MayPutInto(uniFolder, out why) ? null : why;
        }

        // the course he named for files like this one, before
        static string Hint(Settings st, string fileName)
        {
            foreach (var h in st.CourseHints)
            {
                int bar = h.IndexOf('|');
                if (bar > 0 && Classifier.Wildcard(h.Substring(0, bar)).IsMatch(fileName)) return h.Substring(bar + 1);
            }
            return null;
        }

        // the answer is kept only for a name that says something ("Pottery slides *"), never for "Chapter *" or "Lab *"
        public static bool Remember(Settings st, string pattern, string course)
        {
            if (!SaysSomething(pattern) || pattern.IndexOf('|') >= 0) return false;
            st.CourseHints.RemoveAll(h => h.StartsWith(pattern + "|", StringComparison.OrdinalIgnoreCase));
            st.CourseHints.Add(pattern + "|" + course);
            return true;
        }
        public static bool SaysSomething(string pattern)
        {
            string rest = Regex.Replace(Path.GetFileNameWithoutExtension(pattern) ?? "", @"(?<![a-z])(chapter|ch|lecture|lec|slides?|week|lab|assignment|hw|homework|quiz|module|unit|notes?|final|midterm|exam|report|project|reading)(?![a-z])|[^a-z]", "", RegexOptions.IgnoreCase);
            return rest.Length >= 4;
        }

        // the files under `source` that have a course, and the ones that look like uni files but don't say which course
        public static List<PlanStep> Plan(Settings st, string source, string uniFolder, out List<string> unsure)
        {
            var steps = new List<PlanStep>();
            unsure = new List<string>();
            foreach (var file in Organise.Files(source))
            {
                string name = Path.GetFileName(file), ext = Path.GetExtension(file);
                if (!Takes(ext)) continue;
                // the name first, then the folders it sits in (below the one being sorted)
                string course = CourseIn(Path.GetFileNameWithoutExtension(name));
                for (string d = Path.GetDirectoryName(file); course == null && d != null && Paths.Under(d, source); d = Path.GetDirectoryName(d))
                    course = CourseIn(Path.GetFileName(d));
                bool guess = false;
                if (course == null) { course = Hint(st, name); guess = course != null; }
                if (course == null)
                {
                    if (Study(ext) && (CategoryOf(name).Length > 0 || IsClassSite(Zone.Site(file), st))) unsure.Add(file);
                    continue;
                }
                var step = StepFor(file, course, uniFolder, guess);
                if (step != null) steps.Add(step);
            }
            return steps;
        }

        public static PlanStep StepFor(string file, string course, string uniFolder, bool guess = false)
        {
            string name = Path.GetFileName(file), top = Path.Combine(uniFolder, course), cat = CategoryOf(name);
            if (Paths.Under(file, top)) return null;   // already in its course folder: leave his own layout there alone
            string folder = cat.Length > 0 ? Path.Combine(top, cat) : top;
            return new PlanStep { From = file, Folder = folder, Guess = guess, Label = name + "  →  " + course + (cat.Length > 0 ? " \\ " + cat : "") + (guess ? "  (your earlier answer)" : "") };
        }
    }

    // ---------------------------------------------------------------- flatten, rename many, and doing a plan
    static class Organise
    {
        // files under a folder that may be reorganised. Left alone: hidden and system files, half downloads, shortcut
        // folders, and any folder that holds a program or a code project (moving its parts would break it)
        public static IEnumerable<string> Files(string folder)
        {
            var todo = new Stack<string>();
            todo.Push(folder);
            while (todo.Count > 0)
            {
                string d = todo.Pop();
                FileInfo[] files; DirectoryInfo[] subs;
                try { var di = new DirectoryInfo(d); files = di.GetFiles(); subs = di.GetDirectories(); }
                catch (Exception hid) { Log.Hidden(hid); continue; }
                if (!Paths.Same(d, folder) && (subs.Any(x => x.Name == ".git" || x.Name == "node_modules") || files.Any(f => f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".sln", StringComparison.OrdinalIgnoreCase)))) continue;
                foreach (var f in files)
                {
                    if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || Classifier.IsPartial(f.Name) || f.Name.EndsWith(Mover.PartialSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (FileOps.OnlineOnly(f.Attributes)) continue;   // OneDrive's: moving it elsewhere would download it
                    if (f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                    yield return f.FullName;
                }
                foreach (var sub in subs)
                    if ((sub.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !FileOps.IsLink(sub.FullName)) todo.Push(sub.FullName);
            }
        }

        public static List<PlanStep> Flatten(string folder) =>
            Files(folder).Where(f => !Paths.Same(Path.GetDirectoryName(f), folder))
                .Select(f => new PlanStep { From = f, Folder = folder, Label = f.Substring(Paths.Full(folder).Length).TrimStart('\\', '/') }).ToList();

        // his: he ticked or dropped these files himself (a group), so a linked folder Refill leaves alone is fine on either side.
        // moves what he ticked, as one batch. `flattened`: folders this leaves empty are removed (Undo makes them again)
        public static OpResult Apply(FileOps ops, IEnumerable<PlanStep> steps, OpControl control = null, string flattened = null, bool his = false)
        {
            var all = new OpResult { Batch = FileOps.NewBatch() };
            var list = steps.ToList();
            var left = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in list.GroupBy(s => s.Folder, StringComparer.OrdinalIgnoreCase))
            {
                if (control != null && control.Cancelled) break;
                string why = null;
                if (!his && ops.RefillLeaves(group.Key, out why) || !ops.MayPutInto(group.Key, out why)) { all.Errors.Add(why); continue; }
                var ours = new List<string>();
                foreach (var st in group) if (!his && ops.RefillLeaves(st.From, out why)) all.Errors.Add(why); else ours.Add(st.From);
                if (ours.Count == 0) continue;
                MakeFolders(all.Batch, group.Key);
                var r = ops.Move(ours, group.Key, control, all.Batch);
                all.Paths.AddRange(r.Paths); all.Errors.AddRange(r.Errors);
            }
            if (flattened != null)
            {
                foreach (var s in list)
                    for (string d = Path.GetDirectoryName(s.From); d != null && !Paths.Same(d, flattened) && Paths.Under(d, flattened); d = Path.GetDirectoryName(d))
                        left.Add(d);
                foreach (var d in left.OrderByDescending(x => x.Length)) DirLog.RemoveIfEmpty(all.Batch, d);
            }
            return all;
        }

        // make the folders one level at a time, noting each, so Undo can take the new ones away again
        static void MakeFolders(string batch, string folder)
        {
            var missing = new Stack<string>();
            for (string d = Paths.Full(folder); d != null && !Directory.Exists(d); d = Path.GetDirectoryName(d)) missing.Push(d);
            while (missing.Count > 0) { string d = missing.Pop(); Directory.CreateDirectory(d); DirLog.Made(batch, d); }
        }

        // ------------------------------------------------------------ rename many
        // "Lecture {n}" or "{date} {name}". The ending is always kept. With no {..} at all, a number is added.
        public static List<PlanStep> RenamePlan(IEnumerable<string> paths, string pattern, int start, out string error)
        {
            error = null;
            var steps = new List<PlanStep>();
            var list = paths.Where(Paths.Exists).OrderBy(p => Natural(Path.GetFileName(p)), StringComparer.OrdinalIgnoreCase).ToList();
            string p0 = (pattern ?? "").Trim();
            if (p0.Length == 0) { error = "Type a name. {n} is a number, {date} the file's date, {name} its old name."; return steps; }
            if (list.Count > 1 && !Regex.IsMatch(p0, @"\{(n|name|date)\}", RegexOptions.IgnoreCase)) p0 += " {n}";
            int digits = Math.Max(2, (start + list.Count - 1).ToString(CultureInfo.InvariantCulture).Length);
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var leaving = new HashSet<string>(list.Select(Paths.Full), StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < list.Count; i++)
            {
                string from = list[i];
                bool dir = Directory.Exists(from);
                string old = Path.GetFileName(from), ext = dir ? "" : Path.GetExtension(old), stem = dir ? old : Path.GetFileNameWithoutExtension(old);
                DateTime when = dir ? Directory.GetLastWriteTime(from) : File.GetLastWriteTime(from);
                string made = Regex.Replace(p0, @"\{(n|name|date)\}", m =>
                    m.Groups[1].Value.ToLowerInvariant() == "n" ? (start + i).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0')
                    : m.Groups[1].Value.ToLowerInvariant() == "name" ? stem : when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), RegexOptions.IgnoreCase).Trim();
                string name = made + ext, folder = Path.GetDirectoryName(from);
                error = Engine.BadName(name);
                if (error != null) return new List<PlanStep>();
                // keep both: a name some other file has, or one already given out here, gets a number
                for (int k = 2; taken.Contains(Path.Combine(folder, name)) || Paths.Exists(Path.Combine(folder, name)) && !leaving.Contains(Paths.Full(Path.Combine(folder, name))); k++)
                    name = made + " (" + k + ")" + ext;
                taken.Add(Path.Combine(folder, name));
                steps.Add(new PlanStep { From = from, Folder = folder, Name = name, Label = old + "  →  " + name });
            }
            return steps;
        }

        // "file2" before "file10"
        static string Natural(string name) => Regex.Replace(name ?? "", @"\d+", m => m.Value.PadLeft(12, '0'));

        public static OpResult Rename(FileOps ops, IEnumerable<PlanStep> steps)
        {
            var all = new OpResult { Batch = FileOps.NewBatch() };
            var todo = steps.Where(s => !string.Equals(Path.GetFileName(s.From), s.Name, StringComparison.Ordinal))
                            .Select(s => (now: s.From, folder: s.Folder, name: s.Name)).ToList();
            var stepped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool Free(int i)
            {
                string to = Path.Combine(todo[i].folder, todo[i].name);
                return !Paths.Exists(to) || string.Equals(Paths.Full(to), Paths.Full(todo[i].now), StringComparison.OrdinalIgnoreCase);
            }
            void Do(int i, string name)
            {
                var r = ops.Rename(todo[i].now, name, all.Batch);
                all.Paths.AddRange(r.Paths); all.Errors.AddRange(r.Errors.Select(e => Path.GetFileName(todo[i].now) + ": " + e));
                if (r.Paths.Count > 0) stepped.Remove(Paths.Full(todo[i].now));
            }
            int FindCycle()
            {
                var byNow = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < todo.Count; i++) byNow[Paths.Full(todo[i].now)] = i;
                for (int start = 0; start < todo.Count; start++)
                {
                    if (stepped.ContainsKey(Paths.Full(todo[start].now))) continue;
                    var seen = new HashSet<int>();
                    int cur = start;
                    while (seen.Add(cur))
                    {
                        string want = Paths.Full(Path.Combine(todo[cur].folder, todo[cur].name));
                        if (!byNow.TryGetValue(want, out cur)) { cur = -1; break; }
                    }
                    if (cur >= 0 && !stepped.ContainsKey(Paths.Full(todo[cur].now))) return cur;
                }
                return -1;
            }
            while (todo.Count > 0)
            {
                int free = Enumerable.Range(0, todo.Count).Where(Free).DefaultIfEmpty(-1).First();
                if (free >= 0) { Do(free, todo[free].name); todo.RemoveAt(free); continue; }
                // names swapping round (1 -> 2 -> 1): one in the cycle steps aside under a temporary name first, in the same batch
                int pick = FindCycle();
                if (pick < 0)
                {
                    foreach (var item in todo)
                    {
                        string key = Paths.Full(item.now);
                        if (stepped.TryGetValue(key, out string orig))
                        {
                            stepped.Remove(key);
                            if (Paths.Exists(item.now) && !Paths.Exists(orig)) ops.Rename(item.now, Path.GetFileName(orig), all.Batch);
                        }
                        all.Errors.Add("Couldn't free the name " + item.name + ".");
                    }
                    break;
                }
                var head = todo[pick];
                string aside = Path.GetFileNameWithoutExtension(head.now) + " (renaming " + History.NewId().Substring(0, 4) + ")" + Path.GetExtension(head.now);
                var step = ops.Rename(head.now, aside, all.Batch);
                all.Errors.AddRange(step.Errors);
                if (step.Paths.Count == 0) { todo.RemoveAt(pick); continue; }
                stepped[Paths.Full(step.Paths[0])] = Paths.Full(head.now);
                todo[pick] = (step.Paths[0], head.folder, head.name);
            }
            return all;
        }
    }
}
