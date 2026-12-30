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
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // Archives outside Refill's window: the icon, the Windows registration, and what Explorer asks for on the command line.

    // one icon for zip, 7z and rar: his drawing, as it is (archive.ico, 16 to 256 px, each size a PNG inside)
    static class ArchiveIcon
    {
        static readonly Dictionary<int, Bitmap> cache = new Dictionary<int, Bitmap>();
        static byte[] ico;

        public static byte[] Bytes
        {
            get
            {
                if (ico != null) return ico;
                using (var from = typeof(ArchiveIcon).Assembly.GetManifestResourceStream("archive.ico"))
                using (var all = new MemoryStream()) { from.CopyTo(all); return ico = all.ToArray(); }
            }
        }

        // kept: don't dispose what this returns
        public static Bitmap Get(int size)
        {
            lock (cache) { if (!cache.TryGetValue(size, out var b)) cache[size] = b = Draw(size); return b; }
        }

        // the drawing at this size: the smallest one inside that is big enough, brought down when it isn't exact
        public static Bitmap Draw(int size)
        {
            var d = Bytes;
            int best = -1, width = 0;
            for (int i = 0; i < BitConverter.ToInt16(d, 4); i++)
            {
                int w = d[6 + 16 * i] == 0 ? 256 : d[6 + 16 * i];
                if (best < 0 || (width < size ? w > width : w >= size && w < width)) { best = i; width = w; }
            }
            int length = BitConverter.ToInt32(d, 6 + 16 * best + 8), at = BitConverter.ToInt32(d, 6 + 16 * best + 12);
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (var m = new MemoryStream(d, at, length))
            using (var png = new Bitmap(m))
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(png, new Rectangle(0, 0, size, size));
            }
            return bmp;
        }

        // where the .ico Explorer reads is; a new drawing gets a new name, or Windows keeps showing the old one
        public static string IcoPath => Path.Combine(Paths.DataDir, "archive-2.ico");

        public static string WriteIco(string path = null)
        {
            path = path ?? IcoPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, Bytes);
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
        static string Open(string exe) => "\"" + exe + "\" --open \"%1\"";   // shows what's inside, or extracts: Settings decides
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
            opens == Endings.Length ? "Double-clicking a zip, 7z or rar opens it in Refill."
            : registered ? "Windows still opens some of them with another app. Pick Refill for .zip, .7z and .rar in the Windows page."
            : "Make Refill the app that opens them.";

        public static string Make(string exe, out bool askWindows, bool open = true)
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
                if (open && DefaultApp.FakeForTest == null) try { Process.Start(new ProcessStartInfo(DefaultApp.SettingsPage) { UseShellExecute = true })?.Dispose(); } catch (Exception ex) { Log.Crash(ex); }
            }
            return null;
        }

        public static string Undo() => DefaultApp.Apply(UndoPlan(DefaultApp.Read));

        // ------------------------------------------------------------ Explorer's right-click menu
        const string CompressFiles = Classes + @"*\shell\RefillCompress", CompressFolders = Classes + @"Directory\shell\RefillCompress";
        static string MenuKey(string ext) => Classes + @"SystemFileAssociations\" + ext + @"\shell\RefillArchive";

        public const string CheckWords = "Check for damage";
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
                foreach (var (name, text, verb) in new[] { ("1", "Extract to a new folder", "--extract"), ("2", "Extract to...", "--extract-to"), ("3", CheckWords, "--test-archive") })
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
            if (Registered(read) && read(Classes + Id(".zip") + @"\DefaultIcon", "") != ArchiveIcon.IcoPath)
                foreach (var ext in Endings) ops.Add(Set(Classes + Id(ext) + @"\DefaultIcon", "", ArchiveIcon.IcoPath));
            if (MenuOn(read) && (read(CompressFiles + @"\command", "") != "\"" + exe + "\" --compress \"%1\"" || read(MenuKey(".zip") + @"\shell\3", "MUIVerb") != CheckWords)) ops.AddRange(MenuPlan(true, exe));
            return ops;
        }
    }

    // "Refill.exe --extract x.zip" and friends: only the archive window comes up, not Refill
    static class ArchiveCommands
    {
        static readonly string[] Verbs = { "--open", "--extract", "--extract-to", "--test-archive", "--compress" };

        public static bool Wants(string[] args) => args.Length > 1 && Verbs.Contains(args[0].ToLowerInvariant());

        static string Inbox => Path.Combine(Paths.DataDir, "compress-inbox.txt");

        public static void Put(string path)
        {
            for (int tries = 0; tries < 40; tries++)
                try
                {
                    Directory.CreateDirectory(Paths.DataDir);
                    using (var fs = new FileStream(Inbox, FileMode.Append, FileAccess.Write, FileShare.None))
                    using (var w = new StreamWriter(fs, new UTF8Encoding(false))) w.WriteLine(DateTime.UtcNow.Ticks + "\t" + Path.GetFullPath(path));
                    return;
                }
                catch (IOException) { Thread.Sleep(25); }
        }

        // Explorer starts them all within seconds: anything older was left by a Refill that was stopped, and isn't part of this
        static readonly long Fresh = TimeSpan.FromMinutes(1).Ticks;
        static string Handed(string line)
        {
            int tab = line.IndexOf('\t');
            return tab > 0 && long.TryParse(line.Substring(0, tab), out long at) && Math.Abs(DateTime.UtcNow.Ticks - at) < Fresh ? line.Substring(tab + 1) : null;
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
                        return res.Select(Handed).Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).Where(Paths.Exists).ToList();
                    }
                }
                catch (IOException) { Thread.Sleep(25); }
            return new List<string>();
        }

        // Waits until the other picked files are in: the list has been still for a moment and no other Refill is still on its
        // way up. One file opens the window after a quarter of a second; never longer than 14 s
        public static int Gather(Func<long> length, Func<bool> starting, Action<int> sleep)
        {
            long was = -1; int still = 0, waited = 0;
            while (waited < 14000)
            {
                sleep(40); waited += 40;
                long now = length();
                still = now == was ? still + 40 : 0;
                was = now;
                if (still >= 200 && !starting()) break;
                if (still >= 1200) break;   // another Refill that stays (the window, opened just now)
            }
            return waited;
        }

        // a Refill that began about when this one did and hasn't gone yet: it may still have a file to hand over
        static bool StillStarting()
        {
            try
            {
                using (var me = Process.GetCurrentProcess())
                {
                    bool young = false;
                    foreach (var p in Process.GetProcessesByName(me.ProcessName))
                        using (p)
                            try { if (p.Id != me.Id && p.StartTime > me.StartTime.AddSeconds(-3)) young = true; }
                            catch (Exception hid) { Log.Hidden(hid); }
                    return young;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        public static int Run(string[] args)
        {
            string verb = args[0].ToLowerInvariant(), path = args[1];
            if (!Paths.Exists(path)) return 1;
            Quicker();
            // before anything makes a window, or a thread notes one down
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            FocusRing.Install();
            AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Crash(e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (o, e) => { Log.Crash(e.Exception); e.SetObserved(); };
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (o, e) => Log.Crash(e.Exception);
            if (verb != "--compress") return Show(verb, new List<string> { path });
            // Explorer starts one Refill per picked file: the first gathers what the others drop off, then asks once
            Put(path);
            using (var one = new Mutex(false, "Local\\Refill.Compress.v1"))
            {
                bool mine;
                try { mine = one.WaitOne(0); } catch (AbandonedMutexException) { mine = true; }
                if (!mine) return 0;
                bool warm = false;
                var all = Collect(one, () =>
                {
                    if (!warm) { warm = true; Warm(); }   // the glass gets ready while the others drop their files off
                    Gather(() => InboxLength, StillStarting, Thread.Sleep);
                });
                return all.Count == 0 ? 0 : Show(verb, all);
            }
        }

        // .NET notes what a start compiled and, the next time, compiles it on another core ahead of need
        static void Quicker()
        {
            try { System.Runtime.ProfileOptimization.SetProfileRoot(Paths.DataDir); System.Runtime.ProfileOptimization.StartProfile("archive.jit"); }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // the graphics card's share of the window, started early and finished by Dress
        static void Warm()
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                GlassUi.Allow = Environment.OSVersion.Platform == PlatformID.Win32NT;
                Settings.Load().ToGlass();
                if (GlassUi.Wanted) GlassUi.Begin();
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // the colours, the glass and Mono, exactly as Refill's own window sets them up
        internal static void Dress(Settings st)
        {
            GlassUi.Allow = Environment.OSVersion.Platform == PlatformID.Win32NT;
            st.ToGlass();
            if (GlassUi.Wanted) GlassUi.Start(600);
            Theme.SetAccent(st.Accent.Length > 0 && Theme.TryHex(st.Accent, out var c) ? c : Theme.DefaultAccent);
            Theme.SetMode(Theme.ParseMode(st.Theme));
        }

        static long InboxLength => File.Exists(Inbox) ? new FileInfo(Inbox).Length : 0;

        // Everything dropped off, called with the mutex held; it is free again afterwards. One that came between the taking
        // and the letting go has already gone, trusting this one: its file is looked for once more.
        internal static List<string> Collect(Mutex one, Action wait, Action took = null)
        {
            var all = new List<string>();
            while (true)
            {
                try { wait(); all.AddRange(Take()); took?.Invoke(); }
                finally { one.ReleaseMutex(); }
                if (InboxLength == 0) break;
                try { if (!one.WaitOne(0)) break; } catch (AbandonedMutexException) { }
            }
            return all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // the size of these windows (s) and of their words (zoom, on top of Windows' own scale) on a screen, with the text size
        // from Settings. A text size too big for the screen steps down
        internal static (float s, float zoom) ScaleFor(int screenDpi, int systemDpi, int zoom, Size room)
        {
            float at = screenDpi / 96f, z = Settings.ClampZoom(zoom) / 100f;
            const int tall = 560;   // the tallest and widest of them, with a title bar
            float fits = Math.Min(room.Width, room.Height) / (tall * at);
            if (z > fits) z = Math.Max(Math.Min(z, 1f), fits);
            return (at * z, (float)screenDpi / Math.Max(1, systemDpi) * z);
        }

        static int Show(string verb, List<string> paths)
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT) Native.PerMonitorThread();
                var st = Settings.Load();
                Dress(st);
                _ = Task.Run(() => { UnpackLeft.Sweep(); Shrink.Sweep(); ArchiveViewWindow.Sweep(); });   // what a stopped job left, this time or before
                // they open in the middle of the screen the mouse is on
                var mouse = Screens.Mouse;
                var on = Screens.All().FirstOrDefault(x => x.Bounds.Contains(mouse)) ?? Screens.Pick("");
                var (s, words) = ScaleFor(on.Dpi, Screens.SystemDpi, st.Zoom, on.Work.Size);
                Theme.Zoom = words;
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
                else if (verb == "--open" && !st.ArchiveExtracts)
                {
                    using (var view = new ArchiveViewWindow(paths[0], s))
                    {
                        Application.Run(view);
                        if (view.Chosen == null) return 0;
                        jobs = new List<ArchiveWindow.Job> { view.Chosen };
                    }
                }
                else if (verb == "--test-archive") jobs = new List<ArchiveWindow.Job> { ArchiveWindow.TestJob(paths[0]) };
                else
                {
                    string into = null;
                    if (verb == "--extract-to" && (into = FolderPicker.Pick(null, "Extract to", Path.GetDirectoryName(paths[0]))) == null) return 0;
                    jobs = new List<ArchiveWindow.Job> { ArchiveWindow.ExtractJob(paths[0], into) };
                }
                var window = new ArchiveWindow(jobs, s);
                window.Made += made => { if (st.WatchedFolders().Any(w => Paths.Under(made, w))) DlKeep.Add(made); };   // the sorter leaves what he makes by hand
                Application.Run(window);
                ArchiveWindow.Settle();
                return 0;
            }
            catch (Exception ex) { Log.Crash(ex); return 1; }
        }
    }
}
