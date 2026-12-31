using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // a drive as the Stats page shows it
    class DriveLine
    {
        public string Root = "", Name = "", Space = "", First = "", Second = "", Looked = "";
        public double Used;
        public bool Cloud;    // Google Drive and the like: no bar, no walk
    }

    // Stats > a drive: where the space went, games and apps, cleaning, big and old files, the space map
    partial class MainWindow
    {
        const int DWhere = 0, DApps = 1, DClean = 2, DBig = 3, DMap = 4;
        Panel drivePanel;
        Label driveTitle, driveSub;
        FlatBtn driveBack, driveScanBtn, driveCleanBtn, driveListBtn;
        Segmented driveTabs;
        int driveTabsFull;   // their own width, with all the padding
        Toggle tidyToggle;
        RowList driveList;
        SpaceMap driveMap;
        System.Windows.Forms.Timer drivePoll;
        string driveRoot;
        DiskResult driveData, driveBefore;
        List<DiskApp> driveApps;
        Dictionary<string, long> driveFolders;
        List<CleanKind> driveKinds;          // the last look for things to clean
        List<CleanKind> drivePreview;        // on screen: the files that would go
        long driveBin;
        bool driveLooking, cleaning;
        readonly HashSet<string> autoLooked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void BuildDrives(Panel page)
        {
            driveRoot = null; driveOpen = false;   // a rebuild (zoom, theme) starts back on the Stats page
            drivePanel = new SPanel { Location = Point.Empty, Size = page.Size, BackColor = Theme.Bg, Visible = false };
            var p = drivePanel;
            int w = p.Width;
            driveBack = Btn(p, "Back", 0, 0, S(70), CloseDrive);
            OnTitle(driveBack);
            driveTitle = Lbl(p, "", S(82), 0, w - S(82) - S(140), Math.Max(S(34), fTitle.Height), Theme.Text, fTitle, false);
            ((SLabel)driveTitle).Flush = true;   // the words start at the top, as on every other page
            driveScanBtn = Btn(p, "Scan again", w - S(132), 0, S(120), ScanOrStop);
            OnTitle(driveScanBtn);
            driveSub = Lbl(p, "", 0, S(39), w, S(24), Theme.Sub, fSmall, false);
            ((SLabel)driveSub).Flush = true;
            driveTabsFull = 0;
            driveTabs = new Segmented(s, "Where it went", "Games and apps", "Clean", "Big and old", "Space map") { Location = new Point(0, S(70)) };
            driveTabs.Picked += PickDriveTab;
            p.Controls.Add(driveTabs);
            driveCleanBtn = Btn(p, "See what would go", 0, S(114), S(200), CleanPressed, true);
            driveListBtn = Btn(p, "Back to list", S(210), S(114), S(120), () => { drivePreview = null; ShowDrive(); });
            tidyToggle = new Toggle("Weekly tidy popup", s) { Location = new Point(w - S(230), S(116)), Size = new Size(S(220), S(28)) };
            Hints.Set(navTip, tidyToggle, "Once a week, names what could go. Nothing leaves until you press Recycle.");
            tidyToggle.On = st.WeeklyTidy;
            tidyToggle.Changed += () => { st.WeeklyTidy = tidyToggle.On; Save(); };
            p.Controls.Add(tidyToggle);
            driveList = new RowList(s) { Location = new Point(0, S(114)), Size = new Size(w, p.Height - S(114)) };
            driveList.Act += DriveRowAct;
            driveList.Checked += UpdateCleanBtn;
            p.Controls.Add(driveList);
            BuildBig(p);
            driveMap = new SpaceMap(s) { Location = new Point(0, S(114)), Size = new Size(w, p.Height - S(114)) };
            driveMap.OpenFolder += OpenPath; driveMap.Trip = Trip;
            p.Controls.Add(driveMap);
            drivePoll = new System.Windows.Forms.Timer { Interval = 500 };
            drivePoll.Tick += (o, e) => { try { DrivePoll(); } catch (Exception ex) { Log.Crash(ex); } };
            var timer = drivePoll;
            p.Disposed += (o, e) => timer.Dispose();
            page.Controls.Add(drivePanel);
            drivePanel.BringToFront();
            page.Resize += (o, e) => LayoutDrive();
            LayoutDrive();
            statsHead = page.Controls.Cast<Control>().Where(c => c is Label).ToArray();
        }

        // ------------------------------------------------------------ the Stats tiles (off the UI thread)
        static List<DriveLine> DriveLines()
        {
            var lines = new List<DriveLine>();
            foreach (var d in DriveScans.Drives())
                try { lines.Add(DriveScans.IsCloud(d) ? CloudLine(d.Name, DriveScans.Name(d)) : Line(d.Name, DriveScans.Name(d), d.TotalSize, d.TotalFreeSpace, DiskStore.Load(d.Name))); }
                catch (Exception hid) { Log.Hidden(hid); }
            return lines;
        }

        public static DriveLine CloudLine(string root, string name) => new DriveLine { Root = root, Name = name, Cloud = true,
            Space = "Cloud drive", First = "Its files are online. Windows shows this PC's own space for it, so it isn't counted." };

        public static DriveLine Line(string root, string name, long total, long free, DiskResult look)
        {
            long used = Math.Max(0, total - free);
            var line = new DriveLine { Root = root, Name = name, Used = total > 0 ? used / (double)total : 0,
                Space = Cleanup.Size(used) + " used · " + Cleanup.Size(free) + " free · " + Cleanup.Size(total) };
            if (look == null) { line.First = DriveScans.Running(root) ? "Looking at what's on it…" : "Not looked inside yet."; return line; }
            var (cats, unread) = look.Parts();
            var parts = Enumerable.Range(0, cats.Length).Where(i => cats[i] > 0).OrderByDescending(i => cats[i])
                .Select(i => DiskResult.CatName((DiskCat)i) + " " + Cleanup.Size(cats[i])).ToList();
            if (unread > 0) parts.Add("Couldn't read " + Cleanup.Size(unread));
            line.First = string.Join(" · ", parts.Take(3));
            line.Second = string.Join(" · ", parts.Skip(3));
            line.Looked = "Looked " + Glyphs.When(look.When);
            return line;
        }

        // a drive never looked at gets its first look once Stats is opened
        void LookAtNewDrives()
        {
            foreach (var d in DriveScans.Drives())
                if (autoLooked.Add(d.Name) && !DriveScans.IsCloud(d) && !File.Exists(DiskStore.File(d.Name)))
                {
                    var scan = DriveScans.Start(d.Name, st);
                    Task.Run(async () => { while (scan.Running) await Task.Delay(1000); })
                        .ContinueWith(_ => { if (!IsDisposed && page == PStats) RefreshStats(); }, UiTasks.Here);
                }
        }

        // ------------------------------------------------------------ the drive's page
        // the drive page fills the Stats page; its column is no wider than the other pages'
        void LayoutDrive()
        {
            if (drivePanel == null || drivePanel.IsDisposed) return;
            // the page's own spot in the window, not what is left of it beside a scroll bar: filling that made the bar come and go,
            // each change moved the edge by the bar's width, and the page went on shaking after a resize
            var room = ContentFor(ClientSize).Size;
            if (room.Width <= 0 || room.Height <= 0) return;
            drivePanel.Bounds = new Rectangle(Point.Empty, room);
            int w = Math.Min(room.Width, ColumnWidth + S(14)), inner = w - S(14);
            driveScanBtn.Left = inner - driveScanBtn.Width + driveScanBtn.Inset;
            driveTitle.Width = Math.Max(0, driveScanBtn.Left - driveTitle.Left - S(10));
            driveSub.Width = inner;
            // a small window: the tabs give up padding before the last one is cut
            if (driveTabsFull == 0) driveTabsFull = driveTabs.Width;
            driveTabs.Width = Math.Min(driveTabsFull, Math.Max(driveTabs.SqueezedWidth, inner));
            tidyToggle.Left = inner - tidyToggle.Width;
            LayoutBigBar();
            driveList.SetBounds(0, driveList.Top, w, Math.Max(0, room.Height - driveList.Top));
            driveMap.SetBounds(0, driveMap.Top, inner, Math.Max(0, room.Height - driveMap.Top));
        }

        Control[] statsHead;
        bool driveOpen;
        public SpaceMap MapForTest => driveMap;
        public bool StatsDriveOpenForTest => driveOpen;
        public bool StatsHeadShownForTest => statsHead != null && statsHead.Any(c => c.Visible);
        public void CloseDriveForTest() => CloseDrive();

        public void PickDriveTab(int i) => Trip(() => { driveTabs.Index = i; drivePreview = null; ShowDrive(); });

        public void OpenDrive(string root) => Trip(() => LookInside(root));
        void LookInside(string root, bool load = true)
        {
            // a cloud drive has nothing to measure here: open it in Explorer
            if (load) try { if (DriveScans.IsCloud(new DriveInfo(root))) { OpenPath(root); return; } } catch (Exception hid) { Log.Hidden(hid); }
            driveRoot = root;
            driveData = driveBefore = null; driveKinds = drivePreview = null; driveApps = null; driveFolders = null;
            driveTabs.Index = DWhere;
            // the cards come off and the title hides: on the glass whatever lies under would show through
            driveOpen = true;
            if (drivePanel.Parent is ScrollableControl under) under.AutoScroll = false;   // it fills the page and scrolls by itself
            ClearStats();
            LayoutDrive();
            foreach (var c in statsHead) c.Visible = false;
            drivePanel.Visible = true;
            drivePanel.BringToFront();
            string name = root.TrimEnd('\\');
            try { name = DriveScans.Name(new DriveInfo(root)); } catch (Exception hid) { Log.Hidden(hid); }
            driveTitle.Text = name;
            ShowDrive();
            if (load) LoadDrive(!forTest);
        }

        void CloseDrive() => Trip(LeaveDrive);
        void LeaveDrive()
        {
            drivePoll.Stop();
            drivePanel.Visible = false;
            foreach (var c in statsHead) c.Visible = true;
            driveOpen = false;
            if (drivePanel.Parent is ScrollableControl under) under.AutoScroll = true;
            ShowStats(statsData);
            RefreshStats();
        }

        // the pages were built again (text size, theme): the same drive, tab and folder, with what was already read off the disk
        Action KeepDrive()
        {
            if (!driveOpen) return () => { };
            var (root, tab, map, tree, data, before, kinds, preview, apps, folders, title) = (driveRoot, driveTabs.Index, driveMap.Path, driveMap.Tree, driveData, driveBefore, driveKinds, drivePreview, driveApps, driveFolders, driveTitle.Text);
            return () =>
            {
                LookInside(root, false);
                (driveData, driveBefore, driveKinds, drivePreview, driveApps, driveFolders) = (data, before, kinds, preview, apps, folders);
                driveTitle.Text = title;
                driveTabs.Index = tab;
                ShowDrive();
                if (tab == DMap) { driveMap.SetTree(tree); driveMap.Path = map; }
                if (data == null && !forTest) LoadDrive(false); else if (DriveScans.Running(root)) drivePoll.Start();
            };
        }

        // the saved look shows at once; a new one runs behind it when it's a day old
        void LoadDrive(bool rescan)
        {
            string root = driveRoot;
            DiskResult now = null, before = null; List<DiskApp> apps = null; var folders = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            Task.Run(() =>
            {
                try
                {
                    now = DiskStore.Load(root);
                    if (now != null) before = DiskStore.Older(now);
                    // saves and data can sit on another drive: take every saved look's folders
                    foreach (var d in DriveScans.Drives())
                        if (DiskStore.Load(d.Name) is DiskResult r) foreach (var kv in r.Folders) folders[kv.Key] = kv.Value;
                    if (now != null) foreach (var kv in now.Folders) folders[kv.Key] = kv.Value;
                    apps = DriveScans.Apps();
                }
                catch (Exception ex) { Log.Crash(ex); }
            }).ContinueWith(_ =>
            {
                if (IsDisposed || root != driveRoot) return;
                driveData = now; driveBefore = before; driveApps = apps ?? new List<DiskApp>(); driveFolders = folders;
                if (rescan && (now == null || DateTime.UtcNow - now.When > TimeSpan.FromDays(1))) DriveScans.Start(root, st);
                // the Clean list keeps his ticks when a look finishes behind it
                if (driveTabs.Index == DClean && driveKinds != null) DriveHeader(); else ShowDrive();
                if (DriveScans.Running(root)) drivePoll.Start();
            }, UiTasks.Here);
        }

        void ScanOrStop()
        {
            var scan = DriveScans.Get(driveRoot);
            if (scan != null && scan.Running) { scan.Stop.Cancel(); return; }
            driveKinds = drivePreview = null;
            DriveScans.Start(driveRoot, st);
            drivePoll.Start();
            ShowDrive();
        }

        void DrivePoll()
        {
            var scan = DriveScans.Get(driveRoot);
            if (scan != null && scan.Running) { if (drivePanel.Visible) DriveHeader(); return; }
            drivePoll.Stop();
            LoadDrive(false);
        }

        void DriveHeader()
        {
            var scan = DriveScans.Get(driveRoot);
            bool running = scan != null && scan.Running;
            driveScanBtn.Text = running ? "Stop" : "Scan again"; driveScanBtn.Invalidate();
            if (running)
                driveSub.Text = "Looking…  " + scan.Scanner.FilesSeen.ToString("N0") + " files, " + Cleanup.Size(scan.Scanner.BytesSeen) + " so far";
            else if (driveData == null)
                driveSub.Text = scan?.Error != null ? "Couldn't look: " + scan.Error : "Not looked at yet.";
            else
                driveSub.Text = Cleanup.Size(driveData.Used) + " used · " + Cleanup.Size(driveData.Free) + " free · " + Cleanup.Size(driveData.Total) + " · looked " + Glyphs.When(driveData.When);
        }

        void ShowDrive()
        {
            if (drivePanel == null || driveRoot == null) return;
            DriveHeader();
            int tab = driveTabs.Index;
            driveMap.Visible = tab == DMap;
            driveList.Visible = tab != DMap;
            bool clean = tab == DClean;
            driveCleanBtn.Visible = tidyToggle.Visible = clean;
            driveListBtn.Visible = clean && drivePreview != null;
            driveList.Top = clean || tab == DBig && driveData != null ? S(156) : S(114);
            driveList.Height = drivePanel.Height - driveList.Top;
            if (tab == DMap) { ShowBigBar(); driveMap.SetTree(driveData?.Tree); return; }
            var rows = new List<RowItem>();
            driveList.Empty = driveData == null && !clean ? (DriveScans.Running(driveRoot) ? "Looking… this takes a few minutes the first time." : "Press Scan again to look.") : "Nothing here.";
            if (tab == DWhere && driveData != null) WhereRows(rows, driveData, driveBefore);
            else if (tab == DApps && driveData != null) AppRows(rows);
            else if (tab == DBig && driveData != null) BigRows(rows, driveData);
            else if (clean) CleanRows(rows);
            driveList.SetRows(rows);
            UpdateCleanBtn(); ShowBigBar();
        }

        static RowItem Header(string title, string right = "", bool checkable = false) => new RowItem { Header = true, Title = title, Right = right, Checkable = checkable };

        public static void WhereRows(List<RowItem> rows, DiskResult now, DiskResult before)
        {
            var (cats, unread) = now.Parts();
            long used = Math.Max(1, now.Used);
            string[] about = { "Windows itself, its page file and sleep file", "Programs and their data (see Games and apps)", "Games and their saves",
                "Desktop, Documents, Downloads, Pictures, Videos, Music and your Refill folders", "Clean shows what can safely go", "Everything else" };
            rows.Add(Header("Used space", Cleanup.Size(now.Used)));
            foreach (var i in Enumerable.Range(0, cats.Length).Where(i => cats[i] > 0).OrderByDescending(i => cats[i]))
                rows.Add(new RowItem { Key = "cat" + i, Title = DiskResult.CatName((DiskCat)i), Sub = about[i], Right = Cleanup.Size(cats[i]), Progress = (float)(cats[i] / (double)used), Glyph = Glyphs.Folder, Roomy = true });
            if (unread > 0)
                rows.Add(new RowItem { Key = "unread", Title = "Couldn't read", Sub = "Folders Windows keeps closed without admin (" + now.Denied.Count + "), and the drive's own records", Right = Cleanup.Size(unread), Progress = (float)(unread / (double)used), Glyph = Glyphs.Left, Dim = true, Roomy = true });
            if (before == null) { rows.Add(Header("What grew")); rows.Add(new RowItem { Title = "Nothing to compare with yet", Sub = "Scan again another day to see what grew, by name.", Glyph = Glyphs.History, Dim = true }); return; }
            rows.Add(Header("What grew since " + before.When.ToLocalTime().ToString("d MMM")));
            var grown = Growth.Since(before.Tree, now.Tree);
            if (grown.Count == 0) rows.Add(new RowItem { Title = "Nothing grew by more than 100 MB", Glyph = Glyphs.Check, Dim = true });
            foreach (var g in grown)
                rows.Add(new RowItem { Key = g.Path, Title = Path.GetFileName(g.Path) is string n && n.Length > 0 ? n : g.Path, Sub = "+" + Cleanup.Size(g.Grew) + ", now " + Cleanup.Size(g.Now) + " · " + g.Path, Tag = g.Path, Glyph = Glyphs.Folder, Buttons = { ("show", Glyphs.Show, "Open the folder") } });
        }

        void AppRows(List<RowItem> rows)
        {
            var mine = driveApps?.Where(a => a.InstallDir.Length > 0 ? Paths.Under(a.InstallDir, driveRoot) : IsSystem(driveRoot)).ToList() ?? new List<DiskApp>();
            var claimed = DiskApps.Claimed(driveApps ?? new List<DiskApp>());
            var sized = mine.Select(a => (a, size: DiskApps.Size(a, driveFolders, claimed))).Where(x => x.size.program + x.size.data > 0).OrderByDescending(x => x.size.program + x.size.data).ToList();
            long top = sized.Count > 0 ? Math.Max(1, sized[0].size.program + sized[0].size.data) : 1;
            foreach (var group in new[] { true, false })
            {
                var some = sized.Where(x => x.a.Game == group).ToList();
                if (some.Count == 0) continue;
                rows.Add(Header(group ? "Games" : "Apps", some.Count + " · " + Cleanup.Size(some.Sum(x => x.size.program + x.size.data))));
                foreach (var (a, size) in some)
                {
                    string detail = size.measured ? Cleanup.Size(size.program) + (group ? " game" : " program") : "about " + Cleanup.Size(size.program) + " by " + (a.Source == "Windows" ? "Windows' count" : a.Source);
                    if (size.data > 0) detail += " + " + Cleanup.Size(size.data) + " saves and data";
                    var row = new RowItem { Key = a.Name + "|" + a.InstallDir, Title = a.Name, Sub = Cleanup.Size(size.program + size.data) + " · " + detail + (a.Source == "Windows" ? "" : " · " + a.Source), Tag = a, Glyph = Glyphs.Of(Kind.Installers), Progress = (float)((size.program + size.data) / (double)top), Roomy = true };
                    var buttons = new List<(string, string, string)> { ("uninstall", Glyphs.Remove, a.Source == "Steam" ? "Uninstall in Steam" : "Uninstall in Windows") };
                    if (a.InstallDir.Length > 0) buttons.Add(("show", Glyphs.Show, "Open its folder"));
                    row.Buttons = buttons;
                    rows.Add(row);
                }
            }
        }

        static bool IsSystem(string root) => Paths.Under(Environment.GetFolderPath(Environment.SpecialFolder.Windows), root);

        void BigRows(List<RowItem> rows, DiskResult r)
        {
            bool pretend = forTest && !r.Big.Concat(r.Old).Any(f => File.Exists(f.Path));   // tests: a look at a drive that isn't there
            void Add(string title, List<DiskFile> files)
            {
                var some = files.Where(f => File.Exists(f.Path) || pretend).Take(60).ToList();
                if (some.Count == 0) return;
                rows.Add(Header(title, Cleanup.Size(some.Sum(f => f.Size)), true)); rows[rows.Count - 1].Check = false;
                long top = Math.Max(1, some.Max(f => f.Size));
                foreach (var f in some)
                {
                    var owner = Owner(f.Path);
                    rows.Add(new RowItem { Key = title + f.Path, Title = Path.GetFileName(f.Path), Sub = BigWhere(f, owner), Tag = f.Path, Thumb = f.Path, DragPath = f.Path, Glyph = Glyphs.Of(Classifier.ByExtension(f.Path) ?? Kind.Other),
                        Checkable = true, Check = false, Progress = (float)(f.Size / (double)top), Roomy = true, MakeButtons = () => BigButtons(f.Path, owner) });
                }
            }
            Add("Biggest files", r.Big);
            Add("Not changed for a year or more", r.Old);
        }

        // ------------------------------------------------------------ cleaning: the kinds, then the exact files, then the bin
        void CleanRows(List<RowItem> rows)
        {
            if (drivePreview != null) { PreviewRows(rows); return; }
            if (driveKinds == null) { driveList.Empty = "Looking for things that can go…"; LookForClean(); return; }
            foreach (var k in driveKinds)
            {
                var files = k.Files.Where(f => Paths.Under(f.Path, driveRoot)).ToList();
                if (files.Count == 0 && k.Blocked.Count == 0) continue;
                string why = k.Why + (k.Blocked.Count > 0 ? "  Close " + string.Join(" and ", k.Blocked) + " to include it." : "");
                rows.Add(new RowItem { Key = k.Key, Checkable = files.Count > 0, Check = false, Title = k.Title, Sub = why, Right = Cleanup.Size(files.Sum(f => f.Size)), Tag = k, Glyph = Glyphs.Clean });
            }
            if (rows.Count == 0) rows.Add(new RowItem { Title = "Nothing to clean on this drive. Nice.", Glyph = Glyphs.Check, Dim = true });
            rows.Add(new RowItem { Key = "bin", Title = "Recycle Bin · " + Cleanup.Size(driveBin), Sub = "Refill never empties it. Open it and empty it when you're sure.", Glyph = Glyphs.Recycle, Buttons = { ("bin", Glyphs.Open, "Open the Recycle Bin") } });
        }

        void LookForClean()
        {
            if (driveLooking) return;
            driveLooking = true;
            string root = driveRoot;
            List<CleanKind> kinds = null; long bin = 0;
            Task.Run(() =>
            {
                try
                {
                    var now = DateTime.UtcNow;
                    kinds = forTest ? CleanLookForTest?.Invoke() ?? new List<CleanKind>() : DiskClean.Look(st, now);
                    if (!forTest) { kinds.Add(DiskClean.Installers(st, engine.Protected, now)); bin = DiskClean.BinBytes(root); }
                }
                catch (Exception ex) { Log.Crash(ex); }
            }).ContinueWith(_ =>
            {
                driveLooking = false;
                if (IsDisposed) return;
                if (root != driveRoot) driveKinds = null;   // he moved to another drive meanwhile: look again there
                else { driveKinds = kinds ?? new List<CleanKind>(); driveBin = bin; }
                if (drivePanel.Visible && driveTabs.Index == DClean) ShowDrive();
            }, UiTasks.Here);
        }
        public Func<List<CleanKind>> CleanLookForTest;
        public RowList DriveListForTest => driveList;

        const int ShownPerKind = 300;

        void PreviewRows(List<RowItem> rows)
        {
            foreach (var k in drivePreview)
            {
                rows.Add(Header(k.Title, k.Files.Count.ToString("N0") + (k.Files.Count == 1 ? " file" : " files") + " · " + Cleanup.Size(k.Size), true));
                foreach (var f in k.Files.Take(ShownPerKind))
                    rows.Add(new RowItem { Key = f.Path, Checkable = true, Title = Path.GetFileName(f.Path), Sub = Path.GetDirectoryName(f.Path), Right = Cleanup.Size(f.Size), Tag = new List<CleanFile> { f }, Glyph = Glyphs.Clean, Compact = false });
                var more = k.Files.Skip(ShownPerKind).ToList();
                if (more.Count > 0)
                    rows.Add(new RowItem { Key = "more" + k.Key, Checkable = true, Title = "And " + more.Count.ToString("N0") + " smaller files", Right = Cleanup.Size(more.Sum(f => f.Size)), Tag = more, Glyph = Glyphs.Clean });
            }
        }

        List<CleanKind> TickedKinds() => driveList.Rows.Where(r => !r.Header && r.Check && r.Checkable && r.Tag is CleanKind).Select(r => (CleanKind)r.Tag).ToList();
        List<CleanFile> TickedFiles() => driveList.Rows.Where(r => !r.Header && r.Check && r.Tag is List<CleanFile>).SelectMany(r => (List<CleanFile>)r.Tag).ToList();

        void UpdateCleanBtn()
        {
            if (driveCleanBtn == null || driveTabs.Index != DClean) return;
            if (drivePreview == null)
            {
                driveCleanBtn.Text = "See what would go";
                driveCleanBtn.Enabled = TickedKinds().Count > 0;
            }
            else
            {
                var files = TickedFiles();
                driveCleanBtn.Text = files.Count == 0 ? "Recycle selected" : "Recycle · " + Cleanup.Size(files.Sum(f => f.Size));
                driveCleanBtn.Enabled = files.Count > 0 && !cleaning && !busy;
            }
            driveCleanBtn.Invalidate();
        }

        void CleanPressed()
        {
            if (drivePreview == null)
            {
                var kinds = TickedKinds();
                if (kinds.Count == 0) return;
                drivePreview = kinds.Select(k => new CleanKind { Key = k.Key, Title = k.Title, Why = k.Why, Files = k.Files.Where(f => Paths.Under(f.Path, driveRoot)).ToList() }).ToList();
                ShowDrive();
                return;
            }
            var files = TickedFiles();
            if (files.Count == 0) return;
            using (var d = new DarkConfirm("Recycle " + files.Count.ToString("N0") + (files.Count == 1 ? " file?" : " files?"),
                "Sends " + Cleanup.Size(files.Sum(f => f.Size)) + " to the Recycle Bin. Anything in use is left. The space comes back once you empty the Recycle Bin.", "Recycle", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            cleaning = !busy;   // (busy: Work says so and does nothing)
            DiskClean.Done done = null;
            Work(() => { done = DiskClean.Recycle(st, files, DateTime.UtcNow); return null; }, err =>
            {
                cleaning = false;
                if (done != null && !(closingQuietly && done.InUse == 0 && done.NoRoom == 0))
                    DarkDialog.Tell(this, "Recycled " + done.Gone.ToString("N0") + (done.Gone == 1 ? " file" : " files"),
                        Cleanup.Size(done.Freed) + " is in the Recycle Bin. Empty it to get the space back."
                        + (done.InUse > 0 ? "\n" + done.InUse.ToString("N0") + " were in use and stayed." : "")
                        + (done.NoRoom > 0 ? "\n" + done.NoRoom.ToString("N0") + " stayed: Windows would have deleted them for good (no room in the Recycle Bin, or the path is too long)." : ""), s);
                driveKinds = drivePreview = null;
                ShowDrive();
            });
        }

        void DriveRowAct(RowItem row, string act)
        {
            // only the summary row's: a file's own "bin" button deletes that file, further down
            if (act == "bin" && row.Tag == null) { try { Process.Start(EnginePacks.SystemTool("explorer.exe"), "shell:RecycleBinFolder")?.Dispose(); } catch (Exception ex) { Log.Crash(ex); } return; }
            if (row.Tag is DiskApp a)
            {
                if (act == "uninstall") Uninstall(a);
                else if (a.InstallDir.Length > 0 && Directory.Exists(a.InstallDir)) OpenPath(a.InstallDir);
                return;
            }
            if (row.Tag is string path)
            {
                if (Directory.Exists(path)) OpenPath(path);
                else if (!File.Exists(path)) { Flash("Couldn't find " + Path.GetFileName(path) + ". It was moved or deleted."); BigChanged(); }
                else if (act == "open") BigOpen(path);
                else if (act == "move") MoveMany(new List<string> { path });
                else if (act == "bin") DeleteFilesAsk(new[] { path });
                else if (act == "uninstall" && Owner(path) is DiskApp mine) Uninstall(mine);
                else ShowInFolder(path);
            }
        }

        // the weekly tidy popup's "Show me": Stats, the system drive, Clean
        void TakeTidy()
        {
            if (!SetUp || !Tidy.TakeShow()) return;
            ShowPage(PStats);
            string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            if (string.IsNullOrEmpty(root)) return;
            OpenDrive(root);
            driveTabs.Index = DClean;
            ShowDrive();
        }
    }

    partial class Watcher
    {
        DateTime tidyAsked = DateTime.MinValue;
        readonly ConcurrentQueue<(string title, string sub)> tidyReady = new ConcurrentQueue<(string, string)>();

        void TidyTick()
        {
            if (tidyReady.TryDequeue(out var w))
                notify.Raise(new PopupItem { Title = w.title, Sub = w.sub, Seconds = 30, Buttons = { ("Show me", true, () => { Tidy.AskShow(); OpenWindow(); return null; }) } });
            if (!engine.St.WeeklyTidy || DateTime.UtcNow - tidyAsked < TimeSpan.FromHours(1) || PopupHost.Fullscreen()) return;
            tidyAsked = DateTime.UtcNow;
            if (!Tidy.Due(DateTime.UtcNow)) return;
            Tidy.Looked(DateTime.UtcNow);
            var st = engine.St;
            var keep = engine.Protected;
            Task.Run(() =>
            {
                try
                {
                    var now = DateTime.UtcNow;
                    var kinds = DiskClean.Look(st, now);
                    kinds.Add(DiskClean.Installers(st, keep, now));
                    if (Tidy.Words(kinds) is ValueTuple<string, string> words) tidyReady.Enqueue(words);
                }
                catch (Exception ex) { Log.Crash(ex); }
            });
        }
    }
}
