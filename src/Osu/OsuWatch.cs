using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // "Edit look" on a replay's popup: the replay the window should open on
    static class OsuOpen
    {
        static string File_ => Path.Combine(Paths.DataDir, "osu-open.txt");
        public static void Ask(string replay)
        {
            try { Directory.CreateDirectory(Paths.DataDir); File.WriteAllText(File_, replay); } catch (Exception ex) { Log.Hidden(ex); }
        }
        public static string Take()
        {
            try
            {
                if (!File.Exists(File_)) return null;
                bool fresh = DateTime.UtcNow - File.GetLastWriteTimeUtc(File_) < TimeSpan.FromMinutes(1);
                string path = File.ReadAllText(File_).Trim();
                File.Delete(File_);
                return fresh && path.Length > 0 ? path : null;
            }
            catch (Exception ex) { Log.Hidden(ex); return null; }
        }
    }

    // the watcher's share of osu mode: copied links, new replays, popups, files waiting for osu! to open
    partial class Watcher
    {
        readonly List<FileSystemWatcher> replayWatchers = new List<FileSystemWatcher>();
        readonly ConcurrentQueue<string> replayEvents = new ConcurrentQueue<string>();
        readonly Dictionary<string, string> replayWait = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // path -> size|write at the last look
        readonly HashSet<string> replayTold = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Timer osuTimer;
        // exists only while a Refill with osu mode on is watching: Pour stays quiet about osu! links then
        System.Threading.Mutex osuSign;
        string osuStamp;

        // called once a second: cheap unless something changed
        void OsuStart()
        {
            osuTimer = new Timer { Interval = 1000 };
            osuTimer.Tick += (o, e) => { try { OsuTick(); } catch (Exception ex) { Log.Crash(ex); } };
            osuTimer.Start();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        static bool LazerInFront()
        {
            try
            {
                Native.GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
                using (var p = System.Diagnostics.Process.GetProcessById((int)pid))
                    return p.ProcessName.Equals("osu!", StringComparison.OrdinalIgnoreCase) && OsuInstalls.IsLazerDir(Path.GetDirectoryName(p.MainModule.FileName));
            }
            catch (Exception ex) { Log.Hidden(ex); return false; }
        }

        static string WriteStamp(string f) { try { return File.Exists(f) ? File.GetLastWriteTimeUtc(f).Ticks.ToString() : ""; } catch { return ""; } }

        int osuTicks;
        void OsuTick()
        {
            if (Setup.Waiting(engine.St)) return;
            string stamp = WriteStamp(OsuSettings.FilePath) + "|" + WriteStamp(OsuSettings.PourFile);
            if (stamp != osuStamp)
            {
                osuStamp = stamp;
                SyncClip();
                WatchReplays();
            }
            while (replayEvents.TryDequeue(out var p)) replayWait[p] = "";
            foreach (var path in replayWait.Keys.ToList())
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) { replayWait.Remove(path); continue; }
                string now = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                if (replayWait[path] != now) { replayWait[path] = now; continue; }   // still being written
                replayWait.Remove(path);
                ReplayLanded(path);
            }
            // lazer itself filling the screen is no reason to wait: it's the one the file is for
            if (++osuTicks % 5 == 0 && OsuGet.Waiting().Count > 0 && (!PopupHost.Fullscreen() || LazerInFront())) Task.Run(() =>
            {
                try { OsuGet.DeliverWaiting(); } catch (Exception ex) { Log.Crash(ex); }
            });
        }

        void OsuStop()
        {
            osuTimer?.Dispose(); osuTimer = null;
            foreach (var w in replayWatchers) w.Dispose();
            replayWatchers.Clear();
            osuSign?.Dispose(); osuSign = null;
        }

        void WatchReplays()
        {
            foreach (var w in replayWatchers) w.Dispose();
            replayWatchers.Clear();
            var st = OsuSettings.Load();
            if (st.On && osuSign == null) osuSign = new System.Threading.Mutex(false, "Local\\Refill.OsuMode.v1");
            else if (!st.On && osuSign != null) { osuSign.Dispose(); osuSign = null; }
            if (!st.On) return;
            string lazer = OsuPaths.DetectLazerRoot(st.OsuLazerDir), stable = OsuPaths.DetectStableRoot(st.OsuStableDir);
            var dirs = new[] { OsuPaths.LazerExportsDir(lazer), OsuPaths.StableReplaysDir(stable) };
            foreach (var dir in dirs.Where(d => d != null && Directory.Exists(d)))
                try
                {
                    var w = new FileSystemWatcher(dir, "*.osr") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                    w.Created += (o, e) => replayEvents.Enqueue(e.FullPath);
                    w.Renamed += (o, e) => replayEvents.Enqueue(e.FullPath);
                    w.EnableRaisingEvents = true;
                    replayWatchers.Add(w);
                }
                catch (Exception ex) { Log.Hidden(ex); }
            Task.Run(() => OsuKept.Scan(dirs));   // exports made while Refill was closed
        }

        void ReplayLanded(string path)
        {
            if (!path.EndsWith(".osr", StringComparison.OrdinalIgnoreCase) || !replayTold.Add(path)) return;
            if (!OsuReplay.TryParse(path, out var r, out _) || !r.IsStandard) return;
            string kept = OsuKept.Add(path) ?? path;   // on the page's list, whether or not this popup is seen
            var item = new PopupItem { Title = "New replay", Sub = r.PlayerName + " · " + r.Accuracy.ToString("0.00") + "% · " + r.ModsText, Seconds = 15 };
            item.Buttons.Add(("Render", true, () => { OsuQueue.AddRender(engine.St, kept); Changed(); return OsuQueue.FullScreen() ? "Queued. It renders when your game closes" : "Rendering, see Downloads"; }));
            item.Buttons.Add(("Edit look", false, () => { OsuOpen.Ask(kept); OpenWindow(); return null; }));
            notify.Raise(item);
        }

        // true when the copied text was an osu! link and osu mode took it
        bool OsuClipboard()
        {
            try
            {
                var osu = OsuSettings.Load(engine.St.DownloadDir);
                if (!osu.On) return false;
                string text = Clipboard.ContainsText() ? (Clipboard.GetText() ?? "").Trim() : "";
                if (text.Length == 0 || text.Length > 2000 || text.Any(char.IsWhiteSpace)) return false;
                var link = OsuLink.Parse(text);
                if (link.Kind == OsuKind.None) return false;
                if (ClipCatch.IsOwnEcho(ClipCatch.OwnerExe(), Application.ExecutablePath)) return true;
                string what = link.Kind == OsuKind.Map ? "map" : "skin";
                if (link.Kind == OsuKind.Browser)
                {
                    var b = new PopupItem { Title = "Skin link copied", Sub = OsuLink.BrowserHostName(link.Host) + " only downloads in a browser.", Key = "osu-queue", Seconds = 8 };
                    b.Buttons.Add(("Open in browser", true, () => { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link.Url) { UseShellExecute = true })?.Dispose(); return null; }));
                    notify.Raise(b);
                }
                else if (OsuQueue.Have(link, osu))
                {
                    var h = new PopupItem { Title = "Already have this " + what, Sub = "Refill fetched it before.", Key = "osu-queue", Seconds = 8 };
                    h.Buttons.Add(("Download again", false, () => { OsuQueued(link, what, now: true); return null; }));
                    notify.Raise(h);
                }
                else OsuQueued(link, what);
                return true;
            }
            catch (Exception ex) { Log.Hidden(ex); return false; }
        }

        void OsuQueued(OsuLink link, string what, bool now = false)
        {
            var it = OsuQueue.AddLink(engine.St, link, now);
            if (it == null) return;
            Changed();
            if (OsuQueue.Waits(it))
            {
                var q = new PopupItem { Title = "Added " + what + " to the queue", Sub = it.Name, Key = "osu-queue", Seconds = 8 };
                q.Buttons.Add(("Download", true, () => { OsuQueue.Download(new[] { it.Id }); Changed(); return "Downloading"; }));
                q.Buttons.Add(("Remove", false, () => { Downloads.Cancel(it.Id); Changed(); return "Removed"; }));
                notify.Raise(q);
                return;
            }
            var waiting = DlStore.Load().Where(x => x.Kind == "osu" && x.Unfinished && !OsuQueue.IsRender(x) && !OsuQueue.Waits(x)).ToList();
            var ids = waiting.Select(x => x.Id).ToList();
            var item = new PopupItem
            {
                Title = waiting.Count > 1 ? waiting.Count + " osu! downloads queued" : "Downloading " + what,
                Sub = it.Name, Key = "osu-queue", Seconds = 8,
            };
            item.Buttons.Add(("Cancel", false, () => { foreach (var id in ids) Downloads.Cancel(id); Changed(); return "Cancelled"; }));
            notify.Raise(item);
        }

        // a finished or failed osu! job
        void OsuNews(DlItem it)
        {
            bool render = OsuQueue.IsRender(it);
            var item = it.State == "error"
                ? new PopupItem { Title = render ? "Couldn't render replay" : "Couldn't get that osu! link", Sub = it.Error, Seconds = 8 }
                : render ? new PopupItem { Title = "Replay rendered", Sub = it.Name, Seconds = 15 }
                : new PopupItem { Title = it.Name, Sub = it.Note, Key = "osu-done" };
            if (it.State != "error" && render) item.Buttons.Add(("Show", true, () => { ShowInFolder(it.Path); return null; }));
            notify.Raise(item);
        }
    }
}
