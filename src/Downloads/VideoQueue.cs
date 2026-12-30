using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // Runs the video downloads (Kind "video") in the watcher: one or two yt-dlp runs at a time, each under the guard, so a run that
    // goes quiet is stopped, a cancelled or removed row frees its place at once, and nothing outlives Refill. The row's state lives in
    // the shared list (waiting, active, paused, done, error), so the window, the popups, History and the Gallery treat it like any file.
    static class VideoQueue
    {
        public static int Slots = 2;
        static readonly object gate = new object();
        static readonly Dictionary<string, CancellationTokenSource> running = new Dictionary<string, CancellationTokenSource>();
        static DateTime sweptAt = DateTime.MinValue;
        static string Me => System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);

        public static string TempRoot => Path.Combine(Paths.DataDir, "video");
        public static string TempFor(string id) => Path.Combine(TempRoot, id);

        public static int Running { get { lock (gate) return running.Count; } }
        public static bool IsRunning(string id) { lock (gate) return running.ContainsKey(id); }

        static bool LeaseGone(DlItem x, DateTime now)
        {
            if (x.Lease.Length == 0) return true;
            var p = x.Lease.Split('|');
            return p.Length < 2 || !long.TryParse(p[1], out long t) || new DateTime(t, DateTimeKind.Utc) < now;
        }

        // starts what fits in the free places. Called from the watcher's downloads tick (a background thread) and by the tests.
        public static int Pump(Settings st)
        {
            if ((DateTime.UtcNow - sweptAt).TotalMinutes > 10) { sweptAt = DateTime.UtcNow; VideoGrab.SweepCookies(); }
            int free; lock (gate) free = Slots - running.Count;
            if (free < 0) return 0;   // (0: a High one may still have a place)
            var now = DateTime.UtcNow;
            List<DlItem> take;
            lock (gate)
            {
                take = DlStore.Update<List<DlItem>>(l =>
                {
                    var line = Downloads.InOrder(l.Where(x => x.Kind == "video" && !running.ContainsKey(x.Id) && (x.State == "waiting" || (x.State == "active" && LeaseGone(x, now))))).ToList();
                    bool others = Downloads.OthersFirst(l), held = false;
                    foreach (var x in line)
                    {
                        bool wait = others && x.Priority < 0 && x.Next == 0;   // a Low one: after everything else, files too. One that runs is left to finish
                        if (x.Held != wait) { x.Held = wait; held = true; }
                    }
                    line.RemoveAll(x => x.Held);
                    // a High one starts with every place taken, in one place more
                    int places = free > 0 ? free : line.Count > 0 && line[0].Priority > 0 ? 1 : 0;
                    var t = line.Take(places).ToList();
                    foreach (var x in t) { x.State = "active"; x.Error = ""; x.Need = ""; x.Lease = Me + "|" + now.AddMinutes(2).Ticks.ToString(CultureInfo.InvariantCulture); }
                    return (t.Count > 0 || held, t.Select(x => x.Copy()).ToList());
                });
                foreach (var x in take) running[x.Id] = new CancellationTokenSource();
            }
            foreach (var it in take)
            {
                var item = it; CancellationTokenSource cts; lock (gate) cts = running[item.Id];
                Task.Run(() =>
                {
                    try { RunOne(st, item, cts); }
                    catch (Exception ex) { Log.Crash(ex); Fail(item.Id, "Something went wrong getting the video. Pick Retry to try again."); }
                    finally { lock (gate) running.Remove(item.Id); try { cts.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } }
                });
            }
            return take.Count;
        }

        // Refill is closing: every run is stopped and its programs killed (the video resumes at the next start)
        public static void StopAll()
        {
            lock (gate) foreach (var c in running.Values) try { c.Cancel(); } catch (Exception hid) { Log.Hidden(hid); }
            Converter.KillAllChildren();
        }

        // a cancelled row: what it had downloaded so far goes too (the run stops by itself when it sees the row is gone)
        public static void Discard(string id)
        {
            lock (gate) if (running.TryGetValue(id, out var c)) try { c.Cancel(); } catch (Exception hid) { Log.Hidden(hid); }
            try { var d = TempFor(id); if (Directory.Exists(d)) Directory.Delete(d, true); } catch (Exception hid) { Log.Hidden(hid); }
        }

        static bool StillActive(string id)
        {
            var list = DlStore.LoadOrNull();
            if (list == null) return true;   // couldn't look: not a reason to stop
            var x = list.FirstOrDefault(i => i.Id == id);
            return x != null && x.State == "active";
        }

        static void Fail(string id, string msg, string need = "") =>
            DlStore.Update(l =>
            {
                var it = l.FirstOrDefault(x => x.Id == id);
                if (it == null || it.State == "paused") return false;
                it.State = "error"; it.Error = msg; it.Need = need; it.Lease = ""; it.Speed = 0; it.Eta = -1;
                return true;
            });

        static void RunOne(Settings st, DlItem it, CancellationTokenSource cts)
        {
            string exe = VideoGrab.Exe;
            if (exe == null) { Fail(it.Id, "Needs Video sites. Pick Get the engine.", "video"); return; }
            string ffmpeg = EnginePacks.Find(Eng.Ffmpeg);
            if (ffmpeg == null) { Fail(it.Id, "Needs the Media engine to put the video and sound together. Pick Get the engine.", "media"); return; }
            string tmp = TempFor(it.Id);
            Directory.CreateDirectory(tmp);
            string ck = it.Cookie.Length > 0 ? VideoGrab.WriteCookies(it.Cookie, it.Url) : null;
            try
            {
                string title = "", file = null;
                var err = new List<string>();
                var beat = new Beat { Tool = Proc.Nice(exe) };
                long lastSave = 0; VideoProgress cur = null;
                Proc.Result res = null;
                Log.Write("video: started " + it.Id + " from " + Downloads.HostOf(it.Url));   // never the link's query, cookies or the arguments

                void Take(string line)
                {
                    if (line.StartsWith("[title]", StringComparison.Ordinal)) { title = line.Substring(7).Trim(); return; }
                    if (line.StartsWith("[file]", StringComparison.Ordinal)) { file = line.Substring(6).Trim(); return; }
                    var p = VideoGrab.ParseProgress(line);
                    if (p == null) return;
                    cur = p;
                    long now = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;   // (TickCount goes negative after 25 days up)
                    if (now - Interlocked.Read(ref lastSave) < 1000) return;
                    Interlocked.Exchange(ref lastSave, now);
                    Save(it.Id, p, title);
                }

                var end = Guard.Run(beat, cts, ct =>
                {
                    void Go(bool extras) => res = Proc.Run(exe, VideoGrab.Join(VideoGrab.BuildArgs(it, Path.GetDirectoryName(ffmpeg), tmp, ck, extras)), ct, l => { lock (err) { err.Add(l); if (err.Count > 14) err.RemoveAt(0); } }, 8 * 3600 * 1000, tmp, Take, -1, tmp);
                    Go(true);
                    // the video is here and only its cover or title couldn't be put in: once more without them (nothing is downloaded twice)
                    if (res != null && res.Exit != 0 && !ct.IsCancellationRequested && OnlyExtras(string.Join("\n", err) + "\n" + res.Err + "\n" + res.Out) && Newest(tmp) != null)
                    {
                        Log.Write("video: no cover this time, saved without it");
                        lock (err) err.Clear();
                        Go(false);
                    }
                }, null, () => !StillActive(it.Id));

                if (end.Stalled) { Fail(it.Id, end.StalledText); return; }
                var rows = DlStore.LoadOrNull();
                var now0 = rows == null ? it : rows.FirstOrDefault(i => i.Id == it.Id);   // the list can't be read: nothing is thrown away
                if (end.Cancelled || end.Abandoned)
                {
                    if (now0 == null) try { Directory.Delete(tmp, true); } catch (Exception hid) { Log.Hidden(hid); }   // cancelled: nothing is kept
                    return;                                                                // paused (or Refill closing): the half-done files stay for Resume
                }
                if (now0 == null) { try { Directory.Delete(tmp, true); } catch (Exception hid) { Log.Hidden(hid); } return; }
                if (end.Error != null) { Fail(it.Id, end.Error is ConvertError ce ? ce.Message : "Something went wrong getting the video. Pick Retry to try again."); return; }

                // a fake or very quick run reports through its output instead of live lines
                if (res != null)
                    foreach (var line in (res.Out ?? "").Split('\n').Select(x => x.TrimEnd('\r')))
                    {
                        if (line.StartsWith("[title]", StringComparison.Ordinal) && title.Length == 0) title = line.Substring(7).Trim();
                        else if (line.StartsWith("[file]", StringComparison.Ordinal)) file = line.Substring(6).Trim();
                    }
                if (res == null || res.Exit != 0)
                {
                    string tail = string.Join("\n", err) + "\n" + (res?.Err ?? "") + "\n" + (res?.Out ?? "");
                    string host = Downloads.HostOf(it.Url);
                    string why = VideoGrab.Explain(tail, host, false);
                    if (why.EndsWith(Downloads.ThenRetry, StringComparison.Ordinal) && DlStore.Update<bool>(l => { var x = l.FirstOrDefault(i => i.Id == it.Id); bool later = x != null && x.State == "active" && Downloads.VideoLater(x); return (later, later); })) { Log.Write("yt-dlp couldn't reach the site, trying again later"); return; }
                    Fail(it.Id, why, why.StartsWith("Needs the Media") ? "media" : "");
                    return;
                }
                string made = MadeIn(tmp, file);
                if (made == null) { Fail(it.Id, "yt-dlp finished but no file came out. The page may not have a video."); return; }
                Finish(st, it, made, title);
            }
            finally { VideoGrab.DeleteQuiet(ck); }
        }

        internal static bool OnlyExtras(string said) => said.IndexOf("Postprocessing", StringComparison.OrdinalIgnoreCase) >= 0 || said.IndexOf("thumbnail", StringComparison.OrdinalIgnoreCase) >= 0 && said.IndexOf("ERROR", StringComparison.Ordinal) >= 0;

        static readonly string[] Covers = { ".jpg", ".jpeg", ".png", ".webp", ".image", ".part", ".ytdl", ".txt" };
        // the newest finished media file in the item's folder (not a half-done .part)
        static string Newest(string dir)
        {
            try
            {
                return new DirectoryInfo(dir).EnumerateFiles().Where(f => !Covers.Contains(f.Extension.ToLowerInvariant()) && f.Name.IndexOf(".temp.", StringComparison.OrdinalIgnoreCase) < 0 && f.Length > 0).OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).FirstOrDefault();
            }
            catch { return null; }
        }

        static void Save(string id, VideoProgress p, string title)
        {
            DlStore.Update(l =>
            {
                var it = l.FirstOrDefault(x => x.Id == id);
                if (it == null || it.State != "active") return false;
                it.Have = p.Have; if (p.Total > 0) it.Size = p.Total;
                it.Speed = p.Speed; it.Eta = p.Eta;
                if (it.Name.Length == 0 && title.Length > 0) it.Name = VideoGrab.SafeName(title);
                it.Lease = Me + "|" + DateTime.UtcNow.AddMinutes(2).Ticks.ToString(CultureInfo.InvariantCulture);
                return true;
            });
        }

        // a video's name is its title, dots and all ("iOS 18.2 is here"): only a media ending comes off
        static readonly string[] MediaExt = { ".mp4", ".mkv", ".webm", ".mov", ".avi", ".flv", ".mp3", ".m4a", ".opus", ".ogg", ".wav", ".flac", ".aac" };
        internal static string Stem(string name, string madeExt)
        {
            name = name ?? "";
            string e = Path.GetExtension(name);
            return e.Length > 0 && (string.Equals(e, madeExt, StringComparison.OrdinalIgnoreCase) || MediaExt.Contains(e.ToLowerInvariant())) ? name.Substring(0, name.Length - e.Length) : name;
        }

        // what came out: the file it named, when that is in its own folder, else the newest one there
        internal static string MadeIn(string tmp, string named)
        {
            try { if (!string.IsNullOrEmpty(named) && File.Exists(named) && Paths.Under(named, tmp)) return named; }
            catch (Exception hid) { Log.Hidden(hid); }   // not a path at all
            return Newest(tmp);
        }

        // the finished file leaves its own folder for the downloads folder, under the post's title, never over another file
        static void Finish(Settings st, DlItem it, string made, string title)
        {
            string dir = it.Dir.Length > 0 ? it.Dir : st.DownloadDir;
            Directory.CreateDirectory(dir);
            string ext = Path.GetExtension(made);
            string cur = DlStore.Load().FirstOrDefault(x => x.Id == it.Id)?.Name ?? it.Name;
            string stem = Downloads.CleanName(Stem(cur, ext));
            if (stem.Length == 0) stem = VideoGrab.SafeName(title);
            if (stem.Length == 0) stem = VideoGrab.SafeName(Path.GetFileNameWithoutExtension(made));
            if (stem.Length == 0) stem = "Video";
            string dst = Mover.FreeName(dir, stem + ext);
            Downloads.MarkFromWeb(made, it.Link.Length > 0 && Downloads.IsWebLink(it.Link) ? it.Link : it.Url, it.Referer);   // before it can be seen in Downloads
            Mover.MoveExact(made, dst);
            DlItem fin = null;
            DlStore.Update(l =>
            {
                var x = l.FirstOrDefault(y => y.Id == it.Id);
                if (x == null) return false;
                long len = new FileInfo(dst).Length;
                x.State = "done"; x.Path = dst; x.Name = Path.GetFileName(dst); x.Dir = dir; x.Size = x.Have = len; x.Finished = DateTime.UtcNow;
                x.Speed = 0; x.Eta = -1; x.Lease = ""; x.Error = ""; x.Need = ""; x.Cookie = "";
                fin = x.Copy();
                return true;
            });
            if (fin == null) { try { File.Delete(dst); } catch (Exception hid) { Log.Hidden(hid); } return; }   // cancelled while it was moved
            Downloads.Landed(fin);
            if (fin.NoSort) DlKeep.Add(fin.Path);
            try { Directory.Delete(TempFor(it.Id), true); } catch (Exception hid) { Log.Hidden(hid); }
            if (fin.ConvertTo.Length > 0) ConvertHook.Queue(fin);
            Log.Write("video: saved " + Path.GetFileName(fin.Path));
        }
    }
}
