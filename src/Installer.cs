using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace Refill
{
    // What Refill-Setup does to the PC, and what "Refill.exe --uninstall" takes back. For this Windows account only, no admin:
    //   the folder          Refill.exe, Refill.exe.config, README.txt
    //   two shortcuts       Refill.lnk in the Start menu and on the desktop
    //   Apps list           HKCU ...\Uninstall\Refill
    // Settings and history live in %APPDATA%\Refill, where every copy of Refill finds them, so installing never touches them.
    static class Installer
    {
        public const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Refill", ExeName = "Refill.exe";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        static readonly string[] Ours = { ExeName, ExeName + ".config", "README.txt" };
        static readonly string[] Ends = { "", Updater.OldEnd, Updater.NewEnd, ".didnt-open" };

        // how Windows is reached; tests put their own folders here
        internal sealed class Doors
        {
            public string StartMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs), Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            public string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Refill");   // where Minibar puts it too
            public Func<List<string>> Running = RunningCopies;
            public Updater.ApplyDoors App = new Updater.ApplyDoors { LockMs = 60000 };
            public Func<List<string>> ClaudeUses = () => ClaudeLink.Commands().commands;
            public Action<string> Claude = exe => ClaudeLink.Connect(exe);
            public Func<string, string> Recycle = dir => Native.Recycle(dir) ? null : Native.LastRecycleWhy ?? "Windows didn't move it to the Recycle Bin.";
            public string StartLink => Path.Combine(StartMenu, "Refill.lnk");
            public string DesktopLink => Path.Combine(Desktop, "Refill.lnk");
        }

        internal sealed class Choice { public string Dir; public bool Desktop = true, StartMenu = true, Startup = true; }

        internal static bool Same(string a, string b)
        {
            try { return !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return false; }
        }

        // the Refill an installer put here, or null
        public static string InstalledExe()
        {
            string dir = DefaultApp.Read(Key, "InstallLocation");
            if (string.IsNullOrWhiteSpace(dir)) return null;
            try { string exe = Path.Combine(dir, ExeName); return File.Exists(exe) ? exe : null; } catch (ArgumentException) { return null; }
        }
        public static bool IsInstalled(string exe) => Same(exe, InstalledExe());

        internal static string VersionOf(string exe)
        {
            try { var v = FileVersionInfo.GetVersionInfo(exe); return v.ProductName == "Refill" ? v.FileVersion : null; }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException) { return null; }
        }

        // after an update, by Refill itself or by Minibar: the Apps list says the right version
        public static void SyncVersion(string exe, string version)
        {
            if (!IsInstalled(exe) || DefaultApp.Read(Key, "DisplayVersion") == version) return;
            DefaultApp.Apply(new List<RegOp> { new RegOp { Key = Key, Name = "DisplayVersion", Value = version } });
        }

        // an old unzipped copy was opened, but Refill is installed: the installed one opens instead, so there is only ever one
        internal static string HandOver(string exe, string mine)
        {
            string there = InstalledExe();
            if (there == null || Same(there, exe)) return null;
            string v = VersionOf(there);
            return v == null || UpdateCheck.Newer(mine, v) ? null : there;
        }

        // ------------------------------------------------------------ before
        // the folder he picked, or one called Refill inside it
        public static string PlaceFor(string picked)
        {
            string name = Path.GetFileName(picked.TrimEnd('\\', '/'));
            return name.Equals("Refill", StringComparison.OrdinalIgnoreCase) || File.Exists(Path.Combine(picked, ExeName)) && VersionOf(Path.Combine(picked, ExeName)) != null ? picked : Path.Combine(picked, "Refill");
        }

        public static Choice Start(Doors d)
        {
            var st = Settings.Load(); string there = InstalledExe();
            var c = new Choice { Dir = there != null ? Path.GetDirectoryName(there) : d.Home };
            if (!Setup.Waiting(st)) c.Startup = DefaultApp.Read(RunKey, "Refill") != null && !StartupOff();
            else c.Startup = st.StartWithWindows;
            if (there != null) { c.Desktop = File.Exists(d.DesktopLink); c.StartMenu = File.Exists(d.StartLink); }
            return c;
        }
        static bool StartupOff()
        {
            if (DefaultApp.FakeForTest != null) return false;
            try { using (var a = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ApprovedKey)) return Watcher.ApprovedOff(a?.GetValue("Refill") as byte[]); }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        // null, or why Refill can't go there
        internal static string Refuse(string dir, string version)
        {
            string full;
            try { full = Path.GetFullPath(dir); if (!Path.IsPathRooted(dir)) return "Pick a whole folder path."; }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return "That folder name doesn't work. Pick another one."; }
            if (Updater.InTemp(full) && !Updater.InTempForTest) return "Windows empties that folder by itself. Pick another one.";
            if (Same(full, Paths.DataDir) || Paths.DataDir.StartsWith(full.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || full.StartsWith(Paths.DataDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return "Refill keeps your settings in that folder. Pick another one.";
            string exe = Path.Combine(full, ExeName);
            try
            {
                if (Directory.Exists(full) && !File.Exists(exe) && Directory.EnumerateFileSystemEntries(full).Any(f => !Known(Path.GetFileName(f)) || Path.GetFileName(f) == "README.txt" && !File.Exists(exe + ".config")))
                    return "There are other things in that folder. Pick an empty one.";
            }
            catch (UnauthorizedAccessException) { return "Windows doesn't let you write in that folder. Pick another one."; }
            string has = File.Exists(exe) ? VersionOf(exe) : null;
            if (File.Exists(exe) && has == null) return "Another program is in that folder. Pick an empty one.";
            if (has != null && UpdateCheck.Newer(has, version)) return "A newer Refill, " + Updater.Short(has) + ", is already there.";
            return null;
        }
        static bool Known(string name) => Ours.Any(o => Ends.Any(e => name.Equals(o + e, StringComparison.OrdinalIgnoreCase)) || name.StartsWith(o + Updater.OldEnd + "-", StringComparison.OrdinalIgnoreCase));

        // ------------------------------------------------------------ install
        internal sealed class Done { public string Error, Exe; public List<string> Old = new List<string>(); }

        // files: the three Refill is made of. Either all of it is in, or nothing changed
        public static Done Install(Choice c, IDictionary<string, byte[]> files, string version, Doors d, Action<string> says)
        {
            var res = new Done();
            res.Error = Refuse(c.Dir, version); if (res.Error != null) return res;
            string dir = Path.GetFullPath(c.Dir), exe = res.Exe = Path.Combine(dir, ExeName);
            if (!files.ContainsKey(ExeName)) { res.Error = "This setup file is damaged. Download it again."; return res; }
            bool madeDir = false; var put = new List<string>(); var fresh = new List<string>();
            using (var m = new Mutex(false, d.App.Mutex))
            {
                bool mine; try { mine = m.WaitOne(d.App.LockMs); } catch (AbandonedMutexException) { mine = true; }
                if (!mine) { res.Error = "Minibar is updating something right now. Try again in a moment."; return res; }
                try
                {
                    res.Old = OldCopies(exe, d);
                    says("Copying");
                    madeDir = !Directory.Exists(dir); Directory.CreateDirectory(dir);
                    foreach (var name in Ours.Where(files.ContainsKey).Reverse())   // the exe last
                    {
                        string to = Path.Combine(dir, name); fresh.Add(to + Updater.NewEnd);
                        using (var f = new FileStream(to + Updater.NewEnd, FileMode.Create, FileAccess.Write)) { f.Write(files[name], 0, files[name].Length); f.Flush(true); }
                    }
                    if (VersionOf(exe + Updater.NewEnd) == null) throw new InvalidDataException("This setup file is damaged. Download it again.");
                    if (!d.App.Closed())
                    {
                        says("Closing the Refill that is open");
                        d.App.Close();
                        if (!Updater.Wait(d.App.Closed, d.App.CloseMs)) throw new InvalidDataException("Refill is still open and working. Let it finish, or close it, and try again.");
                    }
                    says("Installing");
                    foreach (var f in fresh) { string to = f.Substring(0, f.Length - Updater.NewEnd.Length); Updater.Swap(to); put.Add(to); }
                }
                catch (Exception ex)
                {
                    if (!(ex is InvalidDataException)) Log.Crash(ex);
                    Updater.PutBack(put); Updater.Clean(fresh);
                    if (madeDir) try { Directory.Delete(dir); } catch (Exception hid) { Log.Hidden(hid); }
                    res.Error = ex is InvalidDataException ? ex.Message : Updater.Full(ex) ? "The drive is full. Free some space and try again." : "Windows didn't let it write in " + dir + ". Pick another folder.";
                    return res;
                }
                finally { try { m.ReleaseMutex(); } catch (Exception hid) { Log.Hidden(hid); } }
            }
            // Refill is in. What follows makes it easy to reach; none of it can undo that
            void Try(Action act) { try { act(); } catch (Exception ex) { Log.Crash(ex); } }
            Try(() => Register(exe, version, files.Values.Sum(b => (long)b.Length)));
            Try(() => Link(d.StartLink, exe, c.StartMenu)); Try(() => Link(d.DesktopLink, exe, c.Desktop));
            Try(() =>
            {
                var st = Settings.Load();
                if (Setup.Waiting(st)) { if (st.StartWithWindows != c.Startup) { st.StartWithWindows = c.Startup; st.Save(); } return; }   // Setup shows it, and does it at Finish
                var ops = new List<RegOp> { c.Startup ? new RegOp { Key = RunKey, Name = "Refill", Value = "\"" + exe + "\" --watch" } : new RegOp { Key = RunKey, Name = "Refill", Do = "delvalue" } };
                if (c.Startup && StartupOff()) ops.Add(new RegOp { Key = ApprovedKey, Name = "Refill", Do = "delvalue" });
                DefaultApp.Apply(ops);
            });
            // Claude keeps the path of the copy it was connected to
            Try(() => { if (d.ClaudeUses().Any(x => x != null && res.Old.Any(o => Same(o, RemoveRefill.Program(x))))) d.Claude(exe); });
            return res;
        }

        static void Register(string exe, string version, long bytes)
        {
            string dir = Path.GetDirectoryName(exe);
            RegOp S(string n, string v) => new RegOp { Key = Key, Name = n, Value = v };
            RegOp N(string n, long v) => new RegOp { Key = Key, Name = n, Value = v.ToString(System.Globalization.CultureInfo.InvariantCulture), Do = "number" };
            DefaultApp.Apply(new List<RegOp>
            {
                S("DisplayName", "Refill"), S("DisplayVersion", version), S("Publisher", "Pingo"), S("DisplayIcon", "\"" + exe + "\",0"), S("InstallLocation", dir),
                S("UninstallString", "\"" + exe + "\" --uninstall"), S("QuietUninstallString", "\"" + exe + "\" --uninstall --quiet"),
                S("URLInfoAbout", "https://github.com/iiiPingo/refill"), S("InstallDate", DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)),
                N("NoModify", 1), N("NoRepair", 1), N("EstimatedSize", Math.Max(1, bytes / 1024)),
            });
        }

        // wanted: made, or pointed here from an older Refill. Not wanted: taken away only when it is Refill's
        static void Link(string lnk, string exe, bool wanted)
        {
            string to = File.Exists(lnk) ? Target(lnk) : null;
            bool ours = to != null && (Same(to, exe) || VersionOf(to) != null || RemoveRefill.Mine(to, exe));
            if (wanted) { if (to == null || ours) { Directory.CreateDirectory(Path.GetDirectoryName(lnk)); SystemState.MakeShortcut(lnk, exe); } }
            else if (ours) File.Delete(lnk);
        }

        internal static string Target(string lnk)
        {
            object shell = null, sc = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                sc = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                return Environment.ExpandEnvironmentVariables(sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null) as string ?? "");
            }
            catch (Exception hid) { Log.Hidden(hid); return ""; }
            finally { foreach (var o in new[] { sc, shell }) if (o != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(o); }
        }

        // other Refills on this PC, as far as Windows leads to them: said at the end, never deleted
        static List<string> OldCopies(string exe, Doors d)
        {
            var maybe = new List<string> { RemoveRefill.Program(DefaultApp.Read(RunKey, "Refill")), RemoveRefill.Program(DefaultApp.Read(@"Software\Classes\*\shell\RefillConvert\command", "")), InstalledExe() };
            maybe.AddRange(d.Running());
            maybe.AddRange(d.ClaudeUses().Where(x => x != null).Select(RemoveRefill.Program));   // a copy only Claude still points to
            maybe.AddRange(new[] { d.StartLink, d.DesktopLink }.Where(File.Exists).Select(Target));
            return maybe.Where(p => !string.IsNullOrEmpty(p) && !Same(p, exe) && File.Exists(p) && VersionOf(p) != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        static List<string> RunningCopies()
        {
            var res = new List<string>();
            foreach (var p in Process.GetProcesses())
                using (p)
                    try { if (p.ProcessName.StartsWith("Refill", StringComparison.OrdinalIgnoreCase) && Updater.PathOf(p.Id) is string path && !path.StartsWith(Updater.Dir, StringComparison.OrdinalIgnoreCase)) res.Add(path); }
                    catch (InvalidOperationException hid) { Log.Hidden(hid); }   // it ended meanwhile
            return res;
        }

        // ------------------------------------------------------------ uninstall
        // Remove Refill's own steps for Windows, then the shortcuts, the entry in the Apps list and the program.
        // failed: what stayed, in words. leftover: the files that go once this process has ended
        internal static (string error, List<string> failed, List<string> leftover) Uninstall(string exe, bool data, RemoveRefill.Doors windows, Doors d, Action<string> says)
        {
            var failed = new List<string>(); var later = new List<string>();
            using (var m = new Mutex(false, d.App.Mutex))
            {
                bool mine; try { mine = m.WaitOne(d.App.LockMs); } catch (AbandonedMutexException) { mine = true; }
                if (!mine) return ("Minibar is updating something right now. Try again in a moment.", failed, later);
                try
                {
                    if (d.App.Working()) return ("Refill is still packing or unpacking an archive. Let it finish and try again.", failed, later);
                    if (!d.App.Closed())
                    {
                        says("Closing Refill");
                        d.App.Close();
                        if (!Updater.Wait(d.App.Closed, d.App.CloseMs)) return ("Refill is still finishing something. Try again in a moment.", failed, later);
                    }
                    says("Removing");
                    var groups = RemoveRefill.Look(windows).Select(x => x.Group).Distinct().ToList();
                    failed.AddRange(RemoveRefill.Run(windows, groups).Failed);
                    try { var st = Settings.Load(); if (!data && !Setup.Waiting(st)) { RemoveRefill.TurnOff(st, groups); st.Save(); } } catch (Exception ex) { Log.Crash(ex); }

                    foreach (var lnk in new[] { d.StartLink, d.DesktopLink })
                        try { if (File.Exists(lnk) && Same(Target(lnk), exe)) File.Delete(lnk); }
                        catch (Exception ex) { Log.Crash(ex); failed.Add("A shortcut: " + ex.Message); }
                    if (DefaultApp.Apply(new List<RegOp> { new RegOp { Key = Key, Do = "delkey" } }) is string err) failed.Add("The Apps list: " + err);

                    // only files Refill brought, by name. Anything else in the folder is somebody's, and keeps it
                    string dir = Path.GetDirectoryName(exe);
                    foreach (var f in Ours.SelectMany(o => Ends.Select(e => Path.Combine(dir, o + e)).Concat(Updater.Asides(Path.Combine(dir, o)))).Where(File.Exists).ToList())
                        try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { later.Add(f); }
                    if (later.Count == 0) try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch (Exception hid) { Log.Hidden(hid); }

                    if (data && Directory.Exists(Paths.DataDir) && d.Recycle(Paths.DataDir) is string why) failed.Add("Settings and history: " + why + "\n" + Paths.DataDir);
                    else if (!data) Updater.Leave();
                }
                finally { try { m.ReleaseMutex(); } catch (Exception hid) { Log.Hidden(hid); } }
            }
            return (null, failed, later);
        }

        // the running exe can't delete itself: a hidden command prompt does it a moment later. The paths go in as variables, never as words of the command
        internal static Process CleanUp(string dir, List<string> files)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() };
            var steps = new List<string>();
            for (int i = 0; i < files.Count; i++)
            {
                string f = "\"%REFILL_GONE" + i + "%\"";
                psi.EnvironmentVariables["REFILL_GONE" + i] = files[i];
                steps.Add("(for /l %i in (1,1,30) do @if exist " + f + " (del /f /q " + f + " 2>nul & if exist " + f + " ping -n 2 127.0.0.1 >nul))");
            }
            psi.EnvironmentVariables["REFILL_DIR"] = dir;
            psi.Arguments = "/d /v:off /s /c \"" + string.Join(" & ", steps) + " & rmdir \"%REFILL_DIR%\" 2>nul\"";
            return Process.Start(psi);
        }

        // "Refill.exe --uninstall", from Windows' Apps list or from Settings
        public static int UninstallMain(string exe, bool quiet)
        {
            var d = new Doors(); var windows = new RemoveRefill.Doors { Exe = exe };
            float s = UiScale();
            if (!IsInstalled(exe)) { if (!quiet) DarkDialog.Tell(null, "Refill isn't installed", "This copy only sits in its folder, so there is nothing to uninstall. Settings, General, Remove Refill takes out what it added to Windows.", s); return 1; }
            bool data = false;
            if (!quiet)
                using (var ask = new UninstallBox(RemoveRefill.Look(windows), s) { StartPosition = FormStartPosition.CenterScreen, ShowInTaskbar = true })
                { if (ask.ShowDialog() != DialogResult.OK) return 1; data = ask.Data; }
            var (error, failed, later) = Uninstall(exe, data, windows, d, x => { });
            if (error != null) { if (!quiet) DarkDialog.Tell(null, "Refill wasn't removed", error, s); return 1; }
            string left = data ? "Your files and folders are where they were." : "Your files and folders are where they were. Your settings and history are kept for next time.";
            End(quiet ? (Action)null : () => DarkDialog.Tell(null, failed.Count > 0 ? "Refill is gone, but not all of it" : "Refill is gone", (failed.Count > 0 ? string.Join("\n", failed) + "\n\n" : "") + left, s),
                later.Count == 0 ? (Action)null : () => CleanUp(Path.GetDirectoryName(exe), later)?.Dispose());
            return failed.Count > 0 ? 2 : 0;
        }
        // this exe runs until the message is closed, and the cleaning up only tries for half a minute: the message comes first
        internal static void End(Action tell, Action clean) { try { tell?.Invoke(); } finally { clean?.Invoke(); } }
        internal static float UiScale() { using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; }
    }

    // one question: what goes, what stays, and the one thing he may add
    sealed class UninstallBox : DarkDialog
    {
        readonly TickRow data;
        public bool Data => data.On;
        internal TickRow TickForTest => data;
        internal readonly string SaysForTest;
        static string Says(List<RemoveRefill.Step> steps)
        {
            string left = string.Join("\n", steps.Where(x => x.Other != null).Select(x => "Left as it is, not this Refill's: " + x.Name + " (" + x.Other + ")"));
            return "Refill goes, with its shortcuts and everything it added to Windows.\n\nAll your files and folders stay where they are." + (left.Length > 0 ? "\n\n" + left : "");
        }
        static int High(string text, float s)
        {
            using (var f = Theme.Body(10f)) return (int)Math.Ceiling(TextRenderer.MeasureText(text, f, new System.Drawing.Size((int)Math.Round(406 * s), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height / s) + 4;
        }
        public UninstallBox(List<RemoveRefill.Step> steps, float s) : base("Uninstall Refill", s, 58 + High(Says(steps), s) + 12 + 30 + 20 + 32 + 22)
        {
            SaysForTest = Says(steps); int high = High(SaysForTest, s);
            Controls.Add(new SLabel { Text = SaysForTest, Font = Theme.Body(10f), ForeColor = Theme.Sub, Location = new System.Drawing.Point(S(24), S(58)), Size = new System.Drawing.Size(S(412), S(high)), BackColor = Theme.Bg, UseMnemonic = false });
            data = new TickRow("Remove my settings and history too", s) { On = false, Location = new System.Drawing.Point(S(24), S(58 + high + 12)), Size = new System.Drawing.Size(S(412), S(30)), BackColor = Theme.Bg };
            Controls.Add(data);
            Buttons("Uninstall", "Cancel", S(58 + high + 12 + 30 + 20));
        }
    }
}
