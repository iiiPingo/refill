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
    // The Downloads page: paste a link, a magnet or a gallery page; aria2 fetches it, finished files land in Downloads
    // and the watcher sorts them like any other download (with Undo).
    partial class MainWindow
    {
        const int PDownloads = 1;
        DateTime dlNoteAt = DateTime.MinValue; string dlNote = "";   // a short note under the title for a few seconds ("Copied X", "Couldn't find X")
        void DlFlash(string note) { dlNote = note; dlNoteAt = DateTime.UtcNow; }
        DarkBox dlBox, dlSearch; FlatBtn dlWhenBtn, dlViewBtn; Segmented dlFilter; string dlFind = "";
        FlatBtn dlAddBtn, dlSpeedBtn, dlPauseBtn, dlClearBtn, dlInstallBtn; RowList dlList; Label dlSub; Panel dlInstall; Label dlInstallText;
        Timer dlTimer;
        bool dlBusy, dlInstalling;
        List<DlItem> dlItems = new List<DlItem>();
        string dlLastClip = "";
        public List<DlItem> SampleDownloadsForTest;   // the render: these rows (with real files) instead of the built-in samples
        public bool DownloadsForTest;   // the offscreen render shows sample rows and never touches aria2

        static class DlGlyph
        {
            public const string Down = "", Cloud = "", Pictures = "", Link = "", Retry = "", Top = "", Speed = "", Warn = "";
            public const string Pick = "\uE762", Unpack = "\uE7B8", Copy = "\uE8C8";
        }

        void BuildDownloads()
        {
            var p = NewPage("Downloads", "", out dlSub);
            int w = p.Width;
            dlBox = new DarkBox(s) { Location = new Point(0, S(72)), Size = new Size(w - S(108), S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            dlBox.Box.HandleCreated += (o, e) => Ux.Cue(dlBox.Box, "Paste a link, a magnet or a gallery page");
            dlBox.Box.KeyDown += (o, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddFromBox(); }
                // pasted over nothing (or over all of it): links go in at once, a video asks what to take. Into other text it is an ordinary paste
                else if (e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.V && dlBox.Box.SelectionLength == dlBox.Box.TextLength && PasteLinks()) e.SuppressKeyPress = true;
                else if (e.KeyCode == Keys.Escape && dlBox.Box.Text.Length > 0) { dlBox.Box.Text = ""; e.SuppressKeyPress = true; }
            };
            p.Controls.Add(dlBox);
            dlAddBtn = Btn(p, "Download", w - S(100), S(74), S(100), AddFromBox, true, true);
            dlAddBtn.MouseEnter += (o, e) => WatchQuality();
            int wide = Math.Max(S(100), Ux.Wide("Download", dlAddBtn.Font) + S(30)); dlAddBtn.SetBounds(w - wide, dlAddBtn.Top, wide, dlAddBtn.Height); dlBox.Width -= wide - S(100);

            // only there when there is something to pause or clear, beside the title
            dlPauseBtn = Btn(p, "Pause all", 0, 0, S(120), PauseOrResumeAll);
            dlClearBtn = Btn(p, "Clear finished", 0, 0, S(140), () => { Downloads.ClearFinished(); RefreshDownloads(true); });
            OnTitle(dlPauseBtn); OnTitle(dlClearBtn);
            dlPauseBtn.Visible = dlClearBtn.Visible = false;

            // find a download, and show one group at a time
            dlFilter = new Segmented(s, "All", "Active", "Finished", "Failed", "Torrents") { Location = new Point(0, S(120)) };
            dlFilter.Size = new Size(S(76) * 5 + S(8), S(36));
            dlFilter.Picked += i => { dlOnly = null; ShowDownloads(); };
            p.Controls.Add(dlFilter);
            dlSearch = new DarkBox(s) { Location = new Point(S(320), S(120)), Size = new Size(w - S(320) - S(174), S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            Ux.Cue(dlSearch.Box, "Find a download");
            dlSearch.Box.HandleCreated += (o, e) => Ux.Cue(dlSearch.Box, Ux.CueOf(dlSearch.Box));
            dlSearch.Box.TextChanged += (o, e) => { dlFind = dlSearch.Box.Text.Trim(); dlOnly = null; ShowDownloads(); };
            dlSearch.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape && dlSearch.Box.Text.Length > 0) { dlSearch.Box.Text = ""; e.SuppressKeyPress = true; } };
            p.Controls.Add(dlSearch);

            dlInstall = new SPanel { Location = new Point(0, S(120)), Size = new Size(w, S(92)), BackColor = Theme.Bg, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Visible = false };
            // the tile is also what its text and button stand on: without the second line they fill their own box over it
            void Tile(Graphics g) { var was = g.SmoothingMode; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; Theme.Tile(g, new Rectangle(0, 0, dlInstall.Width - 1, dlInstall.Height - 1), Theme.Card, S(8), s); g.SmoothingMode = was; }
            dlInstall.Paint += (o, e) => { if (!GlassPen.Busy) Tile(e.Graphics); };   // (the glass draws it from the line below)
            Theme.Underlay(dlInstall, (g, r) => Tile(g));
            dlInstallText = new SLabel
            {
                Text = "Refill downloads with aria2, a small free download engine (a 2.5 MB download from aria2's own GitHub page). It's checked against a known fingerprint and kept in Refill's data folder.",
                Font = fSmall, ForeColor = Theme.Sub, BackColor = Theme.Card, Location = new Point(S(16), S(14)), Size = new Size(w - S(190), S(64)), UseMnemonic = false,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            dlInstall.Controls.Add(dlInstallText);
            dlInstallBtn = new FlatBtn("Install aria2", s, true) { Location = new Point(w - S(156), S(30)), Width = S(140), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            dlInstallBtn.Click += (o, e) => InstallAria2();
            dlInstall.Controls.Add(dlInstallBtn);
            p.Controls.Add(dlInstall);

            dlList = new RowList(s)
            {
                Location = new Point(0, S(166)), Size = new Size(w, p.Height - S(166)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Empty = "Reading the list…",
            };
            dlList.Act += OnDownloadAct;
            dlList.Menu += (it, pt) => { if (!DownloadsMenuMany()) DownloadMenu(it); };
            dlList.DeleteKey += DownloadsDeleteKey;
            dlList.FileKeys += ListFileKeys;
            LooksAt(() => dlList, r => r.Tag is DlItem d && d.State == "done" ? DlNow(d) : null);
            p.Controls.Add(dlList);
            // three round buttons, as tall as the pills and the find box beside them: what each does is in its hint
            dlViewBtn = ViewBtn(p, dlList, "downloads", w - S(166), S(120));
            dlSpeedBtn = Btn(p, "", 0, S(120), S(38), SpeedMenu); dlSpeedBtn.Glyph = DlGlyph.Speed;
            dlWhenBtn = Btn(p, "", 0, S(120), S(38), WhenDoneMenu); dlWhenBtn.Glyph = "\uE708";
            foreach (var b in new[] { dlSpeedBtn, dlWhenBtn, dlViewBtn }) b.Height = S(36);
            if (GlassUi.On) { dlFilter.Floating = dlSearch.Floating = true; foreach (var b in new[] { dlSpeedBtn, dlWhenBtn, dlViewBtn }) { b.Floating = true; b.BringToFront(); } }   // the list scrolls under these
            ShowWhenDone();
            p.Resize += (o, e) => LayoutDlBar();
            LayoutDlBar();

            dlTimer?.Dispose();
            dlTimer = new Timer { Interval = 1000 };
            dlTimer.Tick += (o, e) => { try { if (page == PDownloads && Visible && WindowState != FormWindowState.Minimized) RefreshDownloads(false); } catch (Exception ex) { Log.Crash(ex); } };
            if (!forTest) dlTimer.Start();
            ShowSpeed();
            ShowInstall();
        }

        public TextBox DownloadSearchForTest => dlSearch.Box;
        // the list as it was saved, at once: asking aria2 can take a moment (or, when it is stuck, seconds), and the page is on screen by then
        bool dlRead;
        void ShowSaved()
        {
            if (dlList == null || DownloadsForTest) return;
            ShowInstall();
            try
            {
                var was = dlItems.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
                var now = DlStore.Load();
                // the numbers that are only known while it runs, as they were last seen
                foreach (var x in now) if (x.State == "active" && was.TryGetValue(x.Id, out var o) && o.State == "active") { x.Speed = o.Speed; x.Peers = o.Peers; if (o.Have > x.Have) { x.Have = o.Have; x.Size = o.Size; } }
                dlItems = now; dlRead = true;
            }
            catch (Exception ex) { Log.Write("downloads list: " + ex.Message); }
            ShowDownloads();
        }

        void DownloadsShown()
        {
            ShowInstall();
            RefreshDownloads(true);
            if (forTest) return;
            // a link copied a moment ago goes into the box, ready to download (it's only filled in, nothing starts)
            try
            {
                if (dlBox.Box.Text.Length > 0 || !Clipboard.ContainsText()) return;
                string clip = Clipboard.GetText().Trim();
                if (clip == dlLastClip || clip.Length > 4000) return;
                dlLastClip = clip;
                var links = Downloads.LinksIn(clip);
                if (links.Count == 0 || dlItems.Any(x => links.Contains(x.Url))) return;
                dlBox.Box.Text = string.Join(" ", links);
                dlBox.Box.SelectAll();
                dlBox.Box.Focus();
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        void ShowInstall()
        {
            if (dlInstall == null) return;
            bool need = !Aria2.Installed && !DownloadsForTest;
            dlInstall.Visible = need;
            int row = need ? S(220) : S(120), top = row + S(46) + (dlFindBelow ? S(44) : 0);
            if (dlFilter != null)
            {
                dlFilter.Top = row; dlSearch.Top = dlFindBelow ? row + S(44) : row;
                foreach (var b in new[] { dlSpeedBtn, dlWhenBtn, dlViewBtn }) if (b != null) b.Top = row;
            }
            dlList.TopRoom = GlassUi.On ? top - row + S(4) : 0;
            if (GlassUi.On) top = row - S(4);
            if (dlList.Top != top) { dlList.Height += dlList.Top - top; dlList.Top = top; }
        }

        public void ShowSpeedForTest() => ShowSpeed();
        FlatBtn daySpeedBtn;   // the same limit on Manage > Everyday
        public FlatBtn EverydaySpeedForTest => daySpeedBtn; public void SetSpeedForTest(int kb) => SetSpeed(kb);
        void ShowSpeed() { if (daySpeedBtn != null && !daySpeedBtn.IsDisposed) { daySpeedBtn.Text = Fmt.Speed(st.DlLimitKB); daySpeedBtn.Invalidate(); } if (dlSpeedBtn != null) { dlSpeedBtn.Text = st.DlLimitKB > 0 ? Fmt.Speed(st.DlLimitKB) : ""; dlSpeedBtn.AccessibleName = "Speed: " + Fmt.Speed(st.DlLimitKB); Hints.Set(navTip, dlSpeedBtn, dlSpeedBtn.AccessibleName); dlSpeedBtn.Invalidate(); LayoutDlBar(); } }

        // one row over the list: the pills, the find box in what is left, and the round buttons at the end. When that leaves
        // too little to type in, the find box takes a row of its own.
        bool dlFindBelow;
        void LayoutDlBar()
        {
            if (dlClearBtn == null || dlViewBtn == null || dlWhenBtn == null || dlFilter == null) return;
            int room = dlClearBtn.Parent.ClientSize.Width, gap = S(8);
            int x = room;
            foreach (var b in new[] { dlClearBtn, dlPauseBtn })
            {
                b.Width = Ux.Wide(b.Text, b.Font) + S(36);
                if (!b.Visible && !dlShown.Contains(b)) continue;
                b.Left = x - b.Width; x = b.Left - gap;
            }
            x = room;
            foreach (var b in new[] { dlViewBtn, dlWhenBtn, dlSpeedBtn }) { b.Width = b.GlyphWidth; b.Left = x - b.Width; x = b.Left - S(4); }
            int left = x - gap + S(4), full = Math.Max(S(76) * 5 + S(8), dlFilter.SnugWidth), least = dlFilter.SqueezedWidth, find = S(120);
            bool below = least + gap + find > left;
            dlFilter.Width = below ? Math.Min(full, Math.Max(S(200), left)) : Math.Max(least, Math.Min(full, left - gap - find));
            if (below) dlSearch.SetBounds(0, dlSearch.Top, room, dlSearch.Height); else dlSearch.SetBounds(dlFilter.Width + gap, dlSearch.Top, left - dlFilter.Width - gap, dlSearch.Height);
            if (below != dlFindBelow) { dlFindBelow = below; ShowInstall(); }
            // a narrow box says less rather than "Find a down..."
            string cue = Ux.Wide("Find a download", dlSearch.Box.Font, TextFormatFlags.Default) <= dlSearch.Box.Width ? "Find a download" : "Find";
            if (Ux.CueOf(dlSearch.Box) != cue) { Ux.Cue(dlSearch.Box, cue); dlSearch.Invalidate(); }
        }

        // Visible answers no for anything on a page that isn't on show, so what should be there is kept here
        readonly HashSet<Control> dlShown = new HashSet<Control>();
        void ShowDlBtn(FlatBtn b, bool on)
        {
            if (on == dlShown.Contains(b)) return;
            if (on) dlShown.Add(b); else dlShown.Remove(b);
            b.Visible = on;
            LayoutDlBar();
        }

        // ------------------------------------------------------------ the list
        void RefreshDownloads(bool force)
        {
            if (dlList == null) return;
            if (DownloadsForTest) { dlRead = true; dlItems = SampleDownloadsForTest ?? SampleDownloads(); ShowDownloads(); return; }
            if (dlBusy) return;
            dlBusy = true;
            var st0 = st;
            bool alone = !Watcher.Running();   // no watcher (no files folder yet): the window looks after the queue itself
            Task.Run(() =>
            {
                try
                {
                    var l = Downloads.Refresh(st0, alone, out var done, out string prob);
                    if (alone && Downloads.PlaceDue(st0, l)) l = DlStore.Load();
                    if (alone && l.Any(x => x.State == "job")) Downloads.Pump(st0);
                    if (alone) Downloads.StartUnpacking(l);
                    if (alone) Downloads.TakeUntold();
                    return (list: l, prob: prob);
                }
                catch (Exception ex) { Log.Crash(ex); return (list: DlStore.Load(), prob: ex.Message); }
            }).ContinueWith(t =>
            {
                dlBusy = false;
                FollowedUp();
                if (IsDisposed || dlList.IsDisposed) return;
                dlItems = t.Result.list; dlRead = true;
                dlProblem = t.Result.prob;
                // nothing is going on and the list is as it was: the 150 finished rows needn't look for their files every second
                string same = dlItems.Any(x => x.Unfinished) || (DateTime.UtcNow - dlNoteAt).TotalSeconds < 6 ? null
                    : string.Join("|", dlItems.Count, File.Exists(DlStore.FilePath) ? File.GetLastWriteTimeUtc(DlStore.FilePath).Ticks : 0, dlProblem, hist.Version);
                if (!force && same != null && same == dlSame && (DateTime.UtcNow - dlSameAt).TotalSeconds < 10) return;
                dlSame = same; dlSameAt = DateTime.UtcNow; DlShowsForTest++;
                ShowDownloads();
            }, UiTasks.Here);
        }
        string dlProblem, dlSame; DateTime dlSameAt; public int DlShowsForTest;
        // tests: how many background follow-ups ran, and how many of them ran anywhere but the window's own thread (must be none)
        readonly int uiThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        int followUps, offThread;
        void FollowedUp() { followUps++; if (System.Threading.Thread.CurrentThread.ManagedThreadId != uiThread) offThread++; }
        public int FollowUpsForTest => followUps;
        public int OffThreadFollowUpsForTest => offThread;

        // a torrent, a magnet, or one handed to qBittorrent
        internal static bool IsTorrentItem(DlItem x) =>
            x.Kind == "torrent" || x.Kind == "qbit" || Downloads.IsTorrent((x.Url ?? "").Trim()) || Downloads.IsTorrent((x.Link ?? "").Trim());

        void ShowDownloads()
        {
            int pill = dlFilter?.Index ?? 0;
            var shown = dlItems.Where(DlMatches).Where(x => pill != 4 || IsTorrentItem(x)).ToList();
            if (pill == 4) pill = 0;   // Torrents: every torrent, in the usual three groups
            var going = shown.Where(x => x.Unfinished && (pill == 0 || pill == 1)).OrderBy(x => x.State == "active" ? 0 : x.State == "job" ? 1 : x.State == "waiting" ? 2 : 3).ThenBy(x => x.Added).ToList();
            var bad = shown.Where(x => x.State == "error" && (pill == 0 || pill == 3)).OrderByDescending(x => x.Added).ToList();
            var done = shown.Where(x => x.State == "done" && !x.Unfinished && (pill == 0 || pill == 2)).OrderByDescending(x => x.Finished).Take(150).ToList();
            var rows = new List<RowItem>();
            long speed = going.Sum(x => x.Speed);
            if (going.Count > 0) rows.Add(new RowItem { Header = true, Title = "Downloading", Right = speed > 0 ? Fmt.Bytes(speed) + "/s" : going.Count + (going.Count == 1 ? " item" : " items") });
            rows.AddRange(going.Select(DownloadRow));
            if (bad.Count > 0) rows.Add(new RowItem { Header = true, Title = "Didn't finish", Right = bad.Count == 1 ? "1 item" : bad.Count + " items" });
            rows.AddRange(bad.Select(DownloadRow));
            if (done.Count > 0) rows.Add(new RowItem { Header = true, Title = "Finished", Right = done.Count == 1 ? "1 file" : done.Count + " files" });
            rows.AddRange(done.Select(DownloadRow));
            dlList.Empty = !dlRead ? "Reading the list…" : dlItems.Count == 0 ? "Nothing here yet. Paste a link above, or drop a .torrent file here."
                : dlFind.Length > 0 ? "No downloads match \"" + dlFind + "\"."
                : (dlFilter?.Index ?? 0) == 4 ? "No torrents in the list. Paste a magnet link, or drop a .torrent file here."
                : pill == 1 ? "Nothing is downloading right now." : pill == 2 ? "No finished downloads in the list." : pill == 3 ? "Nothing failed. All good." : "Nothing here yet.";
            dlList.Find = dlFind.Length > 0 ? new[] { dlFind } : null;
            dlList.SetRows(rows);
            // the counts and the speed below are for everything, whatever the filter shows
            going = dlItems.Where(x => x.Unfinished).ToList();
            bad = dlItems.Where(x => x.State == "error").ToList();
            speed = going.Sum(x => x.Speed);

            int active = going.Count(x => x.State == "active"), waiting = going.Count(x => x.State == "waiting" || x.State == "job"), paused = going.Count(x => x.State == "paused");
            var bits = new List<string>();
            if (active > 0) bits.Add(active + " downloading" + (speed > 0 ? " at " + Fmt.Bytes(speed) + "/s" : ""));
            if (waiting > 0) bits.Add(waiting + " waiting");
            if (paused > 0) bits.Add(paused + " paused");
            dlSub.Text = dlProblem != null && going.Count > 0 ? "Downloads are stopped: " + dlProblem.TrimEnd('.') + "."
                : (DateTime.UtcNow - dlNoteAt).TotalSeconds < 4 ? dlNote
                : bits.Count > 0 ? string.Join(" · ", bits) + "."
                : DlStats.Line(dlItems, DateTime.Now) is string stats && stats.Length > 0 ? stats + "."
                : "Finished files land in " + ShortDir(st.DownloadDir) + (st.On ? " and get sorted like any other download." : ".");
            string pauseText = active + waiting > 0 || going.Count == 0 ? "Pause all" : "Resume all";
            if (dlPauseBtn.Text != pauseText) { dlPauseBtn.Text = pauseText; LayoutDlBar(); }
            ShowDlBtn(dlPauseBtn, going.Any(x => x.InAria || x.Kind == "video" || x.Kind == "osu" || x.State == "paused"));
            ShowDlBtn(dlClearBtn, dlItems.Any(x => x.State == "done" && !x.Unfinished));
            string failed = bad.Count > 0 ? "Failed " + bad.Count : "Failed";
            if (dlFilter.Items[3] != failed) { dlFilter.Items[3] = failed; dlFilter.Invalidate(); LayoutDlBar(); }
            ShowWhenDone();
            dlPauseBtn.Invalidate(); dlClearBtn.Invalidate();
        }

        static string ShortDir(string d)
        {
            if (Paths.Same(d, Paths.Downloads)) return "Downloads";
            string name = Path.GetFileName(d.TrimEnd('\\', '/'));
            return name.Length > 0 ? name : d;
        }

        RowItem DownloadRow(DlItem it)
        {
            var r = new RowItem { Tag = it, Key = it.Id, Title = it.Name.Length > 0 ? it.Name : it.Url, Sub = Downloads.Describe(it) };
            var k = it.Kind == "file" ? Classifier.ByExtension(it.Name) : it.Kind == "video" ? (it.Quality == "mp3" ? Kind.Audio : Kind.Videos) : (Kind?)null;
            r.Glyph = it.Kind == "qbit" ? DlGlyph.Down : it.Kind == "gallery" ? Glyphs.Gallery : it.Kind == "debrid" && it.State == "job" ? DlGlyph.Cloud : k != null ? Glyphs.Of(k.Value) : DlGlyph.Down;
            if (k != null) r.Tint = Theme.KindTint(k.Value);
            else if (it.Torrent || it.Kind == "torrent") r.Tint = Theme.KindTint(Kind.Folders);
            if (it.Source.Length > 0 && it.State != "error" && it.State != "job") r.Sub += " · " + it.Source;
            string mark = Downloads.PriorityMark(it);
            if (mark.Length > 0) r.Sub = mark + " · " + r.Sub;
            string sortTo = SortingTo(it);
            if (sortTo != null) r.Sub += " · " + sortTo;
            if (it.Kind == "osu")
            {
                if (OsuQueue.IsRender(it)) { r.Glyph = Glyphs.Of(Kind.Videos); r.Tint = Theme.KindTint(Kind.Videos); }
                if (it.State == "done") r.Sub = it.Note;
            }
            if (it.Kind == "osu" && it.State == "done" && it.Path.Length == 0)
            {
                r.Right = Glyphs.When(it.Finished); r.Compact = true;
                return r;
            }
            r.Roomy = it.State == "active" || it.State == "waiting" || it.State == "paused" || it.State == "job";   // room for the bar under the words
            switch (it.State)
            {
                case "active" when it.Kind == "osu":
                    r.Progress = it.JobPct >= 0 ? it.JobPct / 100f : 0;
                    r.Buttons.Add(("cancel", Glyphs.Remove, "Cancel"));
                    r.Buttons.Add(("pause", Glyphs.Pause, "Pause"));
                    break;
                case "active":
                    r.Progress = it.Size > 0 ? (float)it.Fraction : 0;
                    r.Right = it.Speed > 0 ? Fmt.Bytes(it.Speed) + "/s" : "";
                    r.Buttons.Add(("cancel", Glyphs.Remove, "Cancel"));
                    r.Buttons.Add(("pause", Glyphs.Pause, "Pause"));
                    break;
                case "waiting":
                    r.Progress = it.Size > 0 ? (float)it.Fraction : -1; r.ProgressQuiet = true;
                    r.Buttons.Add(("cancel", Glyphs.Remove, "Cancel"));
                    if (it.Kind != "video" && it.Kind != "osu") r.Buttons.Add(("top", DlGlyph.Top, "Start this one next"));
                    if (OsuQueue.Held(it)) r.Buttons.Add(("anyway", Glyphs.Play, "Render anyway"));
                    break;
                case "paused":
                    r.Progress = it.Size > 0 ? (float)it.Fraction : -1; r.ProgressQuiet = true; r.Dim = !it.Pick;
                    r.Buttons.Add(("cancel", Glyphs.Remove, "Cancel"));
                    if (it.Pick) r.Buttons.Add(("pick", DlGlyph.Pick, "Pick files"));
                    else r.Buttons.Add(("resume", Glyphs.Play, "Resume"));
                    break;
                case "place":
                    r.Buttons.Add(("cancel", Glyphs.Remove, "Remove, the file goes to the Recycle Bin"));
                    break;
                case "job":
                    if (it.JobPct >= 0) { r.Progress = it.JobPct / 100f; r.ProgressQuiet = true; }
                    r.Buttons.Add(("cancel", Glyphs.Remove, "Cancel"));
                    break;
                case "error":
                    r.Glyph = DlGlyph.Warn; r.Dim = true;
                    r.Right = Glyphs.When(it.Added);
                    r.Buttons.Add(("forget", Glyphs.Remove, "Remove from the list"));
                    r.Buttons.Add(("retry", DlGlyph.Retry, "Try again"));
                    if (it.Need.Length > 0 && EnginePacks.Get(it.Need) != null) r.Buttons.Add(("engine", DlGlyph.Down, "Get the engine"));
                    if (it.Kind == "file") r.Buttons.Add(("relink", DlGlyph.Link, "Try a new link"));
                    break;
                case "done" when it.Kind == "qbit":
                    r.Sub = "Sent to qBittorrent" + (it.Dir.Length > 0 ? " · saves to " + ShortDir(it.Dir) : "");
                    r.Right = Glyphs.When(it.Finished);
                    r.Compact = true;
                    if (QBittorrent.Find() != null) r.Buttons.Add(("qbit", Glyphs.Open, "Open qBittorrent"));
                    break;
                case "done":
                    string now = DlNow(it);
                    var m = MovedRecord(it.Path);
                    if (m != null && m.Reason == "you renamed it" && Paths.Same(m.To, now)) r.Sub = "Renamed to " + Path.GetFileName(now) + (it.Size > 0 ? " · " + Fmt.Bytes(it.Size) : "");
                    else if (m != null) r.Sub = "Sorted into " + (m.Kind == Kind.Custom ? st.FolderName(m.Kind, m.Custom) : st.Name(m.Kind)) + (it.Size > 0 ? " · " + Fmt.Bytes(it.Size) : "");
                    else if (it.Unzip == "recycled" && Directory.Exists(now)) r.Sub = "Unpacked into " + Path.GetFileName(now) + ", the archive is in the Recycle Bin";
                    else if (it.Unzip == "recycled" && it.UnzipTo.Length > 0 && File.Exists(now)) r.Sub = "Unpacked " + Path.GetFileName(now) + ", the archive is in the Recycle Bin";
                    else if (!Paths.Exists(now)) { r.Sub = "Moved or deleted" + (it.Size > 0 ? " · " + Fmt.Bytes(it.Size) : ""); r.Dim = true; }
                    r.Right = Glyphs.When(it.Finished);
                    r.Compact = true;   // finished: one short line, drag it out or copy it
                    if (Paths.Exists(now))
                    {
                        r.DragPath = now;
                        if (File.Exists(now)) r.Thumb = now;   // follows the file after it's sorted
                        r.Buttons.Add(("copy", DlGlyph.Copy, "Copy (paste it into a folder or a chat)"));
                        r.Buttons.Add(("show", Glyphs.Show, "Show in folder"));
                        r.Buttons.Add(("open", Glyphs.Open, "Open"));
                        r.Buttons.Add(("rename", Glyphs.Edit, "Rename"));
                    }
                    break;
            }
            return r;
        }

        // where a finished download is now: followed through sorting and renames, and for "Extract and clean"
        // (the archive went to the Recycle Bin) the folder it was unpacked into
        string DlNow(DlItem it)
        {
            // only moves made after this download landed count (an older file of the same name may have been sorted from there before)
            DateTime since = (it.Finished == DateTime.MinValue ? it.Added : it.Finished).AddMinutes(-1);
            string now = WhereNow(it.Path, since);
            if (it.Unzip == "recycled" && !Paths.Exists(now) && it.UnzipTo.Length > 0)
            {
                string one = WhereNow(it.UnzipTo, since);
                if (File.Exists(one)) return one;
            }
            if (it.Unzip == "recycled" && !Paths.Exists(now))
            {
                string un = WhereNow(Path.Combine(Path.GetDirectoryName(it.Path) ?? "", Path.GetFileNameWithoutExtension(it.Path)), since);
                if (Directory.Exists(un)) return un;
            }
            return now;
        }

        MoveRecord MovedRecord(string path) =>
            string.IsNullOrEmpty(path) ? null : MovesFrom(path).Where(r => r.State == MoveState.Done).OrderByDescending(r => r.When).FirstOrDefault();

        // the first move of this path at or after a time
        MoveRecord MovedAfter(string path, DateTime since) =>
            string.IsNullOrEmpty(path) ? null : MovesFrom(path).Where(r => r.State == MoveState.Done && r.When >= since).OrderBy(r => r.When).FirstOrDefault();

        // the history by where each file came from, made again only when the history changed: every row of Downloads asks,
        // every second while something downloads (and the Gallery asks from another thread)
        Tuple<int, ILookup<string, MoveRecord>> movesFrom;
        int movesRead;
        IEnumerable<MoveRecord> MovesFrom(string path)
        {
            // what the watcher just wrote counts too; one look at the file is enough for a whole list
            if (Environment.TickCount - movesRead > 100 || movesFrom == null) { hist.Refresh(); movesRead = Environment.TickCount; }
            int v = hist.Version;
            var now = movesFrom;
            if (now == null || now.Item1 != v)
                movesFrom = now = Tuple.Create(v, hist.All.ToLookup(r => Paths.Full(r.From), StringComparer.OrdinalIgnoreCase));
            return now.Item2[Paths.Full(path)];
        }

        // a finished download may have been sorted already (maybe more than once): follow it. With a time, each step must come
        // after the one before, so an older file that once had the same name is never mistaken for this one
        string WhereNow(string path) => WhereNow(path, DateTime.MinValue);
        string WhereNow(string path, DateTime since)
        {
            if (string.IsNullOrEmpty(path)) return "";
            if (since == DateTime.MinValue && Paths.Exists(path)) return path;
            if (since != DateTime.MinValue && Paths.Exists(path) && MovedAfter(path, since) == null) return path;
            string p = path;
            DateTime at = since;
            for (int hop = 0; hop < 6; hop++)
            {
                var m = since == DateTime.MinValue ? MovedRecord(p) : MovedAfter(p, at);
                if (m == null || Paths.Same(m.To, p)) break;
                p = m.To; at = m.When;
                if (Paths.Exists(p) && (since == DateTime.MinValue || MovedAfter(p, at.AddTicks(1)) == null)) return p;
            }
            return Paths.Exists(p) ? p : path;
        }

        public string OpenedForTest; public bool OpenFailsForTest;
        public void DownloadActForTest(RowItem row, string act) => OnDownloadAct(row, act);

        // opens a finished download in its own app; false when Windows couldn't (then the caller shows it in its folder)
        bool TryOpen(string path)
        {
            if (forTest) { OpenedForTest = "open:" + path; return !OpenFailsForTest; }
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); return true; }
            catch (Exception ex) { Log.Write("couldn't open " + path + ": " + ex.Message); return false; }
        }

        void OnDownloadAct(RowItem row, string act)
        {
            if (!(row.Tag is DlItem it)) return;
            if (act == "open" || act == "show")
            {
                string p = DlNow(it);
                // a click on a row that isn't finished does nothing (Show in folder is its own button and menu item)
                if (act == "open" && it.State != "done") return;
                if (act == "open" && Paths.Exists(p) && TryOpen(p)) return;
                // a click on a file that's gone (deleted, or moved by hand) says so; it doesn't open Explorer on the downloads folder
                if (act == "open" && !Paths.Exists(p)) { DlFlash("Couldn't find " + Path.GetFileName(p) + ". It was moved or deleted."); if (forTest) OpenedForTest = "gone:" + p; ShowDownloads(); return; }
                if (forTest) { OpenedForTest = "show:" + p; return; }
                if (Paths.Exists(p)) ShowInFolder(p);   // asked for, or opening it failed
                else if (Directory.Exists(it.Dir)) OpenPath(it.Dir);
                return;
            }
            if (act == "anyway") { OsuQueue.RenderAnyway(it.Id); ShowDownloads(); return; }
            if (act == "pick") { PickTorrentFiles(it); return; }
            if (act == "rename") { RenamePath(DlNow(it)); return; }
            if (act == "relink") { NewLink(it); return; }
            if (act == "engine") { GetEngineForDownload(it); return; }
            if (act == "checksum") { CheckSum(it); return; }
            if (act == "peek") { PeekInside(it); return; }
            if (act == "qbit") { if (!forTest) QBittorrent.Open(); return; }
            if (act == "copy" || act == "copypath")
            {
                string p = DlNow(it);
                if (!Paths.Exists(p)) return;
                if (act == "copypath") { try { Clipboard.SetText(p); } catch (Exception ex) { Log.Crash(ex); } }
                else if (File.Exists(p) && Classifier.ByExtension(p) is Kind k && (k == Kind.Images || k == Kind.Logos || k == Kind.PFPs)) CopyImage(p);
                else CopyFile(p);
                DlFlash("Copied " + Path.GetFileName(p) + ". Paste it into a folder or a chat.");
                ShowDownloads();
                return;
            }
            DlDo(() =>
            {
                switch (act)
                {
                    case "unpack": return Downloads.UnpackLater(it.Id);
                    case "pause": return Downloads.Pause(it.Id);
                    case "resume": return Downloads.Resume(st, it.Id);
                    case "cancel": return Downloads.Cancel(it.Id);
                    case "myself": return Downloads.DownloadMyself(st, it.Id);
                    case "retry": return Downloads.Retry(st, it.Id);
                    case "forget": return Downloads.Forget(it.Id);
                    case "top": return Downloads.ToTop(it.Id);
                }
                return null;
            });
        }

        // the torrent's file list comes from aria2 (off the UI thread), then the tick list
        void PickTorrentFiles(DlItem it)
        {
            Task.Run(() => { try { return Downloads.Files(it.Id); } catch (Exception ex) { Log.Crash(ex); return new List<Downloads.TorrentFile>(); } })
                .ContinueWith(t =>
                {
                    if (IsDisposed) return;
                    var files = t.Result;
                    if (files.Count == 0) { DarkDialog.Tell(this, "Not yet", "The torrent's file list hasn't arrived yet. Try again in a moment.", s); return; }
                    using (var d = new PickFilesDialog(it.Name, files, s))
                    {
                        if (d.ShowDialog(this) != DialogResult.OK) return;
                        var pick = d.Picked;
                        DlDo(() => Downloads.PickFiles(st, it.Id, pick));
                    }
                }, UiTasks.Here);
        }

        void PriorityMenu(ToolStrip m, List<DlItem> rows)
        {
            var sub = m.Sub("Priority", s).DropDown;
            foreach (var (name, p) in new[] { ("High", Downloads.High), ("Normal", 0), ("Low", Downloads.Low) })
            {
                int v = p;
                sub.Item(name, () => DlDo(() => Downloads.SetPriority(st, rows.Select(x => x.Id), v)), s, rows.All(x => x.Priority == v));
            }
        }

        // a queue action off the UI thread, then a fresh look
        void DlDo(Func<string> job, string title = "Couldn't do that")
        {
            Task.Run(() => { try { return job(); } catch (Exception ex) { Log.Crash(ex); return ex.Message; } })
                .ContinueWith(t =>
                {
                    if (IsDisposed) return;
                    if (t.Result != null) DarkDialog.Tell(this, title, t.Result, s);
                    RefreshDownloads(true);
                    if (!forTest) Native.TellChanged();   // the small download window shows it too
                }, UiTasks.Here);
        }

        void DownloadMenu(RowItem row)
        {
            if (!(row.Tag is DlItem it)) return;
            var m = Menus.Make(s);
            m.Head(it.Name.Length > 0 ? (it.Name.Length > 48 ? it.Name.Substring(0, 45) + "…" : it.Name) : "Download", s);
            string where = DlNow(it);
            bool got = it.State == "done" && Paths.Exists(where);
            var paths = got ? new List<string> { where } : new List<string>();
            if (got)
            {
                var icons = IconsFor(m, paths, copy: () => OnDownloadAct(row, "copy"), rename: () => OnDownloadAct(row, "rename"),
                    delete: () => DeleteFilesAsk(paths, r => { if (r.Paths.Count > 0) DlDo(() => Downloads.Forget(it.Id)); }));
                // not a newer file that took the same name
                if (File.Exists(where) && it.Size > 0 && new FileInfo(where).Length != it.Size) { var del = icons.Act(FileMenu.DeleteName); del.Run = null; del.Hint = "Another file has this name now"; }
            }
            if (Peek.CanWatch(it)) m.Item("Watch now", () => PeekAsk.Ask(it.Id), s, true);
            if (it.Kind == "qbit" && QBittorrent.Find() != null) m.Item("Open qBittorrent", () => OnDownloadAct(row, "qbit"), s, true);
            if (OsuQueue.Held(it)) m.Item("Render anyway", () => OnDownloadAct(row, "anyway"), s, true);
            if (Paths.Exists(where) || Directory.Exists(it.Dir)) m.Item("Show in folder", () => OnDownloadAct(row, "show"), s);
            if (got) { LookItems(m, where, () => LookRow(() => dlList, where, false)); ConvertToSub(m, paths); MoveSub(m, paths); m.StarItem(paths, s); m.SendToPhone(paths, s); }
            if (it.State == "active" || it.State == "waiting") m.Item("Pause", () => OnDownloadAct(row, "pause"), s);
            if (it.State == "paused") m.Item("Resume", () => OnDownloadAct(row, "resume"), s);
            if (it.State == "error") m.Item("Try again", () => OnDownloadAct(row, "retry"), s);
            if (Downloads.CanPrioritise(it)) PriorityMenu(m, new List<DlItem> { it });
            if (it.State == "error" && it.Kind == "file") m.Item("Try a new link…", () => OnDownloadAct(row, "relink"), s);
            if (it.Kind == "torrent" && it.InAria) m.Item(it.Pick ? "Pick files…" : "Change which files to get…", () => OnDownloadAct(row, "pick"), s, it.Pick);
            if (it.State == "done" && File.Exists(where) && Unpack.IsArchive(where) && it.Unzip != "wait" && it.Unzip != "busy")
            {
                m.Item(it.Unzip == "done" ? "Unpack again" : "Unpack here", () => OnDownloadAct(row, "unpack"), s);
                m.Item("What's inside…", () => OnDownloadAct(row, "peek"), s);
            }
            if (it.Unzip == "recycled") m.Item("Undo: put the archive back", () => DlDo(() => Downloads.Unrecycle(it.Id)), s);

            var sub = m.Sub("More", s);
            var more = sub.DropDown;
            if (got) more.Item("Copy path", () => OnDownloadAct(row, "copypath"), s);
            string link = Downloads.IsWebLink(it.Link) ? it.Link : it.Url;
            if (Downloads.IsWebLink(link) || Downloads.IsMagnet(link)) more.Item("Copy link", () => { try { Clipboard.SetText(link); } catch (Exception hid) { Log.Hidden(hid); } }, s);
            if (Paths.Exists(where)) more.Item("Put on the Shelf", () => { ShelfStore.Add(new[] { where }); ShelfStore.Show(); }, s);
            if (got && File.Exists(where)) more.Item("Check the checksum…", () => OnDownloadAct(row, "checksum"), s);
            if (it.State == "done" || it.Unfinished)
                more.Item(it.Temp ? "Not temporary" : "Temporary (Clean up suggests it after " + st.DlTempDays + " days)", () => DlDo(() => Downloads.SetTemp(it.Id, !it.Temp)), s);
            if (it.State == "active" || it.State == "waiting" || it.State == "paused") more.Item("Start at…", () => StartAtPick(it.Id, it.Name), s);
            if (it.State == "waiting" || it.State == "paused") more.Item("Start this one next", () => OnDownloadAct(row, "top"), s);
            if (it.Kind == "debrid") more.Item("Download it myself instead", () => OnDownloadAct(row, "myself"), s);
            if (it.Unfinished && it.State != "done") SortToMenu(more, it);
            SiteRuleMenu(more, it);
            if (it.InAria)
            {
                var speed = more.Sub("Speed" + (it.LimitKB > 0 ? " (now " + Fmt.Speed(it.LimitKB) + ")" : ""), s).DropDown;
                foreach (int kb in new[] { 0, 512, 2048, 10240 })
                {
                    int v = kb;
                    speed.Item(v == 0 ? "No limit" : Fmt.Speed(v), () => DlDo(() => Downloads.Limit(it.Id, v)), s, it.LimitKB == v);
                }
            }
            m.DropIfEmpty(sub);
            m.Sep(s);
            if (it.Unfinished) m.Item("Cancel and delete what's downloaded", () => OnDownloadAct(row, "cancel"), s);
            else m.Item("Remove from the list", () => OnDownloadAct(row, "forget"), s);
            m.Pop();
        }

        // a find box and filter pills: a name, a site or a link
        bool DlMatches(DlItem x)
        {
            if (dlOnly != null && !dlOnly.Contains(x.Id) && !dlOnly.Contains(x.Parent)) return false;   // opened from a popup: only what it was about
            if (dlFind.Length == 0) return true;
            foreach (var t in new[] { x.Name, x.Url, x.Link, x.Referer, x.Source, x.Group })
                if (!string.IsNullOrEmpty(t) && t.IndexOf(dlFind, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
        public void FindForTest(string text, int pill) { dlSearch.Box.Text = text; dlFilter.Index = pill; ShowDownloads(); }
        public void ShowDownloadsForTest() => RefreshDownloads(true);
        public RowList DownloadListForTest => dlList;

        // "Try a new link": an expired file-host link or a mirror, for a download that stopped
        public Func<string, string> NewLinkAnswerForTest;
        void NewLink(DlItem it)
        {
            string url;
            if (NewLinkAnswerForTest != null) url = NewLinkAnswerForTest(it.Url);
            else
                using (var d = new DarkInput("Try a new link", "Paste a fresh link for " + (it.Name.Length > 0 ? it.Name : "this file") + ". It keeps its name and folder, and carries on from what's already downloaded when it's the same file.", "", "Download", s))
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    url = d.Value;
                }
            if (string.IsNullOrWhiteSpace(url)) return;
            DlDo(() => Downloads.Relink(st, it.Id, url));
        }

        // "Check the checksum": paste the hash the site shows, Refill compares it with the file
        public Func<string, string> ChecksumAnswerForTest;
        public string ChecksumSaidForTest;
        void CheckSum(DlItem it)
        {
            string path = DlNow(it);
            string typed;
            if (ChecksumAnswerForTest != null) typed = ChecksumAnswerForTest(path);
            else
                using (var d = new DarkInput("Check the checksum", "Paste the MD5, SHA-1, SHA-256 or SHA-512 the site shows for " + Path.GetFileName(path) + ". Leave it empty to get the file's own SHA-256.", "", "Check", s))
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    typed = d.Value;
                }
            if (typed == null) return;
            if (string.IsNullOrWhiteSpace(typed))
            {
                // nothing pasted: work out the file's SHA-256 and copy it, so he can compare it himself
                Task.Run(() => { try { return File.Exists(path) ? Checksum.Of(path, "SHA-256") : null; } catch { return null; } }).ContinueWith(t =>
                {
                    if (IsDisposed) return;
                    string hash = t.IsFaulted ? null : t.Result;
                    ChecksumSaidForTest = hash == null ? "Refill couldn't read the file." : "The SHA-256 of " + Path.GetFileName(path) + " is " + hash + ". It's copied.";
                    if (forTest) return;
                    if (hash != null) try { Clipboard.SetText(hash); } catch (Exception hid) { Log.Hidden(hid); }
                    DarkDialog.Tell(this, hash == null ? "Couldn't read the file" : "The file's SHA-256", ChecksumSaidForTest, s);
                }, UiTasks.Here);
                return;
            }
            Task.Run(() => Checksum.Verify(path, typed)).ContinueWith(t =>
            {
                if (IsDisposed) return;
                var v = t.IsFaulted ? (false, null, null, "Refill couldn't check it.") : t.Result;
                ChecksumSaidForTest = v.Item4;
                if (forTest) return;
                DarkDialog.Tell(this, v.Item1 ? "Checksum matches" : "Checksum doesn't match", v.Item4, s);
            }, UiTasks.Here);
        }

        public string PeekSaidForTest;
        void PeekInside(DlItem it)
        {
            string path = DlNow(it);
            if (!forTest) { ZipBox(path); return; }   // the list with Take out and Extract here (MainWindow.Organise.cs)
            Task.Run(() => { var l = Unpack.Peek(path, out string err); return err ?? Unpack.PeekText(l); }).ContinueWith(t =>
            {
                if (IsDisposed) return;
                PeekSaidForTest = t.IsFaulted ? "Couldn't read it." : t.Result;
                if (!forTest) DarkDialog.Tell(this, "Inside " + Path.GetFileName(path), PeekSaidForTest, s);
            }, UiTasks.Here);
        }

        // "When downloads finish": sleep or shut down once the queue is empty (Refill running in the background does it)
        void ShowWhenDone()
        {
            if (dlWhenBtn == null) return;
            string v = WhenDone.Get();
            string t = v == "sleep" ? "Sleep" : v == "shutdown" ? "Shut down" : "";
            dlWhenBtn.AccessibleName = v == "sleep" ? "When everything is done: sleep" : v == "shutdown" ? "When everything is done: shut down" : "When everything is done: nothing";
            Hints.Set(navTip, dlWhenBtn, dlWhenBtn.AccessibleName);
            if (dlWhenBtn.Text != t) { dlWhenBtn.Text = t; dlWhenBtn.Invalidate(); }
            LayoutDlBar();
        }

        void WhenDoneMenu()
        {
            var m = Menus.Make(s);
            m.Head("When all downloads finish", s);
            string now = WhenDone.Get();
            foreach (var v in WhenDone.Choices)
            {
                string c = v;
                m.Item(WhenDone.Label(c) + (c == "nothing" ? "" : " (once)"), () => { WhenDone.Set(c); ShowWhenDone(); if (c != "nothing") DlFlash(WhenDone.Label(c) + " when the downloads finish. You get a minute's warning with a Cancel button."); ShowDownloads(); }, s, now == c);
            }
            m.Pop();
        }

        void SpeedMenu()
        {
            var m = Menus.Make(s);
            m.Head("Speed limit for all downloads", s);
            foreach (int kb in new[] { 0, 256, 512, 1024, 2048, 5120, 10240 })
            {
                int v = kb;
                m.Item(Fmt.Speed(v), () => SetSpeed(v), s, st.DlLimitKB == v);
            }
            m.Sep(s);
            m.Item("Other…", () =>
            {
                using (var d = new DarkInput("Speed limit", "In KB/s (1024 KB/s is 1 MB/s). 0 means no limit.", st.DlLimitKB.ToString(), "Set", s))
                    if (d.ShowDialog(this) == DialogResult.OK && int.TryParse(d.Value, out int kb2)) SetSpeed(Math.Max(0, Math.Min(10000000, kb2)));
            }, s);
            m.Pop();
        }

        void SetSpeed(int kb)
        {
            st.DlLimitKB = kb;
            Save();   // the watcher applies it too
            ShowSpeed();
            var copy = st;
            Task.Run(() => { try { if (Aria2.Ping()) Aria2.ApplyGlobal(copy); } catch (Exception hid) { Log.Hidden(hid); } });   // right away, mid-download
        }

        void PauseOrResumeAll()
        {
            bool pause = dlPauseBtn.Text.StartsWith("Pause");
            DlDo(() => pause ? Downloads.PauseAll() : Downloads.ResumeAll(st));
        }

        // ------------------------------------------------------------ adding
        internal void AddFromBox() => AddFromBox(null);
        void AddFromBox(string quality)
        {
            var links = Downloads.LinksIn(dlBox.Box.Text);
            if (links.Count == 0)
            {
                if (dlBox.Box.Text.Trim().Length > 0) DarkDialog.Tell(this, "No link there", "Paste a web link (https://…), a magnet link or the path of a .torrent file.", s);
                return;
            }
            AddLinks(links, () => dlBox.Box.Text = "", quality);
        }

        internal static Func<string> ClipForTest;
        // Ctrl+V on the Downloads page: copied links start downloading, but a page asks first what to take from it. False = there is no link in the clipboard
        internal bool PasteLinks()
        {
            string clip = null;
            try { clip = ClipForTest != null ? ClipForTest() : Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch (Exception hid) { Log.Hidden(hid); }
            clip = (clip ?? "").Trim();
            if (clip.Length == 0 || clip.Length > 20000) return false;
            var links = Downloads.LinksIn(clip);
            if (links.Count == 0) return false;
            dlLastClip = clip;
            dlBox.Box.Text = string.Join(" ", links); dlBox.Box.SelectAll();   // seen in the box until they are in
            Ui(() => { if (!OfferQuality()) AddFromBox("ask"); });
            return true;
        }

        void AddLinks(List<string> links, Action added = null, string quality = null)
        {
            // a single page link goes to the video look first, which needs no aria2
            bool pageOnly = links.Count == 1 && Downloads.LooksLikePage(links[0]) && !Downloads.IsTorrent(links[0]) && !GalleryGrab.IsReddit(links[0]);
            if (!Aria2.Installed && !DownloadsForTest && !pageOnly)
            {
                using (var d = new DarkConfirm("Install aria2 first?", "Refill downloads with aria2, a small free download engine (about 5 MB from its own GitHub page). Install it now? Your links stay in the box.", "Install", s))
                    if (d.ShowDialog(this) == DialogResult.OK) InstallAria2(() => AddLinks(links, added, quality));
                return;
            }
            var reqs = new List<DlRequest>();
            bool askedTorrent = false, torrentOk = false;
            foreach (var link in links)
            {
                var r = new DlRequest { Url = link, Source = "" };
                if (Downloads.IsTorrent(link) && !(st.HasDebrid && st.DlDebridTorrents))
                {
                    if (!askedTorrent)
                    {
                        askedTorrent = true;
                        using (var d = new DarkConfirm("Download the torrent on this PC?", "aria2 downloads it straight from the people sharing it, so they can see your IP address. With TorBox or Real-Debrid set up in Settings, those services fetch it for you instead." + (st.DlSeed ? "" : " Refill stops sharing it back once it's done."), "Download", s))
                            torrentOk = d.ShowDialog(this) == DialogResult.OK;
                    }
                    if (!torrentOk) continue;
                    r.Mode = "torrent";
                }
                else if (GalleryGrab.IsReddit(link)) r.Mode = "gallery";
                else if (links.Count == 1 && Downloads.LooksLikePage(link) && !(st.HasDebrid && st.DlHosters && DebridClient.IsHoster(link, st.Debrid)))
                {
                    // a page, not a file: look for a video on it first, then ask what he wants from it
                    PageLink(r, added, quality);
                    return;
                }
                reqs.Add(r);
            }
            if (reqs.Count == 1 && QuickDl.Worth(st, reqs[0]))
            {
                // one link: the Quick Download window (name, folder, sort it or not). It isn't modal, so pinned it can stay
                // open and take more links while the page keeps working; each Download it sends starts here.
                if (quickOpen != null && quickOpen.Alive) { quickOpen.Enqueue(reqs[0]); if (quickOpen.Visible) quickOpen.Activate(); added?.Invoke(); return; }
                var q = QuickWindow.Open(st, reqs[0], st.Zoom / 100f);
                quickOpen = q;
                if (!forTest) Watcher.EnsureRunning();   // it watches the queue and finishes what the window leaves
                q.Added += () => { added?.Invoke(); RefreshDownloads(true); };
                q.FormClosed += (o, e) =>
                {
                    if (ReferenceEquals(quickOpen, q)) quickOpen = null;
                    RefreshDlToggles();   // "Don't ask again"
                    if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)q.Dispose);
                };
                q.CenterOn(this);
                // not owned by this window: an owned one is minimized and hidden with it
                if (forTest) quickForTest = q; else { q.Show(); q.Activate(); }
                return;
            }
            if (reqs.Count > 0) StartAdds(reqs, added);
        }

        QuickWindow quickOpen;
        internal QuickWindow quickForTest;

        // a Settings switch changed from somewhere else (the Quick Download window's "Don't ask again")
        void RefreshDlToggles()
        {
            foreach (var t in dlToggles) if (t.Text.StartsWith("Ask where to save")) t.On = st.DlQuick;
        }

        void StartAdds(List<DlRequest> reqs, Action added)
        {
            if (!forTest) Watcher.EnsureRunning();   // it watches the queue and says when things finish
            added?.Invoke();   // the box clears as soon as he presses Download (a link that fails is named in the message)
            var copy = st;
            if (reqs.Count > 1) { string batch = DlItem.NewId(); foreach (var q in reqs) if (q.Batch.Length == 0) q.Batch = batch; }   // they get one popup together
            DlDo(() =>
            {
                var errs = new List<string>();
                foreach (var r in reqs)
                {
                    var res = Downloads.Add(copy, r);
                    if (res.Error != null) errs.Add((reqs.Count > 1 ? Downloads.NameFromUrl(r.Url) + ": " : "") + res.Error);
                }
                return errs.Count == 0 ? null : string.Join("\n", errs.Take(5));
            }, "Couldn't add it");
        }

        void InstallAria2(Action then = null)
        {
            if (dlInstalling) return;
            dlInstalling = true;
            dlInstallBtn.Enabled = false;
            dlInstallBtn.Text = "Installing…";
            Task.Run(() => Aria2.Install(msg => { try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { if (!IsDisposed) dlInstallText.Text = msg; })); } catch (InvalidOperationException) { } }))
                .ContinueWith(t =>
                {
                    dlInstalling = false;
                    if (IsDisposed) return;
                    dlInstallBtn.Enabled = true; dlInstallBtn.Text = "Install aria2";
                    string err = t.IsFaulted ? t.Exception?.GetBaseException().Message : t.Result;
                    if (err != null) { DarkDialog.Tell(this, "Couldn't install aria2", err, s); return; }
                    ShowInstall();
                    then?.Invoke();
                }, UiTasks.Here);
        }

        // links or .torrent files dragged onto the Downloads page (from the browser's address bar or a page)
        List<string> DroppedLinks(IDataObject data)
        {
            var found = new List<string>();
            try
            {
                if (data.GetData(DataFormats.FileDrop) is string[] files)
                {
                    found.AddRange(files.Where(f => f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(f)));
                    found.AddRange(files.Where(f => f.EndsWith(".url", StringComparison.OrdinalIgnoreCase)).Select(OpenWith.UrlIn).Where(u => u != null));   // a link dragged out of the address bar lands as a .url
                }
                else if (data.GetDataPresent(DataFormats.UnicodeText))
                    found.AddRange(Downloads.LinksIn(data.GetData(DataFormats.UnicodeText) as string));
                else if (data.GetDataPresent(DataFormats.Text))
                    found.AddRange(Downloads.LinksIn(data.GetData(DataFormats.Text) as string));
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return found;
        }

        // ------------------------------------------------------------ Settings > Downloads
        readonly List<Toggle> dlToggles = new List<Toggle>();
        Label dlExtLbl;
        Label dlFolderLbl, dlAtOnceVal, dlConnVal, dlCodeLbl, dlDebridNote; DarkBox dlKeyBox; Segmented dlDebridPick; FlatBtn dlTestBtn;

        public IReadOnlyList<RowItem> DownloadRowsForTest => dlList.Rows;
        public string DownloadSubForTest => dlSub.Text;
        public void ScrollSettingsForTest(int down) { SelectSection("downloads", false, false); SectionForTest("downloads").AutoScrollPosition = new Point(0, S(down)); }

        void ShowDlFolder() { if (dlFolderLbl != null) dlFolderLbl.Text = "Save to " + Short(st.DownloadDir) + (st.WatchedFolders().Any(d => Paths.Same(d, st.DownloadDir)) ? ". Refill watches it, so finished files get sorted." : ". Refill doesn't watch it, so finished files stay there."); }

        Segmented dlUnzipPick;
        Label dlHiddenLbl; FlatBtn dlUnhideBtn;
        public string HiddenCardsTextForTest => dlHiddenLbl?.Text;
        public void ShowHiddenAgainForTest() => UnhideAll();
        public Rectangle[] HiddenCardsBoundsForTest => new[] { kits.Values.SelectMany(k => k.Rows).First(r => r.Controls.Contains(dlUnhideBtn)).Text.Bounds, dlUnhideBtn.Bounds };   // the count is the row's comment
        void UnhideAll() { DlHistory.Unhide(_ => true, LandedFileForTest); UpdateHiddenCards(); if (page == PGallery) RefreshGallery(); }

        // "3 hidden cards" and the button that brings them back (Settings > Downloads)
        void UpdateHiddenCards()
        {
            if (dlHiddenLbl == null) return;
            int n = DlHistory.HiddenCards(LandedFileForTest).Count;
            dlHiddenLbl.Text = n == 0 ? "No hidden cards" : n == 1 ? "1 hidden card" : n + " hidden cards";
            dlUnhideBtn.Enabled = n > 0;
        }

        void ShowExtension()
        {
            if (dlExtLbl == null) return;
            dlExtLbl.Text = ExtensionStatus(st.DlBrowser, LocalApi.LastSeen(out var b, out var t) ? b : null, t, DateTime.UtcNow);
            dlExtLbl.ForeColor = st.DlBrowser && b.Length > 0 ? Theme.AccentText : Theme.Text;
            // the page's bright button only while it is the thing to do
            if (dlExtBtn != null && !dlExtBtn.IsDisposed && dlExtBtn.Primary != string.IsNullOrEmpty(b)) { dlExtBtn.Primary = string.IsNullOrEmpty(b); dlExtBtn.Invalidate(); }
        }

        internal static string ExtensionStatus(bool on, string browser, DateTime seenUtc, DateTime nowUtc)
        {
            if (!on) return "Browser downloads are off, so files you click stay in the browser. Turn on the switch below to send them to Refill.";
            if (string.IsNullOrEmpty(browser))
                return "Not set up yet. Click Get the extension, add it to your browser and paste in the pairing code.";
            var ago = nowUtc - seenUtc;
            string when = ago.TotalMinutes < 2 ? "just now" : ago.TotalHours < 1 ? (int)ago.TotalMinutes + " minutes ago"
                : ago.TotalDays < 1 ? ((int)ago.TotalHours == 1 ? "an hour ago" : (int)ago.TotalHours + " hours ago")
                : ((int)ago.TotalDays == 1 ? "yesterday" : (int)ago.TotalDays + " days ago");
            return "Connected to " + browser + " (last seen " + when + "). Every download you click there comes to Refill, apart from the sites and sizes below.";
        }

        void ShowCode()
        {
            if (dlCodeLbl == null) return;
            if (st.DlToken.Length == 0) { st.DlToken = Settings.NewToken(); Save(false); }
            dlCodeLbl.Text = st.DlToken;
        }

        void StepDl(ref int field, int dir, int min, int max, Label shown)
        {
            field = Math.Max(min, Math.Min(max, field + dir));
            shown.Text = field.ToString();
            Save();   // the watcher passes "at once" to aria2 right away
        }

        Label dlTorNote, dlDefNote; Segmented dlTorPick; FlatBtn dlExtBtn, dlDefBtn, dlUndoBtn;
        public string TorrentNoteForTest => dlTorNote?.Text;
        public string DefaultNoteForTest => dlDefNote?.Text;

        void ShowTorrents()
        {
            if (dlTorNote == null) return;
            string qb = QBittorrent.Find();
            string route = Downloads.TorrentRoute(st, "auto");
            string now = route == "qbit" ? "They open in qBittorrent" + (qb != null ? " (" + Short(Path.GetDirectoryName(qb)) + ")" : "") + ", which saves them to its own folder unless you pick one in Refill."
                : route == "debrid" ? "Refill sends them to " + DebridClient.ProviderDisplayName(st.Debrid) + ", then downloads the result."
                : "Refill downloads them on this PC.";
            dlTorNote.Text = st.DlTorrents == "qbittorrent" && qb == null ? "qBittorrent isn't installed, so " + char.ToLowerInvariant(now[0]) + now.Substring(1) : now;
            ShowDefault();
        }

        void ShowDefault()
        {
            if (dlDefNote == null) return;
            var state = forTest && DefaultApp.FakeForTest == null ? (false, false, false) : DefaultApp.Now(Application.ExecutablePath);
            dlDefNote.Text = DefaultApp.Describe(state);
            dlDefBtn.Text = state.Item1 && state.Item2 ? "Default" : "Make default";
            dlDefBtn.Enabled = !(state.Item1 && state.Item2);
            dlKit?.SetShown(dlUndoBtn, state.Item3 || state.Item1 || state.Item2);
        }

        void MakeDefault()
        {
            string err = DefaultApp.Make(Application.ExecutablePath, out bool askWindows);
            if (err != null) { DarkDialog.Tell(this, "Couldn't make Refill the default", err, s); return; }
            ShowDefault();
            if (askWindows && !forTest)
                DarkDialog.Tell(this, "One more step in Windows", "Windows opened its Default apps page for Refill. Set .torrent and MAGNET to Refill there, then come back.", s);
        }

        void UndoDefault()
        {
            string err = DefaultApp.Undo();
            if (err != null) { DarkDialog.Tell(this, "Couldn't undo it", err, s); return; }
            ShowDefault();
        }

        Label arcNote; FlatBtn arcDefBtn, arcUndoBtn;
        public string ArchiveNoteForTest => arcNote?.Text;
        void ShowArchiveDefault()
        {
            if (arcNote == null) return;
            bool real = !forTest || DefaultApp.FakeForTest != null;
            int opens = real ? ArchiveShell.Opens(DefaultApp.Read) : 0;
            bool registered = real && ArchiveShell.Registered(DefaultApp.Read);
            arcNote.Text = ArchiveShell.Describe(opens, registered);
            bool all = opens == ArchiveShell.Endings.Length;
            arcDefBtn.Text = all ? "Default" : "Make default";
            arcDefBtn.Enabled = !all;
            dlKit?.SetShown(arcUndoBtn, registered);
        }
        void MakeArchiveDefault()
        {
            string err = ArchiveShell.Make(Application.ExecutablePath, out bool askWindows);
            if (err != null) { DarkDialog.Tell(this, "Couldn't make Refill the default", err, s); return; }
            ShowArchiveDefault();
            if (askWindows && !forTest) DarkDialog.Tell(this, "One more step in Windows", "Windows opened its Default apps page for Refill. Set .zip, .7z and .rar to Refill there, then come back.", s);
        }
        void UndoArchiveDefault()
        {
            string err = ArchiveShell.Undo();
            if (err != null) { DarkDialog.Tell(this, "Couldn't undo it", err, s); return; }
            ShowArchiveDefault();
        }
        public void MakeArchiveDefaultForTest() => MakeArchiveDefault();
        public void UndoArchiveDefaultForTest() => UndoArchiveDefault();

        public void MakeDefaultForTest() => MakeDefault();
        public void UndoDefaultForTest() => UndoDefault();

        void ShowDebrid()
        {
            ShowTorrents();
            if (dlKeyBox == null) return;
            bool on = st.Debrid.Length > 0;
            dlKeyBox.Enabled = on; dlTestBtn.Enabled = on;
            dlDebridNote.Text = !on ? "Magnets download on this PC with aria2, and file-host links download for free (slowly, if the site allows it)."
                : st.DebridKey.Length == 0 ? "Paste your API key from " + (st.Debrid == "torbox" ? "torbox.app > Settings > API key" : "real-debrid.com/apitoken") + ". It's kept encrypted for your Windows account."
                : DebridClient.ProviderDisplayName(st.Debrid) + " is set up. " + (st.DlDebridTorrents && st.DlHosters ? "Magnets and file-host links go through it." : st.DlDebridTorrents ? "Magnets go through it." : st.DlHosters ? "File-host links go through it." : "Both uses are off, so nothing goes through it.");
            dlTestBtn.Invalidate();
        }

        void TestDebrid()
        {
            st.DebridKey = dlKeyBox.Box.Text.Trim();
            Save();
            ShowDebrid();
            if (st.DebridKey.Length == 0) return;
            dlTestBtn.Enabled = false; dlTestBtn.Text = "Testing…";
            string prov = st.Debrid, key = st.DebridKey;
            Task.Run(() => Downloads.Client.TestConnectionAsync(prov, key, System.Threading.CancellationToken.None).GetAwaiter().GetResult())
                .ContinueWith(t =>
                {
                    if (IsDisposed) return;
                    dlTestBtn.Enabled = true; dlTestBtn.Text = "Save and test"; dlTestBtn.Invalidate();
                    var r = t.IsFaulted ? null : t.Result;
                    dlDebridNote.Text = r != null && r.IsOk ? DebridClient.ProviderDisplayName(prov) + " works. Magnets and file-host links go through it."
                        : "That didn't work: " + (r?.Message ?? t.Exception?.GetBaseException().Message ?? "no answer") + ".";
                }, UiTasks.Here);
        }

        void GetExtension()
        {
            if (st.DlToken.Length == 0) ShowCode();
            if (!st.DlBrowser) { st.DlBrowser = true; Save(); foreach (var t in dlToggles.Where(t => t.Text.StartsWith("Take downloads"))) t.On = true; }
            string dir, err = BrowserExtension.Export(st, out dir);
            if (err != null) { DarkDialog.Tell(this, "Couldn't save the extension", err, s); return; }
            OpenPath(dir);
            DarkDialog.Tell(this, "Add it to your browser", "1. Open chrome://extensions (edge://extensions in Edge).\n2. Turn on Developer mode.\n3. Click Load unpacked and pick the folder that just opened.\n\nIt's already paired with Refill. After a Refill update, click Get the extension again and press the reload arrow on the extension.", s);
        }

        // ------------------------------------------------------------ the offscreen render's sample rows
        internal static List<DlItem> SampleDownloads()
        {
            var now = DateTime.UtcNow;
            return new List<DlItem>
            {
                new DlItem { Id = "a", Gid = "1", Name = "ubuntu-24.04.1-desktop-amd64.iso", Kind = "file", State = "active", Size = 6114770944, Have = 2654208000, Speed = 8650000, Source = "Browser", Added = now },
                new DlItem { Id = "b", Name = "Big Buck Bunny 4K", Kind = "debrid", State = "job", Job = "wait", JobPct = 62, Source = "TorBox", Added = now },
                new DlItem { Id = "c", Gid = "2", Name = "blender-4.3.0-windows-x64.msi", Kind = "file", State = "paused", Size = 349175808, Have = 104857600, Added = now },
                new DlItem { Id = "d", Gid = "3", Name = "photos-2024.zip", Kind = "file", State = "waiting", Added = now },
                new DlItem { Id = "e", Name = "report-final.pdf", Kind = "file", State = "error", Error = "The file isn't there any more (404).", Added = now.AddMinutes(-20) },
                new DlItem { Id = "f", Name = "Lofi Beats Vol 3.flac", Kind = "file", State = "done", Size = 48234496, Finished = now.AddMinutes(-3), Source = "Real-Debrid" },
                new DlItem { Id = "g", Name = "setup-7zip.exe", Kind = "file", State = "done", Size = 1572864, Finished = now.AddHours(-2) },
            };
        }
    }
}
