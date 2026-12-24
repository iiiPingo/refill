using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using Refill;

static partial class Test
{
    // the premium look: the page gradient behind every control, glass cards, the juicy accent
    static void PremiumTests()
    {
        var keep = Theme.Mode;
        try
        {
            foreach (ThemeMode m in new[] { ThemeMode.Dark, ThemeMode.Oled })
            {
                Theme.SetMode(m);
                string tn = m.ToString();
                using (var f = new Form { ClientSize = new Size(640, 420), BackColor = Theme.Bg })
                {
                    var page = new SPanel { Bounds = new Rectangle(200, 20, 420, 380), BackColor = Theme.Bg };
                    var lab = new SLabel { Bounds = new Rectangle(10, 10, 200, 30), BackColor = Theme.Bg, ForeColor = Theme.Text, Text = "Hello" };
                    var card = new SPanel { Bounds = new Rectangle(10, 60, 300, 120), BackColor = Theme.Card };
                    var inCard = new SLabel { Bounds = new Rectangle(10, 10, 200, 30), BackColor = Theme.Card, ForeColor = Theme.Text, Text = "Card" };
                    card.Controls.Add(inCard); page.Controls.Add(lab); page.Controls.Add(card); f.Controls.Add(page);
                    f.CreateControl();
                    using (var b = new Bitmap(lab.Width, lab.Height, PixelFormat.Format32bppArgb))
                    {
                        lab.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                        var px = b.GetPixel(b.Width - 2, b.Height / 2);
                        var want = Sample(f.ClientSize, 200 + 10 + lab.Width - 2, 20 + 10 + lab.Height / 2);
                        Check(px.A == 255 && Near(px, want, 6), tn + ": a label on the page shows the page gradient behind it", px + " vs " + want);
                    }
                    using (var b = new Bitmap(inCard.Width, inCard.Height, PixelFormat.Format32bppArgb))
                    {
                        inCard.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                        var px = b.GetPixel(b.Width - 2, b.Height / 2);
                        var under = Sample(f.ClientSize, 200 + 10 + 10 + inCard.Width - 2, 20 + 60 + 10 + inCard.Height / 2);
                        var want = Palette.Over(under, Theme.Glass(Theme.Card));
                        Check(px.A == 255 && Near(px, want, 6), tn + ": a label on a card shows the card's glass over the gradient", px + " vs " + want);
                    }
                }
            }
        }
        finally { Theme.SetMode(keep); }

        PremiumContrast();
        LogoFollowsAccent();
        PremiumCanvas();
        PremiumLeftovers();
        PremiumExtension();
        PremiumSource();
    }

