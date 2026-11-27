using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (o, e) => Log.Crash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Crash(e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (o, e) => { Log.Crash(e.Exception); e.SetObserved(); };
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

            // step 2 of the build: the sorting engine only. The window (step 3) and the watcher (step 4) come next.
            MessageBox.Show("Refill's window arrives in the next build step.", "Refill", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
