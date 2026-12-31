using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // Back up / Restore: settings, rules and history in one zip, so a new PC is easy. Restore only sets the files aside;
    // they go in at the next start, when nothing else is reading or writing them.
    static class Backup
    {
        static readonly string[] Files = { "settings.ini", "history.log", "stars.txt", "groups.txt", "find.ini", "osu.ini", "gallery.ini" };
        const string Note = "profile.txt";   // the user folder the backup was made in: paths follow to the new one
        static string Pending => Path.Combine(Paths.DataDir, "restore-pending");
        static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        public static string Save(string zip)
        {
            try
            {
                // written beside it first: the last backup is only replaced by a whole new one
                string tmp = zip + ".tmp";
                if (File.Exists(tmp)) File.Delete(tmp);
                using (var z = ZipFile.Open(tmp, ZipArchiveMode.Create))
                {
                    foreach (var name in Files)
                    {
                        string f = Path.Combine(Paths.DataDir, name);
                        if (!File.Exists(f)) continue;
                        using (var from = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var to = z.CreateEntry(name).Open()) from.CopyTo(to);
                    }
                    using (var w = new StreamWriter(z.CreateEntry(Note).Open(), new UTF8Encoding(false))) w.Write(Profile);
                }
                if (File.Exists(zip)) File.Replace(tmp, zip, null); else File.Move(tmp, zip);
                return null;
            }
            catch (Exception ex)
            {
                Log.Write("back up: " + ex.Message);
                try { File.Delete(zip + ".tmp"); } catch (Exception hid) { Log.Hidden(hid); }
                return ex.Message;
            }
        }

        // checks the zip and sets its files aside; null when they're ready for the next start
        public static string Prepare(string zip)
        {
            try
            {
                using (var z = ZipFile.OpenRead(zip))
                {
                    if (z.GetEntry("settings.ini") == null) return "That isn't a Refill backup.";
                    if (Directory.Exists(Pending)) Directory.Delete(Pending, true);
                    Directory.CreateDirectory(Pending);
                    // only the names a backup has: nothing in the zip can choose where it is written
                    foreach (var name in Files.Concat(new[] { Note }))
                    {
                        var e = z.GetEntry(name);
                        if (e == null || e.Length > 200L * 1024 * 1024) continue;
                        using (var from = e.Open())
                        using (var to = File.Create(Path.Combine(Pending, name))) ZipCheck.Copy(from, to, 200L * 1024 * 1024);
                    }
                }
                return null;
            }
            catch (InvalidDataException) { return "That isn't a Refill backup."; }
            catch (Exception ex) { Log.Write("restore: " + ex.Message); return ex.Message; }
        }

        public static bool Waiting => File.Exists(Path.Combine(Pending, "settings.ini"));

        // the window is opening and a backup waits, but the watcher is still closing (a move in hand): give it a moment.
        // True when nothing else runs any more, so the files can go in.
        public static bool ClearTheWay(Func<bool> running, int waitMs = 60000)
        {
            if (!Waiting || !running()) return !running();
            try { Native.CloseRefill(); } catch (Exception hid) { Log.Hidden(hid); }
            for (int i = 0; i < waitMs / 100 && running(); i++) System.Threading.Thread.Sleep(100);
            return !running();
        }

        // at start, by whichever half of Refill starts first: the set-aside files replace the current ones, which are kept as
        // "<name>.before-restore". Settings changed long after the backup was picked are newer than it, so then it's dropped.
        public static bool ApplyPending()
        {
            try
            {
                if (!Waiting) return false;
                if (File.Exists(Paths.SettingsFile) && File.GetLastWriteTimeUtc(Paths.SettingsFile) - Directory.GetLastWriteTimeUtc(Pending) > TimeSpan.FromMinutes(30))
                {
                    Directory.Delete(Pending, true);
                    Log.Write("restore: settings were changed since the backup was picked, so it was left out");
                    Notices.Add("The backup wasn't put in", "Your settings were changed after you picked it. Restore it again if you still want it.");
                    return false;
                }
                string note = Path.Combine(Pending, Note), was = File.Exists(note) ? File.ReadAllText(note, Encoding.UTF8).Trim() : "";
                foreach (var name in Files)
                {
                    string from = Path.Combine(Pending, name), to = Path.Combine(Paths.DataDir, name);
                    if (!File.Exists(from)) continue;
                    string text = File.ReadAllText(from, Encoding.UTF8);
                    if (was.Length > 3 && Profile.Length > 3 && !string.Equals(was, Profile, StringComparison.OrdinalIgnoreCase))
                        text = Regex.Replace(text, Regex.Escape(was) + @"(?=[\\/\t\r\n|]|$)", m => Profile, RegexOptions.IgnoreCase);
                    // a program's folder is not taken from a backup: Refill looks for lazer by itself
                    if (name == "osu.ini") text = Regex.Replace(text, @"(?mi)^osulazerapp=.*(\r?\n|$)", "");
                    if (File.Exists(to)) File.Copy(to, to + ".before-restore", true);
                    DataFile.Write(to, text);
                }
                Directory.Delete(Pending, true);
                return true;
            }
            catch (Exception ex) { Log.Write("restore: " + ex.Message); return false; }
        }
    }

    // "Copy report": what's needed to fix a friend's bug, with keys, passwords, links and the user's name taken out
    static class BugReport
    {
        static readonly Regex Secret = new Regex("key|token|pass|cookie|secret", RegexOptions.IgnoreCase);

        public static string Clean(string text)
        {
            text = text ?? "";
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (profile.Length > 3) text = Regex.Replace(text, Regex.Escape(profile), "%USERPROFILE%", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"magnet:\?\S+", "magnet:(removed)", RegexOptions.IgnoreCase);
            return Regex.Replace(text, @"\b(https?|ftp|sftp)://([^/\s""']+)[^\s""']*", m => m.Groups[1].Value + "://" + Regex.Replace(m.Groups[2].Value, "^.*@", "") + "/…", RegexOptions.IgnoreCase);
        }

        public static string Build(string version)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Refill " + version + " · " + Environment.OSVersion.VersionString);
            sb.AppendLine().AppendLine("--- settings");
            try
            {
                foreach (var l in File.ReadAllLines(Paths.SettingsFile, Encoding.UTF8))
                {
                    int eq = l.IndexOf('=');
                    if (eq <= 0 || Secret.IsMatch(l.Substring(0, eq))) continue;
                    sb.AppendLine(Clean(l));
                }
            }
            catch (Exception ex) { sb.AppendLine("(couldn't read: " + ex.Message + ")"); }
            sb.AppendLine().AppendLine("--- recent errors");
            try
            {
                var lines = File.Exists(Paths.CrashLog) ? File.ReadAllLines(Paths.CrashLog) : new string[0];
                foreach (var l in lines.Skip(Math.Max(0, lines.Length - 60))) sb.AppendLine(Clean(l));
                if (lines.Length == 0) sb.AppendLine("none");
            }
            catch (Exception ex) { sb.AppendLine("(couldn't read: " + ex.Message + ")"); }
            return sb.ToString();
        }
    }

    // is there a newer release on GitHub? Asked once a day. updates.txt: when asked (ticks), the newest version, the one already told about
    static class UpdateCheck
    {
        public const string Page = "https://github.com/iiiPingo/refill/releases/latest";
        static string StateFile => Path.Combine(Paths.DataDir, "updates.txt");

        static string[] State()
        {
            try { var p = File.ReadAllText(StateFile).Split('|'); if (p.Length == 3) return p; } catch (Exception hid) { Log.Hidden(hid); }
            return new[] { "0", "", "" };
        }
        static void Save(string[] p) { try { DataFile.Write(StateFile, string.Join("|", p)); } catch (Exception ex) { Log.Write("update check: " + ex.Message); } }

        public static bool Newer(string latest, string mine) =>
            Version.TryParse((latest ?? "").TrimStart('v', 'V'), out var a) && Version.TryParse(mine ?? "", out var b) &&
            new Version(a.Major, a.Minor, Math.Max(0, a.Build), Math.Max(0, a.Revision)).CompareTo(new Version(b.Major, b.Minor, Math.Max(0, b.Build), Math.Max(0, b.Revision))) > 0;

        // the newer version that's known about, or null
        public static string Known(string mine) { var v = State()[1]; return Newer(v, mine) ? v.TrimStart('v', 'V') : null; }

        public static string TagFrom(string json) => MiniJson.Parse(json) is Dictionary<string, object> o ? MiniJson.Str(o, "tag_name") : null;

        // the newest release's version; what it says about itself is kept for the popup
        static string Fetch()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create("https://api.github.com/repos/iiiPingo/refill/releases/latest");
            req.UserAgent = "Refill";
            req.Timeout = 10000; req.ReadWriteTimeout = 10000;
            using (var res = req.GetResponse())
            using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
            {
                var buf = new char[256 << 10]; int got = r.ReadBlock(buf, 0, buf.Length);   // the answer is a few KB
                if (got == buf.Length) return null;
                string json = new string(buf, 0, got);
                Updater.SetNote("says", MiniJson.Parse(json) is Dictionary<string, object> o ? Updater.SaysFrom(MiniJson.Str(o, "body")) : null);
                return TagFrom(json);
            }
        }

        // "Check now": asks at once. null when GitHub answered, else what to say
        public static string Now(DateTime now, Func<string> fetch = null)
        {
            var s = State();
            try
            {
                string v = (fetch ?? Fetch)();
                if (v == null) return "GitHub didn't answer. Try again in a moment.";
                s[0] = now.Ticks.ToString(CultureInfo.InvariantCulture); s[1] = s[2] = v.Replace("|", "").Replace("\r", "").Replace("\n", "");   // he is looking at it: no popup as well
                DataFile.Locked("Local\\Refill.Updates.v1", 5000, () => { Save(s); return true; });
                return null;
            }
            catch (Exception ex) { Log.Write("update check: " + ex.Message); return "Couldn't reach GitHub. Check your internet connection."; }
        }

        // asks when a day has passed; returns a version to tell him about (once each), else null
        public static string Due(string mine, DateTime now, Func<string> fetch = null)
        {
            var s = State(); string told = s[2];
            long.TryParse(s[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long last);
            if (now.Ticks - last < TimeSpan.FromDays(1).Ticks && now.Ticks >= last) return null;
            s[0] = now.Ticks.ToString(CultureInfo.InvariantCulture);
            try { s[1] = ((fetch ?? Fetch)() ?? s[1]).Replace("|", "").Replace("\r", "").Replace("\n", ""); } catch (Exception ex) { Log.Write("update check: " + ex.Message); }
            string tell = Newer(s[1], mine) && s[2] != s[1] ? s[1].TrimStart('v', 'V') : null;
            if (tell != null) s[2] = s[1];
            // "Check now" in the window may have saved meanwhile, and he has seen that one: it isn't told again
            return DataFile.Locked("Local\\Refill.Updates.v1", 5000, () =>
            {
                var there = State();
                if (there[2] != told && there[2].Length > 0 && !Newer(s[1], there[2].TrimStart('v', 'V'))) return null;
                Save(s); return tell;
            });
        }
    }
}
