using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// Remove Refill, all on made-up things: a pretend registry, a pretend Claude folder, made-up folders
static partial class Test
{
    const string RunValue = @"Software\Microsoft\Windows\CurrentVersion\Run|Refill";
    const string ConvertCommand = @"Software\Classes\*\shell\RefillConvert\command|";

    static void Remove330()
    {
        string was = Paths.DataDir;
        var fake = DefaultApp.FakeForTest; string local = ClaudeLink.LocalForTest, roaming = ClaudeLink.RoamingForTest;
        try { RemoveTests(); }
        finally { Paths.DataDir = was; DefaultApp.FakeForTest = fake; ClaudeLink.LocalForTest = local; ClaudeLink.RoamingForTest = roaming; }
    }

    static string Lines() => string.Join("\n", DefaultApp.FakeForTest.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + " = " + k.Value));

    static void RemoveTests()
    {
        string dir = Path.Combine(root, "remove"), data = Path.Combine(dir, "data"), filesDir = Path.Combine(dir, "Files"), dlDir = Path.Combine(dir, "Downloads");
        Paths.DataDir = data; Directory.CreateDirectory(data);
        ClaudeLink.LocalForTest = Path.Combine(dir, "Local"); ClaudeLink.RoamingForTest = Path.Combine(dir, "Roaming");
        string claude = Path.Combine(ClaudeLink.RoamingForTest, "Claude"), config = Path.Combine(claude, ClaudeLink.FileName);
        Directory.CreateDirectory(claude);
        string exe = Put(Path.Combine(dir, "app"), "Refill.exe", "made up"), second = Put(Path.Combine(dir, "app2"), "Refill.exe", "made up");
        string sevenZip = Put(Path.Combine(dir, "7-Zip"), "7zFM.exe", "x"), qbit = Put(Path.Combine(dir, "qBittorrent"), "qbittorrent.exe", "x");
        const string others = "{\n  \"mcpServers\": {\n    \"other\": { \"command\": \"C:\\\\x.exe\" }\n  }\n}\n";

        // what other apps had there first
        Dictionary<string, string> Before() => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { @"Software\Classes\.zip|", "7-Zip.zip" }, { @"Software\Classes\7-Zip.zip\shell\open\command|", "\"" + sevenZip + "\" \"%1\"" },
            { @"Software\Classes\.torrent|", "qBittorrent.File" }, { @"Software\Classes\magnet|", "URL:Magnet link" }, { @"Software\Classes\magnet|URL Protocol", "" },
            { @"Software\Classes\magnet\shell\open\command|", "\"" + qbit + "\" \"%1\"" },
            { @"Software\Microsoft\Windows\CurrentVersion\Run|qBittorrent", "\"" + qbit + "\"" },
        };
        void Install(string of)
        {
            DefaultApp.FakeForTest[RunValue] = "\"" + of + "\" --watch";
            DefaultApp.FakeForTest[ConvertCommand] = "\"" + of + "\" --convert \"%1\"";
            DefaultApp.Apply(ArchiveShell.MenuPlan(true, of));
            DefaultApp.Apply(ArchiveShell.DefaultPlan(of, Path.Combine(data, "archive-2.ico"), DefaultApp.Read));
            DefaultApp.Apply(DefaultApp.MakePlan(of, DefaultApp.Read));
            File.WriteAllText(config, others);
            ClaudeLink.Connect(of);
        }
        var called = new List<string>();
        RemoveRefill.Doors Doors() => new RemoveRefill.Doors
        {
            Exe = exe,
            Startup = () => { called.Add("startup"); DefaultApp.FakeForTest.Remove(RunValue); },
            Explorer = () => { called.Add("explorer"); DefaultApp.FakeForTest.Remove(ConvertCommand); },
            ArchiveMenu = () => { called.Add("archive menu"); return DefaultApp.Apply(ArchiveShell.MenuPlan(false, exe)); },
            Archives = () => { called.Add("archives"); return ArchiveShell.Undo(); },
            Torrents = () => { called.Add("torrents"); return DefaultApp.Undo(); },
            Claude = mine => { called.Add("claude"); return ClaudeLink.Says(ClaudeLink.Disconnect(exe, mine)); },
        };
        var all = new[] { RemoveRefill.Startup, RemoveRefill.Menus, RemoveRefill.Archives, RemoveRefill.Torrents, RemoveRefill.Claude };

        // ---- everything on
        DefaultApp.FakeForTest = Before(); string before = Lines();
        Install(exe);
        var steps = RemoveRefill.Look(Doors());
        Check(steps.Count == 6 && steps.All(x => x.On && x.Other == null) && File.ReadAllText(config) != others, "remove: sees all it added", string.Join(", ", steps.Where(x => !x.On).Select(x => x.Name)));
        var done = RemoveRefill.Run(Doors(), all);
        Check(done.Gone.Count == 6 && done.Failed.Count == 0, "remove: all six come out", string.Join("; ", done.Failed));
        Check(Lines() == before, "remove: the registry is as it was before Refill, line for line", string.Join(" / ", Lines().Split('\n').Except(before.Split('\n'))) + " || gone: " + string.Join(" / ", before.Split('\n').Except(Lines().Split('\n'))));
        Check(File.ReadAllText(config) == others, "remove: Claude's file is as it was", File.ReadAllText(config));

        // ---- pressed twice, and nothing on
        called.Clear();
        done = RemoveRefill.Run(Doors(), all);
        Check(done.Gone.Count == 0 && done.Failed.Count == 0 && called.Count == 0 && Lines() == before, "remove: again, or with nothing on, changes nothing and says no error", string.Join(",", called));

        // ---- another Refill's, and other apps'
        Install(second); string theirs = Lines(), theirConfig = File.ReadAllText(config); called.Clear();
        steps = RemoveRefill.Look(Doors()); done = RemoveRefill.Run(Doors(), all);
        Check(steps.All(x => !x.On && x.Other == second) && called.Count == 0 && Lines() == theirs && File.ReadAllText(config) == theirConfig,
            "remove: what belongs to a second Refill stays byte for byte, and is named", string.Join(", ", steps.Select(x => x.Name + "=" + x.Other)));
        // another app's program under Refill's name in Run: left
        DefaultApp.FakeForTest = Before(); DefaultApp.FakeForTest[RunValue] = "\"" + sevenZip + "\" --watch"; File.WriteAllText(config, "{ \"mcpServers\": { \"refill\": { \"command\": \"node\" } } }");
        theirs = Lines(); theirConfig = File.ReadAllText(config); done = RemoveRefill.Run(Doors(), all);
        Check(called.Count == 0 && Lines() == theirs && File.ReadAllText(config) == theirConfig, "remove: an entry that starts another program is left");
        // a Refill that is gone from the disk: its entries go
        DefaultApp.FakeForTest = Before(); File.Delete(config);
        DefaultApp.FakeForTest[RunValue] = "\"" + Path.Combine(dir, "old", "Refill.exe") + "\" --watch";
        done = RemoveRefill.Run(Doors(), all);
        Check(done.Gone.Count == 1 && Lines() == before, "remove: an entry of a Refill that is no longer there goes", done.Gone.Count.ToString());

        // ---- one step fails, the rest still run
        DefaultApp.FakeForTest = Before(); Install(exe); called.Clear();
        var bad = Doors();
        bad.Startup = () => { };
        bad.ArchiveMenu = () => "Access denied";
        bad.Archives = () => throw new InvalidOperationException("broke");
        done = RemoveRefill.Run(bad, all);
        Check(done.Gone.Count == 3 && done.Failed.Count == 3 && done.Failed[0] == "Start with Windows: Windows still has it" && done.Failed[1] == "Archive items in Explorer's menu: Access denied" && done.Failed[2] == "Opening zip, 7z and rar: broke"
            && called.SequenceEqual(new[] { "explorer", "torrents", "claude" }), "remove: a step that fails is named, the rest still run", string.Join("; ", done.Failed) + " | " + string.Join(",", called));

        // ---- from the window
        DefaultApp.FakeForTest = Before(); Install(exe); called.Clear();
        var st = new Settings { FilesRoot = filesDir, DlFolder = dlDir, WatchDownloads = false, StartWithWindows = true };
        st.Cv.On = st.Cv.Explorer = true;
        Put(filesDir, "kept.txt", "a file of his"); Put(Path.Combine(filesDir, "Images"), "pic.png", "p"); Put(dlDir, "new.zip", "z");
        st.Save();
        var hist = new History(Path.Combine(data, "history.log"));
        var w = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "s.txt"))) { forTest = true, Text = "TEST", StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
        try
        {
            w.Show(); Pump(100);
            // the data folder: everything that was there is still there, unchanged (settings.ini changes, and every save keeps a copy of
            // it; osu work another test left running writes its own files there)
            List<string> Lists(params string[] dirs) => dirs.SelectMany(f => Directory.EnumerateFileSystemEntries(f, "*", SearchOption.AllDirectories))
                .Where(p => !Path.GetFileName(p).StartsWith("settings.ini", StringComparison.OrdinalIgnoreCase) && p.IndexOf("osu-replays", StringComparison.OrdinalIgnoreCase) < 0)
                .OrderBy(p => p).Select(p => p + (File.Exists(p) ? "|" + Convert.ToBase64String(File.ReadAllBytes(p)) : "")).ToList();
            string Folders() => string.Join("\n", Lists(filesDir, dlDir, Path.GetDirectoryName(exe)));
            var kept = Lists(data);
            string folders = Folders(), lines = Lines(), ini = File.ReadAllText(Paths.SettingsFile);
            bool exited = false; string told = null; List<string> ticks = null;
            w.RemovePressed();
            Check(called.Count == 0 && Lines() == lines, "remove: a test window without made-up doors does nothing");
            w.RemoveDoorsForTest = Doors(); w.RemoveExitForTest = () => exited = true;
            w.RemoveToldForTest = box => { told = box.SaysForTest; return DialogResult.OK; };
            w.RemoveAskForTest = box => { ticks = box.Picked; return DialogResult.Cancel; };
            w.RemovePressed();
            Check(ticks != null && ticks.SequenceEqual(all) && called.Count == 0 && Lines() == lines && File.ReadAllText(Paths.SettingsFile) == ini && !exited && told == null, "remove: cancelled, nothing changes", string.Join(",", ticks ?? new List<string>()));
            // one box unticked
            w.RemoveAskForTest = box => { box.RowsForTest.First(r => r.Text == RemoveRefill.Torrents).On = false; return DialogResult.OK; };
            w.RemovePressed();
            var got = Settings.Load();
            Check(!called.Contains("torrents") && called.Count == 5 && DefaultApp.FakeForTest.ContainsKey(@"Software\Classes\Refill.Magnet\shell\open\command|"), "remove: an unticked box stays", string.Join(",", called));
            Check(!got.StartWithWindows && !got.Cv.Explorer && got.Cv.On && got.FilesRoot == filesDir && exited, "remove: off in settings too, so the next start doesn't put it back, then Refill closes");
            Check(told != null && told.Contains(exe) && !told.Contains("Access"), "remove: says where Refill.exe is", told);
            var lost = kept.Except(Lists(data)).Select(l => l.Split('|')[0]).ToList();
            Check(Folders() == folders && lost.Count == 0 && File.Exists(exe), "remove: files, downloads, data folder and Refill.exe are the same, file by file", string.Join(" / ", lost));
        }
        finally { w.Close(); w.Dispose(); }
    }
}
