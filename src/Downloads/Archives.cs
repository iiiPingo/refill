using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // How far an unpack or a compress is, for the window that shows it. Written by the worker, read from any thread
    sealed class ArchiveProgress
    {
        readonly object gate = new object();
        readonly Queue<(double at, long done)> seen = new Queue<(double at, long done)>();
        readonly Stopwatch watch = Stopwatch.StartNew();
        public Func<double> Seconds;       // tests: a hand-stepped clock
        const double Window = 5;           // the speed is over the last few seconds

        volatile bool cancelled;
        volatile string current = "";
        long total, done;

        public ArchiveProgress() { Seconds = () => watch.Elapsed.TotalSeconds; }

        public bool Cancelled => cancelled;
        public void Cancel() => cancelled = true;
        public string Current { get => current; internal set => current = value ?? ""; }   // the file it is at; may be empty

        public long Total { get { lock (gate) return total; } }   // unpacked bytes; 0 = not known
        public long Done { get { lock (gate) return done; } }
        public int Percent { get { lock (gate) return total <= 0 ? -1 : (int)Math.Min(100, done * 100.0 / total); } }   // -1 = not known

        internal void Start(long bytes) { lock (gate) { total = bytes; done = 0; seen.Clear(); seen.Enqueue((Seconds(), 0)); } }
        internal void SetTotal(long bytes) { lock (gate) total = bytes; }   // known only once the work is under way

        internal void At(long bytes)
        {
            lock (gate)
            {
                if (total > 0) bytes = Math.Min(bytes, total);
                if (bytes <= done) return;   // never backwards
                done = bytes;
                double now = Seconds();
                seen.Enqueue((now, done));
                while (seen.Count > 2 && now - seen.Peek().at > Window) seen.Dequeue();
            }
        }
        internal void AtPercent(int percent) => At((long)(Total * (percent / 100.0)));

        public double Speed   // bytes a second; 0 = not known yet
        {
            get
            {
                lock (gate)
                {
                    if (seen.Count < 2) return 0;
                    var first = seen.Peek();
                    double t = Seconds() - first.at;   // up to now, so a stall slows it down
                    return t < 0.3 ? 0 : (done - first.done) / t;
                }
            }
        }

        public TimeSpan? Left   // null = not known yet
        {
            get
            {
                double speed = Speed; long togo;
                lock (gate) togo = total - done;
                if (Total <= 0 || speed < 1) return null;
                return TimeSpan.FromSeconds(Math.Min(togo / speed, 359999));
            }
        }
    }

    // Split archives: x.part1.rar ..., x.rar + x.r00 ..., x.7z.001 ..., x.zip.001 ..., x.z01 ... + x.zip
    static class ArchiveSet
    {
        static readonly Regex PartRar = new Regex(@"^(.*)\.part(\d+)\.rar$", RegexOptions.IgnoreCase);
        static readonly Regex Numbered = new Regex(@"^(.*\.(?:7z|zip))\.(\d{2,})$", RegexOptions.IgnoreCase);
        static readonly Regex OldRar = new Regex(@"^(.*)\.r(\d\d)$", RegexOptions.IgnoreCase);
        static readonly Regex OldZip = new Regex(@"^(.*)\.z(\d\d)$", RegexOptions.IgnoreCase);

        // what every part of one set shares, and this part's number (0 = the file it is opened from in the old styles)
        static string Key(string name, out int number)
        {
            number = 0;
            Match m;
            if ((m = PartRar.Match(name)).Success && int.TryParse(m.Groups[2].Value, out number)) return m.Groups[1].Value + "|part";
            if ((m = Numbered.Match(name)).Success && int.TryParse(m.Groups[2].Value, out number)) return m.Groups[1].Value + "|num";
            if ((m = OldRar.Match(name)).Success) { number = int.Parse(m.Groups[2].Value) + 1; return m.Groups[1].Value + "|rar"; }
            if ((m = OldZip.Match(name)).Success) { number = int.Parse(m.Groups[2].Value); return m.Groups[1].Value + "|zip"; }
            string e = Path.GetExtension(name).ToLowerInvariant();
            return e == ".rar" || e == ".zip" ? Path.GetFileNameWithoutExtension(name) + "|" + e.Substring(1) : null;
        }

        // any archive file, including later parts of a split set
        public static bool IsAnyPart(string path) => Unpack.IsArchive(path) || Key(Path.GetFileName(path ?? ""), out _) != null;

        // the two files are parts of one archive, in one folder
        public static bool Same(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            string ka = Key(Path.GetFileName(a), out _), kb = Key(Path.GetFileName(b), out _);
            return ka != null && string.Equals(ka, kb, StringComparison.OrdinalIgnoreCase) && Paths.Same(Path.GetDirectoryName(a), Path.GetDirectoryName(b));
        }

        // every part there is, in order. One file for an archive that isn't split
        public static List<string> Parts(string path) => Numbers(path).Select(x => x.file).ToList();

        static List<(string file, int number)> Numbers(string path)
        {
            var list = new List<(string file, int number)>();
            string key = Key(Path.GetFileName(path), out _);
            try
            {
                if (key != null)
                    foreach (var f in Directory.GetFiles(Path.GetDirectoryName(Paths.Full(path))))
                        if (string.Equals(Key(Path.GetFileName(f), out int n), key, StringComparison.OrdinalIgnoreCase)) list.Add((f, n));
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return list.Count == 0 ? new List<(string file, int number)> { (path, 0) } : list.OrderBy(x => x.number).ToList();
        }

        // the part an archive is opened from, whichever part was picked
        public static string First(string path)
        {
            string key = Key(Path.GetFileName(path ?? ""), out int number);
            if (key == null) return path;
            var all = Numbers(path);
            bool old = key.EndsWith("|rar") || key.EndsWith("|zip");
            var first = all.FirstOrDefault(x => x.number == (old ? 0 : 1)).file;
            return first ?? path;
        }

        // the names the parts after the first one would have, in order without end
        public static IEnumerable<string> Later(string first)
        {
            string dir = Path.GetDirectoryName(first), n = Path.GetFileName(first), e = Path.GetExtension(n).ToLowerInvariant();
            var m = Regex.Match(n, @"^(.*\.part)(\d+)(\.rar)$|^(.*\.(?:7z|zip)\.)(\d{2,})()$", RegexOptions.IgnoreCase);
            int g = m.Groups[2].Success ? 1 : 4;
            string stem = Path.GetFileNameWithoutExtension(n);
            for (int i = 0; i < 99999; i++)
            {
                if (m.Success) yield return Path.Combine(dir, m.Groups[g].Value + (i + 2).ToString().PadLeft(m.Groups[g + 1].Length, '0') + m.Groups[g + 2].Value);
                else if (e == ".rar" && i < 100) yield return Path.Combine(dir, stem + ".r" + i.ToString("00"));
                else if (e == ".zip" && i < 99) yield return Path.Combine(dir, stem + ".z" + (i + 1).ToString("00"));
                else yield break;
            }
        }

        // the first part that isn't there though later ones are ("part 2"), or null
        public static string Missing(string path)
        {
            string key = Key(Path.GetFileName(path ?? ""), out _);
            if (key == null) return null;
            var have = new HashSet<int>(Numbers(path).Select(x => x.number));
            bool old = key.EndsWith("|rar") || key.EndsWith("|zip");
            if (old && !have.Contains(0)) return "the ." + key.Substring(key.LastIndexOf('|') + 1) + " file";
            for (int i = 1; i < have.Max(); i++) if (!have.Contains(i)) return "part " + (key.EndsWith("|rar") ? i + 1 : i);
            return null;
        }
    }

    enum PackLevel { Fast, Balanced, Smallest }

    sealed class PackAsk
    {
        public List<string> Paths = new List<string>();   // files and folders, from anywhere
        public string Folder;                             // where it goes; null = beside the first one
        public string Name;                               // without an ending; null = named after what is in it
        public string Type = "zip";                       // zip | 7z
        public PackLevel Level = PackLevel.Balanced;
        public string Password;                           // null or "" = none
        public bool HideNames;                            // 7z with a password only
        public ArchiveProgress Progress;
    }

    sealed class PackResult
    {
        public string File, Error;     // one of them
        public bool Cancelled;
        public int LinksLeftOut;       // links to other places are never followed or packed
    }

    // Makes a zip or 7z with 7-Zip (Refill's Archives pack, or an installed one). The originals are only read. It is made in a
    // hidden working folder and moved out whole, so a stopped or failed one never leaves half an archive behind.
    static class Archives
    {
        public const string NeedsPack = "Refill's Archives pack isn't installed.";
        public static bool Ready => Unpack.IsSevenZip(Unpack.Tool());

        // what the archive is called when nobody says: the one thing in it, or the folder they are in
        public static string DefaultName(IList<string> paths)
        {
            string first = paths[0].TrimEnd('\\', '/');
            string n = paths.Count == 1 ? Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first)
                : Path.GetFileName((Path.GetDirectoryName(first) ?? "").TrimEnd('\\', '/'));
            n = Downloads.CleanName(n ?? "");
            return n.Length > 0 ? n : "Archive";
        }

        // why this password can't be used, or null
        public static string PasswordNo(string type, string password)
        {
            if (string.IsNullOrEmpty(password)) return null;
            if (password.Any(c => c < ' ')) return "That password has a character that can't be typed.";
            if (type == "zip" && password.Any(c => c > '~')) return "A ZIP password can only have plain English letters, numbers and signs. Use 7z for this one.";
            return null;
        }

        public static PackResult Compress(PackAsk ask)
        {
            var r = new PackResult();
            var p = ask.Progress ?? new ArchiveProgress();
            PackResult No(string why) { r.Error = why; return r; }

            string tool = Unpack.Tool();
            if (tool == null || !Unpack.IsSevenZip(tool)) return No(NeedsPack);
            if (ask.Type != "zip" && ask.Type != "7z") return No("Refill can only make ZIP and 7z archives.");
            string no = PasswordNo(ask.Type, ask.Password);
            if (no != null) return No(no);
            var paths = ask.Paths.Select(x => Paths.Full(x).TrimEnd('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (paths.Count == 0) return No("There is nothing to compress.");
            var twice = paths.GroupBy(x => Path.GetFileName(x), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (twice != null && twice.Key.Length > 0) return No("Two of them are called " + twice.Key + ". Compress them one at a time.");

            // what is in it: the size for the progress, and the links to leave out
            long total = 0;
            var links = new List<string>();
            foreach (var x in paths)
            {
                string name = Path.GetFileName(x);
                if (name.Length == 0 || x.EndsWith(":")) return No("Pick files or folders, not a whole drive.");
                if (!Paths.Exists(x)) return No(name + " isn't there any more.");
                if (FileOps.IsLink(x)) return No(name + " is only a link to another place.");
                if (File.Exists(x)) { total += new FileInfo(x).Length; continue; }
                FileOps.Walk(x, f =>
                {
                    if (FileOps.IsLink(f)) links.Add(f.FullName.Substring(x.Length - name.Length));
                    else if (f is FileInfo fi) total += fi.Length;
                    return !p.Cancelled;
                });
            }
            if (p.Cancelled) { r.Cancelled = true; return No("Cancelled."); }

            string folder = ask.Folder == null ? Path.GetDirectoryName(paths[0]) : Paths.Full(ask.Folder);
            string title = string.IsNullOrWhiteSpace(ask.Name) ? DefaultName(paths) : Downloads.CleanName(ask.Name);
            if (title.Length == 0) title = "Archive";
            string tmp = Path.Combine(folder, Unpack.TempPrefix + Guid.NewGuid().ToString("N").Substring(0, 8));
            var mine = UnpackLeft.Begin(tmp);
            try
            {
                Unpack.MakeTemp(tmp);
                // put inside a folder that is being compressed: the working folder itself stays out
                foreach (var x in paths) if (Paths.Under(tmp, x)) links.Add(tmp.Substring(x.Length - Path.GetFileName(x).Length));
                string made = Path.Combine(tmp, "archive." + ask.Type), list = Path.Combine(tmp, "in.txt"), skip = Path.Combine(tmp, "skip.txt");
                var plain = new UTF8Encoding(false);
                File.WriteAllLines(list, paths, plain);
                File.WriteAllLines(skip, links, plain);
                bool locked = !string.IsNullOrEmpty(ask.Password);
                string args = "a -t" + ask.Type + " -mx=" + (ask.Level == PackLevel.Fast ? 1 : ask.Level == PackLevel.Smallest ? 9 : 5)
                    + " -y -bb0 -bsp1 -sccUTF-8 -scsUTF-8 -spd -ssw"
                    + (ask.Type == "zip" ? " -mcu=on" : "")   // Arabic names read the same on every PC
                    + (locked ? " -p" + (ask.Type == "zip" ? " -mem=AES256" : ask.HideNames ? " -mhe=on" : "") : "")
                    + (links.Count > 0 ? " -x@" + Unpack.Q(skip) : "") + " -i@" + Unpack.Q(list) + " -- " + Unpack.Q(made);
                p.Start(total);
                bool full = false;
                int code = Unpack.Exec(tool, args, 24 * 60, out string output, () => p.Cancelled || (full = Unpack.Full(folder)), null, locked ? ask.Password : null, p);
                if (p.Cancelled) { r.Cancelled = true; return No("Cancelled."); }
                if (full) return No("Not enough disk space.");
                if (code != 0 || !File.Exists(made))
                {
                    Log.Write("compress failed (" + code + "): " + Unpack.Tail(output));
                    // 1 = it finished, but some files couldn't be read. An archive that misses files isn't kept
                    var bad = Regex.Match(output, @"^(?:WARNING: )?([A-Za-z]:\\.+?|\\\\.+?) : (.+)$", RegexOptions.Multiline);
                    return No(bad.Success ? "Couldn't read " + Path.GetFileName(bad.Groups[1].Value.Trim()) + ". It may be open in another program."
                        : Regex.IsMatch(output, "space|ENOSPC", RegexOptions.IgnoreCase) ? "Not enough disk space." : "7-Zip couldn't make the archive.");
                }
                p.At(total);
                string to = Mover.FreeName(folder, title + "." + ask.Type);
                Unpack.Patiently(() => File.Move(made, to), () => !File.Exists(to));
                r.File = to;
                r.LinksLeftOut = links.Count(x => x.IndexOf(Unpack.TempPrefix, StringComparison.Ordinal) < 0);
                return r;
            }
            catch (Exception ex) { return No(ex.Message); }
            finally
            {
                Unpack.RemoveTemp(tmp);
                UnpackLeft.End(tmp, mine);
            }
        }

        // reads the whole archive and checks it against its own checksums; nothing is written. Error null = it is fine
        public static UnpackResult Test(string archive, string password = null, ArchiveProgress progress = null)
        {
            var r = new UnpackResult();
            archive = ArchiveSet.First(archive);
            string tool = Unpack.Tool();
            if (!File.Exists(archive)) { r.Error = "the file isn't there any more"; return r; }
            if ((r.Error = Shrink.HalfOut(archive)) != null) return r;
            if (tool == null || !Unpack.IsSevenZip(tool)) { r.Error = NeedsPack; return r; }
            string gone = ArchiveSet.Missing(archive);
            if (gone != null) { r.Error = gone + " is missing"; return r; }
            var p = progress ?? new ArchiveProgress();
            long total = 0;
            // an ordinary zip of many files is checked here, several at once (1,500 files: 0.2 s against 7-Zip's 0.8)
            var zip = string.IsNullOrEmpty(password) && FastArchive.On ? FastZip.Read(archive) : null;
            if (zip != null && !zip.BigFiles())
            {
                total = zip.Entries.Sum(e => e.Size);
                p.Start(total);
                if (zip.Test(() => p.Cancelled, p)) { p.At(total); return r; }
                if (p.Cancelled) { r.Cancelled = true; r.Error = "cancelled"; return r; }
            }
            // 7-Zip does it (and says what is wrong); the size for the progress bar is read beside it, not before it
            p.Start(0);
            var listing = System.Threading.Tasks.Task.Run(() =>
            {
                long all = 0;
                Unpack.List(tool, archive, (n, size) => all += Math.Max(0, size), null, () => p.Cancelled, password);
                p.SetTotal(total = all);
            });
            int code = Unpack.Exec(tool, "t -bb0 -bsp1 -sccUTF-8" + Unpack.Pass(password) + " -- " + Unpack.Q(archive), 24 * 60, out string output, () => p.Cancelled, null, password, p);
            try { listing.Wait(); } catch (AggregateException ex) { Log.Write("test: " + ex.GetBaseException().Message); }
            if (p.Cancelled) { r.Cancelled = true; r.Error = "cancelled"; }
            else if (code != 0) Unpack.Explain(r, code, output, password);
            else p.At(total);
            return r;
        }
    }
}
