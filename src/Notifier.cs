using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The one place a popup is raised from. Download results come through Download(): a file that finishes on its own gets its own
    // popup, files that finish close together (or that started as one batch: several links pasted together, a playlist, a post with
    // several videos, the files of a torrent) get one summary, "21 files downloaded", with any failure named in it. Settings >
    // Downloads > Notify picks Each file, One summary or Off. Everything else (the clipboard offer, "Couldn't add", duplicates...)
    // comes through Raise() and is shown as it is, so every popup has one door and one set of rules.
    sealed class Notifier : IDisposable
    {
        // how it reaches the PC: the watcher fills these in (tests fill in their own)
        public sealed class Doors
        {
            public Func<string, string> WhereNow = p => p;                         // a finished download may have been sorted somewhere else
            public Action<string> ShowInFolder = p => { };
            public Func<string, string> OpenFile = p => null;                       // null = opened, else what went wrong
            public Func<IEnumerable<string>, string> Retry = ids => null;           // "Trying again" or a reason
            public Action<IEnumerable<string>> ShowDownloads = ids => { };          // Refill's window on Downloads, narrowed to these
            public Action OpenWindow = () => { };
            public Func<IEnumerable<string>, bool> StillFailed = ids => true;       // any of these still failed?
        }

        public Doors Do = new Doors();
        public Action<PopupItem> Show = p => { };
        public Func<string> Mode = () => "summary";                                  // each | summary | off
        public Func<bool> Failed;                                                   // is there a popup for a failed one? (null: whenever there is one at all)
        public Func<string> As;                                                     // each | summary while finished ones have no popup
        public Func<string> GalleryDir = () => "";
        public Func<DateTime> Clock = () => DateTime.UtcNow;
        public Func<string, bool> BatchOpen = key => false;                         // something of this batch is still going

        public double QuietSeconds = 5;          // files finishing this close to each other (a few seconds) share one popup
        public double MaxHoldSeconds = 20;       // a popup is never held longer than this once its first file finished
        public double BatchQuietSeconds = 600;   // a batch that went silent (one paused item, say) is shown anyway after this

        sealed class Group { public string Key; public bool Batch; public List<DlItem> Items = new List<DlItem>(); public DateTime First, Last; }
        readonly List<Group> groups = new List<Group>();
        readonly object gate = new object();
        Timer timer;
        public bool UseTimer = true;

        public int Waiting { get { lock (gate) return groups.Count; } }

        // ------------------------------------------------------------ everything that isn't a download result
        public void Raise(PopupItem item) { if (item != null) Show(item); }

        // ------------------------------------------------------------ download results
        public void Download(DlItem it)
        {
            if (it == null) return;
            string mode = Mode();
            if (it.State == "error" ? !(Failed?.Invoke() ?? mode != "off") : mode == "off") return;
            if ((mode == "off" ? As?.Invoke() ?? "summary" : mode) == "each") { Show(Single(it)); return; }
            var now = Clock();
            lock (gate)
            {
                string key = it.Batch.Length > 0 ? "b:" + it.Batch : it.Parent.Length > 0 ? "p:" + it.Parent : "t";
                var g = groups.FirstOrDefault(x => x.Key == key);
                if (g == null) { g = new Group { Key = key, Batch = key != "t", First = now }; groups.Add(g); }
                g.Items.Add(it); g.Last = now;
            }
            StartTimer();
        }

        // called about once a second while anything waits (and by the tests with their own clock)
        public void Tick()
        {
            var now = Clock();
            var ready = new List<Group>();
            lock (gate)
            {
                foreach (var g in groups.ToList())
                {
                    bool close;
                    if (g.Batch) close = !BatchOpen(g.Key) || (now - g.Last).TotalSeconds >= BatchQuietSeconds;   // the batch's last item ended
                    else close = (now - g.Last).TotalSeconds >= QuietSeconds || (now - g.First).TotalSeconds >= MaxHoldSeconds;
                    if (close) { groups.Remove(g); ready.Add(g); }
                }
            }
            foreach (var g in ready) Emit(g);
            if (Waiting == 0) StopTimer();
        }

        // Refill is closing, or the list went quiet: nothing is held back
        public void Flush()
        {
            List<Group> all;
            lock (gate) { all = groups.ToList(); groups.Clear(); }
            foreach (var g in all) Emit(g);
            StopTimer();
        }

        // Refill is exiting: popups can't show any more, so what is held is handed back (to be told again at the next start), never lost
        public List<string> DropHeld()
        {
            lock (gate) { var ids = groups.SelectMany(g => g.Items).Select(x => x.Id).ToList(); groups.Clear(); StopTimer(); return ids; }
        }

        void StartTimer()
        {
            if (!UseTimer || timer != null) return;
            try { timer = new Timer { Interval = 1000 }; timer.Tick += (o, e) => { try { Tick(); } catch (Exception ex) { Log.Crash(ex); } }; timer.Start(); }
            catch { timer = null; }
        }
        void StopTimer() { if (timer != null) { try { timer.Stop(); timer.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } timer = null; } }
        public void Dispose() => StopTimer();

        // ------------------------------------------------------------ what a popup says
        void Emit(Group g)
        {
            var items = g.Items;
            if (items.Count == 0) return;
            Show(Of(items));
        }
        public PopupItem Of(List<DlItem> items) => items.Count == 1 ? Single(items[0]) : Summary(items);

        static bool Runs(string file) => !string.IsNullOrEmpty(file) && (GalleryItem.IsProgram(file) || ClaudeGuard.IsProgram(Path.GetFileName(file))
            || new[] { ".iso", ".img", ".vhd", ".vhdx" }.Contains(Path.GetExtension(file).ToLowerInvariant()));

        // one file: "Downloaded X" (Open, Show) or "Couldn't download X" (Retry, Open Refill)
        public PopupItem Single(DlItem it)
        {
            var ids = new[] { it.Id };
            var item = new PopupItem { Kind = it.State == "error" ? "failed" : "done", Downloads = new List<DlItem> { it } };
            if (it.State == "error") item.StillTrue = () => Do.StillFailed(ids);
            if (it.State == "error")
            {
                item.Title = "Couldn't download " + it.Name;
                item.Sub = it.Error;
                item.Buttons.Add(("Retry", true, () => Do.Retry(ids) ?? "Trying again"));
                item.Buttons.Add(("Open Refill", false, () => { Do.OpenWindow(); return null; }));
                return item;
            }
            item.Title = "Downloaded " + it.Name;
            item.Sub = Fmt.Bytes(it.Size) + (it.Source.Length > 0 ? " · " + it.Source : "");
            bool runs = Runs(it.Name) || Runs(it.Path);   // a click on a popup never starts a program or mounts a disk
            if (!runs) item.Buttons.Add(("Open", true, () => { string p = Do.WhereNow(it.Path); return Do.OpenFile(p) == null ? null : "Couldn't open it"; }));
            item.Buttons.Add(("Show", runs, () => { Do.ShowInFolder(Do.WhereNow(it.Path)); return null; }));
            return item;
        }

        // many: "21 files downloaded" / "21 downloaded, 1 failed: name.zip" / "3 failed"
        public PopupItem Summary(List<DlItem> items)
        {
            var done = items.Where(x => x.State == "done").ToList();
            var bad = items.Where(x => x.State == "error").ToList();
            var item = new PopupItem { Kind = bad.Count > 0 ? "failed" : "done", Downloads = items };
            string gallery = ""; try { gallery = GalleryDir() ?? ""; } catch (Exception hid) { Log.Hidden(hid); }
            bool pics = done.Count > 0 && gallery.Length > 0 && done.All(x => Paths.Under(x.Dir, gallery));
            string noun = pics ? " pictures" : " files";
            if (bad.Count == 0) item.Title = done.Count + noun + " downloaded";
            else if (done.Count == 0) item.Title = bad.Count == 1 ? "Couldn't download " + bad[0].Name : bad.Count + " failed";
            else item.Title = done.Count + " downloaded, " + (bad.Count == 1 ? "1 failed: " + bad[0].Name : bad.Count + " failed");
            if (bad.Count > 0)
            {
                string why = bad.Select(x => x.Error).FirstOrDefault(e => !string.IsNullOrEmpty(e)) ?? "";
                item.Sub = bad.Count == 1 ? why : string.Join(", ", bad.Take(3).Select(x => x.Name)) + (bad.Count > 3 ? " and " + (bad.Count - 3) + " more" : "");
            }
            else item.Sub = Fmt.Bytes(done.Sum(x => x.Size));
            var all = items.Select(x => x.Id).ToList();
            var failedIds = bad.Select(x => x.Id).ToList();
            item.Buttons.Add(("Open folder", true, () =>
            {
                var first = done.FirstOrDefault() ?? items[0];
                string dir = done.Count > 0 ? CommonDir(done) : first.Dir;
                Do.ShowInFolder(dir.Length > 0 ? dir : Do.WhereNow(first.Path));
                return null;
            }));
            if (bad.Count > 0) item.Buttons.Add(("Retry failed", false, () => Do.Retry(failedIds) ?? "Trying again"));
            if (bad.Count > 0) item.StillTrue = () => Do.StillFailed(failedIds);
            item.OnClick = () => Do.ShowDownloads(all);   // the popup itself: Refill's Downloads page, narrowed to this batch
            return item;
        }

        // the folder most of the files went to (the sorter may have moved them: follow each one)
        string CommonDir(List<DlItem> done)
        {
            var dirs = done.Select(x => { try { return Path.GetDirectoryName(Do.WhereNow(x.Path)) ?? x.Dir; } catch { return x.Dir; } }).Where(d => !string.IsNullOrEmpty(d)).ToList();
            return dirs.GroupBy(d => d, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";
        }
    }
}

namespace Refill
{
    // "Open the Downloads page narrowed to these": the watcher writes the ids, the window (open, or the one starting) reads them once
    static class DlFocus
    {
        public static string File => Path.Combine(Paths.DataDir, "downloads-focus.txt");

        public static void Add(IEnumerable<string> ids)
        {
            var list = ids.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Take(500).ToList();
            if (list.Count == 0) return;
            try { Directory.CreateDirectory(Paths.DataDir); System.IO.File.WriteAllText(File, string.Join(",", list), new System.Text.UTF8Encoding(false)); }
            catch (Exception ex) { Log.Write("downloads focus: " + ex.Message); }
        }

        public static List<string> Take()
        {
            try
            {
                if (!System.IO.File.Exists(File)) return new List<string>();
                string text = System.IO.File.ReadAllText(File);
                System.IO.File.Delete(File);
                return text.Split(new[] { ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            }
            catch { return new List<string>(); }
        }
    }
}
