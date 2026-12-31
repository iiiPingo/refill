using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Refill
{
    // One download in Refill's list. aria2 knows the live part (speed, bytes); this keeps what aria2 forgets:
    // where it came from, finished ones, and the jobs that come before aria2 (TorBox / Real-Debrid, gallery pages).
    class DlItem
    {
        public string Id = "", Gid = "";
        public string Kind = "file";       // file | video (yt-dlp, run by the watcher) | torrent (aria2 BitTorrent) | debrid (job: TorBox / Real-Debrid) | gallery (job: find a page's pictures)
        public string State = "waiting";   // job | waiting | active | paused | place (all there, not in its folder yet) | done | error
        public string Url = "", Name = "", Dir = "", Path = "", Error = "";
        public string Link = "";           // where a .torrent came from (a web link or a file on this PC) when Url is Refill's own copy
        public string Source = "";         // "" (pasted), Browser, TorBox, Real-Debrid, Gallery, Claude
        public string Referer = "", Cookie = "", Agent = "";
        public string Group = "";          // a gallery's or torrent's title: rows of one group sit together
        public string Parent = "";         // the job that made it
        public string Batch = "";          // links added together (several pasted at once, a playlist, a post with several videos): one popup when they have all ended
        public string Job = "", Remote = "", Lease = "";   // job step ("add", "wait", "find", "unrestrict"), the service's id, who works on it until when
        public int JobPct = -1, LimitKB;
        public int Priority;               // 1 High, 0 Normal, -1 Low (Priority.cs)
        public long Next;                  // "Start this one next": when he asked, so the newest goes first; 0 = not asked
        public bool Held, Capped;          // Low and paused in aria2 until the others are done; slowed for a High one just now
        public string Note = "";           // why Refill is downloading it itself ("TorBox couldn't get it, downloading it directly")
        public string StallKey = "";       // a debrid job: what the service last reported (progress), to notice when it stops moving
        public DateTime StallAt = DateTime.MinValue;   // ... and since when it has said the same
        public DateTime StartAt = DateTime.MinValue;   // "Start at…": paused until then
        public int Tries; public long TriedAt;   // automatic new tries after a passing failure, and how far it had got
        public long Size, Have;
        public DateTime Added = DateTime.UtcNow, Finished;
        public string Told = "";           // the state the watcher already showed a popup for
        public bool Torrent;               // a debrid job for a torrent / magnet (else a hoster link)
        public bool Pick;                  // a torrent waiting (paused) for you to pick which of its files to get
        public bool Hold;                  // it is written in the hidden folder until its folder is picked (Incoming.cs)
        public string Asker = "";          // the Refill process whose small window asks about it ("" = none: it finishes as To says)
        public string To = "";             // the pick: "auto", a folder, or "" while there is none
        public string As = "";             // the name he gave it while it was downloading
        public string PlaceTo = "";        // where the last move is putting it, so a crash in the middle is found
        public bool TidyName;              // no name came with the link: the site's own one is tidied as Settings says
        public bool NoSort;                // the Quick Download window's "Sort it when done" was off: the sorter leaves it where it lands
        public bool Temp;                  // temporary: Clean up suggests it after Settings' DlTempDays
        public bool NoPrograms;            // added by Claude: if what arrives is a program, it is blocked
        public string PickFiles = "";      // a torrent: the files he picked, as aria2 counts them ("1,3"); "" = all
        public string UnzipPick = "";      // the small window's answer: yes | no | "" (Settings decides)
        public string UnzipTo = "";        // unpacking gave one file, not a folder: where it went
        public string ConvertTo = "";      // "Download and convert to...": handed to ConvertHook when it finishes
        public string Look = "";           // an osu! render: how its video should look, as it was when asked for
        public string Quality = "";        // a video's choice: best | 1080 | 720 | 480 | mp3 ("" = not a video)
        public int Index;                  // a video from a post or playlist: its place in it (1-based), 0 = the link itself
        public long Eta = -1;              // seconds left, for a video the watcher is downloading
        public string Need = "";           // the engine pack a failed row is missing ("video", "media"): its row offers "Get the engine"
        public string Unzip = "";          // "" | wait (unpack it once it's done) | busy | done | the reason it couldn't
        public List<string> Extra = new List<string>();   // a gallery job's picture links (the browser extension sends them)
        // live only (not saved)
        public long Speed; public int Peers;

        public bool InAria => Gid.Length > 0 && (State == "waiting" || State == "active" || State == "paused");
        public bool Unfinished => State == "job" || State == "waiting" || State == "active" || State == "paused" || State == "place" || (State == "done" && (Unzip == "wait" || Unzip == "busy"));
        public double Fraction => Size > 0 ? Math.Min(1, Have / (double)Size) : -1;

        static string D(DateTime d) => d == DateTime.MinValue ? "" : d.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        static DateTime P(string s) => DateTime.TryParse(s ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : DateTime.MinValue;

        // the cookie as saved (a site sign-in, locked to this Windows account on disk): locked once, then the same locked text on every later save while it stays the same
        string sealedCookie, sealedFor;
        string SealedCookie()
        {
            if (string.IsNullOrEmpty(Cookie)) return "";
            if (sealedCookie == null || !string.Equals(sealedFor, Cookie, StringComparison.Ordinal)) { sealedCookie = Settings.Protect(Cookie); sealedFor = Cookie; }
            return sealedCookie;
        }

        public string Pack()
        {
            var o = new Dictionary<string, object>
            {
                ["id"] = Id, ["gid"] = Gid, ["kind"] = Kind, ["state"] = State, ["url"] = Url, ["name"] = Name, ["dir"] = Dir, ["path"] = Path,
                ["error"] = Error, ["source"] = Source, ["referer"] = Referer, ["cookie"] = SealedCookie(), ["agent"] = Agent, ["group"] = Group,
                ["parent"] = Parent, ["job"] = Job, ["remote"] = Remote, ["lease"] = Lease, ["jobpct"] = JobPct, ["limit"] = LimitKB,
                ["size"] = Size, ["have"] = Have, ["added"] = D(Added), ["finished"] = D(Finished), ["told"] = Told, ["torrent"] = Torrent,
            };
            if (Batch.Length > 0) o["batch"] = Batch;
            if (StartAt != DateTime.MinValue) o["startat"] = D(StartAt);
            if (Priority != 0) o["priority"] = Priority;
            if (Next != 0) o["next"] = Next;
            if (Held) o["held"] = true;
            if (Capped) o["capped"] = true;
            if (Tries > 0) { o["tries"] = Tries; o["triedat"] = TriedAt; }
            if (Note.Length > 0) o["note"] = Note;
            if (StallKey.Length > 0) o["stallkey"] = StallKey;
            if (StallAt != DateTime.MinValue) o["stallat"] = D(StallAt);
            if (Quality.Length > 0) o["quality"] = Quality;
            if (Index > 0) o["index"] = Index;
            if (Need.Length > 0) o["need"] = Need;
            if (Kind == "video" && State == "active") { o["speed"] = Speed; o["eta"] = Eta; }
            if (Pick) o["pick"] = true;
            if (PickFiles.Length > 0) o["pickfiles"] = PickFiles;
            if (NoSort) o["nosort"] = true;
            if (Hold) o["hold"] = true;
            if (Asker.Length > 0) o["asker"] = Asker;
            if (To.Length > 0) o["to"] = To;
            if (As.Length > 0) o["as"] = As;
            if (PlaceTo.Length > 0) o["placeto"] = PlaceTo;
            if (TidyName) o["tidyname"] = true;
            if (Temp) o["temp"] = true;
            if (NoPrograms) o["noprograms"] = true;
            if (Link.Length > 0) o["link"] = Link;
            if (Unzip.Length > 0) o["unzip"] = Unzip;
            if (UnzipPick.Length > 0) o["unzippick"] = UnzipPick;
            if (UnzipTo.Length > 0) o["unzipto"] = UnzipTo;
            if (ConvertTo.Length > 0) o["convertto"] = ConvertTo;
            if (Look.Length > 0) o["look"] = Look;
            if (Extra.Count > 0) o["extra"] = Extra;
            return JsonOut.Write(o);
        }

        public static DlItem Unpack(string line)
        {
            if (!(MiniJson.Parse(line) is Dictionary<string, object> o)) return null;
            string S(string k) => MiniJson.Str(o, k) ?? "";
            var it = new DlItem
            {
                Id = S("id"), Gid = S("gid"), Kind = S("kind"), State = S("state"), Url = S("url"), Name = S("name"), Dir = S("dir"), Path = S("path"),
                Error = S("error"), Source = S("source"), Referer = S("referer"), Cookie = Settings.Unprotect(S("cookie")), Agent = S("agent"), Group = S("group"),
                Parent = S("parent"), Job = S("job"), Remote = S("remote"), Lease = S("lease"), JobPct = (int)MiniJson.Num(o, "jobpct"),
                LimitKB = (int)MiniJson.Num(o, "limit"), Size = (long)MiniJson.Num(o, "size"), Have = (long)MiniJson.Num(o, "have"),
                Added = P(S("added")), Finished = P(S("finished")), Told = S("told"), Torrent = MiniJson.Bool(o, "torrent"),
                Pick = MiniJson.Bool(o, "pick"), NoSort = MiniJson.Bool(o, "nosort"), Temp = MiniJson.Bool(o, "temp"), NoPrograms = MiniJson.Bool(o, "noprograms"), Unzip = S("unzip"), UnzipPick = S("unzippick"), UnzipTo = S("unzipto"), ConvertTo = S("convertto"), Link = S("link"), Look = S("look"),
            };
            it.StartAt = P(S("startat")); it.Tries = (int)MiniJson.Num(o, "tries"); it.TriedAt = (long)MiniJson.Num(o, "triedat");
            it.Priority = Math.Max(-1, Math.Min(1, (int)MiniJson.Num(o, "priority"))); it.Next = (long)MiniJson.Num(o, "next");
            it.Held = MiniJson.Bool(o, "held"); it.Capped = MiniJson.Bool(o, "capped");
            it.Hold = MiniJson.Bool(o, "hold"); it.Asker = S("asker"); it.To = S("to"); it.As = S("as"); it.PlaceTo = S("placeto"); it.TidyName = MiniJson.Bool(o, "tidyname");
            it.Batch = S("batch"); it.Note = S("note"); it.StallKey = S("stallkey"); it.StallAt = P(S("stallat"));
            it.Quality = S("quality"); it.Index = (int)MiniJson.Num(o, "index"); it.Need = S("need"); it.PickFiles = S("pickfiles");
            if (o.ContainsKey("speed")) { it.Speed = (long)MiniJson.Num(o, "speed"); it.Eta = o.ContainsKey("eta") ? (long)MiniJson.Num(o, "eta") : -1; }
            var ex = MiniJson.Arr(o, "extra");
            if (ex != null) it.Extra = ex.OfType<string>().ToList();
            if (it.Id.Length == 0) return null;
            string raw = S("cookie");
            if (raw.StartsWith("dpapi:") && it.Cookie.Length > 0) { it.sealedCookie = raw; it.sealedFor = it.Cookie; }   // saved again as it was, not locked anew
            if (it.Kind.Length == 0) it.Kind = "file";
            if (it.State.Length == 0) it.State = "waiting";
            return it;
        }

        public DlItem Copy() { var c = (DlItem)MemberwiseClone(); c.Extra = new List<string>(Extra); return c; }

        public static string NewId() => DateTime.UtcNow.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N").Substring(0, 6);
    }

    // downloads.jsonl in the data folder, one item per line. The window, the watcher, the browser hand-off and the
    // Claude hook-up all use it, so every change goes through Update() under one named mutex.
    static class DlStore
    {
        public static string FilePath => Path.Combine(Paths.DataDir, "downloads.jsonl");
        const string MutexName = "Local\\Refill.Downloads.v1";

        public static List<DlItem> Load()
        {
            try { return Read(); }
            catch (Exception ex) { Log.Write("downloads list: " + ex.Message); return new List<DlItem>(); }
        }

        // the list, or null when it can't be read right now (an antivirus or a backup holding the file): "gone from the list" and
        // "couldn't look" are not the same, and half-done files are only thrown away for the first
        public static List<DlItem> LoadOrNull()
        {
            try { return Read(); }
            catch (Exception ex) { Log.Write("downloads list: " + ex.Message); return null; }
        }

        // reads the list; a missing file is an empty list, a file that can't be read throws (so Update never saves over it)
        static List<DlItem> Read()
        {
            string text = DataFile.ReadText(FilePath);
            var list = Parse(text, out int bad);
            if (Damaged(text, list.Count, bad)) return Restore();
            return list;
        }

        static List<DlItem> Parse(string text, out int bad)
        {
            var list = new List<DlItem>();
            bad = 0;
            if (text == null) return list;
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                var it = DlItem.Unpack(line);
                if (it == null) bad++;
                else if (!list.Any(x => x.Id == it.Id)) list.Add(it);
            }
            return list;
        }

        // an emptied list is saved as one line break, so a file of no bytes (or of zeros) beside a good copy is a broken write
        static bool Damaged(string text, int good, int bad)
        {
            if (text == null) return File.Exists(FilePath + ".bak");   // looked at again under the lock: a save may be swapping it
            if (text.Length == 0) return File.Exists(FilePath + ".bak");
            return bad > 0 || text.IndexOf('\0') >= 0;
        }

        // damaged lines: keep a copy of the file; nothing readable left: put back the last good list
        static List<DlItem> Restore() => DataFile.Locked(MutexName, 30000, () =>
        {
            string text = DataFile.ReadText(FilePath);
            var list = Parse(text, out int bad);
            if (!Damaged(text, list.Count, bad)) return list;   // another Refill process saved, or put it right, first
            if (text == null && !File.Exists(FilePath + ".tmp")) return list;   // deleted on purpose
            if (!string.IsNullOrEmpty(text)) File.Copy(FilePath, FilePath + ".damaged", true);
            if (list.Count > 0)
            {
                Log.Write("downloads list: " + bad + " damaged line(s) left out, the file is kept as downloads.jsonl.damaged");
                Save(list);
                return list;
            }
            string old = DataFile.ReadText(FilePath + ".bak");
            var was = Parse(old, out int oldBad);
            if (was.Count > 0 || (old != null && old.Length > 0 && oldBad == 0))
            {
                DataFile.Write(FilePath, old);
                Log.Write("downloads.jsonl was damaged: restored the last good copy");
                Notices.Add("Your downloads list was damaged", "Refill put back the last good copy. Check your newest downloads.");
                return was;
            }
            Log.Write("downloads.jsonl was damaged and there is no good copy: starting an empty list");
            Save(was);
            Notices.Add("Your downloads list was damaged", "There was no good copy. The old file is downloads.jsonl.damaged.");
            return was;
        });

        static void Save(List<DlItem> list)
        {
            Directory.CreateDirectory(Paths.DataDir);
            // finished ones beyond the newest 300 drop off the list (the files stay where they are)
            var keep = list.Where(i => i.Unfinished || i.State == "error").ToList();
            keep.AddRange(list.Where(i => i.State == "done").OrderByDescending(i => i.Finished).Take(300));
            var sb = new StringBuilder();
            foreach (var it in list.Where(keep.Contains)) sb.Append(it.Pack()).Append('\n');
            if (sb.Length == 0) sb.Append('\n');
            // what was there becomes downloads.jsonl.bak, unless it's damaged: that would overwrite the good copy
            string now = DataFile.ReadText(FilePath);
            Parse(now, out int bad);
            DataFile.Write(FilePath, sb.ToString(), !string.IsNullOrEmpty(now) && bad == 0 && now.IndexOf('\0') < 0 ? FilePath + ".bak" : null);
        }

        // read, change, write, with no other Refill process in between. f returns true when it changed something.
        public static T Update<T>(Func<List<DlItem>, (bool changed, T result)> f)
        {
            using (var m = new Mutex(false, MutexName))
            {
                bool mine = false;
                try { mine = m.WaitOne(30000); } catch (AbandonedMutexException) { mine = true; }
                // another Refill process still holds the list: changing it now would save over that process's change
                if (!mine) throw new IOException("The download list is busy. Try again in a moment.");
                try
                {
                    var list = Read();
                    var (changed, result) = f(list);
                    if (changed) Save(list);
                    return result;
                }
                finally { if (mine) m.ReleaseMutex(); }
            }
        }

        public static void Update(Func<List<DlItem>, bool> f) => Update<int>(l => (f(l), 0));
    }
}

