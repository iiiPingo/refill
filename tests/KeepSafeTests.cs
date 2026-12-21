using System;
using System.IO;
using System.Linq;
using System.Threading;
using Refill;

// Settings and the downloads list survive a damaged or emptied file, and two writers never lose each other's change.
static partial class Test
{
    static void KeepSafeTests()
    {
        string was = Paths.DataDir, dir = Path.Combine(root, "keep-safe");
        Directory.CreateDirectory(dir);
        Paths.DataDir = dir;
        try
        {
            string file = Paths.SettingsFile, bak = file + ".bak";
            Notices.Take();

            Check(Settings.Load().Rules.Count == 0 && !File.Exists(file), "keep safe: no settings file is a fresh start, and reading it writes nothing");
            var st = new Settings { FilesRoot = dir, Zoom = 125 };
            st.Save();
            st.Zoom = 150; st.Save();
            Check(File.Exists(bak) && Settings.Load(bak).Zoom == 125 && Settings.Load().Zoom == 150, "keep safe: a save keeps the settings it replaced as settings.ini.bak");

            foreach (var (name, junk) in new[] { ("emptied", ""), ("filled with zeros", new string('\0', 200)), ("overwritten with junk", "not settings at all") })
            {
                st.Zoom = 110; st.Save(); st.Save();
                File.WriteAllText(file, junk);
                var back = Settings.Load();
                var note = Notices.Take();
                Check(back.Zoom == 110 && back.FilesRoot == dir && Settings.Load().Zoom == 110, "keep safe: a settings file " + name + " is restored from the copy", "zoom " + back.Zoom);
                Check(note.Count == 1 && note[0].title.Contains("settings"), "keep safe: and it says so once (" + name + ")", note.Count + " notices");
            }

            st.Save(); File.WriteAllText(file, ""); st.Zoom = 90; st.Save();
            Check(Settings.Load(bak).Zoom == 110, "keep safe: a save over a damaged file keeps the good copy", "bak zoom " + Settings.Load(bak).Zoom);

            File.Delete(file); File.WriteAllText(file + ".tmp", "half");
            Check(Settings.Load().FilesRoot == dir, "keep safe: a save that broke half way (no file, a .tmp left) is restored");
            File.Delete(file + ".tmp"); File.Delete(file);
            Check(Settings.Load().FilesRoot == "", "keep safe: a deleted settings file is still a fresh start");
            Notices.Take();

            File.Delete(bak); File.WriteAllText(file, "");
            var fresh = Settings.Load(); Settings.Load();
            Check(fresh.FilesRoot == "" && Notices.Take().Count == 1 && File.Exists(file) == false, "keep safe: damaged with no copy starts fresh and says so once");

            // two writers at once: every change is kept
            new Settings { FilesRoot = dir }.Save();
            Exception broke = null;
            var writers = Enumerable.Range(0, 4).Select(n => new Thread(() =>
            {
                try { for (int i = 0; i < 10; i++) { string site = "w" + n + "-" + i + ".com"; Settings.Change(x => { x.DlSkipSites.Add(site); return true; }); } }
                catch (Exception ex) { broke = ex; }
            })).ToList();
            writers.ForEach(t => t.Start()); writers.ForEach(t => t.Join());
            int kept = Settings.Load().DlSkipSites.Count;
            Check(broke == null && kept == 40, "keep safe: 40 changes from 4 writers are all there", kept + (broke != null ? " " + broke.Message : ""));

            // the downloads list
            string list = DlStore.FilePath;
            Action<string> add = id => DlStore.Update(l => { l.Add(new DlItem { Id = id, Url = "http://x/" + id, State = "paused" }); return true; });
            add("one"); add("two");
            Check(File.Exists(list + ".bak"), "keep safe: the downloads list keeps a copy too");
            foreach (var (name, junk) in new[] { ("emptied", ""), ("filled with zeros", new string('\0', 200)) })
            {
                File.WriteAllText(list, junk);
                var got = DlStore.Load();
                var note = Notices.Take();
                Check(got.Any(x => x.Id == "one") && DlStore.Load().Count == got.Count, "keep safe: a downloads list " + name + " is restored", got.Count + " items");
                Check(note.Count == 1 && note[0].title.Contains("downloads"), "keep safe: and it says so (" + name + ")", note.Count + " notices");
                add("two-" + name.Length);
            }

            int before = DlStore.Load().Count;
            File.AppendAllText(list, "{\"id\":\n\u0001garbage\n");
            var part = DlStore.Load();
            Check(part.Count == before && File.Exists(list + ".damaged"), "keep safe: damaged lines are left out, the rest stay, the file is kept as .damaged", part.Count + " of " + before);

            DlStore.Update(l => { l.Clear(); return true; });
            Check(DlStore.Load().Count == 0 && Notices.Take().Count == 0, "keep safe: a list emptied on purpose stays empty");

            HistoryTrim(dir);
            HiddenErrors();
        }
        finally { Paths.DataDir = was; }
    }

