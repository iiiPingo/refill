using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace Refill
{
    // Torrents and magnets go to qBittorrent when it's installed (Settings > Torrents and magnets).
    // Refill starts qbittorrent.exe with the link; a qBittorrent that is already open takes it over by itself.
    // Only options that exist in qBittorrent 4 and 5 are used (--save-path, --skip-dialog), since it refuses ones it doesn't know.
    static class QBittorrent
    {
        public static string ExeForTest;                     // tests: pretend it's here ("" = not installed)
        public static Action<string, string> StartForTest;   // tests: (exe, arguments) instead of starting it

        static string found; static DateTime foundAt;

        // qbittorrent.exe, or null when it isn't installed. Looked up at most every 30 seconds.
        public static string Find()
        {
            if (ExeForTest != null) return ExeForTest.Length > 0 ? ExeForTest : null;
            if (found != null && DateTime.UtcNow - foundAt < TimeSpan.FromSeconds(30)) return found.Length > 0 ? found : null;
            string f = "";
            try { f = Look() ?? ""; } catch (Exception ex) { Log.Write("qbittorrent lookup: " + ex.Message); }
            found = f; foundAt = DateTime.UtcNow;
            return f.Length > 0 ? f : null;
        }

        static string Look()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
            var tries = new List<string>();
            string Reg(RegistryKey hive, string key, string name)
            {
                try { foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 }) using (var b = RegistryKey.OpenBaseKey(hive == Registry.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view)) using (var k = b.OpenSubKey(key)) { var v = k?.GetValue(name) as string; if (!string.IsNullOrWhiteSpace(v)) return v; } }
                catch (Exception hid) { Log.Hidden(hid); }
                return null;
            }
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                tries.Add(Reg(hive, @"Software\Microsoft\Windows\CurrentVersion\App Paths\qbittorrent.exe", ""));
                string loc = Reg(hive, @"Software\qBittorrent", "InstallLocation") ?? Reg(hive, @"Software\Microsoft\Windows\CurrentVersion\Uninstall\qBittorrent", "InstallLocation");
                if (loc != null) tries.Add(Path.Combine(loc.Trim('"'), "qbittorrent.exe"));
                tries.Add(Reg(hive, @"Software\Microsoft\Windows\CurrentVersion\Uninstall\qBittorrent", "DisplayIcon"));
            }
            // the program Windows opens magnets with, when that is qBittorrent
            tries.Add(ExeIn(Reg(Registry.CurrentUser, @"Software\Classes\magnet\shell\open\command", "")));
            tries.Add(ExeIn(Reg(Registry.LocalMachine, @"Software\Classes\magnet\shell\open\command", "")));
            foreach (var dir in new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
                if (!string.IsNullOrEmpty(dir)) tries.Add(Path.Combine(dir, "qBittorrent", "qbittorrent.exe"));
            tries.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "qBittorrent", "qbittorrent.exe"));
            tries.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop", "apps", "qbittorrent", "current", "qbittorrent.exe"));
            foreach (var t in tries)
            {
                string p = (t ?? "").Trim().Trim('"');
                int comma = p.LastIndexOf(','); if (comma > 0 && p.Substring(comma + 1).Trim().All(char.IsDigit)) p = p.Substring(0, comma).Trim('"');   // DisplayIcon: "path,0"
                if (p.EndsWith("qbittorrent.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p)) return p;
            }
            return null;
        }

        // the exe at the start of a command line like "C:\...\qbittorrent.exe" "%1"
        internal static string ExeIn(string cmd)
        {
            cmd = (cmd ?? "").Trim();
            if (cmd.Length == 0) return null;
            if (cmd[0] == '"') { int e = cmd.IndexOf('"', 1); return e > 1 ? cmd.Substring(1, e - 1) : null; }
            int x = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return x > 0 ? cmd.Substring(0, x + 4) : null;
        }

        // one argument, quoted the way Windows programs split their command line
        internal static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"', '&', '^', '|', '<', '>' }) < 0) return a;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in a)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { sb.Append('\\', slashes * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', slashes); sb.Append(c); }
                slashes = 0;
            }
            sb.Append('\\', slashes * 2);
            return sb.Append('"').ToString();
        }

        // what qbittorrent.exe is started with: where to save it (only when you picked a folder in Refill),
        // whether its own "Add torrent" window opens (to pick files, when Refill's "Pick files" switch is on), then the link
        internal static string Arguments(string link, string dir, bool dialog)
        {
            var a = new List<string>();
            if (!string.IsNullOrWhiteSpace(dir)) a.Add("--save-path=" + dir.Trim().TrimEnd('\\', '/'));
            a.Add("--skip-dialog=" + (dialog ? "false" : "true"));
            a.Add(link.Trim());
            return string.Join(" ", a.Select(Quote));
        }

        // hands the link (magnet, .torrent link or .torrent file) to qBittorrent; null when it went, else the reason
        public static string Send(string link, string dir, bool dialog)
        {
            string exe = Find();
            if (exe == null) return "qBittorrent isn't installed.";
            if ((link ?? "").Trim().Trim('"').StartsWith("-")) return "That isn't a torrent link.";   // it would be read as an option
            string args = Arguments(link, dir, dialog);
            try
            {
                if (StartForTest != null) { StartForTest(exe, args); return null; }
                using (Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })) { }
                Log.Write("sent to qBittorrent: " + (Downloads.IsMagnet(link) ? "a magnet" : Path.GetFileName(link)));
                return null;
            }
            catch (Exception ex) { return "qBittorrent didn't start: " + ex.Message; }
        }

        // opens qBittorrent's window (the Open qBittorrent button)
        public static void Open()
        {
            string exe = Find();
            if (exe == null) return;
            try { if (StartForTest != null) StartForTest(exe, ""); else using (Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })) { } }
            catch (Exception ex) { Log.Crash(ex); }
        }
    }
}