namespace Refill
{
    // downloads the Quick Download window said not to sort ("Sort it when done" off): keep.txt in the data folder, one path a line.
    // The sorter leaves these files and folders where they are, even after the row is cleared from the list.
    static class DlKeep
    {
        public static string FilePath => Path.Combine(Paths.DataDir, "keep.txt");
        static readonly object gate = new object();
        static List<string> cache = new List<string>();
        static DateTime cachedAt;

        public static void Add(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full = Paths.Full(path);
            Change(lines =>
            {
                // forget ones that are gone, keep the newest 500
                // (a queued download's file doesn't exist yet: it stays while the download is unfinished)
                var pending = DlStore.Load().Where(x => x.Unfinished && x.Path.Length > 0).Select(x => Paths.Full(x.Path)).ToList();
                lines = lines.Where(l => File.Exists(l) || Directory.Exists(l) || pending.Any(p => Paths.Same(p, l))).ToList();
                if (!lines.Any(l => Paths.Same(l, full))) lines.Add(full);
                return lines.Count > 500 ? lines.Skip(lines.Count - 500).ToList() : lines;
            });
        }

        // renamed or moved in Refill: the choice follows the file (else the watcher would sort it after all)
        public static void Rekey(string from, string to)
        {
            if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to) || !File.Exists(FilePath)) return;
            string f = Paths.Full(from), t = Paths.Full(to);
            Change(lines =>
            {
                if (!lines.Any(l => Paths.Same(l, f))) return null;
                return lines.Select(l => Paths.Same(l, f) ? t : l).ToList();
            });
        }

        static void Change(Func<List<string>, List<string>> f)
        {
            lock (gate)
            {
                try
                {
                    DataFile.Change(FilePath, "Local\\Refill.Keep.v1", raw =>
                    {
                        var next = f(raw.Split('\n').Select(l => l.Trim('\r')).Where(l => l.Trim().Length > 0).ToList());
                        return next == null ? null : string.Join("\n", next) + "\n";
                    });
                    cachedAt = DateTime.MinValue;
                }
                catch (Exception ex) { Log.Write("keep list: " + ex.Message); }
            }
        }

        // the path, or a folder it's in, was kept
        public static bool Has(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return false;
                List<string> list;
                lock (gate)
                {
                    if (DateTime.UtcNow - cachedAt > TimeSpan.FromSeconds(3))
                    {
                        cache = File.Exists(FilePath) ? File.ReadAllLines(FilePath, Encoding.UTF8).Where(l => l.Trim().Length > 0).ToList() : new List<string>();
                        cachedAt = DateTime.UtcNow;
                    }
                    list = cache;
                }
                if (list.Count == 0) return false;
                string full = Paths.Full(path);
                return list.Any(k => Paths.Same(k, full) || Paths.Under(full, k));
            }
            catch { return false; }
        }
    }
}

