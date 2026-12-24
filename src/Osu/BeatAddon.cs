// Ported from Pour (the same author's video app).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // BeatSnap is an optional add-on inside osu! Mode. Refill.exe carries its screens but none of the outside files it needs:
    // those are downloaded only when Install is clicked, from their authors' own releases, into %LOCALAPPDATA%\Refill\beatsnap (or Pour's installed copy is used as it is).
    // Versions are fixed, and every file is checked (SHA256) after downloading and again before it is used.

    sealed class BsPart
    {
        public string Name;                         // for messages
        public string Url, ArchiveSha;              // what is downloaded
        public string Entry, File, FileSha;         // the one file taken out of it
    }

    static class BsAddon
    {
        // osu! memory reader by Piotrekol (GPL-3.0), https://github.com/Piotrekol/ProcessMemoryDataFinder
        // star rating by Francesco149: oppai-ng (public domain), https://github.com/Francesco149/oppai-ng
        public static BsPart[] Parts =
        {
            new BsPart
            {
                Name = "ProcessMemoryDataFinder 0.8.5",
                Url = "https://api.nuget.org/v3-flatcontainer/processmemorydatafinder/0.8.5/processmemorydatafinder.0.8.5.nupkg",
                ArchiveSha = "65E4E0EEEFDC94B9215744BA4AD2866900B3493659B12603151E244A0482DC26",
                Entry = "lib/net472/ProcessMemoryDataFinder.dll", File = "ProcessMemoryDataFinder.dll",
                FileSha = "C7AE6A4009DAB08D134E1B9E3C4633A16F005D08407AB45091A04B649FB44E3D"
            },
            new BsPart
            {
                Name = "OsuMemoryDataProvider 0.10.3",
                Url = "https://api.nuget.org/v3-flatcontainer/osumemorydataprovider/0.10.3/osumemorydataprovider.0.10.3.nupkg",
                ArchiveSha = "E1DBCB3CA58260290D76C5539B44B9508E355BC45735719AF9EEBEB9840ADEB0",
                Entry = "lib/net472/OsuMemoryDataProvider.dll", File = "OsuMemoryDataProvider.dll",
                FileSha = "22C784AE452A5AFF0466574B53FAA3FD4533A6CACAC98982115C22DA0B4CE21E"
            },
            new BsPart
            {
                Name = "oppai-ng 4.1.0",
                Url = "https://github.com/Francesco149/oppai-ng/releases/download/4.1.0/oppai-4.1.0-windows-x64.zip",
                ArchiveSha = "1D379F639A83AFC4E2CFD60EEF0DBBBB138D517EB35AEFDBC028CE13BBC47434",
                Entry = "oppai-4.1.0-windows-x64/oppai.exe", File = "oppai.exe",
                FileSha = "58190491C989C294BD3AD8E6512C2580562411D6B70033E8926DBD5A71DB2D25"
            }
        };

        public const string SizeText = "0.5 MB download";
        const int MaxFile = 4 * 1024 * 1024;

        static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static string OwnDir => Path.Combine(Local, "Refill", "beatsnap");
        public static string PourDir => Path.Combine(Local, "Pour", "beatsnap");
        static string dir;
        static bool? installed;

        static bool Complete(string folder) => Parts.All(p => File.Exists(Path.Combine(folder, p.File)));

        // Pour's copy when it has one (no second download), else Refill's own. Tests point this at their own folder
        public static string Dir { get => dir ?? (Complete(PourDir) ? PourDir : OwnDir); set { dir = value; installed = null; } }
        public static bool Borrowed => Dir == PourDir;   // Pour's copy: never written or removed from here

        public static string PathOf(string file) => Path.Combine(Dir, file);

        // asked while painting, so the answer is kept until something changes it
        public static bool Installed => installed ?? (installed = Parts.All(p => File.Exists(PathOf(p.File)))).Value;
        public static void Recheck() => installed = null;

        public static string Sha(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        static bool Matches(byte[] bytes, string sha) => string.Equals(Sha(bytes), sha, StringComparison.OrdinalIgnoreCase);

        // the file's contents, only if they are exactly the expected ones
        public static byte[] ReadVerified(string file)
        {
            var part = Parts.First(p => p.File == file);
            byte[] bytes = File.ReadAllBytes(PathOf(file));
            if (!Matches(bytes, part.FileSha)) throw new InvalidDataException("BeatSnap's " + file + " has changed. Uninstall it and install again");
            return bytes;
        }

        // Nothing is written until all three have arrived and passed their checks. fetch is swapped by the tests
        public static async Task InstallAsync(Action<string> progress, CancellationToken ct, Func<BsPart, CancellationToken, Task<byte[]>> fetch = null)
        {
            fetch = fetch ?? Download;
            var got = new List<KeyValuePair<string, byte[]>>();
            for (int i = 0; i < Parts.Length; i++)
            {
                var p = Parts[i];
                ct.ThrowIfCancellationRequested();
                progress("Downloading " + (i + 1) + " of " + Parts.Length + "…");
                byte[] archive = await fetch(p, ct).ConfigureAwait(false);
                byte[] file = archive != null && Matches(archive, p.ArchiveSha) ? Extract(archive, p.Entry) : null;
                if (file == null || !Matches(file, p.FileSha)) throw new InvalidDataException(p.Name + " failed its safety check");
                got.Add(new KeyValuePair<string, byte[]>(p.File, file));
            }
            ct.ThrowIfCancellationRequested();
            try
            {
                if (Borrowed) Dir = OwnDir;
                Directory.CreateDirectory(Dir);
                foreach (var kv in got)
                {
                    string target = PathOf(kv.Key), tmp = target + ".part";
                    File.WriteAllBytes(tmp, kv.Value);
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(tmp, target);
                }
            }
            finally { installed = null; }
        }

        static async Task<byte[]> Download(BsPart p, CancellationToken ct)
        {
            using (var wc = new WebClient())
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (limit.Token.Register(wc.CancelAsync))
            {
                limit.CancelAfter(TimeSpan.FromMinutes(2));
                wc.Headers[HttpRequestHeader.UserAgent] = "Refill/1.0";
                try { return await wc.DownloadDataTaskAsync(new Uri(p.Url)).ConfigureAwait(false); }
                catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
                catch (Exception) when (limit.IsCancellationRequested) { throw new TimeoutException("The download took too long"); }
            }
        }

        // only the one named file, so nothing else in the archive can land anywhere
        static byte[] Extract(byte[] archive, string entry)
        {
            using (var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read))
            {
                var e = zip.GetEntry(entry);
                if (e == null || e.Length > MaxFile) return null;
                using (var input = e.Open())
                using (var output = new MemoryStream())
                {
                    input.CopyTo(output);
                    return output.ToArray();
                }
            }
        }

        // only ever a folder called "beatsnap" inside a folder called "Refill": a wrong path deletes nothing
        public static bool SafeToDelete(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return false;
            try
            {
                if (!Path.IsPathRooted(folder)) return false;
                var d = new DirectoryInfo(Path.GetFullPath(folder).TrimEnd('\\', '/'));
                return d.Name.Equals("beatsnap", StringComparison.OrdinalIgnoreCase)
                    && d.Parent?.Parent != null && d.Parent.Name.Equals("Refill", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // removes the downloaded files and BeatSnap's unpacked copies of dropped maps. Refill's settings, presets,
        // maps that were made and osu! backups all live elsewhere. Returns what went wrong, or null
        public static string Uninstall()
        {
            if (!SafeToDelete(Dir)) return "Unexpected folder, nothing removed";
            try
            {
                // the three files first, so a half finished removal still counts as not installed
                foreach (var p in Parts) if (File.Exists(PathOf(p.File))) File.Delete(PathOf(p.File));
                if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Crash(ex);
                return "Some files are in use. Restart Refill and retry";
            }
            finally { installed = null; }
        }

        static readonly object gate = new object();
        static Assembly reader;

        // the memory reader is loaded from checked bytes, so the files on disk stay free to be removed
        public static Assembly LoadReader()
        {
            lock (gate)
            {
                if (reader != null) return reader;
                var finder = Assembly.Load(ReadVerified("ProcessMemoryDataFinder.dll"));
                var data = Assembly.Load(ReadVerified("OsuMemoryDataProvider.dll"));
                AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
                {
                    string name = new AssemblyName(e.Name).Name;
                    return name == finder.GetName().Name ? finder : name == data.GetName().Name ? data : null;
                };
                return reader = data;
            }
        }
    }

    // every program BeatSnap starts (ffmpeg, the star rating tool) is listed here, so leaving BeatSnap can end them all
    static class BsProcs
    {
        static readonly List<Process> running = new List<Process>();

        // starts it, unless BeatSnap has been left in the meantime
        public static bool Start(Process p, CancellationToken ct)
        {
            lock (running)
            {
                if (ct.IsCancellationRequested) return false;
                p.Start();
                running.Add(p);
                return true;
            }
        }

        // call before disposing the process
        public static void Done(Process p) { lock (running) running.Remove(p); }

        public static void KillAll()
        {
            lock (running)
            {
                foreach (var p in running)
                    try { if (!p.HasExited) { p.Kill(); p.WaitForExit(2000); } }
                    catch (Exception hid) { Log.Hidden(hid); }       // it ended on its own just now
                running.Clear();
            }
        }

        public static int Count { get { lock (running) return running.Count; } }
    }
}
