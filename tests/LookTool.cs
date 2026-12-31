using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Refill;

// RefillTests --look <script> <folder>: the real window on the glass, with made-up files, driven by a small script and
// photographed from the glass itself (nothing on the screen gets in). One order a line:
//   theme dark|oled · zoom 150 · size 1200 800 · set <Settings member> <value> · page 9 · section general · search words
//   hover x y · click x y · right x y · key Down · wait 300 · call Method arg… · shot name · shotwin TypeName name · tree TypeName
static partial class Test
{
    static MainWindow lookAt;

    static void MakeUp(string dir)
    {
        string pics = Path.Combine(dir, "Files", "Images"), vids = Path.Combine(dir, "Files", "Videos"), docs = Path.Combine(dir, "Files", "Documents"), snips = Path.Combine(dir, "Snips"), shots = Path.Combine(dir, "Screenshots");
        foreach (var d in new[] { pics, vids, docs, snips, shots }) Directory.CreateDirectory(d);
        var names = new[] { "Coast at dusk", "Green hills", "Desert road", "Snow line", "Harbour", "Old bridge", "Red leaves", "Night city", "Lake", "Sunflowers" };
        for (int i = 0; i < names.Length; i++)
        {
            Paint(Path.Combine(pics, names[i] + ".png"), 640, i % 3 == 1 ? 800 : 420, i);
            File.SetLastWriteTime(Path.Combine(pics, names[i] + ".png"), DateTime.Now.AddHours(-i * 7));
        }
        for (int i = 0; i < 4; i++) { Paint(Path.Combine(snips, "Snip " + (i + 1) + ".png"), 500, 300, i + 20); Paint(Path.Combine(shots, "Screenshot " + (i + 1) + ".png"), 640, 360, i + 30); }
        File.WriteAllText(Path.Combine(docs, "Recipe.txt"), "Flour, water, salt."); File.WriteAllText(Path.Combine(docs, "Packing list.md"), "# Packing\n- socks\n- charger");
        File.WriteAllBytes(Path.Combine(vids, "Waves.mp4"), new byte[4000]);
    }