namespace Refill
{
    // sortto.txt in the data folder: "path<TAB>Kind<TAB>custom" lines. A download he told where to go
    // ("When it's done, sort to Videos"), and torrent packs that move as one folder by their main type.
    static class DlSortTo
    {
        public static string FilePath => Path.Combine(Paths.DataDir, "sortto.txt");
        static readonly object gate = new object();
        static List<string[]> cache = new List<string[]>();
        static DateTime cachedAt;

        static List<string[]> Read() => File.Exists(FilePath)
            ? File.ReadAllLines(FilePath, Encoding.UTF8).Select(l => l.Split('\t')).Where(p => p.Length >= 2 && p[0].Trim().Length > 0).ToList()
            : new List<string[]>();

        static void Write(Func<List<string[]>, List<string[]>> change)
        {
            lock (gate)
            {
                try
                {
                    DataFile.Change(FilePath, "Local\\Refill.SortTo.v1", raw =>
                    {
                        var rows = change(raw.Split('\n').Select(l => l.Trim('\r').Split('\t')).Where(p => p.Length >= 2 && p[0].Trim().Length > 0).ToList());
                        if (rows == null) return null;
                        if (rows.Count > 500) rows = rows.Skip(rows.Count - 500).ToList();
                        return string.Join("\n", rows.Select(r => string.Join("\t", r))) + (rows.Count > 0 ? "\n" : "");
                    });
                    cachedAt = DateTime.MinValue;
                }
                catch (Exception ex) { Log.Write("sort-to list: " + ex.Message); }
            }
        }

