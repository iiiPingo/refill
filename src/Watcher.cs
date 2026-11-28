using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Refill
{
    // Refill.exe --watch: no window, no tray icon. Watches the folders, sorts finished files, shows the popups.
    // Near-zero work: FileSystemWatcher events wake it; otherwise a cheap 5 s tick and a full look every 2 minutes
    // (events can be dropped). Settings changes from the window arrive as the Refill.Changed.v1 broadcast.
    class Watcher : ApplicationContext
    {
        public const string MutexName = "Local\\Refill.Watcher.v1";
        readonly History hist = new History();
        readonly Engine engine;
        readonly MessageWindow msg;
        readonly Timer timer = new Timer { Interval = 5000 };
        readonly PopupHost popups = new PopupHost();
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        readonly ConcurrentQueue<string> events = new ConcurrentQueue<string>();
        readonly HashSet<string> pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> left = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // path -> size|write when left alone
        readonly HashSet<string> told = new HashSet<string>(StringComparer.OrdinalIgnoreCase);                         // duplicates / manual moves already shown
        DateTime lastScan = DateTime.MinValue, settingsWrite;

        public Watcher()
        {
            hist.Recover();
            engine = new Engine(Settings.Load(), hist, new Snapshot()) { UnfinishedDownload = Fdm.IsUnfinished };
            settingsWrite = Stamp();
            popups.Remake = MovesPopup;
            popups.OpenWindow = OpenWindow;
            msg = new MessageWindow(this);
            Rewatch();
            timer.Tick += (o, e) => { try { Tick(); } catch (Exception ex) { Log.Crash(ex); } StatusFile.Write(engine.St, hist); };
            StatusFile.Write(engine.St, hist);   // Minibar's side menu
            timer.Start();
        }

        static DateTime Stamp() { try { return File.GetLastWriteTimeUtc(Paths.SettingsFile); } catch { return DateTime.MinValue; } }

        // the window saved settings (or someone edited settings.ini): read them again
        public void Reload()
        {
            try
            {
                engine.St = Settings.Load();
                Theme.SetAccent(engine.St.Accent.Length > 0 && Theme.TryHex(engine.St.Accent, out var ac) ? ac : Theme.DefaultAccent);
                Theme.SetMode(Theme.ParseMode(engine.St.Theme));   // popups follow Settings > Theme
                engine.Snap = new Snapshot();     // the window may have added a folder (and its snapshot)
                engine.Sys.Forget();
                settingsWrite = Stamp();
                left.Clear();
                Rewatch();
                lastScan = DateTime.MinValue;     // look again now
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void Rewatch()
        {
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
                    w.Error += (o, e) => lastScan = DateTime.MinValue;    // buffer overflow: do a full look
                    w.EnableRaisingEvents = true;
                    watchers.Add(w);
                }
                catch (Exception ex) { Log.Crash(ex); }
            }
        }

        bool Active => engine.St.On && !engine.St.Paused(DateTime.UtcNow) && !string.IsNullOrWhiteSpace(engine.St.FilesRoot);

        void Tick()
        {
            if (Stamp() != settingsWrite) Reload();
            while (events.TryDequeue(out string p)) pending.Add(p);
            bool full = DateTime.UtcNow - lastScan > TimeSpan.FromMinutes(2);
            if (!Active) { if (full) lastScan = DateTime.UtcNow; return; }
            if (full)
            {
                lastScan = DateTime.UtcNow;
                foreach (var dir in engine.St.WatchedFolders())
                    try { foreach (var f in engine.NewFiles(dir)) pending.Add(f); foreach (var f in engine.NewDirs(dir)) pending.Add(f); } catch (Exception ex) { Log.Crash(ex); }
                CheckManualMoves();
            }
            if (pending.Count == 0) return;

            var moved = new List<MoveRecord>();
            foreach (var p in pending.ToList())
            {
                bool isDir = Directory.Exists(p);
                string parent = Path.GetDirectoryName(Paths.Full(p));
                if ((!isDir && !File.Exists(p)) || !engine.St.WatchedFolders().Any(d => Paths.Same(parent, d))) { pending.Remove(p); continue; }
                var fi = new FileInfo(p);
                var di = new DirectoryInfo(p);
                string stamp = isDir ? "dir|" + di.CreationTimeUtc.Ticks : fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                if (left.TryGetValue(p, out string was) && was == stamp) { pending.Remove(p); continue; }
                // there before setup: only "Sort now" moves it
                if (isDir ? (!engine.St.Types[Kind.Folders].On || !engine.Snap.HasDirs(parent) || engine.Snap.IsOldDir(di)) : engine.Snap.IsOld(fi)) { pending.Remove(p); continue; }

                var d = engine.Evaluate(p, Mode.Auto);
                if (d.Verdict == Verdict.Wait) continue;
                pending.Remove(p);
                if (d.Verdict == Verdict.Leave)
                {
                    left[p] = stamp;
                    if (LeftStore.Worth(d.Why)) LeftStore.Record(p, isDir ? 0 : fi.Length, d.Why, DateTime.UtcNow);
                    if (d.Why.StartsWith("same as ") && told.Add("dup|" + p + "|" + stamp)) DuplicatePopup(p, d.Why);
                    continue;
                }
                var r = engine.Sort(p, d);
                if (r != null && r.State == MoveState.Done) moved.Add(r);
            }
            if (moved.Count > 0)
            {
                Changed();
                if (engine.St.Popups) popups.Add(MovesPopup(moved));
            }
        }

        static void Changed() { try { Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero); } catch { } }

        string Folder(Kind k, string custom = null) => k == Kind.Custom ? engine.St.FolderName(k, custom) : engine.St.Name(k);

        // ------------------------------------------------------------ popups
        PopupItem MovesPopup(IEnumerable<MoveRecord> recs)
        {
            var list = recs.GroupBy(r => r.Id).Select(g => g.First()).ToList();
            var item = new PopupItem { Moves = list };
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
            item.Buttons.Add((list.Count == 1 ? "Undo" : "Undo all", true, () =>
            {
                int ok = 0; string err = null;
                foreach (var m in list) { string e = engine.Undo(m.Id); if (e == null) ok++; else err = e; }
                Changed();
                return ok == list.Count ? (ok == 1 ? "Put back" : "Put " + ok + " files back") : err ?? "Couldn't undo";
            }));
            if (list.Count == 1)
                item.Buttons.Add(("Show", false, () => { ShowInFolder(list[0].To); return null; }));
            return item;
        }

        void DuplicatePopup(string path, string why)
        {
            if (!engine.St.Popups) return;
            var item = new PopupItem { Title = Path.GetFileName(path) + " is a copy", Sub = "Same " + why.Substring(5) + ". Left where it is." };
            item.Buttons.Add(("Recycle", true, () => Native.Recycle(path) ? "Sent to the Recycle Bin" : "Couldn't recycle it"));
            popups.Add(item);
        }

        void CheckManualMoves()
        {
            foreach (var (rec, now, kind) in engine.FindManualMoves(TimeSpan.FromDays(14)))
            {
                if (!told.Add("man|" + rec.Id)) continue;
                var r = engine.RecordManual(rec, now, kind);
                Changed();
                if (!engine.St.Popups) continue;
                var rule = Engine.SuggestRule(rec, kind);
                if (engine.St.Rules.Any(x => x.BySite == rule.BySite && string.Equals(x.Pattern, rule.Pattern, StringComparison.OrdinalIgnoreCase))) continue;
                var item = new PopupItem { Title = "You moved " + rec.Name + " to " + Folder(kind), Sub = "Always for files " + rule.Describe() + "?" };
                item.Buttons.Add(("Always", true, () =>
                {
                    var st = Settings.Load();
                    st.Rules.Add(rule);
                    st.Save();
                    Reload();
                    Changed();
                    return "Rule added (Folders page)";
                }));
                popups.Add(item);
            }
        }

        static void ShowInFolder(string path)
        {
            try { Process.Start("explorer.exe", "/select,\"" + path + "\"")?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }

        static void OpenWindow()
        {
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = false })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
        }

        protected override void ExitThreadCore()
        {
            timer.Stop();
            foreach (var w in watchers) { w.EnableRaisingEvents = false; w.Dispose(); }
            popups.Dispose();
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
                    if (m.Msg == Native.WM_CHANGED && m.Msg != 0) { owner.Reload(); return; }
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
