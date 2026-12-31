using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Refill;

// 3.3.0: the installer and the uninstaller, on made-up folders, a pretend registry and made-up exes. Nothing reaches this PC's
// own Start menu, desktop, Apps list or Refill.
static partial class Test
{
    const string AppsKey = Installer.Key + "|";
    static void InstallSet(string name, Action<string, Installer.Doors, List<string>> act)
    {
        string was = Paths.DataDir; var fake = DefaultApp.FakeForTest; string local = ClaudeLink.LocalForTest, roaming = ClaudeLink.RoamingForTest;
        Updater.InTempForTest = true; string dir = Path.Combine(root, "install-" + name); var log = new List<string>();
        Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
        ClaudeLink.LocalForTest = Path.Combine(dir, "Local"); ClaudeLink.RoamingForTest = Path.Combine(dir, "Roaming");
        DefaultApp.FakeForTest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in new[] { "Start", "Desktop" }) Directory.CreateDirectory(Path.Combine(dir, f));
        var d = new Installer.Doors
        {
            StartMenu = Path.Combine(dir, "Start"), Desktop = Path.Combine(dir, "Desktop"), Home = Path.Combine(dir, "Programs", "Refill"),
            Running = () => new List<string>(), ClaudeUses = () => new List<string>(), Claude = x => log.Add("claude " + x), Recycle = x => { log.Add("recycle " + x); return null; },
            App = new Updater.ApplyDoors { Working = () => false, Mutex = "Local\\Refill.Test.Install." + Guid.NewGuid().ToString("N"), LockMs = 300, CloseMs = 400, Close = () => log.Add("close"), Closed = () => true, Start = (a, b) => throw new Exception("nothing starts here") },
        };
        try { act(dir, d, log); }
        finally { Paths.DataDir = was; DefaultApp.FakeForTest = fake; ClaudeLink.LocalForTest = local; ClaudeLink.RoamingForTest = roaming; Updater.InTempForTest = false; }
    }
    static Dictionary<string, byte[]> SetupFiles(string v = "3.3.0") => new Dictionary<string, byte[]> { { "Refill.exe", MadeUpRefill(v, "good") }, { "Refill.exe.config", Encoding.UTF8.GetBytes("<configuration/>") }, { "README.txt", Encoding.UTF8.GetBytes("readme " + v) } };
    static string Reg(string key) => DefaultApp.FakeForTest.TryGetValue(key, out var v) ? v : null;
    static string Names(string dir) => !Directory.Exists(dir) ? "(gone)" : string.Join("|", Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal));

    static void Install330()
    {
        InstallSet("fresh", (dir, d, log) =>
        {
            var c = Installer.Start(d); Check(c.Dir == d.Home && c.Desktop && c.StartMenu && c.Startup, "installer: a new PC gets the usual folder and all three ticks");
            c.Startup = false;
            var done = Installer.Install(c, SetupFiles(), "3.3.0", d, x => { }); string exe = Path.Combine(d.Home, "Refill.exe");
            Check(done.Error == null && done.Exe == exe && Names(d.Home) == "README.txt|Refill.exe|Refill.exe.config" && done.Old.Count == 0, "installer: the three files go in", done.Error + " " + Names(d.Home));
            Check(Installer.Target(d.StartLink) == exe && Installer.Target(d.DesktopLink) == exe, "installer: both shortcuts open it", Installer.Target(d.StartLink));
            Check(Reg(AppsKey + "DisplayName") == "Refill" && Reg(AppsKey + "DisplayVersion") == "3.3.0" && Reg(AppsKey + "InstallLocation") == d.Home && Reg(AppsKey + "UninstallString") == "\"" + exe + "\" --uninstall", "installer: it is in Windows' Apps list");
            Check(Reg(RunValue) == null && !Settings.Load().StartWithWindows && Setup.Waiting(Settings.Load()), "installer: the startup choice waits in Setup, which still has everything to ask");
            Check(log.Count == 0, "installer: with no Refill open nothing is closed", string.Join(",", log));
            Installer.SyncVersion(exe, "3.4.0"); Installer.SyncVersion(Path.Combine(dir, "other", "Refill.exe"), "9.9"); Check(Reg(AppsKey + "DisplayVersion") == "3.4.0", "installer: after an update the Apps list says the new version", Reg(AppsKey + "DisplayVersion"));
        });
        InstallSet("over", (dir, d, log) =>
        {
            // a friend's copy: unzipped in Downloads, in use, with settings, starting with Windows, and Claude connected to it
            string oldDir = Path.Combine(dir, "Downloads", "Refill"), old = Path.Combine(oldDir, "Refill.exe"); Directory.CreateDirectory(oldDir); File.WriteAllBytes(old, MadeUpRefill("3.2.0", "good")); File.WriteAllText(Path.Combine(oldDir, "mine.txt"), "mine");
            string filesDir = Path.Combine(dir, "Files"); Directory.CreateDirectory(filesDir); new Settings { FilesRoot = filesDir }.Save(); File.WriteAllText(Paths.HistoryFile, "one\n"); byte[] settings = File.ReadAllBytes(Paths.SettingsFile);
            DefaultApp.FakeForTest[RunValue] = "\"" + old + "\" --watch"; SystemState.MakeShortcut(d.DesktopLink, old);
            bool open = true; d.App.Closed = () => !open; d.App.Close = () => { log.Add("close"); open = false; }; d.Running = () => new List<string> { old }; d.ClaudeUses = () => new List<string> { "\"" + old + "\" --mcp" };
            var done = Installer.Install(Installer.Start(d), SetupFiles(), "3.3.0", d, x => { }); string exe = Path.Combine(d.Home, "Refill.exe");
            Check(done.Error == null && done.Old.Count == 1 && done.Old[0] == old && log.SequenceEqual(new[] { "close", "claude " + exe }), "installer: the unzipped one is closed and named, and Claude uses the new one", done.Error + " " + string.Join(",", log));
            Check(Reg(RunValue) == "\"" + exe + "\" --watch" && DefaultApp.FakeForTest.Keys.Count(k => k.Contains(@"\Run|")) == 1 && Installer.Target(d.DesktopLink) == exe, "installer: one startup entry and one shortcut, both the new one's");
            Check(File.ReadAllBytes(Paths.SettingsFile).SequenceEqual(settings) && File.ReadAllText(Paths.HistoryFile) == "one\n" && Names(oldDir) == "Refill.exe|mine.txt", "installer: settings, history and the old folder aren't touched", Names(oldDir));
            Check(Installer.HandOver(old, "3.2.0") == exe && Installer.HandOver(old, "3.3.0") == exe && Installer.HandOver(old, "3.4.0") == null && Installer.HandOver(exe, "3.3.0") == null, "installer: an old copy opened later opens the installed one, a newer one doesn't");

            // again, newer, without the desktop one
            var again = Installer.Start(d); again.Desktop = false; again.Startup = false; done = Installer.Install(again, SetupFiles("3.4.0"), "3.4.0", d, x => { });
            Check(done.Error == null && done.Old.SequenceEqual(new[] { old }) && Installer.VersionOf(exe).StartsWith("3.4.0") && Installer.VersionOf(exe + Updater.OldEnd).StartsWith("3.3.0"), "installer: over an installed one, the old exe stays beside it", done.Error + " now " + Installer.VersionOf(exe) + ", kept " + Installer.VersionOf(exe + Updater.OldEnd) + ", same bytes " + File.ReadAllBytes(exe + Updater.OldEnd).SequenceEqual(MadeUpRefill("3.3.0", "good")));
            Check(!File.Exists(d.DesktopLink) && Reg(RunValue) == null && File.ReadAllBytes(Paths.SettingsFile).SequenceEqual(settings), "installer: unticked ones go");
            done = Installer.Install(again, SetupFiles(), "3.3.0", d, x => { }); Check(done.Error != null && done.Error.Contains("newer Refill") && Installer.VersionOf(exe).StartsWith("3.4.0"), "installer: an older setup never replaces a newer Refill", done.Error);
        });
        InstallSet("trouble", (dir, d, log) =>
        {
            Installer.Done Go(string where, Dictionary<string, byte[]> f = null) => Installer.Install(new Installer.Choice { Dir = where }, f ?? SetupFiles(), "3.3.0", d, x => { });
            bool Nothing(string where) => DefaultApp.FakeForTest.Count == 0 && Names(d.StartMenu) == "" && Names(where) == "(gone)";
            string at = Path.Combine(dir, "New", "Refill"); Directory.CreateDirectory(Path.Combine(dir, "New"));
            var half = SetupFiles(); half["Refill.exe"] = half["Refill.exe"].Take(900).ToArray();
            var r = Go(at, half); Check(r.Error != null && r.Error.Contains("damaged") && Nothing(at), "installer: a damaged setup file puts nothing in", r.Error);
            d.App.Closed = () => false; r = Go(at); Check(r.Error != null && r.Error.Contains("still open") && Nothing(at), "installer: a Refill that can't close stops it, and nothing is left behind", r.Error + Names(at)); d.App.Closed = () => true;
            string full = Path.Combine(dir, "Stuff"); Directory.CreateDirectory(full); File.WriteAllText(Path.Combine(full, "README.txt"), "his own"); r = Go(full);
            Check(r.Error != null && Names(full) == "README.txt" && File.ReadAllText(Path.Combine(full, "README.txt")) == "his own", "installer: a folder with his own things in it is refused", r.Error);
            r = Go(Paths.DataDir); Check(r.Error != null && r.Error.Contains("settings"), "installer: never in the settings folder", r.Error);
            Check(Go("just a name").Error != null && Go("C:\\a<b>|").Error != null, "installer: odd paths are refused");
            string held = Path.Combine(dir, "Held", "Refill"); Directory.CreateDirectory(held); File.WriteAllBytes(Path.Combine(held, "Refill.exe"), MadeUpRefill("3.2.0", "good")); File.WriteAllText(Path.Combine(held, "README.txt"), "readme 3.2.0");
            using (File.Open(Path.Combine(held, "README.txt"), FileMode.Open, FileAccess.Read, FileShare.None)) r = Go(held);
            Check(r.Error != null && Installer.VersionOf(Path.Combine(held, "Refill.exe")).StartsWith("3.2.0") && Names(held) == "README.txt|Refill.exe", "installer: stopped halfway, the old one is there whole", r.Error + " " + Names(held));
            string notOurs = Put(Path.Combine(dir, "x"), "other.exe", "x"); SystemState.MakeShortcut(d.DesktopLink, notOurs); r = Go(at);
            Check(r.Error == null && Installer.Target(d.DesktopLink) == notOurs, "installer: a shortcut called Refill that opens something else is left alone", r.Error);
            Check(Installer.PlaceFor(@"D:\Apps") == @"D:\Apps\Refill" && Installer.PlaceFor(@"D:\Apps\Refill") == @"D:\Apps\Refill" && Installer.PlaceFor(@"D:\") == @"D:\Refill", "installer: a picked folder gets a Refill folder of its own");
        });
    }

    static void Uninstall330()
    {
        RemoveRefill.Doors Windows(string exe) => new RemoveRefill.Doors
        {
            Exe = exe, Startup = () => DefaultApp.FakeForTest.Remove(RunValue), Explorer = () => DefaultApp.FakeForTest.Remove(ConvertCommand),
            ArchiveMenu = () => DefaultApp.Apply(ArchiveShell.MenuPlan(false, exe)), Archives = ArchiveShell.Undo, Torrents = DefaultApp.Undo, ClaudeEntries = () => (new List<string>(), false), Claude = m => null,
        };
        InstallSet("out", (dir, d, log) =>
        {
            string filesDir = Path.Combine(dir, "Files"), photo = Put(filesDir, "photo.jpg", "his"); new Settings { FilesRoot = filesDir }.Save(); File.WriteAllText(Paths.HistoryFile, "one\n"); Directory.CreateDirectory(Path.Combine(Updater.Dir, "helper-1"));
            var c = Installer.Start(d); c.Startup = true; string exe = Installer.Install(c, SetupFiles(), "3.3.0", d, x => { }).Exe;
            DefaultApp.FakeForTest[ConvertCommand] = "\"" + exe + "\" --convert \"%1\""; DefaultApp.Apply(ArchiveShell.MenuPlan(true, exe)); DefaultApp.Apply(DefaultApp.MakePlan(exe, DefaultApp.Read));
            File.WriteAllText(exe + Updater.OldEnd, "x"); File.WriteAllText(Path.Combine(d.Home, "his notes.txt"), "his");
            d.App.Closed = () => false; var (error, _, _) = Installer.Uninstall(exe, true, Windows(exe), d, x => { });
            Check(error != null && File.Exists(exe) && Reg(RunValue) != null && !log.Any(l => l.StartsWith("recycle")), "uninstall: while Refill is still at work nothing is taken out", error); d.App.Closed = () => true;
            var (err, failed, later) = Installer.Uninstall(exe, false, Windows(exe), d, x => { });
            Check(err == null && failed.Count == 0 && later.Count == 0 && Names(d.Home) == "his notes.txt", "uninstall: Refill's files go, his own file in that folder stays", err + string.Join(";", failed) + " " + Names(d.Home));
            Check(Names(d.StartMenu) == "" && Names(d.Desktop) == "" && !DefaultApp.FakeForTest.Any(k => k.Value.Contains("Refill.exe") || k.Key.StartsWith(Installer.Key)), "uninstall: shortcuts, the Apps list and all Windows entries go", Lines());
            Check(File.Exists(Paths.SettingsFile) && File.ReadAllText(Paths.HistoryFile) == "one\n" && File.ReadAllText(photo) == "his" && !log.Any(l => l.StartsWith("recycle")) && !Directory.Exists(Updater.Dir), "uninstall: settings, history and files stay");
        });
        InstallSet("out-all", (dir, d, log) =>
        {
            string exe = Installer.Install(Installer.Start(d), SetupFiles(), "3.3.0", d, x => { }).Exe, second = Put(Path.Combine(dir, "app2"), "Refill.exe", "made up");
            DefaultApp.FakeForTest[RunValue] = "\"" + second + "\" --watch"; SystemState.MakeShortcut(d.DesktopLink, second);
            using (var held = File.Open(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var (err, failed, later) = Installer.Uninstall(exe, true, Windows(exe), d, x => { });
                Check(err == null && later.SequenceEqual(new[] { exe }) && log.Contains("recycle " + Paths.DataDir), "uninstall: ticked, settings and history go to the Recycle Bin; the exe in use waits", err + string.Join(";", later) + string.Join(";", log));
                Check(Reg(RunValue).Contains("app2") && Installer.Target(d.DesktopLink) == second, "uninstall: another Refill's entry and shortcut stay");
                // the last bit, with the exe let go a moment later
                using (var p = Installer.CleanUp(d.Home, later)) { Thread.Sleep(1200); bool still = File.Exists(exe); held.Dispose(); bool ended = p.WaitForExit(15000); Check(still && ended && Names(d.Home) == "(gone)", "uninstall: once it is let go the exe and its folder go", Names(d.Home)); }
            }
            string odd = Path.Combine(dir, "a & b (100%) 'c'"), keep = Put(dir, "keep.txt", "x"); string gone = Put(odd, "Refill.exe", "x"); Put(odd, "his.txt", "x");
            using (var p = Installer.CleanUp(odd, new List<string> { gone })) p.WaitForExit(15000);
            Check(Names(odd) == "his.txt" && File.Exists(keep), "uninstall: odd folder names are safe, and a folder with something in it stays", Names(odd));
        });
        InstallSet("box", (dir, d, log) =>
        {
            foreach (float s in new[] { 1f, 1.5f })
                using (var b = new UninstallBox(new List<RemoveRefill.Step> { new RemoveRefill.Step { Name = "Opening torrents", Group = "x", Other = @"D:\Apps\Refill 2\Refill.exe" } }, s))
                {
                    b.CreateControl(); Check(!b.Data && b.TickForTest.Text.Contains("settings and history") && b.SaysForTest.Contains(@"D:\Apps\Refill 2"), "uninstall box: settings and history start unticked, at " + s);
                    var all = b.Controls.Cast<Control>().ToList(); Check(!all.Any(x => all.Any(y => x != y && x.Bounds.IntersectsWith(y.Bounds))) && all.All(x => b.ClientRectangle.Contains(x.Bounds)), "uninstall box: nothing overlaps, at " + s, string.Join(" ", all.Select(x => x.Text + x.Bounds)));
                }
            using (var m = DarkDialog.Said(null, "Refill is gone", "Your files are where they were.", 1f)) using (var on = new Form()) using (var over = DarkDialog.Said(on, "x", "y", 1f))
                Check(m.StartPosition == FormStartPosition.CenterScreen && over.StartPosition == FormStartPosition.CenterParent, "a message with no window under it is in the middle of the screen, not in its corner");
        });
    }

    static void InstallWindow330() => InstallSet("window", (dir, d, log) =>
    {
        InstallWindow Win(float s) => new InstallWindow(SetupFiles(), "3.3.0", d, s) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        foreach (float s in new[] { 1f, 1.5f })
            using (var w = Win(s))
            {
                w.Show();
                foreach (var screen in new[] { "main", "options", "error", "old" })
                {
                    w.ScreenForTest(screen); Pump(40); var all = w.Controls.Cast<Control>().ToList();
                    Check(!all.Any(x => all.Any(y => x != y && x.Bounds.IntersectsWith(y.Bounds))) && all.All(x => w.ClientRectangle.Contains(x.Bounds)), "install window: nothing overlaps, " + screen + " at " + s, string.Join(" ", all.Select(x => x.Text + x.Bounds)));
                    var cut = all.OfType<SLabel>().Where(l => TextRenderer.MeasureText(l.Text, l.Font, new Size(l.Width, 9999), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height > l.Height + 2).Select(l => l.Text).ToList(); Check(cut.Count == 0, "install window: no words are cut, " + screen + " at " + s, string.Join("; ", cut));
                }
                w.Close();
            }
        // OLED, as the installer runs: no glow box behind the words or the buttons
        var mode = Theme.Mode; Theme.SetMode(Theme.ParseMode("oled"));
        try
        {
            using (var w = Win(1))
            {
                w.Show(); w.ScreenForTest("options"); Pump(40);
                foreach (var l in w.Controls.OfType<SLabel>())
                    using (var b = new Bitmap(l.Width, l.Height)) { l.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); var c = b.GetPixel(b.Width - 2, 1); Check(c.R + c.G + c.B == 0, "install window: plain black behind the words", l.Text + " " + c); }
                w.Close();
            }
        }
        finally { Theme.SetMode(mode); }
        using (var w = Win(1))
        {
            string opened = null; w.OpenForTest = x => opened = x; w.Show(); w.ScreenForTest("options"); Pump(50);
            void Click(Control c) => typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(c, new object[] { EventArgs.Empty });
            Control Named(string text) => w.Controls.Cast<Control>().First(c => c.Text == text);
            w.PickForTest = x => Path.Combine(dir, "Apps"); Click(Named("Change")); Click(Named("Shortcut on the desktop")); Click(Named("Start with Windows")); Click(Named("Back")); Pump(50);
            Check(w.Screen == "main" && !w.ChoiceForTest.Desktop && w.ChoiceForTest.StartMenu && !w.ChoiceForTest.Startup && w.ChoiceForTest.Dir == Path.Combine(dir, "Apps", "Refill"), "install window: Back keeps what he changed", w.ChoiceForTest.Dir + " " + w.ChoiceForTest.Desktop + w.ChoiceForTest.Startup);
            Click(Named("Install")); for (int i = 0; i < 100 && opened == null; i++) Pump(50);
            Check(opened == Path.Combine(dir, "Apps", "Refill", "Refill.exe") && File.Exists(opened) && !File.Exists(d.DesktopLink) && File.Exists(d.StartLink) && (w.IsDisposed || !w.Visible), "install window: it installs, opens Refill and closes", w.DoneForTest?.Error + opened);
        }
        using (var w = Win(1))
        {
            d.App.Closed = () => false; w.OpenForTest = x => log.Add("opened"); w.Show(); w.Go(); for (int i = 0; i < 100 && w.DoneForTest == null; i++) Pump(50); Pump(100);
            Check(w.Screen == "main" && w.Controls.OfType<SLabel>().Any(l => l.Text.Contains("still open")) && !log.Contains("opened"), "install window: what went wrong is said there, and Install can be pressed again", w.DoneForTest?.Error); w.Close();
        }
    });
}