    static void Paint(string file, int w, int h, int seed)
    {
        var rnd = new Random(seed * 77 + 5);
        Color C() => Color.FromArgb(rnd.Next(30, 220), rnd.Next(30, 220), rnd.Next(30, 220));
        using (var b = new Bitmap(w, h))
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var br = new LinearGradientBrush(new Rectangle(0, 0, w, h), C(), C(), 90f)) g.FillRectangle(br, 0, 0, w, h);
            using (var br = new SolidBrush(Color.FromArgb(230, C()))) g.FillEllipse(br, rnd.Next(w / 2), rnd.Next(h / 3), h / 4, h / 4);
            for (int i = 0; i < 3; i++)
                using (var br = new SolidBrush(C())) { int y = h / 2 + i * h / 7; g.FillClosedCurve(br, new[] { new Point(-50, h + 50), new Point(-20, y + rnd.Next(40)), new Point(w / 3, y - rnd.Next(60)), new Point(2 * w / 3, y + rnd.Next(50)), new Point(w + 20, y - rnd.Next(40)), new Point(w + 50, h + 50) }, FillMode.Winding, .4f); }
            b.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    static int LookTool(string script, string outDir)
    {
        Directory.CreateDirectory(outDir);
        string pretty = Environment.GetEnvironmentVariable("REFILL_LOOK_HOME"); if (!string.IsNullOrEmpty(pretty) && !Directory.Exists(pretty)) root = pretty;   // a short made-up path for pictures that are shown
        string home = Path.Combine(root, "Made up"); MakeUp(home);
        data = Path.Combine(root, "AppData"); Directory.CreateDirectory(data); Paths.DataDir = data;
        OsuAway(root);
        // a made-up Claude, so a press on Connect never reaches the real one's settings
        string claude = Path.Combine(root, "Claude Local"), claudeHome = Path.Combine(claude, "Claude-Data", "claude_test"); Directory.CreateDirectory(claudeHome);
        File.WriteAllText(Path.Combine(claudeHome, "Preferences"), "{}"); ClaudeLink.LocalForTest = claude; ClaudeLink.RoamingForTest = Path.Combine(root, "Claude Roaming");
        ExplorerMenu.FakeForTest = () => false; MainWindow.TakesDrops = false; QuickWindow.AddHook = FakeAdd;
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        GlassUi.ResetForTest(); GlassUi.ForTest = true; GlassUi.Allow = true;
        var st = new Settings { FilesRoot = Path.Combine(home, "Files"), WatchDownloads = false, DlFolder = Path.Combine(home, "Downloads"), Zoom = 100 };
        Directory.CreateDirectory(st.DlFolder);  st.Cv.On = true;
        st.Linked.Add(new LinkedFolder { Id = "aaaa11", Path = Path.Combine(home, "Snips"), Name = "Snips" });
        st.Linked.Add(new LinkedFolder { Id = "bbbb22", Path = Path.Combine(home, "Screenshots"), Name = "Screenshots" });
        var lines = File.ReadAllLines(script).Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').ToList();
        bool Before(string l) => l.StartsWith("set ") || l.StartsWith("theme ") || l.StartsWith("zoom ") || l.StartsWith("osu ") || l == "setup new";
        foreach (var l in lines.TakeWhile(Before)) Order(l, st, outDir);
        st.ToGlass(); GlassUi.Start(); Theme.SetMode(Theme.ParseMode(st.Theme)); Theme.Zoom = st.Zoom / 100f;
        if (Theme.TryHex(st.Accent, out var acc)) Theme.SetAccent(acc);
        st.Save();
        var hist = new History(Path.Combine(data, "history.log"));
        try
        {
            using (var w = lookAt = new MainWindow(st, hist, new Snapshot(Path.Combine(data, "s.txt"))) { forTest = true, Text = "TEST", ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) })
            {
                Application.AddMessageFilter(new NoLeave());
                w.Show(); w.ClientSize = new Size(1180, 780); w.SyncGlass(); Pump(500);
                foreach (var l in lines.SkipWhile(Before))
                {
                    try { Order(l, st, outDir); }
                    catch (Exception ex) { Console.WriteLine("!! " + l + ": " + (ex.InnerException ?? ex)); }
                }
                w.Close();
            }
            string crash = Path.Combine(data, "crash.log"); if (File.Exists(crash)) Console.WriteLine("CRASH LOG\n" + File.ReadAllText(crash));
            return 0;
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    static int kept;
    static void Kept(MainWindow w, string outDir, string name) { using (var b = GlassUi.Of(w)?.Shot()) b?.Save(Path.Combine(outDir, name + "-" + (kept++).ToString("000") + ".png"), System.Drawing.Imaging.ImageFormat.Png); }
    static PopupHost upPopups;
    static Form LookWin(string type) => Application.OpenForms.Cast<Form>().Where(f => f.Visible && !(f is MainWindow)).LastOrDefault(f => type == "*" || f.GetType().Name == type) ?? (type == "main" ? lookAt : null);
    static string lookOn = "main";

    static void Mouse(string what, int x, int y)
    {
        var f = LookWin(lookOn) ?? lookAt;
        Control c = f; var p = new Point(x, y);
        while (true) { var k = c.GetChildAtPoint(p, GetChildAtPointSkip.Invisible | GetChildAtPointSkip.Disabled); if (k == null) break; p = new Point(p.X - k.Left, p.Y - k.Top); c = k; }
        IntPtr at = (IntPtr)((p.Y << 16) | (p.X & 0xffff));
        Console.WriteLine("  " + what + " " + x + "," + y + " on " + c.GetType().Name + " '" + c.Text + "'");
        var g = GlassUi.Of(f); if (g != null) g.MouseForTest = () => new Point(x, y);
        SendMessage(c.Handle, 0x200, IntPtr.Zero, at);
        if (what == "hover") return;
        int down = what == "right" ? 0x204 : 0x201;
        SendMessage(c.Handle, down, (IntPtr)(what == "right" ? 2 : 1), at); Pump(60);
        if (what == "hold") return;   // the button stays down for the picture
        if (!c.IsDisposed) SendMessage(c.Handle, down + 1, IntPtr.Zero, at);
    }
    // the real mouse is somewhere else, so Windows says at once that it left
    sealed class NoLeave : IMessageFilter { public bool PreFilterMessage(ref Message m) => m.Msg == 0x2A3; }

    static Point recAt; static int recNo;
    static void Order(string line, Settings st, string outDir)
    {
        var a = line.Split(' '); string rest = line.Length > a[0].Length ? line.Substring(a[0].Length + 1) : ""; var w = lookAt;
        switch (a[0])
        {
            case "set":
                {
                    var p = typeof(Settings).GetMember(a[1]).First(); string v = rest.Length > a[1].Length ? rest.Substring(a[1].Length + 1) : "";
                    var t = p is FieldInfo fi ? fi.FieldType : ((PropertyInfo)p).PropertyType;
                    object o = t.IsEnum ? Enum.Parse(t, v) : Convert.ChangeType(v, t, System.Globalization.CultureInfo.InvariantCulture);
                    if (p is FieldInfo f2) f2.SetValue(st, o); else ((PropertyInfo)p).SetValue(st, o);
                    if (w != null) { st.ToGlass(); GlassUi.WakeAll(); }
                    break;
                }
            case "osu":   // osu <how many made-up replays>: osu mode on, the newest with a picture (before the window)
                {
                    OsuSettings.Load().Set("mode", "on");
                    string from = Path.Combine(root, "exports"); Directory.CreateDirectory(from);
                    var maps = new[] { "Camellia - Exit This Earth [Expert]", "xi - Blue Zenith [Four Dimensions]", "DragonForce - Through the Fire [Legend]", "Kano - Stella-rium [Insane]", "sakuzyo - AXION [Hard]", "cYsmix - Peer Gynt [Extra]", "Demetori - Emotional Skyscraper [Lunatic]" };
                    for (int i = 0; i < int.Parse(a[1]); i++)
                    {
                        string f = Path.Combine(from, "Player - " + maps[i % maps.Length] + " (2026-12-" + (i + 10) + ") Osu.osr");
                        WriteReplay(f, 500000 + i * 1000, new DateTime(2026, 12, i + 10, 18, 0, 0, DateTimeKind.Utc));
                        string kept = OsuKept.Add(f);
                        if (i == int.Parse(a[1]) - 1 && OsuReplay.TryParse(kept, out var r, out _)) { string art = Path.Combine(root, "art.png"); Paint(art, 640, 360, 7); OsuArt.KeepShot(r, art); }
                    }
                    break;
                }
            case "osuvideo": File.WriteAllText(Path.Combine(root, "made.mp4"), "v"); OsuKept.Rendered(OsuKept.List()[0].Path, Path.Combine(root, "made.mp4")); w.TickKeptForTest(); break;
            case "accent": st.Accent = a[1]; if (Theme.TryHex(a[1], out var ac)) Theme.SetAccent(ac); GlassUi.WakeAll(); break;
            case "theme": if (w == null) st.Theme = a[1]; else w.SetTheme(Theme.ParseMode(a[1])); break;
            case "zoom": if (w == null) st.Zoom = int.Parse(a[1]); else w.SetZoom(int.Parse(a[1])); break;
            case "size": w.ClientSize = new Size(int.Parse(a[1]), int.Parse(a[2])); break;
            case "page": w.ShowPageForTest(int.Parse(a[1])); break;
            case "section": w.ShowPageForTest(9); w.SelectSectionForTest(a[1]); break;
            case "search": w.SearchSettingsForTest(rest); break;
            case "moves":   // made-up sorted files for Home and History
                {
                    var h = new History(Path.Combine(data, "history.log"));
                    foreach (var f in Directory.GetFiles(st.FilesRoot, "*", SearchOption.AllDirectories).Take(8))
                    { var m = h.Plan("b", Kind.Images, Path.Combine(root, "Downloads", Path.GetFileName(f)), f, 1000, "by its type", "example.com"); h.Done(m.Id); }
                    Pump(1500); return;
                }
            case "hsearch": w.HistoryBoxForTest.Box.Text = rest; break;
            case "scroll": { var p = a.Length > 2 ? (ScrollableControl)w.SectionForTest(a[2]) : (ScrollableControl)w.PageForTest(int.Parse(a[1].Split(',')[0])); p.AutoScrollPosition = new Point(0, int.Parse(a[1].Split(',').Last())); break; }
            case "on": lookOn = a[1]; break;
            case "hover": case "click": case "right": case "hold": Mouse(a[0], int.Parse(a[1]), int.Parse(a[2])); break;
            case "press": { var f = LookWin(lookOn) ?? lookAt; var b = AllControls(f).FirstOrDefault(c => c.Visible && c.Text == rest); if (b == null) { Console.WriteLine("  no '" + rest + "'"); break; } var q = f.PointToClient(b.PointToScreen(new Point(b.Width / 2, b.Height / 2))); Mouse("click", q.X, q.Y); break; }
            case "key": SendKeysTo(LookWin(lookOn) ?? lookAt, rest); break;
            case "wait": Pump(int.Parse(a[1])); return;
            case "phone":   // phone open|blocked|public|asking|none|two <how many files>: made-up networks, this PC's own address
                {
                    PhoneNet.DoorHook = c => a[1] == "blocked" ? PhoneDoor.Blocked : a[1] == "public" ? PhoneDoor.PublicOnly : a[1] == "asking" ? PhoneDoor.Asking : PhoneDoor.Open;
                    var home = new NetCard { Name = "Wi-Fi", Network = "HomeNet", Ip = System.Net.IPAddress.Loopback };
                    PhoneNet.CardsHook = () => a[1] == "none" ? new List<NetCard>() : a[1] == "two" ? new List<NetCard> { home, new NetCard { Name = "Ethernet", Ip = System.Net.IPAddress.Parse("127.0.0.2") } } : new List<NetCard> { home };
                    PhoneWindow.ShowShelf = () => { };
                    PhoneWindow.Send(Directory.GetFiles(st.FilesRoot, "*", SearchOption.AllDirectories).Take(int.Parse(a[2])), Theme.Zoom); Pump(700); return;
                }
            case "upscale":   // upscale real|broken|offline <2x|4x|4K> <how many>: the real engine from REFILL_UPSCALER, or trouble
                {
                    if (a[1] == "off") { UpscaleWindow.Current?.Close(); return; }
                    if (a[1] == "offline") { Upscale.ExeForTest = null; UpscaleEngine.InstallForTest = (say, ct) => "no such host"; }
                    else if (a[1] == "getting") { Upscale.ExeForTest = null; UpscaleEngine.InstallForTest = (say, ct) => { say("Downloading Upscaler 42%…"); System.Threading.Thread.Sleep(3000); return "Stopped."; }; }
                    else { UpscaleEngine.InstallForTest = null; Upscale.ExeForTest = a[1] == "real" ? Environment.GetEnvironmentVariable("REFILL_UPSCALER") : @"C:\nothing\up.exe"; }
                    if (a.Length > 3)
                    {
                        var z = a[2] == "2x" ? UpSize.Twice : a[2] == "4x" ? UpSize.Four : UpSize.Fit4K;
                        var pics = Directory.GetFiles(st.FilesRoot, "*.png", SearchOption.AllDirectories).Take(int.Parse(a[3])).ToList();
                        typeof(MainWindow).GetMethod("UpscaleHere", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(w, new object[] { pics, z, UpStyle.Auto });
                        Pump(400);
                    }
                    return;
                }
            case "upwait": { var t = System.Diagnostics.Stopwatch.StartNew(); while (t.Elapsed.TotalSeconds < int.Parse(a[1]) && (UpscaleWindow.Working || w.LookViewForTest?.EditForTest?.State.Work is EditUpWork q && q.Failed == null)) Pump(50); Console.WriteLine("  waited " + t.Elapsed.TotalSeconds.ToString("0.0")); return; }
            case "edit": case "openedit": if (a[0] == "openedit") { w.LookOpensForTest = true; typeof(MainWindow).GetMethod("EditPicture", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(w, new object[] { Directory.GetFiles(st.FilesRoot, "*.png", SearchOption.AllDirectories).First() }); Pump(1200); return; } { var ed = w.LookViewForTest?.EditForTest; if (a[1] == "up") ed.StartUpscale(a[2] == "2x" ? UpSize.Twice : a[2] == "4x" ? UpSize.Four : UpSize.Fit4K, UpStyle.Auto); else ed.Press(a[1]); break; }
            case "openclip":   // openclip <file>: the video editor on a made-up clip, copied into the made-up folder first
                {
                    string to = Path.Combine(st.FilesRoot, "Videos", Path.GetFileName(rest)); File.Copy(rest, to, true); w.LookOpensForTest = true;
                    typeof(MainWindow).GetMethod("EditPicture", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(w, new object[] { to });
                    var t = System.Diagnostics.Stopwatch.StartNew(); while (t.Elapsed.TotalSeconds < 20 && w.LookViewForTest?.VideoForTest?.State.Thumbs[11] == null) Pump(50);
                    Console.WriteLine("  strip after " + t.Elapsed.TotalSeconds.ToString("0.0") + " s"); Pump(600); return;
                }
            case "trim": { var v = w.LookViewForTest.VideoForTest; v.SetEnd(0, double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture)); v.SetEnd(1, double.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture)); break; }
            case "plan":   // plan <ClipPlan field> <value>
                {
                    var v = w.LookViewForTest.VideoForTest; var f = typeof(ClipPlan).GetField(a[1]);
                    f.SetValue(v.State.Plan, f.FieldType.IsEnum ? Enum.Parse(f.FieldType, a[2]) : Convert.ChangeType(a[2], f.FieldType, System.Globalization.CultureInfo.InvariantCulture)); v.Changed(); break;
                }
            case "savewait":   // Save, and wait for the converter
                {
                    var v = w.LookViewForTest.VideoForTest; var t = System.Diagnostics.Stopwatch.StartNew(); v.Save(null);
                    while (t.Elapsed.TotalSeconds < 120 && v.State.Busy) Pump(50);
                    foreach (var j in w.ConvertJobsForTest) Console.WriteLine("  job: " + j.Status);
                    Console.WriteLine("  saved in " + t.Elapsed.TotalSeconds.ToString("0.0") + " s; editor " + (w.LookViewForTest == null ? "closed" : "open, said: " + v.State.Said) + "; flashed: " + w.FlashedForTest); Pump(400); return;
                }
            case "copyout": { foreach (var f in Directory.GetFiles(Path.Combine(st.FilesRoot, "Videos"))) { var i = new FileInfo(f); Console.WriteLine("  file " + i.Name + " " + i.Length); if (i.Length > 5000) File.Copy(f, Path.Combine(outDir, i.Name), true); } return; }
            case "histview": ((RowList)typeof(MainWindow).GetField("list", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(w)).View = (RowView)Enum.Parse(typeof(RowView), a[1]); break;
            case "from": w.LookViewForTest.VideoForTest.SetEnd(0, double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture)); break;
            case "setup": if (w == null) st.FilesRoot = ""; else { SetupPicture(w, int.Parse(a[1])); Pump(300); } return;   // before the window: a new user. After it, a Setup screen, 1 to 7
            case "step": w.SetupStepForTest(int.Parse(a[1])); break;   // a new user's Setup screen, 0 to 6 (with "setup" before the window)
            case "star":   // star <how many>: made-up stars, a folder and pictures among them
                {
                    RowThumbs.InlineForTest = true;
                    var dir = Directory.CreateDirectory(Path.Combine(st.FilesRoot, "starred")).FullName;
                    var all = new System.Collections.Generic.List<string>();
                    foreach (var name in new[] { "CSCI 211", "Beach.png", "Edit v2.mp4", "Essay draft for the history course.pdf", "Old project.zip", "Song.mp3" }.Take(int.Parse(a[1])))
                    {
                        string path = Path.Combine(dir, name);
                        if (name.EndsWith(".png")) using (var b = new Bitmap(300, 200)) using (var g = Graphics.FromImage(b)) using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(new Point(0, 0), new Point(0, 200), Color.FromArgb(90, 134, 170), Color.FromArgb(211, 160, 118))) { g.FillRectangle(br, 0, 0, 300, 200); b.Save(path); }
                        else if (Path.GetExtension(name).Length == 0) Directory.CreateDirectory(path);
                        else if (!name.StartsWith("Old")) File.WriteAllText(path, "x");   // the zip is the missing one
                        all.Add(path);
                    }
                    Stars.Set(Stars.All(), false); Stars.Set(all, true); w.Invalidate(); Pump(900);
                }
                return;
            case "groups":   // groups [open]: made-up groups with two files to ask about; groups dialog: the window for a new one
                {
                    string uni = Path.Combine(st.FilesRoot, "Uni"), docs = Path.Combine(st.FilesRoot, "Documents"); st.UniFolder = uni; Directory.CreateDirectory(docs);
                    if (a.Length > 1 && a[1] == "dialog")
                    {
                        var ex = new[] { "Order 1.pdf", "Order 2.pdf", "Order 3.pdf" }.Select(n => { var f = GroupPdf(docs, n, "Invoice for a lamp, total due"); Mark(f, "https://shop.example.com/x", null); return f; }).ToList();
                        GroupPdf(docs, "Old invoice.pdf", "Invoice"); Mark(Path.Combine(docs, "Old invoice.pdf"), "https://shop.example.com/x", null);
                        var e = (Engine)typeof(MainWindow).GetField("engine", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(w);
                        // dialog linked: the files folder is inside a linked folder Refill leaves alone; dialog refused: a folder on the never-touch list
                        if (a.Length > 2) for (int i = 4; i < 13; i++) { GroupPdf(docs, "Paid invoice " + i + ".pdf", "Invoice"); Mark(Path.Combine(docs, "Paid invoice " + i + ".pdf"), "https://shop.example.com/x", null); }
                        if (a.Length > 2 && a[2] == "linked") st.Linked.Add(new LinkedFolder { Id = "cccc33", Path = Path.GetDirectoryName(st.FilesRoot), Name = "Made up" });
                        var gd = new GroupDialog(e, null, ct => e.Propose(ex, ct), w.ScaleForTest); gd.Show(w); Pump(3000);
                        if (a.Length > 2 && a[2] == "refused") { st.NeverTouch.Add(Path.Combine(st.FilesRoot, "Private")); gd.PickFolder(Path.Combine(st.FilesRoot, "Private", "Receipts")); Pump(500); }
                        if (a.Length > 2 && a[2] == "watched") { gd.PickFolder(Path.Combine(st.DownloadDir, "Receipts")); Pump(500); }
                        if (a.Length > 2 && a[2] == "ticked") { gd.BringForTest.On = true; gd.Choose(gd.Caught.Take(3).ToList()); Pump(500); }
                        return;
                    }
                    if (a.Length > 1 && a[1] == "popup") { upPopups = upPopups ?? new PopupHost { Always = true }; upPopups.Add(Watcher.ClassPopup(new Group { Name = "PHYS 101", Folder = Path.Combine(uni, "PHYS 101") }, () => { })); Pump(900); return; }
                    Sign Of(SignKind k, string t, int n) => new Sign { Kind = k, Text = t, Hits = n };
                    Groups.Change(d =>
                    {
                        d.List.Clear();
                        d.List.Add(new Group { Id = "a", Name = "CSCI 211", Folder = Path.Combine(uni, "CSCI 211"), Examples = 4, Signs = { Of(SignKind.Course, "CSCI 211", 4), Of(SignKind.Site, "bb.school.edu", 3) } });
                        d.List.Add(new Group { Id = "b", Name = "MATH 111", Folder = Path.Combine(uni, "MATH 111"), Examples = 4, Signs = { Of(SignKind.Course, "MATH 111", 4), Of(SignKind.Site, "bb.school.edu", 3) } });
                        d.List.Add(new Group { Id = "c", Name = "Receipts", Folder = Path.Combine(st.FilesRoot, "Receipts"), Examples = 3, Signs = { Of(SignKind.Word, "invoice", 3), Of(SignKind.Site, "shop.example.com", 2), Of(SignKind.Type, "pdf", 3) } });
                        d.List.Add(new Group { Id = "d", Name = "Boarding passes and hotel papers", Folder = Path.Combine(st.FilesRoot, "Trips"), Examples = 3, Signs = { Of(SignKind.Name, "Boarding pass #", 3) } });
                        return true;
                    });
                    foreach (var (g, n) in new[] { ("CSCI 211", 7), ("MATH 111", 3) }) { string at = Directory.CreateDirectory(Path.Combine(uni, g, "Lectures")).FullName; for (int i = 0; i < n; i++) File.WriteAllText(Path.Combine(at, "Lecture " + i + ".txt"), "x"); }
                    foreach (var n in new[] { "Quiz 2.pdf", "Handout with a rather long name for the week after the holidays.pdf" }) Groups.Ask(GroupPdf(docs, n, "x"), new[] { "a", "b" });
                    typeof(MainWindow).GetField("askOpen", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(w, a.Length > 1 && a[1] == "open");
                    w.ShowPageForTest(2); typeof(MainWindow).GetMethod("RebuildFolders", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(w, null); Pump(700);
                    var box = w.GroupsForTest; var pg = (ScrollableControl)box.Parent; pg.AutoScrollPosition = new Point(0, -pg.AutoScrollPosition.Y + box.Top - 260); Pump(400);
                }
                return;
            case "stills": { string at = Directory.CreateDirectory(Path.Combine(root, "stills")).FullName; foreach (var p in WhatsNew.All.Where(x => x.Clip.Length > 0)) { string n = Path.ChangeExtension(p.Clip, ".jpg"); using (var s = WhatsNew.Media(n)) using (var o = File.Create(Path.Combine(at, n))) s.CopyTo(o); } WhatsNew.ClipsForTest = at; return; }   // the pages with their pictures: a playing clip is black in a capture
            case "newspage": { var nw = new WhatsNewWindow(WhatsNew.Newest(WhatsNew.All, "3.3.0"), w.ScaleForTest); nw.Show(w); Pump(600); nw.StepForTest(int.Parse(a[1])); Pump(a.Length > 2 ? int.Parse(a[2]) : 1200); return; }
            case "sign": { var sd = new DarkInput("Add a sign", GroupDialog.SignWords, "", "Add", w.ScaleForTest); sd.Show(w); Pump(600); return; }
            case "gallery": w.GalleryFilterForTest(rest); Pump(400); return;
            case "since": w.NewSinceForTest = DateTime.UtcNow.AddHours(-double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture)); w.RefreshGalleryForTest(); Pump(900); return;
            case "pile": w.GalleryClickForTest("pile:" + rest); Pump(1200); return;
            case "down": w.GalleryForTest.Down = int.Parse(a[1]); Pump(900); return;
            // for the What's new clips: "glide 0 400 18 name" scrolls smoothly, a picture each step; "tour name 3 5" takes the mouse over those cards, a picture every 40 ms; "where 6" says where a card is
            case "glide": for (int i = 1, n = int.Parse(a[3]); i <= n; i++) { double k = i / (double)n; k = k * k * (3 - 2 * k); w.GalleryForTest.Down = (int)(int.Parse(a[1]) + k * (int.Parse(a[2]) - int.Parse(a[1]))); Pump(30); Kept(w, outDir, a[4]); } return;
            case "empty": foreach (var p in Directory.GetFiles(Path.Combine(root, "Made up"), "*", SearchOption.AllDirectories)) File.Delete(p); st.Linked.Clear(); w.RefreshGalleryForTest(); Pump(1500); return;   // a Gallery with nothing in it
            case "away": w.GalleryForTest.MoveForTest(new Point(-50, -50)); Pump(700); return;
            case "keep": Kept(w, outDir, a[1]); return;
            case "where": { var v = w.GalleryForTest; var c = v.CellRectForTest(int.Parse(a[1])); var at = w.PointToClient(v.PointToScreen(new Point(c.X + c.Width / 2, c.Y + c.Height / 2))); Console.WriteLine("WHERE " + a[1] + " " + at.X + " " + at.Y); return; }
            case "tour":
                foreach (var one in a.Skip(2))
                {
                    var v = w.GalleryForTest; var c = v.CellRectForTest(int.Parse(one)); v.MoveForTest(new Point(c.X + c.Width / 2, c.Y + c.Height / 2));
                    var at = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 22; i++) { while (at.ElapsedMilliseconds < i * 40) { Application.DoEvents(); System.Threading.Thread.Sleep(1); } Kept(w, outDir, a[1]); }
                }
                return;
            case "library":   // made-up files of every kind over some months; "library 5000" adds that many small pictures
                {
                    var rnd = new Random(7); var log = new History(Path.Combine(data, "history.log"));
                    void Aged(string p, double hours) { var at = DateTime.UtcNow.AddHours(-hours); File.SetCreationTimeUtc(p, at); File.SetLastWriteTimeUtc(p, at); }
                    string Dir(Kind k) => Directory.CreateDirectory(st.TargetDir(k)).FullName;
                    foreach (var p in Directory.GetFiles(st.FilesRoot, "*", SearchOption.AllDirectories)) File.Delete(p);
                    var shapes = new[] { (640, 400), (420, 560), (520, 520), (720, 405), (480, 600), (600, 450), (900, 400), (500, 500) };
                    string[] pics = { "Coast at dusk", "Green hills", "Desert road", "Snow line", "Harbour", "Old bridge", "Red leaves", "Night city", "Lake", "Sunflowers", "Canyon", "Fog", "Orchard", "Pier", "Meadow", "Rooftops", "Storm", "Dunes", "Valley", "Lighthouse", "Cabin", "River", "Cliffs", "Garden", "Market", "Tram", "Island", "Forest" };
                    double[] hours = { .3, .6, 1, 1.5, 2, 26, 27, 28, 29, 30, 31, 60, 80, 90, 100, 110, 120, 130, 140, 900, 910, 920, 930, 940, 1700, 1720, 1740, 1760 };
                    for (int i = 0; i < pics.Length; i++) { var z = shapes[(i * 3 + i / 5) % 8]; string p = Path.Combine(Dir(i % 4 == 2 ? Kind.PFPs : Kind.Images), pics[i] + ".png"); Paint(p, i % 4 == 2 ? 500 : z.Item1, i % 4 == 2 ? 500 : z.Item2, i + 3); Aged(p, hours[i]); }
                    string mpeg = Environment.GetEnvironmentVariable("REFILL_LOOK_FFMPEG");
                    string[] clips = { "Waves", "Drive home", "Fireworks", "Train ride", "Snowfall", "Campfire", "Kites" }; double[] ages = { .4, 1.2, 1.8, 27.5, 95, 125, 915 };
                    for (int i = 0; i < clips.Length; i++)
                    {
                        string p = Path.Combine(Dir(Kind.Videos), clips[i] + ".mp4"), frame = Path.Combine(root, "frame.png"); Paint(frame, i == 4 ? 360 : 640, i == 4 ? 640 : 360, i + 50);
                        if (string.IsNullOrEmpty(mpeg)) File.WriteAllBytes(p, new byte[4000]);
                        else using (var r = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(mpeg, "-y -loglevel error -loop 1 -i \"" + frame + "\" -t 2 -r 10 -pix_fmt yuv420p \"" + p + "\"") { UseShellExecute = false, CreateNoWindow = true })) r.WaitForExit(20000);
                        Aged(p, ages[i]);
                    }
                    void Made(Kind k, params (string name, double age)[] all) { foreach (var (n, age) in all) { string p = Path.Combine(Dir(k), n); if (n.EndsWith(".pdf")) GroupPdf(Dir(k), n, "Week one"); else File.WriteAllBytes(p, new byte[rnd.Next(30000, 3000000)]); Aged(p, age); var m = log.Plan("made", k, Path.Combine(st.DownloadDir, n), p, new FileInfo(p).Length, "", ""); log.Done(m.Id); } }
                    Made(Kind.Documents, ("Study plan.pdf", .5), ("Travel notes.docx", 26.5), ("Budget.xlsx", 28.5), ("Reading list.docx", 97), ("Slides week 3.pptx", 1705));
                    Made(Kind.Archives, ("Photos backup.zip", .7), ("Fonts.zip", 99)); Made(Kind.Installers, ("Notes setup.exe", .9), ("Paint tool.msi", 935)); Made(Kind.Audio, ("Rain on glass.mp3", 1.1), ("Morning walk.mp3", 29.5), ("Slow train.flac", 98));
                    if (a.Length > 1) { Paint(Path.Combine(root, "small.png"), 320, 240, 5); for (int i = 0; i < int.Parse(a[1]); i++) { string p = Path.Combine(Dir(Kind.Images), "Lot " + i + ".png"); File.Copy(Path.Combine(root, "small.png"), p); Aged(p, 48 + i * 1.7); } }
                    foreach (var p in new[] { Path.Combine(st.TargetDir(Kind.Images), "Harbour.png"), Path.Combine(st.TargetDir(Kind.Images), "Green hills.png"), Path.Combine(st.TargetDir(Kind.Videos), "Waves.mp4") }) Stars.Set(new[] { p }, true);
                    w.LinkedIndexForTest.Sync = true; w.LinkedIndexForTest.Refresh(); w.RefreshGalleryForTest(); Pump(2500); return;
                }
            case "went":   // the Gallery's files as the Downloads chip shows them after they moved or went; "went 3" puts the mouse on that card
                {
                    if (a.Length == 1)
                    {
                        var made = Directory.GetFiles(st.FilesRoot, "*", SearchOption.AllDirectories).Take(6).ToList(); made.Add(Path.Combine(st.DownloadDir, "Old holiday.png")); made.Add(Path.Combine(st.DownloadDir, "Contract draft.pdf")); made.Add(Path.Combine(st.DownloadDir, "Song.mp3"));
                        foreach (var p in new[] { "Lecture notes week 12.pdf", "Backup of photos.zip" }) { var q = Path.Combine(st.FilesRoot, p); if (!File.Exists(q)) { if (p.EndsWith("pdf")) GroupPdf(st.FilesRoot, p, "Notes"); else File.WriteAllText(q, "PK"); } made.Add(q); }
                        w.GalleryForTest.SetItems(made.Select(p => { string x = Path.GetExtension(p).ToLower(); bool gone = !File.Exists(p), pic = GalleryItem.IsPicture(p); return new GalleryItem { Path = p, Kind = pic ? Kind.Images : x == ".mp4" ? Kind.Videos : x == ".mp3" ? Kind.Audio : Kind.Documents, Video = x == ".mp4" || x == ".mp3", Audio = x == ".mp3", Doc = !pic && x != ".mp4" && x != ".mp3", Dl = true, Key = "k" + p, When = DateTime.Now, Size = 120000, Gone = gone, Status = gone ? "Deleted" : "Moved to " + (pic ? "Images" : "University documents") }; }));
                        Pump(1200);
                    }
                    else { var gv = w.GalleryForTest; var c = gv.CellRectForTest(int.Parse(a[1])); gv.MoveForTest(new Point(c.X + c.Width / 2, c.Y + c.Height / 2)); Pump(500); }
                    return;
                }
            case "deep": { var at = Directory.CreateDirectory(Path.Combine(root, "Made up", "Snips", "Aurak", "Fall 2026")).FullName; Paint(Path.Combine(at, "Board.png"), 500, 300, 3); w.GalleryFilterForTest("link:aaaa11"); Pump(300); typeof(MainWindow).GetMethod("GoFolder", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(w, new object[] { at }); Pump(500); return; }
            case "folders":   // a linked folder with made-up folders of every kind in it, open in the Gallery; then "view Tiles" or "mouse 2"
                {
                    string at = Path.Combine(root, "Made up", "Snips");
                    void Fill(string dir, params string[] names)
                    {
                        string d = Directory.CreateDirectory(Path.Combine(at, dir)).FullName; int k = 0;
                        foreach (var n in names)
                        {
                            string p = Path.Combine(d, n), x = Path.GetExtension(n).ToLower();
                            if (x == ".png" || x == ".jpg") Paint(p, k % 2 == 0 ? 640 : 420, 480, dir.Length + k); else if (x == ".pdf") GroupPdf(d, n, "Week one. " + n); else File.WriteAllText(p, "made up");
                            File.SetCreationTimeUtc(p, DateTime.UtcNow.AddDays(-20 - k)); File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-20 - k)); k++;
                        }
                    }
                    Fill("Art history", "Sunset.png", "Lecture.pptx", "Museum.jpg"); Fill("Biology 110", "Lab 4.docx", "Cells.pptx", "Notes.docx", "Old.txt"); Fill("Code", "Main.java", "Readme.md", "App.py");
                    Fill("Discrete maths", "Proofs.docx", "Sets.docx"); Fill("English 101", "Essay.docx", "Cover.png", "Draft.docx"); Fill("Old stuff"); Fill("Music", "Rain.mp3"); Fill("Installers", "Setup.exe", "Fonts.zip", "Budget.xlsx"); Fill("Photos", "A.png", "B.png", "C.png");
                    Fill("School/Term 1", "Plan.docx", "Chart.xlsx"); Fill("School/Term 2");
                    w.GalleryFilterForTest("link:aaaa11"); Pump(1500); return;
                }
            case "got":   // everything in the library as finished downloads, so the Downloads pill has days
                {
                    w.GalleryDownloadsForTest = Directory.GetFiles(st.FilesRoot, "*", SearchOption.AllDirectories).Select((p, i) => new DlItem { Id = "g" + i, State = "done", Path = p, Name = Path.GetFileName(p), Finished = File.GetLastWriteTimeUtc(p), Size = new FileInfo(p).Length }).ToList();
                    w.RefreshGalleryForTest(); Pump(900); return;
                }
            case "view": w.GalleryForTest.View = (RowView)Enum.Parse(typeof(RowView), a[1]); Pump(900); return;
            case "mouse": { var gv = w.GalleryForTest; var c = gv.CellRectForTest(int.Parse(a[1])); gv.MoveForTest(new Point(c.X + c.Width / 2, c.Y + c.Height / 2)); Pump(600); return; }
            case "remove":   // the two Remove Refill boxes, made up (then shotwin RemoveBox / RemovedBox)
                {
                    RemoveRefill.Step Made(string group, bool on, string other = null) => new RemoveRefill.Step { Name = group, Group = group, On = on, Other = other };
                    if (a[1] == "ask") new RemoveBox(new System.Collections.Generic.List<RemoveRefill.Step> { Made(RemoveRefill.Startup, true), Made(RemoveRefill.Menus, true), Made(RemoveRefill.Archives, true), Made(RemoveRefill.Torrents, false, @"D:\Apps\Refill 2\Refill.exe"), Made(RemoveRefill.Claude, true) }, w.ScaleForTest).Show(w);
                    else new RemovedBox(new System.Collections.Generic.List<string>(), @"C:\Users\Sam\Apps\Refill\Refill.exe", w.ScaleForTest).Show(w);
                    Pump(900);
                }
                return;
            case "installer":   // installer main | options | old | working | error, or uninstall (then shotwin InstallWindow / UninstallBox): made-up folders, nothing is put anywhere
                {
                    string made = Path.Combine(st.FilesRoot, "..", "made-up-installer"); Directory.CreateDirectory(made);
                    if (a[1] == "uninstall") { new UninstallBox(new System.Collections.Generic.List<RemoveRefill.Step>(), w.ScaleForTest).Show(w); Pump(500); return; }
                    var iw = new InstallWindow(new System.Collections.Generic.Dictionary<string, byte[]>(), "3.3.0", new Installer.Doors { StartMenu = made, Desktop = made, Home = @"C:\Users\Sam\AppData\Local\Programs\Refill" }, w.ScaleForTest);
                    iw.Show(w); iw.ScreenForTest(a[1]); Pump(300); return;
                }
            case "update":   // update offer | getting <percent> | ready | waiting | popup: the button in the side menu, and the popup (then shotwin Popup)
                if (a[1] == "popup") { upPopups = upPopups ?? new PopupHost { Always = true }; upPopups.Add(Watcher.UpdatePopup("3.4", "Smart sorting and latest files.", () => { }, () => { })); Pump(900); }
                else if (a[1] == "getting") w.UpPctForTest(int.Parse(a[2]));
                else w.UpStateForTest(a[1] == "ready" ? MainWindow.Up.Ready : a[1] == "waiting" ? MainWindow.Up.Waiting : MainWindow.Up.Offer, "3.4");
                Pump(300); return;
            case "latest":   // latest <how many>: the latest files strip over made-up files (then shotwin LatestStrip <name>)
                {
                    RowThumbs.InlineForTest = true;
                    var dir = Directory.CreateDirectory(Path.Combine(st.FilesRoot, "new")).FullName;
                    var names = new[] { "Beach.png", "Trip.mp4", "Homework.pdf", "Skins.zip", "Sunset.png", "Song.mp3", "App setup.exe", "Notes.txt", "More.png" };
                    var made = new System.Collections.Generic.List<LatestFile>();
                    foreach (var name in names.Take(int.Parse(a[1])))
                    {
                        string path = Path.Combine(dir, name);
                        if (name.EndsWith(".png")) using (var b = new Bitmap(300, 200)) using (var g = Graphics.FromImage(b)) using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(new Point(0, 0), new Point(0, 200), Color.FromArgb(90, 134, 170), Color.FromArgb(211, 160, 118))) { g.FillRectangle(br, 0, 0, 300, 200); b.Save(path); }
                        else File.WriteAllText(path, "x");
                        made.Add(new LatestFile { Path = path });
                    }
                    var strip = LatestStrip.At_(new History(Path.Combine(data, "history.log")), made, Screens.All(), new Point(600, 400));
                    strip.Show(); Pump(900);
                }
                return;
            case "picker":   // picker files | stars | none | ask, and a width: the file picker bar on its own (then shotwin PickerBar <name>)
                {
                    RowThumbs.InlineForTest = true;
                    var dir = Directory.CreateDirectory(Path.Combine(st.FilesRoot, "new")).FullName; var made = new System.Collections.Generic.List<string>();
                    foreach (var name in new[] { "Beach.png", "Trip.mp4", "Homework.pdf", "Homework week 11 solutions final.docx", "Homework week 11 solutions draft.docx", "\u5BFF\u53F8\u3068\u6771\u4EAC\u306E\u5199\u771F\u96C6\u306E\u9577\u3044\u540D\u524D\u3067\u3059\u3088\u306D.txt", "Skins.zip", "Song.mp3" })
                    {
                        string path = Path.Combine(dir, name); made.Add(path);
                        string clip = Environment.GetEnvironmentVariable("REFILL_LOOK_CLIP");
                        if (name.EndsWith(".mp4") && File.Exists(clip)) { File.Copy(clip, path, true); continue; }
                        if (name.EndsWith(".png")) using (var b = new Bitmap(300, 200)) using (var g = Graphics.FromImage(b)) using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(new Point(0, 0), new Point(0, 200), Color.FromArgb(90, 134, 170), Color.FromArgb(211, 160, 118))) { g.FillRectangle(br, 0, 0, 300, 200); b.Save(path); }
                        else File.WriteAllText(path, "x");
                    }
                    foreach (var f in Application.OpenForms.OfType<PickerBar>().ToList()) f.Dispose();
                    float z = a.Length > 3 ? float.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture) : 1;
                    var bar = PickerBar.On(new Screens.Info { Dpi = (int)(96 * z) }, true, "Notes", made, a[1] == "none" ? new System.Collections.Generic.List<string>() : new System.Collections.Generic.List<string> { Path.Combine(dir, "CSCI 211"), Path.Combine(dir, "Edits") });
                    bar.PutAt(new Rectangle(200, 300, (int)(int.Parse(a[2]) * z), (int)(PickerBar.Tall * z)), IntPtr.Zero);
                    if (a[1] == "stars" || a[1] == "none") bar.StarsOn = true;
                    bar.When = p => new DateTime(2026, 12, 30, 9, 5, 0, DateTimeKind.Utc);
                    var at = a[1] == "none" ? new Point(2, 2) : new Point(bar.PillForTest(0).X + 60, bar.PillForTest(0).Y + 15);
                    if (a[1] == "ask") SendMessage(bar.Handle, 0x205, IntPtr.Zero, (IntPtr)((at.Y << 16) | at.X));
                    SendMessage(bar.Handle, 0x200, IntPtr.Zero, (IntPtr)((at.Y << 16) | at.X)); Pump(300);
                    if (a[1] == "files") bar.ShowTipForTest();
                }
                return;
            case "news": new WhatsNewWindow(WhatsNew.Newest(WhatsNew.All, a[1]), w.ScaleForTest).Show(w); Pump(600); return;
            case "shelf": ShelfStore.Add(Directory.GetFiles(st.FilesRoot, "*", SearchOption.AllDirectories).Take(5)); { var sh = new ShelfForm(new History(Path.Combine(data, "history.log")), Theme.Zoom); sh.Reload(); sh.Show(); Pump(500); } return;
            case "call":
                {
                    var m = typeof(MainWindow).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).First(x => x.Name == a[1]);
                    var ps = m.GetParameters(); var args = ps.Select((q, i) => i + 2 < a.Length ? (q.ParameterType.IsEnum ? Enum.Parse(q.ParameterType, a[i + 2]) : Convert.ChangeType(a[i + 2], q.ParameterType)) : q.HasDefaultValue ? q.DefaultValue : null).ToArray();
                    m.Invoke(w, args); break;
                }
            case "screens":   // screens <how many>: made-up monitors, for the Screen row in the Popups card (put it before section)
                Screens.ListForTest = () => Enumerable.Range(1, int.Parse(a[1])).Select(n => new Screens.Info { Name = @"\\.\DISPLAY" + n, Primary = n == 1, Bounds = new Rectangle((n - 1) * 1920, 0, 1920, 1080), Work = new Rectangle((n - 1) * 1920, 0, 1920, 1040) }).ToList();
                break;
            case "quick":   // quick [more] [two]: the New download card with a made-up picture, at the screen's scale
                {
                    QuickWindow.FullScreen = () => false;
                    if (!st.Watch.Contains(st.DlFolder)) { st.Watch.Add(st.DlFolder); st.On = true; var shots = Path.Combine(st.FilesRoot, "Wallpapers"); Directory.CreateDirectory(shots); st.DlRecent = shots; }
                    var q = QuickWindow.Open(st, new DlRequest { Url = "https://files.example.com/" + (a.Contains("zip") ? "Sample%20pack.zip" : "Holiday%20photo.jpg"), Source = "Edge", SizeHint = 2400000 });
                    q.Text = "TEST"; q.BusyForTest = true; q.Show(); q.Location = new Point(-20000, 0);
                    if (a.Contains("two")) q.Enqueue(new DlRequest { Url = "https://files.example.com/pack.zip", Source = "Edge" });
                    Pump(700);
                    var png = Directory.GetFiles(st.FilesRoot, "*.png", SearchOption.AllDirectories).First(); var photo = Path.Combine(outDir, "made-up-photo.jpg");
                    using (var from = Image.FromFile(png)) using (var flat = new Bitmap(from.Width, from.Height)) { using (var g = Graphics.FromImage(flat)) { g.Clear(Color.SteelBlue); g.DrawImage(from, 0, 0, from.Width, from.Height); } flat.Save(photo, System.Drawing.Imaging.ImageFormat.Jpeg); }
                    if (!a.Contains("zip")) q.PictureForTest(photo);
                    if (a.Contains("more")) q.PressForTest("more");
                    Pump(900); return;
                }
            case "find":   // find <words>: the search from anywhere, over the made-up files
                {
                    var host = new FindHost(new History(Path.Combine(data, "history.log")), p => { });
                    var box = new FindBox(host, Theme.Zoom) { Location = new Point(300, 150) };
                    var rows = host.Results(rest, System.Threading.CancellationToken.None, out _, out _);
                    box.Show(); box.List.Set(rows); box.List.Size = new Size(box.List.Width, box.List.Wanted); Pump(300);
                    ((DarkBox)typeof(FindBox).GetField("box", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(box)).Box.Text = rest; Pump(800); return;
                }
            case "quality":   // the quality picker for a pasted video link, drawn by itself: quality <picture name>
                {
                    w.VideoProbeForTest = (u, k, ct) => null; ((DarkBox)typeof(MainWindow).GetField("dlBox", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(w)).Box.Text = "https://youtu.be/abc";
                    Console.WriteLine("  offered " + w.OfferQuality()); using (var b = KitMenu.RenderForTest(w.PageMenuForTest, 1, 1)) b.Save(Path.Combine(outDir, a[1] + ".png"), System.Drawing.Imaging.ImageFormat.Png); return;
                }
            case "bounds": { var f = LookWin(a[1]); if (f != null) Console.WriteLine("BOUNDS " + a[2] + " " + (f.Left - w.Left) + " " + (f.Top - w.Top)); return; }
            case "quicklook":
                {
                    w.LookOpensForTest = true; var mf = BindingFlags.Instance | BindingFlags.NonPublic;
                    var req = (QuickLookRequest)typeof(MainWindow).GetMethod("NewLook", mf).Invoke(w, null);
                    req.Files.AddRange(Directory.GetFiles(st.FilesRoot, "*.png", SearchOption.AllDirectories).Take(8)); req.Index = 2;
                    typeof(MainWindow).GetMethod("StartLook", mf).Invoke(w, new object[] { req, false }); Pump(1500); return;
                }
            case "made":   // made <file name>: a made-up file in the library, new now (a picture, a PDF, or a clip copied from REFILL_LOOK_CLIP)
                {
                    string x = Path.GetExtension(rest).ToLower(), dir = Directory.CreateDirectory(st.TargetDir(x == ".png" ? Kind.Images : x == ".mp4" ? Kind.Videos : Kind.Documents)).FullName, p = Path.Combine(dir, rest);
                    if (x == ".png") Paint(p, 640, 400, rest.Length); else if (x == ".mp4") File.Copy(Environment.GetEnvironmentVariable("REFILL_LOOK_CLIP"), p, true); else if (x == ".pdf") GroupPdf(dir, rest, "Week one"); else File.WriteAllText(p, "made up");
                    File.SetLastWriteTimeUtc(p, DateTime.UtcNow); w.RefreshGalleryForTest(); Pump(1500); return;
                }
            case "artfiles": ArtFiles(st, double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture)); w.RefreshGalleryForTest(); Pump(2500); return;   // artfiles <hours old>: documents, archives and programs with something to show
            case "openstar": w.OpenStar(Stars.All().First(Directory.Exists)); Pump(400); return;   // the first starred folder, opened
            case "starone": Stars.Set(new[] { w.GalleryForTest.Shown.First(i => Path.GetFileName(i.Path) == rest).Path }, true); w.RefreshGalleryForTest(); return;   // starone <file name>
            case "look":   // look <file name>: its card clicked. play <file name>: opened in the player
            case "play":
                {
                    w.LookOpensForTest = true; string p = w.GalleryForTest.Shown.First(i => Path.GetFileName(i.Path) == rest).Path;
                    if (a[0] == "look") w.GalleryClickForTest(p); else typeof(MainWindow).GetMethod("PlayVideo", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(w, new object[] { p });
                    Pump(2500); return;
                }
            case "doodle":
                {
                    var ed = w.LookViewForTest.EditForTest; var d = ed.State; d.Mark(); float W = d.Doc.W, H = d.Doc.H;
                    d.Doc.Things.Add(new EditThing { Id = d.NewId(), Kind = EditKind.Text, Text = "Meet here", X = W * .62f, Y = H * .2f, W = W * .3f, H = H * .1f, Thick = H * .09f, Ink = Color.White });
                    d.Doc.Things.Add(new EditThing { Id = d.NewId(), Kind = EditKind.Arrow, X = W * .45f, Y = H * .57f, W = W * .22f, H = H * .08f, Thick = H * .022f, A = 180, Ink = Color.FromArgb(255, 205, 60) });
                    d.Doc.Things.Add(new EditThing { Id = d.NewId(), Kind = EditKind.Box, X = W * .2f, Y = H * .45f, W = W * .2f, H = H * .24f, Thick = H * .018f, Ink = Color.FromArgb(255, 90, 90) });
                    ed.Press("rotate"); ed.Press("undo"); Pump(600); return;
                }
            case "tree": foreach (var c in AllControls(LookWin(a.Length > 1 ? a[1] : lookOn) ?? lookAt).Where(c => c.Visible)) Console.WriteLine("  " + c.GetType().Name + " '" + (c.Text ?? "").Replace("\n", "|") + "' " + c.Bounds); break;
            case "drag": case "drop":   // drag|drop <pill's words, or \u2026 for the arrow>: a made-up picture dragged from Explorer onto a pill
                {
                    string made = Path.Combine(Path.GetTempPath(), "Holiday 12.png");
                    if (!File.Exists(made)) using (var b = new Bitmap(80, 60)) b.Save(made, System.Drawing.Imaging.ImageFormat.Png);
                    Control pill = rest == "more" ? w.MoreChipForTest : (Control)w.GalleryChipsForTest.FirstOrDefault(c => c.Text == rest);
                    if (pill == null) { Console.WriteLine("  no pill " + rest); break; }
                    var at = pill.PointToScreen(new Point(pill.Width / 2, pill.Height / 2));
                    Console.WriteLine("  " + w.PillDragForTest(new DataObject(DataFormats.FileDrop, new[] { made }), at, a[0] == "drop") + " " + w.PillSayForTest);
                    w.KeepDragForTest();
                }
                break;
            case "movewin": { var f = LookWin(a[1]); if (f != null) { f.Location = w.PointToScreen(new Point(int.Parse(a[2]), int.Parse(a[3]))); GlassUi.Of(f)?.Fresh(); GlassUi.WakeAll(); Pump(500); } return; }
            case "wins": foreach (Form f in Application.OpenForms) Console.WriteLine("  " + f.GetType().Name + " " + f.Bounds + " " + f.Visible); break;
            case "anim": Anim.Off = a[1] == "off"; break;
            case "pick": { var v = w.GalleryForTest; foreach (var i in a.Skip(1)) v.Pick(v.Shown[int.Parse(i)].Path, false); return; }
            case "unpick": w.GalleryForTest.ClearPicked(); break;
            case "rowpick": { var l = (RowList)typeof(MainWindow).GetField("list", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(w); var rows = l.Rows.Where(r => !r.Header).ToList(); foreach (var i in a.Skip(1)) l.Select(rows[int.Parse(i)], true); break; }
            case "frames":   // frames <how many> <ms apart> <name>: pictures of the window while things move
                {
                    var at = System.Diagnostics.Stopwatch.StartNew(); int every = int.Parse(a[2]);
                    for (int i = 0; i < int.Parse(a[1]); i++)
                    {
                        while (at.Elapsed.TotalMilliseconds < i * every) { Application.DoEvents(); System.Threading.Thread.Sleep(1); }
                        using (var b = GlassUi.Of(w)?.Shot()) b?.Save(Path.Combine(outDir, a[3] + "-" + i.ToString("000") + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                    return;
                }
            case "rec":   // rec <ms> <x,y | tick:N | unselect> [click]: the mouse travels there while a picture is kept every 50 ms (for a What's new GIF)
                {
                    var v = w.GalleryForTest; var to = Point.Empty;
                    if (a[2] == "unselect") { var b = v.PickButtonForTest; to = w.PointToClient(v.PointToScreen(new Point(b.X + b.Width / 2, b.Y + b.Height / 2))); }
                    else if (a[2].StartsWith("tick:")) { var t = v.TickForTest(int.Parse(a[2].Substring(5))); to = w.PointToClient(v.PointToScreen(new Point(t.X + t.Width / 2, t.Y + t.Height / 2))); }
                    else { var xy = a[2].Split(','); to = new Point(int.Parse(xy[0]), int.Parse(xy[1])); }
                    var from = recAt.IsEmpty ? to : recAt; var clock = System.Diagnostics.Stopwatch.StartNew(); bool clicked = a.Length < 4;
                    for (int i = 0; i * 50 < int.Parse(a[1]); i++)
                    {
                        while (clock.Elapsed.TotalMilliseconds < i * 50) { Application.DoEvents(); System.Threading.Thread.Sleep(1); }
                        double k = Math.Min(1, i * 50 / 450.0); k = k * k * (3 - 2 * k);
                        recAt = new Point((int)Math.Round(from.X + (to.X - from.X) * k), (int)Math.Round(from.Y + (to.Y - from.Y) * k));
                        Mouse(!clicked && i * 50 >= 600 ? "click" : "hover", recAt.X, recAt.Y);
                        if (i * 50 >= 600) clicked = true;
                        using (var b = GlassUi.Of(w)?.Shot()) b?.Save(Path.Combine(outDir, "f-" + recNo.ToString("0000") + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                        File.AppendAllText(Path.Combine(outDir, "cursor.txt"), recNo++ + " " + recAt.X + " " + recAt.Y + Environment.NewLine);
                    }
                    return;
                }
            case "shot": case "shotwin":
                {
                    Pump(500);
                    var f = a[0] == "shot" ? w : LookWin(a[1]); string name = a[a.Length - 1];
                    if (f == null) { Console.WriteLine("  no window " + a[1]); return; }
                    using (var b = GlassUi.Of(f)?.Shot() ?? (st.Glass && !(f is InstallWindow) && !(f is PickerBar) && !(f is BarTip) ? null : Drawn(f))) { if (b == null) Console.WriteLine("  no picture of " + f.GetType().Name); else b.Save(Path.Combine(outDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png); }
                    return;
                }
            default: Console.WriteLine("  ? " + line); break;
        }
        if (w != null) Pump(150);
    }

    // glass off: there is no glass to take the picture from, so the window draws itself
    static Bitmap Drawn(Form f) { var b = new Bitmap(f.Width, f.Height); f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); return b; }

    // a key as the window would get it: the form's own keys first, then the control with the focus
    static void SendKeysTo(Form f, string key)
    {
        var k = (System.Windows.Forms.Keys)new KeysConverter().ConvertFromInvariantString(key);
        var c = (Control)f; while (c is ContainerControl cc && cc.ActiveControl != null) c = cc.ActiveControl;
        var msg = Message.Create(c.Handle, 0x100, (IntPtr)(int)(k & System.Windows.Forms.Keys.KeyCode), IntPtr.Zero);
        var pre = typeof(Control).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic);
        var ar = new object[] { msg, k };
        Console.WriteLine("  key " + key + " on " + c.GetType().Name);
        if ((bool)pre.Invoke(c, ar)) return;
        var e = new KeyEventArgs(k);
        if (f.KeyPreview) typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(f, new object[] { e });
        if (!e.Handled && !c.IsDisposed) typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(c, new object[] { e });
    }
}
