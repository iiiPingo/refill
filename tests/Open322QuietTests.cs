using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Refill;

// 3.2.2: what was still open of the 3.1.0 audit. Made-up files only, nothing online.
static partial class Test
{
    // ------------------------------------------------------------ leaks, idle work, the history lock
    static void Open322Quiet()
    {
        string dir = Path.Combine(root, "quiet322"), was = Paths.DataDir; Directory.CreateDirectory(dir);
        float zoom = Theme.Zoom;
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            Open322History(dir); Open322Window(dir); Open322Glass();
        }
        finally { Paths.DataDir = was; Theme.Zoom = zoom; }
    }

    // M-01: with another Refill busy in the history file, a line was put in anyway and could be lost
    static void Open322History(string dir)
    {
        string log = Path.Combine(dir, "h.log"); var h = new History(log); h.WaitForTest = 200;
        var a = h.Plan("b", Kind.Images, @"C:\x\a.png", @"C:\y\a.png", 1, "test", "");
        var held = new ManualResetEventSlim(); var free = new ManualResetEventSlim();
        var t = new Thread(() => { using (var m = new Mutex(false, "Local\\Refill.History.v1")) { m.WaitOne(); held.Set(); free.Wait(); m.ReleaseMutex(); } }); t.Start(); held.Wait();
        long before = new FileInfo(log).Length;
        h.Failed(a.Id, "one");
        long during = new FileInfo(log).Length;
        free.Set(); t.Join();
        Check(during == before, "history: nothing is written while another Refill is rewriting it", before + " -> " + during);
        var b = h.Plan("b", Kind.Images, @"C:\x\b.png", @"C:\y\b.png", 1, "test", "");
        var again = new History(log);
        Check(again.Get(a.Id)?.State == MoveState.Failed && again.Get(b.Id) != null, "history: the line that waited goes in with the next one", again.Get(a.Id)?.State.ToString());
        Check(h.Get(a.Id).State == MoveState.Failed, "history: and is read back here too");
        File.AppendAllText(log, "F\t" + b.Id + "\t" + DateTime.UtcNow.Ticks + "\telse\r\n");
        Check(h.Get(b.Id).State == MoveState.Failed, "history: a line from another Refill is still seen");
    }

    // H-13, H-14, H-15
    static void Open322Window(string dir)
    {
        const BindingFlags all = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
        var st = new Settings { FilesRoot = Path.Combine(dir, "files"), DlFolder = Path.Combine(dir, "dl"), Glass = false }; Directory.CreateDirectory(st.DlFolder); Directory.CreateDirectory(st.TargetDir(Kind.Images));
        using (var w = new MainWindow(st, new History(Path.Combine(dir, "w.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, ShowInTaskbar = false })
        {
            w.CreateControl(); w.ShowPageForTest(9); Pump(100);
            int Kept() => new[] { "pageKits", "kits" }.Sum(n => ((System.Collections.IDictionary)typeof(MainWindow).GetField(n, all).GetValue(w)).Count);
            w.DpiChangedForTest(144, null); int first = Kept();
            for (int i = 0; i < 4; i++) w.DpiChangedForTest(i % 2 == 0 ? 96 : 144, null);
            Check(Kept() == first, "window: building the pages again doesn't keep the old ones", first + " -> " + Kept());

            w.DpiChangedForTest(192, null);
            float tip = (float)typeof(MainWindow).GetMethod("TipScale", all).Invoke(null, new object[] { w });
            Check(Math.Abs(tip - Screens.SystemDpi / 96f * Theme.Zoom) < .001f, "window: its hints are as big as its text on another screen", tip + " for " + Theme.Zoom);
        }

        int reads = EnginePacks.OfficeReadsForTest; for (int i = 0; i < 200; i++) { var _ = EnginePacks.OfficeApps; }
        Check(EnginePacks.OfficeOverride != null || EnginePacks.OfficeReadsForTest - reads <= 1, "engines: Office is looked up once, not on every mouse move", (EnginePacks.OfficeReadsForTest - reads).ToString());
    }

    // H-13: the glass turned off kept everything it had made alive for as long as the window was there
    static void Open322Glass()
    {
        using (var f = new System.Windows.Forms.Form { ShowInTaskbar = false })
        {
            var b = new System.Windows.Forms.Button(); f.Controls.Add(b); var handle = b.Handle;
            WeakReference Turn()
            {
                var h = new GlassHost(f, null); typeof(GlassHost).GetMethod("Hook", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(h, new object[] { b });
                h.Close(); return new WeakReference(h);
            }
            var gone = new[] { Turn(), Turn(), Turn() };
            for (int i = 0; i < 3; i++) { Pump(30); GC.Collect(); GC.WaitForPendingFinalizers(); }
            Check(gone.Count(x => x.IsAlive) <= 1, "glass: turned off, nothing of it stays behind", gone.Count(x => x.IsAlive) + " still there");
            b.Text = "still works"; Check(b.IsHandleCreated && b.Handle == handle, "glass: the controls go on as before");
        }
    }
}
