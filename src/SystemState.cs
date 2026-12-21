using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace Refill
{
    // Which programs are running, start with Windows, or have a shortcut. Exes in any of these lists are never moved.
    // Each list is a set of full paths (case-insensitive). Startup and shortcut lists are cached for a minute.
    class SystemState
    {
        public Func<IEnumerable<string>> RunningSource = RunningNow;
        public Func<IEnumerable<string>> StartupSource = StartupEntries;
        public Func<IEnumerable<string>> ShortcutSource = () => ShortcutTargets(DefaultShortcutDirs());
        public TimeSpan CacheFor = TimeSpan.FromSeconds(60);

        HashSet<string> startup, shortcuts;
        DateTime startupAt, shortcutsAt;
        readonly object gate = new object();

        static HashSet<string> Set(IEnumerable<string> items) =>
            new HashSet<string>((items ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(Paths.Full), StringComparer.OrdinalIgnoreCase);

        public bool IsRunning(string exe)
        {
            try { return Set(RunningSource()).Contains(Paths.Full(exe)); } catch { return true; }   // can't tell: treat as running
        }

        public bool StartsWithWindows(string exe)
        {
            lock (gate)
            {
                if (startup == null || DateTime.UtcNow - startupAt > CacheFor) { try { startup = Set(StartupSource()); } catch { startup = new HashSet<string>(); } startupAt = DateTime.UtcNow; }
                return startup.Contains(Paths.Full(exe));
            }
        }

        public bool HasShortcut(string exe)
        {
            lock (gate)
            {
                if (shortcuts == null || DateTime.UtcNow - shortcutsAt > CacheFor) { try { shortcuts = Set(ShortcutSource()); } catch { shortcuts = new HashSet<string>(); } shortcutsAt = DateTime.UtcNow; }
                return shortcuts.Contains(Paths.Full(exe));
            }
        }

        public void Forget() { lock (gate) { startup = shortcuts = null; } }

        // ---------------------------------------------------------------- running processes
        public static IEnumerable<string> RunningNow()
        {
            var list = new List<string>();
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                    if (h == IntPtr.Zero) continue;
                    try
                    {
                        var sb = new StringBuilder(1024); int len = sb.Capacity;
                        if (Native.QueryFullProcessImageName(h, 0, sb, ref len)) list.Add(sb.ToString(0, len));
                    }
                    finally { Native.CloseHandle(h); }
                }
                catch (Exception hid) { Log.Hidden(hid); }
                finally { p.Dispose(); }
            }
            return list;
        }

        // ---------------------------------------------------------------- start with Windows
        public static IEnumerable<string> StartupEntries()
        {
            var list = new List<string>();
            var keys = new[]
            {
                (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run"),
                (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
                (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run"),
                (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
                (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
                (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce"),
            };
            foreach (var (root, path) in keys)
            {
                try
                {
                    using (var k = root.OpenSubKey(path))
                        if (k != null)
                            foreach (var n in k.GetValueNames())
                            {
                                string exe = ExeFromCommand(k.GetValue(n) as string);
                                if (exe != null) list.Add(exe);
                            }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            var dirs = new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) };
            list.AddRange(ShortcutTargets(dirs));
            foreach (var d in dirs)
                try { if (Directory.Exists(d)) list.AddRange(Directory.GetFiles(d, "*.exe")); } catch (Exception hid) { Log.Hidden(hid); }
            list.AddRange(LogonTasks());
            return list;
        }

        // "C:\x\a.exe" --tray   /   C:\x\a.exe -b   /   %LOCALAPPDATA%\x\a.exe
        public static string ExeFromCommand(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return null;
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            string exe;
            if (cmd[0] == '"')
            {
                int end = cmd.IndexOf('"', 1);
                exe = end > 1 ? cmd.Substring(1, end - 1) : cmd.Trim('"');
            }
            else
            {
                int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                exe = i > 0 ? cmd.Substring(0, i + 4) : cmd.Split(' ')[0];
            }
            try { return Path.IsPathRooted(exe) ? Path.GetFullPath(exe) : null; } catch { return null; }
        }

        // logon / boot tasks in Task Scheduler (late-bound COM, so no interop assembly is needed)
        static IEnumerable<string> LogonTasks()
        {
            var list = new List<string>();
            object svc = null;
            try
            {
                var t = Type.GetTypeFromProgID("Schedule.Service");
                if (t == null) return list;
                svc = Activator.CreateInstance(t);
                Call(svc, "Connect");
                var root = Call(svc, "GetFolder", "\\");
                Walk(root, list, 0);
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return list;
        }

        static void Walk(object folder, List<string> list, int depth)
        {
            if (folder == null || depth > 8) return;
            try
            {
                var tasks = Call(folder, "GetTasks", 1);   // TASK_ENUM_HIDDEN
                int n = (int)Get(tasks, "Count");
                for (int i = 1; i <= n; i++)
                {
                    try
                    {
                        var task = Get(tasks, "Item", i);
                        if (!(bool)Get(task, "Enabled")) continue;
                        var def = Get(task, "Definition");
                        var triggers = Get(def, "Triggers");
                        bool atLogon = false;
                        int tn = (int)Get(triggers, "Count");
                        for (int j = 1; j <= tn && !atLogon; j++)
                        {
                            int type = (int)Get(Get(triggers, "Item", j), "Type");
                            atLogon = type == 9 || type == 8;      // LOGON, BOOT
                        }
                        if (!atLogon) continue;
                        var actions = Get(def, "Actions");
                        int an = (int)Get(actions, "Count");
                        for (int j = 1; j <= an; j++)
                        {
                            var a = Get(actions, "Item", j);
                            if ((int)Get(a, "Type") != 0) continue;   // TASK_ACTION_EXEC
                            string exe = ExeFromCommand("\"" + ((Get(a, "Path") as string) ?? "").Trim('"') + "\"");
                            if (exe != null) list.Add(exe);
                        }
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            try
            {
                var subs = Call(folder, "GetFolders", 0);
                int n = (int)Get(subs, "Count");
                for (int i = 1; i <= n; i++) try { Walk(Get(subs, "Item", i), list, depth + 1); } catch (Exception hid) { Log.Hidden(hid); }
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        static object Call(object o, string name, params object[] args) =>
            o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
        static object Get(object o, string name, params object[] args) =>
            o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, args);

        // ---------------------------------------------------------------- shortcuts
        public static IEnumerable<string> DefaultShortcutDirs()
        {
            string ql = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch");
            return new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
                ql,   // includes User Pinned\TaskBar and StartMenu
            };
        }

        public static IEnumerable<string> ShortcutTargets(IEnumerable<string> dirs)
        {
            var list = new List<string>();
            object shell = null;
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return list;
                shell = Activator.CreateInstance(t);
                foreach (var d in dirs.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase))
                    foreach (var lnk in Files(d, "*.lnk", 6))
                    {
                        try
                        {
                            var sc = Call(shell, "CreateShortcut", lnk);
                            string target = Get(sc, "TargetPath") as string;
                            if (!string.IsNullOrEmpty(target)) list.Add(Environment.ExpandEnvironmentVariables(target));
                            System.Runtime.InteropServices.Marshal.ReleaseComObject(sc);
                        }
                        catch (Exception hid) { Log.Hidden(hid); }
                    }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            finally { if (shell != null) try { System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); } catch (Exception hid) { Log.Hidden(hid); } }
            return list;
        }

        static IEnumerable<string> Files(string dir, string pattern, int depth)
        {
            var list = new List<string>();
            if (!Directory.Exists(dir)) return list;
            try { list.AddRange(Directory.GetFiles(dir, pattern)); } catch (Exception hid) { Log.Hidden(hid); }
            if (depth > 0)
                try { foreach (var sub in Directory.GetDirectories(dir)) list.AddRange(Files(sub, pattern, depth - 1)); } catch (Exception hid) { Log.Hidden(hid); }
            return list;
        }

        public static bool MakeShortcut(string lnk, string target)
        {
            try
            {
                var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                var sc = Call(shell, "CreateShortcut", lnk);
                sc.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
                Call(sc, "Save");
                return File.Exists(lnk);
            }
            catch { return false; }
        }
    }
}
