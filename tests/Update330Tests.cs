using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Refill;

// 3.3.0: the update inside Refill. The release, the exes and the folders are all made up; the exes are tiny programs built
// here that only call themselves Refill, so nothing reaches GitHub, Windows' own entries or the Refill that is really running.
static partial class Test
{
    static readonly Dictionary<string, byte[]> madeUpExes = new Dictionary<string, byte[]>();
    // does: good (says it opened, stays a little), bad (leaves at once), hang (never says anything), wreck (spoils the settings, then leaves)
    static byte[] MadeUpRefill(string version, string does, string product = "Refill")
    {
        string key = version + does + product; if (madeUpExes.TryGetValue(key, out var have)) return have;
        string dir = Path.Combine(root, "made-up-exe-" + madeUpExes.Count); Directory.CreateDirectory(dir);
        string cs = Path.Combine(dir, "a.cs"), exe = Path.Combine(dir, "Refill.exe");
        File.WriteAllText(cs, @"using System; using System.IO; using System.Threading; using System.Reflection;
[assembly: AssemblyVersion(""" + version + @""")] [assembly: AssemblyFileVersion(""" + version + @""")] [assembly: AssemblyProduct(""" + product + @""")]
static class P { static int Main(string[] a) {
  string d = Environment.GetEnvironmentVariable(""REFILL_DATA""), v = """ + version + @""", does = """ + does + @""";
  File.AppendAllText(Path.Combine(d, ""started.test""), v + "" "" + string.Join("" "", a) + ""\n"");
  if (does == ""bad"") return 3;
  if (does == ""wreck"") { File.Delete(Path.Combine(d, ""history.log"")); File.WriteAllText(Path.Combine(d, ""settings.ini""), ""spoiled""); return 3; }
  if (does == ""hang"") { Thread.Sleep(60000); return 0; }
  if (File.Exists(Path.Combine(d, ""update\\job.txt""))) File.WriteAllText(Path.Combine(d, ""update\\opened.txt""), v);
  Thread.Sleep(1500); return 0; } }");
        string csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
        using (var p = Process.Start(new ProcessStartInfo(csc, "/nologo /target:winexe /out:\"" + exe + "\" \"" + cs + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) { string said = p.StandardOutput.ReadToEnd(); p.WaitForExit(); if (p.ExitCode != 0) throw new Exception(said); }
        return madeUpExes[key] = File.ReadAllBytes(exe);
    }
    static byte[] MadeUpZip(byte[] exe, params (string name, string text)[] more)
    {
        using (var ms = new MemoryStream())
        {
            using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                void Add(string n, byte[] b) { using (var s = z.CreateEntry(n).Open()) s.Write(b, 0, b.Length); }
                if (exe != null) Add("Refill/Refill.exe", exe);
                Add("Refill/Refill.exe.config", Encoding.UTF8.GetBytes("<configuration><!-- new --></configuration>")); Add("Refill/README.txt", Encoding.UTF8.GetBytes("new readme"));
                foreach (var m in more) Add(m.name, Encoding.UTF8.GetBytes(m.text));
            }
            return ms.ToArray();
        }
    }
    static string ShaOf(byte[] b) { using (var s = SHA256.Create()) return string.Concat(s.ComputeHash(b).Select(x => x.ToString("x2"))); }

    static readonly List<string> askedFor = new List<string>();
    // cut: the connection ends that many bytes early
    static void MadeUpRelease(string v, byte[] zip, string sum = null, int cut = 0, bool saysLength = true, Action midway = null)
    {
        askedFor.Clear();
        Updater.Web = (url, ct) =>
        {
            askedFor.Add(url);
            if (url == Updater.ZipUrl(v) + ".sha256") { var b = Encoding.ASCII.GetBytes(sum ?? ShaOf(zip) + "  Refill-" + v + ".zip\r\n"); return (new MemoryStream(b), b.Length, null); }
            if (url != Updater.ZipUrl(v)) throw new Exception("askedFor for " + url);
            Stream body = new MemoryStream(zip, 0, zip.Length - cut); if (midway != null) body = new Slow(body, midway);
            return (body, saysLength ? zip.Length : -1, null);
        };
    }
    sealed class Slow : Stream
    {
        readonly Stream s; readonly Action midway; int reads; public Slow(Stream s, Action midway) { this.s = s; this.midway = midway; }
        public override int Read(byte[] b, int o, int n) { if (++reads == 2) midway(); return s.Read(b, o, Math.Min(n, 1000)); }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false; public override long Length => s.Length; public override long Position { get => s.Position; set { } }
        public override void Flush() { } public override long Seek(long a, SeekOrigin b) => 0; public override void SetLength(long v) { } public override void Write(byte[] b, int o, int n) { }
    }

    // a data folder with settings and history, and a made-up Refill 3.3.0 in a folder of its own
    static string UpdateHome(string name, out string exe, string file = "Refill.exe")
    {
        string dir = Path.Combine(root, "update-" + name), app = Path.Combine(dir, "My Refill & more"); Paths.DataDir = Path.Combine(dir, "data");
        Directory.CreateDirectory(app); Directory.CreateDirectory(Paths.DataDir);
        exe = Path.Combine(app, file);
        File.WriteAllBytes(exe, MadeUpRefill("3.3.0", "good")); File.WriteAllText(exe + ".config", "<configuration><!-- old --></configuration>"); File.WriteAllText(Path.Combine(app, "README.txt"), "old readme"); File.WriteAllText(Path.Combine(app, "my own notes.txt"), "mine");
        File.WriteAllText(Paths.SettingsFile, "files=C:\\Mine\n"); File.WriteAllText(Paths.HistoryFile, "line one\nline two\n"); File.WriteAllText(Path.Combine(Paths.DataDir, "downloads.jsonl"), "{\"id\":\"a\"}\n");
        return dir;
    }
    static void UpdateSet(Action act)
    {
        string was = Paths.DataDir; var web = Updater.Web;
        Updater.InTempForTest = true;
        try { act(); }
        finally { Paths.DataDir = was; Updater.Web = web; Updater.InTempForTest = false; Updater.FreeForTest = null; }
    }

    static void UpdateGet330() => UpdateSet(() =>
    {
        var none = CancellationToken.None;
        string dir = UpdateHome("get", out string exe), appDir = Path.GetDirectoryName(exe);
        string Folder() => string.Join("|", Directory.GetFiles(appDir).OrderBy(x => x).Select(f => Path.GetFileName(f) + ShaOf(File.ReadAllBytes(f))));
        string before = Folder(); byte[] exe34 = MadeUpRefill("3.4.0", "good"), zip = MadeUpZip(exe34);
        string Try(string v = "3.4.0") => Updater.Get(v, "3.3.0", exe, null, none);
        void Not(string what, string err, string says)
        {
            Check(err != null && err.Contains(says) && Updater.Ready("3.3.0") == null && Folder() == before && !Directory.GetFiles(Updater.Dir, "*.part").Any(), "update: " + what + " is thrown away and nothing changes", err ?? "it went in");
        }

        MadeUpRelease("3.4.0", zip, cut: 500); Not("a download cut halfway", Try(), "stopped halfway");
        MadeUpRelease("3.4.0", zip, cut: 500, saysLength: false); Not("one cut halfway without a length", Try(), "damaged");
        var hurt = (byte[])zip.Clone(); hurt[hurt.Length / 2] ^= 0x55; MadeUpRelease("3.4.0", hurt, ShaOf(zip) + "  Refill-3.4.0.zip"); Not("a damaged file", Try(), "damaged");
        MadeUpRelease("3.4.0", zip, "not a sum"); Not("a check file that isn't one", Try(), "check file");
        MadeUpRelease("3.4.0", zip, ShaOf(zip) + "  Refill-3.5.0.zip"); Not("a check file for another version", Try(), "check file");
        var other = MadeUpZip(MadeUpRefill("3.4.0", "good", "Something else")); MadeUpRelease("3.4.0", other); Not("another program", Try(), "isn't the Refill");
        var wrong = MadeUpZip(MadeUpRefill("3.2.0", "good")); MadeUpRelease("3.4.0", wrong); Not("an older Refill under a new name", Try(), "isn't the Refill");
        var empty = MadeUpZip(null); MadeUpRelease("3.4.0", empty); Not("a zip without Refill in it", Try(), "doesn't have Refill");
        var half = MadeUpZip(exe34.Take(exe34.Length / 3).ToArray()); MadeUpRelease("3.4.0", half); Not("a cut exe in a whole zip", Try(), "isn't the Refill");
        var web = Encoding.ASCII.GetBytes("<html>sign in to this wifi</html>"); MadeUpRelease("3.4.0", web); Not("a web page in its place", Try(), "");
        Updater.Web = (u, ct) => throw new System.Net.WebException("x", System.Net.WebExceptionStatus.NameResolutionFailure); Not("no internet", Try(), "No internet");
        Updater.FreeForTest = d => 1000; MadeUpRelease("3.4.0", zip); Not("a full drive", Try(), "drive is full"); Updater.FreeForTest = null;
        using (var cts = new CancellationTokenSource()) { MadeUpRelease("3.4.0", zip, midway: cts.Cancel); string err = Updater.Get("3.4.0", "3.3.0", exe, null, cts.Token); Check(err == "" && Updater.Ready("3.3.0") == null && !Directory.GetFiles(Updater.Dir, "*.part").Any(), "update: Cancel stops it and leaves nothing", err ?? "null"); }
        askedFor.Clear(); Check(Try("3.3.0") != null && Try("3.2.9") != null && Try("3.4.0/../../x") != null && askedFor.Count == 0, "update: the same, an older or an odd version isn't even askedFor for");

        var climb = MadeUpZip(exe34, ("../../evil.exe", "x"), ("Refill/other.exe", "x")); MadeUpRelease("3.4.0", climb);
        var seen = new List<int>(); string inside = null;
        MadeUpRelease("3.4.0", climb, midway: () => inside = Updater.Get("3.4.0", "3.3.0", exe, null, none));
        string ok = Updater.Get("3.4.0", "3.3.0", exe, seen.Add, none);
        Check(ok == null && Updater.Ready("3.3.0") == "3.4.0" && Folder() == before, "update: a good one waits, and the Refill in use is untouched", ok ?? "");
        Check(inside == "Refill is already getting it.", "update: two at once get it once", inside ?? "null");
        Check(!Directory.GetFiles(dir, "evil.exe", SearchOption.AllDirectories).Any() && !Directory.GetFiles(dir, "other.exe", SearchOption.AllDirectories).Any(), "update: only Refill's own files come out of the zip");
        Check(seen.Count > 2 && seen.SequenceEqual(seen.OrderBy(x => x)) && seen.Last() == 100, "update: the percent only goes up, to 100", string.Join(",", seen.Take(8)));
        Check(Updater.Ready("3.4.0") == null && Updater.Ready("3.5.0") == null, "update: one that is no longer newer doesn't wait");
        Updater.Tidy("3.4.0"); Check(!Directory.Exists(Path.Combine(Updater.Dir, "ready")), "update: and is cleared away at a start (Minibar put it in)");

        Check(Updater.HostOkForTest("https://github.com/x") && Updater.HostOkForTest("https://release-assets.githubusercontent.com/x") && !Updater.HostOkForTest("http://github.com/x") && !Updater.HostOkForTest("https://github.com.evil.net/x") && !Updater.HostOkForTest("https://evilgithubusercontent.com/x"), "update: only GitHub's own addresses, over https");
        Updater.InTempForTest = false; Check(Updater.Blocked(exe)?.Title == "Refill is still inside its zip", "update: opened inside the zip, it says to unzip it first"); Updater.InTempForTest = true;
        Check(Updater.Blocked(Path.Combine(dir, "gone", "Refill.exe")) != null && Updater.Blocked(exe) == null, "update: a folder it can't write in is said before the download");
        Check(Updater.SaysFrom("What's new in Refill 3.4\n\n- Smart sorting and latest files. More here.\n") == "Smart sorting and latest files." && Updater.SaysFrom("# Hi\n- see https://x.y\nSHA-256 of z: 1") == null, "update: the popup's line comes from the release", Updater.SaysFrom("What's new in Refill 3.4\n\n- Smart sorting and latest files. More here.\n"));

        DlItem D(string state, string unzip = "") => new DlItem { State = state, Unzip = unzip };
        Check(Updater.Busy(new List<DlItem> { D("paused"), D("done"), D("error") }, 0, false).Count == 0, "update: paused and finished downloads don't hold it up");
        string busy = Updater.List(Updater.Busy(new List<DlItem> { D("active"), D("waiting"), D("done", "busy") }, 1, true));
        Check(busy == "2 downloads, an unpack, a conversion and files being moved", "update: it says what it waits for", busy);
        Updater.Moving(true); var moving = Updater.Busy(null, 0, false); Updater.Moving(false);
        Check(moving.Count == 1 && Updater.Busy(null, 0, false).Count == 0, "update: the hidden half's moves count too");
    });

    static void UpdateApply330() => UpdateSet(() =>
    {
        byte[] Bytes(string f) => File.ReadAllBytes(f);
        Updater.ApplyDoors Doors(Action close = null, Func<bool> closed = null)
        {
            string data = Paths.DataDir;
            return new Updater.ApplyDoors
            {
                Working = () => false,
                Close = close ?? (() => { }), Closed = closed ?? (() => true), Mutex = "Local\\Refill.Test.Updating." + Guid.NewGuid().ToString("N"), LockMs = 300, CloseMs = 500, LeaveMs = 1500, OpenMs = 8000, OtherMs = 500,
                Start = (e, a) => { var psi = new ProcessStartInfo(e, a) { UseShellExecute = false }; psi.EnvironmentVariables["REFILL_DATA"] = data; return Process.Start(psi); },
            };
        }
        Updater.Job Job(string exe, string mode = "window") { var j = new Updater.Job { Exe = exe, Version = "3.4.0", Was = "3.3.0", Mode = mode, Page = 4 }; File.WriteAllText(Path.Combine(Updater.Dir, "job.txt"), j.Pack()); return Updater.Job.Read(Path.Combine(Updater.Dir, "job.txt")); }
        string Started() { string f = Path.Combine(Paths.DataDir, "started.test"); for (int i = 0; i < 30 && !File.Exists(f); i++) Thread.Sleep(100); Thread.Sleep(150); return File.Exists(f) ? File.ReadAllText(f).Trim().Replace("\n", "; ") : ""; }
        string Said() => string.Join("; ", Notices.Take().Select(n => n.title + ": " + n.text));
        void Get(string exe, string does) { var z = MadeUpZip(MadeUpRefill("3.4.0", does)); MadeUpRelease("3.4.0", z); string err = Updater.Get("3.4.0", "3.3.0", exe, null, CancellationToken.None); if (err != null) Check(false, "update: getting the made-up one", err); }
        bool Mine() => File.ReadAllText(Paths.SettingsFile) == "files=C:\\Mine\n" && File.ReadAllText(Paths.HistoryFile) == "line one\nline two\n" && File.ReadAllText(Path.Combine(Paths.DataDir, "downloads.jsonl")) == "{\"id\":\"a\"}\n";
        bool OldThere(string exe) => Bytes(exe).SequenceEqual(MadeUpRefill("3.3.0", "good")) && File.ReadAllText(exe + ".config") == "<configuration><!-- old --></configuration>" && File.ReadAllText(Path.Combine(Path.GetDirectoryName(exe), "README.txt")) == "old readme";
        string Left(string exe) => string.Join("|", Directory.GetFiles(Path.GetDirectoryName(exe)).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal));

        // a good one, under a name of its own
        UpdateHome("good", out string e1, "Refill (2).exe"); Get(e1, "good");
        var end = Updater.Apply(Job(e1), Doors());
        Check(end == Updater.End.Done && Bytes(e1).SequenceEqual(MadeUpRefill("3.4.0", "good")) && File.ReadAllText(e1 + ".config").Contains("new"), "update: the new one is in, under the name the old one had", end + " " + Left(e1));
        Check(Bytes(e1 + Updater.OldEnd).SequenceEqual(MadeUpRefill("3.3.0", "good")) && File.ReadAllText(Path.Combine(Path.GetDirectoryName(e1), "my own notes.txt")) == "mine", "update: the old one is kept beside it, other files are left alone");
        Check(Started() == "3.4.0 --reopen --page 4", "update: it opens again where he was", Started());
        Check(Mine() && Said() == "" && Updater.Ready("3.3.0") == null && !Updater.Pending, "update: settings, history and downloads are as they were", Said());

        // the hidden half only
        UpdateHome("quiet", out string e2); Get(e2, "good"); Updater.SetNote("close", "3.4.0");
        end = Updater.Apply(Job(e2, "watch"), Doors());
        Check(end == Updater.End.Done && Started() == "3.4.0 --watch" && Updater.Note("close") == "", "update: 'When I close it' opens no window", Started());

        // new ones that don't open
        foreach (var does in new[] { "bad", "wreck", "hang" })
        {
            UpdateHome(does, out string e3); Get(e3, does); var d = Doors(); if (does == "hang") d.OpenMs = 1500;
            end = Updater.Apply(Job(e3), d); string said = Said();
            Check(end == Updater.End.WentBack && OldThere(e3), "update: one that " + (does == "hang" ? "never opens" : does == "bad" ? "closes at once" : "spoils the settings and closes") + " is taken out, the old one is back", end + " " + Left(e3));
            Check(Started().EndsWith("; 3.3.0 --reopen --page 4") && said.StartsWith("Refill 3.4.0 didn't open: Refill 3.3.0 is back.") && Updater.Note("failed") == "3.4.0", "update: the old one opens and says so (" + does + ")", Started() + " / " + said);
            Check(Mine(), "update: settings and history survive it (" + does + ")", File.ReadAllText(Paths.SettingsFile));
        }

        // it stays open
        UpdateHome("open", out string e4); Get(e4, "good");
        end = Updater.Apply(Job(e4), Doors(closed: () => false));
        Check(end == Updater.End.StayedOld && OldThere(e4) && Left(e4) == "README.txt|Refill.exe|Refill.exe.config|my own notes.txt" && Said().Contains("Something kept it open") && Updater.Ready("3.3.0") == "3.4.0", "update: Refill that can't close stays as it is, and it can be tried again", end + " " + Left(e4));

        // Minibar is at work
        bool closed = false; var dm = Doors(() => closed = true); var held = new ManualResetEvent(false); var let = new ManualResetEvent(false);
        var t = new Thread(() => { using (var m = new Mutex(true, dm.Mutex)) { held.Set(); let.WaitOne(); m.ReleaseMutex(); } }); t.Start(); held.WaitOne();
        end = Updater.Apply(Job(e4), dm); let.Set(); t.Join();
        Check(end == Updater.End.NotNow && !closed && OldThere(e4) && Said().Contains("Minibar"), "update: while Minibar updates something it doesn't start, and Refill stays open", end.ToString());

        // damaged while it waited
        File.AppendAllText(Path.Combine(Updater.Dir, "ready", "Refill.exe"), "x");
        end = Updater.Apply(Job(e4), Doors(() => closed = true));
        Check(end == Updater.End.NotNow && !closed && OldThere(e4) && Said().Contains("damaged") && Updater.Ready("3.3.0") == null, "update: one damaged while it waited never goes in", end.ToString());

        // Minibar was first
        Get(e4, "good"); for (int i = 0; i < 50; i++) try { File.Delete(e4); break; } catch (Exception) { Thread.Sleep(100); }   // the made-up one is still closing
        File.WriteAllBytes(e4, MadeUpRefill("3.4.0", "good"));
        end = Updater.Apply(Job(e4), Doors(() => closed = true));
        Check(end == Updater.End.NotNow && !closed && Said() == "" && Updater.Ready("3.3.0") == null, "update: already updated by Minibar, it does nothing", end.ToString());

        // a file that can't be changed: README is in use for good
        UpdateHome("locked", out string e5); Get(e5, "good");
        using (File.Open(Path.Combine(Path.GetDirectoryName(e5), "README.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
            end = Updater.Apply(Job(e5), Doors());
        Check(end == Updater.End.StayedOld && OldThere(e5) && Mine() && Left(e5) == "README.txt|Refill.exe|Refill.exe.config|my own notes.txt" && Started() == "3.3.0 --reopen --page 4", "update: half put in is taken out again whole", end + " " + Left(e5) + " / " + Said());

        // Claude's end of Refill may still run: a running exe is swapped all the same
        UpdateHome("running", out string e6); Get(e6, "good"); File.SetAttributes(e6, FileAttributes.ReadOnly);
        var psr = new ProcessStartInfo(e6, "--mcp") { UseShellExecute = false }; psr.EnvironmentVariables["REFILL_DATA"] = Paths.DataDir;
        using (var p = Process.Start(psr)) { var dr = Doors(); dr.LeaveMs = 0; end = Updater.Apply(Job(e6), dr); if (!p.HasExited) p.WaitForExit(5000); }
        Check(end == Updater.End.Done && Bytes(e6).SequenceEqual(MadeUpRefill("3.4.0", "good")), "update: a read-only exe that still runs is swapped too", end + " " + Said());
    });

    static void UpdateButton330() => UpdateSet(() =>
    {
        string dir = UpdateHome("button", out string exe), mine = Application.ProductVersion;
        Directory.CreateDirectory(Path.Combine(dir, "Files")); new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false }.Save(); File.Delete(DlStore.FilePath);
        void Known(string v) => UpdateCheck.Now(DateTime.UtcNow, () => "v" + v);
        byte[] zip = MadeUpZip(MadeUpRefill("99.0.0", "good"));
        using (var w = new MainWindow(Settings.Load(), new History(Path.Combine(dir, "h.log")), new Snapshot()) { forTest = true, Text = "TEST", ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0), UpExeForTest = exe })
        {
            w.Show(); w.ClientSize = new Size(1000, 720); Pump(100);
            void Press() { var r = w.UpRectForTest; var p = new Point(r.X + r.Width / 2, r.Y + r.Height / 2); w.NavMouseForTest(p, 0); w.NavMouseForTest(p, 1); w.NavMouseForTest(p, 2); }
            void Until(MainWindow.Up s) { for (int i = 0; i < 100 && w.UpForTest != s; i++) Pump(50); }
            w.LookUpdateForTest(false); Check(w.UpForTest == MainWindow.Up.None && w.UpRectForTest.IsEmpty && w.VersionFitsForTest, "update button: not there while there is nothing new");
            w.SelectSectionForTest("updates"); w.ShowPageForTest(9); Pump(100);
            w.UpCheckForTest = () => mine; w.UpdatePress(); for (int i = 0; i < 40 && w.UpNoteForTest != "You have the newest version."; i++) Pump(50);
            Check(w.UpNoteForTest == "You have the newest version." && w.UpButtonForTest == "Check now", "update button: Check now says when there is nothing new", w.UpNoteForTest);
            Known("99.0.0"); w.LookUpdateForTest(false);
            var at = w.UpRectForTest; Check(w.UpForTest == MainWindow.Up.Offer && !at.IsEmpty && w.UpButtonForTest == "Update" && !w.VersionFitsForTest, "update button: a new version shows it at the bottom of the menu", w.UpForTest + " " + w.UpNoteForTest);

            Updater.Web = (u, ct) => throw new System.Net.WebException("x", System.Net.WebExceptionStatus.NameResolutionFailure);
            Press(); Pump(100); Until(MainWindow.Up.Offer); Check(w.UpForTest == MainWindow.Up.Offer && w.UpNoteForTest.StartsWith("No internet"), "update button: without internet it says so and can be pressed again", w.UpNoteForTest);
            var gate = new ManualResetEvent(false); MadeUpRelease("99.0.0", zip, midway: () => gate.WaitOne(5000));
            Press(); Pump(200); bool getting = w.UpForTest == MainWindow.Up.Getting && w.UpButtonForTest == "Cancel"; Press(); gate.Set(); Until(MainWindow.Up.Offer);
            Check(getting && w.UpForTest == MainWindow.Up.Offer && Updater.Ready(mine) == null, "update button: a press while it comes in cancels it", w.UpForTest + " " + w.UpNoteForTest);
            MadeUpRelease("99.0.0", zip); int begun = 0; w.UpBeginForTest = (m, pg) => { begun++; return null; };
            Press(); Until(MainWindow.Up.Ready); Pump(200); Check(w.UpForTest == MainWindow.Up.Ready && w.UpButtonForTest == "Restart" && begun == 0, "update button: then it is Restart, and nothing restarts by itself", w.UpForTest + " " + w.UpNoteForTest);

            DlStore.Update(l => { l.Add(new DlItem { Id = "x1", State = "active", Url = "https://example.com/a.zip", Name = "a.zip" }); return true; });
            List<string> told = null; w.UpAskForTest = b => { told = b; return true; };
            Press(); Check(begun == 0 && told != null && told.Contains("a download") && w.UpForTest == MainWindow.Up.Waiting && w.UpNoteForTest.Contains("a download"), "update button: with a download on its way it says so and waits", w.UpNoteForTest);
            w.LookUpdateForTest(false); Check(begun == 0, "update button: and goes on waiting");
            DlStore.Update(l => { l[0].State = "paused"; return true; });
            w.LookUpdateForTest(false); Check(begun == 1, "update button: and restarts when that is done", begun.ToString());
            w.UpStateForTest(MainWindow.Up.Ready, "99.0.0"); w.UpBeginForTest = (m, pg) => "The drive is full. Free some space and try again."; Press();
            Check(w.UpNoteForTest.StartsWith("The drive is full") && w.UpButtonForTest == "Restart", "update button: one that can't start says why", w.UpNoteForTest);

            Updater.SetNote("failed", "99.0.0"); Directory.Delete(Path.Combine(Updater.Dir, "ready"), true); w.LookUpdateForTest(false);
            Check(w.UpForTest == MainWindow.Up.None && w.UpButtonForTest == "Try again" && w.UpNoteForTest.Contains("didn't open"), "update button: a version that didn't open isn't offered in the menu again", w.UpNoteForTest);
            Known("99.1.0"); w.LookUpdateForTest(false); Check(w.UpForTest == MainWindow.Up.Offer, "update button: a later one is");
            foreach (int high in new[] { 720, 480, 420 })
            {
                w.ClientSize = new Size(1000, high); Pump(60); var r = w.UpRectForTest;
                Check(r.IsEmpty || r.Bottom <= w.ClientSize.Height && Enumerable.Range(0, 10).All(i => w.NavHitForTest(new Point(r.X + 5, r.Y + 3)) < 0), "update button: it covers no page at " + high + " high", r.ToString());
            }
            w.Close();
        }
        var pop = Watcher.UpdatePopup("99.0.0", "Smart sorting and latest files.", () => { }, () => { });
        Check(pop.Title == "Refill 99.0.0 is ready" && string.Join("|", pop.Buttons.Select(b => b.label)) == "Update now|When I close it|What's new", "update popup: its words");
        using (var host = new PopupHost { Always = true })
        {
            host.Add(pop); for (int i = 0; i < 30 && host.OpenForTest.Count == 0; i++) Pump(100); var row = host.OpenForTest[0]; var bs = row.Controls.OfType<FlatBtn>().OrderBy(b => b.Left).ToList();
            Check(bs.Count == 3 && bs[0].Text == "Update now" && bs[0].Left > 0 && bs[2].Right < row.ClientSize.Width && bs.Zip(bs.Skip(1), (a, b) => a.Right < b.Left).All(x => x), "update popup: its buttons stand whole, side by side", string.Join(" ", bs.Select(b => b.Bounds)));
        }
        pop.Buttons[1].act(); Check(Updater.Note("close") == "99.0.0", "update popup: When I close it is kept"); pop.Buttons[0].act(); Check(Updater.Note("now") == "99.0.0" && Updater.Note("close") == "", "update popup: Update now is handed to the window");
        Known("99.2.0"); int asks = 0; Check(UpdateCheck.Due(mine, DateTime.UtcNow.AddDays(2), () => { asks++; return "v99.2.0"; }) == null && asks == 1, "update popup: a version he has seen in Settings doesn't pop up again");
    });
}
