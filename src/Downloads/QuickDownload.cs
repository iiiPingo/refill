using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The Quick Download window's thinking, kept apart from the window so the tests can check it.
    static class QuickDl
    {
        // the duplicate guard: the same file (same name, and same size when it's known) already where it would land,
        // in its type folder or in the folder it's downloading to. Returns that file, or null.
        public static string Duplicate(Settings st, string name, long size, string folder)
        {
            if (st == null || !st.DlDupGuard || string.IsNullOrWhiteSpace(name)) return null;
            try
            {
                name = Downloads.CleanName(name);
                if (name.Length == 0) return null;
                var dirs = new List<string>();
                if (!string.IsNullOrEmpty(folder)) dirs.Add(folder);
                if (!string.IsNullOrWhiteSpace(st.FilesRoot))
                {
                    var k = Classifier.ByExtension(name);
                    if (k != null && k != Kind.Custom) dirs.Add(st.TargetDir(k.Value));
                    if (k == Kind.Images) { dirs.Add(st.TargetDir(Kind.Logos)); dirs.Add(st.TargetDir(Kind.PFPs)); }
                    foreach (var c in st.Custom.Where(c => c.Matches(name))) dirs.Add(st.CustomDir(c));
                }
                foreach (var d in dirs.Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string p = Path.Combine(d, name);
                    var fi = new FileInfo(p);
                    if (fi.Exists && (size <= 0 || fi.Length == size)) return p;
                }
            }
            catch (Exception ex) { Log.Write("duplicate check: " + ex.Message); }
            return null;
        }

        public static string DuplicateNote(Settings st, string path)
        {
            if (path == null) return "";
            string dir = Path.GetDirectoryName(path);
            string where = Paths.Same(dir, st.DownloadDir) ? "your downloads" : Path.GetFileName(dir.TrimEnd('\\', '/'));
            return "You already have this in " + where + ". Download it again?";
        }

        public const int MaxRecent = 8;

        // galleries go straight in (they have their own picker on the page); single files, hoster links and torrents ask
        public static bool Worth(Settings st, DlRequest r)
        {
            if (!st.DlQuick || r == null || r.Mode == "gallery" || r.Mode == "video") return false;
            string u = (r.Url ?? "").Trim();
            return Downloads.IsTorrent(u) || Downloads.IsWebLink(u);
        }

        public static bool IsTorrent(DlRequest r) => Downloads.IsTorrent((r.Url ?? "").Trim());

        // the name the box starts with, tidied as Settings says (he sees it and can change it)
        public static string Suggest(DlRequest r, Settings st, string fromSite = null)
        {
            string n = fromSite ?? StartName(r);
            return IsTorrent(r) || r.Mode == "gallery" ? n : NameTidy.Tidy(st, n, NameTidy.SiteOf(r), DateTime.Now);
        }

        public static string StartName(DlRequest r)
        {
            string n = Downloads.CleanName(r.Name ?? "");
            if (n.Length > 0) return n;
            string u = (r.Url ?? "").Trim();
            if (Downloads.IsMagnet(u)) return Downloads.MagnetName(u);
            if (File.Exists(u)) { string inside = Downloads.IsTorrent(u) ? TorrentGet.NameOfFile(u) : ""; return inside.Length > 0 ? inside : Path.GetFileNameWithoutExtension(u); }
            return Downloads.NameFromUrl(u);
        }

        // where it comes from, in a few words: "Browser · example.com"
        public static string Source(DlRequest r)
        {
            string u = (r.Url ?? "").Trim();
            // the site as people say it: blackboard.com, not prod01-euc1-xythos.prod.files.blackboard.com
            string where = Downloads.IsMagnet(u) ? "Magnet link" : File.Exists(u) ? "Torrent file" : Downloads.SiteName(u);
            string from = (r.Source ?? "").Trim();
            return from.Length > 0 && !string.Equals(from, where, StringComparison.OrdinalIgnoreCase) ? from + " · " + where : where;
        }

        // how it will be fetched: through the debrid service, on this PC, or straight from the site
        public static string Route(Settings st, DlRequest r)
        {
            string u = (r.Url ?? "").Trim();
            bool torrent = Downloads.IsTorrent(u);
            string tr = torrent ? Downloads.TorrentRoute(st, r.Mode) : "";
            if (tr == "qbit") return "Opens in qBittorrent";
            if (tr == "debrid") return "Through " + DebridClient.ProviderDisplayName(st.Debrid);
            if (torrent) return "Torrent on this PC, the people sharing it can see your IP";
            if (st.HasDebrid && st.DlHosters && r.Mode != "file" && DebridClient.IsHoster(u, st.Debrid)) return "Unlocked with " + DebridClient.ProviderDisplayName(st.Debrid);
            return "";
        }

        public static List<string> Recent(Settings st) =>
            (st.DlRecent ?? "").Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).Take(MaxRecent).ToList();

        // the folder buttons: the downloads folder first, then recent folders that still exist (no repeats)
        public static List<string> Folders(Settings st, int max = 4)
        {
            var list = new List<string> { st.DownloadDir };
            foreach (var d in Recent(st))
            {
                if (list.Count >= max) break;
                if (list.Any(x => Paths.Same(x, d))) continue;
                try { if (!Directory.Exists(d)) continue; } catch { continue; }
                list.Add(d);
            }
            return list;
        }

        // the list under the arrow beside Download: the downloads folder, then recent folders that still exist, newest first
        public static List<string> SaveSpots(Settings st) => Folders(st, MaxRecent + 1);

        // the recent list with this folder at the front (the downloads folder itself isn't "recent")
        public static string Remember(string recent, string dir, string downloads)
        {
            var list = (recent ?? "").Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            dir = (dir ?? "").Trim().Replace("|", "");
            if (dir.Length == 0 || Paths.Same(dir, downloads)) return string.Join("|", list.Take(MaxRecent));
            list.RemoveAll(x => Paths.Same(x, dir));
            list.Insert(0, dir);
            return string.Join("|", list.Take(MaxRecent));
        }

        // the small window asks "Unzip when done" for a zip, 7z or rar (by the name it will get) when Settings says Ask every time
        public static bool AsksUnzip(Settings st, DlRequest r, string name)
        {
            if (st == null || r == null || st.DlUnzipMode != "ask" || IsTorrent(r) || r.Mode == "gallery") return false;
            string n = (name ?? "").Trim();
            return Unpack.IsArchive(n.Length > 0 ? n : StartName(r));
        }

        public static bool Watched(Settings st, string dir) => st.WatchedFolders().Any(w => Paths.Same(w, dir));

        public static string Short(string dir)
        {
            string n = Path.GetFileName((dir ?? "").TrimEnd('\\', '/'));
            return n.Length > 0 ? n : dir;
        }

        // the request as the window leaves it
        public static DlRequest Build(DlRequest r, string name, string dir, bool sort, bool paused, Settings st)
        {
            var o = new DlRequest
            {
                Url = r.Url, Referer = r.Referer, Cookie = r.Cookie, Agent = r.Agent, Source = r.Source, Mode = r.Mode, Title = r.Title,
                Images = r.Images, Paused = paused, NoSort = !sort, SizeHint = r.SizeHint, Temp = r.Temp, UnzipPick = r.UnzipPick ?? "", ConvertTo = r.ConvertTo ?? "",
                Dir = Paths.Same(dir, st.DownloadDir) ? "" : dir,
            };
            string clean = Downloads.CleanName(name ?? "");
            // a file keeps its type when only the name part was changed
            string ext = Path.GetExtension(StartName(r));
            if (clean.Length > 0 && ext.Length > 0 && !IsTorrent(r) && !clean.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && Path.GetExtension(clean).Length == 0) clean += ext;
            o.Name = IsTorrent(r) ? (r.Name ?? "") : clean;
            o.Named = !IsTorrent(r);
            return o;
        }

        // saves the folder as recent (another window or the watcher may have saved settings since)
        public static void SaveRecent(string dir)
        {
            try
            {
                bool saved = false;
                Settings.Change(st =>
                {
                    string next = Remember(st.DlRecent, dir, st.DownloadDir);
                    if (next == st.DlRecent) return false;
                    st.DlRecent = next;
                    return saved = true;
                });
                if (!saved) return;
                Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // the window's own choices, kept in settings.ini: the remembered folder ("" = off) and staying on top
        public static void SaveWindowChoice(string folder, bool pin)
        {
            try
            {
                bool saved = false;
                Settings.Change(st =>
                {
                    if (st.DlQuickFolder == (folder ?? "") && st.DlQuickPin == pin) return false;
                    st.DlQuickFolder = folder ?? ""; st.DlQuickPin = pin;
                    return saved = true;
                });
                if (!saved) return;
                Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // the corners it can open in (Settings > Downloads), and where it goes in one of them on a screen's working area
        public static readonly string[] Corners = { "top-left", "top-right", "bottom-left", "bottom-right" };
        public static Point CornerSpot(Rectangle wa, Size size, string corner, int margin, int stackStep)
        {
            bool left = corner == "top-left" || corner == "bottom-left", top = corner == "top-left" || corner == "top-right";
            int x = left ? wa.Left + margin + stackStep : wa.Right - size.Width - margin - stackStep;
            int y = top ? wa.Top + margin + stackStep : wa.Bottom - size.Height - margin - stackStep;
            return new Point(x, y);
        }

        // the screen Refill's window was last on (the nearest one when that screen is gone); the main screen when it was never seen
        // by name first: the main window counts in real pixels on every screen, the watcher in pixels scaled for its own
        // screen, so with screens at different scales the same point can land on another screen. The name is the same in both.
        public static Rectangle HomeArea(string screenName, string mainScreenAt, IList<(Rectangle bounds, Rectangle work, string name)> screens, Rectangle primaryWork)
        {
            if (screens != null && !string.IsNullOrEmpty(screenName))
                foreach (var x in screens) if (string.Equals(x.name, screenName, StringComparison.OrdinalIgnoreCase)) return x.work;
            return HomeArea(mainScreenAt, screens?.Select(x => (x.bounds, x.work)).ToList(), primaryWork);
        }

        // a screen's name as Windows gives it (\\.\DISPLAY1); anything else is dropped
        public static string CleanScreenName(string v)
        {
            v = (v ?? "").Trim();
            return v.StartsWith(@"\\.\", StringComparison.Ordinal) && v.Length <= 64 && v.All(c => c > ' ' && c < 127) ? v : "";
        }

        public static Rectangle HomeArea(string mainScreenAt, IList<(Rectangle bounds, Rectangle work)> screens, Rectangle primaryWork)
        {
            var p = ParsePos(mainScreenAt);
            if (p == null || screens == null || screens.Count == 0) return primaryWork;
            var on = screens.Where(x => x.bounds.Contains(p.Value)).ToList();
            if (on.Count > 0) return on[0].work;
            (Rectangle bounds, Rectangle work) best = screens[0]; long bestGap = long.MaxValue;
            foreach (var x in screens)
            {
                long dx = Math.Max(0, Math.Max(x.bounds.Left - p.Value.X, p.Value.X - x.bounds.Right)), dy = Math.Max(0, Math.Max(x.bounds.Top - p.Value.Y, p.Value.Y - x.bounds.Bottom));
                if (dx * dx + dy * dy < bestGap) { bestGap = dx * dx + dy * dy; best = x; }
            }
            return best.work;
        }

        // a point kept in settings.ini as "x,y" (screen pixels; may be negative on a screen left of or above the main one)
        public static Point? ParsePos(string v)
        {
            var p = (v ?? "").Split(',');
            if (p.Length != 2) return null;
            if (!int.TryParse(p[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) || !int.TryParse(p[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)) return null;
            if (Math.Abs(x) > 100000 || Math.Abs(y) > 100000) return null;
            return new Point(x, y);
        }
        public static string FormatPos(Point p) => p.X.ToString(CultureInfo.InvariantCulture) + "," + p.Y.ToString(CultureInfo.InvariantCulture);

        // where the window opens from its saved spot. Left as it is while every part of it is on a screen (one or several);
        // cut off (a screen unplugged, another resolution or zoom), it moves fully onto the working area of the screen it's
        // most on, or the nearest one. null when there's no screen or it can't fit on that one: the usual place is used.
        public static Point? Placement(Rectangle saved, IList<Rectangle> areas)
        {
            if (areas == null || saved.Width <= 0 || saved.Height <= 0) return null;
            var list = areas.Where(a => a.Width > 0 && a.Height > 0).ToList();
            if (list.Count == 0) return null;
            long whole = (long)saved.Width * saved.Height, seen = 0;
            foreach (var a in list) { var i = Rectangle.Intersect(a, saved); if (!i.IsEmpty) seen += (long)i.Width * i.Height; }
            if (seen >= whole) return saved.Location;   // all of it shows (screens don't overlap)
            Rectangle best = list[0];
            long bestArea = -1, bestGap = long.MaxValue;
            foreach (var a in list)
            {
                var i = Rectangle.Intersect(a, saved);
                long area = i.IsEmpty ? 0 : (long)i.Width * i.Height;
                long dx = Math.Max(0, Math.Max(a.Left - saved.Right, saved.Left - a.Right)), dy = Math.Max(0, Math.Max(a.Top - saved.Bottom, saved.Top - a.Bottom));
                long gap = dx * dx + dy * dy;
                if (area > bestArea || (area == bestArea && gap < bestGap)) { best = a; bestArea = area; bestGap = gap; }
            }
            if (saved.Width > best.Width || saved.Height > best.Height) return null;
            int nx = Math.Max(best.Left, Math.Min(saved.X, best.Right - saved.Width));
            int ny = Math.Max(best.Top, Math.Min(saved.Y, best.Bottom - saved.Height));
            return new Point(nx, ny);
        }


        // the folder the window starts on: the remembered one while it still exists, else the downloads folder
        public static string StartFolder(Settings st)
        {
            string f = st.DlQuickFolder ?? "";
            try { return f.Length > 0 && Directory.Exists(f) ? f : st.DownloadDir; } catch { return st.DownloadDir; }
        }

        public static void TurnOff()
        {
            try
            {
                Settings.Change(st => { st.DlQuick = false; return true; });
                Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // the size (and the site's own file name) without downloading it: a HEAD, then a one-byte GET for sites that refuse HEAD
        public static (long size, string name) Probe(DlRequest r, int timeoutMs = 6000)
        {
            string u = (r.Url ?? "").Trim();
            if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return (-1, "");
            foreach (bool head in new[] { true, false })
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(u);
                    req.Method = head ? "HEAD" : "GET";
                    if (!head) req.AddRange(0, 0);
                    req.Timeout = req.ReadWriteTimeout = timeoutMs;
                    req.AllowAutoRedirect = true;
                    req.UserAgent = (r.Agent ?? "").Length > 0 ? r.Agent : "Refill";
                    if ((r.Referer ?? "").Length > 0) req.Referer = r.Referer;
                    if ((r.Cookie ?? "").Length > 0) req.Headers["Cookie"] = r.Cookie.Replace("\r", "").Replace("\n", "");
                    using (var res = (HttpWebResponse)req.GetResponse())
                    {
                        long size = res.ContentLength;
                        string range = res.Headers["Content-Range"] ?? "";
                        int slash = range.LastIndexOf('/');
                        if (!head) size = slash > 0 && long.TryParse(range.Substring(slash + 1), out long all) ? all : res.StatusCode == HttpStatusCode.OK ? res.ContentLength : -1;
                        string name = NameFromDisposition(res.Headers["Content-Disposition"]);
                        if (size > 0 || name.Length > 0) return (size, name);
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            return (-1, "");
        }

        public static string NameFromDisposition(string cd)
        {
            if (string.IsNullOrEmpty(cd)) return "";
            var m = System.Text.RegularExpressions.Regex.Match(cd, @"filename\*\s*=\s*(?:UTF-8|utf-8)''([^;]+)");
            if (m.Success) { try { return Downloads.CleanName(Uri.UnescapeDataString(m.Groups[1].Value.Trim().Trim('"'))); } catch (Exception hid) { Log.Hidden(hid); } }
            m = System.Text.RegularExpressions.Regex.Match(cd, @"filename\s*=\s*""?([^"";]+)""?");
            return m.Success ? Downloads.CleanName(m.Groups[1].Value.Trim()) : "";
        }

        public static string Size(long b) => b > 0 ? Fmt.Bytes(b) : "";
    }

    // A small window for new downloads: name, where it goes, whether Refill sorts it, then Download or Start later.
    // Downloads that arrive while it's open wait in the same window, one after another, with Download all for the rest.
    // From the browser it opens on its own (no main window needed); from the Downloads page it opens over the window.
    sealed class QuickWindow : Form
    {
        readonly float s;
        readonly Settings st;
        DlRequest req;
        readonly List<DlRequest> waiting = new List<DlRequest>();
        public const int MaxWaiting = 30;
        readonly DarkBox name;
        readonly FolderChips chips;
        readonly Toggle sort, keep, temp;
        readonly Toggle unzip;     // "Unzip when done": only for an archive, and only while Settings says Ask every time
        bool pinned;
        bool idle;                 // pinned and nothing to show: the box takes the next link pasted into it
        string started = "";       // the last one started from this window, shown while it waits for the next
        readonly FlatBtn go, paused, all;
        readonly ToolTip tips = new ToolTip();
        readonly Label off;
        readonly Font fTitle, fSub, fLabel;
        string sub = "", route = "", dup = "";
        long knownSize;
        Point grab;                // where the pointer was on screen, less the window's corner, when a drag started
        bool dragging, moved, dropped;
        bool raised;               // opened above every window though not pinned; a normal window again once he clicks elsewhere
        IntPtr openedOver;         // the window in front when it opened
        bool hadFocus;
        System.Windows.Forms.Timer focusWatch;
        public DlRequest Result { get; private set; }
        int Room => S(6);
        int ButtonTop => S(342) - Room;   // the capsule's middle stays level with "Don't ask again"
        FlatBtn KitButton(string text, bool primary, int x, int w) => new FlatBtn(text, s, primary)
        {
            Font = primary ? Theme.UiSemi(10.75f) : Theme.Ui(10.75f),
            GlowRoom = Room, Location = new Point(x - Room, ButtonTop), Size = new Size(w + 2 * Room, S(36) + 2 * Room),
        };
        public event Action<DlRequest> Chosen;     // fired once for each download, when Download, Start later or Download all is pressed
        public int Waiting => waiting.Count;
        int S(float v) => (int)Math.Round(v * s);

        public QuickWindow(Settings settings, DlRequest r, float scale)
        {
            st = settings; req = r; s = scale;
            Text = "New download";
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;          // it waits for an answer, so it can be found again with Alt+Tab
            pinned = settings.DlQuickPin;
            TopMost = pinned;
            KeyPreview = true;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            ClientSize = new Size(S(460), S(396));
            fTitle = Theme.UiTitle(12.5f); fSub = Theme.Ui(9f); fLabel = Theme.UiSemi(9f);

            name = new DarkBox(s) { Location = new Point(S(20), S(100)), Size = new Size(S(420), S(36)) };
            Controls.Add(name);

            chips = new FolderChips(s, QuickDl.Folders(st)) { Location = new Point(S(20), S(170)), Size = new Size(S(420), S(32)) };
            chips.Browse += BrowseFolder;
            chips.Changed += FolderChanged;
            chips.Recent += SaveSpotsMenu;
            Controls.Add(chips);
            tips.SetToolTip(chips, "Click the picked folder for your recent folders");

            sort = new Toggle("Sort it when done", s) { Location = new Point(S(20), S(232)), Size = new Size(S(420), S(28)), BackColor = Theme.Bg, On = true };
            Controls.Add(sort);
            keep = new Toggle("Remember this folder", s) { Location = new Point(S(20), S(264)), Size = new Size(S(420), S(28)), BackColor = Theme.Bg, On = st.DlQuickFolder.Length > 0 };
            Controls.Add(keep);
            tips.SetToolTip(keep, "Next time this window starts on the folder picked here.");
            temp = new Toggle("Temporary: suggest deleting it after " + st.DlTempDays + (st.DlTempDays == 1 ? " day" : " days"), s) { Location = new Point(S(20), S(296)), Size = new Size(S(420), S(28)), BackColor = Theme.Bg, On = false };
            Controls.Add(temp);
            tips.SetToolTip(temp, "Clean up lists it once it's that old, ticked off. Nothing is deleted until you press Recycle there.");
            unzip = new Toggle("Unzip when done", s) { Location = new Point(S(20), S(328)), Size = new Size(S(420), S(28)), BackColor = Theme.Bg, On = false, Visible = false };
            Controls.Add(unzip);
            tips.SetToolTip(unzip, "The files go in a new folder next to the archive. To stop being asked, pick Always or Never in Settings > Downloads.");

            // the kit's dialog buttons: 36 px capsules, 13 px label (bold on the accent one), with room round them for the glow
            go = KitButton("Download", true, S(460 - 20 - 120), S(120));
            paused = KitButton("Start later", false, S(460 - 20 - 120 - 10 - 116), S(116));
            all = KitButton("Download all", false, S(20), S(150));
            all.Visible = false;
            go.Click += (o, e) => Finish(false);
            paused.Click += (o, e) => Finish(true);
            all.Click += (o, e) => FinishAll();
            Controls.Add(go); Controls.Add(paused); Controls.Add(all);
            tips.SetToolTip(paused, "Adds it to the Downloads page paused. Press Resume there when you want it.");

            off = new SLabel { Text = "Don't ask again", Font = Theme.Ui(8.75f), ForeColor = Theme.Dim, BackColor = Theme.Bg, AutoSize = true, Cursor = Cursors.Hand, UseMnemonic = false, Location = new Point(S(20), S(352)) };
            off.MouseEnter += (o, e) => off.ForeColor = Theme.Text;
            off.MouseLeave += (o, e) => off.ForeColor = Theme.Dim;
            off.Click += (o, e) => { QuickDl.TurnOff(); st.DlQuick = false; off.Text = "Downloads will start straight away"; off.Enabled = false; };
            Controls.Add(off);

            string start = QuickDl.StartFolder(st);
            if (!Paths.Same(start, chips.Folder)) chips.Add(start);
            ShowRequest(r);
            FolderChanged();
            KeyDown += (o, e) =>
            {
                if (e.KeyCode == Keys.Escape) { e.Handled = true; Skip(); }
                else if (e.KeyCode == Keys.Enter && !e.Shift) { e.Handled = e.SuppressKeyPress = true; Finish(false); }
            };
            Shown += (o, e) => { FocusName(); ProbeSize(); if (pinned || raised) Native.KeepOnTop(Handle, true); };
            name.Box.TextChanged += (o, e) => { TakePasted(); CheckDup(); ShowUnzip(false); };
            name.Box.HandleCreated += (o, e) => Ux.Cue(name.Box, "Paste a link, a magnet or a torrent file path");
        }

        // pinned and waiting: a link pasted or typed into the box becomes the next download (its name and size fill in)
        void TakePasted()
        {
            if (!idle) return;
            string t = name.Box.Text.Trim();
            if (t.Length == 0 || !(Downloads.IsTorrent(t) || Downloads.IsWebLink(t))) return;
            ShowRequest(new DlRequest { Url = t, Source = "Pasted" });
            FocusName();
            ProbeSize();
        }

        // pinned: after Download the window stays, ready for the next link, instead of closing
        void GoIdle()
        {
            idle = true;
            req = new DlRequest { Url = "" };
            name.Box.ReadOnly = false; name.Box.ForeColor = Theme.Text; name.Box.TabStop = true;
            name.Box.Text = "";
            route = "";
            sub = started.Length > 0 ? "Started " + started : "Waiting for the next download";
            ShowQueue();
            name.Box.Focus();
        }
        public bool IdleForTest => idle;

        // shows one download in the window (the first, or the next one waiting); the folder and Sort stay as you left them
        void ShowRequest(DlRequest r)
        {
            idle = false;
            req = r;
            name.Box.Text = QuickDl.Suggest(r, st);
            bool torrent = QuickDl.IsTorrent(r);
            name.Box.ReadOnly = torrent; name.Box.ForeColor = torrent ? Theme.Sub : Theme.Text; name.Box.TabStop = !torrent;
            route = QuickDl.Route(st, r);
            knownSize = r.SizeHint;
            SetSub(QuickDl.Size(r.SizeHint));
            CheckDup();
            ShowUnzip(true);
            ShowQueue();
        }

        // an archive while Settings says "Ask every time": the switch shows (off) and the window grows by one row.
        // Always or Never in Settings: no switch, Settings decides.
        void ShowUnzip(bool fresh)
        {
            if (unzip == null) return;
            bool ask = !idle && QuickDl.AsksUnzip(st, req, name.Box.Text);
            if (fresh) unzip.On = false;
            if (unzipShown == ask) return;
            unzipShown = ask;
            unzip.Visible = ask;
            int dy = ask ? S(32) : 0;
            foreach (var b in new Control[] { go, paused, all }) b.Top = ButtonTop + dy;
            off.Top = S(352) + dy;
            int was = Height;
            ClientSize = new Size(S(460), S(396) + dy);
            // in a bottom corner it grows upward, so the buttons never go under the taskbar
            if (IsHandleCreated && Visible)
            {
                try
                {
                    var wa = Screen.FromControl(this).WorkingArea;
                    if (Bottom > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - Height);
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            Invalidate();
        }
        bool unzipShown;   // Visible reads false while the window itself is hidden, so the window keeps its own note
        public Toggle UnzipForTest => unzip;
        public bool UnzipShownForTest => unzipShown;

        // the answer the switch gives this download ("" when it isn't shown: Settings decides)
        string UnzipPick => unzipShown ? (unzip.On ? "yes" : "no") : "";

        void FocusName()
        {
            if (name.Box.ReadOnly) go.Focus(); else { name.Box.Focus(); name.Box.SelectionStart = name.Box.Text.Length; }
        }

        // another download while this one is open: it waits here instead of opening a second window.
        // The same file sent twice (the same link, or the same name from the same site) is only shown once.
        public bool Enqueue(DlRequest r)
        {
            if (IsDisposed || r == null) return false;
            if (idle) { ShowRequest(r); FocusName(); ProbeSize(); return true; }
            if (Same(req, r) || waiting.Any(w => Same(w, r))) return true;
            if (waiting.Count >= MaxWaiting) return false;
            waiting.Add(r);
            ShowQueue();
            return true;
        }

        static bool Same(DlRequest a, DlRequest b)
        {
            string ua = (a.Url ?? "").Trim(), ub = (b.Url ?? "").Trim();
            if (string.Equals(ua, ub, StringComparison.Ordinal)) return true;
            string na = QuickDl.StartName(a), nb = QuickDl.StartName(b);
            return na.Length > 0 && string.Equals(na, nb, StringComparison.OrdinalIgnoreCase) && Downloads.SiteName(ua) == Downloads.SiteName(ub) && Downloads.SiteName(ua).Length > 0;
        }

        void ShowQueue()
        {
            bool more = waiting.Count > 0;
            all.Visible = more; allShown = more;
            all.Text = "Download all (" + (waiting.Count + 1) + ")";
            off.Visible = !more;
            tips.SetToolTip(all, "Downloads this one and the " + (waiting.Count == 1 ? "one" : waiting.Count.ToString()) + " waiting, all to the folder picked here.");
            Invalidate();
        }

        // Esc or the close box: this one is dropped; the next one waiting shows, or the window closes
        void Skip()
        {
            if (Result == null && waiting.Count > 0) { Next(); return; }
            if (!idle && pinned && Result != null) { GoIdle(); return; }   // the one shown is dropped, the window stays pinned
            Close();
        }

        void Next()
        {
            var r = waiting[0];
            waiting.RemoveAt(0);
            ShowRequest(r);
            FocusName();
            ProbeSize();
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ClassStyle |= 0x00020000; return cp; }   // CS_DROPSHADOW
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Frame();
        }

        // the theme changed while it stayed open (pinned, or waiting for a pick): its colours follow straight away
        public void Retheme(Palette old, Color oldAccent)
        {
            if (IsDisposed) return;
            Theme.Retheme(this, old, oldAccent);
            if (IsHandleCreated) Frame();
        }

        void Frame()
        {
            try
            {
                int dark = Theme.IsLight ? 0 : 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);   // rounded corners (Windows 11)
                int border = Theme.EdgeRef(Theme.Bg); Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);   // blended: Windows ignores see-through
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // in the corner picked in Settings, on the screen Refill was last on, above any others already there
        public void ShowNearCorner(int stack)
        {
            Location = CornerPlace(stack);
            Show();
            Activate();
        }

        // over Refill's window (the Downloads page), kept on screen
        public void CenterOn(Form owner)
        {
            var b = owner.Bounds;
            var at = new Point(b.Left + (b.Width - Width) / 2, b.Top + (b.Height - Height) / 2);
            try { Location = QuickDl.Placement(new Rectangle(at, Size), Screen.AllScreens.Select(x => x.WorkingArea).ToList()) ?? at; }
            catch { Location = at; }
        }

        // the corner picked in Settings, on the screen Refill's window was last on (settings.ini is read again: the
        // watcher's copy of the settings may be older than the window's)
        Point CornerPlace(int stack)
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            try
            {
                var now = Settings.Load();
                wa = QuickDl.HomeArea(now.MainScreenName, now.MainScreenAt, Screen.AllScreens.Select(x => (x.Bounds, x.WorkingArea, x.DeviceName)).ToList(), wa);
                var at = QuickDl.CornerSpot(wa, Size, now.DlQuickCorner, S(14), stack * S(24));
                return QuickDl.Placement(new Rectangle(at, Size), new List<Rectangle> { wa }) ?? at;
            }
            catch (Exception ex) { Log.Write("quick window place: " + ex.Message); return new Point(wa.Right - Width - S(14), wa.Bottom - Height - S(14)); }
        }
        public Point PlaceForTest(int stack) => CornerPlace(stack);

        // it opens above every window, pinned or not, so a download from the browser is never hidden behind it.
        // Not while a game or video is full screen: then it waits behind, as before.
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (pinned || Native.SomethingFullScreen()) return;
            raised = true;
            openedOver = Native.Foreground();
            TopMost = true;
            Native.KeepOnTop(Handle, true);
            Native.MousePressed();   // forget a click from before it opened
            focusWatch = new System.Windows.Forms.Timer { Interval = 150 };
            focusWatch.Tick += (o, a) => WatchFocus();
            focusWatch.Start();
        }

        // Windows may not hand it the focus when it opens from the browser, so there's no "deactivated" to wait for:
        // he went to another window, or clicked outside it, and it goes back to being a normal window
        void WatchFocus()
        {
            if (!raised || IsDisposed) { Lower(); return; }
            IntPtr fg = Native.Foreground();
            if (fg == IntPtr.Zero) return;
            if (Native.OwnedBy(fg, Handle)) { hadFocus = true; Native.MousePressed(); return; }
            if (hadFocus || fg != openedOver) { Lower(); return; }
            if (Native.MousePressed() && !Bounds.Contains(Cursor.Position)) Lower();
        }

        // back to a normal window, just below the one he went to (pinned, it stays on top)
        void Lower()
        {
            focusWatch?.Stop();
            if (!raised) return;
            raised = false;
            if (pinned || IsDisposed || !IsHandleCreated) return;
            TopMost = false;
            IntPtr fg = Native.Foreground();
            if (fg != IntPtr.Zero && !Native.OwnedBy(fg, Handle)) Native.PutBelow(Handle, fg);
        }
        public bool RaisedForTest => raised;

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // WM_ACTIVATE, inactive: another window took the focus. Its own folder picker or message box doesn't count.
            if (m.Msg == 0x0006 && ((long)m.WParam & 0xFFFF) == 0 && raised && !Native.OwnedBy(m.LParam, Handle))
                try { BeginInvoke((Action)Lower); } catch (Exception hid) { Log.Hidden(hid); }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            raised = false;
            if (focusWatch != null) { focusWatch.Stop(); focusWatch.Dispose(); focusWatch = null; }
            base.OnFormClosed(e);
        }

        void SetSub(string size)
        {
            string src = QuickDl.Source(req);
            sub = string.Join(" · ", new[] { src, size }.Where(x => !string.IsNullOrEmpty(x)));
            Invalidate(new Rectangle(0, 0, ClientSize.Width, S(84)));
        }

        void ProbeSize()
        {
            if (req.SizeHint > 0 || QuickDl.IsTorrent(req)) return;
            var r = req;
            Task.Run(() => QuickDl.Probe(r)).ContinueWith(t =>
            {
                if (IsDisposed || t.IsFaulted || !ReferenceEquals(r, req)) return;   // the window has moved on to the next one
                var (size, n) = t.Result;
                if (size > 0) { knownSize = size; SetSub(QuickDl.Size(size)); }
                // the site's own name beats a guess from the link, unless it was already typed over
                if (n.Length > 0 && string.IsNullOrEmpty(r.Name) && name.Box.Text == QuickDl.Suggest(r, st)) { n = QuickDl.Suggest(r, st, n); name.Box.Text = n; name.Box.SelectionStart = n.Length; }
                CheckDup();
            }, UiTasks.Here);
        }

        // the arrow inside the picked Save to button: recent folders, newest first, Browse… last.
        // Picking one only sets the folder; Download still starts it.
        void SaveSpotsMenu(Rectangle pill)
        {
            if (MenuForTest != null) { MenuForTest(pill); return; }
            var m = Menus.Make(s);
            m.ShowItemToolTips = true;
            m.Head("Save to", s);
            foreach (var d in QuickDl.SaveSpots(st))
            {
                string dir = d;
                var it = m.Item(Paths.Same(dir, st.DownloadDir) ? "Downloads" : QuickDl.Short(dir), () => PickSpot(dir), s, Paths.Same(dir, chips.Folder));
                it.ToolTipText = dir;
            }
            m.Sep(s);
            m.Item("Browse…", BrowseFolder, s);
            Menus.Even(m);
            // the kit's MenuUnder: 8 below the button, or above it when there's no room
            KitMenu.Open(m, chips.PointToScreen(new Point(pill.X, pill.Bottom + S(8))), chips.PointToScreen(new Point(0, pill.Top - S(8))).Y);
        }

        void PickSpot(string dir)
        {
            if (!Paths.Same(dir, chips.Folder)) chips.Add(dir);   // Add tells FolderChanged
        }
        public List<string> SaveSpotsForTest => QuickDl.SaveSpots(st);
        public void PickSpotForTest(string dir) => PickSpot(dir);
        public FolderChips ChipsForTest => chips;
        public Action<Rectangle> MenuForTest;   // tests: where the menu would open, without opening it

        void BrowseFolder()
        {
            string picked = FolderPicker.Pick(this, "Save the download in", chips.Folder);
            if (string.IsNullOrEmpty(picked)) return;
            chips.Add(picked);
        }

        // "You already have this in Documents": shown under the name, the buttons still work (it gets a (2) name)
        void CheckDup()
        {
            string was = dup;
            dup = idle || QuickDl.IsTorrent(req) || chips == null ? "" : QuickDl.DuplicateNote(st, QuickDl.Duplicate(st, name.Box.Text, knownSize, chips.Folder));
            if (dup != was) Invalidate(new Rectangle(0, 0, ClientSize.Width, S(84)));
        }
        public string DupForTest => dup;

        void FolderChanged()
        {
            CheckDup();
            bool watched = QuickDl.Watched(st, chips.Folder);
            sort.Enabled = watched && st.On;
            sort.Text = !st.On ? "Sort it when done (sorting is off)" : watched ? "Sort it when done" : "Sort it when done (Refill doesn't watch this folder)";
            Invalidate(new Rectangle(0, S(200), ClientSize.Width, S(30)));
        }

        void Finish(bool pause)
        {
            if (idle) { TakePasted(); if (idle) { name.Box.Focus(); return; } }   // nothing to download yet
            if (!QuickDl.IsTorrent(req) && Downloads.CleanName(name.Box.Text).Length == 0) { name.Box.Focus(); return; }
            req.Temp = temp.On;
            req.UnzipPick = UnzipPick;
            Take(QuickDl.Build(req, name.Box.Text, chips.Folder, !sort.Enabled || sort.On, pause, st));
            started = QuickDl.IsTorrent(req) ? QuickDl.StartName(req) : Downloads.CleanName(name.Box.Text);
            if (!Paths.Same(chips.Folder, st.DownloadDir)) QuickDl.SaveRecent(chips.Folder);
            if (waiting.Count > 0) { Next(); return; }
            if (pinned) { GoIdle(); return; }
            DialogResult = DialogResult.OK;
            Close();
        }

        // this one as it's set up, and every one waiting with its own name, all to this folder with this Sort choice
        void FinishAll()
        {
            if (!QuickDl.IsTorrent(req) && Downloads.CleanName(name.Box.Text).Length == 0) { name.Box.Focus(); return; }
            bool keepSorted = !sort.Enabled || sort.On;
            req.Temp = temp.On;
            req.UnzipPick = UnzipPick;
            Take(QuickDl.Build(req, name.Box.Text, chips.Folder, keepSorted, false, st));
            // the ones waiting: an archive among them gets the same answer as the switch (when it was asked here)
            foreach (var w in waiting.ToList()) { w.Temp = temp.On; w.UnzipPick = unzipShown && QuickDl.AsksUnzip(st, w, QuickDl.Suggest(w, st)) ? UnzipPick : ""; Take(QuickDl.Build(w, QuickDl.Suggest(w, st), chips.Folder, keepSorted, false, st)); }
            started = (waiting.Count + 1) + " downloads";
            waiting.Clear();
            if (!Paths.Same(chips.Folder, st.DownloadDir)) QuickDl.SaveRecent(chips.Folder);
            if (pinned) { GoIdle(); return; }
            DialogResult = DialogResult.OK;
            Close();
        }

        void Take(DlRequest r)
        {
            Result = r;
            QuickDl.SaveWindowChoice(keep.On ? chips.Folder : "", pinned);
            try { Chosen?.Invoke(r); } catch (Exception ex) { Log.Crash(ex); }
        }

        // the tests press the buttons
        public string NameForTest { get => name.Box.Text; set => name.Box.Text = value; }
        public string SubForTest => sub;
        bool allShown;
        public bool AllShownForTest => allShown;
        public void PressForTest(string which) { if (which == "go") Finish(false); else if (which == "later") Finish(true); else if (which == "all") FinishAll(); else Skip(); }

        Rectangle CloseBox => new Rectangle(ClientSize.Width - S(40), S(12), S(28), S(28));
        Rectangle PinBox => new Rectangle(ClientSize.Width - S(74), S(12), S(28), S(28));

        // the pin: on, the window stays open after Download (ready for the next link) and above other windows;
        // off, Download closes it and it acts like any window
        void TogglePin()
        {
            pinned = !pinned;
            if (raised) { raised = false; focusWatch?.Stop(); }   // pinned or unpinned by hand: the pin decides from now on
            TopMost = pinned;
            if (IsHandleCreated) Native.KeepOnTop(Handle, pinned);
            tips.SetToolTip(this, null);
            QuickDl.SaveWindowChoice(st.DlQuickFolder, pinned);
            st.DlQuickPin = pinned;
            Invalidate(PinBox);
        }
        public bool PinnedForTest => pinned;
        public bool RememberForTest { get => keep.On; set => keep.On = value; }
        public bool TempForTest { get => temp.On; set => temp.On = value; }
        public string FolderForTest => chips.Folder;
        public void PinForTest() => TogglePin();

        // two overlapping squares, the back one outlined; filled with the accent while pinned
        void DrawPin(Graphics g)
        {
            var box = PinBox;
            var b = new RectangleF(box.X + S(1), box.Y + S(1), box.Width - S(2), box.Height - S(2));
            if (pinned) Theme.AccentFill(g, b, S(8));
            else if (pinHover) { Theme.Fill(g, b, Theme.CardHover, S(8)); Theme.Lit(g, b, S(8), s); }
            Color c = pinned ? Theme.Ink : pinHover ? Theme.Text : Theme.Dim;
            float u = S(15) / 16f, x = box.X + (box.Width - 16 * u) / 2f, y = box.Y + (box.Height - 16 * u) / 2f;
            Theme.Stroke(g, new RectangleF(x + 5.5f * u, y + 1.5f * u, 9 * u, 9 * u), c, 2 * u, Math.Max(1f, 1.4f * s));
            Theme.Fill(g, new RectangleF(x + 1.5f * u, y + 5.5f * u, 9 * u, 9 * u), c, 2 * u);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            Theme.DrawLogo(g, new RectangleF(S(20), S(20), S(36), S(36)));
            TextRenderer.DrawText(g, idle ? "Ready for the next one" : "New download", fTitle, new Rectangle(S(68), S(16), ClientSize.Width - S(150), S(28)), Theme.Text, Ux.L);
            if (waiting.Count > 0)   // "+2 waiting" beside the title
            {
                int tw = TextRenderer.MeasureText(g, "New download", fTitle, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                string more = "+" + waiting.Count + " waiting";
                int mw = TextRenderer.MeasureText(g, more, fLabel, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(16);
                var pill = new Rectangle(S(68) + tw + S(10), S(19), mw, S(22));
                Theme.Fill(g, pill, Theme.AccentSoft, S(11));
                TextRenderer.DrawText(g, more, fLabel, pill, Theme.AccentText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
            TextRenderer.DrawText(g, sub, fSub, new Rectangle(S(68), S(42), ClientSize.Width - S(88), S(20)), Theme.Sub, Ux.L);
            if (dup.Length > 0)
                TextRenderer.DrawText(g, dup, fSub, new Rectangle(S(68), S(60), ClientSize.Width - S(88), S(20)), Theme.AccentText, Ux.L);
            else if (route.Length > 0)
                TextRenderer.DrawText(g, route, fSub, new Rectangle(S(68), S(60), ClientSize.Width - S(88), S(20)), route.StartsWith("Torrent") ? Theme.Dim : Theme.Accent, Ux.L);
            Icons.Draw(g, "\uE711", CloseBox, closeHover ? Theme.Text : Theme.Dim, S(14));
            DrawPin(g);
            TextRenderer.DrawText(g, "Name", fLabel, new Rectangle(S(20), S(80), S(200), S(18)), Theme.Sub, Ux.L);
            TextRenderer.DrawText(g, "Save to", fLabel, new Rectangle(S(20), S(148), S(200), S(18)), Theme.Sub, Ux.L);
            TextRenderer.DrawText(g, chips.Folder, fSub, new Rectangle(S(20), S(206), ClientSize.Width - S(40), S(20)), Theme.Dim,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPadding);
        }

        bool closeHover, pinHover;
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool h = CloseBox.Contains(e.Location);
            if (h != closeHover) { closeHover = h; Invalidate(CloseBox); }
            bool ph = PinBox.Contains(e.Location);
            if (ph != pinHover) { pinHover = ph; Invalidate(PinBox); tips.SetToolTip(this, ph ? (pinned ? "Pinned: stays open after Download and on top. Click to unpin." : "Pin: keep this window open after Download, on top of other windows.") : null); }
            if (dragging && (e.Button & MouseButtons.Left) != 0)
            {
                var c = Cursor.Position;
                var to = new Point(c.X - grab.X, c.Y - grab.Y);
                if (to != Location) { Location = to; moved = true; }
            }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (closeHover) { closeHover = false; Invalidate(CloseBox); } if (pinHover) { pinHover = false; Invalidate(PinBox); } }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) dropped = false;   // a drag cut short (Alt+Tab) never got its mouse-up: this press is a fresh one
            // move it by its own background (the buttons, the box and the switches are controls of their own and never drag it)
            if (e.Button == MouseButtons.Left && !CloseBox.Contains(e.Location) && !PinBox.Contains(e.Location))
            {
                var c = Cursor.Position;
                grab = new Point(c.X - Location.X, c.Y - Location.Y);
                dragging = true; moved = false; dropped = false;
                Capture = true;   // keeps following a quick drag that leaves the window
            }
        }
        // the drag is over (it stays there while it's open; next time it opens in the corner picked in Settings)
        void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            if (!moved) return;
            moved = false; dropped = true;
        }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) EndDrag(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            EndDrag();
            Capture = false;
            if (dropped) { dropped = false; return; }   // the end of a drag never presses the close box or the pin
            if (e.Button == MouseButtons.Left && CloseBox.Contains(e.Location)) Skip();
            else if (e.Button == MouseButtons.Left && PinBox.Contains(e.Location)) TogglePin();
        }
    }

    // one-click folder buttons: Downloads, recent folders, Browse…; the picked one has a dropdown arrow for every recent folder
    sealed class FolderChips : MbControl
    {
        readonly List<string> folders;
        int index, hover = -1;
        readonly List<Rectangle> cells = new List<Rectangle>();
        public event Action Changed, Browse;
        public event Action<Rectangle> Recent;   // the picked button was clicked: show the recent folders under it
        public string Folder => folders[index];
        int ChevW => S(8);    // the dropdown arrow's drawn width in the picked button (Icons' 24 grid: the chevron spans half its size)
        int ChevGap => S(6);  // between the folder name and the arrow; name and arrow are centred together as one group
        const TextFormatFlags OneLine = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

        public FolderChips(float scale, List<string> list) : base(scale)
        {
            folders = list.Count > 0 ? list : new List<string> { Paths.Downloads };
            Font = Theme.Ui(9.5f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
        }

        public void Add(string dir)
        {
            int at = folders.FindIndex(x => Paths.Same(x, dir));
            if (at < 0) { folders.Insert(Math.Min(1, folders.Count), dir); at = Math.Min(1, folders.Count - 1); while (folders.Count > 5) folders.RemoveAt(folders.Count - 1); }
            index = at;
            Layout2(); Invalidate(); Changed?.Invoke();
        }

        string Label(int i) => i == folders.Count ? "Browse…" : i == 0 && Paths.Same(folders[0], Paths.Downloads) ? "Downloads" : QuickDl.Short(folders[i]);

        void Layout2()
        {
            cells.Clear();
            int x = 0;
            for (int i = 0; i <= folders.Count; i++)
            {
                int extra = i == index ? ChevGap + ChevW : 0;
                int w = TextRenderer.MeasureText(Label(i), Font, Size.Empty, OneLine).Width + S(24) + extra;
                w = Math.Min(w, S(150) + extra);
                if (x + w > Width && i < folders.Count) continue;   // no room: the folder still sits in the recent list
                cells.Add(new Rectangle(x, 0, w, Height - 1));
                x += w + S(6);
            }
        }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Layout2(); }

        int Hit(Point p)
        {
            for (int i = 0; i < cells.Count; i++) if (cells[i].Contains(p)) return i == cells.Count - 1 ? folders.Count : i;
            return -1;
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = Hit(e.Location); if (h != hover) { hover = h; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            int h = Hit(e.Location);
            if (h >= 0 && h == index) OpenRecent();
            else Pick(h);
        }
        void Pick(int h)
        {
            if (h < 0) return;
            if (h == folders.Count) { Browse?.Invoke(); return; }
            if (h != index) { index = h; Layout2(); Invalidate(); Changed?.Invoke(); }
        }
        public Rectangle PickedCell => index < cells.Count - 1 ? cells[index] : Rectangle.Empty;
        public void OpenRecent() { if (cells.Count == 0) Layout2(); Recent?.Invoke(PickedCell); }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || k == Keys.Down || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int shown = cells.Count - 1;
            if (e.KeyCode == Keys.Left && index > 0) { Pick(index - 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Right && index < shown - 1) { Pick(index + 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Space) { Browse?.Invoke(); e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { OpenRecent(); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        // the arrow's centre in the picked button: in the room kept on its right
        // the picked button's name and arrow, centred together: the name's box and the arrow's centre
        public (Rectangle text, PointF chevron) PickedParts(Rectangle r)
        {
            int room = r.Width - S(20) - ChevGap - ChevW;
            int tw = Math.Min(room, TextRenderer.MeasureText(Label(index), Font, Size.Empty, OneLine).Width);
            int x = r.X + (r.Width - (tw + ChevGap + ChevW)) / 2;
            return (new Rectangle(x, r.Y, tw, r.Height), new PointF(x + tw + ChevGap + ChevW / 2f, r.Y + r.Height / 2f));
        }
        public PointF ChevronAt(Rectangle r) => PickedParts(r).chevron;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            if (cells.Count == 0) Layout2();
            for (int c = 0; c < cells.Count; c++)
            {
                int i = c == cells.Count - 1 ? folders.Count : c;
                var r = cells[c];
                bool sel = i == index;
                if (sel)
                {
                    if (!Theme.IsLight) Theme.Halo(g, r, r.Height / 2f, Theme.Accent, S(3), 90);
                    Theme.AccentFill(g, r, r.Height / 2f);
                }
                else Theme.Tile(g, r, i == hover ? Theme.CardHover : Theme.Card, r.Height / 2f, s);
                if (sel && Ring) Theme.Stroke(g, new RectangleF(r.X + 1.5f, r.Y + 1.5f, r.Width - 3, r.Height - 3), Theme.Ink, r.Height / 2f, Math.Max(1, s));
                if (sel)
                {
                    // name then Refill's own chevron, in the button's text colour, centred as one group
                    var (tr, at) = PickedParts(r);
                    TextRenderer.DrawText(g, Label(i), Font, tr, Theme.Ink, OneLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                    Icons.Draw(g, "\uE70D", new RectangleF(at.X - ChevW, at.Y - ChevW, 2 * ChevW, 2 * ChevW), Theme.Ink, 2 * ChevW);
                }
                else TextRenderer.DrawText(g, Label(i), Font, new Rectangle(r.X + S(10), r.Y, r.Width - S(20), r.Height), Theme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | OneLine | TextFormatFlags.EndEllipsis);
            }
        }
    }
}
