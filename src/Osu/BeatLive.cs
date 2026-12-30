// Ported from Pour (the same author's video app).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Refill
{
    // Follows the map selected in osu! stable, for the Practice tab. It works the way osu!beatsnap does
    // (MIT, (c) 2026 ISdook, https://github.com/ISdook/osu-beatsnap): the game's memory is read for the screen and the
    // selected map's folder and .osu name, and the file is found in the Songs folder.
    // osu!lazer can't be read that way: a map exported from it is dropped onto the tab instead.

    enum BsClient { None, Stable }
    enum BsLink { Waiting, Stable, Lazer, StableError }

    // which osu! processes run: stable and lazer are both called "osu!"; lazer has osu.Game.dll next to its exe
    sealed class BsProcess { public int Id; public bool Lazer; public string Path; public DateTime Started; }

    static class BsClients
    {
        static readonly Dictionary<int, BsProcess> Cache = new Dictionary<int, BsProcess>();

        public static bool LooksLikeLazer(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return false;
            if (exe.IndexOf("osulazer", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            try { string dir = Path.GetDirectoryName(exe); return dir != null && File.Exists(Path.Combine(dir, "osu.Game.dll")); }
            catch { return false; }
        }

        public static List<BsProcess> Scan()
        {
            var result = new List<BsProcess>();
            Process[] all;
            try { all = Process.GetProcessesByName("osu!"); } catch { return result; }
            lock (Cache)
            {
                try
                {
                    var alive = new HashSet<int>();
                    foreach (var p in all)
                    {
                        int id;
                        try { id = p.Id; } catch { continue; }
                        alive.Add(id);
                        if (!Cache.TryGetValue(id, out var info))
                        {
                            string path = null;
                            try { path = p.MainModule?.FileName; }
                            catch (Win32Exception) { }          // access denied: treated as stable, without a path
                            catch (InvalidOperationException) { continue; }
                            DateTime started = DateTime.MinValue;
                            try { started = p.StartTime.ToUniversalTime(); } catch (Exception hid) { Log.Hidden(hid); }
                            info = new BsProcess { Id = id, Path = path, Lazer = LooksLikeLazer(path), Started = started };
                            Cache[id] = info;
                        }
                        result.Add(info);
                    }
                    foreach (int stale in Cache.Keys.Where(k => !alive.Contains(k)).ToList()) Cache.Remove(stale);
                }
                finally { foreach (var p in all) p.Dispose(); }
            }
            return result;
        }
    }

    sealed class BsStableSample { public bool OnMapSelect; public string Folder, File; }

    // OsuMemoryDataProvider's StructuredOsuMemoryReader, used by name: Refill is built without the library
    sealed class BsStableReader : IDisposable
    {
        // its OsuMemoryStatus numbers for song select, a multiplayer room and multiplayer song select
        static readonly int[] MapSelect = { 5, 12, 13 };

        object reader;

        public BsStableReader() : this(BsAddon.LoadReader().GetType("OsuMemoryDataProvider.StructuredOsuMemoryReader", true)) { }

        public BsStableReader(Type type)
        {
            var make = type.GetConstructors().OrderBy(c => c.GetParameters().Length).First();
            reader = make.Invoke(make.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray());
        }

        static object Get(object of, string name) => of.GetType().GetProperty(name).GetValue(of);

        bool TryRead(object into) => (bool)reader.GetType().GetMethods().First(m => m.Name == "TryRead" && m.IsGenericMethodDefinition)
            .MakeGenericMethod(into.GetType()).Invoke(reader, new[] { into });

        // null when it can't be read (not ready yet, process gone, access denied)
        public BsStableSample Read()
        {
            if (reader == null || !(bool)Get(reader, "CanRead")) return null;
            var addresses = Get(reader, "OsuMemoryAddresses");
            var general = Get(addresses, "GeneralData");
            if (!TryRead(general)) return null;
            if (!MapSelect.Contains(Convert.ToInt32(Get(general, "OsuStatus")))) return new BsStableSample();
            var map = Get(addresses, "Beatmap");
            if (!TryRead(map)) return new BsStableSample { OnMapSelect = true };
            return new BsStableSample { OnMapSelect = true, Folder = Get(map, "FolderName") as string, File = Get(map, "OsuFileName") as string };
        }

        public void Dispose()
        {
            try { (reader as IDisposable)?.Dispose(); }
            catch (Exception hid) { Log.Hidden(hid); }       // the finder disposes a task that isn't finished
            reader = null;
        }
    }

    // looks for osu! on a background thread and reports the map selected in song select.
    // It exists only while the Practice tab is on screen
    sealed class BsWatcher : IDisposable
    {
        static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(300), Grace = TimeSpan.FromSeconds(5), ScanEvery = TimeSpan.FromSeconds(1);

        readonly Func<string, string> songsOf;      // osu! stable's exe -> its Songs folder
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        Thread thread;
        BsStableReader stable;
        DateTime nextScan = DateTime.MinValue;
        List<BsProcess> procs = new List<BsProcess>();
        string lastStable;
        bool stableFailed;
        volatile bool paused;
        BsLink link = BsLink.Waiting;

        // path of the newly selected .osu (it exists); raised on the watcher's thread
        public event Action<string> Selected;
        public event Action LinkChanged;

        public BsWatcher(Func<string, string> songsOf) { this.songsOf = songsOf; }

        public BsLink Link => link;

        // while a map is being made selections are not reported; the next one after is
        public bool Paused { get => paused; set { paused = value; if (!value) lastStable = null; } }

        public void Start()
        {
            if (thread != null) return;
            thread = new Thread(Run) { IsBackground = true, Name = "BeatSnap watcher" };
            thread.Start();
        }

        void Run()
        {
            var ct = cts.Token;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    try { Tick(DateTime.UtcNow); }
                    catch (Exception ex) { LogOnce(ex); }
                    ct.WaitHandle.WaitOne(Poll);
                }
            }
            finally { StopStable(); }       // the reader is only ever touched on this thread
        }

        // the same failure 3 times a second is logged once
        readonly HashSet<string> logged = new HashSet<string>();
        void LogOnce(Exception ex)
        {
            string key = ex.GetType().FullName + ": " + ex.Message;
            lock (logged) { if (logged.Count > 200 || !logged.Add(key)) return; }
            Log.Crash(ex);
        }

        // reads that fail in a row before stable is called unreadable (run as administrator, a new osu! version)
        public const int UnreadableAfter = 20;
        int stableMisses;

        // counts a read: true = something came back. Returns whether stable is now considered unreadable
        public static bool Unreadable(ref int misses, bool gotSomething)
        {
            misses = gotSomething ? 0 : Math.Min(misses + 1, UnreadableAfter);
            return misses >= UnreadableAfter;
        }

        bool firstLink = true;

        void SetLink(BsLink l)
        {
            if (link == l && !firstLink) return;      // the first answer is always reported
            firstLink = false;
            link = l;
            if (!cts.IsCancellationRequested) LinkChanged?.Invoke();
        }

        void Tick(DateTime now)
        {
            if (now >= nextScan) { nextScan = now + ScanEvery; procs = BsClients.Scan(); }
            var st = procs.FirstOrDefault(p => !p.Lazer);
            if (st != null) TickStable(now, st); else StopStable();
            SetLink(st != null ? (stableFailed ? BsLink.StableError : BsLink.Stable)
                : procs.Any(p => p.Lazer) ? BsLink.Lazer : BsLink.Waiting);
        }

        void StopStable()
        {
            if (stable != null) { stable.Dispose(); stable = null; }
            lastStable = null;
            stableFailed = false;
            stableMisses = 0;
        }

        void TickStable(DateTime now, BsProcess p)
        {
            if (now - p.Started < Grace) return;      // right after it starts, osu!'s memory isn't reliable yet
            if (stable == null)
            {
                try { stable = new BsStableReader(); stableFailed = false; stableMisses = 0; }
                catch (Exception ex) { LogOnce(ex); stableFailed = true; return; }
            }
            BsStableSample s;
            try { s = stable.Read(); }
            catch (Exception ex) { LogOnce(ex); s = null; }
            // nothing readable for a while: say so instead of a green "following"
            stableFailed = Unreadable(ref stableMisses, s != null);
            if (s == null || !s.OnMapSelect || paused || cts.IsCancellationRequested) return;
            if (string.IsNullOrWhiteSpace(s.Folder) || string.IsNullOrWhiteSpace(s.File)) return;
            string folder = s.Folder.TrimEnd(), file = s.File;
            if (folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return;
            string key = folder + "\u0001" + file;      // folder AND file: two sets can have a difficulty with the same name
            if (key == lastStable) return;
            string songs = songsOf(p.Path);
            if (string.IsNullOrEmpty(songs)) return;
            string path = InSongs(songs, folder, file);
            if (path == null || !File.Exists(path)) return;
            lastStable = key;
            Selected?.Invoke(path);
        }

        // the map's file, or null when what was read points outside the Songs folder
        internal static string InSongs(string songs, string folder, string file)
        {
            try { string p = Path.Combine(songs, folder, file); return Paths.Under(p, songs) ? p : null; }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return null; }
        }

        public void Dispose()
        {
            cts.Cancel();
            try { thread?.Join(2000); } catch (Exception hid) { Log.Hidden(hid); }
        }
    }
}
