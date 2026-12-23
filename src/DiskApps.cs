using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Refill
{
    // ---------------------------------------------------------------- what's installed, and which folders are each one's:
    // the program itself and its saves and app data. Read only. Refill never uninstalls: Windows or the store does.

    class DiskApp
    {
        public string Name = "", Publisher = "", InstallDir = "", Source = "Windows", SteamId = "";
        public bool Game;
        public long Estimate;                 // Windows' or the store's own figure, when the folder can't be measured
        public List<string> DataDirs = new List<string>();
    }

    static class DiskApps
    {
        static readonly string[] GameMakers = { "riot games", "mihoyo", "hoyoverse", "cognosphere", "blizzard", "activision", "electronic arts", "ubisoft", "rockstar games", "square enix", "bandai namco", "capcom", "sega" };
        static readonly string[] Launchers = { "launcher", "hoyoplay", "steam", "battle.net", "ea app", "ubisoft connect", "riot client", "gog galaxy", "rockstar games launcher", "vanguard", "anti-cheat", "anticheat", "redistributable", "driver" };
        // folder names too common to mean one program
        static readonly HashSet<string> Generic = new HashSet<string> { "data", "cache", "common", "temp", "bin", "app", "apps", "games", "game", "microsoft", "windows", "google", "programs", "local", "roaming", "packages", "logs", "config", "settings", "user" };

        // ------------------------------------------------------------ finding them (Windows)
        public static List<DiskApp> Find()
        {
            var list = new List<DiskApp>();
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return list;
            foreach (var step in new Action<List<DiskApp>>[] { Steam, Epic, Gog, Xbox, Installed })
                try { step(list); } catch (Exception hid) { Log.Hidden(hid); }
            return Merge(list);
        }

        // the store's own entry wins over Windows' list of the same folder
        public static List<DiskApp> Merge(List<DiskApp> found)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>();
            var list = new List<DiskApp>();
            foreach (var a in found)
            {
                if (OwnFolder(a.InstallDir) && !seen.Add(a.InstallDir.TrimEnd('\\'))) continue;
                if (!names.Add(Norm(a.Name)) && a.Source == "Windows") continue;
                list.Add(a);
            }
            return list;
        }

        static string Str(RegistryKey k, string name) => (k.GetValue(name) as string ?? "").Trim().Trim('"');

        static void Installed(List<DiskApp> list)
        {
            foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var un = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                {
                    if (un == null) continue;
                    foreach (var id in un.GetSubKeyNames())
                        try
                        {
                            using (var k = un.OpenSubKey(id))
                            {
                                if (k == null || id.StartsWith("Steam App ", StringComparison.Ordinal)) continue;
                                string name = Str(k, "DisplayName");
                                if (name.Length == 0 || k.GetValue("SystemComponent") is int sc && sc == 1 || Str(k, "ParentKeyName").Length > 0) continue;
                                var a = new DiskApp { Name = name, Publisher = Str(k, "Publisher"), InstallDir = Str(k, "InstallLocation").TrimEnd('\\') };
                                if (k.GetValue("EstimatedSize") is int kb && kb > 0) a.Estimate = (long)kb * 1024;
                                a.Game = LooksLikeGame(a.Name, a.Publisher);
                                list.Add(a);
                            }
                        }
                        catch (Exception hid) { Log.Hidden(hid); }
                }
        }

        public static bool LooksLikeGame(string name, string publisher)
        {
            string n = name.ToLowerInvariant(), p = publisher.ToLowerInvariant();
            return GameMakers.Any(p.Contains) && !Launchers.Any(n.Contains);
        }

        static void Steam(List<DiskApp> list)
        {
            string steam = null;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")) steam = (k?.GetValue("SteamPath") as string)?.Replace('/', '\\');
            if (string.IsNullOrEmpty(steam) || !Directory.Exists(steam)) return;
            foreach (var lib in SteamLibraries(steam))
            {
                string apps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) continue;
                foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
                    try
                    {
                        var a = SteamApp(File.ReadAllText(acf, Encoding.UTF8), lib);
                        if (a == null) continue;
                        // the parts Steam keeps outside the game's folder: workshop items, shader cache, saves
                        a.DataDirs.Add(Path.Combine(apps, "workshop", "content", a.SteamId));
                        a.DataDirs.Add(Path.Combine(apps, "shadercache", a.SteamId));
                        string users = Path.Combine(steam, "userdata");
                        if (Directory.Exists(users)) a.DataDirs.AddRange(Directory.GetDirectories(users).Select(u => Path.Combine(u, a.SteamId)));
                        a.DataDirs.RemoveAll(d => !Directory.Exists(d));
                        list.Add(a);
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        public static List<string> SteamLibraries(string steam)
        {
            var libs = new List<string> { steam };
            string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf, Encoding.UTF8), "\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\""))
                    libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            return libs.Select(x => x.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // one appmanifest_<id>.acf
        public static DiskApp SteamApp(string acf, string library)
        {
            string Get(string key) { var m = Regex.Match(acf, "\"" + key + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase); return m.Success ? m.Groups[1].Value.Replace("\\\"", "\"") : ""; }
            string id = Get("appid"), name = Get("name"), dir = Get("installdir");
            if (id.Length == 0 || !id.All(char.IsDigit) || name.Length == 0 || dir.Length == 0 || dir.IndexOfAny(new[] { '\\', '/' }) >= 0 || dir == "..") return null;
            long.TryParse(Get("SizeOnDisk"), out long size);
            return new DiskApp { Name = name, InstallDir = Path.Combine(library, "steamapps", "common", dir), Source = "Steam", SteamId = id, Estimate = size, Game = id != "228980" };   // 228980 = Steam's shared redistributables
        }

        static void Epic(List<DiskApp> list)
        {
            string manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(manifests)) return;
            foreach (var file in Directory.GetFiles(manifests, "*.item"))
                if (MiniJson.Parse(File.ReadAllText(file, Encoding.UTF8)) is Dictionary<string, object> o)
                {
                    string name = MiniJson.Str(o, "DisplayName"), dir = MiniJson.Str(o, "InstallLocation");
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(dir)) list.Add(new DiskApp { Name = name, InstallDir = dir.Replace('/', '\\').TrimEnd('\\'), Source = "Epic", Game = true });
                }
        }

        static void Gog(List<DiskApp> list)
        {
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var games = root.OpenSubKey(@"SOFTWARE\GOG.com\Games"))
            {
                if (games == null) return;
                foreach (var id in games.GetSubKeyNames())
                    using (var k = games.OpenSubKey(id))
                        if (k != null && Str(k, "gameName").Length > 0) list.Add(new DiskApp { Name = Str(k, "gameName"), InstallDir = Str(k, "path").TrimEnd('\\'), Source = "GOG", Game = true });
            }
        }

        static void Xbox(List<DiskApp> list)
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                string games = Path.Combine(d.RootDirectory.FullName, "XboxGames");
                if (Directory.Exists(games))
                    foreach (var g in Directory.GetDirectories(games)) list.Add(new DiskApp { Name = Path.GetFileName(g), InstallDir = g, Source = "Xbox", Game = true });
            }
        }

        // ------------------------------------------------------------ saves and app data, matched by name
        public static string Norm(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            n = Regex.Replace(n, @"\((x64|x86|64-bit|32-bit|user|system|remove only)\)|\b(x64|x86|64-bit|32-bit)\b", " ");
            n = Regex.Replace(n, @"\bversion\b.*$|\bv?\d+(\.\d+)+.*$", " ");
            return new string(n.Where(char.IsLetterOrDigit).ToArray());
        }

        // the folders apps keep their data in: each root's folders and their folders (Publisher\App)
        public static List<string> DataCandidates(IEnumerable<string> roots)
        {
            var list = new List<string>();
            foreach (var r in roots.Where(x => !string.IsNullOrEmpty(x) && Directory.Exists(x)).Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (var d in Folders(r))
                {
                    list.Add(d);
                    list.AddRange(Folders(d));
                }
            return list;
        }

        static IEnumerable<string> Folders(string dir)
        {
            try { return new DirectoryInfo(dir).GetDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).Select(d => d.FullName); }
            catch (Exception) { return new string[0]; }
        }

        public static List<string> DataRoots()
        {
            string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
            string home = F(Environment.SpecialFolder.UserProfile), docs = F(Environment.SpecialFolder.MyDocuments);
            return new List<string>
            {
                F(Environment.SpecialFolder.ApplicationData), F(Environment.SpecialFolder.LocalApplicationData), F(Environment.SpecialFolder.CommonApplicationData),
                home.Length > 0 ? Path.Combine(home, "AppData", "LocalLow") : "", home.Length > 0 ? Path.Combine(home, "Saved Games") : "",
                docs.Length > 0 ? Path.Combine(docs, "My Games") : "",
            };
        }

        static bool Inside(string path, string dir) => Paths.Under(path, dir) || Paths.Under(dir, path);

        // each data folder goes to one program at most, and only on an exact name (a wrong guess would inflate a size)
        public static void MatchData(List<DiskApp> apps, IEnumerable<string> candidates)
        {
            var byName = new Dictionary<string, DiskApp>();
            foreach (var a in apps)
            {
                var names = new List<string> { Norm(a.Name) };
                if (a.InstallDir.Length > 0) names.Add(Norm(Path.GetFileName(a.InstallDir.TrimEnd('\\', '/'))));
                foreach (var n in names.Where(n => n.Length >= 3 && !Generic.Contains(n)))
                    if (!byName.ContainsKey(n)) byName[n] = a;
            }
            foreach (var dir in candidates.OrderBy(c => c.Length))
            {
                string leaf = Norm(Path.GetFileName(dir));
                if (!byName.TryGetValue(leaf, out var app))
                {
                    // Publisher\Product for "Publisher Product"
                    string parent = Path.GetFileName(Path.GetDirectoryName(dir) ?? "");
                    if (leaf.Length < 3 || Generic.Contains(leaf) || !byName.TryGetValue(Norm(parent) + leaf, out app)) continue;
                }
                if (app.InstallDir.Length > 0 && Inside(dir, app.InstallDir)) continue;   // the program's own folder is counted already
                if (app.DataDirs.Any(d => Inside(dir, d))) continue;
                app.DataDirs.Add(dir);
            }
        }

        // a folder that can be measured as "the program": not a drive, Program Files itself, Windows or a profile
        public static bool OwnFolder(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || dir.TrimEnd('\\').Length <= 3) return false;
            string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
            var shared = new[] { F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86), F(Environment.SpecialFolder.Windows), F(Environment.SpecialFolder.UserProfile),
                F(Environment.SpecialFolder.ApplicationData), F(Environment.SpecialFolder.LocalApplicationData), F(Environment.SpecialFolder.CommonApplicationData) };
            if (shared.Any(s => !string.IsNullOrEmpty(s) && Paths.Same(s, dir))) return false;
            return string.IsNullOrEmpty(F(Environment.SpecialFolder.Windows)) || !Paths.Under(dir, F(Environment.SpecialFolder.Windows));
        }

        // every folder that belongs to some program, and whose it is
        public static List<(string dir, DiskApp app)> Claimed(IEnumerable<DiskApp> apps) =>
            apps.SelectMany(a => (OwnFolder(a.InstallDir) ? new[] { a.InstallDir } : new string[0]).Concat(a.DataDirs).Select(d => (dir: d.TrimEnd('\\'), app: a))).ToList();

        // (program, saves and data) from the measured folders; measured = false when the program's size is only the estimate.
        // Another program's folder inside one of these (Steam's games inside Steam) is taken off, so nothing counts twice.
        public static (long program, long data, bool measured) Size(DiskApp a, IDictionary<string, long> folders, List<(string dir, DiskApp app)> claimed = null)
        {
            long Of(string d) => folders.TryGetValue(d.TrimEnd('\\'), out var n) ? n : 0;
            long Own(string d)
            {
                d = d.TrimEnd('\\');
                long n = Of(d);
                if (n == 0 || claimed == null) return n;
                string head = d + Path.DirectorySeparatorChar;
                var inner = claimed.Where(c => c.app != a && c.dir.StartsWith(head, StringComparison.OrdinalIgnoreCase)).Select(c => c.dir).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                // only the outermost of them: a folder inside another is in its size already
                foreach (var i in inner.Where(x => !inner.Any(o => x.StartsWith(o + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))) n -= Of(i);
                return Math.Max(0, n);
            }
            long program = OwnFolder(a.InstallDir) ? Own(a.InstallDir) : 0;
            bool measured = program > 0;
            if (!measured) program = a.Estimate;
            return (program, a.DataDirs.Sum(Own), measured);
        }
    }
}
