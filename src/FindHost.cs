using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // messages the window (or anything else) sends the watcher, which owns search, the Shelf and early playback
    static class FindMessages
    {
        public static readonly int Find = Register("Refill.Find.v1");
        public static readonly int Shelf = Register("Refill.Shelf.v1");
        public static readonly int Watch = Register("Refill.Watch.v1");

        public static readonly int ShelfNew = Register("Refill.ShelfNew.v1");   // something was put on it: an open Shelf shows it, a closed one stays closed

        public static void Post(int msg) { if (msg != 0) try { Native.PostMessage(Native.HWND_BROADCAST, msg, IntPtr.Zero, IntPtr.Zero); } catch (Exception hid) { Log.Hidden(hid); } }
        static int Register(string name) { try { return Native.RegisterWindowMessage(Native.Mine + name); } catch { return 0; } }

        // Starts the watcher if it isn't running. Sent the moment the watcher has its window for it: a message posted from then
        // on waits there until the watcher gets to it
        public static void Send(int msg)
        {
            if (msg == 0) return;
            Watcher.EnsureRunning();
            if (Listening) Post(msg);
            else Task.Run(() => { for (int i = 0; i < 400 && !Listening; i++) Thread.Sleep(25); Post(msg); });
        }
        public const string Door = "Refill search";   // the title of that window
        static bool Listening { get { try { return FindWindow(null, Door) != IntPtr.Zero; } catch (EntryPointNotFoundException) { return true; } catch (DllNotFoundException) { return true; } } }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);

        public static void AskFind() => Send(Find);
    }

    // "Alt+Space" as Windows' hotkey modifiers and key
    static class HotKey
    {
        public static readonly string[] Choices = { "Alt+Space", "Ctrl+Space", "Ctrl+Alt+F", "Win+Alt+Space" };

        public static bool Parse(string text, out int mods, out int vk)
        {
            mods = 0; vk = 0;
            foreach (var part in (text ?? "").Split('+').Select(p => p.Trim()))
            {
                switch (part.ToLowerInvariant())
                {
                    case "alt": mods |= 1; break;
                    case "ctrl": mods |= 2; break;
                    case "shift": mods |= 4; break;
                    case "win": mods |= 8; break;
                    default:
                        if (vk != 0 || !Enum.TryParse(part, true, out Keys k) || k == Keys.None || int.TryParse(part, out _)) return false;
                        vk = (int)k;
                        break;
                }
            }
            return mods != 0 && vk != 0;
        }

        // the latest files strip's: none of the search keys, so the two can never be the same
        public static readonly string[] LatestChoices = { "Ctrl+Alt+V", "Ctrl+Alt+L", "Alt+Shift+V", "Win+Alt+V" };

        public static string StateFile => Path.Combine(Paths.DataDir, "find-key.txt");
        public static string LatestStateFile => Path.Combine(Paths.DataDir, "latest-key.txt");
        public static bool Taken(string key, string file = null)
        {
            try { return File.ReadAllText(file ?? StateFile).Trim() == "taken " + key; } catch { return false; }
        }
    }

    // the newest files as the search box last had them, for the first time it opens after a start: that list is up at once
    // while every folder is looked through
    static class FindNew
    {
        const int Keep = 10;
        static string File_ => Path.Combine(Paths.DataDir, "find-new.txt");
        static string wrote;

        public static IEnumerable<FindItem> Of(IEnumerable<FindItem> all) => all.Where(i => !i.IsDir).OrderByDescending(i => i.When);

        public static void Save(List<FindItem> all)
        {
            try
            {
                string text = string.Concat(Of(all).Take(Keep).Select(i => string.Join("\t", i.When.Ticks, i.Size, i.Ticks, i.Linked ? 1 : 0, (i.Site ?? "").Replace('\t', ' '), i.Path) + "\r\n"));
                if (text == wrote) return;
                Directory.CreateDirectory(Paths.DataDir); DataFile.Write(File_, text); wrote = text;
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        public static List<FindItem> Load()
        {
            var list = new List<FindItem>();
            try
            {
                if (!File.Exists(File_)) return list;
                foreach (var line in File.ReadAllLines(File_))
                {
                    var p = line.Split('\t');
                    if (p.Length < 6 || !long.TryParse(p[0], out long when) || !long.TryParse(p[1], out long size) || !long.TryParse(p[2], out long ticks) || !File.Exists(p[5])) continue;
                    list.Add(new FindItem { Path = p[5], Name = Path.GetFileName(p[5]), When = new DateTime(when, DateTimeKind.Utc), Size = size, Ticks = ticks, Linked = p[3] == "1", Site = p[4] });
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return list;
        }
    }

    // lives in the hidden watcher: the hotkey, the search box, the file list, the content index, the Shelf and early playback
    class FindHost : NativeWindow, IDisposable
    {
        public const string InsideOff = "Search inside files too";
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, int mods, int vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

        readonly History hist;
        readonly Action<PopupItem> popup;
        readonly System.Threading.SynchronizationContext ui;
        FindSettings cfg = new FindSettings();
        string registered = "";          // the hotkey now held ("" = none)
        bool synced;
        string complained = "";
        string latestKey = "", latestComplained = "";
        LatestStrip latest;
        PickerJump picker;               // made when first switched on
        internal PickerJump PickerForTest => picker;
        public Func<bool> FullScreen = Native.SomethingFullScreen;
        // tests put their own in place of Windows' two
        internal Func<IntPtr, int, int, int, bool> Take = (h, id, mods, vk) => Environment.OSVersion.Platform == PlatformID.Win32NT && RegisterHotKey(h, id, mods, vk);
        internal Action<IntPtr, int> Give = (h, id) => UnregisterHotKey(h, id);
        FindBox box;
        ShelfForm shelf;
        PeekPlayer peek;

        readonly object gate = new object();
        List<FindItem> items;            // the file list, built when the box opens
        DateTime itemsAt;
        Task<List<FindItem>> building;
        ContentIndex words;              // loaded for a search or a pass, dropped after
        System.Threading.Timer later;    // drops the lists a while after the box closed
        System.Threading.Timer indexTimer;
        CancellationTokenSource indexing;
        bool indexRunning;

        public FindHost(History history, Action<PopupItem> say)
        {
            hist = history; popup = say;
            ui = System.Threading.SynchronizationContext.Current;
            CreateHandle(new CreateParams { Caption = FindMessages.Door });
        }

        protected override void WndProc(ref Message m)
        {
            try
            {
                if (m.Msg == 0x0312) { if ((int)m.WParam == 2) ToggleLatest(); else Toggle(); return; }   // WM_HOTKEY
                if (m.Msg == FindMessages.Find && m.Msg != 0) { Toggle(); return; }
                if (m.Msg == FindMessages.Shelf && m.Msg != 0) { ShowShelf(); return; }
                if (m.Msg == FindMessages.ShelfNew && m.Msg != 0) { if (shelf != null && !shelf.IsDisposed && shelf.Visible) shelf.Reload(); return; }
                if (m.Msg == FindMessages.Watch && m.Msg != 0) { var id = PeekAsk.Take(); if (id != null) Watch(id); return; }
            }
            catch (Exception ex) { Log.Crash(ex); }
            base.WndProc(ref m);
        }

        // ------------------------------------------------------------ settings
        public void Sync()
        {
            var was = cfg;
            bool first = !synced;
            synced = true;
            cfg = FindSettings.Load();
            Register();
            Picker();
            if (!first && cfg.Cleared != was.Cleared)   // cleared while the watcher runs (not running: the file is already gone)
            {
                indexing?.Cancel();
                lock (gate) { words?.Drop(); words = null; }   // a pass still at work can't put it back
                ContentIndex.Delete();
            }
            if (!cfg.Content) { indexing?.Cancel(); indexTimer?.Dispose(); indexTimer = null; lock (gate) words = null; }
            else if (indexTimer == null) indexTimer = new System.Threading.Timer(_ => IndexPass(), null, first ? 45000 : 3000, 15 * 60 * 1000);
            Stale();
        }

        void Register()
        {
            Register(1, cfg.Hotkey ? cfg.Key : "", ref registered, ref complained, HotKey.StateFile, "search");
            Register(2, cfg.Latest && !(cfg.Hotkey && cfg.LatestKey == cfg.Key) ? cfg.LatestKey : "", ref latestKey, ref latestComplained, HotKey.LatestStateFile, "latest files");
        }
        void Picker()
        {
            if (picker == null && !cfg.Picker) return;
            if (picker == null) picker = new PickerJump(hist);
            picker.Set(cfg.Picker, cfg.PickerOff);
        }
        internal void RegisterForTest(FindSettings use) { cfg = use; Register(); }

        void Register(int id, string want, ref string held, ref string told, string file, string what)
        {
            if (want.Length > 0 && want == held) return;
            if (held.Length > 0) Give(Handle, id);
            held = "";
            if (want.Length == 0) { told = ""; State("", file); return; }
            if (!HotKey.Parse(want, out int mods, out int vk)) { Log.Write(what + " key not understood: " + want); State("taken " + want, file); return; }
            if (Take(Handle, id, mods | 0x4000, vk))   // MOD_NOREPEAT
            {
                held = want; told = ""; State("ok " + want, file);
                return;
            }
            State("taken " + want, file);
            if (told == want) return;
            told = want;
            popup?.Invoke(new PopupItem
            {
                Title = want + " is used by another app", Sub = "Pick another " + what + " key in Settings > Search.", Seconds = 15,
                OnClick = () => { try { Settings.Change(x => { x.SettingsSection = "search"; return true; }); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, "--from-watcher") { UseShellExecute = false })?.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } },
            });
        }

        static void State(string text, string file)
        {
            try { Directory.CreateDirectory(Paths.DataDir); DataFile.Write(file, text); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // ------------------------------------------------------------ windows
        static float Scale() { try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; } catch { return 1f; } }

        // once, when the watcher is idle after its start
        public void Warm()
        {
            if (box != null) return;
            new Rehearsal(Scale()).Show();
            Task.Run(() => { FindNew.Load(); FindOpened.Load(); FindQuery.Parse(""); });
        }

        public void Toggle()
        {
            if (box != null && !box.IsDisposed) { box.Close(); return; }
            later?.Dispose(); later = null;
            box = new FindBox(this, Scale());
            box.Place(Screen.FromPoint(Cursor.Position));
            box.Show();
            box.Activate();
            try { Native.SetForegroundWindow(box.Handle); } catch (Exception hid) { Log.Hidden(hid); }
        }

        public void ToggleLatest()
        {
            if (latest != null && !latest.IsDisposed) { latest.Close(); return; }
            if (FullScreen()) return;   // never over a game
            var files = LatestFiles.List(DlStore.Load(), hist.All);
            var screens = Screens.All();
            if (screens.Count == 0) return;
            Point mouse;
            using (Screens.Real()) mouse = Cursor.Position;
            latest = LatestStrip.At_(hist, files, screens, mouse);
            using (Screens.Real()) latest.Show();
            latest.Activate();
            try { Native.SetForegroundWindow(latest.Handle); } catch (Exception hid) { Log.Hidden(hid); }
        }
        internal LatestStrip LatestForTest => latest;

        public void Closed(FindBox b)
        {
            if (box == b) box = null;
            // the words inside files are big and go again; the list of files stays, so the next search has something to show at once
            later?.Dispose();
            later = new System.Threading.Timer(_ => { lock (gate) { if (!indexRunning) words = null; } }, null, 5 * 60 * 1000, Timeout.Infinite);
        }

        public void ShowShelf()
        {
            if (shelf == null || shelf.IsDisposed) shelf = new ShelfForm(hist, Scale());
            shelf.Reload();
            if (!shelf.Visible) shelf.Show();
            if (shelf.WindowState == FormWindowState.Minimized) shelf.WindowState = FormWindowState.Normal;
            shelf.Activate();
            try { Native.SetForegroundWindow(shelf.Handle); } catch (Exception hid) { Log.Hidden(hid); }
        }

        public void Watch(string downloadId)
        {
            if (peek == null) peek = new PeekPlayer(popup, Scale());
            peek.Watch(downloadId);
        }

        // ------------------------------------------------------------ the file list and the results
        public void Stale() { lock (gate) itemsAt = DateTime.MinValue; }

        // wait false: null when there is no list yet (one is being made, and the box asks again when it is there)
        List<FindItem> Items(CancellationToken ct, bool wait = true)
        {
            Task<List<FindItem>> making;
            lock (gate)
            {
                bool old = items == null || DateTime.UtcNow - itemsAt > TimeSpan.FromSeconds(30);
                if (old && building == null)
                {
                    itemsAt = DateTime.UtcNow;
                    building = Task.Run(() =>
                    {
                        List<FindItem> built = null;
                        try { built = FindIndex.Build(Settings.Load(), hist.All.ToList(), DlStore.Load(), CancellationToken.None); }
                        catch (Exception ex) { Log.Crash(ex); }
                        lock (gate) { if (built != null) items = built; building = null; if (itemsAt != DateTime.MinValue) itemsAt = DateTime.UtcNow; }   // fresh from now, not from when it began: a list that takes long would never be done
                        if (built != null) FindNew.Save(built);
                        // the box was showing the older list: show the new one
                        ui?.Post(_ => box?.Ask(), null);
                        return built ?? new List<FindItem>();
                    });
                }
                if (items != null) return items;   // shown at once; the fresh one follows
                making = building;
            }
            if (!wait) return null;
            making.Wait(ct);
            return making.Result;
        }

        ContentIndex Words()
        {
            lock (gate) return words ?? (words = new ContentIndex());
        }

        public List<FindRow> Results(string text, CancellationToken ct, out string status, out string empty)
        {
            var q = FindQuery.Parse(text);
            var all = Items(ct, !q.Empty);
            if (all == null) { all = FindNew.Load(); if (all.Count == 0) all = Items(ct); }
            var opened = FindOpened.Load();
            var rows = new List<FindRow>();
            status = q.FilterText.Length > 0 ? "Showing: " + q.FilterText : "";
            empty = q.Empty ? "Nothing here yet. Files Refill sorts show up as they arrive." : "No file matches. Try fewer words.";

            void Group(string title, IEnumerable<FindHit> hits)
            {
                var list = hits.ToList();
                if (list.Count == 0) return;
                rows.Add(new FindRow { Header = title });
                rows.AddRange(list.Select(h => new FindRow { Hit = h, Sub = Line(h.Item) }));
            }

            if (q.Empty)
            {
                var recent = all.Where(i => opened.ContainsKey(i.Path)).OrderByDescending(i => opened[i.Path].last).Take(5).ToList();
                Group("Opened lately", recent.Select(i => new FindHit { Item = i }));
                Group("New", all.Where(i => !i.IsDir && !recent.Contains(i)).OrderByDescending(i => i.When).Take(10 - recent.Count).Select(i => new FindHit { Item = i }));
                return rows;
            }

            var found = FindRank.Run(all, q, opened, 200, ct);
            var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (found.Count > 0)
            {
                Group("Top hit", found.Take(1));
                Group("Files", found.Skip(1).Where(h => !h.Item.IsDir).Take(q.Terms.Count == 0 ? 30 : 7));
                Group("Folders", found.Skip(1).Where(h => h.Item.IsDir).Take(3));
                foreach (var r in rows.Where(r => r.Hit != null)) shown.Add(r.Path);
            }

            if (cfg.Content && q.Terms.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var byPath = new Dictionary<string, FindItem>(StringComparer.OrdinalIgnoreCase);
                foreach (var i in all) byPath[i.Path] = i;
                var inside = new List<FindHit>();
                foreach (var p in Words().Search(q.Terms, 200))
                    if (!shown.Contains(p) && byPath.TryGetValue(p, out var it) && q.Filters.All(f => f.Passes(it)))
                    {
                        inside.Add(new FindHit { Item = it });
                        if (inside.Count == 8) break;
                    }
                Group("Says it inside", inside);
            }

            if (q.Terms.Count > 0)
            {
                var getting = DlStore.Load().Where(d => d.Unfinished && d.Name.Length > 0 && q.Terms.All(t => d.Name.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0)).Take(3).ToList();
                if (getting.Count > 0)
                {
                    rows.Add(new FindRow { Header = "Still downloading" });
                    rows.AddRange(getting.Select(d => new FindRow { Download = d, Title = d.Name, Sub = Downloads.Describe(d) + (Peek.CanWatch(d) ? " · Enter to watch now" : "") }));
                }
                if (!cfg.Content) rows.Add(new FindRow { Title = InsideOff, Sub = "Off. Refill reads your sorted and linked files on this PC and keeps their words.", Do = () => { } });
            }
            return rows;
        }

        public void TurnContentOn()
        {
            var s = FindSettings.Load();
            s.Content = true;
            s.Save();
            Sync();
        }

        static string Line(FindItem it)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string folder = home.Length > 3 && Paths.Under(it.Folder, home) ? "~" + Paths.Full(it.Folder).Substring(home.TrimEnd('\\').Length) : it.Folder;
            var parts = new List<string> { folder };
            if (!it.IsDir) parts.Add(Fmt.Bytes(it.Size));
            if (it.When.Year > 2000) { var d = it.When.ToLocalTime(); parts.Add(d.Date == DateTime.Today ? "today" : d.Date == DateTime.Today.AddDays(-1) ? "yesterday" : d.ToString(d.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy")); }
            if (it.Site.Length > 0) parts.Add(it.Site);
            if (it.Linked) parts.Add("linked");
            return string.Join(" · ", parts.Where(p => p.Length > 0));
        }

        // ------------------------------------------------------------ moving and putting back
        // done(batch, error) runs on the window's thread and returns false when nobody is there to see it
        public History History => hist;
        public void Move(string path, string dir, Func<string, string, bool> done)
        {
            Task.Run(() =>
            {
                OpResult r;
                try { r = FindActions.Move(hist, new[] { path }, dir); }
                catch (Exception ex) { Log.Crash(ex); r = new OpResult { Errors = { ex.Message } }; }
                string error = r.Errors.FirstOrDefault();
                Native.TellChanged();
                ui?.Post(_ =>
                {
                    if (done(r.Paths.Count > 0 ? r.Batch : null, error)) return;
                    popup?.Invoke(new PopupItem
                    {
                        Title = error == null ? "Moved " + Path.GetFileName(path) : "Couldn't move " + Path.GetFileName(path),
                        Sub = error ?? "Undo it from History.", Seconds = 8,
                    });
                }, null);
            });
        }

        // off the window's thread: putting a big file back on another drive takes a while. done(result) runs on the window's thread
        public void Undo(string batch, Action<OpResult> done)
        {
            Task.Run(() =>
            {
                OpResult r;
                try { r = FileByHand.Undo(hist, batch); }
                catch (Exception ex) { Log.Crash(ex); r = new OpResult { Errors = { ex.Message } }; }
                Native.TellChanged();
                ui?.Post(_ => done(r), null);
            });
        }

        // ------------------------------------------------------------ reading what's inside the files
        void IndexPass()
        {
            lock (gate) { if (indexRunning || !cfg.Content) return; indexRunning = true; }
            var cts = new CancellationTokenSource();
            indexing = cts;
            var photos = cfg.Photos;
            var t = new Thread(() =>
            {
                try
                {
                    if (Native.SomethingFullScreen()) return;
                    var files = FindIndex.Build(Settings.Load(), hist.All.ToList(), null, cts.Token);
                    var index = Words();
                    index.Update(files, photos, () =>
                    {
                        Thread.Sleep(20);   // never more than one file at a time, with a breath between them
                        return !cts.IsCancellationRequested && !Native.SomethingFullScreen();
                    }, cts.Token);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Crash(ex); }
                finally { lock (gate) { indexRunning = false; if (box == null) words = null; } }
            })
            { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Refill content index" };
            t.Start();
        }

        public void Dispose()
        {
            if (registered.Length > 0) UnregisterHotKey(Handle, 1);
            registered = "";
            try { picker?.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }
            indexing?.Cancel();
            indexTimer?.Dispose(); later?.Dispose();
            try { box?.Close(); shelf?.Dispose(); peek?.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }
            try { DestroyHandle(); } catch (Exception hid) { Log.Hidden(hid); }
        }
    }
}
