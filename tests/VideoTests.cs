using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Refill;

// 2.3: video links in Refill (yt-dlp), the helper watchdog, stuck jobs freeing the queue, batch popups.
// Nothing here uses the network or a real yt-dlp: the program is faked through Proc.Override with saved answers (tests\fixtures\video).
static partial class Test
{
    static string Vid(string name) { string f = Fixture("video/" + name); return f == null ? "" : File.ReadAllText(f); }

    static bool WaitFor(Func<bool> ok, double seconds = 10)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (ok()) return true; Application.DoEvents(); Thread.Sleep(30); }
        return ok();
    }

    // ------------------------------------------------------------ what the page offers, and the arguments
    static void VideoParseTests()
    {
        string url = "https://x.com/pingo/status/1890000000000000000/video/1";
        var one = VideoGrab.Parse(Vid("single.json"), "", 0, url);
        Check(one.Status == VideoInfo.Single && one.Items.Count == 1 && one.Items[0].Title.Contains("a clip of the match"), "video: a single video is read", one.Status);
        var v = one.Items[0];
        Check(v.MaxHeight == 1080, "video: the best height is known", v.MaxHeight + "");
        Check(v.SizeFor("best") == 144_000_000 && v.SizeFor("720") == 56_000_000 && v.SizeFor("mp3") == 4_000_000, "video: sizes come from the page's own numbers (video plus sound)", v.SizeFor("best") + " / " + v.SizeFor("720") + " / " + v.SizeFor("mp3"));
        var multi = VideoGrab.Parse(Vid("multi.json"), "", 0, "https://x.com/pingo/status/42");
        Check(multi.Status == VideoInfo.Multi && multi.Items.Count == 2 && multi.Items[0].Index == 1 && multi.Items[1].Index == 2, "video: a post with two videos lists both", multi.Status + " " + multi.Items.Count);
        var list = VideoGrab.Parse(Vid("playlist.json"), "", 0, "https://www.youtube.com/playlist?list=PLabc");
        Check(list.Status == VideoInfo.Playlist && list.Items.Count == 12, "video: a playlist is told apart from a post", list.Status + " " + list.Items.Count);
        var pics = VideoGrab.Parse(Vid("pictures.json"), "", 0, "https://x.com/pingo/status/7");
        Check(pics.Status == VideoInfo.None && pics.Message == "This post has no video.", "video: a post of pictures only says it has no video", pics.Status + " / " + pics.Message);
        var none = VideoGrab.Parse("", Vid("nomedia.err"), 1, "https://x.com/pingo/status/1893");
        Check(none.Status == VideoInfo.None && none.Message == "This post has no video.", "video: 'no video in this tweet' becomes the plain sentence", none.Message);
        var unsup = VideoGrab.Parse("", Vid("unsupported.err"), 1, "https://example.com/blog/post");
        Check(unsup.Status == VideoInfo.None, "video: an ordinary page is 'no media', not an error", unsup.Status);
        var sign = VideoGrab.Parse("", Vid("signin.err"), 1, "https://x.com/pingo/status/1894");
        Check(sign.Status == VideoInfo.SignIn && sign.Message.Contains("x.com wants you signed in") && sign.Message.Contains("browser extension"), "video: a sign-in wall names the site and the extension", sign.Message);
        var drm = VideoGrab.Parse("", Vid("drm.err"), 1, "https://example.com/film");
        Check(drm.Status == VideoInfo.Drm && drm.Message == "This video is protected (DRM) and can't be saved.", "video: DRM from the error text", drm.Message);
        var drmJ = VideoGrab.Parse(Vid("drm.json"), "", 0, "https://example.com/film");
        Check(drmJ.Status == VideoInfo.Drm && drmJ.Failed, "video: DRM from the formats", drmJ.Status);
        Check(!VideoGrab.Explain("Some odd failure\nERROR: weird", "x.com", false).Contains("weird"), "video: raw yt-dlp text never reaches the screen");

        // the arguments
        var it = new DlItem { Id = "v1", Url = "https://x.com/pingo/status/1", Quality = "best" };
        string best = VideoGrab.Join(VideoGrab.BuildArgs(it, @"C:\ff", @"C:\tmp\v1", null));
        Check(best.Contains("-S res,fps,vcodec:h264,acodec:aac") && best.Contains("--merge-output-format mp4") && best.Contains("--no-playlist") && best.Contains("--newline") && best.Contains("--progress-template"), "video: Best = highest height, MP4, no playlist, live progress", best);
        it.Quality = "720"; string q720 = VideoGrab.Join(VideoGrab.BuildArgs(it, @"C:\ff", @"C:\tmp\v1", null));
        Check(q720.Contains("res:720,fps"), "video: 720p caps the height", q720);
        it.Quality = "480"; Check(VideoGrab.Join(VideoGrab.BuildArgs(it, @"C:\ff", @"C:\tmp\v1", null)).Contains("res:480,fps"), "video: 480p caps the height");
        it.Quality = "1080"; Check(VideoGrab.Join(VideoGrab.BuildArgs(it, @"C:\ff", @"C:\tmp\v1", null)).Contains("res:1080,fps"), "video: 1080p caps the height");
        it.Quality = "mp3"; string mp3 = VideoGrab.Join(VideoGrab.BuildArgs(it, @"C:\ff", @"C:\tmp\v1", null));
        Check(mp3.Contains("-x --audio-format mp3") && !mp3.Contains("--merge-output-format"), "video: audio only is an MP3", mp3);
        Check(best.Contains("--embed-metadata --embed-thumbnail --embed-chapters") && mp3.Contains("--embed-metadata --embed-thumbnail") && !mp3.Contains("--embed-chapters") && !VideoGrab.Join(VideoGrab.BuildArgs(it, @"C:\ff", @"C:\tmp\v1", null, false)).Contains("--embed"), "video: the title and cover go into the file, and a second go leaves them out");
        it.Quality = "best"; it.Index = 3; Check(VideoGrab.Join(VideoGrab.BuildArgs(it, @"C:\ff", @"C:\tmp\v1", null)).Contains("--yes-playlist --playlist-items 3"), "video: item 3 of a post asks for just that item");
        Check(VideoGrab.Join(VideoGrab.BuildArgs(it, @"C:\ff", @"C:\tmp\v1", null)).EndsWith("-- https://x.com/pingo/status/1"), "video: the link comes last, after --, so it can't be read as an option");

        // progress lines
        var p = VideoGrab.ParseProgress("[refill]downloading|1048576|5242880|NA|2097152.5|3");
        Check(p != null && p.Have == 1048576 && p.Total == 5242880 && p.Speed == 2097152 && p.Eta == 3 && p.Status == "downloading", "video: a progress line gives bytes, speed and time left");
        var est = VideoGrab.ParseProgress("[refill]downloading|1000|NA|4000|NA|NA");
        Check(est != null && est.Total == 4000 && est.Speed == 0 && est.Eta == -1, "video: an estimated size is used and 'NA' means unknown");
        Check(VideoGrab.ParseProgress("[download] 12%") == null && VideoGrab.ParseProgress("[refill]x") == null, "video: other lines are not progress");

        // sign-in cookies: a private file, never on the command line, deleted after
        string cookie = "auth_token=SECRETVALUE123; ct0=abc";
        string ck = VideoGrab.WriteCookies(cookie, url);
        Check(ck != null && File.Exists(ck) && File.ReadAllText(ck).Contains("SECRETVALUE123") && File.ReadAllText(ck).Contains(".x.com") && File.ReadAllText(ck).StartsWith("# Netscape HTTP Cookie File"), "video: the sign-in is written as a cookies.txt for the site");
        var withCk = new DlItem { Id = "v2", Url = url, Quality = "best", Referer = "https://x.com/", Agent = "Mozilla/5.0 Test", Cookie = cookie };
        string args2 = VideoGrab.Join(VideoGrab.BuildArgs(withCk, @"C:\ff", @"C:\tmp\v2", ck));
        Check(!args2.Contains("SECRETVALUE123") && !args2.Contains("auth_token") && args2.Contains("--cookies " + ck) && args2.Contains("--referer https://x.com/") && args2.Contains("--user-agent \"Mozilla/5.0 Test\""), "video: the cookie text is not on the command line, only the file's path", args2);
        VideoGrab.DeleteQuiet(ck);
        Check(!File.Exists(ck), "video: the cookies file can be deleted");
        Check(VideoGrab.SafeName("A: bad / name?*") == "A bad name" && VideoGrab.SafeName(new string('x', 400)).Length <= 120, "video: a post's title is cleaned into a file name");
    }

    // ------------------------------------------------------------ the run: faked yt-dlp, the list, no overwrite, cookies deleted
    static string FakeP(string args)
    {
        var m = Regex.Match(args, "-P (?:\"([^\"]+)\"|(\\S+))");
        return m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : null;
    }

    // the watcher pumps every few seconds; the test pumps while it waits
    static bool PumpUntil(Settings st, Func<bool> ok, double seconds = 15)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (ok()) return true; VideoQueue.Pump(st); Application.DoEvents(); Thread.Sleep(60); }
        return ok();
    }

    static int CookieFiles() => Directory.GetFiles(Path.GetTempPath(), VideoGrab.CookiePrefix + "*.txt").Length;

    static void VideoQueueTests()
    {
        string d = Path.Combine(root, "vq"); string outDir = Path.Combine(d, "Downloads"); Directory.CreateDirectory(outDir);
        var oldEng = EnginePacks.Override; var oldProc = Proc.Override; int oldSlots = VideoQueue.Slots;
        var st = new Settings { DlFolder = outDir };
        try
        {
            foreach (var f in DlStore.Load()) { }
            DlStore.Update(l => { l.Clear(); return true; });
            EnginePacks.Override = e => "fake.exe";
            var seenArgs = new List<string>();
            Proc.Override = (exe, args) =>
            {
                lock (seenArgs) seenArgs.Add(args);
                string tmp = FakeP(args);
                string file = Path.Combine(tmp, "Pingo clip.mp4");
                File.WriteAllText(file, "video bytes");
                return new Proc.Result { Exit = 0, Out = "[title]Pingo - a clip of the match\r\n[refill]downloading|10|10|NA|1000|0\r\n[file]" + file + "\r\n" };
            };
            int cookiesBefore = CookieFiles();
            var req = new DlRequest { Url = "https://x.com/pingo/status/1/video/1", Mode = "video", Quality = "720", Title = "Pingo - a clip of the match", Cookie = "auth_token=SECRETVALUE123", Referer = "https://x.com/", Agent = "UA", Dir = outDir };
            var res = Downloads.Add(st, req);
            Check(res.Error == null && res.Item.Kind == "video" && res.Item.State == "waiting" && res.Item.Quality == "720", "video run: the row is added as a video, waiting", res.Error + " " + res.Item?.State);
            var dup = Downloads.Add(st, new DlRequest { Url = req.Url, Mode = "video", Quality = "720" });
            Check(dup.Duplicate, "video run: the same video and quality twice is one row");
            VideoQueue.Slots = 2;
            Check(VideoQueue.Pump(st) == 1, "video run: the queue picks it up");
            Check(WaitFor(() => DlStore.Load().Any(x => x.State == "done")), "video run: it finishes");
            WaitFor(() => VideoQueue.Running == 0);
            var done = DlStore.Load().First();
            Check(done.State == "done" && File.Exists(done.Path) && Path.GetDirectoryName(done.Path) == outDir && Path.GetFileName(done.Path) == "Pingo - a clip of the match.mp4", "video run: the file is named from the post title in the downloads folder", done.Path);
            Check(!Directory.Exists(VideoQueue.TempFor(done.Id)), "video run: the working folder is gone");
            Check(CookieFiles() == cookiesBefore, "video run: the cookies file was deleted", CookieFiles() + " vs " + cookiesBefore);
            lock (seenArgs) Check(seenArgs.Count == 1 && !seenArgs[0].Contains("SECRETVALUE123") && seenArgs[0].Contains("res:720"), "video run: yt-dlp got the quality and no cookie text");
            Check(done.Cookie == "", "video run: the saved sign-in is dropped when it's done");
            var log = File.Exists(Paths.CrashLog) ? File.ReadAllText(Paths.CrashLog) : "";
            Check(!log.Contains("SECRETVALUE123"), "video run: the cookie never reaches the log");
            Check(Downloads.TakeUntold().Any(x => x.Id == done.Id), "video run: the finished video comes up for its popup like any download");

            // a second video with the same title never overwrites the first
            Downloads.Add(st, new DlRequest { Url = "https://x.com/pingo/status/2/video/1", Mode = "video", Quality = "best", Title = "Pingo - a clip of the match", Dir = outDir });
            VideoQueue.Pump(st);
            Check(WaitFor(() => DlStore.Load().Count(x => x.State == "done") == 2), "video run: a second one finishes");
            var names = Directory.GetFiles(outDir).Select(Path.GetFileName).OrderBy(x => x).ToList();
            Check(names.SequenceEqual(new[] { "Pingo - a clip of the match (2).mp4", "Pingo - a clip of the match.mp4" }), "video run: a name already taken becomes (2), nothing is overwritten", string.Join(", ", names));
            DlStore.Update(l => { l.Clear(); return true; });

            // errors, in plain words
            Proc.Override = (exe, args) => new Proc.Result { Exit = 1, Err = Vid("signin.err") };
            Downloads.Add(st, new DlRequest { Url = "https://x.com/pingo/status/3/video/1", Mode = "video", Title = "t", Dir = outDir });
            VideoQueue.Pump(st);
            Check(WaitFor(() => DlStore.Load().Any(x => x.State == "error")), "video error: a failed run ends as a failed row");
            var bad = DlStore.Load().First();
            Check(bad.Error.Contains("x.com wants you signed in") && bad.Error.Contains("browser extension"), "video error: sign-in needed says so", bad.Error);
            Proc.Override = (exe, args) => new Proc.Result { Exit = 1, Err = Vid("drm.err") };
            Downloads.Retry(st, bad.Id); VideoQueue.Pump(st);
            Check(WaitFor(() => DlStore.Load().First().Error.Contains("DRM")), "video error: DRM is named and Retry ran it again", DlStore.Load().First().Error);
            Check(DlStore.Load().First().Error == "This video is protected (DRM) and can't be saved.", "video error: the DRM sentence");
            Proc.Override = (exe, args) => new Proc.Result { Exit = 1, Err = Vid("nomedia.err") };
            Downloads.Retry(st, bad.Id); VideoQueue.Pump(st);
            Check(WaitFor(() => DlStore.Load().First().Error == "This post has no video."), "video error: 'This post has no video'", DlStore.Load().First().Error);

            // a missing engine: the row says so and offers to get it
            EnginePacks.Override = e => e == Eng.YtDlp ? "" : "fake.exe";
            Downloads.Retry(st, bad.Id); VideoQueue.Pump(st);
            Check(WaitFor(() => DlStore.Load().First().Need == "video"), "video error: no yt-dlp = 'Get the engine' for Video sites", DlStore.Load().First().Error);
            EnginePacks.Override = e => e == Eng.Ffmpeg ? "" : "fake.exe";
            Downloads.Retry(st, bad.Id); VideoQueue.Pump(st);
            Check(WaitFor(() => DlStore.Load().First().Need == "media"), "video error: no ffmpeg = 'Get the engine' for the Media pack", DlStore.Load().First().Error);
            Check(DlStore.Load().First().Error.StartsWith("Needs the Media engine"), "video error: the text names what is missing");
            DlStore.Update(l => { l.Clear(); return true; });

            // Cancel stops a run that never answers and frees its place; the next waiting video starts
            EnginePacks.Override = e => "fake.exe";
            VideoQueue.Slots = 1;
            Guard.GraceSeconds = 1;
            var hang = new ManualResetEventSlim(false); int startedSecond = 0;
            Proc.Override = (exe, args) =>
            {
                if (args.Contains("status/10/")) { hang.Wait(60000); return new Proc.Result { Exit = 1 }; }   // a helper that never exits and ignores Stop
                Interlocked.Increment(ref startedSecond);
                string tmp = FakeP(args); string file = Path.Combine(tmp, "b.mp4"); File.WriteAllText(file, "x");
                return new Proc.Result { Exit = 0, Out = "[file]" + file + "\r\n" };
            };
            var a = Downloads.Add(st, new DlRequest { Url = "https://x.com/pingo/status/10/video/1", Mode = "video", Title = "Stuck one", Dir = outDir }).Item;
            var b = Downloads.Add(st, new DlRequest { Url = "https://x.com/pingo/status/11/video/1", Mode = "video", Title = "Next one", Dir = outDir }).Item;
            VideoQueue.Pump(st);
            Check(WaitFor(() => VideoQueue.IsRunning(a.Id)) && VideoQueue.Pump(st) == 0, "stuck video: the one place is taken, the next waits");
            Downloads.Cancel(a.Id);
            Check(WaitFor(() => !VideoQueue.IsRunning(a.Id), 15), "stuck video: Cancel frees the place even though the helper never answers");
            Check(!Directory.Exists(VideoQueue.TempFor(a.Id)), "stuck video: what it had downloaded is deleted");
            Check(PumpUntil(st, () => DlStore.Load().Any(x => x.Id == b.Id && x.State == "done")) && startedSecond == 1, "stuck video: the next one starts and finishes");
            hang.Set();

            // a run that goes quiet is stopped by the guard and ends Failed with a plain reason
            var hang2 = new ManualResetEventSlim(false);
            Proc.Override = (exe, args) => { hang2.Wait(60000); return new Proc.Result(); };
            EnginePacks.Override = e => e == Eng.YtDlp ? "yt-dlp.exe" : "fake.exe";
            double oldIdle = Guard.IdleSeconds; Guard.IdleSeconds = 2; Guard.GraceSeconds = 1;
            var c = Downloads.Add(st, new DlRequest { Url = "https://x.com/pingo/status/12/video/1", Mode = "video", Title = "Quiet one", Dir = outDir }).Item;
            PumpUntil(st, () => VideoQueue.IsRunning(c.Id));
            Check(WaitFor(() => DlStore.Load().Any(x => x.Id == c.Id && x.State == "error"), 20), "quiet video: no sign of life ends it as Failed");
            WaitFor(() => !VideoQueue.IsRunning(c.Id));
            var qe = DlStore.Load().First(x => x.Id == c.Id);
            Check(qe.Error.Contains("stopped responding") && qe.Error.Contains("yt-dlp") && !VideoQueue.IsRunning(c.Id), "quiet video: the reason is plain and its place is free", qe.Error);
            Guard.IdleSeconds = oldIdle; hang2.Set(); EnginePacks.Override = e => "fake.exe";

            // Pause stops the run but keeps what it had; Resume goes on
            Guard.GraceSeconds = 1;
            var hang3 = new ManualResetEventSlim(false); int runs = 0;
            Proc.Override = (exe, args) =>
            {
                if (Interlocked.Increment(ref runs) == 1) { hang3.Wait(60000); return new Proc.Result(); }
                string tmp = FakeP(args); string file = Path.Combine(tmp, "p.mp4"); File.WriteAllText(file, "x");
                return new Proc.Result { Exit = 0, Out = "[file]" + file + "\r\n" };
            };
            var pz = Downloads.Add(st, new DlRequest { Url = "https://x.com/pingo/status/13/video/1", Mode = "video", Title = "Pause me", Dir = outDir }).Item;
            VideoQueue.Pump(st);
            Check(PumpUntil(st, () => VideoQueue.IsRunning(pz.Id)), "pause: it is running");
            Directory.CreateDirectory(VideoQueue.TempFor(pz.Id)); File.WriteAllText(Path.Combine(VideoQueue.TempFor(pz.Id), "half.part"), "partial");
            Downloads.Pause(pz.Id);
            Check(WaitFor(() => !VideoQueue.IsRunning(pz.Id), 15) && DlStore.Load().First(x => x.Id == pz.Id).State == "paused", "pause: the run stops and the row stays paused");
            Check(File.Exists(Path.Combine(VideoQueue.TempFor(pz.Id), "half.part")), "pause: the half-done part is kept for Resume");
            Downloads.Resume(st, pz.Id);
            Check(PumpUntil(st, () => DlStore.Load().Any(x => x.Id == pz.Id && x.State == "done")), "pause: Resume carries on and finishes", string.Join(",", DlStore.Load().Where(x => x.Id == pz.Id).Select(x => x.State + ":" + x.Error)));
            hang3.Set();
        }
        finally { Proc.Override = oldProc; EnginePacks.Override = oldEng; VideoQueue.Slots = oldSlots; Guard.GraceSeconds = 4; Guard.IdleSeconds = 300; DlStore.Update(l => { l.Clear(); return true; }); }
    }

    // ------------------------------------------------------------ the helper watchdog (a real quiet program, no network)
    static void WatchdogTests()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Skipped("watchdog: real programs", "needs Windows"); return; }
        var oldProc = Proc.Override; Proc.Override = null;
        var oldKill = Proc.TreeKill; var killed = new List<int>();
        Proc.TreeKill = pid => { lock (killed) killed.Add(pid); try { using (var p = Process.GetProcessById(pid)) p.Kill(); } catch { } };
        try
        {
            // silent for 2 s with a 1.5 s limit: stopped, with a plain reason, and its pid killed
            var sw = Stopwatch.StartNew(); string why = null;
            try { Proc.Run("cmd.exe", "/c ping -n 30 127.0.0.1 >nul", CancellationToken.None, null, 60000, null, null, 1.5); } catch (ConvertError ex) { why = ex.Message; }
            Check(why != null && why.Contains("stopped responding") && why.Contains("Try again") && sw.Elapsed.TotalSeconds < 12, "watchdog: a helper with no output for too long is stopped", why + " " + sw.Elapsed.TotalSeconds);
            lock (killed) Check(killed.Count == 1, "watchdog: its process tree was killed", killed.Count + "");

            // output keeps it alive past the limit
            sw.Restart(); Proc.Result r = null; string why2 = null;
            try { r = Proc.Run("cmd.exe", "/c ping -n 5 127.0.0.1", CancellationToken.None, null, 60000, null, null, 2.5); } catch (ConvertError ex) { why2 = ex.Message; }
            Check(why2 == null && r != null && r.Exit == 0, "watchdog: a helper that keeps printing is left alone", why2);

            // a file that keeps growing counts as life too
            string grow = Path.Combine(root, "grow.bin"); File.WriteAllText(grow, "");
            var cts = new CancellationTokenSource();
            var writer = Task.Run(() => { for (int i = 0; i < 20; i++) { File.AppendAllText(grow, "x"); Thread.Sleep(250); } });
            sw.Restart(); string why3 = null;
            try { Proc.Run("cmd.exe", "/c ping -n 7 127.0.0.1 >nul", CancellationToken.None, null, 60000, null, null, 1.5, grow); } catch (ConvertError ex) { why3 = ex.Message; }
            Check(why3 == null, "watchdog: a growing output file counts as progress", why3);
            writer.Wait();

            // Stop kills the program and everything under it
            killed.Clear(); cts = new CancellationTokenSource(); bool cancelled = false;
            var t = Task.Run(() => { try { Proc.Run("cmd.exe", "/c ping -n 30 127.0.0.1 >nul", cts.Token, null, 60000, null, null, 0); } catch (OperationCanceledException) { cancelled = true; } });
            Thread.Sleep(600); cts.Cancel(); t.Wait(10000);
            Check(cancelled, "watchdog: Stop ends the run at once");
            lock (killed) Check(killed.Count == 1, "watchdog: Stop kills the process tree", killed.Count + "");
        }
        finally { Proc.Override = oldProc; Proc.TreeKill = oldKill; }
    }

    // ------------------------------------------------------------ Convert: a stuck file never holds the queue
    static void StuckQueueTests()
    {
        // the guard itself: a job that fails is reported, not thrown (a thrown failure used to end the whole queue's worker)
        var gEnd = Guard.Run(new Beat(), new CancellationTokenSource(), ct => { throw new ConvertError("boom"); });
        Check(gEnd.Error is ConvertError ce0 && ce0.Message == "boom" && !gEnd.Finished && !gEnd.Cancelled && !gEnd.Stalled, "guard: a job that fails is reported with its reason, not thrown", gEnd.Error?.Message);
        var gOk = Guard.Run(new Beat(), new CancellationTokenSource(), ct => { });
        Check(gOk.Finished, "guard: a job that finishes is Finished");
        var gCts = new CancellationTokenSource(); gCts.Cancel();
        var gCancel = Guard.Run(new Beat(), gCts, ct => ct.ThrowIfCancellationRequested());
        Check(gCancel.Cancelled && !gCancel.Finished, "guard: a stopped job is Stopped");

        string dir = Path.Combine(root, "queue-guard"); Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, "stuck one.pdf"), b = Path.Combine(dir, "next one.pdf");
        File.WriteAllText(a, "%PDF-1.4 a"); File.WriteAllText(b, "%PDF-1.4 b");
        var oldEng = EnginePacks.Override; var oldProc = Proc.Override; double oldIdle = Guard.IdleSeconds, oldGrace = Guard.GraceSeconds;
        var hang = new ManualResetEventSlim(false);
        try
        {
            EnginePacks.Override = e => "fake.exe";
            Guard.IdleSeconds = 2; Guard.GraceSeconds = 1;
            Proc.Override = (exe, args) =>
            {
                int q = args.IndexOf("-sOutputFile=\""); string o = null; if (q >= 0) { string r = args.Substring(q + 14); o = r.Substring(0, r.IndexOf('"')); }
                if (args.Contains("stuck")) { hang.Wait(60000); return new Proc.Result { Exit = 1 }; }   // never answers, ignores Stop
                File.WriteAllText(o, "some text from the page");
                return new Proc.Result { Exit = 0 };
            };
            var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false }; st.Cv.On = true;
            var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
            w.StartPosition = FormStartPosition.Manual; w.Location = new System.Drawing.Point(-20000, 0); w.Show(); Application.DoEvents();
            try
            {
                var jobs = w.ConvertFiles(new[] { a, b });
                w.QueueConvertForTest(jobs, "txt");
                var ja = jobs[0]; var jb = jobs[1];
                Check(WaitFor(() => jb.Done, 25), "stuck queue: the file behind a stuck one still gets converted", ja.Status + " / " + jb.Status);
                Check(ja.Done && ja.Error != null && ja.Error.Contains("stopped responding") && !ja.Running, "stuck queue: the stuck file ends Failed with a plain reason", ja.Error);
                Check(jb.Error == null && jb.Out != null && File.Exists(jb.Out), "stuck queue: the next one finished without an error", jb.Error);
                // the Failed row now offers Try again, and Remove
                w.RefreshConvertForTest();
                var row = w.ConvertListForTest.Rows.FirstOrDefault(r => r.Tag == ja);
                Check(row != null && row.Buttons.Any(x => x.Item1 == "retry") && row.Buttons.Any(x => x.Item1 == "remove"), "stuck queue: a failed row has Try again and Remove");

                // a file that fails the ordinary way ends Failed and the queue goes on to the next
                string e1 = Path.Combine(dir, "broken one.pdf"), e2 = Path.Combine(dir, "fine one.pdf"); File.WriteAllText(e1, "%PDF"); File.WriteAllText(e2, "%PDF");
                var jobs3 = w.ConvertFiles(new[] { e1, e2 });
                var prev = Proc.Override;
                Proc.Override = (exe, args) => args.Contains("broken one") ? new Proc.Result { Exit = 1, Err = "boom" } : prev(exe, args);
                w.QueueConvertForTest(jobs3, "txt");
                Check(WaitFor(() => jobs3[1].Done, 20) && jobs3[0].Done && jobs3[0].Error != null && jobs3[1].Error == null, "stuck queue: a file that fails the ordinary way doesn't stop the one behind it", jobs3[0].Error + " / " + jobs3[1].Error);
                Proc.Override = prev;

                // Remove on a running file stops it and frees the slot at once
                string c = Path.Combine(dir, "stuck two.pdf"), d2 = Path.Combine(dir, "last one.pdf"); File.WriteAllText(c, "%PDF"); File.WriteAllText(d2, "%PDF");
                Guard.IdleSeconds = 300;
                var jobs2 = w.ConvertFiles(new[] { c, d2 });
                w.QueueConvertForTest(jobs2, "txt");
                var jc = jobs2[0]; var jd = jobs2[1];
                Check(WaitFor(() => jc.Running, 5), "stuck queue: the second stuck file is running");
                w.RemoveJob(jc);
                Check(!w.ConvertJobsForTest.Contains(jc), "stuck queue: Remove takes a running file off the list");
                Check(WaitFor(() => jd.Done, 20) && jd.Error == null, "stuck queue: and the queue moves on at once", "jd " + jd.Status + " run=" + jd.Running + " | jc " + jc.Status + " run=" + jc.Running + " done=" + jc.Done + " | list " + w.ConvertJobsForTest.Count + " | " + System.IO.Path.GetFileName(jc.Src) + " removed=" + jc.Removed + " cts=" + (jc.Cts != null) + " canceled=" + (jc.Cts != null && jc.Cts.IsCancellationRequested));
            }
            finally { w.Close(); w.Dispose(); }
        }
        finally { hang.Set(); Proc.Override = oldProc; EnginePacks.Override = oldEng; Guard.IdleSeconds = oldIdle; Guard.GraceSeconds = oldGrace; }
    }

    // ------------------------------------------------------------ scanned PDFs, and PDF to Word without Word
    static void ScannedPdfTests()
    {
        string dir = Path.Combine(root, "scan-pdf"); Directory.CreateDirectory(dir);
        string pdf = Path.Combine(dir, "scan.pdf"); File.WriteAllText(pdf, "%PDF-1.4 fake");
        var oldEng = EnginePacks.Override; var oldProc = Proc.Override;
        try
        {
            EnginePacks.Override = e => "fake.exe";
            var plan = Planner.Make("pdf", "docx");
            Check(plan.Ok && plan.Steps.All(x => x.Engine != Eng.Office) && plan.Steps.Any(x => x.Engine == Eng.Gs), "pdf to word: the plan no longer goes through Word");
            string text = "       Suite master plan\r\n\r\n        First paragraph of the plan.\r\n";
            Proc.Override = (exe, args) =>
            {
                int q = args.IndexOf("-sOutputFile=\""); string r = args.Substring(q + 14); string o = r.Substring(0, r.IndexOf('"'));
                File.WriteAllText(o, text);
                return new Proc.Result { Exit = 0 };
            };
            string made = Converter.Run(new ConvertJob { Src = pdf, Target = "docx" }, new ConvertOptions(), null, CancellationToken.None);
            Check(made != null && made.EndsWith(".docx") && File.Exists(made) && new FileInfo(made).Length > 200, "pdf to word: a plain .docx is written", made);
            string head = ""; using (var fs = File.OpenRead(made)) { var bb = new byte[2]; fs.Read(bb, 0, 2); head = System.Text.Encoding.ASCII.GetString(bb); }
            Check(head == "PK", "pdf to word: the file is a real zip-based Word document");

            // a scanned PDF: nothing to take. No empty file, a plain sentence
            foreach (var f in Directory.GetFiles(dir, "scan*.*").Where(f => !f.EndsWith(".pdf"))) File.Delete(f);
            text = " \r\n \f \r\n";
            foreach (var to in new[] { "md", "html", "txt", "docx" })
            {
                string why = null;
                try { Converter.Run(new ConvertJob { Src = pdf, Target = to }, new ConvertOptions(), null, CancellationToken.None); } catch (ConvertError ex) { why = ex.Message; }
                Check(why == "This PDF is scanned images, no text found. Pick Make searchable (OCR) first, then try again.", "scanned pdf: to " + to + " says it is scanned images", why);
                Check(!File.Exists(Path.Combine(dir, "scan." + to)) && !File.Exists(Path.Combine(dir, "scan (converted)." + to)), "scanned pdf: no empty ." + to + " is left behind");
            }
        }
        finally { Proc.Override = oldProc; EnginePacks.Override = oldEng; }
    }

    // ------------------------------------------------------------ the menu on a pasted page link
    static void VideoMenuTests()
    {
        string dir = Path.Combine(root, "vm"); Directory.CreateDirectory(dir);
        var oldEng = EnginePacks.Override; var oldProc = Proc.Override;
        try
        {
            DlStore.Update(l => { l.Clear(); return true; });
            EnginePacks.Override = e => "fake.exe";
            var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false, DlFolder = Path.Combine(dir, "Dl"), VideoQuality = "ask" };
            var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
            w.StartPosition = FormStartPosition.Manual; w.Location = new System.Drawing.Point(-20000, 0); w.Show(); Application.DoEvents();
            try
            {
                Func<List<string>> items = () => w.PageMenuForTest.Items.Cast<ToolStripItem>().Select(i => i.Text).ToList();
                string link = "https://x.com/pingo/status/1890000000000000000/video/1";

                // one video: busy first, then the video first with its qualities and sizes
                w.VideoProbeForTest = (u, a, ct) => { Thread.Sleep(200); return VideoGrab.Parse(Vid("single.json"), "", 0, u); };
                w.AddLinksForTest(link);
                Check(w.PageMenusSeenForTest.Count == 1 && items().Contains("Looking for a video…") && !w.PageMenuForTest.Items.Cast<ToolStripItem>().First(i => i.Text == "Looking for a video…").Enabled, "menu: while it looks, a small busy line shows (and can't be picked)");
                Check(items().Contains("Get the pictures on it") && items().Contains("Download it as a file"), "menu: the older choices are there while it looks");
                Check(WaitFor(() => w.PageMenusSeenForTest.Count == 2, 10), "menu: the answer replaces the busy menu");
                var it = items();
                int iv = it.FindIndex(x => x.StartsWith("Download the video")), ip = it.IndexOf("Get the pictures on it"), ifile = it.IndexOf("Download it as a file");
                Check(iv >= 0 && iv < ip && ip < ifile && it[0].Contains("a clip of the match"), "menu: 'Download the video' comes first, then pictures, then file", string.Join(" | ", it));
                Check(it[iv].Contains("Best") && it[iv].Contains("137 MB") || it[iv].Contains("144") || it[iv].Contains("MB"), "menu: Best shows its size", it[iv]);
                Check(it.Any(x => x.StartsWith("1080p")) && it.Any(x => x.StartsWith("720p")) && it.Any(x => x.StartsWith("480p")) && it.Any(x => x.StartsWith("Audio only (MP3)")), "menu: 1080p, 720p, 480p and Audio only (MP3) are offered", string.Join(" | ", it));
                Check(it.First(x => x.StartsWith("Audio only (MP3)")).Contains("MB"), "menu: sizes show when the page says them");

                // picking 720p adds a video row with that quality
                ((ToolStripMenuItem)w.PageMenuForTest.Items.Cast<ToolStripItem>().First(i => i.Text.StartsWith("720p"))).PerformClick();
                Check(WaitFor(() => DlStore.Load().Count == 1), "menu: picking 720p adds a row");
                var row = DlStore.Load()[0];
                Check(row.Kind == "video" && row.Quality == "720" && row.Url == link && row.Name.Contains("a clip of the match") && row.Index == 0, "menu: the row is a 720p video from that link, named from the post", row.Kind + " " + row.Quality + " " + row.Name);
                DlStore.Update(l => { l.Clear(); return true; });

                // a post with several videos lists each; Download all adds each as an item of the post
                w.PageMenusSeenForTest.Clear();
                w.VideoProbeForTest = (u, a, ct) => VideoGrab.Parse(Vid("multi.json"), "", 0, u);
                w.AddLinksForTest("https://x.com/pingo/status/42");
                Check(WaitFor(() => w.PageMenusSeenForTest.Count == 2, 10), "menu: a post with two videos is read");
                it = items();
                Check(it.Any(x => x.StartsWith("Download all 2 videos")) && it.Count(x => x.StartsWith("Video ")) == 2, "menu: a post with two videos lists each and offers all", string.Join(" | ", it));
                ((ToolStripMenuItem)w.PageMenuForTest.Items.Cast<ToolStripItem>().First(i => i.Text.StartsWith("Download all 2"))).PerformClick();
                Check(WaitFor(() => DlStore.Load().Count == 2), "menu: Download all adds both");
                var two = DlStore.Load();
                Check(two.Select(x => x.Index).OrderBy(x => x).SequenceEqual(new[] { 1, 2 }) && two[0].Batch.Length > 0 && two[0].Batch == two[1].Batch && two[0].Name != two[1].Name, "menu: each is its own item of the post, together as one batch", string.Join(",", two.Select(x => x.Index + ":" + x.Name)));
                DlStore.Update(l => { l.Clear(); return true; });

                // a playlist asks before it queues many
                w.PageMenusSeenForTest.Clear(); int asked = 0;
                w.AskManyForTest = n => { asked = n; return false; };
                w.VideoProbeForTest = (u, a, ct) => VideoGrab.Parse(Vid("playlist.json"), "", 0, u);
                w.AddLinksForTest("https://www.youtube.com/playlist?list=PLabc");
                Check(WaitFor(() => w.PageMenusSeenForTest.Count == 2, 10), "menu: a playlist is read");
                it = items();
                Check(it.Any(x => x.StartsWith("Download all 12 videos")) && it.Any(x => x == "Just the first one"), "menu: a playlist offers all of them or just the first", string.Join(" | ", it));
                ((ToolStripMenuItem)w.PageMenuForTest.Items.Cast<ToolStripItem>().First(i => i.Text.StartsWith("Download all 12"))).PerformClick();
                Thread.Sleep(300);
                Check(asked == 12 && DlStore.Load().Count == 0, "menu: a playlist asks first, and 'no' queues nothing", asked + " " + DlStore.Load().Count);
                w.AskManyForTest = n => true;
                ((ToolStripMenuItem)w.PageMenuForTest.Items.Cast<ToolStripItem>().First(i => i.Text.StartsWith("Download all 12"))).PerformClick();
                Check(WaitFor(() => DlStore.Load().Count == 12), "menu: 'yes' queues all twelve");
                DlStore.Update(l => { l.Clear(); return true; });

                // a pasted video link asks what to take before anything starts (he asked 2026-12-30); Enter or Download takes the one from Settings
                st.VideoQuality = "720"; w.PageMenusSeenForTest.Clear(); int probes = 0;
                w.VideoProbeForTest = (u, a, ct) => { probes++; return VideoGrab.Parse(Vid("multi.json"), "", 0, u); };
                MainWindow.ClipForTest = () => "https://www.youtube.com/watch?v=mZDAC5Sl2hw";
                w.PageMenuForTest = null;
                Check(w.PasteLinks() && WaitFor(() => w.PageMenuForTest != null) && DlStore.Load().Count == 0 && probes == 0, "paste: a YouTube link asks first, nothing starts");
                Check(string.Join("|", items()) == "Download as|Video, best quality|Video, 1080p|Video, 720p|Video, 480p|" + VideoQ.Label("mp3"), "paste: the choices are the qualities and sound only", string.Join("|", items()));
                ((ToolStripMenuItem)w.PageMenuForTest.Items.Cast<ToolStripItem>().First(i => i.Text == VideoQ.Label("mp3"))).PerformClick();
                Check(WaitFor(() => DlStore.Load().Count == 1) && DlStore.Load()[0].Quality == "mp3" && probes == 0, "paste: what was picked is what starts", DlStore.Load().FirstOrDefault()?.Quality);
                DlStore.Update(l => { l.Clear(); return true; });
                w.PageMenuForTest = null; w.PasteLinks(); WaitFor(() => w.PageMenuForTest != null); w.PageMenusSeenForTest.Clear();
                w.AddFromBox();
                Check(WaitFor(() => DlStore.Load().Count == 1), "the Download button starts it without asking");
                Check(!w.OfferQuality(), "the quality picker stays away when no video link is in the box");
                row = DlStore.Load()[0];
                Check(row.Kind == "video" && row.Quality == "720" && probes == 0 && w.PageMenusSeenForTest.Count == 0, "the Download button: in the quality from Settings, with no menu", row.Kind + " " + row.Quality + " " + probes + " " + w.PageMenusSeenForTest.Count);
                DlStore.Update(l => { l.Clear(); return true; });
                w.AddLinksForTest("https://x.com/pingo/status/42");
                Check(WaitFor(() => DlStore.Load().Count == 2) && DlStore.Load().All(x => x.Quality == "720") && w.PageMenusSeenForTest.Count == 0, "paste: a post with two videos brings both, still no menu", DlStore.Load().Count + " " + w.PageMenusSeenForTest.Count);
                DlStore.Update(l => { l.Clear(); return true; });
                asked = 0; w.AskManyForTest = n => { asked = n; return false; };
                w.VideoProbeForTest = (u, a, ct) => VideoGrab.Parse(Vid("playlist.json"), "", 0, u);
                w.AddLinksForTest("https://www.youtube.com/playlist?list=PLabc");
                Check(WaitFor(() => asked == 12, 10) && DlStore.Load().Count == 0, "paste: a long playlist still asks first", asked.ToString());
                w.VideoProbeForTest = (u, a, ct) => VideoGrab.Parse("", Vid("nomedia.err"), 1, u);
                w.AddLinksForTest("https://x.com/pingo/status/98");
                Check(WaitFor(() => w.PageMenusSeenForTest.Count == 1, 10) && items().Contains("Get the pictures on it"), "paste: a post with no video offers its pictures");
                MainWindow.ClipForTest = () => "just some words";
                Check(!w.PasteLinks(), "paste: words are no download"); MainWindow.ClipForTest = null;
                Check(MainWindow.OneVideo("https://youtu.be/abc") && MainWindow.OneVideo("https://www.youtube.com/shorts/abc") && !MainWindow.OneVideo("https://www.youtube.com/@some") && !MainWindow.OneVideo("https://www.youtube.com/playlist?list=x") && !MainWindow.OneVideo("https://notyoutube.com/watch?v=x"), "paste: only one video's own link skips the look");
                st.VideoQuality = "ask"; w.AskManyForTest = n => true;

                // no video, sign-in, DRM: a plain sentence, and the older choices stay
                foreach (var (name, err, want) in new[] { ("none", Vid("nomedia.err"), "This post has no video."), ("signin", Vid("signin.err"), "wants you signed in"), ("drm", Vid("drm.err"), "protected (DRM)") })
                {
                    w.PageMenusSeenForTest.Clear();
                    w.VideoProbeForTest = (u, a, ct) => VideoGrab.Parse("", err, 1, u);
                    w.AddLinksForTest("https://x.com/pingo/status/99");
                    Check(WaitFor(() => w.PageMenusSeenForTest.Count == 2, 10), "menu: " + name + " answers");
                    it = items();
                    Check(it.Any(x => x.Contains(want)) && !it.Any(x => x.StartsWith("Download the video")) && it.Contains("Download it as a file"), "menu: " + name + " says it plainly and keeps the file choice", string.Join(" | ", it));
                }

                // the same box for a plain page that has no media at all
                w.PageMenusSeenForTest.Clear();
                w.VideoProbeForTest = (u, a, ct) => VideoGrab.Parse("", Vid("unsupported.err"), 1, u);
                w.AddLinksForTest("https://example.com/blog/post");
                Check(WaitFor(() => w.PageMenusSeenForTest.Count == 2, 10) && items().Contains("Get the pictures on it"), "menu: an ordinary page still offers pictures and file");

                // the probe is cancelled when he picks something while it looks
                w.PageMenusSeenForTest.Clear(); bool sawCancel = false;
                w.VideoProbeForTest = (u, a, ct) => { for (int i = 0; i < 100 && !ct.IsCancellationRequested; i++) Thread.Sleep(30); sawCancel = ct.IsCancellationRequested; ct.ThrowIfCancellationRequested(); return null; };
                w.AddLinksForTest("https://example.com/slow");
                ((ToolStripMenuItem)w.PageMenuForTest.Items.Cast<ToolStripItem>().First(i => i.Text == "Get the pictures on it")).PerformClick();
                Check(WaitFor(() => sawCancel, 6) && w.PageMenusSeenForTest.Count == 1, "menu: choosing something while it looks stops the look, and no second menu opens");
                WaitFor(() => DlStore.Load().Count == 1); DlStore.Update(l => { l.Clear(); return true; });

                // no engine yet: a video site offers it (size and licence are asked on click); another page doesn't mention it
                EnginePacks.Override = e => e == Eng.YtDlp ? "" : "fake.exe";
                w.VideoProbeForTest = null; w.PageMenusSeenForTest.Clear();
                w.AddLinksForTest("https://x.com/pingo/status/1/video/1");
                Check(items().Any(x => x.StartsWith("Get Video sites")), "menu: no yt-dlp on a video site offers to get it", string.Join(" | ", items()));
                w.AddLinksForTest("https://example.com/blog/post");
                Check(!items().Any(x => x.Contains("Video")), "menu: no yt-dlp on another page keeps the old menu");
                EnginePacks.Override = e => "fake.exe";

                // Settings: send video links to Pour
                st.VideoLinks = "pour"; w.PourFindForTest = () => @"C:\Pour\Pour.exe"; w.PageMenusSeenForTest.Clear();
                w.AddLinksForTest("https://www.youtube.com/watch?v=abc");
                Check(w.PourSentForTest == "https://www.youtube.com/watch?v=abc" && w.PageMenusSeenForTest.Count == 0 && DlStore.Load().Count == 0, "setting: Send to Pour hands the link to Pour and starts no video", w.PourSentForTest);
                st.VideoLinks = "refill"; w.PourSentForTest = null; w.VideoProbeForTest = (u, a, ct) => VideoGrab.Parse(Vid("single.json"), "", 0, u);
                w.PageMenusSeenForTest.Clear(); w.AddLinksForTest("https://www.youtube.com/watch?v=abc");
                Check(WaitFor(() => w.PageMenusSeenForTest.Count == 2, 10) && w.PourSentForTest == null, "setting: Download in Refill (the default) offers the video here");
                Check(new Settings().VideoLinks == "refill", "setting: the default is Download in Refill");
            }
            finally { w.Close(); w.Dispose(); }
        }
        finally { Proc.Override = oldProc; EnginePacks.Override = oldEng; DlStore.Update(l => { l.Clear(); return true; }); }
    }

    // ------------------------------------------------------------ popups: one door, grouped
    static DlItem NItem(int n, string state = "done", string batch = "", string parent = "")
        => new DlItem { Id = "n" + n, Name = "file" + n + ".zip", State = state, Size = 1_000_000, Path = @"C:\Dl\file" + n + ".zip", Dir = @"C:\Dl", Error = state == "error" ? "The server said no." : "", Batch = batch, Parent = parent, Source = "" };

    static void NotifierTests()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        string mode = "summary";
        var shown = new List<PopupItem>();
        var retried = new List<string>(); var focus = new List<string>(); var folders = new List<string>();
        bool open = false;
        var n = new Notifier { UseTimer = false, Clock = () => now, Mode = () => mode, Show = p => shown.Add(p), BatchOpen = k => open, GalleryDir = () => @"C:\Gallery" };
        n.Do = new Notifier.Doors { Retry = ids => { retried.AddRange(ids); return null; }, ShowDownloads = ids => focus.AddRange(ids), ShowInFolder = p => folders.Add(p), WhereNow = p => p };
        Action<double> later = s => { now = now.AddSeconds(s); n.Tick(); };

        // 21 fast finishes: one popup
        for (int i = 1; i <= 21; i++) { n.Download(NItem(i)); now = now.AddMilliseconds(300); }
        Check(shown.Count == 0, "popups: nothing shows while files are still finishing");
        later(6);
        Check(shown.Count == 1 && shown[0].Title == "21 files downloaded", "popups: 21 fast finishes give one popup", shown.Count + " " + shown.FirstOrDefault()?.Title);
        Check(shown[0].Buttons.Any(b => b.label == "Open folder") && !shown[0].Buttons.Any(b => b.label == "Retry failed"), "popups: the summary has Open folder, and no Retry when nothing failed");
        shown[0].Buttons.First(b => b.label == "Open folder").act();
        Check(folders.Count == 1 && folders[0] == @"C:\Dl", "popups: Open folder opens where the files went", string.Join(",", folders));
        shown[0].OnClick();
        Check(focus.Count == 21, "popups: clicking the popup opens Downloads narrowed to that batch", focus.Count + "");
        shown.Clear(); focus.Clear();

        // a batch (pasted together): one popup when its last item ends, however slowly they came
        open = true;
        for (int i = 1; i <= 5; i++) { n.Download(NItem(i, "done", "B1")); later(30); }
        Check(shown.Count == 0, "popups: a batch waits while one of its items is still going");
        open = false; later(1);
        Check(shown.Count == 1 && shown[0].Title == "5 files downloaded", "popups: a batch gives one popup when its last item ends", shown.Count + " " + shown.FirstOrDefault()?.Title);
        shown.Clear();
        open = true; n.Download(NItem(1, "done", "B2")); later(700);
        Check(shown.Count == 1, "popups: a batch that went silent is shown anyway (never held for ever)");
        open = false; shown.Clear();

        // a failure is named
        for (int i = 1; i <= 20; i++) n.Download(NItem(i));
        n.Download(NItem(21, "error")); n.Download(new DlItem { Id = "z", Name = "name.zip", State = "error", Error = "The server said no.", Dir = @"C:\Dl" });
        later(6);
        Check(shown.Count == 1 && shown[0].Title == "20 downloaded, 2 failed", "popups: several failures are counted", shown.FirstOrDefault()?.Title);
        shown.Clear();
        for (int i = 1; i <= 20; i++) n.Download(NItem(i));
        n.Download(new DlItem { Id = "z", Name = "name.zip", State = "error", Error = "The server said no.", Dir = @"C:\Dl" });
        later(6);
        Check(shown.Count == 1 && shown[0].Title == "20 downloaded, 1 failed: name.zip", "popups: one failure is named in the same popup", shown.FirstOrDefault()?.Title);
        Check(shown[0].Sub == "The server said no." && shown[0].Buttons.Any(b => b.label == "Open folder") && shown[0].Buttons.Any(b => b.label == "Retry failed"), "popups: it says why, and has Open folder and Retry failed");
        var res = shown[0].Buttons.First(b => b.label == "Retry failed").act();
        Check(retried.SequenceEqual(new[] { "z" }) && res == "Trying again", "popups: Retry failed retries only the failed ones", string.Join(",", retried));
        shown.Clear(); retried.Clear();
        for (int i = 1; i <= 3; i++) n.Download(NItem(i, "error"));
        later(6);
        Check(shown.Count == 1 && shown[0].Title == "3 failed", "popups: only failures say '3 failed'", shown.FirstOrDefault()?.Title);
        shown.Clear();

        // a single file keeps its own popup
        n.Download(NItem(1)); later(6);
        Check(shown.Count == 1 && shown[0].Title == "Downloaded file1.zip" && shown[0].Buttons.Select(b => b.label).SequenceEqual(new[] { "Open", "Show" }), "popups: one file gets its own popup, with Open and Show", shown.FirstOrDefault()?.Title);
        shown.Clear();
        n.Download(NItem(2, "error")); later(6);
        Check(shown.Count == 1 && shown[0].Title == "Couldn't download file2.zip" && shown[0].Buttons.Any(b => b.label == "Retry"), "popups: one failed file gets its own popup with Retry");
        shown.Clear();

        // a slow trickle splits into sensible groups
        n.Download(NItem(1)); later(2); n.Download(NItem(2)); later(8);           // a pair, then a gap
        n.Download(NItem(3)); later(8);                                            // one on its own
        n.Download(NItem(4)); later(1); n.Download(NItem(5)); later(1); n.Download(NItem(6)); later(8);   // a trio
        Check(shown.Select(s => s.Title).SequenceEqual(new[] { "2 files downloaded", "Downloaded file3.zip", "3 files downloaded" }), "popups: a slow trickle splits into groups of the ones that finished together", string.Join(" | ", shown.Select(s => s.Title)));
        shown.Clear();
        for (int i = 1; i <= 12; i++) { n.Download(NItem(i)); later(3); }       // a steady stream: never held past the cap
        Check(shown.Count >= 1 && shown.Sum(s => s.Title.Split(' ')[0] == "Downloaded" ? 1 : int.Parse(s.Title.Split(' ')[0])) + 0 <= 12, "popups: a steady stream is cut into popups, not held for ever", string.Join(" | ", shown.Select(s => s.Title)));
        n.Flush(); shown.Clear();

        // Each file / Off
        mode = "each";
        for (int i = 1; i <= 5; i++) n.Download(NItem(i));
        Check(shown.Count == 5 && shown.All(s => s.Title.StartsWith("Downloaded file")), "popups: Each file gives one popup per file, at once", shown.Count + "");
        shown.Clear(); mode = "off";
        for (int i = 1; i <= 5; i++) n.Download(NItem(i)); n.Download(NItem(9, "error")); later(30); n.Flush();
        Check(shown.Count == 0, "popups: Off gives none");
        mode = "summary";

        // closing never loses a held popup; everything else comes through the same door
        n.Download(NItem(1)); n.Download(NItem(2));
        Check(shown.Count == 0 && n.Waiting == 1, "popups: two files are held for company");
        n.Flush();
        Check(shown.Count == 1 && shown[0].Title == "2 files downloaded" && n.Waiting == 0, "popups: Flush (the window closes, Refill exits) shows what is held");
        n.Download(NItem(7)); n.Download(NItem(8));
        var held = n.DropHeld();
        Check(held.SequenceEqual(new[] { "n7", "n8" }) && n.Waiting == 0 && shown.Count == 1, "popups: on exit what is held is handed back (to be told again next start), not lost", string.Join(",", held));
        DlStore.Update(l => { l.Clear(); l.Add(NItem(7)); l[0].Told = "done"; return true; });
        Downloads.Untell(new[] { "n7" });
        Check(DlStore.Load()[0].Told == "" && Downloads.TakeUntold().Count == 1, "popups: a handed-back download is told about at the next start");
        DlStore.Update(l => { l.Clear(); return true; });
        shown.Clear(); mode = "off";
        n.Raise(new PopupItem { Title = "Video link copied" });
        Check(shown.Count == 1, "popups: anything that isn't a download result comes through the same door, Off or not");
        mode = "summary";

        // gallery pictures
        shown.Clear();
        var gi = Enumerable.Range(1, 4).Select(i => { var x = NItem(i); x.Dir = @"C:\Gallery\Set"; return x; }).ToList();
        foreach (var x in gi) n.Download(x);
        later(6);
        Check(shown.Count == 1 && shown[0].Title == "4 pictures downloaded", "popups: pictures from a gallery say pictures", shown.FirstOrDefault()?.Title);

        // a long title never gets cut by the buttons: they drop under the text
        var longP = new PopupItem { Title = "20 downloaded, 1 failed: name.zip", Sub = "The server said no." };
        longP.Buttons.Add(("Open folder", true, () => null)); longP.Buttons.Add(("Retry failed", false, () => null));
        var shortP = new PopupItem { Title = "Downloaded a.zip", Sub = "1 MB" };
        shortP.Buttons.Add(("Open", true, () => null)); shortP.Buttons.Add(("Show", false, () => null));
        using (var pl = new Popup(longP, null)) using (var ps = new Popup(shortP, null))
            Check(pl.StackedForTest && pl.ClientSize.Height > ps.ClientSize.Height && !ps.StackedForTest, "popups: a title too long to sit beside its buttons puts them on a row below, so the failed file's name is shown whole", pl.ClientSize.Height + " vs " + ps.ClientSize.Height);

        // the setting
        var s0 = new Settings();
        Check(s0.DlNotifyMode == "summary", "notify setting: the default is One summary");
        string ini = Path.Combine(root, "notify.ini");
        var s1 = new Settings { DlNotifyMode = "each", VideoLinks = "pour" }; s1.Save(ini);
        var s2 = Settings.Load(ini);
        Check(s2.DlNotifyMode == "each" && s2.VideoLinks == "pour" && s2.DlNotify, "notify setting: Each file and Send to Pour round trip");
        var s3 = new Settings { DlNotifyMode = "off" }; s3.Save(ini);
        var s4 = Settings.Load(ini);
        Check(s4.DlNotifyMode == "off" && !s4.DlNotify, "notify setting: Off round trips");
        File.WriteAllText(ini, "dlnotify=0\n");
        Check(Settings.Load(ini).DlNotifyMode == "off", "notify setting: an older file with the popup switch off stays Off");

        // Downloads opened from a popup
        var ids = new[] { "n1", "n2" };
        DlFocus.Add(ids);
        Check(DlFocus.Take().SequenceEqual(ids) && DlFocus.Take().Count == 0, "popups: the ids go to the window once");
    }


    // pictures for the hand check: the menu for each kind of page, the Downloads rows and a popup (the live screen may be off, so they are drawn straight to bitmaps)
    static int RenderVideo(string outDir)
    {
        Directory.CreateDirectory(outDir);
        dl = Path.Combine(root, "Downloads"); files = Path.Combine(root, "Files"); data = Path.Combine(root, "AppData");
        Directory.CreateDirectory(dl); Directory.CreateDirectory(files); Directory.CreateDirectory(data);
        Paths.DataDir = data;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var oldEng = EnginePacks.Override;
        try
        {
            EnginePacks.Override = e => "fake.exe";
            var st = new Settings { FilesRoot = files, WatchDownloads = false };
            var w = new MainWindow(st, new History(Path.Combine(data, "h.log")), new Snapshot(Path.Combine(data, "s.txt"))) { forTest = true };
            w.StartPosition = FormStartPosition.Manual; w.Location = new System.Drawing.Point(-20000, 0); w.Show(); Application.DoEvents();
            var cases = new (string name, string url, Func<string, VideoInfo> info)[]
            {
                ("menu-single", "https://x.com/pingo/status/1890000000000000000/video/1", u => VideoGrab.Parse(Vid("single.json"), "", 0, u)),
                ("menu-two-videos", "https://x.com/pingo/status/42", u => VideoGrab.Parse(Vid("multi.json"), "", 0, u)),
                ("menu-playlist", "https://www.youtube.com/playlist?list=PLabc", u => VideoGrab.Parse(Vid("playlist.json"), "", 0, u)),
                ("menu-signin", "https://x.com/pingo/status/99", u => VideoGrab.Parse("", Vid("signin.err"), 1, u)),
                ("menu-no-video", "https://x.com/pingo/status/98", u => VideoGrab.Parse("", Vid("nomedia.err"), 1, u)),
            };
            foreach (var c in cases)
            {
                w.PageMenusSeenForTest.Clear();
                var cc = c;
                w.VideoProbeForTest = (u, a, ct) => cc.info(u);
                w.AddLinksForTest(c.url);
                WaitFor(() => w.PageMenusSeenForTest.Count == 2, 10);
                foreach (var theme in new[] { "dark", "oled" })
                {
                    Theme.SetMode(theme == "oled" ? ThemeMode.Oled : ThemeMode.Dark);
                    using (var b = KitMenu.RenderForTest(w.PageMenuForTest, 1, 1)) b.Save(Path.Combine(outDir, c.name + "-" + theme + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                Theme.SetMode(ThemeMode.Dark);
            }
            DlStore.Update(l => { l.Clear(); return true; });
            var now = DateTime.UtcNow;
            var rows = new List<DlItem>
            {
                new DlItem { Id = "v1", Kind = "video", Quality = "1080", Name = "Pingo - a clip of the match", State = "active", Size = 144000000, Have = 61000000, Speed = 7300000, Eta = 11, Source = "x.com", Added = now },
                new DlItem { Id = "v2", Kind = "video", Quality = "mp3", Name = "Lofi stream - set 4", State = "active", Source = "youtube.com", Added = now },
                new DlItem { Id = "v3", Kind = "video", Quality = "720", Name = "Pingo - two angles 2", State = "waiting", Source = "x.com", Added = now },
                new DlItem { Id = "v4", Kind = "video", Quality = "best", Name = "Pingo - a clip of the match", State = "done", Size = 144000000, Finished = now.AddMinutes(-2), Source = "x.com", Path = Path.Combine(files, "Pingo - a clip of the match.mp4") },
                new DlItem { Id = "v5", Kind = "video", Quality = "best", Name = "Private post", State = "error", Error = "x.com wants you signed in. Use the browser extension, so Refill can use your sign-in.", Source = "x.com", Added = now.AddMinutes(-4) },
                new DlItem { Id = "v6", Kind = "video", Quality = "best", Name = "Concert", State = "error", Error = "Needs the Video sites engine. Pick Get the engine.", Need = "video", Source = "youtube.com", Added = now.AddMinutes(-5) },
            };
            var wd = new MainWindow(st, new History(Path.Combine(data, "h2.log")), new Snapshot(Path.Combine(data, "s2.txt"))) { forTest = true, DownloadsForTest = true, SampleDownloadsForTest = rows };
            Shot(wd, 1, Path.Combine(outDir, "downloads-video-rows.png"), true, () => { });

            // the popups
            var items = new List<PopupItem>();
            var n = new Notifier { UseTimer = false, Show = p => items.Add(p), Mode = () => "summary", BatchOpen = k => false, GalleryDir = () => @"C:\Gallery" };
            n.Do = new Notifier.Doors { Retry = ids => null, ShowDownloads = ids => { }, ShowInFolder = p => { }, WhereNow = p => p };
            var t0 = DateTime.UtcNow; n.Clock = () => t0;
            for (int i = 1; i <= 20; i++) n.Download(NItem(i));
            n.Download(new DlItem { Id = "z", Name = "name.zip", State = "error", Error = "The server said no.", Dir = @"C:\Dl" });
            n.Clock = () => t0.AddSeconds(30); n.Tick();
            for (int i = 1; i <= 21; i++) n.Download(NItem(100 + i));
            n.Clock = () => t0.AddSeconds(90); n.Tick();
            int k2 = 0;
            foreach (var it in items)
                using (var pop = new Popup(it, null))
                {
                    pop.StartPosition = FormStartPosition.Manual; pop.Location = new System.Drawing.Point(-20000, 0); pop.Show(); pop.ArmNowForTest();
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                    using (var b = new Bitmap(pop.Width, pop.Height)) { pop.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(outDir, "popup-" + (++k2) + ".png"), System.Drawing.Imaging.ImageFormat.Png); }
                }
            w.Close();
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally { EnginePacks.Override = oldEng; try { Directory.Delete(root, true); } catch { } }
    }


    // hand check on a real PC (never part of the suite): the real yt-dlp and ffmpeg, a real link. args: link, quality, output folder
    static int HandVideo(string url, string quality, string outDir)
    {
        Directory.CreateDirectory(outDir);
        Paths.DataDir = Path.Combine(root, "AppData"); Directory.CreateDirectory(Paths.DataDir);
        Console.WriteLine("yt-dlp: " + (VideoGrab.Exe ?? "(none)") + "   ffmpeg: " + (EnginePacks.Find(Eng.Ffmpeg) ?? "(none)"));
        var info = VideoGrab.Probe(url, null, CancellationToken.None, 60000);
        Console.WriteLine("probe: " + info.Status + " | " + info.Title + " | " + info.Message + " | items " + (info.Items?.Count ?? 0));
        if (info.Items != null) foreach (var i in info.Items) Console.WriteLine("  item " + i.Index + ": " + i.Title + " " + i.MaxHeight + "p, best " + i.SizeFor("best") + " B, mp3 " + i.SizeFor("mp3") + " B");
        if (!info.Found) return 2;
        var st = new Settings { DlFolder = outDir };
        var r = Downloads.Add(st, new DlRequest { Url = url, Mode = "video", Quality = quality, Title = info.Items[0].Title, Dir = outDir });
        if (r.Error != null) { Console.WriteLine("add: " + r.Error); return 3; }
        var t0 = DateTime.UtcNow; string lastLine = "";
        while ((DateTime.UtcNow - t0).TotalSeconds < 240)
        {
            VideoQueue.Pump(st);
            var it = DlStore.Load().FirstOrDefault(x => x.Id == r.Item.Id);
            if (it == null) break;
            string line = it.State + " " + Downloads.Describe(it);
            if (line != lastLine) { Console.WriteLine("  " + line); lastLine = line; }
            if (it.State == "done" || it.State == "error") { Console.WriteLine("final: " + it.State + " " + it.Path + " " + it.Size + " B " + it.Error); return it.State == "done" ? 0 : 4; }
            Thread.Sleep(500);
        }
        return 5;
    }


    // Send to Pour 1.14: the link goes through Pour's local door as a job (a fake door here, no real Pour)
    static void PourDoorTests()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        string gotHead = null, gotBody = null; string reply = "{\"ok\":true,\"id\":\"j1\"}"; int status = 200; int hits = 0;
        var server = Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    using (var c = l.AcceptTcpClient())
                    using (var ns = c.GetStream())
                    {
                        var buf = new byte[8192]; int n = 0; string text = "";
                        while (true)
                        {
                            int r = ns.Read(buf, n, buf.Length - n); if (r <= 0) break; n += r; text = System.Text.Encoding.UTF8.GetString(buf, 0, n);
                            int he = text.IndexOf("\r\n\r\n"); if (he < 0) continue;
                            var m = System.Text.RegularExpressions.Regex.Match(text, "Content-Length: (\\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            if (text.Length - he - 4 >= (m.Success ? int.Parse(m.Groups[1].Value) : 0)) break;
                        }
                        Interlocked.Increment(ref hits);
                        gotHead = text.Substring(0, Math.Max(0, text.IndexOf("\r\n\r\n"))); gotBody = text.Substring(Math.Min(text.Length, text.IndexOf("\r\n\r\n") + 4));
                        byte[] b = System.Text.Encoding.UTF8.GetBytes(reply);
                        byte[] h = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " X\r\nContent-Type: application/json\r\nContent-Length: " + b.Length + "\r\nConnection: close\r\n\r\n");
                        ns.Write(h, 0, h.Length); ns.Write(b, 0, b.Length);
                    }
                }
            }
            catch { }
        });
        try
        {
            string link = "https://www.youtube.com/watch?v=abc";
            Check(PourLink.GrabAt(link, port, "tok123"), "pour door: a paired Pour takes the link");
            var body = MiniJson.Parse(gotBody) as Dictionary<string, object>;
            Check(gotHead.StartsWith("POST /grab") && gotHead.IndexOf("X-Pour-Token: tok123", StringComparison.OrdinalIgnoreCase) > 0 && !gotHead.Contains("Origin:"), "pour door: POST /grab with the pairing code and no web Origin", gotHead);
            Check(MiniJson.Str(body, "page") == link && MiniJson.Str(body, "kind") == "page" && MiniJson.Str(body, "as") == "mp4" && MiniJson.Str(body, "quality") == "best", "pour door: the page, as a page grab, MP4 at the best quality", gotBody);
            Check(PourLink.GrabAt(link, port, "tok123", 2500, "mp3") && MiniJson.Str(MiniJson.Parse(gotBody) as Dictionary<string, object>, "as") == "mp3", "pour door: audio only asks for MP3");
            int before = hits;
            Check(!PourLink.GrabAt(link, port, ""), "pour door: no pairing code (door off) means no request at all");
            Check(hits == before, "pour door: nothing was sent without a pairing code");
            status = 401; reply = "{\"ok\":false,\"error\":\"Wrong pairing code.\"}";
            Check(!PourLink.GrabAt(link, port, "wrong"), "pour door: a wrong pairing code is a plain no");
            status = 200; reply = "{\"ok\":false,\"error\":\"Pour couldn't take that one.\"}";
            Check(!PourLink.GrabAt(link, port, "tok123"), "pour door: Pour saying no is a no");
        }
        finally { l.Stop(); }
        var closed = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); closed.Start(); int dead = ((System.Net.IPEndPoint)closed.LocalEndpoint).Port; closed.Stop();
        Check(!PourLink.GrabAt("https://x.com/a/status/1", dead, "tok123", 1500), "pour door: Pour not running is a quick no, never a hang");

        // Pour's own settings decide the port and code: the door must be on (webext=1)
        string dir = Path.Combine(root, "pour-door"); Directory.CreateDirectory(dir);
        string old = Environment.GetEnvironmentVariable("POUR_DATA"); Environment.SetEnvironmentVariable("POUR_DATA", dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "settings.ini"), "webext=1\r\nwebport=18999\r\nwebtoken=abc\r\n");
            PourLink.Read(out int p1, out string t1);
            Check(p1 == 18999 && t1 == "abc", "pour door: port and code are read from Pour's settings");
            File.WriteAllText(Path.Combine(dir, "settings.ini"), "webext=0\r\nwebport=18999\r\nwebtoken=abc\r\n");
            PourLink.Read(out int p2, out string t2);
            Check(t2 == "", "pour door: the door switched off in Pour gives no code (so Refill falls back to opening Pour)");
        }
        finally { Environment.SetEnvironmentVariable("POUR_DATA", old); }
    }

    static void VideoTests()
    {
        Run("video: what a page offers, arguments, progress, cookies", VideoParseTests);
        Run("video: a faked yt-dlp run, errors, cancel, pause, no overwrite", VideoQueueTests);
        Run("helpers: the watchdog stops a quiet program and its children", WatchdogTests);
        Run("queues: a stuck file never holds the Convert queue", StuckQueueTests);
        Run("converter: scanned PDFs and PDF to Word without Word", ScannedPdfTests);
        Run("video: the menu on a pasted page link", VideoMenuTests);
        Run("popups: one door, grouped, with the setting", NotifierTests);
        Run("send to Pour: through Pour 1.14's door", PourDoorTests);
    }
}
