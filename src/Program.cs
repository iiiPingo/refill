using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            args = OpenWith.SafeArgs(args);
            bool Has(string a) => args.Any(x => string.Equals(x, a, StringComparison.OrdinalIgnoreCase));

            // Minibar's Stop / updates: close the window and the watcher cleanly
            if (Has("--exit"))
            {
                Mcp.AskToExit();
                try { Native.PostMessage(Native.HWND_BROADCAST, Native.WM_EXIT, IntPtr.Zero, IntPtr.Zero); } catch (Exception hid) { Log.Hidden(hid); }
                return 0;
            }
            if (Has("--apply-update"))   // a copy of Refill in the data folder, started by Refill itself: it puts the update in
            {
                AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Crash(e.ExceptionObject as Exception);
                return Updater.ApplyMain();
            }
            if (Has("--uninstall"))   // Windows' Apps list, or Settings
            {
                using (new Mutex(true, "Local\\Refill.Uninstall.v1", out bool first))
                {
                    if (!first) return 1;   // clicked twice: the first one is asking already
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Crash(e.ExceptionObject as Exception);
                    if (Theme.TryHex(Settings.Load().Accent, out var own)) Theme.SetAccent(own);
                    Theme.SetMode(Theme.ParseMode(Settings.Load().Theme));
                    return Installer.UninstallMain(Application.ExecutablePath, Has("--quiet"));
                }
            }
            // an old unzipped copy, though Refill is installed: the installed one opens
            if (!Paths.Trial && !Updater.Pending && args.All(a => a == "--watch" || a == "--reopen" || a == "--gallery") && Installer.HandOver(Application.ExecutablePath, Application.ProductVersion) is string there)
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(there, string.Join(" ", args)) { UseShellExecute = false })?.Dispose(); return 0; }
                catch (Exception ex) { Log.Crash(ex); }
            if (Has("--watch")) return Watch();
            if (Has("--mcp"))   // Claude Desktop's hook-up: downloads only, over stdin / stdout
            {
                AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Crash(e.ExceptionObject as Exception);
                try { return Mcp.Run(); } catch (Exception ex) { Log.Crash(ex); return 1; }
            }

            // an archive from Explorer: its own small window, not Refill's
            if (ArchiveCommands.Wants(args)) return ArchiveCommands.Run(args);

            // Windows opened a magnet link, a .torrent file or a .url shortcut with Refill (Settings > Downloads > Make default),
            // or something ran "Refill.exe <web link>"
            // "Convert with Refill" from Explorer: the files go in the inbox and the window (open or starting) picks them up
            bool converting = Has("--convert");
            if (converting) ConvertInbox.Add(ConvertInbox.FromArgs(args));
            string opened = converting ? null : args.FirstOrDefault(OpenWith.IsLink);
            if (opened != null) return OpenWith.Hand(opened);

            // Minibar's side menu: undo the newest move, pause, resume. No window; exit code 0 = done.
            if (Has("--undo-last") || Has("--pause") || Has("--resume"))
            {
                try
                {
                    if (Has("--undo-last")) return Commands.UndoLast();
                    if (Has("--pause")) return Commands.Pause(Commands.Minutes(args));
                    return Commands.Resume();
                }
                catch (Exception ex) { Log.Crash(ex); return 1; }
            }

            using (var mutex = new Mutex(true, "Local\\Refill.Window.v1", out bool created))
            {
                if (!created && Has("--reopen"))   // a restored backup: the Refill that started this one is still closing
                    try { created = mutex.WaitOne(60000); } catch (AbandonedMutexException) { created = true; }
                if (!created)
                {
                    // already open: bring that window up
                    if (Has("--gallery")) try { Native.PostMessage(Native.HWND_BROADCAST, Native.WM_GALLERY, IntPtr.Zero, IntPtr.Zero); } catch (Exception hid) { Log.Hidden(hid); }
                    try { Native.PostMessage(Native.HWND_BROADCAST, Native.WM_SHOW, IntPtr.Zero, IntPtr.Zero); } catch (Exception hid) { Log.Hidden(hid); }
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                FocusRing.Install();   // focus rings only after Tab or an arrow key, as Windows does
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (o, e) => Log.Crash(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Crash(e.ExceptionObject as Exception);
                TaskScheduler.UnobservedTaskException += (o, e) => { Log.Crash(e.Exception); e.SetObserved(); };
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                MainWindow w;
                try
                {
                    // a restored backup goes in before anything is read; if a move still keeps the watcher open, at the next start
                    bool restored = Backup.ClearTheWay(Watcher.Running) && Backup.ApplyPending();
                    var st = Settings.Load();
                    GlassUi.Allow = Environment.OSVersion.Platform == PlatformID.Win32NT;
                    st.ToGlass();
                    if (GlassUi.Wanted) GlassUi.Start(600);   // no graphics card for it: the flat look, from the first frame. Not there in time (the very first start): plain until it is
                    if (st.Accent.Length > 0 && Theme.TryHex(st.Accent, out var c)) Theme.SetAccent(c);
                    Theme.SetMode(Theme.ParseMode(st.Theme));
                    var hist = new History();
                    if (!Watcher.Running()) { hist.Recover(); hist.Trim(); }   // a move cut short by a crash is settled first (the watcher does it when it runs)
                    st = Migrate.Run(st, hist);               // 0.8.0: Logos & Icons and PFPs move inside Images
                    var snap = new Snapshot();
                    if (restored) Setup.AfterRestore(st);
                    if (!Setup.Waiting(st))   // a fresh install waits for Setup: no folder, no startup entry, no watcher before Finish
                    {
                        // Minibar (or Task Manager) may have switched the startup entry, so the real one wins and the setting follows it.
                        if (!restored) { bool on = Watcher.StartupEntry() != null; if (on != st.StartWithWindows) { st.StartWithWindows = on; st.Save(); } }
                        Watcher.SyncStartup(st.StartWithWindows);
                        Watcher.EnsureRunning();
                    }
                    // the window follows each screen's own scale (sharp on every screen, rebuilt once when it moves to another);
                    // the hidden watcher's popups stay as before
                    if (Environment.OSVersion.Platform == PlatformID.Win32NT) Native.PerMonitorThread();
                    w = new MainWindow(st, hist, snap);
                    w.NewsOk = !converting && !Has("--from-watcher");   // What's new only when he opened it himself
                    w.SyncGlass();
                    if (Has("--gallery")) w.ShowGallery();
                    int at = Array.FindIndex(args, x => string.Equals(x, "--page", StringComparison.OrdinalIgnoreCase));
                    if (at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int page)) w.ReturnTo(page);   // after an update: where he was
                    Task.Run(() => Updater.Tidy(Application.ProductVersion));
                }
                catch (Exception ex)
                {
                    Log.Crash(ex);
                    if (Updater.Pending) return 1;   // just updated: the old Refill comes back and says so
                    try { DarkDialog.Tell(null, "Refill couldn't start", ex.Message + "\n\nDetails are in " + Paths.CrashLog, 1f); } catch (Exception hid) { Log.Hidden(hid); }   // Refill's own dark message, never a Windows one
                    return 1;
                }
                // closed while a compress or extract has its window up: that goes on, and Refill can be opened again meanwhile
                // (disposed, not only let go: the next start asks whether it exists)
                Application.Run(new LastWindow(w, () => { try { mutex.ReleaseMutex(); mutex.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } }));
                ArchiveWindow.Settle();
                return 0;
            }
        }

        // the message loop ends with the last window that matters: Refill's own, then any archive job's
        sealed class LastWindow : ApplicationContext
        {
            Action gone;
            public LastWindow(Form main, Action mainGone) : base(main) => gone = mainGone;
            protected override void OnMainFormClosed(object sender, EventArgs e)
            {
                gone?.Invoke(); gone = null;
                var next = ArchiveWindow.Open.FirstOrDefault(x => x != sender && !x.IsDisposed && x.Visible);
                if (next != null) MainForm = next;
                else base.OnMainFormClosed(sender, e);
            }
        }

        internal static bool WindowOpen()
        {
            try { using (Mutex.OpenExisting("Local\\Refill.Window.v1")) return true; } catch { return false; }
        }

        // the hidden watcher (one per user session)
        static int Watch()
        {
            using (var mutex = new Mutex(true, Watcher.MutexName, out bool created))
            {
                if (!created) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                FocusRing.Install();   // focus rings only after Tab or an arrow key, as Windows does
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (o, e) => Log.Crash(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Crash(e.ExceptionObject as Exception);
                TaskScheduler.UnobservedTaskException += (o, e) => { Log.Crash(e.Exception); e.SetObserved(); };
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                try
                {
                    bool restored = !WindowOpen() && Backup.ApplyPending();   // after a restart of the PC this half is the first to start
                    var st = Settings.Load();
                    GlassUi.Allow = Environment.OSVersion.Platform == PlatformID.Win32NT;
                    st.ToGlass();
                    if (st.Accent.Length > 0 && Theme.TryHex(st.Accent, out var c)) Theme.SetAccent(c);
                    Theme.SetMode(Theme.ParseMode(st.Theme));
                    Migrate.Run(st, new History());
                    if (restored) Setup.AfterRestore(st);
                    Application.Run(new Watcher());
                }
                catch (Exception ex) { Log.Crash(ex); return 1; }
                GC.KeepAlive(mutex);
                return 0;
            }
        }
    }
}
