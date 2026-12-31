using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Refill;

// The file picker bar. The windows are real ones of Windows, opened by a copy of the tests (PickerHost.cs) over made-up folders.
static partial class Test
{
    sealed class Picked : IDisposable
    {
        public Process P; public IntPtr H; public string State; public PickerTarget T;
        public string Now { get { try { return File.ReadAllText(State); } catch { return ""; } } }
        public bool Until(Func<string, bool> ok, int ms = 5000) { for (var w = Stopwatch.StartNew(); w.ElapsedMilliseconds < ms; Thread.Sleep(25)) { Application.DoEvents(); if (ok(Now)) return true; } return false; }
        public string Typed { get { var b = new StringBuilder(1000); SendMessageTimeout(T.Box, 0xD, (IntPtr)1000, b, 2, 500, out _); return b.ToString(); } }
        public void Dispose() { try { if (!P.HasExited) { P.Kill(); P.WaitForExit(3000); } } catch { } P.Dispose(); }
    }
    static int pickCount;
    static Picked PickOpen(string kind, string dir, string types = "", string name = "")
    {
        var x = new Picked { State = Path.Combine(root, "picker-" + ++pickCount + ".state") };
        x.P = PickerStart(kind, dir, x.State, types, name); x.H = PickerWindow(x.P);
        for (var w = Stopwatch.StartNew(); w.ElapsedMilliseconds < 5000 && x.T == null && !x.P.HasExited; Thread.Sleep(50)) x.T = PickerTarget.Read(x.H, true, out _);
        if (!kind.StartsWith("old") && kind != "message") x.Until(s => s.StartsWith("folder "));
        return x;
    }

