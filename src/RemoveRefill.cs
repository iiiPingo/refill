using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // Takes away what Refill itself added to Windows, and nothing else: never a file, a folder, Refill.exe or the data
    // folder. Each step uses the switch that already turns that thing off, and only when the entry is this Refill's own:
    // one that points to another program, or to another Refill that is still there, stays and is named.
    static class RemoveRefill
    {
        public const string Startup = "Start with Windows", Menus = "Right-click menu items", Archives = "Opening zip, 7z and rar",
            Torrents = "Opening torrents and magnet links", Claude = "Claude's connection";

        // how Windows is read and changed; tests put their own here
        internal sealed class Doors
        {
            public string Exe = Application.ExecutablePath;
            public Func<string, string, string> Read = DefaultApp.Read;
            public Action Startup = () => Watcher.SyncStartup(false);
            public Action Explorer = () => ExplorerMenu.Set(false, Application.ExecutablePath);
            public Func<string> ArchiveMenu = () => DefaultApp.Apply(ArchiveShell.MenuPlan(false, Application.ExecutablePath));
            public Func<string> Archives = ArchiveShell.Undo;
            public Func<string> Torrents = DefaultApp.Undo;
            public Func<(List<string> commands, bool unreadable)> ClaudeEntries = ClaudeLink.Commands;
            public Func<Func<string, bool>, string> Claude = mine => ClaudeLink.Says(ClaudeLink.Disconnect(Application.ExecutablePath, mine));
        }

        internal sealed class Step
        {
            public string Name;      // what a failure or a leftover is called
            public string Group;     // the tick box it is under
            public bool On;          // there, and Refill's own
            public string Other;     // there, but someone else's: what it points to
            public Func<Doors, string> Undo;
        }

        internal sealed class Result
        {
            public readonly List<Step> Gone = new List<Step>();
            public readonly List<string> Failed = new List<string>();   // "name: why"
        }

        // the program a command line starts
        internal static string Program(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return "";
            command = command.Trim();
            if (command[0] == '"') { int end = command.IndexOf('"', 1); return end > 0 ? command.Substring(1, end - 1) : command.Substring(1); }
            int exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? command.Substring(0, exe + 4) : command.Split(' ')[0];
        }

        // this Refill, or what is left of a Refill that isn't there any more
        internal static bool Mine(string program, string exe)
        {
            if (string.IsNullOrEmpty(program)) return false;
            if (string.Equals(program, exe, StringComparison.OrdinalIgnoreCase)) return true;
            try
            {
                string name = Path.GetFileName(program);
                return Path.IsPathRooted(program) && name.StartsWith("Refill", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !File.Exists(program);
            }
            catch (ArgumentException) { return false; }
        }

        static Step Entry(string name, string group, IEnumerable<string> commands, string exe, Func<Doors, string> undo)
        {
            var programs = commands.Where(c => c != null).Select(Program).ToList();
            string other = programs.FirstOrDefault(p => !Mine(p, exe));
            return new Step { Name = name, Group = group, On = programs.Count > 0 && other == null, Other = other, Undo = undo };
        }

        public static List<Step> Look(Doors d)
        {
            const string classes = @"Software\Classes\";
            Func<string, string> command = key => d.Read(classes + key + @"\command", "");
            var steps = new List<Step>
            {
                Entry("Start with Windows", Startup, new[] { d.Read(@"Software\Microsoft\Windows\CurrentVersion\Run", "Refill") }, d.Exe,
                    x => { x.Startup(); return null; }),
                Entry("Convert with Refill in Explorer's menu", Menus, new[] { command(@"*\shell\RefillConvert") }, d.Exe,
                    x => { x.Explorer(); return null; }),
                Entry("Archive items in Explorer's menu", Menus, new[] { command(@"*\shell\RefillCompress"), command(@"Directory\shell\RefillCompress") }
                        .Concat(ArchiveShell.Endings.Select(e => command(@"SystemFileAssociations\" + e + @"\shell\RefillArchive\shell\1"))), d.Exe,
                    x => x.ArchiveMenu()),
                Entry("Opening zip, 7z and rar", Archives, ArchiveShell.Endings.Select(e => command(ArchiveShell.Id(e) + @"\shell\open")), d.Exe,
                    x => x.Archives()),
                Entry("Opening torrents and magnet links", Torrents, new[] { command(DefaultApp.TorrentId + @"\shell\open"), command(DefaultApp.MagnetId + @"\shell\open") }, d.Exe,
                    x => x.Torrents()),
            };
            var (entries, unreadable) = d.ClaudeEntries();
            var claude = new Step
            {
                Name = "Claude's connection", Group = Claude, On = entries.Any(c => Mine(c, d.Exe)),
                Other = entries.FirstOrDefault(c => !Mine(c, d.Exe)) ?? (unreadable ? "a settings file that can't be read" : null),
                Undo = x => x.Claude(c => Mine(c, x.Exe)),
            };
            steps.Add(claude);
            return steps;
        }

        // every picked step runs, also after one that failed. What is still there afterwards counts as failed
        public static Result Run(Doors d, IEnumerable<string> groups)
        {
            var res = new Result(); var picked = new HashSet<string>(groups);
            var steps = Look(d);
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                if (!step.On || !picked.Contains(step.Group)) continue;
                string err;
                try
                {
                    err = step.Undo(d);
                    if (string.IsNullOrEmpty(err) && Look(d)[i].On) err = "Windows still has it";
                }
                catch (Exception ex) { Log.Crash(ex); err = ex.Message; }
                if (string.IsNullOrEmpty(err)) res.Gone.Add(step); else res.Failed.Add(step.Name + ": " + err);
            }
            return res;
        }

        // the same things off in settings.ini, or the next start puts them back
        public static void TurnOff(Settings st, ICollection<string> groups)
        {
            if (groups.Contains(Startup)) st.StartWithWindows = false;
            if (groups.Contains(Menus)) st.Cv.Explorer = false;
        }
    }
}
