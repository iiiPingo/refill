using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Refill
{
    // Refill.exe --watch: no window, no tray icon. Watches the folders, sorts finished files, shows the popups.
    // Near-zero work: FileSystemWatcher events wake it; otherwise a cheap 5 s tick and a full look every 2 minutes
    // (events can be dropped). Settings changes from the window arrive as the Refill.Changed.v1 broadcast.
    partial class Watcher : ApplicationContext
    {
        public const string MutexName = "Local\\Refill.Watcher.v1";
        readonly History hist = new History();
        readonly Engine engine;
        readonly MessageWindow msg;
        readonly Timer timer = new Timer { Interval = 5000 }, warm = new Timer { Interval = 8000 };
        readonly PopupHost popups = new PopupHost();
        readonly Notifier notify = new Notifier();   // the one door every popup goes through
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        readonly ConcurrentQueue<string> events = new ConcurrentQueue<string>();
        readonly HashSet<string> pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> left = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // path -> size|write when left alone
        readonly HashSet<string> told = new HashSet<string>(StringComparer.OrdinalIgnoreCase);                         // duplicates / manual moves already shown
        readonly Dictionary<string, FailedSort> failed = new Dictionary<string, FailedSort>(StringComparer.OrdinalIgnoreCase);
        DateTime lastScan = DateTime.MinValue, settingsWrite;
        // downloads: the 5 s look at aria2 and the TorBox / Real-Debrid / gallery jobs runs off this thread
        readonly ConcurrentQueue<DlItem> dlNews = new ConcurrentQueue<DlItem>();
        readonly ConcurrentQueue<string> dlNotes = new ConcurrentQueue<string>();
        readonly ConcurrentQueue<string> dlWhen = new ConcurrentQueue<string>();
        Task dlWork;
        // sorting, duplicate checks, copies to another drive and Undo run off this thread: a large video must not freeze the popups,
        // the tray icon or Quick Download. lanePoll brings the results back here while something is running.
        readonly FileLane files = new FileLane(), undos = new FileLane();
        readonly Timer lanePoll = new Timer { Interval = 200 };
        bool sorting;
        volatile bool stopping;
        DateTime dlIdleSince = DateTime.UtcNow;
        LocalApi api;
        System.Threading.SynchronizationContext ui;
        readonly List<QuickWindow> quick = new List<QuickWindow>();
        readonly TrayIcon tray;
        FindHost finder;   // quick search, the Shelf, watching while downloading

        public Watcher()
        {
            lanePoll.Tick += (o, e) => { files.Drain(); undos.Drain(); if (!files.Busy && !undos.Busy) lanePoll.Stop(); ShowMoving(); };
            RunOffThread(files, () => { hist.Recover(); hist.Trim(); UnpackLeft.Sweep(); Shrink.Sweep(); TorrentGet.Sweep(DlStore.LoadOrNull(), DateTime.UtcNow); }, null);   // first in line: settled before anything new is moved
            engine = new Engine(Settings.Load(), hist, new Snapshot()) { Stop = new OpControl(), UnfinishedDownload = p => Downloads.IsUnfinished(p) || Fdm.IsUnfinished(p), KeptDownload = p => Downloads.IsKept(p), PickedFor = p => DlSortTo.For(p) };
            try { Directory.CreateDirectory(Paths.DataDir); File.WriteAllText(Aria2.WatcherPidFile, Process.GetCurrentProcess().Id.ToString()); } catch (Exception hid) { Log.Hidden(hid); }   // aria2 lives as long as this process
            try { Aria2.CleanSessionIfStopped(); } catch (Exception hid) { Log.Hidden(hid); }   // cookies left behind by a crash or a shutdown of Windows
            if (engine.St.DlToken.Length == 0) { engine.St = Settings.Change(x => { if (x.DlToken.Length > 0) return false; x.DlToken = Settings.NewToken(); return true; }); settingsWrite = Stamp(); }   // the browser extension's pairing code
            ui = System.Threading.SynchronizationContext.Current;
            LocalApi.Ask = AskQuick;
            api = LocalApi.Start(() => engine.St);   // the browser extension's hand-off (127.0.0.1 only, needs the pairing code)
            settingsWrite = Stamp();
            notify.Show = p => popups.Add(p);
            notify.Mode = () => engine.St.DlNotifyMode; notify.Failed = () => engine.St.DlFailed; notify.As = () => engine.St.DlNotifyAs;
            notify.GalleryDir = () => engine.St.GalleryDir;
            notify.BatchOpen = key =>
            {
                string id = key.Substring(2); var l = DlStore.Load();
                return key.StartsWith("b:") ? l.Any(x => x.Batch == id && x.Unfinished) : l.Any(x => (x.Parent == id || x.Id == id) && x.Unfinished);
            };
            notify.Do = new Notifier.Doors
            {
                WhereNow = WhereNow, ShowInFolder = ShowInFolder, OpenWindow = OpenWindow,
                OpenFile = p => { try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true })?.Dispose(); return null; } catch { return "Couldn't open it"; } },
                Retry = ids => { string err = null; foreach (var id in ids) err = Downloads.Retry(engine.St, id) ?? err; Changed(); return err; },
                ShowDownloads = ids => { DlFocus.Add(ids); OpenWindow(); },
                StillFailed = StillFailed,
            };
            popups.Remake = MovesPopup;
            popups.RemakeDownloads = notify.Of;
            popups.StayOf = k => engine.St.Pop.TryGetValue(k, out var stay) ? stay : null;
            popups.ScreenOf = () => engine.St.PopScreen;
            popups.OpenWindow = OpenWindow;
            popups.Avoid = QuickBounds;
            OsuStart();   // osu mode: copied links, new replays
            // the converter behind "Download as ..." on the clipboard popup and after a download (nothing while it's off in Settings)
            ConvertHook.Formats = name => ConvertBridge.Targets(engine.St, name);
            ConvertHook.Label = ConvertBridge.Label;
            ConvertHook.Run = item => ConvertBridge.AfterDownload(engine.St, item.Path, item.ConvertTo);   // the new file lands beside the download
            msg = new MessageWindow(this);
            var now = engine.St;
            Task.Run(() => Refresh(now));
            SyncClip();
            SyncLanded();
            tray = new TrayIcon(OpenWindow, ExitAll, () => engine.St, EditSettings);
            try { tray.Sync(engine.St); } catch (Exception ex) { Log.Crash(ex); }
            Rewatch();
            try { finder = new FindHost(hist, p => notify.Raise(p)); if (!Setup.Waiting(engine.St)) finder.Sync(); } catch (Exception ex) { Log.Crash(ex); }
            timer.Tick += (o, e) => { try { Tick(); } catch (Exception ex) { Log.Crash(ex); } StatusFile.Write(engine.St, hist); };
            StatusFile.Write(engine.St, hist);   // Minibar's side menu
            timer.Start();
            GlassUi.Fell = () => { Theme.SetMode(Theme.ParseMode(engine.St.Theme)); Theme.FreshIcons(); };
            warm.Tick += (o, e) =>    // once, when the start is over: the graphics card first, then a rehearsal with it. The first window finds both done
            {
                try { if (GlassUi.On && !GlassUi.Failed && !GlassUi.Ready() && warm.Interval > 2000) { GlassUi.Begin(); warm.Interval = 2000; return; } warm.Dispose(); finder?.Warm(); }
                catch (Exception ex) { Log.Crash(ex); }
            };
            warm.Start();
            ui?.Post(_ => TakeOpened(), null);   // started for a magnet or .torrent that was just opened
        }

        // after an update or a move of Refill.exe: the saved browser extension, the Explorer menu and "open with" follow
        static void Refresh(Settings st)
        {
            if (Paths.Trial) return;   // a trial run never re-points the real Windows entries at itself or its temp folder
            try
            {
                if (File.Exists(Path.Combine(BrowserExtension.Folder, "config.json")) && st.DlToken.Length > 0) BrowserExtension.Export(st, out _);
                if (st.Cv.On && st.Cv.Explorer && ExplorerMenu.IsOn()) ExplorerMenu.Set(true, Application.ExecutablePath);
                Installer.SyncVersion(Application.ExecutablePath, Application.ProductVersion);
                var plan = DefaultApp.RepointPlan(Application.ExecutablePath, DefaultApp.Read);
                if (ArchiveShell.Registered(DefaultApp.Read) && !File.Exists(ArchiveIcon.IcoPath)) ArchiveIcon.WriteIco();
                plan.AddRange(ArchiveShell.RepointPlan(Application.ExecutablePath, DefaultApp.Read));
                if (plan.Count > 0) DefaultApp.Apply(plan);
            }
            catch (Exception ex) { Log.Write("after update: " + ex.Message); }
        }

        DateTime versionLooked = DateTime.MinValue;
        readonly System.Collections.Concurrent.ConcurrentQueue<string> newer = new System.Collections.Concurrent.ConcurrentQueue<string>();
        internal static PopupItem UpdatePopup(string v, string says, Action openWindow, Action openPage) => new PopupItem
        {
            Title = "Refill " + v + " is ready", Sub = string.IsNullOrEmpty(says) ? "A new version of Refill." : says, Seconds = 20, Under = true, Key = "update",
            StillTrue = () => UpdateCheck.Newer(v, Application.ProductVersion),
            Buttons =
            {
                ("Update now", true, () => { Updater.SetNote("close", null); Updater.SetNote("now", v); openWindow(); return null; }),
                ("When I close it", false, () => { Updater.SetNote("close", v); return "It updates once Refill is closed"; }),
                ("What's new", false, () => { openPage(); return null; }),
            },
            Plain = 2, OnClick = openWindow,
        };
        static void OpenReleasePage() { try { Process.Start(new ProcessStartInfo(UpdateCheck.Page) { UseShellExecute = true })?.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } }

        // "When I close it": got while nothing else needs doing, put in once the window is closed and nothing is running
        Task closeGet; DateTime closeNext = DateTime.MinValue; bool closeGoing;
        void UpdateWhenClosed()
        {
            string v = Updater.Note("close");
            if (v.Length == 0 || closeGoing || DateTime.UtcNow < closeNext || closeGet != null && !closeGet.IsCompleted) return;
            string mine = Application.ProductVersion, exe = Application.ExecutablePath;
            if (!UpdateCheck.Newer(v, mine)) { Updater.SetNote("close", null); return; }
            if (Updater.Ready(mine) == null)
            {
                closeGet = Task.Run(() =>
                {
                    string err = Updater.Get(v, mine, exe, null, System.Threading.CancellationToken.None);
                    if (err == null) { Changed(); return; }
                    closeNext = DateTime.UtcNow.AddMinutes(30);   // no internet, GitHub away: later again, quietly
                    if (Updater.Blocked(exe) is Updater.No no) { Updater.SetNote("close", null); Notices.Add(no.Title, no.Why); }
                });
                return;
            }
            if (Program.WindowOpen() || quick.Any(q => !q.IsDisposed) || Updater.Busy(DlStore.LoadOrNull(), ConvertHook.Running ? 1 : 0, false).Count > 0) return;
            string bad = Updater.Begin(exe, mine, "watch", 0);
            if (bad != null) { closeNext = DateTime.UtcNow.AddHours(1); Updater.SetNote("close", null); Notices.Add("Refill didn't update", bad); return; }
            closeGoing = true;
            Later(TimeSpan.FromMinutes(5), () => closeGoing = false);   // still here then: it didn't go through, and may be tried again
        }
        static void Later(TimeSpan when, Action act) => Task.Delay(when).ContinueWith(_ => act());

        // tells the window that files are on their way, so an update waits for them
        void ShowMoving() => Updater.Moving(sorting || files.Busy || undos.Busy || Downloads.Unpacking || ConvertHook.Running);

        void VersionTick()
        {
            if (newer.TryDequeue(out var v)) notify.Raise(UpdatePopup(v, Updater.Note("says"), OpenWindow, OpenReleasePage));
            if (!engine.St.TellNewVersion || DateTime.UtcNow - versionLooked < TimeSpan.FromHours(1)) return;
            versionLooked = DateTime.UtcNow;
            string mine = Application.ProductVersion;
            Task.Run(() => { var t = UpdateCheck.Due(mine, DateTime.UtcNow); if (t != null) { newer.Enqueue(t); Changed(); } });
        }

        static DateTime Stamp() { try { return File.GetLastWriteTimeUtc(Paths.SettingsFile); } catch { return DateTime.MinValue; } }

        // the files the window and the command line change for the watcher to follow: settings, the folders' "was there before"
        // list, osu! mode and search
        static string SetupStamp()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var f in new[] { Paths.SettingsFile, Paths.SnapshotFile, OsuSettings.FilePath, FindSettings.File_ })
                try { var fi = new FileInfo(f); sb.Append(fi.Exists ? fi.LastWriteTimeUtc.Ticks + ":" + fi.Length : "-").Append('|'); } catch (Exception hid) { Log.Hidden(hid); }
            return sb.ToString();
        }
        string setup = SetupStamp();

        // another Refill process changed something. Mostly that is a move or a download, which needs nothing read again here
        void Told()
        {
            if (SetupStamp() != setup) Reload(); else finder?.Stale();
        }

        // the window saved settings (or someone edited settings.ini): read them again
        public void Reload()
        {
            try
            {
                setup = SetupStamp();
                engine.St = Settings.Load();
                var oldP = Theme.P; var oldAccent = Theme.Accent;
                engine.St.ToGlass();
                Theme.SetAccent(engine.St.Accent.Length > 0 && Theme.TryHex(engine.St.Accent, out var ac) ? ac : Theme.DefaultAccent);
                Theme.SetMode(Theme.ParseMode(engine.St.Theme));   // popups follow Settings > Theme
                Theme.FreshIcons();   // and the logo on them follows the accent
                if (!Setup.Waiting(engine.St)) finder?.Sync();   // no key taken from other apps before Setup
                if (!ReferenceEquals(oldP, Theme.P) || oldAccent.ToArgb() != Theme.Accent.ToArgb())
                {
                    List<QuickWindow> open; lock (quick) open = quick.Where(x => !x.IsDisposed).ToList();
                    foreach (var w in open) try { w.Retheme(oldP, oldAccent); } catch (Exception ex) { Log.Crash(ex); }   // a pinned one stays open: it takes the new look too
                }
                engine.Snap = new Snapshot();     // the window may have added a folder (and its snapshot)
                engine.Sys.Forget();
                settingsWrite = Stamp();
                left.Clear();
                failed.Clear();
                Rewatch();
                lastScan = DateTime.MinValue;     // look again now
                var st = engine.St;
                api?.Restart(st);
                Task.Run(() => { try { if (Aria2.Ping()) Aria2.ApplyGlobal(st); } catch (Exception hid) { Log.Hidden(hid); } });   // speed limit, how many at once
                tray?.Sync(st);   // the tray switch, the accent on its icon, paused or not
                SyncClip();       // Catch copied links turned on or off
                SyncLanded();     // Downloads history turned on or off
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        volatile bool watchLost;   // Windows stopped one of the watchers (sleep, an unplugged or network drive)
        void Rewatch()
        {
            var want = engine.St.WatchedFolders().Where(Directory.Exists).ToList();
            bool lost = watchLost; watchLost = false;
            if (!lost && watchers.Count == want.Count && want.All(d => watchers.Any(w => Paths.Same(w.Path, d)))) return;   // the same folders: they stay watched
            foreach (var w in watchers) { w.EnableRaisingEvents = false; w.Dispose(); }
            watchers.Clear();
            foreach (var dir in engine.St.WatchedFolders())
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    var w = new FileSystemWatcher(dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite, InternalBufferSize = 32768 };
                    FileSystemEventHandler h = (o, e) => events.Enqueue(e.FullPath);
                    w.Created += h; w.Changed += h;
                    w.Renamed += (o, e) => events.Enqueue(e.FullPath);   // Brave: .crdownload -> final name
                    w.Error += (o, e) => { lastScan = DateTime.MinValue; watchLost = true; };    // buffer overflow: do a full look; a drive that went away: watch it again
                    w.EnableRaisingEvents = true;
                    watchers.Add(w);
                }
                catch (Exception ex) { Log.Crash(ex); }
            }
        }

        bool Active => engine.St.On && !engine.St.Paused(DateTime.UtcNow) && !string.IsNullOrWhiteSpace(engine.St.FilesRoot);

        void Tick()
        {
            Updater.Opened(Application.ProductVersion, true);   // up and running: an update that opened only this half waits to hear that
            ShowMoving();
            if (Stamp() != settingsWrite) Reload();
            foreach (var n in Notices.Take()) popups.Add(new PopupItem { Title = n.title, Sub = n.text, Seconds = 20 });
            while (events.TryDequeue(out string p)) pending.Add(p);
            TakeOpened();
            LandedTick();      // Downloads history: before sorting, so the card is made before the file moves
            DownloadsTick();   // downloads go on while sorting is off or paused
            if (Setup.Waiting(engine.St))   // started before anyone set Refill up: downloads work, one popup, then quiet
            {
                if (Setup.TellOnce(engine.St, Program.WindowOpen()))
                    notify.Raise(new PopupItem { Title = "Refill is ready to set up", Sub = "Nothing is sorted until you do.", Seconds = 15, Key = "setup", StillTrue = () => Setup.Waiting(engine.St), Buttons = { ("Set up", true, () => { OpenWindow(); return null; }) } });
            }
            else { VersionTick(); TidyTick(); UpdateWhenClosed(); }
            bool full = DateTime.UtcNow - lastScan > TimeSpan.FromMinutes(2);
            if (!Active) { if (full) lastScan = DateTime.UtcNow; return; }
            if (full)
            {
                lastScan = DateTime.UtcNow;
                Rewatch();
                foreach (var dir in engine.St.WatchedFolders())
                    try { foreach (var f in engine.NewFiles(dir)) pending.Add(f); foreach (var f in engine.NewDirs(dir)) pending.Add(f); } catch (Exception ex) { Log.Crash(ex); }
                CheckManualMoves();
                OfferMoved();
            }
            if (pending.Count == 0 || sorting) return;   // the last pass is still at work: what's new waits in pending

            var ready = new List<(string path, string stamp)>();
            foreach (var p in pending.ToList())
            {
                bool isDir = Directory.Exists(p);
                string parent = Path.GetDirectoryName(Paths.Full(p));
                if ((!isDir && !File.Exists(p)) || !engine.St.WatchedFolders().Any(d => Paths.Same(parent, d))) { pending.Remove(p); continue; }
                var fi = new FileInfo(p);
                var di = new DirectoryInfo(p);
                string stamp = isDir ? "dir|" + di.CreationTimeUtc.Ticks : fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                if (left.TryGetValue(p, out string was) && was == stamp) { pending.Remove(p); continue; }
                if (failed.TryGetValue(p, out var bad) && bad.Stamp == stamp && DateTime.UtcNow < bad.Next) { pending.Remove(p); continue; }   // a later full look brings it back
                // there before setup: only "Sort now" moves it
                if (isDir ? (!engine.St.Types[Kind.Folders].On || !engine.Snap.HasDirs(parent) || engine.Snap.IsOldDir(di)) : engine.Snap.IsOld(fi)) { pending.Remove(p); continue; }

                pending.Remove(p);
                ready.Add((p, stamp));
            }
            if (ready.Count == 0) return;

            sorting = true;
            List<(string path, string stamp, Decision d, MoveRecord moved)> result = null;
            RunOffThread(files, () => result = engine.SortPass(ready, () => !stopping && Active), () =>
            {
                sorting = false;
                if (result == null) foreach (var x in ready) pending.Add(x.path);
                else AfterSort(result);
            });
        }

        void RunOffThread(FileLane lane, Action job, Action then)
        {
            lane.Run(job, then);
            Updater.Moving(true);
            lanePoll.Start();
        }

        void AfterSort(List<(string path, string stamp, Decision d, MoveRecord moved)> result)
        {
            var moved = new List<MoveRecord>();
            foreach (var (p, stamp, d, r) in result)
            {
                if (d == null || d.Verdict == Verdict.Wait) { pending.Add(p); continue; }
                if (d.Verdict == Verdict.Leave)
                {
                    left[p] = stamp;
                    if (LeftStore.Worth(d.Why)) LeftStore.Record(p, File.Exists(p) ? new FileInfo(p).Length : 0, d.Why, DateTime.UtcNow);
                    if (d.Why.StartsWith("same as ") && told.Add("dup|" + p + "|" + stamp)) DuplicatePopup(p, d);
                    continue;
                }
                if (r != null && r.State == MoveState.Done) { moved.Add(r); failed.Remove(p); }
                else if (Paths.Exists(p)) SortFailed(p, stamp, r);
            }
            if (moved.Count > 0)
            {
                Changed();
                if (engine.St.Popups) notify.Raise(MovesPopup(moved));
            }
            else if (result.Any(x => x.d?.Ask != null)) Changed();   // a file that stayed, with a question about it
            foreach (var x in result.Where(x => x.d?.NewClass != null && Paths.Exists(x.moved?.To ?? x.path)).GroupBy(x => x.d.NewClass).Select(g => g.First()).Take(2)) OfferClass(x.d.NewClass, x.moved?.To ?? x.path);
        }

        // ------------------------------------------------------------ smart groups: suggested, never made without him
        void OfferClass(string course, string file)
        {
            if (!engine.St.Popups) return;
            var g = engine.ClassGroup(course, Zone.Site(file));
            if (engine.GroupFolderProblem(g.Folder) != null || !Groups.Offer("class " + course)) return;
            notify.Raise(ClassPopup(g, () => RunOffThread(files, () =>
            {
                string err = engine.SaveGroup(g);
                if (err == null) err = engine.Answer(file, g, out _);
                if (err != null) Notices.Add(g.Name + " isn't quite ready", err);
            }, Changed)));
        }
        internal static PopupItem ClassPopup(Group g, Action make) => new PopupItem
        {
            Title = "A new class: " + g.Name + "?", Sub = "Its files would go to " + Path.GetFileName(Path.GetDirectoryName(g.Folder)) + " \\ " + Path.GetFileName(g.Folder) + ", this one first.", Seconds = 20, Under = true,
            Buttons = { ("Make the group", true, () => { make(); return "Made. It's on the Folders page"; }), ("No", false, () => null) }, Plain = 1,
        };

        // three files moved by hand the same way: a group for them, offered once
        int movesLooked = -1; bool alikeBusy;
        void OfferMoved()
        {
            if (!engine.St.Popups || alikeBusy || hist.Version == movesLooked) return;
            movesLooked = hist.Version;
            Engine.Proposal p = null; string key = null;
            alikeBusy = true;
            Task.Run(() =>
            {
                try
                {
                    var alike = engine.MovedAlike();
                    if (alike == null) return;
                    key = alike.Value.key;
                    p = engine.Propose(alike.Value.files, System.Threading.CancellationToken.None, Path.GetFileName(alike.Value.folder), alike.Value.folder);
                }
                catch (Exception ex) { Log.Crash(ex); }
            }).ContinueWith(_ => ui?.Post(__ =>
            {
                alikeBusy = false;
                if (p == null || !p.Group.Signs.Any(x => x.Kind != SignKind.Type) || !Groups.Offer(key)) return;
                notify.Raise(new PopupItem
                {
                    Title = "Make a group for " + p.Group.Name + "?", Sub = "You moved " + p.Files.Count + " files there the same way. " + p.Group.Sentence(), Seconds = 20, Under = true,
                    Buttons = { ("Make the group", true, () => { string err = engine.SaveGroup(p.Group); Changed(); return err ?? "Made. It's on the Folders page"; }), ("No", false, () => null) }, Plain = 1,
                });
            }, null));
        }

        // "Wrong place?" on a move a group made: where it goes instead, best guesses first
        string AskPlace(MoveRecord m)
        {
            var others = Groups.Load().List.Where(g => g.Id != Engine.GroupOf(m)?.Id).ToList();
            RunOffThread(undos, () =>
            {
                var f = Groups.Look(m.To, true, others.Any(g => g.Photos));
                others = others.OrderByDescending(g => Groups.FitOf(g, f).Score).ThenByDescending(g => g.IsClass).Take(3).ToList();
            }, () =>
            {
                var item = new PopupItem { Title = "Where does " + m.Name + " go?", Sub = "It moves there, and Refill remembers.", Seconds = 20, Under = true };
                foreach (var g0 in others) { var g = g0; item.Buttons.Add((g.Name, item.Buttons.Count == 0, () => PutRight(m, g))); }
                item.Buttons.Add(("Not in a group", item.Buttons.Count == 0, () => PutRight(m, null)));
                popups.Add(item);
            });
            return null;
        }
        string PutRight(MoveRecord m, Group g)
        {
            string err = null; MoveRecord to = null;
            RunOffThread(undos, () => err = engine.WrongPlace(m, g, out to), () =>
            {
                Changed();
                popups.Add(new PopupItem { Title = err != null ? "Couldn't move it" : g != null ? "Moved to " + g.Name : to != null ? "Moved to " + Folder(to.Kind, to.Custom) : "Put back", Sub = err ?? m.Name, Seconds = err != null ? 8 : 0 });
            });
            return null;
        }

        // A sort that didn't work (a full drive, a file that can't be let go) is tried again later and later instead of every
        // full look: a big file would be copied over and over. The second time in a row he hears about it, once.
        void SortFailed(string path, string stamp, MoveRecord r)
        {
            failed.TryGetValue(path, out var was);
            var now = failed[path] = FailedSort.After(was, stamp, DateTime.UtcNow);
            if (now.Tries != 2) return;
            string why = string.IsNullOrEmpty(r?.Error) ? "Windows wouldn't move it." : char.ToUpperInvariant(r.Error[0]) + r.Error.Substring(1);
            LeftStore.Record(path, File.Exists(path) ? new FileInfo(path).Length : 0, "couldn't be moved: " + why, DateTime.UtcNow);
            if (engine.St.Popups) notify.Raise(new PopupItem { Title = "Couldn't sort " + Path.GetFileName(path), Sub = why + (why.EndsWith(".") ? "" : ".") + " Refill tries again later.", Seconds = 15 });
        }

        internal sealed class FailedSort
        {
            public string Stamp; public int Tries; public DateTime Next;
            // 2, 4, 8... minutes, never more than 6 hours; a file that changed starts over
            public static FailedSort After(FailedSort was, string stamp, DateTime now)
            {
                int n = was != null && was.Stamp == stamp ? was.Tries + 1 : 1;
                return new FailedSort { Stamp = stamp, Tries = n, Next = now.AddMinutes(Math.Min(360, 2 * Math.Pow(2, Math.Min(n - 1, 10)))) };
            }
        }

        // ------------------------------------------------------------ downloads
        // a "couldn't download" popup that stays goes once he tried again or took them off the list; the list is only read when it changed
        DateTime failStamp; HashSet<string> failedNow = new HashSet<string>();
        bool StillFailed(IEnumerable<string> ids)
        {
            var at = File.GetLastWriteTimeUtc(DlStore.FilePath);
            if (at != failStamp) { failedNow = new HashSet<string>(DlStore.Load().Where(x => x.State == "error").Select(x => x.Id)); failStamp = at; }
            return ids.Any(failedNow.Contains);
        }

        volatile bool keepAwake;
        void DownloadsTick()
        {
            Awake.Hold(keepAwake);
            while (dlNews.TryDequeue(out var it)) news.Add(it);
            while (dlNotes.TryDequeue(out var note)) notify.Raise(new PopupItem { Title = "Downloads paused", Sub = note, Seconds = 8 });
            while (dlWhen.TryDequeue(out var when)) AfterQueue(when);
            if (news.Count > 0) { ShowDownloadNews(news); news.Clear(); }
            if (dlWork != null && !dlWork.IsCompleted) return;
            if (!File.Exists(DlStore.FilePath)) return;
            var st = engine.St;
            dlWork = Task.Run(() =>
            {
                try
                {
                    var list = Downloads.Refresh(st, true, out _, out _);
                    if (Downloads.PlaceDue(st, list)) list = DlStore.Load();
                    Downloads.StartDue(st, list);
                    keepAwake = Awake.Wanted(list);
                    if (list.Any(x => x.State == "job")) Downloads.Pump(st);
                    if (list.Any(x => x.Kind == "video")) VideoQueue.Pump(st);
                    if (list.Any(x => x.Kind == "osu")) OsuQueue.Pump(st);
                    Downloads.StartUnpacking(list);
                    if (list.Any(x => x.InAria)) Aria2.GameCheck(st);
                    string full = Downloads.DiskGuard(st, list);
                    if (full != null) dlNotes.Enqueue(full);
                    string due = WhenDone.Due(list);
                    if (due != null) dlWhen.Enqueue(due);
                    foreach (var it in Downloads.TakeUntold()) dlNews.Enqueue(it);
                    // nothing left for aria2: stop it after a while (it starts again with the next download)
                    if (list.Any(x => x.InAria) || st.DlSeed) dlIdleSince = DateTime.UtcNow;
                    else if (DateTime.UtcNow - dlIdleSince > TimeSpan.FromMinutes(3) && Aria2.Ping()) { Aria2.Shutdown(); dlIdleSince = DateTime.UtcNow; }
                }
                catch (Exception ex) { Log.Crash(ex); }
            });
        }
        readonly List<DlItem> news = new List<DlItem>();

        // finished and failed downloads: the notifier decides between one popup per file, one summary for a batch, or none
        void ShowDownloadNews(List<DlItem> items)
        {
            foreach (var it in items) if (it.Kind != "osu") notify.Download(it); else OsuNews(it);
            Changed();   // the window's Downloads page refreshes
        }

        // the sorter may have moved a finished download already: follow it
        string WhereNow(string path)
        {
            if (Paths.Exists(path)) return path;
            var m = hist.All.Where(r => r.State == MoveState.Done && Paths.Same(r.From, path)).OrderByDescending(r => r.When).FirstOrDefault();
            return m != null ? m.To : path;
        }

        static void Changed() => Native.TellChanged();

        string Folder(Kind k, string custom = null) => k == Kind.Custom ? engine.St.FolderName(k, custom) : engine.St.Name(k);

        // ------------------------------------------------------------ popups
        PopupItem MovesPopup(IEnumerable<MoveRecord> recs)
        {
            var list = recs.GroupBy(r => r.Id).Select(g => g.First()).ToList();
            var item = new PopupItem { Moves = list, Kind = "move" };
            if (list.Count == 1)
            {
                var m = list[0];
                item.Title = "Moved " + m.Name + " to " + Folder(m.Kind, m.Custom);
                item.Sub = m.Reason;
            }
            else
            {
                item.Title = "Moved " + list.Count + " files";
                item.Sub = "to " + string.Join(", ", list.Select(m => Folder(m.Kind, m.Custom)).Distinct());
            }
            item.Buttons.Add((list.Count == 1 ? "Undo" : "Undo all", true, () => UndoFromPopup(list)));
            if (list.Count == 1)
                item.Buttons.Add(("Show", false, () => { ShowInFolder(list[0].To); return null; }));
            if (list.Count == 1 && Engine.GroupOf(list[0]) != null) { item.Buttons.Add(("Wrong place?", false, () => AskPlace(list[0]))); item.Plain = 2; item.Under = true; }
            return item;
        }

        // a quick undo answers in the same popup; a big file going back to another drive gets its own popup when it's there
        string UndoFromPopup(List<MoveRecord> list)
        {
            int ok = 0; string err = null; bool slow = false;
            var finished = new System.Threading.ManualResetEventSlim();
            string Result() => ok == list.Count ? (ok == 1 ? "Put back" : "Put " + ok + " files back") : err ?? "Couldn't undo";
            RunOffThread(undos, () =>
            {
                try { foreach (var m in list) { string e = engine.Undo(m.Id); if (e == null) ok++; else err = e; } }
                finally { finished.Set(); }
            }, () =>
            {
                Changed();
                if (slow) popups.Add(new PopupItem { Title = Result(), Sub = list.Count == 1 ? list[0].Name : "", Seconds = err != null ? 8 : 0 });
            });
            if (finished.Wait(400)) return Result();
            slow = true;
            return list.Count == 1 ? "Putting it back…" : "Putting them back…";
        }

        // a file's size and when it was last written: an edit can leave the size as it was
        internal static string Look(string path)
        {
            try { var f = new FileInfo(path); return f.Length + "|" + f.LastWriteTimeUtc.Ticks + "|"; } catch (Exception hid) { Log.Hidden(hid); return "?" + Guid.NewGuid(); }
        }

        internal void DuplicatePopup(string path, Decision d)
        {
            if (!engine.St.Popups) return;
            var item = new PopupItem { Title = Path.GetFileName(path) + " is a copy", Sub = "Same " + d.Why.Substring(5) + ". Left where it is.", Seconds = 8 };
            string asItWas = Look(path) + Look(d.Twin);
            item.Buttons.Add(("Recycle", true, () =>
            {
                // the popup may have been up a while: the sorted copy has to be there still, and this has to be the same file
                try { if (d.Twin == null || !File.Exists(d.Twin) || !File.Exists(path) || Look(path) + Look(d.Twin) != asItWas) return "It changed since, so it stays"; }
                catch (Exception hid) { Log.Hidden(hid); return "Couldn't check it"; }
                var r = new FileOps(engine).Recycle(new[] { path });
                return r.Ok ? "Sent to the Recycle Bin" : "Couldn't recycle it";
            }));
            notify.Raise(item);
        }

        void CheckManualMoves()
        {
            foreach (var (rec, now, g) in engine.FindGroupMoves(TimeSpan.FromDays(14)))
            {
                if (!told.Add("man|" + rec.Id)) continue;
                engine.RecordManual(rec, now, Kind.Custom, g.Name);
                Groups.Taught(new[] { now }, g.Folder);
                Changed();
            }
            foreach (var (rec, now, kind) in engine.FindManualMoves(TimeSpan.FromDays(14)))
            {
                if (!told.Add("man|" + rec.Id)) continue;
                var r = engine.RecordManual(rec, now, kind);
                Changed();
                if (!engine.St.Popups) continue;
                var rule = Engine.SuggestRule(rec, kind);
                if (engine.St.Rules.Any(x => x.BySite == rule.BySite && string.Equals(x.Pattern, rule.Pattern, StringComparison.OrdinalIgnoreCase))) continue;
                var item = new PopupItem { Title = "You moved " + rec.Name + " to " + Folder(kind), Sub = "Always for files " + rule.Describe() + "?", Seconds = 8 };
                item.Buttons.Add(("Always", true, () =>
                {
                    Settings.Change(st => { st.Rules.Add(rule); return true; });
                    Reload();
                    Changed();
                    return "Rule added (Folders page)";
                }));
                notify.Raise(item);
            }
        }

        static void ShowInFolder(string path)
        {
            try { Process.Start(EnginePacks.SystemTool("explorer.exe"), "/select,\"" + path + "\"")?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }

        // links Windows opened with Refill (magnets, .torrent files, web links, .url shortcuts): the Quick Download window, or straight in
        void TakeOpened()
        {
            foreach (var link in OpenWith.Take()) StartDownload(OpenWith.Request(link));
        }

        void StartDownload(DlRequest r)
        {
            if (QuickDl.Worth(engine.St, r) && AskQuick(r)) return;
            var st = engine.St; var ctx = ui;
            Task.Run(() =>
            {
                var res = Downloads.Add(st, r);
                if (res.Error != null) ctx?.Post(__ => notify.Raise(new PopupItem { Title = "Couldn't add " + QuickDl.StartName(r), Sub = res.Error, Kind = "failed" }), null);
            });
        }

        // ------------------------------------------------------------ Downloads history (Settings > Downloads, off by default)
        FileSystemWatcher landedW;
        string landedDir;
        readonly ConcurrentQueue<string> landedEvents = new ConcurrentQueue<string>();
        readonly Dictionary<string, string> landedWait = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // path -> size|write seen last tick

        // its own watcher on the Downloads folder (sorting may be off, or not watching Downloads), only while the switch is on
        void SyncLanded()
        {
            try
            {
                string dir = engine.St.DlHistory ? Paths.Downloads : null;
                if (dir != null && !Directory.Exists(dir)) dir = null;
                if (landedW != null && Paths.Same(landedDir ?? "", dir ?? "")) return;
                if (landedW != null) { landedW.EnableRaisingEvents = false; landedW.Dispose(); landedW = null; }
                landedDir = dir; landedWait.Clear();
                if (dir == null) return;
                landedW = new FileSystemWatcher(dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName, InternalBufferSize = 16384 };
                landedW.Created += (o, e) => landedEvents.Enqueue(e.FullPath);
                landedW.Renamed += (o, e) => landedEvents.Enqueue(e.FullPath);   // a browser's .crdownload / .part gets its real name
                landedW.EnableRaisingEvents = true;
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // a card once the file has stopped growing (the same size twice in a row) and isn't an unfinished download
        void LandedTick()
        {
            while (landedEvents.TryDequeue(out var p)) if (!landedWait.ContainsKey(p)) landedWait[p] = "";
            if (landedWait.Count == 0) return;
            if (!engine.St.DlHistory) { landedWait.Clear(); return; }
            foreach (var p in landedWait.Keys.ToList())
            {
                try
                {
                    var fi = new FileInfo(p);
                    if (!fi.Exists || DlHistory.Skip(p)) { landedWait.Remove(p); continue; }
                    string stamp = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                    if (engine.UnfinishedDownload != null && engine.UnfinishedDownload(p)) { landedWait[p] = ""; continue; }
                    if (landedWait[p] == stamp) { landedWait.Remove(p); DlHistory.Note(p, DateTime.UtcNow); }
                    else landedWait[p] = stamp;
                }
                catch (Exception ex) { landedWait.Remove(p); Log.Crash(ex); }
            }
        }

        // ------------------------------------------------------------ the clipboard catcher (Settings > Downloads, off by default)
        readonly ClipCatch.Seen clipSeen = new ClipCatch.Seen();
        bool clipOn;

        // listen only while the switch is on: off means Refill never even reads the clipboard
        void SyncClip()
        {
            try
            {
                bool want = !Setup.Waiting(engine.St) && (engine.St.ClipCatch || OsuSettings.Load().On);
                if (want && !clipOn) clipOn = Native.AddClipboardFormatListener(msg.Handle);
                else if (!want && clipOn) { Native.RemoveClipboardFormatListener(msg.Handle); clipOn = false; }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void OnClipboard()
        {
            if (OsuClipboard()) return;
            if (!engine.St.ClipCatch) return;
            if (ClipCatch.IsOwnEcho(ClipCatch.OwnerExe(), Application.ExecutablePath)) return;   // Refill's own Copy link / Copy path
            string text;
            try { text = Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch { return; }   // another app still holds it open
            var (link, kind) = ClipCatch.Classify(text);
            if (kind == ClipKind.None || !clipSeen.Fresh(link, DateTime.UtcNow)) return;
            string pour = kind == ClipKind.Video ? PourLink.Find() : null;
            var item = ClipCatch.Offer(kind, link, PourLink.Running() && PourLink.WatchesClipboard(), pour != null, StartDownload, l => PourLink.Send(l, pour), engine.St.VideoLinks == "refill", engine.St.VideoQuality);
            if (item != null) notify.Raise(item);
        }

        // a browser download: the Quick Download window, without Refill's main window. Called on the hand-off's thread.
        // A window already open takes it in its queue ("+1 waiting"), so there is one window, not one per download.
        bool AskQuick(DlRequest r)
        {
            var ctx = ui;
            if (ctx == null) return false;
            ctx.Post(_ =>
            {
                try
                {
                    QuickWindow open;
                    lock (quick) open = quick.LastOrDefault(x => x.Alive);
                    if (open != null)
                    {
                        if (open.Enqueue(r)) { popups.Dodge(); return; }
                        var st0 = engine.St;   // its queue is full: straight in
                        Task.Run(() => Downloads.Add(st0, r));
                        return;
                    }
                    var w = QuickWindow.Open(engine.St, r);
                    lock (quick) quick.Add(w);
                    w.FormClosed += (o, e) => { lock (quick) quick.Remove(w); w.Dispose(); };
                    // a popup never covers it: shown, moved or brought back, the popup at the corner moves out of its way
                    w.LocationChanged += (o, e) => popups.Dodge();
                    w.SizeChanged += (o, e) => popups.Dodge();
                    w.VisibleChanged += (o, e) => popups.Dodge();
                    w.Activated += (o, e) => popups.Dodge();
                    int stack; lock (quick) stack = quick.Count - 1;
                    w.ShowNearCorner(stack);
                    popups.Dodge();
                }
                catch (Exception ex) { Log.Crash(ex); try { Downloads.Add(engine.St, r); } catch (Exception hid) { Log.Hidden(hid); } }
            }, null);
            return true;
        }

        // where the Quick Download windows are (this process's, and the main window's own one): popups keep off them
        List<Rectangle> QuickBounds()
        {
            var list = new List<Rectangle>();
            lock (quick) list.AddRange(quick.Where(x => !x.IsDisposed && x.Visible && x.WindowState != FormWindowState.Minimized).Select(x => x.Bounds));
            list.AddRange(OtherQuickWindows());
            return list;
        }

        // the main window's Quick Download window lives in another Refill process: found by its title and owner
        static IEnumerable<Rectangle> OtherQuickWindows()
        {
            var found = new List<Rectangle>();
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return found;
            try
            {
                using var real = Screens.Real();   // the same pixels as the popups that keep off them
                int me = Process.GetCurrentProcess().Id;
                string exe = Process.GetCurrentProcess().ProcessName;
                IntPtr h = IntPtr.Zero;
                for (int n = 0; n < 20; n++)
                {
                    h = FindWindowEx(IntPtr.Zero, h, null, QuickTitle);
                    if (h == IntPtr.Zero) break;
                    if (!IsWindowVisible(h) || IsIconic(h) || !GetWindowRect(h, out var rc)) continue;
                    GetWindowThreadProcessId(h, out int pid);
                    if (pid == me) continue;   // this process's own are listed already
                    try { using (var p = Process.GetProcessById(pid)) if (!string.Equals(p.ProcessName, exe, StringComparison.OrdinalIgnoreCase)) continue; }
                    catch { continue; }
                    found.Add(Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom));
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return found;
        }
        const string QuickTitle = "New download";   // QuickWindow's Text
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

        // "When the queue finishes": a minute's warning with a button to stop it, then sleep or shut down
        Timer afterQueue;
        void AfterQueue(string what)
        {
            Log.Write("downloads finished: " + WhenDone.Label(what));
            afterQueue?.Dispose();
            bool qbit = false;
            try { qbit = DlStore.Load().Any(x => x.Kind == "qbit" && x.Finished > DateTime.UtcNow.AddHours(-12)); } catch (Exception hid) { Log.Hidden(hid); }
            var item = new PopupItem { Title = "Downloads finished", Sub = (what == "shutdown" ? "The PC shuts down" : "The PC goes to sleep") + " in 1 minute." + (qbit ? " qBittorrent may still be getting a torrent Refill sent it." : ""), Seconds = 60 };
            afterQueue = new Timer { Interval = 60000 };
            afterQueue.Tick += (o, e) =>
            {
                // a download added in that minute, a file still being moved or unpacked: first those, then what he asked for
                List<DlItem> now = DlStore.LoadOrNull();
                if (now == null || now.Any(x => x.Unfinished)) { afterQueue.Stop(); WhenDone.Again(what); Log.Write("after the queue: a new download came, so it waits for that"); return; }
                if (sorting || files.Busy || undos.Busy || Downloads.Unpacking || ConvertHook.Running) { afterQueue.Interval = 5000; return; }
                afterQueue.Stop();
                try
                {
                    if (what == "shutdown") Process.Start(new ProcessStartInfo(EnginePacks.SystemTool("shutdown.exe"), "/s /t 0") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
                    else Application.SetSuspendState(PowerState.Suspend, false, false);
                }
                catch (Exception ex) { Log.Write("after the queue: " + ex.Message); }
            };
            item.Buttons.Add(("Cancel", true, () => { afterQueue?.Stop(); Log.Write("after the queue: cancelled"); return "Cancelled"; }));
            afterQueue.Start();
            notify.Raise(item);
        }

        static float Scale() { try { using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; } catch { return 1f; } }

        static void OpenWindow()
        {
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--from-watcher") { UseShellExecute = false })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }

        // the tray menu's changes: written to settings.ini like the window does, then everyone reads them again
        void EditSettings(Action<Settings> change)
        {
            try { Settings.Change(st => { change(st); return true; }); Changed(); Reload(); }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // Exit in the tray menu: the window (if open) and this watcher both close, as Minibar's Stop does
        static void ExitAll()
        {
            try { Native.CloseRefill(); } catch (Exception hid) { Log.Hidden(hid); }
        }

        protected override void ExitThreadCore()
        {
            timer.Stop(); warm.Dispose();
            try { tray?.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }   // no dead icon left by the clock
            try { finder?.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }
            stopping = true; lanePoll.Stop();
            try { OsuStop(); } catch (Exception hid) { Log.Hidden(hid); }
            // a move in hand gets a moment to finish; a long copy to another drive then stops, which leaves the original where it is
            if (!files.Finish(TimeSpan.FromSeconds(4)) | !undos.Finish(TimeSpan.FromSeconds(1)))
            {
                engine.Stop.Cancel();
                files.Finish(TimeSpan.FromSeconds(30)); undos.Finish(TimeSpan.FromSeconds(30));
            }
            try { api?.Stop(); } catch (Exception hid) { Log.Hidden(hid); }
            try { Downloads.Untell(notify.DropHeld()); notify.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }   // a popup held for company can't show any more: it comes back at the next start
            try { OsuQueue.StopAll(); } catch (Exception hid) { Log.Hidden(hid); }
            try { VideoQueue.StopAll(); } catch (Exception hid) { Log.Hidden(hid); }   // no yt-dlp or ffmpeg outlives Refill; an unfinished video carries on at the next start
            try { if (Aria2.Ping()) Aria2.Shutdown(); } catch (Exception hid) { Log.Hidden(hid); }   // saves the queue so it carries on next time
            try { File.Delete(Aria2.WatcherPidFile); } catch (Exception hid) { Log.Hidden(hid); }
            foreach (var w in watchers) { w.EnableRaisingEvents = false; w.Dispose(); }
            popups.Dispose();
            if (clipOn) try { Native.RemoveClipboardFormatListener(msg.Handle); } catch (Exception hid) { Log.Hidden(hid); }
            if (landedW != null) { landedW.EnableRaisingEvents = false; landedW.Dispose(); }
            msg.DestroyHandle();
            StatusFile.Delete();   // Minibar hides its Refill block once Refill is gone
            base.ExitThreadCore();
        }

        // a hidden top-level window (message-only windows don't get broadcasts) for Exit / Changed
        class MessageWindow : NativeWindow
        {
            readonly Watcher owner;
            public MessageWindow(Watcher w) { owner = w; CreateHandle(new CreateParams { Caption = "Refill watcher" }); }
            protected override void WndProc(ref Message m)
            {
                try
                {
                    if (m.Msg == Native.WM_EXIT && m.Msg != 0) { owner.ExitThread(); return; }
                    if (m.Msg == Native.WM_CHANGED && m.Msg != 0) { if (!Native.FromHere(m.WParam)) owner.Told(); return; }
                    if (m.Msg == Native.WM_MBTHEME && m.Msg != 0) { owner.Reload(); return; }   // Minibar applied a theme to all apps
                    if (m.Msg == Native.WM_OPEN && m.Msg != 0) { owner.TakeOpened(); return; }
                    if (m.Msg == Native.WM_CLIPBOARDUPDATE) { owner.OnClipboard(); return; }
                    if (Native.WokeUp(m)) { owner.watchLost = true; owner.lastScan = DateTime.MinValue; GlassUi.Afresh(); }
                }
                catch (Exception ex) { Log.Crash(ex); }
                base.WndProc(ref m);
            }
        }

        // ------------------------------------------------------------ start with Windows / starting the watcher
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        // HKCU Run value "Refill" = "<this exe>" --watch (the exe's real path, whatever it is called)
        public static void SyncStartup(bool on)
        {
            if (Paths.Trial) return;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) { string v = "\"" + Application.ExecutablePath + "\" --watch"; if (!string.Equals(k.GetValue("Refill") as string, v)) k.SetValue("Refill", v); }
                    else if (k.GetValue("Refill") != null) k.DeleteValue("Refill", false);
                }
                // turned on here after Task Manager turned it off: clear Task Manager's "off" too, or Windows still skips it
                if (on)
                    using (var a = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                        if (a != null && ApprovedOff(a.GetValue("Refill") as byte[])) a.DeleteValue("Refill", false);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // the startup entry, or null when there is none or Task Manager / Settings > Startup turned it off
        public static string StartupEntry()
        {
            try
            {
                using (var a = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                    if (ApprovedOff(a?.GetValue("Refill") as byte[])) return null;
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k?.GetValue("Refill") as string;
            }
            catch { return null; }
        }

        // Task Manager's switch leaves the Run value alone and writes this instead: first byte odd (03) = off, even (02, 06) = on
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        internal static bool ApprovedOff(byte[] v) => v != null && v.Length > 0 && (v[0] & 1) == 1;

        public static bool Running()
        {
            try { using (System.Threading.Mutex.OpenExisting(MutexName)) return true; } catch { return false; }
        }

        public static void EnsureRunning()
        {
            if (Running()) return;
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--watch") { UseShellExecute = false })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }
    }
}
