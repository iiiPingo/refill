using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.Win32;

namespace Refill
{
    // One change to the current user's registry (HKCU): set a value, delete a value, or delete a key with everything under it.
    sealed class RegOp
    {
        public string Key = "", Name = "", Value = "";
        public string Do = "set";   // set | number | delvalue | delkey
        public override string ToString() => Do + " " + Key + (Do == "delkey" ? "" : " [" + (Name.Length == 0 ? "(default)" : Name) + "]") + (Do == "set" ? " = " + Value : "");
    }

    // Settings > Downloads > "Make default": Refill opens .torrent files and magnet: links. Everything is written under
    // HKCU (this Windows account only, no admin). Windows 10 and 11 keep the final say in their own Default apps page,
    // so Refill registers itself there and opens that page when Windows hasn't switched yet. Undo puts back what was
    // there before. The plans are worked out from reads only, so the tests check them without touching the registry.
    static class DefaultApp
    {
        public const string TorrentId = "Refill.Torrent", MagnetId = "Refill.Magnet";
        const string Classes = @"Software\Classes\";
        public const string OwnKey = @"Software\Refill";
        public const string CapKey = OwnKey + @"\Capabilities", PrevKey = OwnKey + @"\Previous";
        public const string RegApps = @"Software\RegisteredApplications";
        const string TorrentChoice = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.torrent\UserChoice";
        const string MagnetChoice = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\magnet\UserChoice";
        public const string SettingsPage = "ms-settings:defaultapps?registeredAppUser=Refill";

        // tests: a pretend registry, so nothing real is read or written
        public static Dictionary<string, string> FakeForTest;

        public static string Command(string exe) => "\"" + exe + "\" \"%1\"";
        static string Icon(string exe) => "\"" + exe + "\",0";

        static RegOp Set(string key, string name, string value) => new RegOp { Key = key, Name = name, Value = value };
        static RegOp DelValue(string key, string name) => new RegOp { Key = key, Name = name, Do = "delvalue" };
        static RegOp DelKey(string key) => new RegOp { Key = key, Do = "delkey" };

        // read(key, name) gives a value under HKCU, or null when it isn't there
        public static List<RegOp> MakePlan(string exe, Func<string, string, string> read)
        {
            string cmd = Command(exe), icon = Icon(exe);
            var ops = new List<RegOp>
            {
                Set(Classes + TorrentId, "", "Torrent file"),
                Set(Classes + TorrentId + @"\DefaultIcon", "", icon),
                Set(Classes + TorrentId + @"\shell\open\command", "", cmd),
                Set(Classes + MagnetId, "", "URL:Magnet link"),
                Set(Classes + MagnetId, "URL Protocol", ""),
                Set(Classes + MagnetId + @"\DefaultIcon", "", icon),
                Set(Classes + MagnetId + @"\shell\open\command", "", cmd),
                Set(Classes + @".torrent\OpenWithProgids", TorrentId, ""),
            };

            // remember what was there the first time only, so a second press doesn't remember Refill as "before"
            string oldTorrent = read(Classes + ".torrent", "");
            if (read(PrevKey, "torrent") == null && oldTorrent != TorrentId) ops.Add(Set(PrevKey, "torrent", oldTorrent ?? ""));
            ops.Add(Set(Classes + ".torrent", "", TorrentId));

            string oldMagnet = read(Classes + @"magnet\shell\open\command", "");
            string mine = read(PrevKey, "mymagnet");
            if (read(PrevKey, "magnet") == null && oldMagnet != cmd && oldMagnet != mine) ops.Add(Set(PrevKey, "magnet", oldMagnet ?? ""));
            ops.Add(Set(PrevKey, "mymagnet", cmd));
            ops.Add(Set(Classes + "magnet", "", "URL:Magnet link"));
            ops.Add(Set(Classes + "magnet", "URL Protocol", ""));
            ops.Add(Set(Classes + @"magnet\DefaultIcon", "", icon));
            ops.Add(Set(Classes + @"magnet\shell\open\command", "", cmd));

            // Windows' Default apps page lists Refill from these
            ops.Add(Set(CapKey, "ApplicationName", "Refill"));
            ops.Add(Set(CapKey, "ApplicationDescription", "Sorts your files and downloads them, torrents and magnets included."));
            ops.Add(Set(CapKey, "ApplicationIcon", icon));
            ops.Add(Set(CapKey + @"\FileAssociations", ".torrent", TorrentId));
            ops.Add(Set(CapKey + @"\URLAssociations", "magnet", MagnetId));
            ops.Add(Set(RegApps, "Refill", CapKey));
            return ops;
        }

