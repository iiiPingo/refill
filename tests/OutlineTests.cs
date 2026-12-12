using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// Dec 12: the stray outline on buttons and switches, and Minibar's "Apply to all apps"
static partial class Test
{
    static void OutlineTests()
    {
        const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104, WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_NCLBUTTONDOWN = 0x00A1;
        FocusRing.SetForTest(false);
        Check(!FocusRing.Keyboard, "outline: no focus ring until the keyboard is used");
        FocusRing.Saw(WM_KEYDOWN, System.Windows.Forms.Keys.Enter); FocusRing.Saw(WM_KEYDOWN, System.Windows.Forms.Keys.Space); FocusRing.Saw(WM_KEYDOWN, System.Windows.Forms.Keys.A);
        Check(!FocusRing.Keyboard, "outline: typing, Enter and Space don't turn rings on");
        FocusRing.Saw(WM_SYSKEYDOWN, System.Windows.Forms.Keys.Tab); FocusRing.Saw(WM_KEYDOWN, System.Windows.Forms.Keys.Tab, true); FocusRing.Saw(WM_KEYDOWN, System.Windows.Forms.Keys.Left, true);
        Check(!FocusRing.Keyboard, "outline: Alt+Tab and Windows+arrow (switching or snapping windows) don't turn rings on");
        FocusRing.Saw(WM_KEYDOWN, System.Windows.Forms.Keys.Tab);
        Check(FocusRing.Keyboard, "outline: Tab turns the ring on (keyboard users still see where they are)");
        FocusRing.Saw(WM_LBUTTONDOWN, System.Windows.Forms.Keys.None);
        Check(!FocusRing.Keyboard, "outline: the next click takes it away");
        FocusRing.Saw(WM_KEYDOWN, System.Windows.Forms.Keys.Down); FocusRing.Saw(WM_RBUTTONDOWN, System.Windows.Forms.Keys.None);
        Check(!FocusRing.Keyboard, "outline: arrow keys turn it on, a right click takes it away");
        FocusRing.Saw(WM_KEYDOWN, System.Windows.Forms.Keys.Tab); FocusRing.Saw(WM_NCLBUTTONDOWN, System.Windows.Forms.Keys.None);
        Check(!FocusRing.Keyboard, "outline: a press on the title bar takes it away too");
        FocusRing.SetForTest(false);

        // the popup's buttons never take the focus: a TopMost form focuses its first control when it shows
        var host = new PopupHost();
        var it = new PopupItem { Title = "Downloaded cat.jpg", Sub = "120 KB" };
        it.Buttons.Add(("Open", true, () => null));
        it.Buttons.Add(("Show", false, () => null));
        var pop = new Popup(it, host);
        try
        {
            var btns = pop.Controls.OfType<FlatBtn>().ToList();
            Check(btns.Count == 2 && btns.All(b => !b.TakesFocus && !b.TabStop), "outline: the popup's Open and Show buttons can't take the focus");
        }
        finally { pop.Dispose(); host.Dispose(); }
        var fb = new FlatBtn("x", 1f);
        Check(fb.TakesFocus && fb.TabStop, "outline: buttons in windows still take the focus (Tab works)");
        fb.Dispose();

        // no control paints a ring from Focused alone any more
        foreach (var f in Directory.GetFiles(SrcDir(), "*.cs", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(f);
            if (name == "Controls.cs" || name == "Dialogs.cs") continue;
            var bad = File.ReadAllLines(f).Select((l, i) => (l, i)).Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.l, @"(\(|\s|!)Focused\s*(\?|&&|\))") && x.l.Contains("Stroke")).ToList();
            Check(bad.Count == 0, "outline: " + name + " draws no ring from Focused alone", bad.Count > 0 ? "line " + (bad[0].i + 1) : "");
        }
        var ctl = File.ReadAllText(Path.Combine(SrcDir(), "Controls.cs"));
        Check(!System.Text.RegularExpressions.Regex.IsMatch(ctl, @"if \(Focused[ )&]"), "outline: Controls.cs draws no ring from Focused alone");
        var prog = File.ReadAllText(Path.Combine(SrcDir(), "Program.cs"));
        Check(prog.Split(new[] { "FocusRing.Install()" }, StringSplitOptions.None).Length == 3, "outline: the window and the watcher both install the keyboard check");

