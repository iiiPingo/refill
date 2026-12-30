using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // osu! jobs in Refill's download list (Kind "osu"), run by the watcher: a copied map or skin link (downloaded, checked,
    // handed to osu!) or a replay render ("render:<path to .osr>"). Two downloads and one render at a time. A render waits
    // while a game is full screen (it takes the graphics card), unless he says to render it anyway.
    static class OsuQueue
    {
        const string RenderPrefix = "render:";
        static readonly object gate = new object();
        static readonly Dictionary<string, CancellationTokenSource> running = new Dictionary<string, CancellationTokenSource>();
        static readonly HashSet<string> renders = new HashSet<string>();
        static string Me => System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);

        public static bool IsRender(DlItem it) => it.Url.StartsWith(RenderPrefix, StringComparison.Ordinal);
        public static string ReplayOf(DlItem it) => it.Url.Substring(RenderPrefix.Length);

        public const string WaitingForGame = "Waiting for your game";
        // both kept in DlItem.Job (words with spaces between), which osu! rows don't otherwise use
        const string Anyway = "anyway", OpenAfter = "open", InQueue = "queued";
        static bool Wants(DlItem x, string word) => (" " + x.Job + " ").Contains(" " + word + " ");
        static void Want(DlItem x, string word) { if (!Wants(x, word)) x.Job = (x.Job + " " + word).Trim(); }
        public static Action<string> OpenVideo = path => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); } };
        public static Func<bool> FullScreen = Native.SomethingFullScreen;
        public static bool Held(DlItem it) => it.State == "waiting" && IsRender(it) && it.Note == WaitingForGame;

        // "Render anyway" on a held row
        public static void RenderAnyway(string id) => DlStore.Update(l =>
        {
            var x = l.FirstOrDefault(y => y.Id == id);
            if (x == null || !IsRender(x) || x.State != "waiting") return false;
            Want(x, Anyway); x.Note = "";
            return true;
        });

        // A map in the queue waits there until he ticks it and presses Download selected, unless downloading by itself is on
        public const string AutoKey = "osuauto";
        public static bool Waits(DlItem it) => it.Kind == "osu" && it.State == "paused" && Wants(it, InQueue);
        internal static void Unqueue(DlItem it) => it.Job = (" " + it.Job + " ").Replace(" " + InQueue + " ", " ").Trim();

        // these (all of them when null) start downloading
        public static int Download(ICollection<string> ids)
        {
            int n = 0;
            DlStore.Update(l =>
            {
                n = 0;
                foreach (var x in l.Where(x => Waits(x) && (ids == null || ids.Contains(x.Id)))) { x.State = "waiting"; x.Error = ""; x.Note = ""; Unqueue(x); n++; }
                return n > 0;
            });
            return n;
        }

        static readonly object haveGate = new object();   // two downloads can finish together
        static string HaveFile => Path.Combine(Paths.DataDir, "osu-have.txt");
        static string Key(OsuLink l) => l.Kind == OsuKind.Map ? (l.SetId > 0 ? "s" + l.SetId : "b" + l.BeatmapId) : l.DirectUrl ?? l.Url;

        // fetched before by Refill, or a map sitting in stable's Songs folder (lazer's library can't be read)
        public static bool Have(OsuLink l, OsuSettings st)
        {
            try
            {
                if (File.Exists(HaveFile) && File.ReadAllLines(HaveFile).Contains(Key(l))) return true;
                if (l.Kind != OsuKind.Map || l.SetId <= 0) return false;
                string songs = OsuPaths.StableSongsDir(OsuPaths.DetectStableRoot(st.OsuStableDir));
                return songs != null && Directory.Exists(songs) && Directory.EnumerateDirectories(songs, l.SetId + " *").Any();
            }
            catch (Exception ex) { Log.Hidden(ex); return false; }
        }

        static DlItem Add(Settings st, string url, string name, string look = "", bool wait = false)
        {
            return DlStore.Update<DlItem>(l =>
            {
                var dup = l.FirstOrDefault(x => x.Kind == "osu" && x.Unfinished && x.Url == url);
                if (dup != null) return (false, null);
                var it = new DlItem { Id = DlItem.NewId(), Kind = "osu", State = wait ? "paused" : "waiting", Job = wait ? InQueue : "", Url = url, Name = name, Dir = st.DownloadDir, Source = "osu!", Added = DateTime.UtcNow, NoSort = true, Look = look };
                l.Add(it);
                return (true, it.Copy());
            });
        }

        // null when that link is already in the list
        // what a queued line is downloaded as
        internal static OsuLink LinkOf(DlItem it) => OsuLink.Parse(it.Url, asSkin: true);   // skins are queued by their link alone

        // now: he asked for this one to be downloaded, whatever the switch says
        public static DlItem AddLink(Settings st, OsuLink l, bool now = false) =>
            Add(st, l.Url, l.Kind == OsuKind.Map ? "Beatmap " + (l.SetId > 0 ? l.SetId : l.BeatmapId) : "Skin",
                wait: !now && l.Kind == OsuKind.Map && !OsuSettings.Load().Flag(AutoKey, false));

        // open: play the video as soon as it is made ("Render and open")
        public static DlItem AddRender(Settings st, string replay, bool open = false)
        {
            string look = OsuSettings.Load(st.DownloadDir).Pack();   // as it is at the press, not when its turn comes
            var added = Add(st, RenderPrefix + replay, Path.GetFileNameWithoutExtension(replay), look);
            DlStore.Update(l =>
            {
                var x = l.FirstOrDefault(y => y.Kind == "osu" && y.Unfinished && y.Url == RenderPrefix + replay);
                if (x == null) return false;
                bool changed = false;
                if (x.State != "active" && x.Look != look) { x.Look = look; changed = true; }   // asked again while it waits
                if (open && !Wants(x, OpenAfter)) { Want(x, OpenAfter); changed = true; }
                return changed;
            });
            return added;
        }

        static bool LeaseGone(DlItem x, DateTime now)
        {
            var p = x.Lease.Split('|');
            return p.Length < 2 || !long.TryParse(p[1], out long t) || new DateTime(t, DateTimeKind.Utc) < now;
        }

        static string Lease => Me + "|" + DateTime.UtcNow.AddMinutes(2).Ticks.ToString(CultureInfo.InvariantCulture);

        public static void Pump(Settings st)
        {
            var now = DateTime.UtcNow;
            List<DlItem> take;
            lock (gate)
            {
                int free = 2 - (running.Count - renders.Count);
                bool canRender = renders.Count == 0 && !OsuHost.DanserBusy();
                bool game = FullScreen();
                take = DlStore.Update<List<DlItem>>(l =>
                {
                    var t = new List<DlItem>();
                    bool marked = false;   // a render held back (or let go) changes its line, with nothing taken
                    foreach (var x in l.Where(x => x.Kind == "osu" && !running.ContainsKey(x.Id) && (x.State == "waiting" || (x.State == "active" && LeaseGone(x, now)))).OrderBy(x => x.Added))
                    {
                        if (IsRender(x))
                        {
                            if (game && !Wants(x, Anyway))
                            {
                                if (x.Note != WaitingForGame || x.State != "waiting") { x.State = "waiting"; x.Note = WaitingForGame; x.Lease = ""; x.JobPct = -1; marked = true; }
                                continue;
                            }
                            if (x.Note == WaitingForGame) { x.Note = ""; marked = true; }
                            if (!canRender) continue;
                            canRender = false;
                        }
                        else { if (free <= 0) continue; free--; }
                        x.State = "active"; x.Error = ""; x.Need = ""; x.Note = ""; x.Lease = Lease; x.JobPct = -1;
                        t.Add(x);
                    }
                    return (marked || t.Count > 0, t.Select(x => x.Copy()).ToList());
                });
                foreach (var x in take) { running[x.Id] = new CancellationTokenSource(); if (IsRender(x)) renders.Add(x.Id); }
            }
            foreach (var item in take)
            {
                CancellationTokenSource cts; lock (gate) cts = running[item.Id];
                Task.Run(async () =>
                {
                    try { await RunOne(st, item, cts).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }   // cancelled or paused: the row already says so
                    catch (Exception ex)
                    {
                        Log.Crash(ex);
                        Finish(item.Id, x => { x.State = "error"; x.Error = ex.Message; x.Need = ex.Message == OsuHost.NeedMedia ? "media" : ""; });
                        if (IsRender(item)) OsuKept.Failed(ReplayOf(item), ex.Message);
                    }
                    finally { lock (gate) { running.Remove(item.Id); renders.Remove(item.Id); } }
                });
            }
        }

        public static void Stop(string id)
        {
            lock (gate) if (running.TryGetValue(id, out var c)) try { c.Cancel(); } catch (Exception ex) { Log.Hidden(ex); }
        }
        public static void StopAll() { lock (gate) foreach (var c in running.Values) try { c.Cancel(); } catch (Exception ex) { Log.Hidden(ex); } }

        static void Finish(string id, Action<DlItem> change) =>
            DlStore.Update(l =>
            {
                var it = l.FirstOrDefault(x => x.Id == id);
                if (it == null || it.State != "active") return false;
                it.Lease = ""; it.JobPct = -1;
                change(it);
                return true;
            });

        static async Task RunOne(Settings st, DlItem it, CancellationTokenSource cts)
        {
            var osu = OsuSettings.Load(st.DownloadDir);
            if (it.Look.Length > 0) osu.Wear(it.Look);
            long saved = 0; int pct = -1; string note = "";
            void Progress(string text, double p)
            {
                note = text; pct = p >= 0 ? (int)(p * 100) : -1;
                long t = Environment.TickCount;
                if (Math.Abs(t - Interlocked.Read(ref saved)) < 700) return;
                Interlocked.Exchange(ref saved, t);
                Save();
            }
            void Save() => DlStore.Update(l =>
            {
                var x = l.FirstOrDefault(y => y.Id == it.Id);
                if (x == null || x.State != "active") return false;
                x.Note = note; x.JobPct = pct; x.Lease = Lease;
                return true;
            });
            // a row that was cancelled or paused (from the window: another process) stops its run
            using (var watch = new Timer(_ =>
            {
                var rows = DlStore.LoadOrNull();
                if (rows == null) return;   // couldn't look: not cancelled
                var x = rows.FirstOrDefault(y => y.Id == it.Id);
                if (x == null || x.State != "active") try { cts.Cancel(); } catch (ObjectDisposedException) { }
                else Save();
            }, null, 1000, 1000))
            {
                if (IsRender(it))
                {
                    if (!OsuReplay.TryParse(ReplayOf(it), out var replay, out string bad)) throw new Exception(bad);
                    if (!replay.IsStandard) throw new Exception("Only osu!standard replays can be rendered.");
                    string made = await OsuEngine.RenderAsync(replay, osu, Progress, cts).ConfigureAwait(false);
                    OsuKept.Rendered(ReplayOf(it), made);
                    var asked = DlStore.Load().FirstOrDefault(y => y.Id == it.Id);   // "and open" may have been asked after it started
                    if (asked != null && Wants(asked, OpenAfter)) OpenVideo(made);
                    Finish(it.Id, x => { x.State = "done"; x.Path = made; x.Name = Path.GetFileName(made); x.Dir = Path.GetDirectoryName(made); x.Size = x.Have = new FileInfo(made).Length; x.Finished = DateTime.UtcNow; x.Note = "Rendered"; });
                    return;
                }
                var link = LinkOf(it);
                string key = Key(link);
                var res = await OsuGet.RunAsync(link, osu.GetOptions(), Progress,
                    title => Finish(it.Id, x => { x.State = "active"; x.Name = title; x.Lease = Lease; }), cts.Token).ConfigureAwait(false);
                try { lock (haveGate) File.AppendAllText(HaveFile, key + "\r\n"); } catch (Exception ex) { Log.Hidden(ex); }
                Finish(it.Id, x => { x.State = "done"; x.Path = res.FilePath ?? ""; x.Note = res.Note ?? "Done"; x.Finished = DateTime.UtcNow; });
            }
        }
    }
}
