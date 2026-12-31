using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace Refill
{
    // 3.3.0: what a new user picks, held until Finish. It is a copy: closing Setup halfway leaves nothing behind.
    // The things kept outside settings.ini are null until he touches them.
    sealed class SetupChoices
    {
        public readonly Settings St;
        public bool? Claude, Archives, Torrents, Latest, Picker;
        internal readonly bool WasStartup, WasExplorer;

        // a fresh install starts from today's defaults (Quick setup is exactly this), "Run setup again" from what he has now
        public SetupChoices(string root = null)
        {
            St = Settings.Load();
            WasStartup = St.StartWithWindows; WasExplorer = St.Cv.On && St.Cv.Explorer;
            if (Setup.Waiting(St)) St.FilesRoot = root ?? Paths.DefaultFilesRoot;
        }
    }

    static class Setup
    {
        // No files folder yet: nobody has been through Setup. Everything that sorts already asks for that folder, and older
        // installs and restored backups have it, so this needs no key of its own in settings.ini.
        public static bool Waiting(Settings st) => string.IsNullOrWhiteSpace(st.FilesRoot);

        // what Finish changes in Windows; tests put their own here
        internal sealed class Doors
        {
            public Action<bool> Startup = Watcher.SyncStartup;
            public Action<bool> Explorer = on => ExplorerMenu.Set(on, Application.ExecutablePath);
            public Func<bool, string> Claude = on =>
            {
                var now = on ? ClaudeLink.Connect(Application.ExecutablePath) : ClaudeLink.Disconnect(Application.ExecutablePath);
                return ClaudeLink.Says(now);
            };
            public bool AskWindows;   // Windows wants him to pick Refill on its own page: opened once, for both kinds
            public Func<bool, Doors, string> Archives = (on, d) =>
            {
                if (!on) return ArchiveShell.Undo();
                string err = ArchiveShell.Make(Application.ExecutablePath, out bool ask, false); d.AskWindows |= ask; return err;
            };
            public Func<bool, Doors, string> Torrents = (on, d) =>
            {
                if (!on) return DefaultApp.Undo();
                string err = DefaultApp.Make(Application.ExecutablePath, out bool ask, false); d.AskWindows |= ask; return err;
            };
            public Action OpenWindowsPage = () => Process.Start(new ProcessStartInfo(DefaultApp.SettingsPage) { UseShellExecute = true })?.Dispose();
            public Action Watch = () => { Watcher.EnsureRunning(); Native.TellChanged(); };   // one that runs already reads the settings again
        }

        // The one moment anything happens: the folder, what is in Downloads now (it stays there), settings.ini in one save, then
        // Windows. Returns null, or why nothing was done. notes: extras that didn't work; the rest is in place.
        public static string Finish(SetupChoices c, Snapshot snap, out List<string> notes, Doors doors = null)
        {
            var said = notes = new List<string>();
            doors = doors ?? new Doors();
            bool first = false;
            try
            {
                DataFile.Locked("Local\\Refill.FirstRun.v1", 15000, () =>
                {
                    first = Waiting(Settings.Load());
                    c.St.FilesRoot = Paths.Full(c.St.FilesRoot);
                    Directory.CreateDirectory(c.St.FilesRoot);
                    // before the settings: the watcher sorts from the moment it reads those. Taken again on a first setup, even over a
                    // list from an older install, so files that came in since stay too
                    foreach (var w in c.St.WatchedFolders())
                        if (first || !snap.Has(w))
                            try { snap.Take(w); } catch (Exception ex) when (!snap.Has(w)) { Log.Crash(ex); }   // a folder that can't be read: nothing in it is sorted until it was looked at
                    if (first) c.St.NewsSeen = Application.ProductVersion;   // a first install has nothing "new"
                    c.St.Save();
                    return true;
                });
            }
            catch (Exception ex) { Log.Crash(ex); return ex.Message; }
            Log.Write((first ? "set up: sorting into " : "setup run again: ") + c.St.FilesRoot);

            void Do(string what, Func<string> act)
            {
                string err;
                try { err = act(); } catch (Exception ex) { Log.Crash(ex); err = ex.Message; }
                if (!string.IsNullOrEmpty(err)) said.Add(what + ": " + err);
            }
            bool explorer = c.St.Cv.On && c.St.Cv.Explorer;
            if (first || c.St.StartWithWindows != c.WasStartup) Do("Start with Windows", () => { doors.Startup(c.St.StartWithWindows); return null; });
            if (explorer != c.WasExplorer) Do("Explorer's menu", () => { doors.Explorer(explorer); return null; });
            if (c.Archives is bool arc) Do("Archives", () => doors.Archives(arc, doors));
            if (c.Torrents is bool tor) Do("Torrents", () => doors.Torrents(tor, doors));
            if (c.Claude is bool cl) Do("Claude", () => doors.Claude(cl));
            if (c.Latest is bool lt) Do("Latest files", () => { var f = FindSettings.Load(); f.Latest = lt; f.Save(); return null; });   // before Sorting: the watcher takes the key then
            if (c.Picker is bool pb) Do("File windows", () => { var f = FindSettings.Load(); f.Picker = pb; f.Save(); return null; });
            if (doors.AskWindows) Do("Windows' page", () => { doors.OpenWindowsPage(); return null; });
            Do("Sorting", () => { doors.Watch(); return null; });
            return null;
        }

        // Restore from Setup: the backup goes in as Refill closes and opens again by itself. Null, or why not
        public static string Restore(string zip)
        {
            string err = Backup.Prepare(zip);
            if (err != null) return err;
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--reopen") { UseShellExecute = false })?.Dispose(); }
            catch (Exception ex) { Log.Crash(ex); return "Close Refill and open it again to finish."; }   // the backup is ready either way
            Native.PostMessage(Native.HWND_BROADCAST, Native.WM_EXIT, IntPtr.Zero, IntPtr.Zero);
            return null;
        }

        // A backup was just put in, maybe on a new PC. What it says about Windows wins: the usual look at the real startup entry
        // would find none there and turn "Start with Windows" off.
        public static void AfterRestore(Settings st, Doors doors = null)
        {
            if (Waiting(st)) return;
            doors = doors ?? new Doors();
            try { doors.Startup(st.StartWithWindows); } catch (Exception ex) { Log.Crash(ex); }
            try { if (!Paths.Trial) doors.Explorer(st.Cv.On && st.Cv.Explorer); } catch (Exception ex) { Log.Crash(ex); }
        }

        // The watcher was started first (Minibar, a magnet, Claude): it says so once, ever, and is quiet after that
        static string ToldFile => Path.Combine(Paths.DataDir, "setup-told.txt");
        public static bool TellOnce(Settings st, bool windowOpen)
        {
            if (!Waiting(st) || windowOpen || File.Exists(ToldFile)) return false;
            try { Directory.CreateDirectory(Paths.DataDir); File.WriteAllText(ToldFile, "Refill said once that it is ready to set up."); return true; }
            catch (Exception ex) { Log.Hidden(ex); return false; }   // can't be noted: rather quiet than at every start
        }
    }
}
