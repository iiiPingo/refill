using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Refill;

// Updating, closing and uninstalling while an archive window is at work
static partial class Test
{
    static void ArchiveBusyTests()
    {
        string Busy() => Updater.List(Updater.Busy(null, 0, false));
        var go = new ManualResetEvent(false); bool cancelled = false, asks = true;
        ArchiveWindow.Job Slow() => new ArchiveWindow.Job
        {
            Title = "Extracting", File = "a.zip",
            Run = (at, password) => { while (!go.WaitOne(10)) if (at.Cancelled) { cancelled = true; return new ArchiveWindow.Outcome { Cancelled = true }; } return asks ? new ArchiveWindow.Outcome { Ask = "Carry on?", AskTitle = "Carry on?", Yes = "Yes" } : new ArchiveWindow.Outcome { Done = "Done" }; },
        };
        ArchiveWindow Win(params ArchiveWindow.Job[] jobs) => new ArchiveWindow(jobs, 1f) { Text = "TEST", ShowInTaskbar = false };
        void Until(Func<bool> ok) { for (int i = 0; i < 300 && !ok(); i++) Pump(10); }
        Check(Busy() == "", "busy: nothing at work", Busy());
        using (var w = Win(Slow(), Slow()))
        {
            w.Show(); Until(() => w.Running);
            Check(Busy() == "an archive", "busy: an archive window at work holds an update up, whichever process it is in", Busy());
            Native.PostMessage(w.Handle, Native.WM_EXIT, Native.LetFinish, IntPtr.Zero); Pump(150);
            Check(w.Visible && w.Running && !cancelled, "busy: Refill closing lets the job finish");
            string asked = null; w.Question = (t, q) => { asked = Busy(); asks = false; return true; };
            go.Set(); Until(() => !w.Running && w.SaidForTest == "Done");
            Check(asked == "an archive" && w.SaidForTest == "Done" && Busy() == "", "busy: also while it asks, and it lets go when the last job is done, not when the window closes", asked + " / " + Busy());
            Native.PostMessage(w.Handle, Native.WM_EXIT, Native.LetFinish, IntPtr.Zero); Until(() => !w.Visible); Check(!w.Visible, "busy: a finished one closes with Refill");
        }
        go.Reset(); asks = false;
        using (var w = Win(Slow())) { w.Show(); Until(() => w.Running); Native.PostMessage(w.Handle, Native.WM_EXIT, IntPtr.Zero, IntPtr.Zero); Until(() => !w.Visible && cancelled); Check(cancelled && ArchiveWindow.Settle(), "busy: Minibar's Stop ends it cleanly at once"); Until(() => Busy() == ""); Check(Busy() == "", "busy: and nothing is left held", Busy()); }

        UpdateSet(() =>
        {
            Updater.ApplyDoors Doors(Action close) => new Updater.ApplyDoors { Close = close, Closed = () => true, Mutex = "Local\\Refill.Test.Updating." + Guid.NewGuid().ToString("N"), LockMs = 300, CloseMs = 500, LeaveMs = 0, OpenMs = 300, OtherMs = 100, Start = (e, a) => null };
            Updater.Job Job(string exe, string mode) { var j = new Updater.Job { Exe = exe, Version = "3.4.0", Was = "3.3.0", Mode = mode }; File.WriteAllText(Path.Combine(Updater.Dir, "job.txt"), j.Pack()); return j; }
            UpdateHome("archive", out string e1); MadeUpRelease("3.4.0", MadeUpZip(MadeUpRefill("3.4.0", "good"))); Updater.Get("3.4.0", "3.3.0", e1, null, CancellationToken.None);
            bool closed = false; Updater.End end; Notices.Take();
            using (Updater.HoldArchive()) end = Updater.Apply(Job(e1, "window"), Doors(() => closed = true));
            var said = Notices.Take();
            Check(end == Updater.End.NotNow && !closed && Updater.Ready("3.3.0") == "3.4.0" && !File.Exists(e1 + Updater.NewEnd) && said.Any(n => n.text.Contains("An archive")), "busy: one that started at the last moment stops the update before anything closes", end + "");

            // only the half that was asked to open can say it opened
            string opened = Path.Combine(Updater.Dir, "opened.txt"); foreach (var f in Directory.GetFiles(Updater.Dir, "opened*")) File.Delete(f);
            Job(e1, "window"); Updater.Opened("3.4.0", true); Check(!Directory.GetFiles(Updater.Dir, "opened*").Any(), "update: the hidden half doesn't speak for the window");
            Job(e1, "watch"); Updater.Opened("3.4.0", true); Check(Directory.GetFiles(Updater.Dir, "opened*").Any(), "update: but it does for itself");

            // an old window still runs from the exe before the last one
            string keep = e1 + Updater.OldEnd; File.WriteAllBytes(keep, MadeUpRefill("3.2.0", "hang")); File.WriteAllText(e1 + Updater.NewEnd, "newer");
            var psi = new System.Diagnostics.ProcessStartInfo(keep, "--mcp") { UseShellExecute = false }; psi.EnvironmentVariables["REFILL_DATA"] = Paths.DataDir;
            using (var old = System.Diagnostics.Process.Start(psi))
            {
                Until(() => File.Exists(Path.Combine(Paths.DataDir, "started.test")));
                bool held = false; try { File.Delete(keep); } catch (UnauthorizedAccessException) { held = true; }
                var clock = System.Diagnostics.Stopwatch.StartNew(); Updater.Swap(e1);
                Check(held && !old.HasExited && File.ReadAllText(e1) == "newer" && Updater.Asides(e1).Length == 1 && clock.ElapsedMilliseconds < 2000, "update: an old copy that still runs is moved aside, and the update goes on", held + " " + clock.ElapsedMilliseconds + " ms " + Names(Path.GetDirectoryName(e1)));
                old.Kill(); old.WaitForExit(5000);
            }
            Updater.Tidy("9.9.9", e1); Directory.Delete(Path.Combine(Updater.Dir), true); Directory.CreateDirectory(Updater.Dir); Updater.Tidy("9.9.9", e1);
            Check(Updater.Asides(e1).Length == 0, "update: and cleared away at a later start");
        });

        InstallSet("busy", (dir, d, log) =>
        {
            string exe = Installer.Install(Installer.Start(d), SetupFiles(), "3.3.0", d, x => { }).Exe; File.WriteAllText(exe + Updater.OldEnd + "-8dabc", "x");
            var win = new RemoveRefill.Doors { Exe = exe, Startup = () => { }, Explorer = () => { }, ArchiveMenu = () => null, Archives = () => null, Torrents = () => null, ClaudeEntries = () => (new List<string>(), false), Claude = m => null };
            d.App.Working = Updater.ArchiveAtWork;   // the real one: the set's own stand-in always says no
            using (Updater.HoldArchive()) { var (error, _, _) = Installer.Uninstall(exe, true, win, d, x => { }); Check(error != null && error.Contains("archive") && File.Exists(exe) && !log.Contains("close"), "uninstall: waits for an archive too", error); }
            var (err, failed, later) = Installer.Uninstall(exe, false, win, d, x => { }); Check(err == null && Names(d.Home) == "(gone)", "uninstall: takes an old copy that was moved aside along", err + Names(d.Home) + string.Join(";", failed));
            var order = new List<string>(); Installer.End(() => order.Add("told"), () => order.Add("clean")); Check(string.Join(",", order) == "told,clean", "uninstall: the clean-up starts once the message is closed, however long he reads", string.Join(",", order));
        });
    }
}