        // renamed or moved in Refill: "sort to" follows the file
        public static void Rekey(string from, string to)
        {
            if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to) || !File.Exists(FilePath)) return;
            string f = Paths.Full(from), t = Paths.Full(to);
            Write(rows =>
            {
                if (!rows.Any(r => Paths.Same(r[0], f))) return null;
                foreach (var r in rows) if (Paths.Same(r[0], f)) r[0] = t;
                return rows;
            });
        }

        public static void Set(string path, Kind kind, string custom = null)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full = Paths.Full(path);
            Write(rows =>
            {
                rows.RemoveAll(r => Paths.Same(r[0], full));
                rows.Add(new[] { full, kind.ToString(), (custom ?? "").Replace("\t", " ") });
                return rows;
            });
        }

        // a torrent pack: when it's done it moves as one folder to the type most of its bytes are
        public static void MarkPack(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || For(path) != null) return;
            string full = Paths.Full(path);
            Write(rows => { rows.RemoveAll(r => Paths.Same(r[0], full)); rows.Add(new[] { full, "pack", "" }); return rows; });
        }

        // what Settings > Downloads says about torrent packs, and his choice for this one
        public static void Pack(Settings st, string folder, bool noSort)
        {
            if (string.IsNullOrWhiteSpace(folder) || noSort) return;
            if (st.DlTorrentSort == "leave") DlKeep.Add(folder);
            else MarkPack(folder);
        }

        public static void Clear(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full = Paths.Full(path);
            Write(rows => { rows.RemoveAll(r => Paths.Same(r[0], full)); return rows; });
        }

        // where he said this file or folder goes (the path itself, or a pack folder it's in), or null
        public static (Kind kind, string custom)? For(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return null;
                List<string[]> list;
                lock (gate)
                {
                    if (DateTime.UtcNow - cachedAt > TimeSpan.FromSeconds(3)) { cache = Read(); cachedAt = DateTime.UtcNow; }
                    list = cache;
                }
                string full = Paths.Full(path);
                var hit = list.LastOrDefault(r => Paths.Same(r[0], full));
                if (hit == null) return null;
                if (hit[1] == "pack")
                {
                    if (!Directory.Exists(full)) return null;
                    var main = MainKind(full);
                    return main == Kind.Folders ? ((Kind, string)?)null : (main, null);
                }
                if (!Enum.TryParse(hit[1], out Kind k)) return null;
                return (k, hit.Length > 2 && hit[2].Length > 0 ? hit[2] : null);
            }
            catch { return null; }
        }

        // a torrent pack's main type: the kind with the most bytes inside (programs and archives count as what they are)
        public static Kind MainKind(string folder)
        {
            var bytes = new Dictionary<Kind, long>();
            try
            {
                int n = 0;
                foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    if (++n > 20000) break;
                    var k = Classifier.ByExtension(f.Name);
                    if (k == null) continue;
                    bytes.TryGetValue(k.Value, out long b);
                    bytes[k.Value] = b + f.Length;
                }
            }
            catch (Exception ex) { Log.Write("pack type: " + ex.Message); }
            return bytes.Count == 0 ? Kind.Folders : bytes.OrderByDescending(x => x.Value).First().Key;
        }
    }
}