    static void PickerRuleTests()
    {
        var ok = new[] { ("Button", 1), ("Button", 2) }; var modern = ok.Concat(new[] { ("DUIViewWndClassName", 0), ("DirectUIHWND", 0), ("SHELLDLL_DefView", 1121), ("ToolbarWindow32", 1001) }).ToArray();
        var classic = ok.Concat(new[] { ("SHELLDLL_DefView", 1121), ("SysListView32", 1), ("ToolbarWindow32", 1088), ("ComboBoxEx32", 1148), ("Edit", 1148) }).ToArray();
        PickerKind K(IEnumerable<(string, int)> a, params (string, int)[] b) => PickerRules.KindOf(a.Concat(b));
        Check(K(modern, ("ComboBoxEx32", 1148), ("Edit", 1148)) == PickerKind.Open, "picker: a new Open window is known");
        Check(K(modern, ("Edit", 1001)) == PickerKind.Save && K(modern, ("Edit", 1152)) == PickerKind.Folder, "picker: Save and Pick a folder are known");
        Check(K(modern, ("ComboBoxEx32", 1148), ("Edit", 1148), ("Edit", 1001)) == PickerKind.Save, "picker: when it could be either, it is a Save window");
        Check(K(classic) == PickerKind.Save, "picker: the old style can't be told apart, so it is a Save window");
        Check(K(ok, ("Static", 65535)) == PickerKind.None && K(modern) == PickerKind.None && K(modern.Skip(1), ("Edit", 1001)) == PickerKind.None && K(modern, ("Edit", 1001), ("Edit", 1001)) == PickerKind.None && K(modern, ("Edit", 5)) == PickerKind.None, "picker: a message box and anything else are left alone");

        bool Fits(string types, string name) => PickerRules.Offer(@"C:\Made up\" + name, PickerRules.Types(types));
        Check(Fits("Pictures (*.jpg;*.png)", "a.PNG") && !Fits("Pictures (*.jpg;*.png)", "a.pdf") && !Fits("*.jpg", "a.jpgx") && Fits("Custom Files (*.jp*g)", "a.jpeg"), "picker: only files of the window's types");
        Check(Fits("All files (*.*)", "a.pdf") && Fits("Pictures", "a.pdf") && Fits("", "a.pdf") && Fits("Many (*.a;*.b;...)", "a.pdf"), "picker: no types shown, or a cut off list: every file");
        Check(Fits("", "\u0635\u0648\u0631\u0629 & 1 #2.jpg") && !Fits("", "a.lnk") && !Fits("", "a.url") && !Fits("", "%TEMP%.txt") && Fits("", "100%.txt") && !Fits("", new string('a', 260) + ".txt") && !PickerRules.Offer("a.txt", null) && !PickerRules.Offer(@"\\?\C:\a.txt", null), "picker: shortcuts, %names%, too long and partial paths are not offered");
        Check(PickerRules.Short("Beach.jpg") == "Beach.jpg" && PickerRules.Short("eighteen letters18") == "eighteen letters18" && PickerRules.Short("nineteen letters 19") == "nineteen\u2026etters 19" && PickerRules.Short("Homework week 11 final.pdf") != PickerRules.Short("Homework week 11 draft.pdf") && PickerRules.Short("Homework week 11 final.pdf").EndsWith("final.pdf") && !PickerRules.Short(string.Concat(Enumerable.Repeat("\U0001F600", 30))).Contains("\uFFFD"), "picker: long names are cut in the middle, so their ends differ", PickerRules.Short("nineteen letters 19"));

        Check(Native.Holds(2, true) && !Native.Holds(2, false) && Native.Holds(3, false) && Native.Holds(4, false) && !Native.Holds(5, true), "picker: held back by a game or a presentation, not by a maximized window");
        var one = new Rectangle(0, 0, 1920, 1040); var two = new Rectangle(1920, -200, 2560, 1400);
        foreach (var work in new[] { one, two }) foreach (float z in new[] { 1f, 1.5f })
        {
            int h = (int)(48 * z), least = (int)(420 * z); var bad = new List<string>();
            foreach (var (at, there) in new[] {
                (new Rectangle(work.X + 300, work.Y + 200, 900, 500), true), (new Rectangle(work.X - 100, work.Y + 100, 700, 400), true), (new Rectangle(work.Right - 300, work.Y + 100, 700, 400), true),
                (new Rectangle(work.X + 300, work.Bottom - 510, 900, 500), true), (work, false), (new Rectangle(work.X + 500, work.Y + 200, 200, 300), true) })
            {
                var r = PickerRules.Spot(at, work, h, least, 8);
                if (r.HasValue != there || there && (!work.Contains(r.Value) || r.Value.IntersectsWith(at) || r.Value.Width < least || r.Value.Height != h)) bad.Add(at + " -> " + r);
            }
            Check(bad.Count == 0, "picker: beside the window and wholly on the screen, " + work.Width + " wide at " + z, string.Join("; ", bad));
        }
        var screens = new[] { new Screens.Info { Name = "1", Bounds = new Rectangle(0, 0, 1920, 1080) }, new Screens.Info { Name = "2", Bounds = new Rectangle(1920, 0, 1920, 1080) } };
        Check(PickerRules.ScreenOf(new Rectangle(1700, 100, 900, 500), screens).Name == "2" && PickerRules.ScreenOf(new Rectangle(9000, 0, 10, 10), screens) == null, "picker: on the screen that has most of the window");
    }

    static void PickerFolderTests()
    {
        string home = Path.Combine(root, "Made up & #1 \u0635\u0648\u0631"), start = Path.Combine(home, "start"), goal = Path.Combine(home, "goal of 50% & more");
        Directory.CreateDirectory(start); Directory.CreateDirectory(goal);
        string pic = Put(goal, "Beach & sea #2 \u0628\u062D\u0631.jpg", "x");
        foreach (var kind in new[] { "open", "many", "save", "folder", "oldopen", "oldsave" })
            using (var x = PickOpen(kind, start, "", kind.Contains("save") ? "typed name.txt" : ""))
            {
                var want = kind == "open" || kind == "many" ? PickerKind.Open : kind == "folder" ? PickerKind.Folder : PickerKind.Save;
                if (x.T == null || x.T.Kind != want) { Check(false, "picker: " + kind + " is known", x.T?.Kind + " " + x.Now); continue; }
                string typed = x.Typed;
                var end = x.T.Go(goal, false, true);
                bool there = kind.StartsWith("old") || x.Until(s => s == "folder " + goal, 2000);
                Console.WriteLine("    " + kind + ": " + end + " | " + x.Now + " | box '" + typed + "' -> '" + (end == PickerTarget.End.Closed ? "" : x.Typed) + "'");
                string after = kind == "folder" ? Path.GetFileName(goal) : typed;   // that window says itself which folder it is in
                Check(end == PickerTarget.End.Done && there && x.Typed == after && !x.P.HasExited, "picker: " + kind + " goes to a folder" + (kind == "folder" ? "" : " and keeps what was typed"), end + " " + x.T.Why + " " + x.Now);
                if (kind == "folder" || kind.Contains("save") || kind == "oldopen") Check(x.T.Go(pic, true, true) == PickerTarget.End.Stopped && x.Typed == after && !x.P.HasExited, "picker: no file ever goes into " + kind);
            }
    }

    // Notepad's Save as on a file it already has: the name in the box is also a file in the folder shown
    static void PickerSameNameTests()
    {
        string home = Path.Combine(root, "same name"), start = Path.Combine(home, "start"), goal = Path.Combine(home, "goal"); Directory.CreateDirectory(goal);
        Put(start, "latest note.txt", "x");
        foreach (var types in new[] { "", "*.txt" })
            using (var x = PickOpen("save", start, types, "latest note.txt"))
            {
                Thread.Sleep(1200);
                var end = x.T.Go(goal, false, true);
                bool there = x.Until(s => s == "folder " + goal, 1500);
                Check(end == PickerTarget.End.Done && there && Native.IsWindowEnabled(x.H) && !x.P.HasExited, "picker: save goes to a folder when its name is a file already there" + types, end + " " + x.T.Why + " " + x.Now + " box '" + x.Typed + "'");
            }
    }

    static void PickerFileTests()
    {
        string home = Path.Combine(root, "Made up & #1 \u0635\u0648\u0631"), start = Path.Combine(home, "start"), goal = Path.Combine(home, "goal of 50% & more");
        Directory.CreateDirectory(start); Directory.CreateDirectory(goal);
        string pic = Put(goal, "Beach & sea #2 \u0628\u062D\u0631.jpg", "x"), zip = Put(goal, "Skins.zip", "x");
        foreach (var (kind, file) in new[] { ("open", pic), ("many", pic), ("open", zip) })
            using (var x = PickOpen(kind, start, "", "half typed"))
            {
                var end = x.T == null ? PickerTarget.End.Stopped : x.T.Go(file, true, true);
                Check(end == PickerTarget.End.Closed && x.Until(s => s == "result " + file), "picker: " + kind + " takes " + Path.GetExtension(file), end + " " + x.T?.Why + " " + x.Now);
            }
    }


    // the press comes while the window is still filling itself in: it may do nothing, but it must never save or open what was typed
    static void PickerEarlyTests()
    {
        string start = Path.Combine(root, "early"), goal = Path.Combine(root, "early goal"); Directory.CreateDirectory(start); Directory.CreateDirectory(goal);
        var wrong = new List<string>(); int went = 0, n = 0;
        foreach (int wait in new[] { 0, 0, 0, 20, 60, 120, 0, 40 })
        {
            string state = Path.Combine(root, "early-" + ++n + ".state");
            using (var p = PickerStart("save", start, state, "", "typed name.txt"))
            {
                PickerTarget t = null; var h = PickerWindow(p);
                for (var w = Stopwatch.StartNew(); w.ElapsedMilliseconds < 4000 && t == null; ) t = PickerTarget.Read(h, true, out _);
                Thread.Sleep(wait);
                var end = t?.Go(goal, false, true); Thread.Sleep(150);
                string now = File.Exists(state) ? File.ReadAllText(state) : "";
                Console.WriteLine("    after " + wait + " ms: " + end + " " + t?.Why + " | " + now);
                if (end == PickerTarget.End.Done) went++;
                if (p.HasExited || now.StartsWith("result") || !Native.IsWindowEnabled(h)) wrong.Add(wait + " ms: " + now);
                try { p.Kill(); p.WaitForExit(3000); } catch { }
            }
        }
        Check(wrong.Count == 0, "picker: pressed too early, nothing is saved", string.Join("; ", wrong));
        using (var p = PickerStart("save", start, Path.Combine(root, "early-hidden.state"), "", "typed name.txt"))
        {
            var h = PickerWindow(p); PickerTarget t = null;
            for (var w = Stopwatch.StartNew(); w.ElapsedMilliseconds < 4000 && t == null; ) t = PickerTarget.Read(h, true, out _);
            HideOrShow(h, 0); var hidden = PickerTarget.Read(h, true, out bool final);
            Check(t != null && hidden == null && !final, "picker: a file window that is in front before it shows is looked at again");
            try { p.Kill(); p.WaitForExit(3000); } catch { }
        }
    }

    static bool Soon(Func<bool> ok, int ms = 4000) { for (var w = Stopwatch.StartNew(); w.ElapsedMilliseconds < ms; Thread.Sleep(10)) { Application.DoEvents(); if (ok()) return true; } return ok(); }
    [DllImport("user32.dll", EntryPoint = "ShowWindow")] static extern bool HideOrShow(IntPtr h, int how);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint what);
    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool paint);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Native.Rect r);
    static void PressAt(PickerBar b, Rectangle r, int down = 0x201)
    {
        var at = (IntPtr)(((r.Y + r.Height / 2) << 16) | (r.X + r.Width / 2));
        SendMessage(b.Handle, 0x200, IntPtr.Zero, at); SendMessage(b.Handle, down, (IntPtr)1, at); SendMessage(b.Handle, down + 1, IntPtr.Zero, at);
    }
    static PickerJump Jumper(Func<IntPtr> front, List<string> files, List<string> folders)
    {
        if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext)) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        return new PickerJump(new History(Path.Combine(data, "picker.log"))) { Mine = true, FullScreen = () => false, InFront = front, NewFiles = () => files, StarredFolders = () => folders };
    }

    static void PickerBarTests()
    {
        string home = Path.Combine(root, "bar"), start = Path.Combine(home, "start"), goal = Path.Combine(home, "goal"); Directory.CreateDirectory(start); Directory.CreateDirectory(goal);
        string pdf = Put(goal, "Notes.pdf", "x"), jpg = Put(goal, "Beach.jpg", "x"), png = Put(goal, "Sea.png", "x");
        var files = new List<string> { pdf, jpg, png }; var folders = new List<string> { goal }; var front = IntPtr.Zero;
        using (var j = Jumper(() => front, files, folders))
        {
            j.Set(true, null);
            using (var x = PickOpen("open", start, "*.jpg;*.png"))
            {
                MoveWindow(x.H, 100, 60, 800, 420, true); Application.DoEvents();
                front = x.H; j.Front(x.H);
                if (!Soon(() => j.BarForTest?.Visible == true)) { Check(false, "picker bar: shown under an Open window"); return; }
                var bar = j.BarForTest; GetWindowRect(x.H, out var r);
                Check(bar.Top >= r.Bottom - 12 && bar.Top <= r.Bottom + 12 && Math.Abs(bar.Width - (r.Right - r.Left)) < 24, "picker bar: right under the window, as wide as it", bar.Bounds + " " + r.Left + "," + r.Top + "," + r.Right + "," + r.Bottom);
                Check(bar.ShownForTest.SequenceEqual(new[] { jpg, png }), "picker bar: only the files of the window's types", string.Join(", ", bar.ShownForTest));
                bool over = false; for (var h = bar.Handle; h != IntPtr.Zero; h = GetWindow(h, 2)) if (h == x.H) { over = true; break; }
                int ex = GetWindowLong(bar.Handle, -20);
                Check(over && (ex & 8) == 0 && (ex & 0x08000000) != 0 && (ex & 0x80) != 0 && GetWindow(bar.Handle, 4) != x.H, "picker bar: over that window, not on top of everything, not owned by it", over + " " + ex.ToString("x"));
                Check((int)SendMessage(bar.Handle, 0x21, IntPtr.Zero, IntPtr.Zero) == 3 && Form.ActiveForm == null, "picker bar: a press doesn't make it the active window");
                Check(j.HooksForTest == 3, "picker bar: follows that window");
                MoveWindow(x.H, 160, 110, 700, 400, true);
                Check(Soon(() => { GetWindowRect(x.H, out r); return j.BarForTest != null && Math.Abs(bar.Top - r.Bottom) < 13 && Math.Abs(bar.Left - r.Left) < 13; }), "picker bar: moves along", bar.Bounds + "");
                bar.ArmForTest(false); PressAt(bar, bar.StarRect); Check(!bar.StarsOn, "picker bar: a press in its first half second does nothing");
                bar.ArmForTest(); PressAt(bar, bar.StarRect);
                Check(bar.StarsOn && bar.ShownForTest.SequenceEqual(folders), "picker bar: the star shows the starred folders");
                PressAt(bar, bar.PillForTest(0));
                Check(x.Until(s => s == "folder " + goal) && Soon(() => !j.BusyForTest) && j.BarForTest == bar && !x.P.HasExited, "picker bar: a folder pressed, the window goes there and the bar stays", x.Now);
                var t = j.AtForTest; PressAt(bar, bar.StarRect); PressAt(bar, bar.PillForTest(0));
                Check(x.Until(s => s == "result " + jpg) && Soon(() => j.BarForTest == null && j.HooksForTest == 1 && !j.TickingForTest), "picker bar: a file pressed is picked, and the bar goes with the window", x.Now + " hooks " + j.HooksForTest + " " + t?.Why);
            }
            using (var x = PickOpen("save", start, "", "mine.txt"))
            {
                front = x.H; j.Front(x.H); Soon(() => j.BarForTest?.Visible == true); var bar = j.BarForTest;
                if (bar == null) { Check(false, "picker bar: shown under a Save window"); return; }
                bar.ArmForTest(); PressAt(bar, bar.StarRect);
                Check(bar.StarsOn && bar.ShownForTest.SequenceEqual(folders), "picker bar: a Save window only ever gets folders");
                j.Press(jpg, true); Soon(() => !j.BusyForTest);
                Check(!x.P.HasExited && x.Typed == "mine.txt" && !x.Now.StartsWith("result"), "picker bar: even asked to, no file goes into Save");
                front = x.H; j.Front(x.H); Soon(() => j.BarForTest?.Visible == true); bar = j.BarForTest; bar?.ArmForTest();
                if (bar != null) PressAt(bar, bar.StarRect, 0x204);
                Check(bar?.AskingForTest == true, "picker bar: a right-click asks about this app, in the bar itself");
                if (bar != null) PressAt(bar, bar.PillForTest(0));
                Check(j.BarForTest == null && FindSettings.Load().PickerOff.Contains("RefillTests"), "picker bar: Not in this app is kept");
                j.Front(x.H); Soon(() => false, 700);
                Check(j.BarForTest == null, "picker bar: and it stays away from it");
            }
        }
    }

    static void PickerGoneTests()
    {
        string start = Path.Combine(root, "gone start"), goal = Path.Combine(root, "gone goal"); Directory.CreateDirectory(start); Directory.CreateDirectory(goal);
        var files = new List<string> { Put(goal, "a.txt", "x") }; var folders = new List<string> { goal }; var front = IntPtr.Zero;
        using (var j = Jumper(() => front, files, folders))
        {
            j.Set(true, null);
            using (var x = PickOpen("message", start)) { front = x.H; j.Front(x.H); Soon(() => false, 1500); Check(x.H != IntPtr.Zero && j.BarForTest == null && j.HooksForTest == 1 && !j.TickingForTest, "picker bar: a message box is ignored, and looked at no more"); }
            using (var x = PickOpen("open", start))
            {
                front = x.H; j.Front(x.H); bool up = Soon(() => j.BarForTest?.Visible == true);
                x.P.Kill();
                Check(up && Soon(() => j.BarForTest == null && j.HooksForTest == 1 && !j.TickingForTest), "picker bar: that program ends, and nothing is left behind");
            }
            using (var x = PickOpen("open", start))
            {
                front = x.H; j.Front(x.H); bool up = Soon(() => j.BarForTest?.Visible == true);
                Native.PostMessage(x.H, 0x111, (IntPtr)2, IntPtr.Zero); j.Press(goal, false);   // Cancel, then a press on its way
                Check(up && Soon(() => !j.BusyForTest && j.BarForTest == null) && x.Until(s => s == "closed"), "picker bar: closed halfway, no harm", x.Now);
                front = (IntPtr)1; j.Front((IntPtr)1); Check(j.BarForTest == null, "picker bar: another window in front, no bar");
            }
            using (var x = PickOpen("open", start))
            {
                front = x.H; j.Front(x.H); bool up = Soon(() => j.BarForTest?.Visible == true);
                front = (IntPtr)1; Check(up && Soon(() => j.BarForTest == null, 2500), "picker bar: gone when another program is in front, even if Windows never said so");
                j.FullScreen = () => true; front = x.H; j.Front(x.H); Soon(() => false, 500); Check(j.BarForTest == null, "picker bar: nothing over a full screen game"); j.FullScreen = () => false;
            }
            using (var x = PickOpen("stuck", start))
            {
                Thread.Sleep(150); front = x.H; long worst = 0; var last = Stopwatch.StartNew();
                j.Front(x.H); j.Press(goal, false);
                Soon(() => { worst = Math.Max(worst, last.ElapsedMilliseconds); last.Restart(); return false; }, 1500);
                Check(worst < 250, "picker bar: a stuck program doesn't hold Refill up", worst + " ms");
            }
            // Windows' own word for it, where this desktop gets one
            using (var x = PickOpen("open", start)) { front = x.H; Native.SetForegroundWindow(x.H); if (Soon(() => j.BarForTest != null, 1500)) Check(true, "picker bar: comes by itself when the window is in front"); else Skipped("picker bar: comes by itself", "a hidden desktop has no window in front"); }
            j.Set(false, null);
            Check(j.HooksForTest == 0 && j.BarForTest == null && !j.TickingForTest, "picker bar: switched off, no hook, no bar, no timer");
        }
    }

    static void PickerSwitchTests()
    {
        string was = Paths.DataDir;
        try
        {
            Paths.DataDir = Path.Combine(root, "picker-switch"); Directory.CreateDirectory(Paths.DataDir);
            Check(!new FindSettings().Picker && !FindSettings.Load().Picker, "picker switch: off until turned on");
            if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext)) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            using (var host = new FindHost(new History(Path.Combine(Paths.DataDir, "h.log")), p => { }))
            {
                host.Take = (h, id, m, v) => true; host.Give = (h, id) => { };
                host.Sync(); Check(host.PickerForTest == null, "picker switch: off, nothing is made at all");
                var f = FindSettings.Load(); f.Picker = true; f.PickerOff.Add("notes"); f.PickerOff.Add("My app"); f.Save();
                var back = FindSettings.Load(); Check(back.Picker && back.PickerOff.SequenceEqual(new[] { "notes", "My app" }) && !back.Latest && back.Key == "Alt+Space", "picker switch: saved and read, the rest untouched");
                host.Sync(); Check(host.PickerForTest?.HooksForTest == 1, "picker switch: on, one hook", host.PickerForTest?.HooksForTest + "");
                f.Picker = false; f.Save(); host.Sync(); Check(host.PickerForTest.HooksForTest == 0 && !host.PickerForTest.TickingForTest, "picker switch: off again, no hook");
            }
            string online = Put(Paths.DataDir, "here.txt", "x");
            Check(!FileOps.OnlineOnly(File.GetAttributes(online)) && FileOps.OnlineOnly((FileAttributes)0x400000), "picker: online-only files are told from the rest");
        }
        finally { Paths.DataDir = was; }
    }
}
