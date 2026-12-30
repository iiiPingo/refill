using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Refill;

namespace RefillSetup
{
    // Refill-Setup: Refill's own code and look, with the three files of a release inside. It shows one window (InstallWindow)
    static class Program
    {
        [STAThread]
        static int Main()
        {
            AppDomain.CurrentDomain.UnhandledException += (o, e) => Log.Crash(e.ExceptionObject as Exception);
            using (var one = new Mutex(true, "Local\\Refill.Setup.v1", out bool first))
            {
                if (!first) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (o, e) => Log.Crash(e.Exception);
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                Theme.SetMode(Theme.ParseMode("oled"));
                float s = Installer.UiScale();
                Application.Run(new InstallWindow(Files(), Application.ProductVersion, new Installer.Doors(), s));
                return 0;
            }
        }

        internal static Dictionary<string, byte[]> Files()
        {
            var asm = typeof(Program).Assembly;
            return asm.GetManifestResourceNames().Where(n => n.StartsWith("payload/")).ToDictionary(n => n.Substring(8), n =>
            {
                using (var from = asm.GetManifestResourceStream(n)) using (var ms = new MemoryStream()) { from.CopyTo(ms); return ms.ToArray(); }
            });
        }
    }
}
