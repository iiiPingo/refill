using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The Gallery's row of pills. One row, always: a pill can be hidden (right-click), and what is hidden or doesn't fit
    // waits behind the arrow at the end. The + after it shows another folder where it is; Refill never sorts there.
    partial class MainWindow
    {
        readonly Dictionary<FlatBtn, int> chipText = new Dictionary<FlatBtn, int>(); Control chipRow;
        FlatBtn moreChip, plusChip;
        List<FlatBtn> behind = new List<FlatBtn>();   // the pills behind the arrow just now, in the row's order

        // measured in the selected chip's heavier font, so picking a chip never cuts its name
        static int ChipTextW(string label)
        {
            using (var f = Theme.UiSemi(10f)) return Ux.Wide(label, f);
        }
        internal IReadOnlyList<FlatBtn> GalleryChipsForTest => galleryChips;
        internal IReadOnlyList<FlatBtn> BehindForTest => behind;
        internal FlatBtn MoreChipForTest => moreChip;
        internal FlatBtn PlusChipForTest => plusChip;
        internal string GalleryShowsForTest => galleryFilter;
        internal void PickPillForTest(string key) => PickPill(key);
        internal void LinkedFoldersChangedForTest() => LinkedFoldersChanged(false);
        internal int ChipNameWidthForTest(FlatBtn c) => chipText[c];

        static string KeyOf(FlatBtn c) => c.Tag as string ?? "";
        bool Hidden(FlatBtn c) => st.HiddenPills.Contains(KeyOf(c)) || IsFileKind(KeyOf(c));   // Documents, Archives and Installers have a pile on the Overview; the arrow carries their name while one is open
        IEnumerable<FlatBtn> Pills => galleryChips.Where(c => (c != pourChip || pourShown) && (c != starChip || starShown) && (!IsFileKind(KeyOf(c)) || KeyOf(c) == galleryFilter));

        FlatBtn AddPill(Control p, string label, string key)
        {
            int textW = ChipTextW(label);
            var chip = Btn(p, label, 0, S(72), Math.Max(S(50), textW + S(24)), () => PickPill(key), key == "all");
            chip.Tag = key; chip.Chip = true;
            chipText[chip] = textW;
            galleryChips.Add(chip);
            HookDrop(chip);   // a pill added later takes drops too
            PillKeys(chip, () => PillMenu(chip));
            return chip;
        }

        // right-click, the menu key and Shift+F10 all open a pill's menu
        void PillKeys(FlatBtn b, Func<ToolStripDropDown> menu)
        {
            b.MouseUp += (o, e) => { if (e.Button == MouseButtons.Right) try { menu().Pop(); } catch (Exception ex) { Log.Crash(ex); } };
            b.KeyDown += (o, e) =>
            {
                if (e.KeyCode != Keys.Apps && !(e.Shift && e.KeyCode == Keys.F10)) return;
                e.Handled = e.SuppressKeyPress = true;
                try { menu().PopAt(b.PointToScreen(new Point(S(6), b.Height))); } catch (Exception ex) { Log.Crash(ex); }
            };
        }

        void AddRowEnds(Control p)
        {
            moreChip = Btn(p, "", 0, S(72), S(40), () => MoreMenu().PopAt(moreChip.PointToScreen(new Point(0, moreChip.Height + S(2)))));
            moreChip.Chip = moreChip.Drop = true; moreChip.AccessibleName = "More pills";
            PillKeys(moreChip, () => PillMenu(null));
            plusChip = Btn(p, "+", 0, S(72), S(40), PickGalleryFolder);
            plusChip.AccessibleName = "Add a folder to the Gallery";
            PillKeys(plusChip, () => PillMenu(null));
            Hints.Set(navTip, plusChip, "Show another folder here. Refill won't sort it");
        }

        void PickPill(string key) => Trip(() =>
        {
            bool other = key != galleryFilter;
            galleryFilter = key; RefreshGallery();
            if (other && !going) gallery.ToTop();
        });

        void HidePill(string key, bool hide)
        {
            if (key == "all" || IsFileKind(key)) return;
            if (hide ? !st.HiddenPills.Add(key) : !st.HiddenPills.Remove(key)) return;
            Save(false);
            if (hide && galleryFilter == key) galleryFilter = "all";
            LayoutChips();
            RefreshGallery();
        }

        // the one real folder behind a pill (the Overview has none)
        internal string FolderOfPill(string key)
        {
            var kinds = new Dictionary<string, Kind> { { "images", Kind.Images }, { "logos", Kind.Logos }, { "pfps", Kind.PFPs }, { "videos", Kind.Videos }, { "audio", Kind.Audio }, { "documents", Kind.Documents }, { "archives", Kind.Archives }, { "installers", Kind.Installers } };
            if (kinds.TryGetValue(key, out var k)) return SetUp ? st.TargetDir(k) : null;
            return key == "downloads" ? st.DownloadDir : key == "pour" ? PourDir() : st.Linked.FirstOrDefault(x => x.ChipKey == key)?.Path;
        }

        // a pill's right-click menu: hide this one, take an added folder off again, and every pill with a tick
        internal ToolStripDropDown PillMenu(FlatBtn chip)
        {
            var m = Menus.Make(s);
            string key = chip == null ? "all" : KeyOf(chip);
            string dir = FolderOfPill(key);
            if (dir != null) m.Item("Open folder", () => { if (Directory.Exists(dir)) OpenPath(dir); else DarkDialog.Tell(this, "Can't open it", LinkedFolders.WhyMissing(dir), s); }, s);
            if (dir != null) m.StarItem(new[] { dir }, s);
            if (key != "all" && !IsFileKind(key)) m.Item(Hidden(chip) ? "Show in the row" : "Hide " + chip.Text, () => HidePill(key, !st.HiddenPills.Contains(key)), s);
            var lf = st.Linked.FirstOrDefault(x => x.ChipKey == key);
            if (lf != null) m.Item("Add another folder…", () => AddToSectionAsk(lf), s);
            if (lf != null) m.Item("Remove from Gallery", () => RemoveFromGallery(lf), s);
            if (m.Items.Count > 0) m.Sep(s);
            m.Head("Pills in the row", s);
            foreach (var c in Pills.Where(c => KeyOf(c) != "all" && !IsFileKind(KeyOf(c))).ToList())
            {
                string k = KeyOf(c);
                bool on = !Hidden(c);
                m.Item(c.Text, () => HidePill(k, on), s, on);
            }
            return m;
        }

        // the arrow's menu: what is behind it, and a way back into the row for what was hidden
        internal ToolStripDropDown MoreMenu()
        {
            var m = Menus.Make(s);
            foreach (var c in behind)
            {
                string k = KeyOf(c);
                m.Item(c.Text, () => PickPill(k), s, k == galleryFilter);
            }
            var hidden = behind.Where(c => Hidden(c) && !IsFileKind(KeyOf(c))).ToList();
            if (hidden.Count == 0) return m;
            m.Sep(s);
            if (hidden.Count == 1) m.Item("Show " + hidden[0].Text + " in the row", () => HidePill(KeyOf(hidden[0]), false), s);
            else
            {
                var back = m.Sub("Show in the row", s).DropDown;
                foreach (var c in hidden) { string k = KeyOf(c); back.Item(c.Text, () => HidePill(k, false), s); }
            }
            return m;
        }

        // off the row and off Refill, unless the folder also does something else there (Downloads, or being organised). The folder itself is left alone.
        void RemoveFromGallery(LinkedFolder lf)
        {
            if (lf.History || st.OrganiseIds.Contains(lf.Id)) { lf.Gallery = false; LinkedFoldersChanged(true, true); }
            else RemoveLinkedFolder(lf);
            Say(lf.Label + " is off the Gallery. Its files stay where they are.");
        }

        void PickGalleryFolder()
        {
            string f = FolderPicker.Pick(this, "Show a folder in the Gallery", null);
            if (!string.IsNullOrEmpty(f) && !LinkAround(f)) ShowFolderInGallery(f);
        }

        // Windows' folder box gives back the folder highlighted inside the one he is standing in. When that one is linked already
        // and the folder around it isn't, that is most likely the one he meant: it is offered by name. True = linked that one.
        public Func<string, bool> AroundForTest;
        internal bool LinkAround(string path)
        {
            var have = LinkedFolders.Head(st.Linked, st.Linked.FirstOrDefault(x => Paths.Same(x.Path, path)));
            string around = have == null || !have.Gallery || st.HiddenPills.Contains(have.ChipKey) ? null : Path.GetDirectoryName(Paths.Full(path));
            if (around == null || Path.GetDirectoryName(around) == null || st.Linked.Any(x => Paths.Same(x.Path, around))) return false;
            string name = Path.GetFileName(around);
            if (AroundForTest != null) { if (!AroundForTest(around)) return false; }
            else if (forTest) return false;
            else
                using (var d = new DarkConfirm(have.Label + " is linked already", "The folder box gave back " + have.Label + ". Link the folder around it, " + name + ", as well? " + have.Label + " keeps its own pill.", "Link " + name, s))
                    if (d.ShowDialog(this) != DialogResult.OK) return true;
            if (AddLinkedFolder(around) == null && page == PGallery) PickPill(st.Linked[st.Linked.Count - 1].ChipKey);
            return true;
        }

        // + : the folder gets a pill of its own, which is picked straight away. One that is already linked just comes back into view.
        public void ShowFolderInGallery(string path)
        {
            var have = LinkedFolders.Head(st.Linked, st.Linked.FirstOrDefault(x => Paths.Same(x.Path, path)));
            if (have != null)
            {
                bool there = have.Gallery && !st.HiddenPills.Contains(have.ChipKey);
                have.Gallery = true; st.HiddenPills.Remove(have.ChipKey);
                if (!there) LinkedFoldersChanged(true, true);
                PickPill(have.ChipKey);
                if (there) Say(Short(path) + " is already here, as " + have.Label + ".");
                return;
            }
            if (AddLinkedFolder(path) != null) return;
            PickPill(st.Linked[st.Linked.Count - 1].ChipKey);
        }

        // the padding shrinks first; what still doesn't fit goes behind the arrow from the end, so no name in the row is cut.
        // While something from behind the arrow is on show, the arrow carries its name.
        void LayoutChips()
        {
            if (chipRow == null || moreChip == null || plusChip == null) return;
            var row = Pills.Where(c => !Hidden(c)).ToList();
            if (row.Count == 0) return;
            int avail = chipRow.ClientSize.Width - (viewBtn?.Parent == chipRow ? viewBtn.Width + S(14) + S(8) : 0), pad = S(24), gap = S(6);
            int ChipW(FlatBtn c) => Math.Max(pad >= S(24) ? S(50) : 0, chipText[c] + pad);   // short chips like All keep a decent size when there's room
            FlatBtn Away(int n) => Pills.FirstOrDefault(c => KeyOf(c) == galleryFilter && row.IndexOf(c) is int at && (at < 0 || at >= n));
            int MoreW(int n) => Away(n) is FlatBtn a ? chipText[a] + pad + S(20) : S(40);
            bool Arrow(int n) => n < row.Count || Pills.Any(Hidden);
            int Need(int n) => row.Take(n).Sum(c => ChipW(c) + gap) + (Arrow(n) ? MoreW(n) + gap : 0) + S(40);
            if (Need(row.Count) > avail) gap = S(4);
            while (pad > S(20) && Need(row.Count) > avail) pad--;   // what a button keeps clear beside its words, and the room it swells in
            int fit = row.Count;
            while (fit > 1 && Need(fit) > avail) fit--;
            behind = Pills.Where(c => row.IndexOf(c) is int at && (at < 0 || at >= fit)).ToList();
            int x = 0, y = S(72);
            foreach (var c in galleryChips) c.Visible = row.IndexOf(c) is int at && at >= 0 && at < fit;
            foreach (var c in row.Take(fit)) { int w = ChipW(c); c.SetBounds(x, y, w, c.Height); x += w + gap; }
            var named = Away(fit);
            moreChip.Visible = behind.Count > 0;
            moreChip.Text = named?.Text ?? "";
            if (behind.Count > 0) { int w = Math.Max(S(40), Math.Min(MoreW(fit), avail - x - gap - S(40))); moreChip.SetBounds(x, y, w, moreChip.Height); x += w + gap; }
            plusChip.SetBounds(x, y, S(40), plusChip.Height);
            if (gallery == null || gallery.Parent != chipRow) return;
            LayoutGalleryTools();
        }

        // the pill that is on, or the arrow when that pill is behind it
        void MarkPills()
        {
            void Mark(FlatBtn c, bool on)
            {
                if (c.Primary == on && chipFont.ContainsKey(c)) return;   // same look: keep its font (a new one each refresh leaked GDI handles)
                c.Primary = on;
                chipFont.TryGetValue(c, out var old);
                c.Font = chipFont[c] = on ? Theme.UiSemi(10f) : Theme.Word(10f);
                old?.Dispose();
                c.Invalidate();
            }
            foreach (var c in galleryChips) Mark(c, KeyOf(c) == galleryFilter);
            if (moreChip != null) Mark(moreChip, moreChip.Text.Length > 0);
        }
    }
}