        // Refill.exe moved: what already points at Refill follows it. Nothing is newly claimed.
        public static List<RegOp> RepointPlan(string exe, Func<string, string, string> read)
        {
            var ops = new List<RegOp>();
            // Default apps' own picture of Refill, there for torrents and for archives alike
            if (read(CapKey, "ApplicationIcon") is string shown && shown != Icon(exe)) ops.Add(Set(CapKey, "ApplicationIcon", Icon(exe)));
            if (read(CapKey + @"\URLAssociations", "magnet") == null) return ops;
            string cmd = Command(exe);
            if (read(Classes + TorrentId + @"\shell\open\command", "") == cmd) return ops;
            ops.Add(Set(Classes + TorrentId + @"\DefaultIcon", "", Icon(exe)));
            ops.Add(Set(Classes + TorrentId + @"\shell\open\command", "", cmd));
            ops.Add(Set(Classes + MagnetId + @"\DefaultIcon", "", Icon(exe)));
            ops.Add(Set(Classes + MagnetId + @"\shell\open\command", "", cmd));
            string mine = read(PrevKey, "mymagnet");
            if (mine != null && read(Classes + @"magnet\shell\open\command", "") == mine)
            {
                ops.Add(Set(PrevKey, "mymagnet", cmd));
                ops.Add(Set(Classes + @"magnet\shell\open\command", "", cmd));
            }
            return ops;
        }

