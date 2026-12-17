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
                else if (e.KeyCode == Keys.Escape && dlBox.Box.Text.Length > 0) { dlBox.Box.Text = ""; e.SuppressKeyPress = true; }
            };
            p.Controls.Add(dlBox);
            dlAddBtn = Btn(p, "Download", w - S(100), S(74), S(100), AddFromBox, true, true);

            int y = S(120);
            dlSpeedBtn = Btn(p, "", 0, y, S(170), SpeedMenu);
            dlPauseBtn = Btn(p, "Pause all", S(178), y, S(120), PauseOrResumeAll);
            dlClearBtn = Btn(p, "Clear finished", w - S(140), y, S(140), () => { Downloads.ClearFinished(); RefreshDownloads(true); }, false, true);
            dlWhenBtn = Btn(p, "", S(306), y, S(150), WhenDoneMenu);
            ShowWhenDone();

            // find a download, and show one group at a time
            dlFilter = new Segmented(s, "All", "Active", "Finished", "Failed", "Torrents") { Location = new Point(0, S(166)) };
            dlFilter.Size = new Size(S(76) * 5 + S(8), S(36));
            dlFilter.Picked += i => ShowDownloads();
            p.Controls.Add(dlFilter);
            dlSearch = new DarkBox(s) { Location = new Point(S(320), S(166)), Size = new Size(w - S(320) - S(174), S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            dlSearch.Box.HandleCreated += (o, e) => Ux.Cue(dlSearch.Box, "Find a download");
            dlSearch.Box.TextChanged += (o, e) => { dlFind = dlSearch.Box.Text.Trim(); ShowDownloads(); };
            dlSearch.Box.KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape && dlSearch.Box.Text.Length > 0) { dlSearch.Box.Text = ""; e.SuppressKeyPress = true; } };
            p.Controls.Add(dlSearch);

            dlInstall = new SPanel { Location = new Point(0, S(166)), Size = new Size(w, S(92)), BackColor = Theme.Bg, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Visible = false };
            dlInstall.Paint += (o, e) => { e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; Theme.Tile(e.Graphics, new Rectangle(0, 0, dlInstall.Width - 1, dlInstall.Height - 1), Theme.Card, S(8), s); };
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
                Location = new Point(0, S(212)), Size = new Size(w, p.Height - S(212)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Empty = "Nothing here yet. Paste a link above, or drop a .torrent file here.",
            };
            dlList.Act += OnDownloadAct;
            dlList.Menu += (it, pt) => { if (!DownloadsMenuMany()) DownloadMenu(it); };
            dlList.DeleteKey += DownloadsDeleteKey;
            p.Controls.Add(dlList);
            dlViewBtn = ViewBtn(p, dlList, "downloads", w - S(166), S(166));
            p.Resize += (o, e) => LayoutDlBar();
            LayoutDlBar();

            dlTimer?.Dispose();
            dlTimer = new Timer { Interval = 1000 };
            dlTimer.Tick += (o, e) => { try { if (page == PDownloads && Visible && WindowState != FormWindowState.Minimized) RefreshDownloads(false); } catch (Exception ex) { Log.Crash(ex); } };
            if (!forTest) dlTimer.Start();
            ShowSpeed();
            ShowInstall();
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
            catch { }
        }

        void ShowInstall()
        {
            if (dlInstall == null) return;
            bool need = !Aria2.Installed && !DownloadsForTest;
            dlInstall.Visible = need;
            int row = need ? S(266) : S(166), top = row + S(46);
            if (dlFilter != null) { dlFilter.Top = row; dlSearch.Top = row; if (dlViewBtn != null) dlViewBtn.Top = row; }
            if (dlList.Top != top) { dlList.Height += dlList.Top - top; dlList.Top = top; }
        }

        void ShowSpeed() { if (dlSpeedBtn != null) { dlSpeedBtn.Text = "Speed: " + Fmt.Speed(st.DlLimitKB); dlSpeedBtn.Invalidate(); LayoutDlBar(); } }

        // the two rows over the list share the page's width: at full size every button keeps its own width, and on a
        // narrow window or a high zoom they all give up some padding instead of running into each other
        void LayoutDlBar()
        {
            if (dlClearBtn == null || dlViewBtn == null || dlFilter == null) return;
            var p = dlClearBtn.Parent;
            int room = p.ClientSize.Width, gap = S(8);
            var top = new Control[] { dlSpeedBtn, dlPauseBtn, dlWhenBtn, dlClearBtn };
            int[] w1 = FitWidths(top.Select(b => b.Text).ToArray(), new[] { S(170), S(120), S(150), S(140) }, room - gap * 3 - S(8));
            int x = 0;
            for (int i = 0; i < 3; i++) { top[i].SetBounds(x, top[i].Top, w1[i], top[i].Height); x += w1[i] + gap; }
            dlClearBtn.SetBounds(room - w1[3], dlClearBtn.Top, w1[3], dlClearBtn.Height);

            // the find box takes what is left between the pills and View; below its least width the other two give way
            int findLeast = S(120), pillLeast = S(62) * 5 + S(8), pillFull = S(76) * 5 + S(8);
            int[] w2 = FitWidths(new[] { dlViewBtn.Text }, new[] { S(166) }, room - pillFull - findLeast - gap * 2);
            int pills = Math.Max(pillLeast, Math.Min(pillFull, room - w2[0] - findLeast - gap * 2));
            dlFilter.Width = pills;
            dlViewBtn.SetBounds(room - w2[0], dlViewBtn.Top, w2[0], dlViewBtn.Height);
            dlSearch.SetBounds(pills + gap, dlSearch.Top, Math.Max(S(60), dlViewBtn.Left - gap - pills - gap), dlSearch.Height);
        }

        // widths for a row of buttons: their own width when there is room, down to their text plus a little padding,
        // and in between share what there is
        int[] FitWidths(string[] texts, int[] full, int avail)
        {
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int[] snug = texts.Select((t, i) => Math.Min(full[i], TextRenderer.MeasureText(t ?? "", fBody, Size.Empty, flags).Width + S(24))).ToArray();
            int fullSum = full.Sum(), snugSum = snug.Sum();
            if (avail >= fullSum) return full;
            if (avail <= snugSum || fullSum == snugSum) return snug;
            return full.Select((f, i) => snug[i] + (f - snug[i]) * (avail - snugSum) / (fullSum - snugSum)).ToArray();
        }

        // ------------------------------------------------------------ the list
        void RefreshDownloads(bool force)
        {
            if (dlList == null) return;
            if (DownloadsForTest) { dlItems = SampleDownloadsForTest ?? SampleDownloads(); ShowDownloads(); return; }
            if (dlBusy) return;
            dlBusy = true;
            var st0 = st;
            bool alone = !Watcher.Running();   // no watcher (no files folder yet): the window looks after the queue itself
            Task.Run(() =>
            {
                try
                {
                    var l = Downloads.Refresh(st0, alone, out var done, out string prob);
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
                dlItems = t.Result.list;
                dlProblem = t.Result.prob;
                ShowDownloads();
            }, UiTasks.Here);
        }
        string dlProblem;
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
            dlList.Empty = dlItems.Count == 0 ? "Nothing here yet. Paste a link above, or drop a .torrent file here."
                : dlFind.Length > 0 ? "No downloads match \"" + dlFind + "\"."
                : (dlFilter?.Index ?? 0) == 4 ? "No torrents in the list. Paste a magnet link, or drop a .torrent file here."
                : pill == 1 ? "Nothing is downloading right now." : pill == 2 ? "No finished downloads in the list." : pill == 3 ? "Nothing failed. All good." : "Nothing here yet.";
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
            if (bad.Count > 0) bits.Add(bad.Count + " didn't finish");
            dlSub.Text = dlProblem != null && going.Count > 0 ? "Downloads are stopped: " + dlProblem + "."
                : (DateTime.UtcNow - dlNoteAt).TotalSeconds < 4 ? dlNote
                : bits.Count > 0 ? string.Join(" · ", bits) + "."
                : DlStats.Line(dlItems, DateTime.Now) is string stats && stats.Length > 0 ? stats + "."
                : "Finished files land in " + ShortDir(st.DownloadDir) + (st.On ? " and get sorted like any other download." : ".");
            string pauseText = active + waiting > 0 || going.Count == 0 ? "Pause all" : "Resume all";
            if (dlPauseBtn.Text != pauseText) { dlPauseBtn.Text = pauseText; LayoutDlBar(); }
            dlPauseBtn.Enabled = going.Any(x => x.InAria);
            dlClearBtn.Enabled = dlItems.Any(x => x.State == "done" && !x.Unfinished);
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
            var k = it.Kind == "file" ? Classifier.ByExtension(it.Name) : null;
            r.Glyph = it.Kind == "qbit" ? DlGlyph.Down : it.Kind == "gallery" ? Glyphs.Gallery : it.Kind == "debrid" && it.State == "job" ? DlGlyph.Cloud : k != null ? Glyphs.Of(k.Value) : DlGlyph.Down;
            if (k != null) r.Tint = Theme.KindTint(k.Value);
            else if (it.Torrent || it.Kind == "torrent") r.Tint = Theme.KindTint(Kind.Folders);
            if (it.Source.Length > 0 && it.State != "error" && it.State != "job") r.Sub += " · " + it.Source;
            string sortTo = SortingTo(it);
            if (sortTo != null) r.Sub += " · " + sortTo;
            switch (it.State)
            {
                case "active":
                    r.Progress = it.Size > 0 ? (float)it.Fraction : 0;
                    r.Right = it.Speed > 0 ? Fmt.Bytes(it.Speed) + "/s" : "";
                    r.Buttons.Add(("cancel", Glyphs.Remove, "Cancel"));
                    r.Buttons.Add(("pause", Glyphs.Pause, "Pause"));
                    break;
                case "waiting":
                    r.Progress = it.Size > 0 ? (float)it.Fraction : -1; r.ProgressQuiet = true;
                    r.Buttons.Add(("cancel", Glyphs.Remove, "Cancel"));
                    r.Buttons.Add(("top", DlGlyph.Top, "Start this one next"));
                    break;
                case "paused":
                    r.Progress = it.Size > 0 ? (float)it.Fraction : -1; r.ProgressQuiet = true; r.Dim = !it.Pick;
                    r.Buttons.Add(("cancel", Glyphs.Remove, "Cancel"));
                    if (it.Pick) r.Buttons.Add(("pick", DlGlyph.Pick, "Pick files"));
                    else r.Buttons.Add(("resume", Glyphs.Play, "Resume"));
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
            if (it.Unzip == "recycled" && !Paths.Exists(now))
            {
                string un = WhereNow(Path.Combine(Path.GetDirectoryName(it.Path) ?? "", Path.GetFileNameWithoutExtension(it.Path)), since);
                if (Directory.Exists(un)) return un;
            }
            return now;
        }

        MoveRecord MovedRecord(string path) =>
            string.IsNullOrEmpty(path) ? null : hist.All.Where(r => r.State == MoveState.Done && Paths.Same(r.From, path)).OrderByDescending(r => r.When).FirstOrDefault();

        // the first move of this path at or after a time
        MoveRecord MovedAfter(string path, DateTime since) =>
            string.IsNullOrEmpty(path) ? null : hist.All.Where(r => r.State == MoveState.Done && r.When >= since && Paths.Same(r.From, path)).OrderBy(r => r.When).FirstOrDefault();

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
            if (act == "pick") { PickTorrentFiles(it); return; }
            if (act == "rename") { RenamePath(DlNow(it)); return; }
            if (act == "relink") { NewLink(it); return; }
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

        // a queue action off the UI thread, then a fresh look
        void DlDo(Func<string> job, string title = "Couldn't do that")
        {
            Task.Run(() => { try { return job(); } catch (Exception ex) { Log.Crash(ex); return ex.Message; } })
                .ContinueWith(t =>
                {
                    if (IsDisposed) return;
                    if (t.Result != null) DarkDialog.Tell(this, title, t.Result, s);
                    RefreshDownloads(true);
                }, UiTasks.Here);
        }

        void DownloadMenu(RowItem row)
        {
            if (!(row.Tag is DlItem it)) return;
            var m = Menus.Make(s);
            m.Head(it.Name.Length > 0 ? (it.Name.Length > 48 ? it.Name.Substring(0, 45) + "…" : it.Name) : "Download", s);
            string where = DlNow(it);
            if (it.Kind == "qbit" && QBittorrent.Find() != null) m.Item("Open qBittorrent", () => OnDownloadAct(row, "qbit"), s, true);
            if (it.State == "done" && Paths.Exists(where))
            {
                m.Item("Open", () => OpenPath(where), s, true);
                m.Item("Copy", () => OnDownloadAct(row, "copy"), s);
                m.Item("Copy path", () => OnDownloadAct(row, "copypath"), s);
                m.Item("Rename…", () => OnDownloadAct(row, "rename"), s);
                if (File.Exists(where)) m.Item("Check the checksum…", () => OnDownloadAct(row, "checksum"), s);
                if (it.State == "done") ConvertItems(m, where);
            }
            if (Paths.Exists(where) || Directory.Exists(it.Dir)) m.Item("Show in folder", () => OnDownloadAct(row, "show"), s);
            if (it.State == "active" || it.State == "waiting") m.Item("Pause", () => OnDownloadAct(row, "pause"), s);
            if (it.State == "paused") m.Item("Resume", () => OnDownloadAct(row, "resume"), s);
            if (it.State == "waiting" || it.State == "paused") m.Item("Start this one next", () => OnDownloadAct(row, "top"), s);
            if (it.Kind == "torrent" && it.InAria) m.Item(it.Pick ? "Pick files…" : "Change which files to get…", () => OnDownloadAct(row, "pick"), s, it.Pick);
            if (it.State == "done" && File.Exists(where) && Unpack.IsArchive(where) && it.Unzip != "wait" && it.Unzip != "busy")
            {
                m.Item(it.Unzip == "done" ? "Unpack again" : "Unpack here", () => OnDownloadAct(row, "unpack"), s);
                m.Item("What's inside…", () => OnDownloadAct(row, "peek"), s);
            }
            if (it.State == "done" || it.Unfinished)
                m.Item(it.Temp ? "Not temporary" : "Temporary (Clean up suggests it after " + st.DlTempDays + " days)", () => DlDo(() => Downloads.SetTemp(it.Id, !it.Temp)), s);
            if (it.Unzip == "recycled") m.Item("Undo: put the archive back", () => DlDo(() => Downloads.Unrecycle(it.Id)), s);
            if (it.InAria)
            {
                m.Sep(s);
                m.Head("Speed for this one" + (it.LimitKB > 0 ? " (now " + Fmt.Speed(it.LimitKB) + ")" : ""), s);
                foreach (int kb in new[] { 0, 512, 2048, 10240 })
                {
                    int v = kb;
                    m.Item(v == 0 ? "No limit" : Fmt.Speed(v), () => DlDo(() => Downloads.Limit(it.Id, v)), s, it.LimitKB == v);
                }
            }
            if (it.Unfinished && it.State != "done") SortToMenu(m, it);
            SiteRuleMenu(m, it);
            m.Sep(s);
            string link = Downloads.IsWebLink(it.Link) ? it.Link : it.Url;
            if (Downloads.IsWebLink(link) || Downloads.IsMagnet(link)) m.Item("Copy link", () => { try { Clipboard.SetText(link); } catch { } }, s);
            if (it.State == "error") m.Item("Try again", () => OnDownloadAct(row, "retry"), s);
            if (it.State == "error" && it.Kind == "file") m.Item("Try a new link…", () => OnDownloadAct(row, "relink"), s);
            if (it.Unfinished) m.Item("Cancel and delete what's downloaded", () => OnDownloadAct(row, "cancel"), s);
            else m.Item("Remove from the list", () => OnDownloadAct(row, "forget"), s);
            if (it.State == "done" && File.Exists(where))
                m.Item("Delete the file", () =>
                {
                    using (var d = new DarkConfirm("Delete " + Path.GetFileName(where) + "?", "It goes to the Recycle Bin, so you can get it back from there.", "Delete", s))
                        if (d.ShowDialog(this) != DialogResult.OK) return;
                    if (!Native.Recycle(where)) DarkDialog.Tell(this, "Couldn't delete it", Native.LastRecycleWhy ?? "Windows wouldn't let Refill recycle it. It may be open in another app.", s);
                    else DlDo(() => Downloads.Forget(it.Id));
                }, s);
            m.Pop();
        }

        // a find box and filter pills: a name, a site or a link
        bool DlMatches(DlItem x)
        {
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
                    if (hash != null) try { Clipboard.SetText(hash); } catch { }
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
            string t = v == "sleep" ? "Then: sleep" : v == "shutdown" ? "Then: shut down" : "When done…";
            if (dlWhenBtn.Text != t) { dlWhenBtn.Text = t; dlWhenBtn.Invalidate(); LayoutDlBar(); }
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
            Task.Run(() => { try { if (Aria2.Ping()) Aria2.ApplyGlobal(copy); } catch { } });   // right away, mid-download
        }

        void PauseOrResumeAll()
        {
            bool pause = dlPauseBtn.Text.StartsWith("Pause");
            DlDo(() => pause ? Downloads.PauseAll() : Downloads.ResumeAll(st));
        }

        // ------------------------------------------------------------ adding
        void AddFromBox()
        {
            var links = Downloads.LinksIn(dlBox.Box.Text);
            if (links.Count == 0)
            {
                if (dlBox.Box.Text.Trim().Length > 0) DarkDialog.Tell(this, "No link there", "Paste a web link (https://…), a magnet link or the path of a .torrent file.", s);
                return;
            }
            AddLinks(links, () => dlBox.Box.Text = "");
        }

        void AddLinks(List<string> links, Action added = null)
        {
            if (!Aria2.Installed && !DownloadsForTest)
            {
                using (var d = new DarkConfirm("Install aria2 first?", "Refill downloads with aria2, a small free download engine (about 5 MB from its own GitHub page). Install it now? Your links stay in the box.", "Install", s))
                    if (d.ShowDialog(this) == DialogResult.OK) InstallAria2(() => AddLinks(links, added));
                return;
            }
            var reqs = new List<DlRequest>();
            bool askedTorrent = false, torrentOk = false;
            foreach (var link in links)
            {
                var r = new DlRequest { Url = link, Source = "" };
                if (Downloads.IsTorrent(link) && !st.HasDebrid)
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
                    // a page, not a file: ask what he wants from it
                    var m = Menus.Make(s);
                    m.Head("That looks like a web page", s);
                    m.Item("Get the pictures on it", () => { r.Mode = "gallery"; StartAdds(new List<DlRequest> { r }, added); }, s, true);
                    m.Item("Download it as a file", () => { r.Mode = "file"; StartAdds(new List<DlRequest> { r }, added); }, s);
                    m.Pop();
                    return;
                }
                reqs.Add(r);
            }
            if (reqs.Count == 1 && QuickDl.Worth(st, reqs[0]))
            {
                // one link: the Quick Download window (name, folder, sort it or not). It isn't modal, so pinned it can stay
                // open and take more links while the page keeps working; each Download it sends starts here.
                if (quickOpen != null && !quickOpen.IsDisposed && quickOpen.Visible) { quickOpen.Enqueue(reqs[0]); quickOpen.Activate(); added?.Invoke(); return; }
                var q = new QuickWindow(st, reqs[0], s);
                quickOpen = q;
                bool first = true;
                q.Chosen += picked =>
                {
                    st.DlRecent = Settings.Load().DlRecent;   // it saved the folder as recent; keep this copy in step
                    if (!st.DlQuick || !Settings.Load().DlQuick) { st.DlQuick = false; RefreshDlToggles(); }
                    st.DlQuickPin = Settings.Load().DlQuickPin;
                    StartAdds(new List<DlRequest> { picked }, first ? added : null);
                    first = false;
                };
                q.FormClosed += (o, e) => { if (ReferenceEquals(quickOpen, q)) quickOpen = null; BeginInvoke((Action)q.Dispose); };
                q.CenterOn(this);
                if (forTest) quickForTest = q; else q.Show(this);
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
            Task.Run(() => Aria2.Install(msg => BeginInvoke((Action)(() => { if (!IsDisposed) dlInstallText.Text = msg; }))))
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
            catch { }
            return found;
        }

        // ------------------------------------------------------------ Settings > Downloads
        readonly List<Toggle> dlToggles = new List<Toggle>();
        Label dlExtLbl;
        Label dlFolderLbl, dlAtOnceVal, dlConnVal, dlCodeLbl, dlDebridNote; DarkBox dlKeyBox; Segmented dlDebridPick; FlatBtn dlTestBtn;

        int dlSettingsTop;
        public IReadOnlyList<RowItem> DownloadRowsForTest => dlList.Rows;
        public string DownloadSubForTest => dlSub.Text;
        public void ScrollSettingsForTest(int down) { pagePanels[SettingsPage].AutoScrollPosition = new Point(0, dlSettingsTop - S(16) + S(down)); }

        int BuildDownloadSettings(Panel p, int y, int w)
        {
            dlToggles.Clear();
            dlSettingsTop = y;
            Toggle T(string text, string hint, bool on, Action<bool> set)
            {
                var t = new Toggle(text, s) { Location = new Point(0, y), Width = w, Height = S(50), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Hint = hint };
                t.On = on;
                t.Changed += () => { set(t.On); Save(); };
                p.Controls.Add(t);
                dlToggles.Add(t);
                y += S(58);
                return t;
            }

            Card(y);
            Lbl(p, "Downloads", 0, y, w, S(24), Theme.Text, fH2);
            dlFolderLbl = Lbl(p, "", 0, y + S(26), w, S(22), Theme.Dim, fSmall);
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
            Lbl(p, "Window corner", 0, y, FieldX, S(36), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
            var cornerPick = new Segmented(s, "Top left", "Top right", "Bottom left", "Bottom right") { Location = new Point(FieldX, y) };
            int ci = Array.IndexOf(QuickDl.Corners, st.DlQuickCorner); cornerPick.Index = ci < 0 ? 3 : ci;
            cornerPick.Picked += i => { st.DlQuickCorner = QuickDl.Corners[i]; Save(); };
            p.Controls.Add(cornerPick); cornerPick.BringToFront();
            y += S(38);
            Lbl(p, "Where that window opens, on the screen Refill was last on. It opens on top of other windows, then you can drag it anywhere.", 0, y, w, S(22), Theme.Dim, fSmall);
            y += S(32);
            T("Show a popup when a download finishes", "\"Downloaded X\" with Open and Show. Failed downloads get Retry.", st.DlNotify, v => st.DlNotify = v);
            // big update: off by default; the watcher listens for clipboard changes only while it is on
            // big update: off by default; the watcher watches the Downloads folder for it only while it is on
            T("Downloads history in the Gallery", "Every file that lands in your Downloads folder, from any app, gets a card on the Gallery's Downloads chip. The card follows the file when it's moved and says when it's deleted. Hide on a card removes the card, never the file.", st.DlHistory, v => st.DlHistory = v);
            // the button first and the count after it, so the two never meet whatever the zoom or the count
            dlUnhideBtn = Btn(p, "Show them again", 0, y, S(170), UnhideAll);
            dlHiddenLbl = Lbl(p, "", S(170) + S(14), y, w - S(170) - S(14), S(32), Theme.Dim, fSmall);
            dlHiddenLbl.TextAlign = ContentAlignment.MiddleLeft;
            y += S(42);
            UpdateHiddenCards();
            T("Catch copied links", "Copy a download link anywhere and a popup offers to download it. Video links go to Pour when Pour isn't watching the clipboard itself. You can also drag a link onto Refill.", st.ClipCatch, v => st.ClipCatch = v);

            Lbl(p, "At once", 0, y, FieldX, S(32), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
            Btn(p, "−", FieldX, y, S(40), () => StepDl(ref st.DlAtOnce, -1, 1, 10, dlAtOnceVal));
            dlAtOnceVal = Lbl(p, st.DlAtOnce.ToString(), FieldX + StepGap, y, S(64), S(32), Theme.Text, fBody, false);
            dlAtOnceVal.TextAlign = ContentAlignment.MiddleCenter;
            Btn(p, "+", FieldX + StepGap + S(64) + S(4), y, S(40), () => StepDl(ref st.DlAtOnce, +1, 1, 10, dlAtOnceVal));
            Lbl(p, "downloads run together; the rest wait their turn.", FieldX + StepGap + S(64) + S(56), y, w - FieldX - StepGap - S(64) - S(56), S(32), Theme.Dim, fSmall).TextAlign = ContentAlignment.MiddleLeft;
            y += S(42);
            Lbl(p, "Connections", 0, y, FieldX, S(32), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
            Btn(p, "−", FieldX, y, S(40), () => StepDl(ref st.DlConnections, -1, 1, 16, dlConnVal));
            dlConnVal = Lbl(p, st.DlConnections.ToString(), FieldX + StepGap, y, S(64), S(32), Theme.Text, fBody, false);
            dlConnVal.TextAlign = ContentAlignment.MiddleCenter;
            Btn(p, "+", FieldX + StepGap + S(64) + S(4), y, S(40), () => StepDl(ref st.DlConnections, +1, 1, 16, dlConnVal));
            Lbl(p, "per file. More is faster on most sites; new downloads use it.", FieldX + StepGap + S(64) + S(56), y, w - FieldX - StepGap - S(64) - S(56), S(32), Theme.Dim, fSmall).TextAlign = ContentAlignment.MiddleLeft;
            y += S(52);

            T("Pick files before a torrent starts", "A torrent with several files waits on the Downloads page until you tick the ones you want. Off: it gets them all.", st.DlPick, v => st.DlPick = v);
            // big update: Ask every time (the small download window shows "Unzip when done"), Always or Never
            Lbl(p, "Unzip archives", 0, y, FieldX, S(36), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
            var unzipPick = new Segmented(s, "Ask every time", "Always", "Never") { Location = new Point(FieldX, y) };
            string[] unzipModes = { "ask", "always", "never" };
            unzipPick.Index = Math.Max(0, Array.IndexOf(unzipModes, st.DlUnzipMode));
            unzipPick.Picked += i => { st.DlUnzipMode = unzipModes[i]; Save(); };
            p.Controls.Add(unzipPick); unzipPick.BringToFront();
            dlUnzipPick = unzipPick;
            y += S(38);
            Lbl(p, "Zip, 7z and rar downloads. Ask: the small download window has an Unzip when done switch. The files go in a new folder next to the archive.", 0, y, w, S(22), Theme.Dim, fSmall);
            y += S(32);
            T("Share torrents back while they download", "Off: Refill stops sharing a torrent the moment it's done. On: it keeps sharing for an hour after, which helps others.", st.DlSeed, v => st.DlSeed = v);

            // smart extras: anything that changes files or speed is off by default
            Card(y);
            Lbl(p, "Smart extras", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "Small helpers. The ones that change files or slow things down start off.", 0, y + S(26), w, S(22), Theme.Dim, fSmall);
            y += S(56);
            T("Warn before downloading something you already have", "The Ask window says \"You already have this in X\" when a file with the same name and size is in that folder or where Refill sorts it.", st.DlDupGuard, v => st.DlDupGuard = v);
            T("Tidy download names", "\"report%20final (3).pdf\" becomes \"report final.pdf\". Programs keep their name.", st.DlCleanNames, v => st.DlCleanNames = v);
            T("Put the date in front of names", "\"2026-12-11 report.pdf\", so downloads line up by day.", st.DlCleanDate, v => st.DlCleanDate = v);
            T("Put the site in front of names", "\"github.com - report.pdf\", so you know where it came from.", st.DlCleanSite, v => st.DlCleanSite = v);
            T("Add missing file endings", "A file that arrives with no ending gets the one its contents show (a PDF gets .pdf), then sorts as usual.", st.FixEndings, v => st.FixEndings = v);
            T("Put the archive in the Recycle Bin after unpacking", "Only after the files are out. Undo on the download brings the archive back.", st.DlUnzipRecycle, v => st.DlUnzipRecycle = v);
            T("Slow downloads while a game is full screen", "Downloads drop to the speed below while a game or video is full screen, and go back to normal after.", st.DlGameThrottle, v => { st.DlGameThrottle = v; System.Threading.Tasks.Task.Run(() => { try { Aria2.GameCheck(st); } catch { } }); });
            Lbl(p, "Speed then", 0, y, FieldX, S(36), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
            var gameKb = new Segmented(s, "256 KB/s", "512 KB/s", "1 MB/s", "5 MB/s") { Location = new Point(FieldX, y) };
            int[] kbs = { 256, 512, 1024, 5120 };
            int gi = Array.IndexOf(kbs, st.DlGameKB); gameKb.Index = gi < 0 ? 1 : gi;
            gameKb.Picked += i => { st.DlGameKB = kbs[i]; Save(); };
            p.Controls.Add(gameKb); gameKb.BringToFront();
            y += S(44);
            Lbl(p, "Torrent packs", 0, y, FieldX, S(36), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
            var packPick = new Segmented(s, "One folder", "Leave it") { Location = new Point(FieldX, y) };
            packPick.Index = st.DlTorrentSort == "leave" ? 1 : 0;
            packPick.Picked += i => { st.DlTorrentSort = i == 1 ? "leave" : "folder"; Save(); };
            p.Controls.Add(packPick); packPick.BringToFront();
            y += S(38);
            Lbl(p, "A torrent with many files goes to the folder of its main type, for example Videos, kept together.", 0, y, w, S(22), Theme.Dim, fSmall);
            y += S(32);
            Lbl(p, "Pause downloads under", 0, y, FieldX, S(36), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
            var diskPick = new Segmented(s, "Off", "1 GB", "2 GB", "5 GB") { Location = new Point(FieldX, y) };
            int[] mbs = { 0, 1024, 2048, 5120 };
            int di = Array.IndexOf(mbs, st.DlMinFreeMB); diskPick.Index = di < 0 ? 2 : di;
            diskPick.Picked += i => { st.DlMinFreeMB = mbs[i]; Save(); };
            p.Controls.Add(diskPick); diskPick.BringToFront();
            y += S(38);
            Lbl(p, "free on the drive, so they don't fail half way. Resume them once there's room.", 0, y, w, S(22), Theme.Dim, fSmall);
            y += S(32);
            Lbl(p, "Temporary downloads", 0, y, FieldX, S(36), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
            var tempPick = new Segmented(s, "3 days", "7 days", "14 days", "30 days") { Location = new Point(FieldX, y) };
            int[] days = { 3, 7, 14, 30 };
            int ti = Array.IndexOf(days, st.DlTempDays); tempPick.Index = ti < 0 ? 1 : ti;
            tempPick.Picked += i => { st.DlTempDays = days[i]; Save(); };
            p.Controls.Add(tempPick); tempPick.BringToFront();
            y += S(38);
            Lbl(p, "Downloads you mark Temporary show up in Clean up after this long.", 0, y, w, S(22), Theme.Dim, fSmall);
            y += S(34);

            // torrents and magnets: Refill opens them (Make default), and Refill or qBittorrent downloads them
            Card(y);
            Lbl(p, "Torrents and magnets", 0, y, w, S(24), Theme.Text, fH2);
            dlDefNote = Lbl(p, "", 0, y + S(26), w, S(36), Theme.Dim, fSmall);
            y += S(66);
            dlDefBtn = Btn(p, "Make default", 0, y, S(150), MakeDefault, true);
            dlUndoBtn = Btn(p, "Undo", S(160), y, S(90), UndoDefault);
            y += S(52);
            Lbl(p, "Download them with", 0, y, FieldX, S(36), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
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
            Lbl(p, "TorBox or Real-Debrid", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "With one of these, magnets and file-host links are fetched by the service and Refill downloads the result at full speed.", 0, y + S(26), w, S(36), Theme.Dim, fSmall);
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
            T("Use it for file-host links too", "Links from sites like Mega, 1fichier or Rapidgator go through the service instead of the slow free download.", st.DlHosters, v => st.DlHosters = v);
            ShowDebrid();

            // the browser extension
            Card(y);
            Lbl(p, "Browser", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "The Refill extension for Chrome, Edge or Brave sends your browser's downloads here, with the site's sign-in, and adds \"Download with Refill\" to right-click menus.", 0, y + S(26), w, S(36), Theme.Dim, fSmall);
            y += S(68);
            // 2.0.3: say plainly whether the extension is set up, since every download goes to Refill once it is
            dlExtLbl = Lbl(p, "", 0, y, w, S(40), Theme.Text, fSmall);
            ShowExtension();
            y += S(48);
            T("Take downloads from the browser extension", "Only this PC can reach it, and only with the pairing code below.", st.DlBrowser, v => { st.DlBrowser = v; ShowExtension(); });
            Lbl(p, "Pairing code", 0, y, FieldX, S(32), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
            dlCodeLbl = Lbl(p, "", FieldX, y, S(222), S(32), Theme.AccentText, fCode, false);
            dlCodeLbl.TextAlign = ContentAlignment.MiddleLeft;
            y += S(40);   // the buttons go under the code, on the same line as it, so the row never runs wider than the card at 150%
            Btn(p, "Copy", FieldX, y, S(80), () => { try { Clipboard.SetText(st.DlToken); } catch { } });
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
            Lbl(p, "Let the browser keep downloads from", 0, y, w, S(24), Theme.Text, fBody);
            y += S(28);
            var skip = new DarkBox(s) { Location = new Point(0, y), Size = new Size(w, S(36)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            skip.Box.Text = string.Join(", ", st.DlSkipSites);
            skip.Box.HandleCreated += (o, e) => Ux.Cue(skip.Box, "Sites, like mybank.com, docs.google.com");
            skip.Box.Leave += (o, e) => { st.DlSkipSites = BrowserKeeps.ParseSites(skip.Box.Text); skip.Box.Text = string.Join(", ", st.DlSkipSites); Save(); };
            p.Controls.Add(skip);
            y += S(44);
            Lbl(p, "and files smaller than", 0, y, FieldX, S(36), Theme.Text, fBody, false).TextAlign = ContentAlignment.MiddleLeft;
            var under = new Segmented(s, "Off", "1 MB", "5 MB", "20 MB") { Location = new Point(FieldX, y) };
            int[] unders = { 0, 1, 5, 20 };
            int ui = Array.IndexOf(unders, st.DlChromeUnderMB); under.Index = ui < 0 ? 0 : ui;
            under.Picked += i => { st.DlChromeUnderMB = unders[i]; Save(); };
            p.Controls.Add(under); under.BringToFront();
            y += S(42);
            Lbl(p, "The extension leaves these to the browser, so they download the usual way.", 0, y, w, S(22), Theme.Dim, fSmall);
            y += S(34);

            // Claude
            Card(y);
            Lbl(p, "Claude", 0, y, w, S(24), Theme.Text, fH2);
            Lbl(p, "Let Claude Desktop add downloads and check on them. Paste the setup into Claude Desktop's config file (Settings > Developer > Edit Config), then restart Claude.", 0, y + S(26), w, S(36), Theme.Dim, fSmall);
            y += S(68);
            Btn(p, "Copy setup for Claude", 0, y, S(200), () =>
            {
                try { Clipboard.SetText(Mcp.ConfigSnippet(Application.ExecutablePath)); DarkDialog.Tell(this, "Copied", "Paste it into claude_desktop_config.json (merge it with any \"mcpServers\" already there), save, and restart Claude Desktop.", s); }
                catch { }
            });
            y += S(62);
            return y;
        }

        void ShowDlFolder() { if (dlFolderLbl != null) dlFolderLbl.Text = "Save to " + st.DownloadDir + (st.WatchedFolders().Any(d => Paths.Same(d, st.DownloadDir)) ? ". Refill watches it, so finished files get sorted." : ". Refill doesn't watch it, so finished files stay there."); }

        Segmented dlUnzipPick;
        Label dlHiddenLbl; FlatBtn dlUnhideBtn;
        public string HiddenCardsTextForTest => dlHiddenLbl?.Text;
        public void ShowHiddenAgainForTest() => UnhideAll();
        public Rectangle[] HiddenCardsBoundsForTest => new[] { dlHiddenLbl.Bounds, dlUnhideBtn.Bounds };
        void UnhideAll() { DlHistory.Unhide(_ => true, LandedFileForTest); UpdateHiddenCards(); if (page == PGallery) RefreshGallery(); }

        // "3 hidden cards" and the button that brings them back (Settings > Downloads)
        void UpdateHiddenCards()
        {
            if (dlHiddenLbl == null) return;
            int n = DlHistory.HiddenCards(LandedFileForTest).Count;
            dlHiddenLbl.Text = n == 0 ? "No hidden cards" : n == 1 ? "1 hidden card" : n + " hidden cards";
            dlUnhideBtn.Enabled = n > 0;
        }
        public Segmented UnzipPickForTest => dlUnzipPick;

        void ShowExtension()
        {
            if (dlExtLbl == null) return;
            dlExtLbl.Text = ExtensionStatus(st.DlBrowser, LocalApi.LastSeen(out var b, out var t) ? b : null, t, DateTime.UtcNow);
            dlExtLbl.ForeColor = st.DlBrowser && b.Length > 0 ? Theme.AccentText : Theme.Text;
        }

        internal static string ExtensionStatus(bool on, string browser, DateTime seenUtc, DateTime nowUtc)
        {
            if (!on) return "Browser downloads are off, so files you click stay in the browser. Turn on the switch below to send them to Refill.";
            if (string.IsNullOrEmpty(browser))
                return "Not set up yet. Click Get the extension below, add it to Chrome, Edge or Brave, and paste in the pairing code. After that every download you click comes to Refill.";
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

        Label dlTorNote, dlDefNote; Segmented dlTorPick; FlatBtn dlDefBtn, dlUndoBtn;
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
            dlUndoBtn.Visible = state.Item3 || state.Item1 || state.Item2;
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
                : DebridClient.ProviderDisplayName(st.Debrid) + " is set up. Magnets and file-host links go through it.";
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
