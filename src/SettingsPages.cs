using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // 2.2.0: Settings in sections. A column of sections (General, Downloads, ...) with a search box over it sits beside Refill's
    // menu, and one section's cards show at a time (a narrow window folds the column into a drop-down at the top). Every row
    // keeps what it did; each now has an (i) that says in one line what it does, and the search looks at names and those lines.
    sealed class SettingEntry
    {
        public string Section, Label, Hidden = "";   // Hidden: more words the search finds it by, not shown on the page
        public Control Row;
        string note = "";
        public string Note { get => Row is PageText t && t.Note != null ? t.Note : note; set => note = value ?? ""; }   // the comment as it reads now
        public string Info => (Note + " " + Hidden).Trim();
    }

    partial class MainWindow
    {
        static readonly string[][] SecDefs =
        {
            new[] { "general", "General" }, new[] { "downloads", "Downloads" }, new[] { "speed", "Speed & Connections" }, new[] { "browser", "Browser & Clipboard" },
            new[] { "convert", "Convert & Engines" }, new[] { "gallery", "Gallery & Player" }, new[] { "search", "Search & Shelf" }, new[] { "appearance", "Appearance" }, new[] { "updates", "Updates" },
        };
        static string SecGlyph(string key)
        {
            switch (key)
            {
                case "general": return Glyphs.Settings;
                case "downloads": return DlGlyph.Down;
                case "speed": return DlGlyph.Speed;
                case "browser": return DlGlyph.Link;
                case "convert": return Glyphs.Convert;
                case "gallery": return Glyphs.Gallery;
                case "search": return "\uE721";
                case "appearance": return Glyphs.Of(Kind.Logos);
                default: return DlGlyph.Retry;
            }
        }

        Panel setHost;
        DarkBox setSearch;
        SectionList secList;
        SectionDrop secDrop;
        Label secEmpty;
        string secKey = "general";
        string curSec = "";   // the section being built
        readonly Dictionary<string, Panel> secPanels = new Dictionary<string, Panel>();
        readonly List<SettingEntry> entries = new List<SettingEntry>();
        HealthCard health;
        EngineList engineList;
        bool settingsReady, built;
        int secBuiltW;   // the width the section's rows were laid out for
        public Panel SectionForTest(string key) => secPanels.TryGetValue(key, out var p) ? p : null;
        public string SectionKeyForTest => secKey;
        public SectionList SectionListForTest => secList;
        public SectionDrop SectionDropForTest => secDrop;
        public DarkBox SettingsSearchForTest => setSearch;
        public Label SettingsEmptyForTest => secEmpty;
        public IReadOnlyList<SettingEntry> SettingEntriesForTest => entries;
        public EngineList EnginesForTest => engineList;
        public Panel SettingsHostForTest => setHost;
        public void SelectSectionForTest(string key, bool animate = false) => SelectSection(key, animate, true);
        public void SearchSettingsForTest(string q) { setSearch.Box.Text = q; }

        // ------------------------------------------------------------ the page
        void BuildSettings()
        {
            settingsReady = false;
            var host = NewPage("Settings", "Everything here takes effect right away.", out _);
            setHost = host;
            secPanels.Clear(); entries.Clear(); dlToggles.Clear(); cvToggles.Clear();
            setContentW = ContentFor(ClientSize).Width;   // the window as it is now, never what a build for another size or zoom left behind
            host.BackColor = Theme.Bg;

            setSearch = new DarkBox(s) { Location = new Point(0, S(72)), Size = new Size(S(210), S(36)) };
            setSearch.Box.HandleCreated += (o, e) => Ux.Cue(setSearch.Box, "Search settings");
            setSearch.Box.TextChanged += (o, e) => ApplySearch(true);
            setSearch.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape && setSearch.Box.Text.Length > 0) { setSearch.Box.Text = ""; e.SuppressKeyPress = true; } };
            host.Controls.Add(setSearch);

            secList = new SectionList(s);
            foreach (var d in SecDefs) secList.Items.Add(new SectionItem { Key = d[0], Title = d[1], Glyph = SecGlyph(d[0]) });
            secList.Picked += i => SelectSection(secList.Items[i].Key, true, true);
            host.Controls.Add(secList);

            secDrop = new SectionDrop(s);
            secDrop.OpenMenu = OpenSectionMenu;
            host.Controls.Add(secDrop);

            secEmpty = Lbl(host, "", 0, S(130), S(300), S(60), Theme.Dim, fBody);
            secEmpty.Visible = false;

            foreach (var d in SecDefs) BuildSection(d[0]);

            // built again (a new theme or text size): the section that was open stays, also one a search led to
            string open = built ? secKey : st.SettingsSection;
            built = true;
            secKey = SecDefs.Any(d => d[0] == open) ? open : "general";
            secList.Snap(Array.FindIndex(SecDefs, d => d[0] == secKey));
            host.Resize += (o, e) => LayoutSettings();
            settingsReady = true;
            SelectSection(secKey, false, false);
            host.VisibleChanged += (o, e) => { if (host.Visible && !host.IsDisposed) { LayoutSettings(); RefreshHealth(); } };
            RefreshStatus();
        }

        // the centred column inside the page (the page itself is as wide as the window's content, so the slim bar sits at the window's edge)
        int setContentW;   // the width of the page's content (the page itself runs on to the window's edge)
        Rectangle SetCol { get { return SettingsColumn(new Rectangle(0, 0, setContentW > 0 ? setContentW : setHost.Width, setHost.Height)); } }
        bool NarrowSettings => setHost != null && SetCol.Width < S(700);

        // the section column (or the drop-down in a narrow window) and the section beside it
        void LayoutSettings()
        {
            if (setHost == null || setHost.IsDisposed || secList == null || setHost.Width <= 0) return;
            var col = SetCol;
            var r = SettingsArea();
            if (setHost.Controls.Count > 1)
            {
                setHost.Controls[0].Left = col.X;
                setHost.Controls[1].SetBounds(col.X, S(39), col.Width, S(28));
            }
            if (NarrowSettings)
            {
                int dropW = Math.Min(S(250), col.Width / 2);
                setSearch.SetBounds(col.X, S(72), Math.Max(S(120), col.Width - dropW - S(10)), S(36));
                secDrop.SetBounds(col.Right - dropW, S(72), dropW, S(36));
                secDrop.Visible = true; secList.Visible = false;
            }
            else
            {
                setSearch.SetBounds(col.X, S(72), S(210), S(36));
                secList.SetBounds(col.X, S(72) + S(50), S(210), secList.ContentHeight);
                secList.Visible = true; secDrop.Visible = false;
            }
            secEmpty.SetBounds(r.X, r.Y + S(12), Math.Max(S(100), r.Width - S(14)), S(60));
            r.Width = Math.Max(1, Math.Min(r.Width, setHost.ClientSize.Width - r.X));   // never past the window's edge
            if (secPanels.TryGetValue(secKey, out var cur) && bars.TryGetValue(cur, out var bar)) bar.Place(r);
        }

        // where the section's cards go, inside the page
        Rectangle SettingsArea()
        {
            var col = SetCol;
            if (NarrowSettings) return new Rectangle(col.X, S(72) + S(50), col.Width, Math.Max(S(100), setHost.Height - S(72) - S(50)));
            int x = col.X + S(210) + S(22);
            return new Rectangle(x, S(72), Math.Max(S(100), col.Right - x), Math.Max(S(100), setHost.Height - S(72)));
        }

        void OpenSectionMenu()
        {
            var m = Menus.Make(s);
            foreach (var it in secList.Items)
            {
                var item = it;
                string t = item.Title + (item.Hits >= 0 ? "   (" + item.Hits + ")" : "");
                m.Item(t, () => SelectSection(item.Key, true, true), s, item.Key == secKey);
            }
            m.Pop();
        }

        // switches the visible section; the kit's page enter (fade and rise) when animations are on
        void SelectSection(string key, bool animate, bool remember) => Trip(() => ToSection(key, animate, remember));
        void ToSection(string key, bool animate, bool remember)
        {
            if (!secPanels.TryGetValue(key, out var np) || setHost == null) return;
            bool changed = key != secKey || !np.Visible;
            secKey = key;
            if (remember && st.SettingsSection != key) { st.SettingsSection = key; Save(false); }
            int idx = Array.FindIndex(SecDefs, d => d[0] == key);
            if (secList.Index != idx) secList.Index = idx;
            secDrop.Title = SecDefs[idx][1]; secDrop.Glyph = SecGlyph(key); secDrop.Invalidate();
            // always said, never asked first: while the page itself is hidden (it is being built again) Visible reads false for every section, and one left on came back on top of the next
            foreach (var kv in secPanels) if (kv.Value != np) kv.Value.Visible = false;
            bool noMatch = secEmpty.Visible && setSearch.Box.Text.Trim().Length > 0 && secList.Items.All(i => i.Hits == 0);
            LayoutSettings();
            np.Visible = !noMatch;
            if (key == "general") RefreshHealth();
            if (key == "convert") engineList?.Reload();
            if (changed && animate && Anim.Enabled && !noMatch && setHost.Visible && (!forTest || FadeForTest)) PageFade.Over(setHost, np, s);
            Highlight(key);
        }

        // ------------------------------------------------------------ rows (round 2: every section is laid out by PageKit)
        PageKit kit;
        PageKit dlKit;   // the Downloads section's, to hide its Undo button
        readonly Dictionary<Panel, PageKit> kits = new Dictionary<Panel, PageKit>();
        public PageKit KitForTest(string key) => secPanels.TryGetValue(key, out var p) && kits.TryGetValue(p, out var k) ? k : null;

        void Reg(string label, string info, Control row) => entries.Add(new SettingEntry { Section = curSec, Label = label ?? "", Note = info, Row = row });

        // a row, noted for the search (the words typed get a marker when it matches)
        PageRow R(string label, string note, params Control[] controls)
        {
            var row = kit.Row(label, note, controls);
            Reg(label, note, row.Text);
            return row;
        }
        // the same with more words for the search to find it by
        PageRow Also(PageRow row, string words) { entries[entries.Count - 1].Hidden = words; return row; }

        // a switch row
        Toggle Sw(string label, string note, bool on, Action<bool> set, List<Toggle> keep = null)
        {
            var t = kit.Switch(on, null);
            t.Text = label;
            if (set != null) t.Changed += () => { set(t.On); };
            keep?.Add(t);
            R(label, note, t);
            return t;
        }

        static Segmented Pick(float scale, int index, Action<int> picked, params string[] items)
        {
            var g = new Segmented(scale, items) { Index = index };
            if (picked != null) g.Picked += picked;
            return g;
        }

        // minus, the value, plus
        Control[] Stepper(string value, int width, Action less, Action more, out Label shown)
        {
            var a = kit.Button("−", less); a.Width = S(40);
            var b = kit.Button("+", more); b.Width = S(40);
            shown = new SLabel { Text = value, Font = fWord, ForeColor = Theme.Text, BackColor = Theme.Bg, Size = new Size(S(width), S(34)), TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false };
            return new Control[] { a, shown, b };
        }

        // a line of words that other code keeps up to date: it shows as the row's comment
        Label NoteOf(PageRow row)
        {
            var l = new Label { Text = row.Note, UseMnemonic = false };
            l.TextChanged += (o, e) => row.Note = l.Text;
            row.Text.Disposed += (o, e) => l.Dispose();
            return l;
        }

        Panel BeginSection(string key)
        {
            curSec = key;
            var area = SettingsArea();   // built at the size it will be shown at, so nothing has to move when it first shows
            var p = new SPanel { BackColor = Theme.Bg, Visible = false, Size = new Size(Math.Max(S(300), area.Width), Math.Max(S(200), area.Height)), Anchor = AnchorStyles.Top | AnchorStyles.Left };
            setHost.Controls.Add(p);
            secPanels[key] = p;
            kit = new PageKit(p, s, S(2));
            kits[p] = kit;
            return p;
        }

        void EndSection(Panel p)
        {
            kit.Done();
            Slim(p);
            bars[p].Place(SettingsArea());   // Slim places it for the whole window; this section is only as wide as its column
            Ux.Dark(p);
            var k = kit;
            // lay the rows out again when the section comes into view (a layout done while hidden could leave a card empty)
            p.VisibleChanged += (o, e) => { if (p.Visible && !p.IsDisposed) { if (curSecOf(p) == "browser") ShowExtension(); k.Layout(); } };
            k.Layout();
        }
        string curSecOf(Panel p) => secPanels.FirstOrDefault(kv => kv.Value == p).Key ?? "";

        // builds (or builds again) one section
        void BuildSection(string key)
        {
            Panel p;
            switch (key)
            {
                case "general": p = SecGeneral(); break;
                case "downloads": p = SecDownloads(); break;
                case "speed": p = SecSpeed(); break;
                case "browser": p = SecBrowser(); break;
                case "convert": p = SecConvert(); break;
                case "gallery": p = SecGallery(); break;
                case "search": p = SecSearch(); break;
                case "appearance": p = SecAppearance(); break;
                default: p = SecUpdates(); break;
            }
            EndSection(p);
        }

        // a section changed for good (a linked folder came or went): build it again where it stands
        void RebuildSection(string key)
        {
            if (!secPanels.TryGetValue(key, out var old) || setHost == null) return;
            bool cur = secKey == key;
            int scroll = -old.AutoScrollPosition.Y;
            entries.RemoveAll(e => e.Section == key);
            if (bars.TryGetValue(old, out var bar)) { bars.Remove(old); try { bar.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } }
            secPanels.Remove(key);
            kits.Remove(old);
            setHost.Controls.Remove(old);
            DisposeTree(old);
            BuildSection(key);
            if (cur)
            {
                var np = secPanels[key];
                LayoutSettings();
                np.Visible = true;
                try { np.AutoScrollPosition = new Point(0, scroll); } catch (Exception hid) { Log.Hidden(hid); }
                Highlight(key);
            }
        }

        // ------------------------------------------------------------ search
        static readonly char[] Sep = { ' ', ',', '.' };
        internal static bool Matches(SettingEntry e, string[] words) => words.All(w => e.Label.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0 || e.Info.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

        // how well a row answers what was typed: 0 the words as typed in its name, 1 all of them in its name, 2 with its comment, 3 with
        // the words it doesn't show; 9 not at all
        internal static int Fit(SettingEntry e, string[] words)
        {
            bool In(string t, string w) => (t ?? "").IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0;
            if (words.Length == 0 || !Matches(e, words)) return 9;
            if (In(e.Label, string.Join(" ", words))) return 0;
            if (words.All(w => In(e.Label, w))) return 1;
            return words.All(w => In(e.Label, w) || In(e.Note, w)) ? 2 : 3;
        }

        // typed: words were just typed, so the section with the best match opens. Otherwise (the page was built again) he stays where he is
        bool searchKept;
        void ApplySearch(bool typed)
        {
            typed &= !searchKept;
            if (setHost == null || secList == null || !settingsReady) return;
            string q = setSearch.Box.Text.Trim();
            var words = q.Split(Sep, StringSplitOptions.RemoveEmptyEntries);
            ClearHighlights();
            if (words.Length == 0)
            {
                foreach (var it in secList.Items) it.Hits = -1;
                secList.Invalidate();
                secEmpty.Visible = false;
                if (secPanels.TryGetValue(secKey, out var cur)) cur.Visible = true;
                LayoutSettings();
                return;
            }
            foreach (var it in secList.Items) it.Hits = entries.Count(e => e.Section == it.Key && Matches(e, words));
            secList.Invalidate();
            if (secList.Items.All(i => i.Hits == 0))
            {
                // nothing anywhere: say so, plainly
                secEmpty.Text = "No settings match “" + q + "”. Try another word, like downloads, folder or speed.";
                secEmpty.Visible = true;
                foreach (var pnl in secPanels.Values) pnl.Visible = false;
                return;
            }
            secEmpty.Visible = false;
            if (typed)
            {
                // the section he is in keeps the page when it has as good a match as any
                int Best(string key) => entries.Where(e => e.Section == key).Select(e => Fit(e, words)).DefaultIfEmpty(9).Min();
                string to = secKey; int best = Best(secKey);
                foreach (var it in secList.Items) { int b = Best(it.Key); if (b < best) { best = b; to = it.Key; } }
                if (to != secKey) { SelectSection(to, true, false); return; }
            }
            if (secPanels.TryGetValue(secKey, out var c2)) c2.Visible = true;
            Highlight(secKey);
        }

        void ClearHighlights()
        {
            foreach (var e in entries) if (e.Row is PageText t && !t.IsDisposed) t.Mark(null, false);
        }

        // the words typed get a soft marker in every row that has them, and the row that answers best is brought into view
        void Highlight(string key)
        {
            ClearHighlights();
            string q = setSearch?.Box.Text.Trim() ?? "";
            var words = q.Split(Sep, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || !secPanels.TryGetValue(key, out var p)) return;
            Control first = null; int best = 9;
            foreach (var e in entries.Where(x => x.Section == key))
            {
                int fit = Fit(e, words);
                if (fit == 9) continue;
                (e.Row as PageText)?.Mark(words, fit == 3 && !words.Any(w => (e.Label + "\n" + e.Note).IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0));
                if (first == null || fit < best) { first = e.Row; best = fit; }   // the rows are noted in the order they stand
            }
            if (key == "gallery") OpenLinkFor(first);
            try { if (first != null && p.Visible) p.ScrollControlIntoView(first); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // ------------------------------------------------------------ the health card
        public void RefreshHealth()
        {
            if (health == null || health.IsDisposed) return;
            var d = new HealthData();
            try
            {
                bool seen = LocalApi.LastSeen(out string br, out DateTime t);
                if (!st.DlBrowser) { d.ExtValue = "Off"; d.ExtNote = "Browser downloads stay in the browser"; }
                else if (!seen) { d.ExtValue = "Not set up"; d.ExtNote = "Add it under Browser & Clipboard"; }
                else { d.ExtValue = "Connected"; d.ExtOk = true; d.ExtNote = br + ", last seen " + AgoText(DateTime.UtcNow - t); }
            }
            catch { d.ExtValue = "Unknown"; }
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(st.DownloadDir)) ?? "";
                if (root.Length > 0 && Directory.Exists(root))
                {
                    var di = new DriveInfo(root);
                    d.Free = di.AvailableFreeSpace; d.Total = di.TotalSize;
                    d.DiskNote = "of " + HealthCard.Gb(di.TotalSize) + " on " + root.TrimEnd('\\');
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            bool installed = Aria2.Installed;
            d.EngineValue = installed ? "Idle" : "Not installed";
            d.EngineNote = installed ? "Starts when a download does" : "Comes with your first download";
            health.Set(d);
            if (!installed || forTest) return;
            // asking aria2 can take a moment: not on the window's thread
            Task.Run(() => Aria2.Ping()).ContinueWith(t =>
            {
                if (IsDisposed || health == null || health.IsDisposed || t.IsFaulted || !t.Result) return;
                int active = dlItems?.Count(i => i.State == "active") ?? 0;
                var nd = health.Data;
                nd.EngineValue = "Running"; nd.EngineOk = true; nd.EngineNote = active == 0 ? "aria2, nothing downloading" : "aria2, " + active + (active == 1 ? " download" : " downloads") + " active";
                health.Set(nd);
            }, UiTasks.Here);
        }

        internal static string AgoText(TimeSpan ago)
        {
            return ago.TotalMinutes < 2 ? "just now" : ago.TotalHours < 1 ? (int)ago.TotalMinutes + " minutes ago"
                : ago.TotalDays < 1 ? ((int)ago.TotalHours == 1 ? "an hour ago" : (int)ago.TotalHours + " hours ago")
                : ((int)ago.TotalDays == 1 ? "yesterday" : (int)ago.TotalDays + " days ago");
        }

        // ------------------------------------------------------------ General
        Panel SecGeneral()
        {
            var p = BeginSection("general");

            kit.Section("Status");
            health = new HealthCard(s);
            kit.Wide(health);
            Reg("Health: download engine, browser extension, free disk space", "Whether the download engine is running, the browser extension has called in, and how much room is left on the downloads drive.", health);
            RefreshHealth();

            kit.Section("Sorting");
            autoT = Sw("Sort new downloads by itself", "Off: Refill only sorts when you ask.", st.On, v => { st.On = v; if (v) st.PausedUntil = DateTime.MinValue; Save(); RefreshStatus(); });
            startT = Sw("Start with Windows", "Sorts even with this window closed.", st.StartWithWindows, v => { st.StartWithWindows = v; Save(); Watcher.SyncStartup(v); });
            trayT = Sw("Show Refill in the tray", "Closing this window keeps it by the clock.", st.Tray, v => { st.Tray = v; Save(); if (v) Watcher.EnsureRunning(); });
            popT = Sw("Show a popup after each move", "With Undo. It waits while a game is full screen.", st.Popups, v => { st.Popups = v; Save(); undoPick.Enabled = v; });
            undoPick = Pick(s, Math.Max(0, Math.Min(4, st.UndoSeconds - 1)), i => { st.UndoSeconds = i + 1; Save(); }, "1s", "2s", "3s", "4s", "5s");
            undoPick.Enabled = st.Popups;
            R("Undo popup stays for", "A ring on the popup counts down.", undoPick);
            double[] steps = { 0.5, 1, 2, 3, 5, 10, 15, 30 };
            R("Wait after a download finishes", "A file has to stop changing for this long first.", Stepper(WaitText(st.WaitMinutes), 110, () => StepWait(steps, -1), () => StepWait(steps, +1), out waitVal));
            var pause = R("Pause", "Stop sorting for an hour, or until you resume.",
                kit.Button("Pause 1 hour", () => { st.PausedUntil = DateTime.UtcNow.AddHours(1); Save(); RefreshStatus(); }),
                kit.Button("Until I resume", () => { st.PausedUntil = DateTime.MaxValue; Save(); RefreshStatus(); }),
                kit.Button("Resume", Resume));
            pauseLbl = NoteOf(pause);

            kit.Section("Refill's files");
            Also(R("Data folder", "Settings, history and logs, in %APPDATA%\\Refill. Refill never deletes your files.",
                kit.Button("Open data folder", () => { Directory.CreateDirectory(Paths.DataDir); OpenPath(Paths.DataDir); })), "settings.ini history.log crash.log errors.log undo");
            return p;
        }

        // ------------------------------------------------------------ Downloads
        Panel SecDownloads()
        {
            var p = BeginSection("downloads");
            dlKit = kit;
            Toggle T(string text, string note, bool on, Action<bool> set) => Sw(text, note, on, v => { set(v); Save(); }, dlToggles);

            kit.Section("Saving");
            var folder = Also(R("Download folder", "",
                kit.Button("Change folder…", () =>
                {
                    string f = FolderPicker.Pick(this, "Save downloads to", st.DownloadDir);
                    if (string.IsNullOrEmpty(f)) return;
                    st.DlFolder = Paths.Same(f, Paths.Downloads) ? "" : f;
                    Save(); ShowDlFolder();
                }),
                kit.Button("Use Downloads", () => { st.DlFolder = ""; Save(); ShowDlFolder(); })), "where finished downloads are saved");
            dlFolderLbl = NoteOf(folder);
            ShowDlFolder();
            T("Ask where to save each new download", "A small window to rename it and pick a folder first.", st.DlQuick, v => st.DlQuick = v);
            int ci = Array.IndexOf(QuickDl.Corners, st.DlQuickCorner);
            R("Window corner", "Where the download window opens.", Pick(s, ci < 0 ? 3 : ci, i => { st.DlQuickCorner = QuickDl.Corners[i]; Save(); }, "Top left", "Top right", "Bottom left", "Bottom right"));
            string[] notifyModes = { "each", "summary", "off" };
            dlNotifyPick = Pick(s, Math.Max(0, Array.IndexOf(notifyModes, st.DlNotifyMode)), i => { st.DlNotifyMode = notifyModes[i]; Save(); }, "Each file", "One summary", "Off");
            R("Notify", "A popup for each file, one for the batch, or none.", dlNotifyPick);
            string[] videoRoutes = { "refill", "pour" };
            dlVideoPick = Pick(s, Math.Max(0, Array.IndexOf(videoRoutes, st.VideoLinks)), i => { st.VideoLinks = videoRoutes[i]; Save(); }, "Download in Refill", "Send to Pour");
            R("Video links", "Links to a video page, like x.com or YouTube.", dlVideoPick);
            string[] unzipModes = { "ask", "always", "never" };
            dlUnzipPick = Pick(s, Math.Max(0, Array.IndexOf(unzipModes, st.DlUnzipMode)), i => { st.DlUnzipMode = unzipModes[i]; Save(); }, "Ask every time", "Always", "Never");
            R("Unzip archives", "Zip, 7z and rar go into a folder beside the archive.", dlUnzipPick);
            T("Put the archive in the Recycle Bin after unpacking", "Only after the files are out. Undo brings it back.", st.DlUnzipRecycle, v => st.DlUnzipRecycle = v);
            int[] days = { 3, 7, 14, 30 };
            int ti = Array.IndexOf(days, st.DlTempDays);
            R("Temporary downloads", "Marked Temporary, they show in Clean up after this.", Pick(s, ti < 0 ? 1 : ti, i => { st.DlTempDays = days[i]; Save(); }, "3 days", "7 days", "14 days", "30 days"));

            kit.Section("Torrents");
            T("Pick files before a torrent starts", "You tick the files you want on the Downloads page.", st.DlPick, v => st.DlPick = v);
            T("Share torrents back while they download", "On: it also shares for an hour after it's done.", st.DlSeed, v => st.DlSeed = v);
            R("Torrent packs", "Many files: one folder for them, or left as they are.", Pick(s, st.DlTorrentSort == "leave" ? 1 : 0, i => { st.DlTorrentSort = i == 1 ? "leave" : "folder"; Save(); }, "One folder", "Leave it"));
            dlDefBtn = kit.Button("Make default", MakeDefault, true);
            dlUndoBtn = kit.Button("Undo", UndoDefault);
            var def = Also(R("Open torrents and magnets", "", dlDefBtn, dlUndoBtn), "Make Refill the default for torrent files and magnet links");
            dlDefNote = NoteOf(def);
            dlTorPick = Pick(s, st.DlTorrents == "qbittorrent" ? 1 : 0, i => { st.DlTorrents = i == 1 ? "qbittorrent" : "refill"; Save(); ShowTorrents(); }, "Refill", "qBittorrent");
            dlTorNote = NoteOf(R("Download them with", "", dlTorPick));
            ShowTorrents();

            // TorBox / Real-Debrid: his own account, his own key (stored encrypted for his Windows account only)
            kit.Section("Debrid service");
            dlDebridPick = Pick(s, st.Debrid == "torbox" ? 1 : st.Debrid == "realdebrid" ? 2 : 0, i => { st.Debrid = i == 1 ? "torbox" : i == 2 ? "realdebrid" : ""; Save(); ShowDebrid(); }, "None", "TorBox", "Real-Debrid");
            R("Service", "Fetches magnets and file-host links faster.", dlDebridPick);
            dlKeyBox = new DarkBox(s) { Size = new Size(S(250), S(36)) };
            dlKeyBox.Box.UseSystemPasswordChar = true;
            dlKeyBox.Box.Text = st.DebridKey;
            dlKeyBox.Box.HandleCreated += (o, e) => Ux.Cue(dlKeyBox.Box, "Your API key");
            dlKeyBox.Box.Leave += (o, e) => { string k = dlKeyBox.Box.Text.Trim(); if (k != st.DebridKey) { st.DebridKey = k; Save(); ShowDebrid(); } };
            var show = kit.Button("Show", () => { dlKeyBox.Box.UseSystemPasswordChar = !dlKeyBox.Box.UseSystemPasswordChar; });
            show.Width = S(70);
            dlTestBtn = new FlatBtn("Save and test", s) { Size = new Size(S(140), S(34)) };
            dlTestBtn.Click += (o, e) => { try { TestDebrid(); } catch (Exception ex) { Log.Crash(ex); } };
            var key = kit.Row("API key", "", dlKeyBox, show);
            Reg("API key", "Your TorBox or Real-Debrid key, kept encrypted.", key.Text);
            dlDebridNote = NoteOf(key);
            R("Check the key", "Saves it and asks the service if it works.", dlTestBtn);
            T("Use it for torrents", "Off: torrents download on this PC.", st.DlDebridTorrents, v => { st.DlDebridTorrents = v; ShowDebrid(); });
            T("Use it for file-host links", "Mega, 1fichier, Rapidgator and the like.", st.DlHosters, v => { st.DlHosters = v; ShowDebrid(); });
            int[] gbs = { 0, 50, 100, 200, 500 };
            int mi = Array.IndexOf(gbs, st.DebridMaxGB);
            R("Biggest to send", "Anything bigger downloads on this PC.", Pick(s, mi < 0 ? 3 : mi, i => { st.DebridMaxGB = gbs[i]; Save(); }, "No limit", "50 GB", "100 GB", "200 GB", "500 GB"));
            int[] mins = { 5, 10, 20, 30, 60 };
            int gi = Array.IndexOf(mins, st.DebridGiveUpMin);
            R("Give up after", "This long with no progress from the service.", Pick(s, gi < 0 ? 1 : gi, i => { st.DebridGiveUpMin = mins[i]; Save(); }, "5 min", "10 min", "20 min", "30 min", "1 hour"));
            R("When it can't get it", "Download it on this PC, or show the error.", Pick(s, st.DebridFallback == "error" ? 1 : 0, i => { st.DebridFallback = i == 1 ? "error" : "self"; Save(); }, "Download it myself", "Show an error"));
            ShowDebrid();

            // smart extras: anything that changes files or speed is off by default
            kit.Section("Smart extras");
            T("Warn before downloading something you already have", "Same name and size in the folder it would go to.", st.DlDupGuard, v => st.DlDupGuard = v);
            T("Tidy download names", "\"report%20final (3).pdf\" becomes \"report final.pdf\".", st.DlCleanNames, v => st.DlCleanNames = v);
            T("Put the date in front of names", "Like \"2026-12-11 report.pdf\".", st.DlCleanDate, v => st.DlCleanDate = v);
            T("Put the site in front of names", "Like \"github.com - report.pdf\".", st.DlCleanSite, v => st.DlCleanSite = v);
            T("Add missing file endings", "A PDF with no ending gets .pdf, then sorts as usual.", st.FixEndings, v => st.FixEndings = v);
            return p;
        }

        // ------------------------------------------------------------ Speed & Connections
        Panel SecSpeed()
        {
            var p = BeginSection("speed");
            kit.Section("Downloading");
            R("At once", "How many run together. The rest wait their turn.", Stepper(st.DlAtOnce.ToString(), 56, () => StepDl(ref st.DlAtOnce, -1, 1, 10, dlAtOnceVal), () => StepDl(ref st.DlAtOnce, +1, 1, 10, dlAtOnceVal), out dlAtOnceVal));
            R("Connections", "Per file. More is faster on most sites.", Stepper(st.DlConnections.ToString(), 56, () => StepDl(ref st.DlConnections, -1, 1, 16, dlConnVal), () => StepDl(ref st.DlConnections, +1, 1, 16, dlConnVal), out dlConnVal));
            int[] mbs = { 0, 1024, 2048, 5120 };
            int di = Array.IndexOf(mbs, st.DlMinFreeMB);
            R("Pause downloads under", "Free space on the drive. They carry on once there's room.", Pick(s, di < 0 ? 2 : di, i => { st.DlMinFreeMB = mbs[i]; Save(); }, "Off", "1 GB", "2 GB", "5 GB"));

            kit.Section("While you play");
            Sw("Slow downloads while a game is full screen", "They go back to full speed after.", st.DlGameThrottle, v => { st.DlGameThrottle = v; Save(); System.Threading.Tasks.Task.Run(() => { try { Aria2.GameCheck(st); } catch (Exception hid) { Log.Hidden(hid); } }); }, dlToggles);
            int[] kbs = { 256, 512, 1024, 5120 };
            int gi = Array.IndexOf(kbs, st.DlGameKB);
            R("Speed then", "The most downloads use meanwhile.", Pick(s, gi < 0 ? 1 : gi, i => { st.DlGameKB = kbs[i]; Save(); }, "256 KB/s", "512 KB/s", "1 MB/s", "5 MB/s"));
            return p;
        }

        // ------------------------------------------------------------ Browser & Clipboard
        Panel SecBrowser()
        {
            var p = BeginSection("browser");
            Toggle T(string text, string note, bool on, Action<bool> set) => Sw(text, note, on, v => { set(v); Save(); }, dlToggles);

            kit.Section("Links");
            T("Catch copied links", "Copy a download link and a popup offers it.", st.ClipCatch, v => st.ClipCatch = v);

            kit.Section("Browser extension");
            var ext = Also(R("Extension", "", dlExtBtn = kit.Button("Get the extension", GetExtension, true)), "Chrome Edge Brave Download with Refill right-click");
            dlExtLbl = NoteOf(ext);
            ShowExtension();
            T("Take downloads from the browser extension", "Only this PC, and only with the pairing code.", st.DlBrowser, v => { st.DlBrowser = v; ShowExtension(); RefreshHealth(); });
            dlCodeLbl = new SLabel { Text = "", Font = fCode, ForeColor = Theme.AccentText, BackColor = Theme.Bg, Size = new Size(S(222), S(34)), TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false };
            var copy = kit.Button("Copy", () => { try { Clipboard.SetText(st.DlToken); } catch (Exception hid) { Log.Hidden(hid); } });
            var fresh = kit.Button("New code", () =>
            {
                using (var d = new DarkConfirm("Make a new pairing code?", "The extension stops working until you paste the new code into it (or get the extension again).", "New code", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                st.DlToken = Settings.NewToken(); Save(); ShowCode();
            });
            copy.Width = S(90); fresh.Width = S(110);
            R("Pairing code", "Paste it into the extension.", dlCodeLbl, copy, fresh);
            ShowCode();
            // some sites stay with the browser (a bank's statements, a site whose files need its own viewer)
            var skip = new DarkBox(s) { Size = new Size(S(340), S(36)) };
            skip.Box.Text = string.Join(", ", st.DlSkipSites);
            skip.Box.HandleCreated += (o, e) => Ux.Cue(skip.Box, "Sites, like mybank.com");
            skip.Box.Leave += (o, e) => { st.DlSkipSites = BrowserKeeps.ParseSites(skip.Box.Text); skip.Box.Text = string.Join(", ", st.DlSkipSites); Save(); };
            R("Let the browser keep downloads from", "Sites like your bank's, with commas between.", skip);
            int[] unders = { 0, 1, 5, 20 };
            int ui = Array.IndexOf(unders, st.DlChromeUnderMB);
            R("Keep small files in the browser", "Files under this size download the usual way.", Pick(s, ui < 0 ? 0 : ui, i => { st.DlChromeUnderMB = unders[i]; Save(); }, "Off", "1 MB", "5 MB", "20 MB"));

            kit.Section("osu! mode");
            var osu = OsuSettings.Load();
            R("osu! mode", "Beatmap and skin links download, replays offer to render.",
                Pick(s, osu.Mode == "on" ? 1 : osu.Mode == "off" ? 2 : 0, i => OsuSettings.Load().Set("mode", i == 1 ? "on" : i == 2 ? "off" : "pour"), "Same as Pour", "On", "Off"));

            kit.Section("Claude");
            Also(R("Claude Desktop", "Lets it add downloads and check on them.", kit.Button("Copy setup", () =>
            {
                try { Clipboard.SetText(Mcp.ConfigSnippet(Application.ExecutablePath)); DarkDialog.Tell(this, "Copied", "Paste it into claude_desktop_config.json (Claude Desktop > Settings > Developer > Edit Config, merge it with any \"mcpServers\" already there), save, and restart Claude Desktop.", s); }
                catch (Exception hid) { Log.Hidden(hid); }
            })), "Copy setup for Claude, config, MCP");
            return p;
        }

        // ------------------------------------------------------------ Convert & Engines
        Panel SecConvert()
        {
            var p = BeginSection("convert");
            Toggle T(string text, string note, bool on, Action<bool> set) => Sw(text, note, on, v => { set(v); Save(); }, cvToggles);

            kit.Section("Converting");
            T("Convert files", "A Convert page, and Convert in right-click menus.",
                st.Cv.On, v =>
                {
                    st.Cv.On = v;
                    if (!v && st.Cv.Explorer) { st.Cv.Explorer = false; ExplorerMenu.Set(false, Application.ExecutablePath); foreach (var t in cvToggles.Where(x => x.Text.StartsWith("Convert with Refill"))) t.On = false; }
                    if (!v && page == ConvertPage) ShowPage(SettingsPage);
                    pillT?.Snap(NavSlot(page));
                    Invalidate();
                });
            T("Convert with Refill in Explorer", "In every file's right-click menu (Show more options).",
                st.Cv.Explorer && st.Cv.On, v =>
                {
                    if (v && !st.Cv.On) { st.Cv.On = true; foreach (var t in cvToggles.Where(x => x.Text == "Convert files")) t.On = true; Invalidate(); }
                    st.Cv.Explorer = v;
                    if (!forTest) ExplorerMenu.Set(v, Application.ExecutablePath);
                });
            T("Use OCR+ for text in pictures", "Tesseract: more languages than Windows, a 50 MB download.",
                st.Cv.UseTesseract, v => st.Cv.UseTesseract = v);
            PageRow lang = null;
            Action showLang = () => lang.Note = st.Cv.OcrLang.Length == 0 ? "The ones Windows uses" : st.Cv.OcrLang;
            lang = R("OCR language", "", kit.Button("Change…", () =>
            {
                var m = Menus.Make(s);
                m.Item("The ones Windows uses", () => { st.Cv.OcrLang = ""; Save(); showLang(); }, s, st.Cv.OcrLang.Length == 0);
                if (st.Cv.UseTesseract)
                {
                    foreach (var l in EnginePacks.TesseractLanguages()) { string tag = l; m.Item(tag, () => { st.Cv.OcrLang = tag; Save(); showLang(); }, s, st.Cv.OcrLang == tag); }
                    // Arabic is a small extra download: say so on the item, and fetch it as soon as it's picked
                    var ara = EnginePacks.Get("ocr-ara");
                    bool araIn = EnginePacks.Ready(ara);
                    m.Item("Arabic and English" + (araIn ? "" : " (downloads " + ara.SizeMB + " MB)"), () =>
                    {
                        st.Cv.OcrLang = "ara+eng"; Save(); showLang();
                        if (!araIn) InstallPacks(EnginePacks.ForOcr("ara+eng"), RefreshEngineRows);
                    }, s, st.Cv.OcrLang == "ara+eng");
                }
                else foreach (var kv in Ocr.WindowsLanguages()) { string tag = kv.Key; m.Item(kv.Value, () => { st.Cv.OcrLang = tag; Save(); showLang(); }, s, st.Cv.OcrLang == tag); }
                m.Pop();
            }));
            Also(lang, "The language Refill reads in pictures and scans");
            showLang();

            kit.Section("Engines");
            engineList = new EngineList(s);
            engineList.Busy = () => cvBusyInstall;
            engineList.Get += EngineGet;
            engineList.Update += EngineUpdate;
            engineList.UpdateAll += EngineUpdateAll;
            engineList.Remove += EngineRemove;
            engineList.GetAll += EngineGetAll;
            kit.Wide(engineList);
            foreach (var r in engineList.Rows) Reg(r.Plain + " " + r.Tech, r.Info, engineList);
            Reg("Engines", "The small programs the converter uses. Each downloads once, when a conversion first needs it. A copy already on this PC (like Pour's ffmpeg or 7-Zip) is used instead.", engineList);
            return p;
        }

        // ------------------------------------------------------------ Gallery & Player (and linked folders)
        Panel SecGallery()
        {
            var p = BeginSection("gallery");
            kit.Section("Gallery and player");
            extPlayerT = Sw("Open media in default player", "Off: videos and songs play inside Refill.", st.ExtPlayer, v => { st.ExtPlayer = v; Save(false); });
            // big update: off by default; the watcher watches the Downloads folder for it only while it is on
            Sw("Downloads history in the Gallery", "Every file that lands in Downloads gets a card.", st.DlHistory, v => { st.DlHistory = v; Save(); }, dlToggles);
            dlUnhideBtn = kit.Button("Show them again", UnhideAll);
            var hidden = Also(R("Hidden cards", "", dlUnhideBtn), "Brings back the Gallery cards you hid. The files were never touched.");
            dlHiddenLbl = NoteOf(hidden);
            UpdateHiddenCards();
            LinkedCards();
            return p;
        }

        // the linked folders: a card to add one, and a card for each
        // each is one closed row until it is pressed; one is open at a time
        sealed class LinkRow { public Label Path; public PageRow Row; public FlatBtn Arrow; public List<PageRow> Inside = new List<PageRow>(); public List<Control> Options = new List<Control>(); public List<(LinkedFolder f, Label note)> Folders = new List<(LinkedFolder, Label)>(); }
        readonly Dictionary<string, LinkRow> linkRows = new Dictionary<string, LinkRow>();
        string linkOpen = "";
        internal void PressLinkForTest(string id) => OpenLink(linkOpen == id ? "" : id);
        internal string LinkOpenForTest => linkOpen;
        internal IEnumerable<PageRow> LinkRowsForTest => linkRows.Values.Select(r => r.Row);

        void OpenLink(string id)
        {
            linkOpen = id ?? "";
            if (!kits.TryGetValue(secPanels["gallery"], out var k)) return;
            k.Together(() =>
            {
                foreach (var kv in linkRows)
                {
                    bool on = kv.Key == linkOpen;
                    foreach (var r in kv.Value.Inside) r.Visible = on;
                    kv.Value.Arrow.Glyph = on ? "\uE70D" : "\uE76C";
                    kv.Value.Arrow.AccessibleName = (on ? "Close " : "Open ") + kv.Value.Row.Name;
                    kv.Value.Arrow.Invalidate();
                }
            });
        }
        // the row a search leads to may be inside a closed folder
        void OpenLinkFor(Control row)
        {
            var at = linkRows.FirstOrDefault(kv => row != null && (kv.Value.Row.Text == row || kv.Value.Inside.Any(r => r.Text == row)));
            if (at.Key != null && at.Key != linkOpen) OpenLink(at.Key);
        }

        void LinkedCards()
        {
            linkRows.Clear();
            kit.Section("Linked folders");
            Also(R("Link a folder", st.Linked.Count == 0 ? "Like your recordings: its files show in the Gallery, never changed." : "Each folder gets its own chip in the Gallery.",
                kit.Button("+ Folder", PickLinkedFolder, true)), "Linked folders subfolders recordings. Shows a folder's files in the Gallery where they are");
            if (!st.Linked.Any(x => x.Id == linkOpen)) linkOpen = "";
            foreach (var lf0 in LinkedFolders.Heads(st.Linked))
            {
                var lf = lf0; var me = new LinkRow(); var all = LinkedFolders.Section(st.Linked, lf);
                void Turn() => OpenLink(linkOpen == lf.Id ? "" : lf.Id);
                me.Arrow = kit.Button("", Turn); me.Arrow.Width = S(40); me.Arrow.Glyph = "\uE76C";
                me.Row = Also(R(lf.Label, Short(lf.Path), me.Arrow), "Linked folder " + string.Join(" ", all.Select(f => f.Path)));
                me.Row.Text.OneLine = true; me.Row.Text.Cursor = Cursors.Hand; me.Row.Text.Click += (o, e) => { try { Turn(); } catch (Exception ex) { Log.Crash(ex); } };
                me.Path = NoteOf(me.Row);
                PageRow In(PageRow r) { r.In = S(20); me.Inside.Add(r); return r; }
                void O(string text, string note, bool on, Action<bool> set)
                {
                    me.Options.Add(Sw(text, note, on, v => { set(v); LinkedFoldersChanged(); }));
                    In(kit.Last);
                }
                if (all.Count > 1)
                    foreach (var f0 in all)
                    {
                        var f = f0;
                        var row = In(R(Path.GetFileName(Paths.Full(f.Path)) is string n && n.Length > 0 ? n : f.Path, Short(f.Path), kit.Button("Take out", () => TakeFromSection(f))));
                        row.Text.OneLine = true;
                        me.Folders.Add((f, NoteOf(row)));
                    }
                In(Also(R("Add another folder", "Shown together, newest first.", kit.Button("+ Folder", () => AddToSectionAsk(lf))), "Several folders in one Gallery section"));
                O("Include subfolders", "Also the files in the folders inside it.", lf.Subfolders, v => lf.Subfolders = v);
                O("Show in the Gallery", "Its own chip in the Gallery.", lf.Gallery, v => lf.Gallery = v);
                var kinds = new MultiPick(s, "Videos", "Images", "Audio", "All files");
                kinds[0] = lf.Videos; kinds[1] = lf.Images; kinds[2] = lf.Audio; kinds[3] = lf.Other;
                kinds.Toggled += i => { lf.Videos = kinds[0]; lf.Images = kinds[1]; lf.Audio = kinds[2]; lf.Other = kinds[3]; LinkedFoldersChanged(); };
                In(R("Show", "Kinds of files the Gallery shows.", kinds));
                me.Options.Add(kinds);
                O("Also on the Downloads chip", "Off, so recordings don't look like downloads.", lf.History, v => lf.History = v);
                me.Options.Add(Sw("Let Refill organise this", "On: files can be moved and renamed, with Undo.", st.OrganiseIds.Contains(lf.Id), v => SetOrganise(lf, v)));
                In(kit.Last);
                In(Also(R("Change it", "The files stay where they are.", kit.Button("Organise…", () => OrganiseMenu(lf)), kit.Button("Rename", () => RenameLinked(lf)), kit.Button("Remove", () => RemoveLinkedAsk(lf))), "Rename Remove Organise linked folder"));
                linkRows[lf.Id] = me;
            }
            OpenLink(linkOpen);
            ShowLinkedState();
        }

        // the line under each folder's name: where it is, how many files, or why it isn't there; a missing folder is greyed out
        void ShowLinkedState()
        {
            string Say1(LinkedFolder f)
            {
                if (LinkIdx.StateOf(f.Id) == LinkedIndex.State.Missing && LinkIdx.Known(f.Id)) return LinkedFolders.WhyMissing(f.Path);
                int n = LinkIdx.Cards(f.Id).Count;
                return LinkIdx.Known(f.Id) ? Count(n) + " · " + Short(f.Path) : "Looking… · " + Short(f.Path);
            }
            string Count(int n) => n + (n == 1 ? " file" : " files");
            foreach (var lf in LinkedFolders.Heads(st.Linked))
            {
                if (!linkRows.TryGetValue(lf.Id, out var row) || row.Path.IsDisposed) continue;
                var all = LinkedFolders.Section(st.Linked, lf);
                bool missing = all.All(f => LinkIdx.StateOf(f.Id) == LinkedIndex.State.Missing && LinkIdx.Known(f.Id));
                string text = all.Count == 1 ? Say1(lf) : Count(LinkIdx.Cards(all).Count) + " · " + string.Join(", ", all.Select(f => Path.GetFileName(Paths.Full(f.Path))));
                if (row.Path.Text != text) row.Path.Text = text;
                foreach (var (f, note) in row.Folders) { string t = Say1(f); if (!note.IsDisposed && note.Text != t) note.Text = t; }
                foreach (var c in row.Options) if (c.Enabled == missing) c.Enabled = !missing;
            }
        }

        void RemoveLinkedAsk(LinkedFolder lf)
        {
            using (var d = new DarkConfirm("Take " + lf.Label + " off the list?", "Refill stops showing it in the Gallery. The folder and every file in it stay exactly where they are.", "Take it off", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            RemoveLinkedFolder(lf);
        }

        void RenameLinked(LinkedFolder lf)
        {
            using (var d = new DarkInput("Rename " + lf.Label, "The name on its Gallery chip. The folder itself keeps its name.", lf.Label, "Rename", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string n = LinkedFolder.Clean(d.Value);
                lf.Name = n.Length > 0 ? n : "";
            }
            LinkedFoldersChanged(true, true);
        }

        void RebuildLinkedRows()
        {
            RebuildSection("gallery");
        }

        // ------------------------------------------------------------ Appearance
        Panel SecAppearance()
        {
            var p = BeginSection("appearance");
            kit.Section("Look");
            // Minibar's "apply themes to all" lands here too (TakeOutsideTheme)
            themePick = Pick(s, Theme.Mode == ThemeMode.Oled ? 1 : 0, i =>
            {
                var m = i == 1 ? ThemeMode.Oled : ThemeMode.Dark;
                // a new theme builds the page again, this picker included: let the click finish first
                if (IsHandleCreated && !forTest) BeginInvoke((Action)(() => { try { SetTheme(m); } catch (Exception ex) { Log.Crash(ex); } }));
                else SetTheme(m);
            }, "Dark", "OLED");
            themeRow = R("Theme", "Dark grey, or pure black.", themePick).Text;

            // Echoa's colour row: the + circle opens Refill's own dark colour picker
            var sw = new SwatchRow(s);
            sw.Width = sw.PreferredWidth;
            Theme.TryHex(st.Accent, out var cur);
            sw.Value = st.Accent.Length == 0 ? Theme.DefaultAccent : cur;
            sw.Picked += c =>
            {
                var oldAccent = Theme.Accent;
                Theme.SetAccent(c);
                RethemeQuick(Theme.P, oldAccent);
                Theme.FreshIcons();   // the logo and the taskbar icon follow the accent too
                st.Accent = c.ToArgb() == Theme.DefaultAccent.ToArgb() ? "" : Theme.Hex(c);
                Save();
                RefreshAll(this);
            };
            string AccentNote() => !GlassUi.Mono ? "Buttons, switches and the icon." : GlassUi.AccentLight ? "Colours the light under the mouse." : "Shows once Accent colour on the glass is on.";
            var accentRow = R("Accent colour", AccentNote(), sw);
            textPick = Pick(s, TextSizeIndex(st.Zoom), i => SetZoom(Settings.TextSizes[i]), "Small", "Normal", "Bigger", "Biggest");
            zoomRow = Also(R("Text size", "How big words and controls are. Ctrl + wheel too.", textPick), "zoom bigger smaller").Text;

            kit.Section("Glass");
            Sw("Liquid glass", "Clear menus and controls. Off: the flat look.", st.Glass, v => { st.Glass = v; GlassChanged(true); });
            if (st.Glass)
            {
                var clear = new Slider(s, st.GlassClarity / 100f) { Size = new Size(S(300), S(32)) };
                clear.Moved += v => { st.GlassClarity = (int)Math.Round(v * 100); GlassChanged(false); };
                clear.Set += v => Save(false);
                R("Glass clarity", "Left: milky. Right: clear.", clear);
                string[] lights = { "soft", "accent", "lens" };
                R("Under the mouse", "What follows the mouse over buttons and rows.", Pick(s, Math.Max(0, Array.IndexOf(lights, st.GlassLight)), i => { st.GlassLight = lights[i]; GlassChanged(false); accentRow.Note = AccentNote(); Save(false); }, "Soft light", "Accent light", "Clear lens"));
                R("Motion", "Lively springs into place, Calm slides.", Pick(s, st.GlassCalm ? 1 : 0, i => { st.GlassCalm = i == 1; GlassChanged(false); Save(false); }, "Lively", "Calm"));
                Sw("Reduce transparency", "Frosts the glass so words are easier to read.", st.GlassReduce, v => { st.GlassReduce = v; GlassChanged(false); Save(false); });
                Sw("Accent colour on the glass", "Off: buttons and switches are off-white.", st.GlassAccent, v => { st.GlassAccent = v; var was = Theme.Accent; st.ToGlass(); RethemeQuick(Theme.P, was); accentRow.Note = AccentNote(); GlassChanged(false); Save(false); Theme.FreshIcons(); });
            }

            kit.Section("Movement and menu");
            smoothT = Sw("Smooth scrolling and animations", "Off: everything jumps straight there.", st.Smooth, v => { st.Smooth = Ux.Smooth = v; Save(false); });
            namesT = Sw("Show page names in the side menu", "Off: the menu folds to its icons.", !st.NavFold, v => FoldNav(!v));
            return p;
        }

        // a glass setting changed: on or off builds the pages again, the rest shows at once
        void GlassChanged(bool look)
        {
            if (!look) { st.ToGlass(); GlassUi.WakeAll(); RefreshAll(this); return; }
            Save();
            BeginInvoke((Action)(() => { try { GlassSwitched(); } catch (Exception ex) { Log.Crash(ex); } }));
        }

        // ------------------------------------------------------------ Updates
        Panel SecUpdates()
        {
            var p = BeginSection("updates");
            kit.Section("Refill " + Application.ProductVersion);
            var news = kit.Button("See what's new", () => OpenPath("https://github.com/iiiPingo/refill/releases"));
            string newer = UpdateCheck.Known(Application.ProductVersion);
            var buttons = newer == null ? new Control[] { news } : new Control[] { news, kit.Button("Get Refill " + newer, () => OpenPath(UpdateCheck.Page), true) };
            Also(R("Updates", "Open Minibar and press Update beside Refill.", buttons), "Version. Refill updates through Minibar");
            Sw("Tell me about new versions", "Asks GitHub once a day.", st.TellNewVersion, v => { st.TellNewVersion = v; Save(); });

            kit.Section("Your data");
            Also(R("Back up", "Settings, rules and history in one file.", kit.Button("Back up…", BackUp), kit.Button("Restore…", Restore)), "Restore. Move to a new PC");

            kit.Section("Help");
            Also(R("Something wrong?", "Version, settings and errors, without keys or passwords.", kit.Button("Copy report", CopyReport)), "Copy report a problem");
            Also(R("Engines", "They update with Refill, on Convert & Engines.", kit.Button("Go to engines", () => SelectSection("convert", true, true))), "Update ready");
            return p;
        }
    }
}