        public static List<RegOp> UndoPlan(Func<string, string, string> read)
        {
            var ops = new List<RegOp>();
            if (read(Classes + ".torrent", "") == TorrentId)
            {
                string prev = read(PrevKey, "torrent");
                ops.Add(string.IsNullOrEmpty(prev) ? DelValue(Classes + ".torrent", "") : Set(Classes + ".torrent", "", prev));
            }
            ops.Add(DelValue(Classes + @".torrent\OpenWithProgids", TorrentId));
            string mine = read(PrevKey, "mymagnet");
            if (mine != null && read(Classes + @"magnet\shell\open\command", "") == mine)
            {
                string prev = read(PrevKey, "magnet");
                ops.Add(string.IsNullOrEmpty(prev) ? DelKey(Classes + "magnet") : Set(Classes + @"magnet\shell\open\command", "", prev));
                // the icon Refill put on magnet links goes with it, when another app takes them back
                string refills = "\"" + mine.Split(new[] { '"' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() + "\",0";
                if (!string.IsNullOrEmpty(prev) && read(Classes + @"magnet\DefaultIcon", "") == refills) ops.Add(DelValue(Classes + @"magnet\DefaultIcon", ""));
            }
            ops.Add(DelKey(Classes + TorrentId));
            ops.Add(DelKey(Classes + MagnetId));
            if (read(CapKey + @"\FileAssociations", ".zip") == null) { ops.Add(DelValue(RegApps, "Refill")); ops.Add(DelKey(OwnKey)); }
            else
            {
                // archives still open in Refill: only the torrent side goes
                ops.Add(DelValue(CapKey + @"\FileAssociations", ".torrent"));
                ops.Add(DelKey(CapKey + @"\URLAssociations"));
                foreach (var name in new[] { "torrent", "magnet", "mymagnet" }) ops.Add(DelValue(PrevKey, name));
            }
            return ops;
        }

        // where things stand: torrent files and magnet links open in Refill, and whether Refill is registered at all
        public static (bool torrent, bool magnet, bool registered) State(string exe, Func<string, string, string> read)
        {
            string cmd = Command(exe);
            string tc = read(TorrentChoice, "ProgId");
            bool torrent = tc != null ? tc == TorrentId : read(Classes + ".torrent", "") == TorrentId;
            string mc = read(MagnetChoice, "ProgId");
            bool magnet = mc == MagnetId || ((mc == null || mc.Equals("magnet", StringComparison.OrdinalIgnoreCase)) && read(Classes + @"magnet\shell\open\command", "") == cmd);
            bool registered = read(CapKey + @"\URLAssociations", "magnet") != null;
            return (torrent, magnet, registered);
        }

        public static string Describe((bool torrent, bool magnet, bool registered) s)
        {
            if (s.torrent && s.magnet) return "Refill opens torrent files and magnet links.";
            if (s.magnet) return "Refill opens magnet links. Torrent files still open in another app.";
            if (s.torrent) return "Refill opens torrent files. Magnet links still open in another app.";
            if (s.registered) return "Refill is set up, but Windows still opens them with another app. Pick Refill in the Windows page that opens with Make default.";
            return "Make Refill the app that opens torrent files and magnet links, like qBittorrent does. Undo puts back what was there.";
        }

        // ------------------------------------------------------------ the real registry (or the pretend one)
        public static string Read(string key, string name)
        {
            if (FakeForTest != null) return FakeForTest.TryGetValue(key + "|" + name, out var v) ? v : null;
            try { using (var k = Registry.CurrentUser.OpenSubKey(key)) return k?.GetValue(name) as string; } catch { return null; }
        }

        // runs a plan; null when it all went in, else what went wrong
        public static string Apply(List<RegOp> ops)
        {
            try
            {
                foreach (var op in ops)
                {
                    if (FakeForTest != null) { ApplyFake(op); continue; }
                    if (op.Do == "set") using (var k = Registry.CurrentUser.CreateSubKey(op.Key)) k.SetValue(op.Name, op.Value, RegistryValueKind.String);
                    else if (op.Do == "number") using (var k = Registry.CurrentUser.CreateSubKey(op.Key)) k.SetValue(op.Name, int.Parse(op.Value), RegistryValueKind.DWord);
                    else if (op.Do == "delvalue") using (var k = Registry.CurrentUser.OpenSubKey(op.Key, true)) k?.DeleteValue(op.Name, false);
                    else Registry.CurrentUser.DeleteSubKeyTree(op.Key, false);
                }
                if (FakeForTest == null) try { Native.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch (Exception hid) { Log.Hidden(hid); }   // SHCNE_ASSOCCHANGED: Explorer reads them again
                return null;
            }
            catch (Exception ex) { Log.Crash(ex); return ex.Message; }
        }

        static void ApplyFake(RegOp op)
        {
            if (op.Do == "set" || op.Do == "number") FakeForTest[op.Key + "|" + op.Name] = op.Value;
            else if (op.Do == "delvalue") FakeForTest.Remove(op.Key + "|" + op.Name);
            else foreach (var k in FakeForTest.Keys.Where(k => k.StartsWith(op.Key + "|", StringComparison.OrdinalIgnoreCase) || k.StartsWith(op.Key + @"\", StringComparison.OrdinalIgnoreCase)).ToList()) FakeForTest.Remove(k);
        }

        public static (bool torrent, bool magnet, bool registered) Now(string exe) => State(exe, Read);

        // Make default: write it all, then hand over to Windows' own page when Windows hasn't switched yet. Returns an error or null.
        public static string Make(string exe, out bool askWindows, bool open = true)
        {
            askWindows = false;
            string err = Apply(MakePlan(exe, Read));
            if (err != null) return err;
            var s = Now(exe);
            if (!(s.torrent && s.magnet))
            {
                askWindows = true;
                if (open && FakeForTest == null) try { Process.Start(new ProcessStartInfo(SettingsPage) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
            }
            return null;
        }

        public static string Undo() => Apply(UndoPlan(Read));
    }
}
