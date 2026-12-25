using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Refill
{
    // Stats > a drive > Big and old: the files can be opened, looked at, moved or sent to the Recycle Bin from their rows.
    // A file inside a game or a program says so and offers to uninstall it instead.
    partial class MainWindow
    {
        FlatBtn bigMoveBtn, bigListBtn, bigBinBtn; Label bigSay;

        void BuildBig(Panel p)
        {
            bigSay = Lbl(p, "", 0, S(114), S(300), S(34), Theme.Sub, fSmall, false);
            ((SLabel)bigSay).Flush = true;   // in line with the list and the tabs
            bigMoveBtn = Btn(p, "Move to…", 0, S(114), S(110), () => { var t = BigTicked(); if (t.Count > 0) BigMove(t); });
            bigListBtn = Btn(p, "Move to Clean up", 0, S(114), S(150), () => { var t = BigTicked(); if (t.Count > 0) ListOnCleanup(t); });
            bigBinBtn = Btn(p, "Delete", 0, S(114), S(100), () => { var t = BigTicked(); if (t.Count > 0) DeleteFilesAsk(t); }, true);
            driveList.Menu += (row, at) => { try { if (row.Tag is string f && File.Exists(f)) BigMenu(row).Pop(); else if (row.Tag is DiskApp a) AppMenu(a).Pop(); } catch (Exception ex) { Log.Crash(ex); } };
            driveList.LookKey += row => { if (row.Tag is string f && File.Exists(f)) BigLook(f); };
            driveList.Checked += ShowBigBar;
        }

        List<string> BigTicked() => driveList.Rows.Where(r => !r.Header && r.Checkable && r.Check && r.Tag is string).Select(r => (string)r.Tag).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        long BigSize(IEnumerable<string> files)
        {
            var known = driveData == null ? new Dictionary<string, long>() : driveData.Big.Concat(driveData.Old).GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Size, StringComparer.OrdinalIgnoreCase);
            return files.Sum(f => known.TryGetValue(f, out long n) ? n : 0);
        }

        // over the list: what is ticked and how much it is, with Move and Delete at the end
        void ShowBigBar()
        {
            if (bigSay == null) return;
            bool on = driveTabs.Index == DBig && driveData != null;
            bigSay.Visible = bigMoveBtn.Visible = bigListBtn.Visible = bigBinBtn.Visible = on;
            if (!on) return;
            var ticked = BigTicked();
            bigSay.Text = ticked.Count == 0 ? "Tick files to move or delete them" : (ticked.Count == 1 ? "1 file" : ticked.Count + " files") + " · " + Cleanup.Size(BigSize(ticked));
            bigMoveBtn.Enabled = bigListBtn.Enabled = bigBinBtn.Enabled = ticked.Count > 0;
            LayoutBigBar();
        }
        void LayoutBigBar()
        {
            if (bigSay == null) return;
            int x = driveScanBtn.Right;
            foreach (var b in new[] { bigBinBtn, bigListBtn, bigMoveBtn }) { b.Width = Ux.Wide(b.Text, b.Font) + S(44); b.Left = x - b.Width; x = b.Left - S(8); }
            bigSay.SetBounds(0, bigBinBtn.Top + (bigBinBtn.Height - fSmall.Height) / 2, Math.Max(0, x), fSmall.Height + S(4));
        }
        public string BigSaysForTest => bigSay.Text;
        public void BigBarForTest() => ShowBigBar();

        // the program or game a file belongs to; null when it is nobody's
        static readonly Regex steamGame = new Regex(@"[\\/]steamapps[\\/]common[\\/]([^\\/]+)[\\/]", RegexOptions.IgnoreCase);
        internal static DiskApp OwnerOf(string path, IEnumerable<DiskApp> apps)
        {
            var mine = (apps ?? new DiskApp[0]).Where(a => a.InstallDir.Length > 3 && Paths.Under(path, a.InstallDir) && !Paths.Same(path, a.InstallDir)).OrderByDescending(a => a.InstallDir.Length).FirstOrDefault();
            if (mine != null) return mine;
            var m = steamGame.Match(path);
            return m.Success ? new DiskApp { Name = m.Groups[1].Value, Source = "Steam", Game = true, InstallDir = path.Substring(0, m.Index + m.Length - 1) } : null;
        }
        DiskApp Owner(string path) => OwnerOf(path, driveApps);
        // for the question before a delete
        string PartOf(string path) { var a = Owner(path); return a == null ? null : "Part of " + a.Name + ", which can stop working without it. Uninstalling it is the clean way"; }

        // where a file is, and what keeps it there when the folder says so
        string BigWhere(DiskFile f, DiskApp owner)
        {
            string dir = Path.GetDirectoryName(f.Path), kept = null;
            if (owner == null)
            {
                string cache = dir.Split('\\', '/').LastOrDefault(x => x.IndexOf("cache", StringComparison.OrdinalIgnoreCase) >= 0);
                if (cache != null) kept = "a program's own cache (" + cache + ")";
            }
            return Cleanup.Size(f.Size) + " · " + (owner != null ? "part of " + owner.Name + " · " : kept != null ? kept + " · " : "") + dir;
        }

        List<(string act, string glyph, string tip)> BigButtons(string path, DiskApp owner)
        {
            var b = new List<(string, string, string)> { ("show", Glyphs.Show, "Show in folder"), ("open", Glyphs.Open, "Open") };
            if (owner == null) b.Add(("move", Glyphs.Move, "Move to…"));   // moving a piece of a game breaks it
            b.Add(owner != null ? ("uninstall", Glyphs.Remove, "Uninstall " + owner.Name) : ("bin", Glyphs.Recycle, "Send to the Recycle Bin"));
            return b;
        }

        internal ToolStripDropDown BigMenu(RowItem row)
        {
            string path = (string)row.Tag;
            var files = row.Check ? BigTicked() : new List<string> { path };
            files = files.Where(File.Exists).ToList();
            var owner = files.Count == 1 ? Owner(path) : null;
            var m = Menus.Make(s);
            m.Head(files.Count == 1 ? Clip(Path.GetFileName(path)) : files.Count + " ticked · " + Cleanup.Size(BigSize(files)), s);
            IconsFor(m, files, open: files.Count == 1 ? () => BigOpen(path) : (Action)null);
            if (owner != null) m.Item("Uninstall " + Clip(owner.Name), () => Uninstall(owner), s);
            if (files.Count == 1) m.Item("Quick look  (Space)", () => BigLook(path), s);
            m.Item("Show in folder", () => ShowInFolder(files[0]), s);
            if (files.All(f => Owner(f) == null)) MoveSub(m, files);
            m.SendToPhone(files, s);
            m.Item("Move to Clean up", () => ListOnCleanup(files), s);
            var more = m.Sub("More", s).DropDown;
            more.Item(files.Count == 1 ? "Copy path" : "Copy paths", () => CopyText(string.Join(Environment.NewLine, files)), s);
            more.Item("Put on the Shelf", () => ShelveFiles(files), s);
            return m;
        }

        ToolStripDropDown AppMenu(DiskApp a)
        {
            var m = Menus.Make(s);
            m.Head(Clip(a.Name), s);
            m.Item(a.Source == "Steam" ? "Uninstall in Steam" : "Uninstall in Windows", () => Uninstall(a), s);
            if (a.InstallDir.Length > 0 && Directory.Exists(a.InstallDir)) m.Item("Open its folder", () => OpenPath(a.InstallDir), s);
            return m;
        }

        void BigMove(List<string> files)
        {
            var owned = files.Select(f => (f, a: Owner(f))).Where(x => x.a != null).ToList();
            if (owned.Count > 0)
            {
                string who = string.Join(", ", owned.Select(x => x.a.Name).Distinct().Take(3));
                using (var d = new DarkConfirm("Move files of " + Clip(who) + "?", (owned.Count == 1 ? Path.GetFileName(owned[0].f) + " is" : owned.Count + " of these are") + " part of it, and it can stop working without " + (owned.Count == 1 ? "it." : "them."), "Move anyway", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
            }
            MoveMany(files);
        }

        // Steam and Windows ask before they uninstall anything
        static void Uninstall(DiskApp a) => OpenPath(a.Source == "Steam" ? a.SteamId.Length > 0 ? "steam://uninstall/" + a.SteamId : "steam://open/games" : "ms-settings:appsfeatures");

        // a program is shown where it is, not run
        void BigOpen(string path) { if (GalleryItem.IsProgram(path)) ShowInFolder(path); else OpenPath(path); }

        void BigLook(string path)
        {
            var req = new QuickLookRequest { Converter = st.Cv.On, MayChange = p => Ops.MayChange(p, out _) };
            req.Files.AddRange(driveList.Rows.Select(r => r.Tag).OfType<string>().Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase));
            req.Index = Math.Max(0, req.Files.FindIndex(f => Paths.Same(f, path)));
            LookForTest = req;
            if (!forTest || LookOpensForTest) OpenLook(req);
        }

        // something was moved, deleted or put back: the rows and the drive's own numbers follow
        void BigChanged()
        {
            if (!driveOpen || driveData == null) return;
            try { if (!forTest) driveData.Free = new DriveInfo(driveRoot).TotalFreeSpace; } catch (Exception hid) { Log.Hidden(hid); }
            if (driveTabs.Index != DBig) { DriveHeader(); return; }
            var keep = new HashSet<string>(BigTicked(), StringComparer.OrdinalIgnoreCase);
            int down = driveList.Down;
            ShowDrive();
            foreach (var r in driveList.Rows) if (r.Tag is string f && keep.Contains(f)) r.Check = true;
            driveList.Down = down; driveList.Invalidate();
            ShowBigBar();
        }
        public void ShowBigForTest(string root, DiskResult data, List<DiskApp> apps) { LookInside(root, false); driveData = data; driveApps = apps; driveTabs.Index = DBig; ShowDrive(); }
    }
}
