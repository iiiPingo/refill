using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The Gallery's first page: what is new, a pile for each section, then everything Refill sorted, by day
    partial class MainWindow
    {
        // the sections with files instead of pictures. They have a pile, and a pill only while one is open
        static readonly (string key, Kind kind)[] FileKinds = { ("documents", Kind.Documents), ("archives", Kind.Archives), ("installers", Kind.Installers) };
        static bool IsFileKind(string key) => FileKinds.Any(k => k.key == key);
        const string PilePath = "pile:";
        static string PileKey(string path) => path != null && path.StartsWith(PilePath, StringComparison.Ordinal) ? path.Substring(PilePath.Length) : null;

        // New is what came since the Gallery was last looked at. Going to another page and back within ten minutes is the same look
        DateTime newSince, seenLast;
        internal DateTime? NewSinceForTest;
        internal string PasteDirForTest => PasteDir(true, false);
        internal bool FolderSwitchForTest(string pill) => FolderModeOf() == null;   // every file is listed (a folder's Recent row leaves some out)
        DateTime NewSince()
        {
            var now = DateTime.UtcNow;
            if (NewSinceForTest.HasValue) return NewSinceForTest.Value;
            if (newSince.Ticks == 0 || (now - seenLast).TotalMinutes > 10)
            {
                newSince = GPrefs.Looked.Ticks > 0 && GPrefs.Looked < now ? GPrefs.Looked : now.AddDays(-1);
                if (page != PGallery || !Visible) return newSince;   // nobody is looking
            }
            if (page == PGallery && Visible) { seenLast = now; if ((now - GPrefs.Looked).TotalMinutes > 1) { GPrefs.Looked = now; GPrefs.Save(); } }
            return newSince;
        }

        void ShowOverview(string pour)
        {
            var days = GalleryItems("all", pour);
            // the ones Refill moved say so
            var moved = new HashSet<string>(hist.Everything.Where(m => m.State == MoveState.Done && m.Op.Length == 0).Select(m => m.To), StringComparer.OrdinalIgnoreCase);
            foreach (var i in days) if (moved.Contains(i.Path)) i.Status = "Moved to " + FolderOf(i.Path);
            var list = new List<GalleryItem>();
            if (tagFilter == null)
            {
                var since = NewSince();
                var fresh = days.Where(i => i.When > since).ToList();
                gallery.NewNote = fresh.Count + " since you last looked";
                var show = fresh.Where(i => !i.Flat).Take(24).ToList();
                list.AddRange((show.Count > 0 ? show : fresh.Take(12)).Select(i => i.Again(GalleryView.NewHead)));
                list.AddRange(Piles(days, pour));
            }
            list.AddRange(TagKeep(days));
            gallery.Empty = tagFilter != null ? "Nothing here has that tag." : "Nothing sorted here yet. What Refill sorts shows up here.";
            gallery.SetItems(list, GalleryFlow.Overview);
            gallerySub.Text = "Everything Refill shows, in one place";
        }

        // a pile for every pill in the row, in its order, then the sections with files. Empty ones are left out
        internal List<GalleryItem> Piles(List<GalleryItem> days, string pour)
        {
            var piles = new List<GalleryItem>();
            void Add(FlatBtn chip, string note, IEnumerable<GalleryItem> top, bool linked = false, int count = 1) => piles.Add(new GalleryItem
            {
                Path = PilePath + KeyOf(chip), Pile = KeyOf(chip), Folder = true, Linked = linked, Count = count, Section = GalleryView.PilesHead,
                Title = chip.Text, Note = note, Peek = top.Take(3).Select(i => i.Path).ToList(),
            });
            string N(int n, string one) => n + " " + (n == 1 ? one : one + "s");
            foreach (var chip in galleryChips.Where(c => c == pourChip ? pourShown : c != starChip || starShown))
            {
                string key = KeyOf(chip);
                if (key == "all" || key.StartsWith("link:") || st.HiddenPills.Contains(key)) continue;
                var its = PillKinds.TryGetValue(key, out var kind) ? days.Where(i => i.Kind == kind).ToList() : key == "starred" ? Starred() : Slow(key, pour);
                if (its.Count == 0) continue;
                var there = its.Where(i => !i.Gone).ToList();
                // what has a picture shows it; a section of files only shows its drawn pages
                Add(chip, N(its.Count, key == "videos" ? "video" : key == "audio" ? "song" : kind != Kind.Images && kind != Kind.Logos && kind != Kind.PFPs || !PillKinds.ContainsKey(key) ? "file" : "picture"),
                    there.OrderBy(i => i.Flat || i.Folder ? 1 : 0));
            }
            foreach (var chip in linkChips.Where(c => !st.HiddenPills.Contains(KeyOf(c))))
            {
                var head = st.Linked.FirstOrDefault(x => x.ChipKey == KeyOf(chip));
                if (head == null) continue;
                var section = LinkedFolders.Section(st.Linked, head);
                var cards = LinkIdx.Cards(section);
                bool looking = section.Any(f => !LinkIdx.Known(f.Id)), gone = !looking && section.All(f => LinkIdx.StateOf(f.Id) == LinkedIndex.State.Missing);
                int own = cards.Count(c => section.Any(f => Paths.Same(Path.GetDirectoryName(c.Path), f.Path)));
                string note = gone ? "Not there now" : looking && cards.Count == 0 ? "Looking…" : cards.Count == 0 ? "Empty"
                    : own > 0 ? N(cards.Count, "item") : N(cards.Select(c => Under(c.Path, section)).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "folder");
                Add(chip, note, cards, true, gone ? -1 : cards.Count);
            }
            return piles;
        }

        // the folder right inside the linked one that a file is somewhere in
        static string Under(string path, List<LinkedFolder> section)
        {
            var top = section.FirstOrDefault(f => Paths.Under(path, f.Path));
            if (top == null) return "";
            string rest = path.Substring(Math.Min(path.Length, top.Path.TrimEnd('\\', '/').Length)).TrimStart('\\', '/');
            int cut = rest.IndexOfAny(new[] { '\\', '/' });
            return cut < 0 ? "" : rest.Substring(0, cut);
        }

        // Downloads and Pour follow every file or read a whole tree: kept for a short while, so the Overview comes up at once
        readonly Dictionary<string, (DateTime at, List<GalleryItem> its)> slow = new Dictionary<string, (DateTime, List<GalleryItem>)>();
        List<GalleryItem> Slow(string key, string pour)
        {
            if (!forTest && slow.TryGetValue(key, out var had) && (DateTime.UtcNow - had.at).TotalSeconds < 30) return had.its.Where(i => Paths.Exists(i.Path) || !Gone.Missing(i.Path)).ToList();   // one deleted meanwhile isn't counted
            var its = GalleryItems(key, pour);
            slow[key] = (DateTime.UtcNow, its);
            return its;
        }

        // a pile's right-click: open it, then what its pill offers
        ToolStripDropDown PileMenu(string key, FlatBtn chip)
        {
            var m = PillMenu(chip);
            var open = m.Item("Open " + chip.Text, () => PickPill(key), s, true);
            m.Items.Remove(open); m.Items.Insert(0, open);
            return m;
        }
    }
}