namespace Refill
{
    // small data files more than one Refill process writes (the window and the watcher): changed under a named mutex,
    // written to a temp file and swapped in, so a crash or a second writer never leaves half a file or loses a change
    static class DataFile
    {
        public static T Locked<T>(string mutexName, int waitMs, Func<T> f)
        {
            using (var m = new Mutex(false, mutexName))
            {
                bool mine = false;
                try { mine = m.WaitOne(waitMs); } catch (AbandonedMutexException) { mine = true; }
                if (!mine) throw new IOException("Refill is busy saving. Try again in a moment.");
                try { return f(); }
                finally { m.ReleaseMutex(); }
            }
        }

        // the whole file, or null when there is none; a moment's lock by another program is waited out
        public static string ReadText(string path)
        {
            for (int i = 0; ; i++)
            {
                try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null; }
                catch (IOException) when (i < 10) { Thread.Sleep(50); }
            }
        }

        // f gets the current text ("" when there's no file) and returns the new text, or null for no change
        public static void Change(string path, string mutexName, Func<string, string> f)
        {
            using (var m = new Mutex(false, mutexName))
            {
                bool mine = false;
                try { mine = m.WaitOne(5000); } catch (AbandonedMutexException) { mine = true; }
                if (!mine) throw new IOException("busy");
                try
                {
                    string now = "";
                    for (int i = 0; ; i++)
                    {
                        try { now = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : ""; break; }
                        catch (IOException) when (i < 10) { Thread.Sleep(50); }
                    }
                    string next = f(now);
                    if (next == null || next == now) return;
                    Write(path, next);
                }
                finally { m.ReleaseMutex(); }
            }
        }

