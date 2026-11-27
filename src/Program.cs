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
            bool Has(string a) => args.Any(x => string.Equals(x, a, StringComparison.OrdinalIgnoreCase));

            // Minibar's Stop / updates: close the window and the watcher cleanly
            if (Has("--exit"))
            {
                try { Native.PostMessage(Native.HWND_BROADCAST, Native.WM_EXIT, IntPtr.Zero, IntPtr.Zero); } catch { }
                return 0;
            }
            // the hidden watcher arrives in step 4 of the build; until then --watch quietly does nothing
            if (Has("--watch")) return 0;

            using (var mutex = new Mutex(true, "Local\\Refill.Window.v1", out bool created))
            {
                if (!created)
                {
                    // already open: bring that window up
                    try { Native.PostMessage(Native.HWND_BROADCAST, Native.WM_SHOW, IntPtr.Zero, IntPtr.Zero); } catch { }
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (o, e) => Log.Crash(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Crash(e.ExceptionObject as Exception);
                TaskScheduler.UnobservedTaskException += (o, e) => { Log.Crash(e.Exception); e.SetObserved(); };
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                MainWindow w;
                try
                {
                    var st = Settings.Load();
                    if (st.Accent.Length > 0 && Theme.TryHex(st.Accent, out var c)) Theme.SetAccent(c);
                    var hist = new History();
                    hist.Recover();   // a move cut short by a crash or shutdown is settled before anything else
                    w = new MainWindow(st, hist, new Snapshot());
                }
                catch (Exception ex)
                {
                    Log.Crash(ex);
                    MessageBox.Show("Refill couldn't start:\n\n" + ex.Message + "\n\nDetails are in " + Paths.CrashLog, "Refill", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
                Application.Run(w);
                GC.KeepAlive(mutex);
                return 0;
            }
        }
    }
}
