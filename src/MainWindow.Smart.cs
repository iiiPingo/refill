using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // Smart touches on the Downloads page: where a download will be sorted (and changing it), rules from a row,
    // and torrent packs.
    partial class MainWindow
    {
        static string PathOf(DlItem it) => it.Path.Length > 0 ? it.Path : it.Dir.Length > 0 && it.Name.Length > 0 ? Path.Combine(it.Dir, it.Name) : "";

        // "Sorting to Videos" under a download that's still going, so a wrong guess can be fixed before it lands
        public string SortingTo(DlItem it)
        {
            if (!it.Unfinished || it.State == "done" || it.Kind == "qbit" || it.Kind == "gallery") return null;
            if (it.Hold && it.To.Length > 0 && it.To != Downloads.Auto) return "Going to " + ShortDir(it.To);
            string dir = it.Dir.Length > 0 ? it.Dir : st.DownloadDir;
            if (!st.On || !st.WatchedFolders().Any(w => Paths.Same(w, dir) || Paths.Under(dir, w))) return null;
            string path = PathOf(it);
            if (it.NoSort || (path.Length > 0 && Downloads.IsKept(path))) return "Stays where it lands";
            var pk = path.Length > 0 ? DlSortTo.For(path) : null;
            if (pk != null && pk.Value.kind != Kind.Folders) return "Sorting to " + st.FolderName(pk.Value.kind, pk.Value.custom);
            if (it.Torrent || it.Kind == "torrent")
                return st.DlTorrentSort == "leave" ? "Stays in " + ShortDir(dir) : "Sorted when it's done";
            string name = it.Name;
            if (name.Length == 0) return null;
            var rule = st.Rules.FirstOrDefault(r => !r.BySite && Classifier.Wildcard(r.Pattern).IsMatch(name));
            if (rule != null) return "Sorting to " + st.FolderName(rule.Kind, rule.Custom);
            var mine = st.Custom.FirstOrDefault(c => c.Matches(name));
            if (mine != null) return "Sorting to " + mine.Name;
            var k = Classifier.ByExtension(name);
            if (k == null || (k != Kind.Custom && !st.Types[k.Value].On)) return null;
            return "Sorting to " + st.Name(k.Value);
        }

        // right-click on a download that's still going: say where it goes when it's done
        void SortToMenu(ToolStripDropDown m, DlItem it)
        {
            string path = PathOf(it);
            if (path.Length == 0 || it.Kind == "qbit" || it.Kind == "gallery") return;
            m.Item("When it's done, sort it to…", () => SortToPick(it, path), s);
        }

        void SortToPick(DlItem it, string path)
        {
            var m = Menus.Make(s);
            m.Head("When it's done, sort " + Clip(it.Name) + " to", s);
            var picked = DlSortTo.For(path);
            foreach (var k in Kinds.All.Where(k => k != Kind.Folders && k != Kind.Custom && st.Types[k].On))
            {
                var kind = k;
                m.Item(st.Name(k), () => { DlSortTo.Set(path, kind); DlFlash(Clip(it.Name) + " goes to " + st.Name(kind) + " when it's done."); RefreshDownloads(true); }, s, picked?.kind == k);
            }
            foreach (var c in MyTypes.Where(c => c.On))
            {
                var name = c.Name;
                m.Item(c.Name, () => { DlSortTo.Set(path, Kind.Custom, name); DlFlash(Clip(it.Name) + " goes to " + name + " when it's done."); RefreshDownloads(true); }, s, picked?.kind == Kind.Custom && picked?.custom == name);
            }
            m.Item("Leave it where it lands", () => { DlKeep.Add(path); DlSortTo.Clear(path); DlFlash(Clip(it.Name) + " stays where it lands."); RefreshDownloads(true); }, s);
            if (picked != null) m.Item("The usual way", () => { DlSortTo.Clear(path); RefreshDownloads(true); }, s);
            m.Pop();
        }

        // the website a download came from, for "Always sort files from this site to…"
        static string SiteOf(DlItem it)
        {
            foreach (var u in new[] { it.Referer, it.Link, it.Url })
            {
                string h = Zone.HostOf(u);
                if (!string.IsNullOrEmpty(h) && !h.EndsWith("torbox.app") && !h.Contains("real-debrid") && !h.EndsWith("rdb.so")) return h;
            }
            return null;
        }

        void SiteRuleMenu(ToolStripDropDown m, DlItem it)
        {
            string site = SiteOf(it);
            if (site == null || it.Kind == "qbit") return;
            if (st.Rules.Any(r => r.BySite && Zone.SiteMatches(site, r.Pattern))) return;
            m.Item("Always sort files from " + Clip(site) + " to…", () => SiteRulePick(it, site), s);
        }

        void SiteRulePick(DlItem it, string site)
        {
            var m = Menus.Make(s);
            m.Head("Always sort files from " + Clip(site) + " to", s);
            foreach (var k in Kinds.All.Where(k => k != Kind.Folders && k != Kind.Custom && st.Types[k].On))
            {
                var kind = k;
                m.Item(st.Name(k), () => SiteRuleFromRow(it, site, kind, null), s);
            }
            foreach (var c in MyTypes.Where(c => c.On))
            {
                var name = c.Name;
                m.Item(c.Name, () => SiteRuleFromRow(it, site, Kind.Custom, name), s);
            }
            m.Pop();
        }

        public void SiteRuleFromRow(DlItem it, string site, Kind kind, string custom)
        {
            st.Rules.Add(new Rule { BySite = true, Pattern = site, Kind = kind, Custom = kind == Kind.Custom ? custom : null });
            Save();
            RefreshRules();
            string to = st.FolderName(kind, custom);
            // this download too: still going, it lands there; already sorted elsewhere, it moves there now
            if (it.Unfinished) { string p = PathOf(it); if (p.Length > 0) DlSortTo.Set(p, kind, custom); }
            else
            {
                // follow it through later moves and renames (a few steps at most: a case-only rename or a move there and back
                // would otherwise point back at itself for ever)
                DateTime since = (it.Finished == DateTime.MinValue ? it.Added : it.Finished).AddMinutes(-1);
                var m = MovedAfter(it.Path, since);
                for (int hop = 0; hop < 6 && m != null && MovedAfter(m.To, m.When.AddTicks(1)) is MoveRecord next && next.Id != m.Id; hop++) m = next;
                if (m != null && m.State == MoveState.Done && File.Exists(m.To) && !(m.Kind == kind && m.Custom == custom))
                {
                    Work(() => { var r = engine.MoveTo(m, kind, custom); return r != null && r.State == MoveState.Done ? null : "Refill couldn't move it" + (r?.Error != null ? ": " + r.Error : "."); },
                         err => { if (err != null) DarkDialog.Tell(this, "Couldn't move it", err, s); });
                }
            }
            DlFlash("Files from " + site + " go to " + to + " from now on. The rule is at the end of the Folders page.");
            RefreshDownloads(true);
        }
    }
}