    // history.log stops growing: the newest moves stay, the older ones go to history-old.log
    static void HistoryTrim(string dir)
    {
        string log = Path.Combine(dir, "trim", "history.log"), old = Path.Combine(dir, "trim", "history-old.log");
        Directory.CreateDirectory(Path.GetDirectoryName(log));
        var h = new History(log) { KeepMoves = 10 };
        var other = new History(log);   // the window, reading the same file
        string back = Path.Combine(dir, "trim", "put-back.txt");
        File.WriteAllText(back, "x");
        Func<string, MoveRecord> move = n => { var m = h.Plan("b", Kind.Documents, Path.Combine(dir, n), Path.Combine(dir, "to", n), 1, "why", "site.com"); h.Done(m.Id); return h.Get(m.Id); };
        var undone = h.Plan("", Kind.Documents, back, Path.Combine(dir, "to", "put-back.txt"), 1, "why", null);
        h.Done(undone.Id); h.PlanUndo(undone.Id, back); h.Undone(undone.Id, back);
        var stuck = h.Plan("", Kind.Videos, Path.Combine(dir, "stuck"), Path.Combine(dir, "to", "stuck"), 1, "why", null);
        for (int i = 0; i < 10; i++) move("f" + i);
        Check(h.Trim() == 0 && !File.Exists(old), "history: a short one is left alone");
        for (int i = 10; i < 40; i++) move("f" + i);
        int seen = other.All.Count;
        long before = new FileInfo(log).Length;
        int gone = h.Trim();
        var all = h.All;
        Check(gone == 30 && all.Count == 12 && new FileInfo(log).Length < before / 2, "history: past the limit the older moves leave the file", gone + " gone, " + all.Count + " kept");
        Check(all.Last().From.EndsWith("f39") && all.Last().State == MoveState.Done && all.Last().Site == "site.com" && all.Last().Batch == "b", "history: the newest are kept as they were");
        Check(h.Get(undone.Id)?.State == MoveState.Undone && h.Get(undone.Id).RestoredTo == back && h.Get(stuck.Id)?.State == MoveState.Planned,
            "history: an undone file still in place and an unfinished move are kept whatever their age");
        Check(seen == 42 && other.All.Count == 12 && other.All.Last().Id == all.Last().Id, "history: another reader sees the trimmed file", seen + " then " + other.All.Count);
        var archive = new History(old);
        Check(archive.All.Count == 30 && archive.All.All(m => m.State == MoveState.Done), "history: what left is in history-old.log", archive.All.Count.ToString());
        var more = move("after");
        Check(other.All.Last().Id == more.Id && other.All.Count == 13, "history: new moves are read after a trim");
    }

    // an error the code carries on from is written down, once for each place
    static void HiddenErrors()
    {
        Func<string[]> lines = () => File.Exists(Log.ErrorLog) ? File.ReadAllLines(Log.ErrorLog) : new string[0];
        File.Delete(Log.ErrorLog);
        for (int i = 0; i < 50; i++)
            try { throw new IOException("can't reach https://example.com/get?token=secret123 now"); }
            catch (Exception ex) { Log.Hidden(ex); }
        var got = lines();
        Check(got.Length == 1 && got[0].Contains("KeepSafeTests.cs:") && got[0].Contains("IOException") && !got[0].Contains("secret123") && got[0].Contains("example.com/get?..."),
            "errors: a hidden error is noted once, with its place, without a link's ?part", got.Length + " lines: " + got.FirstOrDefault());
        try { throw new InvalidOperationException("another"); }
        catch (Exception ex) { Log.Hidden(ex); }
        Check(lines().Length == 2, "errors: a different one gets its own line", lines().Length.ToString());
    }
}
