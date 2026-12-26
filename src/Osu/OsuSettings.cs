using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // osu mode's own settings: osu.ini beside Refill's settings. Anything not set there comes from Pour's settings.ini,
    // so a PC with osu! Mode on in Pour gets it here with the same skin, quality and target. Pour's file is only read.
    sealed class OsuSettings
    {
        readonly Dictionary<string, string> pour = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> mine = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Folder = "";   // Refill's downloads folder: renders go to <Folder>\osu

        public static string FilePath => Path.Combine(Paths.DataDir, "osu.ini");
        public static string PourFile => Path.Combine(PourLink.Dir, "settings.ini");

        static void Read(string file, Dictionary<string, string> into)
        {
            try
            {
                if (!File.Exists(file)) return;
                foreach (var l in File.ReadAllLines(file))
                {
                    int eq = l.IndexOf('=');
                    if (eq > 0) into[l.Substring(0, eq).Trim()] = l.Substring(eq + 1).Trim();
                }
            }
            catch (Exception ex) { Log.Hidden(ex); }
        }

        public static OsuSettings Load(string downloadDir = "")
        {
            var s = new OsuSettings { Folder = downloadDir };
            Read(PourFile, s.pour);
            Read(FilePath, s.mine);
            // skins the mixer saved as .osk can be picked for a render
            if (downloadDir.Length > 0) OsuPaths.MadeSkinsDir = OsuPaths.SkinsMadeDir(downloadDir);
            return s;
        }

        public string Get(string key, string fallback = "")
        {
            if (mine.TryGetValue(key, out var v)) return v;
            return pour.TryGetValue(key, out v) && v.Length > 0 ? v : fallback;
        }
        public bool Flag(string key, bool fallback) => Get(key, fallback ? "1" : "0") == "1";
        public int Number(string key, int fallback) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;

        public void Set(string key, string value)
        {
            mine[key] = value;
            try
            {
                Directory.CreateDirectory(Paths.DataDir);
                File.WriteAllLines(FilePath, mine.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => x.Key + "=" + x.Value), Encoding.UTF8);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
        public void Set(string key, bool value) => Set(key, value ? "1" : "0");
        public void Remove(string key) { if (mine.Remove(key)) Set("mode", Mode); }

        // ------------------------------------------------------------ looks: how a video is made
        public static readonly string[] BuiltInLooks = { "Normal", "Clean", "Discord" };
        public static string[] LookKeys => new[] { "osuskin", "osuquality", "osudim", "osuvolume", "osucleanplay", "osupp", "osuhiterror", "osustoryboard", "bgvideo", "blur", "fps", "cursor.skin", "cursor.size", "cursor.trail", "cursor.glow", "osulazericon" }
            .Concat(Hud.Select(h => "hud." + h.key)).ToArray();
        static string Default(string key)
        {
            if (key.StartsWith("hud.")) return key == "hud.aim" ? "0" : "1";
            switch (key)
            {
                case "osuskin": return "Default";
                case "osuquality": return "1080p60";
                case "osudim": return "85";
                case "osuvolume": return "80";
                case "osupp": case "osuhiterror": case "cursor.skin": case "cursor.glow": return "1";
                case "fps": return "60";
                case "cursor.size": return "100";
                case "cursor.trail": return "normal";
                default: return "0";
            }
        }
        public string Effective(string key) => Get(key, Default(key));

        // a built-in look: Normal is the defaults, Clean shows only the play, Discord is Normal made small. Skin and cursor stay his.
        static Dictionary<string, string> BuiltIn(string name) => LookKeys.Where(k => k != "osuskin" && !k.StartsWith("cursor.")).ToDictionary(k => k, k =>
            name == "Clean" && k == "osucleanplay" ? "1"
            : name == "Clean" && (k == "osupp" || k == "osuhiterror" || k.StartsWith("hud.")) ? "0"
            : name == "Discord" && k == "osuquality" ? "compact" : Default(k));

        public void UseBuiltIn(string name)
        {
            foreach (var kv in BuiltIn(name)) mine[kv.Key] = kv.Value;
            Set("mode", Mode);
        }

        static Dictionary<string, string> Unpack(string packed) => (packed ?? "").Split('|').Select(x => x.Split(new[] { ':' }, 2)).Where(x => x.Length == 2 && LookKeys.Contains(x[0]))
            .GroupBy(x => x[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1]));

        // is this what a render would look like now?
        public bool LooksLike(string name, bool builtIn)
        {
            if (builtIn) return BuiltIn(name).All(kv => Effective(kv.Key) == kv.Value);
            if (!mine.TryGetValue("look." + name, out var packed)) return false;
            var saved = Unpack(packed);
            return LookKeys.All(k => Effective(k) == (saved.TryGetValue(k, out var v) ? v : pour.TryGetValue(k, out v) && v.Length > 0 ? v : Default(k)));
        }

        // everything a video's look is, as it is now: kept with the render when he asks for it
        public string Pack() => string.Join("|", LookKeys.Select(k => k + ":" + Uri.EscapeDataString(Effective(k))));
        // that look, for this run only (nothing is written)
        public void Wear(string packed) { foreach (var kv in Unpack(packed)) mine[kv.Key] = kv.Value; }

        public bool RenameLook(string from, string to)
        {
            if (!mine.TryGetValue("look." + from, out var packed) || mine.ContainsKey("look." + to)) return false;
            mine.Remove("look." + from);
            Set("look." + to, packed);
            return true;
        }

        // saved looks: look.<name> = key:value|key:value of the render tab's choices
        public IEnumerable<string> Looks() => mine.Keys.Where(k => k.StartsWith("look.", StringComparison.OrdinalIgnoreCase)).Select(k => k.Substring(5)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        public void SaveLook(string name, string[] keys) =>
            Set("look." + name, string.Join("|", keys.Where(k => Get(k).Length > 0).Select(k => k + ":" + Uri.EscapeDataString(Get(k)))));
        public void UseLook(string name, string[] keys)
        {
            if (!mine.TryGetValue("look." + name, out var packed)) return;
            foreach (var k in keys) mine.Remove(k);
            foreach (var part in packed.Split('|'))
            {
                int i = part.IndexOf(':');
                if (i > 0 && keys.Contains(part.Substring(0, i))) mine[part.Substring(0, i)] = Uri.UnescapeDataString(part.Substring(i + 1));
            }
            Set("mode", Mode);
        }

        // mode = pour (follow Pour, the default) | on | off
        public string Mode => mine.TryGetValue("mode", out var v) ? v : "pour";
        public bool On => Mode == "on" || (Mode == "pour" && pour.TryGetValue("osumode", out var v) && v == "1");

        public string OsuStableDir => Get("osustabledir");
        public string OsuLazerDir => Get("osulazerdir");
        public string OsuSource => Get("osusource");
        public string OsuSkin => Get("osuskin", "Default");
        public string OsuQuality => Get("osuquality", "1080p60");
        public int OsuDim => Math.Max(0, Math.Min(100, Number("osudim", 85)));
        public bool OsuPp => Flag("osupp", true);
        public bool OsuHitError => Flag("osuhiterror", true);
        public bool OsuStoryboard => Flag("osustoryboard", false);
        public bool OsuCleanPlay => Flag("osucleanplay", false);
        public int OsuVolume => Math.Max(0, Math.Min(100, Number("osuvolume", 80)));

        public OsuGetOptions GetOptions() => new OsuGetOptions
        {
            Target = Get("osutarget", "auto"), Video = Flag("osumapvideo", false), Launch = Flag("osulaunch", false),
            StableDir = OsuStableDir, LazerDir = Get("osulazerapp"), KeepDir = OsuPaths.OsuOutputDir(Folder),
        };

        // what the render tab changes on top of danser's own settings. A look key left unset keeps danser's value.
        public static readonly (string key, string name, string section)[] Hud =
        {
            ("score", "Score", "Score"), ("hp", "Health bar", "HpBar"), ("combo", "Combo", "ComboCounter"), ("aim", "Aim error", "AimErrorMeter"),
            ("hits", "Hit counter", "HitCounter"), ("strain", "Strain graph", "StrainGraph"), ("keys", "Key overlay", "KeyOverlay"),
            ("board", "Leaderboard", "ScoreBoard"), ("mods", "Mods", "Mods"),
        };

        public void Tweak(Dictionary<string, object> root)
        {
            var gameplay = OsuJson.EnsureObj(root, "Gameplay");
            foreach (var h in Hud) OsuJson.EnsureObj(gameplay, h.section)["Show"] = Flag("hud." + h.key, h.key != "aim");
            // the little "lazer" mark among the mods of a lazer replay; the replay's real mods always show
            OsuJson.EnsureObj(gameplay, "Mods")["ShowLazerMod"] = Flag("osulazericon", false);
            var skinCursor = OsuJson.EnsureObj(OsuJson.EnsureObj(root, "Skin"), "Cursor");
            var cursor = OsuJson.EnsureObj(root, "Cursor");
            bool own = Flag("cursor.skin", true);
            skinCursor["UseSkinCursor"] = own;
            double size = Number("cursor.size", 100) / 100.0;
            string trail = Get("cursor.trail", "normal");   // off | short | normal | long
            skinCursor["Scale"] = size;
            skinCursor["TrailScale"] = trail == "off" ? 0.001 : size;
            skinCursor["ForceLongTrail"] = trail == "long";
            cursor["CursorSize"] = Math.Round(12 * size, 1);
            cursor["TrailMaxLength"] = trail == "off" ? 1 : trail == "short" ? 600 : trail == "long" ? 6000 : 2000;
            cursor["EnableTrailGlow"] = Flag("cursor.glow", true);
            var rec = OsuJson.EnsureObj(root, "Recording");
            rec["FPS"] = Number("fps", 60);
            OsuJson.EnsureObj(rec, "MotionBlur")["Enabled"] = Flag("blur", false);
            OsuJson.EnsureObj(OsuJson.EnsureObj(root, "Playfield"), "Background")["LoadVideos"] = Flag("bgvideo", false) || OsuStoryboard;
        }
    }

    // the few things Pour's render code asked of Pour, answered Refill's way
    static class OsuHost
    {
        public const string Agent = "Refill";
        public static string FfmpegDir => Path.GetDirectoryName(EnginePacks.Find(Eng.Ffmpeg) ?? "") ?? "";
        public static bool FfmpegReady => EnginePacks.Find(Eng.Ffmpeg) != null;
        public const string NeedMedia = "Needs the Media engine to make the video. Pick Get the engine.";
        public static Task EnsureFfmpegAsync(Action<string> progress, CancellationToken ct) => throw new InvalidOperationException(NeedMedia);
        public static string Size(long b) => Fmt.Bytes(b);
        // a skin archive, unpacked without ever writing outside its folder
        public static void Unzip(string zip, string dir)
        {
            var names = ZipCheck.Names(zip);
            if (names == null || names.Any(ZipCheck.Unsafe)) throw new InvalidDataException("That skin file can't be unpacked safely.");
            System.IO.Compression.ZipFile.ExtractToDirectory(zip, dir);
        }

        public static void KillTree(Process p)
        {
            try
            {
                using (var k = Process.Start(new ProcessStartInfo(EnginePacks.SystemTool("taskkill.exe"), "/PID " + p.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true })) k.WaitForExit(3000);
            }
            catch (Exception ex) { Log.Hidden(ex); }
            try { if (!p.HasExited) p.Kill(); } catch (Exception ex) { Log.Hidden(ex); }
        }

        // another danser (Pour's render, or the other Refill process) is at work: one at a time, they share its database
        public static bool DanserBusy()
        {
            foreach (var name in new[] { "danser-cli", "danser" })
            {
                var all = Process.GetProcessesByName(name);
                bool any = all.Length > 0;
                foreach (var p in all) p.Dispose();
                if (any) return true;
            }
            return false;
        }

        // Pour's copy of danser when there is one (no second download), else Refill's own
        public static string DanserDir()
        {
            string theirs = Path.Combine(PourLink.Dir, "tools", "danser");
            return File.Exists(Path.Combine(theirs, "danser-cli.exe")) ? theirs : Path.Combine(Paths.DataDir, "tools", "danser");
        }
    }
}
