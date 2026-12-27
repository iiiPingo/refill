using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Refill
{
    // Archives outside Refill's window: the icon, the Windows registration, and what Explorer asks for on the command line.

    // one icon for zip, 7z and rar at every size (the drawing is in 32 units)
    static class ArchiveIcon
    {
        static readonly Color Cream = Color.FromArgb(0xfb, 0xee, 0xc6), Ink = Color.FromArgb(0x2e, 0x21, 0x08);
        public static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
        static readonly Dictionary<int, Bitmap> cache = new Dictionary<int, Bitmap>();

        // kept: don't dispose what this returns
        public static Bitmap Get(int size)
        {
            lock (cache) { if (!cache.TryGetValue(size, out var b)) cache[size] = b = Draw(size); return b; }
        }

        public static Bitmap Draw(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.ScaleTransform(size / 32f, size / 32f);
                using (var body = new GraphicsPath())
                using (var fill = new LinearGradientBrush(new PointF(0, 3.9f), new PointF(0, 28.1f), Color.Black, Color.White))
                {
                    fill.InterpolationColors = new ColorBlend
                    {
                        Positions = new[] { 0f, .10f, .333f, .567f, 1f },
                        Colors = new[] { Color.FromArgb(0x8f, 0x63, 0x18), Color.FromArgb(0x8f, 0x63, 0x18), Color.FromArgb(0xbd, 0x8a, 0x2c), Color.FromArgb(0xef, 0xbd, 0x52), Color.FromArgb(0xef, 0xbd, 0x52) },
                    };
                    body.AddArc(2, 4, 4, 4, 180, 90);
                    body.AddLine(4, 4, 12, 4); body.AddLine(12, 4, 15, 7);
                    body.AddArc(26, 7, 4, 4, 270, 90);
                    body.AddArc(26, 24, 4, 4, 0, 90);
                    body.AddArc(2, 24, 4, 4, 90, 90);
                    body.CloseFigure();
                    g.FillPath(fill, body);
                }
                using (var wave = new GraphicsPath())
                using (var cream = new SolidBrush(Cream))
                using (var ink = new SolidBrush(Ink))
                {
                    wave.AddBezier(2, 20, 6.667f, 17.667f, 11.333f, 17.667f, 16, 20);
                    wave.AddBezier(16, 20, 20.667f, 22.333f, 25.333f, 22.333f, 30, 20);
                    wave.AddArc(26, 24, 4, 4, 0, 90);
                    wave.AddArc(2, 24, 4, 4, 90, 90);
                    wave.CloseFigure();
                    g.FillPath(cream, wave);
                    // small sizes: the teeth would blur into noise, so they become one strip
                    if (size < 48) Round(g, ink, 14.8f, 10.3f, 2.4f, 9.4f, 1f);
                    else for (int i = 0; i < 7; i++) Round(g, ink, i % 2 == 0 ? 13.9f : 15.6f, 10.3f + i * 1.35f, 2.5f, 1, .5f);
                    Round(g, ink, 14.2f, 19.5f, 3.6f, 2.4f, 1);
                    Round(g, ink, 13.5f, 21.4f, 5, 6.2f, 2.2f);
                    Round(g, cream, 15.1f, 23.4f, 1.8f, 2.6f, .9f);
                }
            }
            return bmp;
        }

        static void Round(Graphics g, Brush b, float x, float y, float w, float h, float r)
        {
            using (var p = new GraphicsPath())
            {
                float d = r * 2;
                p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90); p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
                p.CloseFigure(); g.FillPath(b, p);
            }
        }

        // where the .ico Explorer reads is; written again when the drawing's version changes
        public static string IcoPath => Path.Combine(Paths.DataDir, "archive-1.ico");

        public static string WriteIco(string path = null)
        {
            path = path ?? IcoPath;
            var pngs = Sizes.Select(n => { using (var b = Draw(n)) using (var m = new MemoryStream()) { b.Save(m, ImageFormat.Png); return m.ToArray(); } }).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)Sizes.Length);
                int at = 6 + 16 * Sizes.Length;
                for (int i = 0; i < Sizes.Length; i++)
                {
                    w.Write((byte)(Sizes[i] % 256)); w.Write((byte)(Sizes[i] % 256)); w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32); w.Write(pngs[i].Length); w.Write(at);
                    at += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
            return path;
        }
    }

    // What Windows is told about archives (HKCU only). The plans come from reads, so tests use DefaultApp.FakeForTest.
    static class ArchiveShell
    {
        public static readonly string[] Endings = { ".zip", ".7z", ".rar" };
        const string Classes = @"Software\Classes\";
        const string Choices = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\";
        public static string Id(string ext) => "Refill." + (ext == ".zip" ? "Zip" : ext == ".7z" ? "7z" : "Rar");
        static string Open(string exe) => "\"" + exe + "\" --extract \"%1\"";
        static RegOp Set(string key, string name, string value) => new RegOp { Key = key, Name = name, Value = value };
        static RegOp DelValue(string key, string name) => new RegOp { Key = key, Name = name, Do = "delvalue" };
        static RegOp DelKey(string key) => new RegOp { Key = key, Do = "delkey" };

        public static List<RegOp> DefaultPlan(string exe, string ico, Func<string, string, string> read)
        {
            var ops = new List<RegOp>();
            foreach (var ext in Endings)
            {
                string id = Id(ext);
                ops.Add(Set(Classes + id, "", ext.Substring(1).ToUpperInvariant() + " archive"));
                ops.Add(Set(Classes + id + @"\DefaultIcon", "", ico));
                ops.Add(Set(Classes + id + @"\shell\open\command", "", Open(exe)));
                ops.Add(Set(Classes + ext + @"\OpenWithProgids", id, ""));
                string was = read(Classes + ext, "");
                if (read(DefaultApp.PrevKey, "archive" + ext) == null && was != id) ops.Add(Set(DefaultApp.PrevKey, "archive" + ext, was ?? ""));
                ops.Add(Set(Classes + ext, "", id));
                ops.Add(Set(DefaultApp.CapKey + @"\FileAssociations", ext, id));
            }
            ops.Add(Set(DefaultApp.CapKey, "ApplicationName", "Refill"));
            ops.Add(Set(DefaultApp.CapKey, "ApplicationDescription", "Sorts your files and downloads them, torrents and magnets included."));
            ops.Add(Set(DefaultApp.CapKey, "ApplicationIcon", "\"" + exe + "\",0"));
            ops.Add(Set(DefaultApp.RegApps, "Refill", DefaultApp.CapKey));
            return ops;
        }

        public static List<RegOp> UndoPlan(Func<string, string, string> read)
        {
            var ops = new List<RegOp>();
            bool torrents = read(DefaultApp.CapKey + @"\URLAssociations", "magnet") != null;
            foreach (var ext in Endings)
            {
                string id = Id(ext);
                if (read(Classes + ext, "") == id)
                {
                    string prev = read(DefaultApp.PrevKey, "archive" + ext);
                    ops.Add(string.IsNullOrEmpty(prev) ? DelValue(Classes + ext, "") : Set(Classes + ext, "", prev));
                }
                ops.Add(DelValue(Classes + ext + @"\OpenWithProgids", id));
                ops.Add(DelKey(Classes + id));
                ops.Add(DelValue(DefaultApp.CapKey + @"\FileAssociations", ext));
                ops.Add(DelValue(DefaultApp.PrevKey, "archive" + ext));
            }
            // the torrent side still needs Refill's registration
            if (!torrents) { ops.Add(DelValue(DefaultApp.RegApps, "Refill")); ops.Add(DelKey(DefaultApp.OwnKey)); }
            return ops;
        }

        // how many of zip, 7z and rar open in Refill
        public static int Opens(Func<string, string, string> read) =>
            Endings.Count(ext => { string c = read(Choices + ext + @"\UserChoice", "ProgId"); return c != null ? c == Id(ext) : read(Classes + ext, "") == Id(ext); });

        public static bool Registered(Func<string, string, string> read) => read(Classes + Id(".zip") + @"\shell\open\command", "") != null;

        public static string Describe(int opens, bool registered) =>
            opens == Endings.Length ? "Double-clicking a zip, 7z or rar extracts it into a new folder."
            : registered ? "Windows still opens some of them with another app. Pick Refill for .zip, .7z and .rar in the Windows page."
            : "Make Refill the app that opens them. Double-clicking then extracts into a new folder.";

        public static string Make(string exe, out bool askWindows)
        {
            askWindows = false;
            string ico = ArchiveIcon.IcoPath;
            try { if (DefaultApp.FakeForTest == null) ArchiveIcon.WriteIco(); }
            catch (Exception ex) { Log.Crash(ex); return ex.Message; }
            string err = DefaultApp.Apply(DefaultPlan(exe, ico, DefaultApp.Read));
            if (err != null) return err;
            if (Opens(DefaultApp.Read) < Endings.Length)
            {
                askWindows = true;
                if (DefaultApp.FakeForTest == null) try { Process.Start(new ProcessStartInfo(DefaultApp.SettingsPage) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
            }
            return null;
        }

        public static string Undo() => DefaultApp.Apply(UndoPlan(DefaultApp.Read));

        // ------------------------------------------------------------ Explorer's right-click menu
        const string CompressFiles = Classes + @"*\shell\RefillCompress", CompressFolders = Classes + @"Directory\shell\RefillCompress";
        static string MenuKey(string ext) => Classes + @"SystemFileAssociations\" + ext + @"\shell\RefillArchive";

        public static bool MenuOn(Func<string, string, string> read) => read(CompressFiles + @"\command", "") != null;

        public static List<RegOp> MenuPlan(bool on, string exe)
        {
            var ops = new List<RegOp>();
            if (!on)
            {
                ops.Add(DelKey(CompressFiles)); ops.Add(DelKey(CompressFolders));
                ops.AddRange(Endings.Select(e => DelKey(MenuKey(e))));
                return ops;
            }
            string icon = "\"" + exe + "\",0";
            foreach (var key in new[] { CompressFiles, CompressFolders })
            {
                ops.Add(Set(key, "", "Compress with Refill"));
                ops.Add(Set(key, "Icon", icon));
                ops.Add(Set(key, "MultiSelectModel", "Player"));
                ops.Add(Set(key + @"\command", "", "\"" + exe + "\" --compress \"%1\""));
            }
            foreach (var ext in Endings)
            {
                string key = MenuKey(ext);
                ops.Add(Set(key, "MUIVerb", "Refill archive"));
                ops.Add(Set(key, "Icon", icon));
                ops.Add(Set(key, "SubCommands", ""));
                foreach (var (name, text, verb) in new[] { ("1", "Extract to a new folder", "--extract"), ("2", "Extract to...", "--extract-to"), ("3", "Test archive", "--test-archive") })
                {
                    ops.Add(Set(key + @"\shell\" + name, "MUIVerb", text));
                    ops.Add(Set(key + @"\shell\" + name + @"\command", "", "\"" + exe + "\" " + verb + " \"%1\""));
                }
            }
            return ops;
        }

        // Refill.exe moved: what is registered follows it
        public static List<RegOp> RepointPlan(string exe, Func<string, string, string> read)
        {
            var ops = new List<RegOp>();
            if (Registered(read) && read(Classes + Id(".zip") + @"\shell\open\command", "") != Open(exe))
                foreach (var ext in Endings) ops.Add(Set(Classes + Id(ext) + @"\shell\open\command", "", Open(exe)));
            if (MenuOn(read) && read(CompressFiles + @"\command", "") != "\"" + exe + "\" --compress \"%1\"") ops.AddRange(MenuPlan(true, exe));
            return ops;
        }
    }

    // "Refill.exe --extract x.zip" and friends: only the archive window comes up, not Refill
    static class ArchiveCommands
    {
        static readonly string[] Verbs = { "--extract", "--extract-to", "--test-archive", "--compress" };

        public static bool Wants(string[] args) => args.Length > 1 && Verbs.Contains(args[0].ToLowerInvariant());

        static string Inbox => Path.Combine(Paths.DataDir, "compress-inbox.txt");

        public static void Put(string path)
        {
            for (int tries = 0; tries < 40; tries++)
                try
                {
                    Directory.CreateDirectory(Paths.DataDir);
                    using (var fs = new FileStream(Inbox, FileMode.Append, FileAccess.Write, FileShare.None))
                    using (var w = new StreamWriter(fs, new UTF8Encoding(false))) w.WriteLine(Path.GetFullPath(path));
                    return;
                }
                catch (IOException) { Thread.Sleep(25); }
        }

        public static List<string> Take()
        {
            for (int tries = 0; tries < 40; tries++)
                try
                {
                    if (!File.Exists(Inbox)) return new List<string>();
                    using (var fs = new FileStream(Inbox, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        List<string> res;
                        using (var r = new StreamReader(fs, Encoding.UTF8, false, 4096, true)) res = r.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).ToList();
                        fs.SetLength(0);
                        return res.Distinct(StringComparer.OrdinalIgnoreCase).Where(Paths.Exists).ToList();
                    }
                }
                catch (IOException) { Thread.Sleep(25); }
            return new List<string>();
        }

        public static int Run(string[] args)
        {
            string verb = args[0].ToLowerInvariant(), path = args[1];
            if (!Paths.Exists(path)) return 1;
            if (verb != "--compress") return Show(verb, new List<string> { path });
            // Explorer starts one Refill per picked file: the first gathers what the others drop off, then asks once
            Put(path);
            using (var one = new Mutex(false, "Local\\Refill.Compress.v1"))
            {
                bool mine;
                try { mine = one.WaitOne(0); } catch (AbandonedMutexException) { mine = true; }
                if (!mine) return 0;
                List<string> all;
                try
                {
                    long length = -1;
                    for (int i = 0; i < 40; i++)
                    {
                        Thread.Sleep(350);
                        long now = File.Exists(Inbox) ? new FileInfo(Inbox).Length : 0;
                        if (now == length) break;
                        length = now;
                    }
                    all = Take();
                }
                finally { one.ReleaseMutex(); }
                return all.Count == 0 ? 0 : Show(verb, all);
            }
        }

        static int Show(string verb, List<string> paths)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (o, e) => Log.Crash(e.Exception);
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            try
            {
                var st = Settings.Load();
                if (st.Accent.Length > 0 && Theme.TryHex(st.Accent, out var c)) Theme.SetAccent(c);
                Theme.SetMode(Theme.ParseMode(st.Theme));
                float s; using (var g = Graphics.FromHwnd(IntPtr.Zero)) s = g.DpiX / 96f;
                List<ArchiveWindow.Job> jobs;
                if (verb == "--compress")
                {
                    using (var d = new CompressDialog(paths, s))
                    {
                        d.StartPosition = FormStartPosition.CenterScreen; d.ShowInTaskbar = true;
                        if (d.ShowDialog() != DialogResult.OK) return 0;
                        jobs = new List<ArchiveWindow.Job> { ArchiveWindow.CompressJob(d.Ask) };
                    }
                }
                else if (verb == "--test-archive") jobs = new List<ArchiveWindow.Job> { ArchiveWindow.TestJob(paths[0]) };
                else
                {
                    string into = null;
                    if (verb == "--extract-to" && (into = FolderPicker.Pick(null, "Extract to", Path.GetDirectoryName(paths[0]))) == null) return 0;
                    jobs = new List<ArchiveWindow.Job> { ArchiveWindow.ExtractJob(paths[0], into) };
                }
                Application.Run(new ArchiveWindow(jobs, s));
                return 0;
            }
            catch (Exception ex) { Log.Crash(ex); return 1; }
        }
    }
}
