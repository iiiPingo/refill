using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // ---------------------------------------------------------------- where Refill keeps its files
    static class Paths
    {
        // tests point this at a temp folder (or set REFILL_DATA for a trial run); the app uses %APPDATA%\Refill
        public static string DataDir = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("REFILL_DATA"))
            ? Environment.GetEnvironmentVariable("REFILL_DATA")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Refill");
        public static string SettingsFile => Path.Combine(DataDir, "settings.ini");
        public static string HistoryFile => Path.Combine(DataDir, "history.log");
        public static string SnapshotFile => Path.Combine(DataDir, "snapshot.txt");
        public static string CrashLog => Path.Combine(DataDir, "crash.log");

        public static string Downloads
        {
            get
            {
                try
                {
                    var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");   // FOLDERID_Downloads
                    if (Native.SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr p) == 0)
                    {
                        try { return System.Runtime.InteropServices.Marshal.PtrToStringUni(p); }
                        finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(p); }
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            }
        }

        // 1.1.0: a fresh install sorts into %USERPROFILE%\Refill (made on first start, his choice).
        // A trial run with REFILL_DATA keeps it inside that temp folder so nothing lands in the real profile.
        public static bool Trial => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("REFILL_DATA"));
        public static string FilesForTest;   // the tests must never reach the real profile
        public static string DefaultFilesRoot =>
            FilesForTest ?? (Trial
                ? Path.Combine(DataDir, "Refill")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Refill"));

        public static string Full(string p)
        {
            string r;
            try { r = Path.GetFullPath(p).TrimEnd('\\'); } catch { r = (p ?? "").TrimEnd('\\'); }
            return r.Length == 2 && r[1] == ':' ? r + "\\" : r;
        }

        public static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

        public static bool Same(string a, string b) => string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);

        // true when path is dir itself or inside it
        public static bool Under(string path, string dir)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(dir)) return false;
            string p = Full(path), d = Full(dir);
            if (p.Equals(d, StringComparison.OrdinalIgnoreCase)) return true;
            string prefix = d.EndsWith("\\") ? d : d + Path.DirectorySeparatorChar;
            return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
    }

    static class Log
    {
        static readonly object gate = new object();
        public static void Crash(Exception ex) { if (ex != null) Write(ex.ToString()); }

        // ---- errors the code carries on from. They go to errors.log, not crash.log (which is emptied when it's full), once
        // for each place and kind of error a run, so one that repeats every few seconds doesn't fill it.
        public static string ErrorLog => Path.Combine(Paths.DataDir, "errors.log");
        static readonly HashSet<string> noted = new HashSet<string>();
        static readonly Regex query = new Regex(@"(https?://[^\s?'""]+)\?[^\s'""]*");   // a link's ?part can hold a key: not written down

        public static void Hidden(Exception ex, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        {
            try
            {
                if (ex == null) return;
                string at = Path.GetFileName(file) + ":" + line, kind = ex.GetType().Name;
                lock (gate)
                {
                    if (noted.Count >= 500 || !noted.Add(at + " " + kind)) return;
                    Directory.CreateDirectory(Paths.DataDir);
                    var fi = new FileInfo(ErrorLog);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        string old = Path.Combine(Paths.DataDir, "errors.old.log");
                        File.Delete(old);
                        File.Move(ErrorLog, old);
                    }
                    string text = query.Replace((ex.Message ?? "").Replace("\r", " ").Replace("\n", " "), "$1?...");
                    File.AppendAllText(ErrorLog, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + typeof(Log).Assembly.GetName().Version.ToString(3)
                        + " " + at + " " + kind + ": " + text + "\r\n");
                }
            }
            catch { }   // nowhere left to say it
        }
        public static void Write(string text)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Paths.DataDir);
                    var fi = new FileInfo(Paths.CrashLog);
                    if (fi.Exists && fi.Length > 1024 * 1024) File.Delete(Paths.CrashLog);
                    File.AppendAllText(Paths.CrashLog, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + query.Replace(text ?? "", "$1?...") + "\r\n\r\n");
                }
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- the folder types
    enum Kind { Images, Logos, PFPs, Videos, Audio, Installers, Archives, Documents, Other, Folders, Custom }   // Other = files of a type Refill doesn't know; Folders = whole new folders   // Folders = whole new folders (e.g. just unzipped)   // Custom = one of his own types (CustomType)

    static class Kinds
    {
        public static readonly Kind[] All = ((Kind[])Enum.GetValues(typeof(Kind))).Where(k => k != Kind.Custom).ToArray();   // the built-in types

        public static string DefaultFolder(Kind k)
        {
            switch (k)
            {
                case Kind.Logos: return @"Images\Logos & Icons";   // inside Images (his choice, 0.8.0)
                case Kind.PFPs: return @"Images\PFPs";
                default: return k.ToString();
            }
        }

        // the type's name in the window ("Logos & Icons"), whatever its folder is called
        public static string Label(Kind k) => k == Kind.Logos ? "Logos & Icons" : k.ToString();

        // short name for popups: "Moved X to Logos"
        public static string Short(Kind k) => k.ToString();

        public static bool TryParse(string s, out Kind k) => Enum.TryParse(s, true, out k) && Enum.IsDefined(typeof(Kind), k);
    }

    class TypeSetting
    {
        public string Folder;      // a name inside the files folder, or a full path
        public bool On = true;
    }

    // his own types ("+ Type" on the Folders page): a name, file endings and a folder. They beat the built-in endings.
    class CustomType
    {
        public string Name = "", Folder = "";
        public List<string> Exts = new List<string>();   // ".osz", ".osk"
        public bool On = true;

        public bool Matches(string fileName) => On && Exts.Contains(Path.GetExtension(fileName) ?? "", StringComparer.OrdinalIgnoreCase);

        public static List<string> ParseExts(string text) =>
            (text ?? "").Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(e => "." + e.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant()).Where(e => e.Length > 1 && e.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                .Distinct().ToList();

        public string Pack() => Name.Replace("|", "") + "|" + string.Join(" ", Exts) + "|" + Folder.Replace("|", "") + "|" + (On ? "on" : "off");

        public static CustomType Unpack(string s)
        {
            var p = (s ?? "").Split('|');
            if (p.Length < 3 || p[0].Trim().Length == 0) return null;
            var c = new CustomType { Name = p[0].Trim(), Exts = ParseExts(p[1]), Folder = p[2].Trim().Length > 0 ? p[2].Trim() : p[0].Trim(), On = p.Length < 4 || p[3].Trim() != "off" };
            return c.Exts.Count == 0 ? null : c;
        }

        public bool IsOsu => string.Equals(Name, "osu!", StringComparison.OrdinalIgnoreCase);

        // the ones he asked for (offered by "+ Type")
        public static readonly CustomType[] Suggested =
        {
            new CustomType { Name = "osu!", Folder = "osu!", Exts = { ".osz", ".osk", ".osr" } },
            new CustomType { Name = "Fonts", Folder = "Fonts", Exts = { ".ttf", ".otf", ".woff", ".woff2" } },
            new CustomType { Name = "JSON backups", Folder = "Backups", Exts = { ".json" } },
        };
    }

    // "always do this": by source website or by name pattern
    class Rule
    {
        public bool BySite;        // false = name pattern
        public string Pattern;     // site: "nexusmods.com" (matches subdomains); name: wildcard like "*_emote*"
        public Kind Kind;
        public string Custom;      // Kind.Custom: his type's name

        public string Pack() => (BySite ? "site" : "name") + "|" + (Kind == Kind.Custom ? "Custom:" + Custom : Kinds.Short(Kind)) + "|" + Pattern;

        public static Rule Unpack(string s)
        {
            var p = (s ?? "").Split(new[] { '|' }, 3);
            if (p.Length < 3 || p[2].Trim().Length == 0) return null;
            string custom = null;
            if (p[1].StartsWith("Custom:") && p[1].Length > 7) { custom = p[1].Substring(7); }
            else if (!Kinds.TryParse(p[1], out _)) return null;
            if (p[0] != "site" && p[0] != "name") return null;
            Kinds.TryParse(p[1], out Kind k);
            return new Rule { BySite = p[0] == "site", Kind = custom != null ? Kind.Custom : k, Custom = custom, Pattern = p[2].Trim() };
        }

        public string Describe() => BySite ? "from " + Pattern : "named like " + Pattern;
    }

    // ---------------------------------------------------------------- settings.ini (plain, hand-editable)
    class Settings
    {
        public string FilesRoot = "";                // picked on first run
        public bool On = true;                       // the big switch
        public double WaitMinutes = 2;               // quiet time after a download finishes
        public DateTime PausedUntil = DateTime.MinValue;   // MaxValue = until resumed
        public bool WatchDownloads = true;
        public List<string> Watch = new List<string>();     // extra folders
        public List<string> NeverTouch = new List<string>();  // full paths or wildcard names
        public List<Rule> Rules = new List<Rule>();
        public List<SmartRule> SmartRules = new List<SmartRule>();   // srule= rules by size, age and type, with dated folders
        public HashSet<string> OrganiseIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // organise= linked folders with "Let Refill organise this" on
        public HashSet<string> HiddenPills = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // hidepill= Gallery pills behind the arrow (a type's key, or link:<id>)
        public string UniFolder = "";                // unifolder= where the course folders go
        public List<string> ClassSites = new List<string>();   // classsite= his school's own site, when its address doesn't say Blackboard, Moodle or Canvas
        public List<string> CourseHints = new List<string>();   // coursehint=<name pattern>|<course>: answers he gave the uni helper
        public List<string> CleanupPatterns = new List<string> { "animelist_*.xml*" };   // Clean up: old files named like these (his MyAnimeList exports)
        public Dictionary<Kind, TypeSetting> Types = Kinds.All.ToDictionary(k => k, k => new TypeSetting { Folder = Kinds.DefaultFolder(k) });
        public List<CustomType> Custom = new List<CustomType>();
        public bool StartWithWindows = true;
        public bool Popups = true;
        public ConvertOptions Cv = new ConvertOptions();   // cv*= the converter (Convert/ConvertSettings.cs)
        public bool Tray;   // 2.0.2: an icon by the clock (off unless turned on in Settings)
        public bool ClipCatch;   // clipcatch= offer copied download links (off unless turned on in Settings > Downloads)
        public List<LinkedFolder> Linked = new List<LinkedFolder>();   // linked= folders shown in the Gallery where they are (Settings > Gallery & Player, or + Folder on Folders)
        public bool DlHistory;   // dlhistory= every file that lands in Downloads, from any app, gets a Gallery card (off unless turned on)
        // popup=<kind>|<spot>|<seconds>: where each popup opens and how long it stays (0 = until closed). Kinds: PopStay.Kinds
        public Dictionary<string, PopStay> Pop = PopStay.Fresh();
        public bool PopSame;                         // popupsame= one spot and time for all of them
        public string PopScreen = "";                // popupscreen= the screen popups and the New download window open on (\\.\DISPLAY2); "" = Auto
        public bool DlFailed = true;                 // popupfailed= a popup when a download fails
        public string DlNotifyAs = "summary";        // dlnotifyas= each | summary, kept while the popup itself is off
        public int UndoSeconds { get => Pop["move"].Seconds; set => Pop["move"].Seconds = PopStay.Clamp(value); }   // undosec= is the older line for it (1 to 5)
        public string Accent = "";
        public string Theme = "dark";                // theme=dark | oled (Settings > Theme); an old "light" reads as dark
        public string Window = "";                   // x,y,w,h (negative w = maximized)
        public string SetupLeft = "";                // setupleft= what was skipped in Setup and is still offered in Manage > Setup (sorting|downloads|popups|more|look|extension)
        public bool NavManage;                       // navmanage= the side menu's Manage group left open
        public bool NavFold;                         // navfold= the left menu folded down to its icons
        public string SettingsSection = "general";  // settingssection= the Settings section that was open last (2.2.0)
        public bool Smooth = true;                   // smooth= eased scrolling and short slides (off: everything jumps, nothing animates)
        public bool ExtPlayer = true;                // extplayer= a click on a video or song in the Gallery opens it in the Windows default player (off: Refill's quick player)
        public int Zoom = 100;                       // window zoom in percent (Settings > Zoom, Ctrl + wheel)

        // Downloads (1.4.0)
        public string DlFolder = "";                 // dlfolder= where downloads land ("" = the Downloads folder, so finished files get sorted)
        public int DlAtOnce = 3;                     // dlatonce= downloads running at the same time (1-10)
        public int DlConnections = 8;                // dlconnections= connections per download (1-16)
        public int DlLimitKB = 0;                    // dllimit= overall speed limit in KB/s (0 = none)
        public string DlNotifyMode = "summary";      // dlnotifymode= each | summary | off: one popup per file, one for a batch that finished together, or none
        public bool DlNotify                         // dlnotify= the old switch: a popup when a download finishes or fails (on = Each file or One summary)
        {
            get => DlNotifyMode != "off";
            set { if (!value) DlNotifyMode = "off"; else if (DlNotifyMode == "off") DlNotifyMode = DlNotifyAs; }
        }
        public string VideoQuality = "best";         // videoquality= ask | best | 1080 | 720 | 480 | mp3: what a video link is downloaded as
        public string VideoLinks = "refill";         // videolinks= refill | pour: who downloads a link to a video page
        public bool DlSeed = false;                  // dlseed= keep sharing a torrent for an hour after it finishes
        public string DlTorrents = "refill";         // dltorrents= who gets torrents and magnets: refill (debrid if set up, else aria2) | qbittorrent (when installed)
        public bool DlPick = true;                   // dlpick= a torrent with several files waits for you to pick which ones
        public string DlUnzipMode = "ask";           // dlunzipmode= ask (the small download window asks with a switch) | always | never
        public bool DlUnzip { get => DlUnzipMode == "always"; set => DlUnzipMode = value ? "always" : "never"; }   // dlunzip= the old on/off, still written for older versions
        public static string UnzipModeOf(string v) => v == "always" || v == "never" ? v : "ask";
        public bool DlQuick = true;                  // dlquick= the Quick Download window for browser hand-offs and pasted links
        public string DlQuickFolder = "";            // dlquickfolder= the Quick Download window's "Remember this folder": it starts there ("" = off)
        // ---- liquid glass (Settings > Appearance)
        public bool Glass = true;                    // glass= the liquid glass look (Dark and OLED themes)
        public int GlassClarity = 62;                // glassclarity= 0 milky .. 100 clear
        public bool GlassReduce;                     // glassreduce= frosted panes, easier to read over a busy page
        public bool GlassAccent;                     // glassaccent= the accent colour on the controls instead of off-white
        public string GlassLight = "soft";            // glasslight= what follows the mouse: soft (a white light) | accent (the light in the accent colour) | lens (a clear lens)
        public bool GlassLens { get => GlassLight == "lens"; set { if (value) GlassLight = "lens"; else if (GlassLight == "lens") GlassLight = "soft"; } }   // glasslens= the old switch, still written for older versions
        public bool GlassCalm;                       // glasscalm= things slide without bouncing
        public void ToGlass() { GlassUi.Want = Glass; GlassUi.Clarity = GlassClarity / 100f; GlassUi.Reduce = GlassReduce; GlassUi.KeepAccent = GlassAccent; GlassUi.ClearLens = GlassLens; GlassUi.AccentLight = GlassLight == "accent"; GlassUi.Calm = GlassCalm; }
        public string Views = "";                    // views= each list page's view: downloads:tiles|history:list (Details when missing)
        public bool DlQuickPin = false;              // dlpin= the Quick Download window is pinned: stays open after Download and on top
        public string DlQuickCorner { get => Pop["window"].Spot; set => Pop["window"].Spot = value; }   // dlquickcorner= where the Quick Download window opens (QuickDl.Corners)
        public string MainScreenAt = "";             // mainscreen= x,y the middle of Refill's window when last seen: the Quick Download window opens on that screen
        public string MainScreenName = "";           // mainscreenname= that screen's name (\\.\DISPLAY2): the same in every process, whatever each one's scaling (the point isn't)
        // ---- smart features (anything that changes files or slows downloads starts off)
        public bool FixEndings;                      // fixendings= a file with no ending gets the one its bytes say, then sorts
        public bool DlDupGuard = true;               // dldupguard= before a download starts: "Already in Documents" when the same file is sorted
        public int DlTempDays = 7;                   // dltempdays= Temp downloads show up in Clean up after this many days
        public bool TellNewVersion = true;          // newversion= a popup when a newer Refill is on GitHub
        public string NewsSeen = "";                // newsseen= the last What's new that was shown (WhatsNew.cs)
        public bool WeeklyTidy;                      // weeklytidy= once a week, a popup naming the caches and temp files that could go
        public bool DlUnzipRecycle;                  // dlunziprecycle= after unpacking, the archive goes to the Recycle Bin (Undo brings it back)
        public bool ArchiveFree;                     // archivefree= no room for both: offer to free the archive while it unpacks (asked every time)
        public bool ArchiveClose = true;             // archiveclose= the unpacking and compressing window closes a moment after it is done
        public bool ArchiveExtracts;                 // archiveopen= double-clicking an archive: extract (right away), else show what's inside
        public bool DlGameThrottle;                  // dlgame= slow downloads while a game or app is full screen
        public int DlGameKB = 512;                   // dlgamekb= the speed cap then, KB/s
        public string DlTorrentSort = "folder";      // dltorrentsort= folder (a pack moves as one folder by its main type) | leave
        // ---- power-ups
        public bool DlCleanNames;                    // dlcleannames= tidy names (%20, "download (3)"); never programs
        public bool DlCleanDate, DlCleanSite;        // dlcleandate= / dlcleansite= add the date / the site in front
        public int DlMinFreeMB = 0;                  // dlminfree= pause downloads when the drive has less than this free (0 = off, the default: opt-in like every automatic step)
        public List<string> DlSkipSites = new List<string>();   // dlskip= sites the browser keeps (the extension doesn't hand them over)
        public int DlChromeUnderMB;                  // dlchromeunder= the browser keeps files smaller than this (0 = off)
        public string DlRecent = "";                 // dlrecent= the Quick Download window's recent folders, "|" between them
        public string Debrid = "";                   // debrid= "" | torbox | realdebrid
        public string DebridKey = "";                // debridkey= his API key (saved encrypted for his Windows account, never logged)
        public bool DlHosters = true;                // dlhosters= send file-hoster links (Mega, 1fichier...) through the debrid service
        public bool DlDebridTorrents = true;         // dldebridtorrents= send magnets and torrent files through the debrid service
        public int DebridMaxGB = 200;                // debridmaxgb= bigger than this goes straight to aria2 instead of TorBox / Real-Debrid (0 = no limit)
        public int DebridGiveUpMin = 10;             // debridgiveup= minutes without progress at the service before Refill stops waiting for it
        public string DebridFallback = "self";       // debridfallback= self (Refill downloads it itself when the service can't) | error (show the error)
        public bool DlBrowser = true;                // dlbrowser= take downloads from Refill's browser extension
        public int DlPort = 17345;                   // dlport= the browser extension / phone hand-off port on 127.0.0.1
        public string DlToken = "";                  // dltoken= the pairing code the browser extension sends

        public string DownloadDir => string.IsNullOrWhiteSpace(DlFolder) ? Paths.Downloads : DlFolder.Trim();
        // before Setup there is no files folder for it to be in
        public string GalleryDir { get { string d = TargetDir(Kind.Images); return Path.Combine(Path.IsPathRooted(d) ? d : DownloadDir, "Galleries"); } }
        public long DebridMaxBytes => DebridMaxGB <= 0 ? 0 : DebridMaxGB * 1073741824L;
        public bool HasDebrid => (Debrid == "torbox" || Debrid == "realdebrid") && DebridKey.Trim().Length > 0;

        // the API key on disk: DPAPI (this Windows account only). If that ever fails it isn't written at all, and has to be typed again
        internal static string Protect(string v)
        {
            if (string.IsNullOrEmpty(v)) return "";
            try { return "dpapi:" + Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(v), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
            catch (Exception ex) { Log.Write("couldn't lock a key for this Windows account, so it wasn't saved: " + ex.GetType().Name); return ""; }
        }
        string sealedKey = "";   // the debrid key as the file has it, when it couldn't be opened
        internal static string Unprotect(string v)
        {
            if (!v.StartsWith("dpapi:")) return v;
            try { return Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(v.Substring(6)), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }

        public static string NewToken()
        {
            var b = new byte[12];
            using (var r = System.Security.Cryptography.RandomNumberGenerator.Create()) r.GetBytes(b);
            return string.Concat(b.Select(x => x.ToString("x2")));
        }

        public static readonly int[] ZoomSteps = { 80, 90, 100, 110, 115, 125, 130, 150, 175, 200 };
        // Settings > Text size: Small, Normal, Bigger, Biggest (the zoom each one is)
        public static readonly int[] TextSizes = { 100, 115, 130, 150 };
        // a zoom saved before Text size had names: nobody's text shrinks or jumps, and the old 100% (too small) becomes Normal
        public static int FromOldZoom(int z) => z < 100 ? 100 : z <= 110 ? 115 : z == 125 ? 130 : z;
        public static int ClampZoom(int z) => Math.Max(ZoomSteps[0], Math.Min(ZoomSteps[ZoomSteps.Length - 1], z));

        public bool Paused(DateTime now) => PausedUntil > now;

        public IEnumerable<string> WatchedFolders()
        {
            var list = new List<string>();
            if (WatchDownloads) list.Add(Paths.Downloads);
            foreach (var w in Watch) if (!list.Any(x => Paths.Same(x, w))) list.Add(w);
            return list;
        }

        public string TargetDir(Kind k)
        {
            var t = Types[k];
            string f = string.IsNullOrWhiteSpace(t.Folder) ? Kinds.DefaultFolder(k) : t.Folder.Trim();
            return Path.IsPathRooted(f) ? f : Path.Combine(FilesRoot, f);
        }

        public CustomType FindCustom(string name) => Custom.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

        // what the window calls a type: its label while the folder has its usual name, else the folder's own name
        public string Name(Kind k) => k == Kind.Custom ? "" : Types[k].Folder == Kinds.DefaultFolder(k) ? Kinds.Label(k) : Path.GetFileName(Types[k].Folder.TrimEnd('\\'));

        public string CustomDir(CustomType c)
        {
            string f = string.IsNullOrWhiteSpace(c.Folder) ? c.Name : c.Folder.Trim();
            return Path.IsPathRooted(f) ? f : Path.Combine(FilesRoot, f);
        }

        // a built-in type's folder, or one of his own types (name given)
        public string TargetDir(Kind k, string custom)
        {
            if (k != Kind.Custom) return TargetDir(k);
            var c = FindCustom(custom);
            return c != null ? CustomDir(c) : Path.Combine(FilesRoot, custom ?? "Other");
        }

        // the folder name shown for a type ("Logos & Icons", "osu!")
        public string FolderName(Kind k, string custom) => k == Kind.Custom ? (FindCustom(custom)?.Folder ?? custom ?? "") : Name(k);

        // every type folder, built-in and his own
        public List<string> AllTypeDirs()
        {
            var list = Kinds.All.Select(TargetDir).ToList();
            list.AddRange(Custom.Select(CustomDir));
            return list;
        }

        static string D(DateTime d) => d == DateTime.MaxValue ? "resume" : d == DateTime.MinValue ? "" : d.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

        // the window, the watcher, the Quick Download window and the command line all write settings.ini: one at a time
        const string MutexName = "Local\\Refill.Settings.v1";

        // what a settings.ini has to look like: a half-written one (empty, or zeros after a power cut) has no "name=" line
        static bool Good(string text) => text != null && text.IndexOf('\0') < 0
            && text.Split('\n').Any(l => { string t = l.Trim(); return t.Length > 0 && t[0] != '#' && t[0] != ';' && t.IndexOf('=') > 0; });

        // the file's text ("" or junk replaced by the last good copy); null when there's nothing to read
        static string ReadGood(string file)
        {
            string text = DataFile.ReadText(file), bak = file + ".bak";
            if (Good(text))
            {
                // the first good read after an update makes the copy, so there's one before the first change
                if (!File.Exists(bak)) try { DataFile.Write(bak, text); } catch (Exception ex) { Log.Write("settings backup: " + ex.Message); }
                return text;
            }
            // no file and no copy is a fresh start. With a copy, look again under the lock: a save in another process leaves no
            // file for an instant while it swaps the new one in.
            if (text == null && !File.Exists(bak)) return null;
            try
            {
                return DataFile.Locked(MutexName, 10000, () =>
                {
                    string now = DataFile.ReadText(file);
                    if (Good(now)) return now;   // another Refill process saved, or put it right, first
                    // deleted to start over, unless a save broke half way through
                    if (now == null && !File.Exists(file + ".tmp")) return null;
                    string old = DataFile.ReadText(bak);
                    if (!string.IsNullOrEmpty(now)) KeepDamaged(file);
                    if (Good(old))
                    {
                        // a read-only file can't be put right, but its settings still count
                        try { DataFile.Write(file, old); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Log.Hidden(ex); return old; }
                        Log.Write("settings.ini was damaged: restored the last good copy");
                        Notices.Add("Your settings file was damaged", "Refill put back the last good copy. Check your latest change.");
                        return old;
                    }
                    if (now != null) File.Delete(file);   // nothing to restore: say it once, then start fresh
                    Log.Write("settings.ini was damaged and there is no good copy: starting fresh");
                    Notices.Add("Your settings file was damaged", "There was no good copy, so Refill started fresh. The old file is settings.ini.damaged.");
                    return null;
                });
            }
            catch (Exception ex) { Log.Write("settings restore: " + ex.Message); return text; }
        }

        static void KeepDamaged(string file)
        {
            string keep = file + ".damaged";
            try
            {
                if (File.Exists(keep)) File.SetAttributes(keep, FileAttributes.Normal);   // the mark a read-only one left would stop every later repair
                File.Copy(file, keep, true); File.SetAttributes(keep, FileAttributes.Normal);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // read, change, write, with no other Refill process in between. change returns false to leave the file alone.
        public static Settings Change(Func<Settings, bool> change, string file = null) =>
            DataFile.Locked(MutexName, 10000, () =>
            {
                var s = Load(file);
                if (change(s)) s.Save(file);
                return s;
            });

        public static Settings Load(string file = null)
        {
            var s = new Settings();
            file = file ?? Paths.SettingsFile;
            string text = ReadGood(file);
            if (text == null) { s.Zoom = TextSizes[1]; s.asRead = s.Text(false); return s; }   // a fresh install starts at Normal (asRead: a copy held for minutes, like Setup's, keeps what others save meanwhile)
            bool sawCleanup = false, sawUnzipMode = false, sawTextSize = false, sawLight = false, sawFour = false;
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim();
                try
                {
                    switch (k)
                    {
                        case "files": s.FilesRoot = v; break;
                        case "on": s.On = v != "0"; break;
                        case "wait": if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) && w >= 0 && w <= 1440) s.WaitMinutes = w; break;
                        case "paused":
                            if (v == "resume") s.PausedUntil = DateTime.MaxValue;
                            else if (DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime p)) s.PausedUntil = p.ToUniversalTime();
                            break;
                        case "watchdownloads": s.WatchDownloads = v != "0"; break;
                        case "watch": if (v.Length > 0) s.Watch.Add(v); break;
                        case "never": if (v.Length > 0) s.NeverTouch.Add(v); break;
                        case "cleanup": if (!sawCleanup) { s.CleanupPatterns.Clear(); sawCleanup = true; } if (v.Length > 0) s.CleanupPatterns.Add(v); break;
                        case "rule": { var r = Rule.Unpack(v); if (r != null) s.Rules.Add(r); } break;
                        case "srule": { var r = SmartRule.Unpack(v); if (r != null) s.SmartRules.Add(r); } break;
                        case "hidepill": if (v.Length > 0 && v != "all") s.HiddenPills.Add(v); break;
                        case "organise": if (v.Length > 0) s.OrganiseIds.Add(v); break;
                        case "unifolder": s.UniFolder = v; break;
                        case "classsite": if (v.Trim().Length > 0) s.ClassSites.Add(v.Trim().ToLowerInvariant()); break;
                        case "coursehint": if (v.IndexOf('|') > 0) s.CourseHints.Add(v); break;
                        case "custom": { var c = CustomType.Unpack(v); if (c != null && s.FindCustom(c.Name) == null) s.Custom.Add(c); } break;
                        case "startwithwindows": s.StartWithWindows = v != "0"; break;
                        case "popups": s.Popups = v != "0"; break;
                        case "tray": s.Tray = v == "1"; break;
                        case "clipcatch": s.ClipCatch = v == "1"; break;
                        case "dlhistory": s.DlHistory = v == "1"; break;
                        case "linked": { var lf = LinkedFolder.Unpack(v); if (lf != null && !s.Linked.Any(x => x.Id == lf.Id || Paths.Same(x.Path, lf.Path))) s.Linked.Add(lf); } break;
                        case "linkedin": { int bar = v.IndexOf('|'); var lf = bar > 0 ? s.Linked.FirstOrDefault(x => x.Id == v.Substring(0, bar)) : null; if (lf != null && v.Substring(bar + 1) != lf.Id) lf.In = v.Substring(bar + 1); } break;
                        case "undosec": if (int.TryParse(v, out int us)) s.UndoSeconds = Math.Max(1, Math.Min(5, us)); break;
                        case "accent": s.Accent = v; break;
                        case "theme": s.Theme = Refill.Theme.ModeName(Refill.Theme.ParseMode(v)); break;
                        case "window": s.Window = v; break;
                        case "glass": s.Glass = v != "0"; break;
                        case "glassclarity": if (int.TryParse(v, out int gc)) s.GlassClarity = Math.Max(0, Math.Min(100, gc)); break;
                        case "glassreduce": s.GlassReduce = v == "1"; break;
                        case "glassaccent": s.GlassAccent = v == "1"; break;
                        case "glasslens": if (!sawLight) s.GlassLens = v == "1"; break;
                        case "glasslight": if (v == "soft" || v == "accent" || v == "lens") { s.GlassLight = v; sawLight = true; } break;
                        case "glasscalm": s.GlassCalm = v == "1"; break;
                        case "dlfolder": s.DlFolder = v; break;
                        case "dlatonce": if (int.TryParse(v, out int at)) s.DlAtOnce = Math.Max(1, Math.Min(10, at)); break;
                        case "dlconnections": if (int.TryParse(v, out int cn)) s.DlConnections = Math.Max(1, Math.Min(16, cn)); break;
                        case "dllimit": if (int.TryParse(v, out int lim)) s.DlLimitKB = Math.Max(0, lim); break;
                        case "dlnotify": s.DlNotify = v != "0"; s.DlFailed = v != "0"; break;   // an older file: the old switch off means Off
                        case "dlnotifymode": { string m = v.ToLowerInvariant(); if (m == "each" || m == "summary" || m == "off") s.DlNotifyMode = m; if (m == "each" || m == "summary") s.DlNotifyAs = m; break; }
                        case "dlnotifyas": if (v == "each" || v == "summary") s.DlNotifyAs = v; break;
                        case "popup": PopStay.Read(s.Pop, v); break;
                        case "popfour": sawFour = true; break;
                        case "popupfailed": s.DlFailed = v != "0"; break;
                        case "popupsame": s.PopSame = v == "1"; break;
                        case "popupscreen": s.PopScreen = QuickDl.CleanScreenName(v); break;
                        case "videoquality": s.VideoQuality = v.ToLowerInvariant() == "ask" ? "ask" : VideoQ.Norm(v.ToLowerInvariant()); break;
                        case "videolinks": s.VideoLinks = v.ToLowerInvariant() == "pour" ? "pour" : "refill"; break;
                        case "dlseed": s.DlSeed = v == "1"; break;
                        case "dlpick": s.DlPick = v != "0"; break;
                        case "dltorrents": s.DlTorrents = v == "qbittorrent" ? v : "refill"; break;
                        case "dlunzip": if (!sawUnzipMode && v == "1") s.DlUnzipMode = "always"; break;   // an old settings.ini: on stays on, off now asks
                        case "dlunzipmode": s.DlUnzipMode = UnzipModeOf(v); sawUnzipMode = true; break;
                        case "dlquick": s.DlQuick = v != "0"; break;
                        case "dlrecent": s.DlRecent = v; break;
                        case "debrid": s.Debrid = v == "torbox" || v == "realdebrid" ? v : ""; break;
                        case "debridkey": s.DebridKey = Unprotect(v); if (s.DebridKey.Length == 0) s.sealedKey = v; break;
                        case "dlhosters": s.DlHosters = v != "0"; break;
                        case "dldebridtorrents": s.DlDebridTorrents = v != "0"; break;
                        case "debridmaxgb": if (int.TryParse(v, out int dmg)) s.DebridMaxGB = Math.Max(0, Math.Min(100000, dmg)); break;
                        case "debridgiveup": if (int.TryParse(v, out int dgu)) s.DebridGiveUpMin = Math.Max(1, Math.Min(240, dgu)); break;
                        case "debridfallback": s.DebridFallback = v.ToLowerInvariant() == "error" ? "error" : "self"; break;
                        case "dlbrowser": s.DlBrowser = v != "0"; break;
                        case "dlquickfolder": s.DlQuickFolder = v; break;
                        case "views": s.Views = ListViews.Tidy(v); break;
                        case "dlpin": s.DlQuickPin = v == "1"; break;   // the old dlquickpin= (on top only, on by default) is left behind
                        case "dlquickcorner": s.DlQuickCorner = QuickDl.Corners.Contains(v) ? v : "bottom-right"; break;
                        case "mainscreen": s.MainScreenAt = QuickDl.ParsePos(v) is System.Drawing.Point mp ? QuickDl.FormatPos(mp) : ""; break;
                        case "mainscreenname": s.MainScreenName = QuickDl.CleanScreenName(v); break;
                        case "fixendings": s.FixEndings = v == "1"; break;
                        case "dldupguard": s.DlDupGuard = v != "0"; break;
                        case "dltempdays": if (int.TryParse(v, out int td)) s.DlTempDays = Math.Max(1, Math.Min(365, td)); break;
                        case "dlunziprecycle": s.DlUnzipRecycle = v == "1"; break;
                        case "archivefree": s.ArchiveFree = v == "1"; break;
                        case "archiveclose": s.ArchiveClose = v != "0"; break;
                        case "archiveopen": s.ArchiveExtracts = v == "extract"; break;
                        case "newversion": s.TellNewVersion = v == "1"; break;
                        case "newsseen": s.NewsSeen = v; break;
                        case "weeklytidy": s.WeeklyTidy = v == "1"; break;
                        case "dlgame": s.DlGameThrottle = v == "1"; break;
                        case "dlgamekb": if (int.TryParse(v, out int gk)) s.DlGameKB = Math.Max(16, Math.Min(1000000, gk)); break;
                        case "dltorrentsort": s.DlTorrentSort = v == "leave" ? "leave" : "folder"; break;
                        case "dlcleannames": s.DlCleanNames = v == "1"; break;
                        case "dlcleandate": s.DlCleanDate = v == "1"; break;
                        case "dlcleansite": s.DlCleanSite = v == "1"; break;
                        case "dlminfree": if (int.TryParse(v, out int mf)) s.DlMinFreeMB = Math.Max(0, Math.Min(1000000, mf)); break;
                        case "dlskip": foreach (var x in v.Split('|')) { string h = x.Trim().ToLowerInvariant(); if (h.Length > 0 && !s.DlSkipSites.Contains(h)) s.DlSkipSites.Add(h); } break;
                        case "dlchromeunder": if (int.TryParse(v, out int cu)) s.DlChromeUnderMB = Math.Max(0, Math.Min(100000, cu)); break;
                        case "dlport": if (int.TryParse(v, out int port) && port > 1024 && port < 65536) s.DlPort = port; break;
                        case "dltoken": s.DlToken = v; break;
                        case "navfold": s.NavFold = v == "1"; break;
                        case "navmanage": s.NavManage = v == "1"; break;
                        case "setupleft": s.SetupLeft = string.Join("|", v.Split('|').Select(x => x.Trim()).Where(x => x == SetupRun.Extension || SetupRun.Keys.Contains(x)).Distinct()); break;
                        case "settingssection": if (v.Length > 0 && v.Length < 24) s.SettingsSection = v; break;
                        case "smooth": s.Smooth = v != "0"; break;
                        case "extplayer": s.ExtPlayer = v != "0"; break;
                        case "textsize": sawTextSize = true; break;
                        case "zoom": if (int.TryParse(v.TrimEnd('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out int z)) s.Zoom = ClampZoom(z); break;
                        default:
                            // type.Logos=Logos & Icons|on
                            if (k.StartsWith("type.") && Kinds.TryParse(k.Substring(5), out Kind kind))
                            {
                                int bar = v.LastIndexOf('|');
                                string folder = bar >= 0 ? v.Substring(0, bar) : v;
                                string flag = bar >= 0 ? v.Substring(bar + 1) : "on";
                                if (folder.Trim().Length > 0) s.Types[kind].Folder = folder.Trim();
                                s.Types[kind].On = flag.Trim() != "off";
                            }
                            else if (k.StartsWith("cv")) s.Cv.Read(k, v);
                            break;
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            if (!sawTextSize) s.Zoom = FromOldZoom(s.Zoom);
            if (!sawFour) PopStay.ToFour(s.Pop);   // once: the file says popfour= from the next save on
            s.asRead = s.Text(false);
            return s;
        }

        // what this copy looked like when it was read (or last saved): only what was changed since is written over the file
        string asRead;

        // The window, the watcher and the Quick Download window each hold their own copy. Each setting this one didn't change
        // keeps what the file says now, so an old copy never puts another one's change back.
        public void Save(string file = null)
        {
            file = file ?? Paths.SettingsFile;
            string mine = Text(false);
            DataFile.Locked(MutexName, 10000, () =>
            {
                string text = Text(true);
                if (asRead != null && File.Exists(file))
                {
                    var now = Load(file);
                    text = Merge(asRead, mine, now.asRead, text, now.Text(true));
                }
                // the file being replaced becomes settings.ini.bak, unless it's damaged: that would overwrite the good copy
                DataFile.Write(file, text, Good(DataFile.ReadText(file)) ? file + ".bak" : null);
                return true;
            });
            asRead = mine;
        }

        // becomes what the other copy is (Setup's, once it is saved). The object stays the same: the window's pages and engine hold it
        public void TakeFrom(Settings other)
        {
            foreach (var f in typeof(Settings).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)) f.SetValue(this, f.GetValue(other));
        }

        // "name=value" lines by name; a name can have many lines (watch=, rule=), and those count as one setting
        static List<(string key, string lines)> Groups(string text)
        {
            var order = new List<string>();
            var by = new Dictionary<string, StringBuilder>();
            foreach (var l in text.Split('\n').Select(x => x.TrimEnd('\r')).Where(x => x.Length > 0))
            {
                int eq = l.IndexOf('=');
                string k = eq > 0 ? l.Substring(0, eq) : "";
                if (!by.TryGetValue(k, out var sb)) { by[k] = sb = new StringBuilder(); order.Add(k); }
                sb.Append(l).Append("\r\n");
            }
            return order.Select(k => (k, by[k].ToString())).ToList();
        }

        // was: as this copy read it. mine / theirs: this copy and the file now, to compare. The last two: what is written
        internal static string Merge(string was, string mine, string theirs, string mineOut, string theirsOut)
        {
            Dictionary<string, string> D2(string t) => Groups(t).ToDictionary(x => x.key, x => x.lines);
            string Of(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v : "";
            var a = D2(was); var b = D2(mine); var outMine = D2(mineOut); var outTheirs = D2(theirsOut);
            var sb = new StringBuilder();
            foreach (var k in Groups(mineOut).Concat(Groups(theirsOut)).Select(x => x.key).Distinct())
                sb.Append(Of(a, k) == Of(b, k) ? Of(outTheirs, k) : Of(outMine, k));
            return sb.ToString();
        }

        // the whole file. locked: with the debrid key locked to this Windows account, as it is on disk
        string Text(bool locked)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Refill settings (safe to edit while Refill is closed)");
            sb.AppendLine("files=" + FilesRoot);
            sb.AppendLine("on=" + (On ? 1 : 0));
            sb.AppendLine("wait=" + WaitMinutes.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("paused=" + D(PausedUntil));
            sb.AppendLine("watchdownloads=" + (WatchDownloads ? 1 : 0));
            foreach (var w in Watch) sb.AppendLine("watch=" + w);
            foreach (var n in NeverTouch) sb.AppendLine("never=" + n);
            sb.AppendLine("cleanup=");   // marks the list as saved (an empty list stays empty)
            foreach (var c in CleanupPatterns) sb.AppendLine("cleanup=" + c);
            foreach (var r in Rules) sb.AppendLine("rule=" + r.Pack());
            foreach (var r in SmartRules) sb.AppendLine("srule=" + r.Pack());
            foreach (var k in HiddenPills) sb.AppendLine("hidepill=" + k);
            foreach (var id in OrganiseIds) sb.AppendLine("organise=" + id);
            sb.AppendLine("unifolder=" + UniFolder.Replace("\r", "").Replace("\n", ""));
            foreach (var c in ClassSites) sb.AppendLine("classsite=" + c);
            foreach (var h in CourseHints) sb.AppendLine("coursehint=" + h.Replace("\r", "").Replace("\n", ""));
            foreach (var c in Custom) sb.AppendLine("custom=" + c.Pack());
            foreach (var k in Kinds.All) sb.AppendLine("type." + Kinds.Short(k) + "=" + Types[k].Folder + "|" + (Types[k].On ? "on" : "off"));
            sb.AppendLine("startwithwindows=" + (StartWithWindows ? 1 : 0));
            sb.AppendLine("popups=" + (Popups ? 1 : 0));
            sb.AppendLine("tray=" + (Tray ? 1 : 0));
            sb.AppendLine("clipcatch=" + (ClipCatch ? 1 : 0));
            sb.AppendLine("dlhistory=" + (DlHistory ? 1 : 0));
            foreach (var lf in Linked) sb.AppendLine("linked=" + lf.Pack());
            foreach (var lf in Linked) if (lf.In.Length > 0) sb.AppendLine("linkedin=" + lf.Id + "|" + lf.In);   // shown together with that one
            sb.AppendLine("undosec=" + Math.Max(1, Math.Min(5, UndoSeconds == 0 ? 5 : UndoSeconds)));   // for an older Refill; popup= below has the real one
            sb.AppendLine("accent=" + Accent);
            sb.AppendLine("theme=" + Refill.Theme.ModeName(Refill.Theme.ParseMode(Theme)));
            sb.AppendLine("glass=" + (Glass ? 1 : 0));
            sb.AppendLine("glassclarity=" + GlassClarity);
            sb.AppendLine("glassreduce=" + (GlassReduce ? 1 : 0));
            sb.AppendLine("glassaccent=" + (GlassAccent ? 1 : 0));
            sb.AppendLine("glasslens=" + (GlassLens ? 1 : 0));
            sb.AppendLine("glasslight=" + GlassLight);
            sb.AppendLine("glasscalm=" + (GlassCalm ? 1 : 0));
            sb.AppendLine("window=" + Window);
            sb.AppendLine("navfold=" + (NavFold ? 1 : 0));
            sb.AppendLine("navmanage=" + (NavManage ? 1 : 0));
            sb.AppendLine("setupleft=" + SetupLeft);
            sb.AppendLine("settingssection=" + SettingsSection);
            sb.AppendLine("smooth=" + (Smooth ? 1 : 0));
            sb.AppendLine("extplayer=" + (ExtPlayer ? 1 : 0));
            sb.AppendLine("zoom=" + ClampZoom(Zoom).ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("textsize=2");
            sb.AppendLine("dlfolder=" + DlFolder);
            sb.AppendLine("dlatonce=" + DlAtOnce.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("dlconnections=" + DlConnections.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("dllimit=" + DlLimitKB.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("dlnotify=" + (DlNotifyMode != "off" ? 1 : 0));
            sb.AppendLine("dlnotifymode=" + DlNotifyMode);
            sb.AppendLine("dlnotifyas=" + (DlNotifyMode == "off" ? DlNotifyAs : DlNotifyMode));
            sb.AppendLine("popupfailed=" + (DlFailed ? 1 : 0));
            sb.AppendLine("popupsame=" + (PopSame ? 1 : 0));
            sb.AppendLine("popupscreen=" + QuickDl.CleanScreenName(PopScreen));
            sb.AppendLine("videolinks=" + VideoLinks);
            sb.AppendLine("videoquality=" + VideoQuality);
            sb.AppendLine("dlseed=" + (DlSeed ? 1 : 0));
            sb.AppendLine("dlpick=" + (DlPick ? 1 : 0));
            sb.AppendLine("dltorrents=" + DlTorrents);
            sb.AppendLine("dlunzipmode=" + DlUnzipMode);
            sb.AppendLine("dlunzip=" + (DlUnzip ? 1 : 0));
            sb.AppendLine("dlquick=" + (DlQuick ? 1 : 0));
            sb.AppendLine("dlrecent=" + (DlRecent ?? "").Replace("\r", "").Replace("\n", ""));
            sb.AppendLine("debrid=" + Debrid);
            // a key this Windows account can't open right now is kept as it is, not thrown away
            sb.AppendLine("debridkey=" + (DebridKey.Trim().Length == 0 ? sealedKey : locked ? Protect(DebridKey.Trim()) : DebridKey.Trim()));
            sb.AppendLine("dlhosters=" + (DlHosters ? 1 : 0));
            sb.AppendLine("dldebridtorrents=" + (DlDebridTorrents ? 1 : 0));
            sb.AppendLine("debridmaxgb=" + DebridMaxGB.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("debridgiveup=" + DebridGiveUpMin.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("debridfallback=" + DebridFallback);
            sb.AppendLine("dlbrowser=" + (DlBrowser ? 1 : 0));
            sb.AppendLine("dlquickfolder=" + DlQuickFolder);
            sb.AppendLine("views=" + (Views ?? "").Replace("\r", "").Replace("\n", ""));
            sb.AppendLine("dlpin=" + (DlQuickPin ? 1 : 0));
            foreach (var k in PopStay.Kinds) sb.AppendLine("popup=" + k + "|" + Pop[k].Spot + "|" + Pop[k].Seconds);
            sb.AppendLine("popfour=1");
            sb.AppendLine("dlquickcorner=" + (QuickDl.Corners.Contains(DlQuickCorner) ? DlQuickCorner : "bottom-right"));
            sb.AppendLine("mainscreen=" + (QuickDl.ParsePos(MainScreenAt) is System.Drawing.Point mp ? QuickDl.FormatPos(mp) : ""));
            sb.AppendLine("mainscreenname=" + QuickDl.CleanScreenName(MainScreenName));
            sb.AppendLine("fixendings=" + (FixEndings ? 1 : 0));
            sb.AppendLine("dldupguard=" + (DlDupGuard ? 1 : 0));
            sb.AppendLine("dltempdays=" + DlTempDays);
            sb.AppendLine("dlunziprecycle=" + (DlUnzipRecycle ? 1 : 0));
            sb.AppendLine("archivefree=" + (ArchiveFree ? 1 : 0));
            sb.AppendLine("archiveclose=" + (ArchiveClose ? 1 : 0));
            sb.AppendLine("archiveopen=" + (ArchiveExtracts ? "extract" : "list"));
            sb.AppendLine("newversion=" + (TellNewVersion ? 1 : 0));
            sb.AppendLine("newsseen=" + NewsSeen);
            sb.AppendLine("weeklytidy=" + (WeeklyTidy ? 1 : 0));
            sb.AppendLine("dlgame=" + (DlGameThrottle ? 1 : 0));
            sb.AppendLine("dlgamekb=" + DlGameKB);
            sb.AppendLine("dltorrentsort=" + DlTorrentSort);
            sb.AppendLine("dlcleannames=" + (DlCleanNames ? 1 : 0));
            sb.AppendLine("dlcleandate=" + (DlCleanDate ? 1 : 0));
            sb.AppendLine("dlcleansite=" + (DlCleanSite ? 1 : 0));
            sb.AppendLine("dlminfree=" + DlMinFreeMB);
            sb.AppendLine("dlskip=" + string.Join("|", DlSkipSites));
            sb.AppendLine("dlchromeunder=" + DlChromeUnderMB);
            sb.AppendLine("dlport=" + DlPort.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("dltoken=" + DlToken);
            Cv.Write(sb);
            return sb.ToString();
        }
    }
}
