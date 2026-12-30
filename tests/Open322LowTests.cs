using System;
using System.Drawing;
using System.IO;
using System.Linq;
using Refill;

// 3.2.2: the low items of the 3.1.0 audit. Made-up files only, nothing online.
static partial class Test
{
    sealed class TripsForTest : IAnimated { public int Times; public bool Step(double now) { Times++; throw new InvalidOperationException("made up"); } public void Finish() { } }
    sealed class CountsForTest : IAnimated { public Action Did; public bool Step(double now) { Did(); return false; } public void Finish() { } }

    static void Open322Low()
    {
        string dir = Path.Combine(root, "low322"), was = Paths.DataDir; Directory.CreateDirectory(dir);
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            // L-03
            Check(EnginePacks.Q(@"C:\a b") == "\"C:\\a b\"" && EnginePacks.Q(@"C:\") == "\"C:\\\\\"" && EnginePacks.Q(@"C:\x\\") == "\"C:\\x\\\\\\\\\"" && EnginePacks.Q("a\"b") == "\"a\\\"b\"", "arguments: backslashes at the end and quote marks stay inside", EnginePacks.Q(@"C:\") + " " + EnginePacks.Q("a\"b"));
            Check(Downloads.CleanName("CON.txt") == "_CON.txt" && Downloads.CleanName("nul") == "_nul" && Downloads.CleanName("Console.txt") == "Console.txt" && Downloads.CleanName("com10.zip") == "com10.zip", "downloads: a name Windows keeps for itself gets a mark in front", Downloads.CleanName("CON.txt"));
            Check(Ocr.LangOk("ara+eng") == "ara+eng" && Ocr.LangOk("ar-SA") == "ar-SA" && Ocr.LangOk("eng -c x") == "" && Ocr.LangOk("-x") == "" && Ocr.LangOk(null) == "", "text reading: only a language goes on the command line");
            var args = DanserConfig.BuildArgs(@"C:\my -record -replays\a.osr", "s", "out", null, 5);
            Check(args[0] == @"-replay=C:\my -record -replays\a.osr" && args.Contains("-ss=5") && !args.Contains("-record") && DanserConfig.BuildArgs("a", "s", "out").Contains("-record"), "osu!: one picture is asked for without touching the replay's path");
            // L-09
            Check(UpdateCheck.Newer("v3.2.1.1", "3.2.1") && !UpdateCheck.Newer("3.2.1.0", "3.2.1") && !UpdateCheck.Newer("3.2.1", "3.2.1.4"), "updates: a fourth number counts");
            string tell = UpdateCheck.Due("3.2.1", DateTime.UtcNow, () => "v9.0.0|\r\n");
            Check(tell == "9.0.0" && UpdateCheck.Known("3.2.1") == "9.0.0", "updates: a strange name doesn't break what is remembered", tell + " " + UpdateCheck.Known("3.2.1"));
            // L-06
            int after = 0; var bad = new TripsForTest(); var good = new CountsForTest { Did = () => after++ };
            string fell = null; Anim.Start(bad); Anim.Start(good);
            try { Anim.Tick(); Anim.Tick(); } catch (Exception ex) { fell = ex.GetType().Name; }
            Check(fell == null && bad.Times == 1 && after == 2, "motion: one that trips is dropped and the rest go on", fell + " " + bad.Times + " " + after);
            Anim.ResetForTest();
            // L-13: 40 askers for one new picture, all told
            RowThumbs.ClearForTest(); int told = 0; string shot = MakePicture(Path.Combine(dir, "row.png"), 900, 900, System.Drawing.Imaging.ImageFormat.Png);
            int asked = 0; System.Threading.Tasks.Parallel.For(0, 40, i => { if (RowThumbs.Get(shot, 48, () => System.Threading.Interlocked.Increment(ref told)) == null) System.Threading.Interlocked.Increment(ref asked); });
            Till(() => told >= asked, 8000); Check(asked > 0 && told == asked, "row previews: everyone who asked is told", told + " of " + asked);
            RowThumbs.ClearForTest();
            // L-14
            using (var pops = new PopupHost { Always = true })
            {
                pops.Try(new PopupItem { Title = "Try it", Sub = "made up", Seconds = 1 });
                Check(pops.TickingForTest, "popups: Try it starts the clock that clears it away");
            }
            // L-15
            Check(BsWatcher.InSongs(@"C:\osu!\Songs", "1 a", "b.osu") == @"C:\osu!\Songs\1 a\b.osu" && BsWatcher.InSongs(@"C:\osu!\Songs", @"..\..\x", "b.osu") == null && BsWatcher.InSongs(@"C:\osu!\Songs", @"D:\x", "b.osu") == null, "BeatSnap: only maps in the Songs folder");
            var beat = new Beat(); System.Diagnostics.Process late = null; double grace = Guard.GraceSeconds; Guard.GraceSeconds = 1;
            var stop = new System.Threading.CancellationTokenSource(); var free = new System.Threading.ManualResetEvent(false);
            try
            {
                stop.CancelAfter(100);
                var end = Guard.Run(beat, stop, ct => { System.Threading.Thread.Sleep(700); late = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true }); beat.Add(late.Id); free.WaitOne(8000); });
                Check(end.Abandoned && late != null && late.WaitForExit(3000), "stopping: a helper started after Stop goes too");
            }
            finally { free.Set(); Guard.GraceSeconds = grace; try { if (late != null && !late.HasExited) late.Kill(); } catch (InvalidOperationException) { } }
            // L-12
            string pic = MakePicture(Path.Combine(dir, "new.png"), 300, 200, System.Drawing.Imaging.ImageFormat.Png);
            using (var host = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0), ClientSize = new Size(900, 600) })
            {
                host.Show();
                string trip = null;
                try { using (var none = new QuickLookView(new QuickLookRequest(), new ConvertOptions(), 1f, (v, a, p) => { }) { Bounds = host.ClientRectangle }) { host.Controls.Add(none); none.Open(); none.HandleKey(System.Windows.Forms.Keys.Right, false); Pump(50); host.Controls.Remove(none); } } catch (Exception ex) { trip = ex.GetType().Name; }
                Check(trip == null, "quick look: with nothing to show it doesn't trip", trip);
                string old = MakePicture(Path.Combine(dir, "old.png"), 150, 100, System.Drawing.Imaging.ImageFormat.Png); var req = new QuickLookRequest { MadeFrom = old }; req.Files.Add(pic);
                using (var q = new QuickLookView(req, new ConvertOptions(), 1f, (v, a, p) => { }) { Bounds = host.ClientRectangle })
                {
                    host.Controls.Add(q); q.Open(); Till(() => q.ViewsForTest.OfType<LookPicture>().Any(x => x.HasPicture)); File.Delete(old);   // it goes while the picture is open
                    q.ViewsForTest.OfType<LookPicture>().First().Peek(true); Till(() => q.InfoForTest.Contains("original isn't"), 3000);
                    Check(q.ViewsForTest.Single() is LookPicture && q.InfoForTest.Contains("original isn't there"), "quick look: with the original gone, the picture stays and it says so", q.InfoForTest);
                    host.Controls.Remove(q);
                }
            }
        }
        finally { Paths.DataDir = was; }
        // he saw it 2026-12-30: updating 4 engines, the window stopped answering for 10 seconds (every percent read all engines' files again)
        string ed = Path.Combine(dir, "eng"); Directory.CreateDirectory(ed);
        var st = new Settings { FilesRoot = Path.Combine(ed, "Files"), WatchDownloads = false };
        using (var w = new MainWindow(st, new History(Path.Combine(ed, "h.log")), new Snapshot(Path.Combine(ed, "s.txt"))) { forTest = true })
        {
            w.StartPosition = System.Windows.Forms.FormStartPosition.Manual; w.Location = new Point(-20000, 0); w.Show(); w.SelectSectionForTest("convert"); Pump(300);
            MainWindow.InstallForTest = (p, say, ct) => { for (int i = 0; i <= 100; i++) { say("Downloading " + p.Name + " " + i + "%…"); System.Threading.Thread.Sleep(2); } return null; };
            try
            {
                int looks = EngineList.LooksForTest; bool done = false; string said = null; long worst = 0, last = System.Diagnostics.Stopwatch.GetTimestamp();
                w.InstallPacksForTest(EnginePacks.All.Take(4).ToList(), () => done = true);
                Till(() => { long now = System.Diagnostics.Stopwatch.GetTimestamp(); worst = Math.Max(worst, now - last); last = now; said = w.EnginesForTest.Doing ?? said; return done; }, 20000); Pump(300);
                looks = EngineList.LooksForTest - looks;
                Check(done && looks <= 5, "engines: four updates look at the disk once each, not at every percent", looks + " looks, longest pause " + worst * 1000 / System.Diagnostics.Stopwatch.Frequency + " ms");
                Console.WriteLine("        " + looks + " looks, longest pause " + worst * 1000 / System.Diagnostics.Stopwatch.Frequency + " ms");
                Check(said != null && said.StartsWith("Downloading") && w.EnginesForTest.Doing == null, "engines: the list says what is coming in, and stops when it's done", said);
            }
            finally { MainWindow.InstallForTest = null; }
        }
    }
}
