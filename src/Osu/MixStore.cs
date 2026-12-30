using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace Refill
{
    // Where the mixer keeps its things, and the .osk files and working copies it needs. Everything is under Refill's own
    // data folder; Pour's presets are read and never written.
    static class MixStore
    {
        static string Root => Path.Combine(Paths.DataDir, "osu-mix");
        public static string WorkRoot => Path.Combine(Root, "work");
        public static string PresetsRoot => Path.Combine(Root, "presets");
        public static string BackupsRoot => Path.Combine(Root, "backups");
        public static string PourPresetsRoot => Path.Combine(PourLink.Dir, "osu-presets");

        // removed skins, presets and backups go to the Recycle Bin; tests swap this
        public static Action<string> Trash = path =>
        {
            Exception failed = null;
            var t = new Thread(() =>
            {
                try { if (!Native.Recycle(path)) failed = new Exception(Native.LastRecycleWhy ?? "Windows couldn't move it to the Recycle Bin."); }
                catch (Exception ex) { failed = ex; }
            }) { IsBackground = true };
            if (Environment.OSVersion.Platform == PlatformID.Win32NT) t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (failed != null) throw failed;
        };

        public static string NewWork()
        {
            string dir = Path.Combine(WorkRoot, "work-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        // working copies left over from an earlier run
        public static void CleanWork(DateTime? now = null)
        {
            try
            {
                if (!Directory.Exists(WorkRoot)) return;
                var limit = (now ?? DateTime.UtcNow).AddHours(-1);
                foreach (var d in Directory.EnumerateDirectories(WorkRoot, "work-*"))
                    if (Directory.GetCreationTimeUtc(d) < limit) Delete(d);
            }
            catch (Exception ex) { Log.Hidden(ex); }
        }

        // only for folders the mixer made itself: gone at once, not to the Recycle Bin
        public static void Delete(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    var a = File.GetAttributes(f);
                    if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(dir, true);
            }
            catch (Exception ex) { Log.Hidden(ex); }
        }

        // runs a tool without a window; cancelling kills it
        public static int Run(string exe, string args, string workDir, CancellationToken ct, out string output, int timeoutMs = 180000)
        {
            var text = new StringBuilder();
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workDir, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = new Process { StartInfo = psi })
            {
                DataReceivedEventHandler take = (o, e) => { if (e.Data != null) lock (text) if (text.Length < 200000) text.AppendLine(e.Data); };
                p.OutputDataReceived += take;
                p.ErrorDataReceived += take;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                var watch = Stopwatch.StartNew();
                while (!p.WaitForExit(100))
                {
                    if (ct.IsCancellationRequested || watch.ElapsedMilliseconds > timeoutMs)
                    {
                        try { p.Kill(); p.WaitForExit(3000); } catch (Exception ex) { Log.Hidden(ex); }
                        ct.ThrowIfCancellationRequested();
                        output = "timed out";
                        return -1;
                    }
                }
                p.WaitForExit();
                lock (text) output = text.ToString();
                return p.ExitCode;
            }
        }

        // unpacks a .osk into destDir: nothing may land outside it
        public static void Extract(string archive, string destDir, CancellationToken ct = default(CancellationToken))
        {
            destDir = Path.GetFullPath(destDir).TrimEnd('\\', '/');
            Directory.CreateDirectory(destDir);
            using (var zip = ZipFile.OpenRead(archive))
            {
                if (zip.Entries.Count > 20000 || zip.Entries.Sum(e => e.Length) > 1500L * 1024 * 1024) throw new Exception("That skin file is too big to open.");
                foreach (var entry in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string name = entry.FullName.Replace('\\', '/');
                    if (ZipCheck.Unsafe(name)) throw new Exception("This archive has paths that would unpack outside the skin folder.");
                    if (name.EndsWith("/") || name.Length == 0) continue;
                    string to = Path.Combine(destDir, string.Join(Path.DirectorySeparatorChar.ToString(), name.Split('/').Where(p => p != "." && p.Length > 0).Select(CleanName)));
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    using (var from = entry.Open())
                    using (var file = File.Create(to)) from.CopyTo(file);
                }
            }
            if (!OsuPaths.IsValidSkinDir(destDir)) throw new Exception("That file doesn't look like an osu! skin.");
            OsuPaths.FlattenSkinDirectoryIfNested(destDir);
        }

        static string CleanName(string part)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) part = part.Replace(c, '_');
            part = part.TrimEnd('.', ' ');
            return part.Length == 0 ? "_" : part;
        }

        // a private, flat copy of a skin folder or archive
        public static void Open(string source, string destDir, CancellationToken ct = default(CancellationToken))
        {
            if (Directory.Exists(source))
            {
                CopyTree(source, destDir, ct);
                if (!OsuPaths.IsValidSkinDir(destDir)) throw new Exception("That folder doesn't look like an osu! skin.");
                OsuPaths.FlattenSkinDirectoryIfNested(destDir);
            }
            else if (File.Exists(source)) Extract(source, destDir, ct);
            else throw new FileNotFoundException("The skin is no longer there: " + Path.GetFileName(source));
        }

        public static void CopyTree(string src, string dst, CancellationToken ct = default(CancellationToken))
        {
            Directory.CreateDirectory(dst);
            string root = Path.GetFullPath(src).TrimEnd('\\', '/');
            foreach (var d in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(dst, d.Substring(root.Length + 1)));
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                string to = Path.Combine(dst, f.Substring(root.Length + 1));
                File.Copy(f, to, true);
                var a = File.GetAttributes(to);
                if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(to, a & ~FileAttributes.ReadOnly);
            }
        }

        // packs the contents of a skin folder into a .osk (a plain zip)
        public static void Pack(string skinDir, string oskPath, CancellationToken ct = default(CancellationToken))
        {
            var files = MixManifest.Files(skinDir).Where(f => !f.StartsWith(".") && (File.GetAttributes(MixManifest.Full(skinDir, f)) & FileAttributes.Hidden) == 0).ToList();
            if (files.Count == 0) throw new Exception("There is nothing to pack.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(oskPath)));
            string part = oskPath + ".part";
            try
            {
                using (var to = File.Create(part))
                using (var zip = new ZipArchive(to, ZipArchiveMode.Create))
                    foreach (var f in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        using (var from = File.OpenRead(MixManifest.Full(skinDir, f)))
                        using (var entry = zip.CreateEntry(f, CompressionLevel.Optimal).Open()) from.CopyTo(entry);
                    }
                if (File.Exists(oskPath)) File.Replace(part, oskPath, null);
                else File.Move(part, oskPath);
            }
            finally { try { if (File.Exists(part)) File.Delete(part); } catch (Exception ex) { Log.Hidden(ex); } }
        }

        public static string SafeName(string raw, int max = 100)
        {
            string n = raw ?? "";
            foreach (char c in Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*")) n = n.Replace(c, '_');
            n = n.Trim().TrimStart('.', '_').Trim();
            if (n.Length > max) n = n.Substring(0, max);
            n = n.TrimEnd('.', ' ');
            if (n.Length == 0 || n.Equals("Default", StringComparison.OrdinalIgnoreCase) || n.Equals("User", StringComparison.OrdinalIgnoreCase)) n = "Mixed skin";
            return n;
        }

        public static string OneLine(string v) => (v ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
    }

    // ---------------------------------------------------------------- backups of skins changed in place
    sealed class MixBackup
    {
        public string Dir, Name, Original;
        public bool IsFolder;
        public DateTime Created;
        public long Bytes;

        public static MixBackup Create(string target, CancellationToken ct = default(CancellationToken))
        {
            bool folder = Directory.Exists(target);
            target = Path.GetFullPath(target).TrimEnd('\\', '/');
            string name = folder ? Path.GetFileName(target) : Path.GetFileNameWithoutExtension(target);
            var now = DateTime.Now;
            string id = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "_" + MixStore.SafeName(name, 60);
            string dir = Path.Combine(MixStore.BackupsRoot, id);
            for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(MixStore.BackupsRoot, id + "_" + i);
            try
            {
                if (folder) MixStore.CopyTree(target, Path.Combine(dir, "skin"), ct);
                else
                {
                    Directory.CreateDirectory(Path.Combine(dir, "file"));
                    File.Copy(target, Path.Combine(dir, "file", Path.GetFileName(target)), false);
                }
                long bytes = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
                File.WriteAllLines(Path.Combine(dir, "backup.ini"), new[]
                {
                    "name=" + name, "original=" + target, "kind=" + (folder ? "folder" : "file"),
                    "created=" + now.Ticks.ToString(CultureInfo.InvariantCulture), "bytes=" + bytes.ToString(CultureInfo.InvariantCulture)
                }, Encoding.UTF8);
            }
            catch { MixStore.Delete(dir); throw; }
            return Read(dir);
        }

        static MixBackup Read(string dir)
        {
            string ini = Path.Combine(dir, "backup.ini");
            if (!File.Exists(ini)) return null;
            var b = new MixBackup { Dir = dir };
            foreach (var line in File.ReadAllLines(ini, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i), v = line.Substring(i + 1);
                if (k == "name") b.Name = v;
                else if (k == "original") b.Original = v;
                else if (k == "kind") b.IsFolder = v == "folder";
                else if (k == "bytes" && long.TryParse(v, out var n) && n > 0) b.Bytes = n;
                else if (k == "created" && long.TryParse(v, out var t) && t > 0 && t < DateTime.MaxValue.Ticks) b.Created = new DateTime(t);
            }
            return string.IsNullOrEmpty(b.Original) ? null : b;
        }

        public static List<MixBackup> List()
        {
            var list = new List<MixBackup>();
            try
            {
                if (Directory.Exists(MixStore.BackupsRoot))
                    foreach (var d in Directory.EnumerateDirectories(MixStore.BackupsRoot))
                        try { var b = Read(d); if (b != null) list.Add(b); } catch (Exception ex) { Log.Hidden(ex); }
            }
            catch (Exception ex) { Log.Crash(ex); }
            return list.OrderByDescending(b => b.Created).ToList();
        }

        // puts the saved copy back where it came from; what was there goes to the Recycle Bin
        public void Restore()
        {
            if (IsFolder)
            {
                string saved = Path.Combine(Dir, "skin");
                if (!Directory.Exists(saved)) throw new Exception("The backup is missing its files.");
                MixConvert.ReplaceFolder(saved, Original, MixStore.Trash, CancellationToken.None);
            }
            else
            {
                string saved = Path.Combine(Dir, "file", Path.GetFileName(Original));
                if (!File.Exists(saved)) throw new Exception("The backup is missing its file.");
                Directory.CreateDirectory(Path.GetDirectoryName(Original));
                if (File.Exists(Original)) MixStore.Trash(Original);
                File.Copy(saved, Original, true);
            }
        }

        public void Delete() => MixStore.Trash(Dir);
    }

    // ---------------------------------------------------------------- making the mixed skin
    sealed class MixSlot
    {
        public string Path;         // a preset folder, skin folder or .osk
        public string Label;        // used in the new skin's name
        public MixSlot(string path, string label) { Path = path; Label = label; }
    }

    sealed class MixRequest
    {
        public List<string> Targets = new List<string>();
        public Dictionary<MixPart, MixSlot> Slots = new Dictionary<MixPart, MixSlot>();
        public MixTweaks Tweaks = new MixTweaks();
        public bool InPlace;
        public string Name;             // single new copy only; empty = automatic
        public bool ToStable, ToOsk;
        public string StableSkinsDir, OskDir, FfmpegExe;
    }

    sealed class MixResult
    {
        public string Target, Name, FolderPath, OskPath, Error;
        public MixBackup Backup;
        public List<string> Notes = new List<string>();
        public bool Ok => Error == null;
    }

    // cancelled after some skins were already done: which ones, so nobody is told that nothing changed
    sealed class MixStopped : OperationCanceledException
    {
        public readonly List<MixResult> Done;
        public MixStopped(List<MixResult> done) : base("Cancelled.") { Done = done; }
        public static string Say(int done, int all, bool inPlace) =>
            done == 0 ? "Cancelled. Nothing was changed."
            : "Cancelled. " + (all == 1 ? "The skin was already " + (inPlace ? "replaced" : "made") : done + " of " + all + (inPlace ? " skins were already replaced" : " skins were already made")) + (inPlace ? ". The old ones are under Backups below." : ".");
    }

    static class MixConvert
    {
        public static string Tag(MixRequest r)
        {
            var labels = r.Slots.Values.Select(v => v.Label).Where(l => !string.IsNullOrWhiteSpace(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (labels.Count == 1) return labels[0].Length > 40 ? labels[0].Substring(0, 40).Trim() : labels[0];
            if (labels.Count > 1) return "Mix";
            return r.Tweaks.Any ? "Tweaked" : "Copy";
        }

        public static string AutoName(MixRequest r, string targetName) => targetName + " [" + Tag(r) + "]";

        // null when the request can run
        public static string Problem(MixRequest r)
        {
            if (r.Targets.Count == 0) return "Pick a skin to change";
            if (r.Slots.Count == 0 && !r.Tweaks.Any) return "Pick something to mix in, or a tweak";
            if (!r.InPlace)
            {
                if (!r.ToStable && !r.ToOsk) return "Switch on osu! stable or .osk output";
                if (r.ToStable && string.IsNullOrWhiteSpace(r.StableSkinsDir)) return "osu! stable's Skins folder wasn't found";
            }
            if (r.ToOsk && string.IsNullOrWhiteSpace(r.OskDir)) return "No folder for .osk files";
            if (r.Tweaks.NeedsFfmpeg && (string.IsNullOrEmpty(r.FfmpegExe) || !File.Exists(r.FfmpegExe))) return "Volume changes need the Media engine";
            return null;
        }

        public static List<MixResult> Run(MixRequest r, Action<string, double> progress, CancellationToken ct)
        {
            string problem = Problem(r);
            if (problem != null) throw new InvalidOperationException(problem);
            progress = progress ?? ((a, b) => { });
            var results = new List<MixResult>();
            string shared = MixStore.NewWork();
            try
            {
                // each donor is opened once, however many parts and skins it goes onto
                var opened = new Dictionary<string, MixMap>(StringComparer.OrdinalIgnoreCase);
                foreach (var slot in r.Slots.Values)
                {
                    if (opened.ContainsKey(slot.Path)) continue;
                    progress("Reading " + slot.Label, 0);
                    string dir = Path.Combine(shared, "from-" + opened.Count);
                    MixStore.Open(slot.Path, dir, ct);
                    opened[slot.Path] = MixMap.Read(dir, slot.Label);
                }
                var donors = r.Slots.ToDictionary(kv => kv.Key, kv => opened[kv.Value.Path]);

                for (int i = 0; i < r.Targets.Count; i++)
                {
                    if (ct.IsCancellationRequested) throw new MixStopped(results);
                    string target = r.Targets[i];
                    var entry = Directory.Exists(target) ? Path.GetFileName(target.TrimEnd('\\', '/')) : Path.GetFileNameWithoutExtension(target);
                    var res = new MixResult { Target = target, Name = entry };
                    int n = i;
                    Action<string, double> step = (msg, part) => progress((r.Targets.Count > 1 ? (n + 1) + "/" + r.Targets.Count + "  " : "") + msg, (n + part) / r.Targets.Count);
                    try { One(r, target, entry, donors, res, step, ct); }
                    catch (OperationCanceledException)
                    {
                        if (res.FolderPath != null || res.OskPath != null) results.Add(res);   // it was already swapped in
                        throw new MixStopped(results);
                    }
                    catch (Exception ex) { Log.Crash(ex); res.Error = ex.Message; }
                    results.Add(res);
                }
                progress("Done", 1);
                return results;
            }
            finally { MixStore.Delete(shared); }
        }

        static void One(MixRequest r, string target, string display, Dictionary<MixPart, MixMap> donors, MixResult res, Action<string, double> step, CancellationToken ct)
        {
            string work = MixStore.NewWork();
            try
            {
                string from = Path.Combine(work, "target"), skin = Path.Combine(work, "skin");
                step("Opening " + display, 0.05);
                MixStore.Open(target, from, ct);
                step("Mixing", 0.3);
                var map = MixMap.Build(MixMap.Read(from, display), donors, r.Tweaks);

                string name = display;
                if (!r.InPlace)
                {
                    string wanted = MixStore.SafeName(r.Targets.Count == 1 && !string.IsNullOrWhiteSpace(r.Name) ? r.Name : AutoName(r, MixSkinEntry.Plain(display, map.Ini.Author)));
                    name = FreeName(wanted, r.ToStable ? r.StableSkinsDir : null, r.ToOsk ? r.OskDir : null);
                    map.Ini.Name = name;
                }
                map.Ini.EnsureGeneral();
                res.Name = name;
                step("Writing the files", 0.5);
                map.Write(skin, r.FfmpegExe, res.Notes, ct);
                ct.ThrowIfCancellationRequested();

                if (r.InPlace) WriteInPlace(r, target, skin, work, res, step, ct);
                else WriteCopy(r, name, skin, work, res, step, ct);
            }
            finally { MixStore.Delete(work); }
        }

        static string FreeName(string wanted, string stableDir, string oskDir)
        {
            string name = wanted;
            for (int i = 2; Taken(name, stableDir, oskDir); i++) name = wanted + " (" + i + ")";
            return name;
        }

        static bool Taken(string name, string stableDir, string oskDir)
        {
            if (stableDir != null && (Directory.Exists(Path.Combine(stableDir, name)) || File.Exists(Path.Combine(stableDir, name)))) return true;
            return oskDir != null && File.Exists(Path.Combine(oskDir, name + ".osk"));
        }

        static void WriteCopy(MixRequest r, string name, string skin, string work, MixResult res, Action<string, double> step, CancellationToken ct)
        {
            string packed = null, staging = null;
            try
            {
                if (r.ToOsk)
                {
                    step("Packing the .osk", 0.65);
                    packed = Path.Combine(work, "out.osk");
                    MixStore.Pack(skin, packed, ct);
                }
                if (r.ToStable)
                {
                    step("Copying into osu! Skins", 0.85);
                    staging = Path.Combine(r.StableSkinsDir, ".refill-new-" + Guid.NewGuid().ToString("N"));
                    MixStore.CopyTree(skin, staging, ct);
                }
                ct.ThrowIfCancellationRequested();
                // nothing visible appears until both are ready
                if (staging != null)
                {
                    string dest = Path.Combine(r.StableSkinsDir, name);
                    Directory.Move(staging, dest);
                    res.FolderPath = dest;
                }
                if (packed != null)
                {
                    Directory.CreateDirectory(r.OskDir);
                    string dest = Path.Combine(r.OskDir, name + ".osk");
                    File.Move(packed, dest);
                    res.OskPath = dest;
                }
            }
            finally { if (staging != null) MixStore.Delete(staging); }
        }

        static void WriteInPlace(MixRequest r, string target, string skin, string work, MixResult res, Action<string, double> step, CancellationToken ct)
        {
            bool folder = Directory.Exists(target);
            step("Backing up", 0.6);
            var backup = MixBackup.Create(target, ct);
            bool written = false;
            try
            {
                if (folder)
                {
                    step("Replacing the skin", 0.8);
                    ReplaceFolder(skin, target, MixStore.Delete, ct);      // the backup is the copy to go back to
                    res.FolderPath = target;
                }
                else
                {
                    step("Packing the .osk", 0.8);
                    MixStore.Pack(skin, target, ct);                        // swapped in whole, or not at all
                    res.OskPath = target;
                }
                written = true;
                res.Backup = backup;
            }
            // nothing changed: the backup isn't needed. If the skin itself is missing now, it is the only copy
            finally { if (!written && (folder ? Directory.Exists(target) : File.Exists(target))) MixStore.Delete(backup.Dir); }

            if (r.ToOsk && folder)
            {
                step("Exporting the .osk", 0.9);
                string name = FreeName(MixStore.SafeName(res.Name), null, r.OskDir);
                string dest = Path.Combine(r.OskDir, name + ".osk");
                MixStore.Pack(skin, dest, ct);
                res.OskPath = dest;
            }
        }

        // swaps a folder for a new one in two renames, so a half-written skin is never left behind
        public static void ReplaceFolder(string content, string target, Action<string> discard, CancellationToken ct)
        {
            target = Path.GetFullPath(target).TrimEnd('\\', '/');
            string parent = Path.GetDirectoryName(target);
            Directory.CreateDirectory(parent);
            string id = Guid.NewGuid().ToString("N").Substring(0, 8);
            string staging = Path.Combine(parent, ".refill-new-" + id);
            string old = Path.Combine(parent, ".refill-old-" + id + " " + Path.GetFileName(target));
            try
            {
                MixStore.CopyTree(content, staging, ct);
                ct.ThrowIfCancellationRequested();
                bool had = Directory.Exists(target);
                if (had)
                {
                    try { Directory.Move(target, old); }
                    catch (IOException) { throw new Exception("The skin folder is in use. Switch to another skin in osu! and try again."); }
                }
                try { Directory.Move(staging, target); }
                catch (Exception ex)
                {
                    if (had)
                        try { Directory.Move(old, target); }
                        catch (Exception back) { Log.Crash(back); throw new Exception("The skin couldn't be put back. It is safe in " + old + ". Rename that folder to " + Path.GetFileName(target) + ".", ex); }
                    throw;
                }
                if (had) try { discard(old); } catch (Exception ex) { Log.Crash(ex); }
            }
            finally { MixStore.Delete(staging); }
        }
    }

    // ---------------------------------------------------------------- presets: parts kept for reuse
    sealed class MixPreset
    {
        public string Id, Dir, Name, Source;
        public DateTime CreatedUtc;
        public MixPart Parts;
        public int Files;
        public bool Mix;            // saved from a whole mix: using it brings back the whole mix
        public bool FromPour;       // Pour's own: used and copied, never changed
        public MixTweaks Tweaks;

        const string Manifest = "preset.ini";
        const string TweakFile = "tweaks.ini";

        public static List<MixPreset> List()
        {
            var list = new List<MixPreset>();
            foreach (var root in new[] { MixStore.PresetsRoot, MixStore.PourPresetsRoot })
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var d in Directory.EnumerateDirectories(root))
                        try
                        {
                            if (Path.GetFileName(d).StartsWith(".") || !(Load(d) is MixPreset p)) continue;
                            p.FromPour = root == MixStore.PourPresetsRoot;
                            list.Add(p);
                        }
                        catch (Exception ex) { Log.Hidden(ex); }
                }
                catch (Exception ex) { Log.Hidden(ex); }
            return list.OrderBy(p => p.FromPour).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.CreatedUtc).ToList();
        }

        public static MixPreset Load(string dir)
        {
            string ini = Path.Combine(dir, Manifest);
            if (!File.Exists(ini)) return null;
            var p = new MixPreset { Dir = dir, Id = Path.GetFileName(dir), Source = "" };
            foreach (var line in File.ReadAllLines(ini, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                if (k == "DisplayName") p.Name = v;
                else if (k == "SourceSkin") p.Source = v;
                else if (k == "CreatedUtc") DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out p.CreatedUtc);
                else if (k == "IncludedCategories")
                    foreach (var c in v.Split(','))
                        { if (Enum.TryParse(c.Trim(), out MixPart part)) p.Parts |= part; }
                else if (k == "FileCount") int.TryParse(v, out p.Files);
                else if (k == "Mix") p.Mix = v == "1";
            }
            string tweaks = Path.Combine(dir, TweakFile);
            if (p.Mix && File.Exists(tweaks)) p.Tweaks = MixTweaks.FromLines(File.ReadAllLines(tweaks, Encoding.UTF8));
            if (string.IsNullOrWhiteSpace(p.Name)) p.Name = p.Id;
            return p.Parts == MixPart.None && p.Tweaks?.Any != true ? null : p;
        }

        void Write() => File.WriteAllLines(Path.Combine(Dir, Manifest), new[]
        {
            "DisplayName=" + MixStore.OneLine(Name), "SourceSkin=" + MixStore.OneLine(Source),
            "CreatedUtc=" + CreatedUtc.ToString("o", CultureInfo.InvariantCulture),
            "IncludedCategories=" + string.Join(",", MixManifest.Parts.Where(x => (Parts & x) != 0).Select(x => x.ToString())),
            "FileCount=" + Files.ToString(CultureInfo.InvariantCulture),
            "Mix=" + (Mix ? "1" : "0")
        }, Encoding.UTF8);

        static string NewId() => DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);

        // the picks and tweaks as one preset: each picked part's files are copied in, so it keeps working after the
        // skins it came from are gone
        public static MixPreset SaveMix(IDictionary<MixPart, MixSlot> slots, MixTweaks tweaks, string name, CancellationToken ct = default(CancellationToken))
        {
            tweaks = tweaks ?? new MixTweaks();
            if (slots.Count == 0 && !tweaks.Any) throw new InvalidOperationException("Pick something to mix first.");
            string work = MixStore.NewWork(), staging = null;
            try
            {
                var opened = new Dictionary<string, MixMap>(StringComparer.OrdinalIgnoreCase);
                foreach (var slot in slots.Values)
                {
                    if (opened.ContainsKey(slot.Path)) continue;
                    string from = Path.Combine(work, "from-" + opened.Count);
                    MixStore.Open(slot.Path, from, ct);
                    opened[slot.Path] = MixMap.Read(from, slot.Label);
                }
                // the same swap a mix does, onto an empty skin
                var map = new MixMap { Ini = MixIni.Parse("[General]\r\n") };
                MixMap.Swap(map, slots.ToDictionary(kv => kv.Key, kv => opened[kv.Value.Path]));
                var parts = slots.Keys.Aggregate(MixPart.None, (a, b) => a | b);
                if (map.Files.Count == 0 && !tweaks.Any && !MixManifest.IniKeys(parts).Any(k => map.Ini.Get(k.Item1, k.Item2) != null))
                    throw new Exception("The picked skins have nothing in " + MixManifest.Describe(parts) + ".");

                string id = NewId();
                staging = Path.Combine(MixStore.PresetsRoot, ".new-" + id);
                map.Write(staging, null, null, ct);
                if (tweaks.Any) File.WriteAllLines(Path.Combine(staging, TweakFile), tweaks.ToLines(), Encoding.UTF8);

                var labels = MixManifest.Parts.Where(slots.ContainsKey).Select(x => slots[x].Label)
                    .Where(l => !string.IsNullOrWhiteSpace(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var preset = new MixPreset
                {
                    Id = id, Dir = staging, Name = string.IsNullOrWhiteSpace(name) ? "My mix" : MixStore.OneLine(name),
                    Source = string.Join(", ", labels), CreatedUtc = DateTime.UtcNow, Parts = parts,
                    Files = map.Files.Keys.Count(k => !k.Equals("skin.ini", StringComparison.OrdinalIgnoreCase)), Mix = true
                };
                preset.Write();
                ct.ThrowIfCancellationRequested();
                string dir = Path.Combine(MixStore.PresetsRoot, id);
                Directory.Move(staging, dir);
                staging = null;
                return Load(dir);
            }
            finally
            {
                MixStore.Delete(work);
                if (staging != null) MixStore.Delete(staging);
            }
        }

        public void Rename(string name)
        {
            if (FromPour || string.IsNullOrWhiteSpace(name)) return;
            Name = MixStore.OneLine(name);
            Write();
        }

        public MixPreset Duplicate()
        {
            string id = NewId();
            string dir = Path.Combine(MixStore.PresetsRoot, id);
            MixStore.CopyTree(Dir, dir);
            var copy = Load(dir);
            copy.Name = Name + " copy";
            copy.CreatedUtc = DateTime.UtcNow;
            copy.Write();
            return copy;
        }

        public void Delete() { if (!FromPour) MixStore.Trash(Dir); }

        public string ExportOsk(string oskDir, string ffmpegExe = null, CancellationToken ct = default(CancellationToken))
        {
            if (Tweaks?.NeedsFfmpeg == true && (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe))) throw new Exception("Volume changes need the Media engine.");
            string work = MixStore.NewWork();
            try
            {
                string safe = MixStore.SafeName(Name);
                string dest = Path.Combine(oskDir, safe + ".osk");
                for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(oskDir, safe + " (" + i + ").osk");
                var mine = MixMap.Read(Dir, safe);
                mine.Files.Remove(Manifest);
                mine.Files.Remove(TweakFile);
                var map = MixMap.Build(mine, null, Tweaks);        // the .osk looks like the mix
                map.Ini.Name = Path.GetFileNameWithoutExtension(dest);
                if (map.Ini.Get("General", "Version") == null) map.Ini.Set("General", "Version", "2.5");
                string skin = Path.Combine(work, "skin");
                map.Write(skin, ffmpegExe, new List<string>(), ct);
                MixStore.Pack(skin, dest, ct);
                return dest;
            }
            finally { MixStore.Delete(work); }
        }
    }
}
