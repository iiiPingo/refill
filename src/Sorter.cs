using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    enum Verdict { Move, Leave, Wait }

    class Decision
    {
        public Verdict Verdict;
        public Kind Kind;
        public string Custom;   // Kind.Custom: his type's name
        public string Why = "";
        public string Site;
        public string Name;     // a new file name for it (a missing ending added); null = keeps its name
        public string Twin;     // "same as ...": the copy that is already sorted
        public string Into;     // a group's folder: it goes there instead of the type's
        public List<string> Ask;       // groups it may belong to: he is asked, and meanwhile it is sorted as always
        public string NewClass;        // a class no group has yet
        public string Sub = ""; // folders inside the type folder, from a dated rule ("2026\December")
        public static Decision Leave(string why) => new Decision { Verdict = Verdict.Leave, Why = why };
        public static Decision Wait(string why) => new Decision { Verdict = Verdict.Wait, Why = why };
        public override string ToString() => Verdict + (Verdict == Verdict.Move ? " to " + Kind : "") + ": " + Why;
    }

    enum Mode
    {
        Auto,       // a new file in a watched folder
        SortNow,    // "Sort this folder now" (old files too)
        Explicit,   // dropped on the window: he asked for this one
    }

    // ---------------------------------------------------------------- name and type rules (no disk access)
    static class Classifier
    {
        static HashSet<string> Ext(string list) => new HashSet<string>(list.Split(' '), StringComparer.OrdinalIgnoreCase);

        public static readonly HashSet<string> ImageExt = Ext(".jpg .jpeg .jfif .png .gif .bmp .webp .tif .tiff .heic .heif .avif");
        public static readonly HashSet<string> LogoExt = Ext(".svg .ico");
        public static readonly HashSet<string> VideoExt = Ext(".mp4 .mkv .mov .avi .wmv .webm .m4v .flv .3gp .mpg .mpeg .m2ts .mts");
        public static readonly HashSet<string> AudioExt = Ext(".mp3 .wav .flac .ogg .opus .m4a .aac .wma .aiff .aif .alac .mid .midi");
        public static readonly HashSet<string> ArchiveExt = Ext(".zip .7z .rar .gz .tgz .tar .xz .bz2 .tbz2 .zst .iso");
        public static readonly HashSet<string> InstallerExt = Ext(".msi .msix .msixbundle .appx .appxbundle");
        public static readonly HashSet<string> DocumentExt = Ext(".pdf .doc .docx .odt .rtf .txt .md .xls .xlsx .ods .csv .ppt .pptx .odp .epub .pages .key .numbers");

        // still being written by a browser or download manager
        static readonly HashSet<string> PartialExt = Ext(".crdownload .part .partial .download .tmp .temp .fdmdownload .opdownload .!qb .aria2 .ytdl .filepart .crswap .downloading");
        static readonly Regex PartialName = new Regex(@"(^~\$|^~WRL|^\.~lock|\.part-Frag\d+|\.f\d+\.\w+\.part$)", RegexOptions.IgnoreCase);
        // "Other": any file with an ending, except system bits that belong next to something (DLLs, shortcuts, settings, scripts)
        static readonly HashSet<string> OtherSkip = Ext(".dll .sys .drv .ocx .lnk .url .ini .inf .cfg .bat .cmd .ps1 .vbs .reg .log .db .dat .bak .lock .pdb .manifest .mui .cat .desktop");
        public static bool OtherOk(string name)
        {
            string e = Path.GetExtension(name);
            return !string.IsNullOrEmpty(e) && e.Length > 1 && !OtherSkip.Contains(e) && !IsPartial(name);
        }

        public static bool IsPartial(string name) => PartialExt.Contains(Path.GetExtension(name)) || PartialName.IsMatch(name);

        // CSCI 201, CSCI232_Final, ENGL202 (upper case letters, then 3 digits). False positives only leave a file in place.
        static readonly Regex Course = new Regex(@"(?<![A-Za-z])[A-Z]{2,4}[ _-]?\d{3}[A-Z]?(?!\d)");
        public static bool HasCourseCode(string name) => Course.IsMatch(Path.GetFileNameWithoutExtension(name) ?? "");

        static readonly Regex Screenshot = new Regex(@"(screen ?shot|screen_shot|screencap|^capture|^snip|^scr_?\d|^clip_?\d|bandicam|sharex|lightshot)", RegexOptions.IgnoreCase);
        public static bool LooksLikeScreenshot(string name) => Screenshot.IsMatch(Path.GetFileNameWithoutExtension(name) ?? "");

        // the type by extension alone; null = leave it alone (unknown types, code, DLLs...)
        public static Kind? ByExtension(string name)
        {
            string e = Path.GetExtension(name);
            if (LogoExt.Contains(e)) return Kind.Logos;
            if (ImageExt.Contains(e)) return Kind.Images;   // refined by Image() once the file can be read
            if (VideoExt.Contains(e)) return Kind.Videos;
            if (AudioExt.Contains(e)) return Kind.Audio;
            if (ArchiveExt.Contains(e)) return Kind.Archives;
            if (DocumentExt.Contains(e)) return Kind.Documents;
            if (InstallerExt.Contains(e) || e.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return Kind.Installers;
            return null;
        }

        // Logos & Icons: real transparency. PFPs: roughly square, opaque, up to ~1500 px. Images: the rest.
        public static (Kind kind, string why) Image(string name, ImageInfo info)
        {
            if (LooksLikeScreenshot(name)) return (Kind.Images, "named like a screenshot");
            if (info == null) return (Kind.Images, "image");
            if (info.Transparent) return (Kind.Logos, "image with transparency");
            int big = Math.Max(info.Width, info.Height), small = Math.Min(info.Width, info.Height);
            if (big <= 1500 && small >= big * 0.9) return (Kind.PFPs, "square image, " + info.Width + "x" + info.Height);
            return (Kind.Images, "image, " + info.Width + "x" + info.Height);
        }

        public static string Why(Kind k)
        {
            switch (k)
            {
                case Kind.Videos: return "video";
                case Kind.Audio: return "audio";
                case Kind.Archives: return "archive";
                case Kind.Installers: return "installer";
                case Kind.Documents: return "document";
                case Kind.Folders: return "folder";
                case Kind.Other: return "other file";
                case Kind.Logos: return "icon or vector image";
                default: return "image";
            }
        }

        public static Regex Wildcard(string pattern) =>
            new Regex("^" + Regex.Escape(pattern.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);
    }

    // ---------------------------------------------------------------- the download mark (Zone.Identifier)
    static class Zone
    {
        // the website a file came from: the page (ReferrerUrl) first, else the file's own host (often a CDN)
        public static string Site(string path)
        {
            try
            {
                var b = Native.ReadStream(path, "Zone.Identifier");
                if (b == null) return null;
                string referrer = null, host = null;
                foreach (var line in Encoding.UTF8.GetString(b).Split('\n'))
                {
                    string l = line.Trim();
                    if (l.StartsWith("ReferrerUrl=", StringComparison.OrdinalIgnoreCase)) referrer = HostOf(l.Substring(12));
                    else if (l.StartsWith("HostUrl=", StringComparison.OrdinalIgnoreCase)) host = HostOf(l.Substring(8));
                }
                return referrer ?? host;
            }
            catch { return null; }
        }

        public static string HostOf(string url)
        {
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out Uri u)) return null;
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
            string h = u.Host.ToLowerInvariant();
            return h.StartsWith("www.") ? h.Substring(4) : h;
        }

        public static bool SiteMatches(string site, string pattern)
        {
            if (string.IsNullOrEmpty(site) || string.IsNullOrWhiteSpace(pattern)) return false;
            string p = pattern.Trim().ToLowerInvariant();
            if (p.StartsWith("www.")) p = p.Substring(4);
            return site == p || site.EndsWith("." + p);
        }
    }

    // ---------------------------------------------------------------- "only files that arrive after setup"
    class Snapshot
    {
        readonly string file;
        volatile HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // never changed once it is here: a new one takes its place
        public Snapshot(string path = null)
        {
            file = path ?? Paths.SnapshotFile;
            try { if (File.Exists(file)) foreach (var l in File.ReadAllLines(file, Encoding.UTF8)) if (l.Length > 0) known.Add(l); } catch (Exception ex) { Log.Crash(ex); }
        }

        static string Key(FileInfo f) => Paths.Full(f.FullName) + "\t" + f.CreationTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);

        public bool Has(string folder) => known.Contains("#" + Paths.Full(folder));

        // remember every file in the folder right now (top level only); these are "old" from now on
        public void Take(string folder)
        {
            var di = new DirectoryInfo(folder);
            if (!di.Exists) return;
            var add = new List<string> { "#" + Paths.Full(folder), "#D" + Paths.Full(folder) };
            add.AddRange(di.EnumerateFiles().Select(Key));
            add.AddRange(di.EnumerateDirectories().Select(DKey));
            Change(add);
        }

        public bool IsOld(FileInfo f) => known.Contains(Key(f)) || Renamed(f);

        // an old file under a new name: same folder, same creation time, and the old name is gone (never a partial download's name)
        bool Renamed(FileInfo f)
        {
            if (!f.Exists) return false;
            string dir = Paths.Full(f.DirectoryName), tail = "\t" + f.CreationTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
            foreach (var k in known)
            {
                if (!k.EndsWith(tail, StringComparison.Ordinal) || k.StartsWith("D\t", StringComparison.Ordinal)) continue;
                string old = k.Substring(0, k.Length - tail.Length);
                if (File.Exists(old) || Classifier.IsPartial(Path.GetFileName(old))) continue;
                if (!Paths.Same(Path.GetDirectoryName(old), dir)) continue;
                Change(new[] { Key(f) }, k);
                return true;
            }
            return false;
        }

        // folders: the same idea (path + creation time). Snapshots made before folders were sorted have no "#D" line,
        // so the first look at such a folder takes the folder list without moving anything.
        static string DKey(DirectoryInfo d) => "D\t" + Paths.Full(d.FullName) + "\t" + d.CreationTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        public bool HasDirs(string folder) => known.Contains("#D" + Paths.Full(folder));
        public void TakeDirs(string folder)
        {
            var di = new DirectoryInfo(folder);
            if (!di.Exists) return;
            Change(new[] { "#D" + Paths.Full(folder) }.Concat(di.EnumerateDirectories().Select(DKey)).ToList());
        }
        public bool IsOldDir(DirectoryInfo d) => known.Contains(DKey(d));

        // The window and the watcher both write it, so the change is made to what the file says now: what the other one added
        // stays. Whole or not at all: a half-written snapshot would make old files look new (and get sorted)
        void Change(ICollection<string> add, string drop = null)
        {
            HashSet<string> With(IEnumerable<string> old)
            {
                var next = new HashSet<string>(old, StringComparer.OrdinalIgnoreCase);
                if (drop != null) next.Remove(drop);
                next.UnionWith(add);
                return next;
            }
            known = With(known);   // known here even when the file can't be written
            DataFile.Change(file, "Local\\Refill.Snapshot.v1", now =>
            {
                if (now.Length > 0) known = With(now.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0));
                return string.Join(Environment.NewLine, known.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) + Environment.NewLine;
            });
        }
    }

    // ---------------------------------------------------------------- the engine
    partial class Engine
    {
        public Settings St;          // the watcher swaps in a fresh copy when the window changes settings
        public readonly History Hist;
        public Snapshot Snap;
        public SystemState Sys = new SystemState();
        public Func<DateTime> Now = () => DateTime.UtcNow;
        public Func<string, long> FreeBytes = Native.FreeBytes;
        public OpControl Stop;       // the watcher's: lets a long copy stop cleanly when Refill closes
        public Func<string, bool> UnfinishedDownload = p => false;   // download manager check (FDM, Refill's own downloads); files and folders
        public Func<string, bool> KeptDownload = p => false;         // downloads you asked Refill not to sort (Quick Download window)
        public Func<string, (Kind kind, string custom)?> PickedFor = p => null;   // where he said a download goes, and torrent packs by main type
        public List<string> Protected;                                // folders never touched: Pour's, C:\Claude Projects
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long size, DateTime write, DateTime first)> seen = new System.Collections.Concurrent.ConcurrentDictionary<string, (long, DateTime, DateTime)>(StringComparer.OrdinalIgnoreCase);

        public Engine(Settings st, History hist, Snapshot snap)
        {
            St = st; Hist = hist; Snap = snap;
            Protected = DefaultProtected();
        }

        public static List<string> DefaultProtected()
        {
            var list = new List<string> { @"C:\Claude Projects", Path.Combine(Paths.Downloads, "Pour") };
            string set = PourSetting();
            if (set != null) list.Add(set);
            return list;
        }

        // Pour's download folder: folder= in %APPDATA%\Pour\settings.ini, else Downloads\Pour (the Gallery's Pour chip browses it)
        public static string PourFolder() => PourSetting() ?? Path.Combine(Paths.Downloads, "Pour");

        internal static string PourSetting(string ini = null)
        {
            try
            {
                ini = ini ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pour", "settings.ini");
                if (File.Exists(ini))
                    foreach (var l in File.ReadAllLines(ini))
                        if (l.StartsWith("folder=", StringComparison.OrdinalIgnoreCase) && l.Substring(7).Trim().Length > 0)
                            return Environment.ExpandEnvironmentVariables(l.Substring(7).Trim());
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return null;
        }

        // ------------------------------------------------------------ what to do with one file
        public Decision Evaluate(string path, Mode mode)
        {
            try { return Directory.Exists(path) ? EvaluateDir(path, mode) : EvaluateCore(path, mode); }
            catch (Exception ex) { Log.Crash(ex); return Decision.Leave("couldn't check it: " + ex.Message); }
        }

        Decision EvaluateCore(string path, Mode mode)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return Decision.Leave("not there");
            string name = fi.Name;
            var attr = (int)fi.Attributes;
            if ((attr & (int)(FileAttributes.Hidden | FileAttributes.System)) != 0) return Decision.Leave("hidden or system file");
            if (IsOnlineOnly(attr)) return Decision.Leave("OneDrive online-only file");

            foreach (var p in Protected) if (Paths.Under(path, p)) return Decision.Leave("in a folder Refill never touches");
            if (!string.IsNullOrEmpty(St.FilesRoot))
                foreach (var d in St.AllTypeDirs()) if (Paths.Under(path, d)) return Decision.Leave("already sorted");
            if (Groups.Load().List.Any(g => g.Folder.Length > 0 && Paths.Under(path, g.Folder) && !St.WatchedFolders().Any(w => Paths.Under(w, g.Folder) && Paths.Under(path, w)))) return Decision.Leave("already sorted");
            foreach (var n in St.NeverTouch)
            {
                if (n.IndexOf('\\') >= 0 ? Paths.Under(path, n) : Classifier.Wildcard(n).IsMatch(name)) return Decision.Leave("on your never-touch list");
            }
            if (Classifier.IsPartial(name)) return Decision.Wait("still downloading");
            // course files (CSCI 232...) are sorted like any other file (his choice, 2026-11-27); History shows where each went
            if (mode != Mode.Explicit && WasUndone(fi)) return Decision.Leave("you undid this before");

            // type: a rule of his first, then his own types, then the extension
            string site = Zone.Site(path);
            Kind kind; string why;
            var rule = St.Rules.FirstOrDefault(r => r.BySite ? Zone.SiteMatches(site, r.Pattern) : Classifier.Wildcard(r.Pattern).IsMatch(name));
            var byExt = Classifier.ByExtension(name);
            var picked = PickedFor(path);
            // a size / age / type rule: decides when no plain rule does, and adds its date folders when both say the same type
            var smart = St.SmartRules.FirstOrDefault(x => (rule == null || x.SameTarget(rule)) && x.Matches(name, site, fi.Length, fi.LastWriteTimeUtc, Now()));
            var mine = rule == null && smart == null ? St.Custom.FirstOrDefault(c => c.Matches(name)) : null;
            if (picked != null && picked.Value.kind == Kind.Custom && St.FindCustom(picked.Value.custom) == null) picked = null;
            // no file ending (a picture from a link with no .jpg): the first bytes say what it is
            string newName = null, realExt = fi.Extension;
            bool groupsOnly = false;   // nothing else would sort it (code, a type Refill doesn't know): only a group can
            if (rule == null && smart == null && mine == null && byExt == null && picked == null)
            {
                string guess = Sniff.NameWithEnding(path);
                if (guess != null)
                {
                    if (!St.FixEndings) return Decision.Leave("no file ending (looks like " + Path.GetExtension(guess).TrimStart('.') + "); turn on Add missing file endings to sort it");
                    byExt = Classifier.ByExtension(guess); newName = guess; realExt = Path.GetExtension(guess);
                }
            }
            if (picked != null) { kind = picked.Value.kind; why = "you picked " + (kind == Kind.Custom ? picked.Value.custom : Kinds.Label(kind)) + " for this download"; }
            else if (rule != null) { kind = rule.Kind; why = "your rule: " + rule.Describe(); if (kind == Kind.Custom && St.FindCustom(rule.Custom) == null) return Decision.Leave("your rule points to a type that's gone"); }
            else if (smart != null) { kind = smart.Kind; why = "your rule: " + smart.Describe(); if (kind == Kind.Custom && St.FindCustom(smart.Custom) == null) return Decision.Leave("your rule points to a type that's gone"); }
            else if (mine != null) { kind = Kind.Custom; why = "your type: " + mine.Name; }
            else if (byExt != null) { kind = byExt.Value; why = Classifier.Why(kind); }
            else if (St.Types[Kind.Other].On && Classifier.OtherOk(name)) { kind = Kind.Other; why = "other file (" + (Path.GetExtension(name) ?? "").TrimStart('.') + ")"; }
            else if (Groups.Load().List.Count > 0 && (ClassSort.Takes(fi.Extension) || FindText.Supports(fi.Extension, fi.Length, false))) { kind = Kind.Other; why = "not a type Refill sorts"; groupsOnly = true; }
            else return Decision.Leave("not a type Refill sorts");

            if (string.IsNullOrWhiteSpace(St.FilesRoot)) return Decision.Leave("no files folder picked yet");

            // finished? (partial names were handled above)
            if (mode != Mode.Explicit)
            {
                var wait = Ready(fi, mode);
                if (wait != null) return wait;
            }
            if (!CanOpenAlone(path)) return Decision.Wait("in use");

            // his groups: after what he picked and his rules, before his types and the endings
            var look = picked == null && rule == null && smart == null ? LookAtGroups(path, site) : null;
            Decision With(Decision x) { if (look != null) { if (look.Ask.Count > 0) x.Ask = look.Ask; x.NewClass = look.NewClass; } return x; }
            if (look?.Sure != null)
            {
                var twin = DuplicateOf(fi);
                if (twin != null) return new Decision { Verdict = Verdict.Leave, Why = "same as " + twin.Name + " in " + Path.GetFileName(Path.GetDirectoryName(twin.To)), Twin = twin.To };
                return new Decision { Verdict = Verdict.Move, Kind = Kind.Custom, Custom = look.Sure.Group.Name, Why = look.Sure.Why, Site = site, Name = newName, Into = GroupTarget(look.Sure.Group, path) };
            }
            if (groupsOnly) return With(Decision.Leave(why));

            bool isExe = realExt.Equals(".exe", StringComparison.OrdinalIgnoreCase);
            bool his = rule != null || mine != null || picked != null;   // he decided where it goes
            if (!his && smart == null && Classifier.ImageExt.Contains(realExt))
            {
                var r = Classifier.Image(name, ImageProbe.Read(path));
                kind = r.kind; why = r.why;
            }
            if (isExe)
            {
                var exeWhy = ExeBlock(path, his);
                if (exeWhy != null) return Decision.Leave(exeWhy);
                if (!his && smart == null) why = "installer";
            }
            if (kind != Kind.Custom && !St.Types[kind].On) return With(Decision.Leave(Kinds.Label(kind) + " is turned off"));

            var dup = DuplicateOf(fi);
            if (dup != null) return new Decision { Verdict = Verdict.Leave, Why = "same as " + dup.Name + " in " + Path.GetFileName(Path.GetDirectoryName(dup.To)), Twin = dup.To };

            if (newName != null) why += ", ." + realExt.TrimStart('.') + " ending added";
            string custom = picked != null ? picked.Value.custom : rule != null ? rule.Custom : smart != null ? smart.Custom : mine?.Name;
            string sub = picked == null && smart != null ? smart.SubFolder(fi.LastWriteTime) : "";
            return With(new Decision { Verdict = Verdict.Move, Kind = kind, Custom = custom, Why = why, Site = site, Name = newName, Sub = sub });
        }

        public static bool IsOnlineOnly(int attr)
        {
            const int Offline = 0x1000, RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000;
            return (attr & (Offline | RecallOnOpen | RecallOnDataAccess)) != 0;
        }

        // the rules' "Try a file name": where a new file of this name would go, and why. Looks at the name only.
        public string Preview(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "Type a name such as invoice.pdf.";
            if (name.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0) return "Type just a file name, without folders.";
            foreach (var n in St.NeverTouch)
                if (n.IndexOf('\\') < 0 && Classifier.Wildcard(n).IsMatch(name)) return "Stays: it's on your never-touch list.";
            if (Classifier.IsPartial(name)) return "Waits: it looks like a download that isn't finished.";
            var rule = St.Rules.FirstOrDefault(r => !r.BySite && Classifier.Wildcard(r.Pattern).IsMatch(name));
            var smart = St.SmartRules.FirstOrDefault(x => !x.BySizeOrAge && x.Site.Length == 0 && x.NameFits(name, null) && (rule == null || x.SameTarget(rule)));
            var mine = rule == null && smart == null ? St.Custom.FirstOrDefault(c => c.Matches(name)) : null;
            var byExt = Classifier.ByExtension(name);
            if (rule == null && smart == null && !Program(Path.GetExtension(name)) && !string.IsNullOrWhiteSpace(St.FilesRoot)
                && Groups.Decide(Groups.Load().List, Groups.NameFacts(name, null), out _) is GroupFit fit && !Groups.Lost(fit.Group) && GroupFolderProblem(fit.Group.Folder) == null)
                return "Goes to " + GroupTarget(fit.Group, name) + " (" + fit.Why + ").";
            Kind kind; string why, custom = null;
            if (rule != null) { kind = rule.Kind; custom = rule.Custom; why = "your rule: " + rule.Describe(); if (kind == Kind.Custom && St.FindCustom(custom) == null) return "Stays: your rule points to a type that's gone."; }
            else if (smart != null) { kind = smart.Kind; custom = smart.Custom; why = "your rule: " + smart.Describe(); if (kind == Kind.Custom && St.FindCustom(custom) == null) return "Stays: your rule points to a type that's gone."; }
            else if (mine != null) { kind = Kind.Custom; custom = mine.Name; why = "your type: " + mine.Name; }
            else if (byExt != null) { kind = byExt.Value; why = Classifier.Why(kind); }
            else if (St.Types[Kind.Other].On && Classifier.OtherOk(name)) { kind = Kind.Other; why = "a type Refill doesn't know"; }
            else return "Stays: it isn't a type Refill sorts.";
            if (kind != Kind.Custom && !St.Types[kind].On) return "Stays: " + Kinds.Label(kind) + " is turned off.";
            if (string.IsNullOrWhiteSpace(St.FilesRoot)) return "Stays: no files folder is picked yet.";
            string note = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? " A program also has to pass the safety checks."
                        : rule == null && mine == null && Classifier.ImageExt.Contains(Path.GetExtension(name)) ? " A picture's size can send it elsewhere."
                        : St.Rules.Any(r => r.BySite) ? " A website rule can still change this." : "";
            if (smart != null && smart.Dates.Length > 0) note += " It files by date, such as " + smart.SubFolder(Now().ToLocalTime()) + ".";
            if (St.SmartRules.Any(x => x.BySizeOrAge || x.Site.Length > 0)) note += " A size, age or website rule can still change this.";
            return "Goes to " + St.TargetDir(kind, custom) + " (" + why + ")." + note;
        }

        // why moving this by hand could break something, else null. "Sort it anyway" overrules Refill's guess about the type, never these
        public string SafetyBlock(string path)
        {
            try
            {
                bool dir = Directory.Exists(path);
                string name = Path.GetFileName(path.TrimEnd('\\'));
                foreach (var p in Protected) if (Paths.Under(path, p) || dir && Paths.Under(p, path)) return "in a folder Refill never touches";
                foreach (var n in St.NeverTouch)
                    if (n.IndexOf('\\') >= 0 ? Paths.Under(path, n) : Classifier.Wildcard(n).IsMatch(name)) return "on your never-touch list";
                if (!dir)
                {
                    if (Classifier.IsPartial(name)) return "still downloading";
                    return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? ExeBlock(path, true) : null;
                }
                if (!string.IsNullOrEmpty(St.FilesRoot) && (Paths.Under(St.FilesRoot, path) || Paths.Under(path, St.FilesRoot))) return "your files folder";
                if (St.WatchedFolders().Any(w => Paths.Under(w, path))) return "a folder Refill watches";
                var st = DirStats(new DirectoryInfo(path));
                if (st.partial) return "still downloading";
                if (st.unread) return "part of it can't be read";
                foreach (var exe in st.exes)
                {
                    if (ExeProbe.IsFamily(exe)) return "has one of your apps inside";
                    if (Sys.IsRunning(exe)) return "has a program inside that's running";
                    if (Sys.StartsWithWindows(exe)) return "has a program inside that starts with Windows";
                    if (Sys.HasShortcut(exe)) return "has a program inside with a shortcut";
                }
                return null;
            }
            catch (Exception ex) { Log.Crash(ex); return "couldn't check it: " + ex.Message; }
        }

        // ------------------------------------------------------------ whole folders (the "Folders" type), e.g. one he just unzipped
        Decision EvaluateDir(string path, Mode mode)
        {
            var di = new DirectoryInfo(path);
            if (!di.Exists) return Decision.Leave("not there");
            if ((di.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) return Decision.Leave("hidden or system file");
            if (IsOnlineOnly((int)di.Attributes)) return Decision.Leave("OneDrive online-only file");
            if (FileOps.IsLink(di)) return Decision.Leave("a shortcut to another folder");
            foreach (var p in Protected) if (Paths.Under(path, p) || Paths.Under(p, path)) return Decision.Leave("in a folder Refill never touches");
            if (string.IsNullOrWhiteSpace(St.FilesRoot)) return Decision.Leave("no files folder picked yet");
            if (Paths.Under(St.FilesRoot, path) || Paths.Under(path, St.FilesRoot)) return Decision.Leave("your files folder");
            foreach (var d in St.AllTypeDirs()) if (Paths.Under(path, d) || Paths.Under(d, path)) return Decision.Leave("already sorted");
            if (St.WatchedFolders().Any(w => Paths.Under(w, path))) return Decision.Leave("a folder Refill watches");
            if (mode != Mode.Explicit && Paths.Same(path, OsuPaths.OsuOutputDir(St.DownloadDir))) return Decision.Leave("your osu! videos land there");
            foreach (var n in St.NeverTouch)
                if (n.IndexOf('\\') >= 0 ? Paths.Under(path, n) : Classifier.Wildcard(n).IsMatch(di.Name)) return Decision.Leave("on your never-touch list");
            if (FileOps.Holds(St, path) is string kept) return Decision.Leave(kept + " inside is on your never-touch list");
            if (mode != Mode.Explicit && Hist.All.Any(m => m.State == MoveState.Undone && Paths.Same(m.RestoredTo ?? m.From, path))) return Decision.Leave("you undid this before");
            var pack = PickedFor(path);
            if (pack != null && (pack.Value.kind == Kind.Custom || pack.Value.kind == Kind.Folders || !St.Types[pack.Value.kind].On)) pack = null;
            if (!St.Types[Kind.Folders].On && pack == null) return Decision.Leave("Folders is turned off");
            if (UnfinishedDownload(path)) return Decision.Wait("download manager isn't done");
            if (mode != Mode.Explicit && KeptDownload(path)) return Decision.Leave("you asked Refill not to sort this download");

            var st = DirStats(di);
            if (st.unread && mode != Mode.Explicit) return Decision.Leave("part of it can't be read");
            if (st.count == 0) return Decision.Leave("empty folder");
            if (st.online) return Decision.Leave("has OneDrive online-only files inside");   // looking into them would download them
            if (st.partial) return Decision.Wait("still downloading");
            if (mode != Mode.Explicit)
            {
                // finished? nothing inside changed (newest write, total size, file count) for the quiet time
                DateTime now = Now();
                string key = "D|" + Paths.Full(path);
                long sig = st.size * 31 + st.count;
                if (!seen.TryGetValue(key, out var s)) seen[key] = s = (sig, st.newest, now);
                else if (s.size != sig || s.write != st.newest) { seen[key] = (sig, st.newest, now); return Decision.Wait("still changing"); }
                DateTime last = st.newest > di.CreationTimeUtc ? st.newest : di.CreationTimeUtc;
                if (last > now) last = s.first;   // a date in the future (a wrong clock somewhere) counts from when it was first seen
                if (mode == Mode.Auto && s.first > last) last = s.first;
                var quiet = TimeSpan.FromMinutes(St.WaitMinutes);
                if (now - last < quiet) return Decision.Wait("waiting " + Math.Ceiling((quiet - (now - last)).TotalSeconds) + " s");
            }
            // a file inside still open (extraction), or a program inside he's using (portable app)
            foreach (var f in st.recent) if (!CanOpenAlone(f)) return Decision.Wait("in use");
            foreach (var exe in st.exes)
            {
                if (ExeProbe.IsFamily(exe)) return Decision.Leave("has one of your apps inside");
                if (Sys.IsRunning(exe)) return Decision.Leave("has a program inside that's running");
                if (Sys.StartsWithWindows(exe)) return Decision.Leave("has a program inside that starts with Windows");
                if (Sys.HasShortcut(exe)) return Decision.Leave("has a program inside with a shortcut");
            }
            if (pack != null)
            {
                if (!Mover.SameVolume(path, St.TargetDir(pack.Value.kind))) return Decision.Leave("on another drive than your files folder");
                return new Decision { Verdict = Verdict.Move, Kind = pack.Value.kind, Why = "torrent pack, mostly " + Kinds.Label(pack.Value.kind).ToLowerInvariant() + ", moved as one folder", Site = null };
            }
            if (!Mover.SameVolume(path, St.TargetDir(Kind.Folders))) return Decision.Leave("on another drive than your files folder");
            return new Decision { Verdict = Verdict.Move, Kind = Kind.Folders, Why = "folder, " + st.count + (st.count == 1 ? " file" : " files"), Site = null };
        }

        // what's inside a folder: count, size, newest write, recently written files, exes (capped so huge folders stay cheap)
        static (int count, long size, DateTime newest, bool partial, List<string> recent, List<string> exes, bool unread, bool online) DirStats(DirectoryInfo di)
        {
            int count = 0; long size = 0; DateTime newest = DateTime.MinValue; bool partial = false;
            var all = new List<FileInfo>();
            var exes = new List<string>();
            bool unread = false, online = false;
            try
            {
                unread = !FileOps.Walk(di.FullName, entry =>
                {
                    if (!(entry is FileInfo f)) return true;
                    count++; size += f.Length;
                    if (FileOps.OnlineOnly(f.Attributes)) online = true;
                    if (f.LastWriteTimeUtc > newest) newest = f.LastWriteTimeUtc;
                    if (Classifier.IsPartial(f.Name)) partial = true;
                    if (f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && exes.Count < 300) exes.Add(f.FullName);
                    if (all.Count < 5000) all.Add(f);
                    return count < 50000;
                });
            }
            catch (Exception ex) { Log.Crash(ex); unread = true; }
            var recent = all.OrderByDescending(f => f.LastWriteTimeUtc).Take(200).Select(f => f.FullName).ToList();
            return (count, size, newest, partial, recent, exes, unread, online);
        }

        static long SizeOf(string path)
        {
            try
            {
                if (File.Exists(path)) return new FileInfo(path).Length;
                return Math.Max(0, FileOps.WholeSize(path));
            }
            catch { return 0; }
        }

        // new folders in a watched folder (top level). Folders there before setup, or before this version, stay.
        public IEnumerable<string> NewDirs(string folder)
        {
            var di = new DirectoryInfo(folder);
            if (!di.Exists || !St.Types[Kind.Folders].On) return Enumerable.Empty<string>();
            if (!Snap.HasDirs(folder)) { Snap.TakeDirs(folder); return Enumerable.Empty<string>(); }
            return di.EnumerateDirectories().Where(d => !Snap.IsOldDir(d)).Select(d => d.FullName).ToList();
        }

        // the quiet time: no change for St.WaitMinutes, counted from the last write, creation or first sight
        Decision Ready(FileInfo fi, Mode mode)
        {
            DateTime now = Now();
            if (UnfinishedDownload(fi.FullName)) return Decision.Wait("download manager isn't done");
            // Firefox (and others) keep an empty "name.ext" beside "name.ext.part" while they download
            if (HasPartialSibling(fi.FullName)) return Decision.Wait("still downloading");
            if (mode != Mode.Explicit && KeptDownload(fi.FullName)) return Decision.Leave("you asked Refill not to sort this download");
            string key = Paths.Full(fi.FullName);
            long size = fi.Length; DateTime write = fi.LastWriteTimeUtc;
            if (!seen.TryGetValue(key, out var s)) seen[key] = s = (size, write, now);
            else if (s.size != size || s.write != write)
            {
                seen[key] = (size, write, now);               // growing: start the quiet time again
                return Decision.Wait("still changing");
            }
            DateTime last = write > fi.CreationTimeUtc ? write : fi.CreationTimeUtc;
            if (last > now) last = s.first;
            if (mode == Mode.Auto && s.first > last) last = s.first;
            var quiet = TimeSpan.FromMinutes(St.WaitMinutes);
            if (now - last < quiet) return Decision.Wait("waiting " + Math.Ceiling((quiet - (now - last)).TotalSeconds) + " s");
            return null;
        }

        static readonly string[] PartialSiblings = { ".part", ".crdownload", ".download", ".aria2", ".opdownload", ".partial" };
        internal static bool HasPartialSibling(string path)
        {
            try { return PartialSiblings.Any(x => File.Exists(path + x)); } catch { return false; }
        }

        static bool CanOpenAlone(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) return true; }
            catch { return false; }
        }

        // null = the exe may move. byRule: he made a rule for it, so it needn't look like an installer.
        string ExeBlock(string exe, bool byRule)
        {
            if (ExeProbe.IsFamily(exe)) return "one of your apps";
            if (Sys.IsRunning(exe)) return "running right now";
            if (Sys.StartsWithWindows(exe)) return "starts with Windows";
            if (Sys.HasShortcut(exe)) return "has a shortcut";
            string dll = ExeProbe.LocalDll(exe);
            if (dll != null) return "needs " + dll + " next to it";
            if (!byRule && !ExeProbe.IsInstaller(exe)) return "a program, not an installer";   // last: a hand pick can overrule only this
            return null;
        }

        bool WasUndone(FileInfo fi) =>
            Hist.All.Any(m => m.State == MoveState.Undone && Paths.Same(m.RestoredTo ?? m.From, fi.FullName) && PutBackHere(m, fi));

        // the file Undo put back, however much it was edited since: it keeps its creation time. A new file with its name has
        // its own. Older history lines know only the size and the creation time it had when it was sorted.
        static bool PutBackHere(MoveRecord m, FileInfo fi)
        {
            bool Near(DateTime born) => born != default(DateTime) && Math.Abs((fi.CreationTimeUtc - born).TotalSeconds) <= 2;
            return m.PutBack != default(DateTime) ? Near(m.PutBack) : m.Size == fi.Length || Near(m.Born);
        }

        MoveRecord DuplicateOf(FileInfo fi)
        {
            foreach (var m in Hist.All.Where(x => x.State == MoveState.Done && x.Size == fi.Length).Reverse())
                if (File.Exists(m.To) && !Paths.Same(m.To, fi.FullName) && SameAs(new FileInfo(m.To), fi)) return m;
            return null;
        }

        // two files compared once: reading both whole again at every look is a lot of disk for a big duplicate left alone
        readonly Dictionary<string, bool> compared = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool SameAs(FileInfo a, FileInfo b)
        {
            string key = a.FullName + "|" + a.Length + "|" + a.LastWriteTimeUtc.Ticks + "|" + b.FullName + "|" + b.Length + "|" + b.LastWriteTimeUtc.Ticks;
            lock (compared) if (compared.TryGetValue(key, out bool was)) return was;
            bool same = Mover.SameContent(a.FullName, b.FullName);
            lock (compared) { if (compared.Count > 2000) compared.Clear(); compared[key] = same; }
            return same;
        }

        // ------------------------------------------------------------ moving
        public MoveRecord Sort(string path, Decision d, string batch = "", string intoDir = null)   // intoDir: a folder he picked (Gallery "Move to another folder")
        {
            if (d == null || d.Verdict != Verdict.Move) return null;
            string dir = intoDir ?? d.Into ?? St.TargetDir(d.Kind, d.Custom);
            if (intoDir == null && d.Sub.Length > 0) dir = Path.Combine(dir, d.Sub);
            Directory.CreateDirectory(dir);                     // a type folder appears only when first needed
            bool isDir = Directory.Exists(path);
            long size = SizeOf(path);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                string dst = Mover.FreeName(dir, d.Name ?? Path.GetFileName(path.TrimEnd('\\')), isDir);
                var rec = Hist.Plan(batch, d.Kind, Paths.Full(path), dst, size, d.Why, d.Site, d.Custom);
                try
                {
                    if (!isDir && !Mover.SameVolume(path, dir))   // looked at before the copy, not found out after most of it
                    {
                        long free = FreeBytes(dir);
                        if (free >= 0 && size > free - (50L << 20)) throw new IOException("Not enough disk space: it needs " + Fmt.Bytes(size + (50L << 20)) + ", with 50 MB kept free, and " + Fmt.Bytes(free) + " is free.");
                    }
                    Mover.MoveExact(path, dst, Stop);
                    Hist.Done(rec.Id);
                    seen.TryRemove(Paths.Full(path), out _); seen.TryRemove("D|" + Paths.Full(path), out _);
                    if (d.Ask != null) Groups.Ask(dst, d.Ask);
                    if (d.Into != null) Groups.SeeHomes(x => GroupFolderProblem(x) == null);   // its folder may be new
                    return Hist.Get(rec.Id);
                }
                catch (Exception ex)
                {
                    bool taken = Paths.Exists(path) && Paths.Exists(dst);
                    string who = taken ? null : FileUsers.Who(path);
                    Hist.Failed(rec.Id, who != null ? "it's open in " + who : ex.Message);
                    if (!taken) { Log.Write("move failed: " + path + " -> " + dst + ": " + ex.Message); return Hist.Get(rec.Id); }
                    // something took that name in the meantime: try the next free one
                }
            }
            return null;
        }

        // one pass over the files the watcher has waiting: judge each, move the ones that are ready. Slow for big files, so it
        // runs on a background thread; keepGoing turns false when he pauses sorting or Refill is closing. A file not reached
        // comes back with no decision.
        public List<(string path, string stamp, Decision d, MoveRecord moved)> SortPass(IEnumerable<(string path, string stamp)> waiting, Func<bool> keepGoing)
        {
            var result = new List<(string, string, Decision, MoveRecord)>();
            foreach (var (path, stamp) in waiting)
            {
                Decision d = null; MoveRecord r = null;
                try
                {
                    if (keepGoing())
                    {
                        d = Evaluate(path, Mode.Auto);
                        if (d.Verdict == Verdict.Move) r = Sort(path, d);
                        else if (d.Verdict == Verdict.Leave && d.Ask != null) Groups.Ask(path, d.Ask);
                    }
                }
                catch (Exception ex) { Log.Crash(ex); }
                result.Add((path, stamp, d, r));
            }
            return result;
        }

        // "Sort this folder now": old files too, one batch so one Undo puts them all back
        public string SortFolderNow(string folder, out List<MoveRecord> moved, out int waiting, string batch = null)
        {
            batch = batch ?? "now-" + History.NewId();
            moved = new List<MoveRecord>(); waiting = 0;
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles().ToList())
            {
                try
                {
                    var d = Evaluate(f.FullName, Mode.SortNow);
                    if (d.Verdict == Verdict.Wait) waiting++;
                    if (d.Verdict == Verdict.Leave && d.Ask != null) Groups.Ask(f.FullName, d.Ask);
                    if (d.Verdict != Verdict.Move) continue;
                    var r = Sort(f.FullName, d, batch);
                    if (r != null && r.State == MoveState.Done) moved.Add(r);
                }
                catch (Exception ex) { Log.Write("sort now: " + ex.Message); }   // one bad file doesn't stop the rest
            }
            if (St.Types[Kind.Folders].On)
                foreach (var dir in new DirectoryInfo(folder).EnumerateDirectories().ToList())
                {
                    try
                    {
                        var d = Evaluate(dir.FullName, Mode.SortNow);
                        if (d.Verdict == Verdict.Wait) waiting++;
                        if (d.Verdict != Verdict.Move) continue;
                        var r = Sort(dir.FullName, d, batch);
                        if (r != null && r.State == MoveState.Done) moved.Add(r);
                    }
                    catch (Exception ex) { Log.Write("sort now: " + ex.Message); }
                }
            return batch;
        }

        // new files in a watched folder (top level only; folders and what's inside them are never touched)
        public IEnumerable<string> NewFiles(string folder)
        {
            var di = new DirectoryInfo(folder);
            if (!di.Exists) return Enumerable.Empty<string>();
            if (!Snap.Has(folder)) { Snap.Take(folder); return Enumerable.Empty<string>(); }   // first look: everything there now is old
            return di.EnumerateFiles().Where(f => !Snap.IsOld(f)).Select(f => f.FullName).ToList();
        }

        // ------------------------------------------------------------ undo
        // null = done, otherwise what went wrong (in plain words)
        // Is the thing at m.To still what this line of the history put there? Its name alone doesn't say: another file can have it by
        // now. An edited file has a new size and time but was made when it was, so a move of it can still be taken back; taking back a
        // copy bins it, so that one has to be untouched.
        internal static bool StillTheSame(MoveRecord m, bool untouched)
        {
            try
            {
                bool Near(DateTime a, DateTime b) => Math.Abs((a - b).TotalSeconds) <= 2;
                if (Directory.Exists(m.To))
                {
                    if (m.Born != default(DateTime) && !Near(Directory.GetCreationTimeUtc(m.To), m.Born)) return false;
                    // binning a folder takes everything in it: only when that is still exactly what landed there
                    return !untouched || m.Inside.Length > 0 && m.Inside == FileOps.Inside(m.To);
                }
                var f = new FileInfo(m.To);
                bool same = f.Length == m.Size && (m.Written == default(DateTime) || Near(f.LastWriteTimeUtc, m.Written));
                if (same || untouched) return same;
                return m.Born == default(DateTime) ? f.CreationTimeUtc <= m.When.AddMinutes(2) : Near(f.CreationTimeUtc, m.Born);
            }
            catch (Exception hid) { Log.Hidden(hid); return true; }   // can't be read: the move itself will say why
        }

        public string Undo(string id)
        {
            var m = Hist.Get(id);
            if (m == null) return "Not in the history";
            if (m.State == MoveState.Undone) return null;
            if (m.State != MoveState.Done) return "This move didn't happen";
            if (!Paths.Exists(m.To)) return Path.GetFileName(m.To) + " isn't in " + Path.GetFileName(Path.GetDirectoryName(m.To)) + " anymore";
            if (!StillTheSame(m, false)) return "Something else is called " + Path.GetFileName(m.To) + " now, so it was left alone";
            string home = Path.GetDirectoryName(m.From);
            // a rename that only changed capitals: "From" exists because it is the same file
            bool caseOnly = string.Equals(Paths.Full(m.From), Paths.Full(m.To), StringComparison.OrdinalIgnoreCase);
            string back = !caseOnly && Paths.Exists(m.From) ? Mover.FreeName(home, Path.GetFileName(m.From), Directory.Exists(m.To)) : m.From;
            Hist.PlanUndo(m.Id, back);
            try
            {
                Directory.CreateDirectory(home);
                if (caseOnly) CaseRename(m.To, back, Directory.Exists(m.To));
                else Mover.MoveExact(m.To, back, Stop);
                Hist.Undone(m.Id, back);
                return null;
            }
            catch (Exception ex)
            {
                string who = FileUsers.Who(m.To);
                string why = who != null ? "It's open in " + who + ". Close it and try again." : ex.Message;
                Hist.UndoFailed(m.Id, why);
                return why;
            }
        }

        public int UndoBatch(string batch, out List<string> errors)
        {
            errors = new List<string>();
            int n = 0;
            foreach (var m in Hist.All.Where(x => x.Batch == batch && x.State == MoveState.Done).Reverse().ToList())
            {
                string e = Undo(m.Id);
                if (e == null) n++; else errors.Add(e);
            }
            return n;
        }

        public int UndoToday(out List<string> errors)
        {
            errors = new List<string>();
            DateTime today = Now().ToLocalTime().Date;
            int n = 0;
            foreach (var m in Hist.All.Where(x => x.State == MoveState.Done && x.When.ToLocalTime().Date == today).Reverse().ToList())
            {
                string e = Undo(m.Id);
                if (e == null) n++; else errors.Add(e);
            }
            return n;
        }

        // ------------------------------------------------------------ fixing a wrong guess
        // "Move to…": a sorted file goes to another type folder. Recorded as its own move, so Undo puts it back.
        public MoveRecord MoveTo(MoveRecord m, Kind kind, string custom = null)
        {
            if (m == null || m.State != MoveState.Done || !File.Exists(m.To)) return null;
            var d = new Decision { Verdict = Verdict.Move, Kind = kind, Custom = custom, Why = "you moved it here", Site = m.Site };
            return Sort(m.To, d, m.Batch);
        }

        // ------------------------------------------------------------ rename
        // Why a new name can't be used, in plain words, or null when it's fine. Windows' rules, checked on every OS.
        static readonly char[] BadChars = "<>:\"/\\|?*".ToCharArray();
        static readonly string[] Reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
        public static string BadName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Type a name first.";
            if (name.Trim() == "." || name.Trim() == "..") return "That name is taken by Windows itself.";
            int bad = name.IndexOfAny(BadChars);
            if (bad >= 0) return "Names can't have " + name[bad] + " in them.";
            if (name.Any(c => c < 32)) return "Names can't have hidden control characters in them.";
            if (name.EndsWith(".") || name.EndsWith(" ")) return "Names can't end with a dot or a space.";
            string stem = name.Split('.')[0].Trim();
            if (Reserved.Any(r => string.Equals(r, stem, StringComparison.OrdinalIgnoreCase))) return stem.ToUpperInvariant() + " is a name Windows keeps for itself.";
            if (name.Length > 200) return "That name is too long.";
            return null;
        }

        // The name he typed, tidied: spaces trimmed, and the old ending kept when he left it off.
        // A file with no ending (HZOJvdqWAAENWyX from X) gets whatever ending he types; nothing is added.
        // 2.0.2: never calls Path.* on what he typed. On Windows those throw "Illegal characters in path" for a name like
        // a"b or a<b, which crashed the rename box; now the name comes back as typed and BadName explains what's wrong.
        public static string TidyName(string oldPath, string typed)
        {
            string n = (typed ?? "").Trim();
            string oldExt = Ending(oldPath);
            bool dir = false;
            try { dir = !string.IsNullOrEmpty(oldPath) && Directory.Exists(oldPath); } catch (Exception hid) { Log.Hidden(hid); }
            if (n.Length > 0 && oldExt.Length > 0 && !dir && Ending(n).Length == 0) n += oldExt;
            return n;
        }

        // ".pdf" from "C:\x\report.pdf" or "report.pdf", "" when there's none; safe for any characters
        static string Ending(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            int slash = path.LastIndexOfAny(new[] { '\\', '/', ':' });
            int dot = path.LastIndexOf('.');
            if (dot <= slash || dot == path.Length - 1) return "";
            return path.Substring(dot);
        }

        // Renames a file or folder in place and writes it in the history, so Undo puts the old name back and
        // Downloads, History and the thumbnails follow it. Returns the record, or the error in plain words.
        public MoveRecord Rename(string path, string typed, out string error, string site = null, string batch = null)
        {
            error = null;
            bool dir = Directory.Exists(path);
            if (string.IsNullOrEmpty(path) || (!dir && !File.Exists(path))) { error = "The file isn't there anymore."; return null; }
            string name = TidyName(path, typed);
            error = BadName(name);
            if (error != null) return null;
            string folder = Path.GetDirectoryName(path);
            string to = Path.Combine(folder, name);
            if (to == path) { error = "That's already its name."; return null; }
            bool caseOnly = string.Equals(to, path, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && (File.Exists(to) || Directory.Exists(to))) { error = "There's already something called " + name + " in that folder."; return null; }
            long size = 0;
            try { if (!dir) size = new FileInfo(path).Length; } catch (Exception hid) { Log.Hidden(hid); }
            var last = Hist.All.LastOrDefault(x => x.State == MoveState.Done && Paths.Same(x.To, path));
            Kind kind = last?.Kind ?? (dir ? Kind.Folders : Kind.Other);
            var r = Hist.Plan(batch ?? last?.Batch ?? "", kind, path, to, size, "you renamed it", site ?? last?.Site, last?.Custom);
            try
            {
                if (caseOnly) CaseRename(path, to, dir);
                else if (dir) Directory.Move(path, to);
                else File.Move(path, to);
                Hist.Done(r.Id);
                // "don't sort" and "sort to" follow the new name
                DlKeep.Rekey(path, to);
                DlSortTo.Rekey(path, to);
                return Hist.Get(r.Id);
            }
            catch (Exception ex)
            {
                Hist.Failed(r.Id, ex.Message);
                string who = FileUsers.Who(path);
                error = who != null ? "It's open in " + who + ". Close it and try again." : ex is UnauthorizedAccessException || ex is IOException ? "Windows wouldn't rename it. It may be open in another app." : ex.Message;
                return null;
            }
        }

        // a name that only differs in capitals, through a temp name (Windows sees both as the same name);
        // if the second step fails the first is put back, so the file never stays under the temp name
        internal static void CaseRename(string from, string to, bool dir)
        {
            string tmp = from + ".refill-rename";
            if (dir) Directory.Move(from, tmp); else File.Move(from, tmp);
            try { if (dir) Directory.Move(tmp, to); else File.Move(tmp, to); }
            catch
            {
                try { if (dir) Directory.Move(tmp, from); else File.Move(tmp, from); } catch (Exception hid) { Log.Hidden(hid); }
                throw;
            }
        }

        // he moved a sorted file himself (Explorer) from its type folder into another type folder
        public List<(MoveRecord rec, string now, Kind kind)> FindManualMoves(TimeSpan within)
        {
            var found = new List<(MoveRecord, string, Kind)>();
            if (string.IsNullOrWhiteSpace(St.FilesRoot)) return found;
            DateTime since = Now() - within;
            var done = Hist.All.Where(x => x.State == MoveState.Done).ToList();
            foreach (var m in done.Where(x => x.When > since && !File.Exists(x.To)))
            {
                // a later record already explains where it went (Move to…, or reported before)
                if (done.Any(x => x.When >= m.When && x.Id != m.Id && Paths.Same(x.From, m.To))) continue;
                foreach (var k in Kinds.All)
                {
                    if (k == m.Kind || !St.Types[k].On) continue;
                    string cand = Path.Combine(St.TargetDir(k), Path.GetFileName(m.To));
                    try
                    {
                        var fi = new FileInfo(cand);
                        if (fi.Exists && fi.Length == m.Size) { found.Add((m, cand, k)); break; }
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
                }
            }
            return found;
        }

        // the same, into a group's folder
        public List<(MoveRecord rec, string now, Group group)> FindGroupMoves(TimeSpan within)
        {
            var found = new List<(MoveRecord, string, Group)>();
            var groups = Groups.Load().List;
            if (groups.Count == 0) return found;
            DateTime since = Now() - within;
            var done = Hist.All.Where(x => x.State == MoveState.Done).ToList();
            foreach (var m in done.Where(x => x.When > since && !string.IsNullOrEmpty(x.To) && !File.Exists(x.To)))
            {
                if (done.Any(x => x.When >= m.When && x.Id != m.Id && Paths.Same(x.From, m.To))) continue;
                foreach (var g in groups)
                    try
                    {
                        if (Paths.Under(m.To, g.Folder)) continue;
                        var fi = new FileInfo(Path.Combine(g.Folder, Path.GetFileName(m.To)));
                        if (fi.Exists && fi.Length == m.Size) { found.Add((m, fi.FullName, g)); break; }
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
            }
            return found;
        }

        // write down his own move, so History shows it and Undo can put it back
        public MoveRecord RecordManual(MoveRecord m, string now, Kind kind, string custom = null)
        {
            var r = Hist.Plan(m.Batch, kind, m.To, now, m.Size, "you moved it here", m.Site, custom);
            Hist.Done(r.Id);
            return Hist.Get(r.Id);
        }

        // the "always do this" rule for a file: its website if known, else its name with the numbers made wild
        public static Rule SuggestRule(MoveRecord m, Kind kind, string custom = null)
        {
            if (!string.IsNullOrEmpty(m.Site)) return new Rule { BySite = true, Pattern = m.Site, Kind = kind, Custom = custom };
            return new Rule { BySite = false, Pattern = NamePattern(m.Name), Kind = kind, Custom = custom };
        }

        public static string NamePattern(string name)
        {
            string stem = Path.GetFileNameWithoutExtension(name) ?? "", ext = Path.GetExtension(name);
            string p = Regex.Replace(stem, @"\d+", "*");
            p = Regex.Replace(p, @"\*([ _.\-]*\*)+", "*");
            if (p.Trim('*', ' ', '_', '-', '.').Length < 2) p = stem;   // nothing but numbers: keep the name
            return p + ext;
        }

        // ------------------------------------------------------------ extras
        // installers older than N days in the given folders (nothing is removed here)
        public static List<FileInfo> OldInstallers(IEnumerable<string> folders, int days, DateTime nowUtc)
        {
            var list = new List<FileInfo>();
            foreach (var d in folders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (var f in new DirectoryInfo(d).EnumerateFiles())
                {
                    string e = f.Extension;
                    bool inst = Classifier.InstallerExt.Contains(e) || (e.Equals(".exe", StringComparison.OrdinalIgnoreCase) && ExeProbe.IsInstaller(f.FullName));
                    if (inst && nowUtc - f.LastWriteTimeUtc > TimeSpan.FromDays(days)) list.Add(f);
                }
            return list.OrderBy(f => f.LastWriteTimeUtc).ToList();
        }
    }
}
