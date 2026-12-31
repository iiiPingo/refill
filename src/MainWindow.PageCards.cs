using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // Folders (with the rules at its end) and Stats, laid out with PageKit: grouped cards, a name with a short comment, the control at the right
    partial class MainWindow
    {
        int ColumnWidth => S(PageKit.MaxColumn);

        // ------------------------------------------------------------ a page's cards, made again when what they show changes
        readonly Dictionary<Panel, PageKit> pageKits = new Dictionary<Panel, PageKit>();

        // takes the cards off; the title and the line under it stay
        void ClearCards(Panel p)
        {
            if (pageKits.TryGetValue(p, out var old)) { old.Dispose(); pageKits.Remove(p); }
            Theme.Underlay(p, (g, clip) => { });   // the old cards are no longer painted (they showed behind the drive page)
            // (by kind, not by place: the drive page moves itself to the front, so the title isn't first on Stats)
            SPanel.Still(p, () => { foreach (var c in p.Controls.Cast<Control>().Where(c => !(c is Label) && c != drivePanel).ToList()) { p.Controls.Remove(c); DisposeTree(c); } });
            p.AutoScrollPosition = Point.Empty;
        }

        PageKit NewKit(Panel p)
        {
            ClearCards(p);
            return pageKits[p] = new PageKit(p, s, S(72));
        }

        void ShowKit(Panel p, PageKit k, Point scroll)
        {
            k.Done();
            HookDrop(p);
            try { p.AutoScrollPosition = new Point(-scroll.X, -scroll.Y); } catch (Exception hid) { Log.Hidden(hid); }
            p.Invalidate(true);   // the scroll copied what stood there before the new cards were painted
        }

        FlatBtn MoreBtn(PageKit k, Action act)
        {
            var b = k.Button("\u2026", act);
            return b;
        }

        // buttons side by side share the widest width; the small menu button keeps the switch's width, so columns line up
        void Narrow(Control c) { c.Width = S(46); }

        // ------------------------------------------------------------ Folders
        TypeGrid typeGrid;
        int countAsk;
        readonly Dictionary<string, int> typeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        void BuildFolders()
        {
            foldersPage = NewPage("Folders", "Where sorted files go, which folders Refill looks in, the types it sorts and your own rules.", out _);
            Slim(foldersPage);
            Ux.Dark(foldersPage);
            RebuildFolders();
        }

        string LastSortedNote(List<MoveRecord> all, string folder)
        {
            var when = FolderFacts.LastSorted(all, folder);
            return when == null ? "Nothing sorted from here yet" : "Last sorted " + Glyphs.When(when.Value);
        }

        void RebuildFolders()
        {
            foldersDirty = false;
            var p = foldersPage;
            if (p == null) return;
            var keep = p.AutoScrollPosition;
            var k = NewKit(p);
            var all = hist.All.ToList();

            k.Section("Your files folder");
            k.Row(SetUp ? Short(st.FilesRoot) : "Not picked yet", "Refill sorts into folders inside this one",
                k.Button("Change\u2026", PickFilesRoot), k.Button("Open", () => { if (Directory.Exists(st.FilesRoot)) OpenPath(st.FilesRoot); }));

            k.Section("Watched folders");
            var dl = k.Switch(st.WatchDownloads, on =>
            {
                st.WatchDownloads = on;
                if (on) engine.Snap.Take(Paths.Downloads);   // what arrived while it was off stays
                Save(); RefreshStatus();
            });
            dl.Text = "Watch Downloads";
            k.Row("Downloads", LastSortedNote(all, Paths.Downloads), k.Button("Sort now", () => SortNow(Paths.Downloads)), dl);
            foreach (var f in st.Watch.ToList())
            {
                var folder = f;
                var more = MoreBtn(k, () => WatchedMenu(folder));
                k.Row(Short(folder), LastSortedNote(all, folder), k.Button("Sort now", () => SortNow(folder)), more);
                Narrow(more);
            }
            k.Row("Another folder", "Watch it from now on, or sort any folder just once.",
                k.Button("Sort a folder\u2026", SortAFolder), k.Button("Watch a folder\u2026", AddWatched));

            k.Section("Linked folders");
            foreach (var l in LinkedFolders.Heads(st.Linked))
            {
                var lf = l;
                var more = MoreBtn(k, () => LinkedMenu(lf));
                k.Row(lf.Label, Short(lf.Path) + (LinkedFolders.Section(st.Linked, lf).Count is int many && many > 1 ? " and " + (many - 1) + " more" : "") + (st.OrganiseIds.Contains(lf.Id) ? ", Refill may organise it" : ", Refill won't sort here"),
                    k.Button("Open", () => { if (Directory.Exists(lf.Path)) OpenPath(lf.Path); else DarkDialog.Tell(this, "Not there", LinkedFolders.WhyMissing(lf.Path), s); }), more);
                Narrow(more);
            }
            var link = k.Button("+ Folder", PickLinkedFolder);
            link.Tag = "linkfolder";
            k.Row("Link a folder", "Its pictures and videos show in the Gallery. Files stay where they are.", link);

            k.Section("Types");
            if (!st.On) k.Row("Sorting is off", "New downloads stay where they land until it is turned on.",
                k.Button("Turn on", () => Later(() => { st.On = true; st.PausedUntil = DateTime.MinValue; Save(); RefreshStatus(); RebuildFolders(); }), true));
            typeGrid = new TypeGrid(s, TypeCards());
            k.Wide(typeGrid);
            k.Row("Your own type", "A name, file endings and a folder, like Fonts or Backups", k.Button("+ Type", AddTypeMenu));

            GroupsCard(k);
            RulesCard(k);

            ShowKit(p, k, keep);
            CountTypes();
        }

        List<TypeCard> TypeCards()
        {
            var cards = new List<TypeCard>();
            foreach (var k in Kinds.All)
            {
                var kind = k;
                string name = Kinds.Label(k), folder = st.Types[k].Folder;
                cards.Add(Counted(new TypeCard
                {
                    Name = name, Folder = string.Equals(folder, name, StringComparison.OrdinalIgnoreCase) || string.Equals(folder, Kinds.DefaultFolder(k), StringComparison.OrdinalIgnoreCase) ? "" : folder,
                    Glyph = Glyphs.Of(k), On = st.Types[k].On, Dir = SetUp ? st.TargetDir(k) : "",
                    Set = on => { st.Types[kind].On = on; Save(); RefreshCards(); },
                    Change = () => ChangeTypeFolder(kind),
                }));
            }
            // his own types (they beat the built-in endings)
            foreach (var c in MyTypes)
            {
                var ct = c;
                cards.Add(Counted(new TypeCard
                {
                    Name = ct.Name, Folder = string.Join(" ", ct.Exts) + (string.Equals(ct.Folder, ct.Name, StringComparison.OrdinalIgnoreCase) ? "" : "  \u2192  " + ct.Folder),
                    Glyph = Glyphs.Of(Kind.Other), On = ct.On, Dir = SetUp ? st.CustomDir(ct) : "",
                    Set = on => { ct.On = on; Save(); RefreshCards(); },
                    Change = () => EditCustom(ct),
                    More = () => CustomMenu(ct),
                }));
            }
            return cards;
        }

        TypeCard Counted(TypeCard c) { if (c.Dir.Length > 0 && typeCounts.TryGetValue(c.Dir, out var n)) c.Count = n; return c; }

        // the file counts come in from another thread; the cards show at once
        void CountTypes()
        {
            var grid = typeGrid;
            if (grid == null) return;
            var dirs = grid.Cards.Select(c => c.Dir).Where(d => d.Length > 0).ToList();
            int ask = ++countAsk;
            Dictionary<string, int> found = null;
            Task.Run(() => { try { found = FolderFacts.Count(dirs); } catch (Exception ex) { Log.Crash(ex); } })
                .ContinueWith(_ =>
                {
                    if (found == null || ask != countAsk || grid.IsDisposed) return;
                    foreach (var kv in found) typeCounts[kv.Key] = kv.Value;
                    foreach (var c in grid.Cards) Counted(c);
                    grid.Invalidate();
                }, UiTasks.Here);
        }

        void ChangeTypeFolder(Kind kind)
        {
            using (var d = new DarkInput(Kinds.Label(kind) + " folder", "A folder inside your files folder (Images\\PFPs works too), or a full path.", st.Types[kind].Folder, "Save", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!SetTypeFolder(kind, d.Value)) DarkDialog.Tell(this, "Not a folder name", d.Value, s);
            }
        }

        // false: not a name a folder can have
        public bool SetTypeFolder(Kind kind, string value)
        {
            string v = (value ?? "").Trim().TrimEnd('\\', '/');
            if (v.Length == 0 || v.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
            if (!Path.IsPathRooted(v) && !v.Split('\\', '/').All(x => x.Length > 0 && x != ".." && x.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)) return false;
            if (v == st.Types[kind].Folder) return true;
            st.Types[kind].Folder = v;
            Save();
            RefreshCards();
            recent.Invalidate(); list.Invalidate();
            RebuildFolders();
            return true;
        }

        void CustomMenu(CustomType ct)
        {
            var menu = Menus.Make(s);
            menu.Head(ct.Name, s);
            menu.Item("Change\u2026", () => EditCustom(ct), s);
            menu.Item("Remove", () =>
            {
                using (var d = new DarkConfirm("Remove " + ct.Name + "?", "Files ending in " + string.Join(" ", ct.Exts) + " go back to Refill's usual rules. The " + ct.Folder + " folder and what's in it stay.", "Remove", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                st.Custom.Remove(ct); Save(); RebuildFolders(); RefreshCards();
            }, s);
            menu.Pop();
        }

        void WatchedMenu(string folder)
        {
            var menu = Menus.Make(s);
            menu.Head(Short(folder), s);
            menu.Item("Open folder", () => { if (Directory.Exists(folder)) OpenPath(folder); }, s);
            menu.StarItem(new[] { folder }, s);
            menu.Item("Stop watching", () => { st.Watch.RemoveAll(x => Paths.Same(x, folder)); Save(); RebuildFolders(); RefreshStatus(); }, s);
            menu.Pop();
        }

        void LinkedMenu(LinkedFolder lf)
        {
            bool organise = st.OrganiseIds.Contains(lf.Id);
            var menu = Menus.Make(s);
            menu.Head(lf.Label, s);
            menu.Item(organise ? "Don't let Refill sort here" : "Let Refill organise this", () => { SetOrganise(lf, !organise); RebuildFolders(); }, s);
            if (organise) menu.Item("Organise\u2026", () => OrganiseMenu(lf), s);
            menu.Item("Add another folder…", () => { AddToSectionAsk(lf); RebuildFolders(); }, s);
            LinkedChoices(menu, lf);
            menu.Item("Rename\u2026", () => RenameLinked(lf), s);
            var parts = LinkedFolders.Section(st.Linked, lf);
            if (parts.Count > 1)
            {
                var take = menu.Sub("Take out", s).DropDown;
                foreach (var f0 in parts) { var f = f0; take.Item(Path.GetFileName(Paths.Full(f.Path)) is string n && n.Length > 0 ? n : f.Path, () => TakeFromSection(f), s); }
            }
            menu.Item("Remove from Refill", () => RemoveLinkedFolder(lf), s);
            menu.Pop();
        }

        // what of a linked folder is shown, and where
        void LinkedChoices(ToolStripDropDown menu, LinkedFolder lf)
        {
            void Tick(ToolStripDropDown on, string text, bool now, Action<bool> set) => on.Item(text, () => { set(!now); LinkedFoldersChanged(); }, s, now);
            Tick(menu, "Include subfolders", lf.Subfolders, v => lf.Subfolders = v);
            Tick(menu, "Show in the Gallery", lf.Gallery, v => lf.Gallery = v);
            Tick(menu, "Also on the Downloads chip", lf.History, v => lf.History = v);
            var kinds = menu.Sub("Kinds of files", s).DropDown;
            Tick(kinds, "Videos", lf.Videos, v => lf.Videos = v);
            Tick(kinds, "Images", lf.Images, v => lf.Images = v);
            Tick(kinds, "Audio", lf.Audio, v => lf.Audio = v);
            Tick(kinds, "All files", lf.Other, v => lf.Other = v);
        }
        public ToolStripDropDown LinkedMenuForTest(LinkedFolder lf) { var m = Menus.Make(s); LinkedChoices(m, lf); return m; }

        // ------------------------------------------------------------ Rules: one compact card at the end of Folders
        FlatBtn addRuleBtn;
        PageRow rulesTop;
        bool rulesAll;                    // a long list is folded to its first few until asked
        public const int RulesShown = 5;
        public FlatBtn AddRuleForTest => addRuleBtn;

        // one line each: what it is about on the left, where it goes and its menu on the right
        List<(string name, string target, Action menu)> RuleLines()
        {
            var lines = new List<(string, string, Action)>();
            foreach (var r in st.Rules)
            {
                var rule = r;
                lines.Add((rule.BySite ? "Files from " + rule.Pattern : "Files named like " + rule.Pattern, RuleTarget(rule),
                    () => RuleMenu(rule.Pattern, () => EditRule(rule, rule.BySite), () => { st.Rules.Remove(rule); Save(); RefreshRules(); })));
            }
            foreach (var r in st.SmartRules)
            {
                var rule = r;
                lines.Add((rule.Describe(), RuleTarget(new Rule { Kind = rule.Kind, Custom = rule.Custom }) + (rule.Dates == "year" ? ", by year" : rule.Dates == "month" ? ", by month" : ""),
                    () => RuleMenu(rule.Describe(), () => EditSmartRule(rule), () => { st.SmartRules.Remove(rule); Save(); RefreshRules(); })));
            }
            return lines;
        }

        void RulesCard(PageKit k)
        {
            k.Section("Rules");
            addRuleBtn = k.Button("Add rule", AddRuleMenu, true);
            rulesTop = k.Row("Your own choices beat Refill's guess", null, k.Button("Try a name\u2026", TryName), addRuleBtn);
            var lines = RuleLines();
            foreach (var (name, target, menu) in rulesAll ? lines : lines.Take(RulesShown).ToList()) k.Row(name, null, new PageLink(s, target, menu));
            if (lines.Count > RulesShown) k.Row(rulesAll ? "All " + lines.Count + " rules" : lines.Count - RulesShown + " more", null, new PageLink(s, rulesAll ? "Show fewer" : "Show all", () => { rulesAll = !rulesAll; BeginLater(RefreshRules); }));
            k.Row("Never touch", null, new PageLink(s, st.NeverTouch.Count == 0 ? "Nothing yet" : st.NeverTouch.Count == 1 ? "1 left alone" : st.NeverTouch.Count + " left alone", NeverListMenu));
            k.Row("Sort by class", null, new PageLink(s, st.UniFolder.Length == 0 ? "Set up" : Short(st.UniFolder), UniMenu));
        }

        void RefreshRules() { if (foldersPage != null && !foldersPage.IsDisposed) RebuildFolders(); }

        // what used to open the Rules page: Folders, with the rules in view
        void ScrollToRules()
        {
            var p = foldersPage;
            if (p == null || rulesTop == null || !p.AutoScroll) return;
            p.PerformLayout();
            int top = rulesTop.Text.Top - p.AutoScrollPosition.Y - S(52);
            try { p.AutoScrollPosition = new Point(0, Math.Max(0, top)); } catch (Exception hid) { Log.Hidden(hid); }
        }
        public bool RulesInViewForTest => rulesTop != null && foldersPage.Visible && foldersPage.ClientRectangle.IntersectsWith(rulesTop.Text.Bounds);
        public ToolStripDropDown NeverMenuForTest() => BuildNeverList();

        // everything on the never-touch list, each with what can be done about it
        void NeverListMenu() => BuildNeverList().Pop();
        ToolStripDropDown BuildNeverList()
        {
            var menu = Menus.Make(s);
            menu.Head("Never touch", s);
            foreach (var n in st.NeverTouch)
            {
                var never = n;
                bool isPath = never.IndexOf('\\') >= 0;
                var one = menu.Sub(isPath ? Path.GetFileName(never.TrimEnd('\\')) : never, s).DropDown;
                if (isPath) one.Head("In " + Short(Path.GetDirectoryName(never) ?? never), s);
                if (isPath) one.Item("Show in folder", () => { if (Paths.Exists(never)) ShowInFolder(never); }, s);
                one.Item("Remove", () => { st.NeverTouch.Remove(never); Save(); RefreshRules(); }, s);
            }
            if (st.NeverTouch.Count > 0) menu.Sep(s);
            menu.Item("A file\u2026", AddNeverFile, s);
            menu.Item("A folder\u2026", AddNeverFolder, s);
            menu.Item("Files named like\u2026", AddNeverPattern, s);
            return menu;
        }

        void RuleMenu(string head, Action change, Action remove)
        {
            var menu = Menus.Make(s);
            menu.Head(head, s);
            menu.Item("Change\u2026", change, s);
            menu.Item("Remove", remove, s);
            menu.Pop();
        }

        void UniMenu()
        {
            var menu = Menus.Make(s);
            menu.Head("Sort by class", s);
            menu.Item("Sort files by class\u2026", SortUniNow, s, true);
            menu.Item(st.UniFolder.Length == 0 ? "Pick where class folders go\u2026" : "Change the folder\u2026", () => { if (PickUniFolder(st.TargetDir(Kind.Documents))) RefreshRules(); }, s);
            if (Ops.LastBatch() != null) menu.Item("Undo the last change", UndoLastFileJob, s);
            menu.Pop();
        }

        void SortUniNow()
        {
            string from = FolderPicker.Pick(this, "Sort the files by class in", st.TargetDir(Kind.Documents));
            if (from != null) { UniSort(from); RefreshRules(); }
        }

        void AddRuleMenu()
        {
            var menu = Menus.Make(s);
            menu.Head("Add rule", s);
            menu.Item("For a website\u2026", WebsiteMenu, s, true);
            menu.Item("For a file name\u2026", () => EditRule(null, false), s);
            menu.Item("By size, age or type\u2026", () => EditSmartRule(null), s);
            menu.Item("Never touch\u2026", NeverMenu, s);
            menu.Item("Sort by class\u2026", SortUniNow, s);
            menu.Item("Try a file name\u2026", TryName, s);
            menu.Pop();
        }

        // ------------------------------------------------------------ Stats
        Panel statsPage;
        StatsData statsData;
        string statsShown;
        bool statsMore;
        public const int TopFolders = 4;
        public void ShowStatsForTest(StatsData d) => ShowStats(d);

        void BuildStats()
        {
            statsPage = NewPage("Stats", "What Refill has sorted for you.", out _);
            Slim(statsPage);
            Ux.Dark(statsPage);
            statsShown = null;
            BuildDrives(statsPage);
            ShowStats(statsData);
        }

        static string Signature(StatsData d, bool more)
        {
            if (d == null) return "counting";
            if (d.Failed) return "failed";
            var b = new StringBuilder().Append(d.Week).Append('|').Append(d.Month).Append('|').Append(d.Total).Append('|').Append(d.Undone).Append('|').Append(more);
            foreach (var x in d.Drives) b.Append('\n').Append(x.Root).Append(x.Name).Append(x.Space).Append(x.First).Append(x.Second).Append(x.Looked).Append(x.Used.ToString("0.000"));
            foreach (var list in new[] { d.Space, d.Weeks, d.Downloaded, d.Types, d.Sites })
            {
                b.Append('\n');
                foreach (var r in list) b.Append(r.label).Append('=').Append(r.value).Append(r.text).Append(';');
            }
            return b.ToString();
        }

        void ShowStats(StatsData d)
        {
            statsData = d;
            var p = statsPage;
            if (p == null || p.IsDisposed) return;
            if (driveOpen) return;   // shown when the drive page closes
            string sig = Signature(d, statsMore);
            if (sig == statsShown && pageKits.ContainsKey(p)) return;   // nothing changed: nothing flickers
            statsShown = sig;
            var keep = p.AutoScrollPosition;
            var k = NewKit(p);
            if (d == null || d.Failed)
            {
                k.Section(null);
                k.Row(d == null ? "Counting\u2026" : "Couldn't count your files", d == null ? null : "Open this page again to retry.");
                ShowKit(p, k, keep);
                return;
            }

            k.Section("Sorted");
            k.Row("This week", "Since Monday", new PageValue(s, d.Week.ToString("N0")));
            k.Row("This month", "Since the 1st", new PageValue(s, d.Month.ToString("N0")));
            k.Row("All time", d.Undone > 0 ? d.Undone.ToString("N0") + " undone" : null, new PageValue(s, d.Total.ToString("N0")));

            if (d.Drives.Count > 0)
            {
                k.Section("Your drives");
                foreach (var line in d.Drives)
                {
                    string root = line.Root;
                    string note = line.Cloud ? line.First : line.Space + "\n" + string.Join(" \u00B7 ", new[] { line.First, line.Second, line.Looked }.Where(x => x.Length > 0));
                    k.Row(line.Name, note, k.Button(line.Cloud ? "Open" : "Look inside", () => OpenDrive(root)));
                    if (!line.Cloud) k.Wide(new Meter(s, line.Used));
                }
            }

            Bars(k, "Space in each folder", statsMore ? d.Space : d.Space.Take(TopFolders).ToList(), "Nothing sorted yet.");
            k.Row(statsMore ? "Fewer numbers" : "More numbers", "Other folders, weeks, types and websites",
                k.Button(statsMore ? "Show less" : "Show more", () => { statsMore = !statsMore; BeginLater(() => ShowStats(statsData)); }));
            if (statsMore)
            {
                Bars(k, "Sorted per week (last 8 weeks)", d.Weeks, "Nothing sorted yet.");
                if (d.Downloaded.Count > 0) Bars(k, "Downloaded with Refill", d.Downloaded, "");
                Bars(k, "What you download most", d.Types, "Nothing sorted yet.");
                Bars(k, "Top websites", d.Sites, "No website info yet (it comes from the download mark).");
            }
            ShowKit(p, k, keep);
        }

        void ClearStats()
        {
            statsShown = null;
            ClearCards(statsPage);
        }

        // a button that rebuilds its own page does it after its click is over
        void BeginLater(Action a)
        {
            if (IsHandleCreated && !forTest) BeginInvoke((Action)(() => { try { a(); } catch (Exception ex) { Log.Crash(ex); } }));
            else a();
        }

        void Bars(PageKit k, string title, List<(string label, long value, string text)> rows, string empty)
        {
            k.Section(title);
            if (rows.Count == 0) { k.Row(empty, null); return; }
            long max = Math.Max(1, rows.Max(r => r.value));
            foreach (var (label, value, text) in rows) k.Row(label, null, new BarValue(s, value / (double)max, text));
        }
    }
}
