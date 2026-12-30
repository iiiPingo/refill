using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Refill
{
    // 2.2.0: a linked folder. Files in it show up in the Gallery where they are: Refill only looks at them, it never moves,
    // renames, copies or deletes one, and taking a folder off the list never touches the folder or what is in it.
    sealed class LinkedFolder
    {
        public string Id = "";             // a short random id, so a rename or a moved path keeps the same Gallery chip
        public string Path = "";
        public string In = "";             // 3.0.0: shown together with this folder (its Id), as one section of the Gallery
        public string Name = "";           // the chip's name (the folder's own name until he renames it)
        public bool Subfolders = true;     // include what is inside its folders
        public bool Videos = true, Images = true, Audio, Other;   // which kinds show (videos and pictures to start with)
        public bool Gallery = true;        // its own chip in the Gallery
        public bool History;               // also on the Gallery's Downloads chip (off, so recordings don't look like downloads)

        public string Label => Name.Length > 0 ? Name : (System.IO.Path.GetFileName(Path.TrimEnd('\\', '/')) is string n && n.Length > 0 ? n : Path);
        public string ChipKey => "link:" + Id;

        // linked=<id>|<letters>|<name>|<path>, the letters are the switches that are on (S V I A O G H)
        public string Pack()
        {
            string f = (Subfolders ? "S" : "") + (Videos ? "V" : "") + (Images ? "I" : "") + (Audio ? "A" : "") + (Other ? "O" : "") + (Gallery ? "G" : "") + (History ? "H" : "");
            return Id + "|" + f + "|" + Clean(Name) + "|" + Path;
        }

        public static LinkedFolder Unpack(string v)
        {
            var p = (v ?? "").Split(new[] { '|' }, 4);
            if (p.Length < 4 || p[3].Trim().Length == 0) return null;
            string f = p[1];
            return new LinkedFolder
            {
                Id = p[0].Trim().Length > 0 ? p[0].Trim() : NewId(),
                Path = p[3].Trim(),
                Name = Clean(p[2]),
                Subfolders = f.Contains('S'), Videos = f.Contains('V'), Images = f.Contains('I'), Audio = f.Contains('A'), Other = f.Contains('O'),
                Gallery = f.Contains('G'), History = f.Contains('H'),
            };
        }

        public static string Clean(string name) => (name ?? "").Replace("|", "").Replace("\r", "").Replace("\n", "").Trim();
        public static string NewId() => Guid.NewGuid().ToString("N").Substring(0, 6);

        // does this kind of file show here (its ending decides; a half-downloaded file never does)
        public bool Takes(string fileName)
        {
            if (Classifier.IsPartial(fileName)) return false;
            string x = System.IO.Path.GetExtension(fileName) ?? "";
            if (Classifier.VideoExt.Contains(x)) return Videos;
            if (Classifier.ImageExt.Contains(x) || Classifier.LogoExt.Contains(x)) return Images;
            if (Classifier.AudioExt.Contains(x)) return Audio;
            return Other;
        }
    }

    // the list's rules, kept apart from the window so they can be tested without one
    static class LinkedFolders
    {
        // a folder can be linked once; one inside another, or around another, is linked too: each shows everything that is in it,
        // and a list made of several of them shows a file once
        public static string AddProblem(IEnumerable<LinkedFolder> now, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "Pick a folder first.";
            if (now.Any(f => Paths.Same(f.Path, path))) return "That folder is already linked.";
            return null;
        }

        // several folders can be one section: the first carries its name, its pill and its switches, the others belong to it (In).
        // One whose first folder is gone stands on its own again
        public static LinkedFolder Head(IList<LinkedFolder> all, LinkedFolder f) => f == null || f.In.Length == 0 ? f : all.FirstOrDefault(x => x.Id == f.In && x.In.Length == 0) ?? f;
        public static bool IsHead(IList<LinkedFolder> all, LinkedFolder f) => ReferenceEquals(Head(all, f), f);
        public static List<LinkedFolder> Heads(IList<LinkedFolder> all) => all.Where(f => IsHead(all, f)).ToList();
        public static List<LinkedFolder> Section(IList<LinkedFolder> all, LinkedFolder head) =>
            new[] { head }.Concat(all.Where(f => !ReferenceEquals(f, head) && ReferenceEquals(Head(all, f), head))).ToList();

        // the switches are the section's: its other folders follow the first
        public static void Follow(IList<LinkedFolder> all, HashSet<string> organise)
        {
            foreach (var f in all)
            {
                var h = Head(all, f);
                if (ReferenceEquals(h, f)) { f.In = ""; continue; }
                f.Subfolders = h.Subfolders; f.Videos = h.Videos; f.Images = h.Images; f.Audio = h.Audio; f.Other = h.Other; f.Gallery = h.Gallery; f.History = h.History;
                if (organise.Contains(h.Id)) organise.Add(f.Id); else organise.Remove(f.Id);
            }
        }

        // is this file one of a linked folder's (a folder without subfolders holds only what sits directly in it)
        public static bool Holds(LinkedFolder f, string file) => f.Subfolders ? Paths.Under(file, f.Path) && !Paths.Same(file, f.Path) : Paths.Same(SafeDir(file), f.Path);

        // the folder a file belongs to when only one can answer for it: the deepest linked folder that holds it (a folder without subfolders holds only what sits directly in it)
        public static LinkedFolder Owner(string file, IList<LinkedFolder> all)
        {
            LinkedFolder best = null; int bestLen = -1;
            foreach (var f in all)
            {
                if (!Holds(f, file)) continue;
                int len = Paths.Full(f.Path).Length;
                if (len > bestLen) { best = f; bestLen = len; }
            }
            return best;
        }

        // plain words for a folder that isn't there: a drive that isn't plugged in, a network folder, or a folder that was renamed or removed
        public static string WhyMissing(string path)
        {
            string full = Paths.Full(path ?? "");
            if (full.StartsWith("\\\\")) return "That network folder isn't reachable right now. It comes back when the PC can see it again.";
            string root = "";
            try { root = System.IO.Path.GetPathRoot(full) ?? ""; } catch (Exception hid) { Log.Hidden(hid); }
            bool driveGone = false;
            try { driveGone = root.Length > 0 && !Directory.Exists(root); } catch { driveGone = true; }
            if (driveGone) return "Drive " + root.TrimEnd('\\') + " isn't connected. It comes back when you plug it in.";
            return "That folder isn't there any more. If it was renamed, take it off the list and link it again.";
        }

        static string SafeDir(string file) { try { return System.IO.Path.GetDirectoryName(file) ?? ""; } catch { return ""; } }

        // a file still being written (an OBS or Game Bar recording) isn't added until it has settled: its size is the same
        // as the last time we looked, it hasn't been written to for a few seconds, and nobody else holds it open for writing
        public const double SettleSeconds = 5;
        public sealed class Readiness
        {
            readonly Dictionary<string, long> seen = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            public Func<string, bool> CanOpen = CanRead;
            public Func<DateTime> Now = () => DateTime.UtcNow;
            // a file this old was written long ago: no need to open it just to look
            public double OldSeconds = 120;

            public bool Ready(string path, long size, DateTime lastWriteUtc)
            {
                double age = (Now() - lastWriteUtc).TotalSeconds;
                if (age < SettleSeconds) { Remember(path, size); return false; }
                if (age < OldSeconds && !CanOpen(path)) { Remember(path, size); return false; }
                lock (seen)
                {
                    if (seen.TryGetValue(path, out long was) && was != size) { seen[path] = size; return false; }
                    if (age < OldSeconds) seen[path] = size; else seen.Remove(path);   // an old file needs no note kept
                }
                return true;
            }
            void Remember(string path, long size) { lock (seen) seen[path] = size; }
            public void Forget(string path) { lock (seen) seen.Remove(path); }
        }

        // read-only look: fails while another program holds the file open for writing, and never changes the file
        public static bool CanRead(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    // One window's view of the linked folders: what is in each (kept in memory, found on a background thread), a watcher
    // on each folder that is there, and a note of which ones are missing (a drive that isn't plugged in).
    // Events from the watchers run on pool threads; they only note the path. A timer that runs only while something is
    // waiting settles the notes, and Changed is raised through Post (the window's thread), once per burst.
    sealed class LinkedIndex : IDisposable
    {
        public enum State { Watching, Missing }

        readonly Func<IList<LinkedFolder>> folders;
        readonly Action<Action> post;
        readonly object gate = new object();
        readonly Dictionary<string, Dictionary<string, GalleryItem>> items = new Dictionary<string, Dictionary<string, GalleryItem>>();   // id -> path -> card
        readonly Dictionary<string, State> states = new Dictionary<string, State>();
        readonly Dictionary<string, FileSystemWatcher> watchers = new Dictionary<string, FileSystemWatcher>();
        readonly Dictionary<string, (string id, DateTime due)> pending = new Dictionary<string, (string, DateTime)>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> rescan = new HashSet<string>();
        readonly LinkedFolders.Readiness ready = new LinkedFolders.Readiness();
        Timer tick;
        bool disposed;
        int version;

        public event Action Changed;            // raised on the window's thread
        public bool Sync;                       // tests: do the work on the calling thread, no timers
        public Func<DateTime> Now { set { ready.Now = value; nowFn = value; } }
        Func<DateTime> nowFn = () => DateTime.UtcNow;
        public Func<string, bool> CanOpen { set { ready.CanOpen = value; } }
        public Func<string, bool> FolderExists = p => { try { return Directory.Exists(p); } catch { return false; } };
        public bool UseWatchers = true;         // tests can turn real watchers off
        public double DebounceMs = 900;
        public int Version => Volatile.Read(ref version);
        public int Cap = 5000;                  // most cards kept per folder (newest first)
        public int WatcherCount { get { lock (gate) return watchers.Count; } }

        public LinkedIndex(Func<IList<LinkedFolder>> folders, Action<Action> post)
        {
            this.folders = folders; this.post = post ?? (a => a());
        }

        public State StateOf(string id) { lock (gate) return states.TryGetValue(id, out var s) ? s : State.Missing; }
        // true once the folder has been looked at (before that its state says nothing)
        public bool Known(string id) { lock (gate) return states.ContainsKey(id); }

        // the cards for one linked folder, newest first
        public List<GalleryItem> Cards(string id)
        {
            lock (gate)
                return items.TryGetValue(id, out var d) ? d.Values.OrderByDescending(i => i.When).ToList() : new List<GalleryItem>();
        }

        // a section's cards, all its folders mixed: newest first, each file once
        public List<GalleryItem> Cards(IEnumerable<LinkedFolder> section)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return section.SelectMany(f => Cards(f.Id)).Where(c => seen.Add(c.Path)).OrderByDescending(c => c.When).ToList();
        }

        // the cards of every folder that has "also on the Downloads chip" on
        public List<GalleryItem> HistoryCards()
        {
            var res = new List<GalleryItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in folders().Where(f => f.History)) res.AddRange(Cards(f.Id).Where(c => seen.Add(c.Path)));   // one folder inside another: once
            return res;
        }

        int refreshing;
        // the same on a pool thread (a network or unplugged drive can take a long while to answer), one at a time
        public void RefreshAsync()
        {
            if (disposed) return;
            if (Sync) { Refresh(); return; }
            if (Interlocked.Exchange(ref refreshing, 1) == 1) { Interlocked.Exchange(ref again, 1); return; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { do { Interlocked.Exchange(ref again, 0); Refresh(); } while (Volatile.Read(ref again) == 1 && !disposed); }
                catch (Exception ex) { Log.Write("linked folders: " + ex.Message); }
                finally { Interlocked.Exchange(ref refreshing, 0); }
            });
        }
        int again;

        public bool AnyMissing { get { lock (gate) return states.Values.Any(s => s == State.Missing); } }

        // look at the list again: start folders that are there, drop the ones that went (unlinked) and mark missing ones
        public void Refresh()
        {
            if (disposed) return;
            var list = folders().ToList();
            var ids = new HashSet<string>(list.Select(f => f.Id));
            bool changed = false;
            lock (gate)
            {
                foreach (var id in watchers.Keys.Concat(items.Keys).Concat(states.Keys).Distinct().Where(id => !ids.Contains(id)).ToList())
                {
                    DropWatcher(id); items.Remove(id); states.Remove(id); applied.Remove(id); changed = true;
                    foreach (var k in pending.Where(p => p.Value.id == id).Select(p => p.Key).ToList()) pending.Remove(k);
                }
            }
            foreach (var f in list)
            {
                bool here = FolderExists(f.Path);
                bool wasHere;
                lock (gate) wasHere = states.TryGetValue(f.Id, out var s) && s == State.Watching;
                if (here && !wasHere) { Start(f); changed = true; }
                else if (!here && (wasHere || !HasState(f.Id))) { lock (gate) { DropWatcher(f.Id); items.Remove(f.Id); states[f.Id] = State.Missing; } changed = true; }
                else if (here && wasHere && SettingsChanged(f)) { Start(f); changed = true; }
            }
            if (changed) Raise();
        }

        bool HasState(string id) { lock (gate) return states.ContainsKey(id); }

        readonly Dictionary<string, string> applied = new Dictionary<string, string>();
        // the switches a scan depends on: a change in any of them means a fresh look
        bool SettingsChanged(LinkedFolder f) { lock (gate) return !applied.TryGetValue(f.Id, out var a) || a != Key(f); }
        static string Key(LinkedFolder f) => f.Path + "|" + f.Subfolders + f.Videos + f.Images + f.Audio + f.Other;

        void Start(LinkedFolder f)
        {
            lock (gate)
            {
                DropWatcher(f.Id);
                states[f.Id] = State.Watching;
                applied[f.Id] = Key(f);
                items[f.Id] = new Dictionary<string, GalleryItem>(StringComparer.OrdinalIgnoreCase);
                if (UseWatchers && !Sync) AddWatcher(f);
            }
            if (Sync) ScanNow(f.Id); else ThreadPool.QueueUserWorkItem(_ => ScanNow(f.Id));
        }

        void AddWatcher(LinkedFolder f)
        {
            try
            {
                var w = new FileSystemWatcher(f.Path) { IncludeSubdirectories = f.Subfolders, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName, InternalBufferSize = 64 * 1024 };
                string id = f.Id;
                FileSystemEventHandler h = (o, e) => Note(id, e.FullPath);
                w.Created += h; w.Deleted += h;
                w.Changed += (o, e) => NoteChanged(id, e.FullPath);
                w.Renamed += (o, e) => { Note(id, e.OldFullPath); Note(id, e.FullPath); };
                w.Error += (o, e) => { lock (gate) { rescan.Add(id); broken.Add(id); } Arm(); };   // too many events at once, or the folder went away: this one may never speak again
                w.EnableRaisingEvents = true;
                watchers[f.Id] = w;
            }
            catch (Exception ex) { Log.Write("linked folder watcher: " + ex.Message); }
        }

        readonly HashSet<string> broken = new HashSet<string>();
        // after a watcher's error: a new one when the folder is there, else the folder is missing until Refresh finds it again
        void Mend(string id)
        {
            var f = folders().FirstOrDefault(x => x.Id == id);
            if (f == null) return;
            bool here = FolderExists(f.Path);
            lock (gate)
            {
                if (disposed || !states.TryGetValue(id, out var st) || st != State.Watching) return;
                if (here) { DropWatcher(id); if (UseWatchers && !Sync) AddWatcher(f); }
                else { DropWatcher(id); items.Remove(id); states[id] = State.Missing; }
            }
        }

        void DropWatcher(string id)
        {
            if (watchers.TryGetValue(id, out var w)) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } watchers.Remove(id); }
        }

        // a folder "changes" whenever something in it does, and that something has an event of its own: no reason to read the whole tree again
        public void NoteChanged(string id, string path) { if (!Directory.Exists(path)) Note(id, path); }

        // a file event: note the path; the timer settles it after the burst
        public void Note(string id, string path)
        {
            lock (gate) pending[id + "|" + path] = (id, nowFn().AddMilliseconds(DebounceMs));   // by folder: one inside another both want to hear of it
            Arm();
        }

        void Arm()
        {
            if (Sync || disposed) return;
            lock (gate) { if (tick == null) tick = new Timer(_ => Settle(), null, 700, 700); }
        }

        // a pass over what is waiting; in tests it is called by hand
        public void Settle()
        {
            // a pass over a big or slow folder can outlast the timer: the next tick leaves it to it
            if (disposed || Interlocked.Exchange(ref settling, 1) == 1) return;
            try { Pass(); } finally { Volatile.Write(ref settling, 0); }
        }
        int settling;

        void Pass()
        {
            List<string> redo, mend;
            lock (gate) { redo = rescan.ToList(); rescan.Clear(); mend = broken.ToList(); broken.Clear(); }
            foreach (var id in mend) Mend(id);
            foreach (var id in redo) ScanNow(id);
            var due = new List<KeyValuePair<string, (string id, DateTime due)>>();
            lock (gate)
            {
                var now = nowFn();
                foreach (var p in pending) if (p.Value.due <= now) due.Add(p);
            }
            bool changed = redo.Count > 0;
            var all = folders();
            foreach (var d in due)
            {
                var f = all.FirstOrDefault(x => x.Id == d.Value.id);
                bool stillWaiting = false;
                if (f == null) { lock (gate) pending.Remove(d.Key); continue; }
                changed |= Update(f, d.Key.Substring(d.Value.id.Length + 1), out stillWaiting);
                lock (gate)
                {
                    if (stillWaiting) pending[d.Key] = (d.Value.id, nowFn().AddSeconds(3));   // still being written: look again in a moment
                    else pending.Remove(d.Key);
                }
            }
            lock (gate) { if (pending.Count == 0 && rescan.Count == 0 && broken.Count == 0 && tick != null && !Sync) { tick.Dispose(); tick = null; } }   // nothing waiting: the timer stops
            if (changed) Raise();
        }

        // one path: add its card, refresh it, or drop it. Returns true when the cards changed; waiting = not settled yet
        bool Update(LinkedFolder f, string path, out bool waiting)
        {
            waiting = false;
            lock (gate) foreach (var l in looks) if (l.id == f.Id) l.moved.Add(path);   // a look is under way: it may have been past this one already
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists)
                {
                    // a folder that arrived (moved in, or made): look at it whole. A path that went: its card goes, and so do the
                    // cards under it if it was a folder
                    if (Directory.Exists(path)) { lock (gate) rescan.Add(f.Id); Arm(); return false; }
                    bool removed = false;
                    lock (gate)
                        if (items.TryGetValue(f.Id, out var d))
                        {
                            removed = d.Remove(path);
                            string under = path.TrimEnd('\\') + "\\";
                            foreach (var k in d.Keys.Where(k => k.StartsWith(under, StringComparison.OrdinalIgnoreCase)).ToList()) { d.Remove(k); removed = true; }
                        }
                    ready.Forget(path);
                    return removed;
                }
                if (!f.Takes(fi.Name) || (fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) return false;
                if (!LinkedFolders.Holds(f, path)) return false;
                if (!ready.Ready(path, fi.Length, fi.LastWriteTimeUtc)) { waiting = true; return false; }
                var card = Card(fi);
                lock (gate)
                {
                    if (!items.TryGetValue(f.Id, out var d)) return false;
                    bool had = d.TryGetValue(path, out var old) && old.Size == card.Size && old.When == card.When;
                    d[path] = card;
                    return !had;
                }
            }
            catch (Exception ex) { Log.Write("linked folder: " + path + ": " + ex.Message); return false; }
        }

        // the looks under way, each with the paths that changed meanwhile
        readonly List<(string id, HashSet<string> moved)> looks = new List<(string, HashSet<string>)>();

        // the whole folder. What came or went during the look is looked at once more after it
        void ScanNow(string id)
        {
            var f = folders().FirstOrDefault(x => x.Id == id);
            if (f == null || disposed) return;
            var mine = (id, moved: new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            lock (gate) looks.Add(mine);
            bool shown = false;
            try { shown = Look(f); }
            finally { lock (gate) looks.RemoveAll(l => ReferenceEquals(l.moved, mine.moved)); }
            if (!shown) return;
            foreach (var path in mine.moved)
            {
                Update(f, path, out bool waiting);
                if (waiting) lock (gate) pending[id + "|" + path] = (id, nowFn().AddSeconds(3));
            }
            lock (gate) { if (pending.Count > 0) Arm(); }
            Raise();
        }

        // one directory at a time (a folder he can't read is skipped, links are not followed)
        bool Look(LinkedFolder f)
        {
            string id = f.Id;
            var found = new Dictionary<string, GalleryItem>(StringComparer.OrdinalIgnoreCase);
            var todo = new Stack<string>();
            todo.Push(f.Path);
            while (todo.Count > 0 && !disposed)
            {
                string dir = todo.Pop();
                IEnumerable<FileInfo> files;
                try { files = new DirectoryInfo(dir).EnumerateFiles().ToList(); } catch (Exception ex) { Log.Write("linked folder: can't read " + dir + ": " + ex.Message); continue; }
                foreach (var fi in files)
                {
                    try
                    {
                        if ((fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || !f.Takes(fi.Name)) continue;
                        if (!ready.Ready(fi.FullName, fi.Length, fi.LastWriteTimeUtc))
                        {
                            lock (gate) pending[f.Id + "|" + fi.FullName] = (f.Id, nowFn().AddSeconds(3));   // still being written: it joins the list when it settles
                            continue;
                        }
                        found[fi.FullName] = Card(fi);
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
                }
                if (!f.Subfolders) break;
                try
                {
                    foreach (var sub in new DirectoryInfo(dir).EnumerateDirectories())
                    {
                        if (FileOps.IsLink(sub) || Incoming.Holds(sub.FullName)) continue;
                        todo.Push(sub.FullName);
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            if (found.Count > Cap) found = found.Values.OrderByDescending(i => i.When).Take(Cap).ToDictionary(i => i.Path, i => i, StringComparer.OrdinalIgnoreCase);
            lock (gate)
            {
                if (disposed || !states.TryGetValue(id, out var st) || st != State.Watching) return false;
                items[id] = found;
            }
            return true;
        }

        GalleryItem Card(FileInfo fi)
        {
            string x = fi.Extension;
            bool video = Classifier.VideoExt.Contains(x), audio = Classifier.AudioExt.Contains(x), pic = Classifier.ImageExt.Contains(x) || Classifier.LogoExt.Contains(x);
            return new GalleryItem
            {
                Path = fi.FullName, Kind = audio ? Kind.Audio : video ? Kind.Videos : pic ? Kind.Images : Kind.Other,
                Video = video || audio, Audio = audio, Doc = !video && !audio && !pic, Linked = true, Size = fi.Length,
                When = fi.LastWriteTimeUtc > fi.CreationTimeUtc ? fi.LastWriteTimeUtc : fi.CreationTimeUtc,
            };
        }

        void Raise()
        {
            Interlocked.Increment(ref version);
            var h = Changed;
            if (h != null) post(() => { if (!disposed) h(); });
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                foreach (var id in watchers.Keys.ToList()) DropWatcher(id);
                tick?.Dispose(); tick = null;
                pending.Clear(); items.Clear();
            }
        }
    }
}
