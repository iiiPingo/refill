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
        }
        finally { Paths.DataDir = was; }
    }
}
