using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Refill
{
    // A download that started before he said where it goes is written in a hidden folder inside the downloads folder, one
    // folder each, so the last step is a rename. Nothing there is Refill's to sort, list or clean.
    static class Incoming
    {
        public const string FolderName = ".refill";

        public static string Root(string downloads) => Path.Combine(downloads, FolderName);

        public static bool Holds(string path) => (path ?? "").IndexOf("\\" + FolderName + "\\", StringComparison.OrdinalIgnoreCase) >= 0
            || (path ?? "").TrimEnd('\\').EndsWith("\\" + FolderName, StringComparison.OrdinalIgnoreCase);
        static bool IsOne(string dir) => !string.IsNullOrEmpty(dir) && string.Equals(Path.GetFileName(Path.GetDirectoryName(Paths.Full(dir)) ?? ""), FolderName, StringComparison.OrdinalIgnoreCase);

        // its folder there, made and hidden; false when the downloads folder can't be written to
        public static bool Ready(string dir)
        {
            try
            {
                foreach (var d in new[] { Path.GetDirectoryName(dir), dir })
                {
                    var di = Directory.CreateDirectory(d);
                    if ((di.Attributes & FileAttributes.Hidden) == 0) di.Attributes |= FileAttributes.Hidden;
                }
                return true;
            }
            catch (Exception ex) { Log.Write("the folder for new downloads: " + ex.Message); return false; }
        }

        // the download is gone: its folder goes too. What aria2 was still writing is deleted; a whole file is never lost.
        public static void Drop(string dir, Action<string> bin)
        {
            if (!IsOne(dir)) return;
            for (int go = 0; go < 4 && Directory.Exists(dir); go++)
            {
                try
                {
                    foreach (var f in Directory.GetFiles(dir).Where(f => !f.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase)))
                        if (File.Exists(f + ".aria2")) File.Delete(f); else bin(f);
                    foreach (var f in Directory.GetFiles(dir, "*.aria2")) if (!File.Exists(f.Substring(0, f.Length - 6))) File.Delete(f);
                    if (!Directory.EnumerateFileSystemEntries(dir).Any()) Remove(dir);
                    else return;
                }
                catch (Exception ex) { if (go == 3) Log.Write("clearing up after a download: " + ex.Message); Thread.Sleep(120); }   // aria2 is just letting go of it
            }
            RootIfEmpty(Path.GetDirectoryName(dir));
        }
        // an empty folder of its own; Windows refuses one that got marked read-only, so that mark comes off first
        static void Remove(string dir)
        {
            var di = new DirectoryInfo(dir);
            if ((di.Attributes & FileAttributes.ReadOnly) != 0) di.Attributes &= ~FileAttributes.ReadOnly;
            di.Delete(false);
        }
        static void RootIfEmpty(string root)
        {
            try { if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any()) Remove(root); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // folders no row in the list stands for: a whole file goes to the downloads folder, a half one to the bin
        public static void Leftovers(string downloads, Func<List<DlItem>> load, Action<string> bin, TimeSpan age)
        {
            string root = Root(downloads);
            if (!Directory.Exists(root)) return;
            var dirs = Directory.GetDirectories(root).Where(d => DateTime.UtcNow - Directory.GetCreationTimeUtc(d) > age).ToList();
            var list = load();   // read after the folders were: a new download is in the list before its folder is a leftover
            if (list == null) return;
            foreach (var d in dirs.Where(d => !list.Any(x => x.Hold && Paths.Same(x.Dir, d))))
                try
                {
                    foreach (var f in Directory.GetFiles(d).Where(f => !f.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(Mover.PartialSuffix, StringComparison.OrdinalIgnoreCase)))
                        if (File.Exists(f + ".aria2")) { bin(f); if (!File.Exists(f)) File.Delete(f + ".aria2"); }
                        else Mover.MoveExact(f, Mover.FreeName(downloads, Path.GetFileName(f)));
                    foreach (var f in Directory.GetFiles(d, "*.aria2")) if (!File.Exists(f.Substring(0, f.Length - 6))) File.Delete(f);
                    if (!Directory.EnumerateFileSystemEntries(d).Any()) Remove(d);
                }
                catch (Exception ex) { Log.Write("a left over download: " + ex.Message); }
            RootIfEmpty(root);
        }
    }

    static partial class Downloads
    {
        public const string Auto = "auto";   // DlItem.To: Refill sorts it, or it stays in the downloads folder

        // the window that asks about it: this process and when it started, so a crash or another program with its number never counts
        static string me;
        public static string Here
        {
            get
            {
                if (me == null) using (var p = System.Diagnostics.Process.GetCurrentProcess()) me = p.Id + "|" + p.StartTime.ToUniversalTime().Ticks;
                return me;
            }
        }
        internal static bool Asking(DlItem it)
        {
            var p = it.Asker.Split('|');
            if (p.Length != 2 || !int.TryParse(p[0], out int pid)) return false;
            if (it.Asker == Here) return true;
            try { using (var x = System.Diagnostics.Process.GetProcessById(pid)) return !x.HasExited && x.StartTime.ToUniversalTime().Ticks.ToString() == p[1]; }
            catch { return false; }
        }

        // the small window's changes to a download that is under way (a name, a folder, a switch)
        public static string Tell(string id, Action<DlItem> change) => With(id, (it, l) => { change(it); return null; });

        // the window closed: what had no folder goes where it says, and the watcher does the rest
        public static void LetGo(IDictionary<string, string> to)
        {
            if (to.Count == 0) return;
            DlStore.Update(l =>
            {
                bool any = false;
                foreach (var x in l.Where(x => x.Hold && to.ContainsKey(x.Id))) { x.Asker = ""; if (x.To.Length == 0) x.To = to[x.Id]; any = true; }
                return any;
            });
        }

        // the watcher's part: finished downloads whose window is gone, and folders left behind
        static DateTime leftoverLook = DateTime.MinValue;
        public static bool PlaceDue(Settings st, List<DlItem> list)
        {
            bool any = false;
            foreach (var x in list.Where(x => x.State == "place" && !Asking(x)).ToList()) { Place(st, x.Id, false); any = true; }
            if (DateTime.UtcNow - leftoverLook > TimeSpan.FromMinutes(30))
            {
                leftoverLook = DateTime.UtcNow;
                try { Incoming.Leftovers(st.DownloadDir, DlStore.LoadOrNull, ToBin, TimeSpan.FromMinutes(10)); } catch (Exception ex) { Log.Write("left over downloads: " + ex.Message); }
            }
            return any;
        }

        static readonly object histGate = new object();
        static History placeHist;
        static string placeHistOf;
        static History PlaceHist { get { lock (histGate) { if (placeHist == null || placeHistOf != Paths.DataDir) { placeHist = new History(); placeHistOf = Paths.DataDir; } return placeHist; } } }

        // The last step of a download that waited for its folder: out of the hidden folder to where he said, never over another
        // file. When that can't be done it goes to the downloads folder and the answer says so. shown: a window tells him itself.
        public static string Place(Settings st, string id, bool shown, OpControl control = null)
        {
            var it = DlStore.Update<DlItem>(l =>
            {
                var x = l.FirstOrDefault(y => y.Id == id);
                if (x == null || x.State != "place" || !LeaseFree(x, DateTime.UtcNow)) return (false, null);
                x.Lease = Me + "|" + DateTime.UtcNow.AddHours(12).Ticks;
                return (true, x.Copy());
            });
            if (it == null) return null;
            string say = null, to = null, from = it.Dir;
            try
            {
                string name = CleanName(it.As.Length > 0 ? it.As : it.TidyName ? NameTidy.Tidy(st, Path.GetFileName(it.Path), NameTidy.SiteOf(new DlRequest { Url = it.Url, Referer = it.Referer }), DateTime.Now) : Path.GetFileName(it.Path));
                if (name.Length == 0) name = Path.GetFileName(it.Path);
                bool here = File.Exists(it.Path);
                // stopped between the move and the list: it is there already
                if (it.PlaceTo.Length > 0 && File.Exists(it.PlaceTo) && (!here || Mover.SameContent(it.Path, it.PlaceTo))) { to = it.PlaceTo; if (here) File.Delete(it.Path); }
                else if (!here)
                {
                    With(id, (x, l) => { x.State = "error"; x.Error = "The file isn't there any more."; x.Lease = ""; return null; });
                    return "The file isn't there any more.";
                }
                bool picked = it.To.Length > 0 && it.To != Auto;
                if (to == null && picked)
                    try { to = MoveOut(st, it, it.To, name, true, control); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        Log.Write("a download couldn't go to the picked folder: " + ex.Message);
                        say = "Couldn't put it in " + QuickDl.Short(it.To) + ". It's in " + QuickDl.Short(st.DownloadDir) + ".";
                        it.NoSort = true;   // where the message says it is
                    }
                if (to == null) to = MoveOut(st, it, st.DownloadDir, name, false, control);
                bool still = Finish(id, x =>
                {
                    x.Path = to; x.Name = Path.GetFileName(to); x.Dir = Path.GetDirectoryName(to);
                    x.State = "done"; x.Finished = DateTime.UtcNow; x.Told = shown ? "done" : ""; x.NoSort = it.NoSort || picked;
                    x.Hold = false; x.Asker = x.To = x.As = x.PlaceTo = x.Lease = "";
                    if (say != null) x.Note = say;
                    if (WantsUnzip(st, x) && x.Unzip.Length == 0 && Unpack.IsArchive(to)) x.Unzip = "wait";
                    it = x.Copy();
                });
                Incoming.Drop(from, ToBin);
                if (still) After(st, new List<DlItem> { it });
                Native.TellChanged();
                return say;
            }
            catch (Exception ex)
            {
                try { With(id, (x, l) => { x.Lease = ""; return null; }); } catch (Exception hid) { Log.Hidden(hid); }
                if (ex is OperationCanceledException) return null;
                Log.Write("a download couldn't be moved out: " + ex.Message);
                return "Couldn't move it: " + ex.Message;
            }
        }

        static string MoveOut(Settings st, DlItem it, string dir, string name, bool picked, OpControl control)
        {
            Directory.CreateDirectory(dir);
            for (int go = 0; ; go++)
            {
                string dst = Mover.FreeName(dir, name);
                With(it.Id, (x, l) => { x.PlaceTo = dst; return null; });
                bool stays = picked || it.NoSort;
                if (stays) DlKeep.Add(dst);
                else { var p = DlSortTo.For(it.Path); if (p != null) DlSortTo.Set(dst, p.Value.kind, p.Value.custom); }
                // Undo takes it to the downloads folder, where it would have been without the pick
                var hist = picked && !Paths.Same(dir, st.DownloadDir) ? PlaceHist : null;
                var rec = hist?.Plan(FileOps.NewBatch(), Classifier.ByExtension(name) ?? Kind.Other, Mover.FreeName(st.DownloadDir, name), dst, new FileInfo(it.Path).Length, "you picked the folder", Zone.Site(it.Path));
                try
                {
                    Mover.MoveExact(it.Path, dst, control);
                    if (rec != null) hist.Done(rec.Id);
                    if (stays) DlKeep.Add(dst);
                    return dst;
                }
                catch (Exception ex)
                {
                    if (rec != null) hist.Failed(rec.Id, ex.Message);
                    if (ex is OperationCanceledException) throw;
                    // an antivirus or its own preview still has it open, or the name was taken this moment
                    if (go >= 8 || !Directory.Exists(dir)) throw;
                    Thread.Sleep(250);
                }
            }
        }

        // what follows a finished file, wherever it landed
        static void After(Settings st, List<DlItem> done)
        {
            // "Download and convert to...": the converter takes it from here
            foreach (var f in done.Where(x => x.ConvertTo.Length > 0).ToList()) ConvertHook.Queue(f);
            foreach (var f in done.Where(x => x.Kind == "file" && x.Path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(x.Path)).ToList())
            {
                var added = Add(st, new DlRequest { Url = f.Path, Source = f.Source, NoSort = f.NoSort, NoPrograms = f.NoPrograms });
                if (added.Error != null) Log.Write("torrent file " + f.Name + ": " + added.Error);
            }
        }

        // ------------------------------------------------------------ what the small window shows, twice a second at most
        static DateTime glanceStamp, glanceFull;
        static List<DlItem> glanceList;
        static readonly object glanceGate = new object();
        // these downloads and what they turned into (a link through the debrid service becomes its files), with how far they are
        public static List<DlItem> Glance(Settings st, ICollection<string> ids)
        {
            lock (glanceGate)
            {
                List<DlItem> Mine(List<DlItem> l) => l.Where(x => ids.Contains(x.Id) || ids.Contains(x.Parent)).Select(x => x.Copy()).ToList();
                DateTime now = File.Exists(DlStore.FilePath) ? File.GetLastWriteTimeUtc(DlStore.FilePath) : DateTime.MinValue;
                if (glanceList == null || now != glanceStamp) { glanceList = DlStore.Load(); glanceStamp = now; }
                var mine = Mine(glanceList);
                bool look = false;
                foreach (var it in mine.Where(x => x.InAria))
                    try
                    {
                        if (!(Aria2.Call("aria2.tellStatus", it.Gid, new[] { "status", "totalLength", "completedLength", "downloadSpeed" }) is Dictionary<string, object> o)) { look = true; continue; }
                        string s = MiniJson.Str(o, "status") ?? "";
                        long size = ParseL(MiniJson.Str(o, "totalLength"));
                        if (size > 0) { it.Size = size; it.Have = ParseL(MiniJson.Str(o, "completedLength")); }
                        it.Speed = ParseL(MiniJson.Str(o, "downloadSpeed"));
                        if (s == "active" || s == "waiting" && it.State != "paused") it.State = s;
                        look |= s != "active" && s != "waiting" && s != "paused" || it.Path.Length == 0;   // its name isn't known here yet
                    }
                    catch (Exception hid) { Log.Hidden(hid); look = true; }
                if (!look || DateTime.UtcNow - glanceFull < TimeSpan.FromMilliseconds(700)) return mine;
                glanceFull = DateTime.UtcNow;
                glanceList = null;
                return Mine(Refresh(st, false, out _, out _));
            }
        }
    }
}