        // backup: where the file being replaced goes (null: it's thrown away)
        public static void Write(string path, string text, string backup = null)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            for (int i = 0; ; i++)
            {
                try
                {
                    // forced to the disk before the swap: after a power cut the new name must not point at an empty file
                    using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        var bytes = new UTF8Encoding(false).GetBytes(text);
                        f.Write(bytes, 0, bytes.Length);
                        f.Flush(true);
                    }
                    if (File.Exists(path)) File.Replace(tmp, path, backup); else File.Move(tmp, path);
                    return;
                }
                catch (IOException) when (i < 10) { Thread.Sleep(50); }
            }
        }
    }
}

namespace Refill
{
    // things he should hear about that happened where no window could say them (a damaged file restored): kept in
    // notices.txt until the watcher shows them as popups. One "title<TAB>text" a line.
    static class Notices
    {
        public static string FilePath => Path.Combine(Paths.DataDir, "notices.txt");

        public static void Add(string title, string text)
        {
            try { DataFile.Change(FilePath, "Local\\Refill.Notices.v1", now => now.Contains(title + "\t" + text) ? null : now + title + "\t" + text + "\n"); }
            catch (Exception ex) { Log.Write("notice: " + ex.Message); }
        }

        public static List<(string title, string text)> Take()
        {
            var list = new List<(string, string)>();
            try
            {
                if (!File.Exists(FilePath)) return list;
                DataFile.Change(FilePath, "Local\\Refill.Notices.v1", now =>
                {
                    foreach (var line in now.Split('\n'))
                    {
                        var p = line.Trim().Split('\t');
                        if (p.Length == 2) list.Add((p[0], p[1]));
                    }
                    return "";
                });
            }
            catch (Exception ex) { Log.Write("notices: " + ex.Message); }
            return list;
        }
    }
}