        // Minibar's "Apply to all apps": the open window takes the new theme and accent at once and keeps them
        string box = Path.Combine(root, "outline-theme");
        Directory.CreateDirectory(box);
        var oldMode = Theme.Mode; var oldAccent = Theme.Accent;
        Theme.SetMode(ThemeMode.Dark); Theme.SetAccent(Theme.DefaultAccent);
        var st = new Settings { FilesRoot = Path.Combine(box, "Files"), WatchDownloads = false, Theme = "dark", Accent = "" };
        var w = new MainWindow(st, new History(Path.Combine(box, "h.log")), new Snapshot(Path.Combine(box, "s.txt"))) { forTest = true };
        try
        {
            var disk = new Settings { Theme = "light", Accent = "#4fc3f7" };
            Check(w.TakeOutsideTheme(disk), "theme sync: a theme written by Minibar reaches the open window");
            Check(Theme.Mode == ThemeMode.Light && Theme.Accent.ToArgb() == System.Drawing.Color.FromArgb(0x4F, 0xC3, 0xF7).ToArgb(), "theme sync: Light and the new accent are in use", Theme.Mode + " " + Theme.Hex(Theme.Accent));
            Check(st.Theme == "light" && st.Accent == "#4FC3F7", "theme sync: kept, so this window's next save doesn't put the old theme back", st.Theme + " " + st.Accent);
            Check(!w.TakeOutsideTheme(disk), "theme sync: nothing new, nothing rebuilt");
            var dflt = new Settings { Theme = "oled", Accent = Theme.Hex(Theme.DefaultAccent) };
            Check(w.TakeOutsideTheme(dflt) && st.Accent == "" && Theme.Mode == ThemeMode.Oled, "theme sync: the default accent is kept as the default (empty), OLED works", st.Accent + " " + Theme.Mode);
        }
        finally { w.Dispose(); Theme.SetMode(oldMode); Theme.SetAccent(oldAccent); }
        Check(Native.WM_MBTHEME == 0 || Native.WM_MBTHEME != Native.WM_CHANGED, "theme sync: Minibar's message is its own");
        var watcherSrc = File.ReadAllText(Path.Combine(SrcDir(), "Watcher.cs"));
        Check(watcherSrc.Contains("WM_MBTHEME") && File.ReadAllText(Path.Combine(SrcDir(), "MainWindow.cs")).Contains("WM_MBTHEME"), "theme sync: the watcher and the window both listen for Minibar.Theme.v1");
        // the white outline round the popup and the Quick window: Windows draws DWMWA_BORDER_COLOR solid
        var keepMode = Theme.Mode;
        try
        {
            foreach (var m in new[] { ThemeMode.Dark, ThemeMode.Oled })
            {
                Theme.SetMode(m);
                int e = Theme.EdgeRef(Theme.Card);
                int r = e & 255, gg = (e >> 8) & 255, b = (e >> 16) & 255;
                Check(r < 110 && gg < 110 && b < 110, "window edge: " + m + " popup border is a soft grey, not white", r + "," + gg + "," + b);
            }
            Theme.SetMode(ThemeMode.Light);
            int le = Theme.EdgeRef(Theme.Card);
            Check((le & 255) > 150, "window edge: Light popup border is a soft grey, not black", (le & 255).ToString());
        }
        finally { Theme.SetMode(keepMode); }
        foreach (var f in Directory.GetFiles(SrcDir(), "*.cs", SearchOption.AllDirectories))
            foreach (var line in File.ReadAllLines(f))
                if (line.Contains("DwmSetWindowAttribute") && line.Contains(", 34,") && line.Contains("Theme.Border.R"))
                    Check(false, "window edge: " + Path.GetFileName(f) + " passes the see-through Border straight to Windows");
        Check(true, "window edge: no window passes a see-through colour as its border");
    }
}