    static double Lum(Color c) { double F(int v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); } return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B); }
    static double Ratio(Color a, Color b) { double x = Lum(a), y = Lum(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }

    // the logo: gold with the default accent, the accent otherwise, white while the glass is plain black and white
    static void LogoFollowsAccent()
    {
        bool allow = GlassUi.Allow, keepAccent = GlassUi.KeepAccent, want = GlassUi.Want;
        Color Cup(Bitmap b) => b.GetPixel(b.Width / 2, (int)(b.Height * .64));
        try
        {
            GlassUi.Allow = false; Theme.SetAccent(Theme.DefaultAccent);
            Check(Theme.LogoCup == Theme.LogoGold, "logo: the default accent gives the gold cup");
            var gold = Theme.AppIcon;
            using (var f = new Form { Icon = Theme.AppIcon, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-9000, 0) })
            {
                f.Show();
                var blue = Color.FromArgb(76, 168, 255);
                Theme.SetAccent(blue); Theme.FreshIcons();
                Check(!ReferenceEquals(f.Icon, gold) && ReferenceEquals(f.Icon, Theme.AppIcon), "logo: an open window takes the new icon at once");
                using (var small = new Icon(Theme.AppIcon, 32, 32)) using (var b = small.ToBitmap())
                    Check(Math.Abs(Cup(b).B - blue.B) < 25 && Math.Abs(Cup(b).R - blue.R) < 25, "logo: the window icon's cup is the accent", Cup(b).ToString());
                GlassUi.Allow = GlassUi.Want = true; GlassUi.KeepAccent = false; Theme.FreshIcons();
                Check(!GlassUi.Mono || Theme.LogoCup.ToArgb() == Color.White.ToArgb(), "logo: black and white glass gives the white cup");
                using (var small = new Icon(Theme.AppIcon, 16, 16)) using (var b = small.ToBitmap())
                {
                    // white tab, white cup: the dark line between them has to stay dark
                    double darkest = 1; for (int y = 4; y < 9; y++) darkest = Math.Min(darkest, b.GetPixel(9, y).GetBrightness());
                    Check(!GlassUi.Mono || darkest < .3, "logo: at 16 px the white tab and the white cup stay apart", darkest.ToString("0.00"));
                }
            }
            GlassUi.Allow = false;
            Theme.SetAccent(Color.FromArgb(30, 30, 60));
            Check(Ratio(Theme.LogoCup, Theme.LogoTile) >= 3, "logo: a dark accent is lifted until the cup shows on the tile", Ratio(Theme.LogoCup, Theme.LogoTile).ToString("0.0"));
            string sheet = Environment.GetEnvironmentVariable("REFILL_LOGO_SHEET");
            if (sheet != null)
                using (var s = new Bitmap(900, 760)) using (var g = Graphics.FromImage(s))
                {
                    g.Clear(Color.FromArgb(40, 40, 44)); int row = 0;
                    foreach (var cup in new[] { Theme.LogoGold, Color.White, Color.FromArgb(76, 168, 255), Color.FromArgb(255, 92, 158) })
                    {
                        int x = 10; foreach (var px in new[] { 16, 20, 24, 32, 48, 128 }) using (var b = Theme.RenderLogo(px, cup)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor; int z = px < 40 ? 5 : 1; g.DrawImage(b, new Rectangle(x, 10 + row * 185, px * z, px * z)); x += px * z + 12; }
                        row++;
                    }
                    s.Save(sheet);
                }
        }
        finally { GlassUi.Allow = allow; GlassUi.KeepAccent = keepAccent; GlassUi.Want = want; Theme.SetAccent(Theme.DefaultAccent); Theme.FreshIcons(); }
    }

    // small print reads everywhere on the gradient: its lightest and darkest spots, under the glow, on every glass
    static void PremiumContrast()
    {
        var keep = Theme.Mode;
        try
        {
            foreach (var accent in new[] { Theme.DefaultAccent, Color.FromArgb(0x4C, 0xA8, 0xFF), Color.FromArgb(0xFF, 0x6F, 0xA8) })
                foreach (ThemeMode m in new[] { ThemeMode.Dark, ThemeMode.Oled })
                {
                    Theme.SetMode(m); Theme.SetAccent(accent);
                    var low = new List<string>();
                    double worst = 99; string worstAt = "";
                    using (var b = new Bitmap(980, 680, PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(b))
                    using (var f = new Form { ClientSize = b.Size, BackColor = Theme.Bg })
                    {
                        Theme.Back(g, f);
                        for (int y = 4; y < b.Height; y += 52)
                            for (int x = 4; x < b.Width; x += 60)
                            {
                                var under = b.GetPixel(x, y);
                                foreach (var surf in new[] { ("page", under), ("card", Palette.Over(under, Theme.Glass(Theme.Card))), ("hovered card", Palette.Over(under, Theme.Glass(Theme.CardHover))), ("button", Palette.Over(under, Theme.Glass(Theme.CardHi))) })
                                    foreach (var fg in new[] { ("text", Theme.Text), ("notes", Theme.Sub), ("times", Theme.Dim), ("errors", Theme.Red) })
                                    {
                                        double r = Ratio(fg.Item2, surf.Item2);
                                        if (r < worst) { worst = r; worstAt = fg.Item1 + " on " + surf.Item1 + " at " + x + "," + y; }
                                        if (r < (fg.Item1 == "times" || fg.Item1 == "errors" ? 3.0 : 4.5) && low.Count < 4) low.Add(fg.Item1 + " on " + surf.Item1 + " at " + x + "," + y + " " + r.ToString("0.00"));
                                    }
                            }
                    }
                    Check(low.Count == 0, "contrast: " + m + " with accent " + Theme.Hex(accent) + ": small print reaches 4.5 to 1 all over the page (Dim and Red: the kit's 3 to 1)", "worst " + worst.ToString("0.00") + " (" + worstAt + "); " + string.Join(", ", low));
                }
            Theme.SetMode(ThemeMode.Dark); Theme.SetAccent(Theme.DefaultAccent);
            // the words on a juicy accent button: dark ink on the default accent's top and bottom
            var top = Theme.Mix(Theme.Accent, Color.White, 0.3f);
            Check(Ratio(Theme.Ink, top) >= 4.5 && Ratio(Theme.Ink, Theme.Mix(Theme.Accent, Color.Black, 0.12f)) >= 4.5, "contrast: the label on an accent button reads on all of its gradient");
        }
        finally { Theme.SetMode(keep); Theme.SetAccent(Theme.DefaultAccent); }
    }

    // the gradient is made once per window size, theme and accent; painting again (idle, hover, a timer) never remakes it
    static void PremiumCanvas()
    {
        Theme.SetMode(ThemeMode.Dark);
        using (var b = new Bitmap(300, 200))
        using (var g = Graphics.FromImage(b))
        using (var f = new Form { ClientSize = new Size(731, 517), BackColor = Theme.Bg })
        {
            Theme.Back(g, f);
            int n = Theme.CanvasBuildsForTest;
            for (int i = 0; i < 25; i++) Theme.Back(g, f);
            Check(Theme.CanvasBuildsForTest == n, "canvas: painting the same window again reuses its gradient (no work while idle)", (Theme.CanvasBuildsForTest - n) + " rebuilds");
            Theme.SetMode(ThemeMode.Oled); f.BackColor = Theme.Bg; Theme.Back(g, f);
            Check(Theme.CanvasBuildsForTest == n + 1, "canvas: a new theme makes one new gradient");
            Theme.SetMode(ThemeMode.Dark); f.BackColor = Theme.Bg; Theme.Back(g, f);
            Check(Theme.CanvasBuildsForTest == n + 1, "canvas: going back to Dark uses the one already made");
        }
        // every surface key is a different colour, so a control's background says exactly which glass it sits on
        foreach (ThemeMode m in new[] { ThemeMode.Dark, ThemeMode.Oled })
        {
            Theme.SetMode(m);
            var keys = new[] { Theme.Bg, Theme.Card, Theme.CardSoft, Theme.CardHi, Theme.CardHover, Theme.Btn, Theme.BtnHover, Theme.Chip, Theme.NavHover };
            Check(keys.Select(c => c.ToArgb()).Distinct().Count() == keys.Length && keys.All(Theme.IsSurface) && !Theme.IsSurface(Theme.Field) && !Theme.IsSurface(Theme.Accent),
                m + ": every surface has its own key, inputs and the accent stay plain");
        }
        Theme.SetMode(ThemeMode.Dark);
        // a scrolled page carries the gradient with its content, so scrolling copies pixels that still line up
        using (var f = new Form { ClientSize = new Size(500, 400) })
        {
            var page = new SPanel { Bounds = new Rectangle(100, 50, 300, 200), AutoScroll = true, BackColor = Theme.Bg };
            var tall = new SLabel { Bounds = new Rectangle(0, 0, 200, 1000), BackColor = Theme.Bg };
            page.Controls.Add(tall); f.Controls.Add(page); f.CreateControl();
            page.AutoScrollPosition = new Point(0, 300);
            var o = Theme.Origin(tall, out var top);
            Check(top == f && o.X == 100 + tall.Left - page.AutoScrollPosition.X && o.Y == 50 + tall.Top - page.AutoScrollPosition.Y, "canvas: a scrolled page's content keeps its spot on the gradient", o + " " + tall.Location + " " + page.AutoScrollPosition);
        }
    }

    // the bug hunt's leftovers that can be checked away from Windows
    static void PremiumLeftovers()
    {
        // a rule added from the watcher's "Always" popup shows among the rules on Folders, and this window's next save keeps it
        string box = Path.Combine(root, "premium-rules");
        Directory.CreateDirectory(box);
        var st = new Settings { FilesRoot = Path.Combine(box, "Files"), WatchDownloads = false };
        var w = new MainWindow(st, new History(Path.Combine(box, "h.log")), new Snapshot(Path.Combine(box, "s.txt"))) { forTest = true };
        try
        {
            var disk = new Settings();
            disk.Rules.Add(new Rule { BySite = true, Pattern = "nexusmods.com", Kind = Kind.Archives });
            disk.NeverTouch.Add("*.part");
            Check(w.TakeInRulesForTest(disk) && st.Rules.Count == 1 && st.Rules[0].Pattern == "nexusmods.com" && st.NeverTouch.Contains("*.part"), "leftover: a rule added from the Always popup reaches the open window");
            Check(!w.TakeInRulesForTest(disk), "leftover: nothing new, nothing redrawn");
        }
        finally { w.Dispose(); }
        var src = File.ReadAllText(Path.Combine(SrcDir(), "Watcher.cs"));
        Check(src.Contains("Rule added (Folders page)") && !src.Contains("Rules page"), "leftover: the Always popup points to the Folders page, where the rules are");

        // the popup wears the app's look: theme and accent from /ping, only for the paired extension
        var api = new Settings { DlToken = "pair-9", DlBrowser = true, Theme = "oled", Accent = "#4CA8FF" };
        var p = LocalApi.Handle(Req("GET", "/ping", origin: "chrome-extension://abc", token: "pair-9"), api);
        Check(p.body.Contains("\"theme\":\"oled\"") && p.body.Contains("\"accent\":\"#4CA8FF\""), "extension look: the paired popup gets Refill's theme and accent", p.body);
        p = LocalApi.Handle(Req("GET", "/ping", origin: "chrome-extension://abc"), api);
        Check(!p.body.Contains("theme") && !p.body.Contains("accent"), "extension look: nothing for an unpaired caller", p.body);
        api.Accent = ""; api.Theme = "dark";
        p = LocalApi.Handle(Req("GET", "/ping", origin: "chrome-extension://abc", token: "pair-9"), api);
        Check(p.body.Contains("\"accent\":\"" + Theme.Hex(Theme.DefaultAccent) + "\""), "extension look: no accent picked sends the default one", p.body);
    }

    static string SrcDir()
    {
        var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        for (; d != null; d = d.Parent)
        {
            if (Directory.Exists(Path.Combine(d.FullName, "src")) && Directory.Exists(Path.Combine(d.FullName, "extension"))) return Path.Combine(d.FullName, "src");
            if (Directory.Exists(Path.Combine(d.FullName, "refill", "src"))) return Path.Combine(d.FullName, "refill", "src");
        }
        return Path.GetFullPath(Path.Combine("..", "src"));
    }

    // the extension: the new popup, its switches and history, nothing new asked of the browser
    static void PremiumExtension()
    {
        var st = new Settings { DlToken = "tok-p", DlPort = 17345 };
        string err = BrowserExtension.Export(st, out string dir);
        Check(err == null, "extension: written", err);
        string html = File.ReadAllText(Path.Combine(dir, "popup.html")), js = File.ReadAllText(Path.Combine(dir, "popup.js")), bg = File.ReadAllText(Path.Combine(dir, "background.js"));
        string css = File.Exists(Path.Combine(dir, "popup.css")) ? File.ReadAllText(Path.Combine(dir, "popup.css")) : "";
        Check(css.Length > 0 && html.Contains("popup.css") && File.Exists(Path.Combine(dir, "fonts", "Lexend-Medium.ttf")) && File.Exists(Path.Combine(dir, "fonts", "Lexend-Bold.ttf")) && File.Exists(Path.Combine(dir, "fonts", "OFL.txt")),
            "extension: the new look's style sheet and Lexend (with its licence) are written out");
        foreach (var id in new[] { "enabled", "menus", "badge", "keepHist", "small", "minMB", "clear", "history", "token", "save" })
            Check(Regex.Matches(html, "id=\"" + id + "\"").Count == 1, "extension: popup has one #" + id);
        Check(html.Contains(">Clear history<"), "extension: a Clear history button");
        Check(bg.Contains("HISTORY_MAX") && bg.Contains("async function remember(") && Regex.Matches(bg, "remember\\(").Count >= 4, "extension: every hand-over (browser downloads, right-click link, page pictures) lands in the history");
        Check(bg.Contains("if (!s.history) return;") && bg.Contains("if (!s.badge) return;") && bg.Contains("if (!s.menus) return;"), "extension: the history, badge and menu switches are obeyed");
        Check(bg.Contains("X-Refill-Token") && bg.Contains("\"/add\"") && bg.Contains("\"/ping\"") && bg.Contains("127.0.0.1:"), "extension: the bridge to Refill is unchanged");
        var man = MiniJson.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json"))) as Dictionary<string, object>;
        var perms = ((man["permissions"] as List<object>) ?? new List<object>()).OfType<string>().OrderBy(x => x).ToList();
        Check(string.Join(",", perms) == "activeTab,contextMenus,cookies,downloads,scripting,storage", "extension: asks the browser for nothing new", string.Join(",", perms));
        foreach (var f in Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories).Where(x => x.EndsWith(".js") || x.EndsWith(".html") || x.EndsWith(".css") || x.EndsWith(".json")))
        {
            var bytes = File.ReadAllBytes(f);
            Check(!(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) && !Encoding.UTF8.GetString(bytes).Contains("\u2014"), "extension: " + Path.GetFileName(f) + " has no BOM and no em dash");
        }
        // the history is built with text nodes; the only markup is our own drawings
        Check(!Regex.IsMatch(js, "innerHTML\\s*=\\s*[^'\"]*(\\.n|name|site|note|status)") && js.Contains("textContent = name"), "extension: names and sites from pages are shown as text, never as markup");
    }

    // the rules every change keeps: no BOM, no em dash in what's shown
    static void PremiumSource()
    {
        var src = SrcDir();
        var bad = new List<string>();
        foreach (var f in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(f);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) bad.Add(Path.GetFileName(f) + " (BOM)");
            foreach (Match m in Regex.Matches(Encoding.UTF8.GetString(bytes), "\"(?:[^\"\\\n]|\\.)*\""))
                if (m.Value.Contains("\u2014")) { bad.Add(Path.GetFileName(f) + ": " + m.Value); break; }
        }
        Check(bad.Count == 0, "source: no BOM and no em dash in any text shown", string.Join("; ", bad.Take(5)));
    }

    // the page picture at one point of a window this size
    static Color Sample(Size window, int x, int y)
    {
        using (var b = new Bitmap(window.Width, window.Height, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(b))
        using (var f = new Form { ClientSize = window, BackColor = Theme.Bg })
        {
            Theme.Back(g, f);
            return b.GetPixel(x, y);
        }
    }

    static bool Near(Color a, Color b, int tol) => Math.Abs(a.R - b.R) <= tol && Math.Abs(a.G - b.G) <= tol && Math.Abs(a.B - b.B) <= tol;
}
