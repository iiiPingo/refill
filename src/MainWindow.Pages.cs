using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The extra sidebar pages: Gallery, Clean up, Left alone, Rules, Stats
    partial class MainWindow
    {
        public List<string> CleanRootsForTest;   // the offscreen render scans temp folders, never his Downloads
        const int PGallery = 2, PCleanup = 3, PLeft = 4, PRules = 5, PStats = 6;

        // Gallery
        GalleryView gallery; Label gallerySub; Kind? galleryKind; readonly List<FlatBtn> galleryChips = new List<FlatBtn>();
        // Clean up
        RowList cleanList; Label cleanSub, exportsLbl; FlatBtn recycleBtn, scanBtn, selectBtn; List<Suggestion> suggestions; bool scanning;
        // Left alone
        RowList leftList; Label leftSub; DateTime leftStamp;
        // Rules
        RowList rulesList; Label rulesSub;
        // Stats
        StatsView stats;

        void PageShown(int i)
        {
            if (i == PGallery) RefreshGallery();
            else if (i == PCleanup && suggestions == null) ScanCleanup();
            else if (i == PLeft) RefreshLeft(true);
            else if (i == PRules) RefreshRules();
            else if (i == PStats) RefreshStats();
        }

        // called by the 2 s timer
        void TickPages(bool historyChanged)
        {
            if (page == PLeft) RefreshLeft(false);
            if (historyChanged && page == PGallery) RefreshGallery();
            if (historyChanged && page == PStats) RefreshStats();
        }

        static string FolderOf(string path) => Path.GetFileName(Path.GetDirectoryName(path) ?? "") ?? "";

        // ------------------------------------------------------------ Gallery
        void BuildGallery()
        {
            var p = NewPage("Gallery", "", out gallerySub);
            int x = 0;
            foreach (var (label, kind) in new (string, Kind?)[] { ("All", null), (st.Types[Kind.Images].Folder, Kind.Images), (st.Types[Kind.Logos].Folder, Kind.Logos), (st.Types[Kind.PFPs].Folder, Kind.PFPs) })
            {
                var k = kind;
                var chip = Btn(p, label, x, S(72), Math.Max(S(70), TextRenderer.MeasureText(label, fBody, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(30)),
                    () => { galleryKind = k; RefreshGallery(); }, k == null);
                chip.Tag = k;
                galleryChips.Add(chip);
                x += chip.Width + S(8);
            }
            gallery = new GalleryView(s) { Location = new Point(0, S(120)), Size = new Size(p.Width, p.Height - S(120)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            gallery.Open += OpenPath;
            p.Controls.Add(gallery);
        }

        void RefreshGallery()
        {
            if (!SetUp) return;
            foreach (var c in galleryChips) { c.Primary = (c.Tag as Kind?) == galleryKind; c.Font = c.Primary ? Theme.UiSemi(10f) : Theme.Ui(10f); c.Invalidate(); }
            var kinds = galleryKind == null ? new[] { Kind.Images, Kind.Logos, Kind.PFPs } : new[] { galleryKind.Value };
            var items = new List<(string, Kind, DateTime)>();
            foreach (var k in kinds.Distinct())
            {
                string dir = st.TargetDir(k);
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var f in new DirectoryInfo(dir).EnumerateFiles())
                        if (Classifier.ImageExt.Contains(f.Extension) || Classifier.LogoExt.Contains(f.Extension)) items.Add((f.FullName, k, f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc));
                }
                catch (Exception ex) { Log.Crash(ex); }
            }
            var list = items.GroupBy(i => i.Item1, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).OrderByDescending(i => i.Item3).Take(600).Select(i => (i.Item1, i.Item2)).ToList();
            gallery.SetItems(list);
            gallerySub.Text = list.Count == 0 ? "Images, logos and PFPs Refill sorted show up here." : list.Count + (list.Count == 1 ? " image" : " images") + "  ·  click to open, drag one into Discord or a folder";
        }

        // ------------------------------------------------------------ Clean up
        void BuildCleanup()
        {
            var p = NewPage("Clean up", "Suggestions for the Recycle Bin. Nothing goes until you click Recycle.", out cleanSub);
            recycleBtn = Btn(p, "Recycle selected", p.Width - S(200) - S(12), S(6), S(200), RecycleSelected, true, true);
            scanBtn = Btn(p, "Look again", p.Width - S(200) - S(12) - S(130), S(6), S(122), ScanCleanup, false, true);
            selectBtn = Btn(p, "Select all", p.Width - S(200) - S(12) - S(130) - S(130), S(6), S(122), SelectAllToggle, false, true);
            exportsLbl = Lbl(p, "", 0, S(72), p.Width - S(170), S(32), Theme.Sub, fSmall);
            exportsLbl.TextAlign = ContentAlignment.MiddleLeft;
            Btn(p, "Edit names…", p.Width - S(150) - S(12), S(72), S(150), EditExports, false, true);
            cleanList = new RowList(s) { Location = new Point(0, S(116)), Size = new Size(p.Width, p.Height - S(116)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, Empty = "Looking…" };
            cleanList.Checked += UpdateRecycleBtn;
            cleanList.Act += (it, act) => { if (act == "show" && it.Tag is Suggestion sg) ShowInFolder(sg.Path); else if (act == "open" && it.Tag is Suggestion so) OpenPath(so.Path); };
            p.Controls.Add(cleanList);
            UpdateExportsLbl();
        }

        void UpdateExportsLbl() =>
            exportsLbl.Text = "Old exports: files and folders named like " + (st.CleanupPatterns.Count == 0 ? "(none)" : string.Join(", ", st.CleanupPatterns)) + ", older than 30 days";

        void EditExports()
        {
            using (var d = new DarkInput("Old exports", "Names to suggest once they're older than 30 days, separated by commas. * means anything. For example animelist_*.xml*, *-backup_*.json", string.Join(", ", st.CleanupPatterns), "Save", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                st.CleanupPatterns = d.Value.Split(',').Select(x => x.Trim().Replace("\\", "")).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                Save();
                UpdateExportsLbl();
                ScanCleanup();
            }
        }

        static string CategoryGlyph(string cat) =>
            cat == Cleanup.Installers ? Glyphs.Of(Kind.Installers) : cat == Cleanup.Exports ? Glyphs.Of(Kind.Documents) :
            cat == Cleanup.Unpacked ? Glyphs.Of(Kind.Archives) : cat == Cleanup.Duplicates ? "" : cat == Cleanup.Lossless ? Glyphs.Of(Kind.Videos) : Glyphs.Clean;

        void ScanCleanup()
        {
            if (scanning || busy) return;
            scanning = true;
            cleanList.Empty = "Looking…";
            cleanList.SetRows(new RowItem[0]);
            cleanSub.Text = "Looking through Downloads and your folders…";
            List<Suggestion> found = null;
            Work(() => { found = Cleanup.Scan(st, CleanRootsForTest ?? Cleanup.Roots(st), engine.Protected, DateTime.UtcNow); return null; }, _ =>
            {
                scanning = false;
                suggestions = found ?? new List<Suggestion>();
                var rows = new List<RowItem>();
                foreach (var g in suggestions.GroupBy(x => x.Category))
                {
                    rows.Add(new RowItem { Header = true, Checkable = true, Title = g.Key, Right = g.Count() + (g.Count() == 1 ? " item" : " items") + "  ·  " + Cleanup.Size(g.Sum(x => x.Size)) });
                    foreach (var sg in g)
                        rows.Add(new RowItem
                        {
                            Checkable = true, Check = sg.Checked, Tag = sg, Glyph = CategoryGlyph(sg.Category),
                            Title = Path.GetFileName(sg.Path) + (sg.IsDir ? "\\" : ""),
                            Sub = sg.Why + "  ·  in " + FolderOf(sg.Path),
                            Right = sg.IsDir && sg.Size == 0 ? "" : Cleanup.Size(sg.Size),
                            Buttons = { ("show", Glyphs.Show, "Show in folder") },
                            DragPath = sg.IsDir ? null : sg.Path,
                        });
                }
                cleanList.Empty = "Nothing to clean up. Nice.";
                cleanList.SetRows(rows);
                UpdateRecycleBtn();
            });
        }

        // Select all / Select none (everything starts unticked)
        void SelectAllToggle()
        {
            var items = cleanList.Rows.Where(r => !r.Header && r.Checkable).ToList();
            if (items.Count == 0) return;
            bool all = items.All(r => r.Check);
            foreach (var r in items) r.Check = !all;
            cleanList.Invalidate();
            UpdateRecycleBtn();
        }

        List<Suggestion> Picked() => cleanList.Rows.Where(r => !r.Header && r.Check && r.Tag is Suggestion).Select(r => (Suggestion)r.Tag).ToList();

        void UpdateRecycleBtn()
        {
            var picked = suggestions == null ? new List<Suggestion>() : Picked();
            recycleBtn.Text = picked.Count == 0 ? "Recycle selected" : "Recycle " + picked.Count + "  ·  " + Cleanup.Size(picked.Sum(x => x.Size));
            recycleBtn.Enabled = picked.Count > 0 && !busy;
            var allRows = cleanList.Rows.Where(r => !r.Header && r.Checkable).ToList();
            selectBtn.Text = allRows.Count > 0 && allRows.All(r => r.Check) ? "Select none" : "Select all";
            selectBtn.Enabled = allRows.Count > 0; selectBtn.Invalidate();
            recycleBtn.Invalidate();
            if (suggestions != null)
                cleanSub.Text = suggestions.Count == 0 ? "Nothing to clean up right now." :
                    suggestions.Count + " suggestions, " + Cleanup.Size(suggestions.Sum(x => x.Size)) + ". Tick what can go, or Select all; nothing goes until you click Recycle.";
        }

        void RecycleSelected()
        {
            var picked = Picked();
            if (picked.Count == 0) return;
            using (var d = new DarkConfirm("Recycle " + picked.Count + (picked.Count == 1 ? " item?" : " items?"),
                "Sends " + Cleanup.Size(picked.Sum(x => x.Size)) + " to the Recycle Bin. You can get anything back from there until you empty it.", "Recycle", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            int n = 0; long freed = 0;
            Work(() =>
            {
                var failed = new List<string>();
                foreach (var sg in picked)
                {
                    bool ok = Native.Recycle(sg.Path) || (sg.IsDir && !Directory.Exists(sg.Path));
                    if (ok) { n++; freed += sg.Size; } else failed.Add(Path.GetFileName(sg.Path));
                }
                return failed.Count == 0 ? null : failed.Count + " couldn't go (open or in use): " + string.Join(", ", failed.Take(4)) + (failed.Count > 4 ? "…" : "");
            }, err =>
            {
                DarkDialog.Tell(this, "Recycled " + n, (err != null ? err + "\n\n" : "") + "Freed " + Cleanup.Size(freed) + ".", s);
                suggestions = null;
                ScanCleanup();
            });
        }

        // ------------------------------------------------------------ Left alone
        void BuildLeft()
        {
            var p = NewPage("Left alone", "New files Refill saw but didn't move, and why.", out leftSub);
            leftList = new RowList(s) { Location = new Point(0, S(72)), Size = new Size(p.Width, p.Height - S(72)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Empty = "Nothing yet. Files Refill decides not to move show up here with the reason." };
            leftList.Act += OnLeftAct;
            p.Controls.Add(leftList);
        }

        void RefreshLeft(bool force)
        {
            DateTime stamp;
            try { stamp = File.Exists(LeftStore.File) ? File.GetLastWriteTimeUtc(LeftStore.File) : DateTime.MinValue; } catch { return; }
            if (!force && stamp == leftStamp) return;
            leftStamp = stamp;
            var entries = LeftStore.Load().Where(e => Paths.Exists(e.Path)).ToList();
            leftList.SetRows(entries.Select(e =>
            {
                var k = Classifier.ByExtension(e.Path);
                return new RowItem
                {
                    Tag = e, Glyph = k != null ? Glyphs.Of(k.Value) : "",
                    Title = Path.GetFileName(e.Path), Sub = e.Why + "  ·  in " + FolderOf(e.Path), Right = Glyphs.When(e.When),
                    Buttons = { ("show", Glyphs.Show, "Show in folder"), ("never", Glyphs.Never, "Never touch this file (hides it here)"), ("sort", Glyphs.Move, "Sort it anyway") },
                    DragPath = e.Path,
                };
            }));
            leftSub.Text = entries.Count == 0 ? "New files Refill saw but didn't move, and why." : entries.Count + (entries.Count == 1 ? " file" : " files") + " left where they are. Sort one anyway, or tell Refill to never touch it.";
        }

        void OnLeftAct(RowItem it, string act)
        {
            if (!(it.Tag is LeftEntry e)) return;
            if (act == "show" || act == "open") { if (Paths.Exists(e.Path)) { if (act == "show") ShowInFolder(e.Path); else OpenPath(e.Path); } return; }
            if (act == "never")
            {
                if (!st.NeverTouch.Any(n => Paths.Same(n, e.Path))) st.NeverTouch.Add(e.Path);
                Save(); LeftStore.Forget(e.Path); RefreshRules(); RefreshLeft(true);
                return;
            }
            if (act != "sort") return;
            var d = engine.Evaluate(e.Path, Mode.Explicit);
            if (d.Verdict == Verdict.Move) { SortAnyway(e.Path, d); return; }
            string[] unsafeExe = { "running right now", "starts with Windows", "has a shortcut", "one of your apps" };
            if (unsafeExe.Contains(d.Why) || d.Why.StartsWith("needs ") || d.Verdict == Verdict.Wait)
            {
                DarkDialog.Tell(this, "Better leave it", Path.GetFileName(e.Path) + ": " + d.Why + ". Moving it could break something" + (d.Verdict == Verdict.Wait ? " or a download" : "") + ".", s);
                return;
            }
            // not a type Refill knows (or a program): he picks the folder
            var menu = new ContextMenuStrip { Renderer = new DarkRenderer(), Font = Theme.Ui(10f), ShowImageMargin = false };
            menu.Items.Add(new ToolStripLabel("Sort " + Path.GetFileName(e.Path) + " into") { ForeColor = Theme.Sub });
            foreach (var k in Kinds.All.Where(k => st.Types[k].On && k != Kind.Folders))
            {
                var kind = k;
                menu.Items.Add(st.Types[k].Folder, null, (o, ev) => SortAnyway(e.Path, new Decision { Verdict = Verdict.Move, Kind = kind, Why = "you sorted it", Site = Zone.Site(e.Path) })).ForeColor = Theme.Text;
            }
            menu.Closed += (o, ev) => BeginInvoke((Action)(() => menu.Dispose()));
            menu.Show(Cursor.Position);
        }

        void SortAnyway(string path, Decision d)
        {
            Work(() => { var r = engine.Sort(path, d); return r != null && r.State == MoveState.Done ? null : "Refill couldn't move it" + (r?.Error != null ? ": " + r.Error : "."); }, err =>
            {
                if (err != null) { DarkDialog.Tell(this, "Couldn't sort it", err, s); return; }
                LeftStore.Forget(path);
                RefreshLeft(true);
            });
        }

        // ------------------------------------------------------------ Rules
        void BuildRules()
        {
            var p = NewPage("Rules", "", out rulesSub);
            Btn(p, "Never touch…", p.Width - S(140) - S(12), S(6), S(140), NeverMenu, false, true);
            Btn(p, "Add name rule…", p.Width - S(140) - S(12) - S(158), S(6), S(150), () => EditRule(null, false), false, true);
            Btn(p, "Add website rule…", p.Width - S(140) - S(12) - S(158) - S(178), S(6), S(170), () => EditRule(null, true), false, true);
            rulesList = new RowList(s) { Location = new Point(0, S(72)), Size = new Size(p.Width, p.Height - S(72)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Empty = "No rules yet. Add one here, or use Move to… in History and pick \"Always\"." };
            rulesList.Act += (it, act) =>
            {
                if (it.Tag is string never)
                {
                    if (act == "remove") { st.NeverTouch.Remove(never); Save(); RefreshRules(); }
                    else if (act == "show" && Paths.Exists(never)) ShowInFolder(never);
                    return;
                }
                if (!(it.Tag is Rule r)) return;
                if (act == "remove") { st.Rules.Remove(r); Save(); RefreshRules(); }
                else if (act == "edit" || act == "open") EditRule(r, r.BySite);
            };
            p.Controls.Add(rulesList);
        }

        void RefreshRules()
        {
            var rows = new List<RowItem> { new RowItem { Header = true, Title = "Always do this", Right = st.Rules.Count == 0 ? "" : st.Rules.Count + (st.Rules.Count == 1 ? " rule" : " rules") } };
            rows.AddRange(st.Rules.Select(r => new RowItem
            {
                Tag = r, Glyph = Glyphs.Of(r.Kind),
                Title = r.BySite ? "Files from " + r.Pattern : "Files named like " + r.Pattern,
                Sub = "go to " + st.Types[r.Kind].Folder + (st.Types[r.Kind].On ? "" : " (turned off)"),
                Buttons = { ("edit", Glyphs.Edit, "Change"), ("remove", Glyphs.Remove, "Remove") },
            }));
            if (st.Rules.Count == 0) rows.Add(new RowItem { Dim = true, Glyph = Glyphs.Rules, Title = "No rules yet", Sub = "Add one above, or use Move to… in History and pick \"Always\"." });

            rows.Add(new RowItem { Header = true, Title = "Never touch", Right = st.NeverTouch.Count == 0 ? "" : st.NeverTouch.Count + (st.NeverTouch.Count == 1 ? " item" : " items") });
            foreach (var n in st.NeverTouch)
            {
                bool isPath = n.IndexOf('\\') >= 0;
                var row = new RowItem
                {
                    Tag = n, Glyph = Glyphs.Never,
                    Title = isPath ? Path.GetFileName(n.TrimEnd('\\')) : "Files named like " + n,
                    Sub = isPath ? (Directory.Exists(n) ? "folder" : "file") + " in " + Short(Path.GetDirectoryName(n) ?? n) + ", always left where it is" : "always left where they are",
                };
                if (isPath) row.Buttons.Add(("show", Glyphs.Show, "Show in folder"));
                row.Buttons.Add(("remove", Glyphs.Remove, "Remove"));
                rows.Add(row);
            }
            if (st.NeverTouch.Count == 0) rows.Add(new RowItem { Dim = true, Glyph = Glyphs.Never, Title = "Nothing yet", Sub = "Files, folders or name patterns Refill should always leave where they are." });
            rulesList.SetRows(rows);
            rulesSub.Text = "Your own choices. \"Always do this\" beats Refill's guess; \"Never touch\" beats everything.";
        }

        void NeverMenu()
        {
            var menu = new ContextMenuStrip { Renderer = new DarkRenderer(), Font = Theme.Ui(10f), ShowImageMargin = false };
            menu.Items.Add("A file…", null, (o, e) => AddNeverFile()).ForeColor = Theme.Text;
            menu.Items.Add("A folder…", null, (o, e) => AddNeverFolder()).ForeColor = Theme.Text;
            menu.Items.Add("Files named like…", null, (o, e) => AddNeverPattern()).ForeColor = Theme.Text;
            menu.Closed += (o, e) => BeginInvoke((Action)(() => menu.Dispose()));
            menu.Show(Cursor.Position);
        }

        // add (rule == null) or change a rule: the pattern first, then the folder
        void EditRule(Rule rule, bool bySite)
        {
            string title = bySite ? "Files from a website" : "Files named like…";
            string help = bySite ? "The website a file came from, like nexusmods.com (its subdomains count too). Refill reads it from the download mark Windows puts on downloads."
                                 : "* means anything, ? one letter, letter case doesn't matter. For example *_emote_*.png or Rocket League*.mp4";
            using (var d = new DarkInput(title, help, rule?.Pattern ?? "", "Next", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                string pattern = d.Value.Replace("\\", "");
                if (bySite) pattern = Zone.HostOf(pattern.Contains("://") ? pattern : "https://" + pattern) ?? pattern;
                var menu = new ContextMenuStrip { Renderer = new DarkRenderer(), Font = Theme.Ui(10f), ShowImageMargin = false };
                menu.Items.Add(new ToolStripLabel("Send them to") { ForeColor = Theme.Sub });
                foreach (var k in Kinds.All.Where(k => k != Kind.Folders))
                {
                    var kind = k;
                    menu.Items.Add(st.Types[k].Folder, null, (o, e) =>
                    {
                        if (rule != null) st.Rules.Remove(rule);
                        st.Rules.Add(new Rule { BySite = bySite, Pattern = pattern, Kind = kind });
                        Save();
                        RefreshRules();
                    }).ForeColor = Theme.Text;
                }
                menu.Closed += (o, e) => BeginInvoke((Action)(() => menu.Dispose()));
                menu.Show(Cursor.Position);
            }
        }

        // ------------------------------------------------------------ his own types ("+ Type" on the Folders page)
        void AddTypeMenu()
        {
            var menu = new ContextMenuStrip { Renderer = new DarkRenderer(), Font = Theme.Ui(10f), ShowImageMargin = false };
            foreach (var sug in CustomType.Suggested.Where(x => st.FindCustom(x.Name) == null))
            {
                var c = sug;
                menu.Items.Add(c.Name + "   (" + string.Join(" ", c.Exts) + ")", null, (o, e) => AddCustom(new CustomType { Name = c.Name, Folder = c.Folder, Exts = c.Exts.ToList() })).ForeColor = Theme.Text;
            }
            if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Your own…", null, (o, e) => EditCustom(null)).ForeColor = Theme.Text;
            menu.Closed += (o, e) => BeginInvoke((Action)(() => menu.Dispose()));
            menu.Show(Cursor.Position);
        }

        void AddCustom(CustomType c)
        {
            // files with these endings that a built-in type takes would now go here instead: say so
            var taken = c.Exts.Where(e => Classifier.ByExtension("x" + e) != null).ToList();
            if (taken.Count > 0)
                using (var d = new DarkConfirm("Add " + c.Name + "?", string.Join(" ", taken) + " files will go to " + c.Folder + " instead of " + string.Join(", ", taken.Select(e => st.Types[Classifier.ByExtension("x" + e).Value].Folder).Distinct()) + ".", "Add", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
            st.Custom.Add(c);
            Save();
            RebuildFolders();
            RefreshCards();
        }

        // a new type (c == null) or a change: name, then endings, then folder
        void EditCustom(CustomType c)
        {
            string name, folder; List<string> exts;
            using (var d = new DarkInput(c == null ? "New type" : "Change " + c.Name, "Its name, shown on Home and in History. For example osu!, Fonts, Backups.", c?.Name ?? "", "Next", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                name = d.Value.Replace("|", "");
            }
            if (st.Custom.Any(x => x != c && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))) { DarkDialog.Tell(this, "Already there", "You already have a type called " + name + ".", s); return; }
            using (var d = new DarkInput("File endings", "Separated by spaces, like .osz .osk .osr (the dot is optional).", c == null ? "" : string.Join(" ", c.Exts), "Next", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                exts = CustomType.ParseExts(d.Value);
                if (exts.Count == 0) { DarkDialog.Tell(this, "No endings", "Add at least one file ending, like .osz", s); return; }
            }
            using (var d = new DarkInput("Folder", "A folder inside your files folder (made when the first file arrives). Same name as another type = they share it.", c?.Folder ?? name, c == null ? "Add type" : "Save", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                folder = d.Value.Trim().TrimEnd('\\', '/').Replace("|", "");
                if (!Path.IsPathRooted(folder) && folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { DarkDialog.Tell(this, "Not a folder name", folder, s); return; }
            }
            if (c == null) { AddCustom(new CustomType { Name = name, Exts = exts, Folder = folder }); return; }
            c.Name = name; c.Exts = exts; c.Folder = folder;
            Save();
            RebuildFolders();
            RefreshCards();
        }

        // ------------------------------------------------------------ Stats
        void BuildStats()
        {
            var p = NewPage("Stats", "What Refill has sorted for you.", out _);
            stats = new StatsView(s) { Location = new Point(0, S(72)), Size = new Size(p.Width, p.Height - S(72)), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            p.Controls.Add(stats);
        }

        void RefreshStats()
        {
            if (!SetUp) return;
            var all = hist.All.ToList();
            var stCopy = st;
            StatsData d = null;
            System.Threading.Tasks.Task.Run(() =>
            {
                try { d = MakeStats(all, stCopy); } catch (Exception ex) { Log.Crash(ex); }
            }).ContinueWith(_ => { if (d != null) stats.SetData(d); }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
        }

        public static StatsData MakeStats(List<MoveRecord> all, Settings st)
        {
            var d = new StatsData();
            var now = DateTime.UtcNow;
            var done = all.Where(m => m.State == MoveState.Done).ToList();
            d.Week = done.Count(m => now - m.When < TimeSpan.FromDays(7));
            d.Month = done.Count(m => now - m.When < TimeSpan.FromDays(30));
            d.Total = done.Count;
            d.Undone = all.Count(m => m.State == MoveState.Undone);

            foreach (var dir in Kinds.All.Where(k => st.Types[k].On).Select(k => (k, dir: st.TargetDir(k))).GroupBy(x => Paths.Full(x.dir), StringComparer.OrdinalIgnoreCase))
            {
                long size = 0; int n = 0;
                try { if (Directory.Exists(dir.Key)) foreach (var f in new DirectoryInfo(dir.Key).EnumerateFiles("*", dir.Any(x => x.k == Kind.Folders) ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)) { size += f.Length; n++; } } catch { }
                d.Space.Add((st.Types[dir.First().k].Folder, size, n == 0 ? "empty" : Cleanup.Size(size)));
            }
            foreach (var c in st.Custom.Where(c => c.On))
            {
                long size = 0; int n = 0;
                try { string dir = st.CustomDir(c); if (Directory.Exists(dir)) foreach (var f in new DirectoryInfo(dir).EnumerateFiles()) { size += f.Length; n++; } } catch { }
                d.Space.Add((c.Name, size, n == 0 ? "empty" : Cleanup.Size(size)));
            }
            d.Space = d.Space.OrderByDescending(x => x.value).ToList();

            DateTime monday = DateTime.Now.Date.AddDays(-(((int)DateTime.Now.DayOfWeek + 6) % 7));
            for (int i = 0; i <= 7; i++)
            {
                DateTime from = monday.AddDays(-7 * i), to = from.AddDays(7);
                int n = done.Count(m => { var t = m.When.ToLocalTime(); return t >= from && t < to; });
                d.Weeks.Add((i == 0 ? "This week" : i == 1 ? "Last week" : from.ToString("d MMM"), n, n.ToString()));
            }

            foreach (var g in done.GroupBy(m => m.Kind == Kind.Custom ? (m.Custom ?? "Your types") : st.Types[m.Kind].Folder).OrderByDescending(g => g.Count()))
                d.Types.Add((g.Key, g.Count(), g.Count().ToString()));
            foreach (var g in done.Where(m => !string.IsNullOrEmpty(m.Site)).GroupBy(m => m.Site, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Take(6))
                d.Sites.Add((g.Key, g.Count(), g.Count().ToString()));
            return d;
        }
    }
}
