// Ported from Pour (the same author's video app), so Refill renders and imports exactly as Pour does.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Refill
{
    // osu! beatmap and skin links: recognise, download, check, hand to osu!. No UI in this file.

    enum OsuKind { None, Map, Skin, Browser }

    sealed class OsuLink
    {
        public OsuKind Kind;
        public long SetId, BeatmapId;
        public string Url;           // the link as it was pasted
        public string DirectUrl;     // skins: the address of the file itself
        public string GitHubApi;     // skins: a release page, the file is looked up first
        public string Host = "";

        static readonly Regex SetRx = new Regex(@"^/(?:beatmapsets|s)/(\d{1,12})(?:/|$)", RegexOptions.IgnoreCase);
        static readonly Regex MapRx = new Regex(@"^/(?:beatmaps|b)/(\d{1,12})(?:/|$)", RegexOptions.IgnoreCase);
        static readonly Regex DriveFileRx = new Regex(@"^/file/d/([A-Za-z0-9_-]{10,})", RegexOptions.IgnoreCase);

        public static string BrowserHostName(string host) =>
            Is(host, "mega.nz") || Is(host, "mega.co.nz") ? "Mega" : Is(host, "mediafire.com") ? "MediaFire" : null;

        static bool Is(string host, string domain) => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);

        // asSkin: the link was given to the osu! Download view, so anything that isn't a map is meant to be a skin.
        // Otherwise only links that are clearly osu! are taken, and everything else stays with yt-dlp.
        public static OsuLink Parse(string url, bool asSkin = false)
        {
            var link = new OsuLink { Kind = OsuKind.None, Url = url };
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u)) return link;
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return link;
            string host = u.Host.ToLowerInvariant();
            if (host.StartsWith("www.")) host = host.Substring(4);
            link.Host = host;
            string path = u.AbsolutePath;

            if (host == "osu.ppy.sh" || host == "old.ppy.sh")
            {
                var m = SetRx.Match(path);
                if (m.Success) return Map(link, long.Parse(m.Groups[1].Value), 0);
                m = MapRx.Match(path);
                if (m.Success) return Map(link, 0, long.Parse(m.Groups[1].Value));
                if (path.Equals("/p/beatmap", StringComparison.OrdinalIgnoreCase))
                {
                    long s = QueryNumber(u.Query, "s"), b = QueryNumber(u.Query, "b");
                    if (s > 0 || b > 0) return Map(link, s, s > 0 ? 0 : b);
                }
                return link;
            }

            string plain = Uri.UnescapeDataString(path);
            bool isOsk = plain.EndsWith(".osk", StringComparison.OrdinalIgnoreCase);

            if (BrowserHostName(host) != null)
            {
                if (asSkin || plain.IndexOf(".osk", StringComparison.OrdinalIgnoreCase) >= 0) link.Kind = OsuKind.Browser;
                return link;
            }

            if (host == "github.com")
            {
                var p = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4 && (p[2] == "blob" || p[2] == "raw") && isOsk)
                    return Skin(link, "https://github.com/" + p[0] + "/" + p[1] + "/raw/" + string.Join("/", p.Skip(3)));
                if (isOsk) return Skin(link, u.AbsoluteUri);
                if (!asSkin) return link;
                if (p.Length >= 4 && (p[2] == "archive" || (p[2] == "releases" && p.Length >= 6 && p[3] == "download")) && plain.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    return Skin(link, u.AbsoluteUri);
                if (p.Length >= 3 && p[2] == "releases")
                {
                    string api = "https://api.github.com/repos/" + p[0] + "/" + p[1] + "/releases";
                    if (p.Length == 3 || (p.Length == 4 && p[3] == "latest")) { link.Kind = OsuKind.Skin; link.GitHubApi = api + "/latest"; return link; }
                    if (p.Length >= 5 && p[3] == "tag") { link.Kind = OsuKind.Skin; link.GitHubApi = api + "/tags/" + string.Join("/", p.Skip(4)); return link; }
                }
                link.Kind = OsuKind.Browser;
                return link;
            }

            if (host == "drive.google.com" || host == "drive.usercontent.google.com")
            {
                if (!asSkin) return link;
                var m = DriveFileRx.Match(path);
                string id = m.Success ? m.Groups[1].Value : QueryText(u.Query, "id");
                if (id != null && Regex.IsMatch(id, "^[A-Za-z0-9_-]{10,}$"))
                    return Skin(link, "https://drive.usercontent.google.com/download?id=" + id + "&export=download&confirm=t");
                link.Kind = OsuKind.Browser;
                return link;
            }

            if (isOsk) return Skin(link, u.AbsoluteUri);
            if (asSkin) link.Kind = OsuKind.Browser;
            return link;
        }

        static OsuLink Map(OsuLink l, long set, long beatmap)
        {
            if (set <= 0 && beatmap <= 0) return l;
            l.Kind = OsuKind.Map; l.SetId = set; l.BeatmapId = beatmap;
            return l;
        }

        static OsuLink Skin(OsuLink l, string direct) { l.Kind = OsuKind.Skin; l.DirectUrl = direct; return l; }

        static string QueryText(string query, string key)
        {
            foreach (var part in (query ?? "").TrimStart('?').Split('&'))
            {
                int i = part.IndexOf('=');
                if (i > 0 && part.Substring(0, i) == key) return Uri.UnescapeDataString(part.Substring(i + 1));
            }
            return null;
        }

        static long QueryNumber(string query, string key) => long.TryParse(QueryText(query, key), out long n) && n > 0 ? n : 0;
    }

    // a download is only handed to osu! when it really is a complete zip with the right things in it
    static class ZipCheck
    {
        public static bool Looks(string path, OsuKind kind)
        {
            var names = Names(path);
            if (names == null || names.Count == 0) return false;
            if (names.Any(Unsafe)) return false;
            if (names.Any(Program)) return false;
            if (kind == OsuKind.Map) return names.Any(n => n.EndsWith(".osu", StringComparison.OrdinalIgnoreCase));
            return names.Any(n => !n.EndsWith("/") && OsuPaths.IsSkinAssetFile(n.Substring(n.LastIndexOf('/') + 1)));
        }

        // something Windows would run. A link to the maker's page (.url) is in many skins and does nothing by itself
        static bool Program(string n) => ClaudeGuard.IsProgram(n) && !n.TrimEnd('.', ' ').EndsWith(".url", StringComparison.OrdinalIgnoreCase);

        // unpacks a zip into dir (made when missing). Nothing lands outside it, and what is really written is counted: the sizes
        // a zip gives for its files can be made up
        public const long MostBytes = 1500L * 1024 * 1024;
        public const int MostFiles = 20000;
        public static void Unpack(string zip, string dir, long most = MostBytes, CancellationToken ct = default(CancellationToken))
        {
            dir = Path.GetFullPath(dir).TrimEnd('\\', '/');
            Directory.CreateDirectory(dir);
            using (var z = System.IO.Compression.ZipFile.OpenRead(zip))
            {
                if (z.Entries.Count > MostFiles) throw new InvalidDataException("That file has too many files in it to unpack.");
                long left = most;
                foreach (var e in z.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string name = e.FullName.Replace('\\', '/');
                    if (Unsafe(name)) throw new InvalidDataException("That file can't be unpacked safely: it has paths that lead outside its folder.");
                    string to = Path.Combine(dir, string.Join("\\", name.Split('/').Where(p => p != "." && p.Length > 0).Select(CleanPart)));
                    if (name.Length == 0 || Paths.Same(to, dir)) continue;
                    if (!Paths.Under(to, dir)) throw new InvalidDataException("That file can't be unpacked safely: it has paths that lead outside its folder.");
                    if (name.EndsWith("/")) { Directory.CreateDirectory(to); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    using (var from = e.Open()) using (var file = File.Create(to)) left -= Copy(from, file, left);
                    try { File.SetLastWriteTime(to, e.LastWriteTime.DateTime); } catch (Exception hid) { Log.Hidden(hid); }
                }
            }
        }

        // copies at most `most` bytes, and says so when there were more
        public static long Copy(Stream from, Stream to, long most)
        {
            var buf = new byte[81920]; long all = 0; int n;
            while ((n = from.Read(buf, 0, buf.Length)) > 0)
            {
                all += n;
                if (all > most) throw new InvalidDataException("That file is too big to unpack.");
                to.Write(buf, 0, n);
            }
            return all;
        }

        public static string CleanPart(string part)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) part = part.Replace(c, '_');
            part = part.TrimEnd('.', ' ');
            return part.Length == 0 ? "_" : part;
        }

        // a name that would unpack outside the target folder
        public static bool Unsafe(string n) => n.StartsWith("/") || n.Contains(":") || n.Split('/').Any(p => p.TrimEnd(' ') == "..");

        // file names from the zip's central directory; null when it isn't a whole zip
        public static List<string> Names(string path)
        {
            try
            {
                using (var f = File.OpenRead(path))
                using (var r = new BinaryReader(f))
                {
                    if (f.Length < 22 || r.ReadUInt32() != 0x04034b50) return null;
                    int tail = (int)Math.Min(f.Length, 22 + 65535);
                    f.Position = f.Length - tail;
                    var buf = r.ReadBytes(tail);
                    int end = -1;
                    for (int i = buf.Length - 22; i >= 0; i--)
                        if (buf[i] == 0x50 && buf[i + 1] == 0x4b && buf[i + 2] == 5 && buf[i + 3] == 6) { end = i; break; }
                    if (end < 0) return null;
                    long count = BitConverter.ToUInt16(buf, end + 10);
                    long size = BitConverter.ToUInt32(buf, end + 12), offset = BitConverter.ToUInt32(buf, end + 16);
                    long endPos = f.Length - tail + end;
                    if (count == 0xFFFF || size == 0xFFFFFFFF || offset == 0xFFFFFFFF)
                    {
                        // zip64: a locator sits just before the end record
                        f.Position = endPos - 20;
                        if (r.ReadUInt32() != 0x07064b50) return null;
                        r.ReadUInt32();
                        f.Position = r.ReadInt64();
                        if (r.ReadUInt32() != 0x06064b50) return null;
                        f.Position += 28;
                        count = r.ReadInt64(); size = r.ReadInt64(); offset = r.ReadInt64();
                    }
                    if (offset < 0 || size < 0 || offset + size > endPos || count > 200000) return null;
                    var names = new List<string>();
                    f.Position = offset;
                    for (long i = 0; i < count; i++)
                    {
                        if (r.ReadUInt32() != 0x02014b50) return null;
                        f.Position += 24;
                        int nameLen = r.ReadUInt16(), extraLen = r.ReadUInt16(), commentLen = r.ReadUInt16();
                        f.Position += 12;
                        var name = r.ReadBytes(nameLen);
                        if (name.Length != nameLen) return null;
                        names.Add(Encoding.UTF8.GetString(name).Replace('\\', '/'));
                        f.Position += extraLen + commentLen;
                    }
                    return names;
                }
            }
            catch { return null; }
        }
    }

    sealed class OsuInstalls
    {
        public string StableRoot, StableExe, LazerExe;
        public bool StableRunning, LazerRunning;
        public bool StableReady, LazerReady;    // up long enough to accept a file

        // a game that has only just started can miss what it's handed
        public static readonly TimeSpan Settle = TimeSpan.FromSeconds(15);

        public static bool IsLazerDir(string dir) => !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "osu.Game.dll"));

        static string ExeIn(string dir, bool lazer)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;
            try
            {
                string exe = Path.Combine(dir, "osu!.exe");
                return File.Exists(exe) && IsLazerDir(dir) == lazer ? exe : null;
            }
            catch { return null; }
        }

        // only what is running right now: cheap enough to ask every few seconds
        public static OsuInstalls Running()
        {
            var found = new OsuInstalls();
            try
            {
                foreach (var p in Process.GetProcessesByName("osu!"))
                {
                    using (p)
                    {
                        try
                        {
                            string exe = p.MainModule.FileName;
                            bool ready = false;
                            try { ready = p.MainWindowHandle != IntPtr.Zero && DateTime.Now - p.StartTime >= Settle; } catch (Exception hid) { Log.Hidden(hid); }
                            if (IsLazerDir(Path.GetDirectoryName(exe)))
                            {
                                found.LazerRunning = true;
                                if (ready || found.LazerExe == null) found.LazerExe = exe;
                                found.LazerReady |= ready;
                            }
                            else
                            {
                                found.StableRunning = true;
                                if (ready || found.StableExe == null) found.StableExe = exe;
                                found.StableReady |= ready;
                            }
                        }
                        catch (Exception hid) { Log.Hidden(hid); }   // a game started as administrator can't be inspected
                    }
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return found;
        }

        public static OsuInstalls Find(string stableOverride, string lazerOverride)
        {
            var found = Running();
            string runningStable = found.StableExe, runningLazer = found.LazerExe;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            found.LazerExe = runningLazer
                ?? ExeIn(lazerOverride, true)
                ?? ExeIn(string.IsNullOrWhiteSpace(lazerOverride) ? null : Path.Combine(lazerOverride, "current"), true)
                ?? ExeIn(Path.Combine(local, "osulazer", "current"), true)
                ?? ExeIn(Path.Combine(local, "osulazer"), true);

            string root = runningStable != null ? Path.GetDirectoryName(runningStable) : null;
            if (root == null)
            {
                var detected = OsuPaths.DetectStableRoot(stableOverride);
                if (detected != null && !IsLazerDir(detected)) root = detected;
                else if (ExeIn(Path.Combine(local, "osu!"), false) != null) root = Path.Combine(local, "osu!");
            }
            found.StableRoot = root;
            found.StableExe = runningStable ?? ExeIn(root, false);
            return found;
        }

        public string Describe()
        {
            string One(string name, string exe, bool running) => name + (running ? " running" : exe != null ? " found" : " not found");
            return One("lazer", LazerExe, LazerRunning) + " · " + One("stable", StableExe ?? StableRoot, StableRunning);
        }

        // BeatmapDirectory from osu!.<user>.cfg; relative values are inside the osu! folder
        public static string ParseBeatmapDirectory(string cfg)
        {
            foreach (var line in (cfg ?? "").Split('\n'))
            {
                int i = line.IndexOf('=');
                if (i <= 0 || !line.Substring(0, i).Trim().Equals("BeatmapDirectory", StringComparison.OrdinalIgnoreCase)) continue;
                string v = line.Substring(i + 1).Trim().Trim('"');
                return v.Length > 0 ? v : null;
            }
            return null;
        }

        public static string SongsDir(string root, string user = null)
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            string dir = null;
            try
            {
                string mine = Path.Combine(root, "osu!." + (user ?? Environment.UserName) + ".cfg");
                string cfg = File.Exists(mine) ? mine
                    : Directory.EnumerateFiles(root, "osu!.*.cfg").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if (cfg != null) dir = ParseBeatmapDirectory(File.ReadAllText(cfg));
            }
            catch (Exception hid) { Log.Hidden(hid); }
            try { return Path.Combine(root, dir ?? "Songs"); }
            catch { return Path.Combine(root, "Songs"); }
        }
    }

    [Flags]
    enum OsuTargets { None = 0, Lazer = 1, Stable = 2 }

    sealed class OsuGetOptions
    {
        public string Target = "auto";     // auto | lazer | stable | both
        public bool Video;
        public bool Launch;                // start lazer to import; otherwise the file waits for the player to open it
        public string StableDir = "", LazerDir = "";
        public string KeepDir;             // where the file is left when no osu! can take it
    }

    sealed class OsuGetResult
    {
        public string Note;
        public string FilePath;
        public string HeldPath;            // the file is waiting for osu! to be opened
    }

    sealed class OsuDelivered { public string HeldPath, Note; }

    enum LazerStep { Send, Launch, Hold }

    sealed class OsuMirror
    {
        public readonly string Name, WithVideo, NoVideo;
        public OsuMirror(string name, string withVideo, string noVideo) { Name = name; WithVideo = withVideo; NoVideo = noVideo; }
        public string Url(long set, bool video) => string.Format(video ? WithVideo : NoVideo, set);
    }

    static class OsuGet
    {
        // tried in this order; checked against the live mirrors on 2026-12-03 (Nerinyan was answering "not found" for everything)
        public static readonly OsuMirror[] Mirrors =
        {
            new OsuMirror("Catboy", "https://catboy.best/d/{0}", "https://catboy.best/d/{0}n"),
            new OsuMirror("osu.direct", "https://osu.direct/api/d/{0}", "https://osu.direct/api/d/{0}?noVideo=1"),
            new OsuMirror("Nerinyan", "https://api.nerinyan.moe/d/{0}", "https://api.nerinyan.moe/d/{0}?nv=1")
        };

        static readonly string[] SetLookups = { "https://catboy.best/api/v2/b/", "https://osu.direct/api/v2/b/" };

        public static string TempRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Refill", "osu-get");
        public static readonly TimeSpan KeepTemp = TimeSpan.FromMinutes(15);

        // lazer imports after we've handed the file over, so files are only removed once they're old
        public static void CleanTemp(DateTime? now = null)
        {
            try
            {
                if (!Directory.Exists(TempRoot)) return;
                DateTime limit = (now ?? DateTime.UtcNow) - KeepTemp;
                foreach (var dir in Directory.GetDirectories(TempRoot))
                {
                    try
                    {
                        var newest = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                            .Select(File.GetLastWriteTimeUtc).Concat(new[] { Directory.GetCreationTimeUtc(dir) }).Max();
                        if (newest < limit) Directory.Delete(dir, true);
                    }
                    catch (Exception hid) { Log.Hidden(hid); }   // still in use: next time
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // a name from a server is never trusted as a path
        public static string SafeFileName(string raw, string fallback, string ext)
        {
            string n = (raw ?? "").Trim().Trim('"');
            int slash = n.LastIndexOfAny(new[] { '/', '\\' });
            if (slash >= 0) n = n.Substring(slash + 1);
            foreach (char c in Path.GetInvalidFileNameChars().Concat(new[] { '"', '<', '>', '|', ':', '*', '?' })) n = n.Replace(c.ToString(), "");
            if (n.EndsWith(".osz", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".osk", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                n = n.Substring(0, n.Length - 4);
            n = n.Trim().Trim('.').Trim();
            if (n.Length > 120) n = n.Substring(0, 120).Trim();
            if (n.Length == 0) n = fallback;
            if (Regex.IsMatch(n, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", RegexOptions.IgnoreCase)) n = "_" + n;
            return n + ext;
        }

        // mirrors name files "123456 Artist - Title [no video].osz"
        public static string TitleFromFileName(string file, long set)
        {
            string n = Path.GetFileNameWithoutExtension(file ?? "") ?? "";
            n = n.Replace("[no video]", "").Trim();
            if (set > 0 && n.StartsWith(set + " ")) n = n.Substring(set.ToString().Length + 1).Trim();
            return n.Length == 0 || n == set.ToString() ? null : n;
        }

        static string ServerFileName(HttpResponseMessage resp)
        {
            try
            {
                var cd = resp.Content.Headers.ContentDisposition;
                string n = cd?.FileNameStar ?? cd?.FileName;
                if (string.IsNullOrWhiteSpace(n)) n = Uri.UnescapeDataString(resp.RequestMessage?.RequestUri?.Segments.LastOrDefault() ?? "");
                // some servers send UTF-8 bytes in the plain header
                if (n != null && n.Any(c => c >= 0x80) && n.All(c => c <= 0xFF))
                {
                    try { n = new UTF8Encoding(false, true).GetString(n.Select(c => (byte)c).ToArray()); } catch (Exception hid) { Log.Hidden(hid); }
                }
                return n?.Trim('"');
            }
            catch { return null; }
        }

        public static async Task<OsuGetResult> RunAsync(OsuLink link, OsuGetOptions opt, Action<string, double> progress, Action<string> title,
            CancellationToken ct, HttpMessageHandler handler = null, Func<string, OsuKind, OsuGetOptions, OsuGetResult> import = null)
        {
            OsuEngine.EnsureNetworkDefaults();
            CleanTemp();
            string dir = Path.Combine(TempRoot, Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(dir);
            bool keep = false;
            try
            {
                string file = link.Kind == OsuKind.Map
                    ? await DownloadMapAsync(link, opt, dir, progress, title, ct, handler).ConfigureAwait(false)
                    : await DownloadSkinAsync(link, dir, progress, title, ct, handler).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                progress?.Invoke("Importing", -1);
                var result = await Task.Run(() => (import ?? Import)(file, link.Kind, opt), ct).ConfigureAwait(false);
                if (result?.HeldPath != null)
                {
                    // so the row can come back after Pour restarts
                    try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(result.HeldPath), LinkFile), link.Url); } catch (Exception hid) { Log.Hidden(hid); }
                }
                keep = true;
                return result;
            }
            finally
            {
                if (!keep) try { Directory.Delete(dir, true); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        static async Task<string> DownloadMapAsync(OsuLink link, OsuGetOptions opt, string dir, Action<string, double> progress, Action<string> title,
            CancellationToken ct, HttpMessageHandler handler)
        {
            using (var http = OsuEngine.CreateHttpClient(handler, 30))
            {
                long set = link.SetId;
                if (set <= 0)
                {
                    progress?.Invoke("Looking up beatmap", -1);
                    foreach (var prefix in SetLookups)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            using (var resp = await http.GetAsync(prefix + link.BeatmapId, ct).ConfigureAwait(false))
                                if (resp.IsSuccessStatusCode) set = OsuEngine.ParseBeatmapSetId(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                        }
                        catch (Exception) when (!ct.IsCancellationRequested) { }
                        if (set > 0) break;
                    }
                    if (set <= 0) throw new Exception("Couldn't find that beatmap on the mirrors");
                    link.SetId = set;
                }

                string temp = Path.Combine(dir, set + ".part");
                foreach (var mirror in Mirrors)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Invoke("Asking " + mirror.Name, -1);
                    string named = await TryDownloadAsync(http, mirror.Url(set, opt.Video), temp, mirror.Name, progress, ct).ConfigureAwait(false);
                    if (named == null || !ZipCheck.Looks(temp, OsuKind.Map)) continue;
                    string file = Path.Combine(dir, SafeFileName(named, set.ToString(), ".osz"));
                    File.Move(temp, file);
                    title?.Invoke(TitleFromFileName(file, set) ?? "Beatmap " + set);
                    return file;
                }
                throw new Exception("No mirror has this beatmap right now");
            }
        }

        static async Task<string> DownloadSkinAsync(OsuLink link, string dir, Action<string, double> progress, Action<string> title,
            CancellationToken ct, HttpMessageHandler handler)
        {
            using (var http = OsuEngine.CreateHttpClient(handler, 30))
            {
                string url = link.DirectUrl;
                if (link.GitHubApi != null)
                {
                    progress?.Invoke("Reading the GitHub release", -1);
                    using (var resp = await http.GetAsync(link.GitHubApi, ct).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) throw new Exception("GitHub didn't answer (HTTP " + (int)resp.StatusCode + ")");
                        url = PickGitHubAsset(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                    }
                    if (url == null) throw new Exception("That release has no .osk file");
                }
                string temp = Path.Combine(dir, "skin.part");
                string named = await TryDownloadAsync(http, url, temp, link.Host, progress, ct).ConfigureAwait(false);
                if (named == null) throw new Exception("The download failed");
                if (!ZipCheck.Looks(temp, OsuKind.Skin)) throw new Exception("That link didn't give a skin file");
                string file = Path.Combine(dir, SafeFileName(named, "Skin", ".osk"));
                File.Move(temp, file);
                title?.Invoke(Path.GetFileNameWithoutExtension(file));
                return file;
            }
        }

        // the first .osk in a release, otherwise the first .zip
        public static string PickGitHubAsset(string json)
        {
            try
            {
                if (!(OsuJson.ParseObject(json).TryGetValue("assets", out var a) && a is System.Collections.IEnumerable list)) return null;
                var urls = new List<string>();
                foreach (var item in list)
                    if (item is IDictionary<string, object> o && o.TryGetValue("browser_download_url", out var v) && v is string s && s.StartsWith("https://github.com/"))
                        urls.Add(s);
                return urls.FirstOrDefault(s => s.EndsWith(".osk", StringComparison.OrdinalIgnoreCase))
                    ?? urls.FirstOrDefault(s => s.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            }
            catch { return null; }
        }

        // the server's file name when the file arrived, null when it didn't
        static async Task<string> TryDownloadAsync(HttpClient http, string url, string dest, string from, Action<string, double> progress, CancellationToken ct)
        {
            string name = "";
            int shown = -1;
            bool ok = await DownloadToFileAsync(http, url, dest, (got, total) =>
            {
                int step = total > 0 ? (int)(got * 100 / total) : (int)(got >> 19);
                if (step == shown) return;
                shown = step;
                progress?.Invoke("Downloading from " + from, total > 0 ? Math.Min(1, (double)got / total) : -1);
            }, ct, resp => name = ServerFileName(resp) ?? "").ConfigureAwait(false);
            return ok ? name : null;
        }

        public static TimeSpan StallLimit = TimeSpan.FromSeconds(45);

        // false when this address didn't deliver a whole file; throws only when the user cancelled
        public static async Task<bool> DownloadToFileAsync(HttpClient http, string url, string dest, Action<long, long> onBytes, CancellationToken ct,
            Action<HttpResponseMessage> onResponse = null)
        {
            using (var stall = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                try
                {
                    stall.CancelAfter(StallLimit);
                    using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false))
                    // a read that has gone quiet ignores the token here, so closing the response is what stops it
                    using (stall.Token.Register(() => { try { resp.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } }))
                    {
                        if (!resp.IsSuccessStatusCode) return false;
                        onResponse?.Invoke(resp);
                        long total = resp.Content.Headers.ContentLength ?? -1, got = 0;
                        using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = File.Create(dest))
                        {
                            var buf = new byte[65536];
                            int n;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length, stall.Token).ConfigureAwait(false)) > 0)
                            {
                                stall.CancelAfter(StallLimit);
                                await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                                got += n;
                                onBytes?.Invoke(got, total);
                            }
                        }
                        ct.ThrowIfCancellationRequested();
                        if (got >= 32 && (total < 0 || got == total)) return true;
                    }
                }
                catch (Exception) when (!ct.IsCancellationRequested) { }
                catch (Exception) { try { File.Delete(dest); } catch (Exception hid) { Log.Hidden(hid); } throw new OperationCanceledException(ct); }
            }
            try { File.Delete(dest); } catch (Exception hid) { Log.Hidden(hid); }
            return false;
        }

        // ------------------------------------------------------------ import
        public static OsuTargets ResolveTargets(string setting, bool stableRunning, bool lazerRunning, bool stableThere, bool lazerThere)
        {
            var lazer = lazerThere ? OsuTargets.Lazer : OsuTargets.None;
            var stable = stableThere ? OsuTargets.Stable : OsuTargets.None;
            if (setting == "lazer") return lazer;
            if (setting == "stable") return stable;
            if (setting == "both") return lazer | stable;
            if (lazerRunning) return OsuTargets.Lazer;
            if (stableRunning) return OsuTargets.Stable;
            return lazerThere ? OsuTargets.Lazer : stable;
        }

        // lazer can only take a file while it's running, and not in its first seconds
        public static LazerStep PlanLazer(bool running, bool ready, bool starting, bool launch) =>
            ready ? LazerStep.Send : running || starting || !launch ? LazerStep.Hold : LazerStep.Launch;

        // swapped out by the tests, which never start a game
        public static Func<string, string, OsuInstalls> Detect = OsuInstalls.Find;
        public static Func<OsuInstalls> Look = OsuInstalls.Running;
        public static Action<string, IList<string>> Send = StartOsu;

        static readonly object Gate = new object();     // downloads finish together: one hand-over at a time
        static DateTime lazerLaunched, retryAfter;
        public static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(60);
        static bool LazerStarting => DateTime.UtcNow - lazerLaunched < StartGrace;

        public static OsuGetResult Import(string file, OsuKind kind, OsuGetOptions opt)
        {
            lock (Gate)
            {
                var at = Detect(opt.StableDir, opt.LazerDir);
                bool starting = LazerStarting;
                var targets = ResolveTargets(opt.Target, at.StableRunning, at.LazerRunning || starting, at.StableRoot != null, at.LazerExe != null);
                var done = new List<string>();
                string error = null, held = null;

                // stable first and with its own copy: each osu! removes the file it imports
                if ((targets & OsuTargets.Stable) != 0)
                {
                    try
                    {
                        string mine = file;
                        if ((targets & OsuTargets.Lazer) != 0)
                        {
                            string sub = Path.Combine(Path.GetDirectoryName(file), "stable");
                            Directory.CreateDirectory(sub);
                            mine = Path.Combine(sub, Path.GetFileName(file));
                            File.Copy(file, mine, true);
                        }
                        if (at.StableRunning) { Send(at.StableExe, new[] { mine }); done.Add("Sent to stable"); }
                        else done.Add(DropIntoStable(mine, kind, at.StableRoot));
                    }
                    catch (Exception ex) { Log.Crash(ex); error = "stable: " + ex.Message; }
                }
                if ((targets & OsuTargets.Lazer) != 0)
                {
                    try
                    {
                        var step = PlanLazer(at.LazerRunning, at.LazerReady, starting, opt.Launch);
                        if (step == LazerStep.Hold)
                        {
                            // on Auto with both games closed, whichever is opened gets it
                            bool either = opt.Target == "auto" && !at.LazerRunning && !starting && at.StableRoot != null;
                            held = Hold(file, either ? "any" : "lazer");
                            done.Add(at.LazerRunning || starting ? "Waiting for lazer to finish loading" : either ? "Waiting for you to open osu!" : "Waiting for you to open lazer");
                        }
                        else
                        {
                            Send(at.LazerExe, new[] { file });
                            if (step == LazerStep.Launch) lazerLaunched = DateTime.UtcNow;
                            done.Add(step == LazerStep.Launch ? "Opening lazer to import" : "Sent to lazer");
                        }
                    }
                    catch (Exception ex) { Log.Crash(ex); error = "lazer: " + ex.Message; }
                }

                if (done.Count > 0) return new OsuGetResult { Note = string.Join(" · ", done) + (error != null ? " · failed for " + error : ""), HeldPath = held };

                // nothing found (or it failed): let Windows open it, and if it can't, keep the file
                if (error == null && opt.Target == "auto" && opt.Launch && HasAssociation(Path.GetExtension(file)))
                {
                    Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
                    return new OsuGetResult { Note = "Opened with Windows" };
                }
                string kept = Keep(file, opt.KeepDir);
                string why = error ?? (opt.Target == "auto" ? "osu! wasn't found" : "osu! " + (opt.Target == "both" ? "wasn't found" : opt.Target + " wasn't found"));
                return new OsuGetResult { Note = "Saved to your osu folder, " + why, FilePath = kept };
            }
        }

        // a skin made here goes to lazer as a copy: lazer removes the file it imports
        public static string SkinToLazer(string osk, OsuGetOptions opt)
        {
            if (Detect(opt.StableDir, opt.LazerDir).LazerExe == null) return "Not in lazer yet: its program wasn't found. Open the .osk to add it";
            string dir = Path.Combine(TempRoot, Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(dir);
            string mine = Path.Combine(dir, Path.GetFileName(osk));
            File.Copy(osk, mine, true);
            return Import(mine, OsuKind.Skin, new OsuGetOptions { Target = "lazer", Launch = opt.Launch, StableDir = opt.StableDir, LazerDir = opt.LazerDir, KeepDir = opt.KeepDir }).Note;
        }

        static void StartOsu(string exe, IList<string> files)
        {
            if (exe == null) throw new Exception("osu!.exe wasn't found");
            string args = string.Join(" ", files.Select(f => "\"" + f + "\""));
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })?.Dispose();
        }

        // ------------------------------------------------------------ files waiting for osu!
        // one folder per file, named "any-..." or "lazer-..." for who may take it; CleanTemp never looks here
        public static string WaitRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Refill", "osu-wait");
        const string LinkFile = "link.txt";

        static string Hold(string file, string who)
        {
            string dir = Path.Combine(WaitRoot, who + "-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, Path.GetFileName(file));
            File.Move(file, dest);
            return dest;
        }

        public static List<string> Waiting()
        {
            try
            {
                if (!Directory.Exists(WaitRoot)) return new List<string>();
                return Directory.GetDirectories(WaitRoot)
                    .SelectMany(d => Directory.GetFiles(d))
                    .Where(f => f.EndsWith(".osz", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".osk", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(File.GetLastWriteTimeUtc)
                    .ToList();
            }
            catch { return new List<string>(); }
        }

        // the player took it off the list: it won't be imported
        public static void Discard(string held)
        {
            try
            {
                string dir = Path.GetDirectoryName(held);
                if (string.Equals(Path.GetDirectoryName(dir), WaitRoot, StringComparison.OrdinalIgnoreCase)) Directory.Delete(dir, true);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // hands over everything that was waiting, once a game is up and ready
        public static List<OsuDelivered> DeliverWaiting()
        {
            var sent = new List<OsuDelivered>();
            lock (Gate)
            {
                if (DateTime.UtcNow < retryAfter) return sent;
                var files = Waiting();
                if (files.Count == 0) return sent;
                var at = Look();
                if (at.LazerReady) HandOver(at.LazerExe, files, 20, "Sent to lazer", sent);
                else if (!at.LazerRunning && !LazerStarting && at.StableReady)
                    HandOver(at.StableExe, files.Where(f => Path.GetFileName(Path.GetDirectoryName(f)).StartsWith("any-")).ToList(), 1, "Sent to stable", sent);
            }
            return sent;
        }

        // lazer takes many files in one go, stable one at a time
        static void HandOver(string exe, List<string> files, int atOnce, string note, List<OsuDelivered> sent)
        {
            for (int i = 0; i < files.Count; i += atOnce)
            {
                var moved = new List<Tuple<string, string>>();
                try
                {
                    foreach (var held in files.Skip(i).Take(atOnce))
                    {
                        string dir = Path.Combine(TempRoot, Guid.NewGuid().ToString("N").Substring(0, 12));
                        Directory.CreateDirectory(dir);
                        string dest = Path.Combine(dir, Path.GetFileName(held));
                        File.Move(held, dest);
                        moved.Add(Tuple.Create(held, dest));
                        File.SetLastWriteTimeUtc(dest, DateTime.UtcNow);     // CleanTemp counts from now, not from the download
                    }
                    Send(exe, moved.Select(m => m.Item2).ToList());
                    foreach (var m in moved) { Discard(m.Item1); sent.Add(new OsuDelivered { HeldPath = m.Item1, Note = note }); }
                }
                catch (Exception ex)
                {
                    Log.Crash(ex);
                    foreach (var m in moved) try { File.Move(m.Item2, m.Item1); } catch (Exception hid) { Log.Hidden(hid); }
                    retryAfter = DateTime.UtcNow.AddMinutes(1);
                    return;
                }
            }
        }

        // stable is closed: put things where it reads them, without starting the game
        public static string DropIntoStable(string file, OsuKind kind, string root)
        {
            if (kind == OsuKind.Map)
            {
                string songs = OsuInstalls.SongsDir(root);
                Directory.CreateDirectory(songs);
                File.Move(file, FreePath(songs, Path.GetFileName(file)));
                return "Added to stable's Songs for next launch";
            }
            string skins = OsuPaths.StableSkinsDir(root);
            string name = Path.GetFileNameWithoutExtension(file);
            if (Directory.Exists(Path.Combine(skins, name))) return "Already in stable's Skins";
            OsuPaths.ImportOskSkin(file, skins, name);
            return "Added to stable's Skins";
        }

        static string FreePath(string folder, string name)
        {
            string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name), path = Path.Combine(folder, name);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, stem + " (" + i + ")" + ext);
            return path;
        }

        static string Keep(string file, string folder)
        {
            Directory.CreateDirectory(folder);
            string dest = FreePath(folder, Path.GetFileName(file));
            File.Move(file, dest);
            return dest;
        }

        static bool HasAssociation(string ext)
        {
            try { using (var k = Registry.ClassesRoot.OpenSubKey(ext)) return !string.IsNullOrEmpty(k?.GetValue(null) as string); }
            catch { return false; }
        }
    }
}
