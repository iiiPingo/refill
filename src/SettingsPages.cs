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
        public string Section, Label, Info;
        public Control Row;
        public Color? Was;   // the colour the row's text had before a search lit it up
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
        bool settingsReady;
        int secBuiltW;   // the width the section's rows were laid out for

        public IEnumerable<Panel> SettingsPanelsForTest => SecDefs.Select(d => secPanels.TryGetValue(d[0], out var p) ? p : null).Where(p => p != null);
        public Panel SectionForTest(string key) => secPanels.TryGetValue(key, out var p) ? p : null;
        public string SectionKeyForTest => secKey;
        public SectionList SectionListForTest => secList;
        public SectionDrop SectionDropForTest => secDrop;
        public DarkBox SettingsSearchForTest => setSearch;
        public Label SettingsEmptyForTest => secEmpty;
        public IReadOnlyList<SettingEntry> SettingEntriesForTest => entries;
        public HealthCard HealthForTest => health;
        public EngineList EnginesForTest => engineList;
        public Panel SettingsHostForTest => setHost;
        public void SelectSectionForTest(string key, bool animate = false) => SelectSection(key, animate, true);
        public void SearchSettingsForTest(string q) { setSearch.Box.Text = q; ApplySearch(); }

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
            setSearch.Box.TextChanged += (o, e) => ApplySearch();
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

            secKey = SecDefs.Any(d => d[0] == st.SettingsSection) ? st.SettingsSection : "general";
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
        void SelectSection(string key, bool animate, bool remember)
        {
            if (!secPanels.TryGetValue(key, out var np) || setHost == null) return;
            bool changed = key != secKey || !np.Visible;
            secKey = key;
            if (remember && st.SettingsSection != key) { st.SettingsSection = key; Save(false); }
            int idx = Array.FindIndex(SecDefs, d => d[0] == key);
            if (secList.Index != idx) secList.Index = idx;
            secDrop.Title = SecDefs[idx][1]; secDrop.Glyph = SecGlyph(key); secDrop.Invalidate();
            foreach (var kv in secPanels) if (kv.Value != np && kv.Value.Visible) kv.Value.Visible = false;
            bool noMatch = secEmpty.Visible && setSearch.Box.Text.Trim().Length > 0 && secList.Items.All(i => i.Hits == 0);
            LayoutSettings();
            np.Visible = !noMatch;
            if (key == "general") RefreshHealth();
            if (key == "convert") engineList?.Reload();
            if (changed && animate && Anim.Enabled && !noMatch && setHost.Visible && (!forTest || FadeForTest)) PageFade.Over(setHost, np, s);
            Highlight(key);
        }

        // ------------------------------------------------------------ the rows: each is also noted for the search
        void Reg(string label, string info, Control row) => entries.Add(new SettingEntry { Section = curSec, Label = label ?? "", Info = info ?? "", Row = row });

        // a switch row: name, (i), and the switch itself (left, like every switch in Refill)
        Toggle Sw(Panel p, int y, int w, string text, string info, bool on)
        {
            var t = new Toggle(text, s) { Location = new Point(0, y), Width = w, Height = S(50), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Info = info };
            t.On = on;
            p.Controls.Add(t);
            Reg(text, info, t);
            return t;
        }

        // the name of a row that has a field after it (a picker, a stepper), with its (i)
        Label FL(Panel p, string text, int y, int h = 36, string info = null)
        {
            if (info == null) Infos.TryGetValue(text, out info);
            var l = Lbl(p, text, 0, y, FieldX - S(26), S(h), Theme.Text, fBody, false);
            l.TextAlign = ContentAlignment.MiddleLeft;
            if (!string.IsNullOrEmpty(info))
            {
                int tw = TextRenderer.MeasureText(text, fBody, Size.Empty, Ux.C).Width;
                var d = new InfoDot(s, info) { Location = new Point(Math.Min(tw + S(8), FieldX - S(26)), y + (S(h) - S(18)) / 2) };
                p.Controls.Add(d);
            }
            Reg(text, info, l);
            return l;
        }

        // a card's title and its line under it
        Label Head(Panel p, int y, int w, string title, string desc, int descH = 22, string extra = null)
        {
            var t = Lbl(p, title, 0, y, w, S(24), Theme.Text, fH2);
            var d = Lbl(p, desc, 0, y + S(26), w, S(descH), Theme.Dim, fSmall);
            Reg(title, desc + " " + extra, t);
            return d;
        }

        Panel BeginSection(string key)
        {
            curSec = key;
            settingsCards.Clear();
            var area = SettingsArea();   // built at the size it will be shown at, so nothing has to move when it first shows
            var p = new SPanel { BackColor = Theme.Bg, Visible = false, Size = new Size(Math.Max(S(300), area.Width), Math.Max(S(200), area.Height)), Anchor = AnchorStyles.Top | AnchorStyles.Left };
            setHost.Controls.Add(p);
            secPanels[key] = p;   // not scrolling yet: the rows are laid out at exactly this width, then EndSection gives it its slim bar
            secBuiltW = Math.Max(S(300), area.Width);
            return p;
        }

        // lays the section's rows out: each group of rows on its own rounded card, long sentences wrapping to what the window allows
        void EndSection(Panel p)
        {
            var area0 = SettingsArea();
            Cardify(p, settingsCards);
            // room under the last card, so its foot (and its shadow of padding) is never cut off at the end of the page
            int foot = p.Controls.Cast<Control>().Max(c => c.Bottom) + S(16) + S(24);
            p.Controls.Add(new SPanel { Bounds = new Rectangle(0, foot, 1, 1), BackColor = Theme.Bg, Anchor = AnchorStyles.Top | AnchorStyles.Left, Enabled = false, TabStop = false });

            // a hint that wraps to more lines (narrow or zoomed window) makes its label taller and moves what's below down,
            // so no sentence is ever cut off with "..."
            var baseTop = p.Controls.Cast<Control>().ToDictionary(c => c, c => c.Top);
            var toggles = p.Controls.OfType<Toggle>().ToArray();
            var notes = p.Controls.OfType<Label>().Where(l => l.TextAlign == ContentAlignment.TopLeft && (l.Anchor & AnchorStyles.Right) != 0 && l.Top >= settingsCards.Min()).ToArray();
            var noteH = notes.ToDictionary(l => l, l => l.Height);
            var growers = toggles.Cast<Control>().Concat(notes).ToArray();
            // pickers keep inside the column: on a narrow or zoomed window their parts get narrower instead of running off the side
            var picks = p.Controls.OfType<Segmented>().Cast<Control>().Concat(p.Controls.OfType<MultiPick>()).ToDictionary(c => c, c => c.Width);
            // a picker that still can't fit beside its label drops under it (a narrow window or a big zoom), and what is below moves down
            int labLeft = p.Controls.OfType<Label>().Where(l => l.Text.Length > 0).Select(l => l.Left).DefaultIfEmpty(0).Min();
            var stack = new List<(Control pick, int left0)>();
            foreach (var pk in picks.Keys)
            {
                if (pk.Left <= labLeft + S(60)) continue;   // stands alone under its heading
                if (!p.Controls.OfType<Label>().Any(l => l.Top == pk.Top && l.Left == labLeft && l.Right <= pk.Left)) continue;
                stack.Add((pk, pk.Left));
            }
            int stackOff = S(34), stackExtra = S(38);
            // each row's width comes from the page (the page's width less the gap the row keeps on its right, which the anchors
            // keep), and a page too narrow to read is left alone (2.0.3: a stale width once made one switch thousands of pixels tall)
            int built = p.Width;   // still exactly the width the rows were made for: nothing has scrolled or stretched yet
            var rightAnch = p.Controls.Cast<Control>().Where(c => (c.Anchor & AnchorStyles.Right) != 0).ToArray();
            var gapR = rightAnch.ToDictionary(c => c, c => built - c.Right);
            var wide = new HashSet<Control>(rightAnch.Where(c => (c.Anchor & AnchorStyles.Left) != 0));
            // from here on the widths are worked out by the pass below, never by anchors: WinForms can anchor a hidden scrolling
            // page against the size it had before, which left its cards wider than the window
            foreach (var c in rightAnch) c.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            // the anchors do this too, but not for a section that is hidden while the window is resized; laying it out by hand is the same sum every time
            int RowWidth(Control c) => Math.Max(S(120), PageRoom(p) - c.Left - gapR[c]);
            bool stacking = false;
            // one pass lays every row out for the room and scroll position it started with; rows moving can change both (the
            // Windows bar comes or goes, a shorter page scrolls back), so it goes round again until they hold still
            Func<bool> pass = () =>
            {
                int scroll0 = p.AutoScrollPosition.Y, room0 = PageRoom(p);
                stacking = true;
                // every row moves in one pass, so the page never scrolls half way through a layout (2.0.3)
                p.SuspendLayout();
                try
                {
                    int scroll = p.AutoScrollPosition.Y;
                    int room = PageRoom(p) - S(18);
                    var stacked = stack.Select(k => room - k.left0 < (k.pick is Segmented sq ? sq.SqueezedWidth : ((MultiPick)k.pick).SqueezedWidth)).ToArray();
                    for (int k = 0; k < stack.Count; k++) stack[k].pick.Left = stacked[k] ? labLeft : stack[k].left0;
                    foreach (var kv in picks) kv.Key.Width = Math.Max(Math.Min(kv.Value, room - kv.Key.Left), kv.Key is Segmented sg ? sg.SqueezedWidth : kv.Key is MultiPick mp ? mp.SqueezedWidth : S(120));
                    var extra = growers.Select(c => c is Toggle t ? Math.Max(0, t.NeededHeight(RowWidth(t)) - S(50)) : Math.Max(0, NoteHeight((Label)c, RowWidth(c)) - noteH[(Label)c])).ToArray();
                    foreach (var c in rightAnch)
                    {
                        if (wide.Contains(c)) c.Width = Math.Max(S(40), PageRoom(p) - c.Left - gapR[c]);
                        else c.Left = PageRoom(p) - gapR[c] - c.Width;
                    }
                    foreach (var kv in baseTop)
                    {
                        int add = 0;
                        for (int i = 0; i < growers.Length; i++) if (kv.Value > baseTop[growers[i]]) add += extra[i];
                        for (int k = 0; k < stack.Count; k++)
                        {
                            if (!stacked[k]) continue;
                            // the (i) after the label stays on the label's line, it isn't the next row
                            bool sameRow = kv.Key is InfoDot && kv.Value >= baseTop[stack[k].pick] && kv.Value < baseTop[stack[k].pick] + S(36);
                            if (kv.Value > baseTop[stack[k].pick] && !sameRow) add += stackExtra;
                            else if (kv.Key == stack[k].pick) add += stackOff;
                        }
                        int i0 = Array.IndexOf(growers, kv.Key);
                        if (i0 >= 0) kv.Key.Height = (kv.Key is Toggle ? S(50) : noteH[(Label)kv.Key]) + extra[i0];
                        if (i0 >= 0 && wide.Contains(kv.Key)) kv.Key.Width = RowWidth(kv.Key);
                        kv.Key.Top = kv.Value + add + scroll;
                    }
                }
                finally { p.ResumeLayout(true); stacking = false; }
                return p.AutoScrollPosition.Y == scroll0 && PageRoom(p) == room0;
            };
            Action restack = () =>
            {
                if (stacking || p.IsDisposed || p.Width < S(320)) return;
                for (int n = 0; n < 4 && !pass(); n++) { }
                p.Invalidate(true);
            };
            Slim(p);
            bars[p].Place(area0);   // Slim places it for the whole window; this section is only as wide as its column
            Ux.Dark(p);
            p.Resize += (o, e) => restack();
            p.ClientSizeChanged += (o, e) => restack();   // the slim bar's page grows and shrinks by the Windows bar's width as it scrolls or not
            // lay the rows out again when the section comes into view (a layout done while hidden could leave a card empty)
            p.VisibleChanged += (o, e) => { if (p.Visible && !p.IsDisposed) { if (curSecOf(p) == "browser") ShowExtension(); restack(); } };
            restack();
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

        void ApplySearch()
        {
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
            int here = secList.Items.First(i => i.Key == secKey).Hits;
            if (here == 0)
            {
                var first = secList.Items.FirstOrDefault(i => i.Hits > 0);
                if (first != null) { secEmpty.Visible = false; SelectSection(first.Key, true, false); return; }
                // nothing anywhere: say so, plainly
                secEmpty.Text = "No settings match “" + q + "”. Try another word, like downloads, folder or speed.";
                secEmpty.Visible = true;
                foreach (var pnl in secPanels.Values) pnl.Visible = false;
                return;
            }
            secEmpty.Visible = false;
            if (secPanels.TryGetValue(secKey, out var c2)) c2.Visible = true;
            Highlight(secKey);
        }

        void ClearHighlights()
        {
            foreach (var e in entries) if (e.Was.HasValue) { try { e.Row.ForeColor = e.Was.Value; e.Row.Invalidate(); } catch (Exception hid) { Log.Hidden(hid); } e.Was = null; }
        }

        // the rows that match light up in the accent, and the first one is brought into view
        void Highlight(string key)
        {
            ClearHighlights();
            string q = setSearch?.Box.Text.Trim() ?? "";
            var words = q.Split(Sep, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || !secPanels.TryGetValue(key, out var p)) return;
            Control first = null;
            foreach (var e in entries.Where(x => x.Section == key && Matches(x, words)))
            {
                e.Was = e.Row.ForeColor;
                e.Row.ForeColor = Theme.AccentText;
                e.Row.Invalidate();
                if (first == null || e.Row.Top < first.Top) first = e.Row;
            }
            try { if (first != null && p.Visible) p.ScrollControlIntoView(first); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // ------------------------------------------------------------ what each row does, one plain line (rows that have a field after them)
        static readonly Dictionary<string, string> Infos = new Dictionary<string, string>
        {
            ["Undo popup stays for"] = "How long the Undo popup waits in the corner. A ring on it counts down.",
            ["Wait after a download finishes"] = "Refill waits until a file has stopped changing for this long before it moves it.",
            ["Accent colour"] = "The colour of buttons, switches and highlights. Refill's icon follows it.",
            ["Glass clarity"] = "Left: milky glass. Right: clear glass that shows more of what is under it.",
            ["Under the mouse"] = "What follows the mouse over buttons and rows.",
            ["Motion"] = "Lively: things spring into place. Calm: they slide there without bouncing.",
            ["Zoom"] = "Makes everything in Refill bigger or smaller.",
            ["Window corner"] = "Where the small download window opens, on the screen Refill was last on. You can drag it anywhere after.",
            ["Notify"] = "One summary: files that finish together, or started together, make one popup that names any failure. Each file: a popup per file. Off: none.",
            ["Video links"] = "A link to a video page (x.com, YouTube...). Download in Refill gets the video here, with a quality choice. Send to Pour hands the link to Pour.",
            ["Unzip archives"] = "Zip, 7z and rar downloads. Ask: the small download window has an Unzip when done switch. The files go in a new folder next to the archive.",
            ["Temporary downloads"] = "Downloads you mark Temporary show up in Clean up after this long.",
            ["Biggest to send"] = "Anything bigger goes straight to aria2: a torrent over P2P, a file-host link from the site. No limit sends everything.",
            ["Give up after"] = "How long the service can show no progress before Refill takes it off there and downloads it itself.",
            ["When it can't get it"] = "Download it myself: aria2 takes over. Show an error: the row fails and you decide. Going over your size limit always downloads it on this PC.",
            ["Torrent packs"] = "One folder: a torrent with many files goes to the folder of its main type, for example Videos, kept together. Leave it: the files stay where the torrent put them.",
            ["Speed then"] = "The speed downloads drop to while a game or video is full screen.",
            ["Pause downloads under"] = "Downloads pause when the drive has less free space than this, so they don't fail half way. They carry on once there's room.",
            ["At once"] = "How many downloads run together; the rest wait their turn.",
            ["Connections"] = "Connections per file. More is faster on most sites; new downloads use it.",
            ["Download them with"] = "Which program downloads torrents and magnets: Refill itself, or qBittorrent if it's installed.",
            ["Pairing code"] = "The code that links the browser extension to this Refill. Only this PC can use it.",
            ["Let the browser keep downloads from"] = "Sites listed here stay with the browser, like a bank's statements or a site whose files need its own viewer.",
            ["and files smaller than"] = "The extension leaves files under this size to the browser, so they download the usual way.",
            ["Show"] = "Which kinds of files this folder shows in the Gallery.",
            ["Theme"] = "Dark, OLED or Light. The change shows at once.",
        };

        // ------------------------------------------------------------ General
        Panel SecGeneral()
        {
            var p = BeginSection("general");
            int y = S(2), w = p.Width - S(14);

            Card(y);
            health = new HealthCard(s) { Location = new Point(0, y), Width = w, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            p.Controls.Add(health);
            Reg("Health: download engine, browser extension, free disk space", "Whether the download engine is running, the browser extension has called in, and how much room is left on the downloads drive.", health);
            y += S(110);
            RefreshHealth();

            Card(y);
            autoT = Sw(p, y, w, "Sort new downloads by itself", "Off: Refill only sorts when you ask, with Sort a folder… or Sort now.", st.On);
            autoT.Changed += () => { st.On = autoT.On; if (st.On) st.PausedUntil = DateTime.MinValue; Save(); RefreshStatus(); };
            y += S(58);
            startT = Sw(p, y, w, "Start with Windows", "Starts Refill's hidden watcher at sign-in, so downloads get sorted with this window closed.", st.StartWithWindows);
            startT.Changed += () => { st.StartWithWindows = startT.On; Save(); Watcher.SyncStartup(st.StartWithWindows); };
            y += S(58);
            trayT = Sw(p, y, w, "Show Refill in the tray", "An icon by the clock to open Refill, pause or exit. Closing this window keeps it there.", st.Tray);
            trayT.Changed += () => { st.Tray = trayT.On; Save(); if (st.Tray) Watcher.EnsureRunning(); };
            y += S(58);
            popT = Sw(p, y, w, "Show a popup after each move", "\"Moved X to Logos\" with Undo. It never takes focus and waits while a game is fullscreen.", st.Popups);
            popT.Changed += () => { st.Popups = popT.On; Save(); undoPick.Enabled = st.Popups; };
            y += S(58);
            FL(p, "Undo popup stays for", y);
            undoPick = new Segmented(s, "1s", "2s", "3s", "4s", "5s") { Location = new Point(FieldX, y) };
            undoPick.Size = new Size(S(58) * 5 + S(8), S(36));
            undoPick.Index = Math.Max(0, Math.Min(4, st.UndoSeconds - 1));
            undoPick.Enabled = st.Popups;
            undoPick.Picked += i => { st.UndoSeconds = i + 1; Save(); };
            p.Controls.Add(undoPick);
            undoPick.BringToFront();
            y += S(56);
            double[] steps = { 0.5, 1, 2, 3, 5, 10, 15, 30 };
            FL(p, "Wait after a download finishes", y, 32);
            Btn(p, "−", FieldX, y, S(40), () => StepWait(steps, -1));
            waitVal = Lbl(p, WaitText(st.WaitMinutes), FieldX + StepGap, y, S(120), S(32), Theme.Text, fBody, false);
            waitVal.TextAlign = ContentAlignment.MiddleCenter;
            Btn(p, "+", FieldX + StepGap + S(120) + S(4), y, S(40), () => StepWait(steps, +1));
            y += S(56);

            Card(y);
            Lbl(p, "Pause", 0, y, w, S(24), Theme.Text, fH2);
            pauseLbl = Lbl(p, "", 0, y + S(26), w, S(22), Theme.Dim, fSmall);
            Reg("Pause", "Stop sorting for an hour, or until you resume.", pauseLbl);
            y += S(54);
            Btn(p, "Pause 1 hour", 0, y, S(140), () => { st.PausedUntil = DateTime.UtcNow.AddHours(1); Save(); RefreshStatus(); });
            Btn(p, "Pause until I resume", S(150), y, S(190), () => { st.PausedUntil = DateTime.MaxValue; Save(); RefreshStatus(); });
            Btn(p, "Resume", S(350), y, S(110), Resume);
            y += S(62);

            Card(y);
            Head(p, y, w, "Refill's own files", "", 40, "settings.ini, history.log and crash.log are kept in the Refill folder in %APPDATA%. Open the data folder.");
            // the line under the title keeps its words (they say where the files are and that nothing of yours is deleted)
            p.Controls.OfType<Label>().Last().Text = "settings.ini, history.log (your newest 5,000 moves, used by Undo; older ones are in history-old.log), crash.log and errors.log are in %APPDATA%\\Refill. Refill never deletes your files; it only moves them.";
            y += S(74);
            Btn(p, "Open data folder", 0, y, S(160), () => { Directory.CreateDirectory(Paths.DataDir); OpenPath(Paths.DataDir); });
            return p;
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

        // ------------------------------------------------------------ Downloads
        Panel SecDownloads()
        {
            var p = BeginSection("downloads");
            int y = S(2), w = p.Width - S(14);
            Toggle T(string text, string info, bool on, Action<bool> set)
            {
                var t = Sw(p, y, w, text, info, on);
                t.Changed += () => { set(t.On); Save(); };
                dlToggles.Add(t);
                y += S(58);
                return t;
            }

            Card(y);
            dlFolderLbl = Head(p, y, w, "Downloads", "", 22, "Where finished downloads are saved, and how new ones start.");
            y += S(54);
            Btn(p, "Change folder…", 0, y, S(160), () =>
            {
                string f = FolderPicker.Pick(this, "Save downloads to", st.DownloadDir);
                if (string.IsNullOrEmpty(f)) return;
                st.DlFolder = Paths.Same(f, Paths.Downloads) ? "" : f;
                Save(); ShowDlFolder();
            });
            Btn(p, "Use Downloads", S(168), y, S(150), () => { st.DlFolder = ""; Save(); ShowDlFolder(); });
            y += S(50);
            ShowDlFolder();
            T("Ask where to save each new download", "A small window lets you rename it, pick a folder and say whether Refill sorts it, for browser downloads and pasted links. Off: they start straight away.", st.DlQuick, v => st.DlQuick = v);
            FL(p, "Window corner", y);
            var cornerPick = new Segmented(s, "Top left", "Top right", "Bottom left", "Bottom right") { Location = new Point(FieldX, y) };
            int ci = Array.IndexOf(QuickDl.Corners, st.DlQuickCorner); cornerPick.Index = ci < 0 ? 3 : ci;
            cornerPick.Picked += i => { st.DlQuickCorner = QuickDl.Corners[i]; Save(); };
            p.Controls.Add(cornerPick); cornerPick.BringToFront();
            y += S(50);
            FL(p, "Notify", y);
            string[] notifyModes = { "each", "summary", "off" };
            var notifyPick = new Segmented(s, "Each file", "One summary", "Off") { Location = new Point(FieldX, y) };
            notifyPick.Index = Math.Max(0, Array.IndexOf(notifyModes, st.DlNotifyMode));
            notifyPick.Picked += i => { st.DlNotifyMode = notifyModes[i]; Save(); };
            p.Controls.Add(notifyPick); notifyPick.BringToFront();
            dlNotifyPick = notifyPick;
            y += S(50);
            FL(p, "Video links", y);
            string[] videoRoutes = { "refill", "pour" };
            var videoPick = new Segmented(s, "Download in Refill", "Send to Pour") { Location = new Point(FieldX, y) };
            videoPick.Index = Math.Max(0, Array.IndexOf(videoRoutes, st.VideoLinks));
            videoPick.Picked += i => { st.VideoLinks = videoRoutes[i]; Save(); };
            p.Controls.Add(videoPick); videoPick.BringToFront();
            dlVideoPick = videoPick;
            y += S(50);
            FL(p, "Unzip archives", y);
            var unzipPick = new Segmented(s, "Ask every time", "Always", "Never") { Location = new Point(FieldX, y) };
            string[] unzipModes = { "ask", "always", "never" };
            unzipPick.Index = Math.Max(0, Array.IndexOf(unzipModes, st.DlUnzipMode));
            unzipPick.Picked += i => { st.DlUnzipMode = unzipModes[i]; Save(); };
            p.Controls.Add(unzipPick); unzipPick.BringToFront();
            dlUnzipPick = unzipPick;
            y += S(50);
            T("Put the archive in the Recycle Bin after unpacking", "Only after the files are out. Undo on the download brings the archive back.", st.DlUnzipRecycle, v => st.DlUnzipRecycle = v);
            FL(p, "Temporary downloads", y);
            var tempPick = new Segmented(s, "3 days", "7 days", "14 days", "30 days") { Location = new Point(FieldX, y) };
            int[] days = { 3, 7, 14, 30 };
            int ti = Array.IndexOf(days, st.DlTempDays); tempPick.Index = ti < 0 ? 1 : ti;
            tempPick.Picked += i => { st.DlTempDays = days[i]; Save(); };
            p.Controls.Add(tempPick); tempPick.BringToFront();
            y += S(54);

            Card(y);
            Head(p, y, w, "Torrents", "How torrents are picked and shared.");
            y += S(56);
            T("Pick files before a torrent starts", "A torrent with several files waits on the Downloads page until you tick the ones you want. Off: it gets them all.", st.DlPick, v => st.DlPick = v);
            T("Share torrents back while they download", "Off: Refill stops sharing a torrent the moment it's done. On: it keeps sharing for an hour after, which helps others.", st.DlSeed, v => st.DlSeed = v);
            FL(p, "Torrent packs", y);
            var packPick = new Segmented(s, "One folder", "Leave it") { Location = new Point(FieldX, y) };
            packPick.Index = st.DlTorrentSort == "leave" ? 1 : 0;
            packPick.Picked += i => { st.DlTorrentSort = i == 1 ? "leave" : "folder"; Save(); };
            p.Controls.Add(packPick); packPick.BringToFront();
            y += S(54);

            // smart extras: anything that changes files or speed is off by default
            Card(y);
            Head(p, y, w, "Smart extras", "Small helpers. The ones that change files or slow things down start off.");
            y += S(56);
            T("Warn before downloading something you already have", "The Ask window says \"You already have this in X\" when a file with the same name and size is in that folder or where Refill sorts it.", st.DlDupGuard, v => st.DlDupGuard = v);
            T("Tidy download names", "\"report%20final (3).pdf\" becomes \"report final.pdf\". Programs keep their name.", st.DlCleanNames, v => st.DlCleanNames = v);
            T("Put the date in front of names", "\"2026-12-11 report.pdf\", so downloads line up by day.", st.DlCleanDate, v => st.DlCleanDate = v);
            T("Put the site in front of names", "\"github.com - report.pdf\", so you know where it came from.", st.DlCleanSite, v => st.DlCleanSite = v);
            T("Add missing file endings", "A file that arrives with no ending gets the one its contents show (a PDF gets .pdf), then sorts as usual.", st.FixEndings, v => st.FixEndings = v);
            y += S(4);

            // torrents and magnets: Refill opens them (Make default), and Refill or qBittorrent downloads them
            Card(y);
            dlDefNote = Head(p, y, w, "Torrents and magnets", "", 36, "Make Refill open torrent files and magnet links, and choose what downloads them.");
            y += S(66);
            dlDefBtn = Btn(p, "Make default", 0, y, S(150), MakeDefault, true);
            dlUndoBtn = Btn(p, "Undo", S(160), y, S(90), UndoDefault);
            y += S(52);
            FL(p, "Download them with", y);
            dlTorPick = new Segmented(s, "Refill", "qBittorrent") { Location = new Point(FieldX, y) };
            dlTorPick.Index = st.DlTorrents == "qbittorrent" ? 1 : 0;
            dlTorPick.Picked += i => { st.DlTorrents = i == 1 ? "qbittorrent" : "refill"; Save(); ShowTorrents(); };
            p.Controls.Add(dlTorPick);
            dlTorPick.BringToFront();
            y += S(44);
            dlTorNote = Lbl(p, "", 0, y, w, S(36), Theme.Dim, fSmall);
            y += S(46);
            ShowTorrents();

            // TorBox / Real-Debrid: his own account, his own key (stored encrypted for his Windows account only)
            Card(y);
            Head(p, y, w, "Debrid service", "TorBox or Real-Debrid fetch magnets and file-host links, then Refill downloads the result fast. Too big or refused: Refill downloads it itself.", 36);
            y += S(66);
            dlDebridPick = new Segmented(s, "None", "TorBox", "Real-Debrid") { Location = new Point(0, y) };
            dlDebridPick.Index = st.Debrid == "torbox" ? 1 : st.Debrid == "realdebrid" ? 2 : 0;
            dlDebridPick.Picked += i => { st.Debrid = i == 1 ? "torbox" : i == 2 ? "realdebrid" : ""; Save(); ShowDebrid(); };
            p.Controls.Add(dlDebridPick);
            dlDebridPick.BringToFront();
            y += S(46);
            dlKeyBox = new DarkBox(s) { Location = new Point(0, y), Size = new Size(w - S(220), S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            dlKeyBox.Box.UseSystemPasswordChar = true;
            dlKeyBox.Box.Text = st.DebridKey;
            dlKeyBox.Box.HandleCreated += (o, e) => Ux.Cue(dlKeyBox.Box, "Your API key");
            dlKeyBox.Box.Leave += (o, e) => { string k = dlKeyBox.Box.Text.Trim(); if (k != st.DebridKey) { st.DebridKey = k; Save(); ShowDebrid(); } };
            p.Controls.Add(dlKeyBox);
            dlTestBtn = Btn(p, "Save and test", w - S(210), y + S(2), S(140), TestDebrid, false, true);
            Btn(p, "Show", w - S(62), y + S(2), S(62), () => { dlKeyBox.Box.UseSystemPasswordChar = !dlKeyBox.Box.UseSystemPasswordChar; }, false, true);
            y += S(42);
            dlDebridNote = Lbl(p, "", 0, y, w, S(36), Theme.Dim, fSmall);
            y += S(42);
            T("Use it for torrents", "Magnets and torrent files are fetched by the service. Off: they download on this PC with aria2.", st.DlDebridTorrents, v => { st.DlDebridTorrents = v; ShowDebrid(); });
            T("Use it for file-host links", "Links from sites like Mega, 1fichier or Rapidgator go through the service instead of the slow free download.", st.DlHosters, v => { st.DlHosters = v; ShowDebrid(); });
            FL(p, "Biggest to send", y);
            var maxPick = new Segmented(s, "No limit", "50 GB", "100 GB", "200 GB", "500 GB") { Location = new Point(FieldX, y) };
            int[] gbs = { 0, 50, 100, 200, 500 };
            int mi = Array.IndexOf(gbs, st.DebridMaxGB); maxPick.Index = mi < 0 ? 3 : mi;
            maxPick.Picked += i => { st.DebridMaxGB = gbs[i]; Save(); };
            p.Controls.Add(maxPick); maxPick.BringToFront();
            y += S(54);
            FL(p, "Give up after", y);
            var givePick = new Segmented(s, "5 min", "10 min", "20 min", "30 min", "1 hour") { Location = new Point(FieldX, y) };
            int[] mins = { 5, 10, 20, 30, 60 };
            int gi = Array.IndexOf(mins, st.DebridGiveUpMin); givePick.Index = gi < 0 ? 1 : gi;
            givePick.Picked += i => { st.DebridGiveUpMin = mins[i]; Save(); };
            p.Controls.Add(givePick); givePick.BringToFront();
            y += S(54);
            FL(p, "When it can't get it", y);
            var failPick = new Segmented(s, "Download it myself", "Show an error") { Location = new Point(FieldX, y) };
            failPick.Index = st.DebridFallback == "error" ? 1 : 0;
            failPick.Picked += i => { st.DebridFallback = i == 1 ? "error" : "self"; Save(); };
            p.Controls.Add(failPick); failPick.BringToFront();
            y += S(46);
            dlDebridHelp = Lbl(p, "Bigger than the limit goes straight to aria2 (a torrent over P2P, a file-host link from the site). \"Give up after\" counts the minutes the service shows no progress.", 0, y, w, S(40), Theme.Dim, fSmall);
            y += S(48);
            ShowDebrid();
            return p;
        }

        // ------------------------------------------------------------ Speed & Connections
        Panel SecSpeed()
        {
            var p = BeginSection("speed");
            int y = S(2), w = p.Width - S(14);
            Toggle T(string text, string info, bool on, Action<bool> set)
            {
                var t = Sw(p, y, w, text, info, on);
                t.Changed += () => { set(t.On); Save(); };
                dlToggles.Add(t);
                y += S(58);
                return t;
            }
            Card(y);
            FL(p, "At once", y, 32);
            Btn(p, "−", FieldX, y, S(40), () => StepDl(ref st.DlAtOnce, -1, 1, 10, dlAtOnceVal));
            dlAtOnceVal = Lbl(p, st.DlAtOnce.ToString(), FieldX + StepGap, y, S(64), S(32), Theme.Text, fBody, false);
            dlAtOnceVal.TextAlign = ContentAlignment.MiddleCenter;
            Btn(p, "+", FieldX + StepGap + S(64) + S(4), y, S(40), () => StepDl(ref st.DlAtOnce, +1, 1, 10, dlAtOnceVal));
            y += S(46);
            FL(p, "Connections", y, 32);
            Btn(p, "−", FieldX, y, S(40), () => StepDl(ref st.DlConnections, -1, 1, 16, dlConnVal));
            dlConnVal = Lbl(p, st.DlConnections.ToString(), FieldX + StepGap, y, S(64), S(32), Theme.Text, fBody, false);
            dlConnVal.TextAlign = ContentAlignment.MiddleCenter;
            Btn(p, "+", FieldX + StepGap + S(64) + S(4), y, S(40), () => StepDl(ref st.DlConnections, +1, 1, 16, dlConnVal));
            y += S(58);
            FL(p, "Pause downloads under", y);
            var diskPick = new Segmented(s, "Off", "1 GB", "2 GB", "5 GB") { Location = new Point(FieldX, y) };
            int[] mbs = { 0, 1024, 2048, 5120 };
            int di = Array.IndexOf(mbs, st.DlMinFreeMB); diskPick.Index = di < 0 ? 2 : di;
            diskPick.Picked += i => { st.DlMinFreeMB = mbs[i]; Save(); };
            p.Controls.Add(diskPick); diskPick.BringToFront();
            y += S(54);

            Card(y);
            T("Slow downloads while a game is full screen", "Downloads drop to the speed below while a game or video is full screen, and go back to normal after.", st.DlGameThrottle, v => { st.DlGameThrottle = v; System.Threading.Tasks.Task.Run(() => { try { Aria2.GameCheck(st); } catch (Exception hid) { Log.Hidden(hid); } }); });
            FL(p, "Speed then", y);
            var gameKb = new Segmented(s, "256 KB/s", "512 KB/s", "1 MB/s", "5 MB/s") { Location = new Point(FieldX, y) };
            int[] kbs = { 256, 512, 1024, 5120 };
            int gi = Array.IndexOf(kbs, st.DlGameKB); gameKb.Index = gi < 0 ? 1 : gi;
            gameKb.Picked += i => { st.DlGameKB = kbs[i]; Save(); };
            p.Controls.Add(gameKb); gameKb.BringToFront();
            y += S(54);
            return p;
        }

        // ------------------------------------------------------------ Browser & Clipboard
        Panel SecBrowser()
        {
            var p = BeginSection("browser");
            int y = S(2), w = p.Width - S(14);
            Toggle T(string text, string info, bool on, Action<bool> set)
            {
                var t = Sw(p, y, w, text, info, on);
                t.Changed += () => { set(t.On); Save(); };
                dlToggles.Add(t);
                y += S(58);
                return t;
            }
            Card(y);
            T("Catch copied links", "Copy a download link anywhere and a popup offers to download it. You can also drag a link onto Refill.", st.ClipCatch, v => st.ClipCatch = v);
            y += S(6);

            Card(y);
            Head(p, y, w, "osu! mode", "Copied beatmap and skin links download by themselves, and a new replay offers to render.", 36);
            y += S(68);
            var osu = OsuSettings.Load();
            var osuPick = new Segmented(s, "Same as Pour", "On", "Off") { Location = new Point(0, y), Index = osu.Mode == "on" ? 1 : osu.Mode == "off" ? 2 : 0 };
            osuPick.Picked += i => OsuSettings.Load().Set("mode", i == 1 ? "on" : i == 2 ? "off" : "pour");
            p.Controls.Add(osuPick);
            y += S(44);
            y += S(6);

            // the browser extension
            Card(y);
            Head(p, y, w, "Browser", "The Refill extension for Chrome, Edge or Brave sends your browser's downloads here, with the site's sign-in, and adds \"Download with Refill\" to right-click menus.", 36);
            y += S(68);
            // 2.0.3: say plainly whether the extension is set up, since every download goes to Refill once it is
            dlExtLbl = Lbl(p, "", 0, y, w, S(40), Theme.Text, fSmall);
            ShowExtension();
            y += S(48);
            T("Take downloads from the browser extension", "Only this PC can reach it, and only with the pairing code below.", st.DlBrowser, v => { st.DlBrowser = v; ShowExtension(); RefreshHealth(); });
            FL(p, "Pairing code", y, 32);
            dlCodeLbl = Lbl(p, "", FieldX, y, S(222), S(32), Theme.AccentText, fCode, false);
            dlCodeLbl.TextAlign = ContentAlignment.MiddleLeft;
            y += S(40);   // the buttons go under the code, on the same line as it, so the row never runs wider than the card at 150%
            Btn(p, "Copy", FieldX, y, S(80), () => { try { Clipboard.SetText(st.DlToken); } catch (Exception hid) { Log.Hidden(hid); } });
            Btn(p, "New code", FieldX + S(88), y, S(100), () =>
            {
                using (var d = new DarkConfirm("Make a new pairing code?", "The extension stops working until you paste the new code into it (or get the extension again).", "New code", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                st.DlToken = Settings.NewToken(); Save(); ShowCode();
            });
            y += S(44);
            Btn(p, "Get the extension", 0, y, S(170), GetExtension, true);
            Lbl(p, "Saves it to a folder and shows how to add it to your browser.", S(180), y, w - S(180), S(32), Theme.Dim, fSmall).TextAlign = ContentAlignment.MiddleLeft;
            y += S(52);
            ShowCode();

            // power-up: some sites stay with the browser (a bank's statements, a site whose files need its own viewer)
            Lbl(p, "Let the browser keep downloads from", 0, y, w - S(30), S(24), Theme.Text, fBody);
            string keepInfo = Infos["Let the browser keep downloads from"];
            {
                int tw = TextRenderer.MeasureText("Let the browser keep downloads from", fBody, Size.Empty, Ux.C).Width;
                p.Controls.Add(new InfoDot(s, keepInfo) { Location = new Point(tw + S(8), y + S(3)) });
                Reg("Let the browser keep downloads from", keepInfo, p.Controls.OfType<Label>().Last());
            }
            y += S(28);
            var skip = new DarkBox(s) { Location = new Point(0, y), Size = new Size(w, S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            skip.Box.Text = string.Join(", ", st.DlSkipSites);
            skip.Box.HandleCreated += (o, e) => Ux.Cue(skip.Box, "Sites, like mybank.com, docs.google.com");
            skip.Box.Leave += (o, e) => { st.DlSkipSites = BrowserKeeps.ParseSites(skip.Box.Text); skip.Box.Text = string.Join(", ", st.DlSkipSites); Save(); };
            p.Controls.Add(skip);
            y += S(44);
            FL(p, "and files smaller than", y);
            var under = new Segmented(s, "Off", "1 MB", "5 MB", "20 MB") { Location = new Point(FieldX, y) };
            int[] unders = { 0, 1, 5, 20 };
            int ui = Array.IndexOf(unders, st.DlChromeUnderMB); under.Index = ui < 0 ? 0 : ui;
            under.Picked += i => { st.DlChromeUnderMB = unders[i]; Save(); };
            p.Controls.Add(under); under.BringToFront();
            y += S(54);

            // Claude
            Card(y);
            Head(p, y, w, "Claude", "Let Claude Desktop add downloads and check on them. Paste the setup into Claude Desktop's config file (Settings > Developer > Edit Config), then restart Claude.", 36);
            y += S(68);
            Btn(p, "Copy setup for Claude", 0, y, S(200), () =>
            {
                try { Clipboard.SetText(Mcp.ConfigSnippet(Application.ExecutablePath)); DarkDialog.Tell(this, "Copied", "Paste it into claude_desktop_config.json (merge it with any \"mcpServers\" already there), save, and restart Claude Desktop.", s); }
                catch (Exception hid) { Log.Hidden(hid); }
            });
            y += S(50);
            return p;
        }

        // ------------------------------------------------------------ Convert & Engines
        Panel SecConvert()
        {
            var p = BeginSection("convert");
            int y = S(2), w = p.Width - S(14);
            Toggle T(string text, string info, bool on, Action<bool> set)
            {
                var t = Sw(p, y, w, text, info, on);
                t.Changed += () => { set(t.On); Save(); };
                cvToggles.Add(t);
                y += S(58);
                return t;
            }
            Card(y);
            T("Convert files", "Adds a Convert page and Convert… to right-click menus. Engines download only when a conversion needs one.",
                st.Cv.On, v =>
                {
                    st.Cv.On = v;
                    if (!v && st.Cv.Explorer) { st.Cv.Explorer = false; ExplorerMenu.Set(false, Application.ExecutablePath); foreach (var t in cvToggles.Where(x => x.Text.StartsWith("Convert with Refill"))) t.On = false; }
                    if (!v && page == ConvertPage) ShowPage(SettingsPage);
                    pillT?.Snap(NavSlot(page));
                    Invalidate();
                });
            T("Convert with Refill in Explorer", "Adds it to every file's right-click menu (on Windows 11, under Show more options). Only for you, no admin rights.",
                st.Cv.Explorer && st.Cv.On, v =>
                {
                    if (v && !st.Cv.On) { st.Cv.On = true; foreach (var t in cvToggles.Where(x => x.Text == "Convert files")) t.On = true; Invalidate(); }
                    st.Cv.Explorer = v;
                    if (!forTest) ExplorerMenu.Set(v, Application.ExecutablePath);
                });
            T("Use OCR+ for text in pictures", "Tesseract instead of Windows' own OCR: more languages, a 50 MB download. Off: Windows reads the text, nothing to download.",
                st.Cv.UseTesseract, v => st.Cv.UseTesseract = v);
            var langL = Lbl(p, "", 0, y, w - S(170), S(36), Theme.Text, fBody);
            langL.TextAlign = ContentAlignment.MiddleLeft;
            Action showLang = () => langL.Text = "OCR language: " + (st.Cv.OcrLang.Length == 0 ? "the ones Windows uses" : st.Cv.OcrLang);
            showLang();
            Reg("OCR language", "The language Refill reads in pictures and scans.", langL);
            Btn(p, "Change…", w - S(160), y, S(150), () =>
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
            }, false, true);
            y += S(52);

            Card(y);
            engineList = new EngineList(s) { Location = new Point(0, y), Width = w, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            engineList.Busy = () => cvBusyInstall;
            engineList.Get += EngineGet;
            engineList.Update += EngineUpdate;
            engineList.Remove += EngineRemove;
            engineList.GetAll += EngineGetAll;
            p.Controls.Add(engineList);
            foreach (var r in engineList.Rows) Reg(r.Plain + " " + r.Tech, r.Info, engineList);
            Reg("Engines", "The small programs the converter uses. Each downloads once, when a conversion first needs it. A copy already on this PC (like Pour's ffmpeg or 7-Zip) is used instead.", engineList);
            y += engineList.Height + S(8);
            return p;
        }

        // ------------------------------------------------------------ Gallery & Player (and linked folders)
        Panel SecGallery()
        {
            var p = BeginSection("gallery");
            int y = S(2), w = p.Width - S(14);
            Toggle T(string text, string info, bool on, Action<bool> set)
            {
                var t = Sw(p, y, w, text, info, on);
                t.Changed += () => { set(t.On); Save(); };
                dlToggles.Add(t);
                y += S(58);
                return t;
            }
            Card(y);
            extPlayerT = Sw(p, y, w, "Open media in default player", "A click on a video or song in the Gallery opens it in the player Windows uses for it. Off: it plays inside Refill. Right-click > Play always uses Refill's player.", st.ExtPlayer);
            extPlayerT.Changed += () => { st.ExtPlayer = extPlayerT.On; Save(false); };
            y += S(58);
            // big update: off by default; the watcher watches the Downloads folder for it only while it is on
            T("Downloads history in the Gallery", "Every file that lands in Downloads gets a card on the Gallery's Downloads chip. Hide on a card never deletes the file.", st.DlHistory, v => st.DlHistory = v);
            // the button first and the count after it, so the two never meet whatever the zoom or the count
            dlUnhideBtn = Btn(p, "Show them again", 0, y, S(170), UnhideAll);
            dlHiddenLbl = Lbl(p, "", S(170) + S(14), y, w - S(170) - S(14), S(32), Theme.Dim, fSmall);
            dlHiddenLbl.TextAlign = ContentAlignment.MiddleLeft;
            Reg("Show them again", "Brings back the Gallery cards you hid. The files were never touched.", dlHiddenLbl);
            y += S(46);
            UpdateHiddenCards();

            y = LinkedCards(p, y, w);
            return p;
        }

        // the linked folders: a card to add one, and a card for each
        readonly Dictionary<string, (Label path, List<Control> options)> linkRows = new Dictionary<string, (Label, List<Control>)>();

        int LinkedCards(Panel p, int y, int w)
        {
            linkRows.Clear();
            Card(y);
            var t = Lbl(p, "Linked folders", 0, y, w - S(130), S(24), Theme.Text, fH2);
            string info = "Shows a folder's files in the Gallery where they are. Refill never moves, renames or deletes them, and unlinking only removes it from Refill.";
            int tw = TextRenderer.MeasureText("Linked folders", fH2, Size.Empty, Ux.C).Width;
            p.Controls.Add(new InfoDot(s, info) { Location = new Point(tw + S(8), y + S(3)) });
            Btn(p, "+ Folder", w - S(110), y, S(110), PickLinkedFolder, true, true);
            Reg("Linked folders", info + " Folder subfolders recordings", t);
            var d = Lbl(p, st.Linked.Count == 0 ? "Pick a folder, like the one your recordings go to, and its videos and pictures show up in the Gallery." : "Each folder gets its own chip in the Gallery.", 0, y + S(26), w - S(130), S(36), Theme.Dim, fSmall);
            y += S(66);
            foreach (var lf0 in st.Linked.ToList())
            {
                var lf = lf0;
                Card(y);
                var opts = new List<Control>();
                var name = Lbl(p, lf.Label, 0, y, w - S(330), S(24), Theme.Text, fH2);
                var path = Lbl(p, Short(lf.Path), 0, y + S(26), w - S(330), S(22), Theme.Dim, fSmall);
                Reg(lf.Label, "Linked folder " + lf.Path, name);
                Btn(p, "Organise…", w - S(320), y + S(4), S(100), () => OrganiseMenu(lf), false, true);
                Btn(p, "Rename", w - S(210), y + S(4), S(100), () => RenameLinked(lf), false, true);
                Btn(p, "Remove", w - S(100), y + S(4), S(100), () => RemoveLinkedAsk(lf), false, true);
                y += S(58);
                Toggle O(string text, string tip, bool on, Action<bool> set)
                {
                    var o = Sw(p, y, w, text, tip, on);
                    o.Changed += () => { set(o.On); LinkedFoldersChanged(); };
                    opts.Add(o);
                    y += S(58);
                    return o;
                }
                O("Include subfolders", "Also shows files in the folders inside it. Off: only what sits directly in it.", lf.Subfolders, v => lf.Subfolders = v);
                O("Show in the Gallery", "Gives this folder its own chip in the Gallery. Off: Refill keeps it on the list but shows nothing.", lf.Gallery, v => lf.Gallery = v);
                var lab = FL(p, "Show", y);
                var kinds = new MultiPick(s, "Videos", "Images", "Audio", "All files") { Location = new Point(FieldX, y) };
                kinds[0] = lf.Videos; kinds[1] = lf.Images; kinds[2] = lf.Audio; kinds[3] = lf.Other;
                kinds.Toggled += i => { lf.Videos = kinds[0]; lf.Images = kinds[1]; lf.Audio = kinds[2]; lf.Other = kinds[3]; LinkedFoldersChanged(); };
                p.Controls.Add(kinds); kinds.BringToFront();
                opts.Add(kinds);
                y += S(50);
                O("Also on the Downloads chip", "Off, so recordings don't look like downloads. On: this folder's files also show on the Gallery's Downloads chip.", lf.History, v => lf.History = v);
                O("Let Refill organise this", "Off: Refill only looks. On: files in it can be moved and renamed, and every change can be undone.", st.OrganiseIds.Contains(lf.Id), v => SetOrganise(lf, v));
                linkRows[lf.Id] = (path, opts);
                y += S(2);
            }
            ShowLinkedState();
            return y;
        }

        // the line under each folder's name: where it is, how many files, or why it isn't there; a missing folder is greyed out
        void ShowLinkedState()
        {
            foreach (var lf in st.Linked)
            {
                if (!linkRows.TryGetValue(lf.Id, out var row) || row.path.IsDisposed) continue;
                var state = LinkIdx.StateOf(lf.Id);
                bool missing = state == LinkedIndex.State.Missing && LinkIdx.Known(lf.Id);
                string text;
                if (missing) text = Short(lf.Path) + "  ·  " + LinkedFolders.WhyMissing(lf.Path);
                else
                {
                    int n = LinkIdx.Cards(lf.Id).Count;
                    text = Short(lf.Path) + "  ·  " + (LinkIdx.Known(lf.Id) ? n + (n == 1 ? " file" : " files") + ", watching" : "looking…");
                }
                if (row.path.Text != text) row.path.Text = text;
                row.path.ForeColor = missing ? Theme.Red : Theme.Dim;
                foreach (var c in row.options) if (c.Enabled == missing) c.Enabled = !missing;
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
            int y = S(2), w = p.Width - S(14);
            Card(y);
            // 2.0.2: Fizz's theme picker, three live mini windows; Minibar's "apply themes to all" still lands here (TakeOutsideTheme)
            var thL = Lbl(p, "Theme", 0, y, w, S(24), Theme.Text, fH2);
            themeRow = thL;
            Reg("Theme", Infos["Theme"], thL);
            themePick = new ThemeCards(s) { Location = new Point(0, y + S(34)), Width = w, Height = S(120), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Mode = Theme.Mode };
            themePick.Picked += m => SetTheme(m);
            p.Controls.Add(themePick);
            themePick.BringToFront();
            y += S(34) + S(120) + S(18);

            // Echoa's colour row: the + circle opens Refill's own dark colour picker
            FL(p, "Accent colour", y);
            var sw = new SwatchRow(s) { Location = new Point(FieldX, y), Width = w - FieldX, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            Theme.TryHex(st.Accent, out var cur);
            sw.Value = st.Accent.Length == 0 ? Theme.DefaultAccent : cur;
            sw.Picked += c =>
            {
                var oldAccent = Theme.Accent;
                Theme.SetAccent(c);
                RethemeQuick(Theme.P, oldAccent);
                Icon = Theme.AppIcon;   // the taskbar icon follows the accent too
                st.Accent = c.ToArgb() == Theme.DefaultAccent.ToArgb() ? "" : Theme.Hex(c);
                Save();
                RefreshAll(this);
            };
            p.Controls.Add(sw);
            sw.BringToFront();
            y += S(52);

            // liquid glass: the look, how clear it is, and how it moves
            var gl = Sw(p, y, w, "Liquid glass", "Clear glass menus and controls that bend what is under them (Dark and OLED). Off: the flat look.", st.Glass);
            gl.Changed += () => { st.Glass = gl.On; GlassChanged(true); };
            y += S(58);
            if (st.Glass && !Theme.IsLight)
            {
                FL(p, "Glass clarity", y);
                var clear = new Slider(s, st.GlassClarity / 100f) { Location = new Point(FieldX - S(16), y), Width = Math.Min(S(300), w - FieldX + S(16)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, MaximumSize = new Size(S(300), S(32)) };   // a 0 height here would squash the slider to nothing
                clear.Moved += v => { st.GlassClarity = (int)Math.Round(v * 100); GlassChanged(false); };
                clear.Set += v => Save(false);
                p.Controls.Add(clear); clear.BringToFront();
                y += S(48);
                FL(p, "Under the mouse", y);
                var lens = new Segmented(s, "Soft light", "Clear lens") { Location = new Point(FieldX, y), Index = st.GlassLens ? 1 : 0 };
                lens.Picked += i => { st.GlassLens = i == 1; GlassChanged(false); Save(false); };
                p.Controls.Add(lens); lens.BringToFront();
                y += S(48);
                FL(p, "Motion", y);
                var move = new Segmented(s, "Lively", "Calm") { Location = new Point(FieldX, y), Index = st.GlassCalm ? 1 : 0 };
                move.Picked += i => { st.GlassCalm = i == 1; GlassChanged(false); Save(false); };
                p.Controls.Add(move); move.BringToFront();
                y += S(52);
                var red = Sw(p, y, w, "Reduce transparency", "Frosts the glass so words on it are easier to read.", st.GlassReduce);
                red.Changed += () => { st.GlassReduce = red.On; GlassChanged(false); Save(false); };
                y += S(58);
                var acc = Sw(p, y, w, "Accent colour on the glass", "Off: buttons and switches are off-white. The logo and the taskbar icon keep your colour either way.", st.GlassAccent);
                acc.Changed += () => { st.GlassAccent = acc.On; var was = Theme.Accent; st.ToGlass(); RethemeQuick(Theme.P, was); GlassChanged(false); Save(false); };
                y += S(58);
            }

            var zoomL = FL(p, "Zoom", y, 32);
            zoomRow = zoomL;
            Btn(p, "−", FieldX, y, S(40), () => StepZoom(-1));
            zoomVal = Lbl(p, st.Zoom + "%", FieldX + StepGap, y, S(64), S(32), Theme.Text, fBody, false);
            zoomVal.TextAlign = ContentAlignment.MiddleCenter;
            zoomVal.Cursor = Cursors.Hand;
            zoomVal.Click += (o, e) => SetZoom(100);
            Btn(p, "+", FieldX + StepGap + S(64) + S(4), y, S(40), () => StepZoom(+1));
            y += S(56);

            smoothT = Sw(p, y, w, "Smooth scrolling and animations", "Lists glide when you scroll and the side menu slides. Off: everything jumps straight there. Nothing runs while Refill sits still either way.", st.Smooth);
            smoothT.Changed += () => { st.Smooth = Ux.Smooth = smoothT.On; Save(false); };
            y += S(58);
            namesT = Sw(p, y, w, "Show page names in the side menu", "Off: the menu folds down to its icons and the pages get the room. The arrow beside the logo does the same.", !st.NavFold);
            namesT.Changed += () => FoldNav(!namesT.On);
            y += S(58);
            return p;
        }

        // a glass setting changed: on or off builds the pages again, the rest shows at once
        void GlassChanged(bool look)
        {
            st.ToGlass();
            if (!look) { GlassUi.WakeAll(); RefreshAll(this); return; }
            Save();
            BeginInvoke((Action)(() => { try { GlassSwitched(); } catch (Exception ex) { Log.Crash(ex); } }));
        }

        // ------------------------------------------------------------ Updates
        Panel SecUpdates()
        {
            var p = BeginSection("updates");
            int y = S(2), w = p.Width - S(14);
            Card(y);
            var t = Lbl(p, "Refill " + Application.ProductVersion, 0, y, w, S(24), Theme.Text, fH2);
            Reg("Version", "The version of Refill you are running.", t);
            Lbl(p, "Refill updates through Minibar, the app that keeps all the drink apps up to date. Open Minibar and press Update beside Refill.", 0, y + S(26), w, S(40), Theme.Dim, fSmall);
            Reg("Updates", "Refill updates through Minibar. Open Minibar and press Update beside Refill.", t);
            y += S(76);
            Btn(p, "See what's new", 0, y, S(170), () => OpenPath("https://github.com/iiiPingo/refill/releases"));
            string newer = UpdateCheck.Known(Application.ProductVersion);
            if (newer != null) Btn(p, "Get Refill " + newer, S(180), y, S(170), () => OpenPath(UpdateCheck.Page), true);
            y += S(54);
            var tell = Sw(p, y, w, "Tell me about new versions", "Refill asks GitHub once a day and shows a popup when there's a newer one.", st.TellNewVersion);
            tell.Changed += () => { st.TellNewVersion = tell.On; Save(); };
            y += S(58);
            Card(y);
            Lbl(p, "Back up", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "Your settings, rules and history in one file, to move to a new PC.", 0, y + S(26), w, S(40), Theme.Dim, fSmall);
            Reg("Back up", "Back up or restore your settings, rules and history.", t);
            y += S(76);
            Btn(p, "Back up…", 0, y, S(170), BackUp);
            Btn(p, "Restore…", S(180), y, S(170), Restore);
            y += S(54);
            Card(y);
            Lbl(p, "Something wrong?", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "Copy the version, settings and recent errors, without keys or passwords, to send to whoever can fix it.", 0, y + S(26), w, S(40), Theme.Dim, fSmall);
            Reg("Copy report", "Copy the version, settings and recent errors to report a problem.", t);
            y += S(76);
            Btn(p, "Copy report", 0, y, S(170), CopyReport);
            y += S(54);
            Card(y);
            Lbl(p, "Engines", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "The converter's engines are checked when you update Refill. If a newer build of one is ready, its row on Convert & Engines says Update ready.", 0, y + S(26), w, S(40), Theme.Dim, fSmall);
            Reg("Engines", "Engines update with Refill: a row on Convert & Engines says Update ready.", t);
            y += S(76);
            Btn(p, "Go to engines", 0, y, S(170), () => SelectSection("convert", true, true));
            y += S(54);
            return p;
        }
    }
}
