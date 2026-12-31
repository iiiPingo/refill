using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Refill
{
    // The update inside Refill. Three parts:
    //   Get    downloads the release zip, checks it against its .sha256 and unpacks it into the data folder. Nothing else changes.
    //   Begin  starts a copy of the Refill that runs now as a helper, from the data folder.
    //   Apply  (the helper) closes Refill, puts the new files in, starts them and waits until the new one says it opened.
    //          If it doesn't, the old files go back and the old Refill opens again.
    // The old exe is never deleted before the new one has opened, and settings and history are only ever copied.
    static class Updater
    {
        public const string ExeInZip = "Refill/Refill.exe";
        static readonly string[] InZip = { ExeInZip, "Refill/Refill.exe.config", "Refill/README.txt" };
        public const string NewEnd = ".new-update", OldEnd = ".before-update";   // no .exe at the end: Minibar never takes one for Refill
        const long MostZip = 200L << 20, MostFile = 200L << 20;

        public static string Dir => Path.Combine(Paths.DataDir, "update");
        static string ReadyDir => Path.Combine(Dir, "ready");
        static string ReadyFile => Path.Combine(ReadyDir, "ready.txt");
        static string JobFile => Path.Combine(Dir, "job.txt");
        static string OpenedFile => Path.Combine(Dir, "opened.txt");
        static string LockFile => Path.Combine(Dir, "getting.lock");
        static string SafeCopies => Path.Combine(Dir, "settings before the update");

        // ------------------------------------------------------------ small notes both Refill processes read: update.txt, key=value
        //   close   the version to put in once the window is closed        now     the popup's "Update now": the window starts it
        //   failed  a version that didn't open on this PC                  says    what the release says about itself
        static string NoteFile => Path.Combine(Paths.DataDir, "update.txt");
        public static string Note(string key)
        {
            try { return (DataFile.ReadText(NoteFile) ?? "").Split('\n').Where(l => l.StartsWith(key + "=")).Select(l => l.Substring(key.Length + 1).Trim()).FirstOrDefault() ?? ""; }
            catch (Exception hid) { Log.Hidden(hid); return ""; }
        }
        public static void SetNote(string key, string value)
        {
            try
            {
                DataFile.Change(NoteFile, "Local\\Refill.UpdateNote.v1", now =>
                    string.Join("\n", now.Split('\n').Where(l => l.Trim().Length > 0 && !l.StartsWith(key + "=")).Concat(string.IsNullOrEmpty(value) ? new string[0] : new[] { key + "=" + value.Replace("\r", " ").Replace("\n", " ") })) + "\n");
            }
            catch (Exception ex) { Log.Write("update note: " + ex.Message); }
        }

        // ------------------------------------------------------------ what a release is called
        public static bool GoodVersion(string v) => v != null && Regex.IsMatch(v, @"^\d{1,5}(\.\d{1,5}){1,3}$");
        public static string ZipName(string version) => "Refill-" + version + ".zip";
        // made from the version alone: nothing GitHub's answer says can point it somewhere else
        public static string ZipUrl(string version) => "https://github.com/iiiPingo/refill/releases/download/v" + version + "/" + ZipName(version);

        // one short plain line out of the release's own notes, for the popup
        public static string SaysFrom(string body)
        {
            foreach (var line in (body ?? "").Split('\n'))
            {
                string l = Regex.Replace(line.Trim(), @"^([-*]\s+)", "").Trim();
                if (l.Length < 4 || l.StartsWith("#") || l.StartsWith("What's new", StringComparison.OrdinalIgnoreCase) || l.StartsWith("SHA", StringComparison.OrdinalIgnoreCase)) continue;
                if (l.IndexOf("http", StringComparison.OrdinalIgnoreCase) >= 0 || l.IndexOfAny(new[] { '<', '`', '[', '|' }) >= 0) continue;
                l = l.Replace("*", "").Replace("_", " ");
                int dot = l.IndexOf(". ", StringComparison.Ordinal); if (dot > 0) l = l.Substring(0, dot + 1);
                return l.Length <= 90 ? l : null;
            }
            return null;
        }

        // ------------------------------------------------------------ can this copy be updated at all?
        public sealed class No { public string Title, Why; }
        public static No Blocked(string exe)
        {
            string dir = Path.GetDirectoryName(exe);
            if (InTemp(exe) && !InTempForTest)
                return new No { Title = "Refill is still inside its zip", Why = "Windows runs it from a temporary folder, so an update would be lost. Unzip Refill into a folder of its own and open it from there, or get the installer from GitHub." };
            try
            {
                string probe = Path.Combine(dir, "refill-write-test-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16, FileOptions.DeleteOnClose)) { }
                return null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException || ex is System.Security.SecurityException)
            {
                if (Full(ex)) return new No { Title = "The drive is full", Why = "Refill needs a little free space to update. Free some up and try again." };
                return new No { Title = "Refill can't change its own folder", Why = "Windows doesn't let it write in " + dir + ". Get the new version from GitHub instead." };
            }
        }
        internal static bool InTempForTest;   // the tests' made-up copies all live in a temp folder
        internal static bool InTemp(string path)
        {
            try
            {
                string full = Path.GetFullPath(path);
                return new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp") }
                    .Any(t => full.StartsWith(Path.GetFullPath(t).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }
        internal static bool Full(Exception ex) => (ex.HResult & 0xFFFF) == 0x70 || (ex.HResult & 0xFFFF) == 0x27;

        // ------------------------------------------------------------ Get
        // url -> what comes back and how long it says it is (-1: not said). Tests put a made-up release here
        internal static Func<string, CancellationToken, (Stream body, long length, IDisposable more)> Web = OverHttps;
        sealed class Missing : Exception { }

        static bool OurHost(Uri u) => u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort &&
            (u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));
        internal static bool HostOkForTest(string url) => OurHost(new Uri(url));

        static (Stream, long, IDisposable) OverHttps(string url, CancellationToken ct)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var at = new Uri(url);
            for (int hop = 0; hop < 6; hop++)
            {
                if (!OurHost(at)) throw new InvalidDataException("The download led somewhere other than GitHub, so Refill stopped.");
                var req = (HttpWebRequest)WebRequest.Create(at);
                req.UserAgent = "Refill"; req.Timeout = 20000; req.ReadWriteTimeout = 30000; req.AllowAutoRedirect = false;
                var stop = ct.Register(() => { try { req.Abort(); } catch (Exception hid) { Log.Hidden(hid); } });
                HttpWebResponse res;
                try { res = (HttpWebResponse)req.GetResponse(); }
                catch (WebException ex) { stop.Dispose(); if ((ex.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound) throw new Missing(); throw; }
                int code = (int)res.StatusCode;
                if (code >= 300 && code < 400)
                {
                    string to = res.Headers["Location"]; res.Dispose(); stop.Dispose();
                    if (string.IsNullOrEmpty(to)) throw new WebException("GitHub sent an empty answer.");
                    at = new Uri(at, to); continue;
                }
                return (res.GetResponseStream(), res.ContentLength, new Both(res, stop));
            }
            throw new WebException("GitHub sent Refill round in circles.");
        }
        sealed class Both : IDisposable { readonly IDisposable a, b; public Both(IDisposable a, IDisposable b) { this.a = a; this.b = b; } public void Dispose() { b.Dispose(); a.Dispose(); } }

        public static bool Getting
        {
            get
            {
                try { if (!File.Exists(LockFile)) return false; using (new FileStream(LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return false; }
                catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }

        // null: it is ready to go in. "": cancelled. Anything else: what to tell him. Nothing of the installed Refill is touched
        public static string Get(string version, string mine, string exe, Action<int> progress, CancellationToken ct)
        {
            if (!GoodVersion(version) || !UpdateCheck.Newer(version, mine)) return "There is nothing newer to get.";
            var no = Blocked(exe); if (no != null) return no.Why;
            string part = Path.Combine(Dir, ZipName(version) + ".part");
            FileStream one = null;
            try
            {
                Directory.CreateDirectory(Dir);
                // one at a time over both processes; the lock goes by itself when a process dies
                try { one = new FileStream(LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException ex) when (!Full(ex)) { return "Refill is already getting it."; }
                if (Ready(mine) == version) return null;
                foreach (var old in Directory.GetFiles(Dir, "*.part")) File.Delete(old);
                Wipe(ReadyDir);

                string want = Sum(version, ct);
                string got = Download(ZipUrl(version), part, progress, ct);
                if (got != want) return "The download was damaged, so Refill threw it away. Try again.";
                ct.ThrowIfCancellationRequested();
                Unpack(part, version, mine);
                progress?.Invoke(100);
                return null;
            }
            catch (Missing) { return "That release isn't complete on GitHub yet. Try again later."; }
            catch (Exception) when (ct.IsCancellationRequested) { return ""; }
            catch (WebException ex) { Log.Write("update: " + ex.Status + " " + ex.Message); return Offline(ex) ? "No internet connection. Your Refill stays as it is." : "GitHub didn't answer. Try again in a moment."; }
            catch (InvalidDataException ex) { Log.Write("update: " + ex.Message); return ex.Message; }
            catch (UnauthorizedAccessException ex) { Log.Crash(ex); return "Windows didn't let Refill save the update. Get it from GitHub instead."; }
            catch (IOException ex)
            {
                Log.Write("update: " + ex.Message);
                return Full(ex) ? "The drive is full. Free some space and try again." : "The download stopped halfway. Try again.";
            }
            catch (Exception ex) { Log.Crash(ex); return "The update couldn't be downloaded. Your Refill stays as it is."; }
            finally
            {
                try { if (File.Exists(part)) File.Delete(part); } catch (Exception hid) { Log.Hidden(hid); }
                if (one != null) { one.Dispose(); try { File.Delete(LockFile); } catch (Exception hid) { Log.Hidden(hid); } }
            }
        }
        static bool Offline(WebException ex) => ex.Status == WebExceptionStatus.NameResolutionFailure || ex.Status == WebExceptionStatus.ConnectFailure || ex.Status == WebExceptionStatus.ProxyNameResolutionFailure;

        static string Sum(string version, CancellationToken ct)
        {
            var (body, _, more) = Web(ZipUrl(version) + ".sha256", ct);
            using (more) using (body) using (var r = new StreamReader(body, Encoding.ASCII))
            {
                var buf = new char[1024]; int n = r.ReadBlock(buf, 0, buf.Length);
                var m = Regex.Match(new string(buf, 0, n).Trim(), @"^([0-9a-fA-F]{64})\s+\*?(\S+)$");
                if (!m.Success || m.Groups[2].Value != ZipName(version)) throw new InvalidDataException("GitHub's check file for this version isn't right, so Refill didn't use it.");
                return m.Groups[1].Value.ToLowerInvariant();
            }
        }

        static string Download(string url, string to, Action<int> progress, CancellationToken ct)
        {
            var (body, length, more) = Web(url, ct);
            using (more) using (body)
            {
                if (length > MostZip) throw new InvalidDataException("The download is far too big to be Refill, so it was left alone.");
                Room(Dir, Math.Max(length, 8 << 20) * 5);
                long have = 0; int shown = -1; var buf = new byte[81920];
                using (var sha = SHA256.Create())
                using (var f = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    int n;
                    while ((n = body.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        have += n; if (have > MostZip) throw new InvalidDataException("The download is far too big to be Refill, so it was left alone.");
                        f.Write(buf, 0, n); sha.TransformBlock(buf, 0, n, null, 0);
                        int pct = length > 0 ? (int)Math.Min(99, have * 100 / length) : 0;
                        if (pct != shown) { shown = pct; progress?.Invoke(pct); }
                    }
                    f.Flush(true);
                    if (length >= 0 && have != length) throw new IOException("got " + have + " of " + length + " bytes");
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    return Hex(sha.Hash);
                }
            }
        }

        static void Room(string dir, long need)
        {
            long free = long.MaxValue;
            try { free = (FreeForTest ?? (d => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(d))).AvailableFreeSpace))(dir); }
            catch (Exception hid) { Log.Hidden(hid); }   // a network folder can't say: the write itself will
            if (free < need) throw new InvalidDataException("The drive is full. Free some space and try again.");
        }
        internal static Func<string, long> FreeForTest;

        static void Unpack(string zip, string version, string mine)
        {
            string fresh = ReadyDir + ".tmp"; Wipe(fresh); Directory.CreateDirectory(fresh);
            using (var z = ZipFile.OpenRead(zip))
            {
                // only the three files Refill is made of; their places here are ours, never the zip's
                foreach (var name in InZip)
                {
                    var hits = z.Entries.Where(e => e.FullName.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (hits.Count > 1 || hits.Count == 0 && !name.EndsWith("README.txt")) throw new InvalidDataException("The download doesn't have Refill in it, so it was thrown away.");
                    if (hits.Count == 0) continue;
                    if (hits[0].Length > MostFile) throw new InvalidDataException("The download is far too big to be Refill, so it was left alone.");
                    using (var from = hits[0].Open()) using (var f = new FileStream(Path.Combine(fresh, name.Substring(7)), FileMode.CreateNew, FileAccess.Write)) { from.CopyTo(f); f.Flush(true); }
                }
            }
            string bad = NotRefill(Path.Combine(fresh, "Refill.exe"), version, mine);
            if (bad != null) throw new InvalidDataException(bad);
            File.WriteAllLines(Path.Combine(fresh, "ready.txt"), new[] { version }.Concat(Directory.GetFiles(fresh).Select(f => HashOf(f) + "|" + Path.GetFileName(f))).ToList());
            Wipe(ReadyDir);
            Directory.Move(fresh, ReadyDir);
        }

        // null when the exe really is that Refill, whole, and newer than this one
        internal static string NotRefill(string exe, string version, string mine)
        {
            const string wrong = "The download isn't the Refill it says it is, so it was thrown away.";
            try
            {
                if (!string.Equals(AssemblyName.GetAssemblyName(exe).Name, "Refill", StringComparison.Ordinal)) return wrong;
                var v = FileVersionInfo.GetVersionInfo(exe);
                if (v.ProductName != "Refill" || UpdateCheck.Newer(version, v.FileVersion) || UpdateCheck.Newer(v.FileVersion, version)) return wrong;
                return UpdateCheck.Newer(v.FileVersion, mine) ? null : wrong;
            }
            catch (Exception ex) when (ex is BadImageFormatException || ex is IOException || ex is System.Security.SecurityException) { return wrong; }
        }

        // the version waiting to go in, or null
        public static string Ready(string mine)
        {
            try
            {
                if (!File.Exists(ReadyFile)) return null;
                string v = File.ReadAllLines(ReadyFile).FirstOrDefault();
                return GoodVersion(v) && UpdateCheck.Newer(v, mine) && File.Exists(Path.Combine(ReadyDir, "Refill.exe")) ? v : null;
            }
            catch (Exception hid) { Log.Hidden(hid); return null; }
        }
        // read again just before it goes in: it may have waited there for days
        static bool Whole()
        {
            try { return File.ReadAllLines(ReadyFile).Skip(1).Select(l => l.Split('|')).All(p => HashOf(Path.Combine(ReadyDir, p[1])) == p[0]); }
            catch (Exception ex) { Log.Write("update: " + ex.Message); return false; }
        }
        static string HashOf(string f) { using (var sha = SHA256.Create()) using (var s = File.OpenRead(f)) return Hex(sha.ComputeHash(s)); }
        static string Hex(byte[] b) => string.Concat(b.Select(x => x.ToString("x2")));
        static void Wipe(string dir) { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

        // ------------------------------------------------------------ what it has to wait for
        // file: the moves, unpacking and converting that the watcher does show as a named event while they last
        const string MovingName = "Local\\Refill.Moving.v1";
        static EventWaitHandle moving;
        public static void Moving(bool on)
        {
            try
            {
                if (on && moving == null) moving = new EventWaitHandle(false, EventResetMode.ManualReset, MovingName + Native.Mine);
                else if (!on && moving != null) { moving.Dispose(); moving = null; }
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        static bool SomethingMoves() { try { using (EventWaitHandle.OpenExisting(MovingName + Native.Mine)) return true; } catch (WaitHandleCannotBeOpenedException) { return false; } catch (Exception hid) { Log.Hidden(hid); return false; } }

        // an archive window at work, in whatever process it is: each holds the event while it packs, unpacks or asks about it
        const string ArchiveName = "Local\\Refill.Archive.v1";
        public static IDisposable HoldArchive() { try { return new EventWaitHandle(false, EventResetMode.ManualReset, ArchiveName + Native.Mine); } catch (Exception hid) { Log.Hidden(hid); return null; } }
        public static bool ArchiveAtWork() { try { using (EventWaitHandle.OpenExisting(ArchiveName + Native.Mine)) return true; } catch (WaitHandleCannotBeOpenedException) { return false; } catch (Exception hid) { Log.Hidden(hid); return false; } }

        // paused downloads and ones set for later don't hold it up: they are kept and go on after the restart
        public static List<string> Busy(List<DlItem> list, int converting, bool filesHere)
        {
            var res = new List<string>();
            void Say(int n, string one, string many) { if (n > 0) res.Add(n == 1 ? one : n + " " + many); }
            list = list ?? new List<DlItem>();
            bool unpack(DlItem x) => x.State == "done" && (x.Unzip == "wait" || x.Unzip == "busy");
            Say(list.Count(x => x.Unfinished && x.State != "paused" && !unpack(x)), "a download", "downloads");
            int zips = list.Count(unpack); Say(zips, "an unpack", "unpacks");
            Say(converting, "a conversion", "conversions");
            if (filesHere || zips == 0 && SomethingMoves()) res.Add("files being moved");
            if (ArchiveAtWork()) res.Add("an archive");
            return res;
        }
        public static string List(List<string> what) => what.Count < 2 ? string.Concat(what) : string.Join(", ", what.Take(what.Count - 1)) + " and " + what[what.Count - 1];

        // ------------------------------------------------------------ Begin
        internal sealed class Job
        {
            public string Exe, Version, Was, Mode = "window";   // window: open it again; watch: only the hidden half
            public int Page;
            public string Pack() => string.Join("\n", "exe=" + Exe, "version=" + Version, "was=" + Was, "mode=" + Mode, "page=" + Page.ToString(CultureInfo.InvariantCulture));
            public static Job Read(string file)
            {
                var d = File.ReadAllLines(file).Where(l => l.IndexOf('=') > 0).GroupBy(l => l.Substring(0, l.IndexOf('='))).ToDictionary(g => g.Key, g => g.First().Substring(g.Key.Length + 1));
                string S(string k) => d.TryGetValue(k, out var v) ? v : "";
                int.TryParse(S("page"), out int page);
                return new Job { Exe = S("exe"), Version = S("version"), Was = S("was"), Mode = S("mode"), Page = page };
            }
        }

        // a copy of this Refill (it is known to work here) does the rest. null: it has started and will close everything
        public static string Begin(string exe, string mine, string mode, int page)
        {
            try
            {
                string v = Ready(mine);
                if (v == null) return "The update isn't there any more. Get it again.";
                var no = Blocked(exe); if (no != null) return no.Why;
                Room(Path.GetDirectoryName(exe), new FileInfo(Path.Combine(ReadyDir, "Refill.exe")).Length * 3);
                string helper = Path.Combine(Dir, "helper-" + DateTime.UtcNow.Ticks.ToString("x")), copy = Path.Combine(helper, "Refill.exe");
                Directory.CreateDirectory(helper);
                File.Copy(exe, copy, true);
                if (File.Exists(exe + ".config")) File.Copy(exe + ".config", copy + ".config", true);
                File.WriteAllText(JobFile, new Job { Exe = exe, Version = v, Was = mine, Mode = mode, Page = page }.Pack());
                Process.Start(new ProcessStartInfo(copy, "--apply-update") { UseShellExecute = false, WorkingDirectory = helper })?.Dispose();
                return null;
            }
            catch (InvalidDataException ex) { return ex.Message; }
            catch (Exception ex) { Log.Crash(ex); return Full(ex) ? "The drive is full. Free some space and try again." : "The update couldn't start. Your Refill stays as it is."; }
        }

        // ------------------------------------------------------------ Apply (in the helper)
        internal sealed class ApplyDoors
        {
            public Action Close = () =>
            {
                Mcp.AskToExit();
                Native.CloseRefill();
            };
            public Func<bool> Closed = () => !Program.WindowOpen() && !Watcher.Running();
            public Func<string, string, Process> Start = (exe, args) => Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
            public Func<bool> Working = ArchiveAtWork;
            public string Mutex = "Minibar.Updating.v1";   // Minibar holds it while it updates an app, and waits for it
            public int LockMs = 15000, CloseMs = 120000, LeaveMs = 10000, OpenMs = 120000, OtherMs = 15000;
        }
        internal enum End { Done, NotNow, StayedOld, WentBack, Broken }

        public static int ApplyMain()
        {
            try
            {
                var job = Job.Read(JobFile);
                var end = Apply(job, new ApplyDoors());
                return end == End.Done ? 0 : 1;
            }
            catch (Exception ex) { Log.Crash(ex); return 1; }
        }

        internal static End Apply(Job job, ApplyDoors d)
        {
            string old = "Refill " + job.Was, fresh = "Refill " + job.Version;
            using (var m = new Mutex(false, d.Mutex))
            {
                bool mine;
                try { mine = m.WaitOne(d.LockMs); } catch (AbandonedMutexException) { mine = true; }
                if (!mine) { Notices.Add("Refill didn't update yet", "Minibar is updating something right now. Try again in a moment."); return End.NotNow; }
                try
                {
                    // everything that can be checked is checked while Refill is still open
                    string now = File.Exists(job.Exe) ? FileVersionInfo.GetVersionInfo(job.Exe).FileVersion : null;
                    if (now == null) return End.NotNow;
                    if (!UpdateCheck.Newer(job.Version, now)) { Forget(); return End.NotNow; }   // Minibar was first
                    if (!Whole() || NotRefill(Path.Combine(ReadyDir, "Refill.exe"), job.Version, now) != null)
                    {
                        Wipe(ReadyDir);
                        Notices.Add("Refill didn't update", "The download was damaged, so it was thrown away. " + old + " is still here.");
                        return End.NotNow;
                    }
                    var files = Directory.GetFiles(ReadyDir).Where(f => Path.GetFileName(f) != "ready.txt")
                        .Select(f => (from: f, to: To(job.Exe, Path.GetFileName(f)))).OrderBy(x => x.to == job.Exe ? 1 : 0).ToList();   // the exe last
                    try { foreach (var f in files) { File.Copy(f.from, f.to + NewEnd, true); if (HashOf(f.to + NewEnd) != HashOf(f.from)) throw new IOException("the copy isn't the same"); } }
                    catch (Exception ex)
                    {
                        Log.Crash(ex); Clean(files.Select(f => f.to + NewEnd));
                        Notices.Add("Refill didn't update", Full(ex) ? "The drive is full. Free some space and try again." : "Windows didn't let it write in its own folder. " + old + " is still here.");
                        return End.NotNow;
                    }

                    if (d.Working())   // started since Refill looked. It isn't lost, and the update can wait
                    {
                        Clean(files.Select(f => f.to + NewEnd));
                        if (job.Mode != "watch") Notices.Add("Refill didn't update yet", "An archive is still being packed or unpacked. Update again when that is done.");
                        return End.NotNow;
                    }
                    d.Close();
                    if (!Wait(d.Closed, d.CloseMs))
                    {
                        Clean(files.Select(f => f.to + NewEnd));
                        Notices.Add("Refill didn't update", "Something kept it open. " + old + " is still here. Try again later.");
                        Start(d, job, job.Exe);
                        return End.StayedOld;
                    }
                    Wait(() => Running(job.Exe).Count == 0, d.LeaveMs);   // one that stays (Claude's end of it) doesn't stop the swap: Windows lets a running exe be renamed

                    var done = new List<string>();
                    try
                    {
                        KeepSettings();
                        foreach (var f in files) { Swap(f.to); done.Add(f.to); }
                    }
                    catch (Exception ex)
                    {
                        Log.Crash(ex);
                        bool back = PutBack(done); Clean(files.Select(f => f.to + NewEnd));
                        Notices.Add("Refill didn't update", Full(ex) ? "The drive is full. " + old + " is still here." : "Windows didn't let it change its own files. " + old + " is still here.");
                        Start(d, job, job.Exe);
                        return back ? End.StayedOld : End.Broken;
                    }

                    if (Opens(d, job)) { Forget(); Log.Write("updated from " + job.Was + " to " + job.Version); return End.Done; }

                    // the new one didn't open: the old one goes back
                    Log.Write(fresh + " didn't open, putting " + job.Was + " back");
                    foreach (var p in Running(job.Exe)) using (p) try { p.Kill(); p.WaitForExit(5000); } catch (Exception hid) { Log.Hidden(hid); }
                    bool whole = PutBack(done);
                    SettingsBack();
                    SetNote("failed", job.Version); SetNote("close", null); SetNote("now", null);
                    Forget();
                    Notices.Add(fresh + " didn't open", whole ? old + " is back. Your settings and history are as they were." : "Windows is holding its files. Get Refill again from GitHub. Your settings and history are safe.");
                    Start(d, job, job.Exe);
                    return whole ? End.WentBack : End.Broken;
                }
                finally { try { m.ReleaseMutex(); } catch (Exception hid) { Log.Hidden(hid); } }
            }
        }

        // whatever the exe is called, it keeps that name, and its .config follows it
        static string To(string exe, string name) => name == "Refill.exe" ? exe : name == "Refill.exe.config" ? exe + ".config" : Path.Combine(Path.GetDirectoryName(exe), name);

        internal static bool Wait(Func<bool> ok, int ms)
        {
            for (var t = Stopwatch.StartNew(); ; Thread.Sleep(100)) { if (ok()) return true; if (t.ElapsedMilliseconds > ms) return false; }
        }

        internal static void Clean(IEnumerable<string> files) { foreach (var f in files) try { File.Delete(f); } catch (Exception hid) { Log.Hidden(hid); } }

        // the old file goes to <name>.before-update and the new one takes its name in one step; a virus scanner's hold is waited out
        internal static void Swap(string to)
        {
            string fresh = to + NewEnd, keep = to + OldEnd;
            Clean(Asides(to));
            Retry(() =>
            {
                if (!File.Exists(keep)) return;
                File.SetAttributes(keep, FileAttributes.Normal);
                try { File.Delete(keep); }
                // a window opened before the last update still runs from it: it can't be deleted, but it can be renamed
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { File.Move(keep, keep + "-" + DateTime.UtcNow.Ticks.ToString("x")); }
            });
            if (!File.Exists(to)) { Retry(() => File.Move(fresh, to)); return; }
            var how = File.GetAttributes(to); if ((how & FileAttributes.ReadOnly) != 0) File.SetAttributes(to, how & ~FileAttributes.ReadOnly);
            Retry(() =>
            {
                try { File.Replace(fresh, to, keep, true); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)
                {
                    // some drives can't do it in one step
                    if (!File.Exists(fresh)) throw;
                    if (File.Exists(to)) File.Move(to, keep);
                    try { File.Move(fresh, to); } catch { if (!File.Exists(to)) File.Move(keep, to); throw; }
                }
            });
        }
        // old ones that were still running at an update, moved aside: gone at the next chance
        internal static string[] Asides(string to) { try { return Directory.GetFiles(Path.GetDirectoryName(to), Path.GetFileName(to) + OldEnd + "-*"); } catch (Exception hid) { Log.Hidden(hid); return new string[0]; } }
        static void Retry(Action act)
        {
            for (int i = 0; ; i++)
                try { act(); return; }
                catch (Exception ex) when (i < 20 && !Full(ex) && (ex is IOException || ex is UnauthorizedAccessException)) { Thread.Sleep(250); }
        }

        internal static bool PutBack(List<string> swapped)
        {
            bool all = true;
            foreach (var to in Enumerable.Reverse(swapped))
                try
                {
                    string keep = to + OldEnd, bad = to + ".didnt-open";
                    if (!File.Exists(keep)) { Retry(() => File.Delete(to)); continue; }   // there was none before
                    Clean(new[] { bad });
                    Retry(() =>
                    {
                        if (File.Exists(to)) File.Move(to, bad);
                        try { File.Move(keep, to); } catch { if (!File.Exists(to) && File.Exists(bad)) File.Move(bad, to); throw; }
                    });
                    Clean(new[] { bad });
                }
                catch (Exception ex) { Log.Crash(ex); all = false; }
            return all;
        }

        static List<Process> Running(string exe)
        {
            var res = new List<Process>(); int me; using (var self = Process.GetCurrentProcess()) me = self.Id;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                if (p.Id != me && string.Equals(PathOf(p.Id), exe, StringComparison.OrdinalIgnoreCase)) res.Add(p); else p.Dispose();
            }
            return res;
        }
        internal static string PathOf(int pid)
        {
            var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try { var sb = new StringBuilder(1024); int n = sb.Capacity; return Native.QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString(0, n) : null; }
            finally { Native.CloseHandle(h); }
        }

        static Process Start(ApplyDoors d, Job job, string exe)
        {
            try { return d.Start(exe, job.Mode == "watch" ? "--watch" : "--reopen --page " + job.Page); }
            catch (Exception ex) { Log.Crash(ex); return null; }
        }

        // the new one is started and has to say that it opened (Opened below)
        static bool Opens(ApplyDoors d, Job job)
        {
            Clean(new[] { OpenedFile });
            using (var p = Start(d, job, job.Exe))
            {
                if (p == null) return false;
                bool Said() { try { if (!File.Exists(OpenedFile)) return false; string v = File.ReadAllText(OpenedFile).Trim(); return Version.TryParse(v, out _) && !UpdateCheck.Newer(v, job.Version) && !UpdateCheck.Newer(job.Version, v); } catch (IOException) { return false; } }
                bool gone = false;
                if (Wait(() => Said() || (gone = p.HasExited), d.OpenMs) && !gone) return true;
                if (!gone) return Said();
                // it left again: with a 0 another Refill may be opening in its place
                int code = 1; try { code = p.ExitCode; } catch (Exception hid) { Log.Hidden(hid); }
                return Said() || code == 0 && Wait(Said, d.OtherMs);
            }
        }

        // the window (or the hidden half) is up: said once, only while an update waits to hear it
        static bool said;
        public static bool Pending { get { try { return File.Exists(JobFile) && !File.Exists(OpenedFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(JobFile) < TimeSpan.FromMinutes(15); } catch (Exception hid) { Log.Hidden(hid); return false; } } }
        public static void Opened(string mine, bool hidden = false)
        {
            if (said) return;
            // the hidden half can't speak for a window that has yet to open
            try { if (hidden && File.Exists(JobFile) && Job.Read(JobFile).Mode != "watch") return; } catch (Exception hid) { Log.Hidden(hid); }
            said = true;
            try { if (File.Exists(JobFile)) File.WriteAllText(OpenedFile, Short(mine)); } catch (Exception ex) { Log.Crash(ex); }
        }
        public static string Short(string v) => Version.TryParse(v, out var p) && p.Revision == 0 ? p.ToString(3) : v;

        // copies of the small data files from just before the update. They only go back over one that is gone or empty
        static IEnumerable<string> DataFiles(string dir) => !Directory.Exists(dir) ? new string[0] :
            Directory.GetFiles(dir).Where(f => new[] { ".ini", ".txt", ".jsonl", ".log", ".tsv" }.Contains(Path.GetExtension(f).ToLowerInvariant()) && !Path.GetFileName(f).StartsWith("crash") && !Path.GetFileName(f).StartsWith("errors") && new FileInfo(f).Length < 64 << 20);
        static void KeepSettings()
        {
            Wipe(SafeCopies); Directory.CreateDirectory(SafeCopies);
            foreach (var f in DataFiles(Paths.DataDir)) File.Copy(f, Path.Combine(SafeCopies, Path.GetFileName(f)), true);
        }
        static readonly string[] Look = { "settings.ini", "osu.ini", "find.ini", "gallery.ini" };   // a new version may write these another way
        static void SettingsBack()
        {
            foreach (var f in DataFiles(SafeCopies))
                try
                {
                    string to = Path.Combine(Paths.DataDir, Path.GetFileName(f));
                    bool lost = !File.Exists(to) || new FileInfo(to).Length == 0 && new FileInfo(f).Length > 0;
                    if (Path.GetFileName(f) == "status.txt" || Path.GetFileName(f) == "exit.txt" || Path.GetFileName(f) == "notices.txt") continue;
                    if (lost || Look.Contains(Path.GetFileName(f))) File.Copy(f, to, true);
                }
                catch (Exception ex) { Log.Crash(ex); }
        }

        static void Forget()
        {
            Clean(new[] { JobFile, OpenedFile });
            try { Wipe(ReadyDir); } catch (Exception hid) { Log.Hidden(hid); }
            if (Note("close").Length > 0) SetNote("close", null);
        }

        // Refill is uninstalled and the settings stay: its own copies for updating don't
        public static void Leave() { try { Wipe(Dir); } catch (Exception hid) { Log.Hidden(hid); } }

        // at a start: what an earlier update left. A helper that is still at work keeps its own files
        public static void Tidy(string mine, string exe = null)
        {
            try
            {
                if (exe != null) Clean(Asides(exe));
                if (!Directory.Exists(Dir) || Pending) return;
                foreach (var h in Directory.GetDirectories(Dir, "helper-*")) try { if (DateTime.UtcNow - Directory.GetCreationTimeUtc(h) > TimeSpan.FromMinutes(15)) Directory.Delete(h, true); } catch (Exception hid) { Log.Hidden(hid); }
                if (File.Exists(JobFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(JobFile) > TimeSpan.FromMinutes(15)) Clean(new[] { JobFile, OpenedFile });
                if (Directory.Exists(ReadyDir) && Ready(mine) == null) Wipe(ReadyDir);   // already in (Minibar), or never whole
                if (!Getting) { Clean(Directory.GetFiles(Dir, "*.part")); Wipe(ReadyDir + ".tmp"); }
                string failed = Note("failed"); if (failed.Length > 0 && !UpdateCheck.Newer(failed, mine)) SetNote("failed", null);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
    }
}
