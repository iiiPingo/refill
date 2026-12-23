using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Refill
{
    // ---------------------------------------------------------------- what counts as what on a drive
    static class DiskRules
    {
        public static void Fill(DiskScanner sc, string root, Settings st, List<DiskApp> apps)
        {
            string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
            void Put(string path, DiskCat c)
            {
                if (string.IsNullOrEmpty(path)) return;
                sc.Rules[path.Length > 3 ? path.TrimEnd('\\', '/') : path] = c;
            }
            string windows = F(Environment.SpecialFolder.Windows), home = F(Environment.SpecialFolder.UserProfile);
            bool system = windows.Length > 0 && Paths.Under(windows, root);
            sc.RootCat = system ? DiskCat.Other : DiskCat.Yours;

            foreach (var f in new[] { "pagefile.sys", "hiberfil.sys", "swapfile.sys", "System Volume Information", "Recovery", "Windows.old", "$WinREAgent", "$Windows.~BT", "$Windows.~WS" }) Put(Path.Combine(root, f), DiskCat.Windows);
            Put(Path.Combine(root, "$Recycle.Bin"), DiskCat.Temp);
            foreach (var f in new[] { "Program Files", "Program Files (x86)", "ProgramData" }) Put(Path.Combine(root, f), DiskCat.Apps);
            Put(Path.Combine(root, "XboxGames"), DiskCat.Games);
            Put(Path.Combine(root, "SteamLibrary", "steamapps"), DiskCat.Games);

            if (windows.Length > 0) Put(windows, DiskCat.Windows);
            if (home.Length > 0)
            {
                Put(Path.GetDirectoryName(home), DiskCat.Other);   // other people's folders
                Put(home, DiskCat.Other);
                Put(Path.Combine(home, "AppData"), DiskCat.Apps);
                foreach (var f in new[] { "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music", "OneDrive" }) Put(Path.Combine(home, f), DiskCat.Yours);
                Put(Path.Combine(home, "Saved Games"), DiskCat.Games);
                Put(Path.Combine(home, "Documents", "My Games"), DiskCat.Games);
            }
            foreach (var f in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic }) Put(F(f), DiskCat.Yours);
            if (!string.IsNullOrWhiteSpace(st.FilesRoot)) Put(Paths.Full(st.FilesRoot), DiskCat.Yours);

            foreach (var a in apps)
            {
                var c = a.Game ? DiskCat.Games : DiskCat.Apps;
                if (DiskApps.OwnFolder(a.InstallDir)) Put(a.InstallDir, c);
                foreach (var d in a.DataDirs) Put(d, c);
                if (DiskApps.OwnFolder(a.InstallDir)) sc.Wanted.Add(a.InstallDir.TrimEnd('\\'));
                foreach (var d in a.DataDirs) sc.Wanted.Add(d.TrimEnd('\\'));
            }
            // caches and temp files last: they sit inside folders that count as apps
            foreach (var spec in DiskClean.Specs())
                foreach (var place in spec.Places) Put(place.folder, DiskCat.Temp);
        }
    }

    // ---------------------------------------------------------------- looks running in the background (one per drive). They
    // outlive the page, so leaving Stats or changing zoom doesn't start them over.
    class DriveScan
    {
        public string Root;
        public DiskScanner Scanner = new DiskScanner();
        public CancellationTokenSource Stop = new CancellationTokenSource();
        public volatile bool Running = true;
        public string Error;
    }

    static class DriveScans
    {
        static readonly Dictionary<string, DriveScan> scans = new Dictionary<string, DriveScan>(StringComparer.OrdinalIgnoreCase);

        public static DriveScan Get(string root) { lock (scans) return scans.TryGetValue(root, out var s) ? s : null; }
        public static bool Running(string root) => Get(root)?.Running == true;

        public static List<DiskApp> Apps()
        {
            var apps = DiskApps.Find();
            try { DiskApps.MatchData(apps, DiskApps.DataCandidates(DiskApps.DataRoots())); }
            catch (Exception hid) { Log.Hidden(hid); }
            return apps;
        }

        public static DriveScan Start(string root, Settings st)
        {
            DriveScan scan;
            lock (scans)
            {
                if (scans.TryGetValue(root, out var now) && now.Running) return now;
                scan = scans[root] = new DriveScan { Root = root };
            }
            var t = new Thread(() =>
            {
                try
                {
                    DiskRules.Fill(scan.Scanner, root, st, Apps());
                    var res = scan.Scanner.Run(root, DateTime.UtcNow, scan.Stop.Token);
                    var d = new DriveInfo(root);
                    res.Total = d.TotalSize; res.Free = d.TotalFreeSpace;
                    DiskStore.Save(res);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Crash(ex); scan.Error = ex.Message; }
                finally { scan.Running = false; }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Refill drive scan" };
            t.Start();
            return scan;
        }

        static readonly string[] CloudNames = { "google drive", "onedrive", "dropbox", "icloud", "pcloud", "nextcloud" };

        // Google Drive, OneDrive and the like mount as a drive but answer with this PC's own disk: walking one or drawing
        // its "used" space would only repeat C:. Told by the name, or by a FAT32 "disk" exactly as big and as full as C:.
        public static bool LooksCloud(string label, string format, long total, long free, long systemTotal, long systemFree, bool system)
        {
            if (system) return false;
            string l = (label ?? "").ToLowerInvariant();
            if (CloudNames.Any(n => l.Contains(n)) || l == "box" || l == "mega") return true;
            return string.Equals(format, "FAT32", StringComparison.OrdinalIgnoreCase) && total > 0 && total == systemTotal && Math.Abs(free - systemFree) < (1L << 30);
        }

        public static bool IsCloud(DriveInfo d)
        {
            try
            {
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                string sysRoot = windows.Length > 0 ? Path.GetPathRoot(windows) : null;
                if (string.IsNullOrEmpty(sysRoot) || string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase)) return false;
                var sys = new DriveInfo(sysRoot);
                return LooksCloud(d.VolumeLabel, d.DriveFormat, d.TotalSize, d.TotalFreeSpace, sys.TotalSize, sys.TotalFreeSpace, false);
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        // the drives worth a page: the fixed ones
        public static List<DriveInfo> Drives()
        {
            try { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0).ToList(); }
            catch (Exception hid) { Log.Hidden(hid); return new List<DriveInfo>(); }
        }

        public static string Name(DriveInfo d)
        {
            string label = "";
            try { label = d.VolumeLabel; } catch (Exception hid) { Log.Hidden(hid); }
            string letter = d.Name.TrimEnd('\\');
            return (label.Length > 0 ? label : "Local disk") + " (" + letter + ")";
        }
    }
}
